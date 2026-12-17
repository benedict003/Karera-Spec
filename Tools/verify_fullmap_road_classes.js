// Checks the FullMap road-width data and the minimap/overview road classes
// across all 24 quadrants (A1..F4). No scene needed: reads fullmap.bytes and
// Tools/fullmap_road_widths.json.
//   node Tools/verify_fullmap_road_classes.js
const fs = require('fs');
const path = require('path');

function kindOfWidth(w) {
  if (w >= 9.0) return '4-lane main';
  if (w >= 6.0) return '2-lane + bike';
  if (w >= 4.5) return '2-lane';
  return '1-lane';
}
// fullmap.bytes roads are drawn at ROAD_WIDTH_SCALE (convert_fullmap.js) of
// the real OSM width; the map class describes the real road, so the runtime
// measured widths are divided by it before classification. Config widths in
// fullmap_road_widths.json are already real and use kindOfWidth directly.
const VISUAL_WIDTH_SCALE = 0.36;

const widthsFile = path.join(__dirname, 'fullmap_road_widths.json');
const binFile = path.join(__dirname, '..', 'Assets', 'KareraSpec', 'Resources', 'Data', 'fullmap.bytes');
const widths = JSON.parse(fs.readFileSync(widthsFile, 'utf8'));
const tiles = Object.keys(widths).sort();
let issues = 0;
const expectedTiles = [];
for (const r of 'ABCDEF') for (let c = 1; c <= 4; c++) expectedTiles.push(r + c);

console.log('Road-width config quadrants: ' + tiles.length);
for (const id of expectedTiles) {
  const comps = widths[id];
  if (!comps) { console.log(`WARN ${id}: missing in fullmap_road_widths.json`); issues++; continue; }
  const counts = { '4-lane main': 0, '2-lane + bike': 0, '2-lane': 0, '1-lane': 0 };
  let bad = 0;
  for (const k of Object.keys(comps)) {
    const rec = comps[k];
    if (!Array.isArray(rec) || !(rec[0] > 0)) { bad++; continue; }
    counts[kindOfWidth(rec[0])]++;
  }
  if (bad) issues++;
  console.log(`${id}: ${Object.keys(comps).length} components | ` +
    Object.entries(counts).map(([k, v]) => `${k}=${v}`).join(' ') + (bad ? ` BAD=${bad}` : ''));
}

// Parse fullmap.bytes road layer per tile and classify triangles by shortest
// edge (source widths). Every quadrant must have triangles in sane ranges.
const buf = fs.readFileSync(binFile);
let off = 12;
const rI = () => { const v = buf.readInt32LE(off); off += 4; return v; };
const rF = () => { const v = buf.readFloatLE(off); off += 4; return v; };
const order = expectedTiles;
let totalTris = 0, badTris = 0, oddTris = 0;
const classTotal = { '4-lane main': 0, '2-lane + bike': 0, '2-lane': 0, '1-lane': 0 };
const perTile = {};
for (let ti = 0; ti < 24; ti++) {
  const nx = rI(), ny = rI(); rF(); rF(); rF(); rF(); rF(); rF();
  off += nx * ny * 2;
  let roadTris = 0;
  for (let l = 0; l < 4; l++) {
    const vc = rI(), tc = rI();
    const vOff = off; off += vc * 12; const tOff = off; off += tc * 12;
    if (l === 0) {
      for (let i = 0; i < tc; i++) {
        const ia = buf.readUInt32LE(tOff + i * 12);
        const ib = buf.readUInt32LE(tOff + i * 12 + 4);
        const ic = buf.readUInt32LE(tOff + i * 12 + 8);
        const p = k => [buf.readFloatLE(vOff + k * 12), buf.readFloatLE(vOff + k * 12 + 8)];
        const A = p(ia), B = p(ib), C = p(ic);
        const d = (a, b) => Math.hypot(a[0] - b[0], a[1] - b[1]);
        const w = Math.min(d(A, B), Math.min(d(B, C), d(C, A)));
        if (!(w > 0.05 && w <= 40)) { badTris++; continue; }
        if (w < 2.5 * VISUAL_WIDTH_SCALE || w > 25 * VISUAL_WIDTH_SCALE) oddTris++;
        classTotal[kindOfWidth(w / VISUAL_WIDTH_SCALE)]++;
        roadTris++; totalTris++;
      }
    }
  }
  perTile[order[ti]] = roadTris;
  if (roadTris === 0) { console.log(`FAIL ${order[ti]}: no road triangles`); issues++; }
  const nb = rI();
  for (let b = 0; b < nb; b++) { off += 8; const hn = buf[off++]; off += hn * 8; }
}
console.log('\nRuntime road triangles: ' + totalTris + ', degenerate/invalid widths: ' + badTris +
  ', odd (<2.5 m or >25 m junction/degenerate fan tris): ' + oddTris);
console.log('By map class: ' + Object.entries(classTotal).map(([k, v]) => `${k}=${v}`).join(' '));
const minTile = Object.entries(perTile).sort((a, b) => a[1] - b[1])[0];
console.log(`All 24 quadrants ${Object.values(perTile).every(v => v > 0) ? 'PASS' : 'FAIL'} (min ${minTile[0]}=${minTile[1]} tris)`);
if (badTris > 0) issues++;
console.log(issues === 0 ? 'ROADCLASS AUDIT: PASS' : `ROADCLASS AUDIT: FAIL (${issues} issues)`);
process.exit(issues === 0 ? 0 : 1);
