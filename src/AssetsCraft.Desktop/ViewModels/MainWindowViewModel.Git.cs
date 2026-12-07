using CommunityToolkit.Mvvm.Input;
using AssetsCraft.Core.Git;

namespace AssetsCraft.Desktop.ViewModels;

/// <summary>Git windows like Visual Studio 2026: Alterações do Git (pane), diff tabs and the Repositório Git tab.</summary>
public sealed partial class MainWindowViewModel
{
    private GitChangesViewModel? _gitChanges;

    public GitChangesViewModel GitChanges => _gitChanges ??= new GitChangesViewModel(this);

    /// <summary>Diff tab of a working-copy file (staged = index vs HEAD).</summary>
    public void OpenDiff(string fullPath, bool staged) => _ = OpenDiffAsync(fullPath, staged);

    private async Task OpenDiffAsync(string fullPath, bool staged)
    {
        var folder = Path.GetDirectoryName(fullPath) is { } d && Directory.Exists(d) ? d : ActiveGame?.Path;
        if (folder is null || await new GitService(folder).RootAsync() is not { } root) return;
        var rel = Path.GetRelativePath(root, fullPath).Replace('\\', '/');
        var key = "diff:" + Path.Combine(root, rel) + (staged ? ":i" : "");
        if (Documents.FirstOrDefault(x => x.Key == key) is { } open)
        {
            ActiveDocument = open;
            return;
        }
        OpenDocument(new GitDiffDocument(this, root, rel, staged));
    }

    /// <summary>Diff tab of a file as a commit changed it (parent → commit).</summary>
    public void OpenCommitFileDiff(string repo, string hash, string path, string? parent = null, string? oldPath = null)
    {
        var key = $"diff:{hash}:{path.Replace('\\', '/')}";
        if (Documents.FirstOrDefault(x => x.Key == key) is { } open)
        {
            ActiveDocument = open;
            return;
        }
        OpenDocument(new GitDiffDocument(this, repo, hash, parent, path, oldPath));
    }

    /// <summary>Repositório Git tab of the linked game (optionally showing one file's history).</summary>
    public void OpenGitRepository(string? filePath = null)
    {
        if (ActiveGame is not { } game) return;
        var key = "gitrepo:" + game.Path;
        if (Documents.FirstOrDefault(x => x.Key == key) is GitRepositoryDocument open)
        {
            ActiveDocument = open;
            open.FilterByFile(filePath);
            return;
        }
        var doc = new GitRepositoryDocument(this, game.Path);
        OpenDocument(doc);
        doc.FilterByFile(filePath);
    }

    [RelayCommand]
    private void OpenGitRepositoryTab() => OpenGitRepository();

    /// <summary>Sincronizar: pull (fast-forward) then push.</summary>
    [RelayCommand]
    private Task Sync() => StatusBar.RunAsync("Sincronizar", g => g.SyncAsync());
}
