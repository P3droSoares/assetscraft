using System.Text.Json;
using System.Text.RegularExpressions;
using AssetsCraft.Core.Maps;
using AssetsCraft.Core.Projects;
using AssetsCraft.Core.Sprites;

namespace AssetsCraft.Desktop.ViewModels;

/// <summary>Estúdio de tile: a conversation that redraws one tile of a map, and the way back into the map.</summary>
public sealed partial class MainWindowViewModel
{
    public async Task CreateTileStudioAsync(ProjectViewModel map, TileEditTarget target, Action<string> writeImages)
    {
        try
        {
            var project = await Task.Run(() => _store.CreateTileEdit(map.Project, target, writeImages));
            var asset = new AssetItem(Track(new ConversationItem(project)), this);
            asset.RefreshState();
            _allAssets.Add(asset);
            RefreshAssets();
            SelectedAsset = asset;
            FocusComposerRequested?.Invoke();
            InstallInBackground(project);
            await SeedTileStudioAsync(asset, project);
        }
        catch (Exception ex)
        {
            Error = $"Não foi possível abrir o estúdio de tile: {ex.Message}";
        }
    }

    /// <summary>v1 of the studio = the tile as it is in the map (once the shared node_modules is linked).</summary>
    private async Task SeedTileStudioAsync(AssetItem asset, SpriteProject project)
    {
        var session = _sessions.Get(project);
        for (var i = 0; i < 360 && !session.DependenciesReady; i++) await Task.Delay(500);
        var (ok, output) = session.DependenciesReady
            ? await Task.Run(() => TileStudioSeed.RunAsync(project.Path))
            : (false, "dependências não ficaram prontas");
        if (_cache.TryGetValue(project.Id, out var vm)) vm.OnMapRenderedElsewhere();
        asset.RefreshState();
        // the tile studio opens its pixel editor next to the chat: draw by hand or ask Claude
        if (ok && vm is not null) OpenPixelEditor(vm);
        if (!ok)
            session.AddAppChange("Não deu para carregar o tile atual como v1; o Claude parte de assets/tile-original.png.",
                "A v1 automática (o tile atual) falhou: crie sprites/tile.sprite.json a partir de assets/tile-original.png " +
                "(`node tools/sprite.mjs inspect assets/tile-original.png --to sprites/tile.sprite.json`). Erro: " +
                string.Join(" ", output.Split('\n').TakeLast(2)));
    }

    public async Task<(bool Ok, string Message)> ApplyTileEditAsync(ProjectViewModel studio, string versionPath)
    {
        if (studio.Project.TileEdit is not { } t) return (false, "Esta conversa não é de um tile de mapa.");
        var mapItem = _allAssets.SelectMany(a => a.Conversations).FirstOrDefault(c => c.Project.Id == t.MapConversationId);
        if (mapItem is null) return (false, "O mapa deste tile não existe mais.");
        var mapSession = _sessions.Get(mapItem.Project);
        if (mapSession.IsBusy) return (false, $"O Claude está trabalhando no mapa “{mapItem.Name}”: espere ele terminar.");
        if (mapSession.ResolveWorkspaceFile(t.MapSource) is not { } sourceFile) return (false, $"Não achei {t.MapSource} na conversa do mapa.");

        // one tile, real size: the sheet must start with it at (0,0), exported without scale
        var (w, h) = SpriteSheet.ReadPngSize(versionPath);
        if (ExportScale(versionPath) is > 1 and var scale)
            return (false, $"Esta versão foi exportada ampliada {scale}x: peça ao Claude para exportar em escala 1.");
        if (w < t.TileWidth || h < t.TileHeight)
            return (false, $"A versão tem {w}×{h} px; o tile do mapa é {t.TileWidth}×{t.TileHeight}.");

        var version = ProjectViewModel.VersionOf(Path.GetFileName(versionPath));
        var label = Slug(t.TileName ?? $"tile-{t.Tile}");
        var fileName = (t.AllCells ? label : $"{label}-celula-{t.X}-{t.Y}") + $"-{version}.png";
        var relative = $"assets/tiles/{fileName}";
        try
        {
            var (ok, output) = await Task.Run(async () =>
            {
                var dest = Path.Combine(mapItem.Project.Path, "assets", "tiles", fileName);
                Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                File.Copy(versionPath, dest, overwrite: true);
                if (t.AllCells) MapEditor.SetTileArt(sourceFile, t.TileName ?? t.Tile.ToString(), relative);
                else MapEditor.SetCellTileImage(sourceFile, t.Layer, t.X, t.Y, relative, $"celula_{t.X}_{t.Y}", t.TileWidth, t.TileHeight);
                return await MapEditor.RenderAsync(mapItem.Project.Path, t.MapSource);
            });
            if (!ok)
                return (false, "Gravado no map.json, mas o render do mapa falhou: " +
                               string.Join(" ", output.Split('\n', StringSplitOptions.RemoveEmptyEntries).TakeLast(3)));

            if (_cache.TryGetValue(mapItem.Project.Id, out var mapVm)) mapVm.OnMapRenderedElsewhere();
            var newest = ProjectSessionVersions(mapItem.Project);
            var what = t.AllCells ? $"em todas as {t.Uses} células" : $"na célula {t.X},{t.Y}";
            mapSession.AddAppChange(
                $"Tile do estúdio: {t.TileName ?? $"tile {t.Tile}"} ({version}) aplicado {what} → {newest}",
                t.AllCells
                    ? $"O usuário redesenhou o tile {t.TileName ?? t.Tile.ToString()} no estúdio de tile: {t.MapSource} ganhou \"tileArt\": " +
                      $"{{\"{t.TileName ?? t.Tile.ToString()}\": \"{relative}\"}} (a arte nova vale em todo o mapa), gerando a {newest}. Preserve isso."
                    : $"O usuário redesenhou só a célula {t.X},{t.Y} (camada {t.Layer}) no estúdio de tile: {t.MapSource} ganhou no \"tileset\" " +
                      $"a imagem {relative} com o nome \"celula_{t.X}_{t.Y}\" e \"cellTiles\" {{\"{t.X},{t.Y}\": \"celula_{t.X}_{t.Y}\"}} " +
                      $"nessa camada, gerando a {newest}. Preserve isso.");
            foreach (var a in _allAssets) a.RefreshState();
            return (true, $"Aplicado {what} do mapa “{mapItem.Name}” → {newest}. Para o jogo ver: Enviar ao jogo (com o export baked).");
        }
        catch (Exception ex)
        {
            return (false, "Não foi possível aplicar: " + ex.Message);
        }
    }

    private static string ProjectSessionVersions(SpriteProject project) =>
        AssetsCraft.Core.Sessions.ProjectSession.ListSprites(project).FirstOrDefault() is { } f ? ProjectViewModel.VersionOf(f.Name) : "nova versão";

    /// <summary>meta.scale of the sprite sheet next to the PNG (1 when unknown).</summary>
    private static int ExportScale(string png)
    {
        try
        {
            var json = Path.ChangeExtension(png, ".json");
            if (!File.Exists(json)) return 1;
            using var doc = JsonDocument.Parse(File.ReadAllBytes(json));
            if (!doc.RootElement.TryGetProperty("meta", out var meta) || !meta.TryGetProperty("scale", out var s)) return 1;
            return s.ValueKind == JsonValueKind.Number ? s.GetInt32() : int.TryParse(s.GetString(), out var n) ? n : 1;
        }
        catch { return 1; }
    }

    private static string Slug(string s)
    {
        var norm = new string(s.Normalize(System.Text.NormalizationForm.FormD)
            .Where(c => System.Globalization.CharUnicodeInfo.GetUnicodeCategory(c) != System.Globalization.UnicodeCategory.NonSpacingMark).ToArray());
        var slug = Regex.Replace(norm.ToLowerInvariant(), "[^a-z0-9]+", "-").Trim('-');
        return slug.Length == 0 ? "tile" : slug;
    }
}
