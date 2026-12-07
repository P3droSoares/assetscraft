using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using AssetsCraft.Core.Maps;
using AssetsCraft.Desktop.ViewModels;

namespace AssetsCraft.Desktop.Views;

/// <summary>PNG files loaded once per path and timestamp (a new render of the same name gets reloaded).</summary>
internal sealed class BitmapCache : IDisposable
{
    private readonly Dictionary<string, (Bitmap Bitmap, DateTime Stamp)> _items = [];
    private readonly Dictionary<string, long> _checked = [];   // when the file was last looked at (ms ticks)

    public Bitmap? Get(string? path)
    {
        if (path is null) return null;
        // Render runs every frame while panning: look at the disk at most once a second per file
        var now = Environment.TickCount64;
        if (_items.TryGetValue(path, out var hit) && _checked.TryGetValue(path, out var at) && now - at < 1000) return hit.Bitmap;
        _checked[path] = now;
        if (!File.Exists(path)) return null;
        var stamp = File.GetLastWriteTimeUtc(path);
        if (hit.Bitmap is not null && hit.Stamp == stamp) return hit.Bitmap;
        try
        {
            using var ms = new MemoryStream(File.ReadAllBytes(path));
            var bmp = new Bitmap(ms);
            if (_items.TryGetValue(path, out var old)) old.Bitmap.Dispose();
            _items[path] = (bmp, stamp);
            return bmp;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Drops every bitmap not in <paramref name="keep"/>.</summary>
    public void Retain(IEnumerable<string> keep)
    {
        var set = keep.ToHashSet();
        foreach (var k in _items.Keys.Where(k => !set.Contains(k)).ToList())
        {
            _items[k].Bitmap.Dispose();
            _items.Remove(k);
            _checked.Remove(k);
        }
    }

    public void Dispose() => Retain([]);
}

internal static class CanvasPaint
{
    // transparency checker follows the theme: light greys in light mode, charcoal greys in dark mode
    private static readonly IBrush DarkL = new SolidColorBrush(Color.FromRgb(0xe8, 0xe8, 0xed));
    private static readonly IBrush LightL = new SolidColorBrush(Color.FromRgb(0xf5, 0xf5, 0xf7));
    private static readonly IBrush DarkD = new SolidColorBrush(Color.FromRgb(0x1c, 0x1c, 0x1e));
    private static readonly IBrush LightD = new SolidColorBrush(Color.FromRgb(0x26, 0x26, 0x28));
    public static IBrush Dark => AssetsCraft.Desktop.Appearance.IsDark ? DarkD : DarkL;
    public static IBrush Light => AssetsCraft.Desktop.Appearance.IsDark ? LightD : LightL;
    public static readonly IPen GridPen = new Pen(new SolidColorBrush(Color.FromArgb(0x38, 0xff, 0xff, 0xff)), 1);
    public static readonly IPen SelectionPen = new Pen(new SolidColorBrush(Color.FromRgb(0x00, 0x71, 0xe3)), 2);
    public static readonly IBrush SelectionFill = new SolidColorBrush(Color.FromArgb(0x30, 0x00, 0x71, 0xe3));
    public static readonly IPen RemovePen = new Pen(new SolidColorBrush(Color.FromRgb(0xff, 0x5c, 0x5c)), 1.5, new DashStyle([3, 2], 0));
    public static readonly IPen HoverPen = new Pen(new SolidColorBrush(Color.FromArgb(0xc0, 0xff, 0xff, 0xff)), 1);
    public static readonly IBrush Dim = new SolidColorBrush(Color.FromArgb(0x90, 0x10, 0x10, 0x12));
    public static readonly IPen PaintPen = new Pen(new SolidColorBrush(Color.FromArgb(0xd0, 0x5c, 0xd8, 0xff)), 1, new DashStyle([2, 2], 0));
    public static readonly IBrush PaintShapeFill = new SolidColorBrush(Color.FromArgb(0x40, 0x5c, 0xd8, 0xff));
    public static readonly IPen ErasePen = new Pen(new SolidColorBrush(Color.FromArgb(0xd0, 0xff, 0x5c, 0x5c)), 1.5);
    // collision: ground walls, cells blocked by hand, cells freed by hand, boxes in pixels
    // keyboard badge: who gets WASD (this map / a text box / nobody)
    public static readonly IPen KeysFramePen = new Pen(new SolidColorBrush(Color.FromArgb(0xd0, 0x00, 0x71, 0xe3)), 2);
    public static readonly IBrush KeysOnBack = new SolidColorBrush(Color.FromRgb(0x00, 0x71, 0xe3));
    public static readonly IBrush KeysOnFore = new SolidColorBrush(Color.FromRgb(0xff, 0xff, 0xff));
    public static readonly IBrush KeysTypingBack = new SolidColorBrush(Color.FromArgb(0xee, 0xff, 0xa8, 0x2e));
    public static readonly IBrush KeysTypingFore = new SolidColorBrush(Color.FromRgb(0x14, 0x14, 0x16));
    public static readonly IBrush KeysOffBack = new SolidColorBrush(Color.FromArgb(0xee, 0xff, 0xff, 0xff));
    public static readonly IBrush KeysOffFore = new SolidColorBrush(Color.FromRgb(0x6e, 0x6e, 0x73));
    public static readonly Typeface BadgeFace = new(new FontFamily("SF Pro Text, Inter, sans-serif"), FontStyle.Normal, FontWeight.SemiBold);
    public static readonly IBrush SolidFill = new SolidColorBrush(Color.FromArgb(0x58, 0xff, 0x30, 0x30));
    public static readonly IBrush SolidFillStrong = new SolidColorBrush(Color.FromArgb(0x9c, 0xff, 0x30, 0x30));
    public static readonly IBrush CollisionDim = new SolidColorBrush(Color.FromArgb(0x78, 0x08, 0x08, 0x0c));
    public static readonly IPen WallPen = new Pen(new SolidColorBrush(Color.FromArgb(0xf0, 0xff, 0x45, 0x45)), 2);
    public static readonly IBrush AddedFill = new SolidColorBrush(Color.FromArgb(0x80, 0xff, 0x2a, 0xc8));
    public static readonly IBrush FreedFill = new SolidColorBrush(Color.FromArgb(0x50, 0x3a, 0xe0, 0x7a));
    public static readonly IPen FreedPen = new Pen(new SolidColorBrush(Color.FromArgb(0xe0, 0x3a, 0xe0, 0x7a)), 1.5, new DashStyle([2, 2], 0));
    public static readonly IBrush BoxFill = new SolidColorBrush(Color.FromArgb(0x55, 0xff, 0x9f, 0x1a));
    public static readonly IPen BoxPen = new Pen(new SolidColorBrush(Color.FromRgb(0xff, 0xa8, 0x2e)), 1.5);
    public static readonly IPen BoxSelectedPen = new Pen(new SolidColorBrush(Color.FromRgb(0xd4, 0xff, 0x3a)), 2);
    public static readonly IPen BoxDraftPen = new Pen(new SolidColorBrush(Color.FromRgb(0x5c, 0xd8, 0xff)), 1.5, new DashStyle([3, 2], 0));

    public static void Backdrop(DrawingContext context, Rect bounds, string? backdrop)
    {
        switch (backdrop)
        {
            case "escuro": context.FillRectangle(new SolidColorBrush(Color.FromRgb(0x10, 0x10, 0x12)), bounds); return;
            case "claro": context.FillRectangle(new SolidColorBrush(Color.FromRgb(0xe8, 0xe8, 0xea)), bounds); return;
            case "verde": context.FillRectangle(new SolidColorBrush(Color.FromRgb(0x5d, 0x8a, 0x4a)), bounds); return;
        }
        // one tiled brush instead of thousands of squares per frame
        context.FillRectangle(Checker, bounds);
    }

    private static ImageBrush? _checker;
    private static bool _checkerDark;

    private static ImageBrush Checker
    {
        get
        {
            if (_checker is not null && _checkerDark == AssetsCraft.Desktop.Appearance.IsDark) return _checker;
            _checkerDark = AssetsCraft.Desktop.Appearance.IsDark;
            const int cell = 10;
            var tile = new RenderTargetBitmap(new PixelSize(cell * 2, cell * 2));
            using (var c = tile.CreateDrawingContext())
            {
                c.FillRectangle(Dark, new Rect(0, 0, cell * 2, cell * 2));
                c.FillRectangle(Light, new Rect(0, 0, cell, cell));
                c.FillRectangle(Light, new Rect(cell, cell, cell, cell));
            }
            return _checker = new ImageBrush(tile)
            {
                TileMode = TileMode.Tile,
                Stretch = Stretch.None,
                AlignmentX = AlignmentX.Left,
                AlignmentY = AlignmentY.Top,
                DestinationRect = new RelativeRect(0, 0, cell * 2, cell * 2, RelativeUnit.Absolute),
            };
        }
    }

    public static IDisposable Pixelated(DrawingContext context) =>
        context.PushRenderOptions(new RenderOptions { BitmapInterpolationMode = BitmapInterpolationMode.None });
}

/// <summary>
/// The whole map in real size: layers composited from their own PNGs (so each can be hidden), pan (drag), zoom (wheel,
/// around the cursor), tile grid, highlight of every cell using a tile, and selection (left click/drag = add a tile/area,
/// Shift+left click/drag = take out; Space+left drag, middle button or WASD = move the camera) that the user can quote in the next request.
/// </summary>
public sealed class MapCanvas : Control
{
    public static readonly double[] ZoomSteps = [0.125, 0.25, 0.5, 1, 2, 3, 4, 6, 8, 12, 16];

    public static readonly StyledProperty<MapDocument?> DocumentProperty =
        AvaloniaProperty.Register<MapCanvas, MapDocument?>(nameof(Document));
    public static readonly StyledProperty<IReadOnlyCollection<string>?> HiddenLayersProperty =
        AvaloniaProperty.Register<MapCanvas, IReadOnlyCollection<string>?>(nameof(HiddenLayers));
    /// <summary>Screen pixels per map pixel; 0 = fit the whole map.</summary>
    public static readonly StyledProperty<double> ZoomProperty =
        AvaloniaProperty.Register<MapCanvas, double>(nameof(Zoom), defaultBindingMode: BindingMode.TwoWay);
    public static readonly StyledProperty<bool> ShowGridProperty =
        AvaloniaProperty.Register<MapCanvas, bool>(nameof(ShowGrid));
    public static readonly StyledProperty<string?> BackdropProperty =
        AvaloniaProperty.Register<MapCanvas, string?>(nameof(Backdrop));
    /// <summary>Selected tiles/areas, in the order picked (null = nothing selected).</summary>
    public static readonly StyledProperty<IReadOnlyList<MapArea>?> SelectionProperty =
        AvaloniaProperty.Register<MapCanvas, IReadOnlyList<MapArea>?>(nameof(Selection), defaultBindingMode: BindingMode.TwoWay);
    public static readonly StyledProperty<MapArea?> HoverProperty =
        AvaloniaProperty.Register<MapCanvas, MapArea?>(nameof(Hover), defaultBindingMode: BindingMode.TwoWay);
    /// <summary>Paint mode (Pintar): when it is painting, the left button paints and the right one picks.</summary>
    public static readonly StyledProperty<IMapPainter?> PainterProperty =
        AvaloniaProperty.Register<MapCanvas, IMapPainter?>(nameof(Painter));
    /// <summary>Repeats IsPainting of the painter, only so the canvas redraws when it changes.</summary>
    public static readonly StyledProperty<bool> PaintingProperty =
        AvaloniaProperty.Register<MapCanvas, bool>(nameof(Painting));
    /// <summary>Collision of the map: drawn when ShowCollision is on, edited in collision mode.</summary>
    public static readonly StyledProperty<ICollisionEditor?> CollisionProperty =
        AvaloniaProperty.Register<MapCanvas, ICollisionEditor?>(nameof(Collision));
    /// <summary>Repeats ShowCollision/IsCollisionMode of the editor, only so the canvas redraws.</summary>
    public static readonly StyledProperty<bool> ShowCollisionProperty =
        AvaloniaProperty.Register<MapCanvas, bool>(nameof(ShowCollision));
    public static readonly StyledProperty<bool> CollisionModeProperty =
        AvaloniaProperty.Register<MapCanvas, bool>(nameof(CollisionMode));
    /// <summary>Relief levels of the map, colored over it when ShowRelief is on.</summary>
    public static readonly StyledProperty<IReliefView?> ReliefProperty =
        AvaloniaProperty.Register<MapCanvas, IReliefView?>(nameof(Relief));
    public static readonly StyledProperty<bool> ShowReliefProperty =
        AvaloniaProperty.Register<MapCanvas, bool>(nameof(ShowRelief));

    /// <summary>Right click on a cell outside paint mode (the view opens the tile menu there).</summary>
    public event Action<MapCanvas, int, int, Point>? CellMenuRequested;

    public MapDocument? Document { get => GetValue(DocumentProperty); set => SetValue(DocumentProperty, value); }
    public IReadOnlyCollection<string>? HiddenLayers { get => GetValue(HiddenLayersProperty); set => SetValue(HiddenLayersProperty, value); }
    public double Zoom { get => GetValue(ZoomProperty); set => SetValue(ZoomProperty, value); }
    public bool ShowGrid { get => GetValue(ShowGridProperty); set => SetValue(ShowGridProperty, value); }
    public string? Backdrop { get => GetValue(BackdropProperty); set => SetValue(BackdropProperty, value); }
    public IReadOnlyList<MapArea>? Selection { get => GetValue(SelectionProperty); set => SetValue(SelectionProperty, value); }
    public MapArea? Hover { get => GetValue(HoverProperty); set => SetValue(HoverProperty, value); }
    public IMapPainter? Painter { get => GetValue(PainterProperty); set => SetValue(PainterProperty, value); }
    public bool Painting { get => GetValue(PaintingProperty); set => SetValue(PaintingProperty, value); }
    public ICollisionEditor? Collision { get => GetValue(CollisionProperty); set => SetValue(CollisionProperty, value); }
    public bool ShowCollision { get => GetValue(ShowCollisionProperty); set => SetValue(ShowCollisionProperty, value); }
    public bool CollisionMode { get => GetValue(CollisionModeProperty); set => SetValue(CollisionModeProperty, value); }
    public IReliefView? Relief { get => GetValue(ReliefProperty); set => SetValue(ReliefProperty, value); }
    public bool ShowRelief { get => GetValue(ShowReliefProperty); set => SetValue(ShowReliefProperty, value); }

    private WriteableBitmap? _reliefBitmap;   // one pixel per cell, rebuilt when the relief changes
    private int _reliefBuilt = -1;
    // only the canvas that binds CollisionMode edits (the painter tab); the project's map view just shows it
    private bool IsCollisionEdit => CollisionMode && Collision is not null;
    private bool IsPaintMode => !IsCollisionEdit && Painter?.IsPainting == true;
    private bool _colliding;            // left/right button down in collision mode

    /// <summary>Scale actually used in the last render ("Ajustar" resolves to it).</summary>
    public double EffectiveZoom { get; private set; } = 1;

    private readonly BitmapCache _bitmaps = new();
    private Point _offset;              // screen position of the map's top-left corner
    private bool _placed;               // offset chosen for the current document size
    private (int W, int H) _placedSize;
    private Point? _press;
    private Point _pressOffset;
    private bool _panning;
    private bool _spaceDown;            // Space held over the map: hand cursor, left drag pans
    private bool _selecting;
    private (int X, int Y) _selectFrom;
    private IReadOnlyList<MapArea> _selectBase = [];   // what was selected before this drag (Shift adds to it)
    private bool _removing;             // Shift+left: the dragged area is taken out of the selection
    private MapArea? _removeArea;
    private bool _wheelZoom;            // zoom changed by the wheel: already anchored at the cursor
    private bool _painting;             // left button down in paint mode
    private readonly BitmapCache _tileset = new();

    static MapCanvas()
    {
        AffectsRender<MapCanvas>(DocumentProperty, HiddenLayersProperty, ZoomProperty, ShowGridProperty, BackdropProperty,
            SelectionProperty, HoverProperty, PaintingProperty, ShowCollisionProperty, CollisionModeProperty, ShowReliefProperty);
        FocusableProperty.OverrideDefaultValue<MapCanvas>(true);
    }

    public MapCanvas()
    {
        ClipToBounds = true;
        Cursor = new Cursor(StandardCursorType.Hand);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == DocumentProperty)
        {
            var doc = Document;
            _bitmaps.Retain(doc?.Layers.Select(l => l.ImagePath) ?? []);
            // a new version of the same size keeps the view where the user left it
            if (doc is null || (doc.PixelWidth, doc.PixelHeight) != _placedSize) _placed = false;
        }
        else if (change.Property == PaintingProperty || change.Property == CollisionModeProperty) UpdateCursor();
        else if (change.Property == CollisionProperty)
        {
            if (change.OldValue is ICollisionEditor old) old.CollisionChanged -= OnPaintChanged;
            if (change.NewValue is ICollisionEditor now) now.CollisionChanged += OnPaintChanged;
            InvalidateVisual();
        }
        else if (change.Property == PainterProperty)
        {
            if (change.OldValue is IMapPainter old) old.PaintChanged -= OnPaintChanged;
            if (change.NewValue is IMapPainter now) now.PaintChanged += OnPaintChanged;
            InvalidateVisual();
        }
        else if (change.Property == ZoomProperty && !_wheelZoom && change.OldValue is double oldZoom)
        {
            // zoom from the combo box: keep the center of the view still
            var newZoom = Zoom > 0 ? Zoom : FitZoom();
            var old = oldZoom > 0 ? oldZoom : EffectiveZoom;
            if (_placed && old > 0) ZoomAround(new Point(Bounds.Width / 2, Bounds.Height / 2), old, newZoom);
            if (Zoom <= 0) _placed = false; // "Ajustar" recenters
        }
    }

    private RenderTargetBitmap? _composite;
    private (MapDocument Doc, double Zoom, string Layers)? _compositeKey;

    /// <summary>
    /// Below 1:1 the full-size layer PNGs would be shrunk again on every frame; instead they are composited once per
    /// zoom/visible layers into a bitmap of the on-screen size (smoothly downscaled). Null = draw the layers directly.
    /// </summary>
    private RenderTargetBitmap? Composite(MapDocument doc, double zoom)
    {
        if (zoom >= 1) return null;
        int w = (int)Math.Round(doc.PixelWidth * zoom), h = (int)Math.Round(doc.PixelHeight * zoom);
        if (w < 1 || h < 1 || (long)w * h > 4096L * 4096) return null;
        var hidden = HiddenLayers;
        var visible = doc.Layers.Where(l => hidden?.Contains(l.Name) != true).ToList();
        var key = (doc, zoom, string.Join("|", visible.Select(l => l.ImagePath)));
        if (_composite is not null && _compositeKey == key) return _composite;

        var bitmaps = visible.Select(l => _bitmaps.Get(l.ImagePath)).ToList();
        if (bitmaps.Any(b => b is null)) return null;
        var rtb = new RenderTargetBitmap(new PixelSize(w, h));
        using (var c = rtb.CreateDrawingContext())
        using (c.PushRenderOptions(new RenderOptions { BitmapInterpolationMode = BitmapInterpolationMode.HighQuality }))
            foreach (var bmp in bitmaps)
                c.DrawImage(bmp!, new Rect(0, 0, bmp!.PixelSize.Width, bmp.PixelSize.Height), new Rect(0, 0, w, h));
        _composite?.Dispose();
        _composite = rtb;
        _compositeKey = key;
        return rtb;
    }

    private void DropComposite()
    {
        _composite?.Dispose();
        _composite = null;
        _compositeKey = null;
    }

    private double FitZoom()
    {
        if (Document is not { PixelWidth: > 0, PixelHeight: > 0 } d || Bounds.Width <= 0) return 1;
        var z = Math.Min((Bounds.Width - 16) / d.PixelWidth, (Bounds.Height - 16) / d.PixelHeight);
        // integers when growing (crisp pixels), any fraction when the map is bigger than the view
        return z >= 1 ? Math.Floor(Math.Min(z, 16)) : Math.Max(0.02, z);
    }

    private void ZoomAround(Point anchor, double from, double to)
    {
        if (from <= 0) return;
        var mapX = (anchor.X - _offset.X) / from;
        var mapY = (anchor.Y - _offset.Y) / from;
        _offset = new Point(Math.Round(anchor.X - mapX * to), Math.Round(anchor.Y - mapY * to));
    }

    public override void Render(DrawingContext context)
    {
        var bounds = new Rect(Bounds.Size);
        CanvasPaint.Backdrop(context, bounds, Backdrop);
        if (Document is not { } doc || doc.PixelWidth == 0) return;

        var zoom = Zoom > 0 ? Zoom : FitZoom();
        EffectiveZoom = zoom;
        if (!_placed)
        {
            _offset = new Point(Math.Round((bounds.Width - doc.PixelWidth * zoom) / 2), Math.Round((bounds.Height - doc.PixelHeight * zoom) / 2));
            _placed = true;
            _placedSize = (doc.PixelWidth, doc.PixelHeight);
        }
        var dest = new Rect(_offset.X, _offset.Y, doc.PixelWidth * zoom, doc.PixelHeight * zoom);
        var hidden = HiddenLayers;
        if (Composite(doc, zoom) is { } comp)
            // zoomed out: the visible layers already scaled down into one bitmap, drawn 1:1 (cheap to pan)
            using (CanvasPaint.Pixelated(context))
                context.DrawImage(comp, new Rect(0, 0, comp.PixelSize.Width, comp.PixelSize.Height),
                    new Rect(_offset.X, _offset.Y, comp.PixelSize.Width, comp.PixelSize.Height));
        else
            using (CanvasPaint.Pixelated(context))
                foreach (var layer in doc.Layers)
                {
                    if (hidden?.Contains(layer.Name) == true || _bitmaps.Get(layer.ImagePath) is not { } bmp) continue;
                    context.DrawImage(bmp, new Rect(0, 0, bmp.PixelSize.Width, bmp.PixelSize.Height), dest);
                }

        double tw = doc.TileWidth * zoom, th = doc.TileHeight * zoom;
        // only the cells on screen
        var x0 = Math.Max(0, (int)Math.Floor(-_offset.X / tw));
        var y0 = Math.Max(0, (int)Math.Floor(-_offset.Y / th));
        var x1 = Math.Min(doc.Width - 1, (int)Math.Ceiling((bounds.Width - _offset.X) / tw));
        var y1 = Math.Min(doc.Height - 1, (int)Math.Ceiling((bounds.Height - _offset.Y) / th));

        if (ShowGrid && tw >= 5)
        {
            for (var x = x0; x <= x1 + 1; x++)
            {
                var sx = Math.Round(_offset.X + x * tw) + 0.5;
                context.DrawLine(CanvasPaint.GridPen, new Point(sx, Math.Max(dest.Top, 0)), new Point(sx, Math.Min(dest.Bottom, bounds.Height)));
            }
            for (var y = y0; y <= y1 + 1; y++)
            {
                var sy = Math.Round(_offset.Y + y * th) + 0.5;
                context.DrawLine(CanvasPaint.GridPen, new Point(Math.Max(dest.Left, 0), sy), new Point(Math.Min(dest.Right, bounds.Width), sy));
            }
        }

        if (ShowRelief && Relief is { } relief) DrawRelief(context, doc, relief, dest, tw, th, x0, y0, x1, y1);
        if (Painter is { PaintPreview.Count: > 0 } painter) DrawPaintPreview(context, doc, painter, tw, th, bounds);
        if (Collision is { } col && (ShowCollision || IsCollisionEdit) && col.Collision is { } cmap)
            DrawCollision(context, doc, col, cmap, zoom, tw, th, x0, y0, x1, y1, bounds);
        if (IsCollisionEdit)
        {
            if (Hover is { } ch && Collision is { DraftBox: null } ce && !(ce is ProjectViewModel { IsBoxTool: true }))
            {
                var size = Math.Max(1, ce.BrushSize);
                var r0 = -(size - 1) / 2;
                context.DrawRectangle(null, CanvasPaint.HoverPen, AreaRect(new MapArea(ch.X + r0, ch.Y + r0, size, size), tw, th).Deflate(0.5));
            }
        }
        else if (IsPaintMode && Painter is { } p)
        {
            if (p.PaintShape is { } shape)
            {
                var r = AreaRect(shape, tw, th);
                context.FillRectangle(CanvasPaint.PaintShapeFill, r);
                context.DrawRectangle(null, CanvasPaint.PaintPen, r.Deflate(0.5));
            }
            else if (Hover is { } ph)
            {
                // the brush footprint under the cursor
                var size = Math.Max(1, p.BrushSize);
                var r0 = -(size - 1) / 2;
                context.DrawRectangle(null, CanvasPaint.HoverPen, AreaRect(new MapArea(ph.X + r0, ph.Y + r0, size, size), tw, th).Deflate(0.5));
            }
        }
        else if (Hover is { } h && !_selecting)
            context.DrawRectangle(null, CanvasPaint.HoverPen, AreaRect(h, tw, th).Deflate(0.5));
        if (Selection is { Count: > 0 } sel) DrawSelection(context, doc, sel, tw, th, x0, y0, x1, y1);
        if (_removeArea is { } rm)
            context.DrawRectangle(null, CanvasPaint.RemovePen, AreaRect(rm, tw, th).Deflate(0.5));
        DrawKeyboardBadge(context, bounds);
    }

    /// <summary>
    /// Who gets WASD right now: this map (lime frame + "WASD move a câmera"), a text box (amber "digitando"),
    /// or nobody yet (grey hint). Drawn over the view's bottom-left corner.
    /// </summary>
    private void DrawKeyboardBadge(DrawingContext context, Rect bounds)
    {
        if (bounds.Width < 160 || bounds.Height < 60) return;
        string text;
        IBrush back, fore;
        if (WasdActive)
        {
            context.DrawRectangle(null, CanvasPaint.KeysFramePen, bounds.Deflate(1));
            text = _wasd.Count > 0 ? "WASD · movendo a câmera" : "WASD move a câmera deste mapa";
            back = CanvasPaint.KeysOnBack;
            fore = CanvasPaint.KeysOnFore;
        }
        else if (TextBoxHasFocus)
        {
            text = IsPointerOver ? "Teclas vão para o campo de texto · clique no mapa para WASD" : "Digitando no campo de texto · WASD não move o mapa";
            back = CanvasPaint.KeysTypingBack;
            fore = CanvasPaint.KeysTypingFore;
        }
        else
        {
            text = "Passe o mouse ou clique no mapa para usar WASD";
            back = CanvasPaint.KeysOffBack;
            fore = CanvasPaint.KeysOffFore;
        }
        var ft = new FormattedText(text, System.Globalization.CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
            CanvasPaint.BadgeFace, 11.5, fore);
        var r = new Rect(10, bounds.Height - ft.Height - 18, ft.Width + 20, ft.Height + 8);
        context.DrawRectangle(back, null, r, 6, 6);
        context.DrawText(ft, new Point(r.X + 10, r.Y + 4));
    }

    /// <summary>
    /// Draws the selection as one shape: overlapping or touching areas merge (filled once, outlined only where the
    /// union ends), so no border shows inside another area.
    /// </summary>
    private void DrawSelection(DrawingContext context, MapDocument doc, IReadOnlyList<MapArea> sel,
        double tw, double th, int x0, int y0, int x1, int y1)
    {
        if (x1 < x0 || y1 < y0) return;
        // cells on screen plus a 1-cell ring, so edges at the screen border are decided correctly
        int gx0 = Math.Max(0, x0 - 1), gy0 = Math.Max(0, y0 - 1), gx1 = Math.Min(doc.Width - 1, x1 + 1), gy1 = Math.Min(doc.Height - 1, y1 + 1);
        int gw = gx1 - gx0 + 1, gh = gy1 - gy0 + 1;
        var inside = new bool[gw * gh];
        foreach (var a in sel)
            for (var y = Math.Max(a.Y, gy0); y <= Math.Min(a.Bottom, gy1); y++)
                for (var x = Math.Max(a.X, gx0); x <= Math.Min(a.Right, gx1); x++)
                    inside[(y - gy0) * gw + x - gx0] = true;
        bool In(int x, int y) => x >= gx0 && x <= gx1 && y >= gy0 && y <= gy1 && inside[(y - gy0) * gw + x - gx0];
        double Sx(int x) => Math.Round(_offset.X + x * tw);
        double Sy(int y) => Math.Round(_offset.Y + y * th);

        // fill: one rectangle per horizontal run of selected cells
        for (var y = gy0; y <= gy1; y++)
            for (var x = gx0; x <= gx1; x++)
            {
                if (!In(x, y)) continue;
                var end = x;
                while (In(end + 1, y)) end++;
                context.FillRectangle(CanvasPaint.SelectionFill, new Rect(Sx(x), Sy(y), Sx(end + 1) - Sx(x), Sy(y + 1) - Sy(y)));
                x = end;
            }

        // outline: only the edges between a selected and an unselected cell, joined into long segments
        var pen = CanvasPaint.SelectionPen;
        for (var y = gy0; y <= gy1 + 1; y++)
            for (var x = gx0; x <= gx1; x++)
            {
                if (In(x, y - 1) == In(x, y)) continue;
                var end = x;
                while (end + 1 <= gx1 && In(end + 1, y - 1) != In(end + 1, y) && In(end + 1, y) == In(x, y)) end++;
                context.DrawLine(pen, new Point(Sx(x) - 1, Sy(y)), new Point(Sx(end + 1) + 1, Sy(y)));
                x = end;
            }
        for (var x = gx0; x <= gx1 + 1; x++)
            for (var y = gy0; y <= gy1; y++)
            {
                if (In(x - 1, y) == In(x, y)) continue;
                var end = y;
                while (end + 1 <= gy1 && In(x - 1, end + 1) != In(x, end + 1) && In(x, end + 1) == In(x, y)) end++;
                context.DrawLine(pen, new Point(Sx(x), Sy(y) - 1), new Point(Sx(x), Sy(end + 1) + 1));
                y = end;
            }
    }

    /// <summary>Cells painted but not applied yet: the tile each will draw (an X where it was erased).</summary>
    private void DrawPaintPreview(DrawingContext context, MapDocument doc, IMapPainter painter, double tw, double th, Rect bounds)
    {
        var tileset = _tileset.Get(doc.TilesetPath);
        using (CanvasPaint.Pixelated(context))
            foreach (var ((x, y), t) in painter.PaintPreview)
            {
                var r = new Rect(Math.Round(_offset.X + x * tw), Math.Round(_offset.Y + y * th), Math.Ceiling(tw), Math.Ceiling(th));
                if (!r.Intersects(bounds)) continue;
                if (t >= 0 && tileset is not null && t < doc.TileCount)
                {
                    var (ox, oy) = doc.TileOrigin(t);
                    context.DrawImage(tileset, new Rect(ox, oy, doc.TileWidth, doc.TileHeight), r);
                }
                else
                {
                    context.FillRectangle(CanvasPaint.Dim, r);
                    if (tw >= 6)
                    {
                        context.DrawLine(CanvasPaint.ErasePen, r.TopLeft + new Point(2, 2), r.BottomRight - new Point(2, 2));
                        context.DrawLine(CanvasPaint.ErasePen, r.TopRight + new Point(-2, 2), r.BottomLeft + new Point(2, -2));
                    }
                }
            }
        // a thin dashed frame around each pending cell when zoomed in, so painted-but-not-applied reads at a glance
        if (tw >= 10)
            foreach (var ((x, y), _) in painter.PaintPreview)
            {
                var r = new Rect(Math.Round(_offset.X + x * tw) + 0.5, Math.Round(_offset.Y + y * th) + 0.5, Math.Round(tw) - 1, Math.Round(th) - 1);
                if (r.Intersects(bounds)) context.DrawRectangle(null, CanvasPaint.PaintPen, r);
            }
    }

    private void OnPaintChanged() => Dispatcher.UIThread.Post(InvalidateVisual, DispatcherPriority.Render);

    private static readonly IPen ContourPen = new Pen(new SolidColorBrush(Color.FromArgb(0xB0, 0x10, 0x10, 0x10)), 1);

    /// <summary>
    /// Relief view: each level tinted over the map (low green → high rock/snow) and a dark line where two levels meet
    /// (the contour where the map rules draw slopes and cliffs).
    /// </summary>
    private void DrawRelief(DrawingContext context, MapDocument doc, IReliefView relief, Rect dest, double tw, double th,
        int x0, int y0, int x1, int y1)
    {
        if (_reliefBuilt != relief.ReliefVersion || _reliefBitmap is null
            || _reliefBitmap.PixelSize.Width != doc.Width || _reliefBitmap.PixelSize.Height != doc.Height)
        {
            _reliefBuilt = relief.ReliefVersion;
            var colors = relief.ReliefColors();
            _reliefBitmap?.Dispose();
            _reliefBitmap = null;
            if (colors is null || colors.Length != doc.Width * doc.Height) return;
            var bmp = new WriteableBitmap(new PixelSize(doc.Width, doc.Height), new Vector(96, 96),
                Avalonia.Platform.PixelFormat.Bgra8888, Avalonia.Platform.AlphaFormat.Premul);
            using (var fb = bmp.Lock())
            {
                var row = new byte[doc.Width * 4];
                for (var y = 0; y < doc.Height; y++)
                {
                    for (var x = 0; x < doc.Width; x++)
                    {
                        var c = colors[y * doc.Width + x];
                        const double alpha = 0.62;
                        var a = c.A == 0 ? 0 : (byte)(255 * alpha);
                        row[x * 4] = (byte)(c.B * a / 255);
                        row[x * 4 + 1] = (byte)(c.G * a / 255);
                        row[x * 4 + 2] = (byte)(c.R * a / 255);
                        row[x * 4 + 3] = (byte)a;
                    }
                    System.Runtime.InteropServices.Marshal.Copy(row, 0, fb.Address + y * fb.RowBytes, row.Length);
                }
            }
            _reliefBitmap = bmp;
        }
        if (_reliefBitmap is null) return;
        using (CanvasPaint.Pixelated(context))
            context.DrawImage(_reliefBitmap, new Rect(0, 0, doc.Width, doc.Height), dest);
        if (tw < 5) return;
        // contours, only on screen
        for (var y = y0; y <= y1; y++)
            for (var x = x0; x <= x1; x++)
            {
                var here = relief.ReliefIndexAt(x, y);
                if (x + 1 < doc.Width && relief.ReliefIndexAt(x + 1, y) != here)
                {
                    var sx = Math.Round(_offset.X + (x + 1) * tw) + 0.5;
                    context.DrawLine(ContourPen, new Point(sx, _offset.Y + y * th), new Point(sx, _offset.Y + (y + 1) * th));
                }
                if (y + 1 < doc.Height && relief.ReliefIndexAt(x, y + 1) != here)
                {
                    var sy = Math.Round(_offset.Y + (y + 1) * th) + 0.5;
                    context.DrawLine(ContourPen, new Point(_offset.X + x * tw, sy), new Point(_offset.X + (x + 1) * tw, sy));
                }
            }
    }

    /// <summary>
    /// The game's walls over the map: red = wall (wherever it comes from: the map, the brush or the
    /// assistant — the game sees one collision), orange = boxes in pixels (selected in lime, the one being dragged dashed).
    /// </summary>
    private void DrawCollision(DrawingContext context, MapDocument doc, ICollisionEditor editor, CollisionMap cmap,
        double zoom, double tw, double th, int x0, int y0, int x1, int y1, Rect bounds)
    {
        if (x1 < x0 || y1 < y0) return;
        double Sx(int x) => Math.Round(_offset.X + x * tw);
        double Sy(int y) => Math.Round(_offset.Y + y * th);
        // what the game gets per cell: 0 free, 1 full wall, 2-5 diagonal half block (◣ ◢ ◤ ◥)
        int Shape(int x, int y) => cmap.ShapeOf(doc, x, y);
        bool Full(int x, int y) => Shape(x, y) == 1;
        // editing: the map darkens so the walls stand out; just showing: a lighter tint over the map
        var solidFill = IsCollisionEdit ? CanvasPaint.SolidFillStrong : CanvasPaint.SolidFill;
        if (IsCollisionEdit)
        {
            var mapRect = new Rect(Sx(0), Sy(0), Sx(doc.Width) - Sx(0), Sy(doc.Height) - Sy(0)).Intersect(bounds);
            context.FillRectangle(CanvasPaint.CollisionDim, mapRect);
        }

        // fills: one rectangle per horizontal run (walls of the map / blocked by hand)
        for (var y = y0; y <= y1; y++)
            for (var x = x0; x <= x1; x++)
            {
                if (!Full(x, y)) continue;
                var end = x;
                while (end + 1 <= x1 && Full(end + 1, y)) end++;
                context.FillRectangle(solidFill,
                    new Rect(Sx(x), Sy(y), Sx(end + 1) - Sx(x), Sy(y + 1) - Sy(y)));
                x = end;
            }

        // diagonal half blocks (ravine corners): the solid triangle and its slope line
        for (var y = y0; y <= y1; y++)
            for (var x = x0; x <= x1; x++)
            {
                var shape = Shape(x, y);
                if (shape < 2) continue;
                double l = Sx(x), t = Sy(y), r = Sx(x + 1), b = Sy(y + 1);
                Point[] tri = shape switch
                {
                    2 => [new(l, t), new(l, b), new(r, b)],
                    3 => [new(r, t), new(r, b), new(l, b)],
                    4 => [new(l, t), new(r, t), new(l, b)],
                    _ => [new(l, t), new(r, t), new(r, b)],
                };
                var geo = new StreamGeometry();
                using (var g = geo.Open())
                {
                    g.BeginFigure(tri[0], true);
                    g.LineTo(tri[1]);
                    g.LineTo(tri[2]);
                    g.EndFigure(true);
                }
                context.DrawGeometry(solidFill, null, geo);
                if (tw >= 3)
                    context.DrawLine(CanvasPaint.WallPen, shape is 2 or 5 ? new Point(l, t) : new Point(r, t), shape is 2 or 5 ? new Point(r, b) : new Point(l, b));
            }

        // outline of the walls: only where a full cell meets a non-full one, joined into long segments
        if (tw >= 3)
        {
            var pen = CanvasPaint.WallPen;
            for (var y = y0; y <= y1 + 1; y++)
                for (var x = x0; x <= x1; x++)
                {
                    if (Full(x, y - 1) == Full(x, y)) continue;
                    var end = x;
                    while (end + 1 <= x1 && Full(end + 1, y - 1) != Full(end + 1, y)) end++;
                    context.DrawLine(pen, new Point(Sx(x), Sy(y)), new Point(Sx(end + 1), Sy(y)));
                    x = end;
                }
            for (var x = x0; x <= x1 + 1; x++)
                for (var y = y0; y <= y1; y++)
                {
                    if (Full(x - 1, y) == Full(x, y)) continue;
                    var end = y;
                    while (end + 1 <= y1 && Full(x - 1, end + 1) != Full(x, end + 1)) end++;
                    context.DrawLine(pen, new Point(Sx(x), Sy(y)), new Point(Sx(x), Sy(end + 1)));
                    y = end;
                }
        }

        Rect BoxRect(CollisionBox b) => new(Math.Round(_offset.X + b.X * zoom), Math.Round(_offset.Y + b.Y * zoom),
            Math.Max(1, b.W * zoom), Math.Max(1, b.H * zoom));
        foreach (var b in cmap.Boxes)
        {
            var r = BoxRect(b);
            if (!r.Intersects(bounds)) continue;
            context.FillRectangle(CanvasPaint.BoxFill, r);
            context.DrawRectangle(null, b == editor.SelectedBox ? CanvasPaint.BoxSelectedPen : CanvasPaint.BoxPen, r.Deflate(0.5));
        }
        if (editor.SelectedBox is { } sel && cmap.Boxes.Contains(sel))
            context.DrawRectangle(null, CanvasPaint.BoxSelectedPen, BoxRect(sel).Deflate(0.5));
        if (editor.DraftBox is { } draft)
            context.DrawRectangle(CanvasPaint.PaintShapeFill, CanvasPaint.BoxDraftPen, BoxRect(draft).Deflate(0.5));
    }

    /// <summary>Screen point → map pixel.</summary>
    private (double X, double Y) MapPixel(Point p) =>
        ((p.X - _offset.X) / EffectiveZoom, (p.Y - _offset.Y) / EffectiveZoom);

    private Rect AreaRect(MapArea a, double tw, double th) =>
        new(Math.Round(_offset.X + a.X * tw), Math.Round(_offset.Y + a.Y * th), Math.Max(2, a.W * tw), Math.Max(2, a.H * th));

    private (int X, int Y)? CellAt(Point p)
    {
        if (Document is not { } doc) return null;
        var zoom = EffectiveZoom;
        var x = (int)Math.Floor((p.X - _offset.X) / (doc.TileWidth * zoom));
        var y = (int)Math.Floor((p.Y - _offset.Y) / (doc.TileHeight * zoom));
        return doc.IsInside(x, y) ? (x, y) : null;
    }

    // ------------------------------------------------------------------ input

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        Focus();
        var point = e.GetCurrentPoint(this);
        var props = point.Properties;
        _press = point.Position;
        _pressOffset = _offset;
        // Space + left drag (or the middle button) moves the camera
        _panning = props.IsMiddleButtonPressed || props.IsLeftButtonPressed && _spaceDown;
        if (!_panning && IsCollisionEdit && (props.IsLeftButtonPressed || props.IsRightButtonPressed) && CellAt(point.Position) is not null)
        {
            var (px, py) = MapPixel(point.Position);
            _colliding = true;
            Collision!.CollisionBegin(px, py, props.IsRightButtonPressed);
            e.Pointer.Capture(this);
            e.Handled = true;
            return;
        }
        if (!_panning && (props.IsLeftButtonPressed || props.IsRightButtonPressed) && CellAt(point.Position) is { } cell)
        {
            if (IsPaintMode)
            {
                // Pintar: left paints, right picks what is on the cell (like Tiled)
                if (props.IsRightButtonPressed) Painter!.PaintPick(cell.X, cell.Y);
                else
                {
                    _painting = true;
                    Painter!.PaintBegin(cell.X, cell.Y);
                    e.Pointer.Capture(this);
                }
                e.Handled = true;
                return;
            }
            if (props.IsRightButtonPressed)
            {
                CellMenuRequested?.Invoke(this, cell.X, cell.Y, point.Position);
                e.Handled = true;
                return;
            }
        }
        // left adds to the selection, Shift+left takes out; the right button does nothing for now
        _removing = !_panning && props.IsLeftButtonPressed && e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        if (!_panning && props.IsLeftButtonPressed && CellAt(point.Position) is { } c)
        {
            _selecting = true;
            _selectFrom = c;
            _selectBase = Selection ?? [];
            ApplyDrag(new MapArea(c.X, c.Y, 1, 1));
        }
        UpdateCursor();
        e.Pointer.Capture(this);
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var p = e.GetPosition(this);
        var cell = CellAt(p);
        Hover = cell is { } c ? new MapArea(c.X, c.Y, 1, 1) : null;
        if (_colliding)
        {
            var (px, py) = MapPixel(p);
            Collision?.CollisionMove(px, py);
            return;
        }
        if (_painting)
        {
            if (cell is { } pc) Painter?.PaintMove(pc.X, pc.Y);
            return;
        }
        if (_press is not { } start) return;
        if (_selecting)
        {
            if (cell is { } to) ApplyDrag(MapArea.Between(_selectFrom.X, _selectFrom.Y, to.X, to.Y));
        }
        else if (_panning)
        {
            _offset = new Point(Math.Round(_pressOffset.X + p.X - start.X), Math.Round(_pressOffset.Y + p.Y - start.Y));
            InvalidateVisual();
        }
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (_colliding)
        {
            _colliding = false;
            Collision?.CollisionEnd();
        }
        if (_painting)
        {
            _painting = false;
            Painter?.PaintEnd();
        }
        _press = null;
        _selecting = false;
        _panning = false;
        _removeArea = null;
        UpdateCursor();
        e.Pointer.Capture(null);
        InvalidateVisual();
    }

    // Space is tracked on the whole window: the canvas may not have the focus when the user holds it before clicking
    private TopLevel? _top;

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _top = TopLevel.GetTopLevel(this);
        _top?.AddHandler(KeyDownEvent, OnTopKeyDown, Avalonia.Interactivity.RoutingStrategies.Tunnel, handledEventsToo: true);
        _top?.AddHandler(KeyUpEvent, OnTopKeyUp, Avalonia.Interactivity.RoutingStrategies.Tunnel, handledEventsToo: true);
        if (_top is not null) _top.LostFocus += OnTopLostFocus;
        _top?.AddHandler(GotFocusEvent, OnTopFocusChanged, Avalonia.Interactivity.RoutingStrategies.Bubble, handledEventsToo: true);
        _top?.AddHandler(LostFocusEvent, OnTopFocusChanged, Avalonia.Interactivity.RoutingStrategies.Bubble, handledEventsToo: true);
    }

    // focus moved anywhere in the window: the WASD badge may change (map ↔ text box)
    private void OnTopFocusChanged(object? sender, Avalonia.Interactivity.RoutedEventArgs e) =>
        Dispatcher.UIThread.Post(InvalidateVisual, DispatcherPriority.Render);

    /// <summary>A text box has the keyboard: letters (WASD too) go into it, not to the camera.</summary>
    private bool TextBoxHasFocus => _top?.FocusManager?.GetFocusedElement() is TextBox;

    /// <summary>WASD moves this map's camera now: no text box typing, and the map is focused or under the pointer.</summary>
    private bool WasdActive => IsEffectivelyVisible && !TextBoxHasFocus && (IsFocused || IsPointerOver || _press is not null);

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        _top?.RemoveHandler(KeyDownEvent, OnTopKeyDown);
        _top?.RemoveHandler(KeyUpEvent, OnTopKeyUp);
        _top?.RemoveHandler(GotFocusEvent, OnTopFocusChanged);
        _top?.RemoveHandler(LostFocusEvent, OnTopFocusChanged);
        if (_top is not null) _top.LostFocus -= OnTopLostFocus;
        _top = null;
        _wasd.Clear();
        DropComposite();
        _bitmaps.Dispose();
        _tileset.Dispose();
    }

    private void OnTopKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Space && WasdDirection(e.Key) is null) return;
        // typing in a text box keeps its keys; over the map (or with the map focused) Space/WASD move the camera
        if (!WasdActive) return;
        if (e.Key != Key.Space)
        {
            if ((e.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Alt | KeyModifiers.Meta)) != 0) return;
            _lastModifiers = e.KeyModifiers;
            if (_wasd.Count == 0) _wasdOffset = new Vector(_offset.X, _offset.Y);
            _wasd.Add(e.Key);
            StartWasd();
            e.Handled = true;
            return;
        }
        _spaceDown = true;
        UpdateCursor();
        e.Handled = true;   // don't press a focused button
    }

    private void OnTopKeyUp(object? sender, KeyEventArgs e)
    {
        _lastModifiers = e.KeyModifiers;
        if (_wasd.Remove(e.Key)) { e.Handled = true; return; }
        if (e.Key != Key.Space || !_spaceDown) return;
        _spaceDown = false;
        UpdateCursor();
        e.Handled = true;
    }

    private void OnTopLostFocus(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (_top?.IsKeyboardFocusWithin == true) return;
        _spaceDown = false;
        _wasd.Clear();
        UpdateCursor();
    }

    // ------------------------------------------------------------------ WASD: move the camera while the keys are held

    private const double WasdSpeed = 900;   // screen pixels per second (Shift = 2.5×)
    private readonly HashSet<Key> _wasd = [];
    private bool _wasdRunning;
    private readonly System.Diagnostics.Stopwatch _wasdClock = new();

    private static (int X, int Y)? WasdDirection(Key key) => key switch
    {
        Key.W => (0, 1),    // camera up = map moves down
        Key.S => (0, -1),
        Key.A => (1, 0),
        Key.D => (-1, 0),
        _ => null,
    };

    // one step per screen frame (vsync), not a timer: smooth and in step with the redraw
    private void StartWasd()
    {
        if (_wasdRunning || _top is null) return;
        _wasdRunning = true;
        _wasdClock.Restart();
        _top.RequestAnimationFrame(OnWasdFrame);
    }

    private void OnWasdFrame(TimeSpan _)
    {
        if (!StepWasd()) { _wasdRunning = false; return; }
        if (_top is null) { _wasdRunning = false; return; }
        _top.RequestAnimationFrame(OnWasdFrame);
    }

    private bool StepWasd()
    {
        if (_wasd.Count == 0 || Document is null || !IsEffectivelyVisible)
        {
            _wasd.Clear();
            return false;
        }
        var dt = Math.Min(0.05, _wasdClock.Elapsed.TotalSeconds);
        _wasdClock.Restart();
        double dx = 0, dy = 0;
        foreach (var k in _wasd)
            if (WasdDirection(k) is { } d) { dx += d.X; dy += d.Y; }
        if (dx == 0 && dy == 0) return true;
        // the view may have moved by other means (drag, wheel zoom) since the last step
        if (Math.Round(_wasdOffset.X) != _offset.X || Math.Round(_wasdOffset.Y) != _offset.Y) _wasdOffset = new Vector(_offset.X, _offset.Y);
        var fast = (_lastModifiers & KeyModifiers.Shift) != 0;
        var step = WasdSpeed * (fast ? 2.5 : 1) * dt / Math.Sqrt(dx * dx + dy * dy);
        _wasdOffset += new Vector(dx * step, dy * step);
        _offset = new Point(Math.Round(_wasdOffset.X), Math.Round(_wasdOffset.Y));
        _placed = true;
        InvalidateVisual();
        return true;
    }

    private Vector _wasdOffset;
    private KeyModifiers _lastModifiers;

    private static readonly Cursor HandCursor = new(StandardCursorType.Hand);
    private static readonly Cursor MoveCursor = new(StandardCursorType.SizeAll);

    private static readonly Cursor CrossCursor = new(StandardCursorType.Cross);

    private void UpdateCursor() => Cursor = _panning ? MoveCursor : _spaceDown ? HandCursor : IsPaintMode || IsCollisionEdit ? CrossCursor : Cursor.Default;

    /// <summary>Selection while dragging: the area added to (left) or cut out of (Shift+left) what was selected before.</summary>
    private void ApplyDrag(MapArea area)
    {
        if (_removing)
        {
            _removeArea = area;
            var rest = Subtract(_selectBase, area);
            Selection = rest.Count == 0 ? null : rest;
            InvalidateVisual();
        }
        // a tile that is already selected adds nothing (keeps the quote free of repeats)
        else if (_selectBase.Any(a => a.X <= area.X && a.Y <= area.Y && a.Right >= area.Right && a.Bottom >= area.Bottom))
            Selection = _selectBase.Count == 0 ? null : _selectBase;
        else Selection = [.. _selectBase, area];
    }

    /// <summary>The areas minus <paramref name="cut"/>: each area that overlaps it splits into up to 4 rectangles.</summary>
    private static List<MapArea> Subtract(IReadOnlyList<MapArea> areas, MapArea cut)
    {
        var result = new List<MapArea>();
        foreach (var a in areas)
        {
            int ix0 = Math.Max(a.X, cut.X), iy0 = Math.Max(a.Y, cut.Y), ix1 = Math.Min(a.Right, cut.Right), iy1 = Math.Min(a.Bottom, cut.Bottom);
            if (ix0 > ix1 || iy0 > iy1) { result.Add(a); continue; }
            if (a.Y < iy0) result.Add(new MapArea(a.X, a.Y, a.W, iy0 - a.Y));                       // above
            if (a.Bottom > iy1) result.Add(new MapArea(a.X, iy1 + 1, a.W, a.Bottom - iy1));         // below
            if (a.X < ix0) result.Add(new MapArea(a.X, iy0, ix0 - a.X, iy1 - iy0 + 1));             // left
            if (a.Right > ix1) result.Add(new MapArea(ix1 + 1, iy0, a.Right - ix1, iy1 - iy0 + 1)); // right
        }
        return result;
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        Hover = null;
        InvalidateVisual();   // the WASD badge follows the pointer
    }

    protected override void OnPointerEntered(PointerEventArgs e)
    {
        base.OnPointerEntered(e);
        InvalidateVisual();
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        if (Document is null) return;
        var current = EffectiveZoom;
        var next = e.Delta.Y > 0
            ? ZoomSteps.FirstOrDefault(z => z > current + 1e-6, ZoomSteps[^1])
            : ZoomSteps.LastOrDefault(z => z < current - 1e-6, ZoomSteps[0]);
        if (Math.Abs(next - current) < 1e-6) return;
        ZoomAround(e.GetPosition(this), current, next);
        _wheelZoom = true;
        try { SetCurrentValue(ZoomProperty, next); }
        finally { _wheelZoom = false; }
        _placed = true;
        e.Handled = true;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        // tool keys of the map section: V selects, and from Selecionar the brush keys pick a tool directly
        if (Painter is ProjectViewModel tools && (e.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Alt | KeyModifiers.Meta | KeyModifiers.Shift)) == 0)
        {
            MapTool? pick = e.Key == Key.V ? MapTool.Select
                : !tools.IsSelectTool ? null
                : tools.IsCollisionView ? e.Key switch
                {
                    Key.B => MapTool.Collision, Key.L => MapTool.CollisionFree, Key.D => MapTool.CollisionSlope, Key.C => MapTool.CollisionBox, _ => null,
                }
                : !tools.IsNormalView ? null
                : e.Key switch
                {
                    Key.B => MapTool.Brush, Key.R => MapTool.Rect, Key.F => MapTool.Fill, Key.E => MapTool.Eraser,
                    Key.I => MapTool.Picker, _ => null,
                };
            if (pick is { } t) { tools.MapTool = t; e.Handled = true; return; }
            if (e.Key == Key.Escape && IsPaintMode) { tools.MapTool = MapTool.Select; e.Handled = true; return; }
        }
        if (IsCollisionEdit && Collision is { } ce)
        {
            if (e.Key == Key.Z && e.KeyModifiers.HasFlag(KeyModifiers.Control)) { ce.CollisionUndo(); e.Handled = true; return; }
            if (e.Key is Key.Delete or Key.Back) { ce.DeleteSelectedBox(); e.Handled = true; return; }
            // Esc: drop the selected box, else leave collision mode (back to painting / selecting tiles)
            if (e.Key == Key.Escape) { ce.CollisionEscape(); e.Handled = true; return; }
            if ((e.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Alt | KeyModifiers.Meta)) == 0)
            {
                CollisionTool? tool = e.Key switch
                {
                    Key.B => CollisionTool.Block, Key.L => CollisionTool.Free, Key.D => CollisionTool.Slope, Key.C => CollisionTool.Box, _ => null,
                };
                if (tool is { } t) { ce.CollisionKey(t); e.Handled = true; return; }
            }
        }
        else if (IsPaintMode && Painter is { } p)
        {
            if (e.Key == Key.Z && e.KeyModifiers.HasFlag(KeyModifiers.Control)) { p.PaintUndo(); e.Handled = true; return; }
            if ((e.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Alt | KeyModifiers.Meta)) == 0)
            {
                PaintTool? tool = e.Key switch
                {
                    Key.B => PaintTool.Pencil, Key.R => PaintTool.Rect, Key.F => PaintTool.Fill,
                    Key.E => PaintTool.Eraser, Key.I => PaintTool.Picker, _ => null,
                };
                if (tool is { } t) { p.PaintKey(t); e.Handled = true; return; }
            }
        }
        if (e.Key == Key.Escape && Selection is not null)
        {
            Selection = null;
            e.Handled = true;
        }
    }

    /// <summary>Centers the view on a cell (keeps the zoom).</summary>
    public void CenterOn(int x, int y)
    {
        if (Document is not { } doc) return;
        var zoom = EffectiveZoom;
        _offset = new Point(Math.Round(Bounds.Width / 2 - (x + 0.5) * doc.TileWidth * zoom),
                            Math.Round(Bounds.Height / 2 - (y + 0.5) * doc.TileHeight * zoom));
        _placed = true;
        Dispatcher.UIThread.Post(InvalidateVisual);
    }
}
