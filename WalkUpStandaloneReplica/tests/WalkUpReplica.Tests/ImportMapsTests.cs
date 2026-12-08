using WalkUpReplica.Core;

namespace WalkUpReplica.Tests;

public sealed class ImportMapsTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"walkup-maps-{Guid.NewGuid():N}");
    private string PathName => Path.Combine(_directory, "maps.json");
    private static SampleColumnMap Columns => new("Sample", "User", "Location", "Method", "Result", null, null);

    [Fact]
    public void SavesLoadsAndRemovesMapping()
    {
        var maps = new ImportMaps(PathName);
        maps.Add(new NamedImportMap("Routine", Columns));
        var reloaded = new ImportMaps(PathName);
        Assert.Equal(Columns, Assert.Single(reloaded.Items).Columns);
        reloaded.Remove("routine");
        Assert.Empty(new ImportMaps(PathName).Items);
    }

    [Fact]
    public void RejectsDuplicateNameAndColumnWithoutChangingStore()
    {
        var maps = new ImportMaps(PathName);
        maps.Add(new NamedImportMap("Routine", Columns));
        Assert.Throws<ArgumentException>(() => maps.Add(new NamedImportMap(" routine ", Columns)));
        Assert.Throws<ArgumentException>(() => maps.Add(new NamedImportMap("Other", Columns with { Operator = "Sample" })));
        Assert.Throws<ArgumentException>(() => maps.Add(new NamedImportMap("Other", Columns with { ResultPath = "" })));
        Assert.Throws<ArgumentException>(() => maps.Add(new NamedImportMap("Other", Columns with { Priority = "Sample" })));
        Assert.Single(new ImportMaps(PathName).Items);
    }

    [Fact]
    public void LoadsOldMapAndPersistsPriorityMapping()
    {
        Directory.CreateDirectory(_directory);
        File.WriteAllText(PathName, """{"Version":1,"Maps":[{"Name":"old","Columns":{"Name":"Sample","Operator":"User","Location":"Location","AcquisitionMethod":"Method","ResultPath":"Result","InjectionVolumeUl":null,"Description":null}}]}""");
        var maps = new ImportMaps(PathName);
        Assert.Null(Assert.Single(maps.Items).Columns.Priority);
        maps.Add(new NamedImportMap("new", Columns with { Priority = "Priority" }));
        var reloaded = new ImportMaps(PathName);
        Assert.Equal("Priority", reloaded.Items[1].Columns.Priority);
    }

    [Fact]
    public void UpdatedMappingIsUsedByImporter()
    {
        var maps = new ImportMaps(PathName);
        maps.Add(new NamedImportMap("Routine", Columns));
        maps.Update("routine", new NamedImportMap(" Revised ", Columns with { Name = "SampleID" }));
        var reloaded = new ImportMaps(PathName);
        using var stream = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(
            "SampleID,User,Location,Method,Result\nSample1,Person,A1,method,result\n"));
        var samples = SampleCsvImporter.Read(stream, ",", Assert.Single(reloaded.Items).Columns);
        Assert.Equal("Sample1", Assert.Single(samples).Name);
        Assert.Equal("Revised", Assert.Single(reloaded.Items).Name);
    }

    [Fact]
    public void RejectsConflictingAndInvalidUpdatesWithoutChangingSavedMaps()
    {
        var maps = new ImportMaps(PathName);
        maps.Add(new NamedImportMap("First", Columns));
        maps.Add(new NamedImportMap("Second", Columns));
        Assert.Throws<ArgumentException>(() => maps.Update("First", new NamedImportMap(" second ", Columns)));
        Assert.Throws<ArgumentException>(() => maps.Update("First", new NamedImportMap("First", Columns with { Operator = "Sample" })));
        Assert.Throws<InvalidOperationException>(() => maps.Update("missing", new NamedImportMap("New", Columns)));
        Assert.Equal(new[] { "First", "Second" }, new ImportMaps(PathName).Items.Select(m => m.Name));
    }

    [Fact]
    public void RejectsCorruptMapFileWithoutOverwriting()
    {
        Directory.CreateDirectory(_directory);
        const string data = """{"Version":1,"Maps":[{"Name":"broken","Columns":null}]}""";
        File.WriteAllText(PathName, data);
        Assert.Throws<InvalidDataException>(() => new ImportMaps(PathName));
        Assert.Equal(data, File.ReadAllText(PathName));
    }

    public void Dispose()
    {
        if (File.Exists(PathName)) File.Delete(PathName);
        if (Directory.Exists(_directory)) Directory.Delete(_directory);
    }
}
