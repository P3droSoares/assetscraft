using System.Collections.ObjectModel;
using System.ComponentModel;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using AssetsCraft.Core.Git;

namespace AssetsCraft.Desktop.ViewModels;

/// <summary>
/// Row of the "Alterações do Git" tree: a folder (compact relative path, like Visual Studio) or a changed file.
/// </summary>
public sealed partial class GitChangeNode : ObservableObject
{
    public GitChangeNode(string name, string folder, GitChange? change, bool staged, string fullPath)
    {
        Name = name;
        Folder = folder;
        Change = change;
        Staged = staged;
        FullPath = fullPath;
    }

    public string Name { get; }
    /// <summary>Relative folder, shown gray after the file name (empty for folder rows).</summary>
    public string Folder { get; }
    public GitChange? Change { get; }
    public bool Staged { get; }
    public string FullPath { get; }
    public bool IsFolder => Change is null;
    public bool IsFile => Change is not null;
    public ObservableCollection<GitChangeNode> Children { get; } = [];
    [ObservableProperty] private bool _isExpanded = true;

    /// <summary>Letter at the right, like Visual Studio: M, A, D, R, U (untracked), ! (conflict).</summary>
    public string Letter => Change is null ? ""
        : Staged ? (Change.Index == '?' ? "A" : Change.Index.ToString())
        : Change.Letter == 'U' ? "A" : Change.Letter.ToString();

    public bool IsModified => Letter == "M";
    public bool IsAdded => Letter is "A" or "U" or "C";
    public bool IsDeleted => Letter == "D";
    public bool IsRenamed => Letter == "R";
    public bool IsConflict => Letter == "!";

    public string Tip => Change is null ? Name
        : $"{Change.Path}{(Change.OriginalPath is { } o ? $" (era {o})" : "")} · {LetterName}";

    private string LetterName => Letter switch
    {
        "M" => "modificado",
        "A" => Change!.Untracked ? "novo (não rastreado)" : "adicionado",
        "D" => "excluído",
        "R" => "renomeado",
        "!" => "conflito",
        _ => Letter,
    };

    public IEnumerable<GitChange> AllChanges() =>
        Change is not null ? [Change] : Children.SelectMany(c => c.AllChanges());

    public string IconData => IsFolder
        ? "M1,3 h5 l2,2 h7 v9 h-14 z"
        : System.IO.Path.GetExtension(Name).ToLowerInvariant() switch
        {
            ".cs" => "M3,1 h7 l3,3 v11 h-10 z M5,9 h6 M5,12 h4",
            ".png" or ".jpg" or ".jpeg" or ".gif" or ".bmp" => "M2,2 h12 v12 h-12 z M2,11 l4,-4 l3,3 l2,-2 l3,3",
            ".json" or ".csproj" or ".xml" or ".mgcb" => "M5,2 c-2,0 -2,1 -2,3 c0,2 -1,3 -2,3 c1,0 2,1 2,3 c0,2 0,3 2,3 M11,2 c2,0 2,1 2,3 c0,2 1,3 2,3 c-1,0 -2,1 -2,3 c0,2 0,3 -2,3",
            _ => "M3,1 h7 l3,3 v11 h-10 z",
        };
}

/// <summary>
/// "Alterações do Git" tool window, like Visual Studio 2026: branch picker, Buscar / Efetuar Pull / Enviar por Push /
/// Sincronizar, commit message, Confirmar Tudo (or Confirmar Preparados) with push/sync variants, Alterar (amend),
/// and the staged / unstaged trees with Preparar, Cancelar Preparo and Desfazer. Refreshes every 5 s while visible.
/// Nothing is committed or pushed unless the user clicks it.
/// </summary>
public sealed partial class GitChangesViewModel : ObservableObject
{
    private readonly MainWindowViewModel _owner;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(5) };
    private readonly Dictionary<string, bool> _expanded = [];
    private GitService? _git;
    private string? _folder;
    private string? _root;
    private string _signature = "";
    private bool _refreshing;
    private bool _active;

    public GitChangesViewModel(MainWindowViewModel owner)
    {
        _owner = owner;
        _timer.Tick += async (_, _) => await RefreshAsync();
        owner.PropertyChanged += OnOwnerChanged;
    }

    // ------------------------------------------------------------------ state

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsNotRepo))]
    private bool _isRepo;

    public bool IsNotRepo => !IsRepo;

    [ObservableProperty] private bool _isLoaded;
    [ObservableProperty] private string _branch = "";
    [ObservableProperty] private string _repoName = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SyncText), nameof(HasSyncInfo))]
    private int _ahead;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SyncText), nameof(HasSyncInfo))]
    private int _behind;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SyncText), nameof(HasSyncInfo))]
    private bool _hasUpstream;

    public bool HasSyncInfo => !HasUpstream || Ahead > 0 || Behind > 0;
    public string SyncText => !HasUpstream ? "Branch local: Enviar por Push publica em origin"
        : $"↑ {Ahead} de saída / ↓ {Behind} de entrada";

    public ObservableCollection<GitChangeNode> StagedNodes { get; } = [];
    public ObservableCollection<GitChangeNode> ChangeNodes { get; } = [];
    public ObservableCollection<string> Branches { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasStaged), nameof(StagedHeader), nameof(CommitLabel), nameof(CommitTip))]
    [NotifyCanExecuteChangedFor(nameof(CommitCommand), nameof(CommitAndPushCommand), nameof(CommitAndSyncCommand))]
    private int _stagedCount;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasChanges), nameof(ChangesHeader))]
    [NotifyCanExecuteChangedFor(nameof(CommitCommand), nameof(CommitAndPushCommand), nameof(CommitAndSyncCommand))]
    private int _changesCount;

    public bool HasStaged => StagedCount > 0;
    public bool HasChanges => ChangesCount > 0;
    public bool HasNothing => StagedCount == 0 && ChangesCount == 0;
    public string StagedHeader => $"Alterações Preparadas ({StagedCount})";
    public string ChangesHeader => $"Alterações ({ChangesCount})";

    /// <summary>"Confirmar Tudo", or "Confirmar Preparados" once something is staged (Visual Studio).</summary>
    public string CommitLabel => HasStaged ? "Confirmar Preparados" : "Confirmar Tudo";
    public string CommitTip => HasStaged ? "Commit só do que está em Alterações Preparadas" : "Commit de todas as alterações";
    public string CommitAndPushLabel => HasStaged ? "Confirmar Preparados e Enviar por Push" : "Confirmar Tudo e Enviar por Push";
    public string CommitAndSyncLabel => HasStaged ? "Confirmar Preparados e Sincronizar" : "Confirmar Tudo e Sincronizar";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CommitCommand), nameof(CommitAndPushCommand), nameof(CommitAndSyncCommand))]
    private string _message = "";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CommitCommand), nameof(CommitAndPushCommand), nameof(CommitAndSyncCommand))]
    private bool _amend;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CommitCommand), nameof(CommitAndPushCommand), nameof(CommitAndSyncCommand))]
    private bool _isBusy;

    [ObservableProperty] private string? _result;
    [ObservableProperty] private bool _resultIsError;
    [ObservableProperty] private int _stashCount;

    /// <summary>Set by the view: copies text to the clipboard.</summary>
    public Func<string, Task>? SetClipboard { get; set; }
    /// <summary>Set by the view: asks a name (Novo Branch…).</summary>
    public Func<string, string, string, Task<string?>>? AskText { get; set; }

    partial void OnStagedCountChanged(int value) => NotifyCommitLabels();
    partial void OnChangesCountChanged(int value) => OnPropertyChanged(nameof(HasNothing));

    private void NotifyCommitLabels()
    {
        OnPropertyChanged(nameof(CommitAndPushLabel));
        OnPropertyChanged(nameof(CommitAndSyncLabel));
        OnPropertyChanged(nameof(HasNothing));
    }

    async partial void OnAmendChanged(bool value)
    {
        // Visual Studio fills the box with the last message when "Alterar" is ticked
        if (value && string.IsNullOrWhiteSpace(Message) && Git is { } git) Message = await git.LastMessageAsync();
    }

    // ------------------------------------------------------------------ refresh

    private GitService? Git
    {
        get
        {
            var folder = _owner.ActiveGame?.Path;
            if (folder != _folder)
            {
                _folder = folder;
                _git = folder is null ? null : new GitService(folder);
                _root = null;
                _signature = "";
            }
            return _git;
        }
    }

    /// <summary>The view tells when the pane is visible: refresh every 5 s only then.</summary>
    public void SetActive(bool active)
    {
        _active = active;
        if (active)
        {
            _timer.Start();
            _ = RefreshAsync();
        }
        else _timer.Stop();
    }

    private void OnOwnerChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainWindowViewModel.ActiveGame) && _active)
        {
            Message = "";
            Amend = false;
            _ = RefreshAsync();
        }
    }

    [RelayCommand]
    public async Task RefreshAsync()
    {
        if (_refreshing) return;
        _refreshing = true;
        try
        {
            if (Git is not { } git || await git.RootAsync() is not { } root)
            {
                IsRepo = false;
                IsLoaded = true;
                StagedNodes.Clear();
                ChangeNodes.Clear();
                StagedCount = ChangesCount = 0;
                return;
            }
            _root = root;
            var st = await git.GetStatusAsync();
            if (st is null) return;
            IsRepo = true;
            IsLoaded = true;
            RepoName = Path.GetFileName(root.TrimEnd('/', '\\'));
            Branch = st.Detached ? "(HEAD destacado)" : st.Branch ?? "";
            Ahead = st.Ahead;
            Behind = st.Behind;
            HasUpstream = st.Upstream is not null;

            var staged = st.Changes.Where(c => c.IsStaged).ToList();
            var unstaged = st.Changes.Where(c => c.Untracked || c.WorkTree != '.' || c.IsConflict).ToList();
            var sig = string.Join("\n", st.Changes.Select(c => $"{c.Index}{c.WorkTree}{c.Path}"));
            if (sig != _signature)
            {
                _signature = sig;
                Rebuild(StagedNodes, staged, true, root);
                Rebuild(ChangeNodes, unstaged, false, root);
            }
            StagedCount = staged.Count;
            ChangesCount = unstaged.Count;

            var (branches, _) = await git.BranchesAsync();
            if (!branches.SequenceEqual(Branches))
            {
                Branches.Clear();
                foreach (var b in branches) Branches.Add(b);
            }
            StashCount = await git.StashCountAsync();
        }
        finally
        {
            _refreshing = false;
        }
    }

    /// <summary>Groups by folder (one compact node per folder path, like Visual Studio), keeping what was collapsed.</summary>
    private void Rebuild(ObservableCollection<GitChangeNode> target, List<GitChange> changes, bool staged, string root)
    {
        target.Clear();
        foreach (var group in changes
                     .GroupBy(c => Path.GetDirectoryName(c.Path.Replace('\\', '/'))?.Replace('\\', '/') ?? "")
                     .OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase))
        {
            var files = group.OrderBy(c => Path.GetFileName(c.Path), StringComparer.OrdinalIgnoreCase)
                .Select(c => new GitChangeNode(Path.GetFileName(c.Path), group.Key, c, staged, Path.Combine(root, c.Path)));
            if (group.Key.Length == 0)
            {
                foreach (var f in files) target.Add(f);
                continue;
            }
            var key = (staged ? "i:" : "w:") + group.Key;
            var folder = new GitChangeNode(group.Key, "", null, staged, Path.Combine(root, group.Key))
            {
                IsExpanded = !_expanded.TryGetValue(key, out var open) || open,
            };
            folder.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(GitChangeNode.IsExpanded)) _expanded[key] = folder.IsExpanded;
            };
            foreach (var f in files) folder.Children.Add(f);
            target.Add(folder);
        }
    }

    // ------------------------------------------------------------------ actions

    private void Report(string action, GitResult r)
    {
        ResultIsError = !r.Ok;
        Result = r.Ok ? $"{action}: concluído" : $"{action}: {r.Message}";
    }

    private async Task<GitResult?> RunAsync(string action, Func<GitService, Task<GitResult>> run)
    {
        if (Git is not { } git || IsBusy) return null;
        IsBusy = true;
        ResultIsError = false;
        Result = action + "…";
        try
        {
            var r = await run(git);
            Report(action, r);
            return r;
        }
        finally
        {
            IsBusy = false;
            _signature = "";
            await RefreshAsync();
            _ = _owner.StatusBar.RefreshGitAsync();
        }
    }

    [RelayCommand]
    private Task Fetch() => RunAsync("Buscar", g => g.FetchAsync());

    [RelayCommand]
    private Task Pull() => RunAsync("Efetuar Pull", g => g.PullAsync());

    [RelayCommand]
    private Task Push() => RunAsync("Enviar por Push", g => g.PushAsync());

    [RelayCommand]
    private Task Sync() => RunAsync("Sincronizar", g => g.SyncAsync());

    private bool CanCommit() => !IsBusy && (StagedCount + ChangesCount > 0 || Amend) && (Amend || !string.IsNullOrWhiteSpace(Message));

    [RelayCommand(CanExecute = nameof(CanCommit))]
    private Task Commit() => DoCommitAsync(null);

    [RelayCommand(CanExecute = nameof(CanCommit))]
    private Task CommitAndPush() => DoCommitAsync("push");

    [RelayCommand(CanExecute = nameof(CanCommit))]
    private Task CommitAndSync() => DoCommitAsync("sync");

    private async Task DoCommitAsync(string? then)
    {
        var all = !HasStaged;
        var msg = Message.Trim();
        var amend = Amend;
        var r = await RunAsync(amend ? "Alterar commit" : all ? "Confirmar Tudo" : "Confirmar Preparados",
            g => g.CommitIndexAsync(msg, all, amend));
        if (r is not { Ok: true }) return;
        Message = "";
        Amend = false;
        if (then == "push") await RunAsync("Enviar por Push", g => g.PushAsync());
        else if (then == "sync") await RunAsync("Sincronizar", g => g.SyncAsync());
    }

    [RelayCommand]
    private Task Stage(GitChangeNode? node) =>
        node is null ? Task.CompletedTask : RunAsync("Preparar", g => g.StageAsync(node.AllChanges().Select(c => c.Path).ToList()));

    [RelayCommand]
    private Task Unstage(GitChangeNode? node) =>
        node is null ? Task.CompletedTask : RunAsync("Cancelar Preparo", g => g.UnstageAsync(node.AllChanges().Select(c => c.Path).ToList()));

    [RelayCommand]
    private Task StageAll() => RunAsync("Preparar tudo", g => g.StageAsync(["."]));

    [RelayCommand]
    private Task UnstageAll() => RunAsync("Cancelar Preparo de tudo",
        g => g.UnstageAsync(StagedNodes.SelectMany(n => n.AllChanges()).Select(c => c.Path).ToList()));

    [RelayCommand]
    private async Task Undo(GitChangeNode? node)
    {
        if (node is null || _owner.Confirm is null) return;
        var changes = node.AllChanges().ToList();
        if (changes.Count == 0) return;
        var what = changes.Count == 1 ? $"“{changes[0].Path}”" : $"{changes.Count} arquivos de “{node.Name}”";
        if (!await _owner.Confirm("Desfazer Alterações?",
                $"As alterações em {what} serão perdidas (arquivos novos são apagados). Isso não pode ser desfeito.", "Desfazer Alterações"))
            return;
        await RunAsync("Desfazer Alterações", async g =>
        {
            foreach (var c in changes)
            {
                var r = await g.DiscardAsync(c);
                if (!r.Ok) return r;
            }
            return new GitResult(true, "", "");
        });
    }

    [RelayCommand]
    private async Task UndoAll()
    {
        if (ChangeNodes.Count == 0 && StagedNodes.Count == 0 || _owner.Confirm is null) return;
        var all = StagedNodes.Concat(ChangeNodes).SelectMany(n => n.AllChanges()).DistinctBy(c => c.Path).ToList();
        if (!await _owner.Confirm("Desfazer todas as alterações?",
                $"{all.Count} arquivos voltam ao último commit e os arquivos novos são apagados. Isso não pode ser desfeito.", "Desfazer tudo"))
            return;
        await RunAsync("Desfazer tudo", async g =>
        {
            foreach (var c in all)
            {
                var r = await g.DiscardAsync(c);
                if (!r.Ok) return r;
            }
            return new GitResult(true, "", "");
        });
    }

    [RelayCommand]
    private void Open(GitChangeNode? node)
    {
        if (node is { IsFile: true } && File.Exists(node.FullPath)) _owner.OpenFileDocument(node.FullPath);
    }

    /// <summary>Comparar com Não Modificado (double click).</summary>
    [RelayCommand]
    private void Compare(GitChangeNode? node)
    {
        if (node is { IsFile: true }) _owner.OpenDiff(node.FullPath, node.Staged);
    }

    [RelayCommand]
    private void ShowHistory(GitChangeNode? node)
    {
        if (node?.Change is { } c) _owner.OpenGitRepository(c.Path);
        else _owner.OpenGitRepository();
    }

    [RelayCommand]
    private async Task CopyPath(GitChangeNode? node)
    {
        if (node is not null && SetClipboard is not null) await SetClipboard(node.FullPath);
    }

    [RelayCommand]
    private async Task Checkout(string? branch)
    {
        if (branch is null || branch == Branch || Git is not { } git) return;
        var st = await git.GetStatusAsync();
        if (st is { IsClean: false })
        {
            Report("Fazer Check-out", new GitResult(false, "",
                $"Há {st.Changes.Count} alteração(ões) sem commit. Confirme, faça stash ou desfaça antes de trocar para {branch}."));
            return;
        }
        await RunAsync($"Fazer Check-out de {branch}", g => g.CheckoutAsync(branch));
    }

    [RelayCommand]
    private async Task NewBranch()
    {
        if (AskText is null) return;
        var name = (await AskText("Novo Branch", $"Nome do branch (a partir de {Branch}):", ""))?.Trim();
        if (string.IsNullOrEmpty(name)) return;
        await RunAsync($"Novo Branch {name}", g => g.CreateBranchAsync(name, null, checkout: true));
    }

    [RelayCommand]
    private void ManageBranches() => _owner.OpenGitRepository();

    [RelayCommand]
    private Task StashAll() => RunAsync("Stash Tudo", g => g.StashAsync());

    [RelayCommand]
    private Task StashPop() => RunAsync("Aplicar último stash", g => g.StashPopAsync());

    [RelayCommand]
    private void OpenTerminal() => _owner.OpenTerminalCommand.Execute(null);
}
