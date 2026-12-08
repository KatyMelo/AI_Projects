using System.Text.Json.Serialization;

namespace WalkUpReplica.Core;

public sealed record LocalSampleLimits(
    [property: JsonRequired] int? MaxBatchSize,
    [property: JsonRequired] decimal? MaxInjectionVolumeUl)
{
    public static LocalSampleLimits None { get; } = new(null, null);

    public void Validate()
    {
        if (MaxBatchSize is <= 0 || MaxInjectionVolumeUl is <= 0)
            throw new ArgumentException("批量数量和最大进样量必须大于 0；留空表示不限制。");
    }

    public void ValidateBatch(IReadOnlyList<SampleRequest> samples)
    {
        if (MaxBatchSize is int maximum && samples.Count > maximum)
            throw new ArgumentException($"一次最多加入 {maximum} 个样品。");
        foreach (var sample in samples) ValidateVolume(sample);
    }

    public void ValidateVolume(SampleRequest sample)
    {
        if (MaxInjectionVolumeUl is not decimal maximum) return;
        if (sample.InjectionVolumeUl is not decimal volume)
            throw new ArgumentException("已设置进样量上限，请填写进样量；方法中的进样量无法验证。");
        if (volume > maximum)
            throw new ArgumentException($"样品“{sample.Name}”的进样量超过本地上限 {maximum} μL。");
    }
}
