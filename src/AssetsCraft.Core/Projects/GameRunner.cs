using System.Diagnostics;
using System.Text;
using System.Xml.Linq;

namespace AssetsCraft.Core.Projects;

public enum GameRunState { Idle, Building, Running, BuildFailed, Crashed }

/// <summary>
/// "Executar" (F5): builds the linked game's executable project with <c>dotnet build</c> and starts it. If the game is
/// already open (started here or anywhere else, e.g. by another terminal) it is closed first, so one click always
/// shows the latest assets. Only processes running the game's own build output are ever closed.
/// </summary>
public sealed class GameRunner : IDisposable
{
    private const int MaxLogLines = 400;

    private readonly object _lock = new();
    private readonly LinkedList<string> _log = new();
    private Process? _game;
    private CancellationTokenSource? _cts;

    public GameRunState State { get; private set; } = GameRunState.Idle;
    public string Status { get; private set; } = "";
    public string? ProjectFile { get; private set; }

    /// <summary>Raised (on any thread) when <see cref="State"/>, <see cref="Status"/> or the log change.</summary>
    public event Action? Changed;

    public string Log
    {
        get { lock (_lock) return string.Join('\n', _log); }
    }

    public bool IsBusy => State == GameRunState.Building;

    /// <summary>The executable project of the game (OutputType Exe/WinExe), preferring the one next to Content.mgcb.</summary>
    public static string? FindProject(GameProject game)
    {
        try
        {
            var candidates = Directory.EnumerateFiles(game.Path, "*.csproj", new EnumerationOptions
                {
                    RecurseSubdirectories = true, MaxRecursionDepth = 3, IgnoreInaccessible = true,
                })
                .Where(f => !Path.GetRelativePath(game.Path, f).Split(Path.DirectorySeparatorChar).Any(s => s is "bin" or "obj"))
                .Where(IsExecutable)
                .ToList();
            return candidates
                .OrderByDescending(f => File.Exists(Path.Combine(Path.GetDirectoryName(f)!, "Content", "Content.mgcb")))
                .ThenBy(f => f.Length)
                .FirstOrDefault();
        }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
    }

    private static bool IsExecutable(string csproj)
    {
        try
        {
            var type = XDocument.Load(csproj).Descendants().FirstOrDefault(e => e.Name.LocalName == "OutputType")?.Value.Trim();
            return type is not null && (type.Equals("Exe", StringComparison.OrdinalIgnoreCase) || type.Equals("WinExe", StringComparison.OrdinalIgnoreCase));
        }
        catch { return false; }
    }

    /// <summary>Builds and (re)opens the game. Safe to call while it is running: that instance is closed after a good build.</summary>
    public async Task RunAsync(GameProject game)
    {
        if (IsBusy) return;
        var project = FindProject(game);
        ProjectFile = project;
        if (project is null)
        {
            Set(GameRunState.BuildFailed, "Não achei um projeto executável (.csproj com OutputType Exe/WinExe) no jogo.");
            return;
        }
        var dotnet = FindDotnet();
        if (dotnet is null)
        {
            Set(GameRunState.BuildFailed, "Não achei o comando dotnet (instale o .NET SDK ou defina DOTNET_ROOT).");
            return;
        }

        _cts?.Cancel();
        var cts = _cts = new CancellationTokenSource();
        lock (_lock) _log.Clear();
        var projectDir = Path.GetDirectoryName(project)!;

        // Windows locks the running .exe, so the build could not replace it: close the game first there
        if (OperatingSystem.IsWindows()) CloseRunning(projectDir);

        Set(GameRunState.Building, "Compilando o jogo…");
        var sw = Stopwatch.StartNew();
        int code;
        try
        {
            code = await RunToEndAsync(dotnet, ["build", project, "-nologo", "-v", "q", "-clp:NoSummary"], projectDir, cts.Token);
        }
        catch (OperationCanceledException) { return; }
        catch (Exception ex)
        {
            Set(GameRunState.BuildFailed, "Falha ao compilar: " + ex.Message);
            return;
        }
        if (code != 0)
        {
            var errors = ErrorLines().Take(3).ToList();
            Set(GameRunState.BuildFailed, errors.Count > 0 ? "Erro ao compilar: " + errors[0] : $"Erro ao compilar (código {code}).");
            return;
        }

        // good build: now replace the running game (if any) with the new one
        CloseRunning(projectDir);
        try
        {
            var psi = new ProcessStartInfo(dotnet)
            {
                WorkingDirectory = projectDir,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            foreach (var a in new[] { "run", "--no-build", "--project", project }) psi.ArgumentList.Add(a);
            var p = new Process { StartInfo = psi, EnableRaisingEvents = true };
            p.OutputDataReceived += (_, e) => { if (e.Data is not null) AddLog(e.Data); };
            p.ErrorDataReceived += (_, e) => { if (e.Data is not null) AddLog(e.Data); };
            var started = DateTime.Now;
            p.Exited += (_, _) =>
            {
                if (!ReferenceEquals(_game, p)) return;
                int exit;
                try { exit = p.ExitCode; } catch { exit = 0; }
                // Exited can come before the last lines of output: wait for them, the crash reason is there
                try { Task.Run(() => p.WaitForExit()).Wait(3000); } catch { /* gone */ }
                if (!ReferenceEquals(_game, p)) return;
                _game = null;
                if (exit != 0 && exit != 137 && exit != 143 && (DateTime.Now - started).TotalSeconds < 120)
                    Set(GameRunState.Crashed, CrashReason() is { } why
                        ? $"O jogo fechou com erro: {why}"
                        : $"O jogo fechou com erro (código {exit}). Veja o log.");
                else Set(GameRunState.Idle, "Jogo fechado.");
            };
            p.Start();
            p.BeginOutputReadLine();
            p.BeginErrorReadLine();
            _game = p;
            Set(GameRunState.Running, $"Jogo aberto · compilado em {sw.Elapsed.TotalSeconds:0}s");
        }
        catch (Exception ex)
        {
            Set(GameRunState.Crashed, "Não consegui abrir o jogo: " + ex.Message);
        }
    }

    /// <summary>Closes the game (the one started here and any other instance of its build output).</summary>
    public void Stop(GameProject game)
    {
        _cts?.Cancel();
        var project = FindProject(game);
        if (project is not null) CloseRunning(Path.GetDirectoryName(project)!);
        else KillTree(_game);
        _game = null;
        Set(GameRunState.Idle, "Jogo fechado.");
    }

    // ------------------------------------------------------------------ processes

    private void CloseRunning(string projectDir)
    {
        var mine = _game;
        _game = null;
        KillTree(mine);
        foreach (var pid in FindGameProcesses(projectDir))
        {
            try { KillTree(Process.GetProcessById(pid)); } catch { /* already gone */ }
        }
    }

    /// <summary>
    /// Processes running something from &lt;project&gt;/bin/: the game's apphost, or <c>dotnet</c> running its dll.
    /// Our own process is never included.
    /// </summary>
    private static List<int> FindGameProcesses(string projectDir)
    {
        var bin = Path.GetFullPath(Path.Combine(projectDir, "bin")) + Path.DirectorySeparatorChar;
        var found = new List<int>();
        var self = Environment.ProcessId;
        if (OperatingSystem.IsLinux())
        {
            foreach (var dir in Directory.EnumerateDirectories("/proc"))
            {
                if (!int.TryParse(Path.GetFileName(dir), out var pid) || pid == self) continue;
                try
                {
                    var exe = new FileInfo(Path.Combine(dir, "exe")).LinkTarget ?? "";
                    var args = File.ReadAllText(Path.Combine(dir, "cmdline")).Split('\0', StringSplitOptions.RemoveEmptyEntries);
                    // the apphost itself, or "dotnet <bin>/Game.dll" (never e.g. an editor that has a file of bin/ open)
                    var isApp = exe.StartsWith(bin, StringComparison.Ordinal);
                    var isDotnetDll = Path.GetFileName(exe) == "dotnet" && args.Length > 1 &&
                                      args[1].StartsWith(bin, StringComparison.Ordinal) && args[1].EndsWith(".dll", StringComparison.Ordinal);
                    if (isApp || isDotnetDll) found.Add(pid);
                }
                catch { /* not ours to read */ }
            }
            return found;
        }
        foreach (var p in Process.GetProcesses())
        {
            try
            {
                if (p.Id != self && p.MainModule?.FileName is { } file &&
                    Path.GetFullPath(file).StartsWith(bin, StringComparison.OrdinalIgnoreCase))
                    found.Add(p.Id);
            }
            catch { /* access denied */ }
            finally { p.Dispose(); }
        }
        return found;
    }

    private static void KillTree(Process? p)
    {
        if (p is null) return;
        try
        {
            if (!p.HasExited)
            {
                p.Kill(entireProcessTree: true);
                p.WaitForExit(3000);
            }
        }
        catch { /* already gone */ }
    }

    private async Task<int> RunToEndAsync(string file, string[] args, string cwd, CancellationToken ct)
    {
        var psi = new ProcessStartInfo(file)
        {
            WorkingDirectory = cwd,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = new Process { StartInfo = psi };
        p.OutputDataReceived += (_, e) => { if (e.Data is not null) AddLog(e.Data); };
        p.ErrorDataReceived += (_, e) => { if (e.Data is not null) AddLog(e.Data); };
        p.Start();
        p.BeginOutputReadLine();
        p.BeginErrorReadLine();
        try { await p.WaitForExitAsync(ct); }
        catch (OperationCanceledException)
        {
            KillTree(p);
            throw;
        }
        return p.ExitCode;
    }

    /// <summary>"System.IO.FileNotFoundException: Error loading …" from the .NET crash report in the game's output.</summary>
    private string? CrashReason()
    {
        List<string> lines;
        lock (_lock) lines = _log.ToList();
        const string Mark = "Unhandled exception.";
        var line = lines.LastOrDefault(l => l.StartsWith(Mark, StringComparison.Ordinal))?[Mark.Length..].Trim();
        if (string.IsNullOrEmpty(line)) return null;
        return line.Length > 180 ? line[..180] + "…" : line;
    }

    private IEnumerable<string> ErrorLines()
    {
        List<string> lines;
        lock (_lock) lines = _log.ToList();
        return lines.Where(l => l.Contains(" error ", StringComparison.OrdinalIgnoreCase) || l.Contains(": erro ", StringComparison.OrdinalIgnoreCase))
            .Select(l => l.Trim())
            .Distinct();
    }

    /// <summary>dotnet from DOTNET_ROOT, the PATH or ~/.dotnet.</summary>
    public static string? FindDotnet()
    {
        var exe = OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet";
        var dirs = new List<string?> { Environment.GetEnvironmentVariable("DOTNET_ROOT") };
        dirs.AddRange((Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator));
        dirs.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".dotnet"));
        if (OperatingSystem.IsWindows()) dirs.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "dotnet"));
        else { dirs.Add("/usr/share/dotnet"); dirs.Add("/usr/lib/dotnet"); dirs.Add("/usr/local/share/dotnet"); }
        foreach (var d in dirs)
        {
            if (string.IsNullOrWhiteSpace(d)) continue;
            var f = Path.Combine(d, exe);
            if (File.Exists(f)) return f;
        }
        return null;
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

    private void Set(GameRunState state, string status)
    {
        State = state;
        Status = status;
        Changed?.Invoke();
    }

    public void Dispose()
    {
        _cts?.Cancel();
        // the game keeps running when AssetsCraft closes: only drop our handle
        _game?.Dispose();
    }
}
