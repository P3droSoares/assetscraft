# Mapa assado (chão desenhado pelo AssetsCraft)

O arquivo de mapa em texto (`maps/<nome>.txt`) diz **qual terreno** fica em cada célula; quem escolhe **o desenho**
(bordas de grama, pontas de montanha, variações) é o código do jogo. Quando o mapa do AssetsCraft usa regras ou arte
próprias, o jogo não consegue reproduzir o preview só com o `.txt`.

O **mapa assado** resolve isso: o AssetsCraft exporta o chão **já desenhado**, igual ao preview, em pedaços PNG, e o
jogo desenha esses pedaços no lugar de montar o chão tile a tile. Colisão, objetos (árvores, casas), regiões e textos
continuam vindo do `.txt`, e os objetos continuam sendo desenhados em pé pelo jogo (ordenados com o jogador).

## No AssetsCraft (o agente faz)

No `maps/<nome>.map.json`, junto com o export do `.txt`:

```json
{ "format": "baked", "dest": "maps/baked/capitulo1" }
```

Gera em `Content/maps/baked/capitulo1/`:

- `baked.json` — manifesto (`tileWidth`, `tileHeight`, `width`, `height` em tiles, `pixelWidth`, `pixelHeight`,
  `chunk`, `layers` assadas e a lista `chunks` com `file`, `x`, `y`, `width`, `height` em pixels);
- `0-0.png`, `1-0.png`, … — pedaços de até 1024×1024 px (`"chunk": 1024`; máx. 4096).

Camadas assadas: por padrão as visíveis, menos as que o jogo desenha em pé (nomes com obj/objeto/construção/casa/
árvore). Para escolher: `"layers": ["relevo", "chao"]`.

## No jogo (uma vez só)

Aplique pelo chat do projeto do jogo. Exemplo para o Petals-and-Pests (MonoGame).

### 1. Copiar os pedaços para a saída do build

`Petals-and-Pests.csproj` (os pedaços não passam pelo Content.mgcb):

```xml
<ItemGroup>
  <None Include="Content\maps\baked\**\*" CopyToOutputDirectory="PreserveNewest" />
</ItemGroup>
```

### 2. Saber de qual arquivo o mapa veio

`World/FarmMap.cs`:

```csharp
/// <summary>Pasta Content e caminho do arquivo de onde o mapa foi lido (null se não veio de arquivo).</summary>
public string ContentRoot { get; private set; }
public string SourcePath { get; private set; }
```

Em `FarmMap.Load(contentRoot, relativePath, …)`, antes de cada `return`, guarde os dois:

```csharp
var result = new FarmMap(...);            // o que já era retornado
result.ContentRoot = contentRoot;
result.SourcePath = relativePath;
return result;
```

### 3. Carregar e desenhar o chão assado

`Rendering/BakedGround.cs` (novo):

```csharp
using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace PetalsAndPests.Rendering;

/// <summary>
/// Chão já desenhado pelo AssetsCraft (Content/maps/baked/&lt;mapa&gt;/baked.json + pedaços PNG).
/// Quando existe, é desenhado no lugar dos tiles de chão.
/// </summary>
public sealed class BakedGround : IDisposable
{
    private readonly List<(Texture2D Texture, Rectangle Area)> _chunks = new();

    private BakedGround() { }

    /// <param name="mapPath">Caminho do mapa dentro de Content, ex.: "maps/capitulo1.txt".</param>
    public static BakedGround TryLoad(GraphicsDevice device, string contentRoot, string mapPath)
    {
        if (device == null || string.IsNullOrEmpty(mapPath)) return null;
        string dir = Path.Combine(AppContext.BaseDirectory, contentRoot ?? "Content",
            Path.GetDirectoryName(mapPath) ?? "", "baked", Path.GetFileNameWithoutExtension(mapPath));
        string manifest = Path.Combine(dir, "baked.json");
        if (!File.Exists(manifest)) return null;

        var baked = new BakedGround();
        using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(manifest));
        foreach (JsonElement c in doc.RootElement.GetProperty("chunks").EnumerateArray())
        {
            string file = Path.Combine(dir, c.GetProperty("file").GetString()!);
            var area = new Rectangle(c.GetProperty("x").GetInt32(), c.GetProperty("y").GetInt32(),
                c.GetProperty("width").GetInt32(), c.GetProperty("height").GetInt32());
            baked._chunks.Add((Texture2D.FromFile(device, file), area));
        }
        return baked;
    }

    /// <param name="visibleArea">Pixels do mundo visíveis.</param>
    public void Draw(SpriteBatch spriteBatch, Rectangle visibleArea)
    {
        foreach (var (texture, area) in _chunks)
            if (area.Intersects(visibleArea)) spriteBatch.Draw(texture, area, Color.White);
    }

    public void Dispose()
    {
        foreach (var (texture, _) in _chunks) texture.Dispose();
        _chunks.Clear();
    }
}
```

### 4. Usar no `MapRenderer`

`Rendering/MapRenderer.cs`:

```csharp
private readonly BakedGround _baked;      // chão assado do AssetsCraft (null = montar com os tiles)
private readonly bool[,] _changedGround;  // tiles que mudaram no jogo (terra arada...): desenhados por cima do assado
```

No construtor, depois de criar `_ground`:

```csharp
_baked = BakedGround.TryLoad(atlas.Texture.GraphicsDevice, map.ContentRoot, map.SourcePath);
_changedGround = new bool[grid.Columns, grid.Rows];
```

No `map.GroundChanged += tile => { … }`, acrescente:

```csharp
_changedGround[tile.X, tile.Y] = true;
```

Em `DrawGround`, desenhe o assado antes do laço e pule os tiles de chão que ele já cobre:

```csharp
bool useBaked = !diorama && _baked != null;
if (useBaked) _baked.Draw(spriteBatch, visibleArea);

for (int y = y0; y <= y1; y++)
{
    for (int x = x0; x <= x1; x++)
    {
        var at = new Vector2(x * grid.TileWidth, y * grid.TileHeight);
        if (!grid.Contains(new Point(x, y))) { /* igual a antes: borda de fora */ continue; }

        if (!useBaked || _changedGround[x, y])
            ground[x, y].Draw(spriteBatch, at, Color.White);

        // brilho da água, decalques e objetos deitados: igual a antes
        …
    }
}
```

A câmera diorama continua usando os tiles do jogo (o assado é a vista de cima).

## Teste

1. No AssetsCraft: gere uma versão com o export `baked` e use **Enviar ao jogo** (ou **Reabrir jogo**, que oferece enviar
   a versão nova).
2. **Reabrir jogo**: o build copia `Content/maps/baked/<mapa>/` para a saída e o jogo desenha o chão do preview.
3. Para voltar ao chão montado pelo jogo: **Remover do jogo** (apaga os pedaços) ou apague a pasta `maps/baked/<mapa>`.
