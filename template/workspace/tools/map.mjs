#!/usr/bin/env node
// AssetsCraft map tool — builds a tile map (tileset + layers) from a JSON source and exports it in the game's format.
//
//   node tools/map.mjs render maps/<nome>.map.json
//        → nova versão: out/<nome>-vN.png (mapa inteiro, tamanho real) + out/<nome>-vN.json (metadados)
//          + out/map/<nome>-vN-tileset.png + out/map/<nome>-vN-layer-<camada>.png
//          + out/export/<nome>-vN/<arquivos do jogo> + out/.preview/<nome>-vN.png (para conferir)
//   node tools/map.mjs tiles maps/<nome>.map.json | sprites/<x>.sprite.json
//        → out/.preview/<nome>-tileset.png: só o tileset, ampliado, com o número de cada tile
//   node tools/map.mjs look out/<nome>-vN.png --area x,y,w,h [--zoom N]
//        → out/.preview/<nome>-vN-area.png: um pedaço do mapa (em tiles) ampliado, com grade
//   node tools/map.mjs import references/game-maps/<arquivo> [--to maps/<nome>.map.json] [--tileset <png|xml>]
//        → lê um mapa que já existe no jogo (.tmx, Tilemap .xml, CSV ou texto em grade) e escreve o .map.json
//          equivalente, para renderizar o mapa do jogo como ele é
//
// Versions are never overwritten: every render writes the next -vN. The app lists out/<nome>-vN.png.
import * as fs from "node:fs/promises";
import * as fss from "node:fs";
import * as path from "node:path";
import { createHash } from "node:crypto";
import vm from "node:vm";
import {
  SpriteBuild, blank, over, crop, scaleNearest, readPng, writePng, previewImage, autoZoom, snapToGamePalette, parseArgs,
} from "./sprite.mjs";

// ---------------------------------------------------------------- small helpers
const rel = (p) => path.relative(process.cwd(), p).replace(/\\/g, "/");
const slug = (s) => String(s).toLowerCase().normalize("NFD").replace(/[̀-ͯ]/g, "")
  .replace(/[^a-z0-9]+/g, "-").replace(/^-|-$/g, "");

function workspaceFile(p, baseDir) {
  for (const f of [path.resolve(p), path.resolve(baseDir, p)]) if (fss.existsSync(f)) return f;
  throw new Error(`Arquivo não encontrado: ${p}`);
}

/** Deterministic per-cell random in [0, 1): the same seed gives the same map whatever the order of the ops. */
function hash01(...parts) {
  let h = 2166136261 >>> 0;
  for (const p of parts) {
    const s = String(p);
    for (let i = 0; i < s.length; i++) { h ^= s.charCodeAt(i); h = Math.imul(h, 16777619) >>> 0; }
    h ^= 0x9e3779b9; h = Math.imul(h ^ (h >>> 15), 2246822519) >>> 0;
  }
  h ^= h >>> 13; h = Math.imul(h, 3266489917) >>> 0; h = (h ^ (h >>> 16)) >>> 0;
  return h / 4294967296;
}

/** Smooth value noise (0..1) for organic blobs: forests, lakes, patches of flowers. */
function valueNoise(seed, x, y, scale) {
  const fx = x / scale, fy = y / scale;
  const x0 = Math.floor(fx), y0 = Math.floor(fy);
  const tx = fx - x0, ty = fy - y0;
  const sx = tx * tx * (3 - 2 * tx), sy = ty * ty * (3 - 2 * ty);
  const v = (i, j) => hash01(seed, "n", i, j);
  const a = v(x0, y0) + (v(x0 + 1, y0) - v(x0, y0)) * sx;
  const b = v(x0, y0 + 1) + (v(x0 + 1, y0 + 1) - v(x0, y0 + 1)) * sx;
  return a + (b - a) * sy;
}

function fractalNoise(seed, x, y, scale) {
  let sum = 0, amp = 1, norm = 0;
  for (let o = 0; o < 3; o++) {
    sum += valueNoise(`${seed}:${o}`, x, y, scale / 2 ** o) * amp;
    norm += amp; amp /= 2;
  }
  return sum / norm;
}

// ---------------------------------------------------------------- 3x5 digits (tile numbers in the tileset preview)
const DIGITS = ["111101101101111", "010110010010111", "111001111100111", "111001111001111", "101101111001001",
  "111100111001111", "111100111101111", "111001001001001", "111101111101111", "111101111001111"];

function drawNumber(img, n, x, y, scale) {
  const s = String(n);
  const w = s.length * 4 * scale + scale, h = 7 * scale;
  for (let yy = 0; yy < h; yy++) for (let xx = 0; xx < w; xx++) {
    const i = ((y + yy) * img.w + (x + xx)) * 4;
    if (x + xx >= img.w || y + yy >= img.h) continue;
    img.data[i] = 0; img.data[i + 1] = 0; img.data[i + 2] = 0; img.data[i + 3] = 255;
  }
  [...s].forEach((d, k) => {
    const bits = DIGITS[+d];
    for (let r = 0; r < 5; r++) for (let c = 0; c < 3; c++) {
      if (bits[r * 3 + c] !== "1") continue;
      for (let yy = 0; yy < scale; yy++) for (let xx = 0; xx < scale; xx++) {
        const px = x + scale + (k * 4 + c) * scale + xx, py = y + scale + r * scale + yy;
        if (px >= img.w || py >= img.h) continue;
        const i = (py * img.w + px) * 4;
        img.data[i] = 255; img.data[i + 1] = 236; img.data[i + 2] = 39; img.data[i + 3] = 255;
      }
    }
  });
}

// ---------------------------------------------------------------- finding the game's images
/** Every file under references/ and assets/ (the copies of the game's files live there). */
function workspaceFiles() {
  const out = [];
  const walk = (dir) => {
    let entries;
    try { entries = fss.readdirSync(dir, { withFileTypes: true }); } catch { return; }
    for (const e of entries) {
      const full = path.join(dir, e.name);
      if (e.isDirectory()) walk(full);
      else out.push(full);
    }
  };
  walk(path.resolve("references"));
  walk(path.resolve("assets"));
  return out;
}

/**
 * An image named by a map file of the game ("../images/farm-tileset-atlas.png", "images/atlases/game-atlas"): the
 * path itself if it exists, otherwise the copy whose name ends with the same base name (copies are flattened:
 * "Petals_Content_images_atlases_game-atlas.png").
 */
function findImage(ref, baseDir) {
  for (const f of [path.resolve(ref), path.resolve(baseDir, ref), path.resolve(baseDir, ref + ".png")]) if (fss.existsSync(f) && fss.statSync(f).isFile()) return f;
  const base = path.basename(String(ref).replace(/\\/g, "/")).replace(/\.png$/i, "").toLowerCase();
  const hits = workspaceFiles().filter((f) => {
    const n = path.basename(f).toLowerCase();
    return n.endsWith(".png") && (n === base + ".png" || n.endsWith("_" + base + ".png") || n.endsWith("-" + base + ".png"));
  });
  if (hits.length) return hits.sort((a, b) => a.length - b.length)[0];
  throw new Error(`Imagem não encontrada: ${ref} (procurei em references/ e assets/ por "${base}.png").`);
}

/** MonoGame TextureAtlas XML: <Texture>path</Texture> + <Region name x y width height/>. */
function readAtlas(file) {
  const xml = fss.readFileSync(file, "utf8");
  const texture = /<Texture>([^<]+)<\/Texture>/.exec(xml)?.[1]?.trim();
  const regions = [];
  const re = /<Region\b([^>]*)\/?>/g;
  let m;
  while ((m = re.exec(xml))) {
    const a = Object.fromEntries([...m[1].matchAll(/(\w+)="([^"]*)"/g)].map((x) => [x[1], x[2]]));
    if (a.name === undefined) continue;
    regions.push({ name: a.name, x: +a.x, y: +a.y, w: +(a.width ?? a.w), h: +(a.height ?? a.h) });
  }
  if (!regions.length) throw new Error(`${file}: nenhum <Region> (esperado um TextureAtlas do MonoGame).`);
  return { texture, regions };
}

// ---------------------------------------------------------------- tileset
/**
 * Loads every tile of the map, in order. A tileset entry is either a sprite source (every frame of every animation,
 * in order) or an image cut into a grid. Several entries can be listed: their indices continue.
 */
async function loadTiles(spec, baseDir) {
  const entries = Array.isArray(spec) ? spec : [spec];
  if (!spec || entries.length === 0) throw new Error('O mapa precisa de "tileset": { "sprite": "sprites/x.sprite.json" }, { "image": "...", "tileSize": [16, 16] } ou { "atlas": "....xml" }.');
  const tiles = [];
  const names = {};
  const spriteRegions = new Map(); // atlas regions of any size, drawn as sprites by name
  let tw = 0, th = 0, columns = 0;
  for (const [n, e] of entries.entries()) {
    let list, w, h, cols;
    if (e.atlas) {
      // every region of the tile size becomes a tile (named after the region); all regions can be used as sprites
      const file = workspaceFile(e.atlas, baseDir);
      const atlas = readAtlas(file);
      const img = readPng(e.image ? findImage(e.image, baseDir) : findImage(atlas.texture ?? path.basename(file, ".xml"), path.dirname(file)));
      const size = e.tileSize ?? [16, 16];
      [w, h] = Array.isArray(size) ? size : [size, size];
      const only = e.prefix ? [].concat(e.prefix) : null;
      list = [];
      for (const r of atlas.regions) {
        spriteRegions.set(r.name, { img, r });
        if (r.w !== w || r.h !== h || (only && !only.some((p) => r.name.startsWith(p)))) continue;
        names[r.name] = tiles.length + list.length;
        list.push(crop(img, r.x, r.y, r.w, r.h));
      }
      if (!list.length) throw new Error(`tileset ${n}: o atlas não tem regiões ${w}x${h}${only ? ` começando com ${only.join(", ")}` : ""}.`);
      cols = 32;
    } else if (e.sprite) {
      const file = workspaceFile(e.sprite, baseDir);
      const src = JSON.parse(await fs.readFile(file, "utf8"));
      const b = new SpriteBuild(src, file);
      const anims = await b.build();
      list = anims.flatMap((a) => a.frames.map((f) => f.img));
      [w, h] = [b.w, b.h];
      cols = src.export?.columns ?? 8;
    } else if (e.image) {
      const img = readPng(findImage(e.image, baseDir));
      const size = e.tileSize ?? [16, 16];
      [w, h] = Array.isArray(size) ? size : [size, size];
      const [rx, ry, rw, rh] = e.region ?? [0, 0, img.w, img.h];
      const margin = e.margin ?? 0, spacing = e.spacing ?? 0;
      cols = Math.floor((rw - 2 * margin + spacing) / (w + spacing));
      const rows = Math.floor((rh - 2 * margin + spacing) / (h + spacing));
      if (cols < 1 || rows < 1) throw new Error(`tileset ${n}: a imagem ${e.image} é menor que um tile ${w}x${h}.`);
      list = [];
      for (let r = 0; r < rows; r++)
        for (let c = 0; c < cols; c++)
          list.push(crop(img, rx + margin + c * (w + spacing), ry + margin + r * (h + spacing), w, h));
      // "name": a one-tile image is that name; a bigger one gives name_0, name_1…
      if (e.name) list.forEach((_, k) => { names[list.length === 1 ? e.name : `${e.name}_${k}`] = tiles.length + k; });
    } else throw new Error(`tileset ${n}: use "sprite", "image" ou "atlas".`);
    if (tw && (w !== tw || h !== th)) throw new Error(`Todos os tilesets precisam do mesmo tamanho de tile (${tw}x${th}); o ${n} tem ${w}x${h}.`);
    tw = w; th = h;
    columns ||= cols;
    tiles.push(...list);
  }
  const spriteCache = new Map();
  const sprite = (name) => {
    if (spriteCache.has(name)) return spriteCache.get(name);
    let img = null;
    const s = spriteRegions.get(name);
    if (s) img = crop(s.img, s.r.x, s.r.y, s.r.w, s.r.h);
    else if (names[name] !== undefined) img = tiles[names[name]];
    spriteCache.set(name, img);
    return img;
  };
  return { tiles, tw, th, columns: Math.max(1, Math.min(columns, tiles.length)), names, sprite, spriteNames: [...spriteRegions.keys()] };
}

function tilesetImage(tiles, tw, th, columns) {
  const rows = Math.ceil(tiles.length / columns);
  const img = blank(columns * tw, rows * th);
  tiles.forEach((t, i) => over(img, t, (i % columns) * tw, Math.floor(i / columns) * th));
  return img;
}

/** Zoomed tileset with a grid and the index of every tile, for Claude to pick tiles by number. */
function tilesetPreview(tiles, tw, th, columns) {
  const sheet = tilesetImage(tiles, tw, th, columns);
  const zoom = Math.max(2, Math.min(8, autoZoom(sheet.w, sheet.h, 1024)));
  const out = previewImage(sheet, zoom, tw, th);
  const digit = zoom >= 4 ? 2 : 1;
  tiles.forEach((_, i) => drawNumber(out, i, (i % columns) * tw * zoom + 1, Math.floor(i / columns) * th * zoom + 1, digit));
  return { out, zoom };
}

// ---------------------------------------------------------------- legend
/**
 * legend: char → tile. Values: index (0), tile name ("grama"), list of variants picked at random per cell
 * (["flor1", "flor2"] or { "random": [...], "weights": [...] }), autotile ({ "auto": [16 tiles], "same": "~|" }:
 * tile chosen by which of the 4 neighbours N=1 E=2 S=4 W=8 are the same terrain) or null (empty cell).
 */
function compileLegend(raw, names, count, where) {
  const toIndex = (v, what) => {
    if (typeof v === "number" && Number.isInteger(v)) {
      if (v < 0 || v >= count) throw new Error(`${what}: tile ${v} não existe (o tileset tem ${count}, de 0 a ${count - 1}).`);
      return v;
    }
    if (typeof v === "string") {
      if (/^\d+$/.test(v)) return toIndex(+v, what);
      if (names[v] !== undefined) return toIndex(names[v], what);
    }
    throw new Error(`${what}: ${JSON.stringify(v)} não é um tile (use o número ou um nome de "names").`);
  };
  const out = new Map();
  for (const [ch, v] of Object.entries(raw ?? {})) {
    if ([...ch].length !== 1) throw new Error(`${where}: a chave "${ch}" da legenda deve ter 1 caractere.`);
    const what = `${where} "${ch}"`;
    if (v === null) out.set(ch, { kind: "empty" });
    else if (typeof v === "object" && !Array.isArray(v) && v.sprite) out.set(ch, { kind: "sprite", sprite: v });
    else if (Array.isArray(v)) out.set(ch, { kind: "random", tiles: v.map((x) => toIndex(x, what)), weights: null });
    else if (typeof v === "object" && v.random) {
      out.set(ch, { kind: "random", tiles: v.random.map((x) => toIndex(x, what)), weights: v.weights ?? null });
    } else if (typeof v === "object" && v.auto) {
      const auto = Array.isArray(v.auto) ? v.auto : Object.fromEntries(Object.entries(v.auto));
      const table = [];
      for (let m = 0; m < 16; m++) {
        const t = auto[m] ?? auto[String(m)] ?? v.default;
        table.push(t === undefined || t === null ? null : toIndex(t, `${what} auto[${m}]`));
      }
      out.set(ch, { kind: "auto", table, same: new Set([...(v.same ?? ch)]) });
    } else if (typeof v === "object" && v.tile !== undefined) out.set(ch, { kind: "tile", tile: toIndex(v.tile, what) });
    else out.set(ch, { kind: "tile", tile: toIndex(v, what) });
  }
  return out;
}

// ---------------------------------------------------------------- layers
const parseArea = (a, W, H) => {
  if (!a) return [0, 0, W, H];
  const [x, y, w, h] = a;
  return [x, y, w ?? W - x, h ?? H - y];
};

class Grid {
  constructor(w, h, fill) {
    this.w = w; this.h = h;
    this.cells = new Array(w * h).fill(fill);
  }
  inside(x, y) { return x >= 0 && y >= 0 && x < this.w && y < this.h; }
  get(x, y) { return this.inside(x, y) ? this.cells[y * this.w + x] : undefined; }
  set(x, y, ch, on) {
    if (!this.inside(x, y)) return;
    if (on && !on.has(this.cells[y * this.w + x])) return;
    this.cells[y * this.w + x] = ch;
  }
  rows() {
    const out = [];
    for (let y = 0; y < this.h; y++) out.push(this.cells.slice(y * this.w, (y + 1) * this.w).join(""));
    return out;
  }
}

function brush(grid, x, y, ch, width, on) {
  const r0 = -Math.floor((width - 1) / 2);
  for (let dy = 0; dy < width; dy++) for (let dx = 0; dx < width; dx++) grid.set(x + r0 + dx, y + r0 + dy, ch, on);
}

function line(grid, x0, y0, x1, y1, ch, width, on) {
  const dx = Math.abs(x1 - x0), dy = -Math.abs(y1 - y0), sx = x0 < x1 ? 1 : -1, sy = y0 < y1 ? 1 : -1;
  let err = dx + dy;
  for (;;) {
    brush(grid, x0, y0, ch, width, on);
    if (x0 === x1 && y0 === y1) break;
    const e2 = 2 * err;
    if (e2 >= dy) { err += dy; x0 += sx; }
    if (e2 <= dx) { err += dx; y0 += sy; }
  }
}

function applyOp(grid, op, ctx, where) {
  const on = op.on !== undefined ? new Set([...String(op.on)]) : null;
  const ch = op.tile ?? op.char;
  const need = () => {
    if (typeof ch !== "string" || [...ch].length !== 1) throw new Error(`${where}: "tile" deve ser 1 caractere da legenda.`);
    return ch;
  };
  const W = grid.w, H = grid.h;
  if (op.rect) {
    const [x, y, w, h] = op.rect, c = need();
    for (let yy = y; yy < y + h; yy++) for (let xx = x; xx < x + w; xx++) {
      const edge = xx === x || yy === y || xx === x + w - 1 || yy === y + h - 1;
      if (!op.outline || edge) grid.set(xx, yy, c, on);
    }
  } else if (op.line) {
    const [x0, y0, x1, y1] = op.line;
    line(grid, x0, y0, x1, y1, need(), op.width ?? 1, on);
  } else if (op.path) {
    const c = need();
    for (let i = 1; i < op.path.length; i++) line(grid, ...op.path[i - 1], ...op.path[i], c, op.width ?? 1, on);
  } else if (op.circle || op.ellipse) {
    const [cx, cy, rx, ry0] = op.circle ? [op.circle[0], op.circle[1], op.circle[2], op.circle[2]] : op.ellipse;
    const ry = ry0 ?? rx, c = need();
    for (let y = Math.floor(cy - ry); y <= Math.ceil(cy + ry); y++)
      for (let x = Math.floor(cx - rx); x <= Math.ceil(cx + rx); x++) {
        const d = ((x - cx) / (rx + 0.5)) ** 2 + ((y - cy) / (ry + 0.5)) ** 2;
        if (d <= 1 && (!op.outline || d > ((Math.max(rx, ry) - 1) / Math.max(rx, ry)) ** 2)) grid.set(x, y, c, on);
      }
  } else if (op.stamp) {
    const [x0, y0] = op.stamp;
    (op.rows ?? []).forEach((row, dy) => [...row].forEach((c, dx) => { if (c !== " ") grid.set(x0 + dx, y0 + dy, c, on); }));
  } else if (op.scatter) {
    const [x0, y0, w, h] = parseArea(op.in, W, H), density = op.density ?? 0.05;
    for (let y = y0; y < y0 + h; y++) for (let x = x0; x < x0 + w; x++)
      if (hash01(ctx.seed, ctx.layer, "s", ctx.opIndex, x, y) < density) grid.set(x, y, op.scatter, on);
  } else if (op.noise) {
    const [x0, y0, w, h] = parseArea(op.in, W, H), scale = op.scale ?? 6, threshold = op.threshold ?? 0.55;
    for (let y = y0; y < y0 + h; y++) for (let x = x0; x < x0 + w; x++)
      if (fractalNoise(`${ctx.seed}:${op.seed ?? ctx.opIndex}`, x, y, scale) >= threshold) grid.set(x, y, op.noise, on);
  } else if (op.flood) {
    const [sx, sy] = op.flood, c = need(), from = grid.get(sx, sy);
    if (from === undefined || from === c) return;
    const stack = [[sx, sy]];
    while (stack.length) {
      const [x, y] = stack.pop();
      if (grid.get(x, y) !== from) continue;
      grid.set(x, y, c);
      stack.push([x + 1, y], [x - 1, y], [x, y + 1], [x, y - 1]);
    }
  } else if (op.replace) {
    const [x0, y0, w, h] = parseArea(op.in, W, H);
    const from = new Set([...String(op.replace)]), c = need();
    for (let y = y0; y < y0 + h; y++) for (let x = x0; x < x0 + w; x++) if (from.has(grid.get(x, y))) grid.set(x, y, c);
  } else if (op.border) {
    const width = op.width ?? 1;
    for (let y = 0; y < H; y++) for (let x = 0; x < W; x++)
      if (x < width || y < width || x >= W - width || y >= H - width) grid.set(x, y, op.border, on);
  } else if (op.paint) {
    // { "paint": { "x,y": "c", … } } — cells painted by hand in the app (Pintar); always applied as written
    for (const [key, c] of Object.entries(op.paint)) {
      const [x, y] = key.split(",").map(Number);
      if (typeof c !== "string" || [...c].length !== 1) throw new Error(`${where}: "paint" ${key} deve ser 1 caractere.`);
      grid.set(x, y, c);
    }
  } else if (op.copy) {
    // { "copy": [x, y, w, h], "to": [x, y] } — repeat a part of this layer (houses, fences)
    const [x0, y0, w, h] = op.copy, [tx, ty] = op.to ?? [];
    if (tx === undefined) throw new Error(`${where}: "copy" precisa de "to": [x, y].`);
    const part = [];
    for (let y = 0; y < h; y++) for (let x = 0; x < w; x++) part.push(grid.get(x0 + x, y0 + y));
    for (let y = 0; y < h; y++) for (let x = 0; x < w; x++) if (part[y * w + x] !== undefined) grid.set(tx + x, ty + y, part[y * w + x], on);
  } else {
    throw new Error(`${where}: operação desconhecida (${Object.keys(op).join(", ")}). Use rect, line, path, circle, ellipse, stamp, scatter, noise, flood, replace, border, copy ou paint.`);
  }
}

function buildLayer(spec, i, W, H, seed) {
  const name = spec.name ?? `camada${i}`;
  const where = `camada "${name}"`;
  const fill = spec.fill ?? spec.empty ?? " ";
  const grid = new Grid(W, H, fill);
  if (spec.data) {
    // tile indices straight from a map of the game (import): rows of numbers or one flat list, -1 = empty
    const flat = Array.isArray(spec.data[0]) ? spec.data.flat() : spec.data;
    if (flat.length !== W * H) throw new Error(`${where}: "data" tem ${flat.length} células, o mapa tem ${W}x${H} = ${W * H}.`);
    flat.forEach((t, i) => { grid.cells[i] = t < 0 ? " " : "#"; });
    return { name, grid, empty: " ", visible: spec.visible !== false, rawData: flat, cellTiles: spec.cellTiles };
  }
  (spec.rows ?? []).forEach((row, y) => {
    const chars = [...String(row)];
    if (chars.length > W) throw new Error(`${where}, linha ${y}: ${chars.length} tiles não cabem na largura ${W}.`);
    if (y >= H) throw new Error(`${where}: ${spec.rows.length} linhas não cabem na altura ${H}.`);
    chars.forEach((c, x) => grid.set(x, y, c));
  });
  (spec.ops ?? []).forEach((op, k) => applyOp(grid, op, { seed, layer: name, opIndex: k }, `${where}, ops[${k}]`));
  return { name, grid, empty: spec.empty ?? (fill === " " ? " " : null), visible: spec.visible !== false, legend: spec.legend, script: spec.script,
    cellTiles: spec.cellTiles };
}

/** Turns what a legend entry or a rules script gave for a cell into tiles and sprites. */
function placeCell(out, x, y, value, ctx, where) {
  const list = Array.isArray(value) ? value : value === null || value === undefined ? [] : [value];
  for (const v of list) {
    if (v === null || v === undefined) continue;
    if (typeof v === "object" && v.sprite) {
      if (!ctx.sprite(v.sprite)) throw new Error(`${where} (${x},${y}): sprite "${v.sprite}" não existe no atlas.`);
      out.sprites.push({ name: v.sprite, x, y, anchor: v.anchor ?? "bottom-left", dx: v.dx ?? 0, dy: v.dy ?? 0, z: v.z ?? 0 });
      continue;
    }
    const ref = typeof v === "object" ? v.tile : v;
    const t = typeof ref === "number" ? ref : /^\d+$/.test(String(ref)) ? +ref : ctx.names[ref];
    if (t === undefined || t < 0 || t >= ctx.count) throw new Error(`${where} (${x},${y}): tile ${JSON.stringify(ref)} não existe.`);
    if (out.data[y * out.w + x] < 0) out.data[y * out.w + x] = t;
    else out.stacks.push({ x, y, t });
  }
}

/**
 * Rules written by Claude to reproduce how the game picks tiles (borders, corners, objects): a file with
 * `function cell(c) { … }`, run in an isolated context (no files, no network, no require) with a time limit.
 */
function runRules(layer, layers, ctx, out) {
  const file = workspaceFile(layer.script, ctx.baseDir);
  const code = fss.readFileSync(file, "utf8");
  const byName = Object.fromEntries(layers.map((l) => [l.name, l.grid]));
  const host = {
    W: layer.grid.w, H: layer.grid.h,
    get: (ln, x, y) => (byName[ln] ?? layer.grid).get(x, y),
    rand: (...p) => hash01(ctx.seed, layer.name, ...p),
    place: (x, y, v) => placeCell(out, x, y, v, ctx, `regras "${layer.script}"`),
    log: (...a) => console.log("    [regras]", ...a),
  };
  const sandbox = vm.createContext({ __host: host, Math, JSON, Number, String, Array, Object, Set, Map, console: { log: host.log } });
  const runner = `
${code}
;(function () {
  if (typeof cell !== "function") throw new Error("o arquivo de regras precisa de: function cell(c) { return ...; }");
  const h = __host, me = ${JSON.stringify(layer.name)};
  for (let y = 0; y < h.H; y++) for (let x = 0; x < h.W; x++) {
    const ch = h.get(me, x, y);
    const at = (dx, dy) => h.get(me, x + dx, y + dy);
    const has = (set, dx, dy) => { const v = at(dx, dy); return v === undefined ? !!set.outside : String(set.chars ?? set).includes(v); };
    const c = {
      x, y, ch, w: h.W, h: h.H, at,
      char: (layer, xx, yy) => h.get(layer, xx, yy),
      rand: (salt) => h.rand(x, y, salt ?? ""),
      // N=1 E=2 S=4 W=8 (mask) and N=1 NE=2 E=4 SE=8 S=16 SW=32 W=64 NW=128 (mask8): neighbours whose char is in the set
      mask: (set) => (has(set, 0, -1) ? 1 : 0) | (has(set, 1, 0) ? 2 : 0) | (has(set, 0, 1) ? 4 : 0) | (has(set, -1, 0) ? 8 : 0),
      mask8: (set) => (has(set, 0, -1) ? 1 : 0) | (has(set, 1, -1) ? 2 : 0) | (has(set, 1, 0) ? 4 : 0) | (has(set, 1, 1) ? 8 : 0) |
        (has(set, 0, 1) ? 16 : 0) | (has(set, -1, 1) ? 32 : 0) | (has(set, -1, 0) ? 64 : 0) | (has(set, -1, -1) ? 128 : 0),
    };
    h.place(x, y, cell(c));
  }
})();`;
  try {
    vm.runInContext(runner, sandbox, { filename: layer.script, timeout: 60000 });
  } catch (e) {
    throw new Error(`regras ${layer.script}: ${e?.message ?? e}`);
  }
}

/** chars → tile indices (-1 = empty) with the legend (variants, autotile, sprites) or the layer's rules script. */
function resolveLayer(layer, legend, ctx, layers) {
  const { grid } = layer;
  const out = { w: grid.w, data: new Int32Array(grid.w * grid.h).fill(-1), stacks: [], sprites: [] };
  if (layer.rawData) {
    layer.rawData.forEach((t, i) => {
      if (t >= ctx.count) throw new Error(`camada "${layer.name}": tile ${t} não existe (o tileset tem ${ctx.count}).`);
      out.data[i] = t;
    });
    return out;
  }
  if (layer.script) {
    runRules(layer, layers, ctx, out);
    return out;
  }
  const missing = new Map();
  const seed = ctx.seed;
  for (let y = 0; y < grid.h; y++) for (let x = 0; x < grid.w; x++) {
    const ch = grid.get(x, y);
    if (ch === " " || ch === layer.empty && !legend.has(ch)) continue;
    const e = legend.get(ch);
    if (!e) { missing.set(ch, (missing.get(ch) ?? 0) + 1); continue; }
    let t = -1;
    if (e.kind === "tile") t = e.tile;
    else if (e.kind === "sprite") { placeCell(out, x, y, e.sprite, ctx, `legenda "${ch}"`); continue; }
    else if (e.kind === "random") {
      const r = hash01(seed, layer.name, "v", x, y);
      if (e.weights) {
        const total = e.weights.reduce((a, b) => a + b, 0);
        let acc = 0;
        t = e.tiles[e.tiles.length - 1];
        for (let k = 0; k < e.tiles.length; k++) { acc += (e.weights[k] ?? 0) / total; if (r < acc) { t = e.tiles[k]; break; } }
      } else t = e.tiles[Math.floor(r * e.tiles.length)];
    } else if (e.kind === "auto") {
      const same = (xx, yy) => { const c = grid.get(xx, yy); return c === undefined ? true : e.same.has(c); };
      const mask = (same(x, y - 1) ? 1 : 0) | (same(x + 1, y) ? 2 : 0) | (same(x, y + 1) ? 4 : 0) | (same(x - 1, y) ? 8 : 0);
      t = e.table[mask] ?? e.table[15] ?? -1;
    }
    out.data[y * grid.w + x] = t;
  }
  if (missing.size)
    throw new Error(`camada "${layer.name}": caracteres sem tile na legenda: ` +
      [...missing].map(([c, n]) => `"${c}" (${n}x)`).join(", ") + '. Acrescente-os a "legend" (null = vazio).');
  return out;
}

/**
 * "cellTiles": { "x,y": tile } on a layer — the tile of single cells chosen by hand (app: Pintar with an exact tile, or
 * "Editar só este tile"), over whatever the legend/rules gave. Only the drawing changes: the char (and the .txt) stays.
 * null = empty cell. Tiles stacked on that cell by the rules are dropped, sprites stay.
 */
function applyCellTiles(layer, names, count, W, H) {
  if (!layer.cellTiles) return;
  for (const [key, ref] of Object.entries(layer.cellTiles)) {
    const [x, y] = key.split(",").map(Number);
    if (!(x >= 0 && y >= 0 && x < W && y < H)) continue;
    let t = -1;
    if (ref !== null) {
      t = typeof ref === "number" ? ref : /^\d+$/.test(String(ref)) ? +ref : names[ref];
      if (t === -1) { layer.res.data[y * W + x] = -1; continue; }   // -1 = cell emptied by hand
      if (t === undefined || t < 0 || t >= count) throw new Error(`camada "${layer.name}" cellTiles ${key}: tile ${JSON.stringify(ref)} não existe.`);
    }
    layer.res.data[y * W + x] = t;
    layer.res.stacks = layer.res.stacks.filter((s) => s.x !== x || s.y !== y);
  }
}

/**
 * "tileArt": { "tile": "assets/tiles/x.png" } — new art for a tile of the tileset (app: "Editar todos os iguais"):
 * every cell that uses it changes, in the preview and in the exported tile layers. The image is cut to one tile from its top-left.
 */
function applyTileArt(spec, tiles, names, tw, th, baseDir) {
  if (!spec) return;
  for (const [ref, file] of Object.entries(spec)) {
    const t = /^\d+$/.test(ref) ? +ref : names[ref];
    if (t === undefined || t < 0 || t >= tiles.length) throw new Error(`tileArt: tile ${JSON.stringify(ref)} não existe.`);
    const img = readPng(findImage(file, baseDir));
    if (img.w < tw || img.h < th) throw new Error(`tileArt ${ref}: ${file} tem ${img.w}x${img.h}, menor que o tile ${tw}x${th}.`);
    tiles[t] = crop(img, 0, 0, tw, th);
  }
}

function layerImage(res, W, H, tiles, tw, th, sprite) {
  const img = blank(W * tw, H * th);
  for (let y = 0; y < H; y++) for (let x = 0; x < W; x++) {
    const t = res.data[y * W + x];
    if (t >= 0) over(img, tiles[t], x * tw, y * th);
  }
  for (const s of res.stacks) over(img, tiles[s.t], s.x * tw, s.y * th);
  // sprites (trees, houses…) from back to front: by z, then by the row of their base, then left to right
  const sorted = [...res.sprites].sort((a, b) => a.z - b.z || a.y - b.y || a.x - b.x);
  for (const s of sorted) {
    const si = sprite(s.name);
    let px = s.x * tw, py = s.y * th;
    if (s.anchor === "bottom-left") py = (s.y + 1) * th - si.h;
    else if (s.anchor === "bottom") { px = s.x * tw + Math.round((tw - si.w) / 2); py = (s.y + 1) * th - si.h; }
    else if (s.anchor === "center") { px = s.x * tw + Math.round((tw - si.w) / 2); py = s.y * th + Math.round((th - si.h) / 2); }
    over(img, si, px + s.dx, py + s.dy);
  }
  return img;
}

// ---------------------------------------------------------------- exports (the game's own formats)
function layerByName(layers, name, where) {
  if (name === undefined) return layers[0];
  const l = layers.find((x) => x.name === name);
  if (!l) throw new Error(`${where}: camada "${name}" não existe (camadas: ${layers.map((x) => x.name).join(", ")}).`);
  return l;
}

function charRows(layer, emptyChar) {
  return layer.grid.rows().map((r) => (emptyChar === undefined ? r : r.replace(/ /g, emptyChar)));
}

function indexRows(layer, W, H, { offset = 0, empty = -1, sep = " ", pad = 0 }) {
  const rows = [];
  for (let y = 0; y < H; y++) {
    const row = [];
    for (let x = 0; x < W; x++) {
      const t = layer.data[y * W + x];
      const v = t < 0 ? empty : t + offset;
      row.push(pad ? String(v).padStart(pad, "0") : String(v));
    }
    rows.push(row.join(sep));
  }
  return rows;
}

const xmlEscape = (s) => String(s).replace(/&/g, "&amp;").replace(/</g, "&lt;").replace(/>/g, "&gt;").replace(/"/g, "&quot;");

/** Every export writes into out/export/<stem>/. Returns [{ file, name, dest, format }]. */
async function writeExports(src, ctx) {
  const { layers, W, H, tw, th, tilesetImg, tilesetFile, stem, exportDir } = ctx;
  const specs = Array.isArray(src.export) ? src.export : src.export ? [src.export] : [];
  const written = [];
  const put = async (name, content, spec, format) => {
    if (!name || /[\\/]/.test(name) || name.startsWith(".")) throw new Error(`export: "file" deve ser só o nome do arquivo (ex.: "vila.txt"), sem pastas: ${JSON.stringify(name)}. A pasta no jogo vai em "dest".`);
    const full = path.join(exportDir, name);
    await fs.mkdir(exportDir, { recursive: true });
    if (content instanceof Uint8Array || Buffer.isBuffer(content)) await fs.writeFile(full, content);
    else await fs.writeFile(full, content.endsWith("\n") ? content : content + "\n");
    const dest = spec.dest ? String(spec.dest).replace(/\\/g, "/").replace(/^\/+/, "") : null;
    if (dest && (dest.split("/").includes("..") || /^[a-z]:/i.test(dest))) throw new Error(`export "${name}": "dest" deve ficar dentro da pasta Content do jogo: ${dest}`);
    written.push({ file: rel(full).replace(/^out\//, ""), name, dest, format });
  };
  for (const [i, spec] of specs.entries()) {
    const where = `export[${i}]`;
    const format = String(spec.format ?? "").toLowerCase();
    const header = (spec.header ?? []).join("\n");
    if (format === "sections" || format === "chars" || format === "txt") {
      // text grid, one char per tile; "sections": [chao] … [objetos] … plus free sections (pontos, textos)
      const parts = header ? [header] : [];
      const list = spec.layers ?? (format === "sections" ? layers.map((l) => l.name) : [layers[0].name]);
      for (const item of list) {
        const { layer: lname, section, empty } = typeof item === "string" ? { layer: item } : item;
        const l = layerByName(layers, lname, where);
        const rows = charRows(l, empty ?? l.empty ?? undefined);
        if (format === "sections") parts.push(`[${section ?? l.name}]`);
        parts.push(rows.join("\n"));
      }
      for (const [name, lines] of Object.entries(spec.extra ?? {})) parts.push(`[${name}]`, (Array.isArray(lines) ? lines : [lines]).join("\n"));
      await put(spec.file ?? `${src.name}.txt`, parts.join("\n"), spec, format);
    } else if (format === "csv") {
      const l = layerByName(layers, spec.layer, where);
      await put(spec.file ?? `${src.name}.csv`, (header ? header + "\n" : "") +
        indexRows(l, W, H, { offset: spec.offset ?? 0, empty: spec.emptyIndex ?? -1, sep: "," }).join("\n"), spec, format);
    } else if (format === "monogame-xml" || format === "tilemap-xml" || format === "xml") {
      // MonoGameLibrary Tilemap.FromFile: <Tileset region tileWidth tileHeight>texture</Tileset><Tiles>rows</Tiles>
      const l = layerByName(layers, spec.layer, where);
      if (!spec.texture) throw new Error(`${where}: "texture" é obrigatório (caminho do tileset no Content, sem extensão, ex.: "images/vila-tiles").`);
      const region = spec.region ?? [0, 0, tilesetImg.w, tilesetImg.h];
      const pad = spec.pad ?? (String(ctx.tileCount - 1).length > 1 ? 2 : 0);
      const rows = indexRows(l, W, H, { empty: spec.emptyIndex ?? 0, sep: " ", pad });
      await put(spec.file ?? `${src.name}.xml`,
        `<?xml version="1.0" encoding="utf-8"?>\n<Tilemap>\n` +
        `    <Tileset region="${region.join(" ")}" tileWidth="${tw}" tileHeight="${th}">${xmlEscape(spec.texture)}</Tileset>\n` +
        `    <Tiles>\n${rows.map((r) => "        " + r).join("\n")}\n    </Tiles>\n</Tilemap>`, spec, format);
    } else if (format === "tmx" || format === "tiled") {
      const base = (spec.file ?? `${src.name}.tmx`).replace(/\.tmx$/i, "");
      const image = spec.image ?? `${base}-tileset.png`;
      const tsx = spec.tsx ?? `${base}.tsx`;
      const cols = ctx.columns;
      await put(tsx,
        `<?xml version="1.0" encoding="UTF-8"?>\n<tileset version="1.10" name="${xmlEscape(base)}" tilewidth="${tw}" tileheight="${th}" ` +
        `tilecount="${ctx.tileCount}" columns="${cols}">\n <image source="${xmlEscape(image)}" width="${tilesetImg.w}" height="${tilesetImg.h}"/>\n</tileset>`,
        { dest: spec.tsxDest ?? (spec.dest ? path.posix.join(path.posix.dirname(spec.dest), tsx) : null) }, "tsx");
      const exported = (spec.layers ?? layers.map((l) => l.name)).map((n) => layerByName(layers, n, where));
      const body = exported.map((l, k) =>
        ` <layer id="${k + 1}" name="${xmlEscape(l.name)}" width="${W}" height="${H}"${l.visible ? "" : ' visible="0"'}>\n` +
        `  <data encoding="csv">\n${indexRows(l, W, H, { offset: 1, empty: 0, sep: "," }).join(",\n")}\n</data>\n </layer>`).join("\n");
      await put(`${base}.tmx`,
        `<?xml version="1.0" encoding="UTF-8"?>\n<map version="1.10" orientation="orthogonal" renderorder="right-down" width="${W}" height="${H}" ` +
        `tilewidth="${tw}" tileheight="${th}" infinite="0" nextlayerid="${exported.length + 1}" nextobjectid="1">\n` +
        ` <tileset firstgid="1" source="${xmlEscape(tsx)}"/>\n${body}\n</map>`, spec, format);
      if (spec.copyImage !== false)
        await put(image, await fs.readFile(tilesetFile), { dest: spec.imageDest ?? (spec.dest ? path.posix.join(path.posix.dirname(spec.dest), image) : null) }, "tileset");
    } else if (format === "tileset" || format === "png") {
      // the tileset PNG itself, for the game to load (skip when the map reuses a tileset the game already has)
      await put(spec.file ?? `${src.name}-tiles.png`, await fs.readFile(tilesetFile), spec, "tileset");
    } else if (format === "monogame-map" || format === "xml-map") {
      // the whole map in XML for MonoGame: <file> (<Map>: <Layers> + <Section> per layer/extra + <Collision>) and, per
      // drawn layer, a Tilemap XML of MonoGameLibrary (Tilemap.FromFile: <Tileset region tileWidth tileHeight>texture
      // </Tileset><Tiles>indices</Tiles>, -1 = empty) over one tileset PNG. Next to <file> in the game: <name>/…
      const file = spec.file ?? `${src.name}.xml`;
      const base = file.replace(/\.xml$/i, "");
      const dest = spec.dest ? String(spec.dest).replace(/\\/g, "/") : `maps/${file}`;
      const folder = path.posix.join(path.posix.dirname(dest), base);
      const texture = spec.texture ?? `${folder}/tileset`;
      // drawn: the visible layers minus the ones the game draws standing (objects, buildings) and the collision layer
      const standing = /obj|object|constru|build|predio|prédio|casa|arvore|árvore|tree|colis|collision/i;
      const drawn = (spec.draw ?? layers.filter((l) => l.visible && !standing.test(l.name)).map((l) => l.name))
        .map((n) => layerByName(layers, n, where));
      const region = [0, 0, tilesetImg.w, tilesetImg.h];
      const tilemapXml = (rows) =>
        `<?xml version="1.0" encoding="utf-8"?>\n<Tilemap>\n` +
        `    <Tileset region="${region.join(" ")}" tileWidth="${tw}" tileHeight="${th}">${xmlEscape(texture)}</Tileset>\n` +
        `    <Tiles>\n${rows.map((r) => "        " + r).join("\n")}\n    </Tiles>\n</Tilemap>`;
      const layerFiles = [];
      for (const l of drawn) {
        const lname = slug(l.name) || "camada";
        await put(`${base}-${lname}.xml`, tilemapXml(indexRows(l, W, H, { empty: -1, sep: " " })), { dest: `${folder}/${lname}.xml` }, format);
        layerFiles.push({ name: l.name, file: `${folder}/${lname}.xml` });
        // tiles stacked on one cell (rules returning a list) go in extra layers above: <layer>-2, <layer>-3…
        const depth = new Map();
        const extra = [];
        for (const st of l.res.stacks) {
          const k = (depth.get(st.y * W + st.x) ?? 0) + 1;
          depth.set(st.y * W + st.x, k);
          (extra[k - 1] ??= new Int32Array(W * H).fill(-1))[st.y * W + st.x] = st.t;
        }
        for (const [k, data] of extra.entries()) {
          const n = `${lname}-${k + 2}`;
          await put(`${base}-${n}.xml`, tilemapXml(indexRows({ data }, W, H, { empty: -1, sep: " " })), { dest: `${folder}/${n}.xml` }, format);
          layerFiles.push({ name: `${l.name} ${k + 2}`, file: `${folder}/${n}.xml` });
        }
        if (l.res.sprites.length)
          console.log(`    AVISO: a camada "${l.name}" tem ${l.res.sprites.length} sprite(s): o XML de tiles não guarda sprites, eles ficam de fora do desenho.`);
      }
      await put(`${base}-tileset.png`, await fs.readFile(tilesetFile), { dest: `${texture}.png` }, "tileset");

      const cdata = (lines) => `<![CDATA[\n${lines.join("\n").replace(/\]\]>/g, "]]]]><![CDATA[>")}\n]]>`;
      const comment = (lines) => lines.map((l) => `<!-- ${String(l).replace(/^\/\/\s?/, "").replace(/--/g, "- -")} -->`).join("\n");
      const parts = [`<?xml version="1.0" encoding="utf-8"?>`];
      if (spec.header?.length) parts.push(comment(spec.header));
      parts.push(`<Map name="${xmlEscape(src.name)}" width="${W}" height="${H}" tileWidth="${tw}" tileHeight="${th}">`);
      parts.push(`    <!-- desenho: um Tilemap (MonoGameLibrary Tilemap.FromFile) por camada, de baixo para cima -->`, `    <Layers>`);
      for (const f of layerFiles) parts.push(`        <Layer name="${xmlEscape(f.name)}">${xmlEscape(f.file)}</Layer>`);
      parts.push(`    </Layers>`);
      for (const item of spec.sections ?? spec.layers ?? []) {
        const { layer: lname, section, empty } = typeof item === "string" ? { layer: item } : item;
        const l = layerByName(layers, lname, where);
        parts.push(`    <Section name="${xmlEscape(section ?? l.name)}">${cdata(charRows(l, empty ?? l.empty ?? undefined))}</Section>`);
      }
      for (const [name, lines] of Object.entries(spec.extra ?? {}))
        parts.push(`    <Section name="${xmlEscape(name)}">${cdata(Array.isArray(lines) ? lines : [lines])}</Section>`);
      if (spec.collision) {
        // generated collision layer: 0 free, 1 wall, 2-5 half tiles (tile index + offset, like the csv export did)
        const c = typeof spec.collision === "string" ? { layer: spec.collision } : spec.collision;
        const l = layerByName(layers, c.layer, where);
        const rows = indexRows(l, W, H, { offset: c.offset ?? 0, empty: c.emptyIndex ?? 0, sep: " " });
        parts.push(`    <Collision>\n${rows.map((r) => "        " + r).join("\n")}\n    </Collision>`);
      }
      parts.push(`</Map>`);
      await put(file, parts.join("\n"), { ...spec, dest }, format);
    } else if (format === "map-png") {
      await put(spec.file ?? `${src.name}.png`, await fs.readFile(ctx.mapFile), spec, "map-png");
    } else if (format === "template") {
      // free text: {{name}} {{width}} {{height}} {{tileWidth}} {{tileHeight}} {{layer:NOME:chars}} {{layer:NOME:csv}}
      // {{layer:NOME:indices}} {{layer:NOME:indices1}} (1 = começando em 1, 0 = vazio)
      if (typeof spec.template !== "string" && !Array.isArray(spec.template)) throw new Error(`${where}: "template" deve ser um texto (ou lista de linhas).`);
      const text = (Array.isArray(spec.template) ? spec.template.join("\n") : spec.template).replace(/\{\{([^}]+)\}\}/g, (_, key) => {
        const k = key.trim();
        const simple = { name: src.name, width: W, height: H, tileWidth: tw, tileHeight: th, tileCount: ctx.tileCount, columns: ctx.columns };
        if (k in simple) return String(simple[k]);
        const m = /^layer:([^:]+):(chars|csv|indices1?|indices)$/.exec(k);
        if (!m) throw new Error(`${where}: marcador desconhecido {{${k}}}.`);
        const l = layerByName(layers, m[1], where);
        if (m[2] === "chars") return charRows(l, l.empty ?? undefined).join("\n");
        if (m[2] === "csv") return indexRows(l, W, H, { empty: spec.emptyIndex ?? -1, sep: "," }).join("\n");
        if (m[2] === "indices1") return indexRows(l, W, H, { offset: 1, empty: 0, sep: " " }).join("\n");
        return indexRows(l, W, H, { empty: spec.emptyIndex ?? -1, sep: " " }).join("\n");
      });
      if (!spec.file) throw new Error(`${where}: "file" é obrigatório no formato template.`);
      await put(spec.file, text, spec, format);
    } else {
      throw new Error(`${where}: formato "${spec.format}" desconhecido. Use sections, chars, csv, monogame-xml, tmx, tileset, map-png, monogame-map ou template.`);
    }
  }
  return written;
}

// ---------------------------------------------------------------- commands
// ---------------------------------------------------------------- reuse: layers that did not change keep their PNG
// A hand-painted stroke changes one layer; encoding the other big layer PNGs again is most of a render. Each render
// keeps out/map/.reuse-<nome>.json (a hash of what each layer draws → its PNG) and links the unchanged ones.
function imagesKey(images) {
  const h = createHash("sha1");
  for (const t of images) { h.update(`${t.w}x${t.h};`); h.update(t.data); }
  return h.digest("hex");
}

function layerKey(res, W, H, tw, th, tilesKey, sprite) {
  const h = createHash("sha1");
  h.update(`${W}x${H}@${tw}x${th}|${tilesKey}|`);
  h.update(Buffer.from(Int32Array.from(res.data).buffer));
  h.update(JSON.stringify(res.stacks));
  h.update(JSON.stringify(res.sprites));
  for (const n of new Set(res.sprites.map((s) => s.name))) h.update(sprite(n).data);
  return h.digest("hex");
}

/** The previous render's PNG for the same content, as a hard link (or a copy). False when it is gone. */
async function reusePng(cached, key, file) {
  if (!cached || cached.key !== key || !cached.file) return false;
  const from = path.resolve(cached.file);
  if (!fss.existsSync(from)) return false;
  await fs.mkdir(path.dirname(file), { recursive: true });
  try { await fs.link(from, file); return true; } catch { /* other disk, no links: copy */ }
  try { await fs.copyFile(from, file); return true; } catch { return false; }
}

function nextVersion(outDir, name) {
  const re = new RegExp(`^${name.replace(/[.*+?^${}()|[\]\\]/g, "\\$&")}-v(\\d+)\\.png$`, "i");
  let max = 0;
  if (fss.existsSync(outDir)) for (const f of fss.readdirSync(outDir)) { const m = re.exec(f); if (m) max = Math.max(max, +m[1]); }
  return max + 1;
}

/** Preview Claude reads: the whole map fitted to ~1600px (downscaled by an integer step when bigger). */
function mapPreview(img, tw, th) {
  const max = Math.max(img.w, img.h);
  if (max <= 1600) {
    const zoom = Math.max(1, Math.min(8, Math.floor(1024 / max)));
    return { out: previewImage(img, zoom, zoom >= 3 ? tw : 0, zoom >= 3 ? th : 0), label: `ampliado ${zoom}x` };
  }
  const step = Math.ceil(max / 1600);
  const out = blank(Math.ceil(img.w / step), Math.ceil(img.h / step));
  for (let y = 0; y < out.h; y++) for (let x = 0; x < out.w; x++) {
    const si = (Math.min(img.h - 1, y * step) * img.w + Math.min(img.w - 1, x * step)) * 4, di = (y * out.w + x) * 4;
    for (let c = 0; c < 4; c++) out.data[di + c] = img.data[si + c];
  }
  return { out: previewImage(out, 1, 0, 0), label: `reduzido 1/${step} (use "look --area" para ver um pedaço de perto)` };
}

async function cmdRender(srcFile, opts) {
  const src = JSON.parse(await fs.readFile(srcFile, "utf8"));
  const name = slug(src.name ?? path.basename(srcFile).replace(/\.map\.json$|\.json$/i, "")) || "mapa";
  src.name = name;
  const baseDir = path.dirname(path.resolve(srcFile));
  const size = src.size ?? [32, 32];
  const [W, H] = Array.isArray(size) ? size : [size, size];
  if (!(W > 0 && H > 0 && W <= 1024 && H <= 1024)) throw new Error(`"size" inválido (em tiles, até 1024x1024): ${JSON.stringify(size)}.`);
  const seed = src.seed ?? 1;

  const { tiles, tw, th, columns, names: atlasNames, sprite } = await loadTiles(src.tileset, baseDir);
  applyTileArt(src.tileArt, tiles, { ...atlasNames, ...(src.names ?? {}) }, tw, th, baseDir);
  const snapped = snapToGamePalette([{ frames: tiles.map((img) => ({ img })) }]);
  if (W * tw * H * th > 8192 * 8192) throw new Error(`Mapa grande demais: ${W * tw}x${H * th} px (máximo 8192x8192).`);
  const names = { ...atlasNames, ...(src.names ?? {}) };
  const legend = compileLegend(src.legend, names, tiles.length, "legend");

  const specs = src.layers ?? (src.rows || src.ops ? [{ name: "chao", rows: src.rows, ops: src.ops, fill: src.fill }] : null);
  if (!specs?.length) throw new Error('O mapa precisa de "layers": [ { "name": "chao", "fill": ".", "rows": [...], "ops": [...] } ].');
  const layers = specs.map((s, i) => buildLayer(s, i, W, H, seed));
  for (const [i, l] of layers.entries()) {
    const own = specs[i].legend ? new Map([...legend, ...compileLegend(specs[i].legend, names, tiles.length, `camada "${l.name}" legend`)]) : legend;
    l.legendMap = own;
    l.res = resolveLayer(l, own, { seed, names, count: tiles.length, sprite, baseDir }, layers);
    applyCellTiles(l, names, tiles.length, W, H);
    l.data = l.res.data;
  }

  const outDir = path.resolve("out");
  const v = nextVersion(outDir, name);
  const stem = `${name}-v${v}`;
  const mapDir = path.join(outDir, "map");
  const full = blank(W * tw, H * th);
  const layerFiles = [];
  const reuseFile = path.join(mapDir, `.reuse-${name}.json`);
  let cache = {};
  try { cache = JSON.parse(await fs.readFile(reuseFile, "utf8")); } catch { /* first render */ }
  const tilesKey = imagesKey(tiles);
  const nextCache = { layers: {} };
  for (const l of layers) {
    const file = path.join(mapDir, `${stem}-layer-${slug(l.name) || "camada"}.png`);
    const key = layerKey(l.res, W, H, tw, th, tilesKey, sprite);
    const reused = await reusePng(cache.layers?.[l.name], key, file);
    // a hidden layer that did not change is not drawn at all: it is not in the full map either
    const img = reused && !l.visible ? null : layerImage(l.res, W, H, tiles, tw, th, sprite);
    if (!reused) await writePng(file, img);
    nextCache.layers[l.name] = { key, file: rel(file) };
    layerFiles.push(file);
    if (l.visible) over(full, img);
  }
  const tilesetImg = tilesetImage(tiles, tw, th, columns);
  const tilesetFile = path.join(mapDir, `${stem}-tileset.png`);
  const tilesetKey = `${tilesKey}|${columns}`;
  if (!(await reusePng(cache.tileset, tilesetKey, tilesetFile))) await writePng(tilesetFile, tilesetImg);
  nextCache.tileset = { key: tilesetKey, file: rel(tilesetFile) };
  const mapFile = path.join(outDir, `${stem}.png`);
  await writePng(mapFile, full);

  const exportDir = path.join(outDir, "export", stem);
  const exports = await writeExports(src, { layers, W, H, tw, th, tilesetImg, tilesetFile, mapFile, stem, exportDir, tileCount: tiles.length, columns, tiles, sprite });

  // names of tiles for the app (index → name)
  const tileNames = {};
  for (const [n, i] of Object.entries(names)) tileNames[i] ??= n;
  const spriteCount = layers.reduce((n, l) => n + l.res.sprites.length, 0);
  const legendInfo = [];
  const describe = (ch, e, layer) => legendInfo.push({
    char: ch, layer, kind: e.kind,
    tiles: e.kind === "tile" ? [e.tile] : e.kind === "random" ? e.tiles : e.kind === "auto" ? [...new Set(e.table.filter((t) => t !== null))] : [],
    sprite: e.kind === "sprite" ? e.sprite.sprite : undefined,
  });
  for (const [ch, e] of legend) describe(ch, e, null);
  for (const [i, l] of layers.entries())
    for (const ch of Object.keys(specs[i].legend ?? {})) describe(ch, l.legendMap.get(ch), l.name);

  const meta = {
    frames: [],
    meta: {
      app: "AssetsCraft", version: "1", image: `${stem}.png`, format: "RGBA8888", size: { w: full.w, h: full.h }, scale: "1", frameTags: [],
      assetscraft: {
        kind: "map",
        source: rel(path.resolve(srcFile)),
        map: {
          width: W, height: H, tileWidth: tw, tileHeight: th,
          tileset: rel(tilesetFile).replace(/^out\//, ""), tilesetColumns: columns, tileCount: tiles.length, tileNames,
          legend: legendInfo,
          layers: layers.map((l, i) => ({
            name: l.name, visible: l.visible, image: rel(layerFiles[i]).replace(/^out\//, ""), raw: !!l.rawData,
            rows: l.grid.rows(), data: Array.from(l.data),
          })),
          exports,
        },
      },
    },
  };
  await fs.writeFile(path.join(outDir, `${stem}.json`), JSON.stringify(meta));
  await fs.writeFile(reuseFile, JSON.stringify(nextCache));
  await fs.mkdir(path.join(outDir, ".sources"), { recursive: true });
  await fs.copyFile(srcFile, path.join(outDir, ".sources", `${stem}.map.json`));

  const { out: prev, label } = mapPreview(full, tw, th);
  const previewFile = path.join(outDir, ".preview", `${stem}.png`);
  await writePng(previewFile, prev);
  const { out: tprev } = tilesetPreview(tiles, tw, th, columns);
  const tilesetPreviewFile = path.join(outDir, ".preview", `${stem}-tileset.png`);
  await writePng(tilesetPreviewFile, tprev);

  const used = new Set(layers.flatMap((l) => [...l.data].filter((t) => t >= 0)));
  console.log(`ok  out/${stem}.png  (mapa ${W}x${H} tiles de ${tw}x${th} = ${full.w}x${full.h} px, ${layers.length} camada(s), ${used.size}/${tiles.length} tiles usados)`);
  console.log(`    camadas: ${layers.map((l) => l.name + (l.visible ? "" : " (oculta)") + (l.script ? ` (regras ${l.script})` : "")).join(", ")}` +
    (spriteCount ? ` · ${spriteCount} sprites (objetos) desenhados` : ""));
  for (const e of exports) console.log(`    export: out/${e.file}${e.dest ? `  → Content/${e.dest}` : ""}`);
  if (!exports.length) console.log('    AVISO: sem "export": o app só terá o PNG. Configure o formato do jogo (veja references/game-maps/).');
  console.log(`    conferir: leia ${rel(previewFile)} (${label}) e ${rel(tilesetPreviewFile)} (tileset numerado)`);
  if (snapped && (snapped.pixels || snapped.alpha))
    console.log(`    AVISO paleta do jogo "${snapped.name}": ${snapped.pixels} pixels dos tiles fora da paleta foram trocados pela cor mais próxima.`);
}

async function cmdTiles(srcFile) {
  const src = JSON.parse(await fs.readFile(srcFile, "utf8"));
  const baseDir = path.dirname(path.resolve(srcFile));
  const spec = /\.sprite\.json$/i.test(srcFile) ? { sprite: srcFile } : src.tileset;
  const { tiles, tw, th, columns } = await loadTiles(spec, baseDir);
  snapToGamePalette([{ frames: tiles.map((img) => ({ img })) }]);
  const { out, zoom } = tilesetPreview(tiles, tw, th, columns);
  const name = slug(src.name ?? path.basename(srcFile).replace(/\.(map|sprite)\.json$|\.json$/i, "")) || "tiles";
  const file = path.resolve("out", ".preview", `${name}-tileset.png`);
  await writePng(file, out);
  console.log(`ok  ${rel(file)}  (${tiles.length} tiles de ${tw}x${th}, ${columns} por linha, ampliado ${zoom}x, número = índice do tile)`);
}

async function cmdLook(file, opts) {
  const img = readPng(file);
  const metaFile = file.replace(/\.png$/i, ".json");
  let tw = 16, th = 16;
  try {
    const m = JSON.parse(await fs.readFile(metaFile, "utf8")).meta.assetscraft.map;
    tw = m.tileWidth; th = m.tileHeight;
  } catch { /* plain PNG: assume 16x16 */ }
  if (!opts.area) throw new Error("use --area x,y,w,h (em tiles), ex.: --area 10,4,20,12");
  const [x, y, w, h] = String(opts.area).split(",").map(Number);
  const part = crop(img, x * tw, y * th, w * tw, h * th);
  const zoom = Math.max(1, Math.round(Number(opts.zoom ?? autoZoom(part.w, part.h, 1024))));
  const out = path.resolve("out", ".preview", `${path.basename(file, ".png")}-area.png`);
  await writePng(out, previewImage(scaleNearest(part, 1), zoom, tw, th));
  console.log(`ok  ${rel(out)}  (tiles ${x},${y} a ${x + w - 1},${y + h - 1}, ampliado ${zoom}x, linhas magenta = tiles)`);
}

// ---------------------------------------------------------------- import: a map that already exists in the game
const xmlAttrs = (tag) => Object.fromEntries([...tag.matchAll(/([\w:-]+)="([^"]*)"/g)].map((m) => [m[1], m[2]]));

function findWorkspaceFile(ref, baseDir) {
  for (const f of [path.resolve(baseDir, ref), path.resolve(ref)]) if (fss.existsSync(f) && fss.statSync(f).isFile()) return f;
  const base = path.basename(String(ref).replace(/\\/g, "/")).toLowerCase();
  const hit = workspaceFiles().filter((f) => { const n = path.basename(f).toLowerCase(); return n === base || n.endsWith("_" + base); })
    .sort((a, b) => a.length - b.length)[0];
  if (!hit) throw new Error(`Não achei ${ref} em references/ nem assets/.`);
  return hit;
}

/** Tile count of an image tileset, the way loadTiles cuts it. */
function gridCount(imageFile, tw, th, margin = 0, spacing = 0, region = null) {
  const img = readPng(imageFile);
  const [, , rw, rh] = region ?? [0, 0, img.w, img.h];
  return Math.floor((rw - 2 * margin + spacing) / (tw + spacing)) * Math.floor((rh - 2 * margin + spacing) / (th + spacing));
}

async function decodeTmxData(dataTag, body, W, H) {
  const a = xmlAttrs(dataTag);
  if (!a.encoding || a.encoding === "csv") {
    if (!a.encoding && /<tile\b/.test(body)) return [...body.matchAll(/<tile\b([^>]*)\/?>/g)].map((m) => +(xmlAttrs(m[1]).gid ?? 0));
    return body.split(/[,\s]+/).filter(Boolean).map(Number);
  }
  if (a.encoding === "base64") {
    let buf = Buffer.from(body.trim(), "base64");
    const zlib = await import("node:zlib");
    if (a.compression === "zlib") buf = zlib.inflateSync(buf);
    else if (a.compression === "gzip") buf = zlib.gunzipSync(buf);
    else if (a.compression) throw new Error(`compressão "${a.compression}" não suportada (use csv, base64, zlib ou gzip).`);
    const out = [];
    for (let i = 0; i + 3 < buf.length && out.length < W * H; i += 4) out.push(buf.readUInt32LE(i));
    return out;
  }
  throw new Error(`encoding "${a.encoding}" desconhecido.`);
}

async function importTmx(file, text) {
  const map = xmlAttrs(/<map\b([^>]*)>/.exec(text)?.[1] ?? "");
  const W = +map.width, H = +map.height, tw = +map.tilewidth, th = +map.tileheight;
  if (map.infinite === "1") throw new Error("mapas infinitos do Tiled (em chunks) não são suportados: exporte com tamanho fixo.");
  const dir = path.dirname(file);
  const tilesets = [];
  for (const m of text.matchAll(/<tileset\b([^>]*?)(\/>|>([\s\S]*?)<\/tileset>)/g)) {
    const a = xmlAttrs(m[1]);
    let def = a, body = m[3] ?? "", tsxDir = dir;
    if (a.source) {
      const tsxFile = findWorkspaceFile(a.source, dir);
      const tsx = fss.readFileSync(tsxFile, "utf8");
      def = { ...xmlAttrs(/<tileset\b([^>]*)>/.exec(tsx)?.[1] ?? ""), firstgid: a.firstgid };
      body = tsx;
      tsxDir = path.dirname(tsxFile);
    }
    const imageTag = /<image\b([^>]*)\/?>/.exec(body);
    if (!imageTag) throw new Error(`tileset "${def.name ?? a.source}": só tilesets de uma imagem são suportados (não coleção de imagens).`);
    const imageRef = xmlAttrs(imageTag[1]).source;
    const image = findImage(imageRef, tsxDir);
    const margin = +(def.margin ?? 0), spacing = +(def.spacing ?? 0);
    const ttw = +(def.tilewidth ?? tw), tth = +(def.tileheight ?? th);
    tilesets.push({ firstgid: +a.firstgid, image, margin, spacing, tw: ttw, th: tth, count: gridCount(image, ttw, tth, margin, spacing) });
  }
  if (!tilesets.length) throw new Error("o .tmx não tem <tileset>.");
  tilesets.sort((x, y) => x.firstgid - y.firstgid);
  let offset = 0;
  for (const t of tilesets) { t.offset = offset; offset += t.count; }
  const layers = [];
  for (const m of text.matchAll(/<layer\b([^>]*)>([\s\S]*?)<\/layer>/g)) {
    const a = xmlAttrs(m[1]);
    const d = /<data\b([^>]*)>([\s\S]*?)<\/data>/.exec(m[2]);
    if (!d) continue;
    const gids = await decodeTmxData(d[1], d[2], W, H);
    const data = gids.map((g) => {
      const gid = g & 0x1fffffff;
      if (!gid) return -1;
      const t = [...tilesets].reverse().find((ts) => gid >= ts.firstgid);
      return t ? t.offset + gid - t.firstgid : -1;
    });
    const rows = [];
    for (let y = 0; y < H; y++) rows.push(data.slice(y * W, (y + 1) * W));
    layers.push({ name: a.name ?? `camada${layers.length}`, ...(a.visible === "0" ? { visible: false } : {}), data: rows });
  }
  return {
    size: [W, H],
    tileset: tilesets.map((t) => ({ image: rel(t.image), tileSize: [t.tw, t.th], ...(t.margin ? { margin: t.margin } : {}), ...(t.spacing ? { spacing: t.spacing } : {}) })),
    layers,
    note: `${layers.length} camada(s) com os índices do Tiled; ${text.includes("<objectgroup") ? "AVISO: camadas de objetos (<objectgroup>) não entram." : ""}`,
  };
}

function importTilemapXml(file, text) {
  const ts = /<Tileset\b([^>]*)>([^<]*)<\/Tileset>/.exec(text);
  if (!ts) throw new Error("XML sem <Tileset>.");
  const a = xmlAttrs(ts[1]);
  const region = (a.region ?? "").split(/\s+/).filter(Boolean).map(Number);
  const tw = +a.tileWidth, th = +a.tileHeight;
  const image = findImage(ts[2].trim(), path.dirname(file));
  const rowsText = (/<Tiles>([\s\S]*?)<\/Tiles>/.exec(text)?.[1] ?? "").trim().split(/\r?\n/).map((r) => r.trim()).filter(Boolean);
  const data = rowsText.map((r) => r.split(/\s+/).map(Number));
  return {
    size: [data[0].length, data.length],
    tileset: { image: rel(image), tileSize: [tw, th], ...(region.length === 4 ? { region } : {}) },
    layers: [{ name: "chao", data }],
    note: "Tilemap XML do MonoGame (índices diretos).",
  };
}

/** Text grid maps ([chao], [objetos]…, 1 char per tile): the layout is exact, the chars still need tiles. */
function importTextGrid(file, text) {
  const header = [], order = [];
  const sections = new Map();
  let current = null;
  for (const raw of text.split(/\r?\n/)) {
    const line = raw.replace(/\s+$/, "");
    if (line.startsWith("//")) { if (!sections.size && current === null) header.push(line); continue; }
    if (!line.length) continue;
    const sec = /^\[(.+)\]$/.exec(line);
    if (sec) { current = sec[1]; sections.set(current, []); order.push(current); continue; }
    if (current === null) { current = ""; sections.set("", []); order.push(""); }
    sections.get(current).push(line);
  }
  // a grid: at least 2 lines, (almost) all with the same length
  const isGrid = (lines) => {
    if (lines.length < 2) return false;
    const counts = new Map();
    for (const l of lines) counts.set([...l].length, (counts.get([...l].length) ?? 0) + 1);
    const [len, n] = [...counts].sort((x, y) => y[1] - x[1])[0];
    return len >= 2 && n >= lines.length * 0.9;
  };
  const grids = order.filter((n) => isGrid(sections.get(n)));
  if (!grids.length) throw new Error("não achei nenhuma grade de caracteres no arquivo.");
  const W = Math.max(...grids.map((n) => Math.max(...sections.get(n).map((l) => [...l].length))));
  const H = Math.max(...grids.map((n) => sections.get(n).length));
  const chars = new Map();
  const layers = grids.map((n) => {
    const rows = sections.get(n).map((l) => [...l].join("").padEnd(W, " "));
    const counts = new Map();
    for (const r of rows) for (const c of r) if (c !== " ") counts.set(c, (counts.get(c) ?? 0) + 1);
    chars.set(n || "chao", counts);
    return { name: n || "chao", fill: " ", rows };
  });
  const extra = Object.fromEntries(order.filter((n) => n && !grids.includes(n)).map((n) => [n, sections.get(n)]));
  const atlas = workspaceFiles().find((f) => f.endsWith(".xml") && /<TextureAtlas>/.test(fss.readFileSync(f, "utf8").slice(0, 400)));
  return {
    size: [W, H],
    tileset: atlas ? { atlas: rel(atlas), tileSize: [16, 16] } : { image: "PREENCHA: references/…/tileset.png", tileSize: [16, 16] },
    legend: {},
    layers,
    export: [{ format: "sections", file: path.basename(file).replace(/^(maps?|levels?)_/i, ""), header, layers: grids.map((n) => n || "chao"), extra }],
    chars, header,
    note: "Texto em grade: a posição de cada tile é a do jogo, mas o tile de cada caractere vem do código do jogo.",
  };
}

async function cmdImport(file, opts) {
  const text = await fs.readFile(file, "utf8");
  const ext = path.extname(file).toLowerCase();
  let res;
  if (ext === ".tmx" || /<map\b[^>]*orientation=/.test(text.slice(0, 600))) res = await importTmx(file, text);
  else if (/<Tilemap>/.test(text.slice(0, 600))) res = importTilemapXml(file, text);
  else if (ext === ".csv") {
    if (!opts.tileset) throw new Error("CSV precisa de --tileset <imagem.png> (e --tile 16x16).");
    const data = text.trim().split(/\r?\n/).map((r) => r.split(",").map(Number));
    const [tw, th] = String(opts.tile ?? "16x16").split("x").map(Number);
    res = { size: [data[0].length, data.length], tileset: { image: rel(findImage(opts.tileset, ".")), tileSize: [tw, th] }, layers: [{ name: "chao", data }], note: "CSV de índices." };
  } else res = importTextGrid(file, text);
  if (opts.tileset && !res.tileset.image?.startsWith?.("references") && ext !== ".csv") {
    const t = String(opts.tileset);
    res.tileset = t.endsWith(".xml") ? { atlas: rel(findWorkspaceFile(t, ".")), tileSize: [16, 16] } : { image: rel(findImage(t, ".")), tileSize: res.tileset.tileSize ?? [16, 16] };
  }

  const name = slug(opts.name ?? path.basename(file, path.extname(file)).replace(/^(maps?|levels?)_/i, "")) || "mapa";
  const to = opts.to ?? `maps/${name}.map.json`;
  const doc = {
    name, size: res.size, seed: 1, imported: rel(path.resolve(file)), tileset: res.tileset,
    ...(res.legend ? { legend: res.legend } : {}), layers: res.layers, ...(res.export ? { export: res.export } : {}),
  };
  await fs.mkdir(path.dirname(path.resolve(to)), { recursive: true });
  // data/rows one line each, so the file stays readable and editable
  const json = JSON.stringify(doc, null, 2)
    .replace(/\[\n\s+(-?\d+(?:,\n\s+-?\d+)*)\n\s+\]/g, (m, inner) => "[" + inner.replace(/,\n\s+/g, ",") + "]");
  await fs.writeFile(to, json + "\n");
  console.log(`ok  ${to}  (mapa ${res.size[0]}x${res.size[1]} tiles, ${res.layers.length} camada(s): ${res.layers.map((l) => l.name).join(", ")})`);
  console.log(`    ${res.note}`);
  if (res.chars) {
    console.log("    caracteres por camada (quantas células):");
    for (const [ln, counts] of res.chars)
      console.log(`      ${ln}: ` + [...counts].sort((a, b) => b[1] - a[1]).map(([c, n]) => `"${c}" ${n}`).join("  "));
    if (res.header.length) console.log("    cabeçalho do arquivo (diz o que cada caractere é):\n" + res.header.map((h) => "      " + h).join("\n"));
    console.log(`    PRÓXIMO PASSO: o tile de cada caractere vem das regras do jogo (references/game-maps/code/). Para chão com bordas,` +
      ` escreva maps/${name}.rules.js com function cell(c) {…} e ponha "script": "maps/${name}.rules.js" na camada;` +
      ` para casos simples, preencha "legend". Depois: node tools/map.mjs render ${to}`);
  } else console.log(`    pronto para renderizar: node tools/map.mjs render ${to}`);
}

const USAGE = `uso:
  node tools/map.mjs render maps/<nome>.map.json
  node tools/map.mjs tiles maps/<nome>.map.json | sprites/<x>.sprite.json
  node tools/map.mjs look out/<nome>-vN.png --area x,y,w,h [--zoom N]
  node tools/map.mjs import references/game-maps/<arquivo> [--to maps/<nome>.map.json] [--tileset <png|xml>] [--name <nome>]`;

const [cmd, ...rest] = process.argv.slice(2);
const { pos, opts } = parseArgs(rest);
try {
  if (cmd === "render" && pos[0]) await cmdRender(pos[0], opts);
  else if (cmd === "tiles" && pos[0]) await cmdTiles(pos[0]);
  else if (cmd === "look" && pos[0]) await cmdLook(pos[0], opts);
  else if (cmd === "import" && pos[0]) await cmdImport(pos[0], opts);
  else { console.log(USAGE); process.exitCode = cmd ? 1 : 0; }
} catch (e) {
  console.error("erro: " + (e?.message ?? e));
  process.exitCode = 1;
}
