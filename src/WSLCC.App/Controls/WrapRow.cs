using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;

namespace WSLCC.App.Controls;

/// <summary>A horizontal row that continues on the next line when the window is narrow, instead of cutting its last items.</summary>
public sealed partial class WrapRow : Panel
{
    // A Size keeps its numbers as float: the width this panel asked for can come back a little smaller than the sum of its items.
    private const double RoundingTolerance = 0.01;

    public double Spacing { get; set; }

    public double LineSpacing { get; set; }

    /// <summary>With a value: every item gets the same width, at least this one, and the items of a full line fill it.</summary>
    public double MinItemWidth { get; set; }

    protected override Size MeasureOverride(Size availableSize)
    {
        var width = ItemWidth(availableSize.Width);
        foreach (var child in Children)
            child.Measure(new Size(width, double.PositiveInfinity));

        var lines = SplitLines(availableSize.Width);
        if (lines.Count == 0) return new Size(0, 0);
        return new Size(lines.Max(line => line.Width), lines.Sum(line => line.Height) + LineSpacing * (lines.Count - 1));
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        double y = 0;
        var stretched = MinItemWidth > 0 ? ItemWidth(finalSize.Width) : 0;
        foreach (var line in SplitLines(finalSize.Width))
        {
            double x = 0;
            foreach (var item in line.Items)
            {
                var width = Math.Max(item.DesiredSize.Width, stretched);
                item.Arrange(new Rect(x, y, width, line.Height));
                x += width + Spacing;
            }
            y += line.Height + LineSpacing;
        }
        return finalSize;
    }

    private double ItemWidth(double available)
    {
        if (MinItemWidth <= 0 || !double.IsFinite(available)) return available;
        var perLine = Math.Max(1, Math.Floor((available + Spacing) / (MinItemWidth + Spacing)));
        return (available - Spacing * (perLine - 1)) / perLine;
    }

    private List<(List<UIElement> Items, double Width, double Height)> SplitLines(double available)
    {
        var lines = new List<(List<UIElement> Items, double Width, double Height)>();
        foreach (var child in Children)
        {
            if (child.Visibility == Visibility.Collapsed) continue;
            var size = child.DesiredSize;
            if (MinItemWidth > 0 && double.IsFinite(available)) size.Width = ItemWidth(available);
            if (lines.Count > 0 && lines[^1].Width + Spacing + size.Width <= available + RoundingTolerance)
            {
                var last = lines[^1];
                last.Items.Add(child);
                lines[^1] = (last.Items, last.Width + Spacing + size.Width, Math.Max(last.Height, size.Height));
            }
            else
            {
                lines.Add(([child], size.Width, size.Height));
            }
        }
        return lines;
    }
}
