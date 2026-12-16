using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace AssetsCraft.Core.Maps;

/// <summary>
/// Hand painting straight into the map files already in the game (the <c>monogame-map</c> export), right after each
/// stroke, without waiting for a render: the terrain char in the map's <c>&lt;Section&gt;</c> rows and the exact tile in
/// the layer's Tilemap XML (<c>&lt;Tiles&gt;</c>). Terrain drawn by the legend/rules (autotile, borders) needs the render
/// that follows; it sends the whole version again. Only files the app sent (and owns) are touched.
/// </summary>
public static partial class MapGamePatch
{
    /// <summary>One value in one game file: a char of a <c>&lt;Section&gt;</c> row, or (Section null) a token of <c>&lt;Tiles&gt;</c>.</summary>
    public readonly record struct Edit(string File, string? Section, int X, int Y, string Value);

    /// <summary>A painted cell: the terrain char (null = unchanged) and the exact tile (null = unchanged, -1 = empty).</summary>
    public readonly record struct Cell(int X, int Y, char? Char, int? Tile);

    /// <summary>
    /// What a stroke on <paramref name="layerName"/> changes in the game's files, from the map source's
    /// <c>monogame-map</c> export. Empty when the map was not sent or the layer is not in the export.
    /// </summary>
    public static List<Edit> Plan(string sourceFile, string contentRoot, IReadOnlyCollection<string> ownedFiles,
        string layerName, IReadOnlyCollection<Cell> cells)
    {
        var edits = new List<Edit>();
        if (cells.Count == 0 || !Directory.Exists(contentRoot)) return edits;
        var root = JsonNode.Parse(File.ReadAllText(sourceFile),
            documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true }) as JsonObject;
        if (root is null) return edits;
        var layerSpec = (root["layers"] as JsonArray)?.OfType<JsonObject>().FirstOrDefault(l => Str(l["name"]) == layerName);
        var owned = new HashSet<string>(ownedFiles.Select(Path.GetFullPath), PathComparer);

        var specs = root["export"] switch { JsonArray a => a.OfType<JsonObject>().ToList(), JsonObject o => [o], _ => [] };
        foreach (var spec in specs)
        {
            var format = Str(spec["format"])?.ToLowerInvariant();
            if (format is not ("monogame-map" or "xml-map")) continue;
            var file = Str(spec["file"]) ?? $"{Str(root["name"])}.xml";
            var dest = (Str(spec["dest"]) ?? $"maps/{file}").Replace('\\', '/').TrimStart('/');
            var mapFile = Inside(contentRoot, dest);
            if (mapFile is null || !owned.Contains(mapFile) || !File.Exists(mapFile)) continue;

            // the char rows: every section of this layer
            foreach (var item in (spec["sections"] ?? spec["layers"]) as JsonArray ?? [])
            {
                string? lname, section = null, empty = null;
                if (item is JsonObject o) { lname = Str(o["layer"]); section = Str(o["section"]); empty = Str(o["empty"]); }
                else lname = Str(item);
                if (lname != layerName) continue;
                section ??= lname;
                empty ??= Str(layerSpec?["empty"]);
                foreach (var c in cells)
                {
                    if (c.Char is not { } ch) continue;
                    var value = ch == ' ' && empty is { Length: 1 } ? empty : ch.ToString();
                    edits.Add(new Edit(mapFile, section, c.X, c.Y, value));
                }
            }

            // the drawing: exact tiles into the layer's Tilemap; tiles the rules stacked on those cells go away (as in the render)
            if (!cells.Any(c => c.Tile is not null)) continue;
            var layers = LayerFiles(File.ReadAllText(mapFile));
            foreach (var (name, relative) in layers)
            {
                var main = name == layerName;
                if (!main && !IsStackOf(name, layerName)) continue;
                var tilemap = Inside(contentRoot, relative);
                if (tilemap is null || !owned.Contains(tilemap) || !File.Exists(tilemap)) continue;
                foreach (var c in cells)
                    if (c.Tile is { } t)
                        edits.Add(new Edit(tilemap, null, c.X, c.Y, (main ? t : -1).ToString()));
            }
        }
        return edits;
    }

    /// <summary>Writes the edits (each file once, atomically). Returns the edits that undo them (the values that were there).</summary>
    public static List<Edit> Write(IReadOnlyCollection<Edit> edits)
    {
        var undo = new List<Edit>();
        foreach (var group in edits.GroupBy(e => e.File))
        {
            if (!File.Exists(group.Key)) continue;   // removed from the game since
            var text = File.ReadAllText(group.Key);
            var changed = false;
            foreach (var bySection in group.GroupBy(e => e.Section))
            {
                var (start, end) = bySection.Key is { } section ? SectionBody(text, section) : TilesBody(text);
                if (start < 0) continue;
                var body = text[start..end];
                var lines = body.Split('\n');
                // CDATA rows start on the line after "<![CDATA[": row y is line y + 1; <Tiles> rows skip the blank lines
                var rows = bySection.Key is not null
                    ? Enumerable.Range(1, Math.Max(0, lines.Length - 2)).ToList()
                    : Enumerable.Range(0, lines.Length).Where(i => lines[i].Trim().Length > 0).ToList();
                var bodyChanged = false;
                foreach (var e in bySection)
                {
                    if (e.Y < 0 || e.Y >= rows.Count) continue;
                    var i = rows[e.Y];
                    var line = lines[i];
                    string old;
                    if (bySection.Key is not null)
                    {
                        if (e.X < 0 || e.X >= line.Length || e.Value.Length != 1) continue;
                        old = line[e.X].ToString();
                        lines[i] = line[..e.X] + e.Value + line[(e.X + 1)..];
                    }
                    else
                    {
                        var indent = line[..(line.Length - line.TrimStart().Length)];
                        var tokens = line.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
                        if (e.X < 0 || e.X >= tokens.Length) continue;
                        old = tokens[e.X];
                        tokens[e.X] = e.Value;
                        lines[i] = indent + string.Join(' ', tokens);
                    }
                    if (old == e.Value) continue;
                    undo.Add(e with { Value = old });
                    bodyChanged = true;
                }
                if (!bodyChanged) continue;
                text = text[..start] + string.Join('\n', lines) + text[end..];
                changed = true;
            }
            if (!changed) continue;
            var tmp = group.Key + ".tmp";
            File.WriteAllText(tmp, text, new UTF8Encoding(false));
            File.Move(tmp, group.Key, overwrite: true);
        }
        // undone last-first, so a cell edited twice ends with its first value
        undo.Reverse();
        return undo;
    }

    /// <summary>The inside of <c>&lt;Section name="…"&gt;&lt;![CDATA[ … ]]&gt;</c>; (-1, -1) when missing or split by an escaped "]]&gt;".</summary>
    private static (int Start, int End) SectionBody(string text, string section)
    {
        var open = $"<Section name=\"{XmlEscape(section)}\"><![CDATA[";
        var at = text.IndexOf(open, StringComparison.Ordinal);
        if (at < 0) return (-1, -1);
        var start = at + open.Length;
        var end = text.IndexOf("]]></Section>", start, StringComparison.Ordinal);
        if (end < 0 || text.IndexOf("]]>", start, StringComparison.Ordinal) != end) return (-1, -1);
        return (start, end);
    }

    private static (int Start, int End) TilesBody(string text)
    {
        var at = text.IndexOf("<Tiles>", StringComparison.Ordinal);
        if (at < 0) return (-1, -1);
        var start = at + "<Tiles>".Length;
        var end = text.IndexOf("</Tiles>", start, StringComparison.Ordinal);
        return end < 0 ? (-1, -1) : (start, end);
    }

    /// <summary>(layer name, Content-relative file) of each <c>&lt;Layer&gt;</c> of the map XML.</summary>
    private static List<(string Name, string File)> LayerFiles(string mapXml) =>
        LayerRegex().Matches(mapXml).Select(m => (XmlUnescape(m.Groups[1].Value), XmlUnescape(m.Groups[2].Value).Trim())).ToList();

    /// <summary>"chao 2", "chao 3"…: the extra layers for tiles the rules stacked on one cell of "chao".</summary>
    private static bool IsStackOf(string name, string layer) =>
        name.Length > layer.Length + 1 && name.StartsWith(layer + " ", StringComparison.Ordinal) && name[(layer.Length + 1)..].All(char.IsDigit);

    private static string? Inside(string contentRoot, string relative)
    {
        var root = Path.GetFullPath(contentRoot).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var full = Path.GetFullPath(Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar)));
        return full.StartsWith(root, StringComparison.Ordinal) ? full : null;
    }

    private static string? Str(JsonNode? n) => n is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

    private static string XmlEscape(string s) => s.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;").Replace("\"", "&quot;");
    private static string XmlUnescape(string s) => s.Replace("&quot;", "\"").Replace("&gt;", ">").Replace("&lt;", "<").Replace("&amp;", "&");

    private static StringComparer PathComparer => OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    [GeneratedRegex("<Layer name=\"([^\"]*)\">([^<]*)</Layer>")]
    private static partial Regex LayerRegex();
}
