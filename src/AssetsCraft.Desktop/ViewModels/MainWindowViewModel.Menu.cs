using System.ComponentModel;
using System.Diagnostics;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using AssetsCraft.Core.Projects;

namespace AssetsCraft.Desktop.ViewModels;

/// <summary>
/// Menu bar and toolbar (Arquivo, Editar, Exibir, Git, Projeto, Depurar, Claude, Mapa, Ajuda). Most entries reuse the
/// commands of the open conversation (<see cref="Conv"/>); the rest live here: folders, terminal, editor, search, layout.
/// </summary>
public sealed partial class MainWindowViewModel
{
    /// <summary>The conversation on screen (sprite, animation, map, tile studio or code).</summary>
    public ProjectViewModel? Conv => ActiveDocument?.Conversation;
    public bool HasConv => Conv is not null;
    public bool IsMapConv => Conv?.IsMap == true;
    public bool IsDevConv => Conv?.IsDev == true;
    public bool HasSelectedAsset => SelectedAsset is not null;

    /// <summary>Set by the view: closes the app / toggles full screen / focuses the search box / shows a text dialog.</summary>
    public Action? ExitRequested { get; set; }
    public Action? FullScreenRequested { get; set; }
    public Action? SearchFocusRequested { get; set; }
    public Func<string, string, Task>? ShowInfo { get; set; }

    /// <summary>The Assets list (first tab of the right tool window) is on screen.</summary>
    public bool IsSidebarVisible => IsFilesPaneVisible && IsAssetsTab;

    /// <summary>Layout host of the open conversation and its tool pane (the one besides the document).</summary>
    public (string Host, string Pane)? ConvSidePane => Conv is not { } c ? null
        : c.IsMap ? ("project-map", "chat")
        : c.IsDev ? ("project-dev", "dev")
        : ("project-asset", "versions");

    public bool IsSidePaneVisible => ConvSidePane is { } p && !DockLayoutStore.IsHidden(p.Host, p.Pane);

    private void HookLayout() => DockLayoutStore.Changed += _ =>
    {
        OnPropertyChanged(nameof(IsSidebarVisible));
        OnPropertyChanged(nameof(IsSidePaneVisible));
        OnPropertyChanged(nameof(IsFilesPaneVisible));
    };

    [RelayCommand]
    private void ToggleSidePane()
    {
        if (ConvSidePane is { } p) DockLayoutStore.SetHidden(p.Host, p.Pane, !DockLayoutStore.IsHidden(p.Host, p.Pane));
    }

    [RelayCommand]
    private void ShowAllPanes() => DockLayoutStore.ShowAll();

    [RelayCommand]
    private void ResetLayout() => DockLayoutStore.Reset();

    [ObservableProperty] private bool _isToolbarVisible = true;
    [ObservableProperty] private string _assetFilter = "";

    partial void OnAssetFilterChanged(string value) => RefreshAssets();

    private bool MatchesFilter(AssetItem a) =>
        string.IsNullOrWhiteSpace(AssetFilter)
        || a.Name.Contains(AssetFilter.Trim(), StringComparison.CurrentCultureIgnoreCase)
        || a.KindLabel.Contains(AssetFilter.Trim(), StringComparison.CurrentCultureIgnoreCase);

    private void NotifyConv()
    {
        OnPropertyChanged(nameof(Conv));
        OnPropertyChanged(nameof(HasConv));
        OnPropertyChanged(nameof(IsMapConv));
        OnPropertyChanged(nameof(IsDevConv));
        OnPropertyChanged(nameof(HasSelectedAsset));
        OnPropertyChanged(nameof(IsSidePaneVisible));
    }

    // ------------------------------------------------------------------ Arquivo

    [RelayCommand]
    private Task NewKind(string? kind)
    {
        var choice = NewChoices.FirstOrDefault(c => c.Kind.ToString() == kind && c.IsAvailable) ?? NewChoices[0];
        SectionIndex = 0;
        return NewAsset(choice);
    }

    [RelayCommand]
    private void OpenGameFolder()
    {
        if (ActiveGame is { } g) ProjectViewModel.OpenWithSystem(g.Path);
    }

    [RelayCommand]
    private void OpenConversationFolder()
    {
        if (Conv?.Project.Path is { } p && Directory.Exists(p)) ProjectViewModel.OpenWithSystem(p);
    }

    [RelayCommand]
    private void OpenDataFolder()
    {
        var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AssetsCraft");
        if (Directory.Exists(dir)) ProjectViewModel.OpenWithSystem(dir);
    }

    [RelayCommand]
    private void Exit() => ExitRequested?.Invoke();

    // ------------------------------------------------------------------ Editar

    [RelayCommand]
    private void RenameSelected()
    {
        if (SelectedAsset is { } a) BeginRename(a);
    }

    [RelayCommand]
    private void FocusSearch()
    {
        SearchFocusRequested?.Invoke();
    }

    [RelayCommand]
    private void ClearSearch() => AssetFilter = "";

    // ------------------------------------------------------------------ Exibir

    [RelayCommand]
    private void ShowSection(string? index) => SectionIndex = index == "1" ? 1 : 0;

    [RelayCommand]
    private void ToggleSidebar()
    {
        if (IsSidebarVisible) DockLayoutStore.SetHidden("main", "files", true);
        else ShowAssetsPane();
    }

    [RelayCommand]
    private void ToggleToolbar() => IsToolbarVisible = !IsToolbarVisible;

    [RelayCommand]
    private void ToggleFullScreen() => FullScreenRequested?.Invoke();

    [RelayCommand]
    private void StepAsset(string? delta)
    {
        if (Assets.Count == 0) return;
        var i = SelectedAsset is null ? -1 : Assets.IndexOf(SelectedAsset);
        var d = delta == "-1" ? -1 : 1;
        SelectedAsset = Assets[((i + d) % Assets.Count + Assets.Count) % Assets.Count];
    }

    // ------------------------------------------------------------------ Git / ferramentas externas

    [RelayCommand]
    private void OpenTerminal()
    {
        if (ActiveGame is { } g) StartTerminal(g.Path);
    }

    [RelayCommand]
    private void OpenEditor()
    {
        if (ActiveGame is not { } g) return;
        if (!TryStart("code", g.Path) && !TryStart("codium", g.Path) && !TryStart("rider", g.Path))
            ProjectViewModel.OpenWithSystem(g.Path);
    }

    [RelayCommand]
    private void OpenGitTool()
    {
        if (ActiveGame is not { } g) return;
        if (!TryStart("gitk", "--all", g.Path) && !TryStart("git-cola", null, g.Path)) StartTerminal(g.Path, "git status; git log --oneline -15");
    }

    [RelayCommand]
    private void ShowGitDiff()
    {
        if (ActiveGame is { } g) StartTerminal(g.Path, "git -c color.ui=always diff --stat; git -c color.ui=always diff | less -R");
    }

    private static bool TryStart(string exe, string? arg, string? workDir = null)
    {
        try
        {
            var psi = new ProcessStartInfo(exe) { UseShellExecute = false, WorkingDirectory = workDir ?? Environment.CurrentDirectory };
            if (arg is not null) psi.ArgumentList.Add(arg);
            Process.Start(psi)?.Dispose();
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Opens the user's terminal in a folder, optionally running a command first (then leaves a shell open).</summary>
    private static void StartTerminal(string dir, string? command = null)
    {
        var shell = Environment.GetEnvironmentVariable("SHELL") is { Length: > 0 } s ? s : "bash";
        var run = command is null ? null : $"{command}; exec {shell}";
        var candidates = new List<(string Exe, string[] Args)>();
        if (Environment.GetEnvironmentVariable("TERMINAL") is { Length: > 0 } t)
            candidates.Add((t, run is null ? [] : ["-e", "sh", "-c", run]));
        candidates.Add(("kitty", run is null ? ["--directory", dir] : ["--directory", dir, "sh", "-c", run]));
        candidates.Add(("alacritty", run is null ? ["--working-directory", dir] : ["--working-directory", dir, "-e", "sh", "-c", run]));
        candidates.Add(("wezterm", run is null ? ["start", "--cwd", dir] : ["start", "--cwd", dir, "sh", "-c", run]));
        candidates.Add(("foot", run is null ? ["-D", dir] : ["-D", dir, "sh", "-c", run]));
        candidates.Add(("gnome-terminal", run is null ? ["--working-directory=" + dir] : ["--working-directory=" + dir, "--", "sh", "-c", run]));
        candidates.Add(("konsole", run is null ? ["--workdir", dir] : ["--workdir", dir, "-e", "sh", "-c", run]));
        candidates.Add(("xfce4-terminal", run is null ? ["--working-directory=" + dir] : ["--working-directory=" + dir, "-x", "sh", "-c", run]));
        candidates.Add(("xterm", run is null ? [] : ["-e", "sh", "-c", run]));
        foreach (var (exe, args) in candidates)
        {
            try
            {
                var psi = new ProcessStartInfo(exe) { UseShellExecute = false, WorkingDirectory = dir };
                foreach (var a in args) psi.ArgumentList.Add(a);
                Process.Start(psi)?.Dispose();
                return;
            }
            catch
            {
                // not installed: try the next one
            }
        }
    }

    // ------------------------------------------------------------------ Depurar

    [RelayCommand]
    private void OpenGameLog() => OpenTextAsFile("assetscraft-jogo.log", GameLog);

    private static void OpenTextAsFile(string name, string text)
    {
        if (string.IsNullOrEmpty(text)) return;
        var file = Path.Combine(Path.GetTempPath(), name);
        File.WriteAllText(file, text);
        ProjectViewModel.OpenWithSystem(file);
    }

    // ------------------------------------------------------------------ Ajuda

    public static string AppVersion =>
        typeof(MainWindowViewModel).Assembly.GetName().Version is { } v ? $"{v.Major}.{v.Minor}.{v.Build}" : "?";

    [RelayCommand]
    private Task ShowShortcuts() => ShowInfo?.Invoke("Atalhos de teclado", ShortcutsText) ?? Task.CompletedTask;

    [RelayCommand]
    private Task ShowAbout() => ShowInfo?.Invoke("Sobre o Tecelume",
        $"Tecelume {AppVersion}\n\nCrie os assets do seu jogo e programe-o conversando com o Claude Code ou o ChatGPT (Codex).\n" +
        $".NET {Environment.Version} · {System.Runtime.InteropServices.RuntimeInformation.OSDescription}") ?? Task.CompletedTask;

    public const string ShortcutsText =
        "Geral\n" +
        "  Ctrl+N            Novo sprite\n" +
        "  Ctrl+Shift+M      Novo mapa\n" +
        "  Ctrl+Shift+N      Nova conversa de código\n" +
        "  Ctrl+O            Abrir pasta do jogo\n" +
        "  Ctrl+Shift+O      Abrir arquivo em aba\n" +
        "  Ctrl+W            Fechar aba (botão do meio também)\n" +
        "  Ctrl+Tab          Próxima aba (Shift = anterior)\n" +
        "  Ctrl+Alt+L        Painel Arquivos\n" +
        "  Ctrl+Alt+D        Ferramentas de desenvolvimento\n" +
        "  Ctrl+Alt+C        Commit…\n" +
        "  Ctrl+0            Alterações do Git\n" +
        "  Ctrl+E            Editor de pixels da versão\n" +
        "  Ctrl+K            Buscar na lista\n" +
        "  F2                Renomear\n" +
        "  Ctrl+1 / Ctrl+2   Assets / Desenvolvimento\n" +
        "  Ctrl+PgDn / PgUp  Próximo / anterior da lista\n" +
        "  Ctrl+B            Mostrar/ocultar barra lateral\n" +
        "  F11               Tela cheia\n" +
        "  Ctrl+`            Terminal na pasta do jogo\n" +
        "  Ctrl+Q            Sair\n\n" +
        "Jogo\n" +
        "  F5                Executar / reiniciar o jogo\n" +
        "  Shift+F5          Parar o jogo\n" +
        "  Ctrl+Shift+E      Enviar ao jogo\n\n" +
        "Agente\n" +
        "  Enter             Enviar mensagem\n" +
        "  Esc               Parar o agente\n" +
        "  Ctrl+R            Atualizar arquivos\n\n" +
        "Mapa (como no Tiled; com o mouse sobre o mapa)\n" +
        "  B T F P E         Carimbo, terreno, balde, forma, borracha\n" +
        "  R W S             Seleção retangular, varinha mágica, mesmo tile\n" +
        "  C                 Caixa de colisão (na vista Colisão)\n" +
        "  D / X Y / Z       Aleatório / espelhar / girar o carimbo\n" +
        "  Botão direito     Capturar área (carimbo) · pegar terreno\n" +
        "  Ctrl+A / Ctrl+I   Selecionar tudo / inverter\n" +
        "  Ctrl+C X V        Copiar, recortar, colar (Shift = no lugar)\n" +
        "  1–9 / Ctrl+1–9    Carimbo rápido / guardar\n" +
        "  H                 Destacar a camada atual\n" +
        "  Ctrl+PgUp / PgDn  Camada de cima / de baixo\n" +
        "  Ctrl+roda, + −    Zoom · Ctrl+0 real · Ctrl+/ ajustar\n" +
        "  Roda / setas      Rolar · Shift+roda para o lado\n" +
        "  Espaço+arrastar   Mover (ou botão do meio)\n" +
        "  Ctrl+G            Grade · Alt+C copia a coordenada\n" +
        "  Ctrl+Z / Ctrl+Y   Desfazer / refazer\n" +
        "  Ctrl+S            Salvar o mapa (map.json, jogo e colisão)";
}
