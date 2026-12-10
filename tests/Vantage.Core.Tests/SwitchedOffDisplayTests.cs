using System;
using System.Collections.Generic;
using System.Linq;
using Vantage.Core.Models;
using Vantage.Core.Services;
using Vantage.Interop.Ccd;
using Xunit;

namespace Vantage.Core.Tests;

/// <summary>
/// Issues #8 and #19: a monitor that is plugged in but switched off (by another profile, Win+P
/// or a KVM-style input switch) used to count as unplugged, so the profile that needs it could
/// not be applied. These simulate the reporters' setups: snapshots shaped exactly as capture
/// builds them, with the switched-off monitors in <see cref="SystemSnapshot.Inactive"/>.
/// </summary>
public class SwitchedOffDisplayTests
{
    private const ulong Gpu = 0x1_0000_ABCD;

    // ---- Builders ---------------------------------------------------------------------

    private static MonitorIdentity Id(string stableId, string uid, string? name = null) => new()
    {
        StableId = stableId,
        DeviceInstanceId = $@"DISPLAY\{MonitorIdentityResolver.BaseId(stableId).Split('_')[0]}\5&1f256ffa&0&{uid}",
        FriendlyName = name ?? stableId,
    };

    private static DisplayState Active(MonitorIdentity id, uint target, int x, uint w = 2560, uint h = 1440, bool primary = false) => new()
    {
        Identity = id,
        Address = new CcdAddress { AdapterLuid = Gpu, SourceId = target % 16, TargetId = target },
        GdiDeviceName = $@"\\.\DISPLAY{target % 16}",
        AdapterDevicePath = @"\\?\PCI#VEN_10DE#GPU",
        OutputTechnology = "DisplayPortExternal",
        IsPrimary = primary,
        PositionX = x,
        Width = w,
        Height = h,
        RefreshMillihertz = 60000,
        Rotation = DisplayRotation.Landscape,
    };

    private static InactiveDisplay Off(MonitorIdentity id, uint target) => new()
    {
        Identity = id,
        AdapterLuid = Gpu,
        TargetId = target,
        AdapterDevicePath = @"\\?\PCI#VEN_10DE#GPU",
        OutputTechnology = "DisplayPortExternal",
    };

    private static SystemSnapshot Snapshot(IEnumerable<DisplayState> active, IEnumerable<InactiveDisplay>? off = null) => new()
    {
        CapturedAt = DateTimeOffset.Now,
        Displays = active.ToList(),
        Inactive = (off ?? []).ToList(),
        Replay = new ReplayPayload { Paths = [], Modes = [], AdapterPaths = [] },
    };

    /// <summary>A profile saved with these displays active: one replay path per display, recording its connector.</summary>
    private static VantageProfile Saved(string name, params DisplayState[] displays) => new()
    {
        Id = Guid.NewGuid(),
        Name = name,
        Displays = displays.Select(d => new ProfileDisplay
        {
            Identity = d.Identity,
            Primary = d.IsPrimary,
            PositionX = d.PositionX,
            Width = d.Width,
            Height = d.Height,
            RefreshMillihertz = d.RefreshMillihertz,
            Rotation = d.Rotation,
        }).ToList(),
        Replay = new ReplayPayload
        {
            Paths = displays.Select(d => new ReplayPath
            {
                SourceAdapter = Gpu,
                SourceId = d.Address.SourceId,
                SourceModeInfoIdx = 0xFFFFFFFF,
                SourceStatusFlags = 0,
                TargetAdapter = Gpu,
                TargetId = d.Address.TargetId,
                TargetModeInfoIdx = 0xFFFFFFFF,
                OutputTechnology = 0,
                Rotation = 1,
                Scaling = 1,
                RefreshNumerator = 60,
                RefreshDenominator = 1,
                ScanLineOrdering = 1,
                TargetAvailable = 1,
                TargetStatusFlags = 0,
                Flags = DISPLAYCONFIG_PATH_INFO.PATH_ACTIVE,
                MonitorStableId = d.Identity.StableId,
            }).ToList(),
            Modes = [],
            AdapterPaths = new() { [Gpu.ToString("X")] = @"\\?\PCI#VEN_10DE#GPU" },
        },
    };

    // ---- Discussion #8: TV + two monitors -------------------------------------------------

    private static readonly MonitorIdentity Tv = Id("GSM7707_TV0001", "UID4352", "LG TV");
    private static readonly MonitorIdentity Left = Id("DEL41B9_AAA111", "UID4353", "DELL U2720Q");
    private static readonly MonitorIdentity Right = Id("DEL41B9_BBB222", "UID4354", "DELL U2720Q");

    [Fact]
    public void DeskProfile_AfterSwitchingToTheTv_IsAvailable_AndSaysWhatItSwitchesOn()
    {
        var desk = Saved("Desk", Active(Left, 4353, 0, primary: true), Active(Right, 4354, 2560));
        var tvOnly = Snapshot([Active(Tv, 4352, 0, 3840, 2160, primary: true)], [Off(Left, 4353), Off(Right, 4354)]);

        var match = ProfileMatcher.Match(desk, tvOnly);

        Assert.True(match.IsPossible);
        Assert.False(match.IsActive);
        Assert.Equal(["DELL U2720Q", "DELL U2720Q"], match.SwitchedOff.Select(i => i.FriendlyName));
        Assert.Empty(match.Missing);
        Assert.All(match.Displays, d => Assert.Equal(DisplayMatchKind.DisplayOff, d.Kind));
        Assert.Equal(new TargetLocation(Gpu, 4353), match.Displays[0].LiveTarget);
    }

    [Fact]
    public void WithoutTheSwitchedOffList_TheOldVerdictStands()
    {
        // What every polling capture looks like: no inactive list, so nothing changes for them.
        var desk = Saved("Desk", Active(Left, 4353, 0, primary: true), Active(Right, 4354, 2560));
        var tvOnly = Snapshot([Active(Tv, 4352, 0, 3840, 2160, primary: true)]);

        var match = ProfileMatcher.Match(desk, tvOnly);

        Assert.False(match.IsPossible);
        Assert.Equal(2, match.Missing.Count());
    }

    [Fact]
    public void TvProfile_IsStillActive_WhileTheMonitorsAreOff()
    {
        var tvProfile = Saved("TV", Active(Tv, 4352, 0, 3840, 2160, primary: true));
        var tvOnly = Snapshot([Active(Tv, 4352, 0, 3840, 2160, primary: true)], [Off(Left, 4353), Off(Right, 4354)]);

        Assert.True(ProfileMatcher.Match(tvProfile, tvOnly).IsActive);
    }

    [Fact]
    public void AMonitorWindowsCannotSeeAtAll_StillBlocksTheProfile()
    {
        // Right was powered off at its button: it is not even in the switched-off list.
        var desk = Saved("Desk", Active(Left, 4353, 0, primary: true), Active(Right, 4354, 2560));
        var state = Snapshot([Active(Tv, 4352, 0, 3840, 2160, primary: true)], [Off(Left, 4353)]);

        var match = ProfileMatcher.Match(desk, state);

        Assert.False(match.IsPossible);
        Assert.Equal(["DEL41B9_BBB222"], match.Missing.Select(i => i.StableId));
        Assert.Equal(["DEL41B9_AAA111"], match.SwitchedOff.Select(i => i.StableId));
    }

    [Fact]
    public void AfterApplying_MonitorsThatStayedOff_AreAHardFailure()
    {
        var desk = Saved("Desk", Active(Left, 4353, 0, primary: true), Active(Right, 4354, 2560));
        var stillOff = Snapshot([Active(Left, 4353, 0, primary: true)], [Off(Right, 4354)]);

        var match = ProfileMatcher.Match(desk, stillOff);

        Assert.False(match.IsActive);
        Assert.Equal(DisplayMatchKind.DisplayOff, match.Displays[1].Kind);
    }

    // ---- Issue #19: five monitors, three shared with a Mac ---------------------------------

    private static readonly MonitorIdentity Touch = Id("ELO0A1B_T001", "UID1", "Touch screen");
    private static readonly MonitorIdentity Main = Id("DEL4321_M001", "UID2", "Main");
    private static readonly MonitorIdentity[] Shared =
    [
        Id("LEN6611_S001", "UID3", "Shared 1"),
        Id("LEN6611_S002", "UID4", "Shared 2"),
        Id("LEN6611_S003", "UID5", "Shared 3"),
    ];

    private static VantageProfile WinProfile() => Saved("Win",
        Active(Touch, 1, -1920, 1920, 1080), Active(Main, 2, 0, primary: true),
        Active(Shared[0], 3, 2560), Active(Shared[1], 4, 5120), Active(Shared[2], 5, 7680));

    [Fact]
    public void WinProfile_FromTheMacState_SwitchesTheSharedMonitorsBackOn()
    {
        // The Mac profile detached the three shared monitors; the Mac-side script has already
        // switched their inputs back, so Windows sees them again, connected but off.
        var macState = Snapshot(
            [Active(Touch, 1, 0, 1920, 1080, primary: true), Active(Main, 2, 1920)],
            Shared.Select((s, i) => Off(s, (uint)(3 + i))));

        var match = ProfileMatcher.Match(WinProfile(), macState);

        Assert.True(match.IsPossible);
        Assert.Equal(Shared.Select(s => s.StableId), match.SwitchedOff.Select(i => i.StableId));
        // The two that are on are paired normally (just in a different place).
        Assert.Equal(DisplayMatchKind.Mismatch, match.Displays[0].Kind);
        Assert.Equal(DisplayMatchKind.Mismatch, match.Displays[1].Kind);
    }

    [Fact]
    public void WinProfile_WithOneSharedMonitorStillOnTheMac_IsBlocked_AndNamesIt()
    {
        var macState = Snapshot(
            [Active(Touch, 1, 0, 1920, 1080, primary: true), Active(Main, 2, 1920)],
            [Off(Shared[0], 3), Off(Shared[1], 4)]);

        var match = ProfileMatcher.Match(WinProfile(), macState);

        Assert.False(match.IsPossible);
        Assert.Equal(["Shared 3"], match.Missing.Select(i => i.FriendlyName));
        var message = ApplyEngine.MissingMessage(match.Missing.Select(i => i.FriendlyName!).ToList());
        Assert.StartsWith("Shared 3 isn't connected right now", message);
        Assert.Contains("another input", message);
    }

    // ---- Issue #9 hardware: three identical panels, some switched off ----------------------

    private static readonly MonitorIdentity Xg1 = Id("AUS43E1_125727#UID37123", "UID37123", "ASUS XG438");
    private static readonly MonitorIdentity Xg2 = Id("AUS43E1_125727#UID37120", "UID37120", "ASUS XG438");
    private static readonly MonitorIdentity Xg3 = Id("AUS43E1_125727#UID37125", "UID37125", "ASUS XG438");

    private static MonitorIdentity Plain(MonitorIdentity id) => id with { StableId = "AUS43E1_125727" };

    [Fact]
    public void IdenticalTwins_SwitchedOff_GetTheIdsTheyHadWhenAllWereOn()
    {
        // Capture resolves the active display alone: one XG438 on reads as the plain EDID id.
        var active = new List<DisplayState> { Active(Plain(Xg1), 37123, 0) };
        var raw = new List<InactiveDisplay> { Off(Plain(Xg2), 37120), Off(Plain(Xg3), 37125) };

        var resolved = DisplayService.ResolveInactiveIdentities(active, raw);

        Assert.Equal(["AUS43E1_125727#UID37120", "AUS43E1_125727#UID37125"], resolved.Select(d => d.Identity.StableId));
        Assert.Equal("AUS43E1_125727", active[0].Identity.StableId); // active ids never change
    }

    [Fact]
    public void ResolvedIds_AreAlwaysDistinct()
    {
        var active = new List<DisplayState> { Active(Plain(Xg1), 37123, 0), Active(Left, 4353, 3840) };
        var raw = new List<InactiveDisplay> { Off(Plain(Xg2), 37120), Off(Plain(Xg3), 37125), Off(Right, 4354), Off(Tv, 4352) };

        var resolved = DisplayService.ResolveInactiveIdentities(active, raw);

        var all = active.Select(d => d.Identity.StableId).Concat(resolved.Select(d => d.Identity.StableId)).ToList();
        Assert.Equal(all.Count, all.Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.Equal("DEL41B9_BBB222", resolved[2].Identity.StableId); // unique ids untouched
    }

    [Fact]
    public void AllThreeProfile_FromOneOn_IsAvailable_AndPairsTheOneThatIsOn()
    {
        var all = Saved("All three", Active(Xg1, 37123, 0, 3840, 2160, true), Active(Xg2, 37120, -3840, 3840, 2160), Active(Xg3, 37125, 3840, 3840, 2160));
        var oneOn = Snapshot([Active(Plain(Xg1), 37123, 0, 3840, 2160, true)], [Off(Xg2, 37120), Off(Xg3, 37125)]);

        var match = ProfileMatcher.Match(all, oneOn);
        var live = ProfileMatcher.LiveDisplays(all, oneOn);

        Assert.True(match.IsPossible);
        Assert.Equal(DisplayMatchKind.Match, match.Displays[0].Kind); // the one that's on is fine as is
        Assert.Equal(2, match.SwitchedOff.Count());
        Assert.Equal(37123u, live[0]!.Address.TargetId);
        Assert.Null(live[1]);
    }

    [Fact]
    public void OnePanelProfile_IsNotFooledByItsTwinBeingTheOneThatIsOn()
    {
        // Saved with only the left panel (UID37120) on, so it carries the plain id. Now only the
        // DisplayPort panel (UID37123) is on — with the same plain id. That is the wrong panel.
        var leftOnly = Saved("Left only", Active(Plain(Xg2), 37120, 0, 3840, 2160, true));
        var state = Snapshot([Active(Plain(Xg1), 37123, 0, 3840, 2160, true)], [Off(Xg2, 37120), Off(Xg3, 37125)]);

        var match = ProfileMatcher.Match(leftOnly, state);

        Assert.False(match.IsActive);
        Assert.True(match.IsPossible);
        Assert.Equal(DisplayMatchKind.DisplayOff, match.Displays[0].Kind);
        Assert.Equal(new TargetLocation(Gpu, 37120), match.Displays[0].LiveTarget);
        Assert.Equal(["AUS43E1_125727"], match.UnexpectedActiveDisplays);
    }

    [Fact]
    public void OnePanelProfile_WithTheRightPanelOn_IsActive()
    {
        var leftOnly = Saved("Left only", Active(Plain(Xg2), 37120, 0, 3840, 2160, true));
        var state = Snapshot([Active(Plain(Xg2), 37120, 0, 3840, 2160, true)], [Off(Xg1, 37123), Off(Xg3, 37125)]);

        Assert.True(ProfileMatcher.Match(leftOnly, state).IsActive);
    }

    // ---- Replay retargeting ---------------------------------------------------------------

    private static DISPLAYCONFIG_PATH_INFO[] Native(VantageProfile profile) =>
        DisplayService.ToNative(profile.Replay, new Dictionary<ulong, ulong>()).Paths;

    [Fact]
    public void Retarget_NothingMoved_PlansNothing()
    {
        var desk = Saved("Desk", Active(Left, 4353, 0, primary: true), Active(Right, 4354, 2560));
        var state = Snapshot([Active(Tv, 4352, 0)], [Off(Left, 4353), Off(Right, 4354)]);

        var moves = ReplayRetarget.Plan(desk, ProfileMatcher.Match(desk, state), Native(desk), out var note);

        Assert.Empty(moves);
        Assert.Null(note);
    }

    [Fact]
    public void Retarget_AMonitorOnANewPort_IsDrivenThere()
    {
        var desk = Saved("Desk", Active(Left, 4353, 0, primary: true), Active(Right, 4354, 2560));
        // Right's cable moved from connector 4354 to 4360.
        var state = Snapshot([Active(Left, 4353, 0, primary: true)], [Off(Right, 4360)]);
        var paths = Native(desk);
        var modes = new[]
        {
            new DISPLAYCONFIG_MODE_INFO { InfoType = DISPLAYCONFIG_MODE_INFO_TYPE.Target, Id = 4354, AdapterId = Luid(Gpu) },
            new DISPLAYCONFIG_MODE_INFO { InfoType = DISPLAYCONFIG_MODE_INFO_TYPE.DesktopImage, Id = 4354, AdapterId = Luid(Gpu) },
            new DISPLAYCONFIG_MODE_INFO { InfoType = DISPLAYCONFIG_MODE_INFO_TYPE.Source, Id = 4354 % 16, AdapterId = Luid(Gpu) },
        };

        var moves = ReplayRetarget.Plan(desk, ProfileMatcher.Match(desk, state), paths, out var note);
        ReplayRetarget.Apply(paths, modes, moves);

        Assert.Equal(4353u, paths[0].TargetInfo.Id);
        Assert.Equal(4360u, paths[1].TargetInfo.Id);
        Assert.Equal(4360u, modes[0].Id);
        Assert.Equal(4360u, modes[1].Id);
        Assert.Equal(4354u % 16, modes[2].Id); // source modes are keyed by source id: untouched
        Assert.Contains("moved to another connector", note);
    }

    [Fact]
    public void Retarget_TwoMonitorsSwappedPorts_SwapCleanly()
    {
        var desk = Saved("Desk", Active(Left, 4353, 0, primary: true), Active(Right, 4354, 2560));
        var state = Snapshot([Active(Tv, 4352, 0)], [Off(Left, 4354), Off(Right, 4353)]);
        var paths = Native(desk);

        var moves = ReplayRetarget.Plan(desk, ProfileMatcher.Match(desk, state), paths, out _);
        ReplayRetarget.Apply(paths, [], moves);

        Assert.Equal(4354u, paths[0].TargetInfo.Id);
        Assert.Equal(4353u, paths[1].TargetInfo.Id);
    }

    [Fact]
    public void Retarget_OntoAConnectorAnotherPathKeeps_IsDroppedWhole()
    {
        var desk = Saved("Desk", Active(Left, 4353, 0, primary: true), Active(Right, 4354, 2560));
        // Left now shows up where Right's saved path still points, and Right is unaccounted for.
        var state = Snapshot([Active(Tv, 4352, 0)], [Off(Left, 4354)]);
        var paths = Native(desk);

        var moves = ReplayRetarget.Plan(desk, ProfileMatcher.Match(desk, state), paths, out var note);

        Assert.Empty(moves);
        Assert.Contains("one connector twice", note);
    }

    [Fact]
    public void LuidMap_LearnsAnAdapterWhoseScreensAreAllOff()
    {
        var desk = Saved("Desk", Active(Left, 4353, 0, primary: true));
        const ulong newLuid = 0x2_0000_1111;
        var state = Snapshot([], [Off(Left, 4353) with { AdapterLuid = newLuid }]);

        var map = ApplyEngine.BuildLuidMap(desk.Replay, state, []);

        Assert.Equal(newLuid, map[Gpu]);
    }

    private static LUID Luid(ulong v) => new() { LowPart = (uint)(v & 0xFFFFFFFF), HighPart = (int)(v >> 32) };
}
