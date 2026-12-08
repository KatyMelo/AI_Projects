using System.Text.Json;

namespace WalkUpReplica.Core;

internal static class AtomicJsonFile
{
    internal static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    internal static void Save<T>(string path, T document)
    {
        var directory = Path.GetDirectoryName(Path.GetFullPath(path))
            ?? throw new InvalidOperationException("无法确定数据目录。");
        Directory.CreateDirectory(directory);
        var temporaryPath = Path.Combine(directory, $".data-{Guid.NewGuid():N}.tmp");
        try
        {
            using (var stream = new FileStream(temporaryPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(stream, document, Options);
                stream.Flush(flushToDisk: true);
            }
            File.Move(temporaryPath, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporaryPath))
            {
                File.Delete(temporaryPath);
            }
        }
    }
}
