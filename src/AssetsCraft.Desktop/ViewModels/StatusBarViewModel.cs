using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using AssetsCraft.Core.Git;

namespace AssetsCraft.Desktop.ViewModels;

/// <summary>
/// Bottom bar (Visual Studio style): git branch with commit/push/pull, changes count, game and Claude state, the
/// active tab, Claude usage and the app version. Git is re-read every 5 s and when the linked game changes.
/// </summary>
public sealed partial class StatusBarViewModel : ObservableObject
{
    private readonly MainWindowViewModel _owner;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(5) };
    private GitService? _git;
    private string? _gitFolder;
    private ProjectViewModel? _watchedConv;
    private bool _refreshing;
    private DispatcherTimer? _messageTimer;

    public StatusBarViewModel(MainWindowViewModel owner)
    {
        _owner = owner;
        owner.PropertyChanged += OnOwnerChanged;
        owner.Usage.Rows.CollectionChanged += OnUsageChanged;
        _timer.Tick += async (_, _) => await RefreshGitAsync();
        _timer.Start();
        WatchConversation();
        UpdateGame();
        UpdateDocument();
        OnUsageChanged(null, null);
        _ = RefreshGitAsync();
    }

    public string Version => "Tecelume " + MainWindowViewModel.AppVersion;

    /// <summary>Claude usage limits (session, week…), shown as small meters next to the git group.</summary>
    public UsageViewModel Usage => _owner.Usage;

    // ------------------------------------------------------------------ git

    [ObservableProperty] private bool _isRepo;
    [ObservableProperty] private string _branch = "";
    [ObservableProperty] private int _ahead;
    [ObservableProperty] private int _behind;
    [ObservableProperty] private bool _hasUpstream;
    [ObservableProperty] private int _changesCount;
    [ObservableProperty] private bool _isGitBusy;
    [ObservableProperty] private string _repoName = "";

    /// <summary>Set by the main window: shows the "Alterações do Git" pane (status bar ✎ N).</summary>
    public Action? ShowGitChanges { get; set; }
    /// <summary>Set by the view: asks a name (Novo Branch…).</summary>
    public Func<string, string, string, Task<string?>>? AskText { get; set; }

    /// <summary>Result of the last git action ("Push ok", an error…), shown for a few seconds.</summary>
    [ObservableProperty] private string? _gitMessage;
    [ObservableProperty] private bool _gitMessageIsError;

    public ObservableCollection<string> Branches { get; } = [];

    public bool HasAheadBehind => Ahead > 0 || Behind > 0 || !HasUpstream;
    public string AheadBehindText => !HasUpstream ? "↑ Publicar" : $"↑{Ahead} ↓{Behind}";
    public string AheadBehindTip => !HasUpstream
        ? "Branch sem upstream: clique para Enviar por Push (publica em origin)"
        : $"{Ahead} commit(s) de saída / {Behind} de entrada · clique para Sincronizar";
    public string ChangesText => ChangesCount.ToString();
    public string ChangesTip => ChangesCount == 0 ? "Nenhuma alteração pendente · clique para abrir Alterações do Git"
        : $"{ChangesCount} alteração(ões) pendente(s) · clique para abrir Alterações do Git";
    public bool HasChanges => ChangesCount > 0;

    partial void OnAheadChanged(int value) => NotifyAheadBehind();
    partial void OnBehindChanged(int value) => NotifyAheadBehind();
    partial void OnHasUpstreamChanged(bool value) => NotifyAheadBehind();

    partial void OnChangesCountChanged(int value)
    {
        OnPropertyChanged(nameof(ChangesText));
        OnPropertyChanged(nameof(ChangesTip));
        OnPropertyChanged(nameof(HasChanges));
    }

    private void NotifyAheadBehind()
    {
        OnPropertyChanged(nameof(HasAheadBehind));
        OnPropertyChanged(nameof(AheadBehindText));
        OnPropertyChanged(nameof(AheadBehindTip));
    }

    /// <summary>Git of the linked game (null without one).</summary>
    public GitService? Git
    {
        get
        {
            var folder = _owner.ActiveGame?.Path;
            if (folder != _gitFolder)
            {
                _gitFolder = folder;
                _git = folder is null ? null : new GitService(folder);
            }
            return _git;
        }
    }

    [RelayCommand]
    public async Task RefreshGitAsync()
    {
        if (_refreshing) return;
        _refreshing = true;
        try
        {
            if (Git is not { } git || !await git.IsRepoAsync())
            {
                IsRepo = false;
                Branch = "";
                ChangesCount = 0;
                Branches.Clear();
                return;
            }
            var st = await git.GetStatusAsync();
            if (st is null) return;
            IsRepo = true;
            RepoName = System.IO.Path.GetFileName(git.Folder.TrimEnd('/', '\\'));
            Branch = st.Detached ? "(HEAD destacado)" : st.Branch ?? "";
            Ahead = st.Ahead;
            Behind = st.Behind;
            HasUpstream = st.Upstream is not null;
            ChangesCount = st.Changes.Count;
            var (branches, _) = await git.BranchesAsync();
            if (!branches.SequenceEqual(Branches))
            {
                Branches.Clear();
                foreach (var b in branches) Branches.Add(b);
            }
        }
        finally
        {
            _refreshing = false;
        }
    }

    /// <summary>Shows the result of a git action (errors stay longer).</summary>
    public void Report(string action, GitResult r)
    {
        GitMessageIsError = !r.Ok;
        GitMessage = r.Ok ? $"{action}: ok" : $"{action}: {r.Message}";
        _messageTimer?.Stop();
        _messageTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(r.Ok ? 5 : 20) };
        _messageTimer.Tick += (_, _) =>
        {
            _messageTimer?.Stop();
            GitMessage = null;
        };
        _messageTimer.Start();
        _ = RefreshGitAsync();
    }

    /// <summary>Runs one git action with the busy flag on, then reports it.</summary>
    public async Task<GitResult?> RunAsync(string action, Func<GitService, Task<GitResult>> run)
    {
        if (Git is not { } git || IsGitBusy) return null;
        IsGitBusy = true;
        GitMessageIsError = false;
        GitMessage = action + "…";
        try
        {
            var r = await run(git);
            Report(action, r);
            return r;
        }
        finally
        {
            IsGitBusy = false;
        }
    }

    /// <summary>↑N ↓M: Sincronizar like Visual Studio (Enviar por Push when the branch has no upstream yet).</summary>
    [RelayCommand]
    private Task PushOrPull() => HasUpstream
        ? RunAsync("Sincronizar", g => g.SyncAsync())
        : RunAsync("Enviar por Push", g => g.PushAsync());

    [RelayCommand]
    private void ShowChanges()
    {
        if (ShowGitChanges is { } show) show();
        else _owner.OpenDevTools();
    }

    [RelayCommand]
    private void ManageBranches() => _owner.OpenGitRepository();

    [RelayCommand]
    private async Task NewBranch()
    {
        if (AskText is null || Git is null) return;
        var name = (await AskText("Novo Branch", $"Nome do branch (a partir de {Branch}):", ""))?.Trim();
        if (string.IsNullOrEmpty(name)) return;
        var st = await Git.GetStatusAsync();
        await RunAsync($"Novo Branch {name}", g => g.CreateBranchAsync(name, null, st is null || st.IsClean));
    }

    [RelayCommand]
    private async Task Checkout(string? branch)
    {
        if (branch is null || branch == Branch || Git is not { } git) return;
        var st = await git.GetStatusAsync();
        if (st is { IsClean: false })
        {
            Report("Trocar branch", new GitResult(false, "", $"Há {st.Changes.Count} alteração(ões) sem commit: faça commit antes de trocar para {branch}."));
            return;
        }
        await RunAsync($"Trocar para {branch}", g => g.CheckoutAsync(branch));
    }

    [RelayCommand]
    private void OpenDevTools() => _owner.OpenDevTools();

    // ------------------------------------------------------------------ game, Claude, tab, usage

    [ObservableProperty] private string _gameText = "";
    [ObservableProperty] private bool _isGameRunning;
    [ObservableProperty] private bool _isGameBuilding;
    [ObservableProperty] private bool _isClaudeBusy;
    [ObservableProperty] private string _claudeText = "Pronto";
    [ObservableProperty] private string _documentText = "";
    [ObservableProperty] private string _usageText = "";
    [ObservableProperty] private bool _isUsageHigh;

    public bool HasGameText => GameText.Length > 0;
    partial void OnGameTextChanged(string value) => OnPropertyChanged(nameof(HasGameText));

    private void OnOwnerChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(MainWindowViewModel.ActiveGame):
                _ = RefreshGitAsync();
                UpdateGame();
                break;
            case nameof(MainWindowViewModel.GameRunText):
            case nameof(MainWindowViewModel.IsGameRunning):
            case nameof(MainWindowViewModel.IsGameBuilding):
                UpdateGame();
                break;
            case nameof(MainWindowViewModel.Conv):
                WatchConversation();
                break;
            case nameof(MainWindowViewModel.ActiveDocument):
                UpdateDocument();
                WatchConversation();
                break;
        }
    }

    private void UpdateGame()
    {
        IsGameRunning = _owner.IsGameRunning;
        IsGameBuilding = _owner.IsGameBuilding;
        GameText = _owner.HasGame
            ? (_owner.IsGameBuilding ? "Compilando o jogo…" : _owner.IsGameRunning ? "Jogo aberto" : _owner.GameRunText)
            : "";
    }

    private void UpdateDocument() => DocumentText = _owner.ActiveDocument?.Title ?? "";

    private void WatchConversation()
    {
        var conv = _owner.Conv;
        if (conv == _watchedConv) return;
        if (_watchedConv is not null) _watchedConv.PropertyChanged -= OnConvChanged;
        _watchedConv = conv;
        if (conv is not null) conv.PropertyChanged += OnConvChanged;
        UpdateClaude();
    }

    private void OnConvChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(ProjectViewModel.IsBusy)) UpdateClaude();
    }

    private void UpdateClaude()
    {
        IsClaudeBusy = _watchedConv?.IsBusy == true;
        ClaudeText = IsClaudeBusy ? "Claude trabalhando…" : "Pronto";
    }

    private void OnUsageChanged(object? sender, NotifyCollectionChangedEventArgs? e)
    {
        var row = _owner.Usage.Rows.FirstOrDefault();
        UsageText = row is null ? "" : $"{row.Label} {row.PercentText}";
        IsUsageHigh = row?.IsHigh == true;
    }
}
