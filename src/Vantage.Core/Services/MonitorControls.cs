using System.Collections.Concurrent;
using System.Diagnostics;
using Vantage.Core.Models;
using Vantage.Interop.Ccd;
using Vantage.Interop.Ddc;

namespace Vantage.Core.Services;

/// <summary>Which knob a display's brightness slider turns.</summary>
public enum BrightnessKind
{
    /// <summary>No brightness control reachable.</summary>
    None,
    /// <summary>The monitor's own backlight / panel brightness, over DDC/CI (VCP 0x10).</summary>
    Monitor,
    /// <summary>Windows' SDR content brightness, while the display is in HDR (monitors mostly ignore DDC brightness there).</summary>
    SdrContent,
    /// <summary>A laptop's built-in panel, through Windows (WMI).</summary>
    Panel,
}

/// <summary>What can be controlled on one display right now.</summary>
public sealed record MonitorControlState
{
    public required string StableId { get; init; }
    public required string Name { get; init; }
    public BrightnessKind Brightness { get; init; }
    /// <summary>0–100, scaled from the monitor's own range (a Samsung G9 runs 0–50).</summary>
    public int? BrightnessPercent { get; init; }
    /// <summary>The monitor answers DDC/CI, so input switching can be tried.</summary>
    public bool CanSwitchInput { get; init; }
    /// <summary>What the monitor reports as its input (low byte). Unreliable on many models — a hint only.</summary>
    public uint? CurrentInput { get; init; }
    /// <summary>Inputs listed in the monitor's capabilities string, when it sends one and it was asked for.</summary>
    public IReadOnlyList<uint> ListedInputs { get; init; } = [];
    /// <summary>Why something isn't available, in words for the user.</summary>
    public string? Note { get; init; }
}

/// <summary>
/// The DDC/CI transport, so tests can stand in a monitor that is slow, hangs or refuses.
/// Production uses <see cref="DxvaMonitorBus"/>. Every member is called on a worker thread.
/// </summary>
internal interface IMonitorBus
{
    /// <summary>Physical monitors on the desktop, keyed by their PnP instance id (upper case).</summary>
    IReadOnlyList<(string Key, IntPtr Handle)> Enumerate();
    void Release(IntPtr handle);
    VcpValue? Get(IntPtr handle, byte code, out int error);
    bool Set(IntPtr handle, byte code, uint value, out int error);
    string? Capabilities(IntPtr handle);
}

/// <summary>DDC/CI through Windows' monitor configuration API (dxva2).</summary>
internal sealed class DxvaMonitorBus : IMonitorBus
{
    public IReadOnlyList<(string Key, IntPtr Handle)> Enumerate()
    {
        var result = new List<(string, IntPtr)>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var m in DdcApi.Enumerate())
        {
            var id = Vantage.Interop.Edid.EdidReader.DevicePathToInstanceId(m.MonitorDevicePath)?.ToUpperInvariant();
            if (id is not null && seen.Add(id))
                result.Add((id, m.Handle));
            else
                DdcApi.Release(m);
        }
        return result;
    }

    public void Release(IntPtr handle) => Vantage.Interop.Ddc.DdcApi.Release(new PhysicalMonitor(handle, "", "", ""));
    public VcpValue? Get(IntPtr handle, byte code, out int error) => DdcApi.Get(handle, code, out error);
    public bool Set(IntPtr handle, byte code, uint value, out int error) => DdcApi.Set(handle, code, value, out error);
    public string? Capabilities(IntPtr handle) => DdcApi.Capabilities(handle);
}

/// <summary>
/// Brightness and input switching for the displays on the desktop: DDC/CI for external monitors,
/// Windows' SDR content brightness for displays in HDR, and WMI for a laptop's own panel.
///
/// Every DDC call is a 40–60 ms conversation with the monitor's firmware (capabilities can take
/// seconds), so all of them run one at a time on one background thread, never on the caller's.
/// A call that hasn't returned within its time limit (counted from when it starts, not from when
/// it was queued) is abandoned: that monitor is left alone for the rest of the session, a fresh
/// thread takes over, and the jobs queued behind the stuck one move to it — so one misbehaving
/// monitor can't stall the others or the app. Slider writes are coalesced — only the newest value
/// is sent, at most one every <see cref="WriteSpacing"/> per monitor — and a monitor that was
/// being talked to when the app died is remembered by <see cref="MonitorControlSafety"/> and not
/// contacted again.
/// </summary>
public sealed class MonitorControls
{
    // Computed, not stored: a stored static would still be zero while Shared, above it in
    // initialization order, is being constructed.
    /// <summary>Time limit for one ordinary DDC conversation (a read or a write, ~50 ms normally).</summary>
    public static TimeSpan CallTimeout => TimeSpan.FromSeconds(4);

    /// <summary>Time limit when the capabilities string is asked for too (seconds on some monitors).</summary>
    public static TimeSpan CapabilitiesTimeout => TimeSpan.FromSeconds(12);

    /// <summary>Minimum gap between two writes to one monitor; DDC/CI firmware chokes on a flood.</summary>
    public static TimeSpan WriteSpacing => TimeSpan.FromMilliseconds(100);

    private static readonly Lazy<MonitorControls> SharedInstance = new(() => new MonitorControls(MonitorControlSafety.Default));

    /// <summary>The one instance the app and CLI use, created on first use.</summary>
    public static MonitorControls Shared => SharedInstance.Value;

    /// <summary>SDR content brightness range Windows offers in HDR (its own slider runs the same).</summary>
    public const double SdrMinNits = 80, SdrMaxNits = 480;

    private readonly MonitorControlSafety _safety;
    private readonly IMonitorBus _bus;
    private readonly TimeSpan _callTimeout;
    private readonly TimeSpan _capabilitiesTimeout;
    private readonly object _workerGate = new();
    private BlockingCollection<Action> _queue = null!;

    // Handles belong to the worker thread that enumerated them: a thread abandoned on a timeout
    // may still wake up and touch its own, never the replacement's.
    [ThreadStatic] private static Dictionary<string, IntPtr>? _handles;
    [ThreadStatic] private static IMonitorBus? _handlesBus;

    private readonly ConcurrentDictionary<string, uint> _maxima = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, Stopwatch> _lastWrite = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, bool> _contacted = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, IReadOnlyList<uint>> _listedInputs = new(StringComparer.OrdinalIgnoreCase);

    private readonly ConcurrentDictionary<string, bool> _deadThisSession = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _pendingGate = new();
    private readonly Dictionary<string, (DisplayState Display, int Percent)> _pending = new(StringComparer.OrdinalIgnoreCase);

    public MonitorControls(MonitorControlSafety safety) : this(safety, new DxvaMonitorBus(), CallTimeout, CapabilitiesTimeout)
    {
    }

    internal MonitorControls(MonitorControlSafety safety, IMonitorBus bus, TimeSpan callTimeout, TimeSpan capabilitiesTimeout)
    {
        if (callTimeout <= TimeSpan.Zero || capabilitiesTimeout <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(callTimeout), "DDC/CI time limits must be positive.");
        _safety = safety;
        _bus = bus;
        _callTimeout = callTimeout;
        _capabilitiesTimeout = capabilitiesTimeout;
        StartWorker();
    }

    /// <summary>Raised (on the worker thread) once a coalesced brightness write has been sent: stable id, percent.</summary>
    public event Action<string, int>? BrightnessApplied;

    /// <summary>Drops cached monitor handles. Call after the display topology changes.</summary>
    public void Invalidate() => Post(ReleaseHandles);

    /// <summary>Forgets monitors marked unresponsive (this session and remembered ones) and starts over.</summary>
    public void Retry()
    {
        _safety.Reset();
        _deadThisSession.Clear();
        _contacted.Clear();
        _listedInputs.Clear();
        lock (_pendingGate)
            _pending.Clear();
        Invalidate();
    }

    private bool Avoided(string key) => _safety.IsUnresponsive(key) || _deadThisSession.ContainsKey(key);

    // ---- Reading -------------------------------------------------------------------------

    /// <summary>
    /// The controls each active display offers. With <paramref name="askForInputs"/> the monitors
    /// are also asked for their capabilities string (can take seconds; cached per session).
    /// </summary>
    public async Task<IReadOnlyList<MonitorControlState>> ReadAsync(SystemSnapshot snapshot, bool askForInputs = false)
    {
        var results = new List<MonitorControlState>();
        foreach (var d in snapshot.Displays)
        {
            if (d.AudioOnly && AudioOnlyDisplays.KeepConnected)
                continue;
            results.Add(await ReadOneAsync(d, askForInputs).ConfigureAwait(false));
        }
        return results;
    }

    public async Task<MonitorControlState> ReadOneAsync(DisplayState d, bool askForInputs = false)
    {
        var name = d.Identity.FriendlyName ?? d.Identity.StableId;
        var key = Key(d);
        var basic = new MonitorControlState { StableId = d.Identity.StableId, Name = name };

        if (IsPanel(d))
        {
            var pct = await TryRun(() => PanelBrightness.Get(d.Identity.DeviceInstanceId), key, _callTimeout).ConfigureAwait(false);
            return basic with
            {
                Brightness = pct is null ? BrightnessKind.None : BrightnessKind.Panel,
                BrightnessPercent = pct,
                Note = pct is null ? "Windows doesn't offer brightness control for this built-in display" : null,
            };
        }

        // In HDR the slider is Windows' SDR content brightness: instant, and what Windows' own
        // slider moves. DDC is still used for inputs.
        var hdr = IsHdr(d);

        if (Avoided(key))
        {
            return hdr
                ? basic with { Brightness = BrightnessKind.SdrContent, BrightnessPercent = NitsToPercent(d.Hdr.SdrWhiteLevelNits!.Value) }
                : basic with { Note = "Stopped answering DDC/CI earlier. Settings → Brightness sliders → Retry asks it again" };
        }

        var wantCaps = askForInputs && !_listedInputs.ContainsKey(key);
        var reading = await TryRun(() =>
        {
            if (Handle(key) is not { } handle)
                return ((VcpValue? Brightness, VcpValue? Input, IReadOnlyList<uint> Inputs)?)null;

            var brightness = _bus.Get(handle, DdcApi.VcpBrightness, out _);
            if (brightness is null)
            {
                // Perhaps a handle from before the arrangement changed: enumerate once more.
                ReleaseHandles();
                if (Handle(key) is not { } fresh)
                    return null;
                handle = fresh;
                brightness = _bus.Get(handle, DdcApi.VcpBrightness, out _);
            }
            if (brightness is { Maximum: > 0 } b)
                _maxima[key] = b.Maximum;
            VcpValue? input = brightness is null ? null : _bus.Get(handle, DdcApi.VcpInputSource, out _);

            if (wantCaps && brightness is not null)
            {
                var caps = VcpCapabilities.Parse(_bus.Capabilities(handle));
                _listedInputs[key] = caps is not null && caps.TryGetValue(DdcApi.VcpInputSource, out var values)
                    ? values.Select(v => v & 0xFF).Distinct().ToList()
                    : [];
            }
            return (brightness, input, _listedInputs.TryGetValue(key, out var listed) ? listed : []);
        }, key, wantCaps ? _capabilitiesTimeout : _callTimeout).ConfigureAwait(false);

        var state = basic with
        {
            CanSwitchInput = reading is { Brightness: not null },
            CurrentInput = reading?.Input is { } i ? i.Current & 0xFF : null,
            ListedInputs = reading?.Inputs ?? [],
        };

        if (hdr)
            return state with { Brightness = BrightnessKind.SdrContent, BrightnessPercent = NitsToPercent(d.Hdr.SdrWhiteLevelNits!.Value) };
        if (reading?.Brightness is { Maximum: > 0 } v)
            return state with { Brightness = BrightnessKind.Monitor, BrightnessPercent = (int)Math.Round(Math.Min(v.Current, v.Maximum) * 100.0 / v.Maximum) };

        return state with
        {
            Note = reading is null
                ? "Couldn't reach this monitor over DDC/CI"
                : "This monitor doesn't answer DDC/CI. It may need DDC/CI switched on in its own menu, or a cable, dock or adapter may be blocking it",
        };
    }

    // ---- Brightness ----------------------------------------------------------------------

    /// <summary>
    /// Sets brightness without waiting — for sliders. Values arriving faster than the monitor
    /// can take them are coalesced: only the newest is sent.
    /// </summary>
    public void SetBrightness(DisplayState display, int percent)
    {
        percent = Math.Clamp(percent, 0, 100);
        var key = Key(display);
        lock (_pendingGate)
        {
            var inFlight = _pending.ContainsKey(key);
            _pending[key] = (display, percent);
            if (inFlight)
                return;
        }
        _ = DrainBrightnessAsync(key);
    }

    /// <summary>Sends the newest pending value for a monitor, then again while newer ones arrived meanwhile.</summary>
    private async Task DrainBrightnessAsync(string key)
    {
        while (true)
        {
            (DisplayState Display, int Percent) job;
            lock (_pendingGate)
            {
                if (!_pending.TryGetValue(key, out job))
                    return;
            }

            var sent = await TryRun(() =>
            {
                if (IsHdr(job.Display))
                    return SetSdrContent(job.Display, job.Percent);
                if (IsPanel(job.Display))
                    return PanelBrightness.Set(job.Display.Identity.DeviceInstanceId, job.Percent);
                return !Avoided(key) && WriteBrightness(key, job.Percent, verify: false);
            }, key, _callTimeout).ConfigureAwait(false);

            bool newer;
            lock (_pendingGate)
            {
                // Go again only for a newer value; a timed-out monitor is dropped.
                newer = _pending.TryGetValue(key, out var now) && now.Percent != job.Percent && !Avoided(key);
                if (!newer)
                    _pending.Remove(key);
            }
            if (!newer)
            {
                // Raised outside the lock: a handler may call back into SetBrightness.
                if (sent)
                    BrightnessApplied?.Invoke(job.Display.Identity.StableId, job.Percent);
                return;
            }
        }
    }

    /// <summary>
    /// Sets brightness and waits until it is confirmed. False when it couldn't be set or verified.
    /// <paramref name="monitorOnly"/> always means the monitor's own brightness, even in HDR —
    /// what a profile's monitor setting asks for (its SDR content level is a setting of its own).
    /// </summary>
    public async Task<bool> SetBrightnessAsync(DisplayState display, int percent, bool monitorOnly = false)
    {
        percent = Math.Clamp(percent, 0, 100);
        var key = Key(display);
        if (!monitorOnly && IsHdr(display))
            return await TryRun(() => SetSdrContent(display, percent), key, _callTimeout).ConfigureAwait(false);
        if (IsPanel(display))
            return await TryRun(() => PanelBrightness.Set(display.Identity.DeviceInstanceId, percent), key, _callTimeout).ConfigureAwait(false);
        if (Avoided(key))
            return false;

        return await TryRun(() => WriteBrightness(key, percent, verify: true), key, _callTimeout).ConfigureAwait(false);
    }

    /// <summary>Worker thread only.</summary>
    private bool WriteBrightness(string key, int percent, bool verify)
    {
        if (Handle(key) is not { } handle)
            return false;

        if (!_maxima.TryGetValue(key, out var max))
        {
            var read = _bus.Get(handle, DdcApi.VcpBrightness, out _);
            if (read is not { Maximum: > 0 } r)
                return false;
            max = _maxima[key] = r.Maximum;
        }

        Space(key);
        var raw = (uint)Math.Round(percent * max / 100.0);
        if (!_bus.Set(handle, DdcApi.VcpBrightness, raw, out var err))
        {
            // A stale handle (the monitor was re-plugged): enumerate once more and retry.
            ReleaseHandles();
            if (Handle(key) is not { } fresh || !_bus.Set(fresh, DdcApi.VcpBrightness, raw, out err))
            {
                AppLog.Write(nameof(MonitorControls), $"{key}: brightness write failed (0x{err:X8})");
                return false;
            }
            handle = fresh;
        }
        _lastWrite[key] = Stopwatch.StartNew();

        if (!verify)
            return true;
        // Setters lie (P2): read it back.
        var check = _bus.Get(handle, DdcApi.VcpBrightness, out _);
        return check is { } c && c.Current == raw;
    }

    private static bool IsHdr(DisplayState d) => d.Hdr.Enabled && d.Hdr.SdrWhiteLevelNits is not null;

    private static bool SetSdrContent(DisplayState display, int percent)
    {
        var nits = PercentToNits(percent);
        var luid = new LUID { LowPart = (uint)(display.Address.AdapterLuid & 0xFFFFFFFF), HighPart = (int)(display.Address.AdapterLuid >> 32) };
        var err = CcdApi.SetSdrWhiteLevel(luid, display.Address.TargetId, nits);
        var check = CcdApi.GetSdrWhiteLevel(luid, display.Address.TargetId);
        return err == 0 && check.Succeeded && Math.Abs(CcdApi.SdrWhiteLevelToNits(check.Value.SDRWhiteLevel) - nits) < 0.5;
    }

    /// <summary>Slider percent → SDR content nits, on the 4-nit steps Windows' own slider uses.</summary>
    public static double PercentToNits(int percent) =>
        SdrMinNits + Math.Round(Math.Clamp(percent, 0, 100) * (SdrMaxNits - SdrMinNits) / 100.0 / 4.0) * 4.0;

    public static int NitsToPercent(double nits) =>
        (int)Math.Round(Math.Clamp((nits - SdrMinNits) / (SdrMaxNits - SdrMinNits), 0, 1) * 100);

    // ---- Input ---------------------------------------------------------------------------

    /// <summary>
    /// Switches the monitor's input (VCP 0x60). Once it shows another source, many monitors stop
    /// answering this PC, so the switch is not read back — an acknowledged write is the best
    /// evidence there is. Returns null on success, else what went wrong.
    /// </summary>
    public async Task<string?> SetInputAsync(DisplayState display, uint value)
    {
        var key = Key(display);
        if (Avoided(key))
            return "it stopped answering DDC/CI earlier";
        if (IsPanel(display))
            return "a built-in display has no inputs to switch";

        var result = await TryRun(() =>
        {
            if (Handle(key) is not { } handle)
                return "it isn't reachable over DDC/CI";
            Space(key);
            if (!_bus.Set(handle, DdcApi.VcpInputSource, value & 0xFF, out var err))
            {
                // A stale handle (the arrangement just changed): enumerate once more and retry.
                ReleaseHandles();
                if (Handle(key) is not { } fresh || !_bus.Set(fresh, DdcApi.VcpInputSource, value & 0xFF, out err))
                    return $"the monitor refused it (0x{err:X8})";
            }
            _lastWrite[key] = Stopwatch.StartNew();
            return ""; // success; null is reserved for "no answer in time"
        }, key, _callTimeout).ConfigureAwait(false);

        return result switch
        {
            null => "it didn't answer in time",
            "" => null,
            var problem => problem,
        };
    }

    // ---- Plumbing ------------------------------------------------------------------------

    private static string Key(DisplayState d) => d.Identity.DeviceInstanceId.ToUpperInvariant();

    private static bool IsPanel(DisplayState d) =>
        d.OutputTechnology is "Internal" or "DisplayPortEmbedded" or "Lvds" or "UdiEmbedded";

    /// <summary>Worker thread only: the physical monitor handle for a display, enumerating when needed.</summary>
    private IntPtr? Handle(string key)
    {
        if (_handles is null || !ReferenceEquals(_handlesBus, _bus) || !_handles.ContainsKey(key))
        {
            ReleaseHandles();
            _handles = new Dictionary<string, IntPtr>(StringComparer.OrdinalIgnoreCase);
            _handlesBus = _bus;
            foreach (var (k, h) in _bus.Enumerate())
            {
                if (!_handles.TryAdd(k, h))
                    _bus.Release(h);
            }
        }
        return _handles.TryGetValue(key, out var handle) ? handle : null;
    }

    private void ReleaseHandles()
    {
        if (_handles is null)
            return;
        if (ReferenceEquals(_handlesBus, _bus))
        {
            foreach (var h in _handles.Values)
                _bus.Release(h);
        }
        _handles = null;
        _handlesBus = null;
    }

    /// <summary>Worker thread only: keeps writes to one monitor at least <see cref="WriteSpacing"/> apart.</summary>
    private void Space(string key)
    {
        // Pacing the I²C bus, not orchestrating a display change: there is no state to poll
        // for here, only a monitor that needs a breath between commands.
        if (_lastWrite.TryGetValue(key, out var since) && since.Elapsed < WriteSpacing)
            Thread.Sleep(WriteSpacing - since.Elapsed);
    }

    private BlockingCollection<Action> StartWorker()
    {
        var queue = new BlockingCollection<Action>();
        var thread = new Thread(() =>
        {
            foreach (var job in queue.GetConsumingEnumerable())
            {
                try
                {
                    job();
                }
                catch (Exception ex)
                {
                    AppLog.Error(nameof(MonitorControls), ex, "DDC job failed");
                }
            }
        })
        {
            IsBackground = true,
            Name = "Vantage DDC/CI",
        };
        lock (_workerGate)
            _queue = queue;
        thread.Start();
        return queue;
    }

    private void Post(Action job)
    {
        for (var attempt = 0; attempt < 3; attempt++)
        {
            BlockingCollection<Action> queue;
            lock (_workerGate)
                queue = _queue;
            try
            {
                queue.Add(job);
                return;
            }
            catch (InvalidOperationException)
            {
                // Swapped out by a timeout between reading and adding: try the new one.
            }
        }
    }

    /// <summary>
    /// Runs <paramref name="work"/> on the worker and waits for it up to <paramref name="limit"/>,
    /// counted from when it starts. Default (null / false) when it timed out or threw. On a
    /// timeout the monitor is left alone for the session, the stuck thread is replaced and the jobs
    /// queued behind it move to the new one.
    /// </summary>
    private async Task<T?> TryRun<T>(Func<T> work, string key, TimeSpan limit)
    {
        var started = new TaskCompletionSource<BlockingCollection<Action>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var done = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        BlockingCollection<Action>? runningOn = null;
        var abandoned = 0;

        Post(() =>
        {
            // The caller gave up waiting for its turn: running now would, say, switch an input
            // minutes after anyone asked for it.
            if (Volatile.Read(ref abandoned) == 1)
                return;
            lock (_workerGate)
                runningOn = _queue;
            started.TrySetResult(runningOn);
            // Written down before the first conversation with a monitor and cleared after it:
            // if the app dies in between, that monitor is skipped from then on.
            var firstContact = _contacted.TryAdd(key, true);
            if (firstContact)
                _safety.BeginProbe(key);
            T result;
            try
            {
                result = work();
            }
            catch (Exception ex)
            {
                if (firstContact)
                    _safety.EndProbe(key);
                done.TrySetException(ex);
                return;
            }
            // Cleared before the caller hears back, so nothing it does next sees a stale mark.
            if (firstContact)
                _safety.EndProbe(key);
            done.TrySetResult(result);
        });

        try
        {
            // Waiting in line has no limit of its own: whatever is ahead is watched by its caller.
            var queue = await started.Task.WaitAsync(TimeSpan.FromMinutes(2)).ConfigureAwait(false);
            try
            {
                return await done.Task.WaitAsync(limit).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                AppLog.Write(nameof(MonitorControls), $"Monitor '{key}' didn't answer DDC/CI within {limit.TotalSeconds:0} s; leaving it alone this session.");
                _deadThisSession[key] = true;
                lock (_workerGate)
                {
                    if (ReferenceEquals(_queue, queue))
                    {
                        queue.CompleteAdding();
                        // The stuck thread keeps its handles; the new one enumerates its own.
                        var fresh = StartWorker();
                        while (queue.TryTake(out var waiting))
                            fresh.Add(waiting);
                    }
                }
                return default;
            }
        }
        catch (TimeoutException)
        {
            Interlocked.Exchange(ref abandoned, 1);
            return default;
        }
        catch (Exception ex)
        {
            AppLog.Error(nameof(MonitorControls), ex, $"DDC call for '{key}' failed");
            return default;
        }
    }
}
