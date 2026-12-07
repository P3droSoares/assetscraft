# Changelog

All notable changes to AssetsCraft are documented here. The format follows
[Keep a Changelog](https://keepachangelog.com/en/1.1.0/) and the project uses [Semantic Versioning](https://semver.org/).

## [Unreleased]

### Added
- **Baked maps** (`"format": "baked"` in `map.mjs` exports): the ground drawn exactly as in the preview, cut in PNG
  chunks plus `baked.json`, so the game can draw it instead of autotiling — the map looks the same in the game even
  when it uses rules or art the game code doesn't have. Integration guide for MonoGame games in `docs/mapa-assado.md`.
- **Desenvolvimento tab = the agent**: the code conversation's chat fills the middle (conversations on the left, build output and error list below); code conversations open there.
- **Git like Visual Studio 2026**: "Alterações do Git" window (branch menu, Buscar/Pull/Push/Sincronizar, message, Confirmar Tudo split button, Alterar, staged/unstaged trees, stage/unstage/undo), "Repositório Git" tab (branches, incoming/outgoing, local history with graph, commit details), side-by-side/inline diff tabs, VS-style git group in the status bar. The right pane groups Arquivos and Alterações do Git as bottom tabs.
- **Document tabs** (Visual Studio style): assets, tools and files open as closable tabs (middle click, Ctrl+W, Ctrl+Tab, context menu).
- **Map painter tab** (Pintar): big canvas, tools, terrain/tile palette and layer management (view on/off, solo, paint target, new, rename, reorder, delete, hide in render — each writes map.json and renders a new version).
- **Map tools in the map section itself** (no separate paint/collision tab): above the map, a view switch Normal / Colisão / Relevo and grouped tools — Selecionar (V), Pincel (B), Retângulo (R), Balde (F), Borracha (E), Conta-gotas (I), Pincel de colisão (bloquear/liberar/restaurar), Caixa de colisão (C) and Pincel de relevo — with the options of the tool right under them (layer, terrain/tile, brush size and swatches; relief levels; collision mode, box nudges, save/discard), pending paint with Aplicar → nova versão, and layer management in the Camadas menu. The Relevo view tints each relief level over the map (blue low → red/brown/snow high) with contour lines where levels meet; the relief brush paints the map's relief layer and the rules redraw slopes and cliffs on Aplicar. Same tools in the Ampliar window.
- **One collision, painted or asked for**: the Colisão view has its own tools — Bloquear (B), Liberar (L), Diagonal (D — half a tile cut on the diagonal, pick the solid corner ◣ ◢ ◤ ◥; saved as `slopes` [x,y,k] in the collision file, which the game now reads) and Caixa (C), with labels — and a selected area gets "Bloquear área", "Liberar área" and "Pedir ao assistente…" (quotes `[colisão: …]`). Walls are drawn the same whatever made them (the map, the brush or the assistant); no more "à mão" colors, Restaurar, Salvar/Descartar or Corrigir. The collision is one file, `maps/<map>.collision.json` in the conversation: the brush saves it by itself a moment after each stroke and mirrors it to the game, the assistant is told to edit the same file (add/remove/boxes) instead of painting the generated `colisao` layer, and its edits reach the game at the end of its turn. Stale entries are fixed quietly on load. Each view shows only its tools (terrain brushes in Normal, relief brush in Relevo) and the generated collision layer is no longer offered as a paint layer.
- **Collision file stays in line with the map**: sending a map to the game re-reads its `<map>.collision.json` and fixes what went stale (a wall char ^ ~ _ missing from the ground rule, hand blocks/frees the map now does by itself, cells and boxes outside the map, a layer that no longer exists, an old size), saving it and noting it in the chat. The collision panel shows when the file is out of date with a "Corrigir" button, and "Apagar edições à mão" deletes the file plus the stale copies in the game's `bin/` (the build never deletes them), so only the map decides.
- **New name: Tecelume** ("tecer" + "lume", weaving with light) with a new icon: warm and cool threads woven over-under on a midnight squircle, a spark of light at the center crossing. Window title, About, status bar, dialogs, README and the prompts use the new name; the executable, code namespaces, settings section and data folder (`~/.local/share/AssetsCraft`) keep the old id so existing projects keep working.
- **Apple-style interface, light and dark**: every control redone in the macOS / Apple.com language, not just recolored. Light ("white gallery") and dark ("midnight gallery") themes with dark by default, live switching in Exibir › Aparência (Claro / Escuro / Automático, Ctrl+Shift+L, or the half-moon toolbar button), remembered in `ui.json`.
  - Unified toolbar on the window chrome with icon buttons grouped in capsules and new SF Symbols-style icons (1.5px rounded strokes); blue "Abrir jogo" run capsule; Assets / Desenvolvimento as a segmented control.
  - Grey push buttons (radius 7), blue default/primary actions, blue text links, outline capsules; fields with a soft blue focus ring; pill search fields with a magnifier.
  - Safari-like document tabs, segmented tool-window tabs, 30px pane headers, menus and pickers with blue highlight and white text, grey source-list selection, capsule chips and badges.
  - All colors are theme tokens (`DynamicResource`); pane headers, markdown runs and canvas checkerboards follow the theme.
- **Biblioteca do jogo** replaces the Assets list: the linked game's Content by type (Mapas, Sprites — one per atlas region with its thumbnail, grouped by name —, Imagens e tilesets, Músicas, Efeitos sonoros, Fontes, Diálogos, Dados), with type chips, filter and rescan. Each item lists the AssetsCraft conversations that made or edit it (sent files, map exports, sprite edits); conversations tied to nothing go under "Rascunhos". Click opens the editor: map → its map conversation (or a new one that imports it), sprite → a conversation seeded with the atlas region as v1 in the pixel editor, text/data/dialogue → editor, audio → system player. "Levar a vN ao jogo" of a game sprite opens a Desenvolvimento conversation that updates the game's art code and rebuilds the atlas.
- Map views show who gets WASD: lime frame + "WASD move a câmera deste mapa" when the map has it, amber "digitando no campo de texto" when a text box has the keyboard, grey hint otherwise.
- Collision editor reads the map's generated collision layer (`<map>.colisao.csv`, the ravine walls: 1 full, 2-5 diagonal half blocks) and draws it; walls get an outline, diagonals a triangle, and the map darkens while editing so they stand out. The game's FarmMap now reads the same CSV (full cells in IsWall, diagonals as 4-step stairs in CollectSolids), which is why ravines did not collide before.
- Collision mode no longer sticks: only the painter tab edits collision (the project's map view just shows it), and Esc leaves collision mode.
- **Collision editor** (Mapa › Editor de colisão, "Colisão…" under the map, or the Pintura | Colisão switch of the painter tab): shows the game's walls over the map (ground rule ^ ~ _ in red, cells blocked by hand, cells freed by hand, pixel boxes) and edits them with Bloquear/Liberar/Restaurar brushes and drag-to-create boxes (select, nudge, resize, delete, undo). "Salvar no jogo" writes Content/maps/<map>.collision.json; the game's FarmMap reads it on load (tile overrides in IsWall, boxes in CollectSolids).
- **Layers**: eye toggles, top layer first, a "Colisão" row on top; the map view's row of checkboxes became a "Camadas ▾" flyout plus a "Colisão" toggle.
- **Pixel editor tab** for sprites/tiles: pencil, eraser, fill, picker, line, rectangle, selection (move, copy/paste, flip, rotate, shift), undo/redo, game palette; saves as a new version and tells Claude. Opens from "Editar pixels", Ctrl+E, menus, a new sprite and the tile studio.
- **Development tools tab**: changes with diff, build output with clickable errors, commit / commit e push, fetch/pull/push, branch switch, history and code conversations. Opens when choosing Desenvolvimento, from menus, toolbar and status bar.
- **Arquivos pane** (right, Solution Explorer style): project or conversation files, git markers, filter, new/rename/delete, attach to chat; text files open in an editor tab, images in a viewer tab.
- **Status bar**: branch, ahead/behind, changes, commit/push/pull/fetch menu, game and Claude state, version, and the Claude usage meters (session, week) next to the git group.
- **No left Explorador**: the game's name sits beside the menu like the Visual Studio solution box (click to switch, link, settings, palette); the asset list moved to an "Assets" tab of the right tool window (Ctrl+B).
- **Docked panes** (Visual Studio style) instead of floating cards: Explorador, Chat, Mapa/Versões/Repositório are flush tool windows with a title bar; drag one to any edge (preview shows where it lands) or out of the window to float it, double click to float/dock, resize with splitters, hide and restore from Exibir. Layout saved per kind in `layout.json`. The asset header became a document tab.
- **Menu bar and toolbar** (Visual Studio style): Arquivo, Editar, Exibir, Git, Projeto, Depurar, Claude, Mapa, Ferramentas, Ajuda; icon toolbar with run/stop game, integrate, send, stop Claude, terminal, editor, git diff, section switch and list search; keyboard shortcuts (F5, Shift+F5, Ctrl+N, Ctrl+K, Ctrl+B, F11, F1…).
- **Desenvolvimento** section in the sidebar (next to Assets): conversations where Claude programs the game itself —
  it works in the game repository (its CLAUDE.md applies), edits code, builds with `dotnet build`, never runs the game
  nor commits. The side panel shows the repo, *Abrir/Reabrir jogo* and the files changed since the last commit.
- **Pintar** on the map (side panel and big window), like Tiled: pencil, rectangle, bucket, eraser, eyedropper (right
  click), brush size, undo. *Terreno* paints the layer's char (what the game's map file stores; borders resolve on
  render), *Tile exato* puts one specific tile on a cell. Pending cells show on the map; *Aplicar* writes them into the
  map source (`paint` op, `cellTiles`) and renders a new version without Claude. Claude is told about it next message.
- **Estúdio de tile**: right click on a map cell → *Editar só este tile* or *Editar todos os iguais* opens a new
  conversation with the tile and its surroundings; *Aplicar no mapa* takes the chosen version back (a new tile on that
  cell, or `tileArt` replacing the tile everywhere) and renders the map.
- **Integrar mapa assado** in the sidebar (separate from Abrir jogo): one-time change in the game's code, made by a
  headless Claude Code run inside the game repo following the embedded `docs/mapa-assado.md`, then checked with a
  `dotnet build`. Shows "Mapa assado integrado ✓" once the game copies `maps/baked` and reads `baked.json`.
- **Abrir jogo / Reabrir jogo** in the sidebar: builds the linked game (`dotnet build` of its Exe/WinExe project) and
  opens it; an open instance (started here or elsewhere) is closed and reopened after a good build. Build errors and the
  game's output are shown in a log.
- **Zipped folders as references**: attach or drop a `.zip` and the app extracts it into `references/<name>/` (or
  `assets/` as material), with limits against zip bombs and paths that escape the folder; Claude gets the folder and an
  index of its files.
- **Maps** replace the Tiles mode: one conversation builds the tileset and the whole map in real size, and exports it
  in the game's own map format. New `tools/map.mjs` (legend of chars → tiles with variants and 4-neighbour autotile,
  layers, drawing ops: rect, line/path, circle/ellipse, stamp, scatter, noise, flood, replace, border, copy) and
  exports: text grid with `[sections]`, CSV, MonoGame `Tilemap` XML, Tiled `.tmx`/`.tsx`, tileset PNG, map PNG or a free
  template. Claude gets a copy of the game's existing map files (`references/game-maps/`) to match their format.
- Map viewer with tabs **Mapa** (pan, wheel zoom, grid, layers on/off, highlight of every cell using a tile, click a tile
  or Shift/right-drag an area and quote it in the request), **Tileset** (every tile together, unused ones dimmed) and
  **Tile** (one tile up close plus a 3×3 seam check), and a large map window.
- Sending a map copies every exported file to its destination under `Content/` (with confirmation); **Remover do jogo**
  undoes all of them, restoring replaced files.

### Changed
- New tilesets are made as maps. Existing Tiles conversations still open.

## [0.2.0] - 2026-11-06

### Added
- **Game palette** in the new project settings (⚙): upload a palette (image, `.hex`, `.gpl`, `.pal`, `.txt`, `.json`) and
  every sprite, tile and animation of that game uses only its colors. Claude is instructed to use `"palette": "game"`,
  and `sprite.mjs render` snaps any other color to the nearest palette color, reporting what it changed.

## [0.1.0] - 2026-11-05

First public release.

### Added
- Chat with Claude Code to create pixel art **sprites** and **tilesets**, with a new version (`-v1`, `-v2`…) for every tweak.
- Linear flow per asset: **Describe → Refine → Animate → Ship to game**, with a clickable stepper.
- **Animations** made from an approved sprite version, which stays fixed as the base.
- **Game style matching:** a sample of the linked game's PNGs (atlases with their `.xml`/`.json`, tilesets) is analysed before drawing.
- Pixel-perfect viewer: integer zoom, frame by frame, backgrounds, pixel grid, full sheet, large preview window.
- **Ship to game** (always confirmed) into the MonoGame `Content/` folder, found through `Content.mgcb`, and **Remove from game**, which restores the file it replaced.
- Attachments marked as *inspiration* or *material to use in the sprite*; video references through the bundled FFmpeg.
- Export: PNG sheet + Aseprite JSON + one GIF per animation.
- Claude usage meter (5h session and weekly limits) and a model picker per conversation.
- Self-contained builds for Windows x64 and Linux x64.

[Unreleased]: https://github.com/P3droSoares/assetscraft/compare/v0.2.0...HEAD
[0.2.0]: https://github.com/P3droSoares/assetscraft/releases/tag/v0.2.0
[0.1.0]: https://github.com/P3droSoares/assetscraft/releases/tag/v0.1.0
