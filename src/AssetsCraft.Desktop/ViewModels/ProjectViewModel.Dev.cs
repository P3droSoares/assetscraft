using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using AssetsCraft.Core;
using AssetsCraft.Core.Projects;

namespace AssetsCraft.Desktop.ViewModels;

/// <summary>A file of the game repository changed since the last commit (git status).</summary>
public sealed record DevChange(string Status, string Path, string FullPath)
{
    public string StatusLabel => Status.Trim() switch
    {
        "M" or "MM" or "AM" => "mod",
        "A" => "novo",
        "??" => "novo",
        "D" => "apag",
        "R" => "ren",
        var s => s,
    };
    public string FileName => System.IO.Path.GetFileName(Path.TrimEnd('/'));
    public string Folder => System.IO.Path.GetDirectoryName(Path.TrimEnd('/'))?.Replace('\\', '/') ?? "";
}

/// <summary>Desenvolvimento: a chat that programs the game; the side panel shows the repo and the files Claude changed.</summary>
public sealed partial class ProjectViewModel
{
    public bool IsDev => Project.Kind == AssetKind.Dev;
    /// <summary>The asset side panel (sprites, tiles, animations): not for maps nor code.</summary>
    public bool IsAssetPanel => !IsMap && !IsDev;

    public string DevRepoPath => Project.WorkDir ?? Game?.Path ?? "";
    public string DevRepoName => System.IO.Path.GetFileName(DevRepoPath.TrimEnd('/', '\\'));

    public ObservableCollection<DevChange> DevChanges { get; } = [];
    [ObservableProperty] private string _devChangesText = "";

    // a property, not a field: static fields of other partial files may initialize first and read it as null
    private static string[] DevSuggestions =>
    [
        "Explique a arquitetura do jogo: cenas, loop, onde fica cada sistema",
        "Crie um sistema de inventário com 20 espaços e tecla I para abrir",
        "Adicione um ciclo de dia e noite que escurece a tela aos poucos",
        "O jogador atravessa as árvores do mapa: corrija a colisão",
    ];

    private int _devRefresh;

    /// <summary>git status --porcelain of the repo (off the UI thread). Not a git repo = no list.</summary>
    [RelayCommand]
    private async Task RefreshDevChanges()
    {
        if (!IsDev || DevRepoPath.Length == 0) return;
        var run = ++_devRefresh;
        var repo = DevRepoPath;
        var (changes, error) = await Task.Run(() => ReadGitStatus(repo));
        if (run != _devRefresh) return;
        DevChanges.Clear();
        foreach (var c in changes) DevChanges.Add(c);
        DevChangesText = error ?? (changes.Count == 0 ? "Nada alterado desde o último commit." : $"{changes.Count} arquivos alterados desde o último commit");
    }

    private static (List<DevChange> Changes, string? Error) ReadGitStatus(string repo)
    {
        try
        {
            var psi = CommandResolver.Create("git", ["status", "--porcelain", "--untracked-files=all"], repo);
            using var p = ChildProcesses.Start(psi);
            var output = p.StandardOutput.ReadToEnd();
            p.StandardError.ReadToEnd();
            if (!p.WaitForExit(10000)) { ChildProcesses.KillTree(p); return ([], "git demorou demais"); }
            if (p.ExitCode != 0) return ([], "Sem git neste projeto: não dá para listar o que mudou.");
            var list = new List<DevChange>();
            foreach (var line in output.Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                if (line.Length < 4) continue;
                var path = line[3..].Trim().Trim('"');
                if (path.Contains(" -> ")) path = path[(path.IndexOf(" -> ", StringComparison.Ordinal) + 4)..];
                list.Add(new DevChange(line[..2], path, System.IO.Path.Combine(repo, path)));
            }
            return (list.OrderBy(c => c.Path).Take(300).ToList(), null);
        }
        catch (Exception ex)
        {
            return ([], "Não foi possível ler o git: " + ex.Message);
        }
    }

    [RelayCommand]
    private void OpenDevFile(DevChange? change)
    {
        if (change is not null && (File.Exists(change.FullPath) || Directory.Exists(change.FullPath))) OpenWithSystem(change.FullPath);
    }

    [RelayCommand]
    private void OpenDevRepo()
    {
        if (Directory.Exists(DevRepoPath)) OpenWithSystem(DevRepoPath);
    }
}
