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

    protected override Size MeasureOverride(Size availableSize)
    {
        foreach (var child in Children)
            child.Measure(new Size(availableSize.Width, double.PositiveInfinity));

        var lines = SplitLines(availableSize.Width);
        if (lines.Count == 0) return new Size(0, 0);
        return new Size(lines.Max(line => line.Width), lines.Sum(line => line.Height) + LineSpacing * (lines.Count - 1));
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        double y = 0;
        foreach (var line in SplitLines(finalSize.Width))
        {
            double x = 0;
            foreach (var item in line.Items)
            {
                item.Arrange(new Rect(x, y, item.DesiredSize.Width, line.Height));
                x += item.DesiredSize.Width + Spacing;
            }
            y += line.Height + LineSpacing;
        }
        return finalSize;
    }

    private List<(List<UIElement> Items, double Width, double Height)> SplitLines(double available)
    {
        var lines = new List<(List<UIElement> Items, double Width, double Height)>();
        foreach (var child in Children)
        {
            if (child.Visibility == Visibility.Collapsed) continue;
            var size = child.DesiredSize;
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
