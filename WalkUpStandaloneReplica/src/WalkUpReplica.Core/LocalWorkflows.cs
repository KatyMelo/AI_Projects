using System.Text.Json;
using System.Text.Json.Serialization;
using System.Collections.Immutable;

namespace WalkUpReplica.Core;

public sealed record LocalWorkflow(
    [property: JsonRequired] string Name,
    [property: JsonRequired] string ColumnName,
    [property: JsonRequired] bool Required,
    string? InstrumentId = null,
    string? AllowedValues = null,
    ImmutableArray<WorkflowColumn>? AdditionalColumns = null,
    string? AdditionalInstrumentIds = null);

public sealed record WorkflowColumn(
    [property: JsonRequired] string ColumnName,
    [property: JsonRequired] bool Required,
    [property: JsonRequired] string? AllowedValues);

public sealed record WorkflowColumnValue(
    [property: JsonRequired] string ColumnName,
    [property: JsonRequired] bool Required,
    [property: JsonRequired] string Value,
    [property: JsonRequired] string? AllowedValues);

public sealed record WorkflowValue(
    [property: JsonRequired] string WorkflowName,
    [property: JsonRequired] string ColumnName,
    [property: JsonRequired] bool Required,
    [property: JsonRequired] string Value,
    string? InstrumentId = null,
    string? AllowedValues = null,
    ImmutableArray<WorkflowColumnValue>? AdditionalColumns = null,
    string? AdditionalInstrumentIds = null)
{
    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(WorkflowName) || string.IsNullOrWhiteSpace(ColumnName)
            || Value is null || (Required && string.IsNullOrWhiteSpace(Value))
            || (InstrumentId is not null && (string.IsNullOrWhiteSpace(InstrumentId) || InstrumentId != InstrumentId.Trim())))
            throw new ArgumentException("工作流名称和自定义列名称不能为空；必填自定义列必须填写值。");
        ValidateColumn(ColumnName, Required, Value, AllowedValues);
        ValidateInstrumentScope(InstrumentId, AdditionalInstrumentIds);
        if (AdditionalColumns is { } columns)
        {
            if (columns.IsDefault || columns.Length > 49)
                throw new ArgumentException("工作流最多支持 50 个文本列。");
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ColumnName.Trim() };
            foreach (var column in columns)
            {
                if (column is null || string.IsNullOrWhiteSpace(column.ColumnName) ||
                    column.ColumnName != column.ColumnName.Trim() || !names.Add(column.ColumnName))
                    throw new ArgumentException("工作流列名称不能为空或重复。");
                ValidateColumn(column.ColumnName, column.Required, column.Value, column.AllowedValues);
            }
        }
    }

    private static void ValidateColumn(string name, bool required, string value, string? allowedValues)
    {
        if (string.IsNullOrWhiteSpace(name) || value is null ||
            (required && string.IsNullOrWhiteSpace(value)))
            throw new ArgumentException("自定义列名称不能为空，必填自定义列必须填写值。");
        if (allowedValues != NormalizeAllowedValues(allowedValues))
            throw new ArgumentException("工作流可选值格式无效。");
        if (allowedValues is not null && !string.IsNullOrWhiteSpace(value)
            && !allowedValues.Split('\n').Contains(value, StringComparer.Ordinal))
            throw new ArgumentException("工作流的值不在限定的可选值中。");
    }

    public IEnumerable<WorkflowColumnValue> Columns()
    {
        yield return new WorkflowColumnValue(ColumnName, Required, Value, AllowedValues);
        if (AdditionalColumns is { } columns)
            foreach (var column in columns) yield return column;
    }

    public bool Equals(WorkflowValue? other) =>
        other is not null && WorkflowName == other.WorkflowName && ColumnName == other.ColumnName &&
        Required == other.Required && Value == other.Value && InstrumentId == other.InstrumentId &&
        AllowedValues == other.AllowedValues && AdditionalInstrumentIds == other.AdditionalInstrumentIds &&
        (AdditionalColumns is null ? other.AdditionalColumns is null :
            other.AdditionalColumns is { } otherColumns && AdditionalColumns.Value.SequenceEqual(otherColumns));

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(WorkflowName); hash.Add(ColumnName); hash.Add(Required); hash.Add(Value);
        hash.Add(InstrumentId); hash.Add(AllowedValues); hash.Add(AdditionalInstrumentIds);
        if (AdditionalColumns is { } columns)
            foreach (var column in columns) hash.Add(column);
        return hash.ToHashCode();
    }

    public static string? NormalizeAllowedValues(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var values = value.Replace("\r\n", "\n").Split('\n').Select(item => item.Trim()).ToArray();
        if (values.Length > 100 || values.Any(item => item.Length == 0 || item.Length > 256 || item.Contains('\r'))
            || values.Distinct(StringComparer.Ordinal).Count() != values.Length)
            throw new ArgumentException("限定值须每行一个、不可重复或为空，最多 100 个，每个最多 256 字符。");
        return string.Join("\n", values);
    }

    public void ValidateInstrument(string? instrumentId)
    {
        if (InstrumentId is not null && !string.Equals(InstrumentId, instrumentId, StringComparison.Ordinal) &&
            (AdditionalInstrumentIds is null || !AdditionalInstrumentIds.Split('\n').Contains(instrumentId, StringComparer.Ordinal)))
            throw new InvalidOperationException("工作流限制的仪器 ID 与提交目标不一致，无法提交。");
    }

    internal static void ValidateInstrumentScope(string? instrumentId, string? additionalIds)
    {
        if (additionalIds != NormalizeAllowedValues(additionalIds) ||
            (additionalIds is not null && (instrumentId is null ||
                additionalIds.Split('\n').Contains(instrumentId, StringComparer.Ordinal))))
            throw new ArgumentException("工作流附加仪器范围无效或重复。");
    }
}

public sealed class LocalWorkflows
{
    private readonly string _path;
    private List<LocalWorkflow> _items;

    public LocalWorkflows(string path)
    {
        _path = path;
        if (!File.Exists(path))
        {
            _items = [];
            return;
        }
        using var stream = File.OpenRead(path);
        using var json = JsonDocument.Parse(stream);
        var document = json.RootElement.Deserialize<WorkflowDocument>(AtomicJsonFile.Options);
        if (document is null || document.Version is not (1 or 2 or 3 or 4 or 5) || document.Workflows is null)
            throw new InvalidDataException("工作流配置文件版本不受支持或格式无效。");
        if (document.Version >= 2 && json.RootElement.GetProperty("Workflows").EnumerateArray()
                .Any(item => item.ValueKind != JsonValueKind.Object || !item.TryGetProperty("InstrumentId", out _)))
            throw new InvalidDataException("工作流配置文件缺少仪器范围。");
        if (document.Version >= 3 && json.RootElement.GetProperty("Workflows").EnumerateArray()
                .Any(item => item.ValueKind != JsonValueKind.Object || !item.TryGetProperty("AllowedValues", out _)))
            throw new InvalidDataException("工作流配置文件缺少限定值。");
        if (document.Version >= 4 && json.RootElement.GetProperty("Workflows").EnumerateArray()
                .Any(item => item.ValueKind != JsonValueKind.Object || !item.TryGetProperty("AdditionalColumns", out _)))
            throw new InvalidDataException("工作流配置文件缺少附加列。");
        if (document.Version >= 5 && json.RootElement.GetProperty("Workflows").EnumerateArray()
                .Any(item => item.ValueKind != JsonValueKind.Object || !item.TryGetProperty("AdditionalInstrumentIds", out _)))
            throw new InvalidDataException("工作流配置文件缺少附加仪器范围。");
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in document.Workflows)
        {
            try
            {
                Validate(item);
                if (document.Version == 1 && item.InstrumentId is not null)
                    throw new ArgumentException("旧版工作流不支持仪器范围。");
                if (document.Version < 3 && item.AllowedValues is not null)
                    throw new ArgumentException("旧版工作流不支持限定值。");
                if (document.Version < 4 && item.AdditionalColumns is not null)
                    throw new ArgumentException("旧版工作流不支持附加列。");
                if (document.Version < 5 && item.AdditionalInstrumentIds is not null)
                    throw new ArgumentException("旧版工作流不支持附加仪器范围。");
                if (!names.Add(item.Name.Trim())) throw new ArgumentException("工作流名称重复。");
            }
            catch (ArgumentException ex)
            {
                throw new InvalidDataException("工作流配置文件包含无效数据。", ex);
            }
        }
        _items = document.Workflows.ToList();
    }

    public IReadOnlyList<LocalWorkflow> Items => _items.AsReadOnly();

    public void Save(LocalWorkflow workflow, string? originalName = null)
    {
        ArgumentNullException.ThrowIfNull(workflow);
        workflow = workflow with { AllowedValues = WorkflowValue.NormalizeAllowedValues(workflow.AllowedValues),
            AdditionalInstrumentIds = WorkflowValue.NormalizeAllowedValues(workflow.AdditionalInstrumentIds) };
        if (workflow.AdditionalColumns is { } columns && !columns.IsDefault)
            workflow = workflow with { AdditionalColumns = columns.Select(column =>
            {
                ArgumentNullException.ThrowIfNull(column);
                return column with { AllowedValues = WorkflowValue.NormalizeAllowedValues(column.AllowedValues) };
            }).ToImmutableArray() };
        Validate(workflow);
        workflow = workflow with { Name = workflow.Name.Trim(), ColumnName = workflow.ColumnName.Trim() };
        var updated = _items.ToList();
        if (originalName is not null)
        {
            var index = updated.FindIndex(item => string.Equals(item.Name, originalName, StringComparison.OrdinalIgnoreCase));
            if (index < 0) throw new InvalidOperationException("未找到要修改的工作流。");
            updated.RemoveAt(index);
        }
        if (updated.Any(item => string.Equals(item.Name.Trim(), workflow.Name, StringComparison.OrdinalIgnoreCase)))
            throw new ArgumentException("工作流名称已存在。");
        updated.Add(workflow);
        Persist(updated);
    }

    public void Remove(string name)
    {
        var updated = _items.Where(item => !string.Equals(item.Name, name, StringComparison.OrdinalIgnoreCase)).ToList();
        if (updated.Count == _items.Count) throw new InvalidOperationException("未找到所选工作流。");
        Persist(updated);
    }

    private void Persist(List<LocalWorkflow> updated)
    {
        AtomicJsonFile.Save(_path, new WorkflowDocument(5, updated));
        _items = updated;
    }

    private static void Validate(LocalWorkflow workflow)
    {
        ArgumentNullException.ThrowIfNull(workflow);
        if (string.IsNullOrWhiteSpace(workflow.Name) || workflow.Name.Any(char.IsWhiteSpace)
            || string.IsNullOrWhiteSpace(workflow.ColumnName)
            || (workflow.InstrumentId is not null && (string.IsNullOrWhiteSpace(workflow.InstrumentId) ||
                workflow.InstrumentId != workflow.InstrumentId.Trim())))
            throw new ArgumentException("工作流名称不能为空或包含空格，自定义列名称不能为空。");
        if (workflow.AllowedValues != WorkflowValue.NormalizeAllowedValues(workflow.AllowedValues))
            throw new ArgumentException("工作流限定值格式无效。");
        WorkflowValue.ValidateInstrumentScope(workflow.InstrumentId, workflow.AdditionalInstrumentIds);
        if (workflow.AdditionalColumns is { } columns)
        {
            if (columns.IsDefault || columns.Length > 49)
                throw new ArgumentException("工作流最多支持 50 个文本列。");
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { workflow.ColumnName.Trim() };
            foreach (var column in columns)
                if (column is null || string.IsNullOrWhiteSpace(column.ColumnName) ||
                    column.ColumnName != column.ColumnName.Trim() || !names.Add(column.ColumnName) ||
                    column.AllowedValues != WorkflowValue.NormalizeAllowedValues(column.AllowedValues))
                    throw new ArgumentException("工作流附加列名称或限定值无效或重复。");
        }
    }

    private sealed record WorkflowDocument(
        [property: JsonRequired] int Version,
        [property: JsonRequired] IReadOnlyList<LocalWorkflow>? Workflows);
}
