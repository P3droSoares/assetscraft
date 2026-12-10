using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace AssetsCraft.Core.Projects;

/// <summary>
/// The source of a map conversation (maps/*.map.json, rules, collision, assets/ such as object atlases, the user's
/// scripts and references, NOTAS.md) is mirrored into the game repository, at &lt;game&gt;/Tecelume/mapas/&lt;nome&gt;/,
/// so it travels with the game through git. On another machine the conversation is rebuilt from that folder, and an
/// existing one takes what changed there (git pull) before it opens.
/// Renders (out/), node_modules and the copies of the game's own files (references/game-*) stay in the workspace:
/// they are big and regenerated. Both directions copy a file only when its bytes differ, and the newer side wins
/// (the copy keeps the source's modification time), so the order of save and restore never loses an edit.
/// </summary>
public static partial class GameMapFolder
{
    public const string Root = "Tecelume/mapas";
    public const string InfoFile = "conversa.json";

    private static readonly string[] Dirs = ["maps", "assets", "sprites", "scripts", "references"];
    private static readonly string[] Files = ["NOTAS.md"];

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    /// <summary>What conversa.json keeps besides the files: enough to rebuild the conversation elsewhere.</summary>
    public sealed class Info
    {
        public string? Name { get; set; }
        public string? LibraryKey { get; set; }
        public bool AutoSend { get; set; }
        /// <summary>Map source the last version came from ("maps/capitulo1.map.json"): rendered after a restore.</summary>
        public string? MapSource { get; set; }
        public List<SentEntry> SentFiles { get; set; } = [];
    }

    /// <param name="Path">Destination, relative to the game folder.</param>
    /// <param name="Source">Exported file it came from, relative to the workspace.</param>
    public sealed record SentEntry(string Path, string Source, bool Registered);

    /// <summary>Full path of the conversation's folder in the game (null: not a map, no game, or nothing to keep yet).</summary>
    public static string? DirOf(SpriteProject p, GameProject game)
    {
        if (p.Kind != AssetKind.Map || string.IsNullOrEmpty(game.Path) || !Directory.Exists(game.Path)) return null;
        var rel = p.GameFolder ?? $"{Root}/{NameFor(p, game)}";
        return Path.GetFullPath(Path.Combine(game.Path, rel));
    }

    /// <summary>
    /// Copies the workspace's source files into the game folder (only those whose bytes differ and that are newer
    /// than the game's copy) and rewrites conversa.json. Returns how many files were copied.
    /// </summary>
    public static int Save(SpriteProject p, GameProject game, string? mapSource)
    {
        if (DirOf(p, game) is not { } dir) return 0;
        var files = SourceFiles(p.Path).ToList();
        if (!files.Any(f => f.EndsWith(".map.json", StringComparison.OrdinalIgnoreCase))) return 0; // nothing drawn yet
        p.GameFolder ??= Path.GetRelativePath(game.Path, dir).Replace('\\', '/');
        var copied = 0;
        foreach (var rel in files)
            if (CopyIfNewer(Path.Combine(p.Path, rel), Path.Combine(dir, rel))) copied++;

        var old = ReadInfo(dir);
        var info = new Info
        {
            Name = p.Name,
            LibraryKey = p.LibraryKey ?? old?.LibraryKey,
            AutoSend = p.AutoSend,
            MapSource = mapSource ?? old?.MapSource,
            SentFiles = p.SentFiles
                .Select(f => new SentEntry(Rel(game.Path, f.Path), Rel(p.Path, f.Source), f.Registered))
                .Where(f => !f.Path.StartsWith("..") && !f.Source.StartsWith(".."))
                .ToList(),
        };
        var text = JsonSerializer.Serialize(info, Json) + "\n";
        var infoPath = Path.Combine(dir, InfoFile);
        if (!File.Exists(infoPath) || File.ReadAllText(infoPath) != text) File.WriteAllText(infoPath, text);
        return copied;
    }

    /// <summary>
    /// Takes into the workspace every file of the game folder that is missing there or differs and is newer (another
    /// machine saved it, then git brought it). A map source about to be replaced is kept in maps/.historico first.
    /// With <paramref name="adopt"/> (a conversation just created from the folder) the sent files and options of
    /// conversa.json are applied too. Returns how many files were copied.
    /// </summary>
    public static int Restore(SpriteProject p, GameProject game, bool adopt = false)
    {
        if (DirOf(p, game) is not { } dir || !Directory.Exists(dir)) return 0;
        p.GameFolder ??= Path.GetRelativePath(game.Path, dir).Replace('\\', '/');
        var copied = 0;
        foreach (var rel in SourceFiles(dir))
        {
            var dst = Path.Combine(p.Path, rel);
            if (rel.EndsWith(".map.json", StringComparison.OrdinalIgnoreCase) && File.Exists(dst) && Differs(Path.Combine(dir, rel), dst)
                && File.GetLastWriteTimeUtc(Path.Combine(dir, rel)) > File.GetLastWriteTimeUtc(dst))
                KeepHistory(dst);
            if (CopyIfNewer(Path.Combine(dir, rel), dst)) copied++;
        }
        if ((adopt || p.SentFiles.Count == 0) && ReadInfo(dir) is { } info)
        {
            if (adopt)
            {
                if (info.Name is { Length: > 0 } n) { p.Name = n; p.AutoName = false; }
                p.AutoSend = info.AutoSend;
                p.LibraryKey ??= info.LibraryKey;
            }
            if (info.SentFiles.Count > 0)
            {
                p.SentFiles = info.SentFiles
                    .Select(f => new SentFile(Path.Combine(game.Path, f.Path), Path.Combine(p.Path, f.Source), null, null, f.Registered))
                    .ToList();
                p.SentPath = p.SentFiles.OrderBy(f => f.Path.Count(c => c is '/' or '\\')).First().Path;
            }
        }
        return copied;
    }

    /// <summary>Map source to render after a restore, as the last save recorded it.</summary>
    public static string? MapSourceOf(SpriteProject p, GameProject game) =>
        DirOf(p, game) is { } dir ? ReadInfo(dir)?.MapSource : null;

    /// <summary>
    /// After the restored map is rendered again (a new version number), the sent files point at that version's exports,
    /// so the game files count as sent from it (and nothing is sent again).
    /// </summary>
    public static void AdoptVersion(SpriteProject p, string versionPng)
    {
        var stem = Path.GetFileNameWithoutExtension(versionPng);
        var exportDir = Path.Combine(p.OutputDir, "export", stem);
        p.SentVersion = Path.GetFileName(versionPng);
        p.SentFiles = p.SentFiles.Select(f =>
        {
            // out/export/capitulo1-v168/capitulo1-chao.xml → out/export/capitulo1-v1/capitulo1-chao.xml
            var parts = Path.GetRelativePath(Path.Combine(p.OutputDir, "export"), f.Source).Split(Path.DirectorySeparatorChar, 2);
            return parts.Length == 2 && !parts[0].StartsWith("..") ? f with { Source = Path.Combine(exportDir, parts[1]) } : f;
        }).ToList();
    }

    /// <summary>
    /// Folder of the game that holds the map of a library item (its conversa.json names it, one of its sent files is
    /// it, or one of its map sources exports to it). Null when no machine saved that map yet.
    /// </summary>
    public static string? Find(GameProject game, string libraryKey)
    {
        var root = Path.Combine(game.Path, Root);
        if (!Directory.Exists(root)) return null;
        var content = game.ContentRoot;
        foreach (var dir in Directory.EnumerateDirectories(root).Order())
        {
            if (ReadInfo(dir) is not { } info) continue;
            if (string.Equals(info.LibraryKey, libraryKey, StringComparison.OrdinalIgnoreCase)) return dir;
            foreach (var f in info.SentFiles)
                if (string.Equals(Rel(content, Path.Combine(game.Path, f.Path)), libraryKey, StringComparison.OrdinalIgnoreCase)) return dir;
            foreach (var dest in ExportDests(Path.Combine(dir, "maps")))
                if (string.Equals(dest.Replace('\\', '/'), libraryKey, StringComparison.OrdinalIgnoreCase)) return dir;
        }
        return null;
    }

    /// <summary>Name the conversation's folder gets: the map's file name in the game ("capitulo1"), else the conversation's.</summary>
    private static string NameFor(SpriteProject p, GameProject game)
    {
        string? stem = null;
        if (p.LibraryKey is { Length: > 0 } key) stem = Path.GetFileNameWithoutExtension(key);
        else if (p.SentFiles.Count > 0)
            stem = Path.GetFileNameWithoutExtension(p.SentFiles.OrderBy(f => f.Path.Count(c => c is '/' or '\\')).First().Path);
        else if (ExportDests(Path.Combine(p.Path, "maps")).FirstOrDefault() is { } dest) stem = Path.GetFileNameWithoutExtension(dest);
        stem ??= p.AutoName ? p.Id : p.Name;
        var slug = NonSlug().Replace(stem.ToLowerInvariant(), "-").Trim('-');
        return slug.Length > 0 ? slug : p.Id;
    }

    /// <summary>Workspace-relative paths of the files that are part of the map's source.</summary>
    private static IEnumerable<string> SourceFiles(string root)
    {
        foreach (var name in Files)
            if (File.Exists(Path.Combine(root, name))) yield return name;
        foreach (var top in Dirs)
        {
            var dir = Path.Combine(root, top);
            if (!Directory.Exists(dir)) continue;
            foreach (var file in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
            {
                var rel = Path.GetRelativePath(root, file);
                if (!Skipped(rel)) yield return rel;
            }
        }
    }

    // history, editor backups and the copies of the game's own files (refreshed from the game by the app)
    private static bool Skipped(string rel)
    {
        var parts = rel.Replace('\\', '/').Split('/');
        if (parts.Any(s => s is ".historico" or "node_modules" or ".git")) return true;
        if (parts[0] == "references" && parts.Length > 1 && parts[1].StartsWith("game-", StringComparison.Ordinal)) return true;
        var name = parts[^1];
        return name.Contains(".bak", StringComparison.OrdinalIgnoreCase) || name is ".gitkeep" or ".DS_Store";
    }

    private static bool CopyIfNewer(string src, string dst)
    {
        if (!File.Exists(src)) return false;
        var srcTime = File.GetLastWriteTimeUtc(src);
        if (File.Exists(dst))
        {
            if (!Differs(src, dst)) return false;
            if (File.GetLastWriteTimeUtc(dst) > srcTime) return false; // the other side has the newer edit
        }
        Directory.CreateDirectory(Path.GetDirectoryName(dst)!);
        File.Copy(src, dst, overwrite: true);
        File.SetLastWriteTimeUtc(dst, srcTime);
        return true;
    }

    private static bool Differs(string a, string b)
    {
        var fa = new FileInfo(a);
        var fb = new FileInfo(b);
        return fa.Length != fb.Length || !File.ReadAllBytes(a).AsSpan().SequenceEqual(File.ReadAllBytes(b));
    }

    private static void KeepHistory(string mapJson)
    {
        try
        {
            var dir = Path.Combine(Path.GetDirectoryName(mapJson)!, ".historico");
            Directory.CreateDirectory(dir);
            var stem = Path.GetFileName(mapJson).Replace(".map.json", "", StringComparison.OrdinalIgnoreCase);
            File.Copy(mapJson, Path.Combine(dir, $"{stem}-{DateTime.Now:yyyyMMdd-HHmmss}.map.json"), overwrite: true);
        }
        catch (IOException) { }
    }

    private static Info? ReadInfo(string dir)
    {
        try
        {
            var path = Path.Combine(dir, InfoFile);
            return File.Exists(path) ? JsonSerializer.Deserialize<Info>(File.ReadAllText(path)) : null;
        }
        catch (Exception) { return null; }
    }

    private static IEnumerable<string> ExportDests(string mapsDir)
    {
        if (!Directory.Exists(mapsDir)) yield break;
        foreach (var file in Directory.EnumerateFiles(mapsDir, "*.map.json").Order())
        {
            List<string> dests = [];
            try
            {
                if (JsonNode.Parse(File.ReadAllText(file))?["export"] is JsonArray ex)
                    foreach (var e in ex)
                        if (e?["dest"]?.GetValue<string>() is { Length: > 0 } d) dests.Add(d);
            }
            catch (Exception) { }
            foreach (var d in dests) yield return d;
        }
    }

    private static string Rel(string root, string path) => Path.GetRelativePath(root, path).Replace('\\', '/');

    [GeneratedRegex("[^a-z0-9]+")]
    private static partial Regex NonSlug();
}
