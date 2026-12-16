// FullMap building size + brand signage audit across all 24 quadrants.
//   node Tools/verify_fullmap_buildings.js [--md Docs/FullMapBuildingsPerTile.md]
// Checks each tile A1..F4:
//  - real OSM hull footprint sizes (median house ~58 m2, no unphysical giants)
//  - OSM utility tags (name/brand/building:levels/height) matched per tile
//  - brand_signs.json per-quadrant curated brand list non-empty + real atlas ids
//  - OSM height/level overrides within realistic bounds (<=18 m, <=6 storeys)
'use strict';
const fs = require('fs');
const path = require('path');
const ROOT = path.join(__dirname, '..');
const BIN = path.join(ROOT, 'Assets/KareraSpec/Resources/Data/fullmap.bytes');
const TAGS = path.join(ROOT, 'Assets/KareraSpec/Resources/Data/fullmap_building_tags.json');
const SIGNS = path.join(ROOT, 'Assets/KareraSpec/Resources/Data/brand_signs.json');
const mdIdx = process.argv.indexOf('--md');
const MD = mdIdx >= 0 ? process.argv[mdIdx + 1] : null;
const LON0 = 121.41811, LON1 = 121.61350, LAT0 = 16.45420, LAT1 = 16.71019;
const names = ['A1','A2','A3','A4','B1','B2','B3','B4','C1','C2','C3','C4','D1','D2','D3','D4','E1','E2','E3','E4','F1','F2','F3','F4'];
function tileAt(x, z) {
  const col = Math.max(0, Math.min(3, Math.floor((x + 10400) / 5200)));
  const row = z >= 7800 ? 0 : z >= 2600 ? 1 : z >= -2600 ? 2 : z >= -7800 ? 3 : z >= -13000 ? 4 : 5;
  return String.fromCharCode(65 + row) + (col + 1);
}
// --- read fullmap.bytes building hulls ---
const buf = fs.readFileSync(BIN);
let off = 12;
const rI = () => { const v = buf.readInt32LE(off); off += 4; return v; };
const rF = () => { const v = buf.readFloatLE(off); off += 4; return v; };
const hulls = names.map(() => []);
for (let t = 0; t < 24; t++) {
  const nx = rI(), ny = rI();
  rF(); rF(); rF(); rF(); rF(); rF();
  off += nx * ny * 2;
  for (let l = 0; l < 4; l++) {
    const vc = rI(), tc = rI();
    off += vc * 12 + tc * 12;
  }
  const nb = rI();
  for (let b = 0; b < nb; b++) {
    off += 8;
    const hn = buf[off++];
    const pts = [];
    let cx = 0, cz = 0, area2 = 0;
    for (let k = 0; k < hn; k++) {
      const x = buf.readFloatLE(off + k * 8), z = buf.readFloatLE(off + k * 8 + 4);
      pts.push([x, z]); cx += x; cz += z;
    }
    off += hn * 8;
    cx /= hn; cz /= hn;
    for (let k = 0; k < hn; k++) {
      const a = pts[k], b2 = pts[(k + 1) % hn];
      area2 += a[0] * b2[1] - b2[0] * a[1];
    }
    const area = Math.abs(area2) * 0.5;
    const tile = tileAt(cx, cz);
    hulls[names.indexOf(tile)].push({ cx, cz, area });
  }
}
// --- OSM tags & footprint matching (25 m centroid radius, same as runtime) ---
const tagDoc = JSON.parse(fs.readFileSync(TAGS, 'utf8'));
const tags = tagDoc.buildings || [];
const signDoc = JSON.parse(fs.readFileSync(SIGNS, 'utf8'));
const rectIds = new Set((signDoc.rects || []).map(r => r.id));
const quadMap = new Map((signDoc.quadrants || []).map(q => [q.tile, q.ids]));
const byTile = {};
for (const e of tags) {
  const t = e.tile || tileAt(e.wx, e.wz);
  (byTile[t] || (byTile[t] = [])).push(e);
}
const stats = {};
for (const t of names) {
  const list = hulls[names.indexOf(t)];
  const areas = list.map(h => h.area).sort((a, b) => a - b);
  const p50 = areas[Math.floor(areas.length / 2)] || 0;
  const p95 = areas[Math.floor(areas.length * 0.95)] || 0;
  const maxArea = areas[areas.length - 1] || 0;
  const tEntries = byTile[t] || [];
  let named = 0, branded = 0, levels = 0, maxOverrideH = 0, badHeights = 0, matched = 0;
  for (const e of tEntries) {
    if (e.name || e.brand) named++;
    if (e.brand || e.sign) branded++;
    if (e.levels) levels++;
    if (e.height) {
      maxOverrideH = Math.max(maxOverrideH, e.height);
      if (e.height > 18 || e.height < 2.8) badHeights++;
    }
    if (e.levels && (e.levels < 1 || e.levels > 6)) badHeights++;
    // nearest hull within 25 m?
    let best = 1e12;
    for (const h of list) { const dx = h.cx - e.wx, dz = h.cz - e.wz; const d = dx * dx + dz * dz; if (d < best) best = d; }
    if (best <= 25 * 25) matched++;
  }
  const qIds = quadMap.get(t) || [];
  const qMissing = qIds.filter(id => !rectIds.has(id));
  const signListOk = qIds.length > 0 && qMissing.length === 0;
  const ok = list.length > 0 && p50 >= 25 && p50 <= 180 && p95 <= 900 && maxArea < 6000 && badHeights === 0 && signListOk;
  stats[t] = { hulls: list.length, p50: +p50.toFixed(1), p95: +p95.toFixed(1), maxArea: +maxArea.toFixed(0), tagEntries: tEntries.length, matched, named, branded, levels, maxOverrideH: +maxOverrideH.toFixed(1), qBrands: qIds.length, ok };
  console.log(`${ok ? 'PASS' : 'FAIL'} ${t} hulls=${list.length} fpP50=${p50.toFixed(1)}m2 fpP95=${p95.toFixed(1)}m2 maxFp=${maxArea.toFixed(0)}m2 | osmTags=${tEntries.length} matched=${matched} named=${named} branded=${branded} levels=${levels} maxHeightTag=${maxOverrideH.toFixed(1)}m | curatedBrands=${qIds.length}`);
}
const passed = names.filter(t => stats[t].ok).length;
console.log(`BUILDINGS AUDIT: ${passed === 24 ? 'PASS' : 'FAIL'} (${passed}/24 quadrants)`);
if (MD) {
  const lines = [];
  lines.push('# FullMap buildings per quadrant (real size + brands)');
  lines.push('');
  lines.push('Generated by `node Tools/verify_fullmap_buildings.js --md Docs/FullMapBuildingsPerTile.md`.');
  lines.push('Footprints come from the OSM-derived 3MF hulls (1:1 metres); heights use real OSM `building:levels`/`height` when matched, otherwise the Quirino/Isabela low-rise footprint model (1–5 storeys, max 18 m). Brand/place signs are placed from OSM names/brands and per-tile curated real brands.');
  lines.push('');
  lines.push('| Tile | Hulls | Footprint p50 (m²) | p95 (m²) | Max (m²) | OSM tag entries | Matched ≤25 m | Named/branded | Levels tags | Max height tag (m) | Curated brands | Check |');
  lines.push('|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---|');
  for (const t of names) {
    const s = stats[t];
    lines.push(`| ${t} | ${s.hulls} | ${s.p50} | ${s.p95} | ${s.maxArea} | ${s.tagEntries} | ${s.matched} | ${s.named}/${s.branded} | ${s.levels} | ${s.maxOverrideH} | ${s.qBrands} | ${s.ok ? 'PASS' : 'FAIL'} |`);
  }
  lines.push('');
  lines.push(`**Result: ${passed}/24 PASS.** Runtime per-quadrant height/prefab/sign coverage is also gated in \`RoadGroundAudit.RunTiles\` (\`TILEAUDIT <tile> BLD ...\` and \`TILEAUDIT BRAND ...\`).`);
  lines.push('');
  fs.writeFileSync(path.join(ROOT, MD), lines.join('\n'));
  console.log('wrote', MD);
}
process.exit(passed === 24 ? 0 : 1);
