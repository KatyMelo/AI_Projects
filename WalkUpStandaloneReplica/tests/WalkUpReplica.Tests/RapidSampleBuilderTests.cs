using WalkUpReplica.Core;

namespace WalkUpReplica.Tests;

public sealed class RapidSampleBuilderTests
{
    private static SampleRequest Common => new("Batch", "Operator", "", "Method", "Results", null, "note");

    [Fact]
    public void BuildsSamplesForExplicitPositionsWithSharedFields()
    {
        var samples = RapidSampleBuilder.Build(Common with { Priority = SamplePriority.High }, [" A1 ", "A2"]);
        Assert.Equal(["Batch-001", "Batch-002"], samples.Select(sample => sample.Name));
        Assert.Equal(["A1", "A2"], samples.Select(sample => sample.Location));
        Assert.All(samples, sample =>
        {
            Assert.Equal("Method", sample.AcquisitionMethod);
            Assert.Null(sample.InjectionVolumeUl);
            Assert.Equal(SamplePriority.High, sample.Priority);
        });
    }

    [Fact]
    public void RejectsBlankAndRepeatedPositionsAndMissingSharedData()
    {
        Assert.Throws<ArgumentException>(() => RapidSampleBuilder.Build(Common, []));
        Assert.Throws<ArgumentException>(() => RapidSampleBuilder.Build(Common, ["A1", "a1"]));
        Assert.Throws<ArgumentException>(() => RapidSampleBuilder.Build(Common, ["A1", " "]));
        Assert.Throws<ArgumentException>(() => RapidSampleBuilder.Build(Common with { AcquisitionMethod = "" }, ["A1"]));
    }

    [Fact]
    public void RejectsBatchesOverLimit()
    {
        var positions = Enumerable.Range(1, 1001).Select(i => $"P{i}").ToArray();
        Assert.Equal(1000, RapidSampleBuilder.Build(Common, positions.Take(1000).ToArray()).Count);
        Assert.Throws<ArgumentException>(() => RapidSampleBuilder.Build(Common, positions));
    }
}
