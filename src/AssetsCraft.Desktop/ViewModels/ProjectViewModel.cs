using System.Collections.ObjectModel;
using System.Diagnostics;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using AssetsCraft.Core.Projects;
using AssetsCraft.Core.Sessions;
using AssetsCraft.Core.Sprites;

namespace AssetsCraft.Desktop.ViewModels;

public sealed record MediaFile(string FullPath, string Name, string Info, bool IsLatest = false, bool IsSent = false)
{
    public string VersionLabel => ProjectViewModel.VersionOf(Name);
    public string Title => ProjectViewModel.TitleOf(Name);
}

public sealed record BackdropChoice(string Id, string Label)
{
    public override string ToString() => Label;
}

public sealed partial class ProjectViewModel : ObservableObject, IDisposable
{
    private static readonly Dictionary<AssetKind, string[]> SuggestionsByKind = new()
    {
        [AssetKind.Dev] = DevSuggestions,
        [AssetKind.Sprite] =
        [
            "Herói cavaleiro 32x32 em pixel art, pose idle de frente",
            "Slime verde 16x16, paleta sweetie16",
            "Baú de tesouro 16x16 fechado",
            "Inimigo morcego 16x16, asas abertas",
        ],
        [AssetKind.Tile] =
        [
            "Tileset de grama e terra 16x16 que encaixa nas bordas (8 tiles)",
            "Tiles de parede de masmorra em pedra 16x16",
            "4 tiles de água com bordas de areia, 16x16",
        ],
        [AssetKind.Map] =
        [
            "Vila pequena 40x30 com casas, caminho de terra, praça e um riacho, no estilo do jogo",
            "Floresta densa 60x40 com clareiras e trilhas, usando o tileset do jogo",
            "Interior de uma loja 14x10: piso de madeira, balcão e prateleiras",
            "Fazenda 50x35: terra arada em canteiros, cerca, lago e grama com flores",
        ],
        [AssetKind.Animation] =
        [
            "Andar para a direita, 6 quadros, 10 fps",
            "Pulo: preparação, subida, queda e aterrissagem",
            "Ataque com espada, 4 quadros, sem loop",
            "Respiração no idle: 4 quadros sutis",
        ],
    };

    public static readonly BackdropChoice[] Backdrops =
    [
        new("xadrez", "Xadrez"),
        new("escuro", "Escuro"),
        new("claro", "Claro"),
        new("verde", "Grama"),
    ];

    public static readonly int[] ZoomChoices = [0, 1, 2, 4, 6, 8, 12, 16];
    public static readonly double[] SpeedChoices = [0.25, 0.5, 1, 1.5, 2];

    private static readonly System.Text.RegularExpressions.Regex VersionRe =
        new(@"^(?<base>.+?)-v(?<n>\d+)$", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    private readonly ProjectSession _session;
    private readonly Func<GameProject?> _game;
    private readonly IAssetFlow? _flow;
    private bool _syncQueued;
    private bool _wasBusy;

    /// <param name="game">Linked game project of this conversation (read each time: it can be re-linked).</param>
    /// <param name="flow">The asset this conversation belongs to (next step, confirmations, progress).</param>
    public ProjectViewModel(ProjectSession session, ConversationItem item, Func<GameProject?> game, IAssetFlow? flow = null)
    {
        _session = session;
        _game = game;
        _flow = flow;
        Item = item;
        _session.Changed += OnSessionChanged;
        _session.Renamed += OnRenamed;
        PendingAttachments.CollectionChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(HasAttachments));
            SendCommand.NotifyCanExecuteChanged();
        };
        _wasBusy = session.IsBusy;
        // first open after an update (new shared packages) or an old private node_modules: fix it silently
        if (!session.DependenciesReady && !session.IsInstalling) _ = Task.Run(session.InstallDependenciesAsync);
        RefreshModels();
        RefreshPalette();
        _ = RefreshGameStyleAsync();
        Sync();
        RefreshFiles();
        SelectedSprite = VersionToOpen();
        if (IsMap) _ = RestoreFromGameFolderAsync(); // another machine may have saved the map in the game (git)
    }

    /// <summary>
    /// The version to open on: a map shows the one the game has, so the editor and the game draw the same; any other
    /// asset (and a map never sent) opens on the newest.
    /// </summary>
    private MediaFile? VersionToOpen() =>
        (IsMap ? Sprites.FirstOrDefault(v => v.IsSent) : null) ?? Sprites.FirstOrDefault();

    public SpriteProject Project => _session.Project;

    /// <summary>The conversation behind this view (name and size on disk).</summary>
    public ConversationItem Item { get; }
    public ProjectSession Session => _session;
    public string Name => Project.Name;
    public void NotifyRenamed() => OnPropertyChanged(nameof(Name));
    public IReadOnlyList<string> SuggestionList => SuggestionsByKind.GetValueOrDefault(Project.Kind, []);

    // ------------------------------------------------------------------ asset type

    public AssetKindInfo KindInfo => AssetKinds.Get(Project.Kind);

    // ------------------------------------------------------------------ game palette

    /// <summary>First colors of the game's palette, shown above the composer (all of them in the tooltip).</summary>
    public ObservableCollection<Swatch> PaletteSwatches { get; } = [];
    public bool HasPalette => _session.Palette is not null;
    public string PaletteLabel => _session.Palette is { } p ? $"Paleta {p.Name}" : "";
    public string PaletteMore => _session.Palette is { Colors.Count: > 24 } p ? $"+{p.Colors.Count - 24}" : "";
    public string PaletteTip => _session.Palette is { } p
        ? $"Este projeto usa só a paleta “{p.Name}” ({p.Colors.Count} cores). Qualquer cor de fora é trocada pela mais próxima. Mude em Configurações do projeto (⚙)."
        : "";

    /// <summary>Writes the current game palette into the workspace and updates the strip.</summary>
    public void RefreshPalette()
    {
        _session.SyncPalette(Game);
        _session.SyncGuide(Game); // also right before each message: the guide is read again on every request
        PaletteSwatches.Clear();
        foreach (var c in _session.Palette?.Colors.Take(24) ?? []) PaletteSwatches.Add(new Swatch(c));
        OnPropertyChanged(nameof(HasPalette));
        OnPropertyChanged(nameof(PaletteLabel));
        OnPropertyChanged(nameof(PaletteMore));
        OnPropertyChanged(nameof(PaletteTip));
    }

    // ------------------------------------------------------------------ game style

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasGameStyle), nameof(GameStyleText))]
    private int _gameStyleCount;

    public bool HasGameStyle => GameStyleCount > 0;
    public string GameStyleText => GameStyleCount == 1
        ? $"O agente vai analisar 1 imagem do {Game?.Name ?? "jogo"} e seguir o mesmo estilo."
        : $"O agente vai analisar {GameStyleCount} imagens do {Game?.Name ?? "jogo"} e seguir o mesmo estilo (paleta, contorno, sombreamento, tamanho).";

    private async Task RefreshGameStyleAsync()
    {
        var game = Game;
        var count = await Task.Run(() => _session.SyncGameStyle(game));
        Dispatcher.UIThread.Post(() => GameStyleCount = count);
    }
    public bool IsSprite => Project.Kind == AssetKind.Sprite;
    public bool IsAnimation => Project.Kind == AssetKind.Animation;
    public string KindBadge => IsAnimation && Project.BaseSpriteName is { } b ? $"Animação · base {TitleOf(b)}" : KindInfo.Singular;
    public string EmptyTitle => Project.Kind switch
    {
        AssetKind.Animation => "Que animação vamos fazer?",
        AssetKind.Tile => "Que tiles vamos criar?",
        AssetKind.Map => "Que mapa vamos construir?",
        AssetKind.Dev => "O que vamos programar?",
        _ => "Que sprite vamos criar?",
    };
    public string EmptyText => Project.Kind switch
    {
        AssetKind.Animation => "O sprite aprovado fica fixo. Descreva o movimento (andar, pular, atacar…), quantos quadros e a velocidade. " +
                               "Cada pedido acrescenta uma animação à mesma folha; ela toca ao lado, quadro a quadro.",
        AssetKind.Dev => "O agente trabalha direto no código do jogo: lê o projeto, implementa mecânicas, sistemas e correções, " +
                         "e compila para conferir. Teste com “Executar” (F5) na barra lateral. Nada é commitado: você revisa pelo git.",
        AssetKind.Tile => "Descreva o terreno ou a parede, o tamanho do tile e a paleta. O agente desenha tiles estáticos que encaixam entre si.",
        AssetKind.Map => "Descreva o lugar (tamanho em tiles, terreno, construções, caminhos). O agente monta os tiles e o mapa em tamanho real " +
                         "e exporta no mesmo formato dos mapas do jogo. Depois, clique ou selecione uma área no mapa para pedir ajustes só ali.",
        _ => "Descreva o sprite (tamanho, estilo, paleta) e, se quiser, anexe ou arraste imagens para cá. " +
             "O agente desenha a pose parada; quando gostar de uma versão, o próximo passo é animá-la aqui mesmo.",
    };
    public string ComposerHint => Project.Kind switch
    {
        AssetKind.Animation => "Descreva a animação… (Enter envia, Shift+Enter quebra linha)",
        AssetKind.Tile => "Descreva os tiles… (Enter envia, Shift+Enter quebra linha)",
        AssetKind.Map => "Descreva o mapa ou o ajuste… (Enter envia, Shift+Enter quebra linha)",
        AssetKind.Dev => "Peça uma mecânica, sistema ou correção… (Enter envia, Shift+Enter quebra linha)",
        _ => "Descreva o sprite que você quer… (Enter envia, Shift+Enter quebra linha)",
    };

    // ------------------------------------------------------------------ game project

    public GameProject? Game => _game();
    public bool HasGame => Game is not null;

    /// <summary>Where the selected version would go: "Content/Sprites/heroi.png".</summary>
    public string SendTarget
    {
        get
        {
            if (Game is not { } g || SelectedSprite is null) return "";
            if (IsMap) return MapSendTargetText();
            var name = IsAnimation && Project.BaseSpriteName is { } b ? TitleOf(b) : SelectedSprite.Title;
            return System.IO.Path.GetRelativePath(g.Path, ConversationFiles.SendDestination(g, Project.Kind, name)).Replace('\\', '/');
        }
    }

    public string SentInfo => IsMap && Project.SentVersion is { } mv && Project.SentFiles.Count > 0
        ? $"No projeto: {mv} → {Project.SentFiles.Count} {(Project.SentFiles.Count == 1 ? "arquivo" : "arquivos")}"
        : Project.SentVersion is { } v && Game is { } g
        ? $"No projeto: {v} → {System.IO.Path.GetRelativePath(g.Path, Project.SentPath ?? "").Replace('\\', '/')}"
        : "Ainda não enviado ao projeto";

    /// <summary>The destination already has a PNG (another version, or edited in the game) that would be replaced.</summary>
    public bool SendWouldReplace => !IsMap && Game is { } g && SelectedSprite is not null && File.Exists(System.IO.Path.Combine(g.Path, SendTarget));

    /// <summary>Copies the selected version's PNG into the game, asking first if it would replace a file.</summary>
    [RelayCommand]
    private async Task SendToGame()
    {
        if (SelectedSprite is not { } sprite) return;
        if (Game is not { } game)
        {
            ExportError = "Vincule o projeto do jogo (no topo da barra lateral) para enviar.";
            return;
        }
        // never write into the game without an explicit confirmation
        if (_flow is null) return;
        if (IsMap)
        {
            if (!await _flow.ConfirmAsync($"Enviar o mapa {sprite.VersionLabel} ao jogo?", MapSendBody(game, sprite), "Enviar")) return;
            await SendSelectedToGameAsync();
            return;
        }
        var target = System.IO.Path.Combine(game.Path, SendTarget);
        var ours = Project.SentPath is { } p && System.IO.Path.GetFullPath(p) == System.IO.Path.GetFullPath(target);
        var body = $"Copia o PNG da {sprite.VersionLabel} para {SendTarget} no projeto {game.Name}. ";
        if (ours) body += $"Substitui a {VersionOf(Project.SentVersion ?? "")} que você enviou antes. ";
        else if (SendWouldReplace) body += "Esse arquivo já existe no jogo: ele será substituído, mas o app guarda uma cópia e o devolve se você usar “Remover do jogo”. ";
        else if (Project.SentPath is not null && Game is { } g)
            body += $"O envio anterior ({System.IO.Path.GetRelativePath(g.Path, Project.SentPath).Replace('\\', '/')}) será removido do jogo. ";
        body += "Dá para desfazer depois com “Remover do jogo”.";
        if (!await _flow.ConfirmAsync($"Enviar a {sprite.VersionLabel} ao jogo?", body, "Enviar")) return;
        await SendSelectedToGameAsync();
    }

    public bool IsSentToGame => Project.SentPath is not null;

    // ------------------------------------------------------------------ Enviar sozinho (per conversation)

    /// <summary>"Enviar sozinho": every new version of this asset goes to the game as soon as it exists.</summary>
    public bool AutoSendToGame
    {
        get => Project.AutoSend;
        set
        {
            if (value == Project.AutoSend) return;
            _session.SetAutoSend(value);
            OnPropertyChanged();
            OnPropertyChanged(nameof(AutoSendHint));
            if (value) _ = AutoSendNewestAsync(fromPaint: false);
        }
    }

    public bool CanAutoSend => !IsGameSprite;

    public string AutoSendHint => Game is null ? "Vincule o projeto do jogo para enviar sozinho."
        : AutoSendToGame ? "Ligado: cada versão nova vai para o jogo assim que fica pronta (Remover do jogo desfaz)."
        : "Desligado: só vai para o jogo quando você clica em Enviar. Ligue para mandar cada versão nova sozinha.";

    private bool _autoSending, _autoSendAgain;

    /// <summary>
    /// Sends the newest version without asking when "Enviar sozinho" is on — or, for hand painting, when the map is in
    /// the game already (painting there should show up in the game). Never the first send of a map otherwise.
    /// </summary>
    private async Task AutoSendNewestAsync(bool fromPaint)
    {
        if (_autoSending) { _autoSendAgain = true; return; }
        if (Game is not { } game || IsGameSprite) return;
        if (!(Project.AutoSend || fromPaint && IsSentToGame)) return;
        _autoSending = true;
        try
        {
            do
            {
                _autoSendAgain = false;
                if (Sprites.FirstOrDefault() is not { } newest || newest.Name == Project.SentVersion) break;
                var dest = await Task.Run(() => _session.SendToGame(newest.FullPath, game));
                ExportError = null;
                ExportInfo = $"Enviado sozinho ao projeto {game.Name}: {System.IO.Path.GetRelativePath(game.Path, dest).Replace('\\', '/')}";
                foreach (var v in Sprites.ToList()) if (v.IsSent != (v.Name == Project.SentVersion)) { RefreshFiles(); break; }
                OnPropertyChanged(nameof(SentInfo));
                OnPropertyChanged(nameof(IsSentToGame));
                if (IsMap) await SyncCollisionWithMapAsync();
            } while (_autoSendAgain);
        }
        catch (Exception ex)
        {
            ExportError = $"Não foi possível enviar sozinho: {ex.Message}";
        }
        finally
        {
            _autoSending = false;
        }
    }

    /// <summary>A newer version was sent from outside this view (e.g. "Executar"): refresh what it shows.</summary>
    public void OnSentElsewhere()
    {
        RefreshFiles();
        OnPropertyChanged(nameof(SentInfo));
        OnPropertyChanged(nameof(IsSentToGame));
        if (IsMap) _ = SyncCollisionWithMapAsync();
    }

    /// <summary>Undo of "Enviar ao jogo", after confirmation.</summary>
    [RelayCommand]
    private async Task RemoveFromGame()
    {
        if (Game is not { } game || Project.SentPath is not { } sent || _flow is null) return;
        var rel = System.IO.Path.GetRelativePath(game.Path, sent).Replace('\\', '/');
        var changed = await Task.Run(() => ConversationFiles.SentFileChanged(Project));
        if (IsMap)
        {
            var files = Project.SentFiles.Select(f => System.IO.Path.GetRelativePath(game.Path, f.Path).Replace('\\', '/')).ToList();
            var edited = await Task.Run(() => ConversationFiles.ChangedMapFiles(Project));
            rel = files.Count == 1 ? files[0] : $"{files.Count} arquivos";
            var mapBody = $"Apaga do projeto {game.Name}:\n" + string.Join("\n", files.Select(f => "• " + f)) +
                          "\n\nArquivos que existiam antes do envio voltam para o lugar; pastas criadas pelo envio e vazias são removidas. " +
                          (edited.Count > 0 ? $"Atenção: {string.Join(", ", edited.Select(System.IO.Path.GetFileName))} foi alterado no jogo depois do envio; essas alterações se perdem. " : "") +
                          "As versões continuam aqui no app.";
            if (!await _flow.ConfirmAsync($"Remover o mapa do jogo?", mapBody, "Remover do jogo")) return;
        }
        else
        {
        var body = $"Apaga {rel} do projeto {game.Name}. " +
                   (Project.SentBackup is not null ? "O arquivo que estava lá antes do envio volta para o lugar. "
                                                   : "Pastas que ficarem vazias também são removidas. ") +
                   (changed ? "Atenção: esse PNG foi alterado no jogo depois do envio; essas alterações se perdem. " : "") +
                   "As versões continuam aqui no app.";
        if (!await _flow.ConfirmAsync($"Remover {rel} do jogo?", body, "Remover do jogo")) return;
        }
        try
        {
            await Task.Run(() => _session.RemoveFromGame(game));
            ExportError = null;
            ExportInfo = $"Removido do projeto {game.Name}: {rel}";
            RefreshFiles();
            OnPropertyChanged(nameof(SentInfo));
            OnPropertyChanged(nameof(IsSentToGame));
        }
        catch (Exception ex)
        {
            ExportError = $"Não foi possível remover: {ex.Message}";
        }
    }

    public async Task SendSelectedToGameAsync()
    {
        if (Game is not { } game || SelectedSprite is not { } sprite) return;
        try
        {
            var dest = await Task.Run(() => _session.SendToGame(sprite.FullPath, game));
            ExportError = null;
            ExportInfo = $"Enviado ao projeto {game.Name}: {System.IO.Path.GetRelativePath(game.Path, dest).Replace('\\', '/')}";
            RefreshFiles();
            OnPropertyChanged(nameof(SentInfo));
            OnPropertyChanged(nameof(IsSentToGame));
            if (IsMap) await SyncCollisionWithMapAsync();
        }
        catch (Exception ex)
        {
            ExportError = $"Não foi possível enviar: {ex.Message}";
        }
    }

    /// <summary>Link of a milestone in the history (sprite ↔ its animations).</summary>
    [RelayCommand]
    private void OpenMilestoneLink(MilestoneMessageViewModel milestone)
    {
        if (milestone.LinkId is { } id) _flow?.Open(id);
    }

    [RelayCommand]
    private async Task Animate()
    {
        if (_flow is not null && IsSprite && SelectedSprite is not null) await _flow.AnimateAsync(this);
    }

    // ------------------------------------------------------------------ next step (sticky footer)

    /// <summary>Sprite: "Animar a v3 →" (send the static pose is secondary). Tiles/animation: send to the game.</summary>
    [RelayCommand]
    private Task PrimaryAction() => IsGameSprite ? SendGameSprite() : IsSprite ? Animate() : SendToGame();

    /// <summary>Redraw of a sprite of the game's atlas (opened from the library): it goes back through the game's art code.</summary>
    public bool IsGameSprite => Project.GameSprite is not null;
    /// <summary>"Só enviar a vN parada" (copy the PNG to Content/Sprites): plain sprites only.</summary>
    public bool ShowSecondarySend => IsSprite && !IsGameSprite;

    private async Task SendGameSprite()
    {
        if (_flow is null || SelectedSprite is not { } sprite) return;
        var (ok, message) = await _flow.SendGameSpriteAsync(this, sprite.FullPath);
        if (message.Length == 0) return;
        if (ok) { ExportError = null; ExportInfo = message; }
        else ExportError = message;
    }

    public string PrimaryActionLabel => SelectedSprite is null ? ""
        : IsGameSprite ? $"Levar a {SelectedVersionLabel} ao jogo"
        : IsSprite ? $"Animar a {SelectedVersionLabel}  →"
        : $"Enviar a {SelectedVersionLabel} ao jogo";

    public string PrimaryActionHint => SelectedSprite is null ? ""
        : Project.GameSprite is { } gs ? $"Atualiza {gs.Region} no código de arte do jogo e gera o atlas (conversa de desenvolvimento)"
        : IsSprite ? "Próximo passo. Esta versão vira a base fixa das animações."
        : SendTarget.Length > 0 ? $"Vai para {SendTarget}" : "";

    public string SecondarySendLabel => $"Só enviar a {SelectedVersionLabel} parada";
    public string StepTitle => IsMap ? (HasNoSprites ? "Mapa" : "Mapa · versão escolhida") : IsAnimation ? "Animações" : HasNoSprites ? "Versões" : "Versão escolhida";
    public IReadOnlyList<BackdropChoice> BackdropList => Backdrops;
    public IReadOnlyList<int> ZoomList => ZoomChoices;
    public IReadOnlyList<double> SpeedList => SpeedChoices;

    public ObservableCollection<MessageViewModel> Messages { get; } = [];
    public ObservableCollection<MediaFile> Sprites { get; } = [];
    public ObservableCollection<MediaFile> Assets { get; } = [];

    // ------------------------------------------------------------------ sprite viewer

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelection))]
    private MediaFile? _selectedSprite;

    /// <summary>Metadata of the selected version (frames + animations).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SheetSummary), nameof(HasManyAnimations))]
    private SpriteSheet? _sheet;

    public ObservableCollection<SpriteAnimation> Animations { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FrameLabel), nameof(AnimationInfo))]
    private SpriteAnimation? _selectedAnimation;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PlayLabel))]
    private bool _isPlaying = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FrameLabel))]
    private int _position;

    [ObservableProperty] private int _zoom;
    [ObservableProperty] private double _speed = 1;
    [ObservableProperty] private BackdropChoice _backdrop = Backdrops[0];
    [ObservableProperty] private bool _showSheet;
    [ObservableProperty] private bool _showGrid;

    /// <summary>GIFs rendered for the selected version (out/gif/&lt;versão&gt;-&lt;animação&gt;.gif).</summary>
    public ObservableCollection<MediaFile> Gifs { get; } = [];
    public bool HasGifs => Gifs.Count > 0;

    public bool HasSelection => SelectedSprite is not null;
    public bool HasManyAnimations => Animations.Count > 1;
    public string SheetSummary => Sheet?.Summary ?? "";
    public string PlayLabel => IsPlaying ? "Pausar" : "Tocar";
    public string SelectedVersionLabel => SelectedSprite?.VersionLabel ?? "";

    public string FrameLabel
    {
        get
        {
            if (SelectedAnimation is not { } a || Sheet is null) return "";
            var seq = a.Sequence();
            var pos = Math.Clamp(Position, 0, Math.Max(0, seq.Count - 1));
            var frame = seq.Count > 0 ? Sheet.Frames[seq[pos]] : null;
            return $"quadro {pos + 1}/{seq.Count}" + (frame is null ? "" : $" · {frame.DurationMs} ms");
        }
    }

    public string AnimationInfo => SelectedAnimation is not { } a ? ""
        : $"{a.Count} {(a.Count == 1 ? "quadro" : "quadros")} · {a.Fps:0.#} fps" + (a.Loop ? " · loop" : " · uma vez") + (a.PingPong ? " · ping-pong" : "");

    partial void OnSelectedSpriteChanged(MediaFile? value)
    {
        OnPropertyChanged(nameof(SelectedVersionLabel));
        OnPropertyChanged(nameof(SendTarget));
        OnPropertyChanged(nameof(SentInfo));
        OnPropertyChanged(nameof(HasGame));
        OnPropertyChanged(nameof(PrimaryActionLabel));
        OnPropertyChanged(nameof(PrimaryActionHint));
        OnPropertyChanged(nameof(SecondarySendLabel));
        OnPropertyChanged(nameof(MapSendTargets));
        OnPropertyChanged(nameof(ApplyToMapLabel));
        ApplyToMapCommand.NotifyCanExecuteChanged();
        LoadSheet();
    }

    partial void OnSelectedAnimationChanged(SpriteAnimation? value)
    {
        Position = 0;
        IsPlaying = true;
    }

    private void LoadSheet()
    {
        var keepAnim = SelectedAnimation?.Name;
        Sheet = SelectedSprite is null ? null : SpriteSheet.Load(SelectedSprite.FullPath);
        Replace(Animations, Sheet?.Animations ?? []);
        OnPropertyChanged(nameof(HasManyAnimations));
        SelectedAnimation = Animations.FirstOrDefault(a => a.Name == keepAnim) ?? Animations.FirstOrDefault();
        Replace(Gifs, SelectedSprite is null ? [] : ConversationFiles.Gifs(SelectedSprite.FullPath).Select(g =>
            new MediaFile(g, System.IO.Path.GetFileName(g), Size(new FileInfo(g).Length))));
        OnPropertyChanged(nameof(HasGifs));
        OnPropertyChanged(nameof(HasFiles));
        OnPropertyChanged(nameof(FilesCount));
        LoadMap();
    }

    [RelayCommand]
    private void TogglePlay()
    {
        if (!IsPlaying && SelectedAnimation is { Loop: false } a && Position >= a.Sequence().Count - 1) Position = 0;
        IsPlaying = !IsPlaying;
    }

    [RelayCommand]
    private void StepFrame(string? delta)
    {
        if (SelectedAnimation is not { } a) return;
        IsPlaying = false;
        var count = a.Sequence().Count;
        var d = int.TryParse(delta, out var n) ? n : 1;
        Position = ((Position + d) % count + count) % count;
    }

    [RelayCommand]
    private void SelectAnimationByIndex(int index)
    {
        if (index >= 0 && index < Animations.Count) SelectedAnimation = Animations[index];
    }

    /// <summary>"heroi-v3.png" → "v3" (or the name without extension when not versioned).</summary>
    public static string VersionOf(string fileName)
    {
        var stem = System.IO.Path.GetFileNameWithoutExtension(fileName);
        var m = VersionRe.Match(stem);
        return m.Success ? "v" + m.Groups["n"].Value : stem;
    }

    /// <summary>"heroi-v3.png" → "heroi".</summary>
    public static string TitleOf(string fileName)
    {
        var stem = System.IO.Path.GetFileNameWithoutExtension(fileName);
        var m = VersionRe.Match(stem);
        return m.Success ? m.Groups["base"].Value : stem;
    }

    public string DeleteSpritePrompt(MediaFile sprite) =>
        $"A versão “{sprite.Name}” será apagada do computador, junto com os metadados (.json), os GIFs e a pré-visualização dela. " +
        (sprite.IsLatest ? "Atenção: é a versão mais recente; a anterior passa a ser a atual. " : "É uma versão antiga; a atual não muda. ") +
        "O arquivo-fonte do sprite continua, então o agente pode gerar de novo. Isso não pode ser desfeito.";

    public void DeleteSprite(MediaFile sprite)
    {
        ConversationFiles.DeleteSprite(Project, Rel(sprite.FullPath));
        if (SelectedSprite?.FullPath == sprite.FullPath) SelectedSprite = null;
        RefreshFiles();
    }

    public string DeleteAssetPrompt(MediaFile asset) =>
        $"O asset “{asset.Name}” será apagado desta conversa. O arquivo original no seu computador não muda. " +
        "Sprites que já foram gerados com ele continuam iguais.";

    public void DeleteAsset(MediaFile asset)
    {
        ConversationFiles.DeleteAsset(Project, Rel(asset.FullPath));
        RefreshFiles();
    }

    private string Rel(string full) => System.IO.Path.GetRelativePath(Project.Path, full).Replace('\\', '/');

    /// <summary>Reference files that will be sent with the next message.</summary>
    public ObservableCollection<PendingAttachment> PendingAttachments { get; } = [];
    public bool HasAttachments => PendingAttachments.Count > 0;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SendCommand))]
    private string _input = "";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SendCommand))]
    [NotifyCanExecuteChangedFor(nameof(StopCommand))]
    [NotifyCanExecuteChangedFor(nameof(NewConversationCommand))]
    [NotifyCanExecuteChangedFor(nameof(CompactCommand))]
    [NotifyCanExecuteChangedFor(nameof(ApplyToMapCommand))]
    private bool _isBusy;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SendCommand))]
    private bool _isInstalling;

    [ObservableProperty] private string? _status;
    [ObservableProperty] private bool _hasNodeModules;

    public bool IsEmpty => Messages.Count == 0;

    // ------------------------------------------------------------------ model picker

    public ObservableCollection<ModelChoice> ModelChoices { get; } = [];

    [ObservableProperty] private string _modelLabel = "";

    public bool SupportsCompact => !_session.UsesCodex;

    private void RefreshModels()
    {
        OnPropertyChanged(nameof(SupportsCompact));
        var current = _session.Model;
        ModelChoices.Clear();
        var showCodex = _session.UsesCodex || File.Exists(AssetsCraft.Core.CommandResolver.Resolve("codex"));
        foreach (var m in AssetsCraft.Core.Claude.ModelCatalog.All)
        {
            if (!showCodex && AssetsCraft.Core.Claude.ModelCatalog.IsCodex(m.Id)) continue;
            ModelChoices.Add(new ModelChoice(m, string.Equals(m.Id, current, StringComparison.OrdinalIgnoreCase)));
        }
        var opt = AssetsCraft.Core.Claude.ModelCatalog.Find(current);
        var active = AssetsCraft.Core.Claude.ModelCatalog.ShortName(_session.ActiveModel);
        ModelLabel = current is null && active.Length > 0 ? $"Padrão · {active}" : opt.Label;
    }

    public void SelectModel(ModelChoice choice)
    {
        if (IsBusy) return;
        try
        {
            _session.SetModel(choice.Option.Id);
        }
        catch (InvalidOperationException)
        {
            return; // busy
        }
        RefreshModels();
    }
    public bool HasNoSprites => Sprites.Count == 0;
    public bool HasNoAssets => Assets.Count == 0;

    /// <summary>"Arquivos" drawer: materials used in the sprite + GIFs of the selected version.</summary>
    public int FilesCount => Assets.Count + Gifs.Count;
    public bool HasFiles => FilesCount > 0;

    /// <summary>Raised after messages change so the view can auto-scroll.</summary>
    public event Action? MessagesUpdated;

    // ------------------------------------------------------------------ commands

    private bool CanSend() => !IsBusy && !IsInstalling && (!string.IsNullOrWhiteSpace(Input) || HasAttachments);

    [RelayCommand(CanExecute = nameof(CanSend))]
    private async Task Send()
    {
        // Claude reads and edits the map files: what was painted and not saved goes in first (Ctrl+S)
        if (IsMap && IsMapModified && !await SaveMapAsync()) return;
        var text = Input;
        var files = PendingAttachments.Select(a => a.Path).ToList();
        var materials = PendingAttachments.Where(a => a.UseAsMaterial).Select(a => a.Path).ToHashSet();
        Input = "";
        PendingAttachments.Clear();
        _wasBusy = true;
        IsBusy = true;
        await RefreshGameStyleAsync(); // picks up sprites added to the game since the conversation opened
        RefreshPalette();
        await _session.SendAsync(text, files, materials);
        if (IsMap) await SyncCollisionFromWorkspaceAsync(); // the assistant may have edited the collision
        _ = Item.RefreshSizeAsync(); // references were copied into the conversation
    }

    public void AddAttachments(IEnumerable<string> paths)
    {
        foreach (var path in paths)
        {
            if (!File.Exists(path) || PendingAttachments.Any(a => a.Path == path)) continue;
            if (PendingAttachments.Count >= 20) break;
            PendingAttachments.Add(new PendingAttachment(path));
        }
    }

    [RelayCommand]
    private void RemoveAttachment(PendingAttachment attachment) => PendingAttachments.Remove(attachment);

    private bool CanStop() => IsBusy;

    [RelayCommand(CanExecute = nameof(CanStop))]
    private Task Stop() => _session.InterruptAsync();

    [RelayCommand]
    private void UseSuggestion(string text) => Input = text;

    private bool CanNewConversation() => !IsBusy;

    /// <summary>Context the Claude session has read so far (grows every turn; compacted above the limit).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ContextText), nameof(ContextTip), nameof(IsContextHeavy))]
    [NotifyCanExecuteChangedFor(nameof(CompactCommand))]
    private int _contextTokens;

    private static int CompactLimit => AssetsCraft.Core.Sessions.ProjectSession.CompactTokens;

    public string ContextText => ContextTokens == 0 ? "contexto vazio" : $"{Math.Max(1, ContextTokens / 1000)} mil tokens";
    public bool IsContextHeavy => ContextTokens >= CompactLimit * 2 / 3;
    public string ContextTip =>
        (ContextTokens == 0 ? "Sessão nova: nada para compactar."
            : $"O agente já leu {ContextTokens / 1000} mil tokens nesta sessão. Contexto grande deixa ele mais lento, caro e esquecido.") +
        "\nCompactar (/compact) resume a conversa na mesma sessão: guarda as decisões e o estado dos arquivos e larga o passo a passo." +
        $"\nAcima de {CompactLimit / 1000} mil tokens ele compacta sozinho antes da próxima mensagem.";

    private bool CanCompact() => !IsBusy && ContextTokens > 0;

    [RelayCommand(CanExecute = nameof(CanCompact))]
    private Task Compact() => _session.CompactAsync();

    [RelayCommand(CanExecute = nameof(CanNewConversation))]
    private void NewConversation()
    {
        _session.ClearChat();
        _ = Item.RefreshSizeAsync();
    }

    [RelayCommand]
    private Task InstallDependencies() => _session.InstallDependenciesAsync();

    [RelayCommand]
    private void RefreshFiles()
    {
        var keep = SelectedSprite?.FullPath;
        Replace(Sprites, _session.ListSprites().Select((f, i) =>
        {
            var size = SpriteSheet.ReadPngSize(f.FullName);
            return new MediaFile(
                f.FullName,
                f.Name,
                $"{size.W}×{size.H} · {f.LastWriteTime:dd/MM HH:mm}",
                IsLatest: i == 0,
                IsSent: f.Name == Project.SentVersion);
        }));
        Replace(Assets, _session.ListAssets().Where(f => f.Name != ".gitkeep").Select(f => new MediaFile(
            f.FullName, System.IO.Path.GetRelativePath(Project.AssetsDir, f.FullName).Replace('\\', '/'), Size(f.Length))));
        HasNodeModules = Project.HasNodeModules;
        OnPropertyChanged(nameof(HasNoSprites));
        OnPropertyChanged(nameof(HasNoAssets));
        OnPropertyChanged(nameof(HasFiles));
        OnPropertyChanged(nameof(FilesCount));
        OnPropertyChanged(nameof(StepTitle));
        _ = Item.RefreshSizeAsync();
        var selected = Sprites.FirstOrDefault(v => v.FullPath == keep) ?? VersionToOpen();
        if (selected == SelectedSprite) LoadSheet(); // same version: metadata/GIFs may have changed
        else SelectedSprite = selected;
        // first version ready: the asset moves from Descrever to Refinar (animations start from a base, no Refinar)
        if (Sprites.Count > 0 && !IsAnimation && !_session.HasMilestone(Milestones.Refine))
            _session.AddMilestone(Milestones.Refine, $"Refinar · {Sprites[^1].Name} pronta");
        _flow?.OnFilesChanged();
        QueueGameFolderSave(); // the map's source also lives in the game repository
    }

    [RelayCommand]
    private void OpenSpriteExternally()
    {
        if (SelectedSprite is not null) OpenWithSystem(SelectedSprite.FullPath);
    }

    [RelayCommand]
    private void OpenFile(MediaFile file) => OpenWithSystem(file.FullPath);

    [RelayCommand]
    private void ShowInFolder()
    {
        if (SelectedSprite is not null) OpenWithSystem(System.IO.Path.GetDirectoryName(SelectedSprite.FullPath)!);
    }

    public string SuggestedExportName => SelectedSprite?.Title ?? "sprite";

    /// <summary>
    /// Exports the selected version into a folder the user picked: sheet PNG + JSON metadata (+ GIFs).
    /// Files are named after the sprite (without the -vN suffix), ready to drop into a game project.
    /// </summary>
    public async Task ExportSelectedAsync(string folder, bool withGifs)
    {
        if (SelectedSprite is null) return;
        Status = $"Exportando {SelectedSprite.Name}…";
        try
        {
            var written = await ConversationFiles.ExportSpriteAsync(SelectedSprite.FullPath, folder, SuggestedExportName, withGifs);
            ExportError = null;
            ExportInfo = $"Exportado em {folder}: " + string.Join(", ", written.Select(System.IO.Path.GetFileName));
        }
        catch (Exception ex)
        {
            ExportError = ex.Message;
        }
        finally
        {
            Status = null;
        }
    }

    /// <summary>Saves a copy of one file (the sheet PNG or a GIF) where the user wants.</summary>
    public async Task ExportFileAsync(string source, string destination)
    {
        try
        {
            await using var src = File.OpenRead(source);
            await using var dst = File.Create(destination);
            await src.CopyToAsync(dst);
            ExportError = null;
            ExportInfo = "Exportado: " + System.IO.Path.GetFileName(destination);
        }
        catch (Exception ex)
        {
            ExportError = ex.Message;
        }
    }

    [ObservableProperty] private string? _exportError;
    [ObservableProperty] private string? _exportInfo;

    public async Task AddAssetsAsync(IEnumerable<string> localPaths)
    {
        foreach (var path in localPaths)
        {
            if (!File.Exists(path)) continue;
            Status = $"Copiando {System.IO.Path.GetFileName(path)}…";
            await using var src = File.OpenRead(path);
            await _session.SaveAssetAsync(System.IO.Path.GetFileName(path), src);
        }
        Status = _session.Status;
        RefreshFiles();
    }

    public static void OpenWithSystem(string target)
    {
        try
        {
            Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
        }
        catch
        {
            // no handler registered
        }
    }

    // ------------------------------------------------------------------ sync with session

    private void OnSessionChanged()
    {
        // Coalesce bursts of text deltas into one UI update.
        if (_syncQueued) return;
        _syncQueued = true;
        Dispatcher.UIThread.Post(() =>
        {
            _syncQueued = false;
            Sync();
        }, DispatcherPriority.Background);
    }

    private void Sync()
    {
        var snapshot = _session.Messages;
        // tool calls stay out of the history: while Claude works a single line tells what it is doing
        var visible = snapshot.Where(m => m.Role != ChatRole.Tool).ToList();
        var i = 0;
        for (; i < visible.Count; i++)
        {
            var m = visible[i];
            if (i < Messages.Count && Messages[i].Id == m.Id)
            {
                Messages[i].Update(m);
                continue;
            }
            while (Messages.Count > i) Messages.RemoveAt(Messages.Count - 1);
            Messages.Add(MessageViewModel.From(m));
        }
        while (Messages.Count > visible.Count) Messages.RemoveAt(Messages.Count - 1);

        IsBusy = _session.IsBusy;
        UpdateWorking(snapshot);
        IsInstalling = _session.IsInstalling;
        ContextTokens = _session.ContextTokens;
        if (_session.Model is null && !ModelLabel.Contains('·') && _session.ActiveModel is not null) RefreshModels();
        Status = _session.Status;

        // Claude renders while it works: show new versions as soon as a tool finishes, not only at the end
        var toolsDone = snapshot.Count(m => m.Role == ChatRole.Tool && !m.IsPending);
        var finishedTurn = _wasBusy && !IsBusy;
        _wasBusy = IsBusy;
        if (finishedTurn || toolsDone != _toolsDone || !IsInstalling && HasNodeModules != Project.HasNodeModules)
        {
            _toolsDone = toolsDone;
            if (IsDev) _ = RefreshDevChanges();
            var before = Sprites.FirstOrDefault()?.FullPath;
            RefreshFiles();
            var newest = Sprites.FirstOrDefault();
            if (newest is not null && newest.FullPath != before) SelectedSprite = newest;
            if (finishedTurn)
            {
                _lastPaintVersion = null;   // Claude's version is a checkpoint: painting never deletes it
            }
            if (newest is not null && newest.FullPath != before) _ = AutoSendNewestAsync(fromPaint: false);
        }

        OnPropertyChanged(nameof(IsEmpty));
        MessagesUpdated?.Invoke();
    }

    private int _toolsDone = -1;

    private static void Replace<T>(ObservableCollection<T> target, IEnumerable<T> items)
    {
        target.Clear();
        foreach (var item in items) target.Add(item);
    }

    private static string Size(long bytes)
    {
        const double kb = 1024, mb = kb * 1024, gb = mb * 1024;
        if (bytes >= gb) return $"{bytes / gb:0.##} GB";
        if (bytes >= mb) return $"{bytes / mb:0.#} MB";
        if (bytes >= kb) return $"{bytes / kb:0.#} KB";
        return $"{bytes} B";
    }

    private void OnRenamed() => Dispatcher.UIThread.Post(() =>
    {
        NotifyRenamed();
        Item.NotifyRenamed();
    });

    public void Dispose()
    {
        _session.Changed -= OnSessionChanged;
        _session.Renamed -= OnRenamed;
        _workingTimer?.Stop();
        _diskWatch?.Stop();
    }
}
