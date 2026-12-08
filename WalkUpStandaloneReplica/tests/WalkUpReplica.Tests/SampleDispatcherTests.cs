using WalkUpReplica.Core;

namespace WalkUpReplica.Tests;

public sealed class SampleDispatcherTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"walkup-dispatch-{Guid.NewGuid():N}");
    private string PathName => Path.Combine(_directory, "queue.json");
    private SampleQueue NewQueue() => new(new QueueStore(PathName));
    private static SampleRequest Sample => new("sample", "operator", "A1", "method", "result", null, "");

    [Fact]
    public async Task PersistsClaimAndRecordsReturnedRunIdWithoutClaimingAcquisitionSuccess()
    {
        var queue = NewQueue();
        var item = queue.Add(Sample);
        var calls = 0;
        var runId = Guid.NewGuid();
        var adapter = new FakeAdapter((sample, _) =>
        {
            calls++;
            Assert.Equal(DispatchStatus.Dispatching, Assert.Single(NewQueue().Samples).Status);
            Assert.Equal(item.Sample, sample);
            return Task.FromResult(new SubmissionReceipt(runId));
        });
        var dispatcher = new SampleDispatcher(queue, adapter);
        await dispatcher.DispatchAsync(item.Id, CancellationToken.None);
        var saved = Assert.Single(NewQueue().Samples);
        Assert.Equal(DispatchStatus.Accepted, saved.Status);
        Assert.Equal(runId, saved.RemoteRunId);
        Assert.Throws<InvalidOperationException>(() => queue.Update(item.Id, Sample));
        Assert.Throws<InvalidOperationException>(() => queue.Remove(item.Id));
        await Assert.ThrowsAsync<InvalidOperationException>(() => dispatcher.DispatchAsync(item.Id, CancellationToken.None));
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task AdapterFailureIsReportedAndNeverAutomaticallyRetried()
    {
        var queue = NewQueue();
        var item = queue.Add(Sample);
        var expected = new InvalidOperationException("adapter failure");
        var dispatcher = new SampleDispatcher(queue, new FakeAdapter((_, _) => Task.FromException<SubmissionReceipt>(expected)));
        Assert.Same(expected, await Assert.ThrowsAsync<InvalidOperationException>(
            () => dispatcher.DispatchAsync(item.Id, CancellationToken.None)));
        Assert.Equal(DispatchStatus.Unknown, Assert.Single(NewQueue().Samples).Status);
        Assert.Throws<InvalidOperationException>(() => queue.Remove(item.Id));
        Assert.Throws<InvalidOperationException>(() => queue.Update(item.Id, Sample));
    }

    [Fact]
    public async Task CdsDispatchPersistsConfirmedDetailsBeforeCallingAdapter()
    {
        var queue = NewQueue();
        var item = queue.Add(Sample);
        var details = new CdsDispatchDetails("instrument", "project", "source", "device", "result-name");
        var dispatcher = new SampleDispatcher(queue, new FakeAdapter((_, _) =>
        {
            var stored = Assert.Single(NewQueue().Samples);
            Assert.Equal(DispatchStatus.Dispatching, stored.Status);
            Assert.Equal(details, stored.CdsDetails);
            return Task.FromException<SubmissionReceipt>(new IOException("disconnected"));
        }));
        await Assert.ThrowsAsync<IOException>(() => dispatcher.DispatchAsync(item.Id, item.Sample, details, CancellationToken.None));
        var saved = Assert.Single(NewQueue().Samples);
        Assert.Equal(DispatchStatus.Unknown, saved.Status);
        Assert.Equal(details, saved.CdsDetails);
    }

    [Fact]
    public async Task ChangedSampleCannotBeDispatchedAfterConfirmation()
    {
        var queue = NewQueue();
        var item = queue.Add(Sample);
        var other = NewQueue();
        other.Update(item.Id, Sample with { Location = "B2" });
        var details = new CdsDispatchDetails("instrument", "project", "source", null, "result-name");
        var dispatcher = new SampleDispatcher(queue, new FakeAdapter((_, _) => throw new Exception("must not submit")));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            dispatcher.DispatchAsync(item.Id, item.Sample, details, CancellationToken.None));
        Assert.Equal(DispatchStatus.Pending, Assert.Single(NewQueue().Samples).Status);
    }

    [Fact]
    public async Task CancelledBeforeClaimLeavesSamplePending()
    {
        var queue = NewQueue();
        var item = queue.Add(Sample);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var dispatcher = new SampleDispatcher(queue, new FakeAdapter((_, _) => throw new Exception("should not run")));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => dispatcher.DispatchAsync(item.Id, cancellation.Token));
        Assert.Equal(DispatchStatus.Pending, Assert.Single(NewQueue().Samples).Status);
    }

    [Fact]
    public void InterruptedClaimRemainsBlockedAfterRestart()
    {
        var queue = NewQueue();
        var item = queue.Add(Sample);
        queue.BeginDispatch(item.Id);
        var reloaded = NewQueue();
        Assert.Equal(DispatchStatus.Dispatching, Assert.Single(reloaded.Samples).Status);
        Assert.Throws<InvalidOperationException>(() => reloaded.BeginDispatch(item.Id));
        Assert.Throws<InvalidOperationException>(() => reloaded.Remove(item.Id));
    }

    [Fact]
    public void ConcurrentClaimsInOneQueueAllowExactlyOne()
    {
        var queue = NewQueue();
        var item = queue.Add(Sample);
        var successes = 0;
        Parallel.For(0, 8, _ =>
        {
            try { queue.BeginDispatch(item.Id); Interlocked.Increment(ref successes); }
            catch (InvalidOperationException) { }
        });
        Assert.Equal(1, successes);
        Assert.Equal(DispatchStatus.Dispatching, Assert.Single(NewQueue().Samples).Status);
    }

    [Fact]
    public void StaleQueueCannotClaimOrEditSampleClaimedByAnotherInstance()
    {
        var first = NewQueue();
        var item = first.Add(Sample);
        var second = NewQueue();
        first.BeginDispatch(item.Id);

        Assert.Throws<InvalidOperationException>(() => second.BeginDispatch(item.Id));
        Assert.Throws<InvalidOperationException>(() => second.Remove(item.Id));
        Assert.Throws<InvalidOperationException>(() => second.Update(item.Id, Sample));
        Assert.Equal(DispatchStatus.Dispatching, Assert.Single(NewQueue().Samples).Status);
    }

    [Fact]
    public void ChangesFromStaleInstancesPreserveEachOthersRecords()
    {
        var first = NewQueue();
        var second = NewQueue();
        first.Add(Sample);
        second.Add(Sample with { Name = "second" });

        Assert.Equal(new[] { "sample", "second" }, NewQueue().Samples.Select(item => item.Sample.Name));
    }

    [Fact]
    public async Task LockedQueueFailsWithoutChangingStateOrCallingAdapter()
    {
        var queue = NewQueue();
        var item = queue.Add(Sample);
        var calls = 0;
        var dispatcher = new SampleDispatcher(queue, new FakeAdapter((_, _) =>
        {
            calls++;
            return Task.FromResult(new SubmissionReceipt(Guid.NewGuid()));
        }));
        using (var held = new FileStream(PathName + ".lock", FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            await Assert.ThrowsAsync<IOException>(() => dispatcher.DispatchAsync(item.Id, CancellationToken.None));
        }
        Assert.Equal(0, calls);
        Assert.Equal(DispatchStatus.Pending, Assert.Single(NewQueue().Samples).Status);
    }

    [Fact]
    public void ConcurrentClaimsAcrossQueueInstancesAllowExactlyOne()
    {
        var queue = NewQueue();
        var item = queue.Add(Sample);
        var queues = Enumerable.Range(0, 8).Select(_ => NewQueue()).ToArray();
        var successes = 0;
        Parallel.ForEach(queues, contender =>
        {
            try { contender.BeginDispatch(item.Id); Interlocked.Increment(ref successes); }
            catch (InvalidOperationException) { }
            catch (IOException) { }
        });
        Assert.Equal(1, successes);
        Assert.Equal(DispatchStatus.Dispatching, Assert.Single(NewQueue().Samples).Status);
    }

    [Fact]
    public void LoadsVersionOneAsPendingAndRejectsMissingVersionTwoStatus()
    {
        Directory.CreateDirectory(_directory);
        var sampleJson = System.Text.Json.JsonSerializer.Serialize(Sample);
        var item = $$"""{"Id":"{{Guid.NewGuid()}}","CreatedUtc":"2026-01-01T00:00:00Z","Sample":{{sampleJson}}}""";
        File.WriteAllText(PathName, $$"""{"Version":1,"Samples":[{{item}}]}""");
        Assert.Equal(DispatchStatus.Pending, Assert.Single(NewQueue().Samples).Status);
        File.WriteAllText(PathName, $$"""{"Version":2,"Samples":[{{item}}]}""");
        Assert.Throws<InvalidDataException>(() => NewQueue());
    }

    [Theory]
    [InlineData(ReviewOutcome.RecordFound)]
    [InlineData(ReviewOutcome.RecordNotFound)]
    public void ReviewPersistsWithoutAllowingRetryOrModification(ReviewOutcome outcome)
    {
        var queue = NewQueue();
        var item = queue.Add(Sample);
        queue.BeginDispatch(item.Id);
        queue.MarkUnknown(item.Id);
        queue.RecordReview(item.Id, outcome, " reviewer ", " checked CDS queue ");

        var restarted = NewQueue();
        var reviewed = Assert.Single(restarted.Samples);
        Assert.Equal(DispatchStatus.Reviewed, reviewed.Status);
        Assert.NotNull(reviewed.Review);
        Assert.Equal(outcome, reviewed.Review.Outcome);
        Assert.Equal("reviewer", reviewed.Review.Operator);
        Assert.Equal("checked CDS queue", reviewed.Review.Evidence);
        Assert.NotEqual(default, reviewed.Review.ReviewedUtc);
        Assert.Throws<InvalidOperationException>(() => restarted.BeginDispatch(item.Id));
        Assert.Throws<InvalidOperationException>(() => restarted.Remove(item.Id));
        Assert.Throws<InvalidOperationException>(() => restarted.Update(item.Id, Sample));
        Assert.Throws<InvalidOperationException>(() => restarted.RecordReview(item.Id, outcome, "reviewer", "other evidence"));
    }

    [Fact]
    public void RejectsInvalidReviewAndReviewOfPendingRecord()
    {
        var queue = NewQueue();
        var item = queue.Add(Sample);
        Assert.Throws<ArgumentException>(() => queue.RecordReview(item.Id, ReviewOutcome.Unspecified, "reviewer", "evidence"));
        Assert.Throws<ArgumentException>(() => queue.RecordReview(item.Id, ReviewOutcome.RecordFound, " ", "evidence"));
        Assert.Throws<ArgumentException>(() => queue.RecordReview(item.Id, ReviewOutcome.RecordFound, "reviewer", ""));
        Assert.Throws<InvalidOperationException>(() => queue.RecordReview(item.Id, ReviewOutcome.RecordFound, "reviewer", "evidence"));
        Assert.Equal(DispatchStatus.Pending, Assert.Single(NewQueue().Samples).Status);
    }

    [Fact]
    public void StaleInstanceCannotOverwriteExistingReview()
    {
        var first = NewQueue();
        var item = first.Add(Sample);
        first.BeginDispatch(item.Id);
        var stale = NewQueue();
        first.RecordReview(item.Id, ReviewOutcome.RecordFound, "first", "record 123");
        Assert.Throws<InvalidOperationException>(() => stale.RecordReview(item.Id, ReviewOutcome.RecordNotFound, "second", "no records"));
        Assert.Equal("first", Assert.Single(NewQueue().Samples).Review!.Operator);
    }

    [Fact]
    public void RejectsReviewedFileWithoutCompleteReview()
    {
        Directory.CreateDirectory(_directory);
        var sampleJson = System.Text.Json.JsonSerializer.Serialize(Sample);
        var item = $$$"""{"Id":"{{{Guid.NewGuid()}}}","CreatedUtc":"2026-01-01T00:00:00Z","Sample":{{{sampleJson}}},"Status":3,"Review":{"Operator":"reviewer","Evidence":"checked","ReviewedUtc":"2026-01-01T00:00:00Z"}}""";
        File.WriteAllText(PathName, $$"""{"Version":3,"Samples":[{{item}}]}""");
        Assert.Throws<InvalidDataException>(() => NewQueue());
    }

    [Fact]
    public void LoadsVersionTwoStatusAndMigratesOnNextWrite()
    {
        Directory.CreateDirectory(_directory);
        var sampleJson = System.Text.Json.JsonSerializer.Serialize(Sample);
        var item = $$"""{"Id":"{{Guid.NewGuid()}}","CreatedUtc":"2026-01-01T00:00:00Z","Sample":{{sampleJson}},"Status":2}""";
        File.WriteAllText(PathName, $$"""{"Version":2,"Samples":[{{item}}]}""");
        var queue = NewQueue();
        var loaded = Assert.Single(queue.Samples);
        Assert.Equal(DispatchStatus.Unknown, loaded.Status);
        queue.RecordReview(loaded.Id, ReviewOutcome.RecordNotFound, "reviewer", "checked");
        Assert.Equal(DispatchStatus.Reviewed, Assert.Single(NewQueue().Samples).Status);
    }

    [Fact]
    public void MigratesVersionFiveLimitsAndSamplesWhenRecordingRunId()
    {
        Directory.CreateDirectory(_directory);
        var id = Guid.NewGuid();
        var runId = Guid.NewGuid();
        var sampleJson = System.Text.Json.JsonSerializer.Serialize(Sample with { InjectionVolumeUl = 5m });
        File.WriteAllText(PathName,
            $$$"""{"Version":5,"Samples":[{"Id":"{{{id}}}","CreatedUtc":"2026-01-01T00:00:00Z","Sample":{{{sampleJson}}},"Status":0}],"Limits":{"MaxBatchSize":2,"MaxInjectionVolumeUl":5}}""");
        var queue = NewQueue();
        queue.BeginDispatch(id);
        queue.MarkAccepted(id, runId);
        var reloaded = NewQueue();
        Assert.Equal(new LocalSampleLimits(2, 5m), reloaded.GetLimits());
        Assert.Equal(runId, Assert.Single(reloaded.Samples).RemoteRunId);
    }

    [Fact]
    public void VersionSixQueueMigratesWithoutInventingCdsDetails()
    {
        Directory.CreateDirectory(_directory);
        var id = Guid.NewGuid();
        var sampleJson = System.Text.Json.JsonSerializer.Serialize(Sample);
        File.WriteAllText(PathName,
            $$$"""{"Version":6,"Samples":[{"Id":"{{{id}}}","CreatedUtc":"2026-01-01T00:00:00Z","Sample":{{{sampleJson}}},"Status":0}],"Limits":{"MaxBatchSize":null,"MaxInjectionVolumeUl":null}}""");
        var queue = NewQueue();
        Assert.Null(Assert.Single(queue.Samples).CdsDetails);
        var details = new CdsDispatchDetails("instrument", "project", "source", null, "filename");
        queue.BeginDispatch(id, Sample, details);
        Assert.Equal(details, Assert.Single(NewQueue().Samples).CdsDetails);
        using var document = System.Text.Json.JsonDocument.Parse(File.ReadAllText(PathName));
        Assert.Equal(14, document.RootElement.GetProperty("Version").GetInt32());
    }

    [Fact]
    public async Task EmptyRunIdStaysUnknownAndCannotBeRetried()
    {
        var queue = NewQueue();
        var item = queue.Add(Sample);
        var dispatcher = new SampleDispatcher(queue, new FakeAdapter((_, _) =>
            Task.FromResult(new SubmissionReceipt(Guid.Empty))));
        await Assert.ThrowsAsync<InvalidOperationException>(() => dispatcher.DispatchAsync(item.Id, CancellationToken.None));
        var saved = Assert.Single(NewQueue().Samples);
        Assert.Equal(DispatchStatus.Unknown, saved.Status);
        Assert.Null(saved.RemoteRunId);
    }

    [Fact]
    public async Task FailureToPersistRunIdReportsItAndLeavesClaimBlocked()
    {
        var queue = NewQueue();
        var item = queue.Add(Sample);
        var runId = Guid.NewGuid();
        FileStream? held = null;
        var dispatcher = new SampleDispatcher(queue, new FakeAdapter((_, _) =>
        {
            held = new FileStream(PathName + ".lock", FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            return Task.FromResult(new SubmissionReceipt(runId));
        }));
        try
        {
            var failure = await Assert.ThrowsAsync<InvalidOperationException>(() => dispatcher.DispatchAsync(item.Id, CancellationToken.None));
            Assert.Contains(runId.ToString(), failure.Message);
        }
        finally
        {
            held?.Dispose();
        }
        Assert.Equal(DispatchStatus.Dispatching, Assert.Single(NewQueue().Samples).Status);
        Assert.Throws<InvalidOperationException>(() => NewQueue().BeginDispatch(item.Id));
    }

    [Fact]
    public void RejectsAcceptedRecordsWithoutValidRunId()
    {
        var queue = NewQueue();
        var item = queue.Add(Sample);
        queue.BeginDispatch(item.Id);
        Assert.Throws<ArgumentException>(() => queue.MarkAccepted(item.Id, Guid.Empty));
        Assert.Equal(DispatchStatus.Dispatching, Assert.Single(NewQueue().Samples).Status);
        var sampleJson = System.Text.Json.JsonSerializer.Serialize(Sample);
        var limitsJson = """{"MaxBatchSize":null,"MaxInjectionVolumeUl":null}""";
        File.WriteAllText(PathName,
            $$"""{"Version":6,"Samples":[{"Id":"{{Guid.NewGuid()}}","CreatedUtc":"2026-01-01T00:00:00Z","Sample":{{sampleJson}},"Status":4,"RemoteRunId":null}],"Limits":{{limitsJson}}}""");
        Assert.Throws<InvalidDataException>(() => NewQueue());
    }

    private sealed class FakeAdapter(Func<SampleRequest, CancellationToken, Task<SubmissionReceipt>> submit) : ISampleAcquisitionAdapter
    {
        public Task<SubmissionReceipt> SubmitAsync(SampleRequest sample, CancellationToken cancellationToken) => submit(sample, cancellationToken);
    }

    public void Dispose()
    {
        if (File.Exists(PathName)) File.Delete(PathName);
        if (File.Exists(PathName + ".lock")) File.Delete(PathName + ".lock");
        if (Directory.Exists(_directory)) Directory.Delete(_directory);
    }
}
