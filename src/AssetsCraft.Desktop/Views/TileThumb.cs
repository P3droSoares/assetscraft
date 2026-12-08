using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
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

/// <summary>
/// A swatch of the map palette: the tile the brush draws, or, for an asset with no tile of its own (tree, house,
/// lamp…), a crop of the map render where it is used. Nothing to show = a dashed box.
/// </summary>
public sealed class BrushThumb : Control
{
    private static readonly BitmapCache Shared = new();

    public static readonly StyledProperty<ViewModels.PaintBrushItem?> BrushProperty =
        AvaloniaProperty.Register<BrushThumb, ViewModels.PaintBrushItem?>(nameof(Brush));

    public ViewModels.PaintBrushItem? Brush { get => GetValue(BrushProperty); set => SetValue(BrushProperty, value); }

    static BrushThumb() => AffectsRender<BrushThumb>(BrushProperty);

    public override void Render(DrawingContext context)
    {
        var bounds = new Rect(Bounds.Size);
        if (Brush is not { } b) return;
        var d = b.Document;
        Bitmap? bmp;
        Rect src;
        if (b.SampleTile >= 0 && b.SampleTile < d.TileCount && Shared.Get(d.TilesetPath) is { } tiles)
        {
            var (ox, oy) = d.TileOrigin(b.SampleTile);
            (bmp, src) = (tiles, new Rect(ox, oy, d.TileWidth, d.TileHeight));
        }
        else if (b.CropPath is { } path && Shared.Get(path) is { } layer && b.CropRect.Width > 0)
            (bmp, src) = (layer, new Rect(b.CropRect.X, b.CropRect.Y, b.CropRect.Width, b.CropRect.Height));
        else
        {
            context.DrawRectangle(null, CanvasPaint.RemovePen, bounds.Deflate(3));
            return;
        }
        var scale = Math.Min(bounds.Width / src.Width, bounds.Height / src.Height);
        if (scale >= 1) scale = Math.Floor(scale);
        double w = src.Width * scale, h = src.Height * scale;
        using (CanvasPaint.Pixelated(context))
            context.DrawImage(bmp, src, new Rect(Math.Round((bounds.Width - w) / 2), Math.Round((bounds.Height - h) / 2), w, h));
    }
}
