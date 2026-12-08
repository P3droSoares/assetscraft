using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using AssetsCraft.Core.Maps;
using AssetsCraft.Core.Projects;

namespace AssetsCraft.Desktop.ViewModels;

/// <summary>A layer of the map with its on/off switch in the viewer.</summary>
public sealed partial class MapLayerToggle(string name, bool visible, Action changed) : ObservableObject
{
    public string Name { get; } = name;
    [ObservableProperty] private bool _isVisible = visible;
    /// <summary>Index layer (Tiled/CSV "data"): paints only exact tiles.</summary>
    public bool Raw { get; init; }
    /// <summary>Drawn in the render ("visible" not false in the source).</summary>
    public bool InRender { get; init; } = true;
    public string Badge => (Raw ? "índices" : "") + (InRender ? "" : (Raw ? " · " : "") + "fora do render");
    /// <summary>The layer the painter writes to.</summary>
    [ObservableProperty] private bool _isPaintTarget;
    partial void OnIsVisibleChanged(bool value) => changed();
}

public sealed record MapZoomChoice(double Value, string Label)
{
    public override string ToString() => Label;
}

/// <summary>Map conversations: the version is a whole map (layers + tileset + files in the game's format).</summary>
public sealed partial class ProjectViewModel
{
    /// <summary>The zoom levels of the map (Tiled's list), wheel and +/- step through them.</summary>
    public static readonly double[] MapZoomLevels =
        [0.015625, 0.03125, 0.0625, 0.125, 0.25, 0.33, 0.5, 0.75, 1, 1.5, 2, 3, 4, 5.5, 8, 11, 16, 23, 32, 45, 64, 90, 128, 180, 256];

    public static readonly MapZoomChoice[] MapZoomChoices =
        [new(0, "Ajustar"), .. MapZoomLevels.Select(z => new MapZoomChoice(z, ZoomLabel(z)))];

    public static string ZoomLabel(double z) => (z * 100).ToString("0.####", System.Globalization.CultureInfo.GetCultureInfo("pt-BR")) + " %";

    public static readonly string[] MapTabs = ["Mapa", "Tileset", "Tile"];

    public bool IsMap => Project.Kind == AssetKind.Map;
    public IReadOnlyList<string> MapTabList => MapTabs;
    public IReadOnlyList<MapZoomChoice> MapZoomList => MapZoomChoices;

    /// <summary>The selected version, read as a map (null for sprites or a version without map metadata).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMap), nameof(MapSummary), nameof(MapFilesText))]
    private MapDocument? _map;

    public bool HasMap => Map is not null;
    public string MapSummary => Map?.Summary ?? "";

    public ObservableCollection<MapLayerToggle> MapLayers { get; } = [];
    public bool HasManyMapLayers => MapLayers.Count > 1;

    /// <summary>Names of the layers switched off (a new set on every change, so the canvas redraws).</summary>
    [ObservableProperty] private IReadOnlyCollection<string> _hiddenLayers = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsMapTab), nameof(IsTilesetTab), nameof(IsTileTab))]
    private int _mapTabIndex;

    public bool IsMapTab => MapTabIndex == 0;
    public bool IsTilesetTab => MapTabIndex == 1;
    public bool IsTileTab => MapTabIndex == 2;

    /// <summary>Screen pixels per map pixel; 0 = fit.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SelectedMapZoom))]
    private double _mapZoom;

    public MapZoomChoice? SelectedMapZoom
    {
        get => MapZoomChoices.FirstOrDefault(z => Math.Abs(z.Value - MapZoom) < 1e-6)
               ?? new MapZoomChoice(MapZoom, ZoomLabel(MapZoom));
        set
        {
            if (value is not null && Math.Abs(value.Value - MapZoom) > 1e-6) MapZoom = value.Value;
        }
    }

    [ObservableProperty] private bool _mapShowGrid = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SelectedTileText), nameof(HasSelectedTile), nameof(SelectedTileUses))]
    private int _selectedTile = -1;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TileHoverText), nameof(TileGridStatus))]
    private int _hoverTile = -1;

    public bool HasSelectedTile => Map is not null && SelectedTile >= 0 && SelectedTile < Map.TileCount;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(MapSelectionText), nameof(HasMapSelection))]
    [NotifyCanExecuteChangedFor(nameof(UseMapSelectionCommand))]
    private IReadOnlyList<MapArea>? _mapSelection;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(MapHoverText))]
    private MapArea? _mapHover;

    public bool HasMapSelection => MapSelection is { Count: > 0 };

    partial void OnMapSelectionChanged(IReadOnlyList<MapArea>? value)
    {
        // the fill tools stay inside the selection: their preview follows it
        ForgetRegion();
        RefreshBrush();
        // clicking one cell also picks its tile (tileset/tile tabs and the highlight follow)
        if (value?.LastOrDefault() is { IsCell: true } c && Map is { } m && m.TopLayerAt(c.X, c.Y, IsLayerVisible) is { } layer)
        {
            SelectedTile = m.TileAt(layer, c.X, c.Y);
        }
    }

    private bool IsLayerVisible(MapLayer l) => !HiddenLayers.Contains(l.Name);

    /// <summary>"12, 7 · chao '.' · tile 3 (grama)" under the cursor.</summary>
    public string MapHoverText
    {
        get
        {
            if (Map is not { } m || MapHover is not { } h)
                return Map is null ? "" : MapToolHint + " · Espaço+arrastar ou botão do meio move · setas rolam · " +
                                          (Appearance.WheelZooms ? "roda = zoom" : "Ctrl+roda = zoom");
            var parts = new List<string> { $"{h.X}, {h.Y}" };
            foreach (var l in m.Layers.Where(IsLayerVisible))
            {
                var t = m.TileAt(l, h.X, h.Y);
                if (t < 0) continue;
                parts.Add($"{l.Name} '{m.CharAt(l, h.X, h.Y)}' #{t}{(m.TileName(t) is { Length: > 0 } n ? " " + n : "")}");
            }
            if (ShowRelief && ReliefIndexAt(h.X, h.Y) is var level)
                parts.Insert(1, level < 0 ? "sem relevo" : $"relevo nível {level}");
            if (Collision is { } c && (ShowCollision || IsCollisionMode))
                parts.Insert(1, c.ShapeOf(m, h.X, h.Y) switch { 0 => "livre", 1 => "PAREDE", _ => "meio bloco" });
            if (ToolStatus.Length > 0) parts.Add(ToolStatus);
            return string.Join(" · ", parts);
        }
    }

    public string MapSelectionText => MapSelection switch
    {
        null or { Count: 0 } => "",
        [var s] => s.IsCell ? $"Tile {s.X}, {s.Y}" : $"Área {s.X},{s.Y} → {s.Right},{s.Bottom} ({s.W}×{s.H} tiles)",
        var all => $"{all.Count} seleções · {SelectedCellCount(all)} tiles",
    };

    private static int SelectedCellCount(IEnumerable<MapArea> areas)
    {
        var cells = new HashSet<(int, int)>();
        foreach (var a in areas)
            for (var y = a.Y; y <= a.Bottom; y++)
                for (var x = a.X; x <= a.Right; x++) cells.Add((x, y));
        return cells.Count;
    }

    public string SelectedTileText
    {
        get
        {
            if (Map is not { } m || !HasSelectedTile) return "Clique num tile do mapa ou do tileset.";
            var name = m.TileName(SelectedTile);
            var legend = string.Join(", ", m.LegendFor(SelectedTile).Select(e => $"'{e.Char}'{(e.Layer is null ? "" : $" em {e.Layer}")}{(e.Kind is "random" ? " (variação)" : e.Kind is "auto" ? " (autotile)" : "")}"));
            return $"Tile #{SelectedTile}" + (name.Length > 0 ? $" · {name}" : "") + (legend.Length > 0 ? $" · legenda {legend}" : " · fora da legenda");
        }
    }

    public string SelectedTileUses => Map is { } m && HasSelectedTile
        ? m.CountOf(SelectedTile) is var n && n == 0 ? "não usado no mapa" : $"usado em {n} {(n == 1 ? "célula" : "células")} do mapa"
        : "";

    public string TileHoverText => Map is { } m && HoverTile >= 0
        ? $"#{HoverTile}{(m.TileName(HoverTile) is { Length: > 0 } n ? " · " + n : "")} · {m.CountOf(HoverTile)}×"
        : Map is null ? "" : $"{Map.TileCount} tiles · apagados = não usados no mapa";

    /// <summary>"vila.txt, vila.tmx" — what the version exports for the game.</summary>
    public string MapFilesText => Map is not { } m ? ""
        : m.Exports.Count == 0 ? "Sem arquivo de mapa: só o PNG"
        : string.Join(", ", m.Exports.Select(e => e.Name));

    private void LoadMap()
    {
        if (!IsMap) return;
        var path = SelectedSprite?.FullPath;
        Map = path is null ? null : MapDocument.TryLoad(path);
        var keepHidden = HiddenLayers;
        MapLayers.Clear();
        foreach (var l in Map?.Layers ?? [])
            MapLayers.Add(new MapLayerToggle(l.Name, keepHidden.Contains(l.Name) ? false : l.Visible, UpdateHiddenLayers)
                { Raw = l.Raw, InRender = l.Visible, IsPaintTarget = l.Name == PaintLayer });
        UpdateHiddenLayers();
        OnPropertyChanged(nameof(HasManyMapLayers));
        if (Map is { } m)
        {
            if (SelectedTile >= m.TileCount) SelectedTile = -1;
            if (MapSelection is { } sel)
            {
                var kept = sel.Where(s => s.X < m.Width && s.Y < m.Height).Select(s => s.ClampTo(m.Width, m.Height)).Distinct().ToList();
                MapSelection = kept.Count == 0 ? null : kept;
            }
        }
        if (Map is not null) RefreshPaintChoices();
        else PaintLayerNames.Clear();
        OnPropertyChanged(nameof(SelectedTileText));
        OnPropertyChanged(nameof(SelectedTileUses));
        OnPropertyChanged(nameof(HasSelectedTile));
        OnPropertyChanged(nameof(MapHoverText));
        OnMapReloadedForCollision();
        OnMapReloadedForTools();
        OnPropertyChanged(nameof(TileHoverText));
    }

    private void UpdateHiddenLayers()
    {
        HiddenLayers = MapLayers.Where(l => !l.IsVisible).Select(l => l.Name).ToHashSet();
        OnPropertyChanged(nameof(MapHoverText));
    }

    [RelayCommand]
    private void ClearMapSelection() => MapSelection = null;

    /// <summary>Quotes the selected cell/area in the request, in tiles, for Claude to change only that part.</summary>
    [RelayCommand(CanExecute = nameof(HasMapSelection))]
    private void UseMapSelection()
    {
        if (MapSelection is not { Count: > 0 } sel || Map is not { } m) return;
        string Describe(MapArea s)
        {
            if (!s.IsCell) return $"área x {s.X}–{s.Right}, y {s.Y}–{s.Bottom} ({s.W}×{s.H} tiles)";
            var cells = m.Layers.Where(IsLayerVisible)
                .Select(l => (l, t: m.TileAt(l, s.X, s.Y)))
                .Where(x => x.t >= 0)
                .Select(x => $"{x.l.Name} '{m.CharAt(x.l, s.X, s.Y)}' tile {x.t}");
            return $"tile {s.X},{s.Y}" + (cells.Any() ? (sel.Count == 1 ? " · " : " (") + string.Join(sel.Count == 1 ? " · " : ", ", cells) + (sel.Count == 1 ? "" : ")") : "");
        }
        // several picks go in one quote, separated by ";"
        AppendToInput("[mapa: " + string.Join("; ", sel.Select(Describe)) + "]");
    }

    [RelayCommand]
    private void UseSelectedTile()
    {
        if (Map is not { } m || !HasSelectedTile) return;
        var name = m.TileName(SelectedTile);
        AppendToInput($"[tile {SelectedTile}{(name.Length > 0 ? " " + name : "")}]");
    }

    [RelayCommand]
    private void StepTile(string? delta)
    {
        if (Map is not { TileCount: > 0 } m) return;
        var d = int.TryParse(delta, out var n) ? n : 1;
        SelectedTile = ((Math.Max(0, SelectedTile) + d) % m.TileCount + m.TileCount) % m.TileCount;
    }

    [RelayCommand]
    private void ShowMapTab(string? index)
    {
        if (int.TryParse(index, out var i)) MapTabIndex = i;
    }

    private void AppendToInput(string text)
    {
        Input = string.IsNullOrWhiteSpace(Input) ? text + " " : Input.TrimEnd() + " " + text + " ";
        RequestComposerFocus?.Invoke();
    }

    /// <summary>Set by the view: focus the message box after quoting the map.</summary>
    public Action? RequestComposerFocus { get; set; }

    // ------------------------------------------------------------------ sending a map

    /// <summary>Files the selected version would put into the game, relative to the game folder.</summary>
    public IReadOnlyList<string> MapSendTargets
    {
        get
        {
            if (Game is not { } g || SelectedSprite is null) return [];
            try
            {
                return ConversationFiles.MapSendPlan(SelectedSprite.FullPath, g)
                    .Select(p => System.IO.Path.GetRelativePath(g.Path, p.Dest).Replace('\\', '/')).ToList();
            }
            catch
            {
                return [];
            }
        }
    }

    private string MapSendTargetText()
    {
        var t = MapSendTargets;
        return t.Count switch { 0 => "", 1 => t[0], _ => $"{t[0]} + {t.Count - 1}" };
    }

    private string MapSendBody(GameProject game, MediaFile version)
    {
        List<(string Source, string Dest)> plan;
        try
        {
            plan = ConversationFiles.MapSendPlan(version.FullPath, game);
        }
        catch (Exception ex)
        {
            return $"Não dá para enviar: {ex.Message}";
        }
        string Rel(string path) => System.IO.Path.GetRelativePath(game.Path, path).Replace('\\', '/');
        string Note(string dest) =>
            Project.SentFiles.Any(f => System.IO.Path.GetFullPath(f.Path) == System.IO.Path.GetFullPath(dest)) ? " (substitui o envio anterior)"
            : File.Exists(dest) ? " (já existe: o app guarda uma cópia)" : "";
        // many files in one folder (a map's tile layer XMLs) read as one line
        var lines = plan.GroupBy(p => System.IO.Path.GetDirectoryName(p.Dest) ?? "").SelectMany(g => g.Count() > 4
            ? [$"• {Rel(g.Key)}/ ({g.Count()} arquivos{(g.All(p => Note(p.Dest).Length > 0) ? Note(g.First().Dest) : "")})"]
            : g.Select(p => "• " + Rel(p.Dest) + Note(p.Dest)));
        var droppedFiles = Project.SentFiles.Where(f => !plan.Any(p => System.IO.Path.GetFullPath(p.Dest) == System.IO.Path.GetFullPath(f.Path)))
            .Select(f => Rel(f.Path)).ToList();
        var dropped = droppedFiles.Count > 4 ? [$"{droppedFiles.Count} arquivos"] : droppedFiles;
        return $"Copia {plan.Count} {(plan.Count == 1 ? "arquivo" : "arquivos")} da {version.VersionLabel} para o projeto {game.Name}:\n" +
               string.Join("\n", lines) +
               (dropped.Count > 0 ? $"\n\nO envio anterior de {string.Join(", ", dropped)} sai do jogo." : "") +
               "\n\nArquivos novos entram no Content.mgcb (senão o build do jogo os deixa de fora); o app não mexe no código. Dá para desfazer com “Remover do jogo”.";
    }

    /// <summary>Copies the map PNG and every exported file of the selected version into a folder.</summary>
    public async Task ExportMapFilesAsync(string folder)
    {
        if (SelectedSprite is not { } version) return;
        try
        {
            var written = await Task.Run(() =>
            {
                Directory.CreateDirectory(folder);
                var list = new List<string>();
                var png = System.IO.Path.Combine(folder, version.Title + ".png");
                File.Copy(version.FullPath, png, overwrite: true);
                list.Add(png);
                foreach (var e in Map?.Exports ?? [])
                {
                    if (!File.Exists(e.FullPath)) continue;
                    var dest = System.IO.Path.Combine(folder, e.Name);
                    File.Copy(e.FullPath, dest, overwrite: true);
                    list.Add(dest);
                }
                return list;
            });
            ExportError = null;
            ExportInfo = $"Exportado em {folder}: " + string.Join(", ", written.Select(System.IO.Path.GetFileName));
        }
        catch (Exception ex)
        {
            ExportError = ex.Message;
        }
    }
}
