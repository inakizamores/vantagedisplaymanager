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
}
