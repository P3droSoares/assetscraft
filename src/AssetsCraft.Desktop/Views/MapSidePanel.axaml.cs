using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;

namespace AssetsCraft.Desktop.Views;

/// <summary>
/// Palette of the map view (tileset and materials; collision; relief) and the layers. Its width (left edge) and the
/// split between palette and layers are dragged, and remembered.
/// </summary>
public partial class MapSidePanel : UserControl
{
    public MapSidePanel() => InitializeComponent();

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        // after the host set its own Width: the size the user chose wins
        if (Appearance.MapPanelWidth > 0) Width = Appearance.MapPanelWidth;
        if (Appearance.MapLayersHeight > 0) LayersBox.Height = Appearance.MapLayersHeight;
    }

    private void OnWidthDrag(object? sender, VectorEventArgs e)
    {
        var now = double.IsNaN(Width) ? Bounds.Width : Width;
        Width = Math.Clamp(now - e.Vector.X, 170, 640);
    }

    private void OnLayersDrag(object? sender, VectorEventArgs e) =>
        LayersBox.Height = Math.Clamp(LayersBox.Height - e.Vector.Y, 60, Math.Max(60, Bounds.Height - 150));

    private void OnDragDone(object? sender, VectorEventArgs e) => Appearance.SetMapPanel(Width, LayersBox.Height);
}
