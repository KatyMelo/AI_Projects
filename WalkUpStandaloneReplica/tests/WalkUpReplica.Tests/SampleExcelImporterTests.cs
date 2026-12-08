using NPOI.HSSF.UserModel;
using NPOI.SS.UserModel;
using NPOI.XSSF.UserModel;
using WalkUpReplica.Core;

namespace WalkUpReplica.Tests;

public sealed class SampleExcelImporterTests
{
    private static readonly string[] Headers = ["Position", "Owner", "Sample", "Result", "Method", "Volume"];
    private static readonly SampleColumnMap Map = new("Sample", "Owner", "Position", "Method", "Result", "Volume", null);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ReadsMappedFirstSheetFromXlsAndXlsx(bool xlsx)
    {
        using var file = Workbook(xlsx, sheet =>
        {
            var row = sheet.CreateRow(1);
            row.CreateCell(0).SetCellValue("001");
            row.CreateCell(1).SetCellValue("operator");
            row.CreateCell(2).SetCellValue("sample");
            row.CreateCell(3).SetCellValue("result");
            row.CreateCell(4).SetCellValue("method");
            row.CreateCell(5).SetCellValue(1.25);
        });
        var workbook = SampleExcelImporter.Open(file);
        var item = Assert.Single(workbook.Read(Map));
        Assert.Equal("samples", workbook.SheetName);
        Assert.Equal("001", item.Location);
        Assert.Equal("sample", item.Name);
        Assert.Equal(1.25m, item.InjectionVolumeUl);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RejectsFormulaCellsRatherThanUsingCachedResults(bool xlsx)
    {
        using var file = Workbook(xlsx, sheet => sheet.CreateRow(1).CreateCell(5).SetCellFormula("1+1"));
        Assert.Contains("公式", Assert.Throws<InvalidDataException>(() => SampleExcelImporter.Open(file)).Message);
    }

    [Fact]
    public void RejectsNumericSampleIdentifiersToAvoidLosingLeadingZeroes()
    {
        using var file = Workbook(true, sheet =>
        {
            var row = sheet.CreateRow(1);
            row.CreateCell(0).SetCellValue(1);
            row.CreateCell(1).SetCellValue("operator");
            row.CreateCell(2).SetCellValue("sample");
            row.CreateCell(3).SetCellValue("result");
            row.CreateCell(4).SetCellValue("method");
        });
        var workbook = SampleExcelImporter.Open(file);
        Assert.Contains("必须是文本", Assert.Throws<InvalidDataException>(() => workbook.Read(Map)).Message);
    }

    [Fact]
    public void RejectsInvalidRowsAndDuplicateHeaders()
    {
        using var invalid = Workbook(false, sheet =>
        {
            var row = sheet.CreateRow(1);
            row.CreateCell(0).SetCellValue("A1");
            row.CreateCell(1).SetCellValue("operator");
            row.CreateCell(2).SetCellValue("sample");
            row.CreateCell(3).SetCellValue("result");
            row.CreateCell(4).SetCellValue("method");
            row.CreateCell(5).SetCellValue(0);
        });
        Assert.Contains("进样量", Assert.Throws<InvalidDataException>(() => SampleExcelImporter.Open(invalid).Read(Map)).Message);

        using var duplicate = Workbook(true, sheet =>
        {
            sheet.GetRow(0).GetCell(1).SetCellValue("Position");
        });
        Assert.Contains("表头", Assert.Throws<InvalidDataException>(() => SampleExcelImporter.Open(duplicate)).Message);
    }

    [Fact]
    public void RejectsDataBeyondHeaderAndOversizedInput()
    {
        using var file = Workbook(true, sheet => sheet.CreateRow(1).CreateCell(6).SetCellValue("unexpected"));
        Assert.Contains("表头范围", Assert.Throws<InvalidDataException>(() => SampleExcelImporter.Open(file)).Message);
        using var oversized = new MemoryStream(new byte[10 * 1024 * 1024 + 1]);
        Assert.Contains("10 MB", Assert.Throws<InvalidDataException>(() => SampleExcelImporter.Open(oversized)).Message);
    }

    [Fact]
    public void ReportsCorruptWorkbookAsInvalidInput()
    {
        using var file = new MemoryStream(System.Text.Encoding.UTF8.GetBytes("not an Excel workbook"));
        Assert.Throws<InvalidDataException>(() => SampleExcelImporter.Open(file));
    }

    [Fact]
    public void ReportsEmptyWorkbookAsInvalidInput()
    {
        using var file = new MemoryStream();
        Assert.Throws<InvalidDataException>(() => SampleExcelImporter.Open(file));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SelectsRequestedSheetAndReportsHiddenSheets(bool xlsx)
    {
        using IWorkbook book = xlsx ? new XSSFWorkbook() : new HSSFWorkbook();
        book.CreateSheet("first").CreateRow(0).CreateCell(0).SetCellValue("unused");
        var second = book.CreateSheet("second");
        var header = second.CreateRow(0);
        for (var i = 0; i < Headers.Length; i++) header.CreateCell(i).SetCellValue(Headers[i]);
        var row = second.CreateRow(1);
        row.CreateCell(0).SetCellValue("A1");
        row.CreateCell(1).SetCellValue("user");
        row.CreateCell(2).SetCellValue("second sheet sample");
        row.CreateCell(3).SetCellValue("result");
        row.CreateCell(4).SetCellValue("method");
        book.SetSheetHidden(1, SheetVisibility.Hidden);
        using var contents = new MemoryStream();
        book.Write(contents, leaveOpen: true);
        var bytes = contents.ToArray();
        using var listStream = new MemoryStream(bytes);
        var sheets = SampleExcelImporter.GetSheets(listStream);
        Assert.Equal(new[] { "first", "second" }, sheets.Select(sheet => sheet.Name));
        Assert.True(sheets[1].Hidden);
        using var selectedStream = new MemoryStream(bytes);
        var selected = SampleExcelImporter.Open(selectedStream, sheets[1].Index);
        Assert.Equal("second", selected.SheetName);
        Assert.Equal("second sheet sample", Assert.Single(selected.Read(Map)).Name);
        using var invalid = new MemoryStream(bytes);
        Assert.Throws<InvalidDataException>(() => SampleExcelImporter.Open(invalid, 2));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ImportsMappedExcelPriority(bool xlsx)
    {
        using var file = Workbook(xlsx, sheet =>
        {
            sheet.GetRow(0).CreateCell(6).SetCellValue("Priority");
            var row = sheet.CreateRow(1);
            row.CreateCell(0).SetCellValue("A1");
            row.CreateCell(1).SetCellValue("user");
            row.CreateCell(2).SetCellValue("sample");
            row.CreateCell(3).SetCellValue("result");
            row.CreateCell(4).SetCellValue("method");
            row.CreateCell(6).SetCellValue("高");
        });
        var importer = SampleExcelImporter.Open(file);
        Assert.Equal(SamplePriority.High, Assert.Single(importer.Read(Map with { Priority = "Priority" })).Priority);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ImportsWorkflowTextAndRejectsNumericValues(bool xlsx)
    {
        using var file = Workbook(xlsx, sheet =>
        {
            sheet.GetRow(0).CreateCell(6).SetCellValue("Batch");
            var row = sheet.CreateRow(1);
            row.CreateCell(0).SetCellValue("A1");
            row.CreateCell(1).SetCellValue("user");
            row.CreateCell(2).SetCellValue("sample");
            row.CreateCell(3).SetCellValue("result");
            row.CreateCell(4).SetCellValue("method");
            row.CreateCell(6).SetCellValue("001");
        });
        var importer = SampleExcelImporter.Open(file);
        var workflow = new LocalWorkflow("Routine", "Batch", true);
        Assert.Equal("001", Assert.Single(importer.Read(Map, workflow)).Workflow!.Value);

        using var numeric = Workbook(xlsx, sheet =>
        {
            sheet.GetRow(0).CreateCell(6).SetCellValue("Batch");
            var row = sheet.CreateRow(1);
            row.CreateCell(0).SetCellValue("A1");
            row.CreateCell(1).SetCellValue("user");
            row.CreateCell(2).SetCellValue("sample");
            row.CreateCell(3).SetCellValue("result");
            row.CreateCell(4).SetCellValue("method");
            row.CreateCell(6).SetCellValue(1);
        });
        Assert.Contains("必须是文本", Assert.Throws<InvalidDataException>(() => SampleExcelImporter.Open(numeric).Read(Map, workflow)).Message);
    }

    private static MemoryStream Workbook(bool xlsx, Action<ISheet> populate)
    {
        using IWorkbook book = xlsx ? new XSSFWorkbook() : new HSSFWorkbook();
        var sheet = book.CreateSheet("samples");
        var header = sheet.CreateRow(0);
        for (var i = 0; i < Headers.Length; i++) header.CreateCell(i).SetCellValue(Headers[i]);
        populate(sheet);
        book.CreateSheet("ignored").CreateRow(0).CreateCell(0).SetCellValue("not a sample");
        var stream = new MemoryStream();
        book.Write(stream, leaveOpen: true);
        stream.Position = 0;
        return stream;
    }
}
