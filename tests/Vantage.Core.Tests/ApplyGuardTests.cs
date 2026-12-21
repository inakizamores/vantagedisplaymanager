using Vantage.Core.Services;
using Vantage.Interop;
using Xunit;

namespace Vantage.Core.Tests;

/// <summary>The conditions under which an apply must hold back instead of half succeeding.</summary>
public class ApplyGuardTests
{
    [Theory]
    [InlineData("Default", 0, true)]
    [InlineData("default", 0, true)]
    [InlineData("Screen-saver", 0, false)]
    [InlineData("Winlogon", 0, false)]
    [InlineData("SomeOtherDesktop", 0, false)]
    [InlineData(null, 5, false)]  // access denied: lock screen or UAC prompt
    [InlineData(null, 0, true)]   // unknown: never take away the user's only way to switch
    [InlineData(null, 87, true)]
    [InlineData("", 0, true)]
    public void DisplayChanges_AreRefusedOnlyWhenWindowsWouldRefuseThem(string? desktop, int error, bool expected) =>
        Assert.Equal(expected, DesktopState.Accepts(desktop, error));

    [Theory]
    // The profile's HDR state was reached: its depth applies.
    [InlineData(true, true, true, true)]
    [InlineData(false, true, false, true)]
    // It was not: 10 bpc in SDR turns on color management, and 8 bpc isn't what live HDR was set up for.
    [InlineData(true, true, false, false)]
    [InlineData(false, true, true, false)]
    // The profile doesn't care, or the display can't do HDR: depth stands on its own.
    [InlineData(null, true, false, true)]
    [InlineData(null, true, true, true)]
    [InlineData(null, false, false, true)]
    [InlineData(true, false, false, true)]
    [InlineData(false, false, false, true)]
    public void Depth_IsAppliedOnlyInTheModeItBelongsTo(bool? wanted, bool supported, bool now, bool expected) =>
        Assert.Equal(expected, ApplyEngine.DepthBelongsToMode(wanted, supported, now));

    [Theory]
    // Ends in SDR, whether asked for or left alone: Windows uses the setting, so it applies.
    [InlineData(false, false, true)]
    [InlineData(null, false, true)]
    // Ends in HDR: Windows doesn't use it, and NVIDIA sets it with the 10 bpc switch anyway.
    [InlineData(null, true, false)]
    [InlineData(true, true, false)]
    // The HDR switch failed: the profile meant HDR.
    [InlineData(true, false, false)]
    // Asked for SDR but HDR stayed on.
    [InlineData(false, true, false)]
    public void AutoColor_IsSetOnlyWhenTheDisplayEndsInSdr(bool? wanted, bool hdrNow, bool expected) =>
        Assert.Equal(expected, ApplyEngine.AutoColorBelongsToMode(wanted, hdrNow));

    [Theory]
    [InlineData(8, 10, true)]    // more bits: NVIDIA turns it on
    [InlineData(10, 8, false)]   // fewer bits: NVIDIA turns it off
    [InlineData(null, 8, null)]  // depth wasn't readable: unknown
    [InlineData(8, 8, null)]     // a rewrite at the same depth: no move expected
    public void DepthChange_PredictsTheDriversOwnMove(int? from, int to, bool? expected) =>
        Assert.Equal(expected, new ApplyEngine.DepthChange(from, to).DriverSetsAutoColor);
}
