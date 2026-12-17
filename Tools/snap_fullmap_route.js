// Re-snaps the baked FullMap race-route elevations in tracks.json to the
// current road-top mesh in fullmap.bytes (nearest road triangle with height
// continuity between consecutive points, then a mild smoothing pass).
//
// Needed whenever fullmap.bytes is regenerated: the route polyline is static
// data, but its elevations must follow the drawn road or RoadGroundAudit's
// fullmap.routeOnRoad gate (|delta| <= 1 m) fails at re-solved junctions.
//
// Usage: node Tools/snap_fullmap_route.js [--dry]
'use strict';
const fs = require('fs');
const path = require('path');
const ROOT = path.join(__dirname, '..');
const BIN = path.join(ROOT, 'Assets/KareraSpec/Resources/Data/fullmap.bytes');
const TRACKS = path.join(ROOT, 'Assets/KareraSpec/Resources/Data/tracks.json');
const dry = process.argv.includes('--dry');

// ---- road triangles from fullmap.bytes ----
const buf = fs.readFileSync(BIN);
let off = 12;
const rI = () => { const v = buf.readInt32LE(off); off += 4; return v; };
const rF = () => { const v = buf.readFloatLE(off); off += 4; return v; };
const tris = [];
const landTiles = [];
for (let t = 0; t < 24; t++) {
  const nx = rI(), ny = rI(), x0 = rF(), z0 = rF(), dx = rF(), dz = rF(), ymin = rF(), yr = rF();
  const h = new Float32Array(nx * ny);
  for (let i = 0; i < h.length; i++) { h[i] = ymin + buf.readUInt16LE(off) / 65535 * yr; off += 2; }
  landTiles.push({ nx, ny, x0, z0, dx, dz, h });
  for (const L of ['Roads', 'Water', 'Parks', 'Trails']) {
    const nv = rI(), nt = rI();
    const verts = new Float32Array(nv * 3);
    for (let i = 0; i < nv * 3; i++) { verts[i] = buf.readFloatLE(off); off += 4; }
    if (L === 'Roads') {
      for (let i = 0; i < nt * 3; i += 3) {
        const a = buf.readInt32LE(off + i * 4) * 3, b = buf.readInt32LE(off + (i + 1) * 4) * 3, c = buf.readInt32LE(off + (i + 2) * 4) * 3;
        tris.push([verts[a], verts[a + 1], verts[a + 2], verts[b], verts[b + 1], verts[b + 2], verts[c], verts[c + 1], verts[c + 2]]);
      }
    }
    off += nt * 12;
  }
  const nb = rI();
  for (let i = 0; i < nb; i++) { off += 8; const hn = buf[off++]; off += hn * 8; }
}

const cell = 50; const grid = new Map();
tris.forEach((tr, i) => {
  const minx = Math.min(tr[0], tr[3], tr[6]) - 1, maxx = Math.max(tr[0], tr[3], tr[6]) + 1;
  const minz = Math.min(tr[2], tr[5], tr[8]) - 1, maxz = Math.max(tr[2], tr[5], tr[8]) + 1;
  for (let ix = Math.floor(minx / cell); ix <= Math.floor(maxx / cell); ix++)
    for (let iz = Math.floor(minz / cell); iz <= Math.floor(maxz / cell); iz++) {
      const k = ix + ',' + iz; let a = grid.get(k); if (!a) { a = []; grid.set(k, a); } a.push(i);
    }
});

function triSample(tr, px, pz) {
  const ax = tr[0], az = tr[2], bx = tr[3], bz = tr[5], cx2 = tr[6], cz2 = tr[8];
  const d1 = (px - bx) * (az - bz) - (ax - bx) * (pz - bz);
  const d2 = (px - cx2) * (bz - cz2) - (bx - cx2) * (pz - cz2);
  const d3 = (px - ax) * (cz2 - az) - (cx2 - ax) * (pz - az);
  const neg = d1 < 0 || d2 < 0 || d3 < 0, pos = d1 > 0 || d2 > 0 || d3 > 0;
  const den = (bx - ax) * (cz2 - az) - (cx2 - ax) * (bz - az);
  if (!(neg && pos)) {
    if (Math.abs(den) < 1e-6) return null;
    const v = ((px - ax) * (cz2 - az) - (cx2 - ax) * (pz - az)) / den;
    const w = ((bx - ax) * (pz - az) - (px - ax) * (bz - az)) / den;
    return { d: 0, y: tr[1] + (tr[4] - tr[1]) * v + (tr[7] - tr[1]) * w };
  }
  let bd = 1e9, bY = 0;
  const segs = [[tr[0], tr[1], tr[2], tr[3], tr[4], tr[5]], [tr[3], tr[4], tr[5], tr[6], tr[7], tr[8]], [tr[6], tr[7], tr[8], tr[0], tr[1], tr[2]]];
  for (const s of segs) {
    const vx = s[3] - s[0], vz = s[5] - s[2]; const L = vx * vx + vz * vz;
    let t = L > 1e-9 ? ((px - s[0]) * vx + (pz - s[2]) * vz) / L : 0; t = Math.max(0, Math.min(1, t));
    const qx = s[0] + vx * t, qz = s[2] + vz * t; const dd = (px - qx) ** 2 + (pz - qz) ** 2;
    if (dd < bd) { bd = dd; bY = s[1] + (s[4] - s[1]) * t; }
  }
  return { d: Math.sqrt(bd), y: bY };
}
function candidates(px, pz) {
  const cx = Math.floor(px / cell), cz = Math.floor(pz / cell);
  const out = []; const seen = new Set();
  for (let dx = -1; dx <= 1; dx++) for (let dz = -1; dz <= 1; dz++) {
    const a = grid.get((cx + dx) + ',' + (cz + dz)); if (!a) continue;
    for (const i of a) { if (seen.has(i)) continue; seen.add(i); const r = triSample(tris[i], px, pz); if (r && r.d < 8) out.push({ d: r.d, y: r.y }); }
  }
  return out;
}
function sampleTerrain(px, pz) {
  const col = Math.min(3, Math.max(0, Math.floor((px + 10400) / 5200)));
  const row = pz >= -13000 ? Math.min(4, Math.max(0, Math.floor((13000 - pz) / 5200))) : 5;
  const t = landTiles[row * 4 + col];
  let fx = (px - t.x0) / t.dx, fz = (pz - t.z0) / t.dz;
  fx = Math.max(0, Math.min(t.nx - 1.001, fx)); fz = Math.max(0, Math.min(t.ny - 1.001, fz));
  const ix = Math.floor(fx), iz = Math.floor(fz), tx = fx - ix, tz = fz - iz;
  const a = t.h[iz * t.nx + ix], b = t.h[iz * t.nx + ix + 1], c = t.h[(iz + 1) * t.nx + ix], d = t.h[(iz + 1) * t.nx + ix + 1];
  return (a + (b - a) * tx) + ((c + (d - c) * tx) - (a + (b - a) * tx)) * tz;
}

// ---- tracks.json: snap every point of the fullmap track ----
const jsonText = fs.readFileSync(TRACKS, 'utf8');
const data = JSON.parse(jsonText);
const track = (data.tracks || data).find(t => t.id === 'fullmap');
if (!track) { console.error('fullmap track not found'); process.exit(1); }
const pts = track.points;
const out = [];
let prevY = null, unmatched = 0, moved = 0, maxMove = 0;
for (const p of pts) {
  const cs = candidates(p.x, p.z);
  let best = null;
  for (const c of cs) {
    const score = c.d + (prevY === null ? 0 : 0.45 * Math.abs(c.y - prevY));
    if (!best || score < best.score) best = { ...c, score };
  }
  if (!best) { unmatched++; best = { d: 99, y: sampleTerrain(p.x, p.z) }; }
  prevY = best.y;
  out.push({ y: best.y, old: p.elevation });
}
// mild smoothing (same 3-point pass the original route bake used)
for (let pass = 0; pass < 2; pass++) {
  const ys = out.map(p => p.y);
  for (let i = 1; i < out.length - 1; i++) out[i].y = ys[i] * 0.5 + ys[i - 1] * 0.25 + ys[i + 1] * 0.25;
}
for (let i = 0; i < out.length; i++) {
  const nv = +out[i].y.toFixed(2);
  const d = Math.abs(nv - out[i].old);
  if (d > 0.01) moved++;
  if (d > maxMove) maxMove = d;
  pts[i].elevation = nv;
}

// Write back preserving formatting: replace the nth "elevation":<num> in
// document order (fullmap is the only track with points).
let n = 0;
const newText = jsonText.replace(/("elevation":\s*)(-?\d+(?:\.\d+)?)/g, (m, pre) => {
  if (n >= pts.length) return m;
  return pre + pts[n++].elevation.toFixed(2);
});
console.log(`route points=${pts.length} snapped=${pts.length - unmatched} unmatched=${unmatched} moved=${moved} maxMove=${maxMove.toFixed(2)}m`);
if (n !== pts.length) console.log(`WARN elevation fields replaced=${n} expected=${pts.length}`);
if (dry) console.log('dry run: tracks.json not written');
else { fs.writeFileSync(TRACKS, newText); console.log('wrote', TRACKS); }
