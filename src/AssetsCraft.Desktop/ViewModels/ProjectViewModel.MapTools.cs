using System.Collections.ObjectModel;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using AssetsCraft.Core.Maps;

namespace AssetsCraft.Desktop.ViewModels;

/// <summary>One tool of the map section (the canvas does what the tool says).</summary>
public enum MapTool { Select, Brush, Rect, Fill, Eraser, Picker, Collision, CollisionFree, CollisionSlope, CollisionBox, Relief }

/// <summary>What is drawn over the map: the plain map, the game's collision or the relief levels.</summary>
public enum MapViewMode { Normal, Collision, Relief }

/// <summary>A relief level (a char of the relief layer) with its color on the relief view.</summary>
public sealed partial class ReliefLevelItem(char ch, int index, Color color, int count) : ObservableObject
{
    public char Char { get; } = ch;
    public int Index { get; } = index;
    public Color Color { get; } = color;
    public IBrush Brush { get; } = new SolidColorBrush(color);
    public int Count { get; } = count;
    public string Label => Char == ' ' ? "sem" : Char.ToString();
    public string Tip => (Char == ' ' ? "Sem relevo" : $"Nível {Index} ('{Char}')") + $" · {Count} células";
    [ObservableProperty] private bool _isSelected;
}

/// <summary>What the map canvas needs to draw the relief view.</summary>
public interface IReliefView
{
    bool ShowRelief { get; }
    /// <summary>Changes whenever a relief cell changes (pending paint included): the canvas rebuilds its overlay.</summary>
    int ReliefVersion { get; }
    /// <summary>Color of each cell's level (transparent = no relief), row by row; null = the map has no relief layer.</summary>
    Color[]? ReliefColors();
    /// <summary>Level index of each cell (-1 = none), for the contour lines.</summary>
    int ReliefIndexAt(int x, int y);
}

/// <summary>
/// The tools and views of the map section, in place (no separate editor tab): Selecionar, the terrain/tile brushes
/// (Pincel, Retângulo, Balde, Borracha, Conta-gotas), the collision brush and box, and the relief brush; and the
/// view mode Normal / Colisão / Relevo. Each tool drives the existing paint and collision machinery.
/// </summary>
public sealed partial class ProjectViewModel : IReliefView
{
    // low → high, a hypsometric ramp that stands out over grass: blue, teal, lime, yellow, orange, red, brown, snow
    private static readonly Color[] ReliefRamp =
    [
        Color.Parse("#1E63D6"), Color.Parse("#14B8A6"), Color.Parse("#A3E635"), Color.Parse("#FACC15"),
        Color.Parse("#F97316"), Color.Parse("#E11D48"), Color.Parse("#7C4A2D"), Color.Parse("#F5F5F5"),
    ];

    private string? _terrainLayer;     // the paint layer to go back to after the relief brush

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSelectTool), nameof(IsBrushTool), nameof(IsRectMapTool), nameof(IsFillMapTool),
        nameof(IsEraserMapTool), nameof(IsPickerMapTool), nameof(IsCollisionBrushTool), nameof(IsCollisionFreeTool), nameof(IsCollisionSlopeTool), nameof(IsCollisionBoxTool),
        nameof(IsReliefTool), nameof(IsCollisionCellTool), nameof(ShowsPaintOptions), nameof(ShowsCollisionOptions), nameof(MapToolHint))]
    private MapTool _mapTool = MapTool.Select;

    public bool IsSelectTool => MapTool == MapTool.Select;
    public bool IsBrushTool => MapTool == MapTool.Brush;
    public bool IsRectMapTool => MapTool == MapTool.Rect;
    public bool IsFillMapTool => MapTool == MapTool.Fill;
    public bool IsEraserMapTool => MapTool == MapTool.Eraser;
    public bool IsPickerMapTool => MapTool == MapTool.Picker;
    public bool IsCollisionBrushTool => MapTool == MapTool.Collision;
    public bool IsCollisionFreeTool => MapTool == MapTool.CollisionFree;
    public bool IsCollisionSlopeTool => MapTool == MapTool.CollisionSlope;
    public bool IsCollisionBoxTool => MapTool == MapTool.CollisionBox;
    public bool IsCollisionCellTool => MapTool is MapTool.Collision or MapTool.CollisionFree or MapTool.CollisionSlope;
    public bool IsReliefTool => MapTool == MapTool.Relief;
    public bool ShowsPaintOptions => MapTool is MapTool.Brush or MapTool.Rect or MapTool.Fill or MapTool.Eraser or MapTool.Picker;
    public bool ShowsCollisionOptions => MapTool is MapTool.Collision or MapTool.CollisionFree or MapTool.CollisionSlope or MapTool.CollisionBox;

    public string MapToolHint => MapTool switch
    {
        MapTool.Select when IsCollisionView => "Selecionar: marque uma área e bloqueie, libere ou peça ao assistente · Shift tira",
        MapTool.Select => "Selecionar: clique ou arraste para marcar uma área e citar no pedido · Shift tira · botão direito edita o tile",
        MapTool.Brush => "Pincel: pinta o terreno (ou o tile exato) na camada escolhida · botão direito pega o que está na célula",
        MapTool.Rect => "Retângulo: arraste para preencher uma área",
        MapTool.Fill => "Balde: preenche a região ligada de mesmo terreno",
        MapTool.Eraser => "Borracha: esvazia a célula na camada escolhida",
        MapTool.Picker => "Conta-gotas: clique numa célula para pegar o terreno ou o tile dela",
        MapTool.Collision or MapTool.CollisionFree or MapTool.CollisionSlope or MapTool.CollisionBox => CollisionHint,
        _ => "Relevo: pinte o nível do terreno; as encostas e paredões saem das regras do mapa ao Aplicar · botão direito pega o nível",
    };

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsNormalView), nameof(IsCollisionView), nameof(IsReliefView), nameof(ShowRelief))]
    private MapViewMode _mapViewMode = MapViewMode.Normal;

    public bool IsNormalView => MapViewMode == MapViewMode.Normal;
    public bool IsCollisionView => MapViewMode == MapViewMode.Collision;
    public bool IsReliefView => MapViewMode == MapViewMode.Relief;
    public bool ShowRelief => MapViewMode == MapViewMode.Relief && ReliefLayerName is not null;

    /// <summary>The map's relief layer ("relevo", "relief", "altura"…), null when it has none.</summary>
    public string? ReliefLayerName => Map?.Layers.FirstOrDefault(l => !l.Raw && IsReliefName(l.Name))?.Name;
    public bool HasReliefLayer => ReliefLayerName is not null;
    public string ReliefTip => HasReliefLayer ? $"Ver e pintar o relevo (camada {ReliefLayerName})"
        : "Este mapa não tem camada de relevo (relevo/altura): peça uma ao Claude";

    public ObservableCollection<ReliefLevelItem> ReliefLevels { get; } = [];

    public int ReliefVersion { get; private set; }

    private static bool IsReliefName(string name) =>
        name.ToLowerInvariant() is "relevo" or "relief" or "altura" or "alturas" or "height" or "heights" or "elevacao" or "elevação" or "niveis" or "níveis";

    partial void OnMapToolChanged(MapTool value)
    {
        switch (value)
        {
            case MapTool.Select:
                IsCollisionMode = false;
                IsPainting = false;
                LeaveRelief();
                break;
            case MapTool.Brush or MapTool.Rect or MapTool.Fill or MapTool.Eraser or MapTool.Picker:
                IsCollisionMode = false;
                LeaveRelief();
                IsPainting = true;
                PaintTool = value switch
                {
                    MapTool.Rect => PaintTool.Rect, MapTool.Fill => PaintTool.Fill, MapTool.Eraser => PaintTool.Eraser,
                    MapTool.Picker => PaintTool.Picker, _ => PaintTool.Pencil,
                };
                break;
            case MapTool.Collision or MapTool.CollisionFree or MapTool.CollisionSlope or MapTool.CollisionBox:
                IsPainting = false;
                LeaveRelief();
                IsCollisionMode = true;
                CollisionTool = value switch
                {
                    MapTool.CollisionBox => CollisionTool.Box, MapTool.CollisionFree => CollisionTool.Free,
                    MapTool.CollisionSlope => CollisionTool.Slope, _ => CollisionTool.Block,
                };
                MapViewMode = MapViewMode.Collision;
                break;
            case MapTool.Relief:
                if (ReliefLayerName is not { } relief) { MapTool = MapTool.Select; return; }
                IsCollisionMode = false;
                IsPainting = true;
                if (PaintLayer != relief) _terrainLayer = PaintLayer;
                PaintLayer = relief;
                PaintExactTile = false;
                PaintTool = PaintTool.Pencil;
                RefreshReliefLevels();
                MapViewMode = MapViewMode.Relief;
                break;
        }
        OnPropertyChanged(nameof(MapHoverText));
    }

    /// <summary>Back from the relief brush: the terrain brushes paint the layer they painted before.</summary>
    private void LeaveRelief()
    {
        if (ReliefLayerName is { } relief && PaintLayer == relief)
            PaintLayer = _terrainLayer is { } t && t != relief && Map?.Layers.Any(l => l.Name == t) == true ? t
                : Map?.Layers.FirstOrDefault(l => l.Name is "chao" or "chão" or "ground")?.Name
                  ?? Map?.Layers.FirstOrDefault(l => !l.Raw && l.Name != relief)?.Name;
    }

    partial void OnMapViewModeChanged(MapViewMode value)
    {
        ShowCollision = value == MapViewMode.Collision;
        if (value == MapViewMode.Relief) RefreshReliefLevels();
        // the collision brush needs to see the collision; the relief brush the relief
        if (value != MapViewMode.Collision && MapTool is MapTool.Collision or MapTool.CollisionFree or MapTool.CollisionSlope or MapTool.CollisionBox) MapTool = MapTool.Select;
        // each view shows only its own tools: terrain brushes live in Normal
        if (value != MapViewMode.Normal && ShowsPaintOptions) MapTool = MapTool.Select;
        OnPropertyChanged(nameof(MapToolHint));
        if (value != MapViewMode.Relief && MapTool == MapTool.Relief) MapTool = MapTool.Select;
        BumpRelief();
    }

    partial void OnPaintToolChanged(PaintTool value)
    {
        // B/R/F/E/I keys on the canvas pick the paint tool: the toolbar follows (the relief brush keeps its layer)
        if (!IsPainting || MapTool == MapTool.Relief) return;
        MapTool = value switch
        {
            PaintTool.Rect => MapTool.Rect, PaintTool.Fill => MapTool.Fill, PaintTool.Eraser => MapTool.Eraser,
            PaintTool.Picker => MapTool.Picker, _ => MapTool.Brush,
        };
    }

    partial void OnCollisionToolChanged(CollisionTool value)
    {
        if (!IsCollisionMode) return;
        MapTool = value switch
        {
            CollisionTool.Box => MapTool.CollisionBox, CollisionTool.Free => MapTool.CollisionFree,
            CollisionTool.Slope => MapTool.CollisionSlope, _ => MapTool.Collision,
        };
    }

    [RelayCommand]
    private void SetMapTool(string? tool)
    {
        if (!Enum.TryParse<MapTool>(tool, out var t)) return;
        if (t == MapTool.Relief && !HasReliefLayer) return;
        MapTool = t;
    }

    [RelayCommand]
    private void SetMapView(string? view)
    {
        if (!Enum.TryParse<MapViewMode>(view, out var v)) return;
        if (v == MapViewMode.Relief && !HasReliefLayer) return;
        MapViewMode = v;
    }

    [RelayCommand]
    private void PickReliefLevel(ReliefLevelItem? level)
    {
        if (level is null) return;
        if (MapTool != MapTool.Relief) MapTool = MapTool.Relief;
        SelectedBrush = PaintBrushes.FirstOrDefault(b => b.Char == level.Char) ?? SelectedBrush;
        foreach (var l in ReliefLevels) l.IsSelected = l.Char == SelectedBrush?.Char;
    }

    /// <summary>Undo of whatever the current tool edits.</summary>
    [RelayCommand]
    private void UndoMapTool()
    {
        if (IsCollisionMode) CollisionUndo();
        else PaintUndo();
    }

    // ------------------------------------------------------------------ relief

    private void RefreshReliefLevels()
    {
        ReliefLevels.Clear();
        if (Map is not { } m || m.Layers.FirstOrDefault(l => l.Name == ReliefLayerName) is not { } layer) return;
        var counts = new Dictionary<char, int>();
        for (var y = 0; y < m.Height; y++)
            for (var x = 0; x < m.Width; x++)
            {
                var c = ReliefCharAt(m, layer, x, y);
                counts[c] = counts.GetValueOrDefault(c) + 1;
            }
        foreach (var e in m.Legend.Where(e => e.Layer == layer.Name))
            if (e.Char.Length == 1) counts.TryAdd(e.Char[0], 0);
        var levels = counts.Keys.Where(c => c != ' ').OrderBy(c => c).ToList();
        for (var i = 0; i < levels.Count; i++)
            ReliefLevels.Add(new ReliefLevelItem(levels[i], i + 1, RampColor(i, levels.Count), counts[levels[i]]));
        ReliefLevels.Add(new ReliefLevelItem(' ', 0, Colors.Transparent, counts.GetValueOrDefault(' ')));
        var current = SelectedBrush?.Char;
        foreach (var l in ReliefLevels) l.IsSelected = MapTool == MapTool.Relief && l.Char == current;
    }

    private static Color RampColor(int i, int n)
    {
        if (n <= 1) return ReliefRamp[2];
        var t = (double)i / (n - 1) * (ReliefRamp.Length - 1);
        var a = ReliefRamp[(int)Math.Floor(t)];
        var b = ReliefRamp[Math.Min(ReliefRamp.Length - 1, (int)Math.Floor(t) + 1)];
        var f = t - Math.Floor(t);
        return Color.FromRgb((byte)(a.R + (b.R - a.R) * f), (byte)(a.G + (b.G - a.G) * f), (byte)(a.B + (b.B - a.B) * f));
    }

    private char ReliefCharAt(MapDocument m, MapLayer layer, int x, int y) =>
        _pending.TryGetValue((layer.Name, x, y), out var p) && p.Char is { } pc ? pc : m.CharAt(layer, x, y);

    public Color[]? ReliefColors()
    {
        if (Map is not { } m || m.Layers.FirstOrDefault(l => l.Name == ReliefLayerName) is not { } layer) return null;
        var byChar = ReliefLevels.ToDictionary(l => l.Char, l => l.Color);
        var colors = new Color[m.Width * m.Height];
        for (var y = 0; y < m.Height; y++)
            for (var x = 0; x < m.Width; x++)
                colors[y * m.Width + x] = byChar.TryGetValue(ReliefCharAt(m, layer, x, y), out var c) ? c : Colors.Transparent;
        return colors;
    }

    public int ReliefIndexAt(int x, int y)
    {
        if (Map is not { } m || m.Layers.FirstOrDefault(l => l.Name == ReliefLayerName) is not { } layer || !m.IsInside(x, y)) return -1;
        var c = ReliefCharAt(m, layer, x, y);
        return c == ' ' ? -1 : ReliefLevels.FirstOrDefault(l => l.Char == c)?.Index ?? -1;
    }

    private void BumpRelief()
    {
        ReliefVersion++;
        PaintChanged?.Invoke();
    }

    /// <summary>A new version of the map: the relief levels and the tools that need a layer follow.</summary>
    private void OnMapReloadedForTools()
    {
        OnPropertyChanged(nameof(ReliefLayerName));
        OnPropertyChanged(nameof(HasReliefLayer));
        OnPropertyChanged(nameof(ReliefTip));
        OnPropertyChanged(nameof(ShowRelief));
        if (!HasReliefLayer && MapViewMode == MapViewMode.Relief) MapViewMode = MapViewMode.Normal;
        else if (MapViewMode == MapViewMode.Relief || MapTool == MapTool.Relief) RefreshReliefLevels();
        if (MapTool == MapTool.Relief && ReliefLayerName is { } relief) PaintLayer = relief;
        BumpRelief();
    }
}
