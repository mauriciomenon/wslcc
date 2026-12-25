using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;

namespace WSLCC.App.Controls;

/// <summary>
/// The top of a page: the first child (title) at the left and the second (buttons) at the right, both at the top, so the
/// buttons are at the same height in every page. In a narrow window all the buttons go below the title together.
/// </summary>
public sealed partial class HeaderRow : Panel
{
    private const double Gap = 16;

    // With less than this beside the buttons, the title or its subtitle would break into too many lines.
    private const double MinTitleWidth = 160;

    protected override Size MeasureOverride(Size availableSize)
    {
        var (title, buttons) = (Children[0], Children[1]);
        buttons.Measure(new Size(availableSize.Width, double.PositiveInfinity));
        var beside = FitsBeside(availableSize.Width);
        title.Measure(new Size(beside ? availableSize.Width - Gap - buttons.DesiredSize.Width : availableSize.Width, double.PositiveInfinity));
        return new Size(
            double.IsFinite(availableSize.Width) ? availableSize.Width : title.DesiredSize.Width + Gap + buttons.DesiredSize.Width,
            beside
                ? Math.Max(title.DesiredSize.Height, buttons.DesiredSize.Height)
                : title.DesiredSize.Height + Gap + buttons.DesiredSize.Height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var (title, buttons) = (Children[0], Children[1]);
        var size = buttons.DesiredSize;
        if (FitsBeside(finalSize.Width))
        {
            title.Arrange(new Rect(0, 0, finalSize.Width - Gap - size.Width, title.DesiredSize.Height));
            buttons.Arrange(new Rect(finalSize.Width - size.Width, 0, size.Width, size.Height));
        }
        else
        {
            title.Arrange(new Rect(0, 0, finalSize.Width, title.DesiredSize.Height));
            buttons.Arrange(new Rect(0, title.DesiredSize.Height + Gap, finalSize.Width, size.Height));
        }
        return finalSize;
    }

    private bool FitsBeside(double width) => width - Gap - Children[1].DesiredSize.Width >= MinTitleWidth;
}
