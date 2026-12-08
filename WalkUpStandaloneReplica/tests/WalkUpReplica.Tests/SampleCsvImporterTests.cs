using System.Text;
using System.Collections.Immutable;
using WalkUpReplica.Core;

namespace WalkUpReplica.Tests;

public sealed class SampleCsvImporterTests
{
    private const string Header = "Name,Operator,Location,AcquisitionMethod,ResultPath,InjectionVolumeUl,Description";

    [Fact]
    public void ReadsQuotedFieldsAndMethodVolume()
    {
        using var stream = Data("\uFEFF" + Header + "\r\n\"sample, 1\",operator,A1,method,result,,\"line 1\nline 2\"\r\nsecond,operator,A2,method,result,1.25,");
        var samples = SampleCsvImporter.Read(stream);
        Assert.Equal(2, samples.Count);
        Assert.Equal("sample, 1", samples[0].Name);
        Assert.Equal("line 1\nline 2", samples[0].Description);
        Assert.Null(samples[0].InjectionVolumeUl);
        Assert.Equal(1.25m, samples[1].InjectionVolumeUl);
        Assert.True(stream.CanRead);
    }

    [Theory]
    [InlineData("bad,header", "表头")]
    [InlineData(Header + "\nname,operator,A1,method,result,1", "字段数")]
    [InlineData(Header + "\nname,operator,A1,method,result,0,", "进样量")]
    [InlineData(Header + "\nname,operator,A1,method,result,abc,", "数字")]
    [InlineData(Header + "\n\"unclosed,operator,A1,method,result,1,", "格式")]
    [InlineData(Header, "没有样品")]
    public void RejectsInvalidInput(string csv, string expectedMessage)
    {
        using var stream = Data(csv);
        Assert.Contains(expectedMessage, Assert.Throws<InvalidDataException>(() => SampleCsvImporter.Read(stream)).Message);
    }

    [Fact]
    public void RejectsInvalidUtf8()
    {
        using var stream = new MemoryStream([0xff, 0xfe, 0x00, 0x00]);
        Assert.Contains("UTF-8", Assert.Throws<InvalidDataException>(() => SampleCsvImporter.Read(stream)).Message);
    }

    [Fact]
    public void BatchValidationIsAtomic()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"walkup-batch-{Guid.NewGuid():N}");
        var file = Path.Combine(directory, "queue.json");
        try
        {
            var queue = new SampleQueue(new QueueStore(file));
            var valid = new SampleRequest("first", "operator", "A1", "method", "result", null, "");
            Assert.Throws<ArgumentException>(() => queue.AddRange([valid, valid with { Location = "" }]));
            Assert.Empty(queue.Samples);
            Assert.False(File.Exists(file));
            queue.AddRange([valid, valid with { Name = "second" }]);
            Assert.Equal(2, new SampleQueue(new QueueStore(file)).Samples.Count);
        }
        finally
        {
            if (File.Exists(file)) File.Delete(file);
            if (File.Exists(file + ".lock")) File.Delete(file + ".lock");
            if (Directory.Exists(directory)) Directory.Delete(directory);
        }
    }

    [Fact]
    public void MapsReorderedTabDelimitedColumnsAndOptionalValues()
    {
        using var stream = Data("Position\tOwner\tSample\tResult\tMethod\tUnused\nA1\toperator\tname\tresult\tmethod\tignored");
        var map = new SampleColumnMap("Sample", "Owner", "Position", "Method", "Result", null, null);
        var sample = Assert.Single(SampleCsvImporter.Read(stream, "\t", map));
        Assert.Equal("name", sample.Name);
        Assert.Equal("A1", sample.Location);
        Assert.Null(sample.InjectionVolumeUl);
        Assert.Equal("", sample.Description);
    }

    [Fact]
    public void RejectsDuplicateHeadersAndInvalidMaps()
    {
        using var duplicate = Data("Name,Name\nx,y");
        Assert.Throws<InvalidDataException>(() => SampleCsvImporter.ReadHeaders(duplicate, ","));

        using var stream = Data(Header + "\nname,user,A1,method,result,,");
        var map = new SampleColumnMap("Name", "Name", "Location", "AcquisitionMethod", "ResultPath", null, null);
        Assert.Throws<InvalidDataException>(() => SampleCsvImporter.Read(stream, ",", map));
    }

    [Theory]
    [InlineData("HIGH", SamplePriority.High)]
    [InlineData("普通", SamplePriority.Normal)]
    [InlineData("delayed", SamplePriority.Delayed)]
    public void MappedPriorityIsParsed(string value, SamplePriority expected)
    {
        using var stream = Data($"Name,Operator,Location,AcquisitionMethod,ResultPath,Priority\nname,user,A1,method,result,{value}");
        var map = new SampleColumnMap("Name", "Operator", "Location", "AcquisitionMethod", "ResultPath", null, null, "Priority");
        Assert.Equal(expected, Assert.Single(SampleCsvImporter.Read(stream, ",", map)).Priority);
    }

    [Theory]
    [InlineData("")]
    [InlineData("urgent")]
    public void InvalidMappedPriorityRejectsWholeImport(string value)
    {
        using var stream = Data($"Name,Operator,Location,AcquisitionMethod,ResultPath,Priority\nfirst,user,A1,method,result,High\nsecond,user,A2,method,result,{value}");
        var map = new SampleColumnMap("Name", "Operator", "Location", "AcquisitionMethod", "ResultPath", null, null, "Priority");
        Assert.Contains("优先级", Assert.Throws<InvalidDataException>(() => SampleCsvImporter.Read(stream, ",", map)).Message);
    }

    [Fact]
    public void ImportsWorkflowValuesPerRowAndPreservesScope()
    {
        using var stream = Data("Name,Operator,Location,AcquisitionMethod,ResultPath,Batch,Project\n" +
            "first,user,A1,method,result,B1,P1\nsecond,user,A2,method,result,B2,P2");
        var map = new SampleColumnMap("Name", "Operator", "Location", "AcquisitionMethod", "ResultPath", null, null);
        var workflow = new LocalWorkflow("Routine", "Batch", true, "i1", null,
            ImmutableArray.Create(new WorkflowColumn("Project", true, "P1\nP2")), "i2");
        var samples = SampleCsvImporter.Read(stream, ",", map, workflow);
        Assert.Equal("B1", samples[0].Workflow!.Value);
        Assert.Equal("P2", samples[1].Workflow!.AdditionalColumns!.Value[0].Value);
        Assert.Equal("i2", samples[1].Workflow!.AdditionalInstrumentIds);
    }

    [Fact]
    public void WorkflowImportRejectsMissingReusedAndInvalidValues()
    {
        var map = new SampleColumnMap("Name", "Operator", "Location", "AcquisitionMethod", "ResultPath", null, null);
        var workflow = new LocalWorkflow("Routine", "Batch", true, null, "B1\nB2");
        using var missing = Data("Name,Operator,Location,AcquisitionMethod,ResultPath\ns,u,A1,m,r");
        Assert.Contains("Batch", Assert.Throws<InvalidDataException>(() => SampleCsvImporter.Read(missing, ",", map, workflow)).Message);
        using var reused = Data("Name,Operator,Location,AcquisitionMethod,ResultPath\ns,u,A1,m,r");
        Assert.Throws<InvalidDataException>(() => SampleCsvImporter.Read(reused, ",", map, workflow with { ColumnName = "Name" }));
        using var invalid = Data("Name,Operator,Location,AcquisitionMethod,ResultPath,Batch\ns,u,A1,m,r,B1\ns2,u,A2,m,r,B3");
        Assert.Contains("第 3 行", Assert.Throws<InvalidDataException>(() => SampleCsvImporter.Read(invalid, ",", map, workflow)).Message);
    }

    private static MemoryStream Data(string text) => new(Encoding.UTF8.GetBytes(text));
}
