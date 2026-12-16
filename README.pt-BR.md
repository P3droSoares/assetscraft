<div align="center">

<img src="docs/images/banner.png" alt="Tecelume: gerador de sprites e sprite sheets em pixel art com IA para desenvolvedores de jogos" width="100%">

# Tecelume

**Crie sprites, sprite sheets e animações em pixel art para o seu jogo só descrevendo o que você quer.**
App desktop gratuito e de código aberto para Windows e Linux, com o [Claude Code](https://claude.com/claude-code) ou ChatGPT (Codex).

[![Última versão](https://img.shields.io/github/v/release/P3droSoares/assetscraft?label=download&color=e4f222&labelColor=08090a)](https://github.com/P3droSoares/assetscraft/releases/latest)
[![Licença: MIT](https://img.shields.io/github/license/P3droSoares/assetscraft?color=d0d6e0&labelColor=08090a)](LICENSE)
![Plataformas](https://img.shields.io/badge/plataforma-Windows%20%7C%20Linux-d0d6e0?labelColor=08090a)
![.NET 9](https://img.shields.io/badge/.NET-9-512bd4?labelColor=08090a)
![Avalonia UI](https://img.shields.io/badge/UI-Avalonia%2011-8b44ac?labelColor=08090a)

[**Download**](#-download) · [**Começar**](#-começando) · [**Recursos**](#-recursos) · [**Dúvidas**](#-dúvidas-frequentes) · [English](README.md)

</div>

---

## O que é o Tecelume?

O Tecelume é um **gerador de sprites com IA** para quem faz jogos indie. Você descreve um personagem, inimigo, item
ou tileset com suas palavras ("slime verde 16×16, paleta sweetie16") e o Claude desenha **pixel a pixel**. O
resultado anima ao lado do chat; você pede ajustes e manda o PNG direto para o projeto do jogo.

Ele foi feito pensando em **MonoGame**, mas o resultado é um **PNG (sprite sheet) + JSON no formato Aseprite**. Por
isso funciona também com **Godot, Unity, Phaser, LÖVE, Defold** e qualquer outra engine.

<div align="center">
<img src="docs/images/screenshot-animate.png" alt="Tecelume: chat com o Claude à esquerda e o sprite de um baú em pixel art animando à direita" width="100%">
</div>

## ✨ Recursos

- **Converse para criar a arte do jogo:** sprites, personagens, inimigos e itens em pixel art nítida.
- **Mapas de tiles em tamanho real:** o Claude monta os tiles e o mapa de uma vez e exporta no formato que o seu jogo já usa (texto em grade, Tiled `.tmx`, XML do `Tilemap` MonoGame, CSV). Veja o mapa inteiro, o tileset completo ou cada tile de perto; clique num tile ou selecione uma área para pedir ajustes só ali.
- **Um caminho reto por asset:** **Descrever → Refinar → Animar → Enviar ao jogo**, com o progresso no topo.
- **Animações a partir do sprite aprovado:** andar, pular, atacar, idle… O design fica fixo e o personagem continua o mesmo.
- **Cada ajuste é uma nova versão** (`v1`, `v2`, `v3`…). Nada se perde: compare as versões e escolha a melhor.
- **Segue o estilo do seu jogo:** o app pega uma amostra dos PNGs do projeto (atlas, tilesets) e o Claude acompanha a paleta, o contorno, o sombreamento e o tamanho.
- **Paleta fixa do jogo:** envie uma paleta (`.png` do Lospec, `.hex`, `.gpl`, `.pal`, `.txt`) nas configurações do projeto (⚙). Todo sprite, tile e animação passa a usar só essas cores; qualquer cor de fora é trocada pela mais próxima ao gerar.
- **Visualizador pixel-perfect:** zoom sem borrar, quadro a quadro, fundo xadrez para a transparência, grade de pixels e folha inteira.
- **Envio ao jogo com um clique, e com volta:** o PNG vai para `Content/Sprites` ou `Content/Animations` e o mapa (com seus arquivos) para a pasta de mapas do jogo, sempre com confirmação. **Remover do jogo** devolve o que estava lá antes.
- **Referências e materiais:** arraste imagens, sprites antigos, paletas e até vídeos (os quadros saem pelo FFmpeg embutido). Marque cada arquivo como "só inspiração" ou "usar no sprite".
- **Exportação pronta para engines:** folha PNG, JSON do Aseprite (quadros, tags e durações) e um GIF por animação.
- **Usa a sua assinatura do Claude:** sem chave de API e sem conta extra. Um medidor mostra os limites da sessão e da semana.

<div align="center">
<img src="docs/images/demo-chest-open.gif" alt="Animação em pixel art de um baú de tesouro abrindo, gerada no Tecelume" width="160">
<br><sub>“Abra o baú: ele balança duas vezes, a tampa sobe e o ouro brilha.” Gerado no AssetsCraft.</sub>
</div>

## 📥 Download

| Sistema | Download | Como abrir |
|---|---|---|
| **Windows 10/11** (x64) | [AssetsCraft-win-x64.zip](https://github.com/P3droSoares/assetscraft/releases/latest/download/AssetsCraft-win-x64.zip) | Descompacte e abra o `AssetsCraft.exe` |
| **Linux** (x64) | [AssetsCraft-linux-x64.tar.gz](https://github.com/P3droSoares/assetscraft/releases/latest/download/AssetsCraft-linux-x64.tar.gz) | `tar -xzf AssetsCraft-linux-x64.tar.gz && ./AssetsCraft/AssetsCraft` |

As versões são **completas**: não precisa instalar o .NET, e o FFmpeg já vem junto.
Todas as versões ficam na [página de Releases](https://github.com/P3droSoares/assetscraft/releases).

> **Windows SmartScreen:** o app ainda não tem assinatura digital. Se o Windows avisar, clique em **Mais informações → Executar assim mesmo**.

### O que você precisa ter

1. **Codex CLI ou Claude Code** instalado e conectado. Para usar o ChatGPT, rode `codex login` e confira com `codex login status`. Para o Claude, rode `claude`.
2. **[Node.js 18+](https://nodejs.org/pt)** para as ferramentas de criação de assets.
3. **Windows com Claude Code** também requer [Git for Windows](https://git-scm.com/download/win).

No seletor ao lado de **Anexar**, escolha **ChatGPT (Codex)**. O Tecelume detecta o comando `codex` e usa o modelo padrão configurado nele. A escolha fica salva por conversa. Os agentes compartilham os arquivos e a conversa: ao trocar, a próxima mensagem leva ao novo agente o que o outro fez, e ele continua o trabalho. O Codex usa `workspace-write`. O medidor de uso e a compactação manual são exclusivos do Claude.

## 🚀 Começando

1. **Abra o Tecelume** e clique em **Vincular projeto do jogo…**. Escolha a pasta do jogo (por exemplo, a do `.csproj` MonoGame).
2. Clique em **+ Novo asset → Sprite** (ou **Mapa**).
3. **Descreva:** *"Herói cavaleiro 32×32 em pixel art, pose parada olhando para a direita, contorno escuro de 1px"*. Aperte **Enter**.
4. **Refine:** *"deixe a armadura mais escura e a espada maior"*. Cada pedido cria uma nova versão.
5. Gostou? Clique em **Animar a vN →** e peça *"ciclo de caminhada, 6 quadros, 10 fps"*.
6. Clique em **Enviar ao jogo** e confirme. O PNG vai para a pasta `Content/` do seu projeto.

## 🧩 Como funciona

Não existe SDK oficial do Claude Code para C#. Por isso o Tecelume conversa direto com o CLI `claude`, do mesmo
jeito que os Agent SDKs oficiais: modo headless com JSON por stdin/stdout. Cada asset tem uma pasta de trabalho com
uma pequena ferramenta de pixel art (`tools/sprite.mjs`). O Claude escreve o sprite como pixel art em texto (ou SVG)
e renderiza a folha PNG, o JSON do Aseprite e os GIFs. Antes de responder, ele **olha uma prévia ampliada para
conferir o próprio desenho**.

<div align="center">
<img src="docs/images/screenshot-start.png" alt="Tela inicial do Tecelume: escolha entre criar um sprite ou tiles" width="80%">
</div>

Quer os detalhes (arquitetura, pipeline de sprites, configuração, pastas de dados)? Veja a
[documentação técnica](docs/TECHNICAL.pt-BR.md).

## 🛠️ Compilar o código

```bash
git clone https://github.com/P3droSoares/assetscraft.git
cd assetscraft
scripts/fetch-ffmpeg.sh linux-x64            # uma vez: FFmpeg embutido (opcional no desenvolvimento)
dotnet run --project src/AssetsCraft.Desktop # rodar em desenvolvimento

scripts/publish.sh                           # gera dist/linux-x64 e dist/win-x64 (self-contained)
```

Você precisa do **.NET 9 SDK** e do **Node.js/npm** (o npm instala a ferramenta de sprites que vai dentro do app).
No Windows, use `.\scripts\publish.ps1`.

**Tecnologias:** C# · .NET 9 · Avalonia UI 11 · CommunityToolkit.Mvvm · Node.js (pngjs, gifenc, resvg) · Claude Code CLI.

## ❓ Dúvidas frequentes

**É de graça?** Sim. O Tecelume é gratuito e de código aberto (MIT). O uso do Claude conta na sua própria assinatura.

**Preciso de chave de API da Anthropic?** Não. O app usa o login do Claude Code que já está no seu computador.

**Funciona com qual engine?** Com qualquer uma que carregue PNG. O "Enviar ao jogo" foi feito para a pasta `Content/` do MonoGame, e o JSON do Aseprite funciona no Godot, Unity, Phaser, LÖVE, Defold e outras.

**Ele mexe no código do meu jogo?** Não. Só copia PNGs para `Content/`, sempre com confirmação e com como desfazer. Nunca edita o `Content.mgcb` nem o código. O Claude vê só uma *cópia* das imagens do jogo, nunca a pasta do jogo.

**Dá para editar ou animar sprites que eu já tenho?** Sim. Anexe o PNG e marque **"usar no sprite"**.

**E no macOS?** Ainda não. O Avalonia suporta, então uma versão para macOS é possível. Ajuda é bem-vinda.

## 🤝 Contribuindo

Issues, ideias e pull requests são muito bem-vindos! Veja o [CONTRIBUTING.md](CONTRIBUTING.md).
Se o Tecelume ajudou no seu jogo, **deixe uma ⭐**. Isso ajuda outros devs a encontrarem o projeto.

## 📄 Licença

[MIT](LICENSE) © Pedro Cruz. O Tecelume é um projeto independente, sem vínculo com a Anthropic.
"Claude" e "Claude Code" são marcas da Anthropic.

<sub>Palavras-chave: gerador de sprites com IA, gerador de pixel art, criador de sprite sheet, assets para jogos,
arte de jogo com IA, gerador de tileset, animação de sprites, ferramentas MonoGame, desenvolvimento de jogos indie.</sub>
