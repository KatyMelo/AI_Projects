namespace WalkUpReplica.Core;

public sealed class CdsBridgeAdapter(CdsBridgeClient bridge, CdsDispatchDetails details) : ISampleAcquisitionAdapter
{
    public async Task<SubmissionReceipt> SubmitAsync(SampleRequest sample, CancellationToken cancellationToken)
    {
        SampleQueue.Validate(sample);
        sample.Workflow?.ValidateInstrument(details.InstrumentId);
        InstrumentScope.ValidateTarget(sample.MethodInstrumentIds, details.InstrumentId);
        var columns = sample.Workflow?.Columns().Where(column => !string.IsNullOrWhiteSpace(column.Value)).ToArray() ?? [];
        if (columns.Length != 0)
        {
            var capabilities = await bridge.ExecuteAsync(new CdsBridgeRequest { Command = "capabilities" }, cancellationToken).ConfigureAwait(false);
            if (capabilities.SupportsCustomTextParameter != true)
                throw new InvalidOperationException("原生桥接未确认支持文本自定义参数，拒绝提交。");
            if (columns.Length > 1 && capabilities.SupportsMultipleCustomTextParameters != true)
                throw new InvalidOperationException("原生桥接未确认支持多个文本自定义参数，拒绝提交。");
        }
        var response = await bridge.ExecuteAsync(new CdsBridgeRequest
        {
            Command = "submit",
            SampleName = sample.Name,
            SampleLocation = sample.Location,
            AcquisitionMethod = sample.AcquisitionMethod,
            ResultPath = sample.ResultPath,
            ResultFilename = details.ResultFilename,
            Description = sample.Description,
            CustomColumnName = columns.FirstOrDefault()?.ColumnName,
            CustomColumnValue = columns.FirstOrDefault()?.Value,
            AdditionalCustomParameters = columns.Length > 1 ? columns.Skip(1).Select(column =>
                new CdsCustomParameter { Name = column.ColumnName, Value = column.Value }).ToArray() : null,
            InjectionVolumeUl = (double?)sample.InjectionVolumeUl,
            SourceId = details.SourceId,
            DeviceId = details.DeviceId
        }, cancellationToken).ConfigureAwait(false);
        if (response.RunId is not Guid runId || runId == Guid.Empty)
            throw new InvalidDataException("原生桥接未返回有效运行 ID；必须核对 CDS。");
        return new SubmissionReceipt(runId);
    }
}
