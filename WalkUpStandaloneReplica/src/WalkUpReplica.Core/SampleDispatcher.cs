using System.Text.Json;

namespace WalkUpReplica.Core;

public interface ISampleAcquisitionAdapter
{
    // Return only after validating the native response and any reported submission errors.
    Task<SubmissionReceipt> SubmitAsync(SampleRequest sample, CancellationToken cancellationToken);
}

public sealed record SubmissionReceipt(Guid RunId);

public sealed class SampleDispatcher(SampleQueue queue, ISampleAcquisitionAdapter adapter)
{
    public async Task DispatchAsync(Guid id, CancellationToken cancellationToken)
        => await DispatchCoreAsync(() => queue.BeginDispatch(id), id, cancellationToken).ConfigureAwait(false);

    public async Task DispatchAsync(Guid id, SampleRequest expectedSample, CdsDispatchDetails details, CancellationToken cancellationToken)
        => await DispatchCoreAsync(() => queue.BeginDispatch(id, expectedSample, details), id, cancellationToken).ConfigureAwait(false);

    private async Task DispatchCoreAsync(Func<QueuedSample> beginDispatch, Guid id, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var sample = beginDispatch();
        SubmissionReceipt receipt;
        try
        {
            receipt = await adapter.SubmitAsync(sample.Sample, cancellationToken).ConfigureAwait(false);
            if (receipt is null || receipt.RunId == Guid.Empty)
                throw new InvalidOperationException("适配器未返回有效的运行 ID；必须核对 CDS。");
        }
        catch (Exception failure)
        {
            try
            {
                queue.MarkUnknown(id, (failure as CdsBridgeException)?.ReportedRunId);
            }
            catch (Exception persistenceFailure)
            {
                throw new AggregateException("提交失败且无法记录未知状态；必须核对 CDS。", failure, persistenceFailure);
            }
            throw;
        }
        try
        {
            queue.MarkAccepted(id, receipt.RunId);
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException or InvalidOperationException or JsonException)
        {
            throw new InvalidOperationException($"适配器返回运行 ID {receipt.RunId}，但无法保存；请勿重试并核对 CDS。", failure);
        }
    }
}
