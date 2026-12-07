using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AssetsCraft.Desktop.ViewModels;

/// <summary>A text file open in a tab (code, json, md…): edit, Ctrl+S saves, closing with changes asks first.</summary>
public sealed partial class TextFileDocument : DocumentViewModel
{
    public const long MaxBytes = 2 * 1024 * 1024;

    private readonly MainWindowViewModel _owner;
    private string _saved = "";
    private bool _loading;

    public TextFileDocument(string path, MainWindowViewModel owner)
    {
        Path = path;
        _owner = owner;
        Title = System.IO.Path.GetFileName(path);
        ToolTip = path;
        Load();
    }

    public string Path { get; }
    public override string Key => "file:" + Path;

    public override string IconData => System.IO.Path.GetExtension(Path).ToLowerInvariant() switch
    {
        ".cs" => "M5,4 l-4,4 l4,4 M11,4 l4,4 l-4,4",
        ".json" => "M5,2 c-2,0 -2,1 -2,3 c0,2 -1,3 -2,3 c1,0 2,1 2,3 c0,2 0,3 2,3 M11,2 c2,0 2,1 2,3 c0,2 1,3 2,3 c-1,0 -2,1 -2,3 c0,2 0,3 -2,3",
        _ => "M3,1 h7 l3,3 v11 h-10 z M5,7 h6 M5,10 h6 M5,13 h4",
    };

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LineCount), nameof(InfoText))]
    private string _text = "";

    /// <summary>Why the file can't be edited here (too big, binary, unreadable); null when it can.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanEdit))]
    private string? _blockedReason;

    [ObservableProperty] private string? _status;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(InfoText))]
    private int _caretLine = 1;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(InfoText))]
    private int _caretColumn = 1;

    public bool CanEdit => BlockedReason is null;
    public int LineCount => Text.Length == 0 ? 1 : Text.Count(c => c == '\n') + 1;
    public string InfoText => $"Ln {CaretLine}, Col {CaretColumn} · {LineCount} linhas · {System.IO.Path.GetExtension(Path).TrimStart('.').ToUpperInvariant()}";

    partial void OnTextChanged(string value)
    {
        if (!_loading) IsDirty = value != _saved;
    }

    /// <summary>No NUL bytes in the first 8 KB and not too big: worth opening as text.</summary>
    public static bool LooksLikeText(string path)
    {
        try
        {
            var info = new FileInfo(path);
            if (info.Length > MaxBytes) return true; // opens with the "too big" message and the system-app button
            using var f = File.OpenRead(path);
            var buf = new byte[Math.Min(8192, (int)info.Length)];
            var n = f.Read(buf, 0, buf.Length);
            for (var i = 0; i < n; i++)
                if (buf[i] == 0) return false;
            return true;
        }
        catch
        {
            return false;
        }
    }

    private void Load()
    {
        _loading = true;
        try
        {
            var info = new FileInfo(Path);
            if (info.Length > MaxBytes)
            {
                BlockedReason = $"Arquivo grande demais para o editor ({PendingAttachment.FormatSize(info.Length)}; limite 2 MB).";
                Text = "";
            }
            else if (!LooksLikeText(Path))
            {
                BlockedReason = "Arquivo binário: abra no app padrão.";
                Text = "";
            }
            else
            {
                BlockedReason = null;
                Text = File.ReadAllText(Path);
            }
            _saved = Text;
            IsDirty = false;
            Status = null;
        }
        catch (Exception ex)
        {
            BlockedReason = $"Não deu para ler: {ex.Message}";
        }
        finally
        {
            _loading = false;
        }
    }

    [RelayCommand]
    public void Save()
    {
        if (!CanEdit || !IsDirty) return;
        try
        {
            File.WriteAllText(Path, Text);
            _saved = Text;
            IsDirty = false;
            Status = $"Salvo às {DateTime.Now:HH:mm:ss}";
        }
        catch (Exception ex)
        {
            Status = $"Falha ao salvar: {ex.Message}";
        }
    }

    [RelayCommand]
    private async Task Reload()
    {
        if (IsDirty && _owner.Confirm is { } confirm &&
            !await confirm("Recarregar do disco?", $"As alterações não salvas em {Title} serão perdidas.", "Recarregar"))
            return;
        Load();
    }

    [RelayCommand]
    private void OpenWithSystem() => ProjectViewModel.OpenWithSystem(Path);

    [RelayCommand]
    private void ShowInFolder() => ProjectViewModel.OpenWithSystem(System.IO.Path.GetDirectoryName(Path)!);

    public override async Task<bool> CanCloseAsync()
    {
        if (!IsDirty) return true;
        if (_owner.Confirm is not { } confirm) return true;
        return await confirm($"Fechar {Title} sem salvar?", "As alterações feitas neste arquivo serão perdidas.", "Fechar sem salvar");
    }
}
