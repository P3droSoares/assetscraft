using System.Text.Json;
using System.Xml.Linq;
using AssetsCraft.Core.Projects;

namespace AssetsCraft.Core.Library;

/// <summary>Type of a game content item, in the order the library shows them.</summary>
public enum LibraryKind { Map, Sprite, Image, Music, Sfx, Font, Dialogue, Data }

/// <summary>One sprite of a texture atlas (TextureAtlas XML: &lt;Region name x y width height&gt;).</summary>
/// <param name="Atlas">The atlas XML, relative to Content ("images/atlases/game-atlas.xml").</param>
/// <param name="Texture">Its PNG, absolute.</param>
public sealed record AtlasRegion(string Atlas, string Texture, string Name, int X, int Y, int W, int H);

/// <summary>
/// One item of the game's content library. <see cref="Key"/> identifies it across scans and links it to the
/// AssetsCraft conversations that made or edit it: the Content-relative path ("maps/capitulo1.txt"), or
/// "sprite:&lt;region&gt;" for an atlas sprite.
/// </summary>
/// <param name="Group">Sub-group inside the kind (sprites: the name's first word, "player"; dialogues: the folder).</param>
public sealed record LibraryEntry(LibraryKind Kind, string Key, string Name, string FullPath, string Group, string Detail, AtlasRegion? Region = null)
{
    public static string SpriteKey(string region) => "sprite:" + region;
}

/// <summary>
/// Reads what the linked game ships in its Content folder and sorts it by type: maps, atlas sprites (one entry per
/// region), images, music, sound effects, fonts, dialogues and data. Build output, the map's own files (its tile layer
/// XMLs and tileset in maps/&lt;mapa&gt;/, collision) and atlas textures already listed as sprites/fonts are left out.
/// </summary>
public static class GameLibrary
{
    private static readonly HashSet<string> SkippedDirs = new(StringComparer.OrdinalIgnoreCase) { "bin", "obj", "references", ".git", "node_modules" };
    private static readonly HashSet<string> AudioExt = new(StringComparer.OrdinalIgnoreCase) { ".mp3", ".ogg", ".wav", ".flac", ".m4a" };
    private static readonly HashSet<string> ImageExt = new(StringComparer.OrdinalIgnoreCase) { ".png", ".jpg", ".jpeg", ".bmp", ".gif", ".ase", ".aseprite" };

    public static string KindLabel(LibraryKind kind) => kind switch
    {
        LibraryKind.Map => "Mapas",
        LibraryKind.Sprite => "Sprites",
        LibraryKind.Image => "Imagens e tilesets",
        LibraryKind.Music => "Músicas",
        LibraryKind.Sfx => "Efeitos sonoros",
        LibraryKind.Font => "Fontes",
        LibraryKind.Dialogue => "Diálogos",
        _ => "Dados",
    };

    public static List<LibraryEntry> Scan(GameProject game) => Scan(game.ContentRoot);

    public static List<LibraryEntry> Scan(string contentRoot)
    {
        var result = new List<LibraryEntry>();
        if (!Directory.Exists(contentRoot)) return result;
        var files = Files(contentRoot).Select(f => (Full: f, Rel: Rel(contentRoot, f))).ToList();

        // atlases first: their textures are not listed again as plain images
        var atlasTextures = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (full, rel) in files.Where(f => f.Rel.EndsWith(".xml", StringComparison.OrdinalIgnoreCase)))
        {
            if (ReadAtlas(contentRoot, full, rel) is not { } atlas) continue;
            atlasTextures.Add(atlas.TextureRel);
            if (rel.StartsWith("fonts/", StringComparison.OrdinalIgnoreCase) || atlas.TextureRel.StartsWith("fonts/", StringComparison.OrdinalIgnoreCase))
            {
                result.Add(new LibraryEntry(LibraryKind.Font, rel, Path.GetFileNameWithoutExtension(rel), full, "Fontes",
                    $"fonte bitmap · {atlas.Regions.Count} caracteres · {rel}"));
                continue;
            }
            foreach (var r in atlas.Regions)
                result.Add(new LibraryEntry(LibraryKind.Sprite, LibraryEntry.SpriteKey(r.Name), r.Name, atlas.TexturePath,
                    GroupOf(r.Name), $"{r.W}×{r.H} · {Path.GetFileNameWithoutExtension(rel)}", r));
        }

        var music = MusicFiles(contentRoot);
        foreach (var (full, rel) in files)
        {
            var ext = Path.GetExtension(rel);
            var name = Path.GetFileNameWithoutExtension(rel);
            var dir = Path.GetDirectoryName(rel)?.Replace('\\', '/') ?? "";
            if (IsMapPart(contentRoot, dir)) continue;
            if (IsMap(rel, full))
                result.Add(new LibraryEntry(LibraryKind.Map, rel, name, full, "Mapas", MapDetail(contentRoot, rel, full)));
            else if (ImageExt.Contains(ext))
            {
                if (atlasTextures.Contains(rel)) continue;
                result.Add(new LibraryEntry(LibraryKind.Image, rel, name, full, string.IsNullOrEmpty(dir) ? "Content" : dir, rel));
            }
            else if (AudioExt.Contains(ext))
            {
                var isMusic = music.Contains(rel) || rel.Contains("music", StringComparison.OrdinalIgnoreCase)
                              || rel.Contains("musica", StringComparison.OrdinalIgnoreCase)
                              || !rel.Contains("sfx", StringComparison.OrdinalIgnoreCase) && new FileInfo(full).Length > 1_000_000;
                result.Add(new LibraryEntry(isMusic ? LibraryKind.Music : LibraryKind.Sfx, rel, name, full,
                    isMusic ? "Músicas" : (string.IsNullOrEmpty(dir) ? "Efeitos" : dir), $"{SizeText(new FileInfo(full).Length)} · {rel}"));
            }
            else if (ext.Equals(".spritefont", StringComparison.OrdinalIgnoreCase) || ext is ".ttf" or ".otf")
                result.Add(new LibraryEntry(LibraryKind.Font, rel, name, full, "Fontes", rel));
            else if (ext.Equals(".ink", StringComparison.OrdinalIgnoreCase))
                result.Add(new LibraryEntry(LibraryKind.Dialogue, rel, name, full, string.IsNullOrEmpty(dir) ? "Diálogos" : Path.GetFileName(dir), rel));
            else if (ext.Equals(".json", StringComparison.OrdinalIgnoreCase) && !rel.EndsWith(".collision.json", StringComparison.OrdinalIgnoreCase))
                result.Add(new LibraryEntry(LibraryKind.Data, rel, name, full, string.IsNullOrEmpty(dir) ? "Dados" : dir, rel));
        }
        return result
            .OrderBy(e => e.Kind)
            .ThenBy(e => e.Group, StringComparer.OrdinalIgnoreCase)
            .ThenBy(e => e.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>"player_down_idle" → "player"; "oak" → "oak".</summary>
    public static string GroupOf(string region)
    {
        var cut = region.IndexOfAny(['_', '-', ' ']);
        return cut > 0 ? region[..cut] : region;
    }

    private sealed record Atlas(string TextureRel, string TexturePath, List<AtlasRegion> Regions);

    private static Atlas? ReadAtlas(string contentRoot, string full, string rel)
    {
        try
        {
            if (new FileInfo(full).Length > 8_000_000) return null;
            var doc = XDocument.Load(full);
            if (doc.Root is not { Name.LocalName: "TextureAtlas" } root) return null;
            var tex = root.Element("Texture")?.Value.Trim();
            if (string.IsNullOrEmpty(tex)) return null;
            var texRel = tex.Replace('\\', '/');
            if (!Path.HasExtension(texRel)) texRel += ".png";
            var texPath = Path.Combine(contentRoot, texRel);
            if (!File.Exists(texPath)) return null;
            var regions = new List<AtlasRegion>();
            foreach (var r in root.Descendants("Region"))
            {
                if (r.Attribute("name")?.Value is not { Length: > 0 } name) continue;
                int I(string a) => int.TryParse(r.Attribute(a)?.Value, out var v) ? v : 0;
                if (I("width") <= 0 || I("height") <= 0) continue;
                regions.Add(new AtlasRegion(rel, texPath, name, I("x"), I("y"), I("width"), I("height")));
            }
            return new Atlas(texRel, texPath, regions);
        }
        catch (Exception) { return null; }
    }

    /// <summary>maps/capitulo1/ next to maps/capitulo1.xml: the map's tile layers and tileset, not entries of their own.</summary>
    private static bool IsMapPart(string contentRoot, string dir) =>
        dir.StartsWith("maps/", StringComparison.OrdinalIgnoreCase) && dir.Length > 5
        && File.Exists(Path.Combine(contentRoot, dir + ".xml"));

    /// <summary>A Tecelume map in XML: maps/&lt;nome&gt;.xml whose root is &lt;Map&gt;.</summary>
    private static bool IsXmlMap(string rel, string full)
    {
        if (!rel.EndsWith(".xml", StringComparison.OrdinalIgnoreCase) || !rel.StartsWith("maps/", StringComparison.OrdinalIgnoreCase)) return false;
        try
        {
            using var reader = System.Xml.XmlReader.Create(full, new System.Xml.XmlReaderSettings { DtdProcessing = System.Xml.DtdProcessing.Ignore });
            return reader.MoveToContent() == System.Xml.XmlNodeType.Element && reader.LocalName == "Map";
        }
        catch (Exception) { return false; }
    }

    private static bool IsMap(string rel, string full)
    {
        if (rel.EndsWith(".tmx", StringComparison.OrdinalIgnoreCase)) return true;
        if (IsXmlMap(rel, full)) return true;
        if (!rel.EndsWith(".txt", StringComparison.OrdinalIgnoreCase)) return false;
        if (!rel.StartsWith("maps/", StringComparison.OrdinalIgnoreCase)) return false;
        return true;
    }

    private static string MapDetail(string contentRoot, string rel, string full)
    {
        try
        {
            if (rel.EndsWith(".tmx", StringComparison.OrdinalIgnoreCase)) return "Tiled · " + rel;
            var stem = Path.GetFileNameWithoutExtension(rel);
            if (rel.EndsWith(".xml", StringComparison.OrdinalIgnoreCase))
            {
                var root = XDocument.Load(full).Root!;
                var layers = root.Element("Layers")?.Elements("Layer").Count() ?? 0;
                var xmlExtras = new List<string> { "XML", $"{layers} {(layers == 1 ? "camada" : "camadas")}" };
                if (root.Element("Collision") is not null || File.Exists(Path.Combine(contentRoot, "maps", stem + ".collision.json"))) xmlExtras.Add("colisão");
                return $"{(string?)root.Attribute("width")}×{(string?)root.Attribute("height")} tiles · " + string.Join(" · ", xmlExtras);
            }
            int width = 0, height = 0;
            var inGround = false;
            var sections = false;
            foreach (var line in File.ReadLines(full))
            {
                var t = line.TrimEnd();
                if (t.Length == 0 || t.StartsWith("//")) continue;
                if (t.Length > 2 && t[0] == '[' && t[^1] == ']')
                {
                    if (sections && inGround) break;
                    sections = true;
                    inGround = t is "[chao]" or "[ground]";
                    continue;
                }
                if (sections && !inGround) continue;
                width = Math.Max(width, t.Length);
                height++;
            }
            var extras = new List<string>();
            if (File.Exists(Path.Combine(contentRoot, "maps", stem + ".collision.json"))) extras.Add("colisão");
            return (width > 0 ? $"{width}×{height} tiles" : "mapa") + (extras.Count > 0 ? " · " + string.Join(" · ", extras) : "");
        }
        catch (Exception e) when (e is IOException or System.Xml.XmlException) { return rel; }
    }

    /// <summary>Audio files named by data/music.json (the game's music list), Content-relative.</summary>
    private static HashSet<string> MusicFiles(string contentRoot)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var path = Path.Combine(contentRoot, "data", "music.json");
        if (!File.Exists(path)) return set;
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllBytes(path), new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
            void Walk(JsonElement e)
            {
                switch (e.ValueKind)
                {
                    case JsonValueKind.Object:
                        foreach (var p in e.EnumerateObject())
                        {
                            if (p.Name == "file" && p.Value.ValueKind == JsonValueKind.String && p.Value.GetString() is { } f) set.Add(f.Replace('\\', '/'));
                            else Walk(p.Value);
                        }
                        break;
                    case JsonValueKind.Array:
                        foreach (var x in e.EnumerateArray()) Walk(x);
                        break;
                }
            }
            Walk(doc.RootElement);
        }
        catch (Exception) { }
        return set;
    }

    private static IEnumerable<string> Files(string root)
    {
        var stack = new Stack<string>();
        stack.Push(root);
        while (stack.Count > 0)
        {
            var dir = stack.Pop();
            IEnumerable<string> subdirs, files;
            try
            {
                subdirs = Directory.EnumerateDirectories(dir).ToList();
                files = Directory.EnumerateFiles(dir).ToList();
            }
            catch (Exception) { continue; }
            foreach (var d in subdirs)
                if (!SkippedDirs.Contains(Path.GetFileName(d))) stack.Push(d);
            foreach (var f in files) yield return f;
        }
    }

    private static string Rel(string root, string full) => Path.GetRelativePath(root, full).Replace('\\', '/');

    public static string SizeText(long bytes) => bytes switch
    {
        < 1024 => $"{bytes} B",
        < 1024 * 1024 => $"{bytes / 1024.0:0} KB",
        _ => $"{bytes / (1024.0 * 1024):0.0} MB",
    };
}

/// <summary>Which library items an AssetsCraft conversation belongs to (what it made, sends or edits).</summary>
public static class LibraryLinks
{
    public static HashSet<string> KeysOf(SpriteProject p, GameProject game)
    {
        var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (p.GameSprite is { } gs) keys.Add(LibraryEntry.SpriteKey(gs.Region));
        if (p.LibraryKey is { Length: > 0 } lk) keys.Add(lk);
        var content = game.ContentRoot;
        void AddPath(string? path)
        {
            if (string.IsNullOrEmpty(path)) return;
            var full = Path.IsPathRooted(path) ? path : Path.Combine(content, path);
            var rel = Path.GetRelativePath(content, full).Replace('\\', '/');
            if (!rel.StartsWith("..")) keys.Add(rel);
        }
        AddPath(p.SentPath);
        foreach (var f in p.SentFiles) AddPath(f.Path);
        if (p.Kind == AssetKind.Map) foreach (var dest in MapExportDests(p)) AddPath(dest);
        return keys;
    }

    /// <summary>"dest" of every export in the conversation's maps/*.map.json (Content-relative).</summary>
    private static IEnumerable<string> MapExportDests(SpriteProject p)
    {
        var dir = Path.Combine(p.Path, "maps");
        if (!Directory.Exists(dir)) yield break;
        foreach (var file in Directory.EnumerateFiles(dir, "*.map.json"))
        {
            List<string> dests = [];
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllBytes(file));
                if (doc.RootElement.TryGetProperty("export", out var ex) && ex.ValueKind == JsonValueKind.Array)
                    foreach (var e in ex.EnumerateArray())
                        if (e.ValueKind == JsonValueKind.Object && e.TryGetProperty("dest", out var d) && d.GetString() is { Length: > 0 } s)
                            dests.Add(s);
            }
            catch (Exception) { }
            foreach (var d in dests) yield return d;
        }
    }
}
