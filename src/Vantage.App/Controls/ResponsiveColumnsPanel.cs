using System.Windows;
using System.Windows.Controls;

namespace Vantage.App.Controls;

/// <summary>
/// Lays its children out in as many columns as fit the width it gets, each at least
/// <see cref="MinColumnWidth"/> wide, and drops each child into the shortest column so cards of
/// different heights pack without gaps. A child marked <see cref="FullWidthProperty"/> spans
/// every column and starts below everything placed before it.
/// </summary>
public sealed class ResponsiveColumnsPanel : Panel
{
    public static readonly DependencyProperty MinColumnWidthProperty = DependencyProperty.Register(
        nameof(MinColumnWidth), typeof(double), typeof(ResponsiveColumnsPanel),
        new FrameworkPropertyMetadata(360.0, FrameworkPropertyMetadataOptions.AffectsMeasure));

    public static readonly DependencyProperty MaxColumnsProperty = DependencyProperty.Register(
        nameof(MaxColumns), typeof(int), typeof(ResponsiveColumnsPanel),
        new FrameworkPropertyMetadata(3, FrameworkPropertyMetadataOptions.AffectsMeasure));

    public static readonly DependencyProperty SpacingProperty = DependencyProperty.Register(
        nameof(Spacing), typeof(double), typeof(ResponsiveColumnsPanel),
        new FrameworkPropertyMetadata(12.0, FrameworkPropertyMetadataOptions.AffectsMeasure));

    public static readonly DependencyProperty MasonryProperty = DependencyProperty.Register(
        nameof(Masonry), typeof(bool), typeof(ResponsiveColumnsPanel),
        new FrameworkPropertyMetadata(true, FrameworkPropertyMetadataOptions.AffectsMeasure));

    public static readonly DependencyProperty FullWidthProperty = DependencyProperty.RegisterAttached(
        "FullWidth", typeof(bool), typeof(ResponsiveColumnsPanel),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsParentMeasure));

    public double MinColumnWidth { get => (double)GetValue(MinColumnWidthProperty); set => SetValue(MinColumnWidthProperty, value); }
    public int MaxColumns { get => (int)GetValue(MaxColumnsProperty); set => SetValue(MaxColumnsProperty, value); }
    public double Spacing { get => (double)GetValue(SpacingProperty); set => SetValue(SpacingProperty, value); }

    /// <summary>True: each child goes into the shortest column. False: children fill rows left to
    /// right and every child in a row gets the row's height, so tiles line up.</summary>
    public bool Masonry { get => (bool)GetValue(MasonryProperty); set => SetValue(MasonryProperty, value); }

    public static bool GetFullWidth(DependencyObject d) => (bool)d.GetValue(FullWidthProperty);
    public static void SetFullWidth(DependencyObject d, bool value) => d.SetValue(FullWidthProperty, value);

    /// <summary>How many columns the last layout used; useful for tests and demos.</summary>
    public int Columns { get; private set; } = 1;

    private Rect[] _slots = [];

    protected override Size MeasureOverride(Size available)
    {
        var width = double.IsInfinity(available.Width) ? MinColumnWidth : available.Width;
        Columns = Math.Clamp((int)((width + Spacing) / (MinColumnWidth + Spacing)), 1, Math.Max(1, MaxColumns));
        var columnWidth = (width - Spacing * (Columns - 1)) / Columns;
        var heights = new double[Columns];
        _slots = new Rect[InternalChildren.Count];
        if (!Masonry)
            return MeasureRows(width, columnWidth);

        for (var i = 0; i < InternalChildren.Count; i++)
        {
            var child = InternalChildren[i];
            if (child.Visibility == Visibility.Collapsed)
            {
                child.Measure(new Size(columnWidth, double.PositiveInfinity));
                continue;
            }
            if (GetFullWidth(child))
            {
                var top = heights.Max();
                child.Measure(new Size(width, double.PositiveInfinity));
                _slots[i] = new Rect(0, top, width, child.DesiredSize.Height);
                Array.Fill(heights, top + child.DesiredSize.Height + Spacing);
            }
            else
            {
                var column = Array.IndexOf(heights, heights.Min());
                child.Measure(new Size(columnWidth, double.PositiveInfinity));
                _slots[i] = new Rect(column * (columnWidth + Spacing), heights[column], columnWidth, child.DesiredSize.Height);
                heights[column] += child.DesiredSize.Height + Spacing;
            }
        }
        return new Size(width, Math.Max(0, heights.Max() - Spacing));
    }

    private Size MeasureRows(double width, double columnWidth)
    {
        double top = 0;
        var row = new List<int>();

        void EndRow()
        {
            if (row.Count == 0)
                return;
            var height = row.Max(i => InternalChildren[i].DesiredSize.Height);
            for (var k = 0; k < row.Count; k++)
                _slots[row[k]] = new Rect(k * (columnWidth + Spacing), top, columnWidth, height);
            top += height + Spacing;
            row.Clear();
        }

        for (var i = 0; i < InternalChildren.Count; i++)
        {
            var child = InternalChildren[i];
            if (child.Visibility == Visibility.Collapsed)
            {
                child.Measure(new Size(columnWidth, double.PositiveInfinity));
                continue;
            }
            if (GetFullWidth(child))
            {
                EndRow();
                child.Measure(new Size(width, double.PositiveInfinity));
                _slots[i] = new Rect(0, top, width, child.DesiredSize.Height);
                top += child.DesiredSize.Height + Spacing;
                continue;
            }
            child.Measure(new Size(columnWidth, double.PositiveInfinity));
            row.Add(i);
            if (row.Count == Columns)
                EndRow();
        }
        EndRow();
        return new Size(width, Math.Max(0, top - Spacing));
    }

    protected override Size ArrangeOverride(Size final)
    {
        for (var i = 0; i < InternalChildren.Count && i < _slots.Length; i++)
            InternalChildren[i].Arrange(_slots[i]);
        return final;
    }
}
