using Avalonia;
using Avalonia.Collections;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Metadata;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AssetsCraft.Desktop.ViewModels;

namespace AssetsCraft.Desktop.Views;

/// <summary>
/// A tool window like Visual Studio's: flush with its neighbours, a thin title bar (drag it to dock the pane on
/// another edge, or out of the window to float it; double click floats/docks) and a ▾ menu with the same options.
/// </summary>
public sealed class DockPane : Border
{
    public static readonly StyledProperty<string> TitleProperty = AvaloniaProperty.Register<DockPane, string>(nameof(Title), "");
    public static readonly StyledProperty<string> PaneIdProperty = AvaloniaProperty.Register<DockPane, string>(nameof(PaneId), "");
    public static readonly StyledProperty<Control?> BodyProperty = AvaloniaProperty.Register<DockPane, Control?>(nameof(Body));
    public static readonly StyledProperty<DockSide> DefaultSideProperty = AvaloniaProperty.Register<DockPane, DockSide>(nameof(DefaultSide), DockSide.Right);
    public static readonly StyledProperty<double> DefaultSizeProperty = AvaloniaProperty.Register<DockPane, double>(nameof(DefaultSize), 320);
    public static readonly StyledProperty<bool> ShowHeaderProperty = AvaloniaProperty.Register<DockPane, bool>(nameof(ShowHeader), true);

    public string Title { get => GetValue(TitleProperty); set => SetValue(TitleProperty, value); }
    public string PaneId { get => GetValue(PaneIdProperty); set => SetValue(PaneIdProperty, value); }
    [Content] public Control? Body { get => GetValue(BodyProperty); set => SetValue(BodyProperty, value); }
    public DockSide DefaultSide { get => GetValue(DefaultSideProperty); set => SetValue(DefaultSideProperty, value); }
    public double DefaultSize { get => GetValue(DefaultSizeProperty); set => SetValue(DefaultSizeProperty, value); }
    public bool ShowHeader { get => GetValue(ShowHeaderProperty); set => SetValue(ShowHeaderProperty, value); }

    internal DockHost? Host { get; set; }
    internal bool IsCenter { get; set; }

    private readonly Border _header;
    private readonly TextBlock _title;
    private readonly StackPanel _buttons;
    private readonly Decorator _body = new() { ClipToBounds = true };
    private Point? _pressAt;
    private bool _dragging;

    public DockPane()
    {
        Themed(this, BackgroundProperty, "Carbon");
        Themed(this, BorderBrushProperty, "Graphite");
        BorderThickness = new Thickness(0);

        _title = new TextBlock
        {
            FontSize = 12,
            FontWeight = FontWeight.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        Themed(_title, TextBlock.ForegroundProperty, "Mist");
        var menu = HeaderButton("M0,0 L8,0 L4,5 Z", "Posição do painel", filled: true);
        menu.Click += (_, _) => Host?.ShowPaneMenu(this, menu);
        var close = HeaderButton("M0,0 L8,8 M8,0 L0,8", "Ocultar painel (volta em Exibir › Painéis)", filled: false);
        close.Click += (_, _) => Host?.Hide(this);
        _buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 0 };
        _buttons.Children.Add(menu);
        _buttons.Children.Add(close);
        DockPanel.SetDock(_buttons, Dock.Right);

        _header = new Border
        {
            Height = 30,
            Padding = new Thickness(12, 0, 4, 0),
            BorderThickness = new Thickness(0, 0, 0, 1),
            Cursor = new Cursor(StandardCursorType.SizeAll),
            Child = new DockPanel { Children = { _buttons, _title } },
        };
        Themed(_header, Border.BackgroundProperty, "Carbon");
        Themed(_header, Border.BorderBrushProperty, "Graphite");
        DockPanel.SetDock(_header, Dock.Top);
        _header.PointerPressed += OnHeaderPressed;
        _header.PointerMoved += OnHeaderMoved;
        _header.PointerReleased += OnHeaderReleased;
        _header.PointerCaptureLost += (_, _) => CancelDrag();
        _header.DoubleTapped += (_, e) =>
        {
            if (e.Source is Visual v && v.FindAncestorOfType<Button>(includeSelf: true) is not null) return;
            Host?.ToggleFloat(this);
        };

        Child = new DockPanel { Children = { _header, _body } };
    }

    /// <summary>Binds a property to a theme brush, so it follows light / dark switches live.</summary>
    internal static void Themed(Control target, AvaloniaProperty property, string key)
        => target.Bind(property, target.GetResourceObservable(key));

    private static Button HeaderButton(string path, string tip, bool filled)
    {
        var glyph = new Avalonia.Controls.Shapes.Path
        {
            Data = Geometry.Parse(path),
            Width = 8, Height = filled ? 5 : 8, Stretch = Stretch.Uniform,
            StrokeThickness = 1.5, StrokeLineCap = PenLineCap.Round,
        };
        Themed(glyph, filled ? Avalonia.Controls.Shapes.Shape.FillProperty : Avalonia.Controls.Shapes.Shape.StrokeProperty, "Fog");
        var b = new Button
        {
            Classes = { "tb" },
            Padding = new Thickness(6, 4),
            MinWidth = 24,
            MinHeight = 22,
            CornerRadius = new CornerRadius(9999),
            Content = glyph,
        };
        ToolTip.SetTip(b, tip);
        return b;
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == BodyProperty) _body.Child = Body;
        else if (change.Property == TitleProperty) _title.Text = Title;
        else if (change.Property == ShowHeaderProperty) _header.IsVisible = ShowHeader;
    }

    /// <summary>The document pane (center) has a title but can't be moved or hidden.</summary>
    internal void SetCenter(bool center)
    {
        IsCenter = center;
        _buttons.IsVisible = !center;
        _header.Cursor = center ? Cursor.Default : new Cursor(StandardCursorType.SizeAll);
    }

    // ------------------------------------------------------------------ drag to dock

    private void OnHeaderPressed(object? sender, PointerPressedEventArgs e)
    {
        if (IsCenter || Host is null || !e.GetCurrentPoint(_header).Properties.IsLeftButtonPressed) return;
        if (e.Source is Visual v && v.FindAncestorOfType<Button>(includeSelf: true) is not null) return;
        _pressAt = e.GetPosition(Host);
        e.Pointer.Capture(_header);
    }

    private void OnHeaderMoved(object? sender, PointerEventArgs e)
    {
        if (_pressAt is not { } start || Host is null) return;
        var at = e.GetPosition(Host);
        if (!_dragging && (Math.Abs(at.X - start.X) > 6 || Math.Abs(at.Y - start.Y) > 6))
        {
            _dragging = true;
            Host.BeginDrag(this);
        }
        if (_dragging) Host.DragOver(this, at);
    }

    private void OnHeaderReleased(object? sender, PointerReleasedEventArgs e)
    {
        var wasDragging = _dragging;
        _pressAt = null;
        _dragging = false;
        e.Pointer.Capture(null);
        if (wasDragging && Host is not null) Host.Drop(this, e.GetPosition(Host));
    }

    private void CancelDrag()
    {
        if (_dragging) Host?.EndDragVisuals();
        _pressAt = null;
        _dragging = false;
    }
}

/// <summary>
/// Lays out <see cref="DockPane"/>s like Visual Studio: one center pane (the document) and tool panes docked on
/// its edges, each with a splitter to resize it. Panes can be dragged onto another edge (a preview shows where they
/// land), floated in their own window, or hidden. The layout is saved per <see cref="HostId"/> in <see cref="DockLayoutStore"/>.
/// </summary>
public sealed class DockHost : Border
{
    public const double SplitterSize = 4;

    [Content] public AvaloniaList<DockPane> Panes { get; } = [];

    public string HostId { get; private set; } = "";
    private string _centerId = "";
    private HashSet<string>? _included;

    private readonly Panel _root = new();
    private readonly Decorator _layout = new();
    private readonly Panel _holder = new() { IsVisible = false };
    private readonly Canvas _overlay = new() { IsHitTestVisible = false, IsVisible = false };
    private readonly Border _preview;
    private readonly TextBlock _previewText;
    private readonly List<Grid> _grids = [];
    private readonly Dictionary<DockPane, Window> _floats = [];
    private bool _attached;
    private bool _closingFloats;
    private (DockSide? Side, bool Float) _dropTarget;

    public DockHost()
    {
        IBrush lime = new SolidColorBrush(Color.Parse("#0071E3"));
        _previewText = new TextBlock
        {
            FontSize = 12,
            Foreground = lime,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        _preview = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(0x30, 0x00, 0x71, 0xE3)),
            BorderBrush = lime,
            BorderThickness = new Thickness(2),
            CornerRadius = new CornerRadius(10),
            Child = _previewText,
        };
        _overlay.Children.Add(_preview);
        _root.Children.Add(_layout);
        _root.Children.Add(_holder);
        _root.Children.Add(_overlay);
        Child = _root;
        Panes.CollectionChanged += (_, _) =>
        {
            foreach (var p in Panes) p.Host = this;
            ScheduleRebuild();
        };
    }

    /// <summary>
    /// Which layout to use, which pane is the document and which panes take part (the others stay hidden: e.g. the
    /// map pane in a sprite conversation).
    /// </summary>
    public void Configure(string hostId, string centerId, IEnumerable<string>? include = null)
    {
        if (HostId != hostId) CloseFloats();
        HostId = hostId;
        _centerId = centerId;
        _included = include is null ? null : [.. include];
        Rebuild();
    }

    private PaneState State(DockPane p) => DockLayoutStore.Get(HostId, p.PaneId, () => new PaneState
    {
        Side = p.DefaultSide,
        Size = p.DefaultSize,
        Order = Panes.IndexOf(p),
    });

    private bool Included(DockPane p) => _included is null || _included.Contains(p.PaneId);

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _attached = true;
        DockLayoutStore.Changed += OnStoreChanged;
        Rebuild();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        _attached = false;
        DockLayoutStore.Changed -= OnStoreChanged;
        CloseFloats();
    }

    private void OnStoreChanged(string? host)
    {
        if (host is null || host == HostId) ScheduleRebuild();
    }

    private bool _rebuildQueued;

    private void ScheduleRebuild()
    {
        if (_rebuildQueued) return;
        _rebuildQueued = true;
        Dispatcher.UIThread.Post(() =>
        {
            _rebuildQueued = false;
            Rebuild();
        }, DispatcherPriority.Render);
    }

    // ------------------------------------------------------------------ layout

    private void Detach(DockPane p)
    {
        switch (p.Parent)
        {
            case Panel panel: panel.Children.Remove(p); break;
            case Decorator d: d.Child = null; break;
            case ContentControl c: c.Content = null; break;
        }
    }

    public void Rebuild()
    {
        if (!_attached || HostId.Length == 0 || Panes.Count == 0) return;
        var center = Panes.FirstOrDefault(p => p.PaneId == _centerId) ?? Panes[0];

        foreach (var g in _grids) g.Children.Clear();
        _grids.Clear();
        _layout.Child = null;
        _holder.Children.Clear();

        var docked = new List<(DockPane Pane, PaneState State)>();
        foreach (var p in Panes)
        {
            p.SetCenter(p == center);
            if (p == center) continue;
            var s = State(p);
            if (!Included(p) || s.Hidden)
            {
                CloseFloat(p);
                Detach(p);
                _holder.Children.Add(p);
            }
            else if (s.Floating) Float(p, s);
            else
            {
                CloseFloat(p);
                docked.Add((p, s));
            }
        }
        Detach(center);
        docked.Sort((a, b) => a.State.Order.CompareTo(b.State.Order));
        foreach (var (p, _) in docked) Detach(p);
        _layout.Child = Build(docked, 0, center);
    }

    private Control Build(List<(DockPane Pane, PaneState State)> panes, int i, DockPane center)
    {
        if (i == panes.Count) return center;
        var (p, s) = panes[i];
        var rest = Build(panes, i + 1, center);
        var horizontal = s.Side is DockSide.Left or DockSide.Right;
        var first = s.Side is DockSide.Left or DockSide.Top;
        var grid = new Grid();
        _grids.Add(grid);

        var size = new GridLength(Math.Max(120, s.Size), GridUnitType.Pixel);
        var star = new GridLength(1, GridUnitType.Star);
        var thin = new GridLength(SplitterSize, GridUnitType.Pixel);
        GridLength[] lengths = first ? [size, thin, star] : [star, thin, size];
        if (horizontal)
            foreach (var l in lengths) grid.ColumnDefinitions.Add(new ColumnDefinition(l) { MinWidth = l.IsStar ? 160 : l == thin ? 0 : 120 });
        else
            foreach (var l in lengths) grid.RowDefinitions.Add(new RowDefinition(l) { MinHeight = l.IsStar ? 120 : l == thin ? 0 : 80 });

        var splitter = new GridSplitter
        {
            Classes = { "dock" },
            ResizeDirection = horizontal ? GridResizeDirection.Columns : GridResizeDirection.Rows,
        };
        splitter.DragCompleted += (_, _) =>
        {
            s.Size = horizontal ? p.Bounds.Width : p.Bounds.Height;
            DockLayoutStore.Save();
        };

        void Place(Control c, int index)
        {
            if (horizontal) Grid.SetColumn(c, index);
            else Grid.SetRow(c, index);
            if (horizontal) Grid.SetRow(c, 0);
            else Grid.SetColumn(c, 0);
            grid.Children.Add(c);
        }
        Place(p, first ? 0 : 2);
        Place(splitter, 1);
        Place(rest, first ? 2 : 0);
        return grid;
    }

    // ------------------------------------------------------------------ actions (menu, drag)

    internal void Hide(DockPane p)
    {
        State(p).Hidden = true;
        DockLayoutStore.Notify(HostId);
    }

    internal void DockTo(DockPane p, DockSide side)
    {
        var s = State(p);
        s.Side = side;
        s.Floating = false;
        s.Hidden = false;
        // dropped on the host's edge: it goes outermost, taking that whole edge
        s.Order = Panes.Where(o => o != p).Select(o => State(o).Order).DefaultIfEmpty(0).Min() - 1;
        DockLayoutStore.Notify(HostId);
    }

    internal void ToggleFloat(DockPane p)
    {
        var s = State(p);
        s.Floating = !s.Floating;
        DockLayoutStore.Notify(HostId);
    }

    internal void ShowPaneMenu(DockPane p, Control anchor)
    {
        var s = State(p);
        MenuItem Item(string header, Action act, bool? check = null)
        {
            var m = new MenuItem { Header = header };
            if (check is { } c)
            {
                m.ToggleType = MenuItemToggleType.Radio;
                m.IsChecked = c;
            }
            m.Click += (_, _) => act();
            return m;
        }
        var docked = !s.Floating;
        var menu = new MenuFlyout
        {
            Placement = PlacementMode.BottomEdgeAlignedRight,
            Items =
            {
                Item("Ancorar à esquerda", () => DockTo(p, DockSide.Left), docked && s.Side == DockSide.Left),
                Item("Ancorar à direita", () => DockTo(p, DockSide.Right), docked && s.Side == DockSide.Right),
                Item("Ancorar em cima", () => DockTo(p, DockSide.Top), docked && s.Side == DockSide.Top),
                Item("Ancorar embaixo", () => DockTo(p, DockSide.Bottom), docked && s.Side == DockSide.Bottom),
                new Separator(),
                Item(s.Floating ? "Ancorar de volta" : "Flutuar (janela própria)", () => ToggleFloat(p)),
                Item("Ocultar", () => Hide(p)),
                new Separator(),
                Item("Redefinir layout", DockLayoutStore.Reset),
            },
        };
        menu.ShowAt(anchor);
    }

    internal void BeginDrag(DockPane p)
    {
        _overlay.IsVisible = true;
        _preview.IsVisible = false;
    }

    /// <summary>Nearest edge of the host under the pointer; outside the host = float.</summary>
    private (DockSide? Side, bool Float) TargetAt(Point at)
    {
        var w = Bounds.Width;
        var h = Bounds.Height;
        if (at.X < -20 || at.Y < -20 || at.X > w + 20 || at.Y > h + 20) return (null, true);
        var dl = at.X / w;
        var dr = 1 - at.X / w;
        var dt = at.Y / h;
        var db = 1 - at.Y / h;
        var min = new[] { dl, dr, dt, db }.Min();
        var side = min == dl ? DockSide.Left : min == dr ? DockSide.Right : min == dt ? DockSide.Top : DockSide.Bottom;
        return (side, false);
    }

    internal void DragOver(DockPane p, Point at)
    {
        _dropTarget = TargetAt(at);
        var w = Bounds.Width;
        var h = Bounds.Height;
        var size = State(p).Size;
        Rect r;
        if (_dropTarget.Float)
        {
            r = new Rect(Math.Clamp(at.X - 120, 0, Math.Max(0, w - 240)), Math.Clamp(at.Y - 20, 0, Math.Max(0, h - 160)), 240, 160);
            _previewText.Text = "Soltar fora: flutuar";
        }
        else
        {
            var horizontal = _dropTarget.Side is DockSide.Left or DockSide.Right;
            var len = Math.Clamp(size, 120, (horizontal ? w : h) * 0.6);
            r = _dropTarget.Side switch
            {
                DockSide.Left => new Rect(0, 0, len, h),
                DockSide.Right => new Rect(w - len, 0, len, h),
                DockSide.Top => new Rect(0, 0, w, len),
                _ => new Rect(0, h - len, w, len),
            };
            _previewText.Text = _dropTarget.Side switch
            {
                DockSide.Left => "Ancorar à esquerda",
                DockSide.Right => "Ancorar à direita",
                DockSide.Top => "Ancorar em cima",
                _ => "Ancorar embaixo",
            };
        }
        Canvas.SetLeft(_preview, r.X);
        Canvas.SetTop(_preview, r.Y);
        _preview.Width = r.Width;
        _preview.Height = r.Height;
        _preview.IsVisible = true;
    }

    internal void EndDragVisuals()
    {
        _overlay.IsVisible = false;
        _preview.IsVisible = false;
    }

    internal void Drop(DockPane p, Point at)
    {
        EndDragVisuals();
        var target = TargetAt(at);
        if (target.Float)
        {
            var s = State(p);
            var screen = this.PointToScreen(at);
            s.FloatX = screen.X - 60;
            s.FloatY = screen.Y - 12;
            s.FloatWidth = Math.Max(320, p.Bounds.Width);
            s.FloatHeight = Math.Max(240, p.Bounds.Height);
            s.Floating = true;
            DockLayoutStore.Notify(HostId);
        }
        else if (target.Side is { } side) DockTo(p, side);
    }

    // ------------------------------------------------------------------ floating windows

    private void Float(DockPane p, PaneState s)
    {
        if (_floats.ContainsKey(p)) return;
        if (TopLevel.GetTopLevel(this) is not Window owner) return;
        Detach(p);
        var win = new Window
        {
            Title = p.Title,
            Width = s.FloatWidth > 0 ? s.FloatWidth : Math.Max(360, s.Size),
            Height = s.FloatHeight > 0 ? s.FloatHeight : 560,
            ShowInTaskbar = false,
            DataContext = DataContext,
            Content = p,
            Icon = owner.Icon,
        };
        if (!double.IsNaN(s.FloatX) && !double.IsNaN(s.FloatY))
        {
            win.WindowStartupLocation = WindowStartupLocation.Manual;
            win.Position = new PixelPoint((int)s.FloatX, (int)s.FloatY);
        }
        else win.WindowStartupLocation = WindowStartupLocation.CenterOwner;
        win.Closing += (_, _) =>
        {
            s.FloatWidth = win.Bounds.Width;
            s.FloatHeight = win.Bounds.Height;
            s.FloatX = win.Position.X;
            s.FloatY = win.Position.Y;
            win.Content = null;
            _floats.Remove(p);
            if (_closingFloats) return;
            // closing the floating window docks the pane back (as in Visual Studio)
            s.Floating = false;
            DockLayoutStore.Notify(HostId);
        };
        _floats[p] = win;
        win.Show(owner);
    }

    private void CloseFloat(DockPane p)
    {
        if (!_floats.TryGetValue(p, out var win)) return;
        _closingFloats = true;
        try
        {
            win.Close();
        }
        finally
        {
            _closingFloats = false;
        }
    }

    private void CloseFloats()
    {
        foreach (var p in _floats.Keys.ToList()) CloseFloat(p);
        DockLayoutStore.Save();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == DataContextProperty)
            foreach (var w in _floats.Values) w.DataContext = DataContext;
    }
}
