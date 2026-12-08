using System.Globalization;

namespace WalkUpReplica.Core;

public sealed record CdsStatusSnapshot(string InstrumentState, Guid? LastRunId,
    string? LastRunStatus, DateTimeOffset? LastRunChangeUtc,
    string? LastQueueStatus = null, DateTimeOffset? LastQueueStatusUtc = null,
    string? LastQueueChangeAction = null, int? LastQueueChangeCount = null, DateTimeOffset? LastQueueChangeUtc = null,
    IReadOnlyList<CdsObservedRunEvent>? RecentRunEvents = null,
    string? LastRunSampleName = null, string? LastRunLocation = null, string? LastRunResultFilePath = null,
    IReadOnlyList<string?>? LastRunCreatedResultPaths = null)
{
    public CdsObservedRunEvent? FindEventForSample(QueuedSample? sample, string? instrumentId, string? projectId)
    {
        if (sample?.RemoteRunId is not Guid id || id == Guid.Empty || sample.CdsDetails is not { } details ||
            string.IsNullOrWhiteSpace(instrumentId) || string.IsNullOrWhiteSpace(projectId) ||
            !string.Equals(details.InstrumentId, instrumentId, StringComparison.Ordinal) ||
            !string.Equals(details.ProjectId, projectId, StringComparison.Ordinal))
            return null;
        if (RecentRunEvents is not null)
            return RecentRunEvents.LastOrDefault(item => item.RunId == id);
        if (LastRunId != id || string.IsNullOrWhiteSpace(LastRunStatus) || LastRunChangeUtc is null)
            return null;
        return new CdsObservedRunEvent(id, LastRunStatus, LastRunChangeUtc.Value);
    }

    public static CdsStatusSnapshot FromResponse(CdsBridgeResponse response)
    {
        ArgumentNullException.ThrowIfNull(response);
        if (!response.Ok || string.IsNullOrWhiteSpace(response.InstrumentState))
            throw new InvalidDataException("CDS 状态响应缺少仪器状态。");
        DateTimeOffset? queueObserved = null;
        if (response.LastQueueStatus is null)
        {
            if (response.LastQueueStatusUtc is not null)
                throw new InvalidDataException("CDS 队列状态事件不完整。");
        }
        else
        {
            if (string.IsNullOrWhiteSpace(response.LastQueueStatus) ||
                response.LastQueueStatusUtc is null || !response.LastQueueStatusUtc.EndsWith("Z", StringComparison.Ordinal) ||
                !DateTimeOffset.TryParse(response.LastQueueStatusUtc, CultureInfo.InvariantCulture,
                    DateTimeStyles.RoundtripKind, out var queueTime) || queueTime.Offset != TimeSpan.Zero)
                throw new InvalidDataException("CDS 队列状态事件无效。");
            queueObserved = queueTime;
        }
        DateTimeOffset? changeObserved = null;
        if (response.LastQueueChangeAction is null)
        {
            if (response.LastQueueChangeCount is not null || response.LastQueueChangeUtc is not null)
                throw new InvalidDataException("CDS 队列变更事件不完整。");
        }
        else
        {
            if (string.IsNullOrWhiteSpace(response.LastQueueChangeAction) ||
                response.LastQueueChangeCount is < 0 or > 100000 ||
                response.LastQueueChangeUtc is null || !response.LastQueueChangeUtc.EndsWith("Z", StringComparison.Ordinal) ||
                !DateTimeOffset.TryParse(response.LastQueueChangeUtc, CultureInfo.InvariantCulture,
                    DateTimeStyles.RoundtripKind, out var changeTime) || changeTime.Offset != TimeSpan.Zero)
                throw new InvalidDataException("CDS 队列变更事件无效。");
            changeObserved = changeTime;
        }
        DateTimeOffset? runObserved = null;
        if (response.LastRunId is null)
        {
            if (response.LastRunStatus is not null || response.LastRunChangeUtc is not null ||
                response.LastRunSampleName is not null || response.LastRunLocation is not null ||
                response.LastRunResultFilePath is not null || response.LastRunCreatedResultPaths is not null)
                throw new InvalidDataException("CDS 状态响应中的运行事件不完整。");
        }
        else
        {
            if (response.LastRunId == Guid.Empty || string.IsNullOrWhiteSpace(response.LastRunStatus) ||
                response.LastRunChangeUtc is null || !response.LastRunChangeUtc.EndsWith("Z", StringComparison.Ordinal) ||
                !DateTimeOffset.TryParse(response.LastRunChangeUtc, CultureInfo.InvariantCulture,
                    DateTimeStyles.RoundtripKind, out var observed) || observed.Offset != TimeSpan.Zero)
                throw new InvalidDataException("CDS 状态响应中的运行事件无效。");
            runObserved = observed;
        }
        ValidateRunDetails(response.LastRunSampleName, response.LastRunLocation,
            response.LastRunResultFilePath, response.LastRunCreatedResultPaths);
        IReadOnlyList<CdsObservedRunEvent>? history = null;
        if (response.RecentRunEvents is { } events)
        {
            if (events.Length > 20) throw new InvalidDataException("CDS 运行事件历史过长。");
            var parsed = new List<CdsObservedRunEvent>(events.Length);
            foreach (var item in events)
            {
                if (item is null || item.RunId is not Guid eventId || eventId == Guid.Empty ||
                    string.IsNullOrWhiteSpace(item.Status) || item.Status.Length > 256 ||
                    item.ReceivedUtc is null || !item.ReceivedUtc.EndsWith("Z", StringComparison.Ordinal) ||
                    !DateTimeOffset.TryParse(item.ReceivedUtc, CultureInfo.InvariantCulture,
                        DateTimeStyles.RoundtripKind, out var eventTime) || eventTime.Offset != TimeSpan.Zero)
                    throw new InvalidDataException("CDS 运行事件历史包含无效数据。");
                ValidateRunDetails(item.SampleName, item.Location, item.ResultFilePath, item.CreatedResultPaths);
                if (item.DetailsObserved != true && (item.SampleName is not null || item.Location is not null ||
                    item.ResultFilePath is not null || item.CreatedResultPaths is not null))
                    throw new InvalidDataException("CDS 运行事件历史的详情标记无效。");
                parsed.Add(new CdsObservedRunEvent(eventId, item.Status, eventTime, item.DetailsObserved,
                    item.SampleName, item.Location, item.ResultFilePath,
                    item.CreatedResultPaths is null ? null : Array.AsReadOnly(item.CreatedResultPaths.ToArray())));
            }
            if (parsed.Count == 0 ? response.LastRunId is not null :
                parsed[^1].RunId != response.LastRunId || parsed[^1].Status != response.LastRunStatus ||
                parsed[^1].ReceivedUtc != runObserved)
                throw new InvalidDataException("CDS 最近运行事件与事件历史不一致。");
            if (parsed.Count > 0 && parsed[^1].DetailsObserved == true &&
                (parsed[^1].SampleName != response.LastRunSampleName || parsed[^1].Location != response.LastRunLocation ||
                 parsed[^1].ResultFilePath != response.LastRunResultFilePath ||
                 !PathsEqual(parsed[^1].CreatedResultPaths, response.LastRunCreatedResultPaths)))
                throw new InvalidDataException("CDS 最近运行事件详情与事件历史不一致。");
            history = parsed.AsReadOnly();
        }
        return new(response.InstrumentState, response.LastRunId, response.LastRunStatus, runObserved,
            response.LastQueueStatus, queueObserved, response.LastQueueChangeAction, response.LastQueueChangeCount, changeObserved,
            history, response.LastRunSampleName, response.LastRunLocation, response.LastRunResultFilePath,
            response.LastRunCreatedResultPaths is null ? null : Array.AsReadOnly(response.LastRunCreatedResultPaths.ToArray()));
    }

    internal static void ValidateRunDetails(string? name, string? location, string? resultPath,
        IReadOnlyList<string?>? createdPaths)
    {
        if (name?.Length > 256 || location?.Length > 256 || createdPaths?.Count > 20 ||
            (resultPath?.Length ?? 0L) + (createdPaths?.Sum(path => (long)(path?.Length ?? 0)) ?? 0L) > 4096)
            throw new InvalidDataException("CDS 运行事件的样品或路径信息过长。");
    }

    internal static bool PathsEqual(IReadOnlyList<string?>? left, IReadOnlyList<string?>? right) =>
        left is null ? right is null : right is not null && left.SequenceEqual(right);
}

public sealed record CdsObservedRunEvent(Guid RunId, string Status, DateTimeOffset ReceivedUtc,
    bool? DetailsObserved = null, string? SampleName = null, string? Location = null, string? ResultFilePath = null,
    IReadOnlyList<string?>? CreatedResultPaths = null);

public sealed record CdsAbortReceipt(string ResultCode, Guid? RunId, bool HasErrors)
{
    public bool Accepted => ResultCode == "OK" && !HasErrors;

    public static CdsAbortReceipt FromResponse(CdsBridgeResponse response)
    {
        ArgumentNullException.ThrowIfNull(response);
        if (!response.Ok || string.IsNullOrWhiteSpace(response.AbortResultCode) || response.AbortHasErrors is null ||
            response.RunId == Guid.Empty)
            throw new InvalidDataException("CDS 停止响应不完整；必须核对当前运行。");
        return new(response.AbortResultCode, response.RunId, response.AbortHasErrors.Value);
    }
}
