using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Media;
using AssetsCraft.Core.Maps;

namespace AssetsCraft.Desktop.Views;

/// <summary>
/// The tileset palette as big squares, a fixed number per row (the panel's width decides their size), showing only
/// <see cref="Tiles"/> (the search). A click picks the tile (it becomes the stamp, through <see cref="SelectionRect"/>
/// in the atlas' columns and rows, like <see cref="TilesetCanvas"/>); hovering shows where the map uses it. Every tile is
/// drawn as it is (used or not). Height grows with the list, so it sits in a ScrollViewer.
/// </summary>
public sealed class TileGrid : Control
{
    public static readonly StyledProperty<MapDocument?> DocumentProperty =
        AvaloniaProperty.Register<TileGrid, MapDocument?>(nameof(Document));
    public static readonly StyledProperty<IReadOnlyList<int>?> TilesProperty =
        AvaloniaProperty.Register<TileGrid, IReadOnlyList<int>?>(nameof(Tiles));
    public static readonly StyledProperty<int> ColumnsProperty =
        AvaloniaProperty.Register<TileGrid, int>(nameof(Columns), 6);
    public static readonly StyledProperty<int> HoverTileProperty =
        AvaloniaProperty.Register<TileGrid, int>(nameof(HoverTile), -1, defaultBindingMode: BindingMode.TwoWay);
    public static readonly StyledProperty<MapArea?> SelectionRectProperty =
        AvaloniaProperty.Register<TileGrid, MapArea?>(nameof(SelectionRect), defaultBindingMode: BindingMode.TwoWay);
    public static readonly StyledProperty<string?> BackdropProperty =
        AvaloniaProperty.Register<TileGrid, string?>(nameof(Backdrop));

    public MapDocument? Document { get => GetValue(DocumentProperty); set => SetValue(DocumentProperty, value); }
    /// <summary>The tiles shown, in order (null = every tile of the tileset).</summary>
    public IReadOnlyList<int>? Tiles { get => GetValue(TilesProperty); set => SetValue(TilesProperty, value); }
    public int Columns { get => GetValue(ColumnsProperty); set => SetValue(ColumnsProperty, value); }
    public int HoverTile { get => GetValue(HoverTileProperty); set => SetValue(HoverTileProperty, value); }
    /// <summary>The tiles in hand, as an area of the atlas (one tile picked here = a 1×1 area).</summary>
    public MapArea? SelectionRect { get => GetValue(SelectionRectProperty); set => SetValue(SelectionRectProperty, value); }
    public string? Backdrop { get => GetValue(BackdropProperty); set => SetValue(BackdropProperty, value); }

    private readonly BitmapCache _bitmaps = new();
    private const double Gap = 3;

    static TileGrid()
    {
        AffectsRender<TileGrid>(DocumentProperty, TilesProperty, ColumnsProperty, HoverTileProperty, SelectionRectProperty, BackdropProperty);
        AffectsMeasure<TileGrid>(DocumentProperty, TilesProperty, ColumnsProperty);
    }

    public TileGrid() => Cursor = new Cursor(StandardCursorType.Hand);

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == DocumentProperty)
        {
            _bitmaps.Retain(Document is { } d ? [d.TilesetPath] : []);
        }
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        _bitmaps.Dispose();
    }

    private int Count => Tiles?.Count ?? Document?.TileCount ?? 0;
    private int TileAtIndex(int i) => Tiles is { } t ? t[i] : i;
    private int Cols => Math.Max(1, Columns);

    /// <summary>Side of one square: the width split in <see cref="Columns"/>.</summary>
    private double Cell(double width) => Math.Max(16, Math.Floor((width - Gap) / Cols));

    protected override Size MeasureOverride(Size availableSize)
    {
        var width = double.IsInfinity(availableSize.Width) ? Cols * 40 + Gap : availableSize.Width;
        var rows = (int)Math.Ceiling(Count / (double)Cols);
        return new Size(width, rows * Cell(width) + Gap);
    }

    public override void Render(DrawingContext context)
    {
        if (Document is not { } d || _bitmaps.Get(d.TilesetPath) is not { } bmp || d.TilesetColumns <= 0) return;
        var cell = Cell(Bounds.Width);
        var inner = cell - Gap;
        var scale = Math.Min(inner / d.TileWidth, inner / d.TileHeight);
        if (scale >= 2) scale = Math.Floor(scale);
        double w = d.TileWidth * scale, h = d.TileHeight * scale;
        var sel = SelectionRect;
        for (var i = 0; i < Count; i++)
        {
            var t = TileAtIndex(i);
            if (t < 0 || t >= d.TileCount) continue;
            var box = new Rect(Gap + i % Cols * cell, Gap + i / Cols * cell, inner, inner);
            CanvasPaint.Backdrop(context, box, Backdrop);
            var (ox, oy) = d.TileOrigin(t);
            var dest = new Rect(box.X + Math.Round((inner - w) / 2), box.Y + Math.Round((inner - h) / 2), w, h);
            using (CanvasPaint.Pixelated(context))
                context.DrawImage(bmp, new Rect(ox, oy, d.TileWidth, d.TileHeight), dest);
            int col = t % d.TilesetColumns, row = t / d.TilesetColumns;
            if (sel is { } a && col >= a.X && col < a.X + a.W && row >= a.Y && row < a.Y + a.H)
                context.DrawRectangle(null, CanvasPaint.SelectionPen, box.Inflate(0.5));
            else if (t == HoverTile)
                context.DrawRectangle(null, CanvasPaint.HoverPen, box.Inflate(0.5));
        }
    }

    private int TileAt(Point p)
    {
        if (Document is null) return -1;
        var cell = Cell(Bounds.Width);
        var col = (int)Math.Floor((p.X - Gap / 2) / cell);
        var row = (int)Math.Floor((p.Y - Gap / 2) / cell);
        if (col < 0 || col >= Cols || row < 0) return -1;
        var i = row * Cols + col;
        return i < Count ? TileAtIndex(i) : -1;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var t = TileAt(e.GetPosition(this));
        if (t != HoverTile) HoverTile = t;
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        HoverTile = -1;
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed || Document is not { TilesetColumns: > 0 } d) return;
        var t = TileAt(e.GetPosition(this));
        if (t < 0) return;
        // set again even when it is the same tile: the stamp may have changed since (capture, a material)
        SetCurrentValue(SelectionRectProperty, null);
        SetCurrentValue(SelectionRectProperty, new MapArea(t % d.TilesetColumns, t / d.TilesetColumns, 1, 1));
        e.Handled = true;
    }
}
