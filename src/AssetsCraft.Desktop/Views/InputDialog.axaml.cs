using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;

namespace AssetsCraft.Desktop.Views;

/// <summary>Asks for one line of text (new file name, rename…). Returns null when cancelled.</summary>
public partial class InputDialog : Window
{
    public InputDialog() => InitializeComponent();

    public InputDialog(string title, string label, string value) : this()
    {
        Title = title;
        TitleText.Text = title;
        LabelText.Text = label;
        ValueBox.Text = value;
        Opened += (_, _) => Dispatcher.UIThread.Post(() =>
        {
            ValueBox.Focus();
            // select the name without the extension, like file managers do
            var dot = value.LastIndexOf('.');
            ValueBox.SelectionStart = 0;
            ValueBox.SelectionEnd = dot > 0 ? dot : value.Length;
        }, DispatcherPriority.Input);
    }

    public static Task<string?> AskAsync(Window owner, string title, string label, string value) =>
        new InputDialog(title, label, value).ShowDialog<string?>(owner);

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            Close(ValueBox.Text ?? "");
        }
    }

    private void OnOk(object? sender, RoutedEventArgs e) => Close(ValueBox.Text ?? "");
    private void OnCancel(object? sender, RoutedEventArgs e) => Close(null);
}
