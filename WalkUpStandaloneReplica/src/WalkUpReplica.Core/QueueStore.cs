using System.Text.Json;

namespace WalkUpReplica.Core;

public sealed class QueueStore(string path)
{
    private const int CurrentVersion = 14;
    public IReadOnlyList<QueuedSample> Load() => LoadState().Samples;
    public LocalSampleLimits LoadLimits() => LoadState().Limits;

    private (IReadOnlyList<QueuedSample> Samples, LocalSampleLimits Limits) LoadState()
    {
        if (!File.Exists(path))
        {
            return ([], LocalSampleLimits.None);
        }

        using var stream = File.OpenRead(path);
        using var json = JsonDocument.Parse(stream);
        var document = json.RootElement.Deserialize<QueueDocument>(AtomicJsonFile.Options)
            ?? throw new InvalidDataException("队列文件为空。");
        if (document.Version is not (1 or 2 or 3 or 4 or 5 or 6 or 7 or 8 or 9 or 10 or 11 or 12 or 13 or CurrentVersion) || document.Samples is null
            || (document.Version >= 5 && document.Limits is null))
        {
            throw new InvalidDataException("队列文件版本不受支持或格式无效。");
        }
        if (document.Version >= 9)
        {
            foreach (var item in json.RootElement.GetProperty("Samples").EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.Object &&
                    item.TryGetProperty("Sample", out var sampleJson) && sampleJson.ValueKind == JsonValueKind.Object &&
                    (!sampleJson.TryGetProperty("Workflow", out var workflowJson) ||
                    (workflowJson.ValueKind != JsonValueKind.Null &&
                    (workflowJson.ValueKind != JsonValueKind.Object || !workflowJson.TryGetProperty("InstrumentId", out _)))))
                    throw new InvalidDataException("队列中的工作流缺少仪器范围。");
                if (document.Version >= 10 && item.ValueKind == JsonValueKind.Object &&
                    item.TryGetProperty("Sample", out var currentSample) && currentSample.ValueKind == JsonValueKind.Object &&
                    currentSample.TryGetProperty("Workflow", out var currentWorkflow) &&
                    currentWorkflow.ValueKind == JsonValueKind.Object && !currentWorkflow.TryGetProperty("AllowedValues", out _))
                    throw new InvalidDataException("队列中的工作流缺少限定值。");
                if (document.Version >= 11 && item.ValueKind == JsonValueKind.Object &&
                    item.TryGetProperty("Sample", out var newSample) && newSample.ValueKind == JsonValueKind.Object &&
                    newSample.TryGetProperty("Workflow", out var newWorkflow) &&
                    newWorkflow.ValueKind == JsonValueKind.Object && !newWorkflow.TryGetProperty("AdditionalColumns", out _))
                    throw new InvalidDataException("队列中的工作流缺少附加列。");
                if (document.Version >= 12 && item.ValueKind == JsonValueKind.Object &&
                    item.TryGetProperty("Sample", out var scopedSample) && scopedSample.ValueKind == JsonValueKind.Object &&
                    scopedSample.TryGetProperty("Workflow", out var scopedWorkflow) &&
                    scopedWorkflow.ValueKind == JsonValueKind.Object && !scopedWorkflow.TryGetProperty("AdditionalInstrumentIds", out _))
                    throw new InvalidDataException("队列中的工作流缺少附加仪器范围。");
            }
        }
        foreach (var item in json.RootElement.GetProperty("Samples").EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object || !item.TryGetProperty("Sample", out var methodSample) ||
                methodSample.ValueKind != JsonValueKind.Object) continue;
            var hasScope = methodSample.TryGetProperty("MethodInstrumentIds", out var methodScope);
            if ((document.Version >= 13 && (!hasScope ||
                    methodScope.ValueKind is not (JsonValueKind.String or JsonValueKind.Null))) ||
                (document.Version < 13 && hasScope && methodScope.ValueKind != JsonValueKind.Null))
                throw new InvalidDataException("队列中的方法仪器范围缺失或不属于此文件版本。");
            var hasWorkflows = methodSample.TryGetProperty("MethodWorkflowNames", out var workflowScope);
            if ((document.Version >= 14 && (!hasWorkflows ||
                    workflowScope.ValueKind is not (JsonValueKind.String or JsonValueKind.Null))) ||
                (document.Version < 14 && hasWorkflows && workflowScope.ValueKind != JsonValueKind.Null))
                throw new InvalidDataException("队列中的方法工作流范围缺失或不属于此文件版本。");
        }

        var ids = new HashSet<Guid>();
        var items = new List<QueuedSample>();
        foreach (var item in document.Samples)
        {
            if (item is null || item.Id == Guid.Empty || !ids.Add(item.Id) || item.Sample is null)
            {
                throw new InvalidDataException("队列文件包含无效或重复的样品。");
            }

            if ((document.Version >= 2 && item.Status is null)
                || (item.Status is not null && !Enum.IsDefined(item.Status.Value))
                || (document.Version == 1 && item.Status is not null)
                || (document.Version < 3 && (item.Status == DispatchStatus.Reviewed || item.Review is not null))
                || (document.Version < 6 && (item.Status == DispatchStatus.Accepted || item.RemoteRunId is not null))
                || (item.Status == DispatchStatus.Accepted && (item.RemoteRunId is null || item.RemoteRunId == Guid.Empty))
                || (document.Version < 7 && item.Status != DispatchStatus.Accepted && item.RemoteRunId is not null)
                || (document.Version >= 7 && item.RemoteRunId == Guid.Empty)
                || (document.Version >= 7 && item.Status is DispatchStatus.Pending or DispatchStatus.Dispatching
                    && item.RemoteRunId is not null)
                || (document.Version < 7 && item.CdsDetails is not null)
                || (item.Status == DispatchStatus.Pending && item.CdsDetails is not null)
                || ((item.Status == DispatchStatus.Reviewed) != (item.Review is not null)))
            {
                throw new InvalidDataException("队列文件包含无效的提交状态。");
            }

            if (document.Version >= 4 && item.Sample.Priority is null)
            {
                throw new InvalidDataException("队列文件缺少样品优先级。");
            }
            if (document.Version < 8 && item.Sample.Workflow is not null)
                throw new InvalidDataException("旧版队列文件包含不支持的工作流字段。");
            if (document.Version == 8 && item.Sample.Workflow?.InstrumentId is not null)
                throw new InvalidDataException("旧版队列文件包含不支持的仪器范围。");
            if (document.Version < 10 && item.Sample.Workflow?.AllowedValues is not null)
                throw new InvalidDataException("旧版队列文件包含不支持的限定值。");
            if (document.Version < 11 && item.Sample.Workflow?.AdditionalColumns is not null)
                throw new InvalidDataException("旧版队列文件包含不支持的附加列。");
            if (document.Version < 12 && item.Sample.Workflow?.AdditionalInstrumentIds is not null)
                throw new InvalidDataException("旧版队列文件包含不支持的附加仪器范围。");
            var sample = new SampleRequest(item.Sample.Name, item.Sample.Operator, item.Sample.Location,
                item.Sample.AcquisitionMethod, item.Sample.ResultPath, item.Sample.InjectionVolumeUl,
                item.Sample.Description, item.Sample.Priority ?? SamplePriority.Normal, item.Sample.Workflow,
                item.Sample.MethodInstrumentIds, item.Sample.MethodWorkflowNames);
            try
            {
                SampleQueue.Validate(sample);
                if (item.Review is not null) SampleQueue.ValidateReview(item.Review);
                if (item.CdsDetails is not null) SampleQueue.ValidateCdsDetails(item.CdsDetails);
            }
            catch (ArgumentException ex)
            {
                throw new InvalidDataException("队列文件包含无效的样品数据。", ex);
            }
            items.Add(new QueuedSample(item.Id, item.CreatedUtc, sample, item.Status ?? DispatchStatus.Pending, item.Review, item.RemoteRunId, item.CdsDetails));
        }

        var limits = document.Limits ?? LocalSampleLimits.None;
        try { limits.Validate(); }
        catch (ArgumentException ex) { throw new InvalidDataException("队列文件中的本地限制无效。", ex); }
        return (items, limits);
    }

    internal (List<QueuedSample> Samples, T Result) Update<T>(
        Func<List<QueuedSample>, LocalSampleLimits, T> mutation, LocalSampleLimits? replacementLimits = null)
    {
        var fullPath = Path.GetFullPath(path);
        var directory = Path.GetDirectoryName(fullPath)
            ?? throw new InvalidOperationException("无法确定队列目录。");
        Directory.CreateDirectory(directory);
        using var queueLock = new FileStream(fullPath + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        var (loaded, limits) = LoadState();
        var samples = loaded.ToList();
        var result = mutation(samples, limits);
        if (replacementLimits is not null)
        {
            replacementLimits.Validate();
            limits = replacementLimits;
        }
        var items = samples.Select(item => new PersistedSample(item.Id, item.CreatedUtc,
            new PersistedRequest(item.Sample.Name, item.Sample.Operator, item.Sample.Location, item.Sample.AcquisitionMethod,
                item.Sample.ResultPath, item.Sample.InjectionVolumeUl, item.Sample.Description, item.Sample.Priority,
                item.Sample.Workflow, item.Sample.MethodInstrumentIds, item.Sample.MethodWorkflowNames),
            item.Status, item.Review, item.RemoteRunId, item.CdsDetails)).ToArray();
        AtomicJsonFile.Save(path, new QueueDocument(CurrentVersion, items, limits));
        return (samples, result);
    }

    private sealed record QueueDocument(int Version, IReadOnlyList<PersistedSample>? Samples, LocalSampleLimits? Limits);
    private sealed record PersistedSample(Guid Id, DateTimeOffset CreatedUtc, PersistedRequest Sample,
        DispatchStatus? Status, DispatchReview? Review, Guid? RemoteRunId, CdsDispatchDetails? CdsDetails);
    private sealed record PersistedRequest(string Name, string Operator, string Location, string AcquisitionMethod,
        string ResultPath, decimal? InjectionVolumeUl, string Description, SamplePriority? Priority, WorkflowValue? Workflow,
        string? MethodInstrumentIds, string? MethodWorkflowNames);
}
