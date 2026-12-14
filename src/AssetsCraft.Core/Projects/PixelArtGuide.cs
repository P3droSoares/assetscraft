using System.Text;

namespace AssetsCraft.Core.Projects;

/// <summary>
/// The linked game's pixel art guide (&lt;game&gt;/Tecelume/GUIA-PIXEL-ART-MAPAS.md): techniques, approved results and
/// refusals learned in every conversation that drew for the game. It is read again before each message and handed to
/// the agent as system instructions (Claude: --append-system-prompt-file; Codex: on top of every turn's input), so
/// both agents follow the current version of the guide on every request, also in conversations resumed from before.
/// </summary>
public static class PixelArtGuide
{
    /// <summary>Where the guide lives in the game repository (versioned with the game, edited by people and agents).</summary>
    public const string GameFile = "Tecelume/GUIA-PIXEL-ART-MAPAS.md";

    /// <summary>The copy handed to the agent, inside the conversation (outside the game repo).</summary>
    public const string WorkspaceFile = ".assetscraft/guia-pixel-art.md";

    private const string Header =
        "GUIA DE PIXEL ART DO TECELUME (relido do jogo a cada pedido; vale para Claude e Codex). " +
        "São os aprendizados de todas as conversas que desenharam para este jogo: técnicas aprovadas, fluxo de trabalho, " +
        "armadilhas de integração com o jogo e o catálogo de recusas do usuário, com as palavras dele. " +
        "Antes de desenhar ou mudar um mapa, tile ou sprite, confira o pedido contra este guia e aplique o que couber; " +
        "nunca repita um erro que está no catálogo de recusas. Itens [GERAL] valem para qualquer asset ou mapa; itens " +
        "[CAP1] valem só para o mapa do Capítulo 1. Se o pedido do usuário contrariar o guia, o pedido vence: faça o que " +
        "ele pediu e registre a nova preferência no NOTAS.md da conversa. Não edite este arquivo de cópia; o original é " +
        GameFile + " no repositório do jogo.";

    /// <summary>Conversations that draw or touch the game's maps get the guide (not sound or music).</summary>
    public static bool AppliesTo(AssetKind kind) =>
        kind is AssetKind.Sprite or AssetKind.Tile or AssetKind.Animation or AssetKind.Map or AssetKind.Dev;

    /// <summary>Absolute path of the copy handed to the agent in this conversation.</summary>
    public static string WorkspacePath(string projectPath) => Path.Combine(projectPath, WorkspaceFile);

    /// <summary>
    /// Writes the game's current guide into the conversation (or removes the copy when the game has none or the
    /// conversation is of another kind). Returns true when the agent gets a guide on its next message.
    /// </summary>
    public static bool SyncInto(string projectPath, GameProject? game, AssetKind kind)
    {
        var target = WorkspacePath(projectPath);
        var source = game is { Exists: true } && AppliesTo(kind) ? Path.Combine(game.Path, GameFile) : null;
        if (source is null || !File.Exists(source))
        {
            if (File.Exists(target)) File.Delete(target);
            return false;
        }
        var text = Header + "\n\n" + File.ReadAllText(source, Encoding.UTF8).Trim() + "\n";
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        // unchanged guide: same bytes, so the prompt cache stays valid
        if (!File.Exists(target) || File.ReadAllText(target, Encoding.UTF8) != text)
            File.WriteAllText(target, text, new UTF8Encoding(false));
        return true;
    }
}
