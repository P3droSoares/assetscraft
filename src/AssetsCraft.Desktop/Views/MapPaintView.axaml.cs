using Avalonia.Controls;

namespace AssetsCraft.Desktop.Views;

public partial class MapPaintView : UserControl
{
    public MapPaintView()
    {
        InitializeComponent();
        // canvas in the middle, palette on the left, layers on the right: each can be moved, floated or hidden
        Dock.Configure("paint", "canvas");
    }
}
