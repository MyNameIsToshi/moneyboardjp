using MoneyBoardShared;
using Xunit;

namespace MoneyBoardShared.Tests;

public class AppVersionMathTests
{
    // ── FormatDisplayVersion ──
    [Fact]
    public void FormatDisplayVersion_PrependsV()
    {
        Assert.Equal("v2.15.0", AppVersionMath.FormatDisplayVersion("2.15.0"));
    }

    [Fact]
    public void FormatDisplayVersion_StripsSourceLinkBuildMeta()
    {
        Assert.Equal("v2.15.0", AppVersionMath.FormatDisplayVersion("2.15.0+abcdef123456"));
    }

    [Fact]
    public void FormatDisplayVersion_NullOrEmpty_EmptyString()
    {
        Assert.Equal("", AppVersionMath.FormatDisplayVersion(null));
        Assert.Equal("", AppVersionMath.FormatDisplayVersion(""));
    }

    // ── ShouldNotifyUpdate ──
    [Fact]
    public void ShouldNotifyUpdate_FirstLaunch_NoLastSeen_False()
    {
        Assert.False(AppVersionMath.ShouldNotifyUpdate(null, "v2.15.0"));
        Assert.False(AppVersionMath.ShouldNotifyUpdate("", "v2.15.0"));
    }

    [Fact]
    public void ShouldNotifyUpdate_SameVersion_False()
    {
        Assert.False(AppVersionMath.ShouldNotifyUpdate("v2.15.0", "v2.15.0"));
    }

    [Fact]
    public void ShouldNotifyUpdate_DifferentVersion_True()
    {
        Assert.True(AppVersionMath.ShouldNotifyUpdate("v2.14.0", "v2.15.0"));
    }
}
