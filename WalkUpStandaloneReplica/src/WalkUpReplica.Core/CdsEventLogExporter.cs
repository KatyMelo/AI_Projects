using System.Text.Json;

namespace WalkUpReplica.Core;

public static class CdsEventLogExporter
{
    public static void WriteNew(string path, CdsStatusSnapshot snapshot, string instrumentId, string projectId,
        DateTimeOffset snapshotReceivedUtc)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        if (string.IsNullOrWhiteSpace(path) || string.IsNullOrWhiteSpace(instrumentId) || string.IsNullOrWhiteSpace(projectId))
            throw new ArgumentException("导出路径、仪器 ID 和项目 ID 均为必填。");
        if (snapshot.RecentRunEvents is null)
            throw new InvalidOperationException("桥接未提供事件历史，不能导出。");
        if (snapshot.RecentRunEvents.Count > 20 || snapshot.RecentRunEvents.Any(item =>
                item is null || item.RunId == Guid.Empty || string.IsNullOrWhiteSpace(item.Status) ||
                item.Status.Length > 256 || item.ReceivedUtc.Offset != TimeSpan.Zero ||
                (item.DetailsObserved != true && (item.SampleName is not null || item.Location is not null ||
                    item.ResultFilePath is not null || item.CreatedResultPaths is not null))) ||
            (snapshot.RecentRunEvents.Count == 0 ? snapshot.LastRunId is not null :
                snapshot.RecentRunEvents[^1].RunId != snapshot.LastRunId ||
                snapshot.RecentRunEvents[^1].Status != snapshot.LastRunStatus ||
                snapshot.RecentRunEvents[^1].ReceivedUtc != snapshot.LastRunChangeUtc) ||
            snapshot.LastRunSampleName?.Length > 256 || snapshot.LastRunLocation?.Length > 256 ||
            snapshot.LastRunCreatedResultPaths?.Count > 20 ||
            (snapshot.LastRunResultFilePath?.Length ?? 0L) +
                (snapshot.LastRunCreatedResultPaths?.Sum(path => (long)(path?.Length ?? 0)) ?? 0L) > 4096 ||
            (snapshot.LastRunId is null && (snapshot.LastRunSampleName is not null || snapshot.LastRunLocation is not null ||
                snapshot.LastRunResultFilePath is not null || snapshot.LastRunCreatedResultPaths is not null)))
            throw new InvalidDataException("运行事件历史无效。");
        foreach (var item in snapshot.RecentRunEvents)
            CdsStatusSnapshot.ValidateRunDetails(item.SampleName, item.Location, item.ResultFilePath, item.CreatedResultPaths);
        if (snapshot.RecentRunEvents.Count > 0 && snapshot.RecentRunEvents[^1].DetailsObserved == true &&
            (snapshot.RecentRunEvents[^1].SampleName != snapshot.LastRunSampleName ||
             snapshot.RecentRunEvents[^1].Location != snapshot.LastRunLocation ||
             snapshot.RecentRunEvents[^1].ResultFilePath != snapshot.LastRunResultFilePath ||
             !CdsStatusSnapshot.PathsEqual(snapshot.RecentRunEvents[^1].CreatedResultPaths, snapshot.LastRunCreatedResultPaths)))
            throw new InvalidDataException("最近事件详情与事件历史不一致。");

        var fullPath = Path.GetFullPath(path);
        var directory = Path.GetDirectoryName(fullPath) ?? throw new InvalidOperationException("无法确定导出目录。");
        var temporaryPath = Path.Combine(directory, $".walkup-events-{Guid.NewGuid():N}.tmp");
        var details = snapshot.LastRunId is Guid id
            ? new LastEventDetails(id, snapshot.LastRunSampleName, snapshot.LastRunLocation,
                snapshot.LastRunResultFilePath, snapshot.LastRunCreatedResultPaths)
            : null;
        var document = new EventLogDocument(2, DateTimeOffset.UtcNow, snapshotReceivedUtc.ToUniversalTime(),
            instrumentId, projectId, snapshot.RecentRunEvents, details);
        try
        {
            using (var stream = new FileStream(temporaryPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(stream, document, AtomicJsonFile.Options);
                stream.Flush(flushToDisk: true);
            }
            File.Move(temporaryPath, fullPath, overwrite: false);
        }
        finally
        {
            if (File.Exists(temporaryPath)) File.Delete(temporaryPath);
        }
    }

    private sealed record EventLogDocument(int FormatVersion, DateTimeOffset ExportedUtc, DateTimeOffset SnapshotReceivedUtc,
        string InstrumentId, string ProjectId, IReadOnlyList<CdsObservedRunEvent> Events, LastEventDetails? LatestEventDetails);
    private sealed record LastEventDetails(Guid RunId, string? SampleName, string? Location,
        string? ResultFilePath, IReadOnlyList<string?>? CreatedResultPaths);
}
