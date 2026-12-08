using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using AssetsCraft.Core.Maps;

namespace AssetsCraft.Desktop.ViewModels;

/// <summary>
/// Layer management of the map painter: show/hide in the view, solo, the layer being painted, and changes to the
/// map source (new, rename, delete, order, hidden in the render) that render a new version, like Aplicar.
/// </summary>
public sealed partial class ProjectViewModel
{
    [ObservableProperty] private string _newLayerName = "";
    [ObservableProperty] private string _renameLayerTo = "";
    [ObservableProperty] private bool _isEditingLayers;

    partial void OnPaintLayerChanged(string? oldValue, string? newValue)
    {
        RenameLayerTo = newValue ?? "";
        foreach (var l in MapLayers) l.IsPaintTarget = l.Name == newValue;
    }

    /// <summary>Opens a tool tab for this conversation ("paint", "pixels", "dev").</summary>
    [RelayCommand]
    private void OpenTool(string? tool)
    {
        if (tool is not null) _flow?.OpenTool(this, tool);
    }

    /// <summary>Shows only that layer in the view (the render doesn't change).</summary>
    [RelayCommand]
    private void SoloLayer(MapLayerToggle? layer)
    {
        layer ??= MapLayers.FirstOrDefault(l => l.Name == PaintLayer);
        if (layer is null) return;
        foreach (var l in MapLayers) l.IsVisible = l == layer;
    }

    [RelayCommand]
    private void ShowAllLayers()
    {
        foreach (var l in MapLayers) l.IsVisible = true;
    }

    [RelayCommand]
    private void SelectPaintLayer(MapLayerToggle? layer)
    {
        if (layer is null) return;
        // the generated collision layer is edited in the Colisão view, not painted
        if (IsCollisionLayerName(layer.Name)) { MapViewMode = MapViewMode.Collision; return; }
        PaintLayer = layer.Name;
        if (MapTool == MapTool.CollisionBox) MapTool = MapTool.Stamp;
    }

    [RelayCommand]
    private Task AddLayer()
    {
        var name = NewLayerName.Trim();
        if (name.Length == 0) return Task.CompletedTask;
        var above = PaintLayer;
        return EditLayersAsync(f => MapEditor.AddLayer(f, name, above), $"Camada nova: {name}",
            $"O usuário criou a camada \"{name}\" (vazia, fill \" \") acima de \"{above}\".", after: () =>
            {
                NewLayerName = "";
                PaintLayer = name;
            });
    }

    [RelayCommand]
    private Task RenameLayer()
    {
        var from = PaintLayer;
        var to = RenameLayerTo.Trim();
        if (from is null || to.Length == 0 || to == from) return Task.CompletedTask;
        return EditLayersAsync(f => MapEditor.RenameLayer(f, from, to), $"Camada renomeada: {from} → {to}",
            $"O usuário renomeou a camada \"{from}\" para \"{to}\" (exports atualizados). Se algum rules.js usa c.char(\"{from}\"…), atualize.",
            after: () => PaintLayer = to);
    }

    [RelayCommand]
    private async Task DeleteLayer()
    {
        if (PaintLayer is not { } name || _flow is null) return;
        if (!await _flow.ConfirmAsync($"Excluir a camada “{name}”?",
                "Ela sai do map.json e uma versão nova do mapa é gerada. A versão atual continua salva no histórico.", "Excluir camada"))
            return;
        await EditLayersAsync(f => MapEditor.DeleteLayer(f, name), $"Camada excluída: {name}",
            $"O usuário excluiu a camada \"{name}\" do mapa.", after: () => PaintLayer = null);
    }

    [RelayCommand]
    private Task MoveLayer(string? delta)
    {
        if (PaintLayer is not { } name) return Task.CompletedTask;
        var d = delta == "-1" ? -1 : 1;
        return EditLayersAsync(f => MapEditor.MoveLayer(f, name, d), $"Camada {name} {(d > 0 ? "para cima" : "para baixo")}",
            $"O usuário moveu a camada \"{name}\" {(d > 0 ? "uma posição para cima" : "uma posição para baixo")} na ordem de desenho.",
            after: () => PaintLayer = name);
    }

    /// <summary>"visible": false in the source: kept in the file, not drawn in the render (nor in the map's XML tile layers).</summary>
    [RelayCommand]
    private Task ToggleLayerInRender()
    {
        if (PaintLayer is not { } name || Map?.Layers.FirstOrDefault(l => l.Name == name) is not { } layer) return Task.CompletedTask;
        var visible = !layer.Visible;
        return EditLayersAsync(f => MapEditor.SetLayerVisible(f, name, visible),
            $"Camada {name} {(visible ? "volta ao render" : "oculta no render")}",
            $"O usuário marcou a camada \"{name}\" como {(visible ? "visível" : "\"visible\": false")} no render.",
            after: () => PaintLayer = name);
    }

    private async Task EditLayersAsync(Action<string> edit, string visible, string forClaude, Action? after = null)
    {
        var why = Map is null ? "Sem mapa."
            : IsBusy ? "Espere o Claude terminar."
            : IsApplyingPaint || IsEditingLayers ? "Aguarde a mudança anterior."
            : SelectedSprite is { IsLatest: false } ? "Mexa nas camadas da versão mais nova."
            : Map.Source is null ? "Esta versão não diz de qual map.json veio." : null;
        if (why is not null || Map?.Source is not { } source || _session.ResolveWorkspaceFile(source) is not { } file)
        {
            PaintStatus = why ?? "Não achei o map.json desta versão.";
            PaintFailed = true;
            return;
        }
        IsEditingLayers = true;
        PaintFailed = false;
        PaintStatus = visible + " · renderizando…";
        try
        {
            await Task.Run(() => edit(file));
            NoteOwnWrite(file);
            var (ok, output) = await Task.Run(() => MapEditor.RenderAsync(Project.Path, source));
            if (!ok)
            {
                PaintStatus = "A mudança foi gravada no map.json, mas o render falhou: " + LastLines(output, 3);
                PaintFailed = true;
                return;
            }
            RefreshFiles();
            if (Sprites.FirstOrDefault() is { } newest) SelectedSprite = newest;
            var version = Sprites.FirstOrDefault()?.VersionLabel ?? "nova versão";
            _session.AddAppChange($"{visible} → {version}", forClaude + $" Gerou a {version}.");
            after?.Invoke();
            PaintStatus = $"{visible} → {version}";
        }
        catch (Exception ex)
        {
            PaintStatus = "Não foi possível: " + ex.Message;
            PaintFailed = true;
        }
        finally
        {
            IsEditingLayers = false;
        }
    }
}
