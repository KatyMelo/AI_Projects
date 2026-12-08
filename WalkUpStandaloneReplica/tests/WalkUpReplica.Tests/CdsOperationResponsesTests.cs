using WalkUpReplica.Core;

namespace WalkUpReplica.Tests;

public sealed class CdsOperationResponsesTests
{
    [Fact]
    public void StatusAcceptsNoEventOrCompleteObservedEvent()
    {
        var empty = CdsStatusSnapshot.FromResponse(new CdsBridgeResponse { Ok = true, InstrumentState = "Idle" });
        Assert.Null(empty.LastRunId);
        var id = Guid.NewGuid();
        var snapshot = CdsStatusSnapshot.FromResponse(new CdsBridgeResponse
        {
            Ok = true, InstrumentState = "Run", LastRunId = id,
            LastRunStatus = "Acquiring", LastRunChangeUtc = "2026-12-07T03:00:00.0000000Z",
            LastRunSampleName = "sample", LastRunLocation = "A1", LastRunResultFilePath = @"C:\Results\sample.d",
            LastRunCreatedResultPaths = [@"C:\Results\one.d", @"C:\Results\two.d"]
        });
        Assert.Equal(id, snapshot.LastRunId);
        Assert.Equal("Acquiring", snapshot.LastRunStatus);
        Assert.Equal("sample", snapshot.LastRunSampleName);
        Assert.Equal("A1", snapshot.LastRunLocation);
        Assert.Equal(@"C:\Results\sample.d", snapshot.LastRunResultFilePath);
        Assert.Equal(new[] { @"C:\Results\one.d", @"C:\Results\two.d" }, snapshot.LastRunCreatedResultPaths);
        Assert.Equal(TimeSpan.Zero, snapshot.LastRunChangeUtc!.Value.Offset);
        var queue = CdsStatusSnapshot.FromResponse(new CdsBridgeResponse
        {
            Ok = true, InstrumentState = "Idle", LastQueueStatus = "Paused",
            LastQueueStatusUtc = "2026-12-07T03:00:00.0000000Z", LastQueueChangeAction = "Add",
            LastQueueChangeCount = 2, LastQueueChangeUtc = "2026-12-07T03:00:01.0000000Z"
        });
        Assert.Equal("Paused", queue.LastQueueStatus);
        Assert.Equal(TimeSpan.Zero, queue.LastQueueStatusUtc!.Value.Offset);
        Assert.Equal("Add", queue.LastQueueChangeAction);
        Assert.Equal(2, queue.LastQueueChangeCount);
        queue = CdsStatusSnapshot.FromResponse(new CdsBridgeResponse
        {
            Ok = true, InstrumentState = "Idle", LastQueueChangeAction = "Move",
            LastQueueChangeUtc = "2026-12-07T03:00:01.0000000Z"
        });
        Assert.Null(queue.LastQueueChangeCount);
    }

    [Fact]
    public void StatusRejectsIncompleteOrUntrustedEvent()
    {
        Assert.Throws<InvalidDataException>(() => CdsStatusSnapshot.FromResponse(new CdsBridgeResponse { InstrumentState = "Idle" }));
        Assert.Throws<InvalidDataException>(() => CdsStatusSnapshot.FromResponse(new CdsBridgeResponse { Ok = true, InstrumentState = "Run", LastRunStatus = "Acquiring" }));
        Assert.Throws<InvalidDataException>(() => CdsStatusSnapshot.FromResponse(new CdsBridgeResponse
            { Ok = true, InstrumentState = "Idle", LastRunResultFilePath = "unexpected" }));
        Assert.Throws<InvalidDataException>(() => CdsStatusSnapshot.FromResponse(new CdsBridgeResponse
            { Ok = true, InstrumentState = "Idle", LastRunCreatedResultPaths = [] }));
        Assert.Throws<InvalidDataException>(() => CdsStatusSnapshot.FromResponse(new CdsBridgeResponse
        {
            Ok = true, InstrumentState = "Run", LastRunId = Guid.NewGuid(), LastRunStatus = "Acquiring",
            LastRunChangeUtc = "2026-12-07T03:00:00Z", LastRunResultFilePath = new string('x', 4097)
        }));
        Assert.Throws<InvalidDataException>(() => CdsStatusSnapshot.FromResponse(new CdsBridgeResponse
        {
            Ok = true, InstrumentState = "Run", LastRunId = Guid.NewGuid(), LastRunStatus = "Acquiring",
            LastRunChangeUtc = "2026-12-07T03:00:00Z", LastRunResultFilePath = "abc",
            LastRunCreatedResultPaths = [new string('x', 4094)]
        }));
        Assert.Throws<InvalidDataException>(() => CdsStatusSnapshot.FromResponse(new CdsBridgeResponse
        {
            Ok = true, InstrumentState = "Run", LastRunId = Guid.NewGuid(), LastRunStatus = "Acquiring", LastRunChangeUtc = "bad"
        }));
        Assert.Throws<InvalidDataException>(() => CdsStatusSnapshot.FromResponse(new CdsBridgeResponse
        {
            Ok = true, InstrumentState = "Idle", LastQueueStatus = "Paused"
        }));
        Assert.Throws<InvalidDataException>(() => CdsStatusSnapshot.FromResponse(new CdsBridgeResponse
        {
            Ok = true, InstrumentState = "Idle", LastQueueStatusUtc = "2026-12-07T03:00:00.0000000Z"
        }));
        Assert.Throws<InvalidDataException>(() => CdsStatusSnapshot.FromResponse(new CdsBridgeResponse
        {
            Ok = true, InstrumentState = "Idle", LastQueueChangeAction = "Add", LastQueueChangeCount = 1
        }));
        Assert.Throws<InvalidDataException>(() => CdsStatusSnapshot.FromResponse(new CdsBridgeResponse
        {
            Ok = true, InstrumentState = "Idle", LastQueueChangeAction = "Add",
            LastQueueChangeCount = -1, LastQueueChangeUtc = "2026-12-07T03:00:00.0000000Z"
        }));
    }

    [Fact]
    public void EventAssociationRequiresMatchingRunInstrumentAndProject()
    {
        var id = Guid.NewGuid();
        var status = CdsStatusSnapshot.FromResponse(new CdsBridgeResponse
        {
            Ok = true, InstrumentState = "Run", LastRunId = id,
            LastRunStatus = "Acquiring", LastRunChangeUtc = "2026-12-07T03:00:00.0000000Z"
        });
        var sample = new QueuedSample(Guid.NewGuid(), DateTimeOffset.UtcNow,
            new SampleRequest("sample", "operator", "A1", "method", "results", null, ""),
            DispatchStatus.Accepted, RemoteRunId: id,
            CdsDetails: new CdsDispatchDetails("instrument", "project", "source", null, "result"));
        Assert.Equal("Acquiring", status.FindEventForSample(sample, "instrument", "project")?.Status);
        Assert.Null(status.FindEventForSample(sample, "other", "project"));
        Assert.Null(status.FindEventForSample(sample, "instrument", "other"));
        Assert.Null(status.FindEventForSample(sample with { RemoteRunId = Guid.NewGuid() }, "instrument", "project"));
        Assert.Null(status.FindEventForSample(sample with { CdsDetails = null }, "instrument", "project"));
        Assert.Null(status.FindEventForSample(sample with { RemoteRunId = null }, "instrument", "project"));
        var noEvent = CdsStatusSnapshot.FromResponse(new CdsBridgeResponse { Ok = true, InstrumentState = "Idle" });
        Assert.Null(noEvent.FindEventForSample(sample, "instrument", "project"));
    }

    [Fact]
    public void HistoryAssociatesLatestMatchingEventEvenWhenAnotherRunChangedLater()
    {
        var id = Guid.NewGuid();
        var other = Guid.NewGuid();
        var sample = new QueuedSample(Guid.NewGuid(), DateTimeOffset.UtcNow,
            new SampleRequest("sample", "operator", "A1", "method", "results", null, ""),
            DispatchStatus.Accepted, RemoteRunId: id,
            CdsDetails: new CdsDispatchDetails("instrument", "project", "source", null, "result"));
        var response = new CdsBridgeResponse
        {
            Ok = true, InstrumentState = "Run", LastRunId = other, LastRunStatus = "Acquiring",
            LastRunChangeUtc = "2026-12-07T03:00:03Z",
            RecentRunEvents =
            [
                new CdsBridgeRunEvent { RunId = id, Status = "Queued", ReceivedUtc = "2026-12-07T03:00:00Z" },
                new CdsBridgeRunEvent { RunId = id, Status = "Acquiring", ReceivedUtc = "2026-12-07T03:00:02Z" },
                new CdsBridgeRunEvent { RunId = other, Status = "Acquiring", ReceivedUtc = "2026-12-07T03:00:03Z" }
            ]
        };
        var status = CdsStatusSnapshot.FromResponse(response);
        Assert.Equal("Acquiring", status.FindEventForSample(sample, "instrument", "project")?.Status);
        Assert.Equal(3, status.RecentRunEvents!.Count);
        Assert.Null(status.FindEventForSample(sample, "other", "project"));
        response.RecentRunEvents = [];
        Assert.Throws<InvalidDataException>(() => CdsStatusSnapshot.FromResponse(response));
        response.RecentRunEvents = [new CdsBridgeRunEvent { RunId = id, Status = "Acquiring", ReceivedUtc = "bad" }];
        Assert.Throws<InvalidDataException>(() => CdsStatusSnapshot.FromResponse(response));
        response.RecentRunEvents = Enumerable.Repeat(
            new CdsBridgeRunEvent { RunId = other, Status = "Acquiring", ReceivedUtc = "2026-12-07T03:00:03Z" }, 21).ToArray();
        Assert.Throws<InvalidDataException>(() => CdsStatusSnapshot.FromResponse(response));
    }

    [Fact]
    public void EventDetailsAreIndependentBoundedAndCompatibleWithOlderBridges()
    {
        var id = Guid.NewGuid();
        var firstPaths = new string?[] { "earlier.d" };
        var response = new CdsBridgeResponse
        {
            Ok = true, InstrumentState = "Run", LastRunId = id, LastRunStatus = "Acquiring",
            LastRunChangeUtc = "2026-12-07T03:00:01Z",
            RecentRunEvents =
            [
                new CdsBridgeRunEvent { RunId = id, Status = "Queued", ReceivedUtc = "2026-12-07T03:00:00Z",
                    DetailsObserved = true, SampleName = "earlier", CreatedResultPaths = firstPaths },
                new CdsBridgeRunEvent { RunId = id, Status = "Acquiring", ReceivedUtc = "2026-12-07T03:00:01Z",
                    DetailsObserved = true }
            ]
        };
        var snapshot = CdsStatusSnapshot.FromResponse(response);
        firstPaths[0] = "changed";
        Assert.Equal("earlier.d", snapshot.RecentRunEvents![0].CreatedResultPaths![0]);
        Assert.Null(snapshot.RecentRunEvents[1].SampleName);
        response.RecentRunEvents[0].SampleName = new string('x', 257);
        Assert.Throws<InvalidDataException>(() => CdsStatusSnapshot.FromResponse(response));
        response.RecentRunEvents[0].SampleName = "earlier";
        response.RecentRunEvents[0].DetailsObserved = null;
        Assert.Throws<InvalidDataException>(() => CdsStatusSnapshot.FromResponse(response));
        response.RecentRunEvents[0].SampleName = null;
        response.RecentRunEvents[0].CreatedResultPaths = null;
        Assert.Null(CdsStatusSnapshot.FromResponse(response).RecentRunEvents![0].DetailsObserved);
        response.LastRunSampleName = "mismatch";
        Assert.Throws<InvalidDataException>(() => CdsStatusSnapshot.FromResponse(response));
    }

    [Fact]
    public void AbortReceiptSeparatesAcceptanceFromRejectionAndErrors()
    {
        var response = new CdsBridgeResponse { Ok = true, AbortResultCode = "OK", AbortHasErrors = false, RunId = Guid.NewGuid() };
        Assert.True(CdsAbortReceipt.FromResponse(response).Accepted);
        response.AbortHasErrors = true;
        Assert.False(CdsAbortReceipt.FromResponse(response).Accepted);
        response.AbortHasErrors = false;
        response.AbortResultCode = "MissingPermission";
        Assert.False(CdsAbortReceipt.FromResponse(response).Accepted);
        response.AbortResultCode = "OK";
        response.AbortHasErrors = null;
        Assert.Throws<InvalidDataException>(() => CdsAbortReceipt.FromResponse(response));
        response.AbortHasErrors = false;
        response.RunId = Guid.Empty;
        Assert.Throws<InvalidDataException>(() => CdsAbortReceipt.FromResponse(response));
    }
}
