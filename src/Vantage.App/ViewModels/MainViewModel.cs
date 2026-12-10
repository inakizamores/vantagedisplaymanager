using System.Collections.ObjectModel;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Vantage.App.Services;
using Vantage.Core.Models;
using Vantage.Core.Services;

namespace Vantage.App.ViewModels;

public partial class DisplayItemViewModel : ObservableObject
{
    private readonly MainViewModel _owner;
    private bool _suppressHdrToggle;

    public DisplayItemViewModel(MainViewModel owner, DisplayState state, string? qualifier = null)
    {
        _owner = owner;
        Update(state, qualifier);
    }

    public string StableId { get; private set; } = "";

    /// <summary>The display as last captured — what brightness changes are sent to.</summary>
    internal DisplayState State { get; private set; } = null!;

    private bool _suppressBrightness;
    private DateTime _lastBrightnessTouch = DateTime.MinValue;

    /// <summary>A brightness slider is shown (DDC/CI, SDR content level in HDR, or a laptop panel).</summary>
    [ObservableProperty] private bool _brightnessAvailable;
    [ObservableProperty] private int _brightness;
    [ObservableProperty] private string _brightnessTooltip = "";

    /// <summary>In HDR the slider moves Windows' SDR content brightness, not the monitor's own.</summary>
    [ObservableProperty] private bool _isSdrContentBrightness;

    [ObservableProperty] private string _name = "";
    [ObservableProperty] private string _modeText = "";
    [ObservableProperty] private string _detailText = "";
    [ObservableProperty] private string _badgeText = "";
    [ObservableProperty] private bool _isPrimary;
    [ObservableProperty] private bool _hdrSupported;
    [ObservableProperty] private bool _hdrOn;
    [ObservableProperty] private Wpf.Ui.Controls.SymbolRegular _iconSymbol = Wpf.Ui.Controls.SymbolRegular.Desktop24;
    [ObservableProperty] private bool _isAudioOnly;

    public void Update(DisplayState d) => Update(d, null);

    /// <param name="qualifier">
    /// Appended to the name when another connected display shares this one's model name —
    /// three identical panels would otherwise be three identical rows.
    /// </param>
    public void Update(DisplayState d, string? qualifier)
    {
        StableId = d.Identity.StableId;
        State = d;
        Name = (d.Identity.FriendlyName ?? d.Identity.StableId) + (qualifier is null ? "" : $" ({qualifier})");
        IsPrimary = d.IsPrimary;
        BadgeText = d.IsPrimary ? "Primary" : "";
        ModeText = $"{d.Width} × {d.Height} · {d.RefreshHz:0.###} Hz";
        var scale = d.Dpi is { } dpi ? $" · {dpi.CurrentPercent}% scale" : "";
        var hdrText = d.Hdr.Supported
            ? d.Hdr.Enabled ? " · HDR on" : " · HDR off"
            : "";
        var bpcText = d.OutputBpc is { } bpc ? $" · {bpc} bpc" : "";
        DetailText = $"{Prettify(d.OutputTechnology)}{scale}{hdrText}{bpcText}";
        IconSymbol = d.OutputTechnology.Contains("Internal")
            ? Wpf.Ui.Controls.SymbolRegular.Laptop24
            : Wpf.Ui.Controls.SymbolRegular.Desktop24;
        HdrSupported = d.Hdr.Supported;

        // An AV receiver kept on for its HDMI audio: say so, rather than list it as a monitor.
        IsAudioOnly = d.AudioOnly && AudioOnlyDisplays.KeepConnected;
        if (IsAudioOnly)
        {
            BadgeText = "Audio only";
            IconSymbol = Wpf.Ui.Controls.SymbolRegular.Speaker224;
            ModeText = "Kept on for HDMI audio · not part of any profile";
            DetailText = $"{d.Width} × {d.Height} · {d.RefreshHz:0.###} Hz · {Prettify(d.OutputTechnology)} · parked at the desktop's corner";
            HdrSupported = false;
        }

        _suppressHdrToggle = true;
        HdrOn = d.Hdr.Enabled;
        _suppressHdrToggle = false;
    }

    partial void OnBrightnessChanged(int value)
    {
        if (_suppressBrightness || !BrightnessAvailable)
            return;
        _lastBrightnessTouch = DateTime.UtcNow;
        MonitorControls.Shared.SetBrightness(State, value);
    }

    /// <summary>Shows what <see cref="MonitorControls"/> read, unless the user is mid-drag.</summary>
    internal void ApplyControls(MonitorControlState controls)
    {
        BrightnessAvailable = !IsAudioOnly && controls.Brightness != BrightnessKind.None;
        IsSdrContentBrightness = controls.Brightness == BrightnessKind.SdrContent;
        BrightnessTooltip = controls.Brightness switch
        {
            BrightnessKind.Monitor => "The monitor's own brightness, over DDC/CI",
            BrightnessKind.SdrContent => "SDR content brightness. This screen is in HDR, so the slider sets how bright the desktop and SDR apps look next to HDR content. The monitor's own brightness isn't changed",
            BrightnessKind.Panel => "Built-in display brightness",
            _ => controls.Note ?? "",
        };
        if (controls.BrightnessPercent is { } pct && DateTime.UtcNow - _lastBrightnessTouch > TimeSpan.FromSeconds(3))
        {
            _suppressBrightness = true;
            Brightness = pct;
            _suppressBrightness = false;
        }
    }

    partial void OnHdrOnChanged(bool value)
    {
        if (_suppressHdrToggle)
            return;
        _ = _owner.ToggleHdrAsync(this, value);
    }

    internal void SetHdrSilently(bool value)
    {
        _suppressHdrToggle = true;
        HdrOn = value;
        _suppressHdrToggle = false;
    }

    internal static string Prettify(string outputTechnology) => outputTechnology switch
    {
        "DisplayPortExternal" or "DisplayPortEmbedded" or "DisplayPortUsbTunnel" => "DisplayPort",
        "Hdmi" => "HDMI",
        "Dvi" => "DVI/HDMI",
        "Internal" or "Lvds" => "Built-in display",
        "IndirectVirtual" => "Virtual display",
        "Miracast" => "Wireless",
        var other => other,
    };
}

public partial class ProfileItemViewModel(VantageProfile profile) : ObservableObject
{
    public VantageProfile Profile { get; private set; } = profile;
    public Guid Id => Profile.Id;

    [ObservableProperty] private string _name = profile.Name;
    [ObservableProperty] private string _statusText = "";
    [ObservableProperty] private bool _isActive;
    [ObservableProperty] private bool _isPossible = true;
    [ObservableProperty] private string _summaryText = "";
    [ObservableProperty] private System.Windows.Media.ImageSource? _layoutImage;
    [ObservableProperty] private string _hotkeyText = "";
    [ObservableProperty] private string _shortcutText = "";
    [ObservableProperty] private string _shortcutTooltip = "";
    /// <summary>"Switches on LG TV" when applying would switch on a connected screen that is off; empty otherwise.</summary>
    [ObservableProperty] private string _switchesOnText = "";
    /// <summary>Explains why the profile can't be applied, or what applying it will switch on.</summary>
    [ObservableProperty] private string _availabilityTooltip = "";
    /// <summary>Short label for the profile's monitor settings ("HDMI 1 · 40%"); empty when it has none.</summary>
    [ObservableProperty] private string _monitorSettingsText = "";

    public void Update(VantageProfile profile, ProfileMatchResult match)
    {
        Profile = profile;
        Name = profile.Name;
        IsActive = match.IsActive;
        IsPossible = match.IsPossible;

        var off = match.SwitchedOff.Select(DisplayName).Distinct().ToList();
        var missing = match.Missing.Select(DisplayName).Distinct().ToList();
        var actions = profile.MonitorActions?.Where(a => !a.IsEmpty).ToList() ?? [];
        MonitorSettingsText = actions.Count switch
        {
            0 => "",
            1 => string.Join(" · ", new[]
            {
                actions[0].InputSource is { } input ? VcpCapabilities.InputName(input) : null,
                actions[0].BrightnessPercent is { } pct ? $"{pct}%" : null,
            }.Where(x => x is not null)),
            var n => $"{n} monitors",
        };

        SwitchesOnText = match.IsPossible && off.Count > 0
            ? off.Count == 1 ? $"Switches on {off[0]}" : $"Switches on {off.Count} screens"
            : "";
        StatusText = match.IsActive ? "Active"
            : !match.IsPossible ? (missing.Count == 1 ? $"{missing[0]} not connected" : "Displays not connected")
            : "";
        AvailabilityTooltip = !match.IsPossible
            ? $"Not connected: {string.Join(", ", missing)}. Windows can't see a monitor that is unplugged, off at its power " +
              "button or showing another input. Turn it on or switch it to this PC and the profile becomes available."
            : off.Count > 0
                ? $"Connected but switched off: {string.Join(", ", off)}. Applying this profile switches {(off.Count == 1 ? "it" : "them")} on."
                : "";
        SummaryText = Summarize(profile);
        HotkeyText = profile.Hotkey is { Length: > 0 } h ? HotkeyService.FormatGesture(h) : "";
        LayoutImage = LayoutThumbnail.Render(ThumbnailDisplay.From(profile));

        // Shortcuts the user deleted from Explorer shouldn't keep being reported as present.
        var shortcuts = (profile.ShortcutPaths ?? []).Where(System.IO.File.Exists).ToList();
        ShortcutText = shortcuts.Count > 0 ? "Shortcut" : "";
        ShortcutTooltip = shortcuts.Count == 0
            ? "Add this preset to the Start menu as a shortcut"
            : $"Shortcut on {string.Join(" and ", shortcuts.Select(DescribeLocation).Distinct())}. Click to change or remove it";
    }

    private static string DisplayName(MonitorIdentity identity) => identity.FriendlyName ?? identity.StableId;

    internal static string Summarize(VantageProfile profile) =>
        string.Join("  ·  ", profile.Displays.Where(d => d.Enabled)
            .Select(d => $"{d.Width}×{d.Height}@{Math.Round(d.RefreshMillihertz / 1000.0)}"));

    private static string DescribeLocation(string shortcutPath) =>
        string.Equals(System.IO.Path.GetDirectoryName(shortcutPath), ShortcutService.DesktopFolder, StringComparison.OrdinalIgnoreCase)
            ? "your desktop"
            : "the Start menu";
}

/// <summary>One archived profile, as a row inside its folder's card.</summary>
public sealed class ArchivedProfileViewModel(ArchivedProfile archived)
{
    public ArchivedProfile Archived { get; } = archived;
    public string Name => Archived.Profile.Name;
    public string SummaryText { get; } = ProfileItemViewModel.Summarize(archived.Profile);
    public System.Windows.Media.ImageSource LayoutImage { get; } =
        LayoutThumbnail.Render(ThumbnailDisplay.From(archived.Profile));
}

/// <summary>One archive folder, as an expandable card.</summary>
public partial class ArchiveFolderViewModel(ArchiveFolder folder) : ObservableObject
{
    public ArchiveFolder Folder { get; } = folder;
    public string Name => Folder.Name;
    public string SummaryText { get; } =
        $"{(folder.Profiles.Count == 1 ? "1 profile" : $"{folder.Profiles.Count} profiles")} · archived {folder.Profiles.Max(p => p.ArchivedAt):d}";
    public List<ArchivedProfileViewModel> Profiles { get; } =
        folder.Profiles.Select(p => new ArchivedProfileViewModel(p)).ToList();

    [ObservableProperty] private bool _isExpanded;
}

public partial class MainViewModel : ObservableObject
{
    private readonly DisplayService _displayService;
    private readonly ProfileStore _store;
    private readonly ProfileArchive _archive;
    private readonly ApplyEngine _engine;
    private readonly Dispatcher _dispatcher = Dispatcher.CurrentDispatcher;
    private bool _suppressSettingSideEffects;

    public MainViewModel(DisplayService displayService, ProfileStore store, ApplyEngine engine)
    {
        _displayService = displayService;
        _store = store;
        _archive = new ProfileArchive(store);
        _engine = engine;

        // A copy that can't self-update should say so up front, not after a dead button press.
        if (!_updates.CanUpdate)
            UpdateStatus = "This copy wasn't installed with the installer, so get new versions from the releases page. Your profiles and settings carry over";

        _settings = AppSettings.Load();
        _suppressSettingSideEffects = true;
        StartWithWindows = StartupManager.IsEnabled();
        CheckUpdatesAtStartup = _settings.CheckForUpdatesAtStartup;
        CloseToTray = _settings.CloseToTray;
        ShowBrightnessControls = _settings.ShowBrightnessControls;
        KeepAudioScreensConnected = _settings.KeepAudioScreensConnected;
        _suppressSettingSideEffects = false;

        _ = RefreshAsync();

        // Look for a new version quietly in the background. Nothing pops up — the Settings
        // card just starts offering the update instead of a Check button. Pointless for a
        // copy that couldn't install the result (and would clobber its explanatory text).
        if (_settings.CheckForUpdatesAtStartup && _updates.CanUpdate)
            _ = CheckForUpdatesAsync(silent: true);
    }

    // --- Updates ---

    private readonly UpdateService _updates = new();

    public string VersionText => $"Vantage {UpdateService.CurrentVersion}";

    /// <summary>
    /// Shown until there is something more specific to say. The card sits next to one that
    /// explains itself in a line of grey text, and an empty second line makes it look broken —
    /// so this describes what the app does on its own rather than leaving a gap.
    /// </summary>
    private const string IdleUpdateStatus =
        "Checks for new versions at startup. Updating keeps your profiles, shortcuts and settings";

    [ObservableProperty] private string _updateStatus = IdleUpdateStatus;
    [ObservableProperty] private bool _isCheckingForUpdates;
    [ObservableProperty] private AvailableUpdate? _availableUpdate;

    public bool HasUpdate => AvailableUpdate is not null;

    /// <summary>False for the portable build and debugger runs — nothing for Velopack to swap.</summary>
    public bool CanSelfUpdate => _updates.CanUpdate;

    public bool ShowCheckButton => CanSelfUpdate && !HasUpdate;

    /// <summary>The newest releases from the bundled changelog, one line per change.</summary>
    public IReadOnlyList<ReleaseDigest> WhatsNew => _whatsNew ??= LoadWhatsNew();
    private IReadOnlyList<ReleaseDigest>? _whatsNew;

    private static IReadOnlyList<ReleaseDigest> LoadWhatsNew()
    {
        try
        {
            using var stream = typeof(MainViewModel).Assembly.GetManifestResourceStream("CHANGELOG.md");
            if (stream is null)
                return [];
            using var reader = new System.IO.StreamReader(stream);
            return ChangelogDigest.Parse(reader.ReadToEnd(), releases: 3, changesPerRelease: 4);
        }
        catch (Exception)
        {
            return [];
        }
    }

    partial void OnAvailableUpdateChanged(AvailableUpdate? value)
    {
        OnPropertyChanged(nameof(HasUpdate));
        OnPropertyChanged(nameof(ShowCheckButton));
    }

    [RelayCommand]
    private void OpenReleasesPage()
    {
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = UpdateService.ReleasesUrl,
                UseShellExecute = true,
            });
        }
        catch (Exception ex)
        {
            ShowStatus("Could not open the releases page", ex.Message, Wpf.Ui.Controls.InfoBarSeverity.Error);
        }
    }

    [RelayCommand]
    private async Task CheckForUpdatesAsync(bool silent)
    {
        if (IsCheckingForUpdates)
            return;

        try
        {
            IsCheckingForUpdates = true;
            if (!silent)
                UpdateStatus = "Checking…";

            var (update, error) = await _updates.CheckAsync();
            AvailableUpdate = update;

            UpdateStatus = (update, error, silent) switch
            {
                ({ } found, _, _) => $"Version {found.Version} is ready to install",
                (null, { } problem, false) => problem,
                (null, _, false) => "You're on the latest version",
                // A silent check that found nothing goes back to saying nothing in particular,
                // including when the network is down. Not worth nagging about on every launch.
                _ => IdleUpdateStatus,
            };
        }
        finally
        {
            IsCheckingForUpdates = false;
        }
    }

    [RelayCommand]
    private void InstallUpdate()
    {
        if (AvailableUpdate is not { } update)
            return;

        // Never swap the install out from under a display change in flight.
        if (IsBusy)
        {
            ShowStatus("Busy applying a profile", "Try updating again once the display change finishes.",
                Wpf.Ui.Controls.InfoBarSeverity.Informational);
            return;
        }

        new UpdateWindow(_updates, update)
        {
            Owner = System.Windows.Application.Current.MainWindow,
        }.ShowDialog();
    }

    // --- Settings ---

    private readonly AppSettings _settings;

    [ObservableProperty] private bool _startWithWindows;
    [ObservableProperty] private bool _checkUpdatesAtStartup;
    [ObservableProperty] private bool _closeToTray;

    /// <summary>Settings: brightness sliders on display cards and in the tray (reads monitors over DDC/CI).</summary>
    [ObservableProperty] private bool _showBrightnessControls = true;
    [ObservableProperty] private bool _keepAudioScreensConnected;
    [ObservableProperty] private string _audioScreensText = "None found";

    partial void OnKeepAudioScreensConnectedChanged(bool value)
    {
        if (_suppressSettingSideEffects)
            return;
        _settings.KeepAudioScreensConnected = value;
        SaveSettings();
        // Which profile counts as active depends on it.
        _ = RefreshAsync();
    }

    partial void OnStartWithWindowsChanged(bool value)
    {
        if (_suppressSettingSideEffects)
            return;
        try
        {
            if (value)
                StartupManager.Enable();
            else
                StartupManager.Disable();
        }
        catch (Exception ex)
        {
            ShowStatus("Could not update startup setting", ex.Message, Wpf.Ui.Controls.InfoBarSeverity.Error);
            _suppressSettingSideEffects = true;
            StartWithWindows = StartupManager.IsEnabled();
            _suppressSettingSideEffects = false;
        }
    }

    partial void OnCheckUpdatesAtStartupChanged(bool value)
    {
        if (_suppressSettingSideEffects)
            return;
        _settings.CheckForUpdatesAtStartup = value;
        SaveSettings();
    }

    partial void OnShowBrightnessControlsChanged(bool value)
    {
        if (_suppressSettingSideEffects)
            return;
        _settings.ShowBrightnessControls = value;
        SaveSettings();
        if (_lastSnapshot is { } snapshot)
            _ = LoadMonitorControlsAsync(snapshot, TimeSpan.Zero);
    }

    partial void OnCloseToTrayChanged(bool value)
    {
        if (_suppressSettingSideEffects)
            return;
        _settings.CloseToTray = value;
        SaveSettings();
    }

    private void SaveSettings()
    {
        try
        {
            _settings.Save();
        }
        catch (Exception ex)
        {
            ShowStatus("Could not save settings", ex.Message, Wpf.Ui.Controls.InfoBarSeverity.Error);
        }
    }

    [RelayCommand]
    private void OpenDataFolder()
    {
        try
        {
            VantageDataPaths.EnsureCreatedAndMigrated();
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = VantageDataPaths.Root,
                UseShellExecute = true,
            });
        }
        catch (Exception ex)
        {
            ShowStatus("Could not open the data folder", ex.Message, Wpf.Ui.Controls.InfoBarSeverity.Error);
        }
    }

    public ObservableCollection<DisplayItemViewModel> Displays { get; } = [];
    public ObservableCollection<ProfileItemViewModel> Profiles { get; } = [];
    public ObservableCollection<ArchiveFolderViewModel> ArchiveFolders { get; } = [];

    [ObservableProperty] private string _newProfileName = "";
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string _busyText = "";

    // Status InfoBar
    [ObservableProperty] private bool _statusOpen;
    [ObservableProperty] private string _statusTitle = "";
    [ObservableProperty] private string _statusMessage = "";
    [ObservableProperty] private Wpf.Ui.Controls.InfoBarSeverity _statusSeverity = Wpf.Ui.Controls.InfoBarSeverity.Informational;

    [RelayCommand]
    public async Task RefreshAsync()
    {
        try
        {
            // Switched-off monitors too, so a profile that needs one reads "switches on", not "not connected".
            var snapshot = await Task.Run(() => _displayService.Capture(includeInactive: true));
            var envelope = await Task.Run(_store.Load);
            var archive = await Task.Run(_archive.Load);

            await _dispatcher.InvokeAsync(() =>
            {
                SyncDisplays(snapshot);
                _lastSnapshot = snapshot;
                _ = LoadMonitorControlsAsync(snapshot, TimeSpan.FromMinutes(1));
                var audioScreens = snapshot.Displays.Where(d => d.AudioOnly)
                    .Select(d => d.Identity.FriendlyName ?? d.Identity.StableId).ToList();
                AudioScreensText = audioScreens.Count > 0
                    ? "Found: " + string.Join(", ", audioScreens)
                    : "None switched on right now";
                SyncProfiles(envelope, snapshot);
                SyncArchive(archive);

                // The store repaired itself from a damaged file — the user should know
                // recent changes may be gone.
                if (_store.LastRecoveryMessage is { } recovery)
                    ShowStatus("Profiles recovered", recovery, Wpf.Ui.Controls.InfoBarSeverity.Warning);
            });
        }
        catch (Exception ex)
        {
            ShowStatus("Refresh failed", ex.Message, Wpf.Ui.Controls.InfoBarSeverity.Error);
        }
    }

    private int _controlsGeneration;
    private SystemSnapshot? _lastSnapshot;
    private string _controlsKey = "";
    private DateTime _controlsReadAt;

    /// <summary>Re-reads brightness if the last reading is more than a few seconds old — the tray menu opening.</summary>
    public Task RefreshMonitorControlsAsync() =>
        _lastSnapshot is { } snapshot ? LoadMonitorControlsAsync(snapshot, TimeSpan.FromSeconds(5)) : Task.CompletedTask;

    /// <summary>
    /// Brightness for every display, read in the background (DDC/CI is slow). Refreshes come
    /// often — any USB device plugged in triggers one — so monitors are only asked again when
    /// the displays changed or the last answer is older than <paramref name="maxAge"/>.
    /// </summary>
    private async Task LoadMonitorControlsAsync(SystemSnapshot snapshot, TimeSpan maxAge)
    {
        if (!ShowBrightnessControls)
        {
            _controlsKey = "";
            foreach (var d in Displays)
                d.BrightnessAvailable = false;
            HasBrightnessControls = false;
            return;
        }

        var key = string.Join("|", snapshot.Displays.Select(d => $"{d.Identity.StableId}:{d.Hdr.Enabled}:{d.Hdr.SdrWhiteLevelNits}"));
        if (key == _controlsKey && DateTime.UtcNow - _controlsReadAt < maxAge)
            return;
        _controlsKey = key;
        _controlsReadAt = DateTime.UtcNow;

        var generation = ++_controlsGeneration;
        try
        {
            var controls = await MonitorControls.Shared.ReadAsync(snapshot);
            await _dispatcher.InvokeAsync(() =>
            {
                if (generation != _controlsGeneration)
                    return;
                foreach (var c in controls)
                    Displays.FirstOrDefault(d => string.Equals(d.StableId, c.StableId, StringComparison.OrdinalIgnoreCase))?.ApplyControls(c);
                HasBrightnessControls = Displays.Any(d => d.BrightnessAvailable);
            });
        }
        catch (Exception ex)
        {
            AppLog.Error(nameof(MainViewModel), ex, "Reading monitor controls failed");
        }
    }

    /// <summary>At least one display has a brightness slider (the tray menu shows a section for them).</summary>
    [ObservableProperty] private bool _hasBrightnessControls;

    /// <summary>Settings: forget monitors that stopped answering DDC/CI and look again.</summary>
    [RelayCommand]
    private async Task RetryMonitorControlsAsync()
    {
        MonitorControls.Shared.Retry();
        _controlsKey = ""; // ask again even if nothing changed
        await RefreshAsync();
        ShowStatus("Monitor controls", "Every monitor will be asked again over DDC/CI.", Wpf.Ui.Controls.InfoBarSeverity.Informational);
    }

    private void SyncDisplays(SystemSnapshot snapshot)
    {
        var byId = SafeIndex.By(Displays, d => d.StableId, nameof(MainViewModel), StringComparer.OrdinalIgnoreCase);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var qualifiers = BuildNameQualifiers(snapshot);

        foreach (var state in snapshot.Displays)
        {
            seen.Add(state.Identity.StableId);
            qualifiers.TryGetValue(state.Identity.StableId, out var qualifier);
            if (byId.TryGetValue(state.Identity.StableId, out var vm))
                vm.Update(state, qualifier);
            else
                Displays.Add(new DisplayItemViewModel(this, state, qualifier));
        }

        for (var i = Displays.Count - 1; i >= 0; i--)
            if (!seen.Contains(Displays[i].StableId))
                Displays.RemoveAt(i);
    }

    /// <summary>
    /// Suffixes for displays whose model name is shared with another connected display, so
    /// three identical panels don't render as three identical rows. Uses the Windows display
    /// number (\.\DISPLAY2 -> "Display 2") because that is the label the user already sees
    /// in Windows' own display settings.
    /// </summary>
    private static Dictionary<string, string> BuildNameQualifiers(SystemSnapshot snapshot)
    {
        var qualifiers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var duplicated = snapshot.Displays
            .GroupBy(d => d.Identity.FriendlyName ?? d.Identity.StableId, StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Count() > 1)
            .SelectMany(g => g);

        foreach (var d in duplicated)
        {
            var number = d.GdiDeviceName is { Length: > 0 } gdi
                ? new string(gdi.Where(char.IsAsciiDigit).ToArray())
                : "";
            qualifiers[d.Identity.StableId] = number.Length > 0
                ? $"Display {number}"
                : DisplayItemViewModel.Prettify(d.OutputTechnology);
        }

        return qualifiers;
    }

    private void SyncProfiles(ProfileFileEnvelope envelope, SystemSnapshot snapshot)
    {
        var byId = Profiles.ToDictionary(p => p.Id);
        var seen = new HashSet<Guid>();

        foreach (var profile in envelope.Profiles)
        {
            seen.Add(profile.Id);
            var match = ProfileMatcher.Match(profile, snapshot);
            if (byId.TryGetValue(profile.Id, out var vm))
                vm.Update(profile, match);
            else
            {
                var item = new ProfileItemViewModel(profile);
                item.Update(profile, match);
                Profiles.Add(item);
            }
        }

        for (var i = Profiles.Count - 1; i >= 0; i--)
            if (!seen.Contains(Profiles[i].Id))
                Profiles.RemoveAt(i);

        HasProfiles = Profiles.Count > 0;

        RefreshHotkeyRegistrations(envelope);
    }

    /// <summary>Drives the first-run empty state under the profile list.</summary>
    [ObservableProperty] private bool _hasProfiles = true;

    private void SyncArchive(IReadOnlyList<ArchiveFolder> folders)
    {
        // Rebuilt outright — the archive is small and rarely changes — but a card the user has
        // open must not snap shut because a monitor woke up and triggered a refresh.
        var open = ArchiveFolders.Where(f => f.IsExpanded).Select(f => f.Name)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        ArchiveFolders.Clear();
        foreach (var folder in folders)
            ArchiveFolders.Add(new ArchiveFolderViewModel(folder) { IsExpanded = open.Contains(folder.Name) });

        HasArchive = ArchiveFolders.Count > 0;
    }

    /// <summary>The Archive section only exists once there is something in it.</summary>
    [ObservableProperty] private bool _hasArchive;

    // --- Hotkeys ---

    private HotkeyService? _hotkeys;

    public void AttachHotkeyService(HotkeyService hotkeys)
    {
        _hotkeys = hotkeys;
        try
        {
            RefreshHotkeyRegistrations(_store.Load());
        }
        catch (Exception ex)
        {
            // Runs during OnStartup, before any window exists — a store problem here (e.g. a
            // newer-schema file) must not take the whole app down with it.
            AppLog.Error(nameof(MainViewModel), ex, "Initial hotkey registration failed");
            ShowStatus("Profiles could not be loaded", ex.Message, Wpf.Ui.Controls.InfoBarSeverity.Error);
        }
    }

    private string? _lastHotkeyWarning;

    private void RefreshHotkeyRegistrations(ProfileFileEnvelope envelope)
    {
        if (_hotkeys is null)
            return;

        var withHotkeys = envelope.Profiles.Where(p => p.Hotkey is { Length: > 0 }).ToList();

        // Two Vantage profiles sharing a gesture is our own duplicate, not "another app" —
        // report it as such (the second RegisterHotKey would fail with the same error either
        // way, which sends the user hunting through other software for a conflict that's here).
        var duplicateGroups = withHotkeys
            .GroupBy(p => p.Hotkey!, StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Count() > 1)
            .ToList();
        var duplicates = duplicateGroups
            .Select(g => $"{HotkeyService.FormatGesture(g.Key)} is assigned to both " +
                         $"{string.Join(" and ", g.Select(p => $"'{p.Name}'"))}, and only '{g.First().Name}' will respond")
            .ToList();
        var duplicateIds = duplicateGroups.SelectMany(g => g.Skip(1)).Select(p => p.Id).ToHashSet();

        var failures = _hotkeys.RegisterAll(withHotkeys.Select(p => (p.Id, p.Hotkey!)));
        var byId = envelope.Profiles.ToDictionary(p => p.Id, p => p.Name);
        var external = failures
            .Where(f => !duplicateIds.Contains(f.ProfileId))
            .Select(f => $"{HotkeyService.FormatGesture(f.Gesture)} ('{byId.GetValueOrDefault(f.ProfileId, "?")}') is in use by another app")
            .ToList();

        var problems = duplicates.Concat(external).ToList();
        var warning = problems.Count > 0 ? string.Join("  ·  ", problems) : null;

        // An unresolvable conflict would otherwise re-open this warning after every refresh —
        // every apply, save, delete and display change. Speak once per distinct problem.
        if (warning is not null && warning != _lastHotkeyWarning)
            ShowStatus("Some hotkeys are unavailable", warning, Wpf.Ui.Controls.InfoBarSeverity.Warning);
        _lastHotkeyWarning = warning;
    }

    public async Task OnHotkeyPressedAsync(Guid profileId)
    {
        // Not gated on IsPossible: that can be a moment stale (a monitor that has just come
        // back), and a press that does nothing looks broken. The engine checks for itself and
        // says why when it really can't apply.
        var item = Profiles.FirstOrDefault(p => p.Id == profileId);
        if (item is not null && !IsBusy)
            await ApplyProfileAsync(item);
    }

    /// <summary>
    /// Applies a profile named by id or name — the request a preset shortcut forwards to
    /// this instance over the IPC channel.
    /// </summary>
    public async Task ApplyByTargetAsync(string target)
    {
        var item = FindProfile(target);
        if (item is null)
        {
            // The shortcut may point at a profile added since this instance last looked.
            await RefreshAsync();
            item = FindProfile(target);
        }

        if (item is null)
        {
            ShowStatus("Shortcut is out of date", $"There's no profile called '{target}' any more. It was renamed, archived or deleted.",
                Wpf.Ui.Controls.InfoBarSeverity.Warning);
            return;
        }

        await ApplyProfileAsync(item);
    }

    private ProfileItemViewModel? FindProfile(string target) => Guid.TryParse(target, out var id)
        ? Profiles.FirstOrDefault(p => p.Id == id)
        : Profiles.FirstOrDefault(p => string.Equals(p.Name, target, StringComparison.OrdinalIgnoreCase));

    // --- Shortcuts ---

    [RelayCommand]
    private async Task CreateShortcutAsync(ProfileItemViewModel item)
    {
        if (IsBusy)
            return;

        var dialog = new ShortcutWindow(item.Profile)
        {
            Owner = System.Windows.Application.Current.MainWindow,
        };
        if (dialog.ShowDialog() != true || dialog.Plan is not { } plan)
            return;

        try
        {
            // Clear out shortcuts we are not about to rewrite — the name drives the file name,
            // so a renamed or relocated shortcut would otherwise be left behind as a duplicate.
            // Paths that survive are overwritten in place further down rather than deleted and
            // recreated, because replacing the file drops any Start pin made against it.
            var keep = plan.Remove
                ? []
                : plan.Locations
                    .Select(l => ShortcutService.PathFor(l, plan.Name, plan.GroupInStartMenu))
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);

            foreach (var stale in (item.Profile.ShortcutPaths ?? []).Where(p => !keep.Contains(p)))
                ShortcutService.Delete(stale);
            item.Profile.ShortcutPaths = null;

            if (plan.Remove)
            {
                ShortcutIcon.DeleteFor(item.Id);
                item.Profile.IconPath = null;
                _store.Upsert(item.Profile);
                ShowStatus("Shortcut removed", $"'{item.Name}' no longer has a shortcut.",
                    Wpf.Ui.Controls.InfoBarSeverity.Informational);
            }
            else
            {
                // .ico and .exe carry icons already; anything else is converted to one.
                var iconPath = plan.CustomIconPath switch
                {
                    null => ShortcutIcon.WriteLayoutIcon(item.Id, ThumbnailDisplay.From(item.Profile)),
                    var custom when ShortcutIcon.IsIconContainer(custom) => custom,
                    var custom => ShortcutIcon.WriteImageIcon(item.Id, custom),
                };

                item.Profile.ShortcutPaths = plan.Locations
                    .Select(location => ShortcutService.Create(
                        location,
                        plan.Name,
                        $"{LaunchCommand.ApplySwitch} {item.Id}",
                        $"Switch displays to the '{item.Name}' preset",
                        iconPath,
                        plan.GroupInStartMenu))
                    .ToList();
                item.Profile.IconPath = plan.CustomIconPath;
                _store.Upsert(item.Profile);

                var places = string.Join(" and ", plan.Locations.Select(l => l switch
                {
                    ShortcutLocation.Desktop => "on your desktop",
                    _ when plan.GroupInStartMenu => $"in the Start menu under {ShortcutService.StartMenuFolderName}",
                    _ => "in the Start menu",
                }));
                ShowStatus("Shortcut ready", $"'{plan.Name}' is {places}. Opening it switches displays without opening the app.",
                    Wpf.Ui.Controls.InfoBarSeverity.Success);
            }

            await RefreshAsync();
        }
        catch (Exception ex)
        {
            ShowStatus("Could not update the shortcut", ex.Message, Wpf.Ui.Controls.InfoBarSeverity.Error);
        }
    }

    // --- Monitor settings (DDC/CI) ---

    [RelayCommand]
    private async Task EditMonitorSettingsAsync(ProfileItemViewModel item)
    {
        if (IsBusy)
            return;
        try
        {
            var snapshot = await Task.Run(() => _displayService.Capture(includeInactive: true));
            var dialog = new MonitorSettingsWindow(item.Profile, snapshot)
            {
                Owner = System.Windows.Application.Current.MainWindow,
            };
            if (dialog.ShowDialog() != true)
                return;

            var actions = dialog.Actions;
            // Change only this field of the stored profile, so nothing else saved since the
            // card was drawn (by the CLI, say) is overwritten.
            _store.Update(envelope =>
            {
                var idx = envelope.Profiles.FindIndex(p => p.Id == item.Id);
                if (idx < 0)
                    return false;
                envelope.Profiles[idx].MonitorActions = actions.Count > 0 ? actions : null;
                envelope.Profiles[idx].UpdatedAt = DateTimeOffset.Now;
                return true;
            });
            ShowStatus("Monitor settings saved",
                actions.Count == 0
                    ? $"'{item.Name}' leaves monitor settings alone."
                    : $"'{item.Name}' sets them each time it is applied.",
                Wpf.Ui.Controls.InfoBarSeverity.Success);
            await RefreshAsync();
        }
        catch (Exception ex)
        {
            ShowStatus("Could not save monitor settings", ex.Message, Wpf.Ui.Controls.InfoBarSeverity.Error);
        }
    }

    private static void RemoveShortcuts(VantageProfile profile)
    {
        foreach (var path in profile.ShortcutPaths ?? [])
            ShortcutService.Delete(path);
        profile.ShortcutPaths = null;
    }

    /// <summary>
    /// The Settings-page escape hatch for shortcuts an update or reinstall broke: puts every
    /// recorded shortcut back at the path it lived at, which also revives any Start pin made
    /// against it. Runs on the UI thread on purpose — it is quick, and recreating an icon
    /// needs WPF rendering, which a pool thread is not allowed to do.
    /// </summary>
    [RelayCommand]
    private async Task RepairShortcutsAsync()
    {
        if (IsBusy)
            return;

        var result = ShortcutReconciler.Restore(_store);
        await RefreshAsync();

        if (result.Total == 0)
        {
            ShowStatus("No shortcuts to repair", "No preset has a shortcut yet. Use Shortcut on a preset to make one.",
                Wpf.Ui.Controls.InfoBarSeverity.Informational);
        }
        else if (result is { Recreated: 0, Repaired: 0 })
        {
            ShowStatus("Shortcuts are healthy",
                result.Intact == 1
                    ? "Your shortcut already points at this copy of Vantage."
                    : $"All {result.Intact} shortcuts already point at this copy of Vantage.",
                Wpf.Ui.Controls.InfoBarSeverity.Success);
        }
        else
        {
            List<string> parts = [];
            if (result.Recreated > 0)
                parts.Add($"{result.Recreated} recreated");
            if (result.Repaired > 0)
                parts.Add($"{result.Repaired} repaired");
            if (result.Intact > 0)
                parts.Add($"{result.Intact} already fine");
            ShowStatus("Shortcuts repaired",
                $"{string.Join(", ", parts)}. Start pins made against a recreated shortcut come back with it.",
                Wpf.Ui.Controls.InfoBarSeverity.Success);
        }
    }

    [RelayCommand]
    private async Task SetHotkeyAsync(ProfileItemViewModel item)
    {
        var dialog = new HotkeyCaptureWindow(item.Name, item.Profile.Hotkey)
        {
            Owner = System.Windows.Application.Current.MainWindow,
        };
        if (dialog.ShowDialog() != true)
            return;

        // Validate at capture time instead of letting the user find out at the next refresh.
        if (dialog.Gesture is { } gesture)
        {
            var display = HotkeyService.FormatGesture(gesture);
            var holder = Profiles.FirstOrDefault(p =>
                p.Id != item.Id && string.Equals(p.Profile.Hotkey, gesture, StringComparison.OrdinalIgnoreCase));
            if (holder is not null)
            {
                ShowStatus("Hotkey not saved",
                    $"{display} already switches to '{holder.Name}'. Pick a different combination, or clear it there first.",
                    Wpf.Ui.Controls.InfoBarSeverity.Warning);
                return;
            }

            // Not ours anywhere, so a probe answers for the rest of the system. Skip it when
            // the profile already owns this gesture (re-saving the same combo is fine).
            if (!string.Equals(item.Profile.Hotkey, gesture, StringComparison.OrdinalIgnoreCase)
                && _hotkeys is { } hotkeys && !hotkeys.IsGestureAvailable(gesture))
            {
                ShowStatus("Hotkey not saved",
                    $"{display} is already in use by another app. Pick a different combination.",
                    Wpf.Ui.Controls.InfoBarSeverity.Warning);
                return;
            }
        }

        item.Profile.Hotkey = dialog.Gesture;
        _store.Upsert(item.Profile);
        await RefreshAsync();
    }

    // --- Dialogs ---

    [RelayCommand]
    private async Task NewPresetAsync()
    {
        if (IsBusy)
            return;

        var snapshot = await Task.Run(_displayService.Capture);
        var dialog = new PresetEditorWindow(snapshot)
        {
            Owner = System.Windows.Application.Current.MainWindow,
        };
        if (dialog.ShowDialog() != true || dialog.CreatedProfile is not { } created)
            return;

        _store.SaveByName(created);
        ShowStatus("Preset created", $"'{created.Name}' is ready to apply.", Wpf.Ui.Controls.InfoBarSeverity.Success);
        await RefreshAsync();
    }

    [RelayCommand]
    private async Task OpenLayoutEditorAsync()
    {
        if (IsBusy)
            return;

        var snapshot = await Task.Run(_displayService.Capture);
        var dialog = new LayoutEditorWindow(snapshot, _engine)
        {
            Owner = System.Windows.Application.Current.MainWindow,
        };
        dialog.ShowDialog();
        if (dialog.Applied)
            ShowStatus("Arrangement applied", "The new display arrangement is verified and active.", Wpf.Ui.Controls.InfoBarSeverity.Success);
        await RefreshAsync();
    }

    [RelayCommand]
    private async Task SaveProfileAsync()
    {
        try
        {
            // A blank name must never land on an existing profile: nobody asked to replace it.
            var name = string.IsNullOrWhiteSpace(NewProfileName) ? _store.FreeName() : NewProfileName.Trim();

            IsBusy = true;
            BusyText = "Capturing current configuration…";
            await Task.Run(() =>
            {
                var snapshot = _displayService.Capture();
                _store.SaveByName(ProfileStore.FromSnapshot(snapshot, name));
            });
            NewProfileName = "";
            ShowStatus("Profile saved", $"'{name}' captured from the current setup.", Wpf.Ui.Controls.InfoBarSeverity.Success);
            await RefreshAsync();
        }
        catch (Exception ex)
        {
            ShowStatus("Could not save profile", ex.Message, Wpf.Ui.Controls.InfoBarSeverity.Error);
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    public async Task ApplyProfileAsync(ProfileItemViewModel item)
    {
        if (IsBusy)
            return;

        try
        {
            IsBusy = true;
            BusyText = $"Applying '{item.Name}'…";

            var progress = new Progress<ApplyProgress>(p => BusyText = p.Message);
            var report = await Task.Run(() => _engine.ApplyAsync(item.Profile, progress));

            await RefreshAsync();

            // Fully automatic failure policy (no confirmations): the engine verified the
            // result and rolled back on hard failure — just tell the user what happened.
            if (report.Succeeded && report.Warnings.Count == 0)
            {
                ShowStatus("Profile applied", $"'{item.Name}' is now active.", Wpf.Ui.Controls.InfoBarSeverity.Success);
            }
            else if (report.Succeeded)
            {
                ShowStatus($"'{item.Name}' applied with warnings", string.Join("  ·  ", report.Warnings),
                    Wpf.Ui.Controls.InfoBarSeverity.Warning);
            }
            else if (report.AutoReverted)
            {
                AppLog.WriteBlock("Apply", $"'{item.Name}' auto-reverted: {report.FailureReason ?? "hard failure"}", report.Log);
                ShowStatus("The change didn't take, so it was undone",
                    report.FailureReason ?? "The previous configuration was restored.",
                    Wpf.Ui.Controls.InfoBarSeverity.Warning);
            }
            else
            {
                // The engine's step log is the diagnosis; put it where a bug report can find it.
                AppLog.WriteBlock("Apply", $"'{item.Name}' failed: {report.FailureReason ?? "unknown"}", report.Log);
                ShowStatus("Apply failed",
                    report.FailureReason ?? $"Details were written to the log in {VantageDataPaths.Root}.",
                    Wpf.Ui.Controls.InfoBarSeverity.Error);
            }
        }
        catch (Exception ex)
        {
            ShowStatus("Apply failed", ex.Message, Wpf.Ui.Controls.InfoBarSeverity.Error);
        }
        finally
        {
            IsBusy = false;
            BusyText = "";
        }
    }

    [RelayCommand]
    private async Task OverwriteProfileAsync(ProfileItemViewModel item)
    {
        if (IsBusy)
            return;

        var box = new Wpf.Ui.Controls.MessageBox
        {
            Title = "Overwrite profile",
            Content = $"Replace '{item.Name}' with your current display setup? Its hotkey and shortcuts are kept.",
            PrimaryButtonText = "Overwrite",
            CloseButtonText = "Cancel",
        };
        if (await box.ShowDialogAsync() != Wpf.Ui.Controls.MessageBoxResult.Primary)
            return;

        try
        {
            IsBusy = true;
            BusyText = $"Overwriting '{item.Name}' with the current setup…";
            var found = await Task.Run(() =>
                _store.Overwrite(item.Id, ProfileStore.FromSnapshot(_displayService.Capture(), item.Name)));
            if (found)
                ShowStatus("Profile overwritten", $"'{item.Name}' now matches your current setup.", Wpf.Ui.Controls.InfoBarSeverity.Success);
            else
                ShowStatus("Nothing to overwrite", $"'{item.Name}' is no longer in your profile list.", Wpf.Ui.Controls.InfoBarSeverity.Warning);
            await RefreshAsync();
        }
        catch (Exception ex)
        {
            ShowStatus("Could not overwrite profile", ex.Message, Wpf.Ui.Controls.InfoBarSeverity.Error);
        }
        finally
        {
            IsBusy = false;
            BusyText = "";
        }
    }

    [RelayCommand]
    private async Task DeleteProfileAsync(ProfileItemViewModel item)
    {
        var hasShortcuts = item.Profile.ShortcutPaths is { Count: > 0 };
        var box = new Wpf.Ui.Controls.MessageBox
        {
            Title = "Delete profile",
            Content = hasShortcuts
                ? $"Delete '{item.Name}'? Its Start menu and desktop shortcuts go with it. This cannot be undone."
                : $"Delete '{item.Name}'? This cannot be undone.",
            PrimaryButtonText = "Delete",
            CloseButtonText = "Cancel",
        };
        var result = await box.ShowDialogAsync();
        if (result != Wpf.Ui.Controls.MessageBoxResult.Primary)
            return;

        // Its shortcuts would be dead links otherwise.
        RemoveShortcuts(item.Profile);
        ShortcutIcon.DeleteFor(item.Id);
        _store.Delete(item.Id);
        await RefreshAsync();
        ShowStatus("Profile deleted", $"'{item.Name}' removed.", Wpf.Ui.Controls.InfoBarSeverity.Informational);
    }

    // --- Archive ---

    /// <summary>With no item, offers every profile; from a profile's own button, just that one.</summary>
    [RelayCommand]
    private async Task ArchiveProfilesAsync(ProfileItemViewModel? item)
    {
        if (IsBusy)
            return;

        var dialog = new ArchiveWindow(
            Profiles.Select(p => p.Profile).ToList(), item?.Id, ArchiveFolders.Select(f => f.Name))
        {
            Owner = System.Windows.Application.Current.MainWindow,
        };
        if (dialog.ShowDialog() != true)
            return;

        try
        {
            var count = 0;
            foreach (var profile in dialog.Selection)
            {
                if (_archive.Archive(profile.Id, dialog.FolderName) is not { } archived)
                    continue;

                // Dead links otherwise. The paths stay recorded in the archived copy, so
                // restoring puts the files — and any Start pin made against them — back.
                foreach (var path in archived.Profile.ShortcutPaths ?? [])
                    ShortcutService.Delete(path);
                count++;
            }

            ShowStatus("Archived",
                $"{Count(count)} moved to '{dialog.FolderName}'. Restore any time from the Archive section.",
                Wpf.Ui.Controls.InfoBarSeverity.Success);
        }
        catch (Exception ex)
        {
            ShowStatus("Could not archive", ex.Message, Wpf.Ui.Controls.InfoBarSeverity.Error);
        }

        await RefreshAsync();
    }

    [RelayCommand]
    private Task RestoreArchivedProfileAsync(ArchivedProfileViewModel item) => RestoreAsync([item.Archived]);

    [RelayCommand]
    private Task RestoreArchiveFolderAsync(ArchiveFolderViewModel folder) => RestoreAsync(folder.Folder.Profiles);

    private async Task RestoreAsync(IReadOnlyList<ArchivedProfile> items)
    {
        if (IsBusy)
            return;

        // Two setups usually reuse the same names ("Wide", "Wide HDR"). Restoring over them is
        // safe but leaves a list of near-duplicates, which is rarely what was meant.
        var clashes = items.Count(i => Profiles.Any(p =>
            string.Equals(p.Name, i.Profile.Name, StringComparison.OrdinalIgnoreCase)));
        if (clashes > 0)
        {
            var box = new Wpf.Ui.Controls.MessageBox
            {
                Title = "Names already in use",
                Content = $"{(clashes == 1 ? "1 of these names is" : $"{clashes} of these names are")} taken by your active profiles, " +
                          "so the restored copies will be numbered, like \"Wide (2)\", and leave their hotkeys and shortcuts " +
                          "with the active ones.\n\nTo swap setups instead, cancel and archive your active profiles first.",
                PrimaryButtonText = "Restore anyway",
                CloseButtonText = "Cancel",
            };
            if (await box.ShowDialogAsync() != Wpf.Ui.Controls.MessageBoxResult.Primary)
                return;
        }

        try
        {
            var adjusted = new List<string>();
            foreach (var item in items)
            {
                var result = _archive.Restore(item);
                ShortcutReconciler.RecreateFor(result.Profile);
                if (result.Renamed)
                    adjusted.Add($"'{item.Profile.Name}' is now '{result.Profile.Name}'");
                if (result.HotkeyDropped)
                    adjusted.Add($"'{result.Profile.Name}' lost its hotkey to an active profile");
            }

            ShowStatus("Restored",
                adjusted.Count == 0
                    ? $"{Count(items.Count)} back in your active list."
                    : $"{Count(items.Count)} back in your active list. {string.Join("  ·  ", adjusted)}",
                Wpf.Ui.Controls.InfoBarSeverity.Success);
        }
        catch (Exception ex)
        {
            ShowStatus("Could not restore", ex.Message, Wpf.Ui.Controls.InfoBarSeverity.Error);
        }

        await RefreshAsync();
    }

    [RelayCommand]
    private async Task DeleteArchivedProfileAsync(ArchivedProfileViewModel item)
    {
        var box = new Wpf.Ui.Controls.MessageBox
        {
            Title = "Delete archived profile",
            Content = $"Delete '{item.Name}' from '{item.Archived.Folder}'? This cannot be undone.",
            PrimaryButtonText = "Delete",
            CloseButtonText = "Cancel",
        };
        if (await box.ShowDialogAsync() != Wpf.Ui.Controls.MessageBoxResult.Primary)
            return;

        try
        {
            _archive.Delete(item.Archived);

            // A copy can share its id with an active profile; that one still needs the icon.
            if (Profiles.All(p => p.Id != item.Archived.Profile.Id))
                ShortcutIcon.DeleteFor(item.Archived.Profile.Id);
            ShowStatus("Archived profile deleted", $"'{item.Name}' removed.", Wpf.Ui.Controls.InfoBarSeverity.Informational);
        }
        catch (Exception ex)
        {
            ShowStatus("Could not delete", ex.Message, Wpf.Ui.Controls.InfoBarSeverity.Error);
        }

        await RefreshAsync();
    }

    [RelayCommand]
    private void OpenArchiveFolder(ArchiveFolderViewModel folder)
    {
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = folder.Folder.Path,
                UseShellExecute = true,
            });
        }
        catch (Exception ex)
        {
            ShowStatus("Could not open the folder", ex.Message, Wpf.Ui.Controls.InfoBarSeverity.Error);
        }
    }

    private static string Count(int n) => n == 1 ? "1 profile" : $"{n} profiles";

    public async Task ToggleHdrAsync(DisplayItemViewModel display, bool enable)
    {
        if (IsBusy)
        {
            display.SetHdrSilently(!enable);
            return;
        }

        try
        {
            IsBusy = true;
            BusyText = $"Turning HDR {(enable ? "on" : "off")} for {display.Name}…";

            var ok = await Task.Run(async () =>
            {
                var snapshot = _displayService.Capture();
                var pseudo = new VantageProfile
                {
                    Id = Guid.NewGuid(),
                    Name = "(hdr toggle)",
                    Displays = snapshot.Displays.Select(d => new ProfileDisplay
                    {
                        Identity = d.Identity,
                        Primary = d.IsPrimary,
                        PositionX = d.PositionX,
                        PositionY = d.PositionY,
                        Width = d.Width,
                        Height = d.Height,
                        RefreshMillihertz = d.RefreshMillihertz,
                        Rotation = d.Rotation,
                        HdrEnabled = string.Equals(d.Identity.StableId, display.StableId, StringComparison.OrdinalIgnoreCase)
                            ? enable
                            : null,
                    }).ToList(),
                    Replay = snapshot.Replay,
                };
                var report = await _engine.ApplyAsync(pseudo);
                return report.Succeeded;
            });

            if (!ok)
                ShowStatus("HDR change not verified", $"Windows did not confirm the HDR change on {display.Name}.", Wpf.Ui.Controls.InfoBarSeverity.Warning);
        }
        catch (Exception ex)
        {
            ShowStatus("HDR toggle failed", ex.Message, Wpf.Ui.Controls.InfoBarSeverity.Error);
        }
        finally
        {
            IsBusy = false;
            BusyText = "";
            await RefreshAsync();
        }
    }

    /// <summary>
    /// Raised alongside every status shown in the InfoBar, so the app can mirror warnings
    /// and errors to the tray when the window is hidden — which is this app's default state.
    /// </summary>
    public event Action<string, string, Wpf.Ui.Controls.InfoBarSeverity>? StatusReported;

    /// <summary>Lets the app surface its own messages through the same InfoBar.</summary>
    public void ReportStatus(string title, string message, Wpf.Ui.Controls.InfoBarSeverity severity) =>
        ShowStatus(title, message, severity);

    private void ShowStatus(string title, string message, Wpf.Ui.Controls.InfoBarSeverity severity)
    {
        StatusTitle = title;
        StatusMessage = message;
        StatusSeverity = severity;
        StatusOpen = true;
        StatusReported?.Invoke(title, message, severity);
    }
}
