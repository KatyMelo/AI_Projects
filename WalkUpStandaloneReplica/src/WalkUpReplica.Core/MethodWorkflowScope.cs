namespace WalkUpReplica.Core;

public static class MethodWorkflowScope
{
    public static string? Normalize(string? value)
    {
        var normalized = WorkflowValue.NormalizeAllowedValues(value);
        if (normalized is null) return null;
        var names = normalized.Split('\n');
        if (names.Any(name => name.Any(char.IsWhiteSpace)) ||
            names.Distinct(StringComparer.OrdinalIgnoreCase).Count() != names.Length)
            throw new ArgumentException("工作流名称不能包含空格或重复（不区分大小写）。");
        return normalized;
    }

    public static void Validate(string? scope, WorkflowValue? workflow)
    {
        if (scope != Normalize(scope))
            throw new ArgumentException("方法工作流范围格式无效。");
        if (scope is not null && (workflow is null ||
            !scope.Split('\n').Contains(workflow.WorkflowName, StringComparer.OrdinalIgnoreCase)))
            throw new ArgumentException("方法限定的工作流与样品所选工作流不一致。");
    }
}
