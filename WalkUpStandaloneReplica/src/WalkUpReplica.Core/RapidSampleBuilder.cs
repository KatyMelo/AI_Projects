namespace WalkUpReplica.Core;

public static class RapidSampleBuilder
{
    public static IReadOnlyList<SampleRequest> Build(SampleRequest common, IReadOnlyList<string> positions)
    {
        ArgumentNullException.ThrowIfNull(common);
        ArgumentNullException.ThrowIfNull(positions);
        if (positions.Count is 0 or > 1000)
        {
            throw new ArgumentException("请输入 1 至 1000 个样品位置，每行一个。");
        }
        if (string.IsNullOrWhiteSpace(common.Name))
        {
            throw new ArgumentException("请填写样品名称前缀。");
        }

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var samples = new List<SampleRequest>(positions.Count);
        for (var i = 0; i < positions.Count; i++)
        {
            var position = positions[i]?.Trim();
            if (string.IsNullOrEmpty(position) || !seen.Add(position))
            {
                throw new ArgumentException($"第 {i + 1} 个位置为空或重复。");
            }
            var sample = common with { Name = $"{common.Name.Trim()}-{i + 1:D3}", Location = position };
            SampleQueue.Validate(sample);
            samples.Add(sample);
        }
        return samples;
    }
}
