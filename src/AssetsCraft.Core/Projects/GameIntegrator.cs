using System.Diagnostics;
using System.Reflection;
using System.Text;
using System.Text.Json;
using AssetsCraft.Core.Claude;

namespace AssetsCraft.Core.Projects;

public enum GameIntegrationState { Idle, Working, Done, Failed }

/// <summary>
/// "Integrar mapa assado": teaches the linked game (once) to draw the ground baked by AssetsCraft
/// (Content/maps/baked/&lt;mapa&gt;/baked.json + PNG chunks) instead of re-autotiling the map .txt.
/// The game's code differs per project, so the change is made by a headless Claude Code run inside the game repo,
/// following the guide docs/mapa-assado.md (embedded), and ends with a dotnet build that must pass.
/// </summary>
public sealed class GameIntegrator : IDisposable
{
    private const int MaxLogLines = 400;
    private static readonly TimeSpan Timeout = TimeSpan.FromMinutes(25);

    private readonly object _lock = new();
    private readonly LinkedList<string> _log = new();
    private Process? _process;
    private bool _cancelled;

    public GameIntegrationState State { get; private set; } = GameIntegrationState.Idle;
    public string Status { get; private set; } = "";

    /// <summary>Raised (on any thread) when the state, status or log change.</summary>
    public event Action? Changed;

    public string Log
    {
        get { lock (_lock) return string.Join('\n', _log); }
    }

    public bool IsBusy => State == GameIntegrationState.Working;

    /// <summary>
    /// True when the game already copies maps/baked to its build output and some game code reads baked.json.
    /// </summary>
    public static bool IsBakedIntegrated(GameProject game)
    {
        try
        {
            if (GameRunner.FindProject(game) is not { } csproj) return false;
            var csprojText = File.ReadAllText(csproj).Replace('\\', '/');
            if (!csprojText.Contains("maps/baked", StringComparison.OrdinalIgnoreCase)) return false;
            var dir = Path.GetDirectoryName(csproj)!;
            return Directory.EnumerateFiles(dir, "*.cs", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true })
                .Where(f => !Path.GetRelativePath(dir, f).Split(Path.DirectorySeparatorChar).Any(s => s is "bin" or "obj"))
                .Any(f => File.ReadAllText(f).Contains("baked.json", StringComparison.Ordinal));
        }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }

    /// <summary>The integration guide shipped with the app (docs/mapa-assado.md).</summary>
    public static string Guide()
    {
        using var s = typeof(GameIntegrator).Assembly.GetManifestResourceStream("AssetsCraft.mapa-assado.md")
                      ?? throw new InvalidOperationException("Guia do mapa assado não está no app.");
        using var r = new StreamReader(s, Encoding.UTF8);
        return r.ReadToEnd();
    }

    public async Task IntegrateBakedAsync(GameProject game, ClaudeCodeOptions options)
    {
        if (IsBusy) return;
        lock (_lock) _log.Clear();
        _cancelled = false;

        var csproj = GameRunner.FindProject(game);
        if (csproj is null)
        {
            Set(GameIntegrationState.Failed, "Não achei o projeto executável (.csproj) do jogo");
            return;
        }

        Set(GameIntegrationState.Working, "Integrando… o Claude está ajustando o código do jogo");
        AddLog($"Projeto: {csproj}");
        try
        {
            var exit = await RunClaudeAsync(game, csproj, options);
            if (_cancelled)
            {
                Set(GameIntegrationState.Failed, "Integração cancelada (o que já foi alterado continua no jogo)");
                return;
            }
            if (exit != 0)
            {
                Set(GameIntegrationState.Failed, $"Claude saiu com erro ({exit}) — veja o log");
                return;
            }
            if (!IsBakedIntegrated(game))
            {
                Set(GameIntegrationState.Failed, "Terminou, mas a integração não foi encontrada no jogo — veja o log");
                return;
            }

            Set(GameIntegrationState.Working, "Conferindo: compilando o jogo…");
            var (ok, errors) = await BuildAsync(csproj);
            if (!ok)
            {
                Set(GameIntegrationState.Failed, "Integrado, mas o jogo não compila: " + errors);
                return;
            }
            Set(GameIntegrationState.Done, "Mapa assado integrado. Use Reabrir jogo.");
        }
        catch (Exception ex)
        {
            AddLog(ex.ToString());
            Set(GameIntegrationState.Failed, "Falhou: " + ex.Message);
        }
        finally
        {
            _process?.Dispose();
            _process = null;
        }
    }

    public void Cancel()
    {
        if (!IsBusy) return;
        _cancelled = true;
        ChildProcesses.KillTree(_process);
    }

    private async Task<int> RunClaudeAsync(GameProject game, string csproj, ClaudeCodeOptions options)
    {
        var rel = Path.GetRelativePath(game.Path, csproj);
        var prompt =
            "Você está no repositório de um jogo. Integre o \"mapa assado\" do Tecelume neste jogo, uma vez só, seguindo o guia abaixo.\n\n" +
            $"Projeto executável: {rel}\n\n" +
            "Regras:\n" +
            "- Leia o código real antes (leitura do mapa, renderer do chão, .csproj) e adapte o guia a ele: nomes, namespaces e assinaturas daqui. O exemplo do guia é do Petals-and-Pests e pode estar desatualizado.\n" +
            "- Se já estiver parcialmente integrado, complete ou corrija; não duplique.\n" +
            "- Mude só o necessário. Sem o baked.json o jogo deve se comportar exatamente como antes.\n" +
            "- Não altere nem apague arquivos de Content/ (mapas, imagens, Content.mgcb). Não faça git commit, stash, reset nem checkout.\n" +
            $"- No fim rode `dotnet build \"{rel}\" -nologo -v q` e corrija até compilar sem erros.\n" +
            "- Responda no fim, em português, em até 5 linhas: arquivos alterados e o que cada um ganhou.\n\n" +
            "=== GUIA ===\n" + Guide();

        var args = new List<string>
        {
            "-p", prompt, "--output-format", "stream-json", "--verbose", "--no-session-persistence",
            "--permission-mode", "acceptEdits",
            "--allowedTools", "Read", "Edit", "Write", "Glob", "Grep", "Bash(dotnet build:*)", "Bash(dotnet --version)",
            "Bash(ls:*)", "Bash(git status:*)", "Bash(git diff:*)",
        };
        if (!string.IsNullOrWhiteSpace(options.Model)) { args.Add("--model"); args.Add(options.Model); }
        if (!string.IsNullOrWhiteSpace(options.SettingSources)) { args.Add("--setting-sources"); args.Add(options.SettingSources); }

        var psi = CommandResolver.Create(options.ExecutablePath, args, game.Path);
        // the build inside Claude must find the same dotnet the app uses
        if (GameRunner.FindDotnet() is { } dotnet)
        {
            var dir = Path.GetDirectoryName(dotnet)!;
            psi.Environment["DOTNET_ROOT"] = dir;
            psi.Environment["PATH"] = dir + Path.PathSeparator + (psi.Environment.TryGetValue("PATH", out var p) ? p : Environment.GetEnvironmentVariable("PATH"));
        }

        var process = ChildProcesses.Start(psi);
        _process = process;
        process.ErrorDataReceived += (_, e) => { if (!string.IsNullOrWhiteSpace(e.Data)) AddLog("! " + e.Data); };
        process.BeginErrorReadLine();

        using var timeout = new CancellationTokenSource(Timeout);
        try
        {
            while (await process.StandardOutput.ReadLineAsync(timeout.Token) is { } line)
                OnEvent(line);
            await process.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException)
        {
            AddLog($"Tempo esgotado ({Timeout.TotalMinutes:0} min).");
            ChildProcesses.KillTree(process);
            return -1;
        }
        return process.ExitCode;
    }

    /// <summary>One stream-json line: show the assistant's text and a short line per tool call.</summary>
    private void OnEvent(string line)
    {
        try
        {
            using var doc = JsonDocument.Parse(line);
            var root = doc.RootElement;
            var type = root.TryGetProperty("type", out var t) ? t.GetString() : null;
            if (type == "assistant" && root.TryGetProperty("message", out var msg) &&
                msg.TryGetProperty("content", out var content) && content.ValueKind == JsonValueKind.Array)
            {
                foreach (var c in content.EnumerateArray())
                {
                    var kind = c.TryGetProperty("type", out var k) ? k.GetString() : null;
                    if (kind == "text" && c.TryGetProperty("text", out var text))
                        foreach (var l in (text.GetString() ?? "").Split('\n'))
                            if (l.Trim().Length > 0) AddLog(l);
                    if (kind == "tool_use") AddLog("• " + ToolLine(c));
                }
            }
            else if (type == "result")
            {
                var err = root.TryGetProperty("is_error", out var e) && e.ValueKind == JsonValueKind.True;
                if (err && root.TryGetProperty("result", out var r)) AddLog("Erro: " + r.GetString());
            }
        }
        catch (JsonException)
        {
            if (line.Trim().Length > 0) AddLog(line);
        }
    }

    private static string ToolLine(JsonElement c)
    {
        var name = c.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "";
        if (!c.TryGetProperty("input", out var input) || input.ValueKind != JsonValueKind.Object) return name;
        foreach (var key in new[] { "file_path", "command", "pattern", "path" })
            if (input.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String)
            {
                var s = v.GetString() ?? "";
                return $"{name} {(s.Length > 140 ? s[..140] + "…" : s)}";
            }
        return name;
    }

    private async Task<(bool Ok, string Errors)> BuildAsync(string csproj)
    {
        var dotnet = GameRunner.FindDotnet() ?? "dotnet";
        var psi = CommandResolver.Create(dotnet, ["build", csproj, "-nologo", "-v", "q", "-clp:NoSummary"], Path.GetDirectoryName(csproj)!);
        using var p = ChildProcesses.Start(psi);
        var output = new List<string>();
        p.ErrorDataReceived += (_, e) => { if (e.Data is not null) lock (output) output.Add(e.Data); };
        p.BeginErrorReadLine();
        while (await p.StandardOutput.ReadLineAsync() is { } l) lock (output) output.Add(l);
        await p.WaitForExitAsync();
        List<string> errors;
        lock (output)
        {
            foreach (var l in output.Where(l => l.Trim().Length > 0)) AddLog(l);
            errors = output.Where(l => l.Contains(" error ", StringComparison.OrdinalIgnoreCase)).Select(l => l.Trim()).Distinct().Take(3).ToList();
        }
        return (p.ExitCode == 0, errors.Count > 0 ? string.Join("; ", errors) : $"saída {p.ExitCode}");
    }

    private void AddLog(string line)
    {
        lock (_lock)
        {
            _log.AddLast(line);
            while (_log.Count > MaxLogLines) _log.RemoveFirst();
        }
        Changed?.Invoke();
    }

    private void Set(GameIntegrationState state, string status)
    {
        State = state;
        Status = status;
        Changed?.Invoke();
    }

    public void Dispose() => Cancel();
}
