using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using AssetsCraft.Core.Maps;
using HandEntry = AssetsCraft.Core.Maps.MapEditor.HandEntry;

namespace AssetsCraft.Desktop.ViewModels;

/// <summary>
/// A material of the paint layer (a char of the map: grama, água, trilha…): what the cell is in the game (footstep
/// sound, walk or wall, farming), with the tile it usually draws.
/// </summary>
public sealed partial class PaintBrushItem(char ch, int sampleTile, int count, MapDocument doc, MapMaterials.Material? material = null) : ObservableObject
{
    /// <summary>
    /// For chars that draw no single tile (sprites: trees, houses, lamps): a crop of the layer's render around a cell
    /// that uses it, in pixels of <see cref="CropPath"/>.
    /// </summary>
    public string? CropPath { get; init; }
    public Avalonia.PixelRect CropRect { get; init; }

    public char Char { get; } = ch;
    public int SampleTile { get; } = sampleTile;
    public int Count { get; } = count;
    public MapDocument Document { get; } = doc;
    /// <summary>The material's name (from the map source), or the char itself.</summary>
    public string Label => material?.Name ?? (Char == ' ' ? "Vazio" : $"'{Char}'");
    public string CharText => Char == ' ' ? "vazio" : Char.ToString();
    /// <summary>How the game treats it (footsteps, walk or wall, farming), when the map source says.</summary>
    public string? Info => material?.Info;
    public string CountText => Count == 0 ? "ainda não usado" : Count == 1 ? "1 célula" : $"{Count:N0} células";
    public string Detail => Info ?? CountText;
    public string Tip => $"{Label} ('{CharText}') · {CountText}" + (Info is { } i ? $"\n{i}" : "") +
                         (SampleTile >= 0 && Document.TileName(SampleTile) is { Length: > 0 } n ? $"\ndesenho: {n}" : "");
    [ObservableProperty] private bool _isSelected;
}

/// <summary>What the map canvas asks of the map tools (implemented by <see cref="ProjectViewModel"/>).</summary>
public interface IMapPainter
{
    /// <summary>Cells edited and not drawn by the version on screen yet: what each draws (-1 = emptied).</summary>
    IReadOnlyDictionary<(int X, int Y), int> PaintPreview { get; }
    /// <summary>The tool under the cursor: preview tiles and highlighted cells.</summary>
    MapBrush Brush { get; }
    /// <summary>Destaque da camada atual (H): its name, or null when off.</summary>
    string? HighlightLayer { get; }
    bool ToolPress(MapPointer p, Avalonia.Input.MouseButton button);
    void ToolMove(MapPointer p);
    void ToolRelease(MapPointer p, Avalonia.Input.MouseButton button);
    void ToolLeave();
    void ToolModifiers(Avalonia.Input.KeyModifiers mods);
    bool ToolKey(Avalonia.Input.Key key, Avalonia.Input.KeyModifiers mods);
    event Action? PaintChanged;
}

/// <summary>
/// Painting the map by hand, like Tiled (the tools are in ProjectViewModel.TileTools): terrain paints the char of a layer
/// (what the game's map file stores) and keeps the tile the palette shows as an exact tile, so the painted cell stays as
/// painted whatever the map rules say; tiles from the tileset, captured or pasted are exact tiles.
/// Saving is Tiled's: strokes change the map in memory (● Não salvo), Ctrl+Z / Ctrl+Y walk its undo stack, Ctrl+S writes
/// the map source and, when the map is in the game, the game's map XML; a version renders behind the save. A source
/// changed outside is reloaded when nothing is unsaved, else a bar asks.
/// </summary>
public sealed partial class ProjectViewModel : IMapPainter
{
    private readonly record struct PendingCell(char? Char, bool SetsTile, int? Tile);

    /// <summary>The stroke being drawn (mouse down): it goes into the document when the mouse goes up.</summary>
    private readonly Dictionary<(string Layer, int X, int Y), PendingCell> _pending = [];
    private List<((string, int, int) Key, PendingCell? Before)>? _stroke;
    private HashSet<(string, int, int)>? _strokeKeys;
    private Dictionary<(int X, int Y), int> _preview = [];
    private Dictionary<char, int> _samples = [];

    public event Action? PaintChanged;

    public ObservableCollection<string> PaintLayerNames { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PaintLayerIsRaw), nameof(CanPaintTerrain), nameof(HighlightLayer))]
    private string? _paintLayer;

    public bool PaintLayerIsRaw => PaintLayerDoc?.Raw == true;
    public bool CanPaintTerrain => !PaintLayerIsRaw;
    private MapLayer? PaintLayerDoc => Map?.Layers.FirstOrDefault(l => l.Name == PaintLayer);

    /// <summary>The palette shows the tileset (true: tiles become the stamp) or the terrains of the layer (false).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PaintsTerrain))]
    private bool _paintExactTile;

    public bool PaintsTerrain => !PaintExactTile;

    public ObservableCollection<PaintBrushItem> PaintBrushes { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PaintBrushText), nameof(PaintBrushDetail))]
    private PaintBrushItem? _selectedBrush;

    public string PaintBrushText => SelectedBrush is { } b ? $"{b.Label} · '{b.CharText}'" : "Escolha um material";
    public string PaintBrushDetail => SelectedBrush is { } b ? b.Info ?? $"{b.CountText} em {PaintLayer}" : $"camada {PaintLayer}";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowPaintStatusLine))]
    private bool _isApplyingPaint;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowPaintStatusLine))]
    private string? _paintStatus;

    /// <summary>The status line under the map (while saving, the notice with the spinner shows it instead).</summary>
    public bool ShowPaintStatusLine => PaintStatus is not null && !IsApplyingPaint;
    [ObservableProperty] private bool _paintFailed;

    public IReadOnlyDictionary<(int X, int Y), int> PaintPreview => _preview;

    partial void OnPaintLayerChanged(string? value)
    {
        RefreshBrushes();
        if (PaintLayerIsRaw) PaintExactTile = true;
        NotifyHand();
        ForgetRegion();
        RefreshBrush();
    }

    partial void OnSelectedBrushChanged(PaintBrushItem? value)
    {
        foreach (var b in PaintBrushes) b.IsSelected = b == value;
        foreach (var l in ReliefLevels) l.IsSelected = l.Char == value?.Char;
        NotifyHand();
        RefreshBrush();
    }

    partial void OnSelectedTileChanged(int value) => OnPropertyChanged(nameof(StampText));

    /// <summary>Palette tab: Materiais (0) or Tileset (1).</summary>
    [RelayCommand]
    private void SetPaintKind(string? exact) => PaintExactTile = exact == "1" || PaintLayerIsRaw;

    /// <summary>A material of the menu: it goes in hand and the Terreno tool takes it (as clicking a terrain in Tiled).</summary>
    [RelayCommand]
    private void PickBrush(PaintBrushItem? brush)
    {
        if (brush is null) return;
        SelectedBrush = brush;
        if (!TerrainFillMode || !UsesStampActions) MapTool = MapTool.Terrain;
    }

    /// <summary>Layers and brushes of the version on screen (called when the map changes).</summary>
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
        RefreshTileGrid();
        ForgetRegion();
        SyncDoc();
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
        var materials = MaterialsOf(layer.Name);
        foreach (var c in materials.Keys) counts.TryAdd(c, 0);
        counts.TryAdd(' ', 0);
        foreach (var (c, _) in counts)
            _samples[c] = tiles.TryGetValue(c, out var per) ? per.MaxBy(kv => kv.Value).Key
                : m.Legend.FirstOrDefault(e => e.Char == c.ToString() && e.Tiles.Count > 0)?.Tiles[0] ?? -1;
        // chars with no tile of their own (sprites): a crop of the layer image over the first cell that uses them
        var firstCell = new Dictionary<char, (int X, int Y)>();
        for (var y = m.Height - 1; y >= 0; y--)
            for (var x = 0; x < m.Width; x++)
                if (m.CharAt(layer, x, y) is var ch && _samples.GetValueOrDefault(ch, -1) < 0 && ch != ' ') firstCell.TryAdd(ch, (x, y));
        foreach (var (c, n) in counts.OrderByDescending(kv => kv.Value).ThenBy(kv => kv.Key))
        {
            var crop = default(Avalonia.PixelRect);
            string? cropPath = null;
            if (_samples[c] < 0 && firstCell.TryGetValue(c, out var at) && File.Exists(layer.ImagePath))
            {
                // sprites sit on their base cell and grow up: 3 tiles wide, 3 tall, base at the bottom
                int x0 = Math.Max(0, at.X - 1), y0 = Math.Max(0, at.Y - 2), x1 = Math.Min(m.Width, at.X + 2), y1 = Math.Min(m.Height, at.Y + 1);
                crop = new Avalonia.PixelRect(x0 * m.TileWidth, y0 * m.TileHeight, (x1 - x0) * m.TileWidth, (y1 - y0) * m.TileHeight);
                cropPath = layer.ImagePath;
            }
            PaintBrushes.Add(new PaintBrushItem(c, _samples[c], n, m, materials.GetValueOrDefault(c)) { CropPath = cropPath, CropRect = crop });
        }
        SelectedBrush = PaintBrushes.FirstOrDefault(b => b.Char == keep) ?? PaintBrushes.FirstOrDefault(b => b.Char != ' ');
    }

    private int SampleFor(char c) => _samples.TryGetValue(c, out var t) ? t : -1;

    // ------------------------------------------------------------------ tileset palette: a grid with a search

    /// <summary>The Tileset tab as the atlas file is laid out (drag an area for a stamp of several tiles) instead of the grid.</summary>
    [ObservableProperty] private bool _tilesetAsAtlas;

    /// <summary>Words of the tile names to find (all of them, any order); a number finds the tile by index.</summary>
    [ObservableProperty] private string _tileSearch = "";

    /// <summary>The tiles the grid shows (the search), in tileset order.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TileGridStatus))]
    private IReadOnlyList<int>? _tileGridTiles;

    partial void OnTileSearchChanged(string value) => RefreshTileGrid();

    public string TileGridStatus => Map is not { } m ? ""
        : HoverTile >= 0 && HoverTile < m.TileCount ? $"#{HoverTile}" + (m.TileName(HoverTile) is { Length: > 0 } n ? $" · {n}" : "")
        : TileGridTiles is { } shown && shown.Count != m.TileCount
            ? (shown.Count == 0 ? "Nenhum tile com esse nome" : $"{shown.Count} de {m.TileCount} tiles")
            : $"{m.TileCount} tiles";

    private void RefreshTileGrid()
    {
        if (Map is not { } m)
        {
            TileGridTiles = null;
            return;
        }
        var words = Fold(TileSearch).Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Select(w => w.TrimStart('#')).Where(w => w.Length > 0).ToArray();
        if (words.Length == 0)
        {
            TileGridTiles = null;
            return;
        }
        var found = new List<int>();
        for (var t = 0; t < m.TileCount; t++)
        {
            var name = Fold(m.TileName(t)).Replace('_', ' ').Replace('-', ' ');
            var index = t.ToString(System.Globalization.CultureInfo.InvariantCulture);
            if (words.All(w => name.Contains(w, StringComparison.Ordinal) || index == w)) found.Add(t);
        }
        TileGridTiles = found;
    }

    /// <summary>Lower case, no accents: "Água" finds "agua".</summary>
    private static string Fold(string text)
    {
        var d = text.ToLowerInvariant().Normalize(System.Text.NormalizationForm.FormD);
        return new string(d.Where(c => System.Globalization.CharUnicodeInfo.GetUnicodeCategory(c) != System.Globalization.UnicodeCategory.NonSpacingMark).ToArray());
    }

    private (string File, DateTime Time)? _materialsRead;
    private Dictionary<string, Dictionary<char, MapMaterials.Material>> _materials = [];

    /// <summary>The materials the map source names for a layer (read again when the file changes).</summary>
    private Dictionary<char, MapMaterials.Material> MaterialsOf(string layer)
    {
        if (Map?.Source is not { } s || _session.ResolveWorkspaceFile(s) is not { } file) return [];
        var time = File.GetLastWriteTimeUtc(file);
        if (_materialsRead != (file, time))
        {
            _materials = MapMaterials.Read(file);
            _materialsRead = (file, time);
        }
        return _materials.GetValueOrDefault(layer) ?? [];
    }

    // ------------------------------------------------------------------ painting

    private bool CanPaintHere(out string? why)
    {
        why = Map is null ? "Sem mapa."
            : IsBusy ? "Espere o Claude terminar para pintar."
            : SelectedSprite is { IsLatest: false } ? "Pinte na versão mais nova (é ela que vira a próxima)."
            : Map.Source is null ? "Esta versão não diz de qual map.json veio."
            : PaintLayerDoc is null ? "Escolha a camada."
            : null;
        return why is null;
    }

    /// <summary>What the cell shows ahead of the version on screen: the stroke being drawn, then the document's edits.</summary>
    private PendingCell? PendingAt((string, int, int) key)
    {
        if (_pending.TryGetValue(key, out var p)) return p;
        if (_doc is not { } d || !d.Current.TryGetValue(key, out var cur) || cur == d.Rendered[key]) return null;
        var ch = EffChar(d, key, cur);
        return LookTile(d, key, cur) is { } t ? new PendingCell(ch, true, t) : new PendingCell(ch, false, null);
    }

    private void CommitPreview()
    {
        if (!_leftDown) ForgetRegion();
        RebuildPreview();
        ReliefVersion++;
        if (PaintFailed && _pending.Count > 0) { PaintStatus = null; PaintFailed = false; }
        NotifyModified();
        PaintChanged?.Invoke();
    }

    /// <summary>Cells a stroke touched since the preview was last brought up to date.</summary>
    private readonly HashSet<(int X, int Y)> _previewDirty = [];

    /// <summary>During a stroke: only the cells it touched are worked out again (not every cell painted and not rendered yet).</summary>
    private void CommitStrokePreview()
    {
        if (Map is not { } m)
        {
            CommitPreview();
            return;
        }
        var relief = ReliefLayerName;
        foreach (var (x, y) in _previewDirty)
        {
            // lower layers first, so the top layer's pending tile is the one shown
            int? shown = null;
            foreach (var layer in m.Layers)
                if (layer.Name != relief && PendingAt((layer.Name, x, y)) is { } cell && PreviewTile(layer.Name, cell) is { } t)
                    shown = t;
            if (shown is { } tile) _preview[(x, y)] = tile;
            else _preview.Remove((x, y));
        }
        _previewDirty.Clear();
        ReliefVersion++;
        if (PaintFailed && _pending.Count > 0) { PaintStatus = null; PaintFailed = false; }
        PaintChanged?.Invoke();
    }

    /// <summary>The tile a cell ahead of the version draws; null: only a render knows (a sprite char, back to the rules).</summary>
    private int? PreviewTile(string layer, PendingCell cell) =>
        cell.SetsTile ? cell.Tile
        : cell.Char is { } c ? (c == ' ' ? -1 : layer == PaintLayer && SampleFor(c) is >= 0 and var s ? s : null)
        : null;

    private void RebuildPreview()
    {
        _previewDirty.Clear();
        var preview = new Dictionary<(int X, int Y), int>(_pending.Count);
        if (Map is { } m)
        {
            // lower layers first, so the top layer's tile is the one shown
            var order = m.Layers.Select((l, i) => (l.Name, i)).ToDictionary(p => p.Name, p => p.i);
            var relief = ReliefLayerName;
            var keys = new HashSet<(string Layer, int X, int Y)>(_pending.Keys);
            if (_doc is { } d)
                foreach (var (k, cur) in d.Current)
                    if (cur != d.Rendered[k]) keys.Add(k);
            foreach (var key in keys.OrderBy(k => order.GetValueOrDefault(k.Layer)))
            {
                // relief cells show on the relief view, not as tiles
                if (key.Layer == relief || PendingAt(key) is not { } cell) continue;
                if (PreviewTile(key.Layer, cell) is { } t) preview[(key.X, key.Y)] = t;
            }
        }
        _preview = preview;
    }

    // ------------------------------------------------------------------ the map as a document, like Tiled

    /// <summary>One stroke (an entry of the undo stack): each cell's hand entries before and after it.</summary>
    private sealed class PaintStep
    {
        public Dictionary<(string Layer, int X, int Y), (HandEntry Before, HandEntry After)> Cells { get; } = [];
    }

    /// <summary>
    /// A map source open for hand editing, like a document in Tiled: strokes change it in memory and go on its undo
    /// stack; Ctrl+S writes the cells that differ from the file. Modified = the undo stack is away from where it was saved.
    /// </summary>
    private sealed class MapDoc(string file, string source, Dictionary<(string Layer, int X, int Y), HandEntry> fileEntries,
        (DateTime Time, long Length) stamp)
    {
        public string File { get; } = file;
        public string Source { get; } = source;
        /// <summary>The source's hand entries as last read or written (cells not here have none).</summary>
        public Dictionary<(string Layer, int X, int Y), HandEntry> FileEntries { get; set; } = fileEntries;
        /// <summary>Per touched cell: what the source had, what the document has, what the file has since the last save, and what the version on screen was rendered from.</summary>
        public Dictionary<(string Layer, int X, int Y), HandEntry> Base { get; } = [];
        public Dictionary<(string Layer, int X, int Y), HandEntry> Current { get; } = [];
        public Dictionary<(string Layer, int X, int Y), HandEntry> OnDisk { get; } = [];
        public Dictionary<(string Layer, int X, int Y), HandEntry> Rendered { get; } = [];
        /// <summary>What the version on screen drew on the cell when it was first touched: the look of <see cref="Base"/>.</summary>
        public Dictionary<(string Layer, int X, int Y), (char Char, int Tile)> BaseLook { get; } = [];
        public List<PaintStep> Steps { get; } = [];
        public int Index { get; set; }
        /// <summary>Where the undo stack was when last saved; -1 once undo/redo can no longer reach that state.</summary>
        public int Clean { get; set; }
        public bool Modified => Index != Clean;
        public bool Unsaved => Modified || Current.Any(kv => kv.Value != OnDisk[kv.Key]);
        /// <summary>The file as the app last read or wrote it: any other time/length is a change from outside.</summary>
        public (DateTime Time, long Length) Stamp { get; set; } = stamp;
        /// <summary>Changed outside while there were unsaved edits (the bar asks: Recarregar / Ignorar).</summary>
        public (DateTime Time, long Length)? ChangedOnDisk { get; set; }
    }

    private const int UndoLimit = 500;

    /// <summary>Every map source of this conversation with hand edits, by file.</summary>
    private readonly Dictionary<string, MapDoc> _docs = [];
    /// <summary>The document of the map on screen (null: nothing edited in it yet, or an older version is on screen).</summary>
    private MapDoc? _doc;
    private bool _saving, _saveAgain, _rendering;
    private Avalonia.Threading.DispatcherTimer? _diskWatch;

    /// <summary>A saved state waiting for its version: what it draws, and what to tell the assistant.</summary>
    private sealed class RenderJob
    {
        public Dictionary<(string Layer, int X, int Y), HandEntry> Drawn { get; set; } = [];
        public int Cells { get; set; }
        public HashSet<string> Layers { get; } = [];
    }

    private readonly Dictionary<MapDoc, RenderJob> _toRender = [];
    private string _savedNote = "Salvo";
    /// <summary>Last version made by saving the painting: replaced (deleted) by the next one, so saves don't pile up 40 MB versions.</summary>
    private string? _lastPaintVersion;
    private DateTime _paintNotedAt;
    private int _paintNoteCells;

    /// <summary>Hand edits (map or collision) not saved yet: ● in the bar, and a question before the app closes.</summary>
    public bool IsMapModified => _docs.Values.Any(d => d.Unsaved) || IsCollisionDirty;

    /// <summary>The map source changed outside the editor (Claude, a text editor) while there were unsaved edits.</summary>
    public bool MapChangedOnDisk => _docs.Values.Any(d => d.ChangedOnDisk is not null);

    public string MapModifiedText
    {
        get
        {
            var cells = _docs.Values.Sum(d => d.Current.Count(kv => kv.Value != d.OnDisk[kv.Key]));
            var parts = new List<string>();
            if (cells > 0) parts.Add(cells == 1 ? "1 célula" : $"{cells} células");
            if (IsCollisionDirty) parts.Add("colisão");
            return "Não salvo" + (parts.Count > 0 ? " · " + string.Join(" e ", parts) : "") + " · Ctrl+S salva";
        }
    }

    partial void OnIsCollisionDirtyChanged(bool value) => NotifyModified();

    private void NotifyModified()
    {
        OnPropertyChanged(nameof(IsMapModified));
        OnPropertyChanged(nameof(MapModifiedText));
        OnPropertyChanged(nameof(MapChangedOnDisk));
    }

    private void UpdateSaving() => IsApplyingPaint = _rendering || _saving;

    /// <summary>The document of the map on screen, after the map changed (a new version, another map).</summary>
    private void SyncDoc() =>
        _doc = Map?.Source is { } s && SelectedSprite is not { IsLatest: false } && _session.ResolveWorkspaceFile(s) is { } f
            ? _docs.GetValueOrDefault(f) : null;

    /// <summary>The document of the map on screen, opened (its hand entries read) on the first stroke.</summary>
    private MapDoc? OpenDoc()
    {
        if (_doc is not null) return _doc;
        if (Map?.Source is not { } source || _session.ResolveWorkspaceFile(source) is not { } file) return null;
        if (!_docs.TryGetValue(file, out var doc))
        {
            doc = new MapDoc(file, source, MapEditor.ReadHand(file), StampOf(file));
            _docs[file] = doc;
            WatchDisk();
        }
        return _doc = doc;
    }

    private void TouchCell(MapDoc doc, MapDocument m, (string Layer, int X, int Y) key)
    {
        if (doc.Base.ContainsKey(key)) return;
        var entry = doc.FileEntries.GetValueOrDefault(key);
        doc.Base[key] = doc.Current[key] = doc.OnDisk[key] = doc.Rendered[key] = entry;
        doc.BaseLook[key] = m.Layers.FirstOrDefault(l => l.Name == key.Layer) is { } layer
            ? (m.CharAt(layer, key.X, key.Y), m.TileAt(layer, key.X, key.Y)) : (' ', -1);
    }

    /// <summary>
    /// What a stroke's cell becomes in the source. Terrain keeps the tile the palette shows as an exact tile (the
    /// painted cell stays as painted, whatever the map rules say; the neighbours keep the rules); the relief paints
    /// heights only; tiles (stamp, tileset, index layers) are exact tiles and keep the char.
    /// </summary>
    private HandEntry ToEntry((string Layer, int X, int Y) key, PendingCell cell, HandEntry before)
    {
        var (paint, tile) = (before.Paint, before.Tile);
        if (cell.Char is { } c)
        {
            paint = c.ToString();
            tile = null;
            if (!cell.SetsTile && key.Layer != ReliefLayerName && Map?.Layers.FirstOrDefault(l => l.Name == key.Layer) is { Raw: false })
                tile = c == ' ' ? "-1" : key.Layer == PaintLayer && SampleFor(c) is >= 0 and var s ? s.ToString() : null;
        }
        if (cell.SetsTile) tile = cell.Tile?.ToString(System.Globalization.CultureInfo.InvariantCulture);
        return new HandEntry(paint, tile);
    }

    private static char EffChar(MapDoc doc, (string, int, int) key, HandEntry e) =>
        e.Paint is { Length: 1 } p ? p[0] : doc.BaseLook[key].Char;

    /// <summary>The tile a cell shows with these entries, as far as the app can tell without the rules (null: only a render knows).</summary>
    private int? LookTile(MapDoc doc, (string Layer, int X, int Y) key, HandEntry e)
    {
        if (e == doc.Base[key]) return doc.BaseLook[key].Tile;
        if (e.Tile is { } t) return ExactTile(t);
        if (e.Paint is { Length: 1 } p) return p[0] == ' ' ? -1 : key.Layer == PaintLayer && SampleFor(p[0]) is >= 0 and var s ? s : null;
        return doc.BaseLook[key].Tile;
    }

    /// <summary>The tile the game gets for these entries: exact tiles only (the rest comes with the version).</summary>
    private static int? GameTile(MapDoc doc, (string, int, int) key, HandEntry e) =>
        e == doc.Base[key] ? doc.BaseLook[key].Tile : e.Tile is { } t ? ExactTile(t) : null;

    private static int? ExactTile(string json) =>
        int.TryParse(json, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var i) ? i
        : json == "null" ? -1 : null;

    /// <summary>Mouse up: the stroke goes into the document (in memory) as one step of the undo stack.</summary>
    private void CommitStroke()
    {
        if (_pending.Count == 0)
        {
            CommitPreview();
            return;
        }
        var cells = new Dictionary<(string Layer, int X, int Y), PendingCell>(_pending);
        _pending.Clear();
        MapDoc? doc;
        try
        {
            doc = Map is null ? null : OpenDoc();
        }
        catch (Exception ex)
        {
            PaintStatus = "Não consegui ler o map.json: " + ex.Message;
            PaintFailed = true;
            CommitPreview();
            return;
        }
        if (doc is null || Map is not { } m)
        {
            PaintStatus = Map?.Source is { } s ? $"Não achei {s} nesta conversa." : "Esta versão não diz de qual map.json veio.";
            PaintFailed = true;
            CommitPreview();
            return;
        }
        var step = new PaintStep();
        foreach (var (key, cell) in cells)
        {
            TouchCell(doc, m, key);
            var before = doc.Current[key];
            var after = ToEntry(key, cell, before);
            if (after == before) continue;
            step.Cells[key] = (before, after);
            doc.Current[key] = after;
        }
        if (step.Cells.Count > 0) PushStep(doc, step);
        CommitPreview();
    }

    private static void PushStep(MapDoc doc, PaintStep step)
    {
        // a new edit drops what Ctrl+Y could put back; if the saved state was there, it is out of reach now
        if (doc.Index < doc.Steps.Count)
        {
            doc.Steps.RemoveRange(doc.Index, doc.Steps.Count - doc.Index);
            if (doc.Clean > doc.Index) doc.Clean = -1;
        }
        doc.Steps.Add(step);
        doc.Index++;
        if (doc.Steps.Count <= UndoLimit) return;
        doc.Steps.RemoveAt(0);
        doc.Index--;
        doc.Clean = doc.Clean > 0 ? doc.Clean - 1 : -1;
    }

    /// <summary>Ctrl+Z: the last stroke comes off the document (in memory; Ctrl+S writes it).</summary>
    public void PaintUndo()
    {
        if (_stroke is not null) return;
        if (_doc is not { Index: > 0 } doc)
        {
            PaintStatus = "Nada para desfazer.";
            PaintFailed = false;
            return;
        }
        var step = doc.Steps[--doc.Index];
        foreach (var (key, (before, _)) in step.Cells) doc.Current[key] = before;
        PaintStatus = null;
        PaintFailed = false;
        CommitPreview();
    }

    /// <summary>Ctrl+Y: the last stroke undone goes back into the document.</summary>
    public void PaintRedo()
    {
        if (_stroke is not null) return;
        if (_doc is not { } doc || doc.Index >= doc.Steps.Count)
        {
            PaintStatus = "Nada para refazer.";
            PaintFailed = false;
            return;
        }
        var step = doc.Steps[doc.Index++];
        foreach (var (key, (_, after)) in step.Cells) doc.Current[key] = after;
        PaintStatus = null;
        PaintFailed = false;
        CommitPreview();
    }

    // ------------------------------------------------------------------ Ctrl+S

    /// <summary>Ctrl+S: the hand edits go into the map source (and the game's map XML) and the collision is saved; a version renders behind.</summary>
    [RelayCommand]
    private Task SaveMap() => SaveMapAsync();

    /// <summary>Writes every unsaved map document of the conversation and the collision. False: something could not be saved (the status says why).</summary>
    public async Task<bool> SaveMapAsync()
    {
        if (_saving)
        {
            _saveAgain = true;
            return true;
        }
        if (!IsMapModified)
        {
            PaintStatus = "Nada para salvar: o mapa está igual ao arquivo.";
            PaintFailed = false;
            return true;
        }
        if (IsBusy)
        {
            PaintStatus = "Espere o Claude terminar para salvar (ele pode estar mexendo no mesmo map.json).";
            PaintFailed = true;
            return false;
        }
        _saving = true;
        UpdateSaving();
        var ok = true;
        try
        {
            do
            {
                _saveAgain = false;
                foreach (var doc in _docs.Values.Where(d => d.Unsaved).ToList())
                    ok &= await SaveDocAsync(doc);
            } while (_saveAgain);
            if (IsCollisionDirty)
            {
                await SaveCollision();
                ok &= !CollisionFailed;
            }
        }
        finally
        {
            _saving = false;
            UpdateSaving();
            NotifyModified();
        }
        return ok;
    }

    private async Task<bool> SaveDocAsync(MapDoc doc)
    {
        var index = doc.Index;
        var changes = doc.Current.Where(kv => kv.Value != doc.OnDisk[kv.Key]).ToDictionary(kv => kv.Key, kv => kv.Value);
        if (changes.Count == 0)
        {
            doc.Clean = index;
            return true;
        }
        // the game gets the chars that changed and the exact tiles; what only the rules draw comes with the version
        var gameCells = changes.GroupBy(c => c.Key.Layer).ToDictionary(g => g.Key, g => g.Select(c =>
        {
            var was = doc.OnDisk[c.Key];
            char? ch = c.Value.Paint != was.Paint ? EffChar(doc, c.Key, c.Value) : null;
            return new MapGamePatch.Cell(c.Key.X, c.Key.Y, ch, GameTile(doc, c.Key, c.Value));
        }).ToList());
        var game = GamePatchTarget();
        var drawn = new Dictionary<(string Layer, int X, int Y), HandEntry>(doc.Current);
        PaintFailed = false;
        PaintStatus = "Salvando…";
        try
        {
            var (inGame, gameError, stamp) = await Task.Run(() =>
            {
                MapEditor.WriteHand(doc.File, changes);
                var written = StampOf(doc.File);
                if (game is not { } gm) return (false, (string?)null, written);
                try
                {
                    var any = false;
                    foreach (var (layer, cells) in gameCells)
                    {
                        var edits = MapGamePatch.Plan(doc.File, gm.Content, gm.Owned, layer, cells);
                        MapGamePatch.Write(edits);
                        any |= edits.Count > 0;
                    }
                    return (any, null, written);
                }
                catch (Exception ex)
                {
                    return (false, ex.Message, written);
                }
            });
            foreach (var (key, entry) in changes)
            {
                doc.OnDisk[key] = entry;
                if (entry == default) doc.FileEntries.Remove(key);
                else doc.FileEntries[key] = entry;
            }
            doc.Stamp = stamp;
            doc.ChangedOnDisk = null;
            doc.Clean = index;
            _savedNote = gameError is not null ? $"Salvo no map.json (o jogo recebe na versão nova: {gameError})"
                : inGame ? "Salvo no map.json e no jogo" : "Salvo no map.json";
            PaintStatus = _savedNote + " · gerando a versão…";
            if (!_toRender.TryGetValue(doc, out var job)) _toRender[doc] = job = new RenderJob();
            job.Drawn = drawn;
            job.Cells += changes.Count;
            foreach (var layer in gameCells.Keys) job.Layers.Add(layer);
            ScheduleRender();
            return true;
        }
        catch (Exception ex)
        {
            PaintStatus = "Não foi possível salvar: " + ex.Message;
            PaintFailed = true;
            return false;
        }
    }

    /// <summary>The game's Content folder and the files the app sent there (the only ones it edits), when the map is in the game.</summary>
    private (string Content, List<string> Owned)? GamePatchTarget() =>
        Game is { } g && Project.SentFiles.Count > 0 ? (g.ContentRoot, Project.SentFiles.Select(f => f.Path).ToList()) : null;

    private void ScheduleRender()
    {
        if (!_rendering) _ = RenderPaintAsync();
    }

    /// <summary>
    /// A new version of what was saved (no Claude involved): the rules draw the terrain around the painted cells, the
    /// version shows and goes to the game when the map is there. Saves made meanwhile render next.
    /// </summary>
    private async Task RenderPaintAsync()
    {
        _rendering = true;
        UpdateSaving();
        try
        {
            while (_toRender.Count > 0)
            {
                var (doc, job) = _toRender.First();
                _toRender.Remove(doc);
                PaintStatus = _savedNote + " · gerando a versão…";
                var (ok, output) = await Task.Run(() => MapEditor.RenderAsync(Project.Path, doc.Source));
                if (!ok)
                {
                    PaintStatus = "Salvo no map.json, mas o render falhou: " + LastLines(output, 3);
                    PaintFailed = true;
                    continue;
                }
                var version = await TakePaintedVersionAsync();
                // the version draws these entries now (cells edited since keep their overlay)
                foreach (var (key, entry) in job.Drawn) doc.Rendered[key] = entry;
                NotePaintForAssistant(job.Cells, string.Join(", ", job.Layers), doc.Source, version);
                PaintFailed = false;
                PaintStatus = $"{_savedNote}: {version}" + (IsSentToGame ? " · no jogo" : "");
                CommitPreview();
            }
        }
        catch (Exception ex)
        {
            PaintStatus = "Salvo no map.json, mas a versão nova falhou: " + ex.Message;
            PaintFailed = true;
        }
        finally
        {
            _rendering = false;
            UpdateSaving();
        }
    }

    /// <summary>
    /// After a save rendered: show the new version, drop the previous painting-only version (it is superseded and
    /// was never anyone's choice), and send it to the game when the map is there already or "Enviar sozinho" is on.
    /// </summary>
    private async Task<string> TakePaintedVersionAsync()
    {
        RefreshFiles();
        if (Sprites.FirstOrDefault() is { } newest) SelectedSprite = newest;
        var made = Sprites.FirstOrDefault();
        var version = made?.VersionLabel ?? "nova versão";
        await AutoSendNewestAsync(fromPaint: true);
        if (_lastPaintVersion is { } old && made is not null && old != made.FullPath && File.Exists(old)
            && System.IO.Path.GetFileName(old) != Project.SentVersion)
        {
            try
            {
                await Task.Run(() => AssetsCraft.Core.Projects.ConversationFiles.DeleteSprite(Project, Rel(old)));
                RefreshFiles();
            }
            catch { /* an old version that stays is harmless */ }
        }
        _lastPaintVersion = made?.FullPath;
        return version;
    }

    /// <summary>Tells Claude about hand painting, at most once every few minutes (each save would flood the chat).</summary>
    private void NotePaintForAssistant(int count, string layers, string source, string version)
    {
        _paintNoteCells += count;
        if (DateTime.Now - _paintNotedAt < TimeSpan.FromMinutes(3)) return;
        _paintNotedAt = DateTime.Now;
        var n = _paintNoteCells;
        _paintNoteCells = 0;
        _session.AddAppChange(
            $"Pintura à mão: {n} células em {layers} → {version}",
            $"O usuário pinta à mão em {source} (camadas {layers}); a versão atual é a {version}. A pintura está no " +
            "fim dos \"ops\" de cada camada (op \"paint\") e em \"cellTiles\" (o tile exato de cada célula pintada, por cima " +
            "das regras). Preserve esses dados nas próximas mudanças.");
    }

    // ------------------------------------------------------------------ changes from outside (Claude, a text editor)

    private static (DateTime Time, long Length) StampOf(string file)
    {
        var info = new FileInfo(file);
        return info.Exists ? (info.LastWriteTimeUtc, info.Length) : (default, -1);
    }

    private void WatchDisk()
    {
        if (_diskWatch is not null) return;
        _diskWatch = new Avalonia.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _diskWatch.Tick += (_, _) => CheckDisk();
        _diskWatch.Start();
    }

    /// <summary>
    /// Like Tiled: a map source changed outside is reloaded when it has no unsaved edits (the document is dropped and
    /// the file rules); with unsaved edits, the bar asks (Recarregar / Ignorar).
    /// </summary>
    private void CheckDisk()
    {
        if (_saving || IsEditingLayers) return;
        foreach (var doc in _docs.Values.ToList())
        {
            var now = StampOf(doc.File);
            if (now == doc.Stamp || now == doc.ChangedOnDisk) continue;
            if (!doc.Unsaved) DropDoc(doc);
            else
            {
                doc.ChangedOnDisk = now;
                NotifyModified();
            }
        }
    }

    private void DropDoc(MapDoc doc)
    {
        _docs.Remove(doc.File);
        _toRender.Remove(doc);
        if (_doc == doc) _doc = null;
        CommitPreview();
    }

    /// <summary>The app wrote the source itself (layers): not a change from outside.</summary>
    private void NoteOwnWrite(string file)
    {
        if (_docs.TryGetValue(file, out var doc)) doc.Stamp = StampOf(file);
    }

    /// <summary>"Recarregar": the file wins; the edits not saved are dropped.</summary>
    [RelayCommand]
    private void ReloadChangedMap()
    {
        foreach (var doc in _docs.Values.Where(d => d.ChangedOnDisk is not null).ToList()) DropDoc(doc);
        PaintStatus = "Recarregado do arquivo: as edições não salvas foram descartadas.";
        PaintFailed = false;
        NotifyModified();
    }

    /// <summary>"Ignorar": the edits stay; Ctrl+S writes them over the file (only the cells edited here).</summary>
    [RelayCommand]
    private void IgnoreChangedMap()
    {
        foreach (var doc in _docs.Values.Where(d => d.ChangedOnDisk is not null))
        {
            doc.Stamp = doc.ChangedOnDisk!.Value;
            doc.ChangedOnDisk = null;
            try { doc.FileEntries = MapEditor.ReadHand(doc.File); }
            catch { /* the cells already edited keep what was read before */ }
        }
        NotifyModified();
    }

    private static string LastLines(string text, int n) =>
        string.Join(" ", text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).TakeLast(n));

    private static bool IsCollisionLayerName(string name) =>
        name.Contains("colis", StringComparison.OrdinalIgnoreCase) || name.Contains("collision", StringComparison.OrdinalIgnoreCase);
}
