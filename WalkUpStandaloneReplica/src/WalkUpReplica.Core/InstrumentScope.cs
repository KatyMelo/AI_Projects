namespace WalkUpReplica.Core;

public static class InstrumentScope
{
    public static string? Normalize(string? value) => WorkflowValue.NormalizeAllowedValues(value);

    public static void Validate(string? value)
    {
        if (value != Normalize(value))
            throw new ArgumentException("方法仪器范围格式无效。");
    }

    public static void ValidateTarget(string? scope, string? instrumentId)
    {
        Validate(scope);
        if (scope is not null && !scope.Split('\n').Contains(instrumentId, StringComparer.Ordinal))
            throw new InvalidOperationException("方法限制的仪器 ID 与提交目标不一致，无法提交。");
    }
}
