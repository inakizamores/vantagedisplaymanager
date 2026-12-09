using System.Text.Json;
using System.Text.RegularExpressions;
using Vantage.Core.Models;
using Vantage.Interop.Ccd;
using Vantage.Interop.Edid;

namespace Vantage.Core.Services;

/// <summary>
/// Audio-only screens: an AV receiver (or similar) that Windows lists as a monitor only because
/// HDMI audio needs an active display output. Nothing is shown on it, but switching it off takes
/// its audio device away with it.
///
/// While <see cref="KeepConnected"/> is on (the default), such a screen is never part of a
/// profile: saving leaves it out, matching ignores it, and applying a profile keeps it switched
/// on and parked at the bottom-right corner of the desktop, where the cursor can't reach it.
/// Off, it is treated like any other monitor — the behaviour of earlier versions.
///
/// Detection needs both signals, so a real TV or monitor behind the receiver is never caught:
/// the EDID reports no screen size (a receiver with nothing plugged in describes itself, and has
/// no panel), and the name or maker is a receiver's. With a screen plugged into its HDMI output,
/// a receiver passes that screen's own EDID through, size and name included.
/// </summary>
public static partial class AudioOnlyDisplays
{
    /// <summary>EDID manufacturer codes of AV receiver makers (Onkyo/Integra, Yamaha, Denon).</summary>
    private static readonly HashSet<string> ReceiverMakers = new(StringComparer.OrdinalIgnoreCase) { "ONK", "YMH", "DON" };

    [GeneratedRegex(@"receiver|(?<![a-z])avr(?![a-z])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ReceiverName();

    /// <summary>Settings key, shared with the app's settings file.</summary>
    public const string SettingKey = "keepAudioScreensConnected";

    /// <summary>Test hook: when set, replaces reading the settings file.</summary>
    internal static Func<bool>? KeepConnectedOverride { get; set; }

    /// <summary>
    /// Whether audio-only screens are kept out of profiles and kept switched on. Read from
    /// settings.json each time (a few hundred bytes), so the app and the CLI always agree.
    /// </summary>
    public static bool KeepConnected => KeepConnectedOverride?.Invoke() ?? ReadSetting(VantageDataPaths.SettingsFile);

    internal static bool ReadSetting(string settingsFile)
    {
        try
        {
            if (!File.Exists(settingsFile))
                return true;
            using var doc = JsonDocument.Parse(File.ReadAllText(settingsFile));
            return !doc.RootElement.TryGetProperty(SettingKey, out var v) || v.ValueKind != JsonValueKind.False;
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            return true;
        }
    }

    /// <summary>True when a monitor's EDID describes an AV receiver with no screen behind it.</summary>
    public static bool LooksAudioOnly(string? friendlyName, string? manufacturer, bool screenSizeUndefined)
    {
        if (!screenSizeUndefined)
            return false;
        return (manufacturer is { Length: > 0 } && ReceiverMakers.Contains(manufacturer))
            || (friendlyName is { Length: > 0 } && ReceiverName().IsMatch(friendlyName));
    }

    public static bool LooksAudioOnly(string? friendlyName, EdidInfo? edid)
        => edid is not null && LooksAudioOnly(friendlyName ?? edid.DisplayName, edid.ManufacturerCode, edid.ScreenSizeUndefined);

    /// <summary>The audio-only screens a profile leaves alone: active, flagged, and not listed by it.</summary>
    public static List<DisplayState> Unmanaged(VantageProfile profile, SystemSnapshot snapshot)
    {
        if (!KeepConnected)
            return [];
        var listed = profile.Displays.Select(d => d.Identity.StableId).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return snapshot.Displays.Where(d => d.AudioOnly && !listed.Contains(d.Identity.StableId)).ToList();
    }

    /// <summary>
    /// Where parked screens go: each one touches the desktop only at a corner, starting at the
    /// bottom-right of <paramref name="desktop"/>. Windows accepts corner-only contact, and the
    /// cursor can't cross a corner, so nothing can wander onto a screen nobody can see.
    /// </summary>
    public static List<(int X, int Y)> ParkingSpots(
        IEnumerable<(int X, int Y, uint Width, uint Height)> desktop,
        IEnumerable<(uint Width, uint Height)> parked)
    {
        var rects = desktop.ToList();
        var x = rects.Count == 0 ? 0 : rects.Max(r => r.X + (int)r.Width);
        var y = rects.Count == 0 ? 0 : rects.Max(r => r.Y + (int)r.Height);
        var spots = new List<(int, int)>();
        foreach (var (w, h) in parked)
        {
            spots.Add((x, y));
            x += (int)w;
            y += (int)h;
        }
        return spots;
    }

    /// <summary>
    /// Copy of <paramref name="replay"/> without the paths that drove <paramref name="stableIds"/>,
    /// with the mode table compacted and every index rewritten to match. Paths are in
    /// QDC_VIRTUAL_MODE_AWARE form (two 16-bit indices per field), as <see cref="DisplayService"/> captures them.
    /// </summary>
    public static ReplayPayload Without(ReplayPayload replay, IReadOnlySet<string> stableIds)
    {
        if (stableIds.Count == 0)
            return replay;
        var kept = replay.Paths.Where(p => p.MonitorStableId is null || !stableIds.Contains(p.MonitorStableId)).ToList();
        if (kept.Count == replay.Paths.Count)
            return replay;

        const uint Invalid = 0xFFFF;
        var map = new Dictionary<uint, uint>();
        var modes = new List<ReplayMode>();
        uint Remap(uint index)
        {
            if (index == Invalid || index >= replay.Modes.Count)
                return index;
            if (!map.TryGetValue(index, out var to))
            {
                to = (uint)modes.Count;
                modes.Add(replay.Modes[(int)index]);
                map[index] = to;
            }
            return to;
        }

        var paths = kept.Select(p =>
        {
            // Source: cloneGroupId (low 16) stays, sourceModeInfoIdx (high 16) moves.
            var sourceIdx = Remap(p.SourceModeInfoIdx >> 16);
            // Target: desktopModeInfoIdx (low 16) and targetModeInfoIdx (high 16) both move.
            var desktopIdx = Remap(p.TargetModeInfoIdx & 0xFFFF);
            var targetIdx = Remap(p.TargetModeInfoIdx >> 16);
            return p with
            {
                SourceModeInfoIdx = (p.SourceModeInfoIdx & 0xFFFF) | (sourceIdx << 16),
                TargetModeInfoIdx = desktopIdx | (targetIdx << 16),
            };
        }).ToList();

        return replay with { Paths = paths, Modes = modes };
    }

    /// <summary>
    /// Switches on every connected audio-only screen that is currently off, except those
    /// <paramref name="wantedOff"/> lists. Returns the names switched on; an empty list
    /// means nothing needed doing. Throws <see cref="CcdException"/> only on a failed query.
    /// </summary>
    public static List<string> AttachInactive(IReadOnlySet<string> wantedOff, Action<string> log)
    {
        // Classic (not virtual-mode-aware) form: there, a path whose mode indices are left invalid
        // lets Windows pick its mode while every other path keeps its own. Windows rejects the
        // same request in virtual-mode-aware form (ERROR_INVALID_PARAMETER).
        var (paths, modes) = CcdApi.QueryActive(QueryDisplayFlags.AllPaths);
        var active = paths.Where(p => (p.Flags & DISPLAYCONFIG_PATH_INFO.PATH_ACTIVE) != 0).ToList();
        var usedTargets = active.Select(p => (p.TargetInfo.AdapterId.ToUInt64(), p.TargetInfo.Id)).ToHashSet();
        var usedSources = active.Select(p => (p.SourceInfo.AdapterId.ToUInt64(), p.SourceInfo.Id)).ToHashSet();

        var added = new List<DISPLAYCONFIG_PATH_INFO>();
        var names = new List<string>();
        foreach (var p in paths)
        {
            if ((p.Flags & DISPLAYCONFIG_PATH_INFO.PATH_ACTIVE) != 0 || p.TargetInfo.TargetAvailable == 0)
                continue;
            var target = (p.TargetInfo.AdapterId.ToUInt64(), p.TargetInfo.Id);
            var source = (p.SourceInfo.AdapterId.ToUInt64(), p.SourceInfo.Id);
            if (usedTargets.Contains(target) || usedSources.Contains(source))
                continue;

            var name = CcdApi.GetTargetName(p.TargetInfo.AdapterId, p.TargetInfo.Id);
            if (!name.Succeeded || string.IsNullOrEmpty(name.Value.MonitorDevicePath))
                continue;
            var edid = EdidReader.TryReadFromDevicePath(name.Value.MonitorDevicePath);
            var friendly = string.IsNullOrWhiteSpace(name.Value.MonitorFriendlyDeviceName) ? edid?.DisplayName : name.Value.MonitorFriendlyDeviceName;
            if (!LooksAudioOnly(friendly, edid))
                continue;
            if (edid is not null && wantedOff.Contains(edid.StableId))
                continue;

            var path = p;
            path.Flags |= DISPLAYCONFIG_PATH_INFO.PATH_ACTIVE;
            path.SourceInfo.ModeInfoIdx = DISPLAYCONFIG_PATH_SOURCE_INFO.PATH_MODE_IDX_INVALID;
            path.TargetInfo.ModeInfoIdx = DISPLAYCONFIG_PATH_SOURCE_INFO.PATH_MODE_IDX_INVALID;
            added.Add(path);
            usedTargets.Add(target);
            usedSources.Add(source);
            names.Add(friendly ?? edid?.StableId ?? "audio-only screen");
        }

        if (added.Count == 0)
            return names;

        var all = active.Concat(added).ToArray();
        var err = CcdApi.Apply(all, modes, virtualModeAware: false);
        if (err != 0)
        {
            log($"switching on {string.Join(", ", names)} with the current modes failed ({err}); letting Windows pick the modes");
            err = CcdApi.ApplyTopologyOnly(all);
        }
        if (err != 0)
        {
            log($"could not switch on {string.Join(", ", names)} (error {err})");
            return [];
        }
        return names;
    }
}
