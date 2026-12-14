using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace AssetsCraft.Core.Claude;

/// <summary>One Codex CLI process per turn. Resume the thread from the project, never the user's --last.</summary>
internal sealed class CodexSession(ClaudeCodeOptions options, string directory, Action<ClaudeEvent> emit)
{
    private volatile Process? _process;
    private volatile bool _stopping;
    private Task _turn = Task.CompletedTask;
    public bool IsBusy => _process is not null;

    public void Send(string? thread, string? model, string prompt, IReadOnlyList<string> images)
    {
        if (IsBusy) throw new InvalidOperationException("O Codex ainda está trabalhando.");
        var executable = CommandResolver.Resolve("codex");
        if (!File.Exists(executable))
            throw new InvalidOperationException("Instale o Codex CLI e conecte sua conta com codex login.");

        List<string> args = ["exec", "--sandbox", "workspace-write"];
        if (thread != null) args.Add("resume");
        args.AddRange(["--json", "--skip-git-repo-check"]);
        if (model != null) args.AddRange(["--model", model]);
        foreach (var image in images) args.AddRange(["--image", image]);
        if (thread != null) args.Add(Guid.Parse(thread).ToString());
        args.Add("-");

        var psi = CommandResolver.Create(executable, args, directory);
        psi.RedirectStandardInput = true;
        psi.StandardInputEncoding = new UTF8Encoding(false);
        if (options.Environment.TryGetValue("DOTNET_ROOT", out var dotnetRoot))
        {
            psi.Environment["DOTNET_ROOT"] = dotnetRoot;
            psi.Environment["PATH"] = dotnetRoot + Path.PathSeparator + psi.Environment["PATH"];
        }
        var guide = options.AppendSystemPromptFile is { } guideFile && File.Exists(guideFile)
            ? "\n\n" + File.ReadAllText(guideFile, Encoding.UTF8).Trim()
            : "";
        var input = options.AppendSystemPrompt + guide + "\n\nPedido do usuário:\n" + prompt;
        _stopping = false;
        var process = ChildProcesses.Start(psi);
        _process = process;
        _turn = Task.Run(() => RunAsync(process, input));
    }

    public Task InterruptAsync()
    {
        _stopping = true;
        ChildProcesses.KillTree(_process);
        return _turn;
    }

    private async Task RunAsync(Process process, string input)
    {
        var timer = Stopwatch.StartNew();
        string? error = null;
        bool completed = false;
        try
        {
            var stderr = process.StandardError.ReadToEndAsync();
            var write = WriteAsync(process, input);
            while (await process.StandardOutput.ReadLineAsync() is { } line)
            {
                if (string.IsNullOrWhiteSpace(line)) continue;
                using var doc = JsonDocument.Parse(line);
                var root = doc.RootElement;
                switch (Field(root, "type"))
                {
                    case "thread.started":
                        if (Guid.TryParse(Field(root, "thread_id"), out var id))
                            emit(new SessionInitEvent(id.ToString(), ModelCatalog.Codex));
                        break;
                    case "item.started":
                    case "item.completed":
                        HandleItem(root.GetProperty("item"), Field(root, "type") == "item.completed");
                        break;
                    case "turn.completed":
                        completed = true;
                        error = null; // transient retries can emit error events
                        break;
                    case "turn.failed":
                        error = Field(root.GetProperty("error"), "message");
                        break;
                    case "error":
                        error = Field(root, "message");
                        break;
                }
            }
            await process.WaitForExitAsync();
            var details = await stderr;
            if (!completed || process.ExitCode != 0)
                error ??= string.IsNullOrWhiteSpace(details) ? $"Codex encerrou com código {process.ExitCode}." : details;
            await write;
        }
        catch (Exception ex)
        {
            error ??= ex.Message;
            ChildProcesses.KillTree(process);
        }
        finally
        {
            process.Dispose();
            if (_stopping) error = "Resposta interrompida.";
            if (error is not null && string.IsNullOrWhiteSpace(error)) error = "Verifique o login com codex login status.";
            if (error?.Length > 1800) error = error[^1800..];
            _process = null;
            emit(new TurnCompletedEvent(error != null, "Codex", error, null, timer.ElapsedMilliseconds, null));
        }
    }

    private static async Task WriteAsync(Process process, string input)
    {
        using var writer = process.StandardInput;
        await writer.WriteAsync(input);
    }

    private static string Field(JsonElement obj, string key) =>
        obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(key, out var value) ? value.ToString() : "";

    private void HandleItem(JsonElement item, bool done)
    {
        var id = Field(item, "id");
        switch (Field(item, "type"))
        {
            case "agent_message" when done:
                emit(new AssistantTextEvent(Field(item, "text")));
                break;
            case "command_execution":
                if (!done) emit(new ToolUseEvent(id, "Bash", Field(item, "command")));
                else
                {
                    var output = Field(item, "aggregated_output");
                    emit(new ToolResultEvent(id, output.Length > 4000 ? output[^4000..] : output,
                        Field(item, "status") == "failed" || Field(item, "exit_code") is not ("" or "0")));
                }
                break;
            case "file_change" when done:
                var paths = item.GetProperty("changes").EnumerateArray().Select(c => Field(c, "path"));
                emit(new ToolUseEvent(id, "Edit", string.Join(", ", paths)));
                emit(new ToolResultEvent(id, "", Field(item, "status") == "failed"));
                break;
        }
    }
}
