// FullMap oak tree placement audit across all 24 quadrants.
//   node Tools/verify_fullmap_oaks.js [--log <RunTiles log>] [--md Docs/FullMapOaksPerTile.md]
// Validates every tile has an `oaks` density knob in fullmap_tiles.json,
// parses terrain stats from fullmap.bytes, and (with --log) cross-checks the
// actual runtime placement counts from RoadGroundAudit.RunTiles (`TILEAUDIT
// <tile> OAK ...` / `TILEAUDIT OAKS ...`).
'use strict';
const fs = require('fs');
const path = require('path');
const ROOT = path.join(__dirname, '..');
const DATA = path.join(ROOT, 'Assets/KareraSpec/Resources/Data');
const names = ['A1','A2','A3','A4','B1','B2','B3','B4','C1','C2','C3','C4','D1','D2','D3','D4','E1','E2','E3','E4','F1','F2','F3','F4'];
const args = process.argv.slice(2);
const getArg = (k) => { const i = args.indexOf(k); return i >= 0 ? args[i + 1] : null; };
const logPath = getArg('--log');
const mdPath = getArg('--md');
const cfg = {};
for (const t of JSON.parse(fs.readFileSync(path.join(DATA, 'fullmap_tiles.json'), 'utf8')).tiles) cfg[t.tile] = t;

// ---- real OSM forest cover per tile (fullmap_forests.json) ----
const forestKm2 = {};
try {
  const ff = JSON.parse(fs.readFileSync(path.join(DATA, 'fullmap_forests.json'), 'utf8'));
  const ringArea = (a) => { let s = 0; const n = a.length / 2; for (let i = 0, j = n - 1; i < n; j = i++) s += a[j * 2] * a[i * 2 + 1] - a[i * 2] * a[j * 2 + 1]; return Math.abs(s) * 0.5; };
  for (const t of ff.tiles) {
    let a = 0;
    for (const p of t.polys) {
      a += ringArea(p.o);
      if (p.h && p.hc) { let at = 0; for (const hc of p.hc) { a -= ringArea(p.h.slice(at * 2, (at + hc) * 2)); at += hc; } }
    }
    forestKm2[t.tile] = Math.max(0, a) / 1e6;
  }
} catch (e) { /* forests optional */ }

// ---- parse terrain heights from fullmap.bytes (24 tiles, KFM1 v2) ----
const buf = fs.readFileSync(path.join(DATA, 'fullmap.bytes'));
let off = 12;
const rI = () => { const v = buf.readInt32LE(off); off += 4; return v; };
const rF = () => { const v = buf.readFloatLE(off); off += 4; return v; };
const terrain = {};
for (let ti = 0; ti < 24; ti++) {
  const nx = rI(), ny = rI();
  const x0 = rF(), z0 = rF(), dx = rF(), dz = rF(), yMin = rF(), yRange = rF();
  let sum = 0, mn = 1e9, mx = -1e9;
  const h = new Float32Array(nx * ny);
  for (let i = 0; i < nx * ny; i++) {
    h[i] = yMin + buf.readUInt16LE(off) / 65535 * yRange; off += 2;
    sum += h[i]; if (h[i] < mn) mn = h[i]; if (h[i] > mx) mx = h[i];
  }
  // mean slope from grid neighbours
  let slopeSum = 0, slopeN = 0;
  for (let y = 1; y < ny - 1; y++) for (let x = 1; x < nx - 1; x++) {
    const sx = (h[y * nx + x + 1] - h[y * nx + x - 1]) / (2 * dx);
    const sz = (h[(y + 1) * nx + x] - h[(y - 1) * nx + x]) / (2 * dz);
    slopeSum += Math.atan(Math.hypot(sx, sz)) * 180 / Math.PI; slopeN++;
  }
  for (let l = 0; l < 4; l++) { const vc = rI(), tc = rI(); off += vc * 12 + tc * 12; }
  const nb = rI();
  for (let b = 0; b < nb; b++) { off += 8; const hn = buf[off++]; off += hn * 8; }
  terrain[names[ti]] = { min: mn, mean: sum / (nx * ny), max: mx, slope: slopeSum / Math.max(slopeN, 1) };
}

let actual = null;
if (logPath && fs.existsSync(logPath)) {
  actual = {};
  for (const line of fs.readFileSync(logPath, 'utf8').split(/\r?\n/)) {
    const m = line.match(/TILEAUDIT ([A-F][1-4]) OAK trees=(\d+) bushes=(\d+) cells=(\d+)\/(\d+) knob=([0-9.]+)/);
    if (m) actual[m[1]] = { trees: +m[2], bushes: +m[3], cells: +m[4], place: +m[5], knob: +m[6] };
  }
}

const rows = [];
let pass = 0;
for (const t of names) {
  const c = cfg[t];
  const knob = c ? c.oaks : undefined;
  const okKnob = typeof knob === 'number' && knob >= 0.15 && knob <= 1.5;
  // Base target x10 (OakDensityScale in AddFmDressing); forest cells get
  // clamp(round(base*2.2)+5, 12, 32) x10 instead.
  const target = okKnob ? Math.max(1, Math.min(12, Math.round(8 * knob))) * 10 : 0;
  const forest = forestKm2[t] || 0;
  // Forest-bearing tiles must be wooded enough: >= 2 km2 needs oaks >= 1.0,
  // >= 0.5 km2 needs >= 0.8.
  const okForest = forest < 0.5 || (typeof knob === 'number' && knob >= (forest >= 2 ? 1.0 : 0.8));
  const tr = terrain[t];
  let ok = okKnob && okForest;
  if (actual) {
    const a = actual[t];
    ok = ok && !!a && a.trees > 0 && a.cells >= Math.ceil(a.place * 0.5);
  }
  if (ok) pass++;
  rows.push({ t, theme: c ? c.theme : '?', knob, target, forest, min: tr.min, mean: tr.mean, max: tr.max, slope: tr.slope, actual: actual ? actual[t] : null, ok });
  const a = actual && actual[t];
  console.log(`${ok ? 'PASS' : 'FAIL'} ${t} theme=${c ? c.theme : '?'} oaks=${knob} target/cell=${target} forest=${forest.toFixed(2)}km2 elev=${tr.min.toFixed(0)}-${tr.max.toFixed(0)}m slope=${tr.slope.toFixed(1)}deg` +
    (a ? ` | placed trees=${a.trees} bushes=${a.bushes} cells=${a.cells}/${a.place}` : ''));
}
console.log(`OAKS AUDIT: ${pass === 24 ? 'PASS' : 'FAIL'} (${pass}/24 quadrants)`);

if (mdPath) {
  const lines = [];
  lines.push('# FullMap oak trees per quadrant');
  lines.push('');
  lines.push('Generated by `node Tools/verify_fullmap_oaks.js --log <RunTiles.log> --md Docs/FullMapOaksPerTile.md`.');
  lines.push('');
  lines.push('Source assets: `Oak+trees+ZIP.zip` / `oak+tree+files+1.blend`; Blender generated `Models/TreesPack/oak_tree_0..2.fbx` (thick / round / thin oak, 1,750–2,586 tris, bark + alpha-cutout leaf-card submeshes) and `oak_bush.fbx` (2,864 tris after thinning duplicate leaf cards), textures `oak_bark.jpg`, `oak_leaves.png` (RGBA), `oak_leaves_bush.png` (RGBA). One `Karera/Foliage` alpha-cutout material for leaves + one bark material are shared by all variants and merged into the existing `FmTex_*` cell batch (no per-tree GameObjects/colliders).');
  lines.push('');
  lines.push('Placement is deterministic per cell and follows real land cover: per-tile `oaks` density from `fullmap_tiles.json` -> base target `clamp(round(8*oaks), 1, 12)` trees/cell, multiplied x2.2 + 5 (clamped 12–32) for cells overlapping real OSM forest polygons from `fullmap_forests.json`, then the whole target is scaled x10 (`OakDensityScale`; LOD1 = strict prefix first 40%, max 80/120). Full-detail oaks stay capped by the per-cell triangle budget and the overflow (plus far LOD1) emits an 8-tri crossed-quad canopy card, so the 10x count costs almost nothing. Trees only exist in streamed LOD0 (< 400 m) / LOD1 (< 900 m) cells around the camera. Inside forest polygons acceptance is `0.55 + 0.45*weight` (wood/forest 1.0, park 0.65, scrub 0.55, orchard 0.45, protected 0.35); open land keeps only a light clumpy scatter. Grove clumps from 0.0024/0.0065 `FmNoise` masks, elevation fade above 320–560 m, slope <= ~30 deg (`Free` ny >= 0.866), 7.5 m road / 3.0 m water / 2.5 m trail / 4.5–5.5 m building clearance, urban-density skip, per-cell triangle budgets (38k rural / 32k mid / 26k dense + 8k in forest, 16k LOD1 / 20k forest) + 8k card budget and 6k bush budget. Oak placement is one shared stream (`FmCollectOaks`) used by both near 3D oaks (`AddFmDressing`) and far LOD2 cards (`AddFmFarOaks`), so far cards cannot drift from near trees; LOD2 cells (900 m–2.8 km) emit a prefix of that stream as 2D crossed cards, denser in real forest cells; nature-pack trees in `AddFmVegetation` also follow `FullMapForests.WeightAt` and use 2D cards at LOD2. All 24 quadrants get oaks; highland/ridge tiles match their OSM forest area (0.8–1.1), valley/farmland dense (0.95–1.3), towns moderate (0.45–0.65), forest dense (1.5).');
  lines.push('');
  lines.push('| Tile | Theme | oaks | Target trees/cell | OSM forest (km²) | Terrain elev min–mean–max (m) | Mean slope (°) | Placed trees | Bushes | Cells with oak | Check |');
  lines.push('|---|---|---:|---:|---:|---|---:|---:|---:|---:|---|');
  for (const r of rows) {
    const a = r.actual;
    lines.push(`| ${r.t} | ${r.theme} | ${r.knob} | ${r.target} | ${r.forest.toFixed(2)} | ${r.min.toFixed(0)}–${r.mean.toFixed(0)}–${r.max.toFixed(0)} | ${r.slope.toFixed(1)} | ${a ? a.trees : '-'} | ${a ? a.bushes : '-'} | ${a ? a.cells + '/' + a.place : '-'} | ${r.ok ? 'PASS' : 'FAIL'} |`);
  }
  const totTrees = actual ? Object.values(actual).reduce((s, a) => s + a.trees, 0) : 0;
  const totBushes = actual ? Object.values(actual).reduce((s, a) => s + a.bushes, 0) : 0;
  lines.push('');
  lines.push(`**Result: ${pass}/24 PASS** — ${totTrees} oak trees + ${totBushes} oak bushes placed across all 24 quadrants (LOD0 stream). Runtime audit gates every tile in \`RoadGroundAudit.RunTiles\` (\`TILEAUDIT <tile> OAK ...\`, \`FAIL OAK\` if knob<=0 or trees==0).`);
  lines.push('');
  lines.push('## Techniques used for the best plan/build');
  lines.push('- **Deterministic hashed-cell scatter**: per-cell xorshift seed + fixed random draw order; identical LOD0/LOD1 stream so LOD1 is a strict prefix (no popping/moving); no runtime RNG state.');
  lines.push('- **Biome masks from existing data only**: FmNoise stand/clump groves, shaped-DEM slope/elevation, urban building count, and the existing block-grid `Free` clearance test (road/water/trail/buildings).');
  lines.push('- **Merged batches, shared materials**: oaks append into `FmTex_*` via `FmTexAddVariant` (2 shared materials: bark + `Karera/Foliage` alpha-cutout leaves; no shadow pass for cards), zero extra GameObjects/colliders.');
  lines.push('- **Hard per-cell triangle budgets + density knob**: bounded Intel UHD cost, per-tile `oaks` tuning isolated to that tile (seeded by cell id), verified by `verify_fullmap_oaks.js` + `RunTiles` per-tile OAK audit.');
  lines.push('- **Asset pipeline in live Blender**: appended source oak objects from the open Blender session via MCP, baked transforms/base-centred pivots, split bark/leaf material slots, exported Y-up FBX to Unity and converted downscaled RGBA leaf/bark textures.');
  lines.push('');
  fs.writeFileSync(path.join(ROOT, mdPath), lines.join('\n'), 'utf8');
  console.log('wrote', mdPath);
}
process.exit(pass === 24 ? 0 : 1);
