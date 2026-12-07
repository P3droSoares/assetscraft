using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using AssetsCraft.Core.Maps;

namespace AssetsCraft.Desktop.ViewModels;

public enum PaintTool { Pencil, Rect, Fill, Eraser, Picker }

/// <summary>A terrain char of the paint layer, with the tile it usually draws (for the swatch).</summary>
public sealed partial class PaintBrushItem(char ch, int sampleTile, int count, MapDocument doc) : ObservableObject
{
    public char Char { get; } = ch;
    public int SampleTile { get; } = sampleTile;
    public int Count { get; } = count;
    public MapDocument Document { get; } = doc;
    public string Label => Char == ' ' ? "vazio" : $"'{Char}'";
    public string Tip => $"{Label} · {(Count == 0 ? "ainda não usado nesta camada" : $"{Count} células")}" +
                         (SampleTile >= 0 && Document.TileName(SampleTile) is { Length: > 0 } n ? $" · {n}" : "");
    [ObservableProperty] private bool _isSelected;
}

/// <summary>What the map canvas asks of the paint mode (implemented by <see cref="ProjectViewModel"/>).</summary>
public interface IMapPainter
{
    bool IsPainting { get; }
    int BrushSize { get; }
    /// <summary>Area of the rectangle being dragged (Retângulo), for the preview.</summary>
    MapArea? PaintShape { get; }
    /// <summary>Pending cells: what each would draw (-1 = emptied).</summary>
    IReadOnlyDictionary<(int X, int Y), int> PaintPreview { get; }
    void PaintBegin(int x, int y);
    void PaintMove(int x, int y);
    void PaintEnd();
    void PaintPick(int x, int y);
    void PaintUndo();
    void PaintKey(PaintTool tool);
    event Action? PaintChanged;
}

/// <summary>
/// Pintar: hand painting like Tiled, straight on the map. Terrain paints the char of a layer (what the game's map file
/// stores; borders come out right because the rules run again on Aplicar); Tile exato puts one specific tile on a cell
/// (only the drawing: the game sees it through the baked map). Changes stay pending, shown on the map, until Aplicar
/// writes them into the map source and renders a new version.
/// </summary>
public sealed partial class ProjectViewModel : IMapPainter
{
    private readonly record struct PendingCell(char? Char, bool SetsTile, int? Tile);

    private readonly Dictionary<(string Layer, int X, int Y), PendingCell> _pending = [];
    private readonly Stack<List<((string, int, int) Key, PendingCell? Before)>> _undo = new();
    private List<((string, int, int) Key, PendingCell? Before)>? _stroke;
    private HashSet<(string, int, int)>? _strokeKeys;
    private (int X, int Y)? _strokeLast;
    private (int X, int Y)? _shapeFrom;
    private Dictionary<(int X, int Y), int> _preview = [];
    private Dictionary<char, int> _samples = [];

    public event Action? PaintChanged;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(MapHoverText), nameof(IsSelecting))]
    private bool _isPainting;

    public bool IsSelecting => !IsPainting;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsPencil), nameof(IsRectTool), nameof(IsFillTool), nameof(IsEraser), nameof(IsPicker))]
    private PaintTool _paintTool = PaintTool.Pencil;

    public bool IsPencil => PaintTool == PaintTool.Pencil;
    public bool IsRectTool => PaintTool == PaintTool.Rect;
    public bool IsFillTool => PaintTool == PaintTool.Fill;
    public bool IsEraser => PaintTool == PaintTool.Eraser;
    public bool IsPicker => PaintTool == PaintTool.Picker;

    public static readonly int[] BrushSizes = [1, 2, 3, 5, 9];
    public IReadOnlyList<int> BrushSizeList => BrushSizes;
    [ObservableProperty] private int _brushSize = 1;

    public ObservableCollection<string> PaintLayerNames { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PaintLayerIsRaw), nameof(CanPaintTerrain))]
    private string? _paintLayer;

    public bool PaintLayerIsRaw => PaintLayerDoc?.Raw == true;
    public bool CanPaintTerrain => !PaintLayerIsRaw;
    private MapLayer? PaintLayerDoc => Map?.Layers.FirstOrDefault(l => l.Name == PaintLayer);

    /// <summary>False = terreno (char); true = tile exato (<see cref="SelectedTile"/>).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PaintsTerrain), nameof(PaintTileText))]
    private bool _paintExactTile;

    public bool PaintsTerrain => !PaintExactTile;

    public ObservableCollection<PaintBrushItem> PaintBrushes { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PaintBrushText))]
    private PaintBrushItem? _selectedBrush;

    public string PaintBrushText => SelectedBrush is { } b ? $"Pincel {b.Tip}" : "Escolha um terreno";
    public string PaintTileText => HasSelectedTile ? $"Tile #{SelectedTile}{(Map!.TileName(SelectedTile) is { Length: > 0 } n ? " · " + n : "")}"
        : "Escolha o tile no Tileset ou com o conta-gotas (botão direito)";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPendingPaint), nameof(PendingPaintText))]
    [NotifyCanExecuteChangedFor(nameof(ApplyPaintCommand), nameof(DiscardPaintCommand), nameof(UndoPaintCommand))]
    private int _pendingPaintCount;

    public bool HasPendingPaint => PendingPaintCount > 0;
    public string PendingPaintText => PendingPaintCount == 1 ? "1 célula pintada" : $"{PendingPaintCount} células pintadas";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ApplyPaintCommand), nameof(DiscardPaintCommand))]
    private bool _isApplyingPaint;

    [ObservableProperty] private string? _paintStatus;
    [ObservableProperty] private bool _paintFailed;

    public MapArea? PaintShape { get; private set; }
    public IReadOnlyDictionary<(int X, int Y), int> PaintPreview => _preview;

    partial void OnIsPaintingChanged(bool value)
    {
        if (!value && (ShowsPaintOptions || MapTool == MapTool.Relief)) MapTool = MapTool.Select;
        if (value) RefreshPaintChoices();
        PaintShape = null;
        PaintChanged?.Invoke();
    }

    partial void OnPaintLayerChanged(string? value)
    {
        RefreshBrushes();
        if (PaintLayerIsRaw) PaintExactTile = true;
    }

    partial void OnSelectedBrushChanged(PaintBrushItem? value)
    {
        foreach (var b in PaintBrushes) b.IsSelected = b == value;
        foreach (var l in ReliefLevels) l.IsSelected = MapTool == MapTool.Relief && l.Char == value?.Char;
        if (value is not null) PaintExactTile = false;
    }

    partial void OnSelectedTileChanged(int value) => OnPropertyChanged(nameof(PaintTileText));

    [RelayCommand]
    private void SetPaintMode(string? on) => IsPainting = on == "1";

    [RelayCommand]
    private void SetPaintTool(string? tool)
    {
        if (Enum.TryParse<PaintTool>(tool, out var t)) PaintTool = t;
    }

    [RelayCommand]
    private void SetPaintKind(string? exact) => PaintExactTile = exact == "1" || PaintLayerIsRaw;

    [RelayCommand]
    private void PickBrush(PaintBrushItem? brush) => SelectedBrush = brush;

    /// <summary>Layers and brushes of the version on screen (called when the map changes and when Pintar opens).</summary>
    private void RefreshPaintChoices()
    {
        if (Map is not { } m) return;
        var keep = PaintLayer;
        PaintLayerNames.Clear();
        // the generated collision layer is edited with the collision tools, not painted (it would split the collision in two)
        foreach (var l in m.Layers.Where(l => !IsCollisionLayerName(l.Name))) PaintLayerNames.Add(l.Name);
        PaintLayer = keep is not null && PaintLayerNames.Contains(keep) ? keep
            : m.Layers.FirstOrDefault(l => l.Name is "chao" or "chão" or "ground")?.Name
              ?? m.Layers.FirstOrDefault(l => l.Visible && !l.Raw)?.Name ?? m.Layers.FirstOrDefault()?.Name;
        RefreshBrushes();
        RebuildPreview();
    }

    private void RefreshBrushes()
    {
        var keep = SelectedBrush?.Char;
        PaintBrushes.Clear();
        _samples = [];
        if (Map is not { } m || PaintLayerDoc is not { Raw: false } layer)
        {
            SelectedBrush = null;
            return;
        }
        // which tile each char draws most often in this layer: the swatch and the preview while painting
        var counts = new Dictionary<char, int>();
        var tiles = new Dictionary<char, Dictionary<int, int>>();
        for (var y = 0; y < m.Height; y++)
            for (var x = 0; x < m.Width; x++)
            {
                var c = m.CharAt(layer, x, y);
                counts[c] = counts.GetValueOrDefault(c) + 1;
                var t = m.TileAt(layer, x, y);
                if (t < 0) continue;
                if (!tiles.TryGetValue(c, out var per)) tiles[c] = per = [];
                per[t] = per.GetValueOrDefault(t) + 1;
            }
        foreach (var e in m.Legend.Where(e => e.Layer is null || e.Layer == layer.Name))
            if (e.Char.Length == 1 && !counts.ContainsKey(e.Char[0])) counts[e.Char[0]] = 0;
        counts.TryAdd(' ', 0);
        foreach (var (c, _) in counts)
            _samples[c] = tiles.TryGetValue(c, out var per) ? per.MaxBy(kv => kv.Value).Key
                : m.Legend.FirstOrDefault(e => e.Char == c.ToString() && e.Tiles.Count > 0)?.Tiles[0] ?? -1;
        foreach (var (c, n) in counts.OrderByDescending(kv => kv.Value).ThenBy(kv => kv.Key))
            PaintBrushes.Add(new PaintBrushItem(c, _samples[c], n, m));
        SelectedBrush = PaintBrushes.FirstOrDefault(b => b.Char == keep) ?? PaintBrushes.FirstOrDefault(b => b.Char != ' ');
    }

    private int SampleFor(char c) => _samples.TryGetValue(c, out var t) ? t : -1;

    // ------------------------------------------------------------------ painting (called by the canvas)

    private bool CanPaintHere(out string? why)
    {
        why = Map is null ? "Sem mapa."
            : IsBusy ? "Espere o Claude terminar para pintar."
            : IsApplyingPaint ? "Aplicando a pintura anterior…"
            : SelectedSprite is { IsLatest: false } ? "Pinte na versão mais nova (é ela que vira a próxima)."
            : Map.Source is null ? "Esta versão não diz de qual map.json veio."
            : PaintLayerDoc is null ? "Escolha a camada."
            : null;
        return why is null;
    }

    public void PaintBegin(int x, int y)
    {
        if (!CanPaintHere(out var why))
        {
            PaintStatus = why;
            PaintFailed = true;
            return;
        }
        if (PaintTool == PaintTool.Picker)
        {
            PaintPick(x, y);
            return;
        }
        _stroke = [];
        _strokeKeys = [];
        switch (PaintTool)
        {
            case PaintTool.Rect:
                _shapeFrom = (x, y);
                PaintShape = new MapArea(x, y, 1, 1);
                PaintChanged?.Invoke();
                break;
            case PaintTool.Fill:
                FloodFill(x, y);
                break;
            default:
                Stamp(x, y);
                _strokeLast = (x, y);
                break;
        }
        CommitPreview();
    }

    public void PaintMove(int x, int y)
    {
        if (_stroke is null) return;
        if (PaintTool == PaintTool.Rect && _shapeFrom is { } from)
        {
            PaintShape = MapArea.Between(from.X, from.Y, x, y);
            PaintChanged?.Invoke();
            return;
        }
        if (PaintTool is not (PaintTool.Pencil or PaintTool.Eraser) || _strokeLast is not { } last || last == (x, y)) return;
        // fast drags skip cells: draw the line between the last two positions
        int x0 = last.X, y0 = last.Y, dx = Math.Abs(x - x0), dy = -Math.Abs(y - y0), sx = x0 < x ? 1 : -1, sy = y0 < y ? 1 : -1, err = dx + dy;
        while (true)
        {
            Stamp(x0, y0);
            if (x0 == x && y0 == y) break;
            var e2 = 2 * err;
            if (e2 >= dy) { err += dy; x0 += sx; }
            if (e2 <= dx) { err += dx; y0 += sy; }
        }
        _strokeLast = (x, y);
        CommitPreview();
    }

    public void PaintEnd()
    {
        if (_stroke is null) return;
        if (PaintTool == PaintTool.Rect && PaintShape is { } area)
            for (var y = area.Y; y <= area.Bottom; y++)
                for (var x = area.X; x <= area.Right; x++) SetCell(x, y, erase: false);
        if (_stroke.Count > 0) _undo.Push(_stroke);
        _stroke = null;
        _strokeKeys = null;
        _strokeLast = null;
        _shapeFrom = null;
        PaintShape = null;
        CommitPreview();
    }

    /// <summary>Conta-gotas: the brush becomes what is on the cell (terrain char, or the exact tile).</summary>
    public void PaintPick(int x, int y)
    {
        if (Map is not { } m) return;
        var layer = PaintLayerDoc;
        if (layer is null || m.TileAt(layer, x, y) < 0 && m.CharAt(layer, x, y) == ' ')
        {
            // nothing on the paint layer here: take the layer that draws this cell
            if (m.TopLayerAt(x, y, IsLayerVisible) is { } top) { PaintLayer = top.Name; layer = top; }
        }
        if (layer is null) return;
        var pending = _pending.TryGetValue((layer.Name, x, y), out var p) ? p : (PendingCell?)null;
        if (PaintExactTile || layer.Raw)
        {
            var t = pending is { SetsTile: true, Tile: { } pt } ? pt : m.TileAt(layer, x, y);
            if (t >= 0) SelectedTile = t;
        }
        else
        {
            var c = pending?.Char ?? m.CharAt(layer, x, y);
            SelectedBrush = PaintBrushes.FirstOrDefault(b => b.Char == c) ?? SelectedBrush;
        }
        if (PaintTool == PaintTool.Picker) PaintTool = PaintTool.Pencil;
    }

    public void PaintUndo()
    {
        if (_undo.Count == 0) return;
        foreach (var (key, before) in _undo.Pop().AsEnumerable().Reverse())
        {
            if (before is { } b) _pending[key] = b;
            else _pending.Remove(key);
        }
        CommitPreview();
    }

    public void PaintKey(PaintTool tool) => PaintTool = tool;

    [RelayCommand(CanExecute = nameof(HasPendingPaint))]
    private void UndoPaint() => PaintUndo();

    private void Stamp(int cx, int cy)
    {
        var r0 = -(BrushSize - 1) / 2;
        for (var dy = 0; dy < BrushSize; dy++)
            for (var dx = 0; dx < BrushSize; dx++)
                SetCell(cx + r0 + dx, cy + r0 + dy, PaintTool == PaintTool.Eraser);
    }

    private void SetCell(int x, int y, bool erase)
    {
        if (Map is not { } m || !m.IsInside(x, y) || PaintLayerDoc is not { } layer) return;
        var key = (layer.Name, x, y);
        var had = _pending.TryGetValue(key, out var before);
        PendingCell next;
        if (layer.Raw) next = new PendingCell(null, true, erase ? -1 : HasSelectedTile ? SelectedTile : null);
        else if (erase) next = new PendingCell(' ', false, null);
        else if (PaintExactTile)
        {
            if (!HasSelectedTile) return;
            next = new PendingCell(had ? before.Char : null, true, SelectedTile);
        }
        else
        {
            if (SelectedBrush is not { } brush) return;
            next = new PendingCell(brush.Char, false, null);
        }
        if (next.SetsTile && next.Tile is null) return;
        if (had && before == next) return;
        if (_strokeKeys!.Add(key)) _stroke!.Add((key, had ? before : null));
        _pending[key] = next;
    }

    /// <summary>Balde: the connected cells with the same terrain (or the same tile, for Tile exato).</summary>
    private void FloodFill(int sx, int sy)
    {
        if (Map is not { } m || PaintLayerDoc is not { } layer || !m.IsInside(sx, sy)) return;
        var byTile = PaintExactTile || layer.Raw;
        object Key(int x, int y)
        {
            var p = _pending.TryGetValue((layer.Name, x, y), out var pc) ? pc : (PendingCell?)null;
            if (byTile) return p is { SetsTile: true, Tile: { } t } ? t : m.TileAt(layer, x, y);
            return p?.Char ?? m.CharAt(layer, x, y);
        }
        var from = Key(sx, sy);
        var seen = new HashSet<(int, int)>();
        var stack = new Stack<(int X, int Y)>();
        stack.Push((sx, sy));
        while (stack.Count > 0)
        {
            var (x, y) = stack.Pop();
            if (!m.IsInside(x, y) || !seen.Add((x, y)) || !Equals(Key(x, y), from)) continue;
            SetCell(x, y, erase: false);
            stack.Push((x + 1, y)); stack.Push((x - 1, y)); stack.Push((x, y + 1)); stack.Push((x, y - 1));
        }
    }

    private void CommitPreview()
    {
        RebuildPreview();
        ReliefVersion++;
        PendingPaintCount = _pending.Count;
        if (PaintFailed && _pending.Count > 0) { PaintStatus = null; PaintFailed = false; }
        PaintChanged?.Invoke();
    }

    private void RebuildPreview()
    {
        var preview = new Dictionary<(int X, int Y), int>(_pending.Count);
        if (Map is { } m)
        {
            // lower layers first, so the top layer's pending tile is the one shown
            var order = m.Layers.Select((l, i) => (l.Name, i)).ToDictionary(p => p.Name, p => p.i);
            var relief = ReliefLayerName;
            foreach (var ((layerName, x, y), cell) in _pending.OrderBy(p => order.GetValueOrDefault(p.Key.Layer)))
            {
                // relief cells show on the relief view, not as tiles
                if (layerName == relief) continue;
                var t = cell.SetsTile && cell.Tile is { } exact ? exact
                    : cell.Char is { } c ? (c == ' ' ? -1 : SampleFor(c))
                    : -1;
                preview[(x, y)] = t;
            }
        }
        _preview = preview;
    }

    [RelayCommand(CanExecute = nameof(CanDiscardPaint))]
    private void DiscardPaint()
    {
        _pending.Clear();
        _undo.Clear();
        PaintStatus = null;
        PaintFailed = false;
        CommitPreview();
    }

    private bool CanDiscardPaint() => HasPendingPaint && !IsApplyingPaint;

    /// <summary>Writes the pending cells into the map source and renders a new version (no Claude involved).</summary>
    [RelayCommand(CanExecute = nameof(CanDiscardPaint))]
    private async Task ApplyPaint()
    {
        if (!CanPaintHere(out var why) || Map?.Source is not { } source)
        {
            PaintStatus = why;
            PaintFailed = true;
            return;
        }
        var sourceFile = _session.ResolveWorkspaceFile(source);
        if (sourceFile is null)
        {
            PaintStatus = $"Não achei {source} nesta conversa.";
            PaintFailed = true;
            return;
        }

        var byLayer = _pending.GroupBy(p => p.Key.Layer).ToList();
        var count = _pending.Count;
        IsApplyingPaint = true;
        PaintFailed = false;
        PaintStatus = $"Aplicando {count} células e renderizando o mapa…";
        try
        {
            var (ok, output) = await Task.Run(async () =>
            {
                foreach (var g in byLayer)
                {
                    var chars = g.Where(p => p.Value.Char is not null).ToDictionary(p => (p.Key.X, p.Key.Y), p => p.Value.Char!.Value);
                    var tiles = g.Where(p => p.Value.SetsTile).ToDictionary(p => (p.Key.X, p.Key.Y), p => p.Value.Tile);
                    MapEditor.ApplyPaint(sourceFile, g.Key, chars, tiles);
                }
                return await MapEditor.RenderAsync(Project.Path, source);
            });
            if (!ok)
            {
                PaintStatus = "A pintura foi gravada no map.json, mas o render falhou: " + LastLines(output, 3);
                PaintFailed = true;
                return;
            }
            var layers = string.Join(", ", byLayer.Select(g => $"{g.Key} ({g.Count()})"));
            RefreshFiles();
            if (Sprites.FirstOrDefault() is { } newest) SelectedSprite = newest;
            var version = Sprites.FirstOrDefault()?.VersionLabel ?? "nova versão";
            _session.AddAppChange(
                $"Pintura à mão: {count} células em {layers} → {version}",
                $"O usuário pintou {count} células à mão em {source} (camadas {layers}), gerando a {version}. A pintura está no " +
                "fim dos \"ops\" de cada camada (op \"paint\") e em \"cellTiles\" (tiles exatos). Preserve esses dados nas próximas mudanças.");
            _pending.Clear();
            _undo.Clear();
            PaintStatus = $"Aplicado: {version}";
            CommitPreview();
        }
        catch (Exception ex)
        {
            PaintStatus = "Não foi possível aplicar: " + ex.Message;
            PaintFailed = true;
        }
        finally
        {
            IsApplyingPaint = false;
        }
    }

    private static string LastLines(string text, int n) =>
        string.Join(" ", text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).TakeLast(n));

    private static bool IsCollisionLayerName(string name) =>
        name.Contains("colis", StringComparison.OrdinalIgnoreCase) || name.Contains("collision", StringComparison.OrdinalIgnoreCase);
}
