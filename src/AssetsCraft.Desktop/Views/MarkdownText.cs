using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Media;

namespace AssetsCraft.Desktop.Views;

/// <summary>
/// Minimal Markdown → Inlines for chat text: **bold**, `code`, # headings, - bullets, ``` fences.
/// Attach with <c>views:MarkdownText.Source="{Binding Text}"</c> on a SelectableTextBlock.
/// </summary>
public static partial class MarkdownText
{
    public static readonly AttachedProperty<string?> SourceProperty =
        AvaloniaProperty.RegisterAttached<SelectableTextBlock, string?>("Source", typeof(MarkdownText));

    static MarkdownText() =>
        SourceProperty.Changed.AddClassHandler<SelectableTextBlock>((tb, e) => Render(tb, e.NewValue as string));

    public static string? GetSource(SelectableTextBlock tb) => tb.GetValue(SourceProperty);
    public static void SetSource(SelectableTextBlock tb, string? value) => tb.SetValue(SourceProperty, value);

    private static readonly FontFamily Mono =
        new("Berkeley Mono, JetBrains Mono, IBM Plex Mono, Cascadia Mono, Consolas, DejaVu Sans Mono, monospace");

    /// <summary>Runs follow the theme (light / dark) through the host text block's resources.</summary>
    private static T Themed<T>(SelectableTextBlock tb, T run, string? fg, string? bg = null) where T : Inline
    {
        if (fg is not null) run.Bind(TextElement.ForegroundProperty, tb.GetResourceObservable(fg));
        if (bg is not null) run.Bind(TextElement.BackgroundProperty, tb.GetResourceObservable(bg));
        return run;
    }

    private static void Render(SelectableTextBlock tb, string? text)
    {
        var inlines = new InlineCollection();
        var lines = (text ?? "").Replace("\r\n", "\n").Split('\n');
        var inFence = false;

        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i];
            if (line.TrimStart().StartsWith("```"))
            {
                inFence = !inFence;
                continue;
            }

            if (inFence)
            {
                inlines.Add(Themed(tb, new Run(line) { FontFamily = Mono, FontSize = 12 }, "Fog", "CodeBg"));
            }
            else if (HeadingRe().Match(line) is { Success: true } h)
            {
                inlines.Add(Themed(tb, new Run(h.Groups[2].Value) { FontWeight = FontWeight.SemiBold }, "Paper"));
            }
            else
            {
                var bullet = BulletRe().Match(line);
                if (bullet.Success)
                {
                    inlines.Add(Themed(tb, new Run(bullet.Groups[1].Value + "•  "), "Fog"));
                    line = line[bullet.Length..];
                }
                AddSpans(tb, inlines, line);
            }

            if (i < lines.Length - 1) inlines.Add(new LineBreak());
        }

        tb.Inlines = inlines;
    }

    private static void AddSpans(SelectableTextBlock tb, InlineCollection inlines, string line)
    {
        var pos = 0;
        foreach (Match m in SpanRe().Matches(line))
        {
            if (m.Index > pos) inlines.Add(new Run(line[pos..m.Index]));
            if (m.Groups["code"].Success)
                inlines.Add(Themed(tb, new Run(m.Groups["code"].Value) { FontFamily = Mono, FontSize = 12.5 }, "Paper", "CodeBg"));
            else
                inlines.Add(Themed(tb, new Run(m.Groups["bold"].Value) { FontWeight = FontWeight.SemiBold }, "Paper"));
            pos = m.Index + m.Length;
        }
        if (pos < line.Length) inlines.Add(new Run(line[pos..]));
    }

    [GeneratedRegex(@"^(#{1,4})\s+(.*)$")]
    private static partial Regex HeadingRe();

    [GeneratedRegex(@"^(\s*)[-*]\s+")]
    private static partial Regex BulletRe();

    [GeneratedRegex(@"`(?<code>[^`]+)`|\*\*(?<bold>[^*]+)\*\*")]
    private static partial Regex SpanRe();
}
