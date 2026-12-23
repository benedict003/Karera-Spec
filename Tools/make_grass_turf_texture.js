// Generates the seamless top-down grass turf tile used by the roadside
// corridor mat (Resources/Textures/Bermuda/grass_turf.jpg, 512x512, tile
// 6.0 m).  The old bermuda_ground.jpg is a brown gravel/pebble photo, which
// tinted green turned into muddy dark-olive squares; this tile paints the
// aerial look of mown roadside turf instead: low-contrast mottled mid-green
// with fine blade strokes, a few lighter dry tips and subtle thatch shadows.
// Everything is periodic (wrap-around value noise / wrapped blade strokes),
// so the tile repeats without seams in both directions.
//
// Target mean (linear, what Karera/Lite samples after sRGB decode):
//   ~ (0.20, 0.30, 0.10)  =>  mean sRGB bytes ~ (124, 149, 89).
// Vertex colours on the corridor mat are targetLinear / texMeanLinear, so
// changing the tile brightness shifts the whole corridor; keep the mean
// near the target (Tools/grass_turf_stats.ps1 prints it).
//
// usage: node Tools/make_grass_turf_texture.js [out.png]
//   then convert the PNG to JPEG (q~90) into
//   Assets/KareraSpec/Resources/Textures/Bermuda/grass_turf.jpg
'use strict';
const fs = require('fs'), zlib = require('zlib');
const OUT = process.argv[2] || 'C:/Users/benedict/AppData/Local/Temp/karera/grass_turf.png';
const N = 512;

// deterministic hash -> [0,1)
function h2(ix, iy, seed) {
  let x = (ix * 374761393 + iy * 668265263 + seed * 1442695041) | 0;
  x = (x ^ (x >>> 13)) * 1274126177 | 0;
  x = x ^ (x >>> 16);
  return (x >>> 0) / 4294967296;
}
// periodic value noise: lattice period px (in cells) wraps
function vnoise(u, v, px, py, seed) {
  const x = u * px, y = v * py;
  const ix = Math.floor(x), iy = Math.floor(y), fx = x - ix, fy = y - iy;
  const sx = fx * fx * (3 - 2 * fx), sy = fy * fy * (3 - 2 * fy);
  const x0 = ((ix % px) + px) % px, x1 = ((ix + 1) % px + px) % px;
  const y0 = ((iy % py) + py) % py, y1 = ((iy + 1) % py + py) % py;
  const a = h2(x0, y0, seed), b = h2(x1, y0, seed), c = h2(x0, y1, seed), d = h2(x1, y1, seed);
  return (a * (1 - sx) + b * sx) * (1 - sy) + (c * (1 - sx) + d * sx) * sy;
}
const clamp = (x, a, b) => x < a ? a : x > b ? b : x;
const smooth = (a, b, x) => { const t = clamp((x - a) / (b - a), 0, 1); return t * t * (3 - 2 * t); };
const mix = (a, b, t) => a + (b - a) * t;
const mix3 = (a, b, t) => [mix(a[0], b[0], t), mix(a[1], b[1], t), mix(a[2], b[2], t)];

// sRGB-space palette (the image is stored as sRGB; Unity decodes on sample)
const DEEP = [0.385, 0.515, 0.268];   // shaded thatch / deep turf
const MID = [0.542, 0.640, 0.400];    // dominant turf green
const LIGHT = [0.665, 0.732, 0.468];  // sunlit blade tips
const DRY = [0.720, 0.700, 0.455];    // sparse dry tips

const img = Buffer.alloc(N * N * 3);
for (let py = 0; py < N; py++) {
  const v = (py + 0.5) / N;
  for (let px = 0; px < N; px++) {
    const u = (px + 0.5) / N;
    // broad mottling (thatch / clover patches), 1.2 m - 0.4 m scale
    const m1 = vnoise(u, v, 4, 4, 1), m2 = vnoise(u, v, 9, 9, 2), m3 = vnoise(u, v, 19, 19, 3);
    const mott = m1 * 0.45 + m2 * 0.35 + m3 * 0.20;
    let col = mix3(DEEP, MID, smooth(0.28, 0.56, mott));
    col = mix3(col, LIGHT, smooth(0.54, 0.80, mott) * 0.72);
    // fine grass grain: two noisy octaves at blade scale
    const g1 = vnoise(u, v, 64, 64, 4), g2 = vnoise(u, v, 128, 128, 5);
    const grain = (g1 * 0.6 + g2 * 0.4 - 0.5);
    // merge grain + tile-scale drift into the pixel
    const drift = 0.97 + 0.06 * vnoise(u, v, 2, 2, 21);
    const i = (py * N + px) * 3;
    img[i] = Math.round(clamp((col[0] + grain * 0.10) * drift, 0, 1) * 255);
    img[i + 1] = Math.round(clamp((col[1] + grain * 0.11) * drift, 0, 1) * 255);
    img[i + 2] = Math.round(clamp((col[2] + grain * 0.07) * drift, 0, 1) * 255);
  }
}
// blade strokes: short wrapped strokes, mostly upright, drawn over the base
for (let k = 0; k < 2; k++) {
  const n = Math.round(5200 * (k === 0 ? 1 : 0.6));
  for (let i = 0; i < n; i++) {
    const cx = h2(i, k, 11) * N, cy = h2(i, k, 12) * N;
    const len = 3.0 + h2(i, k, 13) * 5.0;
    const ang = (h2(i, k, 14) - 0.5) * 1.5;          // mostly upright
    const dx = Math.sin(ang), dy = -Math.cos(ang);
    const bright = h2(i, k, 15);
    const t = bright < 0.24 ? [0.70, 0.762, 0.490] : bright < 0.84 ? [0.568, 0.668, 0.398] : [0.445, 0.555, 0.300];
    for (let s = 0; s < len; s++) {
      const x = Math.round(cx + dx * s), y = Math.round(cy + dy * s);
      const wx = ((x % N) + N) % N, wy = ((y % N) + N) % N;
      const j = (wy * N + wx) * 3;
      const a = (1 - s / len) * 0.45;
      img[j] = Math.round(clamp(mix(img[j] / 255, t[0], a), 0, 1) * 255);
      img[j + 1] = Math.round(clamp(mix(img[j + 1] / 255, t[1], a), 0, 1) * 255);
      img[j + 2] = Math.round(clamp(mix(img[j + 2] / 255, t[2], a), 0, 1) * 255);
    }
  }
}
// sparse dry tips: wrapped 2-px dots
for (let i = 0; i < 600; i++) {
  const cx = Math.floor(h2(i, 0, 31) * N), cy = Math.floor(h2(i, 0, 32) * N);
  const a = 0.35 + h2(i, 0, 33) * 0.35;
  for (let d = 0; d < 2; d++) {
    const wx = (cx + d) % N, wy = cy, j = (wy * N + wx) * 3;
    img[j] = Math.round(clamp(mix(img[j] / 255, DRY[0], a), 0, 1) * 255);
    img[j + 1] = Math.round(clamp(mix(img[j + 1] / 255, DRY[1], a), 0, 1) * 255);
    img[j + 2] = Math.round(clamp(mix(img[j + 2] / 255, DRY[2], a), 0, 1) * 255);
  }
}
// PNG encode
const crcT = []; for (let n = 0; n < 256; n++) { let c = n; for (let k = 0; k < 8; k++) c = c & 1 ? 0xedb88320 ^ (c >>> 1) : c >>> 1; crcT[n] = c >>> 0; }
const crc = (b) => { let c = 0xffffffff; for (let i = 0; i < b.length; i++) c = crcT[(c ^ b[i]) & 255] ^ (c >>> 8); return (c ^ 0xffffffff) >>> 0; };
function chunk(type, data) { const len = Buffer.alloc(4); len.writeUInt32BE(data.length); const td = Buffer.concat([Buffer.from(type, 'ascii'), data]); const cc = Buffer.alloc(4); cc.writeUInt32BE(crc(td)); return Buffer.concat([len, td, cc]); }
const raw = Buffer.alloc((N * 3 + 1) * N);
for (let y = 0; y < N; y++) { raw[y * (N * 3 + 1)] = 0; img.copy(raw, y * (N * 3 + 1) + 1, y * N * 3, (y + 1) * N * 3); }
const ihdr = Buffer.alloc(13); ihdr.writeUInt32BE(N, 0); ihdr.writeUInt32BE(N, 4); ihdr[8] = 8; ihdr[9] = 2;
fs.writeFileSync(OUT, Buffer.concat([Buffer.from([137, 80, 78, 71, 13, 10, 26, 10]), chunk('IHDR', ihdr), chunk('IDAT', zlib.deflateSync(raw, { level: 9 })), chunk('IEND', Buffer.alloc(0))]));
console.log(`grass turf tile ${N}x${N} -> ${OUT}`);
