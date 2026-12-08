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
    // the tool under the cursor (Tiled's look): blue highlight on the map, red off it; the selection in blue at half
    public static readonly IBrush BrushFill = new SolidColorBrush(Color.FromArgb(64, 0x00, 0x71, 0xe3));
    public static readonly IPen BrushPen = new Pen(new SolidColorBrush(Color.FromRgb(0x00, 0x71, 0xe3)), 1);
    public static readonly IBrush OffMapFill = new SolidColorBrush(Color.FromArgb(64, 0xff, 0x00, 0x00));
    public static readonly IPen OffMapPen = new Pen(new SolidColorBrush(Color.FromRgb(0xff, 0x00, 0x00)), 1);
    public static readonly IBrush SelectedFill = new SolidColorBrush(Color.FromArgb(128, 0x00, 0x71, 0xe3));
    public static readonly IPen SelectedPen = new Pen(new SolidColorBrush(Color.FromArgb(0xe0, 0x00, 0x71, 0xe3)), 1);
    /// <summary>Destaque da camada atual: what is under the current layer darkens.</summary>
    public static readonly IBrush HighlightDim = new SolidColorBrush(Color.FromArgb(153, 0, 0, 0));
    public static readonly IBrush PaintShapeFill = new SolidColorBrush(Color.FromArgb(0x40, 0x5c, 0xd8, 0xff));
    public static readonly IPen ErasePen = new Pen(new SolidColorBrush(Color.FromArgb(0xd0, 0xff, 0x5c, 0x5c)), 1.5);
    // collision: ground walls, cells blocked by hand, cells freed by hand, boxes in pixels
    // keyboard badge: who gets the map keys (this map / a text box / nobody)
    public static readonly IPen KeysFramePen = new Pen(new SolidColorBrush(Color.FromArgb(0xd0, 0x00, 0x71, 0xe3)), 2);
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
/// The whole map in real size, with Tiled's canvas: layers composited from their own PNGs (so each can be hidden), the
/// wheel scrolls (Shift sideways) and Ctrl+wheel zooms at the cursor through Tiled's zoom levels (a preference swaps
/// them), middle button or Space+drag pans, the arrows scroll smoothly, Tiled's grid (Ctrl+G) and the current layer
/// highlight (H). The tools (ProjectViewModel.TileTools) get the pointer and the keys; the canvas draws what they show:
/// the brush under the cursor (tiles at 75%, blue highlight, red off the map) and the selection.
/// </summary>
public sealed class MapCanvas : Control
{
    /// <summary>Tiled's zoom levels (screen pixels per map pixel).</summary>
    public static IReadOnlyList<double> ZoomLevels => ProjectViewModel.MapZoomLevels;
    private const double MinZoom = 1.0 / 64, MaxZoom = 256;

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
    /// <summary>Selected cells (the selection tools set it), drawn over the map.</summary>
    public static readonly StyledProperty<IReadOnlyList<MapArea>?> SelectionProperty =
        AvaloniaProperty.Register<MapCanvas, IReadOnlyList<MapArea>?>(nameof(Selection), defaultBindingMode: BindingMode.TwoWay);
    public static readonly StyledProperty<MapArea?> HoverProperty =
        AvaloniaProperty.Register<MapCanvas, MapArea?>(nameof(Hover), defaultBindingMode: BindingMode.TwoWay);
    /// <summary>The map tools: they get the pointer and the keys, the canvas draws their brush.</summary>
    public static readonly StyledProperty<IMapPainter?> PainterProperty =
        AvaloniaProperty.Register<MapCanvas, IMapPainter?>(nameof(Painter));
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

    /// <summary>Right click on a cell the tool in hand does nothing with (the view opens the tile menu there).</summary>
    public event Action<MapCanvas, int, int, Point>? CellMenuRequested;

    public MapDocument? Document { get => GetValue(DocumentProperty); set => SetValue(DocumentProperty, value); }
    public IReadOnlyCollection<string>? HiddenLayers { get => GetValue(HiddenLayersProperty); set => SetValue(HiddenLayersProperty, value); }
    public double Zoom { get => GetValue(ZoomProperty); set => SetValue(ZoomProperty, value); }
    public bool ShowGrid { get => GetValue(ShowGridProperty); set => SetValue(ShowGridProperty, value); }
    public string? Backdrop { get => GetValue(BackdropProperty); set => SetValue(BackdropProperty, value); }
    public IReadOnlyList<MapArea>? Selection { get => GetValue(SelectionProperty); set => SetValue(SelectionProperty, value); }
    public MapArea? Hover { get => GetValue(HoverProperty); set => SetValue(HoverProperty, value); }
    public IMapPainter? Painter { get => GetValue(PainterProperty); set => SetValue(PainterProperty, value); }
    public ICollisionEditor? Collision { get => GetValue(CollisionProperty); set => SetValue(CollisionProperty, value); }
    public bool ShowCollision { get => GetValue(ShowCollisionProperty); set => SetValue(ShowCollisionProperty, value); }
    public bool CollisionMode { get => GetValue(CollisionModeProperty); set => SetValue(CollisionModeProperty, value); }
    public IReliefView? Relief { get => GetValue(ReliefProperty); set => SetValue(ReliefProperty, value); }
    public bool ShowRelief { get => GetValue(ShowReliefProperty); set => SetValue(ShowReliefProperty, value); }

    private WriteableBitmap? _reliefBitmap;   // one pixel per cell, rebuilt when the relief changes
    private int _reliefBuilt = -1;
    private bool IsCollisionEdit => CollisionMode && Collision is not null;

    /// <summary>Scale actually used in the last render ("Ajustar" resolves to it).</summary>
    public double EffectiveZoom { get; private set; } = 1;

    private readonly BitmapCache _bitmaps = new();
    private readonly BitmapCache _tileset = new();
    private Point _offset;              // screen position of the map's top-left corner
    private bool _placed;               // offset chosen for the current document size
    private string? _placedMap;         // "capitulo1" for out/capitulo1-v89.png: versions share the camera

    private static string MapKey(string imagePath) =>
        System.Text.RegularExpressions.Regex.Replace(System.IO.Path.GetFileNameWithoutExtension(imagePath), @"-v\d+$", "");

    // camera drag (middle button, Space+left)
    private Point? _press;
    private Point _pressOffset;
    private bool _panning;
    private bool _spaceDown;            // Space held over the map: open hand, left drag pans
    private bool _wheelZoom;            // zoom changed here: already anchored where it should be
    // the buttons the tool took (it gets their release)
    private bool _toolLeft, _toolRight;
    private Point? _pointerAt;          // last pointer position over the canvas
    private KeyModifiers _mods;

    static MapCanvas()
    {
        AffectsRender<MapCanvas>(DocumentProperty, HiddenLayersProperty, ZoomProperty, ShowGridProperty, BackdropProperty,
            SelectionProperty, HoverProperty, ShowCollisionProperty, CollisionModeProperty, ShowReliefProperty);
        FocusableProperty.OverrideDefaultValue<MapCanvas>(true);
    }

    public MapCanvas()
    {
        ClipToBounds = true;
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == DocumentProperty)
        {
            var doc = Document;
            _bitmaps.Retain(doc?.Layers.Select(l => l.ImagePath) ?? []);
            // any new version of the same map (even a bigger one, or after a reload that briefly had no map)
            // keeps the camera where the user left it; only a different map recenters
            if (doc is not null)
            {
                var key = MapKey(doc.ImagePath);
                if (key != _placedMap) _placed = false;
                _placedMap = key;
            }
        }
        else if (change.Property == CollisionModeProperty) UpdateCursor();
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
            // zoom from the combo box or the keys: keep the center of the view still
            var newZoom = Zoom > 0 ? Zoom : FitZoom();
            var old = oldZoom > 0 ? oldZoom : EffectiveZoom;
            if (_placed && old > 0) ZoomAround(new Point(Bounds.Width / 2, Bounds.Height / 2), old, newZoom);
            EffectiveZoom = newZoom;        // before the next render: keys and the pointer use it at once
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

    /// <summary>Tiled's "fit": 95% of the view, any scale.</summary>
    private double FitZoom()
    {
        if (Document is not { PixelWidth: > 0, PixelHeight: > 0 } d || Bounds.Width <= 0) return 1;
        var z = 0.95 * Math.Min(Bounds.Width / d.PixelWidth, Bounds.Height / d.PixelHeight);
        return Math.Clamp(z, MinZoom, MaxZoom);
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
        }
        var dest = new Rect(_offset.X, _offset.Y, doc.PixelWidth * zoom, doc.PixelHeight * zoom);
        DrawLayers(context, doc, zoom, dest);

        double tw = doc.TileWidth * zoom, th = doc.TileHeight * zoom;
        // only the cells on screen
        var x0 = Math.Max(0, (int)Math.Floor(-_offset.X / tw));
        var y0 = Math.Max(0, (int)Math.Floor(-_offset.Y / th));
        var x1 = Math.Min(doc.Width - 1, (int)Math.Ceiling((bounds.Width - _offset.X) / tw));
        var y1 = Math.Min(doc.Height - 1, (int)Math.Ceiling((bounds.Height - _offset.Y) / th));

        if (ShowRelief && Relief is { } relief) DrawRelief(context, doc, relief, dest, tw, th, x0, y0, x1, y1);
        if (Painter is { PaintPreview.Count: > 0 } painter) DrawPaintPreview(context, doc, painter, tw, th, bounds);
        if (Collision is { } col && (ShowCollision || IsCollisionEdit) && col.Collision is { } cmap)
            DrawCollision(context, doc, col, cmap, zoom, tw, th, x0, y0, x1, y1, bounds);
        if (Selection is { Count: > 0 } sel) DrawSelection(context, doc, sel, tw, th, x0, y0, x1, y1);
        if (Painter?.Brush is { Cells.Count: > 0 } brush) DrawBrush(context, doc, brush, tw, th, bounds);
        if (ShowGrid) DrawGrid(context, doc, tw, th, x0, y0, x1, y1, bounds);
        DrawKeyboardBadge(context, bounds);
    }

    /// <summary>
    /// The visible layers; with the current layer highlighted (H), the ones above it at 40% and a dark veil under it.
    /// </summary>
    private void DrawLayers(DrawingContext context, MapDocument doc, double zoom, Rect dest)
    {
        var hidden = HiddenLayers;
        var highlight = -1;
        if (Painter?.HighlightLayer is { } hl)
            for (var i = 0; i < doc.Layers.Count; i++)
                if (doc.Layers[i].Name == hl) highlight = i;
        if (highlight < 0 && Composite(doc, zoom) is { } comp)
        {
            // zoomed out: the visible layers already scaled down into one bitmap, drawn 1:1 (cheap to pan)
            using (CanvasPaint.Pixelated(context))
                context.DrawImage(comp, new Rect(0, 0, comp.PixelSize.Width, comp.PixelSize.Height),
                    new Rect(_offset.X, _offset.Y, comp.PixelSize.Width, comp.PixelSize.Height));
            return;
        }
        using (CanvasPaint.Pixelated(context))
            for (var i = 0; i < doc.Layers.Count; i++)
            {
                var layer = doc.Layers[i];
                if (i == highlight) context.FillRectangle(CanvasPaint.HighlightDim, dest);
                if (hidden?.Contains(layer.Name) == true || _bitmaps.Get(layer.ImagePath) is not { } bmp) continue;
                var src = new Rect(0, 0, bmp.PixelSize.Width, bmp.PixelSize.Height);
                if (highlight >= 0 && i > highlight)
                    using (context.PushOpacity(0.4))
                        context.DrawImage(bmp, src, dest);
                else context.DrawImage(bmp, src, dest);
            }
    }

    /// <summary>
    /// Tiled's grid: dashed lines that fade out as the cells get small, stronger every 10 cells, and the map's border.
    /// </summary>
    private void DrawGrid(DrawingContext context, MapDocument doc, double tw, double th, int x0, int y0, int x1, int y1, Rect bounds)
    {
        static double Fade(double size) => Math.Clamp((size - 3) / 17, 0, 1);
        var minor = Fade(Math.Min(tw, th));
        var major = Fade(Math.Min(tw, th) * 10);
        double Sx(int x) => Math.Round(_offset.X + x * tw) + 0.5;
        double Sy(int y) => Math.Round(_offset.Y + y * th) + 0.5;
        var top = Math.Max(Sy(0), 0);
        var bottom = Math.Min(Sy(doc.Height), bounds.Height);
        var left = Math.Max(Sx(0), 0);
        var right = Math.Min(Sx(doc.Width), bounds.Width);
        if (minor > 0 || major > 0)
        {
            var minorPen = new Pen(new SolidColorBrush(Color.FromArgb((byte)(96 * minor), 0, 0, 0)), 1, new DashStyle([2, 2], 0));
            var majorPen = new Pen(new SolidColorBrush(Color.FromArgb((byte)Math.Min(255, 96 * minor + 96 * major), 0, 0, 0)), 1, new DashStyle([2, 2], 0));
            for (var x = x0; x <= x1 + 1; x++)
            {
                var isMajor = x % 10 == 0;
                if (!isMajor && minor <= 0) continue;
                context.DrawLine(isMajor ? majorPen : minorPen, new Point(Sx(x), top), new Point(Sx(x), bottom));
            }
            for (var y = y0; y <= y1 + 1; y++)
            {
                var isMajor = y % 10 == 0;
                if (!isMajor && minor <= 0) continue;
                context.DrawLine(isMajor ? majorPen : minorPen, new Point(left, Sy(y)), new Point(right, Sy(y)));
            }
        }
        context.DrawRectangle(null, new Pen(new SolidColorBrush(Color.FromArgb(96, 0, 0, 0)), 1),
            new Rect(Sx(0), Sy(0), Sx(doc.Width) - Sx(0), Sy(doc.Height) - Sy(0)));
    }

    /// <summary>
    /// The tool under the cursor: the tiles it would paint at 75%, the cells it touches in blue (red where they fall
    /// off the map).
    /// </summary>
    private void DrawBrush(DrawingContext context, MapDocument doc, MapBrush brush, double tw, double th, Rect bounds)
    {
        if (brush.Tiles.Count > 0 && _tileset.Get(doc.TilesetPath) is { } tileset)
            using (CanvasPaint.Pixelated(context))
            using (context.PushOpacity(0.75))
                foreach (var ((x, y), t) in brush.Tiles)
                {
                    if (t < 0 || t >= doc.TileCount) continue;
                    var r = new Rect(Math.Round(_offset.X + x * tw), Math.Round(_offset.Y + y * th), Math.Ceiling(tw), Math.Ceiling(th));
                    if (!r.Intersects(bounds)) continue;
                    var (ox, oy) = doc.TileOrigin(t);
                    context.DrawImage(tileset, new Rect(ox, oy, doc.TileWidth, doc.TileHeight), r);
                }
        var cells = brush.Cells as ISet<(int X, int Y)> ?? brush.Cells.ToHashSet();
        // only the part on screen (plus a ring, so edges at the border are right)
        int sx0 = (int)Math.Floor(-_offset.X / tw) - 1, sy0 = (int)Math.Floor(-_offset.Y / th) - 1;
        int sx1 = (int)Math.Ceiling((bounds.Width - _offset.X) / tw) + 1, sy1 = (int)Math.Ceiling((bounds.Height - _offset.Y) / th) + 1;
        int bx0 = int.MaxValue, by0 = int.MaxValue, bx1 = int.MinValue, by1 = int.MinValue;
        var anyOff = false;
        foreach (var (x, y) in cells)
        {
            bx0 = Math.Min(bx0, x); by0 = Math.Min(by0, y); bx1 = Math.Max(bx1, x); by1 = Math.Max(by1, y);
            anyOff |= !doc.IsInside(x, y);
        }
        bx0 = Math.Max(bx0, sx0); by0 = Math.Max(by0, sy0); bx1 = Math.Min(bx1, sx1); by1 = Math.Min(by1, sy1);
        if (bx1 < bx0 || by1 < by0) return;
        DrawRegion(context, (x, y) => cells.Contains((x, y)) && doc.IsInside(x, y), bx0, by0, bx1, by1, tw, th,
            CanvasPaint.BrushFill, CanvasPaint.BrushPen);
        if (anyOff)
            DrawRegion(context, (x, y) => cells.Contains((x, y)) && !doc.IsInside(x, y), bx0, by0, bx1, by1, tw, th,
                CanvasPaint.OffMapFill, CanvasPaint.OffMapPen);
    }

    /// <summary>The selection as one shape: filled once, outlined only where it ends.</summary>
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
        DrawRegion(context, (x, y) => x >= gx0 && x <= gx1 && y >= gy0 && y <= gy1 && inside[(y - gy0) * gw + x - gx0],
            gx0, gy0, gx1, gy1, tw, th, CanvasPaint.SelectedFill, CanvasPaint.SelectedPen);
    }

    /// <summary>
    /// A set of cells as one shape: one rectangle per horizontal run, and the outline only between a cell in it and one
    /// out of it, joined into long segments.
    /// </summary>
    private void DrawRegion(DrawingContext context, Func<int, int, bool> inside, int gx0, int gy0, int gx1, int gy1,
        double tw, double th, IBrush fill, IPen pen)
    {
        double Sx(int x) => Math.Round(_offset.X + x * tw);
        double Sy(int y) => Math.Round(_offset.Y + y * th);
        bool In(int x, int y) => x >= gx0 && x <= gx1 && y >= gy0 && y <= gy1 && inside(x, y);
        for (var y = gy0; y <= gy1; y++)
            for (var x = gx0; x <= gx1; x++)
            {
                if (!In(x, y)) continue;
                var end = x;
                while (In(end + 1, y)) end++;
                context.FillRectangle(fill, new Rect(Sx(x), Sy(y), Sx(end + 1) - Sx(x), Sy(y + 1) - Sy(y)));
                x = end;
            }
        for (var y = gy0; y <= gy1 + 1; y++)
            for (var x = gx0; x <= gx1; x++)
            {
                if (In(x, y - 1) == In(x, y)) continue;
                var end = x;
                while (end + 1 <= gx1 && In(end + 1, y - 1) != In(end + 1, y) && In(end + 1, y) == In(x, y)) end++;
                context.DrawLine(pen, new Point(Sx(x), Sy(y) + 0.5), new Point(Sx(end + 1) + 1, Sy(y) + 0.5));
                x = end;
            }
        for (var x = gx0; x <= gx1 + 1; x++)
            for (var y = gy0; y <= gy1; y++)
            {
                if (In(x - 1, y) == In(x, y)) continue;
                var end = y;
                while (end + 1 <= gy1 && In(x - 1, end + 1) != In(x, end + 1) && In(x, end + 1) == In(x, y)) end++;
                context.DrawLine(pen, new Point(Sx(x) + 0.5, Sy(y)), new Point(Sx(x) + 0.5, Sy(end + 1) + 1));
                y = end;
            }
    }

    /// <summary>
    /// Who gets the map keys (tools, arrows) right now: this map (frame only), a text box (amber "digitando"),
    /// or nobody yet (grey hint). Drawn over the view's bottom-left corner.
    /// </summary>
    private void DrawKeyboardBadge(DrawingContext context, Rect bounds)
    {
        if (bounds.Width < 160 || bounds.Height < 60) return;
        string text;
        IBrush back, fore;
        if (KeysActive)
        {
            // the frame alone says the map has the keys
            context.DrawRectangle(null, CanvasPaint.KeysFramePen, bounds.Deflate(1));
            return;
        }
        if (TextBoxHasFocus)
        {
            text = IsPointerOver ? "Digitando no campo de texto · mexa o mouse no mapa para os atalhos" : "Digitando no campo de texto · os atalhos do mapa esperam";
            back = CanvasPaint.KeysTypingBack;
            fore = CanvasPaint.KeysTypingFore;
        }
        else
        {
            text = "Passe o mouse ou clique no mapa para usar os atalhos";
            back = CanvasPaint.KeysOffBack;
            fore = CanvasPaint.KeysOffFore;
        }
        var ft = new FormattedText(text, System.Globalization.CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
            CanvasPaint.BadgeFace, 11.5, fore);
        var r = new Rect(10, bounds.Height - ft.Height - 18, ft.Width + 20, ft.Height + 8);
        context.DrawRectangle(back, null, r, 6, 6);
        context.DrawText(ft, new Point(r.X + 10, r.Y + 4));
    }

    /// <summary>Cells written and not drawn by a rendered version yet: the tile each will draw (an X where it was erased).</summary>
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

    private Rect AreaRect(MapArea a, double tw, double th) =>
        new(Math.Round(_offset.X + a.X * tw), Math.Round(_offset.Y + a.Y * th), Math.Max(2, a.W * tw), Math.Max(2, a.H * th));

    /// <summary>The cell under a screen point, inside the map or not.</summary>
    private (int X, int Y)? AnyCellAt(Point p)
    {
        if (Document is not { } doc) return null;
        var zoom = EffectiveZoom;
        return ((int)Math.Floor((p.X - _offset.X) / (doc.TileWidth * zoom)), (int)Math.Floor((p.Y - _offset.Y) / (doc.TileHeight * zoom)));
    }

    private (int X, int Y)? CellAt(Point p) => AnyCellAt(p) is { } c && Document!.IsInside(c.X, c.Y) ? c : null;

    private MapPointer PointerAt(Point p, KeyModifiers mods)
    {
        var doc = Document!;
        var zoom = EffectiveZoom;
        double px = (p.X - _offset.X) / zoom, py = (p.Y - _offset.Y) / zoom;
        return new MapPointer((int)Math.Floor(px / doc.TileWidth), (int)Math.Floor(py / doc.TileHeight), px, py, p.X, p.Y, mods);
    }

    // ------------------------------------------------------------------ pointer

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        // coming from a text box (typing in the chat), a click on the map only takes the keys; the next click acts.
        // From the palette, the tools or the layers it acts at once: choosing a tile and painting is one gesture.
        if (TextBoxHasFocus || _focusedByHover)
        {
            Focus();
            _focusedByHover = false;
            e.Handled = true;
            return;
        }
        if (!IsFocused) Focus();
        var point = e.GetCurrentPoint(this);
        var props = point.Properties;
        var pos = point.Position;
        _pointerAt = pos;
        _mods = e.KeyModifiers;
        e.Handled = true;
        if (Document is null) return;
        var kind = props.PointerUpdateKind;
        // middle button, or Space + left: the camera
        if (kind == PointerUpdateKind.MiddleButtonPressed || kind == PointerUpdateKind.LeftButtonPressed && _spaceDown)
        {
            StartPan(pos);
            e.Pointer.Capture(this);
            return;
        }
        if (Painter is not { } tools || _panning) return;
        if (kind == PointerUpdateKind.LeftButtonPressed)
        {
            if (tools.ToolPress(PointerAt(pos, e.KeyModifiers), MouseButton.Left)) _toolLeft = true;
        }
        else if (kind == PointerUpdateKind.RightButtonPressed)
        {
            if (tools.ToolPress(PointerAt(pos, e.KeyModifiers), MouseButton.Right)) _toolRight = true;
            else if (!_toolLeft && CellAt(pos) is { } cell) CellMenuRequested?.Invoke(this, cell.X, cell.Y, pos);
        }
        if (_toolLeft || _toolRight) e.Pointer.Capture(this);
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        TakeKeysOnHover();
        var p = e.GetPosition(this);
        _pointerAt = p;
        _mods = e.KeyModifiers;
        Hover = CellAt(p) is { } c ? new MapArea(c.X, c.Y, 1, 1) : null;
        if (_panning && _press is { } start)
        {
            _offset = new Point(Math.Round(_pressOffset.X + p.X - start.X), Math.Round(_pressOffset.Y + p.Y - start.Y));
            _placed = true;
            InvalidateVisual();
            return;
        }
        if (Document is not null) Painter?.ToolMove(PointerAt(p, e.KeyModifiers));
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        var p = e.GetPosition(this);
        _pointerAt = p;
        var kind = e.GetCurrentPoint(this).Properties.PointerUpdateKind;
        if (_panning && (kind == PointerUpdateKind.MiddleButtonReleased || kind == PointerUpdateKind.LeftButtonReleased))
        {
            _panning = false;
            _press = null;
        }
        if (Document is not null && Painter is { } tools)
        {
            if (kind == PointerUpdateKind.LeftButtonReleased && _toolLeft)
            {
                _toolLeft = false;
                tools.ToolRelease(PointerAt(p, e.KeyModifiers), MouseButton.Left);
            }
            else if (kind == PointerUpdateKind.RightButtonReleased && _toolRight)
            {
                _toolRight = false;
                tools.ToolRelease(PointerAt(p, e.KeyModifiers), MouseButton.Right);
            }
            // the view may have moved under the pointer (pan): the tool follows it
            if (!_panning) tools.ToolMove(PointerAt(p, e.KeyModifiers));
        }
        if (!_panning && !_toolLeft && !_toolRight) e.Pointer.Capture(null);
        UpdateCursor();
        InvalidateVisual();
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        // the window lost the pointer mid-stroke (another window, a menu): the stroke ends where it was
        if (Document is not null && Painter is { } tools && _pointerAt is { } p)
        {
            if (_toolLeft) tools.ToolRelease(PointerAt(p, _mods), MouseButton.Left);
            if (_toolRight) tools.ToolRelease(PointerAt(p, _mods), MouseButton.Right);
        }
        _toolLeft = _toolRight = false;
        _panning = false;
        _press = null;
        UpdateCursor();
    }

    private void StartPan(Point at)
    {
        _panning = true;
        _press = at;
        _pressOffset = _offset;
        UpdateCursor();
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        Hover = null;
        _pointerAt = null;
        if (!_toolLeft && !_toolRight) Painter?.ToolLeave();
        InvalidateVisual();   // the keys badge follows the pointer
    }

    protected override void OnPointerEntered(PointerEventArgs e)
    {
        base.OnPointerEntered(e);
        InvalidateVisual();
    }

    /// <summary>The view moved under a still pointer (wheel, arrows, zoom): the tool gets the new cell.</summary>
    private void PointerFollows()
    {
        if (_pointerAt is not { } p || Document is null || _panning) return;
        var c = CellAt(p);
        Hover = c is { } cell ? new MapArea(cell.X, cell.Y, 1, 1) : null;
        Painter?.ToolMove(PointerAt(p, _mods));
    }

    // ------------------------------------------------------------------ wheel: scroll, Shift sideways, Ctrl zoom (Tiled)

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        if (Document is null) return;
        e.Handled = true;
        var ctrl = (e.KeyModifiers & KeyModifiers.Control) != 0;
        if (ctrl != AssetsCraft.Desktop.Appearance.WheelZooms)
        {
            var d = Math.Abs(e.Delta.Y) >= Math.Abs(e.Delta.X) ? e.Delta.Y : e.Delta.X;
            if (d == 0) return;
            var current = EffectiveZoom;
            // a notch steps through the levels; a touchpad's small deltas zoom smoothly
            var next = Math.Abs(d) >= 1 ? StepZoom(current, d > 0 ? 1 : -1)
                : d > 0 ? current * (1 + 0.3 * Math.Abs(d)) : current / (1 + 0.3 * Math.Abs(d));
            SetZoomAt(e.GetPosition(this), Math.Round(Math.Clamp(next, MinZoom, MaxZoom), 4));
            return;
        }
        // 3 lines of 1/20 of the view per notch, as a scroll view
        double dx = e.Delta.X, dy = e.Delta.Y;
        if ((e.KeyModifiers & KeyModifiers.Shift) != 0 && dx == 0) (dx, dy) = (dy, 0);
        _offset = new Point(Math.Round(_offset.X + dx * 3 * Bounds.Width / 20), Math.Round(_offset.Y + dy * 3 * Bounds.Height / 20));
        _placed = true;
        InvalidateVisual();
        PointerFollows();
    }

    /// <summary>The next of Tiled's zoom levels up (+1) or down (−1) from <paramref name="current"/>.</summary>
    public static double StepZoom(double current, int direction) => direction > 0
        ? ZoomLevels.FirstOrDefault(z => z > current + 1e-6, Math.Min(MaxZoom, current))
        : ZoomLevels.LastOrDefault(z => z < current - 1e-6, Math.Max(MinZoom, current));

    private void SetZoomAt(Point anchor, double next)
    {
        var current = EffectiveZoom;
        if (Math.Abs(next - current) < 1e-6) return;
        ZoomAround(anchor, current, next);
        _wheelZoom = true;
        try { SetCurrentValue(ZoomProperty, next); }
        finally { _wheelZoom = false; }
        EffectiveZoom = next;   // two notches in one frame: the second steps from here
        _placed = true;
        InvalidateVisual();
        PointerFollows();
    }

    private void ZoomAtCenter(double next) => SetZoomAt(new Point(Bounds.Width / 2, Bounds.Height / 2), next);

    // ------------------------------------------------------------------ keys (tracked on the whole window)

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

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        _top?.RemoveHandler(KeyDownEvent, OnTopKeyDown);
        _top?.RemoveHandler(KeyUpEvent, OnTopKeyUp);
        _top?.RemoveHandler(GotFocusEvent, OnTopFocusChanged);
        _top?.RemoveHandler(LostFocusEvent, OnTopFocusChanged);
        if (_top is not null) _top.LostFocus -= OnTopLostFocus;
        _top = null;
        _arrows.Clear();
        DropComposite();
        _bitmaps.Dispose();
        _tileset.Dispose();
    }

    // focus moved anywhere in the window: the keys badge may change (map ↔ text box)
    private void OnTopFocusChanged(object? sender, Avalonia.Interactivity.RoutedEventArgs e) =>
        Dispatcher.UIThread.Post(InvalidateVisual, DispatcherPriority.Render);

    /// <summary>A text box has the keyboard: letters go into it, not to the map.</summary>
    private bool TextBoxHasFocus => _top?.FocusManager?.GetFocusedElement() is TextBox;

    /// <summary>The map keys (tools, arrows, zoom) go to this map now: no text box typing, the map focused or under the pointer.</summary>
    private bool KeysActive => IsEffectivelyVisible && Document is not null && !TextBoxHasFocus
                               && (IsFocused || IsPointerOver || _toolLeft || _toolRight || _panning);

    private long _lastTypedAt;
    private bool _focusedByHover;

    /// <summary>
    /// Pointer moving over the map takes the keyboard from a text box, so the keys work without a click.
    /// Not while typing: a key in the text box less than a second ago keeps the focus there.
    /// The first click after a hover focus still only arms the map (same as a click on an unfocused map).
    /// </summary>
    private void TakeKeysOnHover()
    {
        if (IsFocused || !IsEffectivelyVisible || _top is null) return;
        if (Environment.TickCount64 - _lastTypedAt < 1000) return;
        if (!TextBoxHasFocus) return;   // nothing typed into: the keys already follow the pointer
        _focusedByHover = Focus();
        InvalidateVisual();
    }

    protected override void OnLostFocus(Avalonia.Interactivity.RoutedEventArgs e)
    {
        base.OnLostFocus(e);
        _focusedByHover = false;
    }

    private static KeyModifiers ModifierOf(Key key) => key switch
    {
        Key.LeftShift or Key.RightShift => KeyModifiers.Shift,
        Key.LeftCtrl or Key.RightCtrl => KeyModifiers.Control,
        Key.LeftAlt or Key.RightAlt => KeyModifiers.Alt,
        _ => KeyModifiers.None,
    };

    private void OnTopKeyDown(object? sender, KeyEventArgs e)
    {
        if (TextBoxHasFocus) _lastTypedAt = Environment.TickCount64;
        if (!KeysActive) return;
        if (ModifierOf(e.Key) is var mod && mod != KeyModifiers.None)
        {
            _mods = e.KeyModifiers | mod;
            Painter?.ToolModifiers(_mods);
            return;
        }
        _mods = e.KeyModifiers;
        if (e.Handled) return;
        var ctrl = (e.KeyModifiers & KeyModifiers.Control) != 0;
        var alt = (e.KeyModifiers & KeyModifiers.Alt) != 0;
        switch (e.Key)
        {
            case Key.Space:
                if (!_spaceDown)
                {
                    _spaceDown = true;
                    // Space while a stroke is down: the camera takes over from here (the stroke waits)
                    if ((_toolLeft || _toolRight) && _pointerAt is { } at) StartPan(at);
                    UpdateCursor();
                }
                e.Handled = true;   // don't press a focused button
                return;
            case Key.Left or Key.Right or Key.Up or Key.Down when !ctrl && !alt:
                if (_arrows.Count == 0) _arrowOffset = new Vector(_offset.X, _offset.Y);
                _arrows.Add(e.Key);
                StartArrows();
                e.Handled = true;
                return;
            case Key.C when alt && !ctrl:
                if (Hover is { } h) _ = _top?.Clipboard?.SetTextAsync($"{h.X}, {h.Y}");
                e.Handled = true;
                return;
        }
        if (Painter?.ToolKey(e.Key, e.KeyModifiers) == true)
        {
            e.Handled = true;
            return;
        }
        // zoom: + and − at the center of the view, Ctrl+0 real size, Ctrl+/ fit
        var shiftOnly = (e.KeyModifiers & ~KeyModifiers.Shift) == KeyModifiers.None;
        if (shiftOnly && e.Key is Key.OemPlus or Key.Add) { ZoomAtCenter(StepZoom(EffectiveZoom, 1)); e.Handled = true; }
        else if (shiftOnly && e.Key is Key.OemMinus or Key.Subtract) { ZoomAtCenter(StepZoom(EffectiveZoom, -1)); e.Handled = true; }
        else if (ctrl && e.Key is Key.D0 or Key.NumPad0) { ZoomAtCenter(1); e.Handled = true; }
        else if (ctrl && e.Key is Key.Oem2 or Key.Divide or Key.AbntC1)
        {
            SetCurrentValue(ZoomProperty, 0d);
            e.Handled = true;
        }
    }

    private void OnTopKeyUp(object? sender, KeyEventArgs e)
    {
        if (ModifierOf(e.Key) is var mod && mod != KeyModifiers.None)
        {
            _mods = e.KeyModifiers & ~mod;
            if (KeysActive) Painter?.ToolModifiers(_mods);
            return;
        }
        if (_arrows.Remove(e.Key)) { e.Handled = true; return; }
        if (e.Key != Key.Space || !_spaceDown) return;
        _spaceDown = false;
        UpdateCursor();
        e.Handled = true;
    }

    private void OnTopLostFocus(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (_top?.IsKeyboardFocusWithin == true) return;
        _spaceDown = false;
        _arrows.Clear();
        if (_mods != KeyModifiers.None)
        {
            _mods = KeyModifiers.None;
            Painter?.ToolModifiers(_mods);
        }
        UpdateCursor();
    }

    // ------------------------------------------------------------------ arrows: smooth scroll while held (0.5 px/ms)

    private const double ArrowSpeed = 500;   // screen pixels per second
    private readonly HashSet<Key> _arrows = [];
    private bool _arrowsRunning;
    private readonly System.Diagnostics.Stopwatch _arrowClock = new();
    private Vector _arrowOffset;

    private static (int X, int Y)? ArrowDirection(Key key) => key switch
    {
        Key.Up => (0, 1),       // view up = map moves down
        Key.Down => (0, -1),
        Key.Left => (1, 0),
        Key.Right => (-1, 0),
        _ => null,
    };

    // one step per screen frame (vsync), not a timer: smooth and in step with the redraw
    private void StartArrows()
    {
        if (_arrowsRunning || _top is null) return;
        _arrowsRunning = true;
        _arrowClock.Restart();
        _top.RequestAnimationFrame(OnArrowFrame);
    }

    private void OnArrowFrame(TimeSpan _)
    {
        if (!StepArrows() || _top is null) { _arrowsRunning = false; return; }
        _top.RequestAnimationFrame(OnArrowFrame);
    }

    private bool StepArrows()
    {
        if (_arrows.Count == 0 || Document is null || !IsEffectivelyVisible)
        {
            _arrows.Clear();
            return false;
        }
        var dt = Math.Min(0.05, _arrowClock.Elapsed.TotalSeconds);
        _arrowClock.Restart();
        double dx = 0, dy = 0;
        foreach (var k in _arrows)
            if (ArrowDirection(k) is { } d) { dx += d.X; dy += d.Y; }
        if (dx == 0 && dy == 0) return true;
        // the view may have moved by other means (drag, wheel) since the last step
        if (Math.Round(_arrowOffset.X) != _offset.X || Math.Round(_arrowOffset.Y) != _offset.Y) _arrowOffset = new Vector(_offset.X, _offset.Y);
        var step = ArrowSpeed * dt;
        _arrowOffset += new Vector(dx * step, dy * step);
        _offset = new Point(Math.Round(_arrowOffset.X), Math.Round(_arrowOffset.Y));
        _placed = true;
        InvalidateVisual();
        PointerFollows();
        return true;
    }

    private static readonly Cursor OpenHandCursor = new(StandardCursorType.Hand);
    private static readonly Cursor MoveCursor = new(StandardCursorType.SizeAll);

    private void UpdateCursor() => Cursor = _panning ? MoveCursor : _spaceDown ? OpenHandCursor : Cursor.Default;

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
