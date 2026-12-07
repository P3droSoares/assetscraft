using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Media;
using AssetsCraft.Core.Maps;

namespace AssetsCraft.Desktop.Views;

/// <summary>
/// Every tile of the map's tileset in a grid, as wide as the panel (integer zoom). Tiles the map does not use are
/// dimmed; hovering/clicking picks a tile (the map highlights where it is used). Height grows with the tileset, so it
/// sits in a ScrollViewer.
/// </summary>
public sealed class TilesetCanvas : Control
{
    public static readonly StyledProperty<MapDocument?> DocumentProperty =
        AvaloniaProperty.Register<TilesetCanvas, MapDocument?>(nameof(Document));
    public static readonly StyledProperty<int> SelectedTileProperty =
        AvaloniaProperty.Register<TilesetCanvas, int>(nameof(SelectedTile), -1, defaultBindingMode: BindingMode.TwoWay);
    public static readonly StyledProperty<int> HoverTileProperty =
        AvaloniaProperty.Register<TilesetCanvas, int>(nameof(HoverTile), -1, defaultBindingMode: BindingMode.TwoWay);
    public static readonly StyledProperty<string?> BackdropProperty =
        AvaloniaProperty.Register<TilesetCanvas, string?>(nameof(Backdrop));

    public MapDocument? Document { get => GetValue(DocumentProperty); set => SetValue(DocumentProperty, value); }
    public int SelectedTile { get => GetValue(SelectedTileProperty); set => SetValue(SelectedTileProperty, value); }
    public int HoverTile { get => GetValue(HoverTileProperty); set => SetValue(HoverTileProperty, value); }
    public string? Backdrop { get => GetValue(BackdropProperty); set => SetValue(BackdropProperty, value); }

    private readonly BitmapCache _bitmaps = new();
    private HashSet<int> _used = [];

    static TilesetCanvas()
    {
        AffectsRender<TilesetCanvas>(DocumentProperty, SelectedTileProperty, HoverTileProperty, BackdropProperty);
        AffectsMeasure<TilesetCanvas>(DocumentProperty);
    }

    public TilesetCanvas() => Cursor = new Cursor(StandardCursorType.Hand);

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == DocumentProperty)
        {
            _used = Document?.Layers.SelectMany(l => l.Data).Where(t => t >= 0).ToHashSet() ?? [];
            _bitmaps.Retain(Document is { } d ? [d.TilesetPath] : []);
        }
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        _bitmaps.Dispose();
    }

    private int Columns => Document is { TilesetColumns: > 0 } d ? d.TilesetColumns : 1;
    private int Rows => Document is { } d ? (int)Math.Ceiling(d.TileCount / (double)Columns) : 0;

    private int ZoomFor(double width) =>
        Document is { TileWidth: > 0 } d ? (int)Math.Clamp(Math.Floor((width - 2) / (Columns * d.TileWidth)), 1, 8) : 1;

    protected override Size MeasureOverride(Size availableSize)
    {
        if (Document is not { } d) return new Size(0, 0);
        var width = double.IsInfinity(availableSize.Width) ? Columns * d.TileWidth * 4 : availableSize.Width;
        var zoom = ZoomFor(width);
        return new Size(width, Rows * d.TileHeight * zoom + 2);
    }

    public override void Render(DrawingContext context)
    {
        var bounds = new Rect(Bounds.Size);
        if (Document is not { } d || _bitmaps.Get(d.TilesetPath) is not { } bmp) return;
        var zoom = ZoomFor(bounds.Width);
        double tw = d.TileWidth * zoom, th = d.TileHeight * zoom;
        var area = new Rect(0, 0, Math.Min(bmp.PixelSize.Width * zoom, Columns * tw), Math.Min(bmp.PixelSize.Height * zoom, Rows * th));
        using (context.PushClip(area)) CanvasPaint.Backdrop(context, area, Backdrop);
        using (CanvasPaint.Pixelated(context))
            context.DrawImage(bmp, new Rect(0, 0, bmp.PixelSize.Width, bmp.PixelSize.Height),
                new Rect(0, 0, bmp.PixelSize.Width * zoom, bmp.PixelSize.Height * zoom));

        for (var i = 0; i < d.TileCount; i++)
        {
            var r = new Rect(i % Columns * tw, i / Columns * th, tw, th);
            if (!_used.Contains(i)) context.FillRectangle(CanvasPaint.Dim, r);
            if (tw >= 12) context.DrawRectangle(null, CanvasPaint.GridPen, r.Deflate(0.5));
        }
        if (HoverTile >= 0 && HoverTile < d.TileCount)
            context.DrawRectangle(null, CanvasPaint.HoverPen, new Rect(HoverTile % Columns * tw, HoverTile / Columns * th, tw, th).Deflate(0.5));
        if (SelectedTile >= 0 && SelectedTile < d.TileCount)
            context.DrawRectangle(null, CanvasPaint.SelectionPen, new Rect(SelectedTile % Columns * tw, SelectedTile / Columns * th, tw, th).Deflate(1));
    }

    private int TileAt(Point p)
    {
        if (Document is not { } d) return -1;
        var zoom = ZoomFor(Bounds.Width);
        var col = (int)Math.Floor(p.X / (d.TileWidth * zoom));
        var row = (int)Math.Floor(p.Y / (d.TileHeight * zoom));
        if (col < 0 || col >= Columns || row < 0) return -1;
        var i = row * Columns + col;
        return i < d.TileCount ? i : -1;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        HoverTile = TileAt(e.GetPosition(this));
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        HoverTile = -1;
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        var t = TileAt(e.GetPosition(this));
        if (t >= 0) SelectedTile = t;
        e.Handled = true;
    }
}

/// <summary>One tile up close, next to a 3×3 repetition of it to check that its edges tile without seams.</summary>
public sealed class TileCanvas : Control
{
    public static readonly StyledProperty<MapDocument?> DocumentProperty =
        AvaloniaProperty.Register<TileCanvas, MapDocument?>(nameof(Document));
    public static readonly StyledProperty<int> TileProperty =
        AvaloniaProperty.Register<TileCanvas, int>(nameof(Tile), -1);
    public static readonly StyledProperty<string?> BackdropProperty =
        AvaloniaProperty.Register<TileCanvas, string?>(nameof(Backdrop));
    public static readonly StyledProperty<bool> ShowGridProperty =
        AvaloniaProperty.Register<TileCanvas, bool>(nameof(ShowGrid), true);

    public MapDocument? Document { get => GetValue(DocumentProperty); set => SetValue(DocumentProperty, value); }
    public int Tile { get => GetValue(TileProperty); set => SetValue(TileProperty, value); }
    public string? Backdrop { get => GetValue(BackdropProperty); set => SetValue(BackdropProperty, value); }
    public bool ShowGrid { get => GetValue(ShowGridProperty); set => SetValue(ShowGridProperty, value); }

    private readonly BitmapCache _bitmaps = new();
    private static readonly IPen PixelPen = new Pen(new SolidColorBrush(Color.FromArgb(0x26, 0xff, 0xff, 0xff)), 1);
    private static readonly IPen SeamPen = new Pen(new SolidColorBrush(Color.FromArgb(0x50, 0xff, 0x2d, 0xb4)), 1);

    static TileCanvas()
    {
        AffectsRender<TileCanvas>(DocumentProperty, TileProperty, BackdropProperty, ShowGridProperty);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        _bitmaps.Dispose();
    }

    public override void Render(DrawingContext context)
    {
        var bounds = new Rect(Bounds.Size);
        CanvasPaint.Backdrop(context, bounds, Backdrop);
        if (Document is not { } d || Tile < 0 || Tile >= d.TileCount || _bitmaps.Get(d.TilesetPath) is not { } bmp) return;
        var (ox, oy) = d.TileOrigin(Tile);
        var src = new Rect(ox, oy, d.TileWidth, d.TileHeight);
        const double gap = 24;
        // big tile on the left, 3×3 on the right, same zoom for both: 4 tiles wide in total
        var zoom = Math.Max(1, Math.Floor(Math.Min((bounds.Width - gap - 24) / (4 * d.TileWidth), (bounds.Height - 24) / (3 * d.TileHeight))));
        double tw = d.TileWidth * zoom, th = d.TileHeight * zoom;
        var totalW = tw + gap + 3 * tw;
        var left = Math.Round((bounds.Width - totalW) / 2);
        var top = Math.Round((bounds.Height - 3 * th) / 2);
        var single = new Rect(left, top + th, tw, th);
        using (CanvasPaint.Pixelated(context))
        {
            context.DrawImage(bmp, src, single);
            for (var y = 0; y < 3; y++)
                for (var x = 0; x < 3; x++)
                    context.DrawImage(bmp, src, new Rect(left + tw + gap + x * tw, top + y * th, tw, th));
        }
        if (ShowGrid && zoom >= 6)
        {
            for (var x = 1; x < d.TileWidth; x++)
                context.DrawLine(PixelPen, new Point(single.X + x * zoom + 0.5, single.Y), new Point(single.X + x * zoom + 0.5, single.Bottom));
            for (var y = 1; y < d.TileHeight; y++)
                context.DrawLine(PixelPen, new Point(single.X, single.Y + y * zoom + 0.5), new Point(single.Right, single.Y + y * zoom + 0.5));
        }
        context.DrawRectangle(null, CanvasPaint.HoverPen, single.Inflate(1));
        if (ShowGrid)
        {
            var gx = left + tw + gap;
            for (var k = 1; k < 3; k++)
            {
                context.DrawLine(SeamPen, new Point(gx + k * tw + 0.5, top), new Point(gx + k * tw + 0.5, top + 3 * th));
                context.DrawLine(SeamPen, new Point(gx, top + k * th + 0.5), new Point(gx + 3 * tw, top + k * th + 0.5));
            }
        }
    }
}
