using System.Windows;
using System.Windows.Controls;
using Vantage.Core.Models;
using Vantage.Core.Services;

namespace Vantage.App;

/// <summary>
/// Edits a profile's monitor settings (issues #18 and #19): per monitor, an optional
/// brightness and an optional input source to switch to when the profile is applied. Lists
/// the profile's monitors — including those it switches off, whose input switch is what hands
/// a shared monitor to another computer — plus monitors connected now that the profile
/// doesn't use, and any saved setting for a monitor that isn't connected.
/// </summary>
public partial class MonitorSettingsWindow : Window
{
    private sealed class Row
    {
        public required MonitorIdentity Identity { get; init; }
        public DisplayState? Live { get; init; }
        public required CheckBox BrightnessCheck { get; init; }
        public required Slider BrightnessSlider { get; init; }
        public required ComboBox InputBox { get; init; }
        public required TextBlock Note { get; init; }
    }

    private readonly List<Row> _rows = [];

    /// <summary>What the user saved; empty means "leave monitor settings alone".</summary>
    public List<MonitorAction> Actions { get; private set; } = [];

    public MonitorSettingsWindow(VantageProfile profile, SystemSnapshot snapshot)
    {
        InitializeComponent();
        TitleText.Text = $"Monitor settings — {profile.Name}";

        var saved = (profile.MonitorActions ?? []).Where(a => a.Identity is not null).ToList();
        var live = ProfileMatcher.LiveDisplays(profile, snapshot);
        var screens = snapshot.Displays.Where(d => !(d.AudioOnly && AudioOnlyDisplays.KeepConnected)).ToList();

        for (var i = 0; i < profile.Displays.Count; i++)
        {
            var pd = profile.Displays[i];
            // Profiles saved before 1.2 still list an AV receiver kept on for audio: no settings for it.
            if (live[i] is { AudioOnly: true } && AudioOnlyDisplays.KeepConnected)
                continue;
            var role = pd.Enabled
                ? "On in this profile — set once it's on"
                : "Switched off by this profile — set before it leaves the desktop";
            AddRow(pd.Identity, live[i], role, saved);
        }
        foreach (var d in screens.Where(d => !_rows.Any(r => r.Live is { } l && l.Identity.StableId == d.Identity.StableId)
                                             && !_rows.Any(r => Same(r.Identity, d.Identity))))
            AddRow(d.Identity, d, "Connected now, not part of this profile — set before the profile is applied", saved);
        foreach (var a in saved.Where(a => !_rows.Any(r => Same(r.Identity, a.Identity))))
            AddRow(a.Identity, null, "Not connected right now", saved);

        Loaded += async (_, _) => await ReadMonitorsAsync();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        NativeChrome.Apply(this);
    }

    private static bool Same(MonitorIdentity a, MonitorIdentity b) =>
        string.Equals(a.StableId, b.StableId, StringComparison.OrdinalIgnoreCase) ||
        (a.DeviceInstanceId.Length > 0 && string.Equals(a.DeviceInstanceId, b.DeviceInstanceId, StringComparison.OrdinalIgnoreCase));

    private void AddRow(MonitorIdentity identity, DisplayState? live, string role, List<MonitorAction> saved)
    {
        var action = saved.FirstOrDefault(a => Same(a.Identity, identity));

        var panel = new StackPanel();
        panel.Children.Add(new Wpf.Ui.Controls.TextBlock
        {
            FontTypography = Wpf.Ui.Controls.FontTypography.BodyStrong,
            Text = identity.FriendlyName ?? identity.StableId,
        });
        panel.Children.Add(new TextBlock
        {
            Text = role,
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            Foreground = (System.Windows.Media.Brush)FindResource("TextFillColorTertiaryBrush"),
            Margin = new Thickness(0, 0, 0, 8),
        });

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(110) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(44) });
        grid.RowDefinitions.Add(new RowDefinition());
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(8) });
        grid.RowDefinitions.Add(new RowDefinition());

        var check = new CheckBox { Content = "Brightness", IsChecked = action?.BrightnessPercent is not null, VerticalAlignment = VerticalAlignment.Center };
        var slider = new Slider
        {
            Minimum = 0,
            Maximum = 100,
            SmallChange = 1,
            LargeChange = 10,
            IsSnapToTickEnabled = true,
            TickFrequency = 1,
            Value = action?.BrightnessPercent ?? 50,
            VerticalAlignment = VerticalAlignment.Center,
            IsEnabled = check.IsChecked == true,
        };
        System.Windows.Automation.AutomationProperties.SetName(slider, $"Brightness for {identity.FriendlyName}");
        slider.PreviewMouseWheel += BrightnessWheel.Handle;
        var pct = new TextBlock { TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
        pct.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding(nameof(Slider.Value)) { Source = slider, StringFormat = "{0:0}%" });
        check.Checked += (_, _) => slider.IsEnabled = true;
        check.Unchecked += (_, _) => slider.IsEnabled = false;
        Grid.SetColumn(slider, 1);
        Grid.SetColumn(pct, 2);
        grid.Children.Add(check);
        grid.Children.Add(slider);
        grid.Children.Add(pct);

        var inputLabel = new TextBlock { Text = "Switch input", VerticalAlignment = VerticalAlignment.Center };
        var input = new ComboBox { MinWidth = 220, HorizontalAlignment = HorizontalAlignment.Left };
        System.Windows.Automation.AutomationProperties.SetName(input, $"Input for {identity.FriendlyName}");
        FillInputs(input, VcpCapabilities.StandardInputs.Select(x => x.Value), action?.InputSource);
        Grid.SetRow(inputLabel, 2);
        Grid.SetRow(input, 2);
        Grid.SetColumn(input, 1);
        Grid.SetColumnSpan(input, 2);
        grid.Children.Add(inputLabel);
        grid.Children.Add(input);
        panel.Children.Add(grid);

        var note = new TextBlock
        {
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 6, 0, 0),
            Foreground = (System.Windows.Media.Brush)FindResource("TextFillColorSecondaryBrush"),
            Visibility = Visibility.Collapsed,
        };
        panel.Children.Add(note);

        RowsPanel.Children.Add(new Border
        {
            Background = (System.Windows.Media.Brush)FindResource("CardBackgroundFillColorDefaultBrush"),
            BorderBrush = (System.Windows.Media.Brush)FindResource("CardStrokeColorDefaultBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(16, 12, 16, 12),
            Margin = new Thickness(0, 0, 0, 8),
            Child = panel,
        });

        _rows.Add(new Row { Identity = identity, Live = live, BrightnessCheck = check, BrightnessSlider = slider, InputBox = input, Note = note });
    }

    private static void FillInputs(ComboBox box, IEnumerable<uint> values, uint? selected)
    {
        var keep = box.SelectedItem is ComboBoxItem { Tag: uint current } ? current : selected;
        box.Items.Clear();
        box.Items.Add(new ComboBoxItem { Content = "Don't switch", Tag = null });
        var list = values.Select(v => v & 0xFF).Distinct().ToList();
        if (keep is { } k && !list.Contains(k & 0xFF))
            list.Add(k & 0xFF);
        foreach (var v in list)
            box.Items.Add(new ComboBoxItem { Content = $"{VcpCapabilities.InputName(v)}   (0x{v:X2})", Tag = v });
        box.SelectedItem = box.Items.OfType<ComboBoxItem>().FirstOrDefault(i => i.Tag is uint t && keep is { } s && t == (s & 0xFF))
                           ?? box.Items[0];
    }

    /// <summary>Asks each connected monitor what it supports (can take a few seconds).</summary>
    private async Task ReadMonitorsAsync()
    {
        var unreachable = 0;
        foreach (var row in _rows)
        {
            if (row.Live is null)
            {
                Show(row.Note, "Not reachable right now, so its inputs can't be listed — the standard ones are offered.");
                continue;
            }
            var state = await MonitorControls.Shared.ReadOneAsync(row.Live, askForInputs: true);
            if (!IsLoaded)
                return;

            if (!state.CanSwitchInput && state.Brightness != BrightnessKind.Panel)
            {
                unreachable++;
                Show(row.Note, state.Note ?? "This monitor doesn't answer DDC/CI.");
                continue;
            }
            if (state.ListedInputs.Count > 0)
                FillInputs(row.InputBox, state.ListedInputs, null);
            if (row.BrightnessCheck.IsChecked != true && state.Brightness == BrightnessKind.Monitor && state.BrightnessPercent is { } now)
                row.BrightnessSlider.Value = now;
            if (state.Brightness == BrightnessKind.SdrContent)
                Show(row.Note, "In HDR now: monitors mostly ignore brightness over DDC/CI there. The setting is still sent; the app's brightness slider moves SDR content brightness instead.");
        }

        StatusText.Text = unreachable == 0
            ? "Input lists come from what each monitor reports, which isn't always accurate — if a switch doesn't take, try the other port of the same kind."
            : "Monitors that don't answer DDC/CI can't be controlled: check that DDC/CI is on in the monitor's own menu, and connect it directly rather than through a dock or adapter.";
    }

    private static void Show(TextBlock note, string text)
    {
        note.Text = text;
        note.Visibility = Visibility.Visible;
    }

    private void OnClearAll(object sender, RoutedEventArgs e)
    {
        foreach (var row in _rows)
        {
            row.BrightnessCheck.IsChecked = false;
            row.InputBox.SelectedIndex = 0;
        }
    }

    private void OnSave(object sender, RoutedEventArgs e)
    {
        Actions = _rows
            .Select(r => new MonitorAction
            {
                Identity = r.Identity,
                BrightnessPercent = r.BrightnessCheck.IsChecked == true ? (int)Math.Round(r.BrightnessSlider.Value) : null,
                InputSource = r.InputBox.SelectedItem is ComboBoxItem { Tag: uint v } ? v : null,
            })
            .Where(a => !a.IsEmpty)
            .ToList();
        DialogResult = true;
    }
}
