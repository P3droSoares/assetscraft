using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using AssetsCraft.Core.Maps;

namespace AssetsCraft.Desktop.Views;

/// <summary>One tile of a map's tileset, scaled to fit (palette swatches). Empty tile = a dashed box.</summary>
public sealed class TileThumb : Control
{
    // every swatch reads the same tileset PNG: one shared cache
    private static readonly BitmapCache Shared = new();

    public static readonly StyledProperty<MapDocument?> DocumentProperty =
        AvaloniaProperty.Register<TileThumb, MapDocument?>(nameof(Document));
    public static readonly StyledProperty<int> TileProperty =
        AvaloniaProperty.Register<TileThumb, int>(nameof(Tile), -1);

    public MapDocument? Document { get => GetValue(DocumentProperty); set => SetValue(DocumentProperty, value); }
    public int Tile { get => GetValue(TileProperty); set => SetValue(TileProperty, value); }

    static TileThumb() => AffectsRender<TileThumb>(DocumentProperty, TileProperty);

    public override void Render(DrawingContext context)
    {
        var bounds = new Rect(Bounds.Size);
        if (Document is not { } d || Tile < 0 || Tile >= d.TileCount || Shared.Get(d.TilesetPath) is not { } bmp)
        {
            context.DrawRectangle(null, CanvasPaint.RemovePen, bounds.Deflate(2));
            return;
        }
        var (ox, oy) = d.TileOrigin(Tile);
        var zoom = Math.Max(1, Math.Floor(Math.Min(bounds.Width / d.TileWidth, bounds.Height / d.TileHeight)));
        double w = d.TileWidth * zoom, h = d.TileHeight * zoom;
        using (CanvasPaint.Pixelated(context))
            context.DrawImage(bmp, new Rect(ox, oy, d.TileWidth, d.TileHeight),
                new Rect(Math.Round((bounds.Width - w) / 2), Math.Round((bounds.Height - h) / 2), w, h));
    }
}
