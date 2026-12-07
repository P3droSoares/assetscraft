using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AssetsCraft.Desktop.ViewModels;

/// <summary>One file or folder of the Arquivos pane. Folders load their children when expanded.</summary>
public sealed partial class FileNode : ObservableObject
{
    private readonly FileExplorerViewModel _owner;
    private bool _loaded;

    public FileNode(FileExplorerViewModel owner, string fullPath, bool isDirectory, bool isPlaceholder = false)
    {
        _owner = owner;
        FullPath = fullPath;
        IsDirectory = isDirectory;
        IsPlaceholder = isPlaceholder;
        Name = isPlaceholder ? "…" : Path.GetFileName(fullPath.TrimEnd(Path.DirectorySeparatorChar));
        if (isDirectory && !isPlaceholder) Children.Add(new FileNode(owner, "", false, true));
    }

    public string Name { get; }
    public string FullPath { get; }
    public bool IsDirectory { get; }
    public bool IsPlaceholder { get; }
    public bool IsLoaded => _loaded;
    public ObservableCollection<FileNode> Children { get; } = [];

    /// <summary>Path relative to the explorer's root (for search results and "Copiar caminho relativo").</summary>
    public string RelativePath => _owner.RootPath is { } r && FullPath.Length > 0 ? Path.GetRelativePath(r, FullPath) : Name;

    [ObservableProperty] private bool _isExpanded;

    /// <summary>"M", "A", "?", "D"… from git (empty = unchanged). Folders show "•" when something inside changed.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasGitStatus), nameof(GitColor), nameof(NameColor))]
    private string _gitStatus = "";

    public bool HasGitStatus => GitStatus.Length > 0;

    public Avalonia.Media.IBrush GitColor => Brush(GitStatus switch
    {
        "M" or "•" => "#B25000",
        "A" or "?" => "#248A3D",
        "D" => "#D70015",
        "R" => "#0066CC",
        _ => "#6E6E73",
    });

    public Avalonia.Media.IBrush NameColor => Brush(GitStatus switch
    {
        "M" or "•" => "#8A4A00",
        "A" or "?" => "#1E6E33",
        "D" => "#A30010",
        _ => "#1D1D1F",
    });

    public string Extension => IsDirectory ? "" : Path.GetExtension(FullPath).ToLowerInvariant();

    public Avalonia.Media.Geometry IconData => Geometry(IconPath);

    public string IconPath => IsDirectory
        ? (IsExpanded ? "M1,4 h5 l2,2 h7 v8 h-14 z M1,7 h14" : "M1,3 h5 l2,2 h7 v9 h-14 z")
        : Extension switch
        {
            ".cs" or ".csx" => "M5,4 l-4,4 l4,4 M11,4 l4,4 l-4,4",
            ".json" or ".jsonc" => "M5,2 c-2,0 -2,1 -2,3 c0,2 -1,3 -2,3 c1,0 2,1 2,3 c0,2 0,3 2,3 M11,2 c2,0 2,1 2,3 c0,2 1,3 2,3 c-1,0 -2,1 -2,3 c0,2 0,3 -2,3",
            ".png" or ".jpg" or ".jpeg" or ".gif" or ".bmp" or ".webp" => "M1,2 h14 v12 h-14 z M1,11 l4,-4 l4,4 l2,-2 l4,4 M11,5 a1,1 0 1 0 0.01,0",
            ".md" or ".txt" => "M3,1 h7 l3,3 v11 h-10 z M5,7 h6 M5,10 h6 M5,13 h4",
            ".csproj" or ".sln" or ".props" or ".targets" or ".xml" or ".axaml" or ".xaml" or ".mgcb" => "M5,4 l-4,4 l4,4 M11,4 l4,4 l-4,4 M9,2 l-2,12",
            _ => "M3,1 h7 l3,3 v11 h-10 z M10,1 v3 h3",
        };

    public Avalonia.Media.IBrush IconColor => Brush(IsDirectory ? "#A07A2C"
        : Extension switch
        {
            ".cs" or ".csx" => "#0066CC",
            ".json" or ".jsonc" => "#B25000",
            ".png" or ".jpg" or ".jpeg" or ".gif" or ".bmp" or ".webp" => "#8944AB",
            ".md" or ".txt" => "#6E6E73",
            ".csproj" or ".sln" or ".axaml" or ".xaml" or ".xml" or ".mgcb" => "#5E5CE6",
            _ => "#6E6E73",
        });

    private static readonly Dictionary<string, Avalonia.Media.IBrush> Brushes = [];

    private static readonly Dictionary<string, Avalonia.Media.Geometry> Geometries = [];

    private static Avalonia.Media.Geometry Geometry(string data) =>
        Geometries.TryGetValue(data, out var g) ? g : Geometries[data] = Avalonia.Media.Geometry.Parse(data);

    private static Avalonia.Media.IBrush Brush(string hex) =>
        Brushes.TryGetValue(hex, out var b) ? b : Brushes[hex] = new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse(hex));

    partial void OnIsExpandedChanged(bool value)
    {
        OnPropertyChanged(nameof(IconData));
        if (value && IsDirectory && !_loaded) Load();
    }

    /// <summary>(Re)lists the folder, keeping the expanded sub-folders expanded.</summary>
    public void Load()
    {
        if (!IsDirectory || IsPlaceholder) return;
        var expanded = Children.Where(c => c.IsDirectory && c.IsExpanded).Select(c => c.FullPath).ToHashSet();
        var keep = Children.Where(c => !c.IsPlaceholder).ToDictionary(c => c.FullPath);
        _loaded = true;
        List<FileNode> items = [];
        try
        {
            var dirs = Directory.EnumerateDirectories(FullPath)
                .Where(d => _owner.ShowIgnored || !FileExplorerViewModel.IsIgnored(Path.GetFileName(d)))
                .OrderBy(d => Path.GetFileName(d), StringComparer.OrdinalIgnoreCase);
            var files = Directory.EnumerateFiles(FullPath)
                .Where(f => _owner.ShowIgnored || !FileExplorerViewModel.IsIgnoredFile(Path.GetFileName(f)))
                .OrderBy(f => Path.GetFileName(f), StringComparer.OrdinalIgnoreCase);
            foreach (var d in dirs) items.Add(keep.TryGetValue(d, out var k) && k.IsDirectory ? k : new FileNode(_owner, d, true));
            foreach (var f in files) items.Add(keep.TryGetValue(f, out var k) && !k.IsDirectory ? k : new FileNode(_owner, f, false));
        }
        catch
        {
            // no permission / vanished: show it empty
        }
        Children.Clear();
        foreach (var n in items)
        {
            Children.Add(n);
            n.GitStatus = _owner.StatusOf(n.FullPath, n.IsDirectory);
            if (n.IsDirectory && n.IsLoaded && (expanded.Contains(n.FullPath) || n.IsExpanded)) n.Load();
        }
    }

    public void CollapseAll()
    {
        foreach (var c in Children) c.CollapseAll();
        IsExpanded = false;
    }

    internal IEnumerable<FileNode> LoadedDescendants()
    {
        foreach (var c in Children)
        {
            if (c.IsPlaceholder) continue;
            yield return c;
            foreach (var d in c.LoadedDescendants()) yield return d;
        }
    }
}

public sealed record FileRootChoice(string Id, string Label)
{
    public override string ToString() => Label;
}

/// <summary>
/// Arquivos pane (like Visual Studio's Solution Explorer): the game project's files — or the current conversation's
/// workspace — as a tree, with git status, search, and the usual file actions. Opening a file opens a tab.
/// </summary>
public sealed partial class FileExplorerViewModel : ObservableObject, IDisposable
{
    private static readonly HashSet<string> IgnoredDirs = new(StringComparer.OrdinalIgnoreCase)
        { "bin", "obj", ".git", "node_modules", ".vs", ".idea", ".vscode", ".claude" };

    public static bool IsIgnored(string dirName) => IgnoredDirs.Contains(dirName);
    public static bool IsIgnoredFile(string fileName) => fileName is ".DS_Store" or "Thumbs.db";

    private readonly MainWindowViewModel _owner;
    private FileSystemWatcher? _watcher;
    private DispatcherTimer? _debounce;
    private Dictionary<string, string> _git = new(StringComparer.Ordinal);
    private HashSet<string> _gitDirs = new(StringComparer.Ordinal);
    private int _gitVersion;

    public static readonly FileRootChoice[] RootChoices =
    [
        new("game", "Projeto do jogo"),
        new("conv", "Conversa atual"),
    ];

    public FileExplorerViewModel(MainWindowViewModel owner)
    {
        _owner = owner;
        _selectedRoot = RootChoices[0];
        owner.PropertyChanged += OnOwnerChanged;
        Reroot();
    }

    public IReadOnlyList<FileRootChoice> RootList => RootChoices;
    public ObservableCollection<FileNode> Roots { get; } = [];
    public ObservableCollection<FileNode> SearchResults { get; } = [];

    /// <summary>Set by the view: puts text on the clipboard.</summary>
    public Func<string, Task>? SetClipboard { get; set; }
    /// <summary>Set by the view: asks for a name (title, label, default) → null when cancelled.</summary>
    public Func<string, string, string, Task<string?>>? AskName { get; set; }

    [ObservableProperty] private FileRootChoice _selectedRoot;
    [ObservableProperty] private string? _rootPath;
    [ObservableProperty] private FileNode? _selectedNode;
    [ObservableProperty] private bool _showIgnored;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSearching), nameof(IsTree))]
    private string _filter = "";

    [ObservableProperty] private string _searchInfo = "";
    [ObservableProperty] private string? _message;

    public bool IsSearching => !string.IsNullOrWhiteSpace(Filter);
    public bool IsTree => !IsSearching;
    public bool HasRoot => RootPath is not null;
    public string RootName => RootPath is null ? "" : Path.GetFileName(RootPath.TrimEnd(Path.DirectorySeparatorChar));

    private void OnOwnerChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainWindowViewModel.ActiveGame) && SelectedRoot.Id == "game") Reroot();
        else if (e.PropertyName == nameof(MainWindowViewModel.Conv) && SelectedRoot.Id == "conv") Reroot();
    }

    partial void OnSelectedRootChanged(FileRootChoice value) => Reroot();
    partial void OnShowIgnoredChanged(bool value) => Refresh();
    partial void OnFilterChanged(string value) => RunSearch();

    private string? WantedRoot() => SelectedRoot.Id == "conv"
        ? _owner.Conv?.Project.Path
        : _owner.ActiveGame?.Path;

    private void Reroot()
    {
        var path = WantedRoot();
        if (path is not null && !Directory.Exists(path)) path = null;
        if (path == RootPath && Roots.Count > 0) return;
        RootPath = path;
        Roots.Clear();
        SearchResults.Clear();
        _watcher?.Dispose();
        _watcher = null;
        OnPropertyChanged(nameof(HasRoot));
        OnPropertyChanged(nameof(RootName));
        if (path is null)
        {
            Message = SelectedRoot.Id == "conv" ? "Abra uma conversa para ver os arquivos dela." : "Vincule o projeto do jogo para ver os arquivos.";
            return;
        }
        Message = null;
        var root = new FileNode(this, path, true);
        Roots.Add(root);
        root.IsExpanded = true;
        StartWatcher(path);
        _ = RefreshGitAsync();
        if (IsSearching) RunSearch();
    }

    // ------------------------------------------------------------------ git status

    public string StatusOf(string path, bool isDirectory)
    {
        if (isDirectory) return _gitDirs.Contains(path) ? "•" : "";
        return _git.TryGetValue(path, out var s) ? s : "";
    }

    private async Task RefreshGitAsync()
    {
        var root = RootPath;
        if (root is null) return;
        var version = ++_gitVersion;
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        var dirs = new HashSet<string>(StringComparer.Ordinal);
        try
        {
            var top = (await RunGitAsync(root, "rev-parse", "--show-toplevel"))?.Trim();
            var output = top is { Length: > 0 } ? await RunGitAsync(root, "status", "--porcelain", "--untracked-files=all") : null;
            if (top is { Length: > 0 } && output is not null)
            {
                foreach (var line in output.Split('\n'))
                {
                    if (line.Length < 4) continue;
                    var code = line[..2];
                    var rel = line[3..].Trim();
                    var arrow = rel.IndexOf(" -> ", StringComparison.Ordinal);
                    if (arrow >= 0) rel = rel[(arrow + 4)..];
                    rel = rel.Trim('"');
                    var full = Path.GetFullPath(Path.Combine(top, rel));
                    var letter = code == "??" ? "?" : code.Contains('D') ? "D" : code.Contains('A') ? "A" : code.Contains('R') ? "R" : "M";
                    map[full] = letter;
                    for (var d = Path.GetDirectoryName(full); d is not null && d.Length >= top.Length; d = Path.GetDirectoryName(d))
                        dirs.Add(d);
                }
            }
        }
        catch
        {
            // not a git repository / git missing: no markers
        }
        if (version != _gitVersion) return;
        _git = map;
        _gitDirs = dirs;
        foreach (var r in Roots)
        {
            r.GitStatus = "";
            foreach (var n in r.LoadedDescendants()) n.GitStatus = StatusOf(n.FullPath, n.IsDirectory);
        }
        foreach (var n in SearchResults) n.GitStatus = StatusOf(n.FullPath, n.IsDirectory);
    }

    internal static async Task<string?> RunGitAsync(string workDir, params string[] args)
    {
        var psi = new ProcessStartInfo("git")
        {
            WorkingDirectory = workDir,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi);
        if (p is null) return null;
        var text = await p.StandardOutput.ReadToEndAsync();
        await p.WaitForExitAsync();
        return p.ExitCode == 0 ? text : null;
    }

    // ------------------------------------------------------------------ watcher

    private void StartWatcher(string path)
    {
        try
        {
            _watcher = new FileSystemWatcher(path)
            {
                IncludeSubdirectories = true,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite,
                EnableRaisingEvents = true,
            };
            _watcher.Created += OnFsEvent;
            _watcher.Deleted += OnFsEvent;
            _watcher.Renamed += OnFsEvent;
            _watcher.Changed += OnFsEvent;
        }
        catch
        {
            _watcher = null; // too many watches etc.: the Atualizar button still works
        }
    }

    private void OnFsEvent(object sender, FileSystemEventArgs e)
    {
        // bin/obj churn during builds would refresh constantly
        var rel = RootPath is null ? e.FullPath : Path.GetRelativePath(RootPath, e.FullPath);
        var first = rel.Split(Path.DirectorySeparatorChar, 2)[0];
        if (!ShowIgnored && rel.Split(Path.DirectorySeparatorChar).Any(IsIgnored) && first != ".git") return;
        Dispatcher.UIThread.Post(() =>
        {
            _debounce ??= new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(600) };
            _debounce.Stop();
            _debounce.Tick -= OnDebounce;
            _debounce.Tick += OnDebounce;
            _debounce.Start();
        });
    }

    private void OnDebounce(object? sender, EventArgs e)
    {
        _debounce?.Stop();
        Refresh();
    }

    // ------------------------------------------------------------------ search

    private void RunSearch()
    {
        SearchResults.Clear();
        SearchInfo = "";
        if (!IsSearching || RootPath is null) return;
        var term = Filter.Trim();
        const int cap = 300;
        var count = 0;
        var stack = new Stack<string>();
        stack.Push(RootPath);
        try
        {
            while (stack.Count > 0 && count < cap)
            {
                var dir = stack.Pop();
                IEnumerable<string> subdirs, files;
                try
                {
                    subdirs = Directory.EnumerateDirectories(dir).ToList();
                    files = Directory.EnumerateFiles(dir).ToList();
                }
                catch
                {
                    continue;
                }
                foreach (var d in subdirs)
                {
                    var n = Path.GetFileName(d);
                    if (!ShowIgnored && IsIgnored(n)) continue;
                    stack.Push(d);
                }
                foreach (var f in files.OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
                {
                    if (!Path.GetFileName(f).Contains(term, StringComparison.OrdinalIgnoreCase)) continue;
                    var node = new FileNode(this, f, false) { GitStatus = StatusOf(f, false) };
                    SearchResults.Add(node);
                    if (++count >= cap) break;
                }
            }
        }
        catch
        {
            // ignore unreadable folders
        }
        SearchInfo = count == 0 ? "Nada encontrado" : count >= cap ? $"Primeiros {cap} resultados" : $"{count} {(count == 1 ? "arquivo" : "arquivos")}";
    }

    // ------------------------------------------------------------------ commands

    [RelayCommand]
    public void Refresh()
    {
        if (WantedRoot() != RootPath)
        {
            Reroot();
            return;
        }
        foreach (var r in Roots) if (r.IsLoaded) r.Load();
        if (IsSearching) RunSearch();
        _ = RefreshGitAsync();
    }

    [RelayCommand]
    private void CollapseAll()
    {
        foreach (var r in Roots)
        {
            foreach (var c in r.Children) c.CollapseAll();
            r.IsExpanded = true;
        }
    }

    [RelayCommand]
    private void ToggleIgnored() => ShowIgnored = !ShowIgnored;

    [RelayCommand]
    private void ClearFilter() => Filter = "";

    [RelayCommand]
    public void Open(FileNode? node)
    {
        node ??= SelectedNode;
        if (node is null || node.IsPlaceholder) return;
        if (node.IsDirectory)
        {
            node.IsExpanded = !node.IsExpanded;
            return;
        }
        _owner.OpenFileDocument(node.FullPath);
    }

    [RelayCommand]
    private void OpenWithSystem(FileNode? node)
    {
        node ??= SelectedNode;
        if (node is not null && !node.IsPlaceholder) ProjectViewModel.OpenWithSystem(node.FullPath);
    }

    [RelayCommand]
    private void ShowInFolder(FileNode? node)
    {
        node ??= SelectedNode;
        if (node is null || node.IsPlaceholder) return;
        ProjectViewModel.OpenWithSystem(node.IsDirectory ? node.FullPath : Path.GetDirectoryName(node.FullPath)!);
    }

    [RelayCommand]
    private async Task CopyPath(FileNode? node)
    {
        node ??= SelectedNode;
        if (node is not null && SetClipboard is not null) await SetClipboard(node.FullPath);
    }

    [RelayCommand]
    private async Task CopyRelativePath(FileNode? node)
    {
        node ??= SelectedNode;
        if (node is not null && SetClipboard is not null) await SetClipboard(node.RelativePath.Replace('\\', '/'));
    }

    /// <summary>Folder where "Novo arquivo/pasta" creates things: the node itself, its folder, or the root.</summary>
    private string? TargetFolder(FileNode? node) =>
        node is null || node.IsPlaceholder ? RootPath
        : node.IsDirectory ? node.FullPath
        : Path.GetDirectoryName(node.FullPath);

    private FileNode? FindLoaded(string path) =>
        Roots.SelectMany(r => r.LoadedDescendants().Prepend(r)).FirstOrDefault(n => n.FullPath == path);

    private static bool ValidName(string name) =>
        name.Length > 0 && name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0 && name is not ("." or "..");

    [RelayCommand]
    private async Task NewFile(FileNode? node)
    {
        node ??= SelectedNode;
        if (TargetFolder(node) is not { } folder || AskName is null) return;
        var name = (await AskName("Novo arquivo", $"Nome do arquivo em {Path.GetFileName(folder)}/", ""))?.Trim();
        if (name is null) return;
        if (!ValidName(name)) { Message = "Nome inválido."; return; }
        var path = Path.Combine(folder, name);
        if (File.Exists(path) || Directory.Exists(path)) { Message = $"Já existe “{name}”."; return; }
        try
        {
            await File.WriteAllTextAsync(path, "");
            Message = null;
            ReloadFolder(folder);
            _owner.OpenFileDocument(path);
        }
        catch (Exception ex)
        {
            Message = ex.Message;
        }
    }

    [RelayCommand]
    private async Task NewFolder(FileNode? node)
    {
        node ??= SelectedNode;
        if (TargetFolder(node) is not { } folder || AskName is null) return;
        var name = (await AskName("Nova pasta", $"Nome da pasta em {Path.GetFileName(folder)}/", ""))?.Trim();
        if (name is null) return;
        if (!ValidName(name)) { Message = "Nome inválido."; return; }
        var path = Path.Combine(folder, name);
        if (File.Exists(path) || Directory.Exists(path)) { Message = $"Já existe “{name}”."; return; }
        try
        {
            Directory.CreateDirectory(path);
            Message = null;
            ReloadFolder(folder);
        }
        catch (Exception ex)
        {
            Message = ex.Message;
        }
    }

    [RelayCommand]
    private async Task Rename(FileNode? node)
    {
        node ??= SelectedNode;
        if (node is null || node.IsPlaceholder || node.FullPath == RootPath || AskName is null) return;
        var name = (await AskName("Renomear", "Novo nome", node.Name))?.Trim();
        if (name is null || name == node.Name) return;
        if (!ValidName(name)) { Message = "Nome inválido."; return; }
        var folder = Path.GetDirectoryName(node.FullPath)!;
        var target = Path.Combine(folder, name);
        if (File.Exists(target) || Directory.Exists(target)) { Message = $"Já existe “{name}”."; return; }
        try
        {
            if (node.IsDirectory) Directory.Move(node.FullPath, target);
            else File.Move(node.FullPath, target);
            Message = null;
            ReloadFolder(folder);
        }
        catch (Exception ex)
        {
            Message = ex.Message;
        }
    }

    [RelayCommand]
    private async Task Delete(FileNode? node)
    {
        node ??= SelectedNode;
        if (node is null || node.IsPlaceholder || node.FullPath == RootPath || _owner.Confirm is null) return;
        var what = node.IsDirectory ? "a pasta" : "o arquivo";
        var extra = node.IsDirectory ? " e tudo o que há dentro dela" : "";
        if (!await _owner.Confirm($"Excluir “{node.Name}”?",
                $"Isso apaga {what} {node.RelativePath}{extra} do disco. Não vai para a lixeira e não pode ser desfeito (a não ser pelo git, se estiver versionado).",
                "Excluir"))
            return;
        try
        {
            if (node.IsDirectory) Directory.Delete(node.FullPath, recursive: true);
            else File.Delete(node.FullPath);
            Message = null;
            ReloadFolder(Path.GetDirectoryName(node.FullPath)!);
            if (IsSearching) RunSearch();
        }
        catch (Exception ex)
        {
            Message = ex.Message;
        }
    }

    [RelayCommand]
    private void AttachToChat(FileNode? node)
    {
        node ??= SelectedNode;
        if (node is null || node.IsPlaceholder || node.IsDirectory) return;
        if (_owner.Conv is not { } conv)
        {
            Message = "Abra uma conversa para anexar o arquivo.";
            return;
        }
        conv.AddAttachments([node.FullPath]);
        Message = $"“{node.Name}” anexado ao pedido de {_owner.ActiveDocument?.Title}.";
    }

    private void ReloadFolder(string folder)
    {
        if (FindLoaded(folder) is { } n)
        {
            n.Load();
            n.IsExpanded = true;
        }
        _ = RefreshGitAsync();
    }

    public void Dispose()
    {
        _owner.PropertyChanged -= OnOwnerChanged;
        _watcher?.Dispose();
        _debounce?.Stop();
    }
}
