using System.Collections.ObjectModel;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using AssetsCraft.Core.Maps;

namespace AssetsCraft.Desktop.ViewModels;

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
    public string Label => Char == ' ' ? "Sem relevo" : $"Nível {Index} · {Char}";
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
/// The views of the map section (Normal / Colisão / Relevo) and the relief levels. The tools themselves (Tiled's) are
/// in ProjectViewModel.TileTools and paint whatever the view is about: tiles and terrain, walls or levels.
/// </summary>
public sealed partial class ProjectViewModel : IReliefView
{
    // low → high, a hypsometric ramp that stands out over grass: blue, teal, lime, yellow, orange, red, brown, snow
    private static readonly Color[] ReliefRamp =
    [
        Color.Parse("#1E63D6"), Color.Parse("#14B8A6"), Color.Parse("#A3E635"), Color.Parse("#FACC15"),
        Color.Parse("#F97316"), Color.Parse("#E11D48"), Color.Parse("#7C4A2D"), Color.Parse("#F5F5F5"),
    ];


    private bool _syncingTools;

    /// <summary>The palette and layers panel beside the map (hide it for a wider map).</summary>
    [ObservableProperty] private bool _showMapPalette = true;

    /// <summary>What painting does in this view: the target of the tools.</summary>
    private string InkText => MapViewMode switch
    {
        MapViewMode.Collision => SelectedCollisionInk?.Label.ToLowerInvariant() ?? "parede",
        MapViewMode.Relief => SelectedBrush is { } b ? (b.Char == ' ' ? "sem relevo" : $"relevo '{b.Char}'") : "o nível",
        _ => MapTool == MapTool.Terrain || TerrainFillMode
            ? SelectedBrush is { } t ? $"o material {t.Label} em {PaintLayer}" : "o material"
            : Stamp is { } s ? (s.IsSingle ? "o carimbo" : $"o carimbo {s.Width}×{s.Height}") + $" em {PaintLayer}" : "o carimbo",
    };

    public string MapToolHint => MapTool switch
    {
        MapTool.Stamp => $"Carimbo: pinta {InkText} · Shift+clique linha · Ctrl+Shift elipse" +
                         (IsCollisionView ? " · botão direito pega a forma" : " · arraste com o botão direito para capturar (Shift recorta)"),
        MapTool.RoundBrush => $"Pincel: pinta {InkText} num círculo de {BrushDiameter} células · [ e ] mudam o diâmetro" +
                              (IsCollisionView ? " · botão direito pega a forma" : " · botão direito arrasta para capturar"),
        MapTool.Terrain => $"Terreno: pinta {InkText} · Shift linha · Alt espelha · botão direito pega",
        MapTool.Bucket => $"Balde: preenche a região ligada com {InkText} (arraste para somar tipos) · Shift preenche a seleção ou a camada",
        MapTool.Shape => $"Forma: arraste um {(ShapeCircle ? "círculo" : "retângulo")} de {InkText} · Shift quadrado · Alt do centro",
        MapTool.Eraser => (IsCollisionView ? "Borracha: libera a passagem" : $"Borracha: esvazia a célula em {PaintLayer} · Shift todas as camadas") +
                          " · botão direito arrasta uma área",
        MapTool.Eyedropper => (IsCollisionView ? "Conta-gotas: clique pega a forma da colisão" : IsReliefView ? "Conta-gotas: clique pega o nível"
                                : "Conta-gotas: clique pega o tile da célula (camada atual ou a visível de cima)") + " e volta à ferramenta de pintar",
        MapTool.RectSelect => "Seleção retangular: arraste · Shift soma · Ctrl tira · Ctrl+Shift cruza · clique limpa",
        MapTool.MagicWand => "Varinha mágica: a região ligada igual à célula · Shift soma · Ctrl tira · Ctrl+Shift cruza",
        MapTool.SameTile => "Mesmo tile: todas as células iguais da camada · Shift soma · Ctrl tira · Ctrl+Shift cruza",
        _ => "Caixa: arraste uma caixa em pixels (casas, cercas, pedras do PNG) · clique seleciona · Delete ou botão direito apaga",
    };

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsNormalView), nameof(IsCollisionView), nameof(IsReliefView), nameof(ShowRelief), nameof(MapToolHint),
        nameof(ShowStampActions), nameof(HighlightLayer))]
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

    partial void OnMapViewModeChanged(MapViewMode value)
    {
        ShowCollision = value == MapViewMode.Collision;
        if (value == MapViewMode.Relief) RefreshReliefLevels();
        CancelToolAction();
        SyncToolState();
        ForgetRegion();
        RefreshBrush();
        BumpRelief();
    }

    /// <summary>The view decides what the tools paint: the collision, the relief layer or the layer chosen.</summary>
    private void SyncToolState()
    {
        if (_syncingTools) return;
        _syncingTools = true;
        try
        {
            if (MapTool == MapTool.CollisionBox && MapViewMode != MapViewMode.Collision) MapTool = MapTool.Stamp;
            IsCollisionMode = MapViewMode == MapViewMode.Collision;
            if (MapViewMode == MapViewMode.Relief && ReliefLayerName is { } relief)
            {
                if (PaintLayer != relief) _terrainLayer = PaintLayer;
                PaintLayer = relief;
                PaintExactTile = false;
                RefreshReliefLevels();
            }
            else LeaveRelief();
        }
        finally { _syncingTools = false; }
        OnPropertyChanged(nameof(MapHoverText));
        OnPropertyChanged(nameof(MapToolHint));
        OnPropertyChanged(nameof(HighlightLayer));
        CollisionChanged?.Invoke();
        PaintChanged?.Invoke();
    }

    private string? _terrainLayer;     // the paint layer to go back to after the relief view

    /// <summary>Back from the relief view: the terrain brushes paint the layer they painted before.</summary>
    private void LeaveRelief()
    {
        if (ReliefLayerName is { } relief && PaintLayer == relief)
            PaintLayer = _terrainLayer is { } t && t != relief && Map?.Layers.Any(l => l.Name == t) == true ? t
                : Map?.Layers.FirstOrDefault(l => l.Name is "chao" or "chão" or "ground")?.Name
                  ?? Map?.Layers.FirstOrDefault(l => !l.Raw && l.Name != relief)?.Name;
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
        if (MapViewMode != MapViewMode.Relief) MapViewMode = MapViewMode.Relief;
        if (MapTool != MapTool.Terrain && !(TerrainFillMode && UsesStampActions)) MapTool = MapTool.Terrain;
        SelectedBrush = PaintBrushes.FirstOrDefault(b => b.Char == level.Char) ?? SelectedBrush;
        foreach (var l in ReliefLevels) l.IsSelected = l.Char == SelectedBrush?.Char;
        OnPropertyChanged(nameof(MapToolHint));
    }

    /// <summary>Undo of whatever the current view edits.</summary>
    [RelayCommand]
    private void UndoMapTool()
    {
        if (IsCollisionView) CollisionUndo();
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
        foreach (var l in ReliefLevels) l.IsSelected = l.Char == current;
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
        PendingAt((layer.Name, x, y)) is { Char: { } pc } ? pc : m.CharAt(layer, x, y);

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
        else if (MapViewMode == MapViewMode.Relief) RefreshReliefLevels();
        if (MapViewMode == MapViewMode.Relief && ReliefLayerName is { } relief) PaintLayer = relief;
        BumpRelief();
    }
}
