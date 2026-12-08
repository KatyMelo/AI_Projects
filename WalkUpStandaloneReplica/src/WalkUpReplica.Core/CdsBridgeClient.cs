using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace WalkUpReplica.Core;

public sealed class CdsBridgeException(string message, Guid? reportedRunId) : InvalidOperationException(message)
{
    public Guid? ReportedRunId { get; } = reportedRunId;
}

public sealed class CdsBridgeClient : IAsyncDisposable
{
    private readonly Process? _process;
    private readonly TextReader _reader;
    private readonly TextWriter _writer;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Task<bool>? _stderrDrain;
    private bool _failed;
    private bool _closed;

    private CdsBridgeClient(Process process) : this(process.StandardOutput, process.StandardInput)
    {
        _process = process;
        _stderrDrain = DrainErrorsAsync(process.StandardError);
    }

    internal CdsBridgeClient(TextReader reader, TextWriter writer)
    {
        _reader = reader;
        _writer = writer;
    }

    public static CdsBridgeClient Start(string executablePath)
    {
        if (!Path.IsPathFullyQualified(executablePath) || !File.Exists(executablePath))
            throw new ArgumentException("必须选择存在的原生桥接程序的绝对路径。", nameof(executablePath));
        var start = new ProcessStartInfo(executablePath)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false),
            StandardOutputEncoding = new UTF8Encoding(false),
            StandardErrorEncoding = new UTF8Encoding(false)
        };
        var process = Process.Start(start) ?? throw new InvalidOperationException("无法启动 CDS 原生桥接程序。");
        return new CdsBridgeClient(process);
    }

    public async Task<CdsBridgeResponse> ExecuteAsync(CdsBridgeRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_closed || _failed) throw new InvalidOperationException("CDS 原生桥接会话已关闭或失效。");
            cancellationToken.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(request.Command)) throw new ArgumentException("桥接命令不能为空。");
            request.RequestId = Guid.NewGuid().ToString("N");
            var line = JsonSerializer.Serialize(request);
            if (line.Length > 65536) throw new ArgumentException("桥接请求过大。");
            try
            {
                await _writer.WriteLineAsync(line).ConfigureAwait(false);
                await _writer.FlushAsync().ConfigureAwait(false);
                var responseLine = await _reader.ReadLineAsync().ConfigureAwait(false);
                if (responseLine is null || responseLine.Length > 1048576)
                    throw new InvalidDataException("原生桥接未返回有效响应。");
                var response = JsonSerializer.Deserialize<CdsBridgeResponse>(responseLine);
                if (response is null || response.RequestId != request.RequestId)
                    throw new InvalidDataException("原生桥接响应与请求不匹配。");
                if (!response.Ok)
                {
                    var reportedRunId = response.RunId is Guid id && id != Guid.Empty ? id : (Guid?)null;
                    throw new CdsBridgeException("原生桥接报告失败：" + (response.Error ?? "没有错误详情")
                        + (reportedRunId is Guid value ? $"；CDS 返回的运行 ID：{value}" : ""), reportedRunId);
                }
                if (request.Command == "close") _closed = true;
                return response;
            }
            catch
            {
                _failed = true;
                throw;
            }
        }
        finally { _gate.Release(); }
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            if (!_closed && !_failed)
                await ExecuteAsync(new CdsBridgeRequest { Command = "close" }).ConfigureAwait(false);
            if (!_failed && _process is not null)
            {
                await _process.WaitForExitAsync().ConfigureAwait(false);
                var hasDiagnostics = _stderrDrain is not null && await _stderrDrain.ConfigureAwait(false);
                if (_process.ExitCode != 0 || hasDiagnostics)
                    throw new InvalidOperationException("原生桥接进程退出异常或输出诊断信息；诊断内容可能含敏感数据，未显示。");
            }
        }
        finally
        {
            _closed = true;
            _writer.Dispose();
            _reader.Dispose();
            _process?.Dispose();
        }
    }

    private static async Task<bool> DrainErrorsAsync(TextReader reader)
    {
        var buffer = new char[1024];
        var hasOutput = false;
        try
        {
            while (await reader.ReadAsync(buffer).ConfigureAwait(false) != 0) hasOutput = true;
        }
        catch (IOException) { return true; }
        catch (ObjectDisposedException) { return true; }
        return hasOutput;
    }
}
