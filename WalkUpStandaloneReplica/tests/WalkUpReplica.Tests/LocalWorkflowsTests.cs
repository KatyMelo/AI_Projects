using WalkUpReplica.Core;
using System.Collections.Immutable;

namespace WalkUpReplica.Tests;

public sealed class LocalWorkflowsTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"walkup-workflow-{Guid.NewGuid():N}");
    private string WorkflowPath => Path.Combine(_directory, "workflows.json");
    private string QueuePath => Path.Combine(_directory, "queue.json");

    [Fact]
    public void PersistsEditsAndDeletesWithoutChangingQueuedSnapshot()
    {
        var workflows = new LocalWorkflows(WorkflowPath);
        workflows.Save(new LocalWorkflow("Routine", "Batch", true));
        var queue = new SampleQueue(new QueueStore(QueuePath));
        var sample = Sample(new WorkflowValue("Routine", "Batch", true, "B1"));
        var item = queue.Add(sample);
        workflows.Save(new LocalWorkflow("Routine", "NewColumn", false), "Routine");
        workflows.Remove("Routine");
        Assert.Empty(new LocalWorkflows(WorkflowPath).Items);
        var reloaded = new SampleQueue(new QueueStore(QueuePath));
        Assert.Equal(sample, Assert.Single(reloaded.Samples).Sample);
        reloaded.BeginDispatch(item.Id, sample, new CdsDispatchDetails("i", "p", "s", null, "f"));
    }

    [Fact]
    public void RejectsInvalidWorkflowAndMissingRequiredValue()
    {
        var workflows = new LocalWorkflows(WorkflowPath);
        Assert.Throws<ArgumentException>(() => workflows.Save(new LocalWorkflow("invalid name", "x", false)));
        workflows.Save(new LocalWorkflow("Routine", "x", true));
        Assert.Throws<ArgumentException>(() => workflows.Save(new LocalWorkflow("routine", "y", false)));
        var queue = new SampleQueue(new QueueStore(QueuePath));
        Assert.Throws<ArgumentException>(() => queue.Add(Sample(new WorkflowValue("Routine", "x", true, " "))));
        Assert.False(File.Exists(QueuePath));
        queue.Add(Sample(new WorkflowValue("Routine", "x", false, "")));
    }

    [Fact]
    public void RejectsCorruptWorkflowConfigurationWithoutOverwriting()
    {
        Directory.CreateDirectory(_directory);
        const string data = """{"Version":1,"Workflows":[{"Name":"x","ColumnName":" "}]}""";
        File.WriteAllText(WorkflowPath, data);
        Assert.ThrowsAny<System.Text.Json.JsonException>(() => new LocalWorkflows(WorkflowPath));
        Assert.Equal(data, File.ReadAllText(WorkflowPath));
    }

    [Fact]
    public void MigratesVersionSevenWithoutInventingWorkflow()
    {
        Directory.CreateDirectory(_directory);
        var id = Guid.NewGuid();
        File.WriteAllText(QueuePath, $$$"""
            {"Version":7,"Samples":[{"Id":"{{{id}}}","CreatedUtc":"2026-01-01T00:00:00Z",
            "Sample":{"Name":"s","Operator":"u","Location":"A1","AcquisitionMethod":"m","ResultPath":"r","InjectionVolumeUl":1,"Description":"","Priority":0},
            "Status":0}],"Limits":{"MaxBatchSize":null,"MaxInjectionVolumeUl":null}}
            """);
        var queue = new SampleQueue(new QueueStore(QueuePath));
        var item = Assert.Single(queue.Samples);
        Assert.Null(item.Sample.Workflow);
        queue.Update(id, item.Sample);
        Assert.Null(Assert.Single(new SampleQueue(new QueueStore(QueuePath)).Samples).Sample.Workflow);
        using var document = System.Text.Json.JsonDocument.Parse(File.ReadAllText(QueuePath));
        Assert.Equal(14, document.RootElement.GetProperty("Version").GetInt32());
    }

    [Fact]
    public void InstrumentScopeIsEnforcedBeforeDispatchAndPreservedInSnapshot()
    {
        var workflows = new LocalWorkflows(WorkflowPath);
        workflows.Save(new LocalWorkflow("Routine", "Batch", true, "instrument-a"));
        Assert.Equal("instrument-a", Assert.Single(new LocalWorkflows(WorkflowPath).Items).InstrumentId);
        var queue = new SampleQueue(new QueueStore(QueuePath));
        var sample = Sample(new WorkflowValue("Routine", "Batch", true, "B1", "instrument-a"));
        var item = queue.Add(sample);
        var wrong = new CdsDispatchDetails("instrument-b", "p", "s", null, "f");
        Assert.Throws<InvalidOperationException>(() => queue.BeginDispatch(item.Id, sample, wrong));
        Assert.Throws<InvalidOperationException>(() => queue.BeginDispatch(item.Id));
        Assert.Equal(DispatchStatus.Pending, Assert.Single(new SampleQueue(new QueueStore(QueuePath)).Samples).Status);
        var correct = wrong with { InstrumentId = "instrument-a" };
        Assert.Equal(DispatchStatus.Dispatching, queue.BeginDispatch(item.Id, sample, correct).Status);
    }

    [Fact]
    public void VersionEightWorkflowWithoutScopeMigratesAsUnrestricted()
    {
        Directory.CreateDirectory(_directory);
        var id = Guid.NewGuid();
        File.WriteAllText(QueuePath, $$$"""
            {"Version":8,"Samples":[{"Id":"{{{id}}}","CreatedUtc":"2026-01-01T00:00:00Z",
            "Sample":{"Name":"s","Operator":"u","Location":"A1","AcquisitionMethod":"m","ResultPath":"r","InjectionVolumeUl":1,"Description":"","Priority":0,
            "Workflow":{"WorkflowName":"Routine","ColumnName":"Batch","Required":true,"Value":"B1"}},
            "Status":0}],"Limits":{"MaxBatchSize":null,"MaxInjectionVolumeUl":null}}
            """);
        var queue = new SampleQueue(new QueueStore(QueuePath));
        var item = Assert.Single(queue.Samples);
        Assert.Null(item.Sample.Workflow!.InstrumentId);
        queue.Update(id, item.Sample);
        Assert.Null(Assert.Single(new SampleQueue(new QueueStore(QueuePath)).Samples).Sample.Workflow!.InstrumentId);
    }

    [Fact]
    public void CurrentWorkflowMissingScopeIsRejected()
    {
        Directory.CreateDirectory(_directory);
        var id = Guid.NewGuid();
        var data = $$$"""
            {"Version":9,"Samples":[{"Id":"{{{id}}}","CreatedUtc":"2026-01-01T00:00:00Z",
            "Sample":{"Name":"s","Operator":"u","Location":"A1","AcquisitionMethod":"m","ResultPath":"r","InjectionVolumeUl":1,"Description":"","Priority":0,
            "Workflow":{"WorkflowName":"Routine","ColumnName":"Batch","Required":true,"Value":"B1"}},
            "Status":0}],"Limits":{"MaxBatchSize":null,"MaxInjectionVolumeUl":null}}
            """;
        File.WriteAllText(QueuePath, data);
        Assert.Throws<InvalidDataException>(() => new SampleQueue(new QueueStore(QueuePath)));
        Assert.Equal(data, File.ReadAllText(QueuePath));
    }

    [Fact]
    public void OldWorkflowConfigLoadsAsUnrestrictedButCurrentConfigMustDeclareScope()
    {
        Directory.CreateDirectory(_directory);
        const string original = """{"Version":1,"Workflows":[{"Name":"Routine","ColumnName":"Batch","Required":true}]}""";
        File.WriteAllText(WorkflowPath, original);
        var workflows = new LocalWorkflows(WorkflowPath);
        Assert.Null(Assert.Single(workflows.Items).InstrumentId);
        workflows.Save(new LocalWorkflow("Routine", "Batch", true, "i1"), "Routine");
        Assert.Equal("i1", Assert.Single(new LocalWorkflows(WorkflowPath).Items).InstrumentId);
        const string invalid = """{"Version":2,"Workflows":[{"Name":"Routine","ColumnName":"Batch","Required":true}]}""";
        File.WriteAllText(WorkflowPath, invalid);
        Assert.Throws<InvalidDataException>(() => new LocalWorkflows(WorkflowPath));
        Assert.Equal(invalid, File.ReadAllText(WorkflowPath));
    }

    [Fact]
    public void RestrictedValuesAreValidatedAndSnapshotted()
    {
        var workflows = new LocalWorkflows(WorkflowPath);
        workflows.Save(new LocalWorkflow("Routine", "Batch", true, null, " A \r\nB "));
        var definition = Assert.Single(new LocalWorkflows(WorkflowPath).Items);
        Assert.Equal("A\nB", definition.AllowedValues);
        var queue = new SampleQueue(new QueueStore(QueuePath));
        var snapshot = new WorkflowValue(definition.Name, definition.ColumnName, definition.Required,
            "A", definition.InstrumentId, definition.AllowedValues);
        Assert.Throws<ArgumentException>(() => queue.Add(Sample(snapshot with { Value = "C" })));
        var item = queue.Add(Sample(snapshot));
        workflows.Save(definition with { AllowedValues = "C" }, definition.Name);
        var reloaded = new SampleQueue(new QueueStore(QueuePath));
        var saved = Assert.Single(reloaded.Samples);
        Assert.Equal("A\nB", saved.Sample.Workflow!.AllowedValues);
        Assert.Throws<ArgumentException>(() => reloaded.Update(item.Id, Sample(snapshot with { Value = "C" })));
        reloaded.BeginDispatch(item.Id, saved.Sample, new CdsDispatchDetails("i", "p", "s", null, "f"));
    }

    [Fact]
    public void RestrictedValuesRejectInvalidConfigurationButAllowOptionalEmpty()
    {
        var workflows = new LocalWorkflows(WorkflowPath);
        Assert.Throws<ArgumentException>(() => workflows.Save(new LocalWorkflow("w", "c", false, null, "A\nA")));
        Assert.Throws<ArgumentException>(() => workflows.Save(new LocalWorkflow("w", "c", false, null, "A\n\nB")));
        var queue = new SampleQueue(new QueueStore(QueuePath));
        queue.Add(Sample(new WorkflowValue("w", "c", false, "", null, "A\nB")));
        Assert.Throws<ArgumentException>(() => queue.Add(Sample(new WorkflowValue("w", "c", false, "A", null, " A\nB"))));
    }

    [Fact]
    public void VersionTwoConfigurationMigratesAndVersionThreeRequiresRestrictionField()
    {
        Directory.CreateDirectory(_directory);
        const string old = """{"Version":2,"Workflows":[{"Name":"Routine","ColumnName":"Batch","Required":true,"InstrumentId":null}]}""";
        File.WriteAllText(WorkflowPath, old);
        var workflows = new LocalWorkflows(WorkflowPath);
        var definition = Assert.Single(workflows.Items);
        Assert.Null(definition.AllowedValues);
        workflows.Save(definition, definition.Name);
        Assert.Null(Assert.Single(new LocalWorkflows(WorkflowPath).Items).AllowedValues);
        var invalid = old.Replace("\"Version\":2", "\"Version\":3");
        File.WriteAllText(WorkflowPath, invalid);
        Assert.Throws<InvalidDataException>(() => new LocalWorkflows(WorkflowPath));
        Assert.Equal(invalid, File.ReadAllText(WorkflowPath));
    }

    [Fact]
    public void VersionNineSnapshotsMigrateWithoutValueRestrictionAndCurrentVersionRequiresField()
    {
        Directory.CreateDirectory(_directory);
        var id = Guid.NewGuid();
        var old = $$$"""
            {"Version":9,"Samples":[{"Id":"{{{id}}}","CreatedUtc":"2026-01-01T00:00:00Z",
            "Sample":{"Name":"s","Operator":"u","Location":"A1","AcquisitionMethod":"m","ResultPath":"r","InjectionVolumeUl":1,"Description":"","Priority":0,
            "Workflow":{"WorkflowName":"Routine","ColumnName":"Batch","Required":true,"Value":"B1","InstrumentId":null}},
            "Status":0}],"Limits":{"MaxBatchSize":null,"MaxInjectionVolumeUl":null}}
            """;
        File.WriteAllText(QueuePath, old);
        var queue = new SampleQueue(new QueueStore(QueuePath));
        var item = Assert.Single(queue.Samples);
        Assert.Null(item.Sample.Workflow!.AllowedValues);
        queue.Update(id, item.Sample);
        Assert.Null(Assert.Single(new SampleQueue(new QueueStore(QueuePath)).Samples).Sample.Workflow!.AllowedValues);
        var invalid = old.Replace("\"Version\":9", "\"Version\":10");
        File.WriteAllText(QueuePath, invalid);
        Assert.Throws<InvalidDataException>(() => new SampleQueue(new QueueStore(QueuePath)));
        Assert.Equal(invalid, File.ReadAllText(QueuePath));
    }

    [Fact]
    public void MultipleColumnsAreValidatedPreservedAndComparedAfterReload()
    {
        var workflows = new LocalWorkflows(WorkflowPath);
        var extra = ImmutableArray.Create(new WorkflowColumn("Project", true, "P1\nP2"));
        workflows.Save(new LocalWorkflow("Routine", "Batch", true, null, null, extra));
        var loaded = Assert.Single(new LocalWorkflows(WorkflowPath).Items);
        Assert.Equal("P1\nP2", loaded.AdditionalColumns!.Value[0].AllowedValues);
        var values = ImmutableArray.Create(new WorkflowColumnValue("Project", true, "P1", "P1\nP2"));
        var workflow = new WorkflowValue("Routine", "Batch", true, "B1", null, null, values);
        var queue = new SampleQueue(new QueueStore(QueuePath));
        Assert.Throws<ArgumentException>(() => queue.Add(Sample(workflow with
        {
            AdditionalColumns = ImmutableArray.Create(new WorkflowColumnValue("Project", true, "invalid", "P1\nP2"))
        })));
        Assert.Throws<ArgumentException>(() => workflows.Save(loaded with
        {
            AdditionalColumns = ImmutableArray.Create(new WorkflowColumn("Batch", false, null))
        }, "Routine"));
        var sample = Sample(workflow);
        var item = queue.Add(sample);
        var refreshed = new SampleQueue(new QueueStore(QueuePath));
        Assert.Equal(sample, Assert.Single(refreshed.Samples).Sample);
        refreshed.BeginDispatch(item.Id, sample, new CdsDispatchDetails("i", "p", "s", null, "f"));
    }

    [Fact]
    public void VersionTenQueueAndVersionThreeConfigMigrateWithoutAdditionalColumns()
    {
        Directory.CreateDirectory(_directory);
        const string config = """{"Version":3,"Workflows":[{"Name":"Routine","ColumnName":"Batch","Required":true,"InstrumentId":null,"AllowedValues":null}]}""";
        File.WriteAllText(WorkflowPath, config);
        var workflows = new LocalWorkflows(WorkflowPath);
        var definition = Assert.Single(workflows.Items);
        Assert.Null(definition.AdditionalColumns);
        workflows.Save(definition, definition.Name);
        Assert.Null(Assert.Single(new LocalWorkflows(WorkflowPath).Items).AdditionalColumns);
        var invalid = config.Replace("\"Version\":3", "\"Version\":4");
        File.WriteAllText(WorkflowPath, invalid);
        Assert.Throws<InvalidDataException>(() => new LocalWorkflows(WorkflowPath));
        var id = Guid.NewGuid();
        var old = $$$"""
            {"Version":10,"Samples":[{"Id":"{{{id}}}","CreatedUtc":"2026-01-01T00:00:00Z",
            "Sample":{"Name":"s","Operator":"u","Location":"A1","AcquisitionMethod":"m","ResultPath":"r","InjectionVolumeUl":1,"Description":"","Priority":0,
            "Workflow":{"WorkflowName":"Routine","ColumnName":"Batch","Required":true,"Value":"B1","InstrumentId":null,"AllowedValues":null}},
            "Status":0}],"Limits":{"MaxBatchSize":null,"MaxInjectionVolumeUl":null}}
            """;
        File.WriteAllText(QueuePath, old);
        var queue = new SampleQueue(new QueueStore(QueuePath));
        var item = Assert.Single(queue.Samples);
        Assert.Null(item.Sample.Workflow!.AdditionalColumns);
        queue.Update(id, item.Sample);
        Assert.Null(Assert.Single(new SampleQueue(new QueueStore(QueuePath)).Samples).Sample.Workflow!.AdditionalColumns);
        File.WriteAllText(QueuePath, old.Replace("\"Version\":10", "\"Version\":11"));
        Assert.Throws<InvalidDataException>(() => new SampleQueue(new QueueStore(QueuePath)));
    }

    [Fact]
    public void MultipleInstrumentScopeIsSnapshottedAndEnforced()
    {
        var workflows = new LocalWorkflows(WorkflowPath);
        var definition = new LocalWorkflow("Routine", "Batch", true, "instrument-a",
            null, null, "instrument-b\ninstrument-c");
        workflows.Save(definition);
        Assert.Equal(definition.AdditionalInstrumentIds, Assert.Single(new LocalWorkflows(WorkflowPath).Items).AdditionalInstrumentIds);
        Assert.Throws<ArgumentException>(() => workflows.Save(definition with { AdditionalInstrumentIds = "instrument-a" }, "Routine"));
        Assert.Throws<ArgumentException>(() => workflows.Save(definition with { InstrumentId = null }, "Routine"));
        var workflow = new WorkflowValue("Routine", "Batch", true, "B1", definition.InstrumentId,
            null, null, definition.AdditionalInstrumentIds);
        var queue = new SampleQueue(new QueueStore(QueuePath));
        var sample = Sample(workflow);
        var item = queue.Add(sample);
        var reloaded = new SampleQueue(new QueueStore(QueuePath));
        Assert.Equal(sample, Assert.Single(reloaded.Samples).Sample);
        Assert.Throws<InvalidOperationException>(() => reloaded.BeginDispatch(item.Id, sample,
            new CdsDispatchDetails("instrument-d", "p", "s", null, "f")));
        reloaded.BeginDispatch(item.Id, sample, new CdsDispatchDetails("instrument-b", "p", "s", null, "f"));
    }

    [Fact]
    public void VersionElevenQueueAndVersionFourConfigMigrateWithoutAdditionalInstruments()
    {
        Directory.CreateDirectory(_directory);
        const string config = """{"Version":4,"Workflows":[{"Name":"Routine","ColumnName":"Batch","Required":true,"InstrumentId":"i1","AllowedValues":null,"AdditionalColumns":null}]}""";
        File.WriteAllText(WorkflowPath, config);
        var workflows = new LocalWorkflows(WorkflowPath);
        var definition = Assert.Single(workflows.Items);
        Assert.Null(definition.AdditionalInstrumentIds);
        workflows.Save(definition, definition.Name);
        Assert.Null(Assert.Single(new LocalWorkflows(WorkflowPath).Items).AdditionalInstrumentIds);
        File.WriteAllText(WorkflowPath, config.Replace("\"Version\":4", "\"Version\":5"));
        Assert.Throws<InvalidDataException>(() => new LocalWorkflows(WorkflowPath));
        var id = Guid.NewGuid();
        var old = $$$"""
            {"Version":11,"Samples":[{"Id":"{{{id}}}","CreatedUtc":"2026-01-01T00:00:00Z",
            "Sample":{"Name":"s","Operator":"u","Location":"A1","AcquisitionMethod":"m","ResultPath":"r","InjectionVolumeUl":1,"Description":"","Priority":0,
            "Workflow":{"WorkflowName":"Routine","ColumnName":"Batch","Required":true,"Value":"B1","InstrumentId":"i1","AllowedValues":null,"AdditionalColumns":null}},
            "Status":0}],"Limits":{"MaxBatchSize":null,"MaxInjectionVolumeUl":null}}
            """;
        File.WriteAllText(QueuePath, old);
        var queue = new SampleQueue(new QueueStore(QueuePath));
        var item = Assert.Single(queue.Samples);
        Assert.Null(item.Sample.Workflow!.AdditionalInstrumentIds);
        queue.Update(id, item.Sample);
        Assert.Null(Assert.Single(new SampleQueue(new QueueStore(QueuePath)).Samples).Sample.Workflow!.AdditionalInstrumentIds);
        File.WriteAllText(QueuePath, old.Replace("\"Version\":11", "\"Version\":12"));
        Assert.Throws<InvalidDataException>(() => new SampleQueue(new QueueStore(QueuePath)));
    }

    private static SampleRequest Sample(WorkflowValue workflow) =>
        new("s", "user", "A1", "method", "results", 1, "", SamplePriority.Normal, workflow);

    public void Dispose()
    {
        foreach (var path in new[] { WorkflowPath, QueuePath, QueuePath + ".lock" })
            if (File.Exists(path)) File.Delete(path);
        if (Directory.Exists(_directory)) Directory.Delete(_directory);
    }
}
