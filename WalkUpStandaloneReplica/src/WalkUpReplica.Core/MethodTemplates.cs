using System.Text.Json;

namespace WalkUpReplica.Core;

public sealed record MethodTemplate(string Name, string AcquisitionMethod, string ResultPath, decimal? InjectionVolumeUl,
    bool AvailableForSubmission = true, decimal? EstimatedRuntimeMinutes = null, string? WorkflowNames = null,
    int? MethodPriority = null, string? Description = null, string? InstrumentIds = null);

public sealed class MethodTemplates
{
    private const int Version = 6;
    private readonly string _path;
    private List<MethodTemplate> _items;

    public MethodTemplates(string path)
    {
        _path = path;
        if (!File.Exists(path))
        {
            _items = [];
            return;
        }

        using var stream = File.OpenRead(path);
        using var json = JsonDocument.Parse(stream);
        var document = json.RootElement.Deserialize<TemplateDocument>(AtomicJsonFile.Options);
        if (document is null || document.Version is not (1 or 2 or 3 or 4 or 5 or Version) || document.Templates is null)
        {
            throw new InvalidDataException("方法模板文件版本不受支持或格式无效。");
        }
        foreach (var item in json.RootElement.GetProperty("Templates").EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object)
                throw new InvalidDataException("方法模板文件包含无效数据。");
            var hasAvailability = item.TryGetProperty("AvailableForSubmission", out var availability);
            if ((document.Version >= 2 && (!hasAvailability || availability.ValueKind is not (JsonValueKind.True or JsonValueKind.False)))
                || (document.Version == 1 && hasAvailability))
                throw new InvalidDataException("方法模板可用状态缺失或不属于此文件版本。");
            var hasRuntime = item.TryGetProperty("EstimatedRuntimeMinutes", out var runtime);
            if ((document.Version >= 3 && (!hasRuntime || runtime.ValueKind is not (JsonValueKind.Number or JsonValueKind.Null)))
                || (document.Version < 3 && hasRuntime))
                throw new InvalidDataException("方法模板预计运行时间缺失或不属于此文件版本。");
            var hasScope = item.TryGetProperty("WorkflowNames", out var scope);
            if ((document.Version >= 4 && (!hasScope || scope.ValueKind is not (JsonValueKind.String or JsonValueKind.Null)))
                || (document.Version < 4 && hasScope))
                throw new InvalidDataException("方法模板工作流范围缺失或不属于此文件版本。");
            var hasPriority = item.TryGetProperty("MethodPriority", out var priority);
            var hasDescription = item.TryGetProperty("Description", out var description);
            if ((document.Version >= 5 &&
                    (!hasPriority || priority.ValueKind is not (JsonValueKind.Number or JsonValueKind.Null) ||
                     !hasDescription || description.ValueKind is not (JsonValueKind.String or JsonValueKind.Null))) ||
                (document.Version < 5 && (hasPriority || hasDescription)))
                throw new InvalidDataException("方法模板优先级或描述缺失或不属于此文件版本。");
            var hasInstrumentScope = item.TryGetProperty("InstrumentIds", out var instrumentScope);
            if ((document.Version >= 6 && (!hasInstrumentScope ||
                    instrumentScope.ValueKind is not (JsonValueKind.String or JsonValueKind.Null))) ||
                (document.Version < 6 && hasInstrumentScope))
                throw new InvalidDataException("方法模板仪器范围缺失或不属于此文件版本。");
        }

        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var template in document.Templates)
        {
            try
            {
                Validate(template);
                if (!names.Add(template.Name.Trim()))
                {
                    throw new ArgumentException("方法模板名称重复。");
                }
            }
            catch (ArgumentException ex)
            {
                throw new InvalidDataException("方法模板文件包含无效数据。", ex);
            }
        }
        _items = document.Templates.ToList();
    }

    public IReadOnlyList<MethodTemplate> Items => _items.AsReadOnly();
    public IReadOnlyList<MethodTemplate> AvailableItems => _items.Where(item => item.AvailableForSubmission).ToArray();
    public IReadOnlyList<MethodTemplate> AvailableForWorkflow(string? workflowName) =>
        _items.Where(item => item.AvailableForSubmission &&
            (item.WorkflowNames is null || (workflowName is not null &&
                item.WorkflowNames.Split('\n').Contains(workflowName, StringComparer.OrdinalIgnoreCase)))).ToArray();

    public void Add(MethodTemplate template)
    {
        ArgumentNullException.ThrowIfNull(template);
        template = template with { WorkflowNames = MethodWorkflowScope.Normalize(template.WorkflowNames),
            InstrumentIds = InstrumentScope.Normalize(template.InstrumentIds) };
        Validate(template);
        template = template with { Name = template.Name.Trim() };
        if (_items.Any(item => string.Equals(item.Name, template.Name, StringComparison.OrdinalIgnoreCase)))
        {
            throw new ArgumentException("方法模板名称已存在。");
        }
        Save(_items.Append(template).ToList());
    }

    public void Remove(string name)
    {
        var updated = _items.Where(item => !string.Equals(item.Name, name, StringComparison.OrdinalIgnoreCase)).ToList();
        if (updated.Count == _items.Count)
        {
            throw new InvalidOperationException("未找到所选方法模板。");
        }
        Save(updated);
    }

    public void Update(string originalName, MethodTemplate template)
    {
        ArgumentNullException.ThrowIfNull(template);
        template = template with { WorkflowNames = MethodWorkflowScope.Normalize(template.WorkflowNames),
            InstrumentIds = InstrumentScope.Normalize(template.InstrumentIds) };
        Validate(template);
        template = template with { Name = template.Name.Trim() };
        var updated = _items.ToList();
        var index = updated.FindIndex(item => string.Equals(item.Name, originalName, StringComparison.OrdinalIgnoreCase));
        if (index < 0) throw new InvalidOperationException("未找到要修改的方法模板。");
        if (updated.Where((_, i) => i != index).Any(item =>
                string.Equals(item.Name.Trim(), template.Name, StringComparison.OrdinalIgnoreCase)))
            throw new ArgumentException("方法模板名称已存在。");
        updated[index] = template;
        Save(updated);
    }

    private void Save(List<MethodTemplate> updated)
    {
        AtomicJsonFile.Save(_path, new TemplateDocument(Version, updated));
        _items = updated;
    }

    private static void Validate(MethodTemplate template)
    {
        ArgumentNullException.ThrowIfNull(template);
        if (string.IsNullOrWhiteSpace(template.Name) || string.IsNullOrWhiteSpace(template.AcquisitionMethod)
            || string.IsNullOrWhiteSpace(template.ResultPath))
        {
            throw new ArgumentException("请填写模板名称、采集方法路径和结果路径。");
        }
        if (template.InjectionVolumeUl is <= 0)
        {
            throw new ArgumentException("模板进样量必须大于 0；留空表示使用采集方法值。");
        }
        if (template.EstimatedRuntimeMinutes is <= 0)
        {
            throw new ArgumentException("预计运行时间必须大于 0；留空表示未知。");
        }
        if (template.MethodPriority is < 1 or > 9)
            throw new ArgumentException("方法优先级必须为 1 到 9；留空表示未设置。");
        if (template.Description?.Length > 4096)
            throw new ArgumentException("方法描述不能超过 4096 个字符。");
        InstrumentScope.Validate(template.InstrumentIds);
        if (template.WorkflowNames != MethodWorkflowScope.Normalize(template.WorkflowNames))
            throw new ArgumentException("方法模板工作流范围格式无效。");
    }

    private sealed record TemplateDocument(int Version, IReadOnlyList<MethodTemplate>? Templates);
}
