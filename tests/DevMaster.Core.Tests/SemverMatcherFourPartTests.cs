using DevMaster.Core.Validation;

namespace DevMaster.Core.Tests;

public sealed class SemverMatcherFourPartTests
{
    [Fact]
    public void ParseSemver_ComparesFourPartVersionsCorrectly()
    {
        var older = SemverMatcher.ParseSemver("1.2.3.4");
        var newer = SemverMatcher.ParseSemver("1.2.3.5");

        Assert.NotNull(older);
        Assert.NotNull(newer);
        Assert.Equal(4, older!.Revision);
        Assert.Equal(5, newer!.Revision);
        Assert.True(newer.CompareTo(older) > 0);
        Assert.True(older.CompareTo(newer) < 0);
    }

    [Fact]
    public void ParseSemver_ComparesMixedThreeAndFourPartVersions()
    {
        var threePart = SemverMatcher.ParseSemver("1.2.3");
        var fourPartZero = SemverMatcher.ParseSemver("1.2.3.0");
        var fourPartOne = SemverMatcher.ParseSemver("1.2.3.1");
        var higherPatch = SemverMatcher.ParseSemver("1.2.4");

        Assert.NotNull(threePart);
        Assert.NotNull(fourPartZero);
        Assert.NotNull(fourPartOne);
        Assert.NotNull(higherPatch);

        Assert.Equal(0, threePart!.CompareTo(fourPartZero));
        Assert.True(fourPartOne!.CompareTo(threePart) > 0);
        Assert.True(higherPatch!.CompareTo(fourPartOne) > 0);
    }
}
