using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace AssetsCraft.Core.Projects;

/// <summary>
/// First version of a tile studio: the tile as it is in the map (assets/tile-original.png → sprites/tile.sprite.json
/// → out/tile-v1.png), so the studio opens showing the tile and Claude edits that source instead of starting blank.
/// </summary>
public static class TileStudioSeed
{
    public const string Source = "sprites/tile.sprite.json";

    public static Task<(bool Ok, string Output)> RunAsync(string workspace, CancellationToken ct = default) =>
        SeedAsync(workspace, "assets/tile-original.png", Source, "tile", "tiles", ct);

    /// <summary>v1 of a game sprite conversation: assets/sprite-original.png → sprites/&lt;name&gt;.sprite.json → out/&lt;name&gt;-v1.png.</summary>
    public static Task<(bool Ok, string Output)> RunSpriteAsync(string workspace, string name, CancellationToken ct = default) =>
        SeedAsync(workspace, "assets/sprite-original.png", $"sprites/{name}.sprite.json", name, "idle", ct);

    private static async Task<(bool Ok, string Output)> SeedAsync(string workspace, string png, string source, string name, string animation,
        CancellationToken ct)
    {
        var (ok, output) = await NodeAsync(workspace, ["tools/sprite.mjs", "inspect", png, "--to", source], ct);
        if (!ok) return (false, output);

        // inspect names the sprite after the PNG and its animation "default": rename both
        var file = Path.Combine(workspace, source);
        if (JsonNode.Parse(await File.ReadAllTextAsync(file, ct)) is JsonObject root)
        {
            root["name"] = name;
            if (root["animations"] is JsonObject anims && anims.Count == 1 && !anims.ContainsKey(animation))
            {
                var (key, value) = anims.First();
                anims.Remove(key);
                anims[animation] = value;
            }
            root["export"] = new JsonObject { ["scale"] = 1, ["padding"] = 0 };
            await File.WriteAllTextAsync(file, root.ToJsonString(new JsonSerializerOptions
            {
                WriteIndented = true,
                Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            }), ct);
        }
        return await NodeAsync(workspace, ["tools/sprite.mjs", "render", source], ct);
    }

    private static async Task<(bool Ok, string Output)> NodeAsync(string workspace, string[] args, CancellationToken ct)
    {
        var psi = CommandResolver.Create("node", args, workspace);
        using var p = ChildProcesses.Start(psi);
        var err = p.StandardError.ReadToEndAsync(ct);
        var output = await p.StandardOutput.ReadToEndAsync(ct);
        await p.WaitForExitAsync(ct);
        return (p.ExitCode == 0, (output + await err).Trim());
    }
}
