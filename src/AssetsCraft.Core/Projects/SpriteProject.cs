namespace AssetsCraft.Core.Projects;

public sealed class SpriteProject
{
    public required string Id { get; init; }
    public required string Name { get; set; }
    public required string Path { get; init; }
    public string? SessionId { get; set; }
    public string? CodexThreadId { get; set; }

    /// <summary>
    /// Last chat message each agent's context already holds (null: unknown). Switching agent, the next message carries
    /// what the other one did after it (see <see cref="Sessions.AgentHandoff"/>).
    /// </summary>
    public Guid? ClaudeSeenId { get; set; }
    public Guid? CodexSeenId { get; set; }

    /// <summary>Every Claude Code session id used by this project (needed to clean up on delete).</summary>
    public List<string> SessionIds { get; set; } = [];

    /// <summary>Context tokens the current session read in its last model call (0 = new session).</summary>
    public int ContextTokens { get; set; }

    /// <summary>True while the name is the automatic placeholder/generated title (user never renamed it).</summary>
    public bool AutoName { get; set; }

    /// <summary>Model chosen for this conversation (null = Claude Code default).</summary>
    public string? Model { get; set; }

    /// <summary>Linked game project this asset belongs to (<see cref="GameStore"/>).</summary>
    public string? GameId { get; set; }

    /// <summary>Section of the sidebar: sprite, tile, animation…</summary>
    public AssetKind Kind { get; set; } = AssetKind.Sprite;

    /// <summary>Animation conversations: the sprite conversation they animate, and its name/version at the time.</summary>
    public string? BaseConversationId { get; set; }
    public string? BaseSpriteName { get; set; }

    /// <summary>Dev conversations: the game repository Claude works in (the workspace keeps only the chat and attachments).</summary>
    public string? WorkDir { get; set; }

    /// <summary>Tile studio conversations: the map cell/tile they redraw and where the result goes back.</summary>
    public TileEditTarget? TileEdit { get; set; }

    /// <summary>Game sprite conversations: the atlas sprite of the game they redraw (opened from the library).</summary>
    public GameSpriteTarget? GameSprite { get; set; }

    /// <summary>Library item this conversation was opened from ("maps/capitulo1.txt", "sprite:player_down_idle").</summary>
    public string? LibraryKey { get; set; }

    /// <summary>Last version sent to the game project ("heroi-v3.png") and where it went.</summary>
    public string? SentVersion { get; set; }
    public string? SentPath { get; set; }

    /// <summary>Copy of the file the first send replaced in the game (restored by "Remover do jogo").</summary>
    public string? SentBackup { get; set; }

    /// <summary>Topmost folder the first send had to create in the game (removed again if left empty).</summary>
    public string? SentCreatedDir { get; set; }

    /// <summary>Maps send several files (map file, tileset…): one entry each. Empty for sprites, tiles and animations.</summary>
    public List<SentFile> SentFiles { get; set; } = [];

    /// <summary>Map conversations: folder in the game repository that keeps the map's source (relative to the game,
    /// "Tecelume/mapas/capitulo1"), see <see cref="GameMapFolder"/>. Null until the first save there.</summary>
    public string? GameFolder { get; set; }

    /// <summary>"Enviar sozinho": every new version goes to the game as soon as it exists (no confirmation).</summary>
    public bool AutoSend { get; set; }
    public DateTimeOffset CreatedAt { get; init; } = DateTimeOffset.Now;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.Now;

    public string OutputDir => System.IO.Path.Combine(Path, "out");
    public string AssetsDir => System.IO.Path.Combine(Path, "assets");
    public string ReferencesDir => System.IO.Path.Combine(Path, "references");
    public string SpritesDir => System.IO.Path.Combine(Path, "sprites");
    public bool HasNodeModules => Directory.Exists(System.IO.Path.Combine(Path, "node_modules"));
}

/// <summary>
/// What a tile studio conversation redraws: one tile of a map, either on a single cell (<see cref="AllCells"/> false: the
/// art becomes a new tile used only there) or everywhere that tile is used (the tile's art is replaced).
/// </summary>
public sealed class TileEditTarget
{
    public required string MapConversationId { get; init; }
    /// <summary>Map source relative to the map conversation's workspace ("maps/capitulo1.map.json").</summary>
    public required string MapSource { get; init; }
    public required string Layer { get; init; }
    public int X { get; init; }
    public int Y { get; init; }
    public int Tile { get; init; }
    public string? TileName { get; init; }
    public string? Char { get; init; }
    public bool AllCells { get; init; }
    public int Uses { get; init; }
    public int TileWidth { get; init; }
    public int TileHeight { get; init; }

    public string ScopeText => AllCells ? $"todos os iguais ({Uses} células)" : $"só a célula {X},{Y}";
}

/// <summary>
/// A sprite of the game's texture atlas, redrawn in an AssetsCraft conversation. The atlas is generated by the game's
/// own art pipeline, so the result goes back through it (a development conversation updates the sprite's source).
/// </summary>
public sealed class GameSpriteTarget
{
    public required string Region { get; init; }
    /// <summary>Atlas XML, relative to Content.</summary>
    public required string Atlas { get; init; }
    public int X { get; init; }
    public int Y { get; init; }
    public int W { get; init; }
    public int H { get; init; }
}

/// <summary>One file a map send put into the game, with what is needed to undo it.</summary>
/// <param name="Path">Destination in the game.</param>
/// <param name="Source">File of the version it came from (to tell whether it was edited in the game since).</param>
/// <param name="Backup">Copy of the file it replaced, restored by "Remover do jogo".</param>
/// <param name="CreatedDir">Topmost folder the send had to create (removed again if left empty).</param>
/// <param name="Registered">The app added its entry to Content.mgcb (removed again with the file).</param>
public sealed record SentFile(string Path, string Source, string? Backup, string? CreatedDir, bool Registered = false);

public sealed class AssetsCraftOptions
{
    /// <summary>Internal data folder (projects.json + one workspace per project). Empty = per-user app data:
    /// %LOCALAPPDATA%\AssetsCraft on Windows, ~/.local/share/AssetsCraft on Linux. "~" is expanded.</summary>
    public string WorkspacesRoot { get; set; } = "";

    public static string DefaultDataRoot =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.Create), "AssetsCraft");

    /// <summary>Workspace template copied into each new project (tools/sprite.mjs + CLAUDE.md).
    /// Relative paths are resolved against the app base directory.</summary>
    public string TemplatePath { get; set; } = "template/workspace";

    /// <summary>Run "npm install" automatically when a project is created.</summary>
    public bool AutoInstallDependencies { get; set; } = true;

    public Claude.ClaudeCodeOptions Claude { get; set; } = new();
}
