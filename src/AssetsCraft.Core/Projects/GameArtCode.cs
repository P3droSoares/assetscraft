using System.Text;

namespace AssetsCraft.Core.Projects;

/// <summary>
/// The linked game's art generator, when its art is drawn in code (e.g. &lt;repo&gt;/tools/art: palette, terrain,
/// shapes, one script per sprite). A read-only copy goes to references/game-art/ so Claude draws new tiles and sprites
/// the same way, with the same palette and techniques, instead of typing pixels; its scripts may import the modules.
/// </summary>
public static class GameArtCode
{
    public const string Folder = "references/game-art";
    private const long MaxBytes = 4_000_000;
    private const int MaxFiles = 400;

    /// <summary>Where games usually keep an art generator, relative to the repository.</summary>
    private static readonly string[] Candidates = ["tools/art", "tools/sprites", "art/tools", "art/src", "tools/gfx"];

    private static readonly HashSet<string> CodeExtensions = new(StringComparer.OrdinalIgnoreCase)
        { ".js", ".mjs", ".cjs", ".ts", ".py", ".md", ".json", ".txt" };

    private static readonly HashSet<string> SkipDirs = new(StringComparer.OrdinalIgnoreCase)
        { "node_modules", "bin", "obj", ".git", "out", "dist", "build" };

    /// <summary>Appended to the system prompt of sprite, tile and map conversations.</summary>
    public const string Instructions =
        "DESENHE POR CÓDIGO: pixel art boa vem de geometria, ruído e sombreamento calculados, não de pixels digitados. " +
        "Para tiles, texturas, relevo, bordas, curvas, quinas e qualquer forma maior que uns poucos pixels, escreva um script " +
        "em scripts/<nome>.mjs que gera o PNG em assets/<nome>.png (use tools/draw.mjs ou pngjs) e rode `node scripts/<nome>.mjs` " +
        "(um comando por vez, sem && nem |). O .sprite.json usa o resultado com { \"image\": \"assets/<nome>.png\", \"crop\": [x, y, w, h] }. " +
        "Gere o conjunto inteiro num laço (todas as quinas internas e externas, pontas, variações), com o mesmo código de borda " +
        "para todas as peças, e semente fixa no aleatório. pixels/patch digitados só para retoques de 1 a 3 pixels. " +
        "Se references/game-art/ existir, é a cópia (só leitura) do gerador de arte do próprio jogo: leia o INDEX.md e o README, " +
        "estude os scripts de sprites parecidos com o pedido e desenhe com a paleta e as técnicas dele (pode importar os módulos " +
        "de lá com createRequire). O asset novo tem que parecer feito pelo mesmo gerador.";

    /// <summary>The game's art generator folder, or null when its art is not made in code.</summary>
    public static string? Find(GameProject? game)
    {
        if (game is not { Exists: true }) return null;
        foreach (var rel in Candidates)
        {
            var dir = Path.Combine(game.Path, rel.Replace('/', Path.DirectorySeparatorChar));
            if (Directory.Exists(dir) && Files(dir).Any(f => f.Extension is ".js" or ".mjs" or ".cjs" or ".py" or ".ts"))
                return dir;
        }
        return null;
    }

    /// <summary>Refreshes references/game-art/ from the game (removed when it has none). Returns how many files it holds.</summary>
    public static int Sync(SpriteProject project, GameProject? game)
    {
        var dest = Path.Combine(project.Path, Folder.Replace('/', Path.DirectorySeparatorChar));
        try
        {
            if (Find(game) is not { } source)
            {
                if (Directory.Exists(dest)) Directory.Delete(dest, recursive: true);
                return 0;
            }
            var picked = new List<FileInfo>();
            long total = 0;
            foreach (var f in Files(source).OrderBy(f => f.FullName.Length))
            {
                if (picked.Count >= MaxFiles || total + f.Length > MaxBytes) break;
                picked.Add(f);
                total += f.Length;
            }

            Directory.CreateDirectory(dest);
            var keep = new HashSet<string>(StringComparer.Ordinal) { Path.Combine(dest, "INDEX.md") };
            foreach (var f in picked)
            {
                var target = Path.Combine(dest, Path.GetRelativePath(source, f.FullName));
                keep.Add(target);
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                var t = new FileInfo(target);
                if (!t.Exists || t.Length != f.Length || t.LastWriteTimeUtc < f.LastWriteTimeUtc) f.CopyTo(target, overwrite: true);
            }
            foreach (var stale in Directory.EnumerateFiles(dest, "*", SearchOption.AllDirectories).Where(f => !keep.Contains(f)).ToList())
                File.Delete(stale);

            var rel = Path.GetRelativePath(game!.Path, source).Replace('\\', '/');
            var index = new StringBuilder()
                .AppendLine($"# Gerador de arte do jogo: {game.Name}")
                .AppendLine()
                .AppendLine($"Cópia (só leitura, atualizada pelo app) de `{rel}/` do repositório do jogo: a arte do jogo é desenhada")
                .AppendLine("por estes scripts. Leia o README (se houver), a paleta e os scripts de sprites parecidos com o pedido;")
                .AppendLine("desenhe o novo asset com a mesma paleta e as mesmas técnicas (contorno, tons, ruído, luz).")
                .AppendLine("Seus scripts ficam em `scripts/` e podem importar estes módulos:")
                .AppendLine()
                .AppendLine("```js")
                .AppendLine("import { createRequire } from 'node:module';")
                .AppendLine("const require = createRequire(import.meta.url);")
                .AppendLine("const lib = require('../references/game-art/lib/<modulo>.js'); // exemplo")
                .AppendLine("```")
                .AppendLine()
                .AppendLine("Não edite nada aqui: o app recopia do jogo.")
                .AppendLine()
                .AppendLine("| arquivo | tamanho |")
                .AppendLine("|---|---|");
            foreach (var f in picked)
                index.AppendLine($"| {Path.GetRelativePath(source, f.FullName).Replace('\\', '/')} | {f.Length / 1024.0:0.#} KB |");
            File.WriteAllText(Path.Combine(dest, "INDEX.md"), index.ToString());
            return picked.Count;
        }
        catch (IOException) { return 0; }
        catch (UnauthorizedAccessException) { return 0; }
    }

    private static IEnumerable<FileInfo> Files(string dir)
    {
        var stack = new Stack<DirectoryInfo>([new DirectoryInfo(dir)]);
        while (stack.Count > 0)
        {
            var d = stack.Pop();
            FileSystemInfo[] entries;
            try { entries = d.GetFileSystemInfos(); }
            catch (IOException) { continue; }
            catch (UnauthorizedAccessException) { continue; }
            foreach (var e in entries)
            {
                if (e is DirectoryInfo sub)
                {
                    if (!SkipDirs.Contains(sub.Name) && !sub.Attributes.HasFlag(FileAttributes.ReparsePoint)) stack.Push(sub);
                }
                else if (e is FileInfo f && CodeExtensions.Contains(f.Extension)) yield return f;
            }
        }
    }
}
