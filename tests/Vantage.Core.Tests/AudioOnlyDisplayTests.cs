using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using Vantage.Core.Models;
using Vantage.Core.Services;
using Vantage.Interop.Edid;
using Xunit;

namespace Vantage.Core.Tests;

/// <summary>
/// Audio-only screens (an AV receiver with nothing plugged into it): detected only when the EDID
/// has no screen size and names a receiver, left out of profiles, ignored by matching, parked at
/// the desktop corner — and everything back to normal when the setting is off.
/// </summary>
public sealed class AudioOnlyDisplayTests : IDisposable
{
    private const string Receiver = "ONK1062_0";
    private const string Odyssey = "SAM7454_TESTSER001";

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    public AudioOnlyDisplayTests() => AudioOnlyDisplays.KeepConnectedOverride = () => true;

    public void Dispose() => AudioOnlyDisplays.KeepConnectedOverride = null;

    /// <summary>The recorded Odyssey + AV receiver machine, with the receiver flagged as capture would flag it.</summary>
    private static SystemSnapshot Snapshot(bool receiverFlagged = true)
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Fixtures", "snapshot-g9-avr.json");
        var s = JsonSerializer.Deserialize<SystemSnapshot>(File.ReadAllText(path), Json)!;
        return s with
        {
            Displays = s.Displays.Select(d => d with { AudioOnly = receiverFlagged && d.Identity.StableId == Receiver }).ToList(),
        };
    }

    private static byte[] Edid(string vendor, string name, byte widthCm, byte heightCm, int dtdWidthMm = 0, int dtdHeightMm = 0)
    {
        var edid = new byte[128];
        for (var i = 1; i <= 6; i++) edid[i] = 0xFF;
        var packed = ((vendor[0] - 'A' + 1) << 10) | ((vendor[1] - 'A' + 1) << 5) | (vendor[2] - 'A' + 1);
        edid[8] = (byte)(packed >> 8);
        edid[9] = (byte)(packed & 0xFF);
        edid[21] = widthCm;
        edid[22] = heightCm;

        // A detailed timing descriptor at 54, carrying an image size in mm like a real receiver's does.
        edid[54] = 0x01;
        edid[54 + 12] = (byte)(dtdWidthMm & 0xFF);
        edid[54 + 13] = (byte)(dtdHeightMm & 0xFF);
        edid[54 + 14] = (byte)(((dtdWidthMm >> 4) & 0xF0) | ((dtdHeightMm >> 8) & 0x0F));

        // Name descriptor at 72.
        edid[75] = 0xFC;
        var text = name + "\n";
        for (var i = 0; i < text.Length && i < 13; i++)
            edid[77 + i] = (byte)text[i];
        return edid;
    }

    // --- Detection ---

    [Fact]
    public void Receiver_WithNothingPluggedIn_IsAudioOnly()
    {
        // As this machine's Onkyo reports itself: no screen size in the base block, but a
        // 708x398 mm image size in its timing descriptor (which must not count as a screen).
        var info = EdidReader.Parse(Edid("ONK", "AV Receiver", 0, 0, 708, 398))!;

        Assert.True(info.ScreenSizeUndefined);
        Assert.Equal(708, info.PhysicalWidthMm);
        Assert.True(AudioOnlyDisplays.LooksAudioOnly("AV Receiver", info));
    }

    [Fact]
    public void RealScreen_BehindTheReceiver_IsNotAudioOnly()
    {
        // A receiver passes the TV's own EDID through: its maker, its name, its size.
        var tv = EdidReader.Parse(Edid("GSM", "LG TV SSCR2", 160, 90))!;
        Assert.False(tv.ScreenSizeUndefined);
        Assert.False(AudioOnlyDisplays.LooksAudioOnly("LG TV SSCR2", tv));
    }

    [Fact]
    public void ReceiverName_WithARealScreenSize_IsNotAudioOnly()
    {
        // Even under the receiver's name, a reported screen size means there is a screen.
        var info = EdidReader.Parse(Edid("ONK", "AV Receiver", 120, 70))!;
        Assert.False(AudioOnlyDisplays.LooksAudioOnly("AV Receiver", info));
    }

    [Fact]
    public void Projector_WithNoScreenSize_IsNotAudioOnly()
    {
        // Projectors report no size either; only a receiver's maker or name makes it audio-only.
        var info = EdidReader.Parse(Edid("EPS", "EPSON PJ", 0, 0))!;
        Assert.False(AudioOnlyDisplays.LooksAudioOnly("EPSON PJ", info));
    }

    [Theory]
    [InlineData("AV Receiver", "XXX", true)]
    [InlineData("DENON-AVR", "XXX", true)]
    [InlineData("AVR-X3800H", "XXX", true)]
    [InlineData("YAMAHA AV", "YMH", true)]
    [InlineData("Odyssey G93SC", "SAM", false)]
    [InlineData("SAVRO 27", "XXX", false)]
    [InlineData(null, null, false)]
    public void NameOrMaker_DecidesAmongSizelessSinks(string? name, string? maker, bool expected)
        => Assert.Equal(expected, AudioOnlyDisplays.LooksAudioOnly(name, maker, screenSizeUndefined: true));

    [Fact]
    public void AnyScreenSize_IsNeverAudioOnly()
        => Assert.False(AudioOnlyDisplays.LooksAudioOnly("AV Receiver", "ONK", screenSizeUndefined: false));

    // --- Saving ---

    [Fact]
    public void SavedProfile_LeavesTheReceiverOut_DisplayAndReplay()
    {
        var snapshot = Snapshot();
        var profile = ProfileStore.FromSnapshot(snapshot, "desk");

        var only = Assert.Single(profile.Displays);
        Assert.Equal(Odyssey, only.Identity.StableId);
        var path = Assert.Single(profile.Replay.Paths);
        Assert.Equal(Odyssey, path.MonitorStableId);
        Assert.Equal(2, profile.Replay.Modes.Count);
    }

    [Fact]
    public void SavedProfile_WithTheSettingOff_KeepsTheReceiver()
    {
        AudioOnlyDisplays.KeepConnectedOverride = () => false;
        var snapshot = Snapshot();
        var profile = ProfileStore.FromSnapshot(snapshot, "desk");

        Assert.Equal(2, profile.Displays.Count);
        Assert.Same(snapshot.Replay, profile.Replay);
    }

    [Fact]
    public void SavedProfile_WithOnlyTheReceiverOn_IsNeverEmpty()
    {
        var full = Snapshot();
        var receiverOnly = full with { Displays = full.Displays.Where(d => d.AudioOnly).ToList() };

        var profile = ProfileStore.FromSnapshot(receiverOnly, "receiver only");

        Assert.Single(profile.Displays);
        Assert.Same(receiverOnly.Replay, profile.Replay);
    }

    [Fact]
    public void ReplayWithout_RewritesEveryIndexToTheSameModes()
    {
        var replay = Snapshot().Replay;
        var original = replay.Paths.Single(p => p.MonitorStableId == Odyssey);

        var trimmed = AudioOnlyDisplays.Without(replay, new HashSet<string>(StringComparer.OrdinalIgnoreCase) { Receiver });
        var path = Assert.Single(trimmed.Paths);

        // Each index still points at a mode of the right kind, for the right source/target,
        // with the very same mode bytes as before.
        var source = trimmed.Modes[(int)(path.SourceModeInfoIdx >> 16)];
        var target = trimmed.Modes[(int)(path.TargetModeInfoIdx >> 16)];
        Assert.Equal(1u, source.InfoType);
        Assert.Equal(2u, target.InfoType);
        Assert.Equal(path.SourceId, source.Id);
        Assert.Equal(path.TargetId, target.Id);
        Assert.Equal(replay.Modes[(int)(original.SourceModeInfoIdx >> 16)].UnionBytes, source.UnionBytes);
        Assert.Equal(replay.Modes[(int)(original.TargetModeInfoIdx >> 16)].UnionBytes, target.UnionBytes);
        // The parts that aren't mode indices are untouched.
        Assert.Equal(original.SourceModeInfoIdx & 0xFFFF, path.SourceModeInfoIdx & 0xFFFF);
        Assert.Equal(0xFFFFu, path.TargetModeInfoIdx & 0xFFFF);
        Assert.Equal(original with { SourceModeInfoIdx = path.SourceModeInfoIdx, TargetModeInfoIdx = path.TargetModeInfoIdx }, path);
    }

    [Fact]
    public void ReplayWithout_NothingToRemove_ReturnsTheSamePayload()
    {
        var replay = Snapshot().Replay;
        Assert.Same(replay, AudioOnlyDisplays.Without(replay, new HashSet<string> { "NOT_THERE" }));
        Assert.Same(replay, AudioOnlyDisplays.Without(replay, new HashSet<string>()));
    }

    // --- Matching ---

    [Fact]
    public void OdysseyOnlyProfile_IsActive_WhileTheReceiverIsOn()
    {
        var snapshot = Snapshot();
        var profile = ProfileStore.FromSnapshot(snapshot, "desk");

        var match = ProfileMatcher.Match(profile, snapshot);

        Assert.True(match.IsActive);
        Assert.Empty(match.UnexpectedActiveDisplays);
    }

    [Fact]
    public void WithTheSettingOff_TheReceiverCountsAgain()
    {
        var snapshot = Snapshot();
        var profile = ProfileStore.FromSnapshot(snapshot, "desk");

        AudioOnlyDisplays.KeepConnectedOverride = () => false;
        var match = ProfileMatcher.Match(profile, snapshot);

        Assert.False(match.IsActive);
        Assert.Equal([Receiver], match.UnexpectedActiveDisplays);
    }

    [Fact]
    public void RealSecondMonitor_StillMakesAProfileInactive()
    {
        // Unflagged, the same display is just a monitor the profile doesn't mention.
        var flagged = Snapshot();
        var profile = ProfileStore.FromSnapshot(flagged, "desk");

        var match = ProfileMatcher.Match(profile, Snapshot(receiverFlagged: false));

        Assert.False(match.IsActive);
        Assert.Equal([Receiver], match.UnexpectedActiveDisplays);
    }

    [Fact]
    public void ProfileThatListsTheReceiver_StillManagesIt()
    {
        // Profiles saved by earlier versions (or with the setting off) keep full control.
        AudioOnlyDisplays.KeepConnectedOverride = () => false;
        var snapshot = Snapshot();
        var profile = ProfileStore.FromSnapshot(snapshot, "both");
        AudioOnlyDisplays.KeepConnectedOverride = () => true;

        Assert.Empty(AudioOnlyDisplays.Unmanaged(profile, snapshot));
        Assert.True(ProfileMatcher.Match(profile, snapshot).IsActive);
    }

    [Fact]
    public void Unmanaged_IsTheReceiver_AndNothingWhenTheSettingIsOff()
    {
        var snapshot = Snapshot();
        var profile = ProfileStore.FromSnapshot(snapshot, "desk");

        Assert.Equal(Receiver, Assert.Single(AudioOnlyDisplays.Unmanaged(profile, snapshot)).Identity.StableId);

        AudioOnlyDisplays.KeepConnectedOverride = () => false;
        Assert.Empty(AudioOnlyDisplays.Unmanaged(profile, snapshot));
    }

    // --- Parking ---

    [Fact]
    public void Parking_TouchesTheDesktopOnlyAtItsBottomRightCorner()
    {
        var spots = AudioOnlyDisplays.ParkingSpots([(0, 0, 5120u, 1440u)], [(1920u, 1080u)]);
        Assert.Equal([(5120, 1440)], spots);
    }

    [Fact]
    public void Parking_FollowsTheProfilesDesktop_NotTheCurrentOne()
    {
        // Ultra Wide (3430) vs Super Ultra Wide (5120): the spot moves with the profile.
        Assert.Equal([(3430, 1440)], AudioOnlyDisplays.ParkingSpots([(0, 0, 3430u, 1440u)], [(1920u, 1080u)]));
    }

    [Fact]
    public void Parking_HandlesMonitorsLeftOfAndBelowThePrimary()
    {
        var desktop = new[] { (-1920, 0, 1920u, 1080u), (0, 0, 2560u, 1440u), (0, 1440, 1920u, 1200u) };
        Assert.Equal([(2560, 2640)], AudioOnlyDisplays.ParkingSpots(desktop, [(1920u, 1080u)]));
    }

    [Fact]
    public void Parking_ChainsSeveralReceiversCornerToCorner()
    {
        var spots = AudioOnlyDisplays.ParkingSpots([(0, 0, 2560u, 1440u)], [(1920u, 1080u), (1280u, 720u)]);
        Assert.Equal([(2560, 1440), (4480, 2520)], spots);
    }

    // --- Setting ---

    [Theory]
    [InlineData(null, true)]
    [InlineData("{}", true)]
    [InlineData("{\"keepAudioScreensConnected\": true}", true)]
    [InlineData("{\"keepAudioScreensConnected\": false, \"closeToTray\": true}", false)]
    [InlineData("not json", true)]
    public void Setting_DefaultsOn_AndOnlyAnExplicitFalseTurnsItOff(string? content, bool expected)
    {
        var dir = Path.Combine(Path.GetTempPath(), "vantage-tests-" + Guid.NewGuid());
        Directory.CreateDirectory(dir);
        try
        {
            var file = Path.Combine(dir, "settings.json");
            if (content is not null)
                File.WriteAllText(file, content);
            Assert.Equal(expected, AudioOnlyDisplays.ReadSetting(file));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }
}
