using WalkUpReplica.Core;

namespace WalkUpReplica.Tests;

public sealed class LocalConfigurationChecksTests
{
    [Fact]
    public void ReportsMissingReferencesWithoutTreatingManualInstrumentAsNonexistent()
    {
        var templates = new[]
        {
            new MethodTemplate("Scoped", "m", "r", null, WorkflowNames: "alpha\nMissing", InstrumentIds: "I1\nI3"),
            new MethodTemplate("Hidden", "m", "r", null, false, WorkflowNames: "Other")
        };
        var workflows = new[] { new LocalWorkflow("Alpha", "column", false, "I1", AdditionalInstrumentIds: "I2\ni1") };
        var profiles = new[] { new InstrumentProfile("profile", "I1", "project") };

        var warnings = LocalConfigurationChecks.FindWarnings(templates, workflows, profiles);

        Assert.Equal(5, warnings.Count);
        Assert.Contains(warnings, item => item.Name == "Scoped" && item.Message.Contains("Missing"));
        Assert.Contains(warnings, item => item.Name == "Hidden" && item.Message.Contains("Other"));
        Assert.Contains(warnings, item => item.Name == "Scoped" && item.Message.Contains("I3"));
        Assert.Contains(warnings, item => item.Name == "Alpha" && item.Message.Contains("I2") && item.Message.Contains("可手工输入"));
        Assert.Contains(warnings, item => item.Name == "Alpha" && item.Message.Contains("i1"));
    }

    [Fact]
    public void UnrestrictedAndMatchingConfigurationsHaveNoReferenceWarnings()
    {
        var templates = new[]
        {
            new MethodTemplate("All", "m", "r", null),
            new MethodTemplate("Scoped", "m", "r", null, WorkflowNames: "ALPHA")
        };
        var workflows = new[] { new LocalWorkflow("alpha", "column", false, "I1") };
        var profiles = new[] { new InstrumentProfile("profile", "I1", "project") };
        Assert.Empty(LocalConfigurationChecks.FindWarnings(templates, workflows, profiles));
    }
}
