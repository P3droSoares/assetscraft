using Avalonia.Controls;
using Avalonia.Platform.Storage;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AssetsCraft.Desktop.ViewModels;

namespace AssetsCraft.Desktop.Views;

public partial class MainWindow : Window
{
    private MainWindowViewModel? _vm;

    public MainWindow()
    {
        InitializeComponent();
        MainDock.Configure("main", "content");
        SyncThemeMenu();
        Appearance.Changed += SyncThemeMenu;
        // Ctrl+Tab / Ctrl+Shift+Tab switch tabs (tunnel: before focus navigation eats Tab)
        AddHandler(KeyDownEvent, (_, e) =>
        {
            if (_vm is null || e.Key != Key.Tab || !e.KeyModifiers.HasFlag(KeyModifiers.Control)) return;
            _vm.StepDocumentCommand.Execute(e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? "-1" : "1");
            e.Handled = true;
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        // debug only (ASSETSCRAFT_DEBUG_PLAYER=<dir>): render this window to a PNG — no screen capture involved
        if (Environment.GetEnvironmentVariable("ASSETSCRAFT_DEBUG_PLAYER") is { Length: > 0 } dir)
        {
            Opened += async (_, _) =>
            {
                if (Environment.GetEnvironmentVariable("ASSETSCRAFT_DEBUG_TALL") is not null) Height = 1900;
                await System.Threading.Tasks.Task.Delay(3000);
                // debug only: open a tool tab before the snapshot (paint | devtools | pixels)
                switch (Environment.GetEnvironmentVariable("ASSETSCRAFT_DEBUG_OPEN"))
                {
                    case "paint": _vm?.OpenMapPainterForCurrentCommand.Execute(null); break;
                    case "devtools": _vm?.OpenDevToolsTabCommand.Execute(null); break;
                    case "git": _vm?.ShowGitChangesPane(); _vm?.OpenGitRepositoryTabCommand.Execute(null); break;
                    case "pixels": _vm?.DebugOpenAnyPixelEditor(); break;
                    case "collision": _vm?.DebugOpenMapTool("collision"); break;
                    case "mappaint": _vm?.DebugOpenMapTool("paint"); break;
                    case "relief": _vm?.DebugOpenMapTool("relief"); break;
                    case "library-sprites":
                        if (_vm?.Library.Chips.FirstOrDefault(c => c.Kind == AssetsCraft.Core.Library.LibraryKind.Sprite) is { } chip)
                        {
                            _vm.Library.SelectedChip = chip;
                            _vm.Library.Filter = "player";
                        }
                        break;
                }
                await System.Threading.Tasks.Task.Delay(5000);
                if (Environment.GetEnvironmentVariable("ASSETSCRAFT_DEBUG_TALL") is not null)
                {
                    foreach (var sv in this.GetVisualDescendants().OfType<ScrollViewer>().Where(v => v.Name == "SideScroll")) sv.ScrollToEnd();
                    await System.Threading.Tasks.Task.Delay(500);
                }
                var size = new Avalonia.PixelSize((int)Bounds.Width, (int)Bounds.Height);
                using var rtb = new Avalonia.Media.Imaging.RenderTargetBitmap(size);
                rtb.Render(this);
                rtb.Save(System.IO.Path.Combine(dir, "window.png"));
            };
        }
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_vm is not null)
        {
            _vm.RenameStarted -= FocusRenameBox;
            _vm.FocusComposerRequested -= FocusComposer;
        }
        _vm = DataContext as MainWindowViewModel;
        if (_vm is null) return;
        _vm.Confirm = (title, body, confirm) => ConfirmDialog.AskAsync(this, title, body, confirm);
        _vm.PickFolder = PickGameFolderAsync;
        _vm.ShowSettings = settings => new GameSettingsDialog(settings).ShowDialog(this);
        _vm.RenameStarted += FocusRenameBox;
        _vm.FocusComposerRequested += FocusComposer;
        _vm.ExitRequested = Close;
        _vm.FullScreenRequested = () => WindowState = WindowState == WindowState.FullScreen ? WindowState.Maximized : WindowState.FullScreen;
        _vm.SearchFocusRequested = () => Dispatcher.UIThread.Post(() => { SearchBox.Focus(); SearchBox.SelectAll(); }, DispatcherPriority.Input);
        _vm.ShowInfo = (title, body) => ConfirmDialog.InfoAsync(this, title, body);
        _vm.ShowCommitDialog = path => CommitDialog.ShowAsync(this, path);
        RecentGamesMenu.SubmenuOpened -= OnRecentGamesOpened;
        RecentGamesMenu.SubmenuOpened += OnRecentGamesOpened;
        RecentGamesMenu.ItemsSource = new[] { new MenuItem { Header = "…" } };
    }

    /// <summary>Arquivo › Projetos recentes: one item per linked game, built when the submenu opens.</summary>
    private void OnRecentGamesOpened(object? sender, RoutedEventArgs e)
    {
        if (_vm is null) return;
        RecentGamesMenu.ItemsSource = _vm.Games.Count == 0
            ? new[] { new MenuItem { Header = "Nenhum projeto vinculado", IsEnabled = false } }
            : _vm.Games.Select(g => new MenuItem
            {
                Header = g.Name + "   " + g.Path,
                Command = _vm.SelectGameCommand,
                CommandParameter = g,
                ToggleType = MenuItemToggleType.Radio,
                IsChecked = g == _vm.ActiveGame,
            }).ToArray();
    }

    /// <summary>Left click activates the tab; middle click closes it (as in Visual Studio).</summary>
    private void OnTabPressed(object? sender, PointerPressedEventArgs e)
    {
        if (_vm is null || (sender as Control)?.DataContext is not DocumentViewModel doc) return;
        var props = e.GetCurrentPoint(sender as Control).Properties;
        if (props.IsLeftButtonPressed) _vm.ActiveDocument = doc;
    }

    private void OnTabReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (_vm is null || (sender as Control)?.DataContext is not DocumentViewModel doc) return;
        if (e.InitialPressMouseButton == MouseButton.Middle) _vm.CloseDocumentCommand.Execute(doc);
    }

    /// <summary>Arquivo › Abrir arquivo…: any file of the game opens in a tab (text, image).</summary>
    private async void OnOpenFileMenu(object? sender, RoutedEventArgs e)
    {
        if (_vm?.ActiveGame is not { } game) return;
        var start = await StorageProvider.TryGetFolderFromPathAsync(game.Path);
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Abrir arquivo",
            AllowMultiple = true,
            SuggestedStartLocation = start,
        });
        foreach (var f in files)
            if (f.TryGetLocalPath() is { } path) _vm.OpenFileDocument(path);
    }

    private void OnSearchKeyDown(object? sender, KeyEventArgs e)
    {
        if (_vm is null) return;
        if (e.Key == Key.Escape)
        {
            _vm.AssetFilter = "";
            e.Handled = true;
        }
        else if (e.Key is Key.Enter or Key.Down && _vm.Assets.Count > 0)
        {
            _vm.SelectedAsset = _vm.Assets[0];
            FocusComposer();
            e.Handled = true;
        }
    }

    /// <summary>
    /// Window-wide shortcuts of the menu bar. Plain letters (P) and editing keys only act when no text box has
    /// focus, so typing in the chat is never hijacked.
    /// </summary>
    private void SyncThemeMenu()
    {
        ThemeLightItem.IsChecked = Appearance.Current == Appearance.Mode.Light;
        ThemeDarkItem.IsChecked = Appearance.Current == Appearance.Mode.Dark;
        ThemeSystemItem.IsChecked = Appearance.Current == Appearance.Mode.System;
    }

    private void OnThemeLight(object? sender, RoutedEventArgs e) => Appearance.Set(Appearance.Mode.Light);
    private void OnThemeDark(object? sender, RoutedEventArgs e) => Appearance.Set(Appearance.Mode.Dark);
    private void OnThemeSystem(object? sender, RoutedEventArgs e) => Appearance.Set(Appearance.Mode.System);
    private void OnToggleTheme(object? sender, RoutedEventArgs e) => Appearance.Toggle();

    private bool _closeAnswered;

    /// <summary>Like Tiled: map edits not saved yet (Ctrl+S) are offered for saving before the app closes.</summary>
    protected override async void OnClosing(WindowClosingEventArgs e)
    {
        base.OnClosing(e);
        if (e.Cancel || _closeAnswered || _vm?.UnsavedMaps() is not { Count: > 0 } unsaved) return;
        e.Cancel = true;
        var names = string.Join(", ", unsaved.Select(c => c.Project.Name));
        var choice = await ConfirmDialog.AskSaveAsync(this, "Salvar as mudanças no mapa?",
            $"Há pintura ou colisão não salva em: {names}. Descartar perde essas mudanças.");
        if (choice is null) return;
        if (choice == true)
            foreach (var conv in unsaved)
                if (!await conv.SaveMapAsync()) return;   // could not save: stay open (the map's status line says why)
        _closeAnswered = true;
        Close();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled || _vm is not { } vm) return;
        var ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control);
        var shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        var typing = FocusManager?.GetFocusedElement() is TextBox;
        var conv = vm.Conv;

        bool Run(System.Windows.Input.ICommand? command, object? parameter = null)
        {
            if (command?.CanExecute(parameter) == true) command.Execute(parameter);
            return true;
        }

        if (ctrl && e.KeyModifiers.HasFlag(KeyModifiers.Alt))
        {
            e.Handled = e.Key switch
            {
                Key.D => Run(vm.OpenDevToolsTabCommand),
                Key.L => Run(vm.ShowFilesPaneCommand),
                Key.C => Run(vm.CommitChangesCommand),
                _ => false,
            };
            return;
        }
        if (ctrl && shift && e.Key == Key.L)
        {
            Appearance.Toggle();
            e.Handled = true;
            return;
        }
        if (ctrl && shift && e.Key == Key.O)
        {
            OnOpenFileMenu(null, new RoutedEventArgs());
            e.Handled = true;
            return;
        }
        e.Handled = (e.Key, ctrl, shift) switch
        {
            (Key.W, true, false) => Run(vm.CloseDocumentCommand, null),
            (Key.E, true, false) => Run(vm.OpenPixelEditorForCurrentCommand),
            (Key.F4, true, false) => Run(vm.CloseDocumentCommand, null),
            (Key.F5, false, false) => Run(vm.RunGameCommand),
            (Key.F5, false, true) => Run(vm.StopGameCommand),
            (Key.F1, false, false) => Run(vm.ShowShortcutsCommand),
            (Key.F2, false, false) when !typing => Run(vm.RenameSelectedCommand),
            (Key.F11, false, false) => Run(vm.ToggleFullScreenCommand),
            (Key.N, true, false) => Run(vm.NewKindCommand, "Sprite"),
            (Key.M, true, true) => Run(vm.NewKindCommand, "Map"),
            (Key.N, true, true) => Run(vm.NewDevCommand),
            (Key.O, true, false) => Run(vm.OpenGameFolderCommand),
            (Key.K, true, false) => Run(vm.FocusSearchCommand),
            (Key.B, true, false) => Run(vm.ToggleSidebarCommand),
            (Key.Q, true, false) => Run(vm.ExitCommand),
            (Key.D0, true, false) => Run(vm.ShowGitChangesPaneCommand),
            (Key.D1, true, false) => Run(vm.ShowSectionCommand, "0"),
            (Key.D2, true, false) => Run(vm.ShowSectionCommand, "1"),
            (Key.PageDown, true, false) => Run(vm.StepAssetCommand, "1"),
            (Key.PageUp, true, false) => Run(vm.StepAssetCommand, "-1"),
            (Key.OemTilde, true, false) => Run(vm.OpenTerminalCommand),
            (Key.R, true, false) when conv is not null => Run(conv.RefreshFilesCommand),
            (Key.E, true, true) when conv is not null => Run(conv.SendToGameCommand),
            (Key.S, true, false) when conv is { IsMap: true } => Run(conv.SaveMapCommand),
            (Key.Escape, false, false) when conv is { IsBusy: true } => Run(conv.StopCommand),
            _ => false,
        };
    }

    private async Task<string?> PickGameFolderAsync()
    {
        var folders = await StorageProvider.OpenFolderPickerAsync(new Avalonia.Platform.Storage.FolderPickerOpenOptions
        {
            Title = "Pasta do projeto do jogo (ex.: a pasta do .csproj MonoGame)",
            AllowMultiple = false,
        });
        return folders.FirstOrDefault()?.TryGetLocalPath();
    }

    private void OnGamePicked(object? sender, RoutedEventArgs e)
    {
        if (_vm is null || (sender as Control)?.DataContext is not AssetsCraft.Core.Projects.GameProject game) return;
        GameButton.Flyout?.Hide();
        _vm.SelectGameCommand.Execute(game);
    }

    private void OnLinkGame(object? sender, RoutedEventArgs e)
    {
        GameButton.Flyout?.Hide();
        _vm?.LinkGameCommand.Execute(null);
    }

    private void OnUnlinkGame(object? sender, RoutedEventArgs e)
    {
        GameButton.Flyout?.Hide();
        _vm?.UnlinkGameCommand.Execute(null);
    }

    private void FocusComposer() => Dispatcher.UIThread.Post(() =>
        this.GetVisualDescendants().OfType<TextBox>().FirstOrDefault(t => t.Name == "InputBox")?.Focus(),
        DispatcherPriority.Background);

    private void OnNewPicked(object? sender, RoutedEventArgs e)
    {
        if (_vm is null || (sender as Control)?.DataContext is not NewAssetChoice choice) return;
        NewButton.Flyout?.Hide();
        _vm.NewAssetCommand.Execute(choice);
    }

    /// <summary>Focuses and selects the inline rename box of the asset being renamed.</summary>
    private void FocusRenameBox(AssetItem item)
    {
        Dispatcher.UIThread.Post(() =>
        {
            var box = this.GetVisualDescendants()
                .OfType<TextBox>()
                .FirstOrDefault(t => t.Classes.Contains("rename") && t.DataContext == item);
            if (box is null) return;
            box.Focus();
            box.SelectAll();
        }, DispatcherPriority.Input);
    }

    private void OnRenameKeyDown(object? sender, KeyEventArgs e)
    {
        if (_vm is null || (sender as Control)?.DataContext is not AssetItem item) return;
        if (e.Key == Key.Enter)
        {
            _vm.CommitRename(item);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            _vm.CancelRename(item);
            e.Handled = true;
        }
    }

    private void OnRenameLostFocus(object? sender, RoutedEventArgs e)
    {
        if (_vm is not null && (sender as Control)?.DataContext is AssetItem item) _vm.CommitRename(item);
    }
}
