using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using AssetsCraft.Core.Git;
using AssetsCraft.Core.Projects;

namespace AssetsCraft.Desktop.ViewModels;

/// <summary>One changed file in the Alterações list, with its "include in the commit" checkbox.</summary>
public sealed partial class DevChangeItem(GitChange change) : ObservableObject
{
    public GitChange Change { get; private set; } = change;
    [ObservableProperty] private bool _isChecked = true;

    public string Path => Change.Path;
    public string FileName => System.IO.Path.GetFileName(Change.Path);
    public string Folder => System.IO.Path.GetDirectoryName(Change.Path)?.Replace('\\', '/') ?? "";
    public string Letter => Change.Letter.ToString();
    /// <summary>"added", "deleted", "modified", "untracked", "conflict" — for the letter color.</summary>
    public string Kind => Change.IsConflict ? "conflict" : Change.Untracked ? "untracked"
        : Change.Letter switch { 'A' => "added", 'D' => "deleted", 'R' => "renamed", _ => "modified" };
    public bool IsAdded => Kind is "added" or "untracked";
    public bool IsDeleted => Kind is "deleted" or "conflict";
    public bool IsModified => !IsAdded && !IsDeleted;
    public string Tip => Change.Path + (Change.IsStaged ? " (já no stage)" : "") + (Change.OriginalPath is { } o ? $" ← {o}" : "");

    public void Update(GitChange c)
    {
        Change = c;
        OnPropertyChanged(string.Empty);
    }
}

/// <summary>One line of the diff viewer.</summary>
public sealed record DiffLine(string Text, string Kind)
{
    public bool IsAdd => Kind == "add";
    public bool IsDel => Kind == "del";
    public bool IsHunk => Kind == "hunk";
    public bool IsMeta => Kind == "meta";
}

/// <summary>An error/warning parsed from the build output (click opens the file).</summary>
public sealed record BuildIssue(string File, int Line, int Column, string Code, string Message, bool IsError)
{
    public string Location => $"{System.IO.Path.GetFileName(File)}({Line},{Column})";
    public string Severity => IsError ? "erro" : "aviso";
}

/// <summary>
/// Desenvolvimento tab: development of the linked game. Build with streamed output and parsed errors, run/stop the
/// game, git changes with diff, commit / commit and push, pull/fetch, branches, history and the code conversations.
/// </summary>
public sealed partial class DevToolsDocument : DocumentViewModel
{
    private static readonly Regex IssueRegex = new(
        @"^\s*(?<file>[^\s(][^(]*?)\((?<line>\d+),(?<col>\d+)(?:,\d+,\d+)?\)\s*:\s*(?<sev>error|warning)\s+(?<code>[A-Z]+\d+)\s*:\s*(?<msg>.*?)(?:\s+\[[^\]]+\])?\s*$",
        RegexOptions.Compiled);

    private const int MaxDiffLines = 5000;

    private readonly MainWindowViewModel _owner;
    private readonly GitService _git;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(5) };
    private Process? _build;
    private bool _refreshing;

    public DevToolsDocument(MainWindowViewModel owner, GameProject game)
    {
        _owner = owner;
        Game = game;
        _git = new GitService(game.Path);
        Title = "Desenvolvimento · " + game.Name;
        ToolTip = "Ferramentas de desenvolvimento de " + game.Path;
        _timer.Tick += async (_, _) =>
        {
            if (IsActive) await RefreshAsync();
        };
        _timer.Start();
        PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(IsActive) && IsActive) _ = RefreshAsync();
        };
        _ = RefreshAsync();
    }

    public GameProject Game { get; }
    public MainWindowViewModel Owner => _owner;
    public override string Key => "devtools:" + Game.Id;
    public override string IconData => "M5,4 l-4,4 l4,4 M11,4 l4,4 l-4,4 M9,2 l-2,12";

    /// <summary>Wired by the window: opens a file of the game in a tab (build errors).</summary>
    public Action<string>? OpenFile { get; set; }
    /// <summary>Wired by the window: the Desenvolvimento conversations of this game.</summary>
    public Func<IEnumerable<AssetItem>>? DevConversations { get; set; }
    public Action<AssetItem>? OpenConversation { get; set; }
    public Action? NewConversation { get; set; }

    // ------------------------------------------------------------------ state

    [ObservableProperty] private bool _isRepo = true;
    [ObservableProperty] private string _branch = "";
    [ObservableProperty] private string _syncText = "";
    [ObservableProperty] private string? _message;
    [ObservableProperty] private bool _messageIsError;
    [ObservableProperty] private bool _isGitBusy;

    public ObservableCollection<DevChangeItem> Changes { get; } = [];
    public ObservableCollection<string> Branches { get; } = [];
    public ObservableCollection<GitCommit> History { get; } = [];
    public ObservableCollection<AssetItem> Conversations { get; } = [];

    [ObservableProperty] private string? _selectedBranch;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DiffTitle))]
    private DevChangeItem? _selectedChange;

    public ObservableCollection<DiffLine> DiffLines { get; } = [];
    [ObservableProperty] private string _diffNote = "Clique num arquivo para ver o que mudou.";
    public string DiffTitle => SelectedChange?.Path ?? "Diferenças";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CommitCommand), nameof(CommitAndPushCommand))]
    private string _commitMessage = "";

    [ObservableProperty] private int _bottomTabIndex;

    public bool HasChanges => Changes.Count > 0;
    public string ChangesHeader => Changes.Count == 0 ? "Alterações" : $"Alterações ({Changes.Count})";
    public bool AllChecked
    {
        get => Changes.Count > 0 && Changes.All(c => c.IsChecked);
        set
        {
            foreach (var c in Changes) c.IsChecked = value;
        }
    }

    // ------------------------------------------------------------------ refresh

    [RelayCommand]
    public async Task RefreshAsync()
    {
        if (_refreshing) return;
        _refreshing = true;
        try
        {
            IsRepo = await _git.IsRepoAsync();
            _repoRoot = await _git.GetRootAsync();
            RefreshConversations();
            if (!IsRepo)
            {
                Changes.Clear();
                NotifyChanges();
                return;
            }
            var st = await _git.GetStatusAsync();
            if (st is not null)
            {
                Branch = st.Detached ? "(HEAD destacado)" : st.Branch ?? "";
                SyncText = st.Upstream is null ? "sem upstream" : $"↑{st.Ahead} ↓{st.Behind} · {st.Upstream}";
                MergeChanges(st.Changes);
            }
            var (branches, current) = await _git.BranchesAsync();
            if (!branches.SequenceEqual(Branches))
            {
                Branches.Clear();
                foreach (var b in branches) Branches.Add(b);
            }
            _syncingBranch = true;
            SelectedBranch = current;
            _syncingBranch = false;
            var log = await _git.LogAsync(60);
            if (History.Count == 0 || log.Count == 0 || History[0].Hash != log[0].Hash || History.Count != log.Count)
            {
                History.Clear();
                foreach (var c in log) History.Add(c);
            }
        }
        finally
        {
            _refreshing = false;
        }
    }

    private void MergeChanges(IReadOnlyList<GitChange> changes)
    {
        var byPath = changes.ToDictionary(c => c.Path);
        foreach (var item in Changes.ToList())
        {
            if (!byPath.TryGetValue(item.Path, out var c)) Changes.Remove(item);
            else if (c != item.Change) item.Update(c);
        }
        var known = Changes.Select(c => c.Path).ToHashSet();
        foreach (var c in changes.Where(c => !known.Contains(c.Path)).OrderBy(c => c.Path))
        {
            var item = new DevChangeItem(c);
            item.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(DevChangeItem.IsChecked))
                {
                    OnPropertyChanged(nameof(AllChecked));
                    CommitCommand.NotifyCanExecuteChanged();
                    CommitAndPushCommand.NotifyCanExecuteChanged();
                }
            };
            Changes.Add(item);
        }
        if (SelectedChange is not null && !Changes.Contains(SelectedChange)) SelectedChange = null;
        else if (SelectedChange is not null) _ = LoadDiffAsync(SelectedChange);
        NotifyChanges();
    }

    private void NotifyChanges()
    {
        OnPropertyChanged(nameof(HasChanges));
        OnPropertyChanged(nameof(ChangesHeader));
        OnPropertyChanged(nameof(AllChecked));
        CommitCommand.NotifyCanExecuteChanged();
        CommitAndPushCommand.NotifyCanExecuteChanged();
    }

    private void RefreshConversations()
    {
        var list = DevConversations?.Invoke().ToList() ?? [];
        if (list.SequenceEqual(Conversations)) return;
        var keep = ActiveConversation;
        Conversations.Clear();
        foreach (var a in list) Conversations.Add(a);
        ActiveConversation = keep is not null && list.Contains(keep) ? keep : list.FirstOrDefault();
    }

    partial void OnSelectedChangeChanged(DevChangeItem? value)
    {
        if (value is null)
        {
            DiffLines.Clear();
            DiffNote = "Clique num arquivo para ver o que mudou.";
            return;
        }
        _ = LoadDiffAsync(value);
    }

    private string? _diffShown;

    private async Task LoadDiffAsync(DevChangeItem item)
    {
        var text = await _git.DiffAsync(item.Path);
        if (SelectedChange != item) return;
        if (text == _diffShown && DiffLines.Count > 0) return;
        _diffShown = text;
        DiffLines.Clear();
        var lines = text.Split('\n');
        foreach (var l in lines.Take(MaxDiffLines))
        {
            var kind = l.StartsWith("+++") || l.StartsWith("---") || l.StartsWith("diff ") || l.StartsWith("index ") || l.StartsWith("new file") || l.StartsWith("deleted file")
                ? "meta"
                : l.StartsWith('+') ? "add" : l.StartsWith('-') ? "del" : l.StartsWith("@@") ? "hunk" : "ctx";
            DiffLines.Add(new DiffLine(l.TrimEnd('\r'), kind));
        }
        DiffNote = text.Length == 0 ? "Sem diferenças de texto (binário ou só permissão)."
            : lines.Length > MaxDiffLines ? $"Mostrando {MaxDiffLines} de {lines.Length} linhas." : "";
    }

    // ------------------------------------------------------------------ git actions

    private void Report(string action, GitResult r)
    {
        MessageIsError = !r.Ok;
        Message = r.Ok ? $"{action}: ok" : $"{action}: {r.Message}";
        _owner.StatusBar.Report(action, r);
    }

    private async Task<GitResult?> RunGitAsync(string action, Func<Task<GitResult>> run)
    {
        if (IsGitBusy) return null;
        IsGitBusy = true;
        MessageIsError = false;
        Message = action + "…";
        try
        {
            var r = await run();
            Report(action, r);
            await RefreshAsync();
            return r;
        }
        finally
        {
            IsGitBusy = false;
        }
    }

    private bool CanCommit() => !string.IsNullOrWhiteSpace(CommitMessage) && Changes.Any(c => c.IsChecked);

    [RelayCommand(CanExecute = nameof(CanCommit))]
    private async Task Commit() => await DoCommitAsync(push: false);

    [RelayCommand(CanExecute = nameof(CanCommit))]
    private async Task CommitAndPush() => await DoCommitAsync(push: true);

    private async Task DoCommitAsync(bool push)
    {
        var paths = Changes.Where(c => c.IsChecked).Select(c => c.Path).ToList();
        // a rename needs its old path too, or the deletion stays out of the commit
        paths.AddRange(Changes.Where(c => c.IsChecked && c.Change.OriginalPath is not null).Select(c => c.Change.OriginalPath!));
        var r = await RunGitAsync("Commit", () => _git.CommitAsync(CommitMessage.Trim(), paths));
        if (r is not { Ok: true }) return;
        CommitMessage = "";
        if (push) await RunGitAsync("Push", _git.PushAsync);
    }

    [RelayCommand]
    private Task Push() => RunGitAsync("Push", _git.PushAsync);

    [RelayCommand]
    private Task Pull() => RunGitAsync("Pull", _git.PullAsync);

    [RelayCommand]
    private Task Fetch() => RunGitAsync("Fetch", _git.FetchAsync);

    [RelayCommand]
    private async Task Discard(DevChangeItem? item)
    {
        item ??= SelectedChange;
        if (item is null || _owner.Confirm is null) return;
        var what = item.Change.Untracked || item.Change.Index == 'A' ? "O arquivo novo será apagado." : "O arquivo volta a ser como está no último commit.";
        if (!await _owner.Confirm($"Descartar alterações de “{item.FileName}”?",
                $"{item.Path}\n\n{what} Isso não pode ser desfeito.", "Descartar")) return;
        await RunGitAsync("Descartar", () => _git.DiscardAsync(item.Change));
    }

    [RelayCommand]
    private void OpenChangedFile(DevChangeItem? item)
    {
        item ??= SelectedChange;
        if (item is null) return;
        var full = System.IO.Path.Combine(_repoRoot ?? Game.Path, item.Path);
        if (File.Exists(full)) OpenFile?.Invoke(full);
    }

    private string? _repoRoot;
    private bool _syncingBranch;

    partial void OnSelectedBranchChanged(string? oldValue, string? newValue)
    {
        if (_syncingBranch || newValue is null || newValue == Branch) return;
        _ = SwitchBranchAsync(oldValue, newValue);
    }

    private async Task SwitchBranchAsync(string? previous, string branch)
    {
        var st = await _git.GetStatusAsync();
        if (st is { IsClean: false })
        {
            MessageIsError = true;
            Message = $"Faça commit (ou descarte) das {st.Changes.Count} alterações antes de trocar para {branch}.";
            _syncingBranch = true;
            SelectedBranch = previous;
            _syncingBranch = false;
            return;
        }
        await RunGitAsync($"Trocar para {branch}", () => _git.CheckoutAsync(branch));
    }

    // ------------------------------------------------------------------ build

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(BuildCommand), nameof(CancelBuildCommand))]
    private bool _isBuilding;

    [ObservableProperty] private string _buildOutput = "";
    [ObservableProperty] private string _buildSummary = "Compile para conferir erros.";
    [ObservableProperty] private bool _buildFailed;
    public ObservableCollection<BuildIssue> BuildIssues { get; } = [];
    public bool HasBuildIssues => BuildIssues.Count > 0;

    private bool CanBuild() => !IsBuilding;

    [RelayCommand(CanExecute = nameof(CanBuild))]
    private async Task Build()
    {
        var dotnet = GameRunner.FindDotnet() ?? "dotnet";
        var project = GameRunner.FindProject(Game);
        IsBuilding = true;
        BuildFailed = false;
        BottomTabIndex = 0;
        BuildIssues.Clear();
        OnPropertyChanged(nameof(HasBuildIssues));
        BuildSummary = "Compilando…";
        var sb = new StringBuilder();
        var pending = false;
        void Append(string? line)
        {
            if (line is null) return;
            lock (sb) sb.AppendLine(line);
            var m = IssueRegex.Match(line);
            if (m.Success)
            {
                var issue = new BuildIssue(m.Groups["file"].Value.Trim(), int.Parse(m.Groups["line"].Value), int.Parse(m.Groups["col"].Value),
                    m.Groups["code"].Value, m.Groups["msg"].Value, m.Groups["sev"].Value == "error");
                Dispatcher.UIThread.Post(() =>
                {
                    if (BuildIssues.Any(i => i.File == issue.File && i.Line == issue.Line && i.Code == issue.Code)) return;
                    BuildIssues.Add(issue);
                    OnPropertyChanged(nameof(HasBuildIssues));
                });
            }
            if (pending) return;
            pending = true;
            Dispatcher.UIThread.Post(() =>
            {
                pending = false;
                lock (sb) BuildOutput = sb.ToString();
            }, DispatcherPriority.Background);
        }

        var psi = new ProcessStartInfo(dotnet)
        {
            WorkingDirectory = project is null ? Game.Path : System.IO.Path.GetDirectoryName(project)!,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            CreateNoWindow = true,
        };
        psi.ArgumentList.Add("build");
        if (project is not null) psi.ArgumentList.Add(project);
        psi.ArgumentList.Add("-nologo");
        psi.ArgumentList.Add("-clp:NoSummary");
        var sw = Stopwatch.StartNew();
        try
        {
            Append($"> dotnet build {(project is null ? "" : System.IO.Path.GetFileName(project))}");
            using var p = Process.Start(psi) ?? throw new InvalidOperationException("dotnet não iniciou");
            _build = p;
            p.OutputDataReceived += (_, e) => Append(e.Data);
            p.ErrorDataReceived += (_, e) => Append(e.Data);
            p.BeginOutputReadLine();
            p.BeginErrorReadLine();
            await p.WaitForExitAsync();
            var code = p.ExitCode;
            await Task.Delay(50);
            lock (sb) BuildOutput = sb.ToString();
            var errors = BuildIssues.Count(i => i.IsError);
            var warnings = BuildIssues.Count(i => !i.IsError);
            BuildFailed = code != 0;
            BuildSummary = (code == 0 ? "Compilou" : "Falhou") +
                           $" em {sw.Elapsed.TotalSeconds:0.0}s · {errors} erro(s) · {warnings} aviso(s)";
        }
        catch (Exception ex)
        {
            BuildFailed = true;
            BuildSummary = "Não foi possível compilar: " + ex.Message;
        }
        finally
        {
            _build = null;
            IsBuilding = false;
        }
    }

    [RelayCommand(CanExecute = nameof(IsBuilding))]
    private void CancelBuild()
    {
        try
        {
            _build?.Kill(true);
        }
        catch
        {
            // already finished
        }
    }

    [RelayCommand]
    private void OpenIssue(BuildIssue? issue)
    {
        if (issue is null) return;
        var file = System.IO.Path.IsPathRooted(issue.File) ? issue.File : System.IO.Path.Combine(Game.Path, issue.File);
        if (File.Exists(file)) OpenFile?.Invoke(file);
    }

    // ------------------------------------------------------------------ conversations

    [RelayCommand]
    private void OpenDevConversation(AssetItem? item)
    {
        if (item is not null) ActiveConversation = item;
    }

    [RelayCommand]
    private void NewDevConversation() => NewConversation?.Invoke();

    [RelayCommand]
    private void OpenRepoFolder() => ProjectViewModel.OpenWithSystem(Game.Path);

    public override void OnClosed()
    {
        _timer.Stop();
        CancelBuild();
    }

}
