using WalkUpReplica.Core;

namespace WalkUpReplica.Tests;

public sealed class TrayPreviewTests
{
    [Fact]
    public void GroupsLocalRecordsByPositionAndListsUnmatched()
    {
        var first = Sample("first", "a01", DispatchStatus.Pending);
        var duplicate = Sample("second", "A1", DispatchStatus.Unknown);
        var last = Sample("last", "B2", DispatchStatus.Reviewed);
        var unmatched = Sample("external", "P1-A1", DispatchStatus.Pending);
        var outside = Sample("outside", "C1", DispatchStatus.Pending);
        var preview = TrayPreviewBuilder.Build([first, duplicate, last, unmatched, outside], 2, 2);

        Assert.Equal(new[] { first, duplicate }, preview.Records[new TrayPosition(0, 1)]);
        Assert.Equal(last, Assert.Single(preview.Records[new TrayPosition(1, 2)]));
        Assert.Equal(new[] { unmatched, outside }, preview.Unmatched);
        Assert.False(preview.Records.ContainsKey(new TrayPosition(0, 2)));
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(27, 1)]
    [InlineData(1, 0)]
    [InlineData(1, 31)]
    public void RejectsUnsupportedDimensions(int rows, int columns)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => TrayPreviewBuilder.Build([], rows, columns));
    }

    [Theory]
    [InlineData("A0")]
    [InlineData("A-1")]
    [InlineData("1A")]
    [InlineData("A1.0")]
    [InlineData("A2147483648")]
    public void KeepsUnrecognizedLocationsInUnmatchedList(string location)
    {
        var sample = Sample("sample", location, DispatchStatus.Pending);
        var preview = TrayPreviewBuilder.Build([sample], 1, 1);
        Assert.Equal(sample, Assert.Single(preview.Unmatched));
        Assert.Empty(preview.Records);
    }

    private static QueuedSample Sample(string name, string location, DispatchStatus status) =>
        new(Guid.NewGuid(), DateTimeOffset.UtcNow, new SampleRequest(name, "operator", location, "method", "result", null, ""), status);
}
