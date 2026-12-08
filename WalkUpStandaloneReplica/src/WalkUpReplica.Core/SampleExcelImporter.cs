using System.Globalization;
using System.IO.Compression;
using NPOI.OpenXml4Net.Exceptions;
using NPOI.SS.UserModel;
using NPOI.Util;

namespace WalkUpReplica.Core;

public sealed record ExcelSheet(int Index, string Name, bool Hidden)
{
    public string Label => Hidden ? $"{Name}（隐藏）" : Name;
}

public sealed class SampleExcelImporter
{
    private const int MaxColumns = 256;
    private const long MaxFileBytes = 10 * 1024 * 1024;
    private const long MaxExpandedBytes = 64 * 1024 * 1024;
    private readonly List<(int Row, object?[] Cells)> _rows;

    private SampleExcelImporter(IReadOnlyList<string> headers, string sheetName, List<(int, object?[])> rows)
    {
        Headers = headers;
        SheetName = sheetName;
        _rows = rows;
    }

    public IReadOnlyList<string> Headers { get; }
    public string SheetName { get; }

    public static IReadOnlyList<ExcelSheet> GetSheets(Stream stream)
    {
        ValidateStream(stream);
        using var workbook = OpenWorkbook(stream);
        if (workbook.NumberOfSheets == 0) throw new InvalidDataException("Excel 文件没有工作表。");
        return Enumerable.Range(0, workbook.NumberOfSheets)
            .Select(index => new ExcelSheet(index, workbook.GetSheetName(index),
                workbook.IsSheetHidden(index) || workbook.IsSheetVeryHidden(index)))
            .ToArray();
    }

    public static SampleExcelImporter Open(Stream stream, int sheetIndex = 0)
    {
        ValidateStream(stream);
        using var workbook = OpenWorkbook(stream);
        if (workbook.NumberOfSheets == 0) throw new InvalidDataException("Excel 文件没有工作表。");
        if (sheetIndex < 0 || sheetIndex >= workbook.NumberOfSheets)
            throw new InvalidDataException("所选工作表不存在。");
        var sheet = workbook.GetSheetAt(sheetIndex);
        var headerRow = sheet.GetRow(0) ?? throw new InvalidDataException("所选工作表的第一行没有表头。");
        var width = headerRow.LastCellNum;
        if (width <= 0 || width > MaxColumns) throw new InvalidDataException("表头列数必须为 1 至 256。");
        var headers = new string[width];
        for (var col = 0; col < width; col++)
        {
            var cell = headerRow.GetCell(col);
            headers[col] = cell is { CellType: CellType.String } ? cell.StringCellValue : "";
        }
        SampleCsvImporter.ValidateHeaders(headers);

        if (sheet.LastRowNum > SampleCsvImporter.MaxSamples)
        {
            throw new InvalidDataException($"所选工作表最多允许 {SampleCsvImporter.MaxSamples} 个数据行。");
        }
        var rows = new List<(int, object?[])>();
        for (var rowIndex = 1; rowIndex <= sheet.LastRowNum; rowIndex++)
        {
            var row = sheet.GetRow(rowIndex);
            if (row is null) continue;
            var cells = new object?[width];
            var hasValue = false;
            for (var col = 0; col < row.LastCellNum; col++)
            {
                var cell = row.GetCell(col);
                if (cell is null || cell.CellType == CellType.Blank) continue;
                if (col >= width) throw new InvalidDataException($"Excel 第 {rowIndex + 1} 行含有表头范围以外的数据。");
                if (cell.CellType == CellType.Formula)
                {
                    throw new InvalidDataException($"Excel 第 {rowIndex + 1} 行包含公式；请先复制为值。");
                }
                hasValue = true;
                cells[col] = cell.CellType switch
                {
                    CellType.String => cell.StringCellValue,
                    CellType.Numeric when !DateUtil.IsCellDateFormatted(cell) => cell.NumericCellValue,
                    _ => cell.CellType
                };
            }
            if (hasValue) rows.Add((rowIndex + 1, cells));
        }
        if (rows.Count == 0) throw new InvalidDataException("所选工作表没有样品数据。");
        return new SampleExcelImporter(Array.AsReadOnly(headers), sheet.SheetName, rows);
    }

    public IReadOnlyList<SampleRequest> Read(SampleColumnMap map, LocalWorkflow? workflow = null)
    {
        ArgumentNullException.ThrowIfNull(map);
        var indices = map.Resolve(Headers);
        var workflowMapping = WorkflowImport.Resolve(workflow, Headers, indices);
        var samples = new List<SampleRequest>(_rows.Count);
        foreach (var (row, cells) in _rows)
        {
            var fields = new string[cells.Length];
            Array.Fill(fields, "");
            for (var field = 0; field < indices.Length; field++)
            {
                var index = indices[field];
                if (index < 0 || cells[index] is null) continue;
                if (cells[index] is string value)
                {
                    fields[index] = value;
                }
                else if (field == 5 && cells[index] is double number)
                {
                    try
                    {
                        fields[index] = ((decimal)number).ToString(CultureInfo.InvariantCulture);
                    }
                    catch (OverflowException ex)
                    {
                        throw new InvalidDataException($"Excel 第 {row} 行进样量超出范围。", ex);
                    }
                }
                else
                {
                    throw new InvalidDataException($"Excel 第 {row} 行的“{Headers[index]}”必须是文本" +
                        (field == 5 ? "或数字。" : "；请将该列设为文本以保留原始字符。"));
                }
            }
            foreach (var index in workflowMapping.Indices)
            {
                if (cells[index] is null) continue;
                if (cells[index] is not string value)
                    throw new InvalidDataException($"Excel 第 {row} 行的“{Headers[index]}”必须是文本；请将该列设为文本以保留原始字符。");
                fields[index] = value;
            }
            var label = $"Excel 第 {row} 行";
            samples.Add(workflowMapping.Apply(SampleCsvImporter.ParseSample(fields, indices, label), fields, label));
        }
        return samples;
    }

    private static void ValidateStream(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        if (!stream.CanSeek || stream.Position != 0 || stream.Length > MaxFileBytes)
        {
            throw new InvalidDataException("Excel 文件必须从头读取且不能超过 10 MB。");
        }
        if (stream.Length == 0) throw new InvalidDataException("Excel 文件为空。");
        CheckZipSize(stream);
    }

    private static void CheckZipSize(Stream stream)
    {
        var first = stream.ReadByte();
        var second = stream.ReadByte();
        stream.Position = 0;
        if (first != 'P' || second != 'K') return;
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true))
        {
            if (archive.Entries.Count > 2000) throw new InvalidDataException("Excel 文件包含过多压缩条目。");
            long expanded = 0;
            foreach (var entry in archive.Entries)
            {
                if (entry.Length > MaxExpandedBytes - expanded) throw new InvalidDataException("Excel 文件解压后超过 64 MB。");
                expanded += entry.Length;
            }
        }
        stream.Position = 0;
    }

    private static IWorkbook OpenWorkbook(Stream stream)
    {
        try
        {
            return WorkbookFactory.Create(stream);
        }
        catch (Exception ex) when (ex is InvalidFormatException or RecordFormatException or NPOI.EncryptedDocumentException or System.Xml.XmlException)
        {
            throw new InvalidDataException("Excel 文件损坏或格式不受支持。", ex);
        }
    }
}
