using System.Text;

namespace AssetsCraft.Core.Sessions;

/// <summary>
/// Claude Code and Codex each keep their own context (a Claude session, a Codex thread), but the conversation is one:
/// switching the agent mid-way must not make the new one start blind. Each agent remembers the last chat message its
/// context already holds (<see cref="Projects.SpriteProject.ClaudeSeenId"/>, <see cref="Projects.SpriteProject.CodexSeenId"/>);
/// the next message it gets carries what happened after that (requests, answers, tool calls), so it continues the work.
/// Switching between Claude models needs none of this: they share the same session (--resume).
/// </summary>
public static class AgentHandoff
{
    /// <summary>Most of the brief kept when the history is long: the newest part, where the work is.</summary>
    public const int MaxChars = 40_000;
    private const int MaxMessageChars = 12_000; // a whole plan or report must go through
    private const int MaxToolChars = 300;

    /// <summary>
    /// The messages an agent has not seen: everything after <paramref name="seenId"/>. Null when its context is up to date
    /// or when it can't be known (an older conversation whose agent already has a session: assume it is up to date).
    /// </summary>
    /// <param name="hasContext">The agent already has a session/thread in this conversation.</param>
    public static IReadOnlyList<ChatMessage>? Missed(IReadOnlyList<ChatMessage> messages, Guid? seenId, bool hasContext)
    {
        int start;
        if (seenId is { } id && IndexOf(messages, id) is var i and >= 0) start = i + 1;
        else if (hasContext) return null;
        else start = 0; // never talked to this agent: the whole conversation so far
        var missed = messages.Skip(start).Where(Counts).ToList();
        return missed.Any(m => m.Role is ChatRole.User or ChatRole.Assistant) ? missed : null;
    }

    /// <summary>
    /// For conversations from before the marks: the messages of every stretch where another agent was active, deduced
    /// from the "Modelo: X" lines the app writes on every switch (the active agent saw what happened in its stretch).
    /// Stretches in the middle count too: the agent may have answered again without ever getting them.
    /// </summary>
    /// <param name="isCodexLabel">Model label → is it Codex (null: unknown label, the active agent stays).</param>
    /// <param name="startsCodex">The conversation began with Codex (before any "Modelo:" line).</param>
    public static IReadOnlyList<ChatMessage>? InferMissed(IReadOnlyList<ChatMessage> messages, bool codex,
        Func<string, bool?> isCodexLabel, bool startsCodex)
    {
        var active = startsCodex;
        var missed = new List<ChatMessage>();
        foreach (var m in messages)
        {
            if (m.Role == ChatRole.System && m.Text.StartsWith(ModelLine, StringComparison.Ordinal))
            {
                if (isCodexLabel(m.Text[ModelLine.Length..].Trim()) is { } c) active = c;
                continue;
            }
            if (active != codex && Counts(m)) missed.Add(m);
        }
        return missed.Any(m => m.Role is ChatRole.User or ChatRole.Assistant) ? missed : null;
    }

    /// <summary>Start of the line the session writes when the model changes.</summary>
    public const string ModelLine = "Modelo: ";

    /// <summary>The block put before the user's message, newest part kept when it is too long.</summary>
    public static string Brief(IReadOnlyList<ChatMessage> missed, string otherAgent)
    {
        var lines = new List<string>();
        foreach (var m in missed)
            lines.Add(m.Role switch
            {
                ChatRole.User => "USUÁRIO: " + Clip(m.Text, MaxMessageChars) +
                                 (m.Attachments is { Count: > 0 } a ? $" [anexos: {string.Join(", ", a)}]" : ""),
                ChatRole.Assistant => $"{otherAgent.ToUpperInvariant()}: " + Clip(m.Text, MaxMessageChars),
                ChatRole.Tool => $"  · {m.ToolName}: {Clip(OneLine(m.Text), MaxToolChars)}" + (m.IsError ? " (falhou)" : ""),
                ChatRole.Milestone => $"  [etapa: {m.Text}]",
                _ => $"  [{OneLine(m.Text)}]",
            });

        var body = new StringBuilder();
        var cut = false;
        for (var i = lines.Count - 1; i >= 0; i--)
        {
            if (body.Length + lines[i].Length + 1 > MaxChars) { cut = true; break; }
            body.Insert(0, lines[i] + "\n");
        }
        return
            $"---\nContinuação: parte desta conversa foi feita com {otherAgent}, que tem outro contexto. " +
            "Este é o histórico que você ainda não viu" + (cut ? " (só a parte mais recente; o início foi cortado)" : "") +
            ". Os arquivos do projeto e o NOTAS.md já têm o resultado desse trabalho: confira neles o estado atual " +
            "e continue de onde parou, sem refazer o que já foi feito.\n\n" + body +
            "---\nMensagem nova do usuário:\n\n";
    }

    /// <summary>Lines worth passing on: the chat, tool calls, milestones and errors; not the "12s · 5 passos" lines.</summary>
    private static bool Counts(ChatMessage m) => m.Role switch
    {
        ChatRole.User or ChatRole.Assistant or ChatRole.Tool or ChatRole.Milestone or ChatRole.Error =>
            !string.IsNullOrWhiteSpace(m.Text) || m.Role == ChatRole.Tool,
        _ => false,
    };

    private static int IndexOf(IReadOnlyList<ChatMessage> messages, Guid id)
    {
        for (var i = messages.Count - 1; i >= 0; i--)
            if (messages[i].Id == id) return i;
        return -1;
    }

    private static string OneLine(string s) => s.ReplaceLineEndings(" ").Trim();

    private static string Clip(string s, int max) => s.Length <= max ? s.Trim() : s[..max].TrimEnd() + " […]";
}
