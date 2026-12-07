using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AssetsCraft.Desktop.ViewModels;

/// <summary>
/// Tab "Pintura · mapa": the map painter (like Tiled) — big canvas, tools, terrain/tile palette and layer management.
/// Works on the map conversation's view model, so the pending cells, the version shown and the layers are shared
/// with the asset tab.
/// </summary>
public sealed partial class MapPaintDocument : DocumentViewModel
{
    private readonly MainWindowViewModel _owner;

    public MapPaintDocument(ProjectViewModel map, MainWindowViewModel owner)
    {
        Map = map;
        _owner = owner;
        Title = "Pintura · " + map.Project.Name;
        ToolTip = $"Pintar o mapa {map.Project.Name} à mão (camadas, terrenos e tiles)";
        map.IsPainting = true;
        map.PropertyChanged += OnMapChanged;
        IsDirty = map.HasPendingPaint || map.IsCollisionDirty;
    }

    public string PalettePaneTitle => Map.IsCollisionMode ? "Colisão" : "Paleta";

    public ProjectViewModel Map { get; }
    public override string Key => "paint:" + Map.Project.Id;
    public override ProjectViewModel? Conversation => Map;
    public override string IconData => "M11,1 l4,4 l-8,8 l-4,0 l0,-4 z M2,15 h12";

    public static readonly string[] PaletteTabs = ["Terrenos", "Tiles"];
    public IReadOnlyList<string> PaletteTabList => PaletteTabs;

    /// <summary>0 = terrains (chars), 1 = tileset (exact tile).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsTerrainPalette), nameof(IsTilePalette))]
    private int _paletteTab;

    public bool IsTerrainPalette => PaletteTab == 0;
    public bool IsTilePalette => PaletteTab == 1;

    partial void OnPaletteTabChanged(int value) => Map.PaintExactTile = value == 1 || Map.PaintLayerIsRaw;

    private void OnMapChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(ProjectViewModel.HasPendingPaint):
            case nameof(ProjectViewModel.IsCollisionDirty):
                IsDirty = Map.HasPendingPaint || Map.IsCollisionDirty;
                break;
            case nameof(ProjectViewModel.IsCollisionMode):
                OnPropertyChanged(nameof(PalettePaneTitle));
                Title = (Map.IsCollisionMode ? "Colisão · " : "Pintura · ") + Map.Project.Name;
                break;
            case nameof(ProjectViewModel.SelectedTile) when IsTilePalette:
                Map.PaintExactTile = true;
                break;
            case nameof(ProjectViewModel.PaintExactTile):
                PaletteTab = Map.PaintExactTile ? 1 : 0;
                break;
            case nameof(ProjectViewModel.Project):
                Title = (Map.IsCollisionMode ? "Colisão · " : "Pintura · ") + Map.Project.Name;
                break;
        }
    }

    [RelayCommand]
    private void ZoomStep(string? delta)
    {
        var current = Map.MapZoom <= 0 ? 1 : Map.MapZoom;
        Map.MapZoom = Math.Clamp(delta == "-1" ? current / 1.5 : current * 1.5, 0.1, 16);
    }

    [RelayCommand]
    private void ZoomFit() => Map.MapZoom = 0;

    [RelayCommand]
    private void BackToAsset() => _owner.OpenConversationTab(Map);

    public override async Task<bool> CanCloseAsync()
    {
        if (_owner.Confirm is null) return true;
        if (Map.IsCollisionDirty)
        {
            var drop = await _owner.Confirm("Fechar sem salvar a colisão?",
                "A colisão editada ainda não foi salva no jogo. Fechar descarta essas mudanças.", "Descartar e fechar");
            if (!drop) return false;
            Map.DiscardCollisionCommand.Execute(null);
        }
        if (!Map.HasPendingPaint) return true;
        var ok = await _owner.Confirm("Fechar a pintura?",
            $"{Map.PendingPaintText} ainda não foram aplicadas ao mapa. Fechar descarta essa pintura.", "Descartar e fechar");
        if (ok) Map.DiscardPaintCommand.Execute(null);
        return ok;
    }

    public override void OnClosed()
    {
        Map.PropertyChanged -= OnMapChanged;
        Map.IsPainting = false;
        Map.IsCollisionMode = false;
    }
}
