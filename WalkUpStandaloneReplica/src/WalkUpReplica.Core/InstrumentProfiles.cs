using System.Text.Json;
using System.Text.Json.Serialization;

namespace WalkUpReplica.Core;

public sealed record InstrumentProfile(
    [property: JsonRequired] string Name,
    [property: JsonRequired] string InstrumentId,
    [property: JsonRequired] string ProjectId);

public sealed class InstrumentProfiles
{
    private readonly string _path;
    private List<InstrumentProfile> _items;

    public InstrumentProfiles(string path)
    {
        _path = path;
        if (!File.Exists(path))
        {
            _items = [];
            return;
        }

        using var stream = File.OpenRead(path);
        var document = JsonSerializer.Deserialize<ProfileDocument>(stream, AtomicJsonFile.Options);
        if (document is null || document.Version != 1 || document.Profiles is null)
            throw new InvalidDataException("仪器配置文件版本不受支持或格式无效。");

        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var profile in document.Profiles)
        {
            try
            {
                Validate(profile);
                if (!names.Add(profile.Name.Trim())) throw new ArgumentException("仪器配置名称重复。");
            }
            catch (ArgumentException ex)
            {
                throw new InvalidDataException("仪器配置文件包含无效数据。", ex);
            }
        }
        _items = document.Profiles.ToList();
    }

    public IReadOnlyList<InstrumentProfile> Items => _items.AsReadOnly();

    public void Save(InstrumentProfile profile, string? originalName = null)
    {
        Validate(profile);
        profile = new InstrumentProfile(profile.Name.Trim(), profile.InstrumentId.Trim(), profile.ProjectId.Trim());
        var updated = _items.ToList();
        if (originalName is not null)
        {
            var index = updated.FindIndex(item => string.Equals(item.Name, originalName, StringComparison.OrdinalIgnoreCase));
            if (index < 0) throw new InvalidOperationException("未找到要修改的仪器配置。");
            updated.RemoveAt(index);
        }
        if (updated.Any(item => string.Equals(item.Name.Trim(), profile.Name, StringComparison.OrdinalIgnoreCase)))
            throw new ArgumentException("仪器配置名称已存在。");
        updated.Add(profile);
        Persist(updated);
    }

    public void Remove(string name)
    {
        var updated = _items.Where(item => !string.Equals(item.Name, name, StringComparison.OrdinalIgnoreCase)).ToList();
        if (updated.Count == _items.Count) throw new InvalidOperationException("未找到所选仪器配置。");
        Persist(updated);
    }

    private void Persist(List<InstrumentProfile> updated)
    {
        AtomicJsonFile.Save(_path, new ProfileDocument(1, updated));
        _items = updated;
    }

    private static void Validate(InstrumentProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        if (string.IsNullOrWhiteSpace(profile.Name) || string.IsNullOrWhiteSpace(profile.InstrumentId)
            || string.IsNullOrWhiteSpace(profile.ProjectId))
            throw new ArgumentException("请填写配置名称、仪器 ID 和项目 ID。");
    }

    private sealed record ProfileDocument(
        [property: JsonRequired] int Version,
        [property: JsonRequired] IReadOnlyList<InstrumentProfile>? Profiles);
}
