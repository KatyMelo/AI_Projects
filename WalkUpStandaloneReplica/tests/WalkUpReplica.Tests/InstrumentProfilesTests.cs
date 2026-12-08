using WalkUpReplica.Core;

namespace WalkUpReplica.Tests;

public sealed class InstrumentProfilesTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"walkup-profiles-{Guid.NewGuid():N}");
    private string PathName => Path.Combine(_directory, "profiles.json");

    [Fact]
    public void AddsEditsAndRemovesPersistentProfiles()
    {
        var profiles = new InstrumentProfiles(PathName);
        profiles.Save(new InstrumentProfile(" Lab ", " instrument ", " project "));
        var reloaded = new InstrumentProfiles(PathName);
        Assert.Equal(new InstrumentProfile("Lab", "instrument", "project"), Assert.Single(reloaded.Items));
        reloaded.Save(new InstrumentProfile("New name", "i2", "p2"), "Lab");
        Assert.Equal(new InstrumentProfile("New name", "i2", "p2"), Assert.Single(new InstrumentProfiles(PathName).Items));
        reloaded.Remove("new NAME");
        Assert.Empty(new InstrumentProfiles(PathName).Items);
    }

    [Fact]
    public void InvalidAndDuplicateEditsDoNotChangeSavedData()
    {
        var profiles = new InstrumentProfiles(PathName);
        profiles.Save(new InstrumentProfile("One", "i1", "p1"));
        profiles.Save(new InstrumentProfile("Two", "i2", "p2"));
        Assert.Throws<ArgumentException>(() => profiles.Save(new InstrumentProfile(" one ", "i", "p"), "Two"));
        Assert.Throws<ArgumentException>(() => profiles.Save(new InstrumentProfile("Three", "", "p")));
        Assert.Throws<InvalidOperationException>(() => profiles.Save(new InstrumentProfile("Three", "i", "p"), "missing"));
        Assert.Equal(2, new InstrumentProfiles(PathName).Items.Count);
        Assert.Equal(2, profiles.Items.Count);
    }

    [Theory]
    [InlineData("""{"Version":2,"Profiles":[]}""")]
    [InlineData("""{"Version":1,"Profiles":[{"Name":"x","InstrumentId":"","ProjectId":"p"}]}""")]
    [InlineData("""{"Version":1,"Profiles":[{"Name":"x","InstrumentId":"i","ProjectId":"p"},{"Name":" X ","InstrumentId":"i","ProjectId":"p"}]}""")]
    public void RejectsInvalidFileWithoutOverwritingIt(string json)
    {
        Directory.CreateDirectory(_directory);
        File.WriteAllText(PathName, json);
        Assert.Throws<InvalidDataException>(() => new InstrumentProfiles(PathName));
        Assert.Equal(json, File.ReadAllText(PathName));
    }

    [Fact]
    public void RejectsMissingRequiredFieldsWithoutOverwritingFile()
    {
        const string json = """{"Version":1,"Profiles":[{"Name":"x","InstrumentId":"i"}]}""";
        Directory.CreateDirectory(_directory);
        File.WriteAllText(PathName, json);
        Assert.Throws<System.Text.Json.JsonException>(() => new InstrumentProfiles(PathName));
        Assert.Equal(json, File.ReadAllText(PathName));
    }

    [Fact]
    public void SaveFailureDoesNotChangeMemory()
    {
        Directory.CreateDirectory(_directory);
        var blocked = Path.Combine(_directory, "not-a-directory");
        File.WriteAllText(blocked, "occupied");
        var profiles = new InstrumentProfiles(Path.Combine(blocked, "profiles.json"));
        Assert.ThrowsAny<IOException>(() => profiles.Save(new InstrumentProfile("x", "i", "p")));
        Assert.Empty(profiles.Items);
        File.Delete(blocked);
    }

    public void Dispose()
    {
        if (File.Exists(PathName)) File.Delete(PathName);
        if (Directory.Exists(_directory)) Directory.Delete(_directory);
    }
}
