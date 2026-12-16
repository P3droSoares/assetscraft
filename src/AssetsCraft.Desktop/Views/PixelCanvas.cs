using Avalonia.Threading;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using AssetsCraft.Desktop.ViewModels;

namespace AssetsCraft.Desktop.Views;

/// <summary>
/// Canvas of the pixel editor: the image scaled with nearest neighbour on a checkerboard, pixel and frame grids,
/// selection marquee and brush preview. Left/right buttons paint with the primary/secondary color; middle button
/// or Space+drag pans; the wheel zooms around the pointer.
/// </summary>
public sealed class PixelCanvas : Control
{
    public static readonly StyledProperty<PixelEditorDocument?> DocumentProperty =
        AvaloniaProperty.Register<PixelCanvas, PixelEditorDocument?>(nameof(Document));

    public PixelEditorDocument? Document
    {
        get => GetValue(DocumentProperty);
        set => SetValue(DocumentProperty, value);
    }

    private static readonly IBrush Back = new SolidColorBrush(Color.Parse("#08090A"));
    private static readonly IBrush CheckA = new SolidColorBrush(Color.Parse("#2A2C30"));
    private static readonly IBrush CheckB = new SolidColorBrush(Color.Parse("#1E2024"));
    private static readonly IPen GridPen = new Pen(new SolidColorBrush(Color.Parse("#1FFFFFFF")), 1);
    private static readonly IPen FramePen = new Pen(new SolidColorBrush(Color.Parse("#99E4F222")), 1);
    private static readonly IPen BorderPen = new Pen(new SolidColorBrush(Color.Parse("#383B3F")), 1);
    private static readonly IPen SelPen = new Pen(new SolidColorBrush(Color.Parse("#E4F222")), 1, new DashStyle([4, 3], 0));
    private static readonly IPen SelPenBack = new Pen(Brushes.Black, 1);
    private static readonly IPen HoverPen = new Pen(new SolidColorBrush(Color.Parse("#CCFFFFFF")), 1);

    private WriteableBitmap? _bitmap;
    private Vector _pan;
    private bool _needsFit = true;
    private bool _panning;
    private Point _panFrom;
    private bool _space;
    private bool _drawing;

    public PixelCanvas()
    {
        Focusable = true;
        ClipToBounds = true;
        Cursor = new Cursor(StandardCursorType.Cross);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property != DocumentProperty) return;
        if (change.OldValue is PixelEditorDocument old)
        {
            old.Changed -= OnChanged;
            old.FitRequested -= OnFit;
            old.PropertyChanged -= OnDocProperty;
        }
        if (change.NewValue is PixelEditorDocument doc)
        {
            doc.Changed += OnChanged;
            doc.FitRequested += OnFit;
            doc.PropertyChanged += OnDocProperty;
        }
        _needsFit = true;
        OnChanged();
    }

    private void OnDocProperty(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        // Fit() runs inside Render: invalidating then throws "Visual was invalidated during the render pass".
        if (e.PropertyName == nameof(PixelEditorDocument.Zoom) && !_fitting) InvalidateVisual();
    }

    private void OnFit()
    {
        _needsFit = true;
        InvalidateVisual();
    }

    private void OnChanged()
    {
        UpdateBitmap();
        InvalidateVisual();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        _bitmap?.Dispose();
        _bitmap = null;
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _needsFit = true;
        UpdateBitmap();
    }

    private void UpdateBitmap()
    {
        if (Document is not { HasImage: true } d || d.Width == 0)
        {
            _bitmap?.Dispose();
            _bitmap = null;
            return;
        }
        if (_bitmap is null || _bitmap.PixelSize.Width != d.Width || _bitmap.PixelSize.Height != d.Height)
        {
            _bitmap?.Dispose();
            _bitmap = new WriteableBitmap(new PixelSize(d.Width, d.Height), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Unpremul);
            _needsFit = true;
        }
        using var fb = _bitmap.Lock();
        var ints = new int[d.Pixels.Length];
        Buffer.BlockCopy(d.Pixels, 0, ints, 0, ints.Length * 4);
        if (fb.RowBytes == d.Width * 4)
            System.Runtime.InteropServices.Marshal.Copy(ints, 0, fb.Address, ints.Length);
        else
            for (var y = 0; y < d.Height; y++)
                System.Runtime.InteropServices.Marshal.Copy(ints, y * d.Width, fb.Address + y * fb.RowBytes, d.Width);
    }

    // ------------------------------------------------------------------ geometry

    private double Zoom => Document?.Zoom ?? 1;
    private bool _fitting;

    private void Fit()
    {
        if (Document is not { HasImage: true } d || Bounds.Width < 10 || Bounds.Height < 10) return;
        var z = Math.Min((Bounds.Width - 40) / d.Width, (Bounds.Height - 40) / d.Height);
        z = z >= 1 ? Math.Floor(z) : Math.Max(0.25, z);
        _fitting = true;
        try { d.Zoom = Math.Clamp(z, 0.25, 96); }
        finally { _fitting = false; }
        _pan = default;
        _needsFit = false;
    }

    private Point Origin
    {
        get
        {
            var d = Document!;
            var w = d.Width * Zoom;
            var h = d.Height * Zoom;
            return new Point(Math.Round((Bounds.Width - w) / 2 + _pan.X), Math.Round((Bounds.Height - h) / 2 + _pan.Y));
        }
    }

    private (int X, int Y) CellAt(Point p)
    {
        var o = Origin;
        return ((int)Math.Floor((p.X - o.X) / Zoom), (int)Math.Floor((p.Y - o.Y) / Zoom));
    }

    // ------------------------------------------------------------------ render

    public override void Render(DrawingContext ctx)
    {
        ctx.FillRectangle(Back, new Rect(Bounds.Size));
        if (Document is not { HasImage: true } d || _bitmap is null) return;
        // Fit changes Zoom (a bound property): never during the render pass, which Avalonia refuses ("Visual was
        // invalidated during the render pass"). Fit right after and draw again.
        if (_needsFit)
            Dispatcher.UIThread.Post(() => { if (_needsFit) { Fit(); InvalidateVisual(); } }, DispatcherPriority.Render);
        var z = Zoom;
        var o = Origin;
        var img = new Rect(o.X, o.Y, d.Width * z, d.Height * z);

        // checkerboard (fixed 8 screen px squares)
        using (ctx.PushClip(img))
        {
            ctx.FillRectangle(CheckA, img);
            const double sq = 8;
            for (var y = img.Y; y < img.Bottom; y += sq)
                for (var x = img.X + (((int)((y - img.Y) / sq) & 1) == 0 ? sq : 0); x < img.Right; x += sq * 2)
                    ctx.FillRectangle(CheckB, new Rect(x, y, sq, sq));
        }

        using (ctx.PushRenderOptions(new RenderOptions { BitmapInterpolationMode = Avalonia.Media.Imaging.BitmapInterpolationMode.None }))
            ctx.DrawImage(_bitmap, new Rect(0, 0, d.Width, d.Height), img);

        if (d.ShowPixelGrid && z >= 6)
        {
            for (var x = 1; x < d.Width; x++) ctx.DrawLine(GridPen, new Point(img.X + x * z + 0.5, img.Y), new Point(img.X + x * z + 0.5, img.Bottom));
            for (var y = 1; y < d.Height; y++) ctx.DrawLine(GridPen, new Point(img.X, img.Y + y * z + 0.5), new Point(img.Right, img.Y + y * z + 0.5));
        }
        if (d.ShowFrameGrid && d.Frames.Count > 1)
            foreach (var f in d.Frames)
                ctx.DrawRectangle(null, FramePen, new Rect(img.X + f.X * z + 0.5, img.Y + f.Y * z + 0.5, f.W * z - 1, f.H * z - 1));
        ctx.DrawRectangle(null, BorderPen, img.Inflate(0.5));

        if (d.Selection is { } s)
        {
            var r = new Rect(img.X + s.X * z + 0.5, img.Y + s.Y * z + 0.5, s.W * z - 1, s.H * z - 1);
            ctx.DrawRectangle(null, SelPenBack, r);
            ctx.DrawRectangle(null, SelPen, r);
        }

        // brush footprint under the pointer
        if (d.Hover is { } h && !_panning && d.Tool is not (PixelTool.Select))
        {
            var size = d.Tool is PixelTool.Pencil or PixelTool.Eraser or PixelTool.Line or PixelTool.Rect ? d.BrushSize : 1;
            if (d.Tool == PixelTool.Rect) size = 1;
            var off = (size - 1) / 2;
            var r = new Rect(img.X + (h.X - off) * z + 0.5, img.Y + (h.Y - off) * z + 0.5, size * z - 1, size * z - 1);
            if (d.Tool is PixelTool.Pencil or PixelTool.Line or PixelTool.Rect && z >= 2)
                ctx.FillRectangle(new SolidColorBrush(Color.FromUInt32(d.Primary), 0.6), r);
            ctx.DrawRectangle(null, HoverPen, r);
        }
    }

    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        base.OnSizeChanged(e);
        if (_needsFit) InvalidateVisual();
    }

    // ------------------------------------------------------------------ input

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        Focus();
        if (Document is not { HasImage: true } d) return;
        var p = e.GetCurrentPoint(this);
        if (p.Properties.IsMiddleButtonPressed || (_space && p.Properties.IsLeftButtonPressed))
        {
            _panning = true;
            _panFrom = p.Position;
            Cursor = new Cursor(StandardCursorType.SizeAll);
            e.Pointer.Capture(this);
            e.Handled = true;
            return;
        }
        if (!p.Properties.IsLeftButtonPressed && !p.Properties.IsRightButtonPressed) return;
        var (x, y) = CellAt(p.Position);
        d.PointerBegin(x, y, p.Properties.IsRightButtonPressed);
        _drawing = true;
        e.Pointer.Capture(this);
        e.Handled = true;
        InvalidateVisual();
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (Document is not { HasImage: true } d) return;
        var pos = e.GetPosition(this);
        if (_panning)
        {
            _pan += pos - _panFrom;
            _panFrom = pos;
            InvalidateVisual();
            return;
        }
        var (x, y) = CellAt(pos);
        d.PointerMove(x, y);
        InvalidateVisual();
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (_panning)
        {
            _panning = false;
            Cursor = new Cursor(StandardCursorType.Cross);
        }
        else if (_drawing) Document?.PointerEnd();
        _drawing = false;
        e.Pointer.Capture(null);
        InvalidateVisual();
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        if (_drawing) Document?.PointerEnd();
        _drawing = false;
        _panning = false;
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        if (!_drawing) Document?.PointerLeave();
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        if (Document is not { HasImage: true } d) return;
        var pos = e.GetPosition(this);
        var before = Origin;
        var cellX = (pos.X - before.X) / d.Zoom;
        var cellY = (pos.Y - before.Y) / d.Zoom;
        var z = d.Zoom;
        z = e.Delta.Y > 0 ? (z < 1 ? z * 2 : z + Math.Max(1, Math.Floor(z / 4))) : (z <= 1 ? z / 2 : z - Math.Max(1, Math.Floor(z / 5)));
        d.Zoom = Math.Clamp(z, 0.25, 96);
        // keep the cell under the pointer where it was
        var after = Origin;
        var nx = after.X + cellX * d.Zoom;
        var ny = after.Y + cellY * d.Zoom;
        _pan += new Vector(pos.X - nx, pos.Y - ny);
        e.Handled = true;
        InvalidateVisual();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Key == Key.Space)
        {
            _space = true;
            Cursor = new Cursor(StandardCursorType.Hand);
            e.Handled = true;
        }
    }

    protected override void OnKeyUp(KeyEventArgs e)
    {
        base.OnKeyUp(e);
        if (e.Key == Key.Space)
        {
            _space = false;
            Cursor = new Cursor(StandardCursorType.Cross);
            e.Handled = true;
        }
    }
}
