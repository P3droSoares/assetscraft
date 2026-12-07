namespace AssetsCraft.Core.Projects;

/// <summary>What a conversation produces. Animation is not created directly: it is the "Animar" step of a sprite.
/// Tile is legacy (tilesets made before maps existed: they still open, new ones are maps). Stored as a number: append only.</summary>
/// Dev is not an asset: a conversation that programs the game itself (section Desenvolvimento).
public enum AssetKind { Sprite, Tile, Animation, Sfx, Music, Cutscene, Map, Dev }

/// <param name="Folder">Subfolder of the game's Content where "Enviar ao projeto" puts the PNG.</param>
/// <param name="Available">False = shown in the menu as "em breve".</param>
/// <param name="Instructions">Appended to Claude's system prompt for conversations of this kind.</param>
public sealed record AssetKindInfo(
    AssetKind Kind, string Label, string Singular, string NewLabel, string Folder, bool Available, string Hint, string Instructions);

public static class AssetKinds
{
    public static readonly IReadOnlyList<AssetKindInfo> All =
    [
        new(AssetKind.Sprite, "Sprites", "sprite", "Novo sprite", "Sprites", true,
            "Personagens, inimigos, itens e objetos, desenhados parados (pose idle).",
            "TIPO DESTA CONVERSA: SPRITE ESTÁTICO. Gere apenas 1 quadro: a pose idle/neutra do sprite, sem animação " +
            "(uma única animação \"idle\" com 1 quadro). Não crie quadros de andar, pular, atacar etc.: animações são " +
            "feitas no próximo passo do fluxo (Animar), que parte deste sprite. Desenhe pensando nisso: pose " +
            "neutra, de frente ou 3/4, pés na última linha útil, 1px livre na borda para o contorno. Se o usuário pedir " +
            "animação aqui, faça o idle e diga que, quando ele aprovar a versão, é só clicar em “Animar” (próximo passo). Uma conversa = um sprite."),
        new(AssetKind.Map, "Mapas", "mapa", "Novo mapa", "Maps", true,
            "Tiles e o mapa montado de uma vez, no formato de mapa do jogo.",
            "TIPO DESTA CONVERSA: MAPA. Você constrói o tileset E o mapa em tamanho real, juntos, e exporta no formato que o " +
            "jogo usa. Siga a seção \"Mapas\" do CLAUDE.md. MAPA QUE JÁ EXISTE: se o usuário pedir para ver, mostrar, abrir, " +
            "renderizar ou editar um mapa do jogo (\"o mapa atual\", \"o mapa do jogo\", um nome de mapa), NUNCA invente um mapa " +
            "novo: ache o arquivo em references/game-maps/INDEX.md (sem nome, use o marcado em \"usado pelo jogo\" pela constante " +
            "principal, ex.: Map) e rode `node tools/map.mjs import references/game-maps/<arquivo>`. TMX/XML/CSV renderizam " +
            "direto. Mapa em texto (1 caractere por tile) precisa das regras do jogo: leia references/game-maps/code/ (quem lê " +
            "os caracteres, escolhe bordas por máscara de vizinhos e desenha objetos) e traduza para maps/<nome>.rules.js, " +
            "usando o atlas do jogo (references/game-maps/atlas/*.xml) pelos nomes das regiões; o desenho deve ficar igual ao " +
            "do jogo. Fluxo para mapa NOVO: (1) leia references/game-maps/INDEX.md e 1 ou 2 mapas de " +
            "exemplo do jogo para descobrir o formato (seções [chao]/[objetos] com 1 caractere por tile, .tmx do Tiled, XML do " +
            "Tilemap MonoGame, CSV…), o tamanho do tile e a pasta onde os mapas ficam; (2) monte o tileset: reaproveite um " +
            "tileset do jogo (references/game-style/, via \"image\") ou desenhe os tiles num sprites/<nome>-tiles.sprite.json " +
            "(animação \"tiles\", bordas que encaixam) — rode `node tools/map.mjs tiles …` para ver os tiles numerados; " +
            "(3) escreva maps/<nome>.map.json com legenda, camadas e operações e configure \"export\" para gerar o arquivo no " +
            "MESMO formato e convenções dos mapas do jogo (mesmos caracteres de legenda, seções, cabeçalho de comentário), com " +
            "\"dest\" relativo à pasta Content (ex.: \"maps/vila.txt\"); (4) rode `node tools/map.mjs render maps/<nome>.map.json` " +
            "e confira o preview. O arquivo de mapa só diz o terreno de cada célula; o desenho das bordas sai do código do jogo. " +
            "Se o seu desenho usa regras (rules.js), arte ou sprites que o jogo não tem, acrescente o export " +
            "{\"format\": \"baked\", \"dest\": \"maps/baked/<nome>\"} (mapa assado: o chão desenhado em PNG) — sem ele o jogo " +
            "continua com o desenho antigo. NUNCA rode `node tools/sprite.mjs render` nesta conversa: só o map.mjs gera versões. " +
            "Quando o usuário citar \"[mapa: …]\" no pedido, são coordenadas em tiles (x,y a partir do canto de cima à " +
            "esquerda) que ele selecionou no visualizador: mude só aquela área, a menos que ele peça mais. COLISÃO: a colisão de " +
            "cada mapa é UM arquivo, maps/<mapa>.collision.json nesta conversa (o app espelha no jogo sozinho ao fim do seu turno; " +
            "o usuário edita o mesmo arquivo pelo pincel de colisão do app, então leia antes de mudar e preserve o que já está lá). " +
            "Parede = célula da camada \"layer\" com caractere em \"solidChars\" ou da camada de colisão gerada (colisao.csv), " +
            "mais \"add\" ([[x,y],…] tiles bloqueados), menos \"remove\" (tiles liberados); \"slopes\" = [[x,y,k],…] meio tile na diagonal (k: 2 ◣, 3 ◢, 4 ◤, 5 ◥, a metade cheia); \"boxes\" = [[x,y,w,h],…] em " +
            "pixels do mundo (casas, cercas, pedras). Para bloquear ou liberar tiles, edite add/remove desse arquivo (se não existir, " +
            "crie com version 1, layer, solidChars \"^~_\", tileWidth/tileHeight, width/height do mapa); não pinte a camada " +
            "\"colisao\" nem gere versão só por colisão. \"[colisão: …]\" no pedido são os tiles que o usuário marcou para isso. Responda com o tamanho " +
            "do mapa (tiles e px), camadas, arquivos exportados e o que mudou."),
        new(AssetKind.Tile, "Tiles", "tile", "Novo tileset", "Tiles", false,
            "Estúdio de tile: redesenha um tile de um mapa (aberto pelo botão direito no mapa).",
            "TIPO DESTA CONVERSA: ESTÚDIO DE TILE. Você redesenha UM tile de um mapa do jogo. assets/tile-original.png é o " +
            "tile atual, no tamanho exato; assets/contexto.png são as células em volta (o tile no centro) para as bordas " +
            "encaixarem nos vizinhos. O app já criou sprites/tile.sprite.json com o tile atual (pixels em texto, animação " +
            "\"tiles\" de 1 quadro) e renderizou como v1. Fluxo: (1) leia sprites/tile.sprite.json e assets/contexto-8x.png; " +
            "(2) edite os pixels de sprites/tile.sprite.json aplicando o que o usuário pediu (mantenha \"size\", 1 quadro, " +
            "export scale 1 e padding 0, os mesmos pixels onde o pedido não mexe); se o arquivo não existir, crie com " +
            "`node tools/sprite.mjs inspect assets/tile-original.png --to sprites/tile.sprite.json`; (3) `node tools/sprite.mjs render sprites/tile.sprite.json` e confira a preview ao lado de " +
            "assets/contexto.png. Mantenha o tamanho exato, a paleta do jogo e a continuidade com os vizinhos (o desenho deve " +
            "seguir pelas bordas sem emenda). Nada animado, 1 tile por versão. Não mexa em arquivos de outras conversas: o " +
            "usuário leva a versão para o mapa pelo botão “Aplicar no mapa”."),
        new(AssetKind.Animation, "Animação", "animação", "Nova animação", "Animations", true,
            "Animações de um sprite já criado (andar, pular, atacar…).",
            "TIPO DESTA CONVERSA: ANIMAÇÃO DE UM SPRITE EXISTENTE. O arquivo-fonte em sprites/ já traz o sprite base aprovado " +
            "como a animação \"idle\" (quadro idle/0) e assets/base.png é a imagem dele. NUNCA mude o design do sprite base " +
            "(cores, proporções, silhueta, detalhes): as animações devem parecer o mesmo personagem se movendo. Construa " +
            "cada quadro a partir de \"base\": \"idle/0\" com patch/shift/layers sempre que possível; mantenha o mesmo " +
            "\"size\" (só aumente se a animação realmente sair do quadro, mantendo o personagem na mesma posição). " +
            "Mantenha a animação idle e acrescente as que o usuário pedir, uma linha da folha por animação."),
        new(AssetKind.Dev, "Desenvolvimento", "conversa", "Nova conversa", "", true,
            "Programe o jogo com o Claude: mecânicas, sistemas, correções.",
            "TIPO DESTA CONVERSA: DESENVOLVIMENTO DO JOGO. Ignore o que foi dito sobre sprites e workspace: aqui você é o " +
            "programador do jogo e o diretório atual é o repositório do jogo (siga o CLAUDE.md dele, se existir). O usuário " +
            "pede mecânicas, sistemas, telas, correções e ajustes; você implementa no código de verdade. Antes de mudar, leia " +
            "o código envolvido e siga a arquitetura, os nomes e o estilo que já existem; mudanças pequenas e focadas. Depois " +
            "de cada mudança rode `dotnet build` no projeto executável e corrija até compilar sem erros. NÃO rode `dotnet run` " +
            "nem abra o jogo (trava a conversa): o usuário testa pelo botão “Abrir/Reabrir jogo” do app. Não faça git commit, " +
            "push, reset, stash nem checkout, a menos que o usuário peça. Os assets (sprites, mapas, mapa assado) chegam em " +
            "Content/ pelo Tecelume; use-os pelo caminho que o jogo já usa, sem mexer nos arquivos gerados. Se faltar arte, " +
            "diga qual asset criar na seção Assets. Anexos do usuário ficam fora do repositório, no caminho absoluto citado. " +
            "Responda em português, curto: o que mudou (arquivos), como testar no jogo e o que ficou pendente."),
        new(AssetKind.Sfx, "SFX", "efeito sonoro", "Novo SFX", "Sfx", false, "Efeitos sonoros (em breve).", ""),
        new(AssetKind.Music, "Música", "música", "Nova música", "Music", false, "Trilhas do jogo (em breve).", ""),
        new(AssetKind.Cutscene, "Cutscene", "cutscene", "Nova cutscene", "Cutscenes", false, "Cenas animadas (em breve).", ""),
    ];

    public static AssetKindInfo Get(AssetKind kind) => All.First(k => k.Kind == kind);
}
