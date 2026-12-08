using System.Text.Json;
using System.Text.Json.Nodes;
using WalkUpReplica.Core;

namespace WalkUpReplica.Tests;

public sealed class SampleQueueTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"walkup-replica-test-{Guid.NewGuid():N}");
    private string PathName => Path.Combine(_directory, "queue.json");

    [Fact]
    public void AddsPersistsAndRemovesSamples()
    {
        var queue = NewQueue();
        var first = queue.Add(ValidSample());
        var second = queue.Add(ValidSample() with { Name = "Second", InjectionVolumeUl = 1.5m });

        var reloaded = NewQueue();
        Assert.Equal(new[] { first, second }, reloaded.Samples);
        reloaded.Remove(first.Id);
        Assert.Equal(new[] { second }, NewQueue().Samples);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void RejectsNonPositiveExplicitVolume(decimal volume)
    {
        var queue = NewQueue();
        Assert.Throws<ArgumentException>(() => queue.Add(ValidSample() with { InjectionVolumeUl = volume }));
        Assert.Empty(queue.Samples);
        Assert.False(File.Exists(PathName));
    }

    [Theory]
    [InlineData("name")]
    [InlineData("operator")]
    [InlineData("location")]
    [InlineData("method")]
    [InlineData("result")]
    public void RejectsMissingRequiredFields(string field)
    {
        var sample = ValidSample();
        sample = field switch
        {
            "name" => sample with { Name = " " },
            "operator" => sample with { Operator = "" },
            "location" => sample with { Location = "" },
            "method" => sample with { AcquisitionMethod = "" },
            _ => sample with { ResultPath = "" }
        };
        Assert.Throws<ArgumentException>(() => NewQueue().Add(sample));
        Assert.False(File.Exists(PathName));
    }

    [Fact]
    public void RefusesCorruptFileWithoutReplacingIt()
    {
        Directory.CreateDirectory(_directory);
        File.WriteAllText(PathName, "{ invalid");
        Assert.ThrowsAny<JsonException>(() => NewQueue());
        Assert.Equal("{ invalid", File.ReadAllText(PathName));
    }

    [Fact]
    public void RefusesUnknownVersion()
    {
        Directory.CreateDirectory(_directory);
        File.WriteAllText(PathName, """{"Version":7,"Samples":[]}""");
        Assert.Throws<InvalidDataException>(() => NewQueue());
    }

    [Fact]
    public void FailedSaveDoesNotChangeInMemoryQueue()
    {
        Directory.CreateDirectory(_directory);
        var blockedPath = Path.Combine(_directory, "blocked");
        File.WriteAllText(blockedPath, "file");
        var queue = new SampleQueue(new QueueStore(Path.Combine(blockedPath, "queue.json")));
        Assert.ThrowsAny<IOException>(() => queue.Add(ValidSample()));
        Assert.Empty(queue.Samples);
        File.Delete(blockedPath);
    }

    [Fact]
    public void MissingIdCannotRemoveAnotherSample()
    {
        var queue = NewQueue();
        queue.Add(ValidSample());
        Assert.Throws<InvalidOperationException>(() => queue.Remove(Guid.NewGuid()));
        Assert.Single(NewQueue().Samples);
    }

    [Fact]
    public void UpdatesAndReordersPersistWithoutChangingIdentity()
    {
        var queue = NewQueue();
        var first = queue.Add(ValidSample());
        var second = queue.Add(ValidSample() with { Name = "Second" });
        queue.Update(first.Id, first.Sample with { Name = "Changed" });
        queue.Move(second.Id, -1);

        var reloaded = NewQueue().Samples;
        Assert.Equal(second.Id, reloaded[0].Id);
        Assert.Equal(first.Id, reloaded[1].Id);
        Assert.Equal(first.CreatedUtc, reloaded[1].CreatedUtc);
        Assert.Equal("Changed", reloaded[1].Sample.Name);
        Assert.Throws<InvalidOperationException>(() => queue.Move(second.Id, -1));
        Assert.Equal(second.Id, NewQueue().Samples[0].Id);
    }

    [Fact]
    public void InvalidEditDoesNotChangeStoredSample()
    {
        var queue = NewQueue();
        var sample = queue.Add(ValidSample());
        Assert.Throws<ArgumentException>(() => queue.Update(sample.Id, sample.Sample with { Location = "" }));
        Assert.Equal(sample, Assert.Single(NewQueue().Samples));
    }

    [Fact]
    public void PrioritiesGroupSamplesStablyAndSurviveRestart()
    {
        var queue = NewQueue();
        queue.Add(ValidSample() with { Name = "normal-1" });
        queue.AddRange([
            ValidSample() with { Name = "delayed", Priority = SamplePriority.Delayed },
            ValidSample() with { Name = "high-1", Priority = SamplePriority.High },
            ValidSample() with { Name = "high-2", Priority = SamplePriority.High },
            ValidSample() with { Name = "normal-2" }
        ]);
        Assert.Equal(new[] { "high-1", "high-2", "normal-1", "normal-2", "delayed" },
            NewQueue().Samples.Select(item => item.Sample.Name));
    }

    [Fact]
    public void PriorityEditMovesToEndOfNewGroupAndMoveStaysWithinGroup()
    {
        var queue = NewQueue();
        var first = queue.Add(ValidSample() with { Name = "first" });
        var second = queue.Add(ValidSample() with { Name = "second" });
        var high = queue.Add(ValidSample() with { Name = "high", Priority = SamplePriority.High });
        Assert.Throws<InvalidOperationException>(() => queue.Move(first.Id, -1));
        queue.Update(first.Id, first.Sample with { Priority = SamplePriority.High });
        Assert.Equal(new[] { high.Id, first.Id, second.Id }, NewQueue().Samples.Select(item => item.Id));
        queue.Move(first.Id, -1);
        Assert.Equal(new[] { first.Id, high.Id, second.Id }, NewQueue().Samples.Select(item => item.Id));
    }

    [Fact]
    public void MoveToSectionTopPersistsWithoutCrossingPriorities()
    {
        var queue = NewQueue();
        var high = queue.Add(ValidSample() with { Priority = SamplePriority.High });
        var first = queue.Add(ValidSample());
        var second = queue.Add(ValidSample());
        var third = queue.Add(ValidSample());
        var delayed = queue.Add(ValidSample() with { Priority = SamplePriority.Delayed });

        queue.MoveToSectionTop(third.Id);

        Assert.Equal(new[] { high.Id, third.Id, first.Id, second.Id, delayed.Id },
            NewQueue().Samples.Select(item => item.Id));
        Assert.Throws<InvalidOperationException>(() => queue.MoveToSectionTop(third.Id));
    }

    [Fact]
    public void MoveToSectionTopRejectsNonPendingSamplesAndCannotCrossThem()
    {
        var queue = NewQueue();
        var first = queue.Add(ValidSample());
        var second = queue.Add(ValidSample());
        var third = queue.Add(ValidSample());
        queue.BeginDispatch(second.Id);
        Assert.Throws<InvalidOperationException>(() => queue.MoveToSectionTop(second.Id));
        Assert.Throws<InvalidOperationException>(() => queue.MoveToSectionTop(third.Id));
        Assert.Equal(new[] { first.Id, second.Id, third.Id }, NewQueue().Samples.Select(item => item.Id));
    }

    [Fact]
    public void MethodInstrumentScopePersistsAndRejectsMismatchedDispatchBeforeChangingState()
    {
        var queue = NewQueue();
        var sample = queue.Add(ValidSample() with { MethodInstrumentIds = "I1\nI2" });
        var restored = Assert.Single(NewQueue().Samples);
        Assert.Equal("I1\nI2", restored.Sample.MethodInstrumentIds);
        var wrong = new CdsDispatchDetails("i1", "project", "source", null, "result");
        Assert.Throws<InvalidOperationException>(() => queue.BeginDispatch(sample.Id, sample.Sample, wrong));
        Assert.Equal(DispatchStatus.Pending, Assert.Single(NewQueue().Samples).Status);
        queue.BeginDispatch(sample.Id, sample.Sample, wrong with { InstrumentId = "I2" });
        Assert.Equal(DispatchStatus.Dispatching, Assert.Single(NewQueue().Samples).Status);
    }

    [Fact]
    public void VersionTwelveMigratesWithNoMethodScopeAndVersionThirteenRequiresIt()
    {
        var queue = NewQueue();
        queue.Add(ValidSample());
        var document = JsonNode.Parse(File.ReadAllText(PathName))!;
        document["Version"] = 12;
        var sample = document["Samples"]![0]!["Sample"]!.AsObject();
        sample.Remove("MethodInstrumentIds");
        File.WriteAllText(PathName, document.ToJsonString());
        Assert.Null(Assert.Single(NewQueue().Samples).Sample.MethodInstrumentIds);
        document["Version"] = 13;
        File.WriteAllText(PathName, document.ToJsonString());
        Assert.Throws<InvalidDataException>(() => NewQueue());
        document["Version"] = 12;
        sample["MethodInstrumentIds"] = "I1";
        File.WriteAllText(PathName, document.ToJsonString());
        Assert.Throws<InvalidDataException>(() => NewQueue());
    }

    [Fact]
    public void MethodWorkflowScopeRequiresMatchingWorkflowAndPersistsSnapshot()
    {
        var queue = NewQueue();
        var workflow = new WorkflowValue("Routine", "Batch", false, "");
        var request = ValidSample() with { Workflow = workflow, MethodWorkflowNames = "routine\nOther" };
        var item = queue.Add(request);
        Assert.Equal("routine\nOther", Assert.Single(NewQueue().Samples).Sample.MethodWorkflowNames);
        Assert.Throws<ArgumentException>(() => queue.Update(item.Id, request with { Workflow = null }));
        Assert.Throws<ArgumentException>(() => queue.Update(item.Id, request with
        {
            Workflow = workflow with { WorkflowName = "Mismatch" }
        }));
        Assert.Equal(request, Assert.Single(NewQueue().Samples).Sample);
    }

    [Fact]
    public void VersionThirteenMigratesWithoutMethodWorkflowScopeAndVersionFourteenRequiresIt()
    {
        var queue = NewQueue();
        queue.Add(ValidSample());
        var document = JsonNode.Parse(File.ReadAllText(PathName))!;
        document["Version"] = 13;
        var sample = document["Samples"]![0]!["Sample"]!.AsObject();
        sample.Remove("MethodWorkflowNames");
        File.WriteAllText(PathName, document.ToJsonString());
        Assert.Null(Assert.Single(NewQueue().Samples).Sample.MethodWorkflowNames);
        document["Version"] = 14;
        File.WriteAllText(PathName, document.ToJsonString());
        Assert.Throws<InvalidDataException>(() => NewQueue());
        document["Version"] = 13;
        sample["MethodWorkflowNames"] = "Routine";
        File.WriteAllText(PathName, document.ToJsonString());
        Assert.Throws<InvalidDataException>(() => NewQueue());
    }

    [Fact]
    public void RejectsInvalidPriorityAndMissingCurrentVersionPriority()
    {
        var queue = NewQueue();
        Assert.Throws<ArgumentException>(() => queue.Add(ValidSample() with { Priority = (SamplePriority)99 }));
        Directory.CreateDirectory(_directory);
        var sampleJson = """{"Name":"sample","Operator":"user","Location":"A1","AcquisitionMethod":"method","ResultPath":"result","InjectionVolumeUl":null,"Description":""}""";
        var item = $$"""{"Id":"{{Guid.NewGuid()}}","CreatedUtc":"2026-01-01T00:00:00Z","Sample":{{sampleJson}},"Status":0}""";
        File.WriteAllText(PathName, $$"""{"Version":3,"Samples":[{{item}}]}""");
        Assert.Equal(SamplePriority.Normal, Assert.Single(NewQueue().Samples).Sample.Priority);
        File.WriteAllText(PathName, $$"""{"Version":4,"Samples":[{{item}}]}""");
        Assert.Throws<InvalidDataException>(() => NewQueue());
    }

    [Fact]
    public void LocalLimitsPersistAndRejectOversizedOrUnverifiableBatchesAtomically()
    {
        var queue = NewQueue();
        queue.SetLimits(new LocalSampleLimits(2, 5m));
        var other = NewQueue();
        Assert.Equal(new LocalSampleLimits(2, 5m), other.GetLimits());
        var valid = ValidSample() with { InjectionVolumeUl = 5m };
        Assert.Throws<ArgumentException>(() => other.AddRange([valid, valid, valid]));
        Assert.Throws<ArgumentException>(() => other.AddRange([valid, valid with { InjectionVolumeUl = 5.01m }]));
        Assert.Throws<ArgumentException>(() => other.Add(ValidSample()));
        Assert.Empty(NewQueue().Samples);
        Assert.Equal(2, other.AddRange([valid, valid]).Count);
    }

    [Fact]
    public void NewLimitsApplyToStaleInstancesEditsAndDispatch()
    {
        var first = NewQueue();
        var item = first.Add(ValidSample());
        var stale = NewQueue();
        first.SetLimits(new LocalSampleLimits(null, 5m));
        Assert.Throws<ArgumentException>(() => stale.Update(item.Id, item.Sample with { InjectionVolumeUl = 6m }));
        Assert.Throws<ArgumentException>(() => stale.BeginDispatch(item.Id));
        stale.Update(item.Id, item.Sample with { InjectionVolumeUl = 5m });
        Assert.Equal(DispatchStatus.Dispatching, stale.BeginDispatch(item.Id).Status);
    }

    [Fact]
    public void InvalidOrIncompleteLimitsFailWithoutChangingExistingQueue()
    {
        var queue = NewQueue();
        queue.SetLimits(new LocalSampleLimits(2, 5m));
        Assert.Throws<ArgumentException>(() => queue.SetLimits(new LocalSampleLimits(0, 5m)));
        Assert.Equal(new LocalSampleLimits(2, 5m), NewQueue().GetLimits());
        File.WriteAllText(PathName, """{"Version":5,"Samples":[],"Limits":{"MaxBatchSize":2}}""");
        Assert.Throws<JsonException>(() => NewQueue());
    }

    private SampleQueue NewQueue() => new(new QueueStore(PathName));
    private static SampleRequest ValidSample() => new("Sample", "Operator", "A1", "method", "result", null, "");

    public void Dispose()
    {
        if (File.Exists(PathName))
        {
            File.Delete(PathName);
        }
        if (Directory.Exists(_directory))
        {
            if (File.Exists(PathName + ".lock")) File.Delete(PathName + ".lock");
            Directory.Delete(_directory);
        }
    }
}
