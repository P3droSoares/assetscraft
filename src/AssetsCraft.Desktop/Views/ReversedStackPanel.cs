using Avalonia;
using Avalonia.Controls;

namespace AssetsCraft.Desktop.Views;

/// <summary>Vertical stack drawn last child first (layer lists: the top layer on top, like Tiled/Photoshop).</summary>
public sealed class ReversedStackPanel : Panel
{
    protected override Size MeasureOverride(Size availableSize)
    {
        double w = 0, h = 0;
        foreach (var child in Children)
        {
            child.Measure(new Size(availableSize.Width, double.PositiveInfinity));
            w = Math.Max(w, child.DesiredSize.Width);
            h += child.DesiredSize.Height;
        }
        return new Size(w, h);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        double y = 0;
        for (var i = Children.Count - 1; i >= 0; i--)
        {
            var child = Children[i];
            child.Arrange(new Rect(0, y, finalSize.Width, child.DesiredSize.Height));
            y += child.DesiredSize.Height;
        }
        return finalSize;
    }
}
