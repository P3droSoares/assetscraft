using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using AssetsCraft.Core.Maps;
using AssetsCraft.Core.Projects;

namespace AssetsCraft.Desktop.ViewModels;

/// <summary>What the right-click menu of a map cell shows about it.</summary>
public sealed record MapCellInfo(int X, int Y, string Layer, int Tile, string Title, int Uses);

/// <summary>
/// Estúdio de tile. On a map (right click on a cell): open a new conversation that redraws that tile, for that cell
/// only or for every cell using it. In that conversation: "Aplicar no mapa" takes the chosen version back to the map.
/// </summary>
public sealed partial class ProjectViewModel
{
    // ------------------------------------------------------------------ map side

    /// <summary>The tile under a cell (top visible layer), or null when the cell is empty.</summary>
    public MapCellInfo? CellInfo(int x, int y)
    {
        if (Map is not { } m || !m.IsInside(x, y) || m.TopLayerAt(x, y, IsLayerVisible) is not { } layer) return null;
        var t = m.TileAt(layer, x, y);
        var name = m.TileName(t);
        var ch = m.CharAt(layer, x, y);
        return new MapCellInfo(x, y, layer.Name, t,
            $"Tile {x},{y} · {layer.Name}{(ch is ' ' or '#' ? "" : $" '{ch}'")} · #{t}{(name.Length > 0 ? " " + name : "")}", m.CountOf(t));
    }

    /// <summary>Opens the tile studio for the tile on that cell.</summary>
    public async Task EditTileAsync(int x, int y, bool allCells)
    {
        if (_flow is null || Map is not { } m || CellInfo(x, y) is not { } info) return;
        if (m.Source is null)
        {
            ExportError = "Esta versão do mapa não diz de qual map.json veio: peça um render novo ao Claude.";
            return;
        }
        Dictionary<string, byte[]> images;
        try
        {
            images = MapImages.ForTileEdit(m, x, y, info.Tile);
        }
        catch (Exception ex)
        {
            ExportError = "Não foi possível recortar o tile: " + ex.Message;
            return;
        }
        var target = new TileEditTarget
        {
            MapConversationId = Project.Id,
            MapSource = m.Source,
            Layer = info.Layer,
            X = x,
            Y = y,
            Tile = info.Tile,
            TileName = m.TileName(info.Tile) is { Length: > 0 } n ? n : null,
            Char = m.CharAt(m.Layers.First(l => l.Name == info.Layer), x, y).ToString(),
            AllCells = allCells,
            Uses = info.Uses,
            TileWidth = m.TileWidth,
            TileHeight = m.TileHeight,
        };
        await _flow.OpenTileStudioAsync(this, target, dir =>
        {
            foreach (var (file, bytes) in images) File.WriteAllBytes(System.IO.Path.Combine(dir, file), bytes);
        });
    }

    /// <summary>"Pintar com este": the cell's layer, with what is on that cell as the stamp (Carimbo in hand).</summary>
    public void PaintWith(int x, int y)
    {
        if (CellInfo(x, y) is not { } info || !PaintLayerNames.Contains(info.Layer)) return;
        if (!IsNormalView && !IsReliefView) MapViewMode = MapViewMode.Normal;
        PaintLayer = info.Layer;
        if (PaintLayerDoc is null) return;
        var stamp = ReadStamp(new MapArea(x, y, 1, 1));
        if (stamp.Cells().Any()) SetStamp(stamp);
    }

    /// <summary>Selects just this cell (unless it is already inside the selection), then quotes the selection.</summary>
    public void QuoteCell(int x, int y)
    {
        if (MapSelection?.Any(a => a.X <= x && a.Y <= y && a.Right >= x && a.Bottom >= y) != true)
            MapSelection = [new MapArea(x, y, 1, 1)];
        UseMapSelectionCommand.Execute(null);
    }

    /// <summary>A new version of this map was rendered outside this view (tile studio): show it.</summary>
    public void OnMapRenderedElsewhere()
    {
        RefreshFiles();
        if (Sprites.FirstOrDefault() is { } newest) SelectedSprite = newest;
    }

    // ------------------------------------------------------------------ studio side

    public bool IsTileStudio => Project.TileEdit is not null;
    public string TileStudioScope => Project.TileEdit is { } t ? $"{t.TileName ?? $"tile {t.Tile}"} · {t.ScopeText}" : "";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ApplyToMapCommand))]
    private bool _isApplyingToMap;

    [ObservableProperty] private string? _applyToMapStatus;
    [ObservableProperty] private bool _applyToMapFailed;

    public string ApplyToMapLabel => SelectedSprite is { } v ? $"Aplicar a {v.VersionLabel} no mapa" : "Aplicar no mapa";

    private bool CanApplyToMap() => IsTileStudio && SelectedSprite is not null && !IsBusy && !IsApplyingToMap;

    [RelayCommand(CanExecute = nameof(CanApplyToMap))]
    private async Task ApplyToMap()
    {
        if (_flow is null || SelectedSprite is not { } version) return;
        IsApplyingToMap = true;
        ApplyToMapFailed = false;
        ApplyToMapStatus = "Aplicando no mapa e renderizando…";
        try
        {
            var (ok, message) = await _flow.ApplyTileEditAsync(this, version.FullPath);
            ApplyToMapFailed = !ok;
            ApplyToMapStatus = message;
        }
        finally
        {
            IsApplyingToMap = false;
        }
    }
}
