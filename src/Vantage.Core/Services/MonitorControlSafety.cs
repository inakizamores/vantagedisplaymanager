using System.Text.Json;

namespace Vantage.Core.Services;

/// <summary>
/// Remembers monitors that took Vantage down mid-conversation, so they are left alone afterwards.
///
/// DDC/CI goes straight to the monitor's firmware, and a few monitors answer some requests by
/// hanging the call or resetting. A tray app that probes such a monitor at every start would hang
/// at every start. Before the first contact with a monitor in a session its id is written down;
/// after the reply it is cleared. If the app finds an id still written at startup, that monitor
/// was being talked to when the app died, and it is not contacted again until the user asks
/// (Settings → Retry monitor controls). Same idea as Twinkle Tray's ddc-probe.lock.
/// </summary>
public sealed class MonitorControlSafety
{
    private readonly string _path;
    private readonly object _gate = new();
    private State _state;

    private sealed class State
    {
        public List<string> Unresponsive { get; set; } = [];
        public string? Probing { get; set; }
        /// <summary>The process that was probing: the app and vantagectl can run side by side.</summary>
        public int ProbingProcess { get; set; }
    }

    public static MonitorControlSafety Default { get; } = CreateDefault();

    private static MonitorControlSafety CreateDefault()
    {
        var safety = new MonitorControlSafety(Path.Combine(VantageDataPaths.Root, "monitor-controls.json"));
        // Exiting normally mid-conversation (vantagectl finishing, the app closing during a slow
        // capabilities read) is not a crash. A real crash never gets here, so its mark stays.
        AppDomain.CurrentDomain.ProcessExit += (_, _) => safety.EndProbe();
        return safety;
    }

    public MonitorControlSafety(string path)
    {
        _path = path;
        _state = Read(path);
        if (_state.Probing is { Length: > 0 } crashed && !IsAlive(_state.ProbingProcess))
        {
            AppLog.Write(nameof(MonitorControlSafety),
                $"The app stopped while talking to monitor '{crashed}' over DDC/CI; leaving it alone from now on.");
            if (!_state.Unresponsive.Contains(crashed, StringComparer.OrdinalIgnoreCase))
                _state.Unresponsive.Add(crashed);
            _state.Probing = null;
            Write();
        }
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
            _state.Probing = key;
            _state.ProbingProcess = Environment.ProcessId;
            Write();
        }
    }

    /// <summary>Marks a first contact as finished, whatever its outcome.</summary>
    public void EndProbe()
    {
        lock (_gate)
        {
            if (_state.Probing is null)
                return;
            _state.Probing = null;
            Write();
        }
    }

    /// <summary>Forgets every monitor marked unresponsive.</summary>
    public void Reset()
    {
        lock (_gate)
        {
            _state = new State();
            Write();
        }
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
                return JsonSerializer.Deserialize<State>(File.ReadAllText(path)) ?? new State();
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
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            if (_state.Probing is null && _state.Unresponsive.Count == 0)
            {
                if (File.Exists(_path))
                    File.Delete(_path);
                return;
            }
            File.WriteAllText(_path, JsonSerializer.Serialize(_state));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Best effort: losing the sentinel is no worse than not having one.
        }
    }
}
