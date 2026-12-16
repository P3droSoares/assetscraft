using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using AssetsCraft.Core.Projects;
using AssetsCraft.Core.Sessions;

namespace AssetsCraft.Desktop.ViewModels;

/// <summary>"Executar / Reiniciar" (F5): build and (re)start the linked game to test what was just sent.</summary>
public sealed partial class MainWindowViewModel
{
    private readonly GameRunner _runner = new();
    private bool _runnerHooked;
    private bool _refreshQueued;

    [ObservableProperty] private string _gameRunText = "";
    [ObservableProperty] private string _gameLog = "";
    [ObservableProperty] private bool _isGameBuilding;
    [ObservableProperty] private bool _isGameRunning;
    [ObservableProperty] private bool _gameRunFailed;

    public string RunGameLabel => IsGameBuilding ? "Compilando…" : IsGameRunning ? "Reiniciar" : "Executar";
    public string RunGameTip => IsGameRunning
        ? "Reiniciar (F5): fecha o jogo, compila de novo e reabre com os assets novos"
        : "Executar (F5): compila o jogo (dotnet build) e abre — se ele já estiver aberto em outro lugar, é fechado e reaberto";
    public bool HasGameLog => GameLog.Length > 0;

    partial void OnIsGameBuildingChanged(bool value) => NotifyRunLabels();
    partial void OnIsGameRunningChanged(bool value) => NotifyRunLabels();
    partial void OnGameLogChanged(string value) => OnPropertyChanged(nameof(HasGameLog));

    private void NotifyRunLabels()
    {
        OnPropertyChanged(nameof(RunGameLabel));
        OnPropertyChanged(nameof(RunGameTip));
        RunGameCommand.NotifyCanExecuteChanged();
        StopGameCommand.NotifyCanExecuteChanged();
    }

    private bool CanRunGame() => HasGame && !IsGameBuilding;
    private bool CanStopGame() => HasGame && (IsGameRunning || IsGameBuilding);

    [RelayCommand(CanExecute = nameof(CanRunGame))]
    private async Task RunGame()
    {
        if (ActiveGame is not { } game) return;
        HookRunner();
        await SendNewerVersionsAsync(game);
        await RegisterSentContentAsync(game);
        await _runner.RunAsync(game);
    }

    /// <summary>An asset already sent to the game, with a newer version of the same file made since.</summary>
    private sealed record Outdated(ConversationItem Conversation, string Sent, FileInfo Newest);

    /// <summary>
    /// "Executar" only builds what is in the game: if a sent asset has newer versions here (the map was changed
    /// after sending), offer to send them first, so the game opens with what the user is looking at.
    /// </summary>
    private async Task SendNewerVersionsAsync(GameProject game)
    {
        var outdated = new List<Outdated>();
        foreach (var c in _allAssets.Where(a => a.Project.GameId == game.Id).SelectMany(a => a.Conversations))
        {
            if (c.Project.SentVersion is not { } sent) continue;
            var stem = VersionStem(sent);
            var newest = ProjectSession.ListSprites(c.Project).FirstOrDefault(f => VersionStem(f.Name) == stem);
            if (newest is not null && newest.Name != sent) outdated.Add(new Outdated(c, sent, newest));
        }
        if (outdated.Count == 0 || Confirm is null) return;

        var lines = string.Join("\n", outdated.Select(o =>
            $"• {o.Conversation.Name}: no jogo está a {ProjectViewModel.VersionOf(o.Sent)}, a mais nova é a {ProjectViewModel.VersionOf(o.Newest.Name)}"));
        var send = await Confirm(
            outdated.Count == 1 ? "Enviar a versão nova antes de abrir?" : "Enviar as versões novas antes de abrir?",
            lines + "\n\nO jogo só vê o que foi enviado. Enviar substitui os arquivos no jogo (dá para desfazer com “Remover do jogo”). " +
            "Se cancelar, o jogo abre com as versões que já estão nele.",
            "Enviar e abrir");
        if (!send) return;

        var failed = new List<string>();
        foreach (var o in outdated)
        {
            try
            {
                var session = _sessions.Get(o.Conversation.Project);
                await Task.Run(() => session.SendToGame(o.Newest.FullName, game));
                if (_cache.TryGetValue(o.Conversation.Project.Id, out var vm)) vm.OnSentElsewhere();
            }
            catch (Exception ex) { failed.Add($"{o.Conversation.Name}: {ex.Message}"); }
        }
        foreach (var a in _allAssets) a.RefreshState();
        if (failed.Count > 0) Error = "Não foi possível enviar: " + string.Join("; ", failed);
    }

    /// <summary>
    /// Map files sent before the app put them in Content.mgcb (a tile layer added later) are not in the build: the game
    /// would close while loading them. Register them before building.
    /// </summary>
    private async Task RegisterSentContentAsync(GameProject game)
    {
        var failed = new List<string>();
        foreach (var c in _allAssets.Where(a => a.Project.GameId == game.Id).SelectMany(a => a.Conversations))
        {
            if (c.Project.SentFiles.Count == 0) continue;
            try
            {
                var session = _sessions.Get(c.Project);
                await Task.Run(() => session.RegisterSentContent(game));
            }
            catch (Exception ex) { failed.Add($"{c.Name}: {ex.Message}"); }
        }
        if (failed.Count > 0) Error = "Não foi possível registrar no Content.mgcb: " + string.Join("; ", failed);
    }

    /// <summary>"capitulo1-v23.png" → "capitulo1": versions of the same file share it.</summary>
    private static string VersionStem(string file) =>
        System.Text.RegularExpressions.Regex.Replace(Path.GetFileNameWithoutExtension(file), @"-v\d+$", "");

    [RelayCommand(CanExecute = nameof(CanStopGame))]
    private void StopGame()
    {
        if (ActiveGame is { } game) _runner.Stop(game);
    }

    private void HookRunner()
    {
        if (_runnerHooked) return;
        _runnerHooked = true;
        // the runner reports from process threads, often (every log line): coalesce into one UI update
        _runner.Changed += () =>
        {
            if (_refreshQueued) return;
            _refreshQueued = true;
            Dispatcher.UIThread.Post(RefreshRunner, DispatcherPriority.Background);
        };
    }

    private void RefreshRunner()
    {
        _refreshQueued = false;
        IsGameBuilding = _runner.State == GameRunState.Building;
        IsGameRunning = _runner.State == GameRunState.Running;
        GameRunFailed = _runner.State is GameRunState.BuildFailed or GameRunState.Crashed;
        GameRunText = _runner.Status;
        GameLog = _runner.Log;
    }

    /// <summary>Another game was selected: forget the status of the previous one (its game keeps running).</summary>
    private void ResetRunnerView()
    {
        if (IsGameBuilding) return;
        GameRunText = "";
        GameLog = "";
        GameRunFailed = false;
        IsGameRunning = false;
        RunGameCommand.NotifyCanExecuteChanged();
    }
}
