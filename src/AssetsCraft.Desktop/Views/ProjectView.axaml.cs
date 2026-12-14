using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using AssetsCraft.Desktop.ViewModels;

namespace AssetsCraft.Desktop.Views;

public partial class ProjectView : UserControl
{
    private ProjectViewModel? _vm;

    public ProjectView()
    {
        InitializeComponent();

        // Tunnel so Enter is seen before the multi-line TextBox inserts a newline.
        InputBox.AddHandler(KeyDownEvent, OnInputKeyDown, RoutingStrategies.Tunnel);

        // Files dropped anywhere (chat or result panel) become attachments of the next message.
        AddHandler(DragDrop.DragOverEvent, (_, e) => e.DragEffects = DragDropEffects.Copy);
        AddHandler(DragDrop.DropEvent, OnDropReference);

        MessagesScroll.ScrollChanged += (_, _) => UpdateStickyPrompt();

        // right click on a map cell: edit the tile (studio), paint with it, quote it
        MapView.CellMenuRequested += (canvas, x, y, at) =>
        {
            if (_vm is not null) MapCellMenu.Show(canvas, _vm, x, y, at);
        };
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_vm is not null)
        {
            _vm.MessagesUpdated -= ScrollToEnd;
            _vm.RequestComposerFocus = null;
        }
        _vm = DataContext as ProjectViewModel;
        if (_vm is not null)
        {
            _vm.MessagesUpdated += ScrollToEnd;
            _vm.RequestComposerFocus = () =>
            {
                InputBox.Focus();
                InputBox.CaretIndex = InputBox.Text?.Length ?? 0;
            };
            ScrollToEnd();
        }
        // docked panes: maps need room (the map is the document, the chat a tool pane); otherwise the chat is the
        // document and the versions / repository pane sits beside it. Each kind remembers its own layout.
        ConfigureDock();
        if (_vm?.IsDev == true) _vm.RefreshDevChangesCommand.Execute(null);
    }

    /// <summary>Only the chat (inside the Desenvolvimento tab, where the agent's chat is the document).</summary>
    public static readonly StyledProperty<bool> ChatOnlyProperty = AvaloniaProperty.Register<ProjectView, bool>(nameof(ChatOnly));

    public bool ChatOnly
    {
        get => GetValue(ChatOnlyProperty);
        set => SetValue(ChatOnlyProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == ChatOnlyProperty) ConfigureDock();
    }

    private void ConfigureDock()
    {
        if (ChatOnly) Dock.Configure("project-chat", "chat", ["chat"]);
        else if (_vm?.IsMap == true) Dock.Configure("project-map", "map", ["chat", "map"]);
        else if (_vm?.IsDev == true) Dock.Configure("project-dev", "chat", ["chat", "dev"]);
        else if (_vm is not null) Dock.Configure("project-asset", "chat", ["chat", "versions"]);
    }

    private void ScrollToEnd()
    {
        // Only follow the conversation when the user is already near the bottom.
        var sv = MessagesScroll;
        var nearBottom = sv.Offset.Y + sv.Viewport.Height >= sv.Extent.Height - 160;
        if (nearBottom || sv.Extent.Height <= sv.Viewport.Height)
            Dispatcher.UIThread.Post(() => sv.ScrollToEnd(), DispatcherPriority.Background);
    }

    private Control? _stickyTarget;

    /// <summary>
    /// Scrolled up, the last prompt whose bubble has left the top of the chat pins there (two lines);
    /// a click scrolls back to it so the whole message can be read.
    /// </summary>
    private void UpdateStickyPrompt()
    {
        var sv = MessagesScroll;
        Control? target = null;
        string? text = null;
        foreach (var c in MessagesList.GetRealizedContainers())
        {
            if (c.DataContext is not UserMessageViewModel user || !c.IsVisible) continue;
            if (c.TranslatePoint(new Point(0, c.Bounds.Height), sv) is not { } bottom) continue;
            if (bottom.Y > 0) break; // this one (and every later one) is still on screen
            target = c;
            text = user.Text;
        }
        // nothing to pin at the very end of the conversation either: the last answer is right there
        var atEnd = sv.Offset.Y + sv.Viewport.Height >= sv.Extent.Height - 4;
        _stickyTarget = atEnd ? null : target;
        StickyPrompt.IsVisible = _stickyTarget is not null && !string.IsNullOrWhiteSpace(text);
        if (StickyPrompt.IsVisible)
            StickyPromptText.Text = string.Join(' ', text!.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    }

    private void OnStickyPromptClick(object? sender, RoutedEventArgs e)
    {
        if (_stickyTarget?.TranslatePoint(new Point(0, 0), MessagesScroll) is not { } top) return;
        var sv = MessagesScroll;
        sv.Offset = new Vector(sv.Offset.X, Math.Max(0, sv.Offset.Y + top.Y - 12));
    }

    private void OnInputKeyDown(object? sender, KeyEventArgs e)
    {
        // Ctrl+V / Shift+Insert: a print or copied files become attachments; plain text pastes as usual
        if (_vm is not null && (e.Key == Key.V && e.KeyModifiers.HasFlag(KeyModifiers.Control) ||
                                e.Key == Key.Insert && e.KeyModifiers.HasFlag(KeyModifiers.Shift)))
        {
            e.Handled = true;
            _ = PasteAsync();
            return;
        }
        // Enter sends; Shift+Enter inserts a line break (handled by the TextBox itself)
        if (e.Key == Key.Enter && !e.KeyModifiers.HasFlag(KeyModifiers.Shift) && _vm is not null)
        {
            e.Handled = true;
            if (_vm.SendCommand.CanExecute(null)) _vm.SendCommand.Execute(null);
        }
    }

    private Window? Owner => TopLevel.GetTopLevel(this) as Window;

    private async Task PasteAsync()
    {
        var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
        if (clipboard is null || _vm is null) { InputBox.Paste(); return; }
        try
        {
            // files copied in the file manager
            if (await clipboard.TryGetFilesAsync() is { Length: > 0 } items)
            {
                var paths = items.Select(i => i.TryGetLocalPath()).OfType<string>().Where(File.Exists).ToList();
                if (paths.Count > 0)
                {
                    _vm.AddAttachments(paths);
                    return;
                }
            }
            // an image (print screen, copied from a browser or an editor): saved as PNG and attached
            if (await clipboard.TryGetBitmapAsync() is { } bitmap)
            {
                using (bitmap)
                {
                    var dir = Path.Combine(Path.GetTempPath(), "assetscraft-paste");
                    Directory.CreateDirectory(dir);
                    var file = Path.Combine(dir, $"print-{DateTime.Now:yyyyMMdd-HHmmss}.png");
                    for (var i = 2; File.Exists(file); i++) file = Path.Combine(dir, $"print-{DateTime.Now:yyyyMMdd-HHmmss}-{i}.png");
                    bitmap.Save(file);
                    _vm.AddAttachments([file]);
                }
                return;
            }
        }
        catch
        {
            // clipboard formats vary per platform: fall back to a normal text paste
        }
        InputBox.Paste();
    }

    private async void OnDeleteSpriteClick(object? sender, RoutedEventArgs e)
    {
        if (_vm?.SelectedSprite is not { } sprite || Owner is not { } owner) return;
        if (!await ConfirmDialog.AskAsync(owner, $"Excluir a versão {sprite.VersionLabel}?", _vm.DeleteSpritePrompt(sprite), "Excluir versão")) return;
        _vm.DeleteSprite(sprite);
    }

    private async void OnDeleteAssetClick(object? sender, RoutedEventArgs e)
    {
        if (_vm is null || (sender as Control)?.DataContext is not MediaFile asset || Owner is not { } owner) return;
        if (!await ConfirmDialog.AskAsync(owner, $"Remover o asset “{asset.Name}”?", _vm.DeleteAssetPrompt(asset), "Remover")) return;
        _vm.DeleteAsset(asset);
    }

    private async void OnSavePngClick(object? sender, RoutedEventArgs e)
    {
        if (_vm?.SelectedSprite is { } sprite) await SaveCopyAsync(sprite.FullPath, sprite.Title + ".png", "Salvar folha de sprites (PNG)");
    }

    private async void OnSaveGifClick(object? sender, RoutedEventArgs e)
    {
        if ((sender as Control)?.DataContext is MediaFile gif) await SaveCopyAsync(gif.FullPath, gif.Name, "Salvar GIF");
    }

    private async Task SaveCopyAsync(string source, string suggested, string title)
    {
        var top = TopLevel.GetTopLevel(this);
        if (top is null || _vm is null) return;
        var file = await top.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = title,
            SuggestedFileName = suggested,
            DefaultExtension = System.IO.Path.GetExtension(source).TrimStart('.'),
            ShowOverwritePrompt = true,
        });
        if (file?.TryGetLocalPath() is not { } dest) return;
        await _vm.ExportFileAsync(source, dest);
    }

    private void OnModelPicked(object? sender, RoutedEventArgs e)
    {
        if (_vm is null || (sender as Control)?.DataContext is not ModelChoice choice) return;
        _vm.SelectModel(choice);
        ModelButton.Flyout?.Hide();
    }

    private async void OnAttach(object? sender, RoutedEventArgs e)
    {
        var top = TopLevel.GetTopLevel(this);
        if (top is null || _vm is null) return;
        var files = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Anexar ao pedido",
            AllowMultiple = true,
            FileTypeFilter =
            [
                new FilePickerFileType("Imagem, sprite, vídeo, PDF, texto ou pasta zipada")
                {
                    Patterns = ["*.png", "*.jpg", "*.jpeg", "*.gif", "*.webp", "*.bmp", "*.svg", "*.aseprite", "*.ase",
                                "*.mp4", "*.mov", "*.webm", "*.mkv", "*.avi", "*.m4v",
                                "*.pdf", "*.txt", "*.md", "*.json", "*.csv", "*.zip"],
                },
                FilePickerFileTypes.All,
            ],
        });
        _vm.AddAttachments(files.Select(f => f.TryGetLocalPath()).OfType<string>());
        InputBox.Focus();
    }

    private void OnDropReference(object? sender, DragEventArgs e)
    {
        if (_vm is null || e.Data.GetFiles() is not { } files) return;
        _vm.AddAttachments(files.Select(f => f.TryGetLocalPath()).OfType<string>().Where(File.Exists));
        e.Handled = true;
    }

    /// <summary>Exports PNG + JSON + GIFs of the selected version into a folder (named after the sprite).</summary>
    private async void OnExport(object? sender, RoutedEventArgs e)
    {
        var top = TopLevel.GetTopLevel(this);
        if (top is null || _vm?.SelectedSprite is null) return;
        var folders = await top.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = $"Exportar “{_vm.SuggestedExportName}” (PNG + JSON + GIFs) para a pasta…",
            AllowMultiple = false,
        });
        if (folders.FirstOrDefault()?.TryGetLocalPath() is not { } dest) return;
        await _vm.ExportSelectedAsync(dest, withGifs: true);
    }

    private async void OnMapPreview(object? sender, RoutedEventArgs e)
    {
        if (_vm?.Map is not { } map || _vm.SelectedSprite is not { } version || Owner is not { } owner) return;
        await new MapWindow(_vm, $"{version.Title} · {version.VersionLabel}").ShowDialog(owner);
    }

    /// <summary>Map PNG + every file in the game's format into a folder.</summary>
    private async void OnExportMap(object? sender, RoutedEventArgs e)
    {
        var top = TopLevel.GetTopLevel(this);
        if (top is null || _vm?.SelectedSprite is null) return;
        var folders = await top.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = $"Exportar o mapa “{_vm.SuggestedExportName}” para a pasta…",
            AllowMultiple = false,
        });
        if (folders.FirstOrDefault()?.TryGetLocalPath() is not { } dest) return;
        await _vm.ExportMapFilesAsync(dest);
    }

    private async void OnPreview(object? sender, RoutedEventArgs e)
    {
        if (_vm?.Sheet is not { } sheet || _vm.SelectedSprite is not { } sprite || Owner is not { } owner) return;
        await new PreviewWindow(sheet, sprite.Name, _vm.SelectedAnimation).ShowDialog(owner);
    }
}
