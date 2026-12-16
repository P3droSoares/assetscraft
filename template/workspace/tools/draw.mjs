// Drawing pixel art in code, for scripts/*.mjs (run with `node scripts/<name>.mjs`).
//
//   import { Canvas, rng, noise2, ramp, sheet, gamePalette, nearest } from "../tools/draw.mjs";
//   const t = new Canvas(16, 16);
//   t.fillWhere((x, y) => y > 6 + Math.sin(x / 3) * 2, "#7d5127");   // shapes as math: curves stay smooth
//   t.outline("#2c211b");
//   t.save("assets/borda.png");
//
// Colors: "#rgb", "#rrggbb", "#rrggbbaa", [r, g, b, a] or null (transparent). Coordinates are pixels, (0,0) top left.
// Managed by the app: do not edit (it is replaced on every update).
import fs from "node:fs";
import path from "node:path";
import pngjs from "pngjs";

const { PNG } = pngjs;

/** "#a8c942" / "#a8c94280" / "#abc" / [r,g,b,a] / null → [r,g,b,a]. */
export function rgba(c) {
  if (c == null) return [0, 0, 0, 0];
  if (Array.isArray(c)) return [c[0], c[1], c[2], c[3] ?? 255];
  let h = String(c).replace("#", "");
  if (h.length === 3 || h.length === 4) h = [...h].map((ch) => ch + ch).join("");
  const n = (i) => parseInt(h.slice(i, i + 2), 16);
  return [n(0), n(2), n(4), h.length >= 8 ? n(6) : 255];
}

/** [r,g,b,a] → "#rrggbb" (or "#rrggbbaa" when not opaque). */
export function hex(c) {
  const [r, g, b, a] = rgba(c);
  const p = (v) => v.toString(16).padStart(2, "0");
  return "#" + p(r) + p(g) + p(b) + (a === 255 ? "" : p(a));
}

export class Canvas {
  constructor(w, h) {
    this.w = w;
    this.h = h;
    this.data = new Uint8ClampedArray(w * h * 4);
  }

  static load(file) {
    const png = PNG.sync.read(fs.readFileSync(file));
    const c = new Canvas(png.width, png.height);
    c.data.set(png.data);
    return c;
  }

  inside(x, y) { return x >= 0 && y >= 0 && x < this.w && y < this.h; }

  /** [r,g,b,a] of a pixel ([0,0,0,0] outside). */
  get(x, y) {
    x = Math.floor(x); y = Math.floor(y);
    if (!this.inside(x, y)) return [0, 0, 0, 0];
    const i = (y * this.w + x) * 4;
    return [this.data[i], this.data[i + 1], this.data[i + 2], this.data[i + 3]];
  }

  isOpaque(x, y) { return this.get(x, y)[3] > 0; }

  /** Replaces the pixel (null clears it). */
  set(x, y, color) {
    x = Math.floor(x); y = Math.floor(y);
    if (!this.inside(x, y)) return this;
    const [r, g, b, a] = rgba(color);
    const i = (y * this.w + x) * 4;
    this.data[i] = r; this.data[i + 1] = g; this.data[i + 2] = b; this.data[i + 3] = a;
    return this;
  }

  /** Paints over the pixel with the color's alpha (shadows, glazes). */
  blend(x, y, color) {
    const [r, g, b, a] = rgba(color);
    if (a === 255) return this.set(x, y, [r, g, b, a]);
    const [R, G, B, A] = this.get(x, y);
    const t = a / 255, outA = t + (A / 255) * (1 - t);
    if (outA === 0) return this.set(x, y, null);
    const mix = (s, d) => Math.round((s * t + d * (A / 255) * (1 - t)) / outA);
    return this.set(x, y, [mix(r, R), mix(g, G), mix(b, B), Math.round(outA * 255)]);
  }

  /** Paints every pixel where test(x, y) is true. color may be a function (x, y) → color (texture, shading). */
  fillWhere(test, color) {
    for (let y = 0; y < this.h; y++)
      for (let x = 0; x < this.w; x++)
        if (test(x, y)) this.set(x, y, typeof color === "function" ? color(x, y) : color);
    return this;
  }

  rect(x, y, w, h, color) {
    return this.fillWhere((px, py) => px >= x && py >= y && px < x + w && py < y + h, color);
  }

  /** Filled circle; centers on pixel centers (cx + 0.5) give symmetric pixel circles. */
  disc(cx, cy, r, color) {
    return this.fillWhere((x, y) => (x + 0.5 - cx) ** 2 + (y + 0.5 - cy) ** 2 <= r * r, color);
  }

  /** Ring of the given thickness between radius r - width and r. */
  ring(cx, cy, r, color, width = 1) {
    return this.fillWhere((x, y) => {
      const d = Math.hypot(x + 0.5 - cx, y + 0.5 - cy);
      return d <= r && d > r - width;
    }, color);
  }

  /** 1px line (Bresenham). */
  line(x0, y0, x1, y1, color) {
    x0 = Math.round(x0); y0 = Math.round(y0); x1 = Math.round(x1); y1 = Math.round(y1);
    const dx = Math.abs(x1 - x0), dy = -Math.abs(y1 - y0), sx = x0 < x1 ? 1 : -1, sy = y0 < y1 ? 1 : -1;
    let err = dx + dy;
    for (;;) {
      this.set(x0, y0, color);
      if (x0 === x1 && y0 === y1) break;
      const e2 = 2 * err;
      if (e2 >= dy) { err += dy; x0 += sx; }
      if (e2 <= dx) { err += dx; y0 += sy; }
    }
    return this;
  }

  /** Filled polygon, points [[x, y], …] (even-odd rule at pixel centers). */
  poly(points, color) {
    return this.fillWhere((x, y) => {
      const px = x + 0.5, py = y + 0.5;
      let inside = false;
      for (let i = 0, j = points.length - 1; i < points.length; j = i++) {
        const [xi, yi] = points[i], [xj, yj] = points[j];
        if ((yi > py) !== (yj > py) && px < ((xj - xi) * (py - yi)) / (yj - yi) + xi) inside = !inside;
      }
      return inside;
    }, color);
  }

  /** 1px outline on the transparent pixels around the opaque ones (diagonal = 8 neighbours). */
  outline(color, { diagonal = false } = {}) {
    const near = diagonal
      ? [[-1, -1], [0, -1], [1, -1], [-1, 0], [1, 0], [-1, 1], [0, 1], [1, 1]]
      : [[0, -1], [-1, 0], [1, 0], [0, 1]];
    const add = [];
    for (let y = 0; y < this.h; y++)
      for (let x = 0; x < this.w; x++)
        if (!this.isOpaque(x, y) && near.some(([dx, dy]) => this.isOpaque(x + dx, y + dy))) add.push([x, y]);
    for (const [x, y] of add) this.set(x, y, color);
    return this;
  }

  /** Copies src (or its area sx,sy,sw,sh) to dx,dy; opaque pixels only unless replace. */
  blit(src, dx, dy, { sx = 0, sy = 0, sw = src.w, sh = src.h, flipX = false, flipY = false, replace = false } = {}) {
    for (let y = 0; y < sh; y++)
      for (let x = 0; x < sw; x++) {
        const c = src.get(sx + (flipX ? sw - 1 - x : x), sy + (flipY ? sh - 1 - y : y));
        if (replace) this.set(dx + x, dy + y, c);
        else if (c[3] > 0) this.blend(dx + x, dy + y, c);
      }
    return this;
  }

  crop(x, y, w, h) {
    return new Canvas(w, h).blit(this, 0, 0, { sx: x, sy: y, sw: w, sh: h, replace: true });
  }

  /** Rotated a quarter turn clockwise n times (square tiles: corners from one drawing). */
  rotate(n = 1) {
    let c = this;
    for (let k = 0; k < ((n % 4) + 4) % 4; k++) {
      const r = new Canvas(c.h, c.w);
      for (let y = 0; y < c.h; y++) for (let x = 0; x < c.w; x++) r.set(c.h - 1 - y, x, c.get(x, y));
      c = r;
    }
    return c;
  }

  flip({ x = true, y = false } = {}) {
    return new Canvas(this.w, this.h).blit(this, 0, 0, { flipX: x, flipY: y, replace: true });
  }

  /** Every opaque color snapped to the nearest of the palette (list of colors). */
  quantize(palette) {
    const pal = palette.map(rgba);
    for (let y = 0; y < this.h; y++)
      for (let x = 0; x < this.w; x++) {
        const c = this.get(x, y);
        if (c[3] > 0) this.set(x, y, [...nearest(c, pal).slice(0, 3), c[3]]);
      }
    return this;
  }

  /** Writes the PNG (creates the folder). */
  save(file) {
    fs.mkdirSync(path.dirname(path.resolve(file)), { recursive: true });
    const png = new PNG({ width: this.w, height: this.h });
    png.data = Buffer.from(this.data);
    fs.writeFileSync(file, PNG.sync.write(png));
    return file;
  }
}

/** Tiles of the same size in a grid sheet, left to right, top to bottom. */
export function sheet(tiles, columns = tiles.length) {
  const tw = tiles[0].w, th = tiles[0].h, rows = Math.ceil(tiles.length / columns);
  const out = new Canvas(tw * columns, th * rows);
  tiles.forEach((t, i) => out.blit(t, (i % columns) * tw, Math.floor(i / columns) * th, { replace: true }));
  return out;
}

/** Seeded random in [0, 1): same seed, same drawing on every run. */
export function rng(seed = 1) {
  let a = seed >>> 0;
  return () => {
    a = (a + 0x6d2b79f5) >>> 0;
    let t = a;
    t = Math.imul(t ^ (t >>> 15), t | 1);
    t ^= t + Math.imul(t ^ (t >>> 7), t | 61);
    return ((t ^ (t >>> 14)) >>> 0) / 4294967296;
  };
}

function hash2(x, y, seed) {
  let h = (x * 374761393 + y * 668265263 + seed * 2246822519) >>> 0;
  h = Math.imul(h ^ (h >>> 13), 1274126177);
  return ((h ^ (h >>> 16)) >>> 0) / 4294967296;
}

/**
 * Smooth value noise in [0, 1). Use world coordinates (tile x * 16 + px) so neighbouring tiles continue the pattern;
 * scale = size of the blobs in pixels.
 */
export function noise2(x, y, seed = 1, scale = 8) {
  const fx = x / scale, fy = y / scale, x0 = Math.floor(fx), y0 = Math.floor(fy);
  const tx = fx - x0, ty = fy - y0, sx = tx * tx * (3 - 2 * tx), sy = ty * ty * (3 - 2 * ty);
  const a = hash2(x0, y0, seed), b = hash2(x0 + 1, y0, seed), c = hash2(x0, y0 + 1, seed), d = hash2(x0 + 1, y0 + 1, seed);
  return a + (b - a) * sx + (c - a) * sy + (a - b - c + d) * sx * sy;
}

/** A color of the ramp (dark → light) for t in [0, 1]: discrete tones, as pixel art uses. */
export function ramp(colors, t) {
  return colors[Math.max(0, Math.min(colors.length - 1, Math.floor(t * colors.length)))];
}

/** Ordered 4x4 dithering: true where a tone of strength t in [0, 1] shows at (x, y). */
export function dither(x, y, t) {
  const m = [0, 8, 2, 10, 12, 4, 14, 6, 3, 11, 1, 9, 15, 7, 13, 5];
  return t * 16 > m[(y & 3) * 4 + (x & 3)] + 0.5;
}

/** The nearest color of the palette ([r,g,b,a] list) to c, by perceived distance. */
export function nearest(c, palette) {
  const [r, g, b] = rgba(c);
  let best = palette[0], bestD = Infinity;
  for (const p of palette) {
    const [pr, pg, pb] = rgba(p);
    const rm = (r + pr) / 2;
    const d = (2 + rm / 256) * (r - pr) ** 2 + 4 * (g - pg) ** 2 + (2 + (255 - rm) / 256) * (b - pb) ** 2;
    if (d < bestD) { bestD = d; best = p; }
  }
  return best;
}

/** The game's fixed palette (.assetscraft/palette.json), as "#rrggbb" colors; null when the game has none. */
export function gamePalette() {
  try {
    return JSON.parse(fs.readFileSync(".assetscraft/palette.json", "utf8")).colors;
  } catch {
    return null;
  }
}
