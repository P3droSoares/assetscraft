using AssetsCraft.Core.Maps;
using AssetsCraft.Core.Projects;
using Avalonia.Threading;

namespace AssetsCraft.Desktop.ViewModels;

/// <summary>
/// Map conversations keep their source in the game repository (Tecelume/mapas/&lt;nome&gt;/, see
/// <see cref="GameMapFolder"/>): every new version, save or collision change is mirrored there, and opening the
/// conversation first takes what another machine saved there (then renders it again).
/// </summary>
public sealed partial class ProjectViewModel
{
    private CancellationTokenSource? _gameFolderSave;
    private Task? _gameFolderRestore;

    /// <summary>Mirrors the map's source into the game a moment after the last change (changes come in bursts).</summary>
    private void QueueGameFolderSave()
    {
        if (!IsMap || Game is not { } game) return;
        _gameFolderSave?.Cancel();
        var cts = _gameFolderSave = new CancellationTokenSource();
        _ = Task.Run(async () =>
        {
            try { await Task.Delay(1500, cts.Token); }
            catch (OperationCanceledException) { return; }
            if (_gameFolderRestore is { } restoring) await restoring; // never mirror before what came from the game is in
            var newest = _session.ListSprites().FirstOrDefault()?.FullName;
            var source = newest is null ? null : MapDocument.TryLoad(newest)?.Source;
            await _session.SaveToGameFolderAsync(game, source);
        });
    }

    /// <summary>
    /// Takes the map saved in the game folder (git pull from another machine) and, when something came or there is no
    /// version yet, renders it again: the canvas shows exactly what was saved.
    /// </summary>
    /// <param name="adopt">The conversation was just created from the game folder: take its name and sent files too.</param>
    internal Task RestoreFromGameFolderAsync(bool adopt = false) => _gameFolderRestore = RestoreCoreAsync(adopt);

    private async Task RestoreCoreAsync(bool adopt)
    {
        if (!IsMap || Game is not { } game) return;
        var copied = await _session.RestoreFromGameFolderAsync(game, adopt);
        if (copied == 0 && _session.ListSprites().Any()) return;
        if (GameMapFolder.MapSourceOf(Project, game) is not { } source || _session.ResolveWorkspaceFile(source) is null)
        {
            if (copied > 0) Dispatcher.UIThread.Post(RefreshFiles);
            return;
        }
        await RefreshGameStyleAsync(); // references/game-maps/: the game's atlases the source points at
        for (var i = 0; i < 360 && !_session.DependenciesReady; i++) await Task.Delay(500);
        if (!_session.DependenciesReady) return;
        Dispatcher.UIThread.Post(() => Status = "Abrindo o mapa salvo no jogo…");
        var (ok, output) = await MapEditor.RenderAsync(Project.Path, source);
        if (ok && _session.ListSprites().FirstOrDefault() is { } newest) _session.AdoptRenderedVersion(newest.FullName);
        var last = output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).LastOrDefault() ?? "";
        Dispatcher.UIThread.Post(() =>
        {
            Status = ok ? $"Mapa aberto da pasta do jogo ({Project.GameFolder})" : $"Não foi possível renderizar o mapa do jogo: {last}";
            RefreshFiles();
            // RefreshFiles keeps the version already selected (the old one the view opened on before the render):
            // what came from the game is the map to show
            if (ok && VersionToOpen() is { } inGame) SelectedSprite = inGame;
        });
    }
}
