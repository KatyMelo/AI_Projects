using System.Text.Json;

namespace WalkUpReplica.Core;

public sealed record NamedImportMap(string Name, SampleColumnMap Columns);

public sealed class ImportMaps
{
    private const int Version = 2;
    private readonly string _path;
    private List<NamedImportMap> _items;

    public ImportMaps(string path)
    {
        _path = path;
        if (!File.Exists(path))
        {
            _items = [];
            return;
        }

        using var stream = File.OpenRead(path);
        var document = JsonSerializer.Deserialize<MapDocument>(stream, AtomicJsonFile.Options);
        if (document is null || document.Version is not (1 or Version) || document.Maps is null)
        {
            throw new InvalidDataException("导入映射文件版本不受支持或格式无效。");
        }

        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in document.Maps)
        {
            try
            {
                Validate(item);
                if (!names.Add(item.Name.Trim())) throw new ArgumentException("映射名称重复。");
            }
            catch (ArgumentException ex)
            {
                throw new InvalidDataException("导入映射文件包含无效数据。", ex);
            }
        }
        _items = document.Maps.ToList();
    }

    public IReadOnlyList<NamedImportMap> Items => _items.AsReadOnly();

    public void Add(NamedImportMap item)
    {
        Validate(item);
        item = item with { Name = item.Name.Trim() };
        if (_items.Any(existing => string.Equals(existing.Name, item.Name, StringComparison.OrdinalIgnoreCase)))
        {
            throw new ArgumentException("映射名称已存在。");
        }
        Save(_items.Append(item).ToList());
    }

    public void Remove(string name)
    {
        var updated = _items.Where(item => !string.Equals(item.Name, name, StringComparison.OrdinalIgnoreCase)).ToList();
        if (updated.Count == _items.Count) throw new InvalidOperationException("未找到所选映射。");
        Save(updated);
    }

    public void Update(string originalName, NamedImportMap item)
    {
        Validate(item);
        item = item with { Name = item.Name.Trim() };
        var updated = _items.ToList();
        var index = updated.FindIndex(existing => string.Equals(existing.Name, originalName, StringComparison.OrdinalIgnoreCase));
        if (index < 0) throw new InvalidOperationException("未找到要修改的映射。");
        if (updated.Where((_, i) => i != index).Any(existing =>
                string.Equals(existing.Name.Trim(), item.Name, StringComparison.OrdinalIgnoreCase)))
            throw new ArgumentException("映射名称已存在。");
        updated[index] = item;
        Save(updated);
    }

    private void Save(List<NamedImportMap> updated)
    {
        AtomicJsonFile.Save(_path, new MapDocument(Version, updated));
        _items = updated;
    }

    private static void Validate(NamedImportMap item)
    {
        ArgumentNullException.ThrowIfNull(item);
        ArgumentNullException.ThrowIfNull(item.Columns);
        if (string.IsNullOrWhiteSpace(item.Name)) throw new ArgumentException("请填写映射名称。");
        var columns = item.Columns;
        string?[] names = [columns.Name, columns.Operator, columns.Location, columns.AcquisitionMethod,
            columns.ResultPath, columns.InjectionVolumeUl, columns.Description, columns.Priority];
        if (names.Take(5).Any(string.IsNullOrWhiteSpace))
        {
            throw new ArgumentException("请映射全部必填字段。");
        }
        var selected = names.Where(name => !string.IsNullOrWhiteSpace(name)).ToArray();
        if (selected.Distinct(StringComparer.Ordinal).Count() != selected.Length)
        {
            throw new ArgumentException("每个文件列只能映射一次。");
        }
    }

    private sealed record MapDocument(int Version, IReadOnlyList<NamedImportMap>? Maps);
}
