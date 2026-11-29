namespace AssetsCraft.Core.Sessions;

public enum ChatRole { User, Assistant, Tool, System, Error, Milestone }

/// <summary>Steps of the asset flow, recorded in the chat history when they happen.</summary>
public static class Milestones
{
    public const string Describe = "describe";
    public const string Refine = "refine";
    public const string Animate = "animate";
    public const string Send = "send";
    public const string Unsend = "unsend";
}

public sealed class ChatMessage
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public ChatRole Role { get; init; }
    public string Text { get; set; } = "";
    public DateTimeOffset At { get; init; } = DateTimeOffset.Now;

    /// <summary>Assistant text still receiving deltas.</summary>
    public bool IsStreaming { get; set; }

    /// <summary>Reference files attached to a user message (paths relative to the project).</summary>
    public List<string>? Attachments { get; set; }

    // Tool calls
    public string? ToolUseId { get; init; }
    public string? ToolName { get; init; }
    public string? ToolOutput { get; set; }
    public bool IsError { get; set; }
    public bool IsPending { get; set; }

    // Milestones (Role = Milestone)
    /// <summary>One of <see cref="Milestones"/>.</summary>
    public string? Milestone { get; init; }
    /// <summary>Conversation the milestone leads to (the animations of a sprite, or the sprite of an animation).</summary>
    public string? LinkId { get; init; }
}
