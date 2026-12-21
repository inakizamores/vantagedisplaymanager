using Vantage.Core.Models;
using Vantage.Interop;
using Vantage.Interop.Ccd;
using Vantage.Interop.Gdi;

namespace Vantage.Core.Services;

public enum ApplyStepKind
{
    ResolveAdapters,
    Validate,
    ApplyTopology,
    ApplyModes,
    WaitForSettle,
    ApplyDpi,
    ApplyHdr,
    ApplyColorDepth,
    ApplyAutoColorManagement,
    ApplySdrWhiteLevel,
    MonitorSettings,
    Verify,
    AutoRevert,
}

public sealed record ApplyProgress(ApplyStepKind Step, string Message);

public sealed record ApplyReport
{
    public required bool Succeeded { get; init; }
    public required List<string> Log { get; init; }
    public ProfileMatchResult? FinalMatch { get; init; }
    public string? FailureReason { get; init; }
    /// <summary>Non-fatal differences (e.g. HDR didn't verify) — config kept, user informed.</summary>
    public List<string> Warnings { get; init; } = [];
    /// <summary>True when a hard failure was detected and the previous configuration was restored.</summary>
    public bool AutoReverted { get; init; }
}

/// <summary>
/// Applies a profile using the verified pipeline from BLUEPRINT §5:
/// resolve LUIDs → validate → apply → settle (poll-with-deadline, no fixed sleeps) →
/// DPI → HDR → SDR white level → final semantic verify. Every setter is re-checked.
///
/// Failure policy is automatic — no user confirmation (DisplayMagician-style UX, but
/// verified): a HARD failure (wrong geometry, missing display) rolls the previous
/// configuration back automatically; SOFT failures (HDR/DPI didn't verify) keep the
/// new configuration and surface warnings.
/// </summary>
/// <param name="monitorControls">For a profile's monitor settings (DDC/CI). Null: those are skipped.</param>
public sealed class ApplyEngine(DisplayService displayService, MonitorControls? monitorControls = null)
{
    private static readonly TimeSpan SettleTimeout = TimeSpan.FromSeconds(10);

    /// <summary>
    /// How often the engine re-checks a change it is waiting on. A full <c>Capture()</c> costs
    /// about 3 ms on a two-display setup, so checking every 40 ms is a ~7% duty cycle — cheap
    /// enough that the granularity, rather than the polling, is what bounds the wait.
    /// </summary>
    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(40);

    private const int SetterRetries = 3;

    /// <summary>Diff fields that never justify an automatic rollback.</summary>
    private static readonly HashSet<string> SoftFields = new(StringComparer.Ordinal) { "hdr", "dpiScale", "colorDepth" };

    public Task<ApplyReport> ApplyAsync(
        VantageProfile profile,
        IProgress<ApplyProgress>? progress = null,
        CancellationToken ct = default)
        => ApplyInternalAsync(profile, progress, ct, allowRollback: true);

    private async Task<ApplyReport> ApplyInternalAsync(
        VantageProfile profile,
        IProgress<ApplyProgress>? progress,
        CancellationToken ct,
        bool allowRollback)
    {
        var log = new List<string>();
        void Report(ApplyStepKind step, string message)
        {
            log.Add($"[{step}] {message}");
            progress?.Report(new ApplyProgress(step, message));
        }

        // Refuse before touching anything. A rollback goes ahead regardless: the screen may have
        // been locked halfway through, and trying beats leaving the setup half changed.
        if (allowRollback && !DesktopState.AcceptsDisplayChanges)
        {
            return Fail(log, "Windows isn't accepting display changes while the screen is locked, a screen saver " +
                             "is running or a permission prompt is open. Nothing was changed. Try again after that.");
        }

        VantageProfile? rollback = null;
        var sentAwayOuter = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            // 1. Resolve adapter LUIDs: stored LUID → adapter device path → current LUID (P3).
            Report(ApplyStepKind.ResolveAdapters, "Re-mapping adapter identifiers for this session");
            // Switched-off monitors are listed too: a profile that needs one switches it on,
            // rather than refusing as if it were unplugged (issues #8, #19).
            var current = displayService.Capture(includeInactive: true);
            if (allowRollback)
                rollback = ProfileStore.FromSnapshot(current, "(automatic rollback)");
            var luidMap = BuildLuidMap(profile.Replay, current, log);

            var before = ProfileMatcher.Match(profile, current);
            var missing = before.Missing.Select(Name).ToList();
            if (missing.Count > 0)
                return Fail(log, MissingMessage(missing));

            var switchingOn = before.SwitchedOff.Select(Name).ToList();
            if (switchingOn.Count > 0)
                Report(ApplyStepKind.ApplyTopology, $"Switching on {string.Join(", ", switchingOn)} (connected but off)");

            // Monitor settings for monitors this profile takes off the desktop go first: DDC/CI
            // only reaches a monitor while it is on the desktop. That is how an input switch hands
            // a shared monitor to another computer before Windows lets go of it (issue #19).
            var monitorWarnings = new List<string>();
            var actions = allowRollback && monitorControls is not null
                ? profile.MonitorActions?.Where(a => !a.IsEmpty).ToList() ?? []
                : [];
            var (leaving, arriving) = PlanMonitorActions(profile, actions, before, current);
            // Monitors whose input was switched away: they may drop off the cable, so a rollback
            // must not expect them back (and shouldn't extend the desktop onto another computer's picture).
            var sentAway = sentAwayOuter;
            async Task SendLeavingAsync()
            {
                foreach (var (action, live) in leaving)
                    if (await ApplyMonitorActionAsync(action, live, Report, monitorWarnings).ConfigureAwait(false))
                        sentAway.Add(live.Identity.StableId);
            }
            ApplyReport FailAfter(string reason) => Fail(log, monitorWarnings.Count == 0
                ? reason
                : $"{reason} Monitor settings already sent: {string.Join("; ", monitorWarnings)}");

            // Looked at now, before anything moves: for a few hundred milliseconds around a mode
            // change the driver reports plain RGB no matter what it has stored.
            var mislabelled = current.Displays.Where(IsSdrLabelledBt2020).Select(d => d.Identity.StableId)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            // 2. Skip the CCD replay entirely when the same set of displays is already active —
            //    mode/position differences are reconciled per-display below with a single
            //    desktop transition (fewer flashes than replay-then-reconcile).
            //    An audio-only screen the profile doesn't list stays on beside it, so it doesn't
            //    count: replaying without it would switch it off and take its audio away.
            var wantedIds = profile.Displays.Where(d => d.Enabled).Select(d => d.Identity.StableId)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            var keptOn = AudioOnlyDisplays.Unmanaged(profile, current).Select(d => d.Identity.StableId)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            var liveIds = current.Displays.Select(d => d.Identity.StableId)
                .Where(id => !keptOn.Contains(id))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            var sameTopology = wantedIds.SetEquals(liveIds) && switchingOn.Count == 0;

            if (sameTopology)
            {
                Report(ApplyStepKind.ApplyTopology, "Same displays as now, so the topology replay is skipped");
                // Nothing leaves the desktop, so every monitor setting can wait until the end.
                arriving.AddRange(leaving.Select(l => l.Action));
                leaving.Clear();
            }
            else
            {
                var (paths, modes) = DisplayService.ToNative(profile.Replay, luidMap);

                // A monitor that has moved to another connector since the profile was saved is
                // driven where it is now, not where it used to be.
                var moves = ReplayRetarget.Plan(profile, before, paths, out var retargetNote);
                if (retargetNote is not null)
                    Report(ApplyStepKind.ResolveAdapters, retargetNote);
                if (moves.Count > 0)
                    ReplayRetarget.Apply(paths, modes, moves);

                string Rejected(int error) => switchingOn.Count > 0
                    ? $"Windows would not switch on {string.Join(", ", switchingOn)} (error {error}). " +
                      "If the monitor is showing another input or asleep, wake it or switch it to this PC and try again."
                    : $"Windows rejected the configuration (error {error}).";

                // Validate before touching anything.
                Report(ApplyStepKind.Validate, "Validating configuration with Windows (SDC_VALIDATE)");
                var err = CcdApi.Validate(paths, modes);
                if (err != 0)
                {
                    Report(ApplyStepKind.Validate, $"Full-config validation failed ({err}); trying topology-only fallback");
                    // Monitor settings for leaving monitors only go out once Windows has said yes:
                    // an input handed to another computer is not something a failed apply can undo.
                    if (leaving.Count > 0)
                    {
                        err = CcdApi.ValidateTopologyOnly(paths);
                        if (err != 0)
                            return Fail(log, Rejected(err));
                        await SendLeavingAsync().ConfigureAwait(false);
                    }
                    err = CcdApi.ApplyTopologyOnly(paths);
                    if (err != 0)
                        return FailAfter(Rejected(err));
                    Report(ApplyStepKind.ApplyTopology, "Applied topology-only fallback");
                }
                else
                {
                    ct.ThrowIfCancellationRequested();
                    await SendLeavingAsync().ConfigureAwait(false);
                    Report(ApplyStepKind.ApplyTopology, "Applying display topology and modes");
                    err = CcdApi.Apply(paths, modes);
                    if (err != 0)
                        return FailAfter($"SetDisplayConfig failed (error {err}).");
                }

                // Handles for DDC/CI belong to the arrangement that just ended.
                monitorControls?.Invalidate();
            }

            // An audio-only screen that is off (switched off by the replay above, by an older
            // profile or by Windows) goes back on before the modes are reconciled, so it gets
            // parked in the same transition.
            var switchedOn = await KeepAudioOnlyOnAsync(profile, Report, ct).ConfigureAwait(false);

            // 3. Reconcile per-display modes/positions/primary in one staged desktop transition.
            var staged = ReconcileModes(profile, Report) || switchedOn;

            // 4. Wait for the OS to settle — poll with deadline, never a blind sleep (P2/P7).
            if (!sameTopology || staged)
            {
                Report(ApplyStepKind.WaitForSettle, "Waiting for Windows to settle the new configuration");
                var settled = await WaitForSettleAsync(profile, ct).ConfigureAwait(false);
                Report(ApplyStepKind.WaitForSettle, settled ? "Configuration settled" : "Windows took too long to settle; going on with the per-display settings");
            }

            // 5. Per-display settings, each verified by re-query.
            var snapshot = displayService.Capture();
            var liveFor = ProfileMatcher.LiveDisplays(profile, snapshot);

            for (var i = 0; i < profile.Displays.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                var wanted = profile.Displays[i];
                if (!wanted.Enabled || liveFor[i] is not { } live)
                    continue;

                var luid = new LUID
                {
                    LowPart = (uint)(live.Address.AdapterLuid & 0xFFFFFFFF),
                    HighPart = (int)(live.Address.AdapterLuid >> 32),
                };

                await ApplyDpiAsync(wanted, live, luid, Report, ct).ConfigureAwait(false);
                await ApplyHdrAsync(wanted, live, luid, Report, ct).ConfigureAwait(false);
                // Leaving HDR rewrites too: what an older version pinned there only shows once it is off.
                // Never for a display that ends up in HDR: an unneeded color write there makes the
                // driver drop its output to SDR while Windows still believes it is sending HDR.
                var rewriteColor = wanted.HdrEnabled != true
                    && (mislabelled.Contains(wanted.Identity.StableId)
                        || (live.Hdr.Enabled && wanted.HdrEnabled == false));
                var hdrNow = live.Hdr.Supported && wanted.HdrEnabled is not null
                    ? VerifyHdr(luid, live.Address.TargetId, expected: true)
                    : live.Hdr.Enabled;
                DepthChange? depthChange = null;
                if (DepthBelongsToMode(wanted.HdrEnabled, live.Hdr.Supported, hdrNow))
                    depthChange = await ApplyColorDepthAsync(wanted, live, rewriteColor, Report, ct).ConfigureAwait(false);
                else
                    Report(ApplyStepKind.ApplyColorDepth, $"{live.Identity.FriendlyName}: HDR did not change, so its color depth was left alone");
                // Last of the color steps, and only where Windows uses it: in SDR.
                if (AutoColorBelongsToMode(wanted.HdrEnabled, hdrNow))
                    await ApplyAutoColorManagementAsync(wanted, live, luid, depthChange, Report, ct).ConfigureAwait(false);
                ApplySdrWhiteLevel(wanted, live, luid, Report);
            }

            // 6. Final semantic verification (P1) — the truth comes from re-capture, not from
            //    setters — then automatic failure policy: hard problems revert, soft ones warn.
            Report(ApplyStepKind.Verify, "Verifying final state");
            var final = displayService.Capture(includeInactive: true);
            var match = ProfileMatcher.Match(profile, final);
            var (hardProblems, warnings) = ClassifyProblems(match);

            if (hardProblems.Count == 0)
            {
                // Monitor settings for the monitors the profile keeps on, now that they are on.
                // Never a reason to roll back: the arrangement is right, these are extras.
                foreach (var action in arriving)
                {
                    if (LiveFor(action, profile, match, final.Displays) is { } live)
                        await ApplyMonitorActionAsync(action, live, Report, monitorWarnings).ConfigureAwait(false);
                    else
                        // Already showing another input or unplugged: nothing to reach, nothing wrong.
                        Report(ApplyStepKind.MonitorSettings, $"{Name(action.Identity)} isn't on the desktop; its monitor settings were skipped");
                }
                warnings.AddRange(monitorWarnings);

                Report(ApplyStepKind.Verify, warnings.Count == 0
                    ? "Profile is now active"
                    : $"Profile applied with {warnings.Count} warning(s)");
                return new ApplyReport { Succeeded = true, Log = log, FinalMatch = match, Warnings = warnings };
            }

            Report(ApplyStepKind.Verify, $"Verification failed: {string.Join("; ", hardProblems)}");
            warnings.AddRange(monitorWarnings);
            var reverted = await TryRollbackAsync(Without(rollback, sentAway), allowRollback, progress, log, Report).ConfigureAwait(false);
            return new ApplyReport
            {
                Succeeded = false,
                Log = log,
                FinalMatch = match,
                Warnings = warnings,
                AutoReverted = reverted,
                FailureReason = string.Join("; ", hardProblems),
            };
        }
        catch (OperationCanceledException)
        {
            return Fail(log, "Cancelled.");
        }
        catch (Exception ex) when (ex is CcdException or System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            Report(ApplyStepKind.Verify, $"Apply failed with an error: {ex.Message}");
            var reverted = await TryRollbackAsync(Without(rollback, sentAwayOuter), allowRollback, progress, log, Report).ConfigureAwait(false);
            return new ApplyReport
            {
                Succeeded = false,
                Log = log,
                AutoReverted = reverted,
                FailureReason = ex.Message,
            };
        }
    }

    /// <summary>Splits verification diffs into hard problems (auto-revert) and soft warnings (keep + inform).</summary>
    private static (List<string> Hard, List<string> Soft) ClassifyProblems(ProfileMatchResult match)
    {
        var hard = new List<string>();
        var soft = new List<string>();

        foreach (var d in match.Displays)
        {
            var name = d.ProfileIdentity.FriendlyName ?? d.ProfileIdentity.StableId;
            if (d.Kind == DisplayMatchKind.DisplayMissing)
            {
                hard.Add($"{name} disappeared during apply");
                continue;
            }
            if (d.Kind == DisplayMatchKind.DisplayOff)
            {
                hard.Add($"{name} is connected but did not switch on");
                continue;
            }
            foreach (var diff in d.Diffs)
            {
                var text = $"{name}: {diff.Field} expected {diff.Expected}, got {diff.Actual}";
                if (SoftFields.Contains(diff.Field))
                    soft.Add(text);
                else
                    hard.Add(text);
            }
        }

        if (match.UnexpectedActiveDisplays.Count > 0)
            hard.Add($"unexpected active display(s): {string.Join(", ", match.UnexpectedActiveDisplays)}");

        return (hard, soft);
    }

    private async Task<bool> TryRollbackAsync(
        VantageProfile? rollback,
        bool allowRollback,
        IProgress<ApplyProgress>? progress,
        List<string> log,
        Action<ApplyStepKind, string> report)
    {
        if (!allowRollback || rollback is null)
            return false;

        report(ApplyStepKind.AutoRevert, "Restoring the previous configuration automatically");
        var revertReport = await ApplyInternalAsync(rollback, progress, CancellationToken.None, allowRollback: false)
            .ConfigureAwait(false);
        log.AddRange(revertReport.Log.Select(l => "  (revert) " + l));
        report(ApplyStepKind.AutoRevert, revertReport.Succeeded
            ? "Previous configuration restored"
            : "The rollback couldn't be fully checked. Look over your display settings");
        return revertReport.Succeeded;
    }

    private static ApplyReport Fail(List<string> log, string reason)
    {
        log.Add($"[Failed] {reason}");
        return new ApplyReport { Succeeded = false, Log = log, FailureReason = reason };
    }

    private static string Name(MonitorIdentity identity) => identity.FriendlyName ?? identity.StableId;

    /// <summary>
    /// Splits a profile's monitor settings into those sent before the arrangement changes — for
    /// monitors on the desktop now that the profile won't keep on, which DDC/CI can only reach
    /// while they are still there — and those sent after, for monitors the profile keeps or
    /// switches on (and monitors not connected now, which are looked for again afterwards).
    /// </summary>
    internal static (List<(MonitorAction Action, DisplayState Live)> Before, List<MonitorAction> After) PlanMonitorActions(
        VantageProfile profile, IReadOnlyList<MonitorAction> actions, ProfileMatchResult match, SystemSnapshot current)
    {
        var keptLive = Enumerable.Range(0, Math.Min(profile.Displays.Count, match.Displays.Count))
            .Where(i => profile.Displays[i].Enabled && match.Displays[i].LiveStableId is not null)
            .Select(i => match.Displays[i].LiveStableId!)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var before = new List<(MonitorAction, DisplayState)>();
        var after = new List<MonitorAction>();
        foreach (var action in actions)
        {
            if (LiveFor(action, profile, match, current.Displays) is { } live && !keptLive.Contains(live.Identity.StableId))
                before.Add((action, live));
            else
                after.Add(action);
        }
        return (before, after);
    }

    /// <summary>
    /// The display a monitor setting is for. A setting for one of the profile's own monitors
    /// follows the matcher's pairing — with identical panels that is the one the profile will
    /// drive, which an id lookup alone could get wrong (#9). Anything else is looked up by id.
    /// </summary>
    internal static DisplayState? LiveFor(MonitorAction action, VantageProfile profile, ProfileMatchResult match, IReadOnlyList<DisplayState> displays)
    {
        for (var i = 0; i < Math.Min(profile.Displays.Count, match.Displays.Count); i++)
        {
            if (!string.Equals(profile.Displays[i].Identity.StableId, action.Identity.StableId, StringComparison.OrdinalIgnoreCase))
                continue;
            if (match.Displays[i].LiveStableId is { } liveId)
                return displays.FirstOrDefault(d => string.Equals(d.Identity.StableId, liveId, StringComparison.OrdinalIgnoreCase));
            break;
        }
        return ProfileMatcher.Find(action.Identity, displays);
    }

    /// <summary>The rollback profile without the monitors handed to another input.</summary>
    internal static VantageProfile? Without(VantageProfile? rollback, IReadOnlySet<string> stableIds)
    {
        if (rollback is null || stableIds.Count == 0)
            return rollback;
        return rollback with
        {
            Displays = rollback.Displays.Where(d => !stableIds.Contains(d.Identity.StableId)).ToList(),
            Replay = rollback.Replay with
            {
                Paths = rollback.Replay.Paths.Where(p => p.MonitorStableId is null || !stableIds.Contains(p.MonitorStableId)).ToList(),
            },
        };
    }

    /// <summary>
    /// Brightness, then input — an input switch may take the monitor out of reach. True when an
    /// input switch was acknowledged.
    /// </summary>
    private async Task<bool> ApplyMonitorActionAsync(
        MonitorAction action, DisplayState live, Action<ApplyStepKind, string> report, List<string> warnings)
    {
        var name = Name(live.Identity);
        if (action.BrightnessPercent is { } pct)
        {
            if (await monitorControls!.SetBrightnessAsync(live, pct, monitorOnly: true).ConfigureAwait(false))
                report(ApplyStepKind.MonitorSettings, $"{name}: brightness set to {pct}%");
            else
                warnings.Add($"{name}: brightness could not be set to {pct}% over DDC/CI");
        }
        if (action.InputSource is { } input)
        {
            var problem = await monitorControls!.SetInputAsync(live, input).ConfigureAwait(false);
            if (problem is null)
            {
                report(ApplyStepKind.MonitorSettings, $"{name}: switched to {VcpCapabilities.InputName(input)}");
                return true;
            }
            warnings.Add($"{name}: could not switch to {VcpCapabilities.InputName(input)}: {problem}");
        }
        return false;
    }

    /// <summary>What to tell someone whose profile needs a monitor Windows can't see at all.</summary>
    internal static string MissingMessage(IReadOnlyList<string> names) =>
        $"{string.Join(", ", names)} {(names.Count == 1 ? "isn't" : "aren't")} connected right now, so this profile can't be applied. " +
        "If it's plugged in, make sure it's powered on and set to this PC's input. Windows can't see a monitor " +
        "that is off at its power button or showing another input.";

    internal static Dictionary<ulong, ulong> BuildLuidMap(ReplayPayload replay, SystemSnapshot current, List<string> log)
    {
        // Current adapter device path → current LUID. Switched-off monitors count too: an
        // adapter whose every screen is off has no active display to learn its LUID from.
        var currentByPath = new Dictionary<string, ulong>(StringComparer.OrdinalIgnoreCase);
        foreach (var d in current.Displays)
        {
            if (d.AdapterDevicePath is { Length: > 0 } path)
                currentByPath[path] = d.Address.AdapterLuid;
        }
        foreach (var d in current.Inactive)
        {
            if (d.AdapterDevicePath is { Length: > 0 } path)
                currentByPath.TryAdd(path, d.AdapterLuid);
        }

        var map = new Dictionary<ulong, ulong>();
        foreach (var (storedLuidHex, adapterPath) in replay.AdapterPaths)
        {
            if (!ulong.TryParse(storedLuidHex, System.Globalization.NumberStyles.HexNumber, null, out var storedLuid))
                continue;
            if (currentByPath.TryGetValue(adapterPath, out var currentLuid))
            {
                if (storedLuid != currentLuid)
                    log.Add($"[ResolveAdapters] {adapterPath}: {storedLuidHex} -> {currentLuid:X}");
                map[storedLuid] = currentLuid;
            }
            else
            {
                log.Add($"[ResolveAdapters] Adapter not present this session: {adapterPath}");
            }
        }
        return map;
    }

    /// <summary>
    /// Stages resolution/refresh/position/primary changes for every display that differs,
    /// then commits them as one desktop transition. Returns true if anything was staged.
    /// </summary>
    private bool ReconcileModes(VantageProfile profile, Action<ApplyStepKind, string> report)
    {
        var snapshot = displayService.Capture();
        var liveFor = ProfileMatcher.LiveDisplays(profile, snapshot);
        var staged = false;

        for (var i = 0; i < profile.Displays.Count; i++)
        {
            var wanted = profile.Displays[i];
            if (!wanted.Enabled || liveFor[i] is not { } live || live.GdiDeviceName is not { Length: > 0 } gdiName)
                continue;

            var wantedHz = (uint)Math.Round(wanted.RefreshMillihertz / 1000.0);
            var liveHz = (uint)Math.Round(live.RefreshMillihertz / 1000.0);
            var modeDiffers = wanted.Width != live.Width || wanted.Height != live.Height || wantedHz != liveHz;
            var placementDiffers = wanted.PositionX != live.PositionX || wanted.PositionY != live.PositionY
                                   || wanted.Primary != live.IsPrimary;
            if (!modeDiffers && !placementDiffers)
                continue;

            var result = GdiApi.StageModeChange(
                gdiName, wanted.Width, wanted.Height, wantedHz,
                wanted.PositionX, wanted.PositionY,
                setPrimary: wanted.Primary && !live.IsPrimary);

            if (result is DispChangeResult.Successful or DispChangeResult.Restart)
            {
                staged = true;
                report(ApplyStepKind.ApplyModes,
                    $"{live.Identity.FriendlyName}: staging {wanted.Width}x{wanted.Height} @ {wantedHz} Hz at ({wanted.PositionX},{wanted.PositionY})");
            }
            else
            {
                report(ApplyStepKind.ApplyModes, $"{live.Identity.FriendlyName}: stage failed ({result})");
            }
        }

        staged |= ParkAudioOnly(profile, snapshot, report);

        if (!staged)
            return false;

        var commit = GdiApi.CommitStaged();
        report(ApplyStepKind.ApplyModes, commit == DispChangeResult.Successful
            ? "Mode changes committed"
            : $"Mode commit returned {commit}");
        return true;
    }

    /// <summary>
    /// Switches connected audio-only screens back on when they are off. Never fails the apply:
    /// the profile's own displays matter more than the receiver, so problems are only reported.
    /// </summary>
    private async Task<bool> KeepAudioOnlyOnAsync(
        VantageProfile profile, Action<ApplyStepKind, string> report, CancellationToken ct)
    {
        if (!AudioOnlyDisplays.KeepConnected)
            return false;

        // A profile that lists an audio-only screen as off gets its way.
        var wantedOff = profile.Displays.Where(d => !d.Enabled)
            .Select(d => MonitorIdentityResolver.BaseId(d.Identity.StableId))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        List<string> names;
        try
        {
            names = AudioOnlyDisplays.AttachInactive(wantedOff, msg => report(ApplyStepKind.ApplyTopology, msg));
        }
        catch (CcdException ex)
        {
            report(ApplyStepKind.ApplyTopology, $"Could not check audio-only screens: {ex.Message}");
            return false;
        }
        if (names.Count == 0)
            return false;

        report(ApplyStepKind.ApplyTopology, $"Switched {string.Join(", ", names)} back on (audio-only screen)");
        // Wait until Windows lists it with a desktop name, so it can be parked right away.
        await PollUntilAsync(
            () => displayService.Capture().Displays.Count(d => d.AudioOnly && d.GdiDeviceName is { Length: > 0 }) >= names.Count,
            TimeSpan.FromSeconds(3), ct).ConfigureAwait(false);
        return true;
    }

    /// <summary>Stages audio-only screens at the corner of the profile's desktop. True if anything moved.</summary>
    private static bool ParkAudioOnly(VantageProfile profile, SystemSnapshot snapshot, Action<ApplyStepKind, string> report)
    {
        var parked = AudioOnlyDisplays.Unmanaged(profile, snapshot)
            .Where(d => d.GdiDeviceName is { Length: > 0 })
            .OrderBy(d => d.Identity.StableId, StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (parked.Count == 0)
            return false;

        var desktop = profile.Displays.Where(d => d.Enabled).Select(d => (d.PositionX, d.PositionY, d.Width, d.Height));
        var spots = AudioOnlyDisplays.ParkingSpots(desktop, parked.Select(d => (d.Width, d.Height)));
        var staged = false;
        for (var i = 0; i < parked.Count; i++)
        {
            var (x, y) = spots[i];
            var d = parked[i];
            if (d.PositionX == x && d.PositionY == y)
                continue;
            var result = GdiApi.StagePosition(d.GdiDeviceName!, x, y);
            if (result is DispChangeResult.Successful or DispChangeResult.Restart)
            {
                staged = true;
                report(ApplyStepKind.ApplyModes, $"{d.Identity.FriendlyName}: keeping it on, parked at ({x},{y}) (audio-only screen)");
            }
            else
            {
                report(ApplyStepKind.ApplyModes, $"{d.Identity.FriendlyName}: could not park it ({result})");
            }
        }
        return staged;
    }

    private async Task<bool> WaitForSettleAsync(VantageProfile profile, CancellationToken ct)
    {
        var deadline = DateTimeOffset.UtcNow + SettleTimeout;
        while (DateTimeOffset.UtcNow < deadline)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var snapshot = displayService.Capture();
                var match = ProfileMatcher.Match(profile, snapshot);
                // Topology-level settle: geometry fields only; HDR/DPI/bpc come later in the pipeline.
                // A display that is missing or still off has no diffs at all: not settled.
                var topologyOk = match.Displays.All(d =>
                    d.Kind is DisplayMatchKind.Match or DisplayMatchKind.MatchWithTolerance ||
                    (d.Kind is DisplayMatchKind.Mismatch && d.Diffs.All(diff => SoftFields.Contains(diff.Field))));
                if (topologyOk)
                    return true;
            }
            catch (CcdException)
            {
                // Transient while modes switch — keep polling until deadline.
            }
            await Task.Delay(PollInterval, ct).ConfigureAwait(false);
        }
        return false;
    }

    /// <summary>
    /// Waits for <paramref name="isDone"/> to become true, re-checking every
    /// <see cref="PollInterval"/> until <paramref name="budget"/> runs out.
    ///
    /// This is the difference between "sleep the worst case, then look once" and asking the
    /// hardware. A driver that flips colour depth in 60 ms used to cost a flat 600 ms because
    /// that was the pessimistic figure baked into a <c>Task.Delay</c> — the exact "sleep
    /// engineering" the research called out in the incumbents (BLUEPRINT P2/P7). The budget is
    /// unchanged, so a slow display still gets every millisecond it had before.
    /// </summary>
    /// <param name="checkFirst">
    /// True for setters that take effect synchronously (DPI scaling), so they cost nothing at
    /// all. False for the ones that drive a modeset (HDR, colour depth), where querying the
    /// instant the setter returns would only read back the old value — those wait one interval
    /// before looking, which is still far short of the settle window they used to sleep out.
    /// </param>
    internal static async Task<bool> PollUntilAsync(
        Func<bool> isDone, TimeSpan budget, CancellationToken ct, bool checkFirst = false)
    {
        var deadline = DateTimeOffset.UtcNow + budget;
        var check = checkFirst;

        while (true)
        {
            if (!check)
                await Task.Delay(PollInterval, ct).ConfigureAwait(false);
            check = false;

            try
            {
                if (isDone())
                    return true;
            }
            catch (CcdException)
            {
                // Transient while the output re-trains — keep polling until the deadline.
            }

            if (DateTimeOffset.UtcNow >= deadline)
                return false;
        }
    }

    private static async Task ApplyDpiAsync(
        ProfileDisplay wanted, DisplayState live, LUID luid,
        Action<ApplyStepKind, string> report, CancellationToken ct)
    {
        if (wanted.DpiScalePercent is not { } targetPercent || live.Dpi is not { } dpi)
            return;
        if (dpi.CurrentPercent == targetPercent)
            return;

        // Undocumented API (P4): compute relative steps against the recommended scale.
        var steps = CcdApi.DpiScaleSteps;
        var recIdx = Array.IndexOf(steps, dpi.RecommendedPercent);
        var targetIdx = Array.IndexOf(steps, targetPercent);
        if (recIdx < 0 || targetIdx < 0)
        {
            report(ApplyStepKind.ApplyDpi, $"{live.Identity.FriendlyName}: scale {targetPercent}% isn't supported, so it was skipped");
            return;
        }

        for (var attempt = 1; attempt <= SetterRetries; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            CcdApi.SetSourceDpiScale(luid, live.Address.SourceId, targetIdx - recIdx);

            var applied = await PollUntilAsync(
                () =>
                {
                    var check = CcdApi.GetSourceDpiScale(luid, live.Address.SourceId);
                    return check.Succeeded && check.Value.CurScaleRel == targetIdx - recIdx;
                },
                TimeSpan.FromMilliseconds(150 * attempt), ct, checkFirst: true).ConfigureAwait(false);

            if (applied)
            {
                report(ApplyStepKind.ApplyDpi, $"{live.Identity.FriendlyName}: scale set to {targetPercent}%");
                return;
            }
        }
        report(ApplyStepKind.ApplyDpi, $"{live.Identity.FriendlyName}: could not verify scale change to {targetPercent}%");
    }

    private static async Task ApplyHdrAsync(
        ProfileDisplay wanted, DisplayState live, LUID luid,
        Action<ApplyStepKind, string> report, CancellationToken ct)
    {
        if (wanted.HdrEnabled is not { } enable || !live.Hdr.Supported)
            return;
        if (live.Hdr.Enabled == enable)
            return;

        for (var attempt = 1; attempt <= SetterRetries; attempt++)
        {
            ct.ThrowIfCancellationRequested();

            // Dual-path HDR (P4): 24H2 SET_HDR_STATE first, legacy advanced-color otherwise.
            var err = WindowsVersion.IsWindows11_24H2OrGreater
                ? CcdApi.SetHdrState(luid, live.Address.TargetId, enable)
                : CcdApi.SetAdvancedColorState(luid, live.Address.TargetId, enable);
            if (err != 0)
                report(ApplyStepKind.ApplyHdr, $"{live.Identity.FriendlyName}: HDR setter returned {err} (attempt {attempt})");

            // Setters lie — verify by re-query (HDRTray pattern), polling rather than sleeping
            // out the full settle window every time.
            if (await PollUntilAsync(
                    () => VerifyHdr(luid, live.Address.TargetId, enable),
                    TimeSpan.FromMilliseconds(300 * attempt), ct).ConfigureAwait(false))
            {
                report(ApplyStepKind.ApplyHdr, $"{live.Identity.FriendlyName}: HDR {(enable ? "enabled" : "disabled")}");
                return;
            }
        }
        report(ApplyStepKind.ApplyHdr, $"{live.Identity.FriendlyName}: could not verify HDR change");
    }

    /// <summary>
    /// Sets the GPU output color depth via NVAPI (get-modify-set, verified by re-query).
    /// Runs after the HDR step: the driver often flips bpc on its own during an HDR toggle,
    /// and this pins it to the profile's intent (10 for HDR, 8 for SDR presets).
    /// </summary>
    /// <summary>A depth write: from what (null when it couldn't be read) to what.</summary>
    internal readonly record struct DepthChange(int? From, int To)
    {
        /// <summary>
        /// Where NVIDIA moves color management by itself, about 130 ms after the write (measured on
        /// an RTX 5070 Ti, 26H2): more bits turn it on, fewer turn it off. Null when unknown.
        /// </summary>
        public bool? DriverSetsAutoColor => From is { } from && from != To ? To > from : null;
    }

    /// <returns>The change it wrote, or null when it wrote nothing.</returns>
    private static async Task<DepthChange?> ApplyColorDepthAsync(
        ProfileDisplay wanted, DisplayState live, bool rewrite,
        Action<ApplyStepKind, string> report, CancellationToken ct)
    {
        if (wanted.ColorDepthBpc is not { } bpc)
            return null;
        if (live.GdiDeviceName is not { Length: > 0 } gdiName)
            return null;
        if (!Vantage.Interop.Nvidia.NvApi.TryGetDisplayId(gdiName, out var displayId))
            return null; // non-NVIDIA output — nothing to do on this GPU
        var from = Vantage.Interop.Nvidia.NvApi.GetOutputBpc(displayId);
        if (!rewrite && from == bpc)
            return null;
        var change = new DepthChange(from, bpc);

        for (var attempt = 1; attempt <= SetterRetries; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            if (!Vantage.Interop.Nvidia.NvApi.SetOutputBpc(displayId, bpc))
                report(ApplyStepKind.ApplyColorDepth, $"{live.Identity.FriendlyName}: color depth setter failed (attempt {attempt})");

            // bpc changes trigger a brief modeset — verify by re-query as soon as it lands.
            if (await PollUntilAsync(
                    () => Vantage.Interop.Nvidia.NvApi.GetOutputBpc(displayId) == bpc,
                    TimeSpan.FromMilliseconds(600 * attempt), ct).ConfigureAwait(false))
            {
                report(ApplyStepKind.ApplyColorDepth, $"{live.Identity.FriendlyName}: output color depth set to {bpc} bpc");
                return change;
            }
        }
        report(ApplyStepKind.ApplyColorDepth, $"{live.Identity.FriendlyName}: could not verify {bpc} bpc (display/link may not support it at this mode)");
        return change;
    }

    /// <summary>
    /// A profile's color depth goes with its HDR state, so it is only applied once that state has
    /// really been reached. On NVIDIA, raising an SDR output to 10 bpc also switches on Windows'
    /// automatic color management, which is how a failed HDR switch used to leave SDR looking gray.
    /// </summary>
    internal static bool DepthBelongsToMode(bool? wantedHdr, bool hdrSupported, bool hdrNow) =>
        wantedHdr is not { } wanted || !hdrSupported || wanted == hdrNow;

    /// <summary>
    /// Windows only uses "Automatically manage color for apps" in SDR, so only a display that ends in
    /// SDR has it set. In HDR, NVIDIA turns it on with the switch to 10 bpc anyway, and fighting that
    /// would only make every switch into HDR slower. Not after an HDR switch that failed either.
    /// </summary>
    internal static bool AutoColorBelongsToMode(bool? wantedHdr, bool hdrNow) =>
        wantedHdr != true && !hdrNow;

    /// <summary>Longest wait for the driver's own move after a depth write (about 130 ms measured).</summary>
    private static readonly TimeSpan AutoColorSettle = TimeSpan.FromMilliseconds(500);

    /// <summary>
    /// Sets Windows' "Automatically manage color for apps" (ACM) to the profile's choice; left on in
    /// SDR it can make the picture look gray. 24H2+ only. After a depth write the driver moves it by
    /// itself a moment later, so that move is watched for rather than waited out: usually it is the
    /// one wanted (10 -> 8 bpc turns it off) and nothing is written at all.
    /// </summary>
    private static async Task ApplyAutoColorManagementAsync(
        ProfileDisplay wanted, DisplayState live, LUID luid, DepthChange? depthChange,
        Action<ApplyStepKind, string> report, CancellationToken ct)
    {
        if (wanted.AutoColorManagement is not { } enable || !WindowsVersion.IsWindows11_24H2OrGreater)
            return;
        var targetId = live.Address.TargetId;

        // A late move from the driver could still undo a write, unless it has been seen to happen.
        var lateMovePossible = false;
        if (depthChange is { } change)
        {
            if (change.DriverSetsAutoColor is { } driverValue)
            {
                if (ReadAutoColorManagement(luid, targetId) != driverValue)
                    lateMovePossible = !await PollUntilAsync(() => ReadAutoColorManagement(luid, targetId) == driverValue,
                        AutoColorSettle, ct, checkFirst: true).ConfigureAwait(false);
            }
            else
            {
                await Task.Delay(AutoColorSettle, ct).ConfigureAwait(false);
            }
        }

        var state = enable ? "on" : "off";
        var wrote = false;
        for (var attempt = 1; attempt <= SetterRetries; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            if (ReadAutoColorManagement(luid, targetId) is not { } current)
                return;
            if (current != enable)
            {
                wrote = true;
                var err = CcdApi.SetWcgState(luid, targetId, enable);
                if (err != 0)
                    report(ApplyStepKind.ApplyAutoColorManagement, $"{live.Identity.FriendlyName}: color management setter returned {err} (attempt {attempt})");
                if (!await PollUntilAsync(() => ReadAutoColorManagement(luid, targetId) == enable,
                        TimeSpan.FromMilliseconds(600 * attempt), ct, checkFirst: true).ConfigureAwait(false))
                    continue;
                if (lateMovePossible)
                {
                    await Task.Delay(AutoColorSettle, ct).ConfigureAwait(false);
                    lateMovePossible = false;
                    if (ReadAutoColorManagement(luid, targetId) != enable)
                        continue;
                }
            }
            if (wrote)
                report(ApplyStepKind.ApplyAutoColorManagement, $"{live.Identity.FriendlyName}: automatic color management turned {state}");
            return;
        }
        report(ApplyStepKind.ApplyAutoColorManagement, $"{live.Identity.FriendlyName}: could not turn automatic color management {state}");
    }

    private static bool? ReadAutoColorManagement(LUID luid, uint targetId)
    {
        var info = CcdApi.GetAdvancedColorInfo2(luid, targetId);
        return info.Succeeded && info.Value.WideColorSupported ? info.Value.WideColorUserEnabled : null;
    }

    /// <summary>
    /// True for an SDR output the driver is labelling as BT.2020, which versions before 1.1.3 could
    /// leave behind after HDR. Its depth is already right, so nothing else would ever rewrite it.
    /// Wide-color SDR is left alone: there the label may be the driver's own choice.
    /// </summary>
    private static bool IsSdrLabelledBt2020(DisplayState live) =>
        !live.Hdr.Enabled
        && live.Hdr.ActiveColorMode is null or nameof(DISPLAYCONFIG_ADVANCED_COLOR_MODE.Sdr)
        && live.GdiDeviceName is { Length: > 0 } gdiName
        && Vantage.Interop.Nvidia.NvApi.TryGetDisplayId(gdiName, out var displayId)
        && Vantage.Interop.Nvidia.NvApi.IsBt2020(displayId);

    private static bool VerifyHdr(LUID luid, uint targetId, bool expected)
    {
        if (WindowsVersion.IsWindows11_24H2OrGreater)
        {
            var info2 = CcdApi.GetAdvancedColorInfo2(luid, targetId);
            if (info2.Succeeded)
                return (info2.Value.ActiveColorMode == DISPLAYCONFIG_ADVANCED_COLOR_MODE.Hdr) == expected;
        }
        var info = CcdApi.GetAdvancedColorInfo(luid, targetId);
        return info.Succeeded && info.Value.AdvancedColorEnabled == expected;
    }

    private static void ApplySdrWhiteLevel(
        ProfileDisplay wanted, DisplayState live, LUID luid, Action<ApplyStepKind, string> report)
    {
        if (wanted.SdrWhiteLevelNits is not { } nits)
            return;
        if (live.Hdr.SdrWhiteLevelNits is { } currentNits && Math.Abs(currentNits - nits) < 0.5)
            return;

        // Undocumented API — fail soft (P4).
        var err = CcdApi.SetSdrWhiteLevel(luid, live.Address.TargetId, nits);
        var check = CcdApi.GetSdrWhiteLevel(luid, live.Address.TargetId);
        if (err == 0 && check.Succeeded && Math.Abs(CcdApi.SdrWhiteLevelToNits(check.Value.SDRWhiteLevel) - nits) < 0.5)
            report(ApplyStepKind.ApplySdrWhiteLevel, $"{live.Identity.FriendlyName}: SDR white level set to {nits:0} nits");
        else
            report(ApplyStepKind.ApplySdrWhiteLevel, $"{live.Identity.FriendlyName}: SDR white level change not verified (err {err})");
    }
}
