using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AssetsCraft.Desktop.ViewModels;

public sealed record ImageZoomChoice(double Value, string Label)
{
    public override string ToString() => Label;
}

/// <summary>An image open in a tab: pixel-sharp zoom on a checkerboard, size info.</summary>
public sealed partial class ImageFileDocument : DocumentViewModel
{
    public static readonly ImageZoomChoice[] ZoomChoices =
        [new(0, "Ajustar"), new(1, "100%"), new(2, "200%"), new(4, "400%"), new(8, "800%")];

    public ImageFileDocument(string path)
    {
        Path = path;
        Title = System.IO.Path.GetFileName(path);
        ToolTip = path;
        _zoom = ZoomChoices[0];
        Load();
    }

    public string Path { get; }
    public override string Key => "file:" + Path;
    public override string IconData => "M1,2 h14 v12 h-14 z M1,11 l4,-4 l4,4 l2,-2 l4,4";
    public IReadOnlyList<ImageZoomChoice> ZoomList => ZoomChoices;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasImage), nameof(InfoText), nameof(ScaledWidth), nameof(ScaledHeight))]
    private Bitmap? _image;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsFit), nameof(IsZoomed), nameof(ScaledWidth), nameof(ScaledHeight))]
    private ImageZoomChoice _zoom;

    [ObservableProperty] private string? _error;

    public bool HasImage => Image is not null;
    public bool IsFit => Zoom.Value == 0;
    public bool IsZoomed => !IsFit;
    public double ScaledWidth => (Image?.PixelSize.Width ?? 0) * Math.Max(1, Zoom.Value);
    public double ScaledHeight => (Image?.PixelSize.Height ?? 0) * Math.Max(1, Zoom.Value);

    public string InfoText
    {
        get
        {
            if (Image is not { } img) return "";
            long size = 0;
            try { size = new FileInfo(Path).Length; } catch { }
            return $"{img.PixelSize.Width}×{img.PixelSize.Height} px · {PendingAttachment.FormatSize(size)}";
        }
    }

    private void Load()
    {
        try
        {
            using var s = File.OpenRead(Path);
            var old = Image;
            Image = new Bitmap(s);
            old?.Dispose();
            Error = null;
        }
        catch (Exception ex)
        {
            Error = $"Não deu para abrir a imagem: {ex.Message}";
        }
    }

    [RelayCommand]
    private void Reload() => Load();

    [RelayCommand]
    private void SetZoom(string? value)
    {
        if (double.TryParse(value, System.Globalization.CultureInfo.InvariantCulture, out var v))
            Zoom = ZoomChoices.FirstOrDefault(z => z.Value == v) ?? Zoom;
    }

    [RelayCommand]
    private void OpenWithSystem() => ProjectViewModel.OpenWithSystem(Path);

    [RelayCommand]
    private void ShowInFolder() => ProjectViewModel.OpenWithSystem(System.IO.Path.GetDirectoryName(Path)!);

    public override void OnClosed() => Image?.Dispose();
}
