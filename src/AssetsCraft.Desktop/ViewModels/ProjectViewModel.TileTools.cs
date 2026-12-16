using Avalonia.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using AssetsCraft.Core.Maps;

namespace AssetsCraft.Desktop.ViewModels;

/// <summary>
/// The map tools, as in Tiled: same order, same keys (B T F P E R W S); the round brush (N), the eyedropper (I) and the
/// collision box (C) are ours. (RoundBrush, not Brush: "Brush" is an old name of the stamp in SetMapTool.)
/// </summary>
public enum MapTool { Stamp, RoundBrush, Terrain, Bucket, Shape, Eraser, Eyedropper, RectSelect, MagicWand, SameTile, CollisionBox }

/// <summary>How a selection tool combines what it picks with what is selected (Shift add, Ctrl subtract, both intersect).</summary>
public enum SelectionMode { Replace, Add, Subtract, Intersect }

/// <summary>The pointer over the map: its cell (may be outside), map pixel, screen point and modifier keys.</summary>
public readonly record struct MapPointer(int X, int Y, double Px, double Py, double Sx, double Sy, KeyModifiers Mods)
{
    public (int X, int Y) Cell => (X, Y);
}

/// <summary>What the canvas draws for the tool under the cursor: tiles at 75% and the highlighted cells (red off the map).</summary>
public sealed class MapBrush(IReadOnlyDictionary<(int X, int Y), int> tiles, IReadOnlyCollection<(int X, int Y)> cells)
{
    public static readonly MapBrush None = new(new Dictionary<(int, int), int>(), []);
    public IReadOnlyDictionary<(int X, int Y), int> Tiles { get; } = tiles;
    public IReadOnlyCollection<(int X, int Y)> Cells { get; } = cells;
}

/// <summary>
/// The tile tools of the map, with Tiled's behavior (reimplemented from its documented behavior, no code of it):
/// Carimbo (stamp brush: Shift line, Ctrl+Shift ellipse, right drag captures), Terreno (terrain char, the rules draw the
/// borders), Balde (connected region; Shift = the selection/layer), Forma (rectangle/circle; Shift square, Alt from the
/// center), Borracha (right drag erases an area, Shift all layers), and Seleção retangular / Varinha / Mesmo tile with
/// replace/add/subtract/intersect. Painting stays inside the selection. Random and terrain modes, flip and rotate of the
/// stamp, copy/cut/paste and quick stamps (1–9) too. The same tools paint the collision (Colisão) and the relief levels.
/// </summary>
public sealed partial class ProjectViewModel
{
    // ------------------------------------------------------------------ the tool

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsStampTool), nameof(IsRoundBrushTool), nameof(IsTerrainTool), nameof(IsBucketTool), nameof(IsShapeFillTool),
        nameof(IsEraserTool), nameof(IsEyedropperTool), nameof(IsRectSelectTool), nameof(IsMagicWandTool), nameof(IsSameTileTool), nameof(IsCollisionBoxTool),
        nameof(IsSelectionTool), nameof(UsesStampActions), nameof(ShowStampActions), nameof(MapToolName), nameof(MapToolHint), nameof(MapHoverText))]
    private MapTool _mapTool = MapTool.Stamp;

    private MapTool _previousTool = MapTool.Stamp;

    public bool IsStampTool => MapTool == MapTool.Stamp;
    public bool IsRoundBrushTool => MapTool == MapTool.RoundBrush;
    public bool IsTerrainTool => MapTool == MapTool.Terrain;
    public bool IsBucketTool => MapTool == MapTool.Bucket;
    public bool IsShapeFillTool => MapTool == MapTool.Shape;
    public bool IsEraserTool => MapTool == MapTool.Eraser;
    public bool IsEyedropperTool => MapTool == MapTool.Eyedropper;
    public bool IsRectSelectTool => MapTool == MapTool.RectSelect;
    public bool IsMagicWandTool => MapTool == MapTool.MagicWand;
    public bool IsSameTileTool => MapTool == MapTool.SameTile;
    public bool IsCollisionBoxTool => MapTool == MapTool.CollisionBox;
    public bool IsSelectionTool => MapTool is MapTool.RectSelect or MapTool.MagicWand or MapTool.SameTile;
    /// <summary>Carimbo, Pincel, Balde and Forma share the stamp, its random/terrain modes, flip and rotate.</summary>
    public bool UsesStampActions => MapTool is MapTool.Stamp or MapTool.RoundBrush or MapTool.Bucket or MapTool.Shape;
    /// <summary>The stamp options on the bar (not on Colisão, where the stamp tools paint the ink).</summary>
    public bool ShowStampActions => UsesStampActions && !IsCollisionView;

    public string MapToolName => MapTool switch
    {
        MapTool.Stamp => "Carimbo", MapTool.RoundBrush => "Pincel", MapTool.Terrain => "Terreno", MapTool.Bucket => "Balde", MapTool.Shape => "Forma",
        MapTool.Eraser => "Borracha", MapTool.Eyedropper => "Conta-gotas", MapTool.RectSelect => "Seleção retangular", MapTool.MagicWand => "Varinha mágica",
        MapTool.SameTile => "Selecionar mesmo tile", _ => "Caixa de colisão",
    };

    partial void OnMapToolChanged(MapTool oldValue, MapTool newValue)
    {
        if (oldValue != newValue) _previousTool = oldValue;
        CancelToolAction();
        SyncToolState();
        OnPropertyChanged(nameof(ToolSelectionMode));
        NotifySelectionMode();
        NotifyHand();
        // the new tool shows its preview at once, without moving the mouse
        RefreshBrush();
    }

    /// <summary>The key of the tool in hand selects the tool used before (as in Tiled).</summary>
    private void PickToolByKey(MapTool tool) => MapTool = MapTool == tool && _previousTool != tool ? _previousTool : tool;

    [RelayCommand]
    private void SetMapTool(string? tool)
    {
        // older names (menus, the asset view): the brush is the stamp; collision/relief open their view
        switch (tool)
        {
            case "Collision" or "CollisionBrush": MapViewMode = MapViewMode.Collision; MapTool = MapTool.Stamp; return;
            case "CollisionFree": MapViewMode = MapViewMode.Collision; SelectedCollisionInk = CollisionInks[1]; MapTool = MapTool.Stamp; return;
            case "Relief":
                if (!HasReliefLayer) return;
                MapViewMode = MapViewMode.Relief; MapTool = MapTool.Terrain; return;
            case "Brush": MapTool = MapTool.Stamp; return;
            case "Select": MapTool = MapTool.RectSelect; return;
        }
        if (!Enum.TryParse<MapTool>(tool, out var t)) return;
        if (t == MapTool.CollisionBox) MapViewMode = MapViewMode.Collision;
        MapTool = t;
    }

    // ------------------------------------------------------------------ the stamp and its modes

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasStamp), nameof(StampText))]
    private PaintStamp? _stamp;

    public bool HasStamp => Stamp is not null;
    public string StampText => Stamp is not { } s ? "Escolha tiles no tileset ou capture do mapa (botão direito)"
        : s.IsSingle && s[0, 0] is { } c ? CellText(c) : $"Carimbo {s.Width}×{s.Height}";

    private string CellText(StampCell c) =>
        c.Tile is { } t ? (t < 0 ? "vazio" : $"Tile #{t}{(Map?.TileName(t) is { Length: > 0 } n ? " · " + n : "")}") + (c.Char is { } ch ? $" · '{ch}'" : "")
        : c.Char is { } chr ? $"Terreno '{chr}'" : "";

    partial void OnStampChanged(PaintStamp? value)
    {
        NotifyHand();
        RefreshBrush();
    }

    // ------------------------------------------------------------------ what is in hand (the box over the palette)

    /// <summary>The terrain is in hand (Terreno, or the terrain mode of the stamp tools); else the stamp.</summary>
    public bool HandShowsTerrain => MapTool == MapTool.Terrain || TerrainFillMode && UsesStampActions;
    public bool HandShowsStamp => !HandShowsTerrain;
    public string HandText => HandShowsTerrain ? PaintBrushText : StampText;
    public string HandDetail => HandShowsTerrain ? PaintBrushDetail
        : Stamp is null ? $"camada {PaintLayer}"
        : $"camada {PaintLayer}" + (RandomMode ? " · aleatório" : "");

    /// <summary>A tile of the stamp for the thumbnail (-1: none).</summary>
    public int HandTile => Stamp?.Cells().Select(c => c.Cell.Tile ?? (c.Cell.Char is { } ch ? SampleFor(ch) : -1)).FirstOrDefault(t => t >= 0, -1) ?? -1;

    private void NotifyHand()
    {
        OnPropertyChanged(nameof(HandShowsTerrain));
        OnPropertyChanged(nameof(HandShowsStamp));
        OnPropertyChanged(nameof(HandText));
        OnPropertyChanged(nameof(HandDetail));
        OnPropertyChanged(nameof(HandTile));
        OnPropertyChanged(nameof(MapToolHint));
    }

    /// <summary>Tiled's preference: the wheel zooms (Ctrl+wheel scrolls) instead of scrolling (Ctrl+wheel zooms).</summary>
    public bool WheelZooms
    {
        get => Appearance.WheelZooms;
        set
        {
            if (value == Appearance.WheelZooms) return;
            Appearance.SetWheelZooms(value);
            OnPropertyChanged();
            OnPropertyChanged(nameof(MapHoverText));
        }
    }

    /// <summary>
    /// A new stamp (tileset, capture, paste, quick stamp): the stamp tools paint it; from the eraser, the terrain or a
    /// selection tool the Carimbo takes over (as in Tiled).
    /// </summary>
    private void SetStamp(PaintStamp? stamp, bool fromTileset = false)
    {
        if (stamp is null) return;
        Stamp = stamp;
        TerrainFillMode = false;
        if (!fromTileset) TilesetSelection = null;
        if (!UsesStampActions) MapTool = MapTool.Stamp;
        if (!IsNormalView && MapViewMode != MapViewMode.Relief) MapViewMode = MapViewMode.Normal;
        RefreshBrush();
    }

    /// <summary>Modo aleatório (D): each painted cell is a random cell of the stamp. Exclusive with the terrain mode.</summary>
    [ObservableProperty] private bool _randomMode;
    /// <summary>Modo terreno: Carimbo, Balde and Forma paint the terrain chosen in the palette (the rules draw the borders).</summary>
    [ObservableProperty] private bool _terrainFillMode;

    partial void OnRandomModeChanged(bool value)
    {
        if (value) TerrainFillMode = false;
        NotifyHand();
        RefreshBrush();
    }

    partial void OnTerrainFillModeChanged(bool value)
    {
        if (value) RandomMode = false;
        NotifyHand();
        RefreshBrush();
    }

    /// <summary>Forma: circle (true) or rectangle.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsShapeRect))]
    private bool _shapeCircle;

    public bool IsShapeRect => !ShapeCircle;

    partial void OnShapeCircleChanged(bool value)
    {
        NotifyHand();
        RefreshBrush();
    }

    public const int MaxBrushDiameter = 64;

    /// <summary>Pincel: the diameter of the round brush, in cells (1–64; [ and ] change it).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(BrushDiameterValue), nameof(MapToolHint))]
    private int _brushDiameter = 3;

    /// <summary>The diameter for the slider (a double).</summary>
    public double BrushDiameterValue
    {
        get => BrushDiameter;
        set => BrushDiameter = (int)Math.Round(value);
    }

    partial void OnBrushDiameterChanged(int value)
    {
        var clamped = Math.Clamp(value, 1, MaxBrushDiameter);
        if (clamped != value) { BrushDiameter = clamped; return; }
        RefreshBrush();
    }

    [RelayCommand] private void StepBrushDiameter(string? delta) => BrushDiameter += int.TryParse(delta, out var d) ? d : 0;

    [RelayCommand] private void SetShapeKind(string? kind) => ShapeCircle = kind == "circle";
    [RelayCommand] private void ToggleRandomMode() => RandomMode = !RandomMode;
    [RelayCommand] private void ToggleTerrainFillMode() => TerrainFillMode = !TerrainFillMode;

    // flip and rotate move the cells of the stamp; the tile art itself is not mirrored (the game's tile layers have no flip flags)
    [RelayCommand] private void FlipStampHorizontal() => TransformStamp(s => s.FlipHorizontal());
    [RelayCommand] private void FlipStampVertical() => TransformStamp(s => s.FlipVertical());
    [RelayCommand] private void RotateStampRight() => TransformStamp(s => s.RotateRight());
    [RelayCommand] private void RotateStampLeft() => TransformStamp(s => s.RotateLeft());

    private void TransformStamp(Func<PaintStamp, PaintStamp> f)
    {
        if (Stamp is { } s) Stamp = f(s);
    }

    /// <summary>The tileset area picked in the palette (columns/rows of the tileset): it becomes the stamp.</summary>
    [ObservableProperty] private MapArea? _tilesetSelection;

    partial void OnTilesetSelectionChanged(MapArea? value)
    {
        if (value is not { } r || Map is not { } m || m.TilesetColumns <= 0) return;
        var cells = new StampCell?[r.W * r.H];
        for (var y = 0; y < r.H; y++)
            for (var x = 0; x < r.W; x++)
            {
                var t = (r.Y + y) * m.TilesetColumns + r.X + x;
                cells[y * r.W + x] = t < m.TileCount ? StampCell.OfTile(t) : null;
            }
        if (cells.All(c => c is null)) return;
        SelectedTile = r.Y * m.TilesetColumns + r.X;
        SetStamp(new PaintStamp(r.W, r.H, cells), fromTileset: true);
    }

    /// <summary>Quick stamps: 1–9 take one, Ctrl+1–9 keep the stamp in hand there.</summary>
    private readonly PaintStamp?[] _quickStamps = new PaintStamp?[9];

    // ------------------------------------------------------------------ selection modes

    private readonly Dictionary<MapTool, SelectionMode> _selectionModes = [];

    /// <summary>The mode of the selection tool in hand, as set on its toolbar.</summary>
    public SelectionMode ToolSelectionMode
    {
        get => _selectionModes.GetValueOrDefault(MapTool);
        set
        {
            _selectionModes[MapTool] = value;
            OnPropertyChanged();
            NotifySelectionMode();
        }
    }

    /// <summary>The toolbar mode, or the one the held modifiers ask for (Shift add, Ctrl subtract, Ctrl+Shift intersect).</summary>
    public SelectionMode EffectiveSelectionMode => ModifierSelectionMode(_mods) ?? ToolSelectionMode;

    private static SelectionMode? ModifierSelectionMode(KeyModifiers mods)
    {
        var m = mods & (KeyModifiers.Shift | KeyModifiers.Control);
        return m == KeyModifiers.Shift ? SelectionMode.Add
            : m == KeyModifiers.Control ? SelectionMode.Subtract
            : m == (KeyModifiers.Shift | KeyModifiers.Control) ? SelectionMode.Intersect
            : null;
    }

    public bool IsSelReplace => EffectiveSelectionMode == SelectionMode.Replace;
    public bool IsSelAdd => EffectiveSelectionMode == SelectionMode.Add;
    public bool IsSelSubtract => EffectiveSelectionMode == SelectionMode.Subtract;
    public bool IsSelIntersect => EffectiveSelectionMode == SelectionMode.Intersect;

    private void NotifySelectionMode()
    {
        OnPropertyChanged(nameof(EffectiveSelectionMode));
        OnPropertyChanged(nameof(IsSelReplace));
        OnPropertyChanged(nameof(IsSelAdd));
        OnPropertyChanged(nameof(IsSelSubtract));
        OnPropertyChanged(nameof(IsSelIntersect));
    }

    [RelayCommand]
    private void SetSelectionMode(string? mode)
    {
        if (Enum.TryParse<SelectionMode>(mode, out var m)) ToolSelectionMode = m;
    }

    /// <summary>Destaque da camada atual (H): the layers above it faded, the ones below darkened.</summary>
    [ObservableProperty] private bool _highlightCurrentLayer;

    partial void OnHighlightCurrentLayerChanged(bool value) => PaintChanged?.Invoke();

    /// <summary>The layer the canvas highlights (null = off, or a view where layers don't matter).</summary>
    public string? HighlightLayer => HighlightCurrentLayer && !IsCollisionView ? PaintLayer : null;

    // ------------------------------------------------------------------ what the canvas shows

    private MapBrush _brush = MapBrush.None;
    public MapBrush Brush => _brush;

    /// <summary>What the tool is doing, for the status line: "Linha (comprimento: 5)", "Capturar área (3 × 2)"…</summary>
    [ObservableProperty] private string _toolStatus = "";

    /// <summary>The cells the preview would paint (Carimbo, Balde, Forma), so a click paints exactly what is shown.</summary>
    private Dictionary<(int X, int Y), StampCell> _brushWrites = [];

    // ------------------------------------------------------------------ pointer state

    private KeyModifiers _mods;
    private MapPointer? _pointer;            // null = the pointer is not over the map
    private bool _leftDown, _rightDown;
    private (int X, int Y)? _lastPaintCell;  // previous cell of a drag (Carimbo, Terreno, Borracha)
    private (int X, int Y)? _lineStart;      // Carimbo: start of the Shift line / center of the Ctrl+Shift ellipse
    private bool _lineFirstPress;            // the press that set _lineStart is still down
    private (int X, int Y)? _terrainLast;    // Terreno: last painted cell (Shift+click draws a line from it)
    private (int X, int Y)? _captureFrom;    // right drag: capture (stamp tools) or erase area (Borracha)
    private (int X, int Y)? _shapeFrom;      // Forma: the corner (or center with Alt)
    private (int X, int Y)? _fillOrigin;     // Balde/Varinha/Mesmo tile: where the press was
    private HashSet<int>? _matchSet;         // kinds of cell that count as "the same" for the region
    private HashSet<(int X, int Y)>? _region;
    private (int X, int Y, bool Shift, int Kind)? _regionKey;
    // selection drag
    private bool _selPressed, _selDragging;
    private (int X, int Y) _selFrom;
    private (double X, double Y) _selPressScreen;
    private KeyModifiers _selPressMods;
    private SelectionMode _selMode;
    private HashSet<(int X, int Y)>? _selPreview;
    private bool _boxDragging;
    private bool _collisionStroke;           // a collision stroke has its undo snapshot
    private readonly Random _rng = new();

    /// <summary>Called by the canvas when the cursor enters the map or moves (hover and drag).</summary>
    public void ToolMove(MapPointer p)
    {
        var cellChanged = _pointer is not { } old || old.Cell != p.Cell;
        _pointer = p;
        if (_mods != p.Mods) SetModifiers(p.Mods, refresh: false);
        if (IsCollisionBoxTool && IsCollisionView)
        {
            if (_boxDragging) BoxMove(p.Px, p.Py);
            return;
        }
        if (IsSelectionTool && _selPressed && !_selDragging && MapTool == MapTool.RectSelect
            && Math.Abs(p.Sx - _selPressScreen.X) + Math.Abs(p.Sy - _selPressScreen.Y) >= 5)
        {
            _selDragging = true;
            cellChanged = true;
        }
        if (!cellChanged) return;
        if (_leftDown) DragTo(p.Cell);
        RefreshBrush();
    }

    public void ToolLeave()
    {
        _pointer = null;
        if (!_leftDown && !_rightDown) _brush = MapBrush.None;
        ToolStatus = "";
        PaintChanged?.Invoke();
    }

    /// <summary>Shift/Ctrl/Alt went down or up (anywhere in the window): the preview follows.</summary>
    public void ToolModifiers(KeyModifiers mods) => SetModifiers(mods, refresh: true);

    private void SetModifiers(KeyModifiers mods, bool refresh)
    {
        var before = _mods;
        _mods = mods;
        // releasing Shift drops a pending line/ellipse of the stamp (nothing painted)
        if ((before & KeyModifiers.Shift) != 0 && (mods & KeyModifiers.Shift) == 0 && (!_leftDown || _lineFirstPress))
        {
            _lineStart = null;
            _lineFirstPress = false;
        }
        if (IsSelectionTool && !_selPressed) NotifySelectionMode();
        if (refresh && before != mods) RefreshBrush();
    }

    /// <summary>A button went down over the map. False: nothing to do with it here (the canvas may open the cell menu).</summary>
    public bool ToolPress(MapPointer p, MouseButton button)
    {
        _pointer = p;
        SetModifiers(p.Mods, refresh: false);
        var ctrl = (p.Mods & KeyModifiers.Control) != 0;
        var shift = (p.Mods & KeyModifiers.Shift) != 0;
        if (Map is not { } m) return false;

        if (IsCollisionBoxTool && IsCollisionView)
        {
            if (!_boxDragging) _boxDragging = BoxPress(p.Px, p.Py, button == MouseButton.Right);
            return true;
        }
        // what a click paints is what the preview shows at this cell, with these keys (no move may have come before)
        RefreshBrush();

        if (button == MouseButton.Right)
        {
            if (_leftDown)
            {
                // the right button cancels a drag that only previews (fill, shape, selection); a stroke goes on
                if (_fillOrigin is not null || _shapeFrom is not null || _selPressed)
                {
                    CancelToolAction();
                    RefreshBrush();
                }
                return true;
            }
            if (ctrl && !IsCollisionView) { PickLayerAt(p.X, p.Y); return true; }
            if (IsSelectionTool)
            {
                if (MapSelection is null) return false;    // nothing selected: the cell menu
                MapSelection = null;
                return true;
            }
            if (IsTerrainTool) { PickTerrainAt(p.X, p.Y); return true; }
            if (IsCollisionView && MapTool is not MapTool.Eraser)
            {
                PickInkAt(p.X, p.Y);
                return true;
            }
            // right drag: capture a stamp (stamp tools) or the area to erase (Borracha)
            _rightDown = true;
            _captureFrom = p.Cell;
            RefreshBrush();
            return true;
        }
        if (button != MouseButton.Left) return false;
        if (_rightDown) return true;   // capturing with the right button: the left one waits

        switch (MapTool)
        {
            case MapTool.Stamp:
                if (shift)
                {
                    if (_lineStart is null)
                    {
                        _lineStart = p.Cell;      // first point: nothing painted yet
                        _lineFirstPress = true;
                    }
                    else
                    {
                        // each further click paints the line/ellipse and starts the next one there
                        if (!BeginWrite()) return true;
                        Put(_brushWrites);
                        EndWrite();
                        _lineStart = p.Cell;
                        _lineFirstPress = false;
                    }
                    _leftDown = true;
                    RefreshBrush();
                    return true;
                }
                if (!BeginWrite()) return true;
                _leftDown = true;
                Put(_brushWrites);
                _lastPaintCell = p.Cell;
                CommitStrokePreview();
                return true;

            case MapTool.RoundBrush:
                if (!BeginWrite()) return true;
                _leftDown = true;
                Put(_brushWrites);
                _lastPaintCell = p.Cell;
                CommitStrokePreview();
                return true;

            case MapTool.Terrain:
                if (!IsCollisionView && TerrainChar is null) { PaintStatus = "Escolha um material na paleta."; PaintFailed = true; return true; }
                if (shift && _terrainLast is null)
                {
                    _terrainLast = p.Cell;    // first Shift+click: the start of the line
                    RefreshBrush();
                    return true;
                }
                if (!BeginWrite()) return true;
                _leftDown = true;
                Put(_brushWrites);           // the cell, or the Shift line from the last painted cell
                _lastPaintCell = p.Cell;
                _terrainLast = p.Cell;
                CommitStrokePreview();
                return true;

            case MapTool.Eraser:
                if (!BeginWrite()) return true;
                _leftDown = true;
                EraseCells([p.Cell], allLayers: shift);
                _lastPaintCell = p.Cell;
                CommitStrokePreview();
                return true;

            case MapTool.Eyedropper:
                EyedropAt(p.X, p.Y);
                return true;

            case MapTool.Bucket:
                if (shift)
                {
                    // Shift: the whole selection (or layer), applied at once
                    if (!BeginWrite()) return true;
                    Put(_brushWrites);
                    EndWrite();
                    return true;
                }
                if (!m.IsInside(p.X, p.Y)) return true;
                _leftDown = true;
                _fillOrigin = p.Cell;
                _matchSet = [MatchKey(p.X, p.Y)];
                _regionKey = null;
                RefreshBrush();
                return true;

            case MapTool.Shape:
                _leftDown = true;
                _shapeFrom = p.Cell;
                RefreshBrush();
                return true;

            case MapTool.RectSelect or MapTool.MagicWand or MapTool.SameTile:
                _leftDown = true;
                _selPressed = true;
                _selDragging = false;
                _selFrom = p.Cell;
                _selPressScreen = (p.Sx, p.Sy);
                _selPressMods = p.Mods;
                _selMode = EffectiveSelectionMode;
                if (MapTool != MapTool.RectSelect && m.IsInside(p.X, p.Y))
                {
                    _fillOrigin = p.Cell;
                    _matchSet = [MatchKey(p.X, p.Y)];
                    _regionKey = null;
                }
                RefreshBrush();
                return true;
        }
        return false;
    }

    public void ToolRelease(MapPointer p, MouseButton button)
    {
        // released on another cell than the last move: the stroke and the preview get there first
        ToolMove(p);
        if (IsCollisionBoxTool && IsCollisionView)
        {
            if (button != MouseButton.Left) return;
            if (_boxDragging) BoxRelease();
            _boxDragging = false;
            return;
        }
        if (button == MouseButton.Right)
        {
            if (_rightDown && _captureFrom is { } from)
            {
                var area = MapArea.Between(from.X, from.Y, p.X, p.Y);
                if (IsEraserTool) EraseArea(area, allLayers: (p.Mods & KeyModifiers.Shift) != 0);
                else CaptureArea(area, cut: (p.Mods & KeyModifiers.Shift) != 0);
            }
            _rightDown = false;
            _captureFrom = null;
            RefreshBrush();
            return;
        }
        if (button != MouseButton.Left || !_leftDown) return;
        _leftDown = false;
        switch (MapTool)
        {
            case MapTool.Stamp when _lineStart is { } start:
                // Shift line/ellipse: released on another cell = drawn; on the same cell = the start stays for the next click
                if (_lineFirstPress && start != p.Cell && BeginWrite())
                {
                    Put(_brushWrites);
                    EndWrite();
                    _lineStart = null;
                }
                _lineFirstPress = false;
                break;
            case MapTool.Stamp or MapTool.RoundBrush or MapTool.Terrain or MapTool.Eraser:
                EndWrite();
                break;
            case MapTool.Bucket:
                if (_fillOrigin is not null && BeginWrite())
                {
                    Put(_brushWrites);
                    EndWrite();
                }
                break;
            case MapTool.Shape:
                if (_shapeFrom is not null && BeginWrite())
                {
                    Put(_brushWrites);
                    EndWrite();
                }
                break;
            case MapTool.RectSelect or MapTool.MagicWand or MapTool.SameTile:
                if (MapTool == MapTool.RectSelect && !_selDragging) MapSelection = null;   // a click clears
                else if (_selPreview is { } region) ApplySelection(_selMode, region);
                break;
        }
        _lastPaintCell = null;
        _fillOrigin = null;
        _matchSet = null;
        _shapeFrom = null;
        _selPressed = false;
        _selDragging = false;
        _selPreview = null;
        _regionKey = null;
        RefreshBrush();
    }

    /// <summary>Drops whatever the tool was in the middle of (Esc, right click, another tool).</summary>
    private void CancelToolAction()
    {
        // what a stroke already painted stays (and is saved), as in Tiled
        if (_collisionStroke) EndWrite();
        if (_stroke is not null) EndWrite();
        if (_boxDragging) BoxCancel();
        _leftDown = false;
        _rightDown = false;
        _lastPaintCell = null;
        _lineStart = null;
        _lineFirstPress = false;
        _captureFrom = null;
        _shapeFrom = null;
        _fillOrigin = null;
        _matchSet = null;
        _region = null;
        _regionKey = null;
        _selPressed = false;
        _selDragging = false;
        _selPreview = null;
        _boxDragging = false;
    }

    /// <summary>The cursor moved to another cell with the left button down: the stroke follows it.</summary>
    private void DragTo((int X, int Y) cell)
    {
        switch (MapTool)
        {
            case MapTool.Stamp when _lineStart is null && _lastPaintCell is { } last:
                // a fresh copy of the stamp on every cell of the way (fast moves skip none)
                foreach (var c in MapCells.Line(last, cell).Skip(1))
                {
                    var writes = new Dictionary<(int, int), StampCell>();
                    PlaceStamp(writes, c.X, c.Y);
                    Put(writes);
                }
                _lastPaintCell = cell;
                CommitStrokePreview();
                break;
            case MapTool.RoundBrush when _lastPaintCell is { } last:
                // the disk swept along the way (fast moves leave no gaps)
                var swept = new HashSet<(int X, int Y)>();
                foreach (var c in MapCells.Line(last, cell).Skip(1)) swept.UnionWith(MapCells.Disk(c, BrushDiameter));
                var strokeWrites = new Dictionary<(int, int), StampCell>();
                FillWith(strokeWrites, swept, anchor: (0, 0));
                Put(strokeWrites);
                _lastPaintCell = cell;
                CommitStrokePreview();
                break;
            case MapTool.Terrain when _lastPaintCell is { } last:
                var path = new Dictionary<(int, int), StampCell>();
                foreach (var c in MapCells.ManhattanLine(last, cell).Skip(1)) PlaceTerrain(path, c);
                Put(path);
                _lastPaintCell = cell;
                _terrainLast = cell;
                CommitStrokePreview();
                break;
            case MapTool.Eraser when _lastPaintCell is { } last:
                EraseCells(MapCells.Line(last, cell).Skip(1), allLayers: (_mods & KeyModifiers.Shift) != 0);
                _lastPaintCell = cell;
                CommitStrokePreview();
                break;
            case MapTool.Bucket or MapTool.MagicWand or MapTool.SameTile when _matchSet is not null && Map is { } m && m.IsInside(cell.X, cell.Y):
                // dragging over other kinds of cell adds them: the region grows over them
                if (_matchSet.Add(MatchKey(cell.X, cell.Y))) _regionKey = null;
                break;
        }
    }

    // ------------------------------------------------------------------ the preview

    /// <summary>Works out what the tool would do at the cursor: the brush the canvas draws and the status text.</summary>
    private void RefreshBrush()
    {
        _brushWrites = [];
        var tiles = new Dictionary<(int, int), int>();
        var cells = new HashSet<(int, int)>();
        var status = "";
        if (Map is { } m && _pointer is { } p && !(IsCollisionBoxTool && IsCollisionView))
        {
            var cell = p.Cell;
            var shift = (_mods & KeyModifiers.Shift) != 0;
            var ctrl = (_mods & KeyModifiers.Control) != 0;
            var alt = (_mods & KeyModifiers.Alt) != 0;
            if (_rightDown && _captureFrom is { } from)
            {
                var area = MapArea.Between(from.X, from.Y, cell.X, cell.Y);
                foreach (var c in MapCells.Rect(area)) cells.Add(c);
                status = (IsEraserTool ? "Apagar área" : "Capturar área") + $" ({area.W} × {area.H})";
            }
            else switch (MapTool)
            {
                case MapTool.Stamp:
                    if (shift && ctrl)
                    {
                        if (_lineStart is { } center)
                        {
                            int rx = Math.Abs(cell.X - center.X), ry = Math.Abs(cell.Y - center.Y);
                            PlaceAlong(_brushWrites, MapCells.EllipseOutline(center, rx, ry));
                            status = $"Elipse (tamanho: {2 * rx + 1} × {2 * ry + 1})";
                        }
                        else cells.Add(cell);
                    }
                    else if (shift && _lineStart is { } start)
                    {
                        PlaceAlong(_brushWrites, MapCells.Line(start, cell));
                        status = $"Linha (comprimento: {Math.Max(Math.Abs(cell.X - start.X), Math.Abs(cell.Y - start.Y)) + 1})";
                    }
                    else PlaceStamp(_brushWrites, cell.X, cell.Y);
                    if (_brushWrites.Count == 0) cells.Add(cell);
                    break;

                case MapTool.RoundBrush:
                    FillWith(_brushWrites, MapCells.Disk(cell, BrushDiameter), anchor: (0, 0));
                    if (_brushWrites.Count == 0) cells.Add(cell);
                    status = $"Pincel (diâmetro: {BrushDiameter})";
                    break;

                case MapTool.Terrain:
                    if (shift && _terrainLast is { } last && !_leftDown)
                    {
                        foreach (var c in MapCells.ManhattanLine(last, cell)) PlaceTerrain(_brushWrites, c);
                        status = $"Linha (comprimento: {Math.Abs(cell.X - last.X) + Math.Abs(cell.Y - last.Y) + 1})";
                    }
                    else PlaceTerrain(_brushWrites, cell);
                    if (_brushWrites.Count == 0) cells.Add(cell);
                    if (alt) status = (status.Length > 0 ? status + " · " : "") + $"simetria {m.Width - 1 - cell.X}, {m.Height - 1 - cell.Y}";
                    break;

                case MapTool.Bucket:
                    var region = shift && !_leftDown ? WholeArea(cell) : FillRegion(cell);
                    if (region is not null) FillWith(_brushWrites, region);
                    break;

                case MapTool.Shape:
                    if (_shapeFrom is { } corner)
                    {
                        var rect = MapCells.DragRect(corner, cell, square: shift, squareLarger: false, centered: alt);
                        var shape = ShapeCircle ? MapCells.EllipseFilled(rect) : MapCells.Rect(rect).ToList();
                        FillWith(_brushWrites, shape);
                        status = $"{(ShapeCircle ? "Círculo" : "Retângulo")}: ({rect.W} × {rect.H})";
                    }
                    break;

                case MapTool.Eraser:
                    cells.Add(cell);
                    if (shift) status = "Apagar em todas as camadas";
                    break;

                case MapTool.Eyedropper:
                    cells.Add(cell);
                    status = EyedropText(cell.X, cell.Y);
                    break;

                case MapTool.RectSelect:
                    if (_selPressed && _selDragging)
                    {
                        var shiftToggled = ((_mods ^ _selPressMods) & KeyModifiers.Shift) != 0;
                        var ctrlToggled = ((_mods ^ _selPressMods) & KeyModifiers.Control) != 0;
                        var rect = MapCells.DragRect(_selFrom, cell, square: shiftToggled, squareLarger: true, centered: ctrlToggled)
                            .ClampTo(m.Width, m.Height);
                        _selPreview = MapCells.Rect(rect).ToHashSet();
                        status = $"Retângulo ({rect.W} × {rect.H})";
                    }
                    break;

                case MapTool.MagicWand or MapTool.SameTile:
                    var at = _selPressed && _fillOrigin is { } o ? o : cell;
                    if (m.IsInside(at.X, at.Y))
                    {
                        _selPreview = SelectRegion(at);
                        status = $"{_selPreview.Count} células";
                    }
                    else _selPreview = null;
                    break;
            }
            foreach (var ((x, y), c) in _brushWrites)
            {
                cells.Add((x, y));
                tiles[(x, y)] = PreviewTileOf(c);
            }
            if (_selPreview is { } sel) foreach (var c in sel) cells.Add(c);
        }
        _brush = cells.Count == 0 ? MapBrush.None : new MapBrush(tiles, cells);
        ToolStatus = status;
        OnPropertyChanged(nameof(MapHoverText));
        PaintChanged?.Invoke();
    }

    /// <summary>The tile a cell of the preview shows (-1: nothing to show, only the highlight).</summary>
    private int PreviewTileOf(StampCell c)
    {
        if (IsCollisionView) return -1;
        if (c.Tile is { } t) return t;
        return c.Char is { } ch && ch != ' ' ? SampleFor(ch) : -1;
    }

    /// <summary>The terrain char in hand (palette of the view), for Terreno and the terrain mode.</summary>
    private char? TerrainChar => SelectedBrush?.Char;

    /// <summary>One copy of what the stamp tools paint, with the cursor on (cx, cy).</summary>
    private void PlaceStamp(Dictionary<(int, int), StampCell> into, int cx, int cy)
    {
        if (IsCollisionView)
        {
            into[(cx, cy)] = InkCell;
            return;
        }
        if (TerrainFillMode)
        {
            if (TerrainChar is { } ch) into[(cx, cy)] = StampCell.OfChar(ch);
            return;
        }
        if (Stamp is not { } s) return;
        if (RandomMode)
        {
            if (s.Random(_rng) is { } r) into[(cx, cy)] = r;
            return;
        }
        var (ox, oy) = s.Origin(cx, cy);
        foreach (var (x, y, c) in s.Cells()) into[(ox + x, oy + y)] = c;
    }

    /// <summary>Copies of the stamp along a line/ellipse, each where it does not overlap the copies already placed.</summary>
    private void PlaceAlong(Dictionary<(int, int), StampCell> into, IEnumerable<(int X, int Y)> points)
    {
        var taken = new HashSet<(int, int)>();
        foreach (var (x, y) in points)
        {
            var copy = new Dictionary<(int, int), StampCell>();
            PlaceStamp(copy, x, y);
            if (copy.Keys.Any(taken.Contains)) continue;
            foreach (var (k, v) in copy) { into[k] = v; taken.Add(k); }
        }
    }

    /// <summary>Terreno on a cell (and on its mirror with Alt).</summary>
    private void PlaceTerrain(Dictionary<(int, int), StampCell> into, (int X, int Y) cell)
    {
        StampCell value;
        if (IsCollisionView) value = InkCell;
        else if (TerrainChar is { } ch) value = StampCell.OfChar(ch);
        else return;
        into[cell] = value;
        if ((_mods & KeyModifiers.Alt) != 0 && Map is { } m) into[(m.Width - 1 - cell.X, m.Height - 1 - cell.Y)] = value;
    }

    /// <summary>
    /// What the fill tools put in these cells: the stamp repeated from the top-left of the area (or from
    /// <paramref name="anchor"/>: the Pincel keeps it on the map's corner, so a multi-tile stamp lines up between
    /// strokes), random cells, or the terrain.
    /// </summary>
    private void FillWith(Dictionary<(int, int), StampCell> into, IReadOnlyCollection<(int X, int Y)> region, (int X, int Y)? anchor = null)
    {
        if (region.Count == 0) return;
        if (IsCollisionView)
        {
            foreach (var c in region) into[c] = InkCell;
            return;
        }
        if (TerrainFillMode)
        {
            if (TerrainChar is { } ch) foreach (var c in region) into[c] = StampCell.OfChar(ch);
            return;
        }
        if (Stamp is not { } s) return;
        if (RandomMode)
        {
            foreach (var c in region) if (s.Random(_rng) is { } r) into[c] = r;
            return;
        }
        if (anchor is not { } a)
        {
            var b = MapCells.Bounds(region);
            a = (b.X, b.Y);
        }
        var (ax, ay) = a;
        foreach (var (x, y) in region)
            if (s.PatternAt(x, y, ax, ay) is { } v) into[(x, y)] = v;
    }

    // ------------------------------------------------------------------ regions (Balde, Varinha, Mesmo tile)

    /// <summary>What a cell "is" for the region tools: its terrain char, its tile on index layers, its wall shape on Colisão.</summary>
    private int MatchKey(int x, int y)
    {
        if (Map is not { } m) return int.MinValue;
        if (IsCollisionView) return Collision is { } c ? c.ShapeOf(m, x, y) : 0;
        if (PaintLayerDoc is not { } layer) return int.MinValue;
        var p = PendingAt((layer.Name, x, y));
        if (layer.Raw) return p is { SetsTile: true, Tile: { } t } ? t : m.TileAt(layer, x, y);
        return p?.Char ?? m.CharAt(layer, x, y);
    }

    /// <summary>Balde: the connected cells like the one under the cursor (kept while the cursor stays inside it), clipped to the selection.</summary>
    private HashSet<(int X, int Y)>? FillRegion((int X, int Y) cell)
    {
        if (Map is not { } m) return null;
        var origin = _leftDown && _fillOrigin is { } o ? o : cell;
        if (!m.IsInside(origin.X, origin.Y)) return null;
        var match = _leftDown && _matchSet is not null ? _matchSet : [MatchKey(origin.X, origin.Y)];
        // dragging: the region changes only when the drag adds a kind of cell
        if (_leftDown && _regionKey is not null && _region is { } held) return held;
        // the same region while the cursor stays in it (cheap hover over a big area)
        if (!_leftDown && _region is { } cached && _regionKey is { Shift: false } key && cached.Contains(cell) && match.Contains(key.Kind))
            return cached;
        if (!_leftDown && DoesNothing(match)) return _region = [];
        var region = Flood(origin, match);
        ClipToSelection(region);
        _region = region;
        _regionKey = (origin.X, origin.Y, false, MatchKey(origin.X, origin.Y));
        return region;
    }

    /// <summary>A single cell stamp equal to the cell clicked: filling would change nothing.</summary>
    private bool DoesNothing(HashSet<int> match)
    {
        if (match.Count != 1) return false;
        var kind = match.First();
        if (IsCollisionView) return InkCell.Tile == kind;
        if (TerrainFillMode) return TerrainChar == kind;
        if (RandomMode || Stamp is not { IsSingle: true } s || s[0, 0] is not { } c) return false;
        return PaintLayerDoc is { Raw: true } ? c.Tile == kind : c.Tile is null && c.Char == kind;
    }

    /// <summary>Balde with Shift: the whole selection, or the whole layer (the cursor inside it).</summary>
    private HashSet<(int X, int Y)>? WholeArea((int X, int Y) cell)
    {
        if (Map is not { } m) return null;
        var sel = SelectionCells();
        if (sel.Count > 0) return sel.Contains(cell) ? sel : null;
        if (!m.IsInside(cell.X, cell.Y)) return null;
        return _wholeArea ??= MapCells.Rect(new MapArea(0, 0, m.Width, m.Height)).ToHashSet();
    }

    /// <summary>4-connected cells from <paramref name="from"/> whose kind is in <paramref name="match"/>.</summary>
    private HashSet<(int X, int Y)> Flood((int X, int Y) from, HashSet<int> match)
    {
        var region = new HashSet<(int, int)>();
        if (Map is not { } m || !m.IsInside(from.X, from.Y)) return region;
        var stack = new Stack<(int X, int Y)>();
        stack.Push(from);
        while (stack.Count > 0)
        {
            var (x, y) = stack.Pop();
            if (!m.IsInside(x, y) || region.Contains((x, y)) || !match.Contains(MatchKey(x, y))) continue;
            // the whole run of this row at once, then the rows above and below it
            int l = x, r = x;
            while (l - 1 >= 0 && !region.Contains((l - 1, y)) && match.Contains(MatchKey(l - 1, y))) l--;
            while (r + 1 < m.Width && !region.Contains((r + 1, y)) && match.Contains(MatchKey(r + 1, y))) r++;
            for (var i = l; i <= r; i++)
            {
                region.Add((i, y));
                if (y > 0) stack.Push((i, y - 1));
                if (y + 1 < m.Height) stack.Push((i, y + 1));
            }
        }
        return region;
    }

    /// <summary>Varinha / Mesmo tile: the cells they would pick from <paramref name="at"/> (kept while nothing changes them).</summary>
    private HashSet<(int X, int Y)> SelectRegion((int X, int Y) at)
    {
        var pressed = _selPressed && _matchSet is not null;
        if (pressed && _regionKey is not null && _region is { } held) return held;
        var kind = MatchKey(at.X, at.Y);
        if (!pressed && _region is { } cached && _regionKey is { Shift: false } key && key.Kind == kind && cached.Contains(at))
            return cached;
        if (!pressed && MapTool == MapTool.SameTile)
        {
            // hovering: every cell of each kind once, not a scan of the map per cell crossed
            if (!_kindCells.TryGetValue(kind, out var same)) _kindCells[kind] = same = AllMatching([kind]);
            return same;
        }
        var match = pressed ? _matchSet! : [kind];
        var region = MapTool == MapTool.MagicWand ? Flood(at, match) : AllMatching(match);
        _region = region;
        _regionKey = (at.X, at.Y, false, kind);
        return region;
    }

    /// <summary>The map changed under the region tools: their cached region is computed again.</summary>
    private void ForgetRegion()
    {
        _region = null;
        _regionKey = null;
        _kindCells.Clear();
        _wholeArea = null;
    }

    private readonly Dictionary<int, HashSet<(int X, int Y)>> _kindCells = [];
    private HashSet<(int X, int Y)>? _wholeArea;

    private HashSet<(int X, int Y)> AllMatching(HashSet<int> match)
    {
        var cells = new HashSet<(int, int)>();
        if (Map is not { } m) return cells;
        for (var y = 0; y < m.Height; y++)
            for (var x = 0; x < m.Width; x++)
                if (match.Contains(MatchKey(x, y))) cells.Add((x, y));
        return cells;
    }

    // ------------------------------------------------------------------ the selection

    private IReadOnlyList<MapArea>? _selCellsOf;
    private HashSet<(int X, int Y)> _selCells = [];

    /// <summary>The selected cells (empty = nothing selected: the tools paint anywhere).</summary>
    private HashSet<(int X, int Y)> SelectionCells()
    {
        if (!ReferenceEquals(_selCellsOf, MapSelection))
        {
            _selCellsOf = MapSelection;
            _selCells = MapCells.FromAreas(MapSelection);
        }
        return _selCells;
    }

    private void ClipToSelection(HashSet<(int X, int Y)> cells)
    {
        var sel = SelectionCells();
        if (sel.Count > 0) cells.IntersectWith(sel);
    }

    private void ApplySelection(SelectionMode mode, IReadOnlyCollection<(int X, int Y)> region)
    {
        if (Map is not { } m) return;
        var current = new HashSet<(int, int)>(SelectionCells());
        switch (mode)
        {
            case SelectionMode.Replace: current = [.. region]; break;
            case SelectionMode.Add: current.UnionWith(region); break;
            case SelectionMode.Subtract: current.ExceptWith(region); break;
            case SelectionMode.Intersect: current.IntersectWith(region); break;
        }
        current.RemoveWhere(c => !m.IsInside(c.Item1, c.Item2));
        MapSelection = current.Count == 0 ? null : MapCells.ToAreas(current);
    }

    [RelayCommand]
    private void SelectAllCells()
    {
        if (Map is { } m) MapSelection = [new MapArea(0, 0, m.Width, m.Height)];
    }

    [RelayCommand] private void SelectNoCells() => MapSelection = null;

    [RelayCommand]
    private void InvertSelection()
    {
        if (Map is not { } m) return;
        var sel = SelectionCells();
        var inverted = MapCells.Rect(new MapArea(0, 0, m.Width, m.Height)).Where(c => !sel.Contains(c)).ToList();
        MapSelection = inverted.Count == 0 ? null : MapCells.ToAreas(inverted);
    }

    // ------------------------------------------------------------------ copy, cut, paste, delete

    /// <summary>The copied cells (shared by every map, as Tiled's clipboard) and where they came from.</summary>
    private static (PaintStamp Stamp, int X, int Y)? s_clipboard;

    [RelayCommand]
    private void CopySelection()
    {
        if (Map is null || PaintLayerDoc is null || SelectionCells() is not { Count: > 0 } sel || IsCollisionView) return;
        var b = MapCells.Bounds(sel);
        s_clipboard = (ReadStamp(b, sel.Contains), b.X, b.Y);
        PaintStatus = $"Copiado: {sel.Count} células de {PaintLayer}";
        PaintFailed = false;
    }

    [RelayCommand]
    private void CutSelection()
    {
        if (SelectionCells() is not { Count: > 0 } sel || IsCollisionView) return;
        CopySelection();
        if (!BeginWrite()) return;
        EraseCells(sel, allLayers: false);
        EndWrite();
        MapSelection = null;
    }

    /// <summary>Delete: empties the selected cells (the selection stays). On Colisão it frees them.</summary>
    [RelayCommand]
    private void DeleteSelection()
    {
        if (SelectionCells() is not { Count: > 0 } sel) return;
        if (!BeginWrite()) return;
        EraseCells(sel, allLayers: false);
        EndWrite();
    }

    /// <summary>Ctrl+V: the copied cells become the stamp (Carimbo in hand); a click puts them down.</summary>
    [RelayCommand]
    private void PasteStamp()
    {
        if (s_clipboard is not { } clip) return;
        MapSelection = null;
        SetStamp(clip.Stamp);
    }

    /// <summary>Ctrl+Shift+V: the copied cells back at the place they were copied from.</summary>
    [RelayCommand]
    private void PasteInPlace()
    {
        if (s_clipboard is not { } clip || IsCollisionView) return;
        if (!BeginWrite()) return;
        var writes = new Dictionary<(int, int), StampCell>();
        foreach (var (x, y, c) in clip.Stamp.Cells()) writes[(clip.X + x, clip.Y + y)] = c;
        Put(writes);
        EndWrite();
    }

    /// <summary>The cells of the paint layer in the area (both the char and the tile drawn), as a stamp trimmed to what is not empty.</summary>
    private PaintStamp ReadStamp(MapArea area, Func<(int X, int Y), bool>? keep = null, MapLayer? from = null)
    {
        var m = Map!;
        var layer = from ?? PaintLayerDoc!;
        var cells = new StampCell?[area.W * area.H];
        for (var y = 0; y < area.H; y++)
            for (var x = 0; x < area.W; x++)
            {
                int mx = area.X + x, my = area.Y + y;
                if (!m.IsInside(mx, my) || keep?.Invoke((mx, my)) == false) continue;
                var p = PendingAt((layer.Name, mx, my));
                var tile = p is { SetsTile: true, Tile: { } pt } ? pt : p is { Char: not null } ? -1 : m.TileAt(layer, mx, my);
                if (layer.Raw)
                {
                    if (tile >= 0) cells[y * area.W + x] = StampCell.OfTile(tile);
                    continue;
                }
                var ch = p?.Char ?? m.CharAt(layer, mx, my);
                if (ch == ' ' && tile < 0) continue;   // empty: a hole of the stamp
                cells[y * area.W + x] = new StampCell(ch, tile >= 0 ? tile : null);
            }
        return Trim(new PaintStamp(area.W, area.H, cells));
    }

    private static PaintStamp Trim(PaintStamp s)
    {
        var used = s.Cells().Select(c => (c.X, c.Y)).ToList();
        if (used.Count == 0) return s;
        var b = MapCells.Bounds(used);
        var cells = new StampCell?[b.W * b.H];
        foreach (var (x, y, c) in s.Cells()) cells[(y - b.Y) * b.W + x - b.X] = c;
        return new PaintStamp(b.W, b.H, cells);
    }

    /// <summary>Right drag released: the area becomes the stamp (Shift: and it is erased from the map).</summary>
    private void CaptureArea(MapArea area, bool cut)
    {
        if (Map is null || PaintLayerDoc is null || IsCollisionView) return;
        var stamp = ReadStamp(area);
        if (!stamp.Cells().Any()) return;
        if (cut && BeginWrite())
        {
            EraseCells(MapCells.Rect(area), allLayers: false);
            EndWrite();
        }
        var tool = MapTool;
        SetStamp(stamp);
        MapTool = tool is MapTool.RoundBrush or MapTool.Bucket or MapTool.Shape ? tool : MapTool.Stamp;
    }

    private void EraseArea(MapArea area, bool allLayers)
    {
        if (!BeginWrite()) return;
        EraseCells(MapCells.Rect(area), allLayers);
        EndWrite();
    }

    // ------------------------------------------------------------------ eyedroppers

    /// <summary>Ctrl+right click: the top visible layer with something on the cell becomes the paint layer.</summary>
    private void PickLayerAt(int x, int y)
    {
        if (Map is not { } m || !m.IsInside(x, y)) return;
        if (m.TopLayerAt(x, y, IsLayerVisible) is { } top && !IsCollisionLayerName(top.Name) && PaintLayerNames.Contains(top.Name))
            PaintLayer = top.Name;
    }

    /// <summary>Terreno, right click: the terrain under the cursor goes into the palette.</summary>
    private void PickTerrainAt(int x, int y)
    {
        if (IsCollisionView) { PickInkAt(x, y); return; }
        if (Map is not { } m || !m.IsInside(x, y) || PaintLayerDoc is not { Raw: false } layer) return;
        var ch = PendingAt((layer.Name, x, y))?.Char ?? m.CharAt(layer, x, y);
        if (PaintBrushes.FirstOrDefault(b => b.Char == ch) is { } brush) SelectedBrush = brush;
        if (IsReliefView) foreach (var l in ReliefLevels) l.IsSelected = l.Char == ch;
    }

    /// <summary>Colisão, right click: the shape of the cell becomes the ink.</summary>
    private void PickInkAt(int x, int y)
    {
        if (Map is not { } m || Collision is not { } c || !m.IsInside(x, y)) return;
        var shape = c.ShapeOf(m, x, y);
        SelectedCollisionInk = CollisionInks.FirstOrDefault(i => i.Shape == shape) ?? SelectedCollisionInk;
    }

    /// <summary>
    /// Conta-gotas: what a click at (x, y) would take. The paint layer's cell, or (empty there) the top visible layer
    /// with something on the cell; null when there is nothing to take.
    /// </summary>
    private (MapLayer Layer, PaintStamp Stamp)? EyedropTarget(int x, int y)
    {
        if (Map is not { } m || !m.IsInside(x, y) || PaintLayerDoc is not { } current) return null;
        var one = new MapArea(x, y, 1, 1);
        if (IsLayerVisible(current) && ReadStamp(one, from: current) is { } here && here.Cells().Any()) return (current, here);
        if (m.TopLayerAt(x, y, IsLayerVisible) is { } top && top != current && !IsCollisionLayerName(top.Name) && PaintLayerNames.Contains(top.Name)
            && ReadStamp(one, from: top) is { } below && below.Cells().Any())
            return (top, below);
        return null;
    }

    /// <summary>The status line over a cell with the Conta-gotas: what a click takes.</summary>
    private string EyedropText(int x, int y)
    {
        if (IsCollisionView) return "Pegar a forma da colisão";
        if (IsReliefView) return "Pegar o nível de relevo";
        if (EyedropTarget(x, y) is not { } t) return "Conta-gotas: célula vazia";
        var text = t.Stamp[0, 0] is { } c ? CellText(c) : "";
        return $"Pegar: {text}" + (t.Layer != PaintLayerDoc ? $" (camada {t.Layer.Name})" : "");
    }

    /// <summary>
    /// Conta-gotas, click: the cell becomes what the tools paint (the stamp, or the material when Terreno was in hand),
    /// the tileset marks its tile and the painting tool used before comes back. Colisão takes the shape; Relevo the level.
    /// </summary>
    private void EyedropAt(int x, int y)
    {
        var back = _previousTool is MapTool.Stamp or MapTool.RoundBrush or MapTool.Terrain or MapTool.Bucket or MapTool.Shape
            ? _previousTool : MapTool.Stamp;
        if (IsCollisionView)
        {
            PickInkAt(x, y);
            MapTool = back == MapTool.Terrain ? MapTool.Stamp : back;
            return;
        }
        if (IsReliefView)
        {
            PickTerrainAt(x, y);
            MapTool = back;
            return;
        }
        if (EyedropTarget(x, y) is not { } t)
        {
            PaintStatus = "Conta-gotas: nada nessa célula.";
            PaintFailed = true;
            return;
        }
        if (t.Layer != PaintLayerDoc) PaintLayer = t.Layer.Name;
        if (back == MapTool.Terrain && !t.Layer.Raw)
        {
            PickTerrainAt(x, y);
            MapTool = MapTool.Terrain;
        }
        else
        {
            SetStamp(t.Stamp);
            MapTool = back == MapTool.Terrain ? MapTool.Stamp : back;
        }
        if (t.Stamp[0, 0] is { Tile: { } tile } && tile >= 0) SelectedTile = tile;
        PaintStatus = $"Pego: {(t.Stamp[0, 0] is { } c ? CellText(c) : "")} · camada {t.Layer.Name}";
        PaintFailed = false;
    }

    // ------------------------------------------------------------------ writing (map layer or collision)

    /// <summary>The ink of the Colisão view as a cell (its shape in Tile: 0 free, 1 wall, 2–5 half tiles).</summary>
    private StampCell InkCell => StampCell.OfTile(SelectedCollisionInk?.Shape ?? 1);

    /// <summary>Opens a stroke: the map version and layer can take it (or the collision gets its undo snapshot).</summary>
    private bool BeginWrite()
    {
        if (IsCollisionView)
        {
            EnsureCollision();
            if (Collision is null) return false;
            if (!_collisionStroke)
            {
                PushCollisionUndo();
                _collisionStroke = true;
                _collisionChanged = false;
            }
            return true;
        }
        if (!CanPaintHere(out var why))
        {
            PaintStatus = why;
            PaintFailed = true;
            return false;
        }
        if (PaintLayerDoc is { } layer && !IsLayerVisible(layer))
        {
            PaintStatus = $"A camada {layer.Name} está oculta: mostre-a para pintar.";
            PaintFailed = true;
            return false;
        }
        _stroke ??= [];
        _strokeKeys ??= [];
        return true;
    }

    private bool _collisionChanged;

    /// <summary>Closes the stroke: it becomes one step of the map's undo stack (in memory; Ctrl+S saves) or the collision is marked changed.</summary>
    private void EndWrite()
    {
        if (_collisionStroke)
        {
            _collisionStroke = false;
            if (_collisionChanged) Touch();
            else DropCollisionUndo();
            return;
        }
        if (_stroke is null && _pending.Count == 0) return;
        _stroke = null;
        _strokeKeys = null;
        CommitStroke();
    }

    /// <summary>Puts cells into the stroke: inside the map and the selection only (the preview is not clipped).</summary>
    private void Put(IReadOnlyDictionary<(int, int), StampCell> writes)
    {
        if (Map is not { } m || writes.Count == 0) return;
        ForgetRegion();
        var sel = SelectionCells();
        if (IsCollisionView)
        {
            if (Collision is not { } col) return;
            foreach (var ((x, y), c) in writes)
            {
                if (!m.IsInside(x, y) || sel.Count > 0 && !sel.Contains((x, y))) continue;
                _collisionChanged |= SetShape(m, col, x, y, c.Tile ?? 1);
            }
            CollisionChanged?.Invoke();
            return;
        }
        if (PaintLayerDoc is not { } layer) return;
        foreach (var ((x, y), c) in writes)
        {
            if (!m.IsInside(x, y) || sel.Count > 0 && !sel.Contains((x, y))) continue;
            if (ToPending(layer, c) is { } cell) SetPending((layer.Name, x, y), cell);
        }
    }

    /// <summary>Empties cells: the char ' ' (or no tile on index layers); on Colisão, frees them.</summary>
    private void EraseCells(IEnumerable<(int X, int Y)> cells, bool allLayers)
    {
        if (Map is not { } m) return;
        ForgetRegion();
        var sel = SelectionCells();
        var list = cells.Where(c => m.IsInside(c.X, c.Y) && (sel.Count == 0 || sel.Contains(c))).ToList();
        if (IsCollisionView)
        {
            if (Collision is not { } col) return;
            foreach (var (x, y) in list) _collisionChanged |= SetShape(m, col, x, y, 0);
            CollisionChanged?.Invoke();
            return;
        }
        var layers = allLayers
            ? m.Layers.Where(l => !IsCollisionLayerName(l.Name)).ToList()
            : PaintLayerDoc is { } one ? [one] : [];
        foreach (var layer in layers)
            foreach (var (x, y) in list)
                SetPending((layer.Name, x, y), layer.Raw ? new PendingCell(null, true, -1) : new PendingCell(' ', false, null));
    }

    private static PendingCell? ToPending(MapLayer layer, StampCell c)
    {
        if (layer.Raw) return c.Tile is { } t ? new PendingCell(null, true, t) : null;
        if (c.Char is null && c.Tile is null) return null;
        return new PendingCell(c.Char, c.Tile is not null, c.Tile);
    }

    private void SetPending((string, int, int) key, PendingCell cell)
    {
        if (_pending.TryGetValue(key, out var had) && had == cell) return;
        if (_strokeKeys?.Add(key) == true) _stroke?.Add((key, null));
        _pending[key] = cell;
        _previewDirty.Add((key.Item2, key.Item3));
    }

    private static bool SetShape(MapDocument m, CollisionMap c, int x, int y, int shape) => shape switch
    {
        0 => c.SetSolid(m, x, y, false),
        1 => c.SetSolid(m, x, y, true),
        _ => c.SetSlope(m, x, y, shape),
    };

    // ------------------------------------------------------------------ keys

    /// <summary>The keys of the map tools (the canvas asks first; true = used).</summary>
    public bool ToolKey(Key key, KeyModifiers mods)
    {
        var ctrl = (mods & KeyModifiers.Control) != 0;
        var shift = (mods & KeyModifiers.Shift) != 0;
        var alt = (mods & KeyModifiers.Alt) != 0;
        if (ctrl)
        {
            switch (key)
            {
                case Key.Z when shift: RedoMapTool(); return true;
                case Key.Z: UndoMapTool(); return true;
                case Key.Y: RedoMapTool(); return true;
                case Key.A when shift: SelectNoCells(); return true;
                case Key.A: SelectAllCells(); return true;
                case Key.I: InvertSelection(); return true;
                case Key.C when !shift: CopySelection(); return true;
                case Key.X: CutSelection(); return true;
                case Key.V when shift: PasteInPlace(); return true;
                case Key.V: PasteStamp(); return true;
                case Key.G: MapShowGrid = !MapShowGrid; return true;
                case Key.PageUp or Key.PageDown: StepPaintLayer(key == Key.PageUp ? 1 : -1); return true;
                case >= Key.D1 and <= Key.D9 when !shift && Stamp is { } keep:
                    _quickStamps[key - Key.D1] = keep;
                    PaintStatus = $"Carimbo guardado no {key - Key.D0} (tecla {key - Key.D0} pega de volta)";
                    PaintFailed = false;
                    return true;
            }
            return false;
        }
        if (alt) return false;
        switch (key)
        {
            case Key.Escape:
                if (_leftDown || _rightDown || _lineStart is not null || _terrainLast is not null && IsTerrainTool)
                {
                    CancelToolAction();
                    _terrainLast = null;
                    RefreshBrush();
                    return true;
                }
                if (IsCollisionView && (DraftBox is not null || SelectedBox is not null)) { CollisionEscape(); return true; }
                if (MapSelection is not null) { MapSelection = null; return true; }
                return false;
            case Key.Delete or Key.Back:
                if (IsCollisionView && SelectedBox is not null) { DeleteSelectedBox(); return true; }
                if (HasMapSelection) { DeleteSelection(); return true; }
                return false;
            case Key.H when !shift: HighlightCurrentLayer = !HighlightCurrentLayer; return true;
        }
        if (!shift)
        {
            MapTool? pick = key switch
            {
                Key.B => MapTool.Stamp, Key.N => MapTool.RoundBrush, Key.T => MapTool.Terrain, Key.F => MapTool.Bucket, Key.P => MapTool.Shape,
                Key.E => MapTool.Eraser, Key.I => MapTool.Eyedropper, Key.R => MapTool.RectSelect, Key.W => MapTool.MagicWand, Key.S => MapTool.SameTile,
                Key.C when IsCollisionView => MapTool.CollisionBox,
                _ => null,
            };
            if (pick is { } t) { PickToolByKey(t); return true; }
            if (key is >= Key.D1 and <= Key.D9)
            {
                var i = key - Key.D1;
                if (IsCollisionView && i < CollisionInks.Count) { PickCollisionInk(CollisionInks[i]); return true; }
                if (_quickStamps[i] is { } quick) { SetStamp(quick); return true; }
                return false;
            }
        }
        // Pincel: [ and ] (or , and .) shrink and grow the brush
        if (IsRoundBrushTool && !shift)
        {
            switch (key)
            {
                case Key.OemOpenBrackets or Key.OemComma: BrushDiameter--; return true;
                case Key.OemCloseBrackets or Key.OemPeriod: BrushDiameter++; return true;
            }
        }
        // the stamp actions work while a stamp tool is in hand
        if (!UsesStampActions) return false;
        switch (key)
        {
            case Key.D when !shift: RandomMode = !RandomMode; return true;
            case Key.X when !shift: FlipStampHorizontal(); return true;
            case Key.Y when !shift: FlipStampVertical(); return true;
            case Key.Z when shift: RotateStampLeft(); return true;
            case Key.Z: RotateStampRight(); return true;
        }
        return false;
    }

    /// <summary>Ctrl+PageUp/PageDown: the paint layer above/below.</summary>
    private void StepPaintLayer(int delta)
    {
        if (PaintLayerNames.Count == 0) return;
        // the list is bottom → top; PageUp goes up
        var i = PaintLayer is { } l ? PaintLayerNames.IndexOf(l) : 0;
        PaintLayer = PaintLayerNames[Math.Clamp(i + delta, 0, PaintLayerNames.Count - 1)];
    }

    [RelayCommand]
    private void RedoMapTool()
    {
        if (IsCollisionView) CollisionRedo();
        else PaintRedo();
    }
}
