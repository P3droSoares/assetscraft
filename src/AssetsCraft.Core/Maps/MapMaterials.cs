using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace AssetsCraft.Core.Maps;

/// <summary>
/// What each char of a map layer is in the game (a material: grama, água, trilha…), for the editor's Materiais menu.
/// From the map source: a layer's <c>"materials": { ".": { "name": "Grama", "info": "passos na grama · anda · ara" } }</c>
/// (the map's root <c>"materials"</c> counts for every layer), else the legend the export header spells out
/// (<c>// [chao] . grama  ~ agua  = trilha</c>, as the game's map files document their chars).
/// </summary>
public static partial class MapMaterials
{
    public sealed record Material(string Name, string? Info);

    /// <summary>Per layer name, char → material. Empty when the source has neither.</summary>
    public static Dictionary<string, Dictionary<char, Material>> Read(string sourceFile)
    {
        var result = new Dictionary<string, Dictionary<char, Material>>();
        JsonObject? root;
        try
        {
            root = JsonNode.Parse(File.ReadAllText(sourceFile),
                documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true }) as JsonObject;
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
        {
            return result;
        }
        if (root is null) return result;

        // the export header first, so the "materials" written for the editor win over it
        var specs = root["export"] switch { JsonArray a => a.OfType<JsonObject>(), JsonObject o => [o], _ => [] };
        foreach (var spec in specs)
            if (spec["header"] is JsonArray header)
                ReadHeader(header.Select(h => h is JsonValue v && v.TryGetValue<string>(out var s) ? s : "").ToList(), result);

        var shared = ReadMaterials(root["materials"]);
        foreach (var layer in (root["layers"] as JsonArray)?.OfType<JsonObject>() ?? [])
        {
            var name = layer["name"] is JsonValue nv && nv.TryGetValue<string>(out var n) ? n : "";
            if (!result.TryGetValue(name, out var own)) result[name] = own = [];
            foreach (var (c, m) in shared) own[c] = m;
            foreach (var (c, m) in ReadMaterials(layer["materials"])) own[c] = m;
            if (own.Count == 0) result.Remove(name);
        }
        return result;
    }

    private static Dictionary<char, Material> ReadMaterials(JsonNode? node)
    {
        var list = new Dictionary<char, Material>();
        if (node is not JsonObject o) return list;
        foreach (var (key, value) in o)
        {
            if (key.Length != 1) continue;
            switch (value)
            {
                case JsonValue v when v.TryGetValue<string>(out var name) && name.Length > 0:
                    list[key[0]] = new Material(name, null);
                    break;
                case JsonObject m when m["name"] is JsonValue nv && nv.TryGetValue<string>(out var name) && name.Length > 0:
                    list[key[0]] = new Material(name, m["info"] is JsonValue iv && iv.TryGetValue<string>(out var info) && info.Length > 0 ? info : null);
                    break;
            }
        }
        return list;
    }

    /// <summary>
    /// "//   [chao]    . grama  * flores  ~ agua": after the layer tag, entries "c nome" two spaces apart. A line with
    /// no tag that only goes on indented continues the previous tag; "texto: a Nome" takes what follows the colon.
    /// </summary>
    private static void ReadHeader(List<string> lines, Dictionary<string, Dictionary<char, Material>> into)
    {
        string? layer = null;
        foreach (var raw in lines)
        {
            var line = raw.TrimStart();
            if (line.StartsWith("//", StringComparison.Ordinal)) line = line[2..];
            else if (line.StartsWith('#')) line = line[1..];
            string rest;
            if (TagRegex().Match(line) is { Success: true } tag)
            {
                layer = tag.Groups[1].Value;
                rest = line[(tag.Index + tag.Length)..];
            }
            else if (layer is not null && line.StartsWith("    ", StringComparison.Ordinal)) rest = line;
            else
            {
                layer = null;
                continue;
            }
            if (!into.TryGetValue(layer, out var list)) into[layer] = list = [];
            foreach (var chunk in GapRegex().Split(rest.Trim()))
            {
                var entry = chunk.Contains(": ") ? chunk[(chunk.LastIndexOf(": ", StringComparison.Ordinal) + 2)..] : chunk;
                if (entry.Length < 3 || entry[1] != ' ' || char.IsWhiteSpace(entry[0])) continue;
                var name = entry[2..].Trim();
                if (name.Length == 0) continue;
                list.TryAdd(entry[0], new Material(char.ToUpper(name[0]) + name[1..], null));
            }
            if (list.Count == 0) into.Remove(layer);
        }
    }

    [GeneratedRegex(@"\[([^\]\s]+)\]")]
    private static partial Regex TagRegex();

    [GeneratedRegex(@"\s{2,}")]
    private static partial Regex GapRegex();
}
