// Generates the seamless top-down corn field canopy tile used on the corn
// field ground overlay (Resources/Textures/Corn/corn_field_ground.jpg).
//
// The Downloads corn stalk geometry has narrow leaf strips, so a straight
// top-down render of the real plants shows mostly bare soil (tested with
// Tools/render_corn_ground.py).  This script paints the aerial look of the
// reference photos instead: 8 straight rows per tile (1.725 m row pitch,
// 13.8 m tile): golden-tan tassel tops along each row centre, green leaf
// canopy beside them, a dark shaded edge and reddish-brown tilled soil in the
// gaps.  Everything is periodic (wrap-around value noise), so the 512 tile
// repeats without seams in both directions.
//
// usage: node Tools/make_corn_ground_texture.js [out.png]
//   then convert the PNG to JPEG (q~88) into
//   Assets/KareraSpec/Resources/Textures/Corn/corn_field_ground.jpg
'use strict';
const fs = require('fs'), zlib = require('zlib');
const OUT = process.argv[2] || 'C:/Users/benedict/AppData/Local/Temp/karera/corn_field_ground.png';
const N = 512;
const TILE_M = 13.8, ROWS = 8, PITCH = TILE_M / ROWS;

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

const SOIL_A = [0.285, 0.175, 0.105], SOIL_B = [0.435, 0.285, 0.175];
const LEAF_D = [0.160, 0.230, 0.085], LEAF_M = [0.300, 0.385, 0.140], LEAF_L = [0.480, 0.520, 0.230];
const DRY = [0.660, 0.570, 0.340], TASSEL = [0.790, 0.700, 0.450], SHADOW = [0.085, 0.105, 0.048];

const img = Buffer.alloc(N * N * 3);
for (let py = 0; py < N; py++) {
  const v = (py + 0.5) / N; // along rows (texture V)
  for (let px = 0; px < N; px++) {
    const u = (px + 0.5) / N; // across rows (texture U)
    const acrossM = u * TILE_M;
    // slightly ragged row edges
    const wN = (vnoise(u, v, 3, 4, 1) - 0.5) * 0.16 + (vnoise(u, v, 9, 14, 2) - 0.5) * 0.08;
    const am = acrossM + wN;
    let dx = am % PITCH; if (dx < 0) dx += PITCH;
    dx = Math.abs(dx - PITCH * 0.5);           // 0 at row centre, PITCH/2 mid furrow
    const half = PITCH * 0.5;
    // reddish tilled soil in the furrow (two-tone clods + grain)
    const sn = vnoise(u, v, 12, 12, 3) * 0.6 + vnoise(u, v, 28, 28, 4) * 0.4;
    const grain = vnoise(u, v, 64, 64, 5);
    let col = mix3(SOIL_A, SOIL_B, clamp(sn * 1.15 + (grain - 0.5) * 0.35, 0, 1));
    // canopy coverage: closed rows, thin furrow strip
    const edge = half * 0.90 + (vnoise(u, v, 10, 20, 6) - 0.5) * 0.08;
    const cov = 1 - smooth(edge - 0.05, edge + 0.04, dx);
    // sun shadow cast by the canopy into the furrow
    const sh = (1 - smooth(edge - 0.02, edge + 0.16, dx)) * 0.62;
    col = mix3(col, SHADOW, sh * (1 - cov));
    if (cov > 0.001) {
      // leaf canopy: stretched-along-row noise mixes dark / mid / light green
      const n1 = vnoise(u, v, 9, 26, 7), n2 = vnoise(u, v, 20, 58, 8), n3 = vnoise(u, v, 46, 110, 9);
      const leafN = n1 * 0.45 + n2 * 0.35 + n3 * 0.20;
      let lc = mix3(LEAF_D, LEAF_M, smooth(0.26, 0.58, leafN));
      lc = mix3(lc, LEAF_L, smooth(0.56, 0.84, leafN) * 0.80);
      // dry / yellowing leaf streaks
      const dn = vnoise(u, v, 7, 38, 10);
      lc = mix3(lc, DRY, smooth(0.58, 0.86, dn) * 0.60);
      // broad golden tassel / dry-top belt along the row centre
      const tz = 1 - smooth(0.16, 0.56 + (vnoise(u, v, 5, 24, 11) - 0.5) * 0.10, dx);
      const sp = vnoise(u, v, 30, 90, 12) * 0.55 + vnoise(u, v, 58, 130, 13) * 0.45;
      const tas = tz * (0.35 + 0.65 * smooth(0.28, 0.72, sp));
      lc = mix3(lc, TASSEL, clamp(tas * 0.86, 0, 0.9));
      // darker foot in the canopy edge (height shading)
      lc = mix3(lc, SHADOW, (1 - smooth(edge - 0.14, edge, dx)) * 0.40);
      col = mix3(col, lc, cov);
    }
    // gentle tile-scale tone drift
    const drift = 1.05 + 0.14 * vnoise(u, v, 2, 2, 14);
    const i = (py * N + px) * 3;
    img[i] = Math.round(clamp(col[0] * drift, 0, 1) * 255);
    img[i + 1] = Math.round(clamp(col[1] * drift, 0, 1) * 255);
    img[i + 2] = Math.round(clamp(col[2] * drift, 0, 1) * 255);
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
console.log(`corn ground tile ${N}x${N} -> ${OUT} (tile ${TILE_M} m, ${ROWS} rows, pitch ${PITCH} m)`);
