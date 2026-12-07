namespace AssetsCraft.Desktop.ViewModels;

/// <summary>Arquivos pane (file explorer) and the tabs it opens: text files in an editor, images in a viewer.</summary>
public sealed partial class MainWindowViewModel
{
    private FileExplorerViewModel? _files;

    public FileExplorerViewModel Files => _files ??= new FileExplorerViewModel(this);

    public static readonly HashSet<string> ImageExtensions = new(StringComparer.OrdinalIgnoreCase)
        { ".png", ".jpg", ".jpeg", ".gif", ".bmp", ".webp" };

    /// <summary>Opens a file in a tab: images in the viewer, text in the editor; anything else in the system's app.</summary>
    public void OpenFileDocument(string path)
    {
        if (!File.Exists(path)) return;
        var ext = Path.GetExtension(path);
        if (ImageExtensions.Contains(ext))
        {
            OpenDocument(new ImageFileDocument(path));
            return;
        }
        if (!TextFileDocument.LooksLikeText(path))
        {
            ProjectViewModel.OpenWithSystem(path);
            return;
        }
        OpenDocument(new TextFileDocument(path, this));
    }
}
