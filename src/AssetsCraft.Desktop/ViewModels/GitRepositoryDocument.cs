using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using AssetsCraft.Core.Git;

namespace AssetsCraft.Desktop.ViewModels;

/// <summary>Branch of the Branches tree (or a group: Local, Remotos, origin).</summary>
public sealed partial class GitBranchNode : ObservableObject
{
    public GitBranchNode(string label, GitBranchInfo? branch, string? group = null)
    {
        Label = label;
        Branch = branch;
        Group = group;
    }

    public string Label { get; }
    public GitBranchInfo? Branch { get; }
    /// <summary>"local", "remotes" or a remote name for group rows.</summary>
    public string? Group { get; }
    public bool IsGroup => Branch is null;
    public bool IsCurrent => Branch?.IsCurrent == true;
    public bool IsLocal => Branch is { IsRemote: false };
    public bool IsRemote => Branch is { IsRemote: true };
    public string Track => Branch?.Track is { } t ? t.Trim('[', ']').Replace("ahead", "↑").Replace("behind", "↓") : "";
    public ObservableCollection<GitBranchNode> Children { get; } = [];
    [ObservableProperty] private bool _isExpanded = true;
    [ObservableProperty] private bool _isSelected;

    public string IconData => Group switch
    {
        "local" => "M2,3 h12 v8 h-12 z M5,14 h6 M8,11 v3",
        "remotes" => "M8,1 a7,7 0 1 0 0.01,0 M1,8 h14 M8,1 c-3,3 -3,11 0,14 M8,1 c3,3 3,11 0,14",
        not null => "M1,3 h5 l2,2 h7 v9 h-14 z",
        _ => "M4,1 v12 M4,3.5 a2,2 0 1 0 0.01,0 M12,4 a2,2 0 1 0 0.01,0 M12,6 c0,3 -8,2 -8,6",
    };
}

public sealed record GitRefBadge(string Text, string Kind)
{
    public bool IsHead => Kind == "head";
    public bool IsTag => Kind == "tag";
    public bool IsRemote => Kind == "remote";
    public bool IsLocal => Kind == "local";
}

/// <summary>Graph of one history row: lanes (commit hash each lane is waiting for) before and after the commit.</summary>
public sealed record GitGraphRow(string?[] Before, string?[] After, int Lane, IReadOnlyList<string> Parents, string Hash);

public sealed class GitCommitRow
{
    public GitCommitRow(GitLogEntry e, GitGraphRow? graph)
    {
        Entry = e;
        Graph = graph;
        Badges = e.Refs.Select(ToBadge).Where(b => b is not null).Select(b => b!).ToList();
    }

    public GitLogEntry Entry { get; }
    public GitGraphRow? Graph { get; }
    public IReadOnlyList<GitRefBadge> Badges { get; }
    public bool HasBadges => Badges.Count > 0;
    public string Subject => Entry.Subject;
    public string Author => Entry.Author;
    public string When => Entry.When;
    public string ShortHash => Entry.ShortHash;
    public string Tip => $"{Entry.Hash}\n{Entry.Author} · {Entry.Date}\n{Entry.Subject}";

    private static GitRefBadge? ToBadge(string r)
    {
        if (r.StartsWith("HEAD -> ")) return new GitRefBadge(r[8..], "head");
        if (r == "HEAD") return new GitRefBadge("HEAD", "head");
        if (r.StartsWith("tag: ")) return new GitRefBadge(r[5..], "tag");
        if (r.EndsWith("/HEAD")) return null;
        return r.Contains('/') && !r.StartsWith("feat/") && !r.StartsWith("fix/") && r.Split('/')[0] is "origin" or "upstream"
            ? new GitRefBadge(r, "remote") : new GitRefBadge(r, "local");
    }
}

public sealed record GitCommitFileRow(GitCommitFile File)
{
    public string Letter => File.Status.ToString();
    public string Name => Path.GetFileName(File.Path);
    public string Folder => Path.GetDirectoryName(File.Path)?.Replace('\\', '/') ?? "";
    public bool IsModified => File.Status == 'M';
    public bool IsAdded => File.Status is 'A' or 'C';
    public bool IsDeleted => File.Status == 'D';
    public bool IsRenamed => File.Status == 'R';
    public string Tip => File.OldPath is { } o ? $"{o} → {File.Path}" : File.Path;
}

/// <summary>
/// "Repositório Git" tab like Visual Studio 2026: Branches (Local, Remotos) on the left; De Entrada / De Saída and the
/// Histórico Local with a commit graph in the middle; details of the selected commit (message, files → diff) on the right.
/// </summary>
public sealed partial class GitRepositoryDocument : DocumentViewModel
{
    private readonly MainWindowViewModel _owner;
    private readonly GitService _git;
    private readonly string _repo;
    private string? _root;
    private IReadOnlyList<GitBranchInfo> _branches = [];

    public GitRepositoryDocument(MainWindowViewModel owner, string repoPath)
    {
        _owner = owner;
        _repo = repoPath;
        _git = new GitService(repoPath);
        Title = "Repositório Git · " + Path.GetFileName(repoPath.TrimEnd('/', '\\'));
        ToolTip = repoPath;
        _ = LoadAsync();
    }

    public override string Key => "gitrepo:" + _repo;
    public override string IconData => "M4,1 v12 M4,3.5 a2,2 0 1 0 0.01,0 M12,4 a2,2 0 1 0 0.01,0 M12,6 c0,3 -8,2 -8,6";

    public ObservableCollection<GitBranchNode> BranchTree { get; } = [];
    public ObservableCollection<GitCommitRow> Incoming { get; } = [];
    public ObservableCollection<GitCommitRow> Outgoing { get; } = [];
    public ObservableCollection<GitCommitRow> History { get; } = [];
    public ObservableCollection<GitCommitFileRow> CommitFiles { get; } = [];

    /// <summary>Set by the view: asks a name (Novo Branch…).</summary>
    public Func<string, string, string, Task<string?>>? AskText { get; set; }

    [ObservableProperty] private string _branchFilter = "";
    [ObservableProperty] private string _currentBranch = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HistoryTitle))]
    private string? _shownRef;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HistoryTitle), nameof(HasFileFilter))]
    private string? _fileFilter;

    public bool HasFileFilter => FileFilter is not null;
    public string HistoryTitle => FileFilter is { } f ? $"Histórico de {Path.GetFileName(f)}"
        : ShownRef is null || ShownRef == CurrentBranch ? "Histórico Local" : $"Histórico · {ShownRef}";

    public bool HasIncoming => Incoming.Count > 0;
    public bool HasOutgoing => Outgoing.Count > 0;
    public string IncomingHeader => $"De Entrada ({Incoming.Count})";
    public string OutgoingHeader => $"De Saída ({Outgoing.Count})";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCommit))]
    private GitCommitRow? _selectedCommit;

    [ObservableProperty] private GitCommitDetails? _details;
    [ObservableProperty] private GitCommitFileRow? _selectedFile;

    public bool HasCommit => SelectedCommit is not null;

    /// <summary>Width of the graph column: widest row, at most 10 lanes.</summary>
    [ObservableProperty] private double _graphWidth;

    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string? _result;
    [ObservableProperty] private bool _resultIsError;

    partial void OnBranchFilterChanged(string value) => BuildBranchTree();

    async partial void OnSelectedCommitChanged(GitCommitRow? value)
    {
        CommitFiles.Clear();
        Details = null;
        if (value is null) return;
        var d = await _git.ShowCommitAsync(value.Entry.Hash);
        if (SelectedCommit != value || d is null) return;
        Details = d;
        foreach (var f in d.Files) CommitFiles.Add(new GitCommitFileRow(f));
    }

    public void FilterByFile(string? relativePath)
    {
        if (relativePath == FileFilter) return;
        FileFilter = relativePath;
        _ = LoadHistoryAsync();
    }

    [RelayCommand]
    private void ClearFileFilter() => FilterByFile(null);

    // ------------------------------------------------------------------ loading

    [RelayCommand]
    private async Task LoadAsync()
    {
        _root = await _git.RootAsync();
        if (_root is null)
        {
            Result = "Esta pasta não é um repositório Git.";
            ResultIsError = true;
            return;
        }
        _branches = await _git.AllBranchesAsync();
        CurrentBranch = _branches.FirstOrDefault(b => b.IsCurrent)?.Name ?? "";
        BuildBranchTree();

        Incoming.Clear();
        Outgoing.Clear();
        if (_branches.FirstOrDefault(b => b.IsCurrent)?.Upstream is not null)
        {
            foreach (var e in await _git.IncomingAsync()) Incoming.Add(new GitCommitRow(e, null));
            foreach (var e in await _git.OutgoingAsync()) Outgoing.Add(new GitCommitRow(e, null));
        }
        OnPropertyChanged(nameof(HasIncoming));
        OnPropertyChanged(nameof(HasOutgoing));
        OnPropertyChanged(nameof(IncomingHeader));
        OnPropertyChanged(nameof(OutgoingHeader));
        OnPropertyChanged(nameof(HistoryTitle));
        await LoadHistoryAsync();
    }

    private void BuildBranchTree()
    {
        BranchTree.Clear();
        var filter = BranchFilter.Trim();
        bool Match(GitBranchInfo b) => filter.Length == 0 || b.Name.Contains(filter, StringComparison.OrdinalIgnoreCase);

        var local = new GitBranchNode("Local", null, "local");
        foreach (var b in _branches.Where(b => !b.IsRemote && Match(b)).OrderByDescending(b => b.IsCurrent).ThenBy(b => b.Name))
            local.Children.Add(new GitBranchNode(b.Name, b));
        BranchTree.Add(local);

        var remotes = new GitBranchNode("Remotos", null, "remotes");
        foreach (var g in _branches.Where(b => b.IsRemote && Match(b)).GroupBy(b => b.Name.Split('/')[0]))
        {
            var remote = new GitBranchNode(g.Key, null, g.Key);
            foreach (var b in g.OrderBy(b => b.Name)) remote.Children.Add(new GitBranchNode(b.Name[(g.Key.Length + 1)..], b));
            remotes.Children.Add(remote);
        }
        if (remotes.Children.Count > 0) BranchTree.Add(remotes);
    }

    private async Task LoadHistoryAsync()
    {
        var rev = ShownRef ?? "HEAD";
        var log = await _git.LogGraphAsync(rev, 300, FileFilter);
        History.Clear();
        // the graph only makes sense for the whole history (not for one file's commits)
        var graph = FileFilter is null ? BuildGraph(log) : null;
        GraphWidth = graph is null ? 0
            : Math.Min(Math.Max(graph.Count == 0 ? 1 : graph.Max(g => Math.Max(g.Before.Length, g.After.Length)), 1), 10) * 12 + 4;
        for (var i = 0; i < log.Count; i++) History.Add(new GitCommitRow(log[i], graph?[i]));
        SelectedCommit = History.FirstOrDefault();
    }

    /// <summary>Lane assignment: each lane waits for a commit hash; a commit takes the lane waiting for it, its first parent continues there.</summary>
    private static List<GitGraphRow> BuildGraph(IReadOnlyList<GitLogEntry> log)
    {
        var rows = new List<GitGraphRow>(log.Count);
        var lanes = new List<string?>();
        foreach (var c in log)
        {
            var before = lanes.ToArray();
            var lane = lanes.IndexOf(c.Hash);
            if (lane < 0)
            {
                lane = lanes.IndexOf(null);
                if (lane < 0)
                {
                    lanes.Add(null);
                    lane = lanes.Count - 1;
                }
            }
            // other lanes waiting for this same commit end here (branches merging into it)
            for (var i = 0; i < lanes.Count; i++)
                if (i != lane && lanes[i] == c.Hash) lanes[i] = null;
            lanes[lane] = c.Parents.Count > 0 ? c.Parents[0] : null;
            foreach (var p in c.Parents.Skip(1))
            {
                if (lanes.Contains(p)) continue;
                var free = lanes.IndexOf(null);
                if (free < 0)
                {
                    lanes.Add(p);
                }
                else lanes[free] = p;
            }
            while (lanes.Count > 0 && lanes[^1] is null) lanes.RemoveAt(lanes.Count - 1);
            var padded = before.Length < lanes.Count ? before.Concat(new string?[lanes.Count - before.Length]).ToArray() : before;
            rows.Add(new GitGraphRow(padded, lanes.ToArray(), lane, c.Parents, c.Hash));
        }
        return rows;
    }

    // ------------------------------------------------------------------ actions

    private async Task RunAsync(string action, Func<GitService, Task<GitResult>> run)
    {
        if (IsBusy) return;
        IsBusy = true;
        ResultIsError = false;
        Result = action + "…";
        try
        {
            var r = await run(_git);
            ResultIsError = !r.Ok;
            Result = r.Ok ? $"{action}: concluído" : $"{action}: {r.Message}";
        }
        finally
        {
            IsBusy = false;
            await LoadAsync();
            _ = _owner.StatusBar.RefreshGitAsync();
        }
    }

    [RelayCommand]
    private void ShowBranch(GitBranchNode? node)
    {
        if (node?.Branch is not { } b) return;
        ShownRef = b.IsCurrent ? null : b.Name;
        _ = LoadHistoryAsync();
    }

    [RelayCommand]
    private Task Fetch() => RunAsync("Buscar", g => g.FetchAsync());

    [RelayCommand]
    private Task Pull() => RunAsync("Efetuar Pull", g => g.PullAsync());

    [RelayCommand]
    private Task Push() => RunAsync("Enviar por Push", g => g.PushAsync());

    [RelayCommand]
    private async Task Checkout(GitBranchNode? node)
    {
        if (node?.Branch is not { } b || b.IsCurrent) return;
        var st = await _git.GetStatusAsync();
        if (st is { IsClean: false })
        {
            ResultIsError = true;
            Result = $"Há {st.Changes.Count} alteração(ões) sem commit: confirme ou faça stash antes de trocar de branch.";
            return;
        }
        if (b.IsRemote)
        {
            var local = b.Name[(b.Name.IndexOf('/') + 1)..];
            if (_branches.Any(x => !x.IsRemote && x.Name == local)) await RunAsync($"Fazer Check-out de {local}", g => g.CheckoutAsync(local));
            else await RunAsync($"Fazer Check-out de {b.Name}", g => g.CheckoutRemoteAsync(b.Name));
        }
        else await RunAsync($"Fazer Check-out de {b.Name}", g => g.CheckoutAsync(b.Name));
        ShownRef = null;
    }

    [RelayCommand]
    private async Task NewBranchFrom(GitBranchNode? node)
    {
        if (AskText is null) return;
        var from = node?.Branch?.Name ?? CurrentBranch;
        var name = (await AskText("Novo Branch", $"Nome do branch (a partir de {from}):", ""))?.Trim();
        if (string.IsNullOrEmpty(name)) return;
        var st = await _git.GetStatusAsync();
        var checkout = st is null || st.IsClean;
        await RunAsync($"Novo Branch {name}", g => g.CreateBranchAsync(name, from, checkout));
    }

    [RelayCommand]
    private async Task MergeInto(GitBranchNode? node)
    {
        if (node?.Branch is not { } b || b.IsCurrent || _owner.Confirm is null) return;
        if (!await _owner.Confirm($"Mesclar {b.Name} em {CurrentBranch}?",
                $"Os commits de {b.Name} entram em {CurrentBranch} (git merge). Se houver conflito, resolva nos arquivos e confirme.", "Mesclar"))
            return;
        await RunAsync($"Mesclar {b.Name} em {CurrentBranch}", g => g.MergeAsync(b.Name));
    }

    [RelayCommand]
    private async Task DeleteBranch(GitBranchNode? node)
    {
        if (node?.Branch is not { IsRemote: false, IsCurrent: false } b || _owner.Confirm is null) return;
        if (!await _owner.Confirm($"Excluir o branch {b.Name}?",
                "Só o branch local é excluído, e só se já estiver mesclado (git branch -d). O remoto não muda.", "Excluir"))
            return;
        await RunAsync($"Excluir {b.Name}", g => g.DeleteBranchAsync(b.Name));
    }

    [RelayCommand]
    private void OpenCommitFile(GitCommitFileRow? file)
    {
        file ??= SelectedFile;
        if (file is null || SelectedCommit is not { } c || _root is null) return;
        _owner.OpenCommitFileDiff(_root, c.Entry.Hash, file.File.Path, c.Entry.Parents.FirstOrDefault(), file.File.OldPath);
    }

    [RelayCommand]
    private void SelectCommit(GitCommitRow? row)
    {
        if (row is not null) SelectedCommit = row;
    }
}
