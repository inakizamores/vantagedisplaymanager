namespace Vantage.Core.Models;

/// <summary>Per-display desired state inside a profile — the normalized schema (BLUEPRINT §4).</summary>
public sealed record ProfileDisplay
{
    public required MonitorIdentity Identity { get; init; }
    public bool Enabled { get; init; } = true;
    public bool Primary { get; init; }
    public int PositionX { get; init; }
    public int PositionY { get; init; }
    public uint Width { get; init; }
    public uint Height { get; init; }
    public uint RefreshMillihertz { get; init; }
    public DisplayRotation Rotation { get; init; } = DisplayRotation.Landscape;
    public int? DpiScalePercent { get; init; }
    public bool? HdrEnabled { get; init; }
    public double? SdrWhiteLevelNits { get; init; }
    /// <summary>Output color depth (bpc) via the GPU vendor API. HDR presets pin 10, SDR presets pin 8 — leaving it floating causes washed-out colors when the driver keeps the wrong depth across HDR toggles.</summary>
    public int? ColorDepthBpc { get; init; }
    /// <summary>
    /// Windows' "Automatically manage color for apps" (ACM) for this display. Windows only acts on it
    /// in SDR, where it can make the picture look gray, and only takes it in SDR: an SDR profile sets
    /// it after the HDR step, an HDR profile on the way into HDR. Null: the profile leaves it alone.
    /// </summary>
    public bool? AutoColorManagement { get; init; }
    /// <summary>Reserved for vendor blobs (Surround/Eyefinity/DRS) — BLUEPRINT P5.</summary>
    public Dictionary<string, string>? VendorExtras { get; init; }
}

public sealed record VantageProfile
{
    public required Guid Id { get; init; }
    public required string Name { get; set; }
    public DateTimeOffset CreatedAt { get; init; } = DateTimeOffset.Now;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.Now;
    public string? Hotkey { get; set; }
    /// <summary>Icon used by this profile's shortcuts — null means the auto-rendered layout thumbnail.</summary>
    public string? IconPath { get; set; }
    /// <summary>.lnk files created for this profile, so they can be refreshed or removed along with it.</summary>
    public List<string>? ShortcutPaths { get; set; }
    public required List<ProfileDisplay> Displays { get; init; }
    public required ReplayPayload Replay { get; init; }
    /// <summary>
    /// Monitor settings sent over DDC/CI when the profile is applied — brightness, input source.
    /// May name monitors the profile switches off (an input switch has to reach a monitor before
    /// it leaves the desktop). Null or empty: the profile touches no monitor settings.
    /// </summary>
    public List<MonitorAction>? MonitorActions { get; set; }
}

/// <summary>What a profile does to one monitor's own settings when it is applied (issues #18, #19).</summary>
public sealed record MonitorAction
{
    /// <summary>Not <c>required</c>: one damaged entry must not make the whole profile file unreadable.</summary>
    public MonitorIdentity Identity { get; init; } = null!;
    /// <summary>Monitor brightness, 0–100 of the monitor's own range (DDC/CI VCP 0x10).</summary>
    public int? BrightnessPercent { get; init; }
    /// <summary>Input source to switch to (DDC/CI VCP 0x60), e.g. 0x11 for HDMI 1.</summary>
    public uint? InputSource { get; init; }

    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsEmpty => Identity is null || (BrightnessPercent is null && InputSource is null);
}

/// <summary>Versioned on-disk envelope (BLUEPRINT P8).</summary>
public sealed record ProfileFileEnvelope
{
    public int SchemaVersion { get; init; } = 1;
    public DateTimeOffset LastUpdated { get; set; } = DateTimeOffset.Now;
    public List<VantageProfile> Profiles { get; init; } = [];
}

public enum DisplayMatchKind
{
    Match,
    MatchWithTolerance,
    Mismatch,
    /// <summary>Not seen at all: unplugged, powered off at its button, or showing another input and dropped off the cable.</summary>
    DisplayMissing,
    /// <summary>Plugged in and seen by Windows, but switched off. Applying the profile switches it on.</summary>
    DisplayOff,
}

public sealed record FieldDiff(string Field, string Expected, string Actual);

/// <summary>A connector this session: adapter LUID + CCD target id. Session-scoped, never persisted.</summary>
public sealed record TargetLocation(ulong AdapterLuid, uint TargetId);

public sealed record DisplayMatchResult
{
    public required MonitorIdentity ProfileIdentity { get; init; }
    public required DisplayMatchKind Kind { get; init; }
    public List<FieldDiff> Diffs { get; init; } = [];

    /// <summary>
    /// Stable id of the live monitor this entry was paired with (active or switched off), or null.
    /// Usually equal to <see cref="ProfileIdentity"/>'s, but not always: identical panels saved
    /// before their ids were told apart pair up by connector or by position instead.
    /// </summary>
    public string? LiveStableId { get; init; }

    /// <summary>Where that monitor is plugged in this session (adapter LUID, CCD target id), or null.</summary>
    public TargetLocation? LiveTarget { get; init; }
}

/// <summary>Scored, per-field result of comparing a profile against live state — never a bare bool (BLUEPRINT P1).</summary>
public sealed record ProfileMatchResult
{
    public required Guid ProfileId { get; init; }
    public required List<DisplayMatchResult> Displays { get; init; }
    /// <summary>Displays currently active that the profile doesn't mention.</summary>
    public List<string> UnexpectedActiveDisplays { get; init; } = [];

    /// <summary>All profile displays matched (possibly within tolerance) and no extras are active.</summary>
    public bool IsActive =>
        UnexpectedActiveDisplays.Count == 0 &&
        Displays.All(d => d.Kind is DisplayMatchKind.Match or DisplayMatchKind.MatchWithTolerance);

    /// <summary>
    /// Every display the profile needs is currently connected (though maybe not in the right
    /// mode, and maybe switched off — applying switches those on).
    /// </summary>
    public bool IsPossible => Displays.All(d => d.Kind != DisplayMatchKind.DisplayMissing);

    /// <summary>Displays the profile needs that are connected but switched off right now.</summary>
    public IEnumerable<MonitorIdentity> SwitchedOff =>
        Displays.Where(d => d.Kind == DisplayMatchKind.DisplayOff).Select(d => d.ProfileIdentity);

    /// <summary>Displays the profile needs that Windows can't see at all right now.</summary>
    public IEnumerable<MonitorIdentity> Missing =>
        Displays.Where(d => d.Kind == DisplayMatchKind.DisplayMissing).Select(d => d.ProfileIdentity);
}
