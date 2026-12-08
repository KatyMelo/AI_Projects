using System.Globalization;

namespace WalkUpReplica.Core;

public readonly record struct TrayPosition(int Row, int Column);

public sealed record TrayPreview(
    int Rows,
    int Columns,
    IReadOnlyDictionary<TrayPosition, IReadOnlyList<QueuedSample>> Records,
    IReadOnlyList<QueuedSample> Unmatched);

public static class TrayPreviewBuilder
{
    public static TrayPreview Build(IReadOnlyList<QueuedSample> samples, int rows, int columns)
    {
        ArgumentNullException.ThrowIfNull(samples);
        if (rows is < 1 or > 26) throw new ArgumentOutOfRangeException(nameof(rows), "行数须为 1–26。");
        if (columns is < 1 or > 30) throw new ArgumentOutOfRangeException(nameof(columns), "列数须为 1–30。");

        var records = new Dictionary<TrayPosition, List<QueuedSample>>();
        var unmatched = new List<QueuedSample>();
        foreach (var item in samples)
        {
            ArgumentNullException.ThrowIfNull(item);
            ArgumentNullException.ThrowIfNull(item.Sample);
            ArgumentNullException.ThrowIfNull(item.Sample.Location);
            if (!TryPosition(item.Sample.Location, rows, columns, out var position))
            {
                unmatched.Add(item);
                continue;
            }
            if (!records.TryGetValue(position, out var entries))
            {
                entries = [];
                records.Add(position, entries);
            }
            entries.Add(item);
        }

        return new TrayPreview(rows, columns,
            records.ToDictionary(item => item.Key, item => (IReadOnlyList<QueuedSample>)item.Value.AsReadOnly()),
            unmatched.AsReadOnly());
    }

    private static bool TryPosition(string location, int rows, int columns, out TrayPosition position)
    {
        position = default;
        var text = location.Trim();
        if (text.Length < 2) return false;
        if (text[0] is not (>= 'A' and <= 'Z') and not (>= 'a' and <= 'z')) return false;
        var row = char.ToUpperInvariant(text[0]) - 'A';
        if (row < 0 || row >= rows || !int.TryParse(text.AsSpan(1), NumberStyles.None,
                CultureInfo.InvariantCulture, out var column) || column < 1 || column > columns)
            return false;
        position = new TrayPosition(row, column);
        return true;
    }
}
