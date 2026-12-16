using System.Diagnostics;
using System.Text;
using System.Text.Json;
using AssetsCraft.Core.Claude;
using AssetsCraft.Core.Projects;

namespace AssetsCraft.Core.Sessions;

/// <summary>
/// Everything the UI needs for one project: the Claude Code conversation, chat history,
/// and dependency setup.
/// </summary>
public sealed class ProjectSession : IAsyncDisposable
{
    /// <summary>A sprite version is out/<name>.png (sheet) with its .json metadata next to it.</summary>
    public const string SheetExtension = ".png";

    private readonly ProjectStore _store;
    private readonly ClaudeCodeSession _claude;
    private readonly CodexSession _codex;
    public bool UsesCodex => ModelCatalog.IsCodex(Project.Model);
    private readonly object _lock = new();
    private readonly List<ChatMessage> _messages;
    private readonly string _chatFile;
    private bool _disposed;

    private readonly SharedRuntime _runtime;
    private bool _artCodeNoted;

    public ProjectSession(SpriteProject project, ProjectStore store, SharedRuntime runtime, ClaudeCodeOptions options)
    {
        Project = project;
        _store = store;
        _runtime = runtime;
        _options = options;
        _chatFile = Path.Combine(project.Path, ".assetscraft", "chat.json");
        _messages = LoadChat();
        // what this conversation may produce (static sprite, tiles, animation of a base sprite…)
        var kind = AssetKinds.Get(project.Kind);
        // new sprites and tiles follow the style of the PNGs already in the linked game (animations keep their base)
        var instructions = project.Kind == AssetKind.Dev ? kind.Instructions
            : (project.Kind is AssetKind.Sprite or AssetKind.Tile or AssetKind.Map
                ? kind.Instructions + "\n\n" + GameStyleSample.Instructions + "\n\n" + GameArtCode.Instructions
                : kind.Instructions) + "\n\n" + GamePalette.Instructions;
        if (project.TileEdit is { } te) instructions += "\n\n" + TileEditBrief(te);
        if (project.GameSprite is { } gs) instructions += "\n\n" + GameSpriteBrief(gs);
        var agentOptions = IsDev ? DevOptions(options, instructions, project) : options.WithAppendedPrompt(instructions);
        // the game's pixel art guide, refreshed before every message (SyncGuide); used only while the file exists
        if (PixelArtGuide.AppliesTo(project.Kind)) agentOptions.AppendSystemPromptFile = PixelArtGuide.WorkspacePath(project.Path);
        if (project.Model is null && project.SessionId is null && !File.Exists(CommandResolver.Resolve(options.ExecutablePath))
            && File.Exists(CommandResolver.Resolve("codex")))
        {
            project.Model = ModelCatalog.Codex;
            _store.Save(project);
        }
        _codex = new CodexSession(agentOptions, WorkDir, OnClaudeEvent);
        _claude = new ClaudeCodeSession(agentOptions, WorkDir, project.SessionId);
        if (!UsesCodex && project.Model is not null) _claude.Model = project.Model;
        _claude.EventReceived += OnClaudeEvent;

        SyncManagedFiles(store.TemplateDir, project.Path, project.Kind);

        if (_messages.Count == 0 && project.Kind == AssetKind.Animation && project.BaseSpriteName is { } baseName)
        {
            _messages.Add(new ChatMessage
            {
                Role = ChatRole.Milestone,
                Milestone = Milestones.Animate,
                Text = $"Animar · base {baseName}",
                LinkId = project.BaseConversationId,
            });
            _messages.Add(new ChatMessage
            {
                Role = ChatRole.System,
                Text = "O design do sprite base fica fixo; descreva a animação que você quer " +
                       "(ex.: “andar para a direita, 6 quadros”). Cada pedido acrescenta uma animação à folha.",
            });
        }

        if (_messages.Count == 0 && project.GameSprite is { } sprite)
        {
            _messages.Add(new ChatMessage
            {
                Role = ChatRole.System,
                Text = $"Sprite do jogo · {sprite.Region} ({sprite.W}×{sprite.H}) do atlas {sprite.Atlas}. A v1 é o sprite como está hoje. " +
                       "Edite os pixels no editor ao lado ou descreva a mudança aqui. Quando gostar de uma versão, use “Enviar ao jogo”: " +
                       "uma conversa de desenvolvimento leva o desenho para o código de arte do jogo e gera o atlas de novo.",
            });
        }

        if (_messages.Count == 0 && project.TileEdit is { } edit)
        {
            _messages.Add(new ChatMessage
            {
                Role = ChatRole.System,
                Text = $"Estúdio de tile · {edit.TileName ?? $"tile {edit.Tile}"} ({edit.TileWidth}×{edit.TileHeight}) da camada " +
                       $"{edit.Layer}, {edit.ScopeText}. A v1 é o tile como está hoje. Descreva o que mudar (ex.: “borda de grama mais arredondada”). " +
                       "Quando gostar de uma versão, use “Aplicar no mapa”.",
            });
        }

        // Shared runtime already installed: linking is instant, no install needed
        // (also migrates conversations linked to an older runtime or with a private node_modules).
        if (!runtime.IsLinkedInto(project.Path) && runtime.IsReady && Directory.Exists(project.Path))
        {
            try { runtime.LinkInto(project.Path); } catch { /* "Instalar dependências" retries */ }
        }
    }

    public SpriteProject Project { get; }
    public bool IsBusy => _claude.IsBusy || _codex.IsBusy;
    public bool IsDev => Project.Kind == AssetKind.Dev;

    /// <summary>Where Claude works: the game repository for Desenvolvimento, the workspace for assets.</summary>
    public string WorkDir => IsDev && Project.WorkDir is { } w && Directory.Exists(w) ? w : Project.Path;

    /// <summary>
    /// Desenvolvimento runs in the game repository with a programmer's tools: code edits, dotnet, read-only git, search.
    /// Asset rules (node tools, no edits in tools/) don't apply there. The workspace is added for the attachments.
    /// </summary>
    private static ClaudeCodeOptions DevOptions(ClaudeCodeOptions baseOptions, string instructions, SpriteProject project)
    {
        var o = baseOptions.WithAppendedPrompt(instructions);
        o.AllowedTools =
        [
            "Read", "Write", "Edit", "MultiEdit", "Glob", "Grep", "TodoWrite", "WebSearch", "WebFetch",
            "Bash(dotnet build:*)", "Bash(dotnet test:*)", "Bash(dotnet restore:*)", "Bash(dotnet format:*)", "Bash(dotnet --version)",
            "Bash(dotnet --info)", "Bash(dotnet mgcb:*)", "Bash(dotnet tool list:*)", "Bash(dotnet new:*)",
            "Bash(git status:*)", "Bash(git diff:*)", "Bash(git log:*)", "Bash(git show:*)", "Bash(git branch:*)",
            "Bash(ls:*)", "Bash(find:*)", "Bash(grep:*)", "Bash(rg:*)", "Bash(cat:*)", "Bash(head:*)", "Bash(tail:*)",
            "Bash(wc:*)", "Bash(file:*)", "Bash(mkdir:*)", "Bash(cp:*)", "Bash(mv:*)", "Bash(pwd)", "Bash(tree:*)",
        ];
        o.DisallowedTools =
        [
            "Bash(dotnet run:*)", "Bash(git push:*)", "Bash(git commit:*)", "Bash(git reset:*)", "Bash(git checkout:*)",
            "Bash(git stash:*)", "Bash(git clean:*)", "Bash(rm -rf:*)",
        ];
        o.ExtraArgs = [.. o.ExtraArgs, "--add-dir", project.Path];
        // builds inside Claude find the same dotnet the app uses
        if (GameRunner.FindDotnet() is { } dotnet)
        {
            var dir = Path.GetDirectoryName(dotnet)!;
            o.Environment["DOTNET_ROOT"] = dir;
            o.Environment["PATH"] = dir + Path.PathSeparator + System.Environment.GetEnvironmentVariable("PATH");
        }
        return o;
    }

    /// <summary>Shared dependencies installed and up to date, and this conversation linked to them.</summary>
    public bool DependenciesReady =>
        _runtime.IsReady && _runtime.IsLinkedInto(Project.Path);

    /// <summary>Model chosen for this conversation (null = default).</summary>
    public string? Model => Project.Model;

    /// <summary>Model actually reported by Claude Code in the last session start.</summary>
    public string? ActiveModel { get; private set; }

    public void SetAutoSend(bool on)
    {
        if (Project.AutoSend == on) return;
        Project.AutoSend = on;
        _store.Save(Project);
    }

    public void SetModel(string? modelId)
    {
        if (string.Equals(Project.Model, modelId, StringComparison.Ordinal)) return;
        if (IsBusy) throw new InvalidOperationException("Aguarde o agente terminar.");
        if (!ModelCatalog.IsCodex(modelId)) _claude.Model = modelId ?? _options.Model;
        ActiveModel = null;
        Project.Model = modelId;
        _store.Save(Project);
        AddMessage(new ChatMessage { Role = ChatRole.System, Text = AgentHandoff.ModelLine + ModelCatalog.Find(modelId).Label });
    }

    /// <summary>Short status line (npm install, studio, etc.). Null when idle.</summary>
    public string? Status { get; private set; }
    public bool IsInstalling { get; private set; }

    /// <summary>Raised from background threads; UI must marshal with InvokeAsync.</summary>
    public event Action? Changed;

    /// <summary>Usage-limit snapshot received from the CLI (forwarded to the UsageMonitor).</summary>
    public event Action<IReadOnlyList<UsageWindow>>? RateLimitReceived;

    /// <summary>A turn finished (good moment to refresh sizes and usage).</summary>
    public event Action? TurnCompleted;

    /// <summary>The conversation got an automatic title.</summary>
    public event Action? Renamed;

    private readonly ClaudeCodeOptions _options;

    public IReadOnlyList<ChatMessage> Messages
    {
        get { lock (_lock) return _messages.ToList(); }
    }

    // ---------------------------------------------------------------- chat

    private const long MaxInlineImageBytes = 3_500_000; // keeps the base64 block under the API image limit

    public Task SendAsync(string text) => SendAsync(text, []);

    /// <summary>
    /// Sends a message with optional reference attachments. Files are copied into references/ (inside the
    /// project, so they are removed with it). Images also go inline so Claude sees them right away;
    /// other kinds are described with how to inspect them (frames via ffmpeg, sprite inspect, Read for PDFs).
    /// </summary>
    /// <param name="materials">Subset of <paramref name="attachmentPaths"/> to use for real in the sprite (edit,
    /// crop, reuse the palette): copied into assets/ instead of references/.</param>
    /// <summary>PNGs of the linked game copied as style reference (see <see cref="GameStyleSample"/>).</summary>
    public int GameStyleCount { get; private set; }

    /// <summary>Palette of the linked game currently written into the workspace (null = free colors).</summary>
    public GamePalette? Palette { get; private set; }

    /// <summary>Writes the game's palette into .assetscraft/palette.json (or removes it) for Claude and sprite.mjs.</summary>
    public void SyncPalette(GameProject? game)
    {
        Palette = game?.Palette;
        try { GamePalette.SyncInto(Project.Path, Palette); } catch { /* next send retries */ }
    }

    /// <summary>The linked game's pixel art guide reaches the agent on the next message (see <see cref="PixelArtGuide"/>).</summary>
    public bool HasGuide { get; private set; }

    /// <summary>Copies the game's current pixel art guide into the conversation (or removes the copy).</summary>
    public void SyncGuide(GameProject? game)
    {
        try { HasGuide = PixelArtGuide.SyncInto(Project.Path, game, Project.Kind); } catch { /* next send retries */ }
    }

    /// <summary>Refreshes references/game-style/ from the linked game (sprites, tiles and maps).</summary>
    public int SyncGameStyle(GameProject? game)
    {
        if (Project.Kind is not (AssetKind.Sprite or AssetKind.Tile or AssetKind.Map)) return 0;
        if (Project.Kind == AssetKind.Map) GameMapsCount = GameMapsSample.Sync(Project, game);
        GameArtCount = GameArtCode.Sync(Project, game);
        return GameStyleCount = GameStyleSample.Sync(Project, game);
    }

    /// <summary>Files of the game's art generator copied to references/game-art/ (0 = its art is not made in code).</summary>
    public int GameArtCount { get; private set; }

    /// <summary>Map files of the linked game copied as format reference (map conversations only).</summary>
    public int GameMapsCount { get; private set; }

    public bool IsMap => Project.Kind == AssetKind.Map;

    public async Task SendAsync(string text, IReadOnlyList<string> attachmentPaths, IReadOnlySet<string>? materials = null)
    {
        text = (text ?? "").Trim();
        if (text.Length == 0 && attachmentPaths.Count == 0) return;
        if (IsInstalling)
        {
            AddMessage(new ChatMessage { Role = ChatRole.System, Text = "Aguarde as dependências terminarem de instalar." });
            return;
        }

        var attached = new List<string>();
        var images = new List<ImageInput>();
        var imagePaths = new List<string>();
        var notes = new StringBuilder();
        try
        {
            foreach (var src in attachmentPaths.Where(File.Exists))
            {
                var material = materials?.Contains(src) == true;
                if (ReferenceArchive.IsArchive(src))
                {
                    // zipped folder: the app extracts it (safely) and Claude gets the folder plus an index
                    var zip = await Task.Run(() => ReferenceArchive.Extract(src, material ? Project.AssetsDir : Project.ReferencesDir));
                    var folder = Path.GetRelativePath(Project.Path, zip.Folder).Replace('\\', '/') + "/";
                    attached.Add(folder);
                    notes.AppendLine($"- `{Shown(folder)}` (pasta zipada \"{Path.GetFileName(src)}\", já descompactada: {zip.Files} arquivos, " +
                                     $"{zip.Bytes / 1048576.0:0.#} MB{(zip.Skipped > 0 ? $", {zip.Skipped} ignorados por segurança" : "")}; " +
                                     $"{(material ? "MATERIAL, use de verdade no sprite" : "referência")}) — explore com Glob/ls e Read; " +
                                     "imagens com Read (pixel art: `node tools/sprite.mjs inspect ARQ`), vídeos com ffmpeg, textos e PDFs com Read.");
                    notes.Append(zip.Index);
                    continue;
                }
                var rel = await CopyIntoAsync(src, material ? Project.AssetsDir : Project.ReferencesDir);
                attached.Add(rel);
                var full = Path.Combine(Project.Path, rel);
                var kind = ReferenceKind(full);
                var size = new FileInfo(full).Length;
                var tag = material ? "MATERIAL, use de verdade no sprite" : "referência";

                if (kind == "imagem" && size <= MaxInlineImageBytes && ImageMediaType(full) is { } mt)
                {
                    imagePaths.Add(full);
                    if (!UsesCodex) images.Add(new ImageInput(mt, await File.ReadAllBytesAsync(full)));
                    notes.AppendLine($"- `{Shown(rel)}` (imagem, {tag}, anexada acima)");
                }
                else
                {
                    var how = kind switch
                    {
                        "vídeo" => "referência de movimento: extraia quadros com ffmpeg (ex.: `ffmpeg -i ARQ -vf fps=8 -frames:v 12 references/frames/x-%02d.png`) e leia as imagens para estudar poses e tempo da animação",
                        "áudio" => "não entra no sprite; use só como contexto (ex.: ritmo de uma animação)",
                        "pdf" => "leia com a ferramenta Read (ex.: game design document, guia de estilo)",
                        "imagem" => "leia com a ferramenta Read; para pixel art use `node tools/sprite.mjs inspect ARQ` para ver a paleta e a grade de pixels",
                        _ => "abra com a ferramenta Read se for texto",
                    };
                    notes.AppendLine($"- `{Shown(rel)}` ({kind}, {tag}) — {how}");
                }
            }
        }
        catch (Exception ex)
        {
            AddMessage(new ChatMessage { Role = ChatRole.Error, Text = $"Não foi possível anexar: {ex.Message}" });
            return;
        }

        var isFirstRequest = !Messages.Any(m => m.Role == ChatRole.User);
        var handoff = HandoffBrief(); // before this message: what the other agent did that this one hasn't seen
        if (isFirstRequest && Project.Kind is not (AssetKind.Animation or AssetKind.Dev)) AddMilestone(Milestones.Describe, "Descrever");
        var userMessage = new ChatMessage
        {
            Role = ChatRole.User,
            Text = text.Length > 0 ? text : "(referências anexadas)",
            Attachments = attached.Count > 0 ? attached : null,
        };
        AddMessage(userMessage);
        if (isFirstRequest && Project.AutoName) _ = AutoTitleAsync(text, attached);

        var prompt = text;
        if (attached.Count > 0 && IsDev)
            prompt = (text.Length > 0 ? text : "Veja os anexos.") +
                     "\n\n---\nAnexos (fora do repositório do jogo; leia pelo caminho absoluto, não copie para o jogo sem eu pedir):\n" + notes;
        else if (attached.Count > 0)
        {
            prompt = (text.Length > 0 ? text : "Use as referências anexadas para criar o sprite.") +
                     "\n\n---\nAnexos (copiados para o projeto):\n" + notes +
                     "Os marcados como MATERIAL já estão em assets/: use-os de verdade (editar, recortar, animar, aproveitar a paleta). " +
                     "Os demais são referência de estilo, paleta, proporções, poses e movimento; se algum deles precisar entrar " +
                     "de verdade no sprite, copie-o para assets/.";
        }

        if (TakeClaudeNotes() is { Length: > 0 } appNotes)
            prompt += "\n\n---\nMudanças feitas pelo app desde a última mensagem (já estão nos arquivos):\n" + appNotes;

        if (!IsDev && Palette is { } pal)
            prompt += $"\n\n---\nPaleta do jogo ativa: \"{pal.Name}\", {pal.Colors.Count} cores ({GamePalette.WorkspaceFile}). " +
                      "Use somente essas cores (\"palette\": \"game\").";
        if (GameArtCount > 0 && !_artCodeNoted)
        {
            // once per app run: also reaches long conversations started before the game's art code was copied
            _artCodeNoted = true;
            prompt += $"\n\n---\nGerador de arte do jogo: {GameArtCount} arquivos em {GameArtCode.Folder}/ (veja o INDEX.md). " +
                      "Desenhe tiles e sprites por script (scripts/*.mjs) com a paleta e as técnicas dele, não digitando pixels.";
        }
        if (isFirstRequest && GameStyleCount > 0)
            prompt += $"\n\n---\nEstilo do jogo: há {GameStyleCount} PNGs do projeto em {GameStyleSample.Folder}/ (veja o INDEX.md). " +
                      "Analise-os antes de desenhar e siga esse estilo, a menos que eu peça outro.";

        // a session that has read too much draws worse, forgets and costs more: compact it first (same session)
        if (!UsesCodex && Project.SessionId is not null && Project.ContextTokens >= CompactTokens && !_claude.IsBusy &&
            !await CompactAsync(beforeMessage: true) && _stopRequested)
        {
            AddMessage(new ChatMessage { Role = ChatRole.System, Text = "Compactação interrompida: a mensagem não foi enviada. Envie de novo quando quiser." });
            return;
        }

        if (handoff is not null) prompt = handoff + prompt;
        MarkSeen(userMessage.Id);

        try
        {
            if (UsesCodex) _codex.Send(Project.CodexThreadId, ModelCatalog.CodexModel(Project.Model), prompt, imagePaths);
            else await _claude.SendAsync(prompt, images);
        }
        catch (Exception ex)
        {
            AddMessage(new ChatMessage { Role = ChatRole.Error, Text = $"Falha ao falar com o agente: {ex.Message}" });
        }
        NotifyChanged();
    }

    /// <summary>
    /// What the other agent did since this one last spoke (null: nothing, or this agent is up to date), with a line in
    /// the chat saying it was passed on. Called before the user's new message is added.
    /// </summary>
    private string? HandoffBrief()
    {
        var messages = Messages;
        var (seen, hasContext, other) = UsesCodex
            ? (Project.CodexSeenId, Project.CodexThreadId is not null, "Claude Code")
            : (Project.ClaudeSeenId, Project.SessionId is not null, "Codex");
        // conversations from before the marks: deduced from the "Modelo:" lines of the chat
        var missed = seen is null && hasContext
            ? AgentHandoff.InferMissed(messages, UsesCodex, IsCodexLabel,
                startsCodex: Project.SessionIds.Count == 0 && Project.CodexThreadId is not null)
            : AgentHandoff.Missed(messages, seen, hasContext);
        if (missed is null) return null;
        AddMessage(new ChatMessage
        {
            Role = ChatRole.System,
            Text = $"Histórico passado para {(UsesCodex ? "o Codex" : "o Claude Code")}: " +
                   $"{missed.Count(m => m.Role is ChatRole.User or ChatRole.Assistant)} mensagens feitas com {other}.",
        });
        return AgentHandoff.Brief(missed, other);
    }

    /// <summary>Is the model of a "Modelo:" line Codex (null: a label no longer known).</summary>
    private static bool? IsCodexLabel(string label)
    {
        if (ModelCatalog.All.FirstOrDefault(m => m.Label == label) is { } known) return ModelCatalog.IsCodex(known.Id);
        if (label.Contains("Codex", StringComparison.OrdinalIgnoreCase) || label.StartsWith("GPT", StringComparison.OrdinalIgnoreCase)) return true;
        string[] claude = ["Claude", "Fable", "Opus", "Sonnet", "Haiku", "Padrão"];
        return claude.Any(c => label.Contains(c, StringComparison.OrdinalIgnoreCase)) ? false : null;
    }

    /// <summary>The active agent's context holds the chat up to <paramref name="id"/>.</summary>
    private void MarkSeen(Guid id)
    {
        if (UsesCodex) Project.CodexSeenId = id;
        else Project.ClaudeSeenId = id;
        _store.Save(Project);
    }

    /// <summary>Path of an attachment as Claude sees it: Desenvolvimento works in the game repo, so absolute.</summary>
    private string Shown(string relative) =>
        IsDev ? Path.Combine(Project.Path, relative).Replace('\\', '/') : relative;

    /// <summary>Instant local title, then a better one from Claude (unless the user renames meanwhile).</summary>
    private async Task AutoTitleAsync(string request, IReadOnlyList<string> attachments)
    {
        var quick = ConversationTitler.Heuristic(request, attachments);
        if (quick != Project.Name)
        {
            _store.Rename(Project, quick, byUser: false);
            Renamed?.Invoke();
        }

        if (UsesCodex) return;
        var workDir = Path.Combine(_store.Root, "usage"); // shared scratch cwd for one-shot calls
        var better = await ConversationTitler.GenerateAsync(_options, workDir, request, attachments);
        if (_disposed || better is null || !Project.AutoName || better == Project.Name) return;
        _store.Rename(Project, better, byUser: false);
        Renamed?.Invoke();
    }

    private async Task<string> CopyIntoAsync(string source, string dir)
    {
        Directory.CreateDirectory(dir);
        var name = Path.GetFileNameWithoutExtension(source);
        var ext = Path.GetExtension(source);
        var dest = Path.Combine(dir, name + ext);
        for (var i = 2; File.Exists(dest); i++) dest = Path.Combine(dir, $"{name}-{i}{ext}");
        await using (var src = File.OpenRead(source))
        await using (var dst = File.Create(dest))
            await src.CopyToAsync(dst);
        return Path.GetRelativePath(Project.Path, dest).Replace('\\', '/');
    }

    public static string ReferenceKind(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".png" or ".jpg" or ".jpeg" or ".gif" or ".webp" or ".bmp" or ".svg" => "imagem",
        ".mp4" or ".mov" or ".webm" or ".mkv" or ".avi" or ".m4v" => "vídeo",
        ".mp3" or ".wav" or ".m4a" or ".aac" or ".ogg" or ".flac" => "áudio",
        ".pdf" => "pdf",
        ".zip" => "pasta zipada",
        ".txt" or ".md" or ".srt" or ".vtt" or ".json" or ".csv" => "texto",
        _ => "arquivo",
    };

    private static string? ImageMediaType(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".png" => "image/png",
        ".jpg" or ".jpeg" => "image/jpeg",
        ".gif" => "image/gif",
        ".webp" => "image/webp",
        _ => null,
    };

    public Task InterruptAsync()
    {
        _stopRequested = true;
        return UsesCodex ? _codex.InterruptAsync() : _claude.InterruptAsync();
    }

    /// <summary>Above this the next message first compacts the context (Opus reads 200k+, but draws worse and costs more).</summary>
    public const int CompactTokens = 150_000;

    /// <summary>What the summary of /compact must keep: what the user decided matters more than how we got there.</summary>
    private const string CompactFocus =
        "Preserve as decisões e preferências do usuário (o que ele aprovou, recusou e corrigiu, com as palavras dele quando " +
        "forem regras), o estado atual dos arquivos (scripts, sprites, regras, mapa, última versão gerada) e o pedido em " +
        "andamento. Descarte o passo a passo de tentativas que já foram substituídas. Lembre de manter o NOTAS.md atualizado.";

    private TaskCompletionSource<bool>? _compactDone; // set while a /compact turn runs
    private bool _stopRequested;

    /// <summary>Context tokens of the current session (0 = new).</summary>
    public int ContextTokens => UsesCodex ? 0 : Project.ContextTokens;

    /// <summary>
    /// "Compactar": /compact in the same session. Claude Code replaces the history with a summary, so the chat goes on
    /// lighter without losing the thread. False when it failed or was stopped.
    /// </summary>
    public async Task<bool> CompactAsync(bool beforeMessage = false)
    {
        if (UsesCodex || Project.SessionId is null || _claude.IsBusy || _compactDone is not null) return false;
        var done = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _compactDone = done;
        _stopRequested = false;
        AddMessage(new ChatMessage
        {
            Role = ChatRole.System,
            Text = $"Compactando o contexto ({Math.Max(1, Project.ContextTokens / 1000)} mil tokens)…" +
                   (beforeMessage ? " A mensagem vai em seguida." : ""),
        });
        try
        {
            await _claude.SendAsync("/compact " + CompactFocus);
            return await done.Task;
        }
        catch (Exception ex)
        {
            AddMessage(new ChatMessage { Role = ChatRole.Error, Text = $"Não foi possível compactar: {ex.Message}" });
            return false;
        }
        finally
        {
            _compactDone = null;
            NotifyChanged();
        }
    }

    public void ClearChat()
    {
        lock (_lock) _messages.Clear();
        Project.CodexThreadId = null;
        Project.SessionId = null;
        Project.ClaudeSeenId = null;
        Project.CodexSeenId = null;
        Project.ContextTokens = 0;
        _store.Save(Project);
        _claude.StartFresh(); // only killing would --resume the same session on the next message
        PersistChat();
        NotifyChanged();
    }

    private void OnClaudeEvent(ClaudeEvent e)
    {
        if (_disposed) return;
        if (e is RateLimitEvent rl)
        {
            RateLimitReceived?.Invoke(rl.Windows);
            return;
        }
        if (e is ContextUsageEvent cu)
        {
            Project.ContextTokens = cu.Tokens; // saved with the project at the end of the turn
            return;
        }
        lock (_lock)
        {
            switch (e)
            {
                case SessionInitEvent { Model: ModelCatalog.Codex } codex:
                    Project.CodexThreadId = codex.SessionId;
                    _store.Save(Project);
                    break;

                case SessionInitEvent init:
                    ActiveModel = init.Model;
                    if (Project.SessionId != init.SessionId || !Project.SessionIds.Contains(init.SessionId))
                    {
                        Project.SessionId = init.SessionId;
                        if (!Project.SessionIds.Contains(init.SessionId)) Project.SessionIds.Add(init.SessionId);
                        _store.Save(Project);
                    }
                    break;

                case TextDeltaEvent d:
                    var last = _messages.LastOrDefault();
                    if (last is { Role: ChatRole.Assistant, IsStreaming: true }) last.Text += d.Text;
                    else _messages.Add(new ChatMessage { Role = ChatRole.Assistant, Text = d.Text, IsStreaming = true });
                    break;

                case AssistantTextEvent t:
                    var streaming = _messages.LastOrDefault(m => m is { Role: ChatRole.Assistant, IsStreaming: true });
                    if (streaming is not null)
                    {
                        streaming.Text = t.Text;
                        streaming.IsStreaming = false;
                    }
                    else if (!string.IsNullOrWhiteSpace(t.Text))
                    {
                        _messages.Add(new ChatMessage { Role = ChatRole.Assistant, Text = t.Text });
                    }
                    break;

                case ToolUseEvent u:
                    FinishStreamingLocked();
                    _messages.Add(new ChatMessage
                    {
                        Role = ChatRole.Tool,
                        ToolUseId = u.Id,
                        ToolName = u.Name,
                        Text = u.InputSummary,
                        IsPending = true,
                    });
                    break;

                case ToolResultEvent r:
                    var tool = _messages.LastOrDefault(m => m.ToolUseId == r.ToolUseId);
                    if (tool is not null)
                    {
                        tool.ToolOutput = r.Content;
                        tool.IsError = r.IsError;
                        tool.IsPending = false;
                    }
                    break;

                case CompactedEvent compact:
                    if (compact.PostTokens is { } post) Project.ContextTokens = post;
                    _messages.Add(new ChatMessage
                    {
                        Role = ChatRole.System,
                        Text = $"Contexto compactado{(compact.Trigger == "auto" ? " pelo Claude Code" : "")}: " +
                               $"{(compact.PreTokens ?? 0) / 1000} → {(compact.PostTokens ?? 0) / 1000} mil tokens. " +
                               "O histórico virou um resumo; os arquivos e o NOTAS.md continuam iguais.",
                    });
                    break;

                case TurnCompletedEvent compacted when _compactDone is { } compacting:
                    // the /compact turn: its summary line comes from CompactedEvent, no "Ns · passos · US$" line
                    FinishStreamingLocked();
                    foreach (var m in _messages.Where(m => m.IsPending)) m.IsPending = false;
                    if (compacted.IsError)
                        _messages.Add(new ChatMessage { Role = ChatRole.Error, Text = $"A compactação falhou ({compacted.Subtype})." });
                    compacting.TrySetResult(!compacted.IsError);
                    break;

                case TurnCompletedEvent done:
                    FinishStreamingLocked();
                    foreach (var m in _messages.Where(m => m.IsPending)) m.IsPending = false;
                    var info = new StringBuilder();
                    if (done.DurationMs is { } ms) info.Append($"{ms / 1000.0:0.0}s");
                    if (done.NumTurns is { } n) info.Append($" · {n} passos");
                    if (done.CostUsd is { } c) info.Append($" · US$ {c:0.000}");
                    _messages.Add(new ChatMessage
                    {
                        Role = done.IsError ? ChatRole.Error : ChatRole.System,
                        Text = done.IsError ? $"Turno terminou com erro ({done.Subtype}). {done.Result}" : info.ToString(),
                    });
                    MarkSeenLocked(); // saved with the project right below (PersistChat)
                    break;

                case ProcessExitedEvent exit:
                    _compactDone?.TrySetResult(false);
                    FinishStreamingLocked();
                    foreach (var m in _messages.Where(m => m.IsPending)) m.IsPending = false;
                    _messages.Add(new ChatMessage
                    {
                        Role = ChatRole.Error,
                        Text = $"Processo do Claude Code encerrou (código {exit.ExitCode}). " +
                               "A próxima mensagem retoma a sessão.\n\n```\n" + Tail(exit.StdErrTail, 1500) + "\n```",
                    });
                    MarkSeenLocked(); // what it did before exiting is in the session it resumes
                    break;
            }
        }

        // Saved at every step (not only at the end of the turn): closing or killing the app mid-answer must
        // never lose the user's prompt or what Claude already did. Text deltas are covered by the next step.
        if (e is TurnCompletedEvent or ProcessExitedEvent) PersistChat();
        else if (e is not TextDeltaEvent) PersistChat(touchProject: false);
        NotifyChanged();
        if (e is TurnCompletedEvent or ProcessExitedEvent) TurnCompleted?.Invoke();
    }

    private void MarkSeenLocked()
    {
        if (_messages.LastOrDefault() is not { } last) return;
        if (UsesCodex) Project.CodexSeenId = last.Id;
        else Project.ClaudeSeenId = last.Id;
    }

    private void FinishStreamingLocked()
    {
        foreach (var m in _messages.Where(m => m.IsStreaming)) m.IsStreaming = false;
    }

    /// <summary>
    /// Something the app changed in this conversation's files on its own (hand painting, a tile from the studio): a line in
    /// the history, and a note Claude gets with the next request so it doesn't undo it.
    /// </summary>
    public void AddAppChange(string visible, string forClaude)
    {
        AddMessage(new ChatMessage { Role = ChatRole.System, Text = visible });
        try
        {
            var file = Path.Combine(Project.Path, ".assetscraft", "claude-notes.txt");
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.AppendAllText(file, "- " + forClaude.Trim() + "\n");
        }
        catch (IOException) { /* the history line is enough */ }
    }

    private string? TakeClaudeNotes()
    {
        var file = Path.Combine(Project.Path, ".assetscraft", "claude-notes.txt");
        try
        {
            if (!File.Exists(file)) return null;
            var text = File.ReadAllText(file);
            File.Delete(file);
            return text.Trim();
        }
        catch (IOException) { return null; }
    }

    private static string GameSpriteBrief(GameSpriteTarget s) =>
        $"ESTE SPRITE É DO JOGO: a região \"{s.Region}\" ({s.W}×{s.H} px) do atlas {s.Atlas}. assets/sprite-original.png é o " +
        "sprite como está hoje, no tamanho exato; o app já criou o sprite.json dele e renderizou como v1. Edite esse arquivo-fonte " +
        $"aplicando só o que o usuário pedir, mantendo o tamanho {s.W}×{s.H}, 1 quadro, export scale 1 e padding 0, e a paleta do jogo. " +
        "Não anime e não mude o enquadramento (o jogo recorta a região por coordenadas). Você não mexe no jogo: o usuário " +
        "leva a versão com “Enviar ao jogo”.";

    private static string TileEditBrief(TileEditTarget e) =>
        $"ESTE TILE: {e.TileName ?? $"tile {e.Tile}"} (índice {e.Tile} do tileset), {e.TileWidth}×{e.TileHeight} px, camada \"{e.Layer}\"" +
        (e.Char is { Length: > 0 } c ? $", caractere '{c}'" : "") + ". " +
        (e.AllCells
            ? $"Vale para TODAS as {e.Uses} células que usam este tile: o desenho precisa encaixar em todos esses lugares (veja o contexto)."
            : $"Vale só para a célula {e.X},{e.Y} do mapa: os vizinhos continuam como estão, então as bordas precisam encaixar neles.");

    /// <summary>Records a step of the asset flow (Descrever, Refinar, Animar, Enviar ao jogo) in the chat history.</summary>
    public void AddMilestone(string milestone, string text, string? linkId = null) =>
        AddMessage(new ChatMessage { Role = ChatRole.Milestone, Milestone = milestone, Text = text, LinkId = linkId });

    public bool HasMilestone(string milestone)
    {
        lock (_lock) return _messages.Any(m => m.Milestone == milestone);
    }

    private void AddMessage(ChatMessage m)
    {
        lock (_lock) _messages.Add(m);
        PersistChat(touchProject: m.Role == ChatRole.User);
        NotifyChanged();
    }

    private List<ChatMessage> LoadChat()
    {
        List<ChatMessage> messages;
        try
        {
            messages = File.Exists(_chatFile)
                ? JsonSerializer.Deserialize<List<ChatMessage>>(File.ReadAllText(_chatFile)) ?? []
                : [];
        }
        catch (JsonException)
        {
            return [];
        }

        // The app was closed in the middle of an answer: no spinner forever, and say what happened.
        var interrupted = messages.Any(m => m.IsPending || m.IsStreaming)
                          || messages.LastOrDefault() is { Role: ChatRole.User or ChatRole.Tool };
        foreach (var m in messages)
        {
            m.IsPending = false;
            m.IsStreaming = false;
        }
        if (interrupted)
            messages.Add(new ChatMessage
            {
                Role = ChatRole.System,
                Text = "O app foi fechado no meio desta resposta. O que o agente já gerou continua nos arquivos; a próxima mensagem retoma a sessão.",
            });
        return messages;
    }

    /// <param name="touchProject">Also bump the conversation in projects.json (order in the sidebar).</param>
    private void PersistChat(bool touchProject = true)
    {
        if (_disposed) return; // project being deleted: never recreate its folder
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_chatFile)!);
            string json;
            lock (_lock) json = JsonSerializer.Serialize(_messages);
            // write + rename: a kill in the middle of a write never leaves a truncated chat.json
            var tmp = _chatFile + ".tmp";
            File.WriteAllText(tmp, json);
            File.Move(tmp, _chatFile, overwrite: true);
            if (touchProject) _store.Save(Project);
        }
        catch (IOException)
        {
            // best effort
        }
        catch (UnauthorizedAccessException)
        {
            // best effort
        }
    }

    // ---------------------------------------------------------------- files

    /// <summary>
    /// Sprite sheets in out/ (top level only: gif/, .preview/ and .sources/ are byproducts of each render),
    /// newest first. PNGs without metadata are listed too (shown as a single frame).
    /// </summary>
    public IReadOnlyList<FileInfo> ListSprites() => ListSprites(Project);

    /// <summary>Same as <see cref="ListSprites()"/> without opening a session (sidebar thumbnails and progress).</summary>
    public static IReadOnlyList<FileInfo> ListSprites(SpriteProject project) =>
        Directory.Exists(project.OutputDir)
            ? new DirectoryInfo(project.OutputDir)
                .EnumerateFiles("*", SearchOption.TopDirectoryOnly)
                .Where(f => string.Equals(f.Extension, SheetExtension, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(f => f.LastWriteTimeUtc)
                .ToList()
            : [];

    public IReadOnlyList<FileInfo> ListAssets() =>
        Directory.Exists(Project.AssetsDir)
            ? new DirectoryInfo(Project.AssetsDir)
                .EnumerateFiles("*", SearchOption.AllDirectories)
                .OrderBy(f => f.Name)
                .ToList()
            : [];

    public async Task SaveAssetAsync(string fileName, Stream content, CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        Directory.CreateDirectory(Project.AssetsDir);
        var safe = Path.GetFileName(fileName);
        if (string.IsNullOrWhiteSpace(safe)) throw new ArgumentException("Nome de arquivo inválido.");
        var dest = Path.Combine(Project.AssetsDir, safe);
        await using var fs = File.Create(dest);
        await content.CopyToAsync(fs, ct);
        NotifyChanged();
    }

    /// <summary>Copies a version's PNG into the linked game and remembers which version is there.</summary>
    public string SendToGame(string sheetFull, GameProject game)
    {
        if (IsMap)
        {
            var dests = ConversationFiles.SendMapToGame(Project, sheetFull, game);
            _store.Save(Project);
            var list = string.Join(", ", dests.Select(d => Path.GetRelativePath(game.Path, d).Replace('\\', '/')));
            AddMilestone(Milestones.Send, $"Enviado ao jogo · {Path.GetFileName(sheetFull)} → {list}");
            return dests.FirstOrDefault() ?? "";
        }
        var dest = ConversationFiles.SendToGame(Project, sheetFull, game);
        Project.SentVersion = Path.GetFileName(sheetFull);
        Project.SentPath = dest;
        _store.Save(Project);
        var rel = Path.GetRelativePath(game.Path, dest).Replace('\\', '/');
        AddMilestone(Milestones.Send, $"Enviado ao jogo · {Path.GetFileName(sheetFull)} → {rel}");
        return dest;
    }

    private readonly SemaphoreSlim _gameFolderLock = new(1, 1);

    /// <summary>Mirrors the map's source into the game repository (<see cref="GameMapFolder"/>). Never throws.</summary>
    public async Task<int> SaveToGameFolderAsync(GameProject game, string? mapSource)
    {
        if (!IsMap) return 0;
        await _gameFolderLock.WaitAsync();
        try
        {
            var before = Project.GameFolder;
            var n = await Task.Run(() => GameMapFolder.Save(Project, game, mapSource));
            if (before != Project.GameFolder) _store.Save(Project);
            return n;
        }
        catch (Exception) { return 0; }
        finally { _gameFolderLock.Release(); }
    }

    /// <summary>Takes what changed in the game repository's copy of the map (git pull on another machine). Never throws.</summary>
    public async Task<int> RestoreFromGameFolderAsync(GameProject game, bool adopt = false)
    {
        if (!IsMap) return 0;
        await _gameFolderLock.WaitAsync();
        try
        {
            var n = await Task.Run(() => GameMapFolder.Restore(Project, game, adopt));
            _store.Save(Project);
            return n;
        }
        catch (Exception) { return 0; }
        finally { _gameFolderLock.Release(); }
    }

    /// <summary>The restored map was rendered again: the game files count as sent from that version.</summary>
    public void AdoptRenderedVersion(string versionPng)
    {
        if (!IsMap || Project.SentFiles.Count == 0) return;
        GameMapFolder.AdoptVersion(Project, versionPng);
        _store.Save(Project);
    }

    /// <summary>The map files sent earlier are all in the game's Content.mgcb (added if not), so the build carries them.</summary>
    public void RegisterSentContent(GameProject game)
    {
        if (IsMap && ConversationFiles.RegisterSentFiles(Project, game)) _store.Save(Project);
    }

    /// <summary>Undoes the last send: deletes the PNG from the game and restores what it had replaced.</summary>
    public void RemoveFromGame(GameProject game)
    {
        var sent = Project.SentPath is { } p ? Path.GetRelativePath(game.Path, p).Replace('\\', '/') : null;
        if (IsMap)
        {
            var count = Project.SentFiles.Count;
            ConversationFiles.RemoveMapFromGame(Project, game);
            _store.Save(Project);
            AddMilestone(Milestones.Unsend, $"Removido do jogo · {count} arquivo(s)");
            return;
        }
        ConversationFiles.RemoveFromGame(Project, game);
        _store.Save(Project);
        AddMilestone(Milestones.Unsend, sent is null ? "Removido do jogo" : $"Removido do jogo · {sent}");
    }

    /// <summary>Resolves a path relative to the workspace, refusing anything outside it.</summary>
    public string? ResolveWorkspaceFile(string relative)
    {
        var root = Path.GetFullPath(Project.Path) + Path.DirectorySeparatorChar;
        var full = Path.GetFullPath(Path.Combine(root, relative));
        return full.StartsWith(root, StringComparison.Ordinal) && File.Exists(full) ? full : null;
    }

    // ---------------------------------------------------------------- npm / studio

    /// <summary>
    /// Files owned by the app (Claude's instructions and helper tools) are refreshed from the template,
    /// so conversations created by older versions get new features. User content
    /// (sprites/, assets/, out/, references/) is never touched.
    /// </summary>
    private static void SyncManagedFiles(string templateDir, string projectPath, AssetKind kind)
    {
        try
        {
            if (!Directory.Exists(projectPath) || !Directory.Exists(templateDir)) return;
            var managed = new List<string> { "CLAUDE.md" };
            var tools = Path.Combine(templateDir, "tools");
            if (Directory.Exists(tools))
                managed.AddRange(Directory.GetFiles(tools, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(templateDir, f)));
            foreach (var rel in managed)
            {
                var src = Path.Combine(templateDir, rel);
                var dst = Path.Combine(projectPath, rel);
                if (!File.Exists(src)) continue;
                if (File.Exists(dst) && File.ReadAllBytes(dst).AsSpan().SequenceEqual(File.ReadAllBytes(src))) continue;
                Directory.CreateDirectory(Path.GetDirectoryName(dst)!);
                File.Copy(src, dst, overwrite: true);
            }
            foreach (var dir in new[] { "sprites", "assets", "out" }) Directory.CreateDirectory(Path.Combine(projectPath, dir));
            if (kind == AssetKind.Map) Directory.CreateDirectory(Path.Combine(projectPath, "maps"));
            // read by tools/sprite.mjs: a static sprite renders only one frame, tiles never animate
            var kindFile = Path.Combine(projectPath, ".assetscraft", "kind.json");
            var kindJson = $"{{\"kind\": \"{kind.ToString().ToLowerInvariant()}\"}}";
            Directory.CreateDirectory(Path.GetDirectoryName(kindFile)!);
            if (!File.Exists(kindFile) || File.ReadAllText(kindFile) != kindJson) File.WriteAllText(kindFile, kindJson);
        }
        catch { /* best effort */ }
    }

    /// <summary>Makes sure the shared node_modules exists and links it into this project.</summary>
    public async Task InstallDependenciesAsync()
    {
        if (IsInstalling || _disposed) return;
        IsInstalling = true;
        var firstTime = !_runtime.IsReady;
        Status = "Preparando dependências…";
        NotifyChanged();
        try
        {
            var (ok, output) = await _runtime.EnsureAsync(msg => { Status = msg; NotifyChanged(); });
            if (_disposed) return; // project deleted meanwhile: never recreate its folder
            if (!ok)
            {
                AddMessage(new ChatMessage { Role = ChatRole.Error, Text = $"Falha ao instalar as dependências compartilhadas.\n\n```\n{Tail(output, 2000)}\n```" });
                return;
            }
            _runtime.LinkInto(Project.Path);
            if (firstTime)
                AddMessage(new ChatMessage { Role = ChatRole.System, Text = "Dependências prontas (compartilhadas entre todas as conversas). Pode pedir o seu sprite." });
        }
        catch (Exception ex)
        {
            if (!_disposed) AddMessage(new ChatMessage { Role = ChatRole.Error, Text = $"Falha ao preparar dependências: {ex.Message}" });
        }
        finally
        {
            IsInstalling = false;
            Status = null;
            NotifyChanged();
        }
    }

    private static string Tail(string s, int max) => s.Length <= max ? s.Trim() : "…" + s[^max..].Trim();

    private void NotifyChanged()
    {
        try { Changed?.Invoke(); } catch { /* ignore */ }
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        if (Directory.Exists(Project.Path)) PersistChat(touchProject: false); // app closing mid-answer: keep streamed text
        _disposed = true;
        _claude.EventReceived -= OnClaudeEvent;
        _claude.Kill();
        await _codex.InterruptAsync();
        await _claude.DisposeAsync();
    }
}
