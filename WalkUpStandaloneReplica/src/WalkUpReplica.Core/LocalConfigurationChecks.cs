namespace WalkUpReplica.Core;

public sealed record LocalConfigurationWarning(string Category, string Name, string Message);

public static class LocalConfigurationChecks
{
    public static IReadOnlyList<LocalConfigurationWarning> FindWarnings(
        IReadOnlyList<MethodTemplate> templates, IReadOnlyList<LocalWorkflow> workflows,
        IReadOnlyList<InstrumentProfile> profiles)
    {
        ArgumentNullException.ThrowIfNull(templates);
        ArgumentNullException.ThrowIfNull(workflows);
        ArgumentNullException.ThrowIfNull(profiles);

        var workflowNames = workflows.Select(item => item.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var instrumentIds = profiles.Select(item => item.InstrumentId).ToHashSet(StringComparer.Ordinal);
        var warnings = new List<LocalConfigurationWarning>();
        foreach (var template in templates)
        {
            if (template.WorkflowNames is not null)
                foreach (var workflowName in template.WorkflowNames.Split('\n'))
                    if (!workflowNames.Contains(workflowName))
                        warnings.Add(new("方法模板", template.Name,
                            $"限定的工作流“{workflowName}”未在本地配置中找到；该范围不会匹配新选择的工作流。"));
            if (template.InstrumentIds is not null)
                foreach (var id in template.InstrumentIds.Split('\n'))
                    if (!instrumentIds.Contains(id))
                        warnings.Add(new("方法模板", template.Name,
                            $"限定的仪器 ID“{id}”未在本地仪器配置中找到；可手工输入，不代表 CDS 仪器不存在。"));
        }
        foreach (var workflow in workflows)
        {
            if (workflow.InstrumentId is null) continue;
            var ids = new[] { workflow.InstrumentId }.Concat(
                workflow.AdditionalInstrumentIds?.Split('\n') ?? []);
            foreach (var id in ids)
                if (!instrumentIds.Contains(id))
                    warnings.Add(new("工作流", workflow.Name,
                        $"限定的仪器 ID“{id}”未在本地仪器配置中找到；可手工输入，不代表 CDS 仪器不存在。"));
        }
        return warnings.AsReadOnly();
    }
}
