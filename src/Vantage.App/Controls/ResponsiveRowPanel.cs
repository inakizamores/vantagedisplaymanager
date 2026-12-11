using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace Vantage.App.Controls;

/// <summary>
/// A card row of two parts: the first (a name, a description) takes what's left of the width,
/// the second (buttons, a slider) keeps its natural width on the right. When that would leave
/// the first part narrower than <see cref="PrimaryMinWidth"/>, the second part moves under the
/// first instead, at full width, so nothing gets squeezed into a sliver. Rows that share a
/// <see cref="Group"/> switch together, so a list doesn't end up half stacked.
/// </summary>
public sealed class ResponsiveRowPanel : Panel
{
    public static readonly DependencyProperty PrimaryMinWidthProperty = DependencyProperty.Register(
        nameof(PrimaryMinWidth), typeof(double), typeof(ResponsiveRowPanel),
        new FrameworkPropertyMetadata(220.0, FrameworkPropertyMetadataOptions.AffectsMeasure));

    public static readonly DependencyProperty SpacingProperty = DependencyProperty.Register(
        nameof(Spacing), typeof(double), typeof(ResponsiveRowPanel),
        new FrameworkPropertyMetadata(12.0, FrameworkPropertyMetadataOptions.AffectsMeasure));

    public static readonly DependencyProperty StackedSpacingProperty = DependencyProperty.Register(
        nameof(StackedSpacing), typeof(double), typeof(ResponsiveRowPanel),
        new FrameworkPropertyMetadata(10.0, FrameworkPropertyMetadataOptions.AffectsMeasure));

    public static readonly DependencyProperty GroupProperty = DependencyProperty.Register(
        nameof(Group), typeof(string), typeof(ResponsiveRowPanel),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsMeasure));

    public double PrimaryMinWidth { get => (double)GetValue(PrimaryMinWidthProperty); set => SetValue(PrimaryMinWidthProperty, value); }
    public double Spacing { get => (double)GetValue(SpacingProperty); set => SetValue(SpacingProperty, value); }
    public double StackedSpacing { get => (double)GetValue(StackedSpacingProperty); set => SetValue(StackedSpacingProperty, value); }
    public string? Group { get => (string?)GetValue(GroupProperty); set => SetValue(GroupProperty, value); }

    /// <summary>True when the second part sits under the first.</summary>
    public bool IsStacked { get; private set; }

    // The width each row of a group needs to stay side by side; the widest one decides for all.
    private static readonly Dictionary<string, Dictionary<ResponsiveRowPanel, double>> Groups = [];
    private double _needed;

    public ResponsiveRowPanel()
    {
        Unloaded += (_, _) => Leave();
    }

    private void Leave()
    {
        if (Group is { } g && Groups.TryGetValue(g, out var rows) && rows.Remove(this))
            RefreshGroup(g);
    }

    private double GroupNeeded(double own)
    {
        if (Group is not { } g)
            return own;
        if (!Groups.TryGetValue(g, out var rows))
            Groups[g] = rows = [];
        var before = rows.Count == 0 ? 0 : rows.Values.Max();
        rows[this] = own;
        var after = rows.Values.Max();
        if (Math.Abs(after - before) > 0.5)
            RefreshGroup(g);
        return after;
    }

    private void RefreshGroup(string g)
    {
        if (!Groups.TryGetValue(g, out var rows))
            return;
        foreach (var row in rows.Keys.ToArray())
            if (row != this)
                row.Dispatcher.BeginInvoke(DispatcherPriority.Render, row.InvalidateMeasure);
    }

    protected override Size MeasureOverride(Size available)
    {
        var primary = InternalChildren.Count > 0 ? InternalChildren[0] : null;
        var secondary = InternalChildren.Count > 1 ? InternalChildren[1] : null;
        if (primary is null)
            return default;
        if (secondary is null || secondary.Visibility == Visibility.Collapsed)
        {
            IsStacked = false;
            primary.Measure(available);
            secondary?.Measure(available);
            return primary.DesiredSize;
        }

        secondary.Measure(new Size(double.PositiveInfinity, available.Height));
        var secondaryWidth = secondary.DesiredSize.Width;
        _needed = PrimaryMinWidth + Spacing + secondaryWidth;
        var needed = GroupNeeded(_needed);

        if (double.IsInfinity(available.Width) || available.Width >= needed)
        {
            IsStacked = false;
            var primaryWidth = double.IsInfinity(available.Width)
                ? double.PositiveInfinity
                : available.Width - Spacing - secondaryWidth;
            primary.Measure(new Size(primaryWidth, available.Height));
            var width = double.IsInfinity(available.Width)
                ? primary.DesiredSize.Width + Spacing + secondaryWidth
                : available.Width;
            return new Size(width, Math.Max(primary.DesiredSize.Height, secondary.DesiredSize.Height));
        }

        IsStacked = true;
        primary.Measure(new Size(available.Width, available.Height));
        secondary.Measure(new Size(available.Width, double.PositiveInfinity));
        return new Size(available.Width, primary.DesiredSize.Height + StackedSpacing + secondary.DesiredSize.Height);
    }

    protected override Size ArrangeOverride(Size final)
    {
        var primary = InternalChildren.Count > 0 ? InternalChildren[0] : null;
        var secondary = InternalChildren.Count > 1 ? InternalChildren[1] : null;
        if (primary is null)
            return final;
        if (secondary is null || secondary.Visibility == Visibility.Collapsed)
        {
            primary.Arrange(new Rect(final));
            return final;
        }
        if (IsStacked)
        {
            var top = primary.DesiredSize.Height;
            primary.Arrange(new Rect(0, 0, final.Width, top));
            secondary.Arrange(new Rect(0, top + StackedSpacing, final.Width, Math.Max(0, final.Height - top - StackedSpacing)));
        }
        else
        {
            var secondaryWidth = Math.Min(secondary.DesiredSize.Width, final.Width);
            primary.Arrange(new Rect(0, 0, Math.Max(0, final.Width - Spacing - secondaryWidth), final.Height));
            secondary.Arrange(new Rect(final.Width - secondaryWidth, 0, secondaryWidth, final.Height));
        }
        return final;
    }
}
