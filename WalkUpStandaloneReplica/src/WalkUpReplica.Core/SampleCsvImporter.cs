using System.Globalization;
using System.Text;
using System.Collections.Immutable;
using Microsoft.VisualBasic.FileIO;

namespace WalkUpReplica.Core;

public static class SampleCsvImporter
{
    private static readonly string[] Headers =
        ["Name", "Operator", "Location", "AcquisitionMethod", "ResultPath", "InjectionVolumeUl", "Description"];
    internal const int MaxSamples = 10000;

    public static IReadOnlyList<SampleRequest> Read(Stream stream) => Read(stream, ",", null);

    public static IReadOnlyList<string> ReadHeaders(Stream stream, string delimiter)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ValidateDelimiter(delimiter);
        try
        {
            using var reader = new StreamReader(stream, new UTF8Encoding(false, true),
                detectEncodingFromByteOrderMarks: false, leaveOpen: true);
            using var parser = CreateParser(reader, delimiter);
            return ParseHeaders(parser);
        }
        catch (MalformedLineException ex)
        {
            throw new InvalidDataException($"表头格式无效：{ex.Message}", ex);
        }
        catch (DecoderFallbackException ex)
        {
            throw new InvalidDataException("导入文件必须使用 UTF-8 编码。", ex);
        }
    }

    public static IReadOnlyList<SampleRequest> Read(Stream stream, string delimiter, SampleColumnMap? map, LocalWorkflow? workflow = null)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ValidateDelimiter(delimiter);
        try
        {
            using var reader = new StreamReader(stream, new UTF8Encoding(false, true),
                detectEncodingFromByteOrderMarks: false, leaveOpen: true);
            using var parser = CreateParser(reader, delimiter);
            var header = ParseHeaders(parser);
            if (map is null && !header.SequenceEqual(Headers, StringComparer.Ordinal))
            {
                throw new InvalidDataException("CSV 表头不匹配，请使用指定字段和顺序。");
            }

            map ??= new SampleColumnMap(Headers[0], Headers[1], Headers[2], Headers[3], Headers[4], Headers[5], Headers[6]);
            var indices = map.Resolve(header);
            var workflowMapping = WorkflowImport.Resolve(workflow, header, indices);
            var samples = new List<SampleRequest>();
            while (!parser.EndOfData)
            {
                var line = parser.LineNumber;
                var fields = parser.ReadFields();
                if (fields is null || fields.Length != header.Count)
                {
                    throw new InvalidDataException($"CSV 第 {line} 行字段数不正确。");
                }

                if (samples.Count == MaxSamples)
                {
                    throw new InvalidDataException($"CSV 最多允许 {MaxSamples} 个样品。");
                }

                var row = $"CSV 第 {line} 行";
                samples.Add(workflowMapping.Apply(ParseSample(fields, indices, row), fields, row));
            }

            if (samples.Count == 0)
            {
                throw new InvalidDataException("CSV 没有样品数据。");
            }
            return samples;
        }
        catch (MalformedLineException ex)
        {
            throw new InvalidDataException($"CSV 第 {ex.LineNumber} 行格式无效。", ex);
        }
        catch (DecoderFallbackException ex)
        {
            throw new InvalidDataException("CSV 必须使用 UTF-8 编码。", ex);
        }
    }

    private static void ValidateDelimiter(string delimiter)
    {
        if (delimiter is not ("," or "\t"))
        {
            throw new ArgumentException("仅支持逗号或制表符分隔。", nameof(delimiter));
        }
    }

    private static TextFieldParser CreateParser(TextReader reader, string delimiter)
    {
        var parser = new TextFieldParser(reader)
        {
            TextFieldType = FieldType.Delimited,
            HasFieldsEnclosedInQuotes = true,
            TrimWhiteSpace = false
        };
        parser.SetDelimiters(delimiter);
        return parser;
    }

    private static IReadOnlyList<string> ParseHeaders(TextFieldParser parser)
    {
        var header = parser.ReadFields() ?? throw new InvalidDataException("导入文件没有表头。");
        if (header.Length > 0)
        {
            header[0] = header[0].TrimStart('\uFEFF');
        }
        ValidateHeaders(header);
        return header;
    }

    internal static void ValidateHeaders(IReadOnlyList<string> header)
    {
        if (header.Count == 0 || header.Any(string.IsNullOrWhiteSpace) || header.Distinct(StringComparer.Ordinal).Count() != header.Count)
        {
            throw new InvalidDataException("表头不能为空或重复。");
        }
    }

    internal static SampleRequest ParseSample(IReadOnlyList<string> fields, int[] indices, string row)
    {
        var rawVolume = indices[5] < 0 ? "" : fields[indices[5]].Trim();
        decimal? volume = null;
        if (rawVolume.Length > 0)
        {
            if (!decimal.TryParse(rawVolume, NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingSign,
                    CultureInfo.InvariantCulture, out var value))
            {
                throw new InvalidDataException($"{row}进样量不是有效数字。");
            }
            volume = value;
        }

        var priority = SamplePriority.Normal;
        if (indices[7] >= 0)
        {
            var rawPriority = fields[indices[7]].Trim();
            if (string.Equals(rawPriority, "High", StringComparison.OrdinalIgnoreCase) || rawPriority == "高")
                priority = SamplePriority.High;
            else if (string.Equals(rawPriority, "Normal", StringComparison.OrdinalIgnoreCase) || rawPriority == "普通")
                priority = SamplePriority.Normal;
            else if (string.Equals(rawPriority, "Delayed", StringComparison.OrdinalIgnoreCase) || rawPriority == "延迟")
                priority = SamplePriority.Delayed;
            else
                throw new InvalidDataException($"{row}优先级无效；请填写 High、Normal、Delayed 或对应中文。");
        }

        var sample = new SampleRequest(fields[indices[0]].Trim(), fields[indices[1]].Trim(), fields[indices[2]].Trim(),
            fields[indices[3]].Trim(), fields[indices[4]].Trim(), volume,
            indices[6] < 0 ? "" : fields[indices[6]].Trim(), priority);
        try
        {
            SampleQueue.Validate(sample);
        }
        catch (ArgumentException ex)
        {
            throw new InvalidDataException($"{row}：{ex.Message}", ex);
        }
        return sample;
    }
}

internal sealed class WorkflowImport
{
    private readonly LocalWorkflow? _workflow;
    private readonly WorkflowColumn[] _columns;
    public int[] Indices { get; }

    private WorkflowImport(LocalWorkflow? workflow, WorkflowColumn[] columns, int[] indices)
    {
        _workflow = workflow;
        _columns = columns;
        Indices = indices;
    }

    public static WorkflowImport Resolve(LocalWorkflow? workflow, IReadOnlyList<string> headers, int[] standardIndices)
    {
        if (workflow is null) return new WorkflowImport(null, [], []);
        var columns = new List<WorkflowColumn> { new(workflow.ColumnName, workflow.Required, workflow.AllowedValues) };
        if (workflow.AdditionalColumns is { } additional)
        {
            if (additional.IsDefault) throw new InvalidDataException("工作流列无效。");
            columns.AddRange(additional);
        }
        if (columns.Count > 50 || columns.Any(column => column is null || string.IsNullOrWhiteSpace(column.ColumnName)) ||
            columns.Select(column => column.ColumnName).Distinct(StringComparer.OrdinalIgnoreCase).Count() != columns.Count)
            throw new InvalidDataException("工作流列无效或重复。");
        var used = standardIndices.Where(index => index >= 0).ToHashSet();
        var indices = new List<int>();
        foreach (var column in columns)
        {
            var index = -1;
            for (var i = 0; i < headers.Count; i++)
                if (string.Equals(headers[i], column.ColumnName, StringComparison.Ordinal)) { index = i; break; }
            if (index < 0 || !used.Add(index))
                throw new InvalidDataException($"工作流列“{column.ColumnName}”在文件中不存在，或已用于其他字段。");
            indices.Add(index);
        }
        return new WorkflowImport(workflow, columns.ToArray(), indices.ToArray());
    }

    public SampleRequest Apply(SampleRequest sample, IReadOnlyList<string> fields, string row)
    {
        if (_workflow is null) return sample;
        var values = _columns.Select((column, i) =>
            new WorkflowColumnValue(column.ColumnName, column.Required, fields[Indices[i]], column.AllowedValues)).ToArray();
        var snapshot = new WorkflowValue(_workflow.Name, values[0].ColumnName, values[0].Required, values[0].Value,
            _workflow.InstrumentId, values[0].AllowedValues,
            values.Length > 1 ? values.Skip(1).ToImmutableArray() : null, _workflow.AdditionalInstrumentIds);
        try { SampleQueue.Validate(sample with { Workflow = snapshot }); }
        catch (ArgumentException ex) { throw new InvalidDataException($"{row}：{ex.Message}", ex); }
        return sample with { Workflow = snapshot };
    }
}

public sealed record SampleColumnMap(string Name, string Operator, string Location, string AcquisitionMethod,
    string ResultPath, string? InjectionVolumeUl, string? Description, string? Priority = null)
{
    internal int[] Resolve(IReadOnlyList<string> headers)
    {
        string?[] names = [Name, Operator, Location, AcquisitionMethod, ResultPath, InjectionVolumeUl, Description, Priority];
        var result = new int[names.Length];
        var used = new HashSet<int>();
        for (var i = 0; i < names.Length; i++)
        {
            if (string.IsNullOrWhiteSpace(names[i]))
            {
                if (i < 5) throw new InvalidDataException("请映射全部必填字段。");
                result[i] = -1;
                continue;
            }
            var index = -1;
            for (var j = 0; j < headers.Count; j++)
            {
                if (string.Equals(headers[j], names[i], StringComparison.Ordinal))
                {
                    index = j;
                    break;
                }
            }
            if (index < 0 || !used.Add(index))
            {
                throw new InvalidDataException("映射字段不存在或重复使用。");
            }
            result[i] = index;
        }
        return result;
    }
}
