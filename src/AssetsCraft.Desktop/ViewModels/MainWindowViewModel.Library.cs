using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using AssetsCraft.Core.Library;
using AssetsCraft.Core.Projects;
using AssetsCraft.Core.Sessions;

namespace AssetsCraft.Desktop.ViewModels;

/// <summary>Biblioteca do jogo (Assets pane): opening each kind of game item in its editor.</summary>
public sealed partial class MainWindowViewModel
{
    private LibraryViewModel? _library;

    public LibraryViewModel Library
    {
        get
        {
            if (_library is not null) return _library;
            _library = new LibraryViewModel(this);
            _ = _library.Refresh();
            return _library;
        }
    }

    /// <summary>Every conversation of the game, for linking to library items.</summary>
    internal IEnumerable<ConversationItem> LibraryConversations(string gameId) =>
        _allAssets.Where(a => a.Project.GameId == gameId).SelectMany(a => a.Conversations);

    /// <summary>Asset conversations of the game (not Desenvolvimento), for the drafts group.</summary>
    internal IEnumerable<AssetItem> LibraryDrafts(string gameId) =>
        _allAssets.Where(a => a.Project.GameId == gameId && a.Kind != AssetKind.Dev);

    internal void OpenLibraryConversation(ConversationItem conversation)
    {
        var asset = _allAssets.FirstOrDefault(a => a.Conversations.Any(c => c.Project.Id == conversation.Project.Id));
        if (asset is null) return;
        if (asset.Kind == AssetKind.Dev)
        {
            OpenDevConversation(asset);
            return;
        }
        SelectedAsset = asset;
        OpenAsset(asset);
        AssetViewModelFor(asset).Open(conversation.Project.Id);
    }

    /// <summary>The file itself: images in the viewer, text in the editor, audio in the system player.</summary>
    internal void OpenLibraryFile(LibraryEntry entry)
    {
        var path = entry.Region is { } r ? Path.Combine(ActiveGame?.ContentRoot ?? "", r.Atlas) : entry.FullPath;
        if (!File.Exists(path)) return;
        if (entry.Kind is LibraryKind.Music or LibraryKind.Sfx || Path.GetExtension(path) is ".ttf" or ".otf")
            ProjectViewModel.OpenWithSystem(path);
        else
            OpenFileDocument(path);
    }

    /// <summary>Click on a library item: map → its map conversation, sprite → pixel editor, others → the file.</summary>
    internal async Task OpenLibraryEntryAsync(LibraryEntry entry, IReadOnlyList<ConversationItem> conversations)
    {
        Error = null;
        switch (entry.Kind)
        {
            case LibraryKind.Map:
                if (conversations.FirstOrDefault(c => c.Project.Kind == AssetKind.Map) is { } map) OpenLibraryConversation(map);
                else await ImportGameMapAsync(entry);
                break;
            case LibraryKind.Sprite:
                if (conversations.FirstOrDefault(c => c.Project.GameSprite is not null) is { } sprite)
                {
                    OpenLibraryConversation(sprite);
                    if (_cache.TryGetValue(sprite.Project.Id, out var vm)) OpenPixelEditor(vm);
                }
                else await CreateGameSpriteAsync(entry);
                break;
            default:
                OpenLibraryFile(entry);
                break;
        }
    }

    /// <summary>"Nova conversa sobre este item": map → another import, sprite → another edit, others → Desenvolvimento.</summary>
    internal async Task NewLibraryConversationAsync(LibraryEntry entry)
    {
        Error = null;
        switch (entry.Kind)
        {
            case LibraryKind.Map: await ImportGameMapAsync(entry); break;
            case LibraryKind.Sprite: await CreateGameSpriteAsync(entry); break;
            default: await StartDevForEntryAsync(entry); break;
        }
    }

    // ------------------------------------------------------------------ map

    /// <summary>A map conversation that imports that map of the game (Claude renders it as it is, then edits on request).</summary>
    private async Task ImportGameMapAsync(LibraryEntry entry)
    {
        if (ActiveGame is not { } game) return;
        try
        {
            // saved in the game repository by Tecelume (here or on another machine): the conversation comes back from it
            if (await Task.Run(() => GameMapFolder.Find(game, entry.Key)) is { } folder)
            {
                var restored = await Task.Run(() =>
                {
                    var p = _store.CreateForLibrary(game.Id, AssetKind.Map, entry.Name, entry.Key,
                        p => p.GameFolder = Path.GetRelativePath(game.Path, folder).Replace('\\', '/'));
                    GameMapFolder.Restore(p, game, adopt: true);
                    _store.Save(p);
                    return p;
                });
                AddNewAsset(restored).RefreshState();
                InstallInBackground(restored); // the view renders the restored map once the dependencies are ready
                return;
            }
            var project = await Task.Run(() => _store.CreateForLibrary(game.Id, AssetKind.Map, entry.Name, entry.Key));
            var asset = AddNewAsset(project);
            InstallInBackground(project);
            var session = _sessions.Get(project);
            for (var i = 0; i < 360 && !session.DependenciesReady; i++) await Task.Delay(500);
            if (_cache.TryGetValue(project.Id, out var vm))
            {
                vm.Input = $"Abra o mapa do jogo Content/{entry.Key} para eu editar: importe e renderize ele exatamente como está no jogo " +
                           "(mesmo desenho, mesmas regras), com o export de volta para o mesmo arquivo. Não mude nada ainda.";
                if (vm.SendCommand.CanExecute(null)) vm.SendCommand.Execute(null);
            }
            asset.RefreshState();
        }
        catch (Exception ex)
        {
            Error = $"Não foi possível abrir o mapa: {ex.Message}";
        }
    }

    // ------------------------------------------------------------------ sprite

    /// <summary>A conversation seeded with the atlas sprite as v1, opened in the pixel editor.</summary>
    private async Task CreateGameSpriteAsync(LibraryEntry entry)
    {
        if (ActiveGame is not { } game || entry.Region is not { } r) return;
        try
        {
            var target = new GameSpriteTarget { Region = r.Name, Atlas = r.Atlas, X = r.X, Y = r.Y, W = r.W, H = r.H };
            var project = await Task.Run(() => _store.CreateGameSprite(game.Id, target, dir => CropPng(r.Texture, r.X, r.Y, r.W, r.H,
                Path.Combine(dir, "sprite-original.png"))));
            var asset = AddNewAsset(project);
            InstallInBackground(project);
            var session = _sessions.Get(project);
            for (var i = 0; i < 360 && !session.DependenciesReady; i++) await Task.Delay(500);
            var (ok, output) = session.DependenciesReady
                ? await Task.Run(() => TileStudioSeed.RunSpriteAsync(project.Path, SpriteSlug(r.Name)))
                : (false, "dependências não ficaram prontas");
            if (_cache.TryGetValue(project.Id, out var vm))
            {
                vm.OnMapRenderedElsewhere();
                if (ok) OpenPixelEditor(vm);
            }
            asset.RefreshState();
            if (!ok)
                session.AddAppChange("Não deu para carregar o sprite atual como v1; o Claude parte de assets/sprite-original.png.",
                    "A v1 automática (o sprite atual) falhou: crie o sprite.json a partir de assets/sprite-original.png " +
                    $"(`node tools/sprite.mjs inspect assets/sprite-original.png --to sprites/{SpriteSlug(r.Name)}.sprite.json`). Erro: " +
                    string.Join(" ", output.Split('\n').TakeLast(2)));
        }
        catch (Exception ex)
        {
            Error = $"Não foi possível abrir o sprite: {ex.Message}";
        }
    }

    /// <summary>
    /// "Enviar ao jogo" of a game sprite: the atlas is generated by the game's art code, so a Desenvolvimento
    /// conversation updates the sprite's source to match the version and rebuilds the atlas.
    /// </summary>
    public async Task<(bool Ok, string Message)> SendGameSpriteAsync(ProjectViewModel conv, string versionPath)
    {
        if (conv.Project.GameSprite is not { } s) return (false, "Esta conversa não é de um sprite do jogo.");
        if (ActiveGame is not { } game) return (false, "Vincule o projeto do jogo.");
        var (w, h) = Core.Sprites.SpriteSheet.ReadPngSize(versionPath);
        if (w < s.W || h < s.H) return (false, $"A versão tem {w}×{h} px; o sprite do jogo é {s.W}×{s.H}.");
        var version = ProjectViewModel.VersionOf(Path.GetFileName(versionPath));
        if (Confirm is { } confirm && !await confirm($"Levar a {version} de {s.Region} ao jogo?",
                $"Uma conversa de Desenvolvimento vai atualizar o código de arte do jogo para o sprite {s.Region} ficar igual à {version} " +
                "e gerar o atlas de novo. Você acompanha e revisa as mudanças pela aba de desenvolvimento.", "Levar ao jogo"))
            return (false, "");
        try
        {
            // a copy beside the conversation that stays even if the version is deleted
            var png = Path.Combine(conv.Project.AssetsDir, $"enviar-{SpriteSlug(s.Region)}-{version}.png");
            File.Copy(versionPath, png, overwrite: true);
            var prompt =
                $"Atualize o sprite \"{s.Region}\" do jogo para ficar idêntico, pixel a pixel, à imagem {png} " +
                $"(use só o retângulo de cima à esquerda de {s.W}×{s.H} px). Hoje ele é a região x={s.X} y={s.Y} {s.W}×{s.H} do atlas " +
                $"Content/{s.Atlas}, que é GERADO pelo pipeline de arte do jogo (procure em tools/art/: build-assets.js e os arquivos de " +
                $"sprites que desenham a região com esse nome). Passos: (1) ache onde \"{s.Region}\" é desenhado; (2) mude esse desenho no " +
                "formato que o arquivo já usa (paleta, helpers, linhas de pixels) para reproduzir a imagem; (3) rode o build de arte como o " +
                "README de tools/art manda e confira que a região no PNG do atlas ficou igual à imagem; (4) `dotnet build`. " +
                "Não mexa em outros sprites nem mude tamanho ou posição da região.";
            await StartDevTaskAsync(game, $"{s.Region} → jogo", LibraryEntry.SpriteKey(s.Region), prompt);
            conv.Session.AddAppChange($"{version} enviada ao jogo por uma conversa de Desenvolvimento ({s.Region}).",
                $"O usuário mandou a {version} para o jogo: uma conversa de desenvolvimento atualiza o código de arte do sprite {s.Region}.");
            Library.OnConversationsChanged();
            return (true, $"Conversa de desenvolvimento aberta: ela atualiza {s.Region} no código de arte e gera o atlas.");
        }
        catch (Exception ex)
        {
            return (false, "Não foi possível enviar: " + ex.Message);
        }
    }

    // ------------------------------------------------------------------ other files

    /// <summary>Dialogues, data, audio, fonts, images: a Desenvolvimento conversation about that file.</summary>
    private async Task StartDevForEntryAsync(LibraryEntry entry)
    {
        if (ActiveGame is not { } game) return;
        await StartDevTaskAsync(game, entry.Name, entry.Key, null,
            $"Sobre o arquivo Content/{entry.Key} do jogo ({GameLibrary.KindLabel(entry.Kind).ToLowerInvariant()}): ");
    }

    /// <summary>A Desenvolvimento conversation tied to a library item: sends <paramref name="prompt"/>, or leaves <paramref name="draft"/> in the box.</summary>
    private async Task StartDevTaskAsync(GameProject game, string name, string libraryKey, string? prompt, string? draft = null)
    {
        var project = await Task.Run(() => _store.CreateForLibrary(game.Id, AssetKind.Dev, name, libraryKey, p => p.WorkDir = game.Path));
        var asset = AddNewAsset(project, select: false);
        OpenDevConversation(asset);
        var vm = AssetViewModelFor(asset).Current;
        if (prompt is not null)
        {
            vm.Input = prompt;
            if (vm.SendCommand.CanExecute(null)) vm.SendCommand.Execute(null);
        }
        else if (draft is not null)
        {
            vm.Input = draft;
            FocusComposerRequested?.Invoke();
        }
    }

    private AssetItem AddNewAsset(SpriteProject project, bool select = true)
    {
        var asset = new AssetItem(Track(new ConversationItem(project)), this);
        asset.RefreshState();
        _allAssets.Add(asset);
        RefreshAssets();
        if (select) SelectedAsset = asset;
        return asset;
    }

    /// <summary>Cuts a rectangle of a PNG into a new PNG (same pixel format, no scaling).</summary>
    private static void CropPng(string source, int x, int y, int w, int h, string dest)
    {
        using var src = new Bitmap(source);
        using var wb = new WriteableBitmap(new PixelSize(w, h), new Vector(96, 96), src.Format ?? PixelFormat.Bgra8888,
            src.AlphaFormat ?? AlphaFormat.Unpremul);
        using (var fb = wb.Lock())
            src.CopyPixels(new PixelRect(x, y, w, h), fb.Address, fb.RowBytes * h, fb.RowBytes);
        Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
        wb.Save(dest);
    }

    private static string SpriteSlug(string s)
    {
        var slug = System.Text.RegularExpressions.Regex.Replace(s.ToLowerInvariant(), "[^a-z0-9]+", "-").Trim('-');
        return slug.Length == 0 ? "sprite" : slug;
    }
}
