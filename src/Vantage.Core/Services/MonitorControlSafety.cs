using System.Text.Json;

namespace Vantage.Core.Services;

/// <summary>
/// Remembers monitors that took Vantage down mid-conversation, so they are left alone afterwards.
///
/// DDC/CI goes straight to the monitor's firmware, and a few monitors answer some requests by
/// hanging the call or resetting. A tray app that probes such a monitor at every start would hang
/// at every start. Before the first contact with a monitor in a session its id is written down;
/// after the reply it is cleared. If the app finds an id still written by a process that is no
/// longer running, that monitor was being talked to when the process died, and it is not
/// contacted again until the user asks (Settings → Brightness sliders → Retry). Same idea as Twinkle
/// Tray's ddc-probe.lock, with one mark per monitor and process so the app and vantagectl can
/// run side by side.
/// </summary>
public sealed class MonitorControlSafety
{
    private readonly string _path;
    private readonly object _gate = new();
    private State _state;

    private sealed class Probe
    {
        public string Key { get; set; } = "";
        public int Process { get; set; }
    }

    private sealed class State
    {
        public List<string> Unresponsive { get; set; } = [];
        public List<Probe> Probing { get; set; } = [];
    }

    public static MonitorControlSafety Default { get; } = CreateDefault();

    private static MonitorControlSafety CreateDefault()
    {
        var safety = new MonitorControlSafety(Path.Combine(VantageDataPaths.Root, "monitor-controls.json"));
        // Exiting normally mid-conversation (vantagectl finishing, the app closing during a slow
        // capabilities read) is not a crash. A real crash never gets here, so its marks stay.
        AppDomain.CurrentDomain.ProcessExit += (_, _) => safety.EndAllProbes();
        return safety;
    }

    public MonitorControlSafety(string path)
    {
        _path = path;
        _state = Read(path);
        var crashed = _state.Probing.Where(p => !IsAlive(p.Process)).ToList();
        if (crashed.Count == 0)
            return;
        foreach (var probe in crashed)
        {
            AppLog.Write(nameof(MonitorControlSafety),
                $"Vantage stopped while talking to monitor '{probe.Key}' over DDC/CI; leaving it alone from now on.");
            if (!_state.Unresponsive.Contains(probe.Key, StringComparer.OrdinalIgnoreCase))
                _state.Unresponsive.Add(probe.Key);
            _state.Probing.Remove(probe);
        }
        Write();
    }

    public bool IsUnresponsive(string key)
    {
        lock (_gate)
            return _state.Unresponsive.Contains(key, StringComparer.OrdinalIgnoreCase);
    }

    public IReadOnlyList<string> Unresponsive
    {
        get
        {
            lock (_gate)
                return _state.Unresponsive.ToList();
        }
    }

    /// <summary>Marks the start of a first contact with <paramref name="key"/>.</summary>
    public void BeginProbe(string key)
    {
        lock (_gate)
        {
            Reload();
            _state.Probing.Add(new Probe { Key = key, Process = Environment.ProcessId });
            Write();
        }
    }

    /// <summary>Marks a first contact as finished, whatever its outcome.</summary>
    public void EndProbe(string key)
    {
        lock (_gate)
        {
            Reload();
            var mine = _state.Probing.FirstOrDefault(p => p.Process == Environment.ProcessId &&
                                                          string.Equals(p.Key, key, StringComparison.OrdinalIgnoreCase));
            if (mine is null)
                return;
            _state.Probing.Remove(mine);
            Write();
        }
    }

    /// <summary>Clears every mark this process left, on a normal exit.</summary>
    public void EndAllProbes()
    {
        lock (_gate)
        {
            Reload();
            if (_state.Probing.RemoveAll(p => p.Process == Environment.ProcessId) > 0)
                Write();
        }
    }

    /// <summary>Forgets every monitor marked unresponsive.</summary>
    public void Reset()
    {
        lock (_gate)
        {
            Reload();
            _state.Unresponsive.Clear();
            Write();
        }
    }

    /// <summary>Picks up what another process (the app, vantagectl) wrote meanwhile.</summary>
    private void Reload()
    {
        var onDisk = Read(_path);
        foreach (var key in _state.Unresponsive)
            if (!onDisk.Unresponsive.Contains(key, StringComparer.OrdinalIgnoreCase))
                onDisk.Unresponsive.Add(key);
        // Our own marks are authoritative; others' come from the file.
        onDisk.Probing.RemoveAll(p => p.Process == Environment.ProcessId);
        onDisk.Probing.AddRange(_state.Probing.Where(p => p.Process == Environment.ProcessId));
        _state = onDisk;
    }

    private static bool IsAlive(int processId)
    {
        if (processId <= 0 || processId == Environment.ProcessId)
            return false;
        try
        {
            using var p = System.Diagnostics.Process.GetProcessById(processId);
            return !p.HasExited;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return false;
        }
    }

    private static State Read(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                var state = JsonSerializer.Deserialize<State>(File.ReadAllText(path)) ?? new State();
                state.Unresponsive ??= [];
                state.Probing ??= [];
                return state;
            }
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            // A damaged file only means we start without history.
        }
        return new State();
    }

    private void Write()
    {
        try
        {
            if (_state.Probing.Count == 0 && _state.Unresponsive.Count == 0)
            {
                if (File.Exists(_path))
                    File.Delete(_path);
                return;
            }
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            File.WriteAllText(_path, JsonSerializer.Serialize(_state));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Best effort: losing the marker is no worse than not having one.
        }
    }
}
