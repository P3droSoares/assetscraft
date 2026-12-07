using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using AssetsCraft.Core.Git;

namespace AssetsCraft.Desktop.ViewModels;

/// <summary>One row of the side-by-side diff: left = original, right = modified (either side may be empty padding).</summary>
public sealed record DiffRow(int? LeftNo, string LeftText, DiffOp? LeftKind, int? RightNo, string RightText, DiffOp? RightKind)
{
    public bool IsChange => LeftKind == DiffOp.Removed || RightKind == DiffOp.Added;
    public bool LeftRemoved => LeftKind == DiffOp.Removed;
    public bool LeftEmpty => LeftKind is null;
    public bool RightAdded => RightKind == DiffOp.Added;
    public bool RightEmpty => RightKind is null;
    public string LeftNoText => LeftNo?.ToString() ?? "";
    public string RightNoText => RightNo?.ToString() ?? "";
}

/// <summary>Row of the inline (unified) diff.</summary>
public sealed record InlineDiffRow(int? OldNo, int? NewNo, string Text, DiffOp Op)
{
    public bool IsAdded => Op == DiffOp.Added;
    public bool IsRemoved => Op == DiffOp.Removed;
    public string Sign => Op == DiffOp.Added ? "+" : Op == DiffOp.Removed ? "−" : "";
    public string OldNoText => OldNo?.ToString() ?? "";
    public string NewNoText => NewNo?.ToString() ?? "";
}

/// <summary>
/// Diff tab like Visual Studio 2026: "arquivo.cs (diff)", side by side (Lado a lado) or inline (Embutido), with line
/// numbers and previous/next change. Working copy: left = HEAD (or the index), right = the file on disk (or the index
/// for staged changes). Commit: left = parent, right = the commit.
/// </summary>
public sealed partial class GitDiffDocument : DocumentViewModel
{
    private readonly MainWindowViewModel _owner;
    private readonly GitService _git;
    private readonly string _root;
    private readonly string _path;
    private readonly string? _oldPath;
    private readonly bool _staged;
    private readonly string? _commit;
    private readonly string? _parent;
    private readonly string _key;
    private List<int> _changeStarts = [];
    private List<int> _inlineChangeStarts = [];
    private int _currentChange = -1;

    /// <summary>Working copy (or staged) diff of a file of the repository.</summary>
    public GitDiffDocument(MainWindowViewModel owner, string repoRoot, string relativePath, bool staged)
    {
        _owner = owner;
        _root = repoRoot;
        _path = relativePath.Replace('\\', '/');
        _staged = staged;
        _git = new GitService(repoRoot);
        _key = "diff:" + Path.Combine(repoRoot, _path) + (staged ? ":i" : "");
        Title = Path.GetFileName(_path) + (staged ? " (preparado)" : " (diff)");
        ToolTip = _path;
        LeftLabel = staged ? "HEAD" : "Não modificado";
        RightLabel = staged ? "Preparado (índice)" : "Cópia de trabalho";
        _ = LoadAsync();
    }

    /// <summary>Diff of a file changed by a commit (parent → commit).</summary>
    public GitDiffDocument(MainWindowViewModel owner, string repoRoot, string commit, string? parent, string relativePath, string? oldPath)
    {
        _owner = owner;
        _root = repoRoot;
        _path = relativePath.Replace('\\', '/');
        _oldPath = oldPath?.Replace('\\', '/');
        _commit = commit;
        _parent = parent;
        _git = new GitService(repoRoot);
        _key = $"diff:{commit}:{_path}";
        var shortHash = commit.Length > 7 ? commit[..7] : commit;
        Title = $"{Path.GetFileName(_path)} ({shortHash})";
        ToolTip = $"{_path} · commit {shortHash}";
        LeftLabel = parent is null ? "(sem pai)" : parent[..Math.Min(7, parent.Length)];
        RightLabel = shortHash;
        _ = LoadAsync();
    }

    public override string Key => _key;
    public override string IconData => "M2,1 h5 v14 h-5 z M9,1 h5 v14 h-5 z M3,5 h3 M10,9 h3";

    public string FilePath => _path;
    public string LeftLabel { get; }
    public string RightLabel { get; }

    public ObservableCollection<DiffRow> Rows { get; } = [];
    public ObservableCollection<InlineDiffRow> InlineRows { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSideBySide))]
    private bool _isInline;

    public bool IsSideBySide => !IsInline;

    [ObservableProperty] private bool _isLoading = true;
    [ObservableProperty] private string? _message;
    [ObservableProperty] private string _summary = "";
    [ObservableProperty] private bool _hasRows;

    /// <summary>Row index to bring into view (side-by-side or inline list, depending on the mode).</summary>
    public event Action<int>? ScrollRequested;

    [RelayCommand]
    private void SetInline(string? on) => IsInline = on == "1";

    partial void OnIsInlineChanged(bool value) => _currentChange = -1;

    [RelayCommand]
    private Task Reload() => LoadAsync();

    [RelayCommand]
    private void NextChange() => StepChange(1);

    [RelayCommand]
    private void PreviousChange() => StepChange(-1);

    [RelayCommand]
    private void OpenFile()
    {
        var full = Path.Combine(_root, _path);
        if (File.Exists(full)) _owner.OpenFileDocument(full);
    }

    private void StepChange(int d)
    {
        var starts = IsInline ? _inlineChangeStarts : _changeStarts;
        if (starts.Count == 0) return;
        _currentChange = _currentChange < 0 ? (d > 0 ? 0 : starts.Count - 1)
            : ((_currentChange + d) % starts.Count + starts.Count) % starts.Count;
        Summary = $"Alteração {_currentChange + 1} de {starts.Count}";
        ScrollRequested?.Invoke(starts[_currentChange]);
    }

    private async Task<(string? Left, string? Right, bool Binary)> ReadSidesAsync()
    {
        if (_commit is not null)
        {
            var (right, rb) = await _git.FileAtRevisionAsync(_commit, _path);
            if (_parent is null) return (null, right, rb);
            var (left, lb) = await _git.FileAtRevisionAsync(_parent, _oldPath ?? _path);
            return (left, right, lb || rb);
        }
        if (_staged)
        {
            var (left, lb) = await _git.FileAtRevisionAsync("HEAD", _path);
            var (right, rb) = await _git.FileAtRevisionAsync("", _path);
            return (left, right, lb || rb);
        }
        // working copy against the index (what is still unstaged), or HEAD when the file isn't in the index
        var (idx, ib) = await _git.FileAtRevisionAsync("", _path);
        if (idx is null && !ib) (idx, ib) = await _git.FileAtRevisionAsync("HEAD", _path);
        var full = Path.Combine(_root, _path);
        string? work = null;
        var wb = false;
        if (File.Exists(full))
        {
            var bytes = await File.ReadAllBytesAsync(full);
            if (bytes.Length > 8_000_000 || Array.IndexOf(bytes, (byte)0, 0, Math.Min(bytes.Length, 8000)) >= 0) wb = true;
            else work = System.Text.Encoding.UTF8.GetString(bytes);
        }
        return (idx, work, ib || wb);
    }

    private async Task LoadAsync()
    {
        IsLoading = true;
        Message = null;
        try
        {
            var (left, right, binary) = await ReadSidesAsync();
            Rows.Clear();
            InlineRows.Clear();
            _changeStarts = [];
            _inlineChangeStarts = [];
            _currentChange = -1;
            if (binary)
            {
                Message = "Arquivo binário: não há diferença de texto para mostrar.";
                HasRows = false;
                Summary = "";
                return;
            }
            var (rows, inline, starts, inlineStarts, added, removed) = await Task.Run(() => Build(left, right));
            if (rows is null)
            {
                // too different (or huge): unified text from git
                var text = _commit is null ? await _git.DiffAsync(_path, _staged) : "";
                foreach (var l in LineDiff.SplitLines(text))
                    InlineRows.Add(new InlineDiffRow(null, null, l.Length > 0 ? l[1..] : l,
                        l.StartsWith('+') ? DiffOp.Added : l.StartsWith('-') ? DiffOp.Removed : DiffOp.Same));
                IsInline = true;
                Summary = "Arquivo grande: diff resumido do git";
                HasRows = InlineRows.Count > 0;
                return;
            }
            foreach (var r in rows) Rows.Add(r);
            foreach (var r in inline!) InlineRows.Add(r);
            _changeStarts = starts!;
            _inlineChangeStarts = inlineStarts!;
            HasRows = Rows.Count > 0;
            Summary = added + removed == 0
                ? "Sem diferenças"
                : $"{_changeStarts.Count} {(_changeStarts.Count == 1 ? "alteração" : "alterações")} · +{added} −{removed}";
            if (left is null && right is null) Message = "O arquivo não existe em nenhum dos lados.";
        }
        catch (Exception ex)
        {
            Message = "Não foi possível montar o diff: " + ex.Message;
        }
        finally
        {
            IsLoading = false;
        }
    }

    private static (List<DiffRow>? Rows, List<InlineDiffRow>? Inline, List<int>? Starts, List<int>? InlineStarts, int Added, int Removed)
        Build(string? left, string? right)
    {
        var a = LineDiff.SplitLines(left);
        var b = LineDiff.SplitLines(right);
        if (a.Length + b.Length > 40_000) return (null, null, null, null, 0, 0);
        var edits = LineDiff.Compute(a, b);
        if (edits is null) return (null, null, null, null, 0, 0);

        var rows = new List<DiffRow>(edits.Count);
        var inline = new List<InlineDiffRow>(edits.Count);
        var starts = new List<int>();
        var inlineStarts = new List<int>();
        int added = 0, removed = 0;
        var i = 0;
        while (i < edits.Count)
        {
            var e = edits[i];
            if (e.Op == DiffOp.Same)
            {
                rows.Add(new DiffRow(e.Old + 1, a[e.Old], DiffOp.Same, e.New + 1, b[e.New], DiffOp.Same));
                inline.Add(new InlineDiffRow(e.Old + 1, e.New + 1, b[e.New], DiffOp.Same));
                i++;
                continue;
            }
            // a block of removals and additions: paired line by line (modified lines face each other)
            var dels = new List<int>();
            var adds = new List<int>();
            while (i < edits.Count && edits[i].Op != DiffOp.Same)
            {
                if (edits[i].Op == DiffOp.Removed) dels.Add(edits[i].Old);
                else adds.Add(edits[i].New);
                i++;
            }
            starts.Add(rows.Count);
            inlineStarts.Add(inline.Count);
            removed += dels.Count;
            added += adds.Count;
            for (var k = 0; k < Math.Max(dels.Count, adds.Count); k++)
            {
                var hasL = k < dels.Count;
                var hasR = k < adds.Count;
                rows.Add(new DiffRow(
                    hasL ? dels[k] + 1 : null, hasL ? a[dels[k]] : "", hasL ? DiffOp.Removed : null,
                    hasR ? adds[k] + 1 : null, hasR ? b[adds[k]] : "", hasR ? DiffOp.Added : null));
            }
            foreach (var d in dels) inline.Add(new InlineDiffRow(d + 1, null, a[d], DiffOp.Removed));
            foreach (var ad in adds) inline.Add(new InlineDiffRow(null, ad + 1, b[ad], DiffOp.Added));
        }
        return (rows, inline, starts, inlineStarts, added, removed);
    }
}
