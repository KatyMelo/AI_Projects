using WalkUpReplica.Core;

namespace WalkUpReplica.Tests;

public sealed class MethodTemplatesTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"walkup-methods-{Guid.NewGuid():N}");
    private string PathName => Path.Combine(_directory, "methods.json");

    [Fact]
    public void AddsPersistsAndRemovesTemplate()
    {
        var templates = new MethodTemplates(PathName);
        templates.Add(new MethodTemplate("Routine", "method", "results", null));
        var reloaded = new MethodTemplates(PathName);
        Assert.Equal("method", Assert.Single(reloaded.Items).AcquisitionMethod);
        reloaded.Remove("routine");
        Assert.Empty(new MethodTemplates(PathName).Items);
    }

    [Fact]
    public void RejectsDuplicateAndInvalidTemplatesWithoutChangingStore()
    {
        var templates = new MethodTemplates(PathName);
        templates.Add(new MethodTemplate("Routine", "method", "results", 1m));
        Assert.Throws<ArgumentException>(() => templates.Add(new MethodTemplate(" routine ", "other", "results", null)));
        Assert.Throws<ArgumentException>(() => templates.Add(new MethodTemplate("second", "", "results", null)));
        Assert.Throws<ArgumentException>(() => templates.Add(new MethodTemplate("second", "method", "results", 0m)));
        Assert.Single(new MethodTemplates(PathName).Items);
    }

    [Fact]
    public void RejectsCorruptTemplateData()
    {
        Directory.CreateDirectory(_directory);
        File.WriteAllText(PathName, """{"Version":1,"Templates":[{"Name":" ","AcquisitionMethod":"x","ResultPath":"y"}]}""");
        Assert.Throws<InvalidDataException>(() => new MethodTemplates(PathName));
    }

    [Fact]
    public void UpdatesTemplateWithoutChangingOtherTemplates()
    {
        var templates = new MethodTemplates(PathName);
        templates.Add(new MethodTemplate("Routine", "method", "results", null));
        templates.Add(new MethodTemplate("Other", "other", "results", 1m));
        templates.Update("routine", new MethodTemplate(" Revised ", "new method", "new results", 2m));
        var reloaded = new MethodTemplates(PathName);
        Assert.Equal(new MethodTemplate("Revised", "new method", "new results", 2m), reloaded.Items[0]);
        Assert.Equal("Other", reloaded.Items[1].Name);
    }

    [Fact]
    public void RejectsConflictingOrInvalidUpdatesWithoutChangingFile()
    {
        var templates = new MethodTemplates(PathName);
        templates.Add(new MethodTemplate("First", "method", "results", null));
        templates.Add(new MethodTemplate("Second", "method", "results", null));
        Assert.Throws<ArgumentException>(() => templates.Update("First", new MethodTemplate(" second ", "m", "r", null)));
        Assert.Throws<ArgumentException>(() => templates.Update("First", new MethodTemplate("First", "", "r", null)));
        Assert.Throws<InvalidOperationException>(() => templates.Update("missing", new MethodTemplate("New", "m", "r", null)));
        Assert.Equal(new[] { "First", "Second" }, new MethodTemplates(PathName).Items.Select(t => t.Name));
    }

    [Fact]
    public void HiddenTemplatesRemainManageableButAreNotAvailableInTheEntryList()
    {
        var templates = new MethodTemplates(PathName);
        templates.Add(new MethodTemplate("Routine", "method", "results", null));
        templates.Add(new MethodTemplate("Equilibration", "other", "results", null, false));
        var loaded = new MethodTemplates(PathName);
        Assert.Equal(2, loaded.Items.Count);
        Assert.Equal("Routine", Assert.Single(loaded.AvailableItems).Name);
        loaded.Update("Equilibration", loaded.Items[1] with { AvailableForSubmission = true });
        Assert.Equal(2, new MethodTemplates(PathName).AvailableItems.Count);
    }

    [Fact]
    public void OldTemplatesMigrateAsAvailableAndCurrentFilesRequireAvailability()
    {
        Directory.CreateDirectory(_directory);
        const string old = """{"Version":1,"Templates":[{"Name":"Routine","AcquisitionMethod":"m","ResultPath":"r","InjectionVolumeUl":null}]}""";
        File.WriteAllText(PathName, old);
        var templates = new MethodTemplates(PathName);
        Assert.True(Assert.Single(templates.Items).AvailableForSubmission);
        templates.Update("Routine", templates.Items[0]);
        Assert.True(Assert.Single(new MethodTemplates(PathName).Items).AvailableForSubmission);
        var invalid = old.Replace("\"Version\":1", "\"Version\":2");
        File.WriteAllText(PathName, invalid);
        Assert.Throws<InvalidDataException>(() => new MethodTemplates(PathName));
        Assert.Equal(invalid, File.ReadAllText(PathName));
    }

    [Fact]
    public void EstimatedRuntimePersistsAndRejectsNonPositiveValues()
    {
        var templates = new MethodTemplates(PathName);
        templates.Add(new MethodTemplate("Routine", "method", "results", null, true, 12.5m));
        Assert.Equal(12.5m, Assert.Single(new MethodTemplates(PathName).Items).EstimatedRuntimeMinutes);
        Assert.Throws<ArgumentException>(() => templates.Update("Routine", templates.Items[0] with { EstimatedRuntimeMinutes = 0 }));
        Assert.Equal(12.5m, Assert.Single(new MethodTemplates(PathName).Items).EstimatedRuntimeMinutes);
    }

    [Fact]
    public void VersionTwoRuntimeIsUnknownAndCurrentVersionRequiresField()
    {
        Directory.CreateDirectory(_directory);
        const string old = """{"Version":2,"Templates":[{"Name":"Routine","AcquisitionMethod":"m","ResultPath":"r","InjectionVolumeUl":null,"AvailableForSubmission":true}]}""";
        File.WriteAllText(PathName, old);
        var templates = new MethodTemplates(PathName);
        Assert.Null(Assert.Single(templates.Items).EstimatedRuntimeMinutes);
        templates.Update("Routine", templates.Items[0]);
        Assert.Null(Assert.Single(new MethodTemplates(PathName).Items).EstimatedRuntimeMinutes);
        var invalid = old.Replace("\"Version\":2", "\"Version\":3");
        File.WriteAllText(PathName, invalid);
        Assert.Throws<InvalidDataException>(() => new MethodTemplates(PathName));
        Assert.Equal(invalid, File.ReadAllText(PathName));
    }

    [Fact]
    public void WorkflowScopeFiltersOnlyTheAvailableTemplateList()
    {
        var templates = new MethodTemplates(PathName);
        templates.Add(new MethodTemplate("All", "method", "results", null));
        templates.Add(new MethodTemplate("Scoped", "method", "results", null, true, null, " Alpha \r\nBeta "));
        templates.Add(new MethodTemplate("Hidden", "method", "results", null, false, null, "Alpha"));
        var loaded = new MethodTemplates(PathName);
        Assert.Equal("Alpha\nBeta", loaded.Items[1].WorkflowNames);
        Assert.Equal(new[] { "All" }, loaded.AvailableForWorkflow(null).Select(t => t.Name));
        Assert.Equal(new[] { "All", "Scoped" }, loaded.AvailableForWorkflow("alpha").Select(t => t.Name));
        Assert.Equal(new[] { "All", "Scoped" }, loaded.AvailableForWorkflow("Beta").Select(t => t.Name));
        Assert.Equal(new[] { "All" }, loaded.AvailableForWorkflow("Other").Select(t => t.Name));
    }

    [Theory]
    [InlineData("Alpha\nalpha")]
    [InlineData("Alpha\n")]
    [InlineData("Two words")]
    public void InvalidWorkflowScopeDoesNotOverwriteTemplates(string scope)
    {
        var templates = new MethodTemplates(PathName);
        templates.Add(new MethodTemplate("Existing", "method", "results", null));
        Assert.Throws<ArgumentException>(() => templates.Update("Existing", templates.Items[0] with { WorkflowNames = scope }));
        Assert.Null(Assert.Single(new MethodTemplates(PathName).Items).WorkflowNames);
    }

    [Fact]
    public void VersionThreeMigratesToUnrestrictedScopeAndVersionFourRequiresScope()
    {
        Directory.CreateDirectory(_directory);
        const string old = """{"Version":3,"Templates":[{"Name":"Routine","AcquisitionMethod":"m","ResultPath":"r","InjectionVolumeUl":null,"AvailableForSubmission":true,"EstimatedRuntimeMinutes":12}]}""";
        File.WriteAllText(PathName, old);
        var templates = new MethodTemplates(PathName);
        Assert.Null(Assert.Single(templates.Items).WorkflowNames);
        templates.Update("Routine", templates.Items[0]);
        var reloaded = new MethodTemplates(PathName);
        Assert.Equal(12m, Assert.Single(reloaded.AvailableForWorkflow("Any")).EstimatedRuntimeMinutes);
        var invalid = old.Replace("\"Version\":3", "\"Version\":4");
        File.WriteAllText(PathName, invalid);
        Assert.Throws<InvalidDataException>(() => new MethodTemplates(PathName));
        Assert.Equal(invalid, File.ReadAllText(PathName));
    }

    [Fact]
    public void InvalidPersistedWorkflowScopeIsRejectedWithoutOverwrite()
    {
        Directory.CreateDirectory(_directory);
        const string invalid = """{"Version":4,"Templates":[{"Name":"Routine","AcquisitionMethod":"m","ResultPath":"r","InjectionVolumeUl":null,"AvailableForSubmission":true,"EstimatedRuntimeMinutes":null,"WorkflowNames":"Alpha\nalpha"}]}""";
        File.WriteAllText(PathName, invalid);
        Assert.Throws<InvalidDataException>(() => new MethodTemplates(PathName));
        Assert.Equal(invalid, File.ReadAllText(PathName));
    }

    [Fact]
    public void MethodPriorityAndDescriptionPersistWithoutChangingSubmissionOrder()
    {
        var templates = new MethodTemplates(PathName);
        templates.Add(new MethodTemplate("First", "m1", "r", null, MethodPriority: 9, Description: "routine"));
        templates.Add(new MethodTemplate("Second", "m2", "r", null, MethodPriority: 1));
        var loaded = new MethodTemplates(PathName);
        Assert.Equal(new[] { "First", "Second" }, loaded.AvailableItems.Select(item => item.Name));
        Assert.Equal(9, loaded.Items[0].MethodPriority);
        Assert.Equal("routine", loaded.Items[0].Description);
        Assert.Equal(1, loaded.Items[1].MethodPriority);
        Assert.Throws<ArgumentException>(() => loaded.Update("First", loaded.Items[0] with { MethodPriority = 0 }));
        Assert.Throws<ArgumentException>(() => loaded.Update("First", loaded.Items[0] with { MethodPriority = 10 }));
        Assert.Equal(9, new MethodTemplates(PathName).Items[0].MethodPriority);
    }

    [Fact]
    public void VersionFourMigratesAndVersionFiveRequiresNewFields()
    {
        Directory.CreateDirectory(_directory);
        const string old = """{"Version":4,"Templates":[{"Name":"Routine","AcquisitionMethod":"m","ResultPath":"r","InjectionVolumeUl":null,"AvailableForSubmission":true,"EstimatedRuntimeMinutes":null,"WorkflowNames":null}]}""";
        File.WriteAllText(PathName, old);
        var templates = new MethodTemplates(PathName);
        Assert.Null(templates.Items[0].MethodPriority);
        Assert.Null(templates.Items[0].Description);
        templates.Update("Routine", templates.Items[0]);
        Assert.Null(new MethodTemplates(PathName).Items[0].MethodPriority);
        var invalid = old.Replace("\"Version\":4", "\"Version\":5");
        File.WriteAllText(PathName, invalid);
        Assert.Throws<InvalidDataException>(() => new MethodTemplates(PathName));
        Assert.Equal(invalid, File.ReadAllText(PathName));
    }

    [Fact]
    public void InstrumentScopePersistsAndVersionFiveMigratesAsUnrestricted()
    {
        Directory.CreateDirectory(_directory);
        const string old = """{"Version":5,"Templates":[{"Name":"Routine","AcquisitionMethod":"m","ResultPath":"r","InjectionVolumeUl":null,"AvailableForSubmission":true,"EstimatedRuntimeMinutes":null,"WorkflowNames":null,"MethodPriority":2,"Description":null}]}""";
        File.WriteAllText(PathName, old);
        var templates = new MethodTemplates(PathName);
        Assert.Null(templates.Items[0].InstrumentIds);
        templates.Update("Routine", templates.Items[0] with { InstrumentIds = " I1 \r\nI2 " });
        Assert.Equal("I1\nI2", new MethodTemplates(PathName).Items[0].InstrumentIds);
        Assert.Throws<ArgumentException>(() => templates.Update("Routine", templates.Items[0] with { InstrumentIds = "I1\nI1" }));
        var invalid = old.Replace("\"Version\":5", "\"Version\":6");
        File.WriteAllText(PathName, invalid);
        Assert.Throws<InvalidDataException>(() => new MethodTemplates(PathName));
    }

    public void Dispose()
    {
        if (File.Exists(PathName)) File.Delete(PathName);
        if (Directory.Exists(_directory)) Directory.Delete(_directory);
    }
}
