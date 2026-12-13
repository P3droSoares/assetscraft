using System.Text.Json;

namespace AssetsCraft.Core.Claude;

public sealed record ModelOption(string? Id, string Label, string Description);

/// <summary>Models offered in the per-conversation picker. Id null = Claude Code's default model.</summary>
public static class ModelCatalog
{
    public const string Codex = "codex";

    public static bool IsCodex(string? id) => id == Codex || CodexModel(id) != null;

    public static string? CodexModel(string? id)
    {
        if (id?.StartsWith("codex:", StringComparison.Ordinal) != true) return null;
        var slug = id[6..];
        return slug.Length > 0 && slug.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.')
            ? slug : null;
    }

    // Codex maintains the available models for the signed-in account. The default works without a cache.
    private static List<ModelOption> ReadCodexModels()
    {
        var models = new List<ModelOption>();
        var home = Environment.GetEnvironmentVariable("CODEX_HOME");
        if (string.IsNullOrWhiteSpace(home))
            home = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".codex");
        try
        {
            using var data = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(home, "models_cache.json")));
            foreach (var model in data.RootElement.GetProperty("models").EnumerateArray())
            {
                if (!model.TryGetProperty("visibility", out var visibility) || visibility.GetString() != "list") continue;
                var id = "codex:" + model.GetProperty("slug").GetString();
                if (CodexModel(id) is not { } slug) continue;
                var label = model.TryGetProperty("display_name", out var name) ? name.GetString() : null;
                models.Add(new(id, label ?? slug, "ChatGPT · Codex"));
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or KeyNotFoundException) { }
        return models;
    }

    public static readonly IReadOnlyList<ModelOption> All =
    [
        new(null, "Claude Code", "O modelo padrão do seu Claude Code"),
        new(Codex, "ChatGPT (Codex)", "Modelo padrão do Codex local. Ao trocar de agente, o novo recebe o histórico da conversa."),
        .. ReadCodexModels(),
        new("claude-fable-5-1", "Fable 5.1", "O mais capaz — personagens e animações complexas, mais lento e consome mais limite"),
        new("claude-opus-5-5", "Opus 5.5", "Muito capaz, ótimo para sprites e animações elaboradas"),
        new("claude-sonnet-5-5", "Sonnet 5.5", "Equilíbrio entre qualidade e velocidade"),
        new("claude-haiku-5-5", "Haiku 5.5", "O mais rápido e econômico, para ajustes simples"),
    ];

    public static ModelOption Find(string? id) =>
        All.FirstOrDefault(m => string.Equals(m.Id, id, StringComparison.OrdinalIgnoreCase))
        ?? new ModelOption(id, id ?? "Padrão", "Modelo personalizado");

    /// <summary>Short display name for a model id reported by the CLI (e.g. "claude-sonnet-5-5" → "Sonnet 5.5").</summary>
    public static string ShortName(string? id) =>
        id is null ? "" : All.FirstOrDefault(m => m.Id == id)?.Label ?? id;
}
