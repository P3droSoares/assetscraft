using Avalonia.Controls;
using Avalonia.Interactivity;

namespace AssetsCraft.Desktop.Views;

public partial class ConfirmDialog : Window
{
    public ConfirmDialog() => InitializeComponent();

    public ConfirmDialog(string title, string body, string confirmText) : this()
    {
        TitleText.Text = title;
        BodyText.Text = body;
        ConfirmButton.Content = confirmText;
    }

    public static Task<bool> AskAsync(Window owner, string title, string body, string confirmText) =>
        new ConfirmDialog(title, body, confirmText).ShowDialog<bool>(owner);

    /// <summary>Plain message (shortcuts, about): one OK button, monospace text so columns line up.</summary>
    public static Task InfoAsync(Window owner, string title, string body)
    {
        var d = new ConfirmDialog(title, body, "OK") { Width = 560 };
        d.CancelButton.IsVisible = false;
        d.BodyText.FontFamily = new Avalonia.Media.FontFamily("monospace");
        d.BodyText.FontSize = 12;
        d.BodyText.TextWrapping = Avalonia.Media.TextWrapping.NoWrap;
        return d.ShowDialog<bool>(owner);
    }

    /// <summary>Unsaved edits: true = save, false = discard, null = cancel (stay).</summary>
    public static async Task<bool?> AskSaveAsync(Window owner, string title, string body)
    {
        var d = new ConfirmDialog(title, body, "Salvar") { Width = 480 };
        d.DiscardButton.IsVisible = true;
        await d.ShowDialog<bool>(owner);
        return d._choice;
    }

    private bool? _choice;

    private void OnConfirm(object? sender, RoutedEventArgs e)
    {
        _choice = true;
        Close(true);
    }

    private void OnDiscard(object? sender, RoutedEventArgs e)
    {
        _choice = false;
        Close(false);
    }

    private void OnCancel(object? sender, RoutedEventArgs e) => Close(false);
}
