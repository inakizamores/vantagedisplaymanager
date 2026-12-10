using System.Windows;
using Vantage.App.ViewModels;

namespace Vantage.App;

/// <summary>The tray menu's brightness section (issue #18), below the profiles.</summary>
public static class TrayBrightnessMenu
{
    private const string BrightnessTag = "brightness";

    /// <summary>
    /// A brightness slider per display, below the profiles (issue #18). Built from bindings, so
    /// values and availability update while the menu is open; rebuilt only when the set of
    /// displays changes, which keeps a drag in progress from being torn down.
    /// </summary>
    public static void Refresh(System.Windows.Controls.ContextMenu menu, MainViewModel viewModel)
    {
        var displays = viewModel.Displays.Where(d => !d.IsAudioOnly).ToList();
        var existing = menu.Items.OfType<System.Windows.FrameworkElement>()
            .Where(i => Equals(i.Tag, BrightnessTag)).ToList();
        var shown = existing.OfType<System.Windows.Controls.MenuItem>()
            .Select(i => i.DataContext).OfType<DisplayItemViewModel>().ToList();
        if (shown.SequenceEqual(displays))
            return;

        foreach (var item in existing)
            menu.Items.Remove(item);

        var separators = menu.Items.OfType<System.Windows.Controls.Separator>().ToList();
        var insertAt = menu.Items.IndexOf(separators[^1]) + 1;
        var sectionVisible = new System.Windows.Data.Binding(nameof(viewModel.HasBrightnessControls))
        {
            Source = viewModel,
            Converter = new System.Windows.Controls.BooleanToVisibilityConverter(),
        };

        var title = new System.Windows.Controls.MenuItem { Header = "Brightness", IsEnabled = false, Tag = BrightnessTag };
        title.SetBinding(UIElement.VisibilityProperty, sectionVisible);
        menu.Items.Insert(insertAt++, title);

        foreach (var display in displays)
        {
            var name = new System.Windows.Controls.TextBlock { TextTrimming = TextTrimming.CharacterEllipsis };
            name.SetBinding(System.Windows.Controls.TextBlock.TextProperty, nameof(display.Name));
            // In HDR the slider is Windows' SDR content brightness, not the monitor's: say so on screen.
            var kind = new System.Windows.Controls.TextBlock
            {
                Text = "SDR content (HDR is on)",
                FontSize = 11,
                Opacity = 0.7,
            };
            kind.SetBinding(UIElement.VisibilityProperty, new System.Windows.Data.Binding(nameof(display.IsSdrContentBrightness))
            {
                Converter = new System.Windows.Controls.BooleanToVisibilityConverter(),
            });
            var label = new System.Windows.Controls.StackPanel { Width = 150, VerticalAlignment = VerticalAlignment.Center };
            label.Children.Add(name);
            label.Children.Add(kind);

            var slider = new System.Windows.Controls.Slider
            {
                Width = 150,
                Minimum = 0,
                Maximum = 100,
                SmallChange = 1,
                LargeChange = 10,
                IsSnapToTickEnabled = true,
                TickFrequency = 1,
                Margin = new Thickness(8, 0, 8, 0),
                VerticalAlignment = VerticalAlignment.Center,
            };
            System.Windows.Automation.AutomationProperties.SetName(slider, $"Brightness of {display.Name}");
            slider.SetBinding(System.Windows.Controls.Primitives.RangeBase.ValueProperty,
                new System.Windows.Data.Binding(nameof(display.Brightness)) { Mode = System.Windows.Data.BindingMode.TwoWay });
            slider.PreviewMouseWheel += BrightnessWheel.Handle;

            var percent = new System.Windows.Controls.TextBlock
            {
                Width = 36,
                TextAlignment = TextAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center,
            };
            percent.SetBinding(System.Windows.Controls.TextBlock.TextProperty,
                new System.Windows.Data.Binding(nameof(display.Brightness)) { StringFormat = "{0}%" });

            var row = new System.Windows.Controls.StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal };
            row.Children.Add(label);
            row.Children.Add(slider);
            row.Children.Add(percent);

            var item = new System.Windows.Controls.MenuItem
            {
                Header = row,
                DataContext = display,
                StaysOpenOnClick = true,
                Tag = BrightnessTag,
            };
            item.SetBinding(UIElement.VisibilityProperty, new System.Windows.Data.Binding(nameof(display.BrightnessAvailable))
            {
                Converter = new System.Windows.Controls.BooleanToVisibilityConverter(),
            });
            item.SetBinding(FrameworkElement.ToolTipProperty, nameof(display.BrightnessTooltip));
            menu.Items.Insert(insertAt++, item);
        }

        var end = new System.Windows.Controls.Separator { Tag = BrightnessTag };
        end.SetBinding(UIElement.VisibilityProperty, sectionVisible);
        menu.Items.Insert(insertAt, end);
    }
}
