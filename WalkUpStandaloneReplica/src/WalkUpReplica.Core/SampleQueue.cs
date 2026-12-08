namespace WalkUpReplica.Core;

public sealed record SampleRequest(
    string Name,
    string Operator,
    string Location,
    string AcquisitionMethod,
    string ResultPath,
    decimal? InjectionVolumeUl,
    string Description,
    SamplePriority Priority = SamplePriority.Normal,
    WorkflowValue? Workflow = null,
    string? MethodInstrumentIds = null,
    string? MethodWorkflowNames = null);

public enum SamplePriority
{
    Normal,
    High,
    Delayed
}

public enum DispatchStatus
{
    Pending,
    Dispatching,
    Unknown,
    Reviewed,
    Accepted
}

public enum ReviewOutcome
{
    Unspecified,
    RecordFound,
    RecordNotFound
}

public sealed record DispatchReview(ReviewOutcome Outcome, string Operator, string Evidence, DateTimeOffset ReviewedUtc);

public sealed record CdsDispatchDetails(string InstrumentId, string ProjectId, string SourceId,
    string? DeviceId, string ResultFilename);

public sealed record QueuedSample(Guid Id, DateTimeOffset CreatedUtc, SampleRequest Sample, DispatchStatus Status,
    DispatchReview? Review = null, Guid? RemoteRunId = null, CdsDispatchDetails? CdsDetails = null)
{
    public string PriorityLabel => Sample.Priority switch
    {
        SamplePriority.High => "高",
        SamplePriority.Normal => "普通",
        SamplePriority.Delayed => "延迟",
        _ => throw new InvalidOperationException("未知的样品优先级。")
    };

    public string StatusLabel => Status switch
    {
        DispatchStatus.Pending => "本地待处理",
        DispatchStatus.Dispatching => "提交结果未确认",
        DispatchStatus.Unknown => "结果未知，需核对",
        DispatchStatus.Accepted => "已返回运行 ID（未确认采集）",
        DispatchStatus.Reviewed when Review?.Outcome == ReviewOutcome.RecordFound => "人工核对：找到记录",
        DispatchStatus.Reviewed when Review?.Outcome == ReviewOutcome.RecordNotFound => "人工核对：未找到记录",
        _ => throw new InvalidOperationException("未知的提交状态。")
    };
}

public sealed class SampleQueue
{
    private readonly QueueStore _store;
    private readonly object _gate = new();
    private List<QueuedSample> _samples;

    public SampleQueue(QueueStore store)
    {
        _store = store;
        _samples = store.Load().ToList();
    }

    public IReadOnlyList<QueuedSample> Samples
    {
        get { lock (_gate) return _samples.AsReadOnly(); }
    }

    public void Refresh()
    {
        lock (_gate) _samples = _store.Load().ToList();
    }

    public QueuedSample Add(SampleRequest sample)
    {
        return AddRange([sample])[0];
    }

    public IReadOnlyList<QueuedSample> AddRange(IReadOnlyList<SampleRequest> samples)
    {
        ArgumentNullException.ThrowIfNull(samples);
        if (samples.Count == 0)
        {
            throw new ArgumentException("没有可加入的样品。");
        }

        foreach (var sample in samples)
        {
            Validate(sample);
        }

        lock (_gate)
        {
            var items = samples.Select(sample => new QueuedSample(Guid.NewGuid(), DateTimeOffset.UtcNow, sample, DispatchStatus.Pending)).ToArray();
            Mutate((updated, limits) =>
            {
                limits.ValidateBatch(items.Select(item => item.Sample).ToArray());
                updated.AddRange(items);
                SortByPriority(updated);
                return true;
            });
            return items;
        }
    }

    public void Remove(Guid id)
    {
        lock (_gate)
        {
            Mutate(updated =>
            {
                updated.RemoveAt(FindPending(updated, id));
                return true;
            });
        }
    }

    public void Update(Guid id, SampleRequest sample)
    {
        Validate(sample);
        lock (_gate)
        {
            Mutate((updated, limits) =>
            {
                limits.ValidateVolume(sample);
                var index = FindPending(updated, id);
                var previous = updated[index];
                updated[index] = previous with { Sample = sample };
                if (previous.Sample.Priority != sample.Priority)
                {
                    var changed = updated[index];
                    updated.RemoveAt(index);
                    updated.Add(changed);
                    SortByPriority(updated);
                }
                return true;
            });
        }
    }

    public void Move(Guid id, int direction)
    {
        if (direction is not (-1 or 1))
        {
            throw new ArgumentOutOfRangeException(nameof(direction));
        }

        lock (_gate)
        {
            Mutate(updated =>
            {
                var index = FindPending(updated, id);
                var destination = index + direction;
                if (destination < 0 || destination >= updated.Count)
                {
                    throw new InvalidOperationException("样品已位于列表边界。");
                }
                if (updated[destination].Status != DispatchStatus.Pending)
                {
                    throw new InvalidOperationException("不能移动已开始提交或结果未知的样品。");
                }
                if (updated[destination].Sample.Priority != updated[index].Sample.Priority)
                {
                    throw new InvalidOperationException("只能在相同优先级内调整顺序。");
                }
                (updated[index], updated[destination]) = (updated[destination], updated[index]);
                return true;
            });
        }
    }

    public void MoveToSectionTop(Guid id)
    {
        lock (_gate)
        {
            Mutate(updated =>
            {
                var index = FindPending(updated, id);
                var destination = index;
                while (destination > 0 && updated[destination - 1].Sample.Priority == updated[index].Sample.Priority)
                {
                    if (updated[destination - 1].Status != DispatchStatus.Pending)
                        throw new InvalidOperationException("不能越过已开始提交或结果未知的样品。");
                    destination--;
                }
                if (destination == index)
                    throw new InvalidOperationException("样品已位于本地优先级组的顶部。");
                var sample = updated[index];
                updated.RemoveAt(index);
                updated.Insert(destination, sample);
                return true;
            });
        }
    }

    public QueuedSample BeginDispatch(Guid id)
        => BeginDispatchCore(id, null, null);

    public QueuedSample BeginDispatch(Guid id, SampleRequest expectedSample, CdsDispatchDetails details)
    {
        ArgumentNullException.ThrowIfNull(expectedSample);
        ValidateCdsDetails(details);
        return BeginDispatchCore(id, expectedSample, details);
    }

    private QueuedSample BeginDispatchCore(Guid id, SampleRequest? expectedSample, CdsDispatchDetails? details)
    {
        lock (_gate)
        {
            return Mutate((updated, limits) =>
            {
                var index = FindPending(updated, id);
                if (expectedSample is not null && updated[index].Sample != expectedSample)
                    throw new InvalidOperationException("样品在确认后已改变；请刷新并重新确认。");
                updated[index].Sample.Workflow?.ValidateInstrument(details?.InstrumentId);
                InstrumentScope.ValidateTarget(updated[index].Sample.MethodInstrumentIds, details?.InstrumentId);
                limits.ValidateVolume(updated[index].Sample);
                updated[index] = updated[index] with { Status = DispatchStatus.Dispatching, CdsDetails = details };
                return updated[index];
            });
        }
    }

    internal static void ValidateCdsDetails(CdsDispatchDetails details)
    {
        ArgumentNullException.ThrowIfNull(details);
        if (string.IsNullOrWhiteSpace(details.InstrumentId) || string.IsNullOrWhiteSpace(details.ProjectId)
            || string.IsNullOrWhiteSpace(details.SourceId) || string.IsNullOrWhiteSpace(details.ResultFilename))
            throw new ArgumentException("仪器 ID、项目 ID、进样源和结果文件名均为必填。");
    }

    public void MarkUnknown(Guid id, Guid? reportedRunId = null)
    {
        if (reportedRunId == Guid.Empty) throw new ArgumentException("运行 ID 不能为空。", nameof(reportedRunId));
        lock (_gate)
        {
            Mutate(updated =>
            {
                var index = FindIndex(updated, id);
                if (updated[index].Status != DispatchStatus.Dispatching)
                {
                    throw new InvalidOperationException("只有正在提交的样品可以标记为结果未知。");
                }
                updated[index] = updated[index] with { Status = DispatchStatus.Unknown, RemoteRunId = reportedRunId };
                return true;
            });
        }
    }

    public void MarkAccepted(Guid id, Guid runId)
    {
        if (runId == Guid.Empty) throw new ArgumentException("运行 ID 不能为空。", nameof(runId));
        lock (_gate)
        {
            Mutate(updated =>
            {
                var index = FindIndex(updated, id);
                if (updated[index].Status != DispatchStatus.Dispatching)
                    throw new InvalidOperationException("只有正在提交的样品可以记录运行 ID。");
                updated[index] = updated[index] with { Status = DispatchStatus.Accepted, RemoteRunId = runId };
                return true;
            });
        }
    }

    public void RecordReview(Guid id, ReviewOutcome outcome, string reviewer, string evidence)
    {
        var review = new DispatchReview(outcome, reviewer?.Trim() ?? "", evidence?.Trim() ?? "", DateTimeOffset.UtcNow);
        ValidateReview(review);
        lock (_gate)
        {
            Mutate(updated =>
            {
                var index = FindIndex(updated, id);
                if (updated[index].Status is not (DispatchStatus.Dispatching or DispatchStatus.Unknown))
                {
                    throw new InvalidOperationException("只有提交结果未确认的样品可以记录人工核对。");
                }
                updated[index] = updated[index] with { Status = DispatchStatus.Reviewed, Review = review };
                return true;
            });
        }
    }

    internal static void ValidateReview(DispatchReview review)
    {
        if (review.Outcome is not (ReviewOutcome.RecordFound or ReviewOutcome.RecordNotFound) || string.IsNullOrWhiteSpace(review.Operator)
            || string.IsNullOrWhiteSpace(review.Evidence) || review.ReviewedUtc == default)
        {
            throw new ArgumentException("请选择核对结果，并填写核对人和核对依据。");
        }
    }

    private T Mutate<T>(Func<List<QueuedSample>, T> mutation)
    {
        return Mutate((samples, _) => mutation(samples));
    }

    private T Mutate<T>(Func<List<QueuedSample>, LocalSampleLimits, T> mutation)
    {
        var (updated, result) = _store.Update(mutation);
        _samples = updated;
        return result;
    }

    public LocalSampleLimits GetLimits()
    {
        lock (_gate) return _store.LoadLimits();
    }

    public void SetLimits(LocalSampleLimits limits)
    {
        ArgumentNullException.ThrowIfNull(limits);
        limits.Validate();
        lock (_gate)
        {
            var (updated, _) = _store.Update((_, _) => true, limits);
            _samples = updated;
        }
    }

    private static void SortByPriority(List<QueuedSample> samples)
    {
        var sorted = samples.OrderBy(item => item.Sample.Priority switch
        {
            SamplePriority.High => 0,
            SamplePriority.Normal => 1,
            SamplePriority.Delayed => 2,
            _ => throw new InvalidOperationException("未知的样品优先级。")
        }).ToArray();
        samples.Clear();
        samples.AddRange(sorted);
    }

    private static int FindPending(List<QueuedSample> samples, Guid id)
    {
        var index = FindIndex(samples, id);
        if (samples[index].Status != DispatchStatus.Pending)
        {
            throw new InvalidOperationException("样品已开始提交或结果未知，不能修改或再次提交。");
        }
        return index;
    }

    private static int FindIndex(List<QueuedSample> samples, Guid id)
    {
        var index = samples.FindIndex(sample => sample.Id == id);
        return index >= 0 ? index : throw new InvalidOperationException("未找到所选样品。");
    }

    public static void Validate(SampleRequest sample)
    {
        ArgumentNullException.ThrowIfNull(sample);
        if (string.IsNullOrWhiteSpace(sample.Name) ||
            string.IsNullOrWhiteSpace(sample.Operator) ||
            string.IsNullOrWhiteSpace(sample.Location) ||
            string.IsNullOrWhiteSpace(sample.AcquisitionMethod) ||
            string.IsNullOrWhiteSpace(sample.ResultPath))
        {
            throw new ArgumentException("请填写样品名称、提交者、位置、采集方法和结果路径。");
        }

        if (sample.InjectionVolumeUl is <= 0)
        {
            throw new ArgumentException("进样量必须大于 0；留空表示使用采集方法中的进样量。");
        }
        if (!Enum.IsDefined(sample.Priority))
        {
            throw new ArgumentException("样品优先级无效。");
        }
        sample.Workflow?.Validate();
        InstrumentScope.Validate(sample.MethodInstrumentIds);
        MethodWorkflowScope.Validate(sample.MethodWorkflowNames, sample.Workflow);
    }
}
