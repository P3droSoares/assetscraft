using CommunityToolkit.Mvvm.Input;
using AssetsCraft.Core.Projects;

namespace AssetsCraft.Desktop.ViewModels;

/// <summary>Editor de pixels (sprite/tile creator) tabs.</summary>
public sealed partial class MainWindowViewModel
{
    /// <summary>Opens (or activates) the pixel editor of a sprite, animation or tile conversation.</summary>
    public void OpenPixelEditor(ProjectViewModel conv) => OpenDocument(new PixelEditorDocument(conv, this));

    public static bool CanPixelEdit(ProjectViewModel? conv) =>
        conv is not null && conv.Project.Kind is AssetKind.Sprite or AssetKind.Animation or AssetKind.Tile;

    [RelayCommand]
    private void OpenPixelEditorForCurrent()
    {
        if (CanPixelEdit(Conv)) OpenPixelEditor(Conv!);
    }
}
