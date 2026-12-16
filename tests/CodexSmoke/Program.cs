// Run on Linux from the repo root. No real account, network request or game workspace.
using AssetsCraft.Core.Claude;
using AssetsCraft.Core.Projects;
using AssetsCraft.Core.Sessions;
using Microsoft.Extensions.Options;

if (!OperatingSystem.IsLinux()) throw new PlatformNotSupportedException();
var root = Directory.CreateTempSubdirectory("codex-smoke-").FullName;
try
{
    Environment.SetEnvironmentVariable("CODEX_HOME", root);
    File.WriteAllText(Path.Combine(root, "models_cache.json"), """
        {"models":[{"slug":"gpt-test","display_name":"GPT Test","visibility":"list"},{"slug":"secret","visibility":"hide"}]}
        """);
    Check(ModelCatalog.All.Single(m => m.Id == "codex:gpt-test").Label == "GPT Test");
    Check(!ModelCatalog.All.Any(m => m.Id == "codex:secret"));
    var executable = Path.Combine(root, "codex");
    File.WriteAllText(executable, """
        #!/bin/sh
        printf '%s\n' "$@" > args
        cat > prompt
        if grep -q test-stop prompt; then sleep 30; fi
        if grep -q test-error prompt; then
          echo '{"type":"turn.failed","error":{"message":"login required"}}'
          exit 1
        fi
        echo '{"type":"thread.started","thread_id":"12345678-1234-1234-1234-123456789abc"}'
        echo '{"type":"item.started","item":{"id":"1","type":"command_execution","command":"pwd"}}'
        echo '{"type":"item.completed","item":{"id":"1","type":"command_execution","aggregated_output":"ok","exit_code":0}}'
        echo '{"type":"item.completed","item":{"type":"agent_message","text":"resposta"}}'
        echo '{"type":"turn.completed"}'
        """);
    File.SetUnixFileMode(executable, UnixFileMode.UserRead | UnixFileMode.UserExecute);
    Environment.SetEnvironmentVariable("PATH", root + ":" + Environment.GetEnvironmentVariable("PATH"));
    var config = Options.Create(new AssetsCraftOptions
    {
        WorkspacesRoot = root, TemplatePath = Path.GetFullPath("template/workspace"),
        Claude = new() { ExecutablePath = Path.Combine(root, "no-claude"), AppendSystemPrompt = "instruções" }
    });
    var store = new ProjectStore(config);
    var runtime = new SharedRuntime(root, store.TemplateDir);
    var project = store.Create();
    var image = Path.Combine(root, "test image.png");
    File.WriteAllBytes(image, [1, 2, 3]);
    string Read(string name) => File.ReadAllText(Path.Combine(project.Path, name));
    await using (var session = new ProjectSession(project, store, runtime, config.Value.Claude))
    {
        Check(session.UsesCodex);
        await Send(session, "olá", [image]);
        Check(Read("args").Contains("--image") && !Read("args").Contains("resume"));
        Check(Read("prompt").Contains("instruções") && Read("prompt").Contains("olá"));
        Check(session.Messages.Any(m => m.Role == ChatRole.Assistant && m.Text == "resposta"));
        Check(session.Messages.Any(m => m.Role == ChatRole.Tool && !m.IsPending && m.ToolOutput == "ok"));
        Check(project.CodexThreadId != null && project.SessionId == null && project.SessionIds.Count == 0);
        session.SetModel("claude-sonnet-5-5");
        Check(!session.UsesCodex);
        session.SetModel("codex:gpt-test");
    }
    var reopened = new ProjectStore(config);
    var saved = reopened.Get(project.Id)!;
    await using var next = new ProjectSession(saved, reopened, runtime, config.Value.Claude);
    Check(next.UsesCodex);
    await Send(next, "retomar", []);
    Check(Read("args").Contains("resume") && Read("args").Contains(project.CodexThreadId!));
    Check(Read("args").Contains("--model\ngpt-test\n"));
    next.ClearChat();
    await Send(next, "test-error", []);
    Check(!Read("args").Contains("resume") && next.Messages.Any(m => m.Role == ChatRole.Error && m.Text.Contains("login required")));
    await next.SendAsync("test-stop", []);
    Check(next.IsBusy);
    await next.InterruptAsync().WaitAsync(TimeSpan.FromSeconds(5));
    Check(!next.IsBusy);
    Console.WriteLine("Codex smoke OK");
}
finally { Directory.Delete(root, recursive: true); }

static void Check(bool value, [System.Runtime.CompilerServices.CallerArgumentExpression(nameof(value))] string? expression = null)
{
    if (!value) throw new Exception(expression);
}

static async Task Send(ProjectSession session, string prompt, string[] images)
{
    var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    session.TurnCompleted += done.SetResult;
    try
    {
        await session.SendAsync(prompt, images);
        await done.Task.WaitAsync(TimeSpan.FromSeconds(5));
    }
    finally { session.TurnCompleted -= done.SetResult; }
}
