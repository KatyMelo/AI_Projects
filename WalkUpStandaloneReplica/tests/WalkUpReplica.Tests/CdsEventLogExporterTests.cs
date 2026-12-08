using System.Text.Json;
using WalkUpReplica.Core;

namespace WalkUpReplica.Tests;

public sealed class CdsEventLogExporterTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"walkup-events-{Guid.NewGuid():N}");

    [Fact]
    public void ExportsBoundedSnapshotWithoutConnectionCredentials()
    {
        Directory.CreateDirectory(_directory);
        var id = Guid.NewGuid();
        var snapshot = CdsStatusSnapshot.FromResponse(new CdsBridgeResponse
        {
            Ok = true, InstrumentState = "Run", LastRunId = id, LastRunStatus = "Acquiring",
            LastRunChangeUtc = "2026-12-07T03:00:00Z", LastRunSampleName = "sample",
            LastRunResultFilePath = @"C:\results\one.d",
            LastRunCreatedResultPaths = [@"C:\results\one.d", null],
            RecentRunEvents =
            [
                new CdsBridgeRunEvent { RunId = Guid.NewGuid(), Status = "Queued", ReceivedUtc = "2026-12-07T02:00:00Z",
                    DetailsObserved = true, SampleName = "earlier", ResultFilePath = @"C:\results\earlier.d" },
                new CdsBridgeRunEvent { RunId = id, Status = "Acquiring", ReceivedUtc = "2026-12-07T03:00:00Z",
                    DetailsObserved = true, SampleName = "sample", ResultFilePath = @"C:\results\one.d",
                    CreatedResultPaths = [@"C:\results\one.d", null] }
            ]
        });
        var path = Path.Combine(_directory, "events.json");
        CdsEventLogExporter.WriteNew(path, snapshot, "instrument", "project",
            DateTimeOffset.Parse("2026-12-07T04:00:00Z"));
        using var json = JsonDocument.Parse(File.ReadAllText(path));
        var root = json.RootElement;
        Assert.Equal(2, root.GetProperty("FormatVersion").GetInt32());
        Assert.Equal("instrument", root.GetProperty("InstrumentId").GetString());
        Assert.Equal("project", root.GetProperty("ProjectId").GetString());
        Assert.Equal("earlier", root.GetProperty("Events")[0].GetProperty("SampleName").GetString());
        Assert.Equal(@"C:\results\earlier.d", root.GetProperty("Events")[0].GetProperty("ResultFilePath").GetString());
        Assert.Equal(id, root.GetProperty("Events")[1].GetProperty("RunId").GetGuid());
        Assert.Equal("sample", root.GetProperty("LatestEventDetails").GetProperty("SampleName").GetString());
        Assert.Equal(2, root.GetProperty("LatestEventDetails").GetProperty("CreatedResultPaths").GetArrayLength());
        Assert.False(root.TryGetProperty("Password", out _));
        Assert.False(root.TryGetProperty("ConnectionString", out _));
        Assert.Equal("2026-12-07T04:00:00+00:00", root.GetProperty("SnapshotReceivedUtc").GetString());
    }

    [Fact]
    public void RefusesUnknownHistoryAndNeverOverwritesAnExistingFile()
    {
        Directory.CreateDirectory(_directory);
        var path = Path.Combine(_directory, "events.json");
        File.WriteAllText(path, "existing");
        var empty = CdsStatusSnapshot.FromResponse(new CdsBridgeResponse
            { Ok = true, InstrumentState = "Idle", RecentRunEvents = [] });
        Assert.Throws<IOException>(() => CdsEventLogExporter.WriteNew(path, empty, "i", "p", DateTimeOffset.UtcNow));
        Assert.Equal("existing", File.ReadAllText(path));
        Assert.Empty(Directory.GetFiles(_directory, ".walkup-events-*.tmp"));
        var unknown = CdsStatusSnapshot.FromResponse(new CdsBridgeResponse { Ok = true, InstrumentState = "Idle" });
        Assert.Throws<InvalidOperationException>(() => CdsEventLogExporter.WriteNew(
            Path.Combine(_directory, "unknown.json"), unknown, "i", "p", DateTimeOffset.UtcNow));
        Assert.False(File.Exists(Path.Combine(_directory, "unknown.json")));
    }

    public void Dispose()
    {
        if (!Directory.Exists(_directory)) return;
        foreach (var file in Directory.GetFiles(_directory)) File.Delete(file);
        Directory.Delete(_directory);
    }
}
