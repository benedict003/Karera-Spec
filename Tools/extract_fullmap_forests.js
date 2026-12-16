// Extracts real forest / woodland / park polygons from the cached OSM XML
// extracts (osm_A1.xml .. osm_F4.xml) into a compact runtime JSON used by
// FullMapDressing to place oaks where Google Maps shows forest.
//
// Usage: node Tools/extract_fullmap_forests.js [osmDir] [out.json]
//
// Projection is identical to Tools/verify_fullmap_osm.js (and fullmap.bytes):
//   lon -> X = X0 + (lon-LON0)/(LON1-LON0)*(X1-X0)   (east)
//   lat -> Z = Z0 + (lat-LAT0)/(LAT1-LAT0)*(Z1-Z0)   (north)
//
// Output (JsonUtility-friendly, no jagged arrays):
//   { projection, kinds: ["wood",...],
//     tiles: [ { tile:"A1", polys: [
//        { k, w, o:[x0,z0,x1,z1,...], h:[...all holes...], hc:[verts per hole] }
//     ] } ] }
//   k = kind index into `kinds`, w = forest weight 0..1, o = outer ring,
//   h = optional inner rings (holes). Coordinates are metres, 0.1 m rounded.

'use strict';
const fs = require('fs');
const path = require('path');

const OSM_DIR = process.argv[2] || 'C:/Users/benedict/AppData/Local/Temp/opencode/';
const OUT = process.argv[3] || path.join(__dirname, '..', 'Assets', 'KareraSpec', 'Resources', 'Data', 'fullmap_forests.json');

const LON0 = 121.41811, LON1 = 121.61350;
const LAT0 = 16.45420, LAT1 = 16.71019;
const X0 = -10400, X1 = 10400, Z0 = -15234.96, Z1 = 13000;
const toW = (lon, lat) => [
  X0 + (lon - LON0) / (LON1 - LON0) * (X1 - X0),
  Z0 + (lat - LAT0) / (LAT1 - LAT0) * (Z1 - Z0),
];

const TILES = ['A1','A2','A3','A4','B1','B2','B3','B4','C1','C2','C3','C4','D1','D2','D3','D4','E1','E2','E3','E4','F1','F2','F3','F4'];

// Forest-bearing tags -> [kind, weight]. Weight scales oak density inside.
const KINDS = [
  // [kind, weight, test]
  ['wood',   1.00, t => t.natural === 'wood'],
  ['forest', 1.00, t => t.landuse === 'forest'],
  ['scrub',  0.55, t => t.natural === 'scrub' || t.natural === 'heath'],
  ['park',   0.65, t => t.leisure === 'park' || t.leisure === 'garden'],
  ['orchard',0.45, t => t.landuse === 'orchard' || t.landuse === 'plant_nursery'],
  ['protected', 0.35, t => t.boundary === 'protected_area' || t.boundary === 'national_park' || t.landuse === 'conservation'],
];
function classify(tags) {
  for (const [k, w, test] of KINDS) if (test(tags)) return [k, w];
  return null;
}

// -------- tiny streaming XML scanner (nodes / ways / relations) --------
function parseXml(file) {
  const nodes = new Map();
  const ways = new Map();    // id -> { refs, tags, members? }
  const rels = new Map();    // id -> { tags, members: [{type,ref,role}] }
  const txt = fs.readFileSync(file, 'utf8');
  const lines = txt.split('\n');
  let cur = null;
  for (const line of lines) {
    const s = line.trim();
    if (s.startsWith('<node ')) {
      const id = /id="([^"]+)"/.exec(s); const la = /lat="([^"]+)"/.exec(s); const lo = /lon="([^"]+)"/.exec(s);
      if (id && la && lo) nodes.set(id[1], [parseFloat(lo[1]), parseFloat(la[1])]);
      cur = null;
    } else if (s.startsWith('<way ')) {
      const id = /id="([^"]+)"/.exec(s);
      cur = { type: 'way', id: id ? id[1] : '', refs: [], tags: {} };
    } else if (s.startsWith('<relation ')) {
      const id = /id="([^"]+)"/.exec(s);
      cur = { type: 'rel', id: id ? id[1] : '', members: [], tags: {} };
    } else if (s.startsWith('<nd ') && cur && cur.type === 'way') {
      const r = /ref="([^"]+)"/.exec(s);
      if (r) cur.refs.push(r[1]);
    } else if (s.startsWith('<member ') && cur && cur.type === 'rel') {
      const t = /type="([^"]+)"/.exec(s), r = /ref="([^"]+)"/.exec(s), ro = /role="([^"]*)"/.exec(s);
      if (t && r) cur.members.push({ type: t[1], ref: r[1], role: ro ? ro[1] : '' });
    } else if (s.startsWith('<tag ') && cur) {
      const k = /k="([^"]*)"/.exec(s), v = /v="([^"]*)"/.exec(s);
      if (k && v) cur.tags[k[1]] = v[1];
    } else if (s.startsWith('</way>') && cur && cur.type === 'way') {
      ways.set(cur.id, { refs: cur.refs, tags: cur.tags }); cur = null;
    } else if (s.startsWith('</relation>') && cur && cur.type === 'rel') {
      rels.set(cur.id, { members: cur.members, tags: cur.tags }); cur = null;
    }
  }
  return { nodes, ways, rels };
}

// -------- geometry helpers --------
function ringArea(ring) {
  let a = 0;
  for (let i = 0, j = ring.length - 1; i < ring.length; j = i++)
    a += (ring[j][0] * ring[i][1] - ring[i][0] * ring[j][1]);
  return a * 0.5;
}
function ringBBox(ring) {
  let mnx = 1e9, mnz = 1e9, mxx = -1e9, mxz = -1e9;
  for (const [x, z] of ring) { if (x < mnx) mnx = x; if (x > mxx) mxx = x; if (z < mnz) mnz = z; if (z > mxz) mxz = z; }
  return [mnx, mnz, mxx, mxz];
}
function bboxOverlap(a, b) { return a[0] <= b[2] && a[2] >= b[0] && a[1] <= b[3] && a[3] >= b[1]; }

// Douglas-Peucker (closed ring: keep first point, simplify the rest).
function simplify(ring, tol) {
  if (ring.length <= 4) return ring;
  function dp(pts, i0, i1, out) {
    let dmax = 0, idx = -1;
    const [ax, az] = pts[i0], [bx, bz] = pts[i1];
    const vx = bx - ax, vz = bz - az, L = Math.hypot(vx, vz);
    for (let i = i0 + 1; i < i1; i++) {
      const [px, pz] = pts[i];
      const d = L > 1e-9 ? Math.abs(vz * px - vx * pz + bx * az - bz * ax) / L : Math.hypot(px - ax, pz - az);
      if (d > dmax) { dmax = d; idx = i; }
    }
    if (dmax > tol && idx > 0) { dp(pts, i0, idx, out); dp(pts, idx, i1, out); } else out.push(pts[i1]);
  }
  const closed = ring[0][0] === ring[ring.length - 1][0] && ring[0][1] === ring[ring.length - 1][1];
  const pts = closed ? ring.slice(0, -1) : ring.slice();
  if (pts.length < 4) return ring;
  // rotate to start at the farthest pair-ish point (just use index 0) and wrap.
  const out = [pts[0]];
  dp(pts.concat([pts[0]]), 0, pts.length, out);
  return out;
}

// Stitch open ways into closed rings by shared endpoints.
function stitchRings(segments) {
  const rings = [];
  const used = new Array(segments.length).fill(false);
  for (let i = 0; i < segments.length; i++) {
    if (used[i]) continue;
    used[i] = true;
    let ring = segments[i].slice();
    let grown = true;
    while (grown && ring[0].join() !== ring[ring.length - 1].join()) {
      grown = false;
      for (let j = 0; j < segments.length; j++) {
        if (used[j]) continue;
        const s = segments[j];
        if (s[0].join() === ring[ring.length - 1].join()) { ring = ring.concat(s.slice(1)); used[j] = true; grown = true; }
        else if (s[s.length - 1].join() === ring[ring.length - 1].join()) { ring = ring.concat(s.slice(0, -1).reverse()); used[j] = true; grown = true; }
        else if (s[s.length - 1].join() === ring[0].join()) { ring = s.slice(0, -1).concat(ring); used[j] = true; grown = true; }
        else if (s[0].join() === ring[0].join()) { ring = s.slice(1).reverse().concat(ring); used[j] = true; grown = true; }
        if (grown) break;
      }
    }
    if (ring.length >= 4 && ring[0].join() === ring[ring.length - 1].join()) rings.push(ring);
  }
  return rings;
}

// -------- main --------
const worldRect = [X0, Z0, X1, Z1];
const out = { projection: { LON0, LON1, LAT0, LAT1, X0, X1, Z0, Z1 }, kinds: KINDS.map(k => k[0]), tiles: [] };
const totals = {};

for (const tile of TILES) {
  const file = path.join(OSM_DIR, `osm_${tile}.xml`);
  if (!fs.existsSync(file)) { console.log(`missing ${file}`); continue; }
  const { nodes, ways, rels } = parseXml(file);
  const polys = [];
  const usedWays = new Set();
  const pt = (id) => {
    const n = nodes.get(id);
    return n ? toW(n[0], n[1]) : null;
  };

  // 1. Tagged closed ways.
  for (const [id, w] of ways) {
    const cls = classify(w.tags);
    if (!cls) continue;
    if (w.refs.length < 4) continue;
    const ring = w.refs.map(pt);
    if (ring.some(p => !p)) continue;
    if (ring[0][0] !== ring[ring.length - 1][0] || ring[0][1] !== ring[ring.length - 1][1]) ring.push(ring[0]);
    const bb = ringBBox(ring);
    if (!bboxOverlap(bb, worldRect)) continue;
    polys.push({ k: cls[0], w: cls[1], o: ring, h: [] });
    usedWays.add(id);
  }

  // 2. Forest multipolygon relations (outer/inner member ways).
  for (const [, rel] of rels) {
    const cls = classify(rel.tags);
    if (!cls) continue;
    const outer = [], inner = [];
    for (const m of rel.members) {
      if (m.type !== 'way') continue;
      const w = ways.get(m.ref);
      if (!w) continue;
      const ring = w.refs.map(pt);
      if (ring.some(p => !p)) continue;
      if (ring[0][0] !== ring[ring.length - 1][0] || ring[0][1] !== ring[ring.length - 1][1]) ring.push(ring[0]);
      (m.role === 'inner' ? inner : outer).push(ring);
    }
    const outerRings = stitchRings(outer).concat(outer.filter(r => r[0].join() === r[r.length - 1].join()));
    const innerRings = stitchRings(inner).concat(inner.filter(r => r[0].join() === r[r.length - 1].join()));
    // de-dup stitched rings (concat can double closed members)
    const seen = new Set();
    for (const o of outerRings) {
      const key = o[0].join() + '|' + o.length;
      if (seen.has(key)) continue; seen.add(key);
      const bb = ringBBox(o);
      if (!bboxOverlap(bb, worldRect)) continue;
      const holes = innerRings.filter(h => bboxOverlap(ringBBox(h), bb) && ringArea(h) * ringArea(o) < 0);
      polys.push({ k: cls[0], w: cls[1], o, h: holes });
    }
  }

  // 3. Simplify + clip-check + quantise.
  const kept = [];
  let areaSum = 0;
  for (const p of polys) {
    const o = simplify(p.o, 2.0);
    if (o.length < 4) continue;
    const h = p.h.map(r => simplify(r, 2.0)).filter(r => r.length >= 4);
    const area = Math.abs(ringArea(o)) - h.reduce((s, r) => s + Math.abs(ringArea(r)), 0);
    if (area < 150) continue;   // ignore tiny scraps (< 150 m^2)
    areaSum += area;
    const flat = ring => { const a = []; for (const [x, z] of ring) a.push(Math.round(x * 10) / 10, Math.round(z * 10) / 10); return a; };
    kept.push({ k: p.k, w: p.w, o: flat(o), h: h.flatMap(flat), hc: h.map(r => r.length) });
  }
  out.tiles.push({ tile, polys: kept });
  totals[tile] = { polys: kept.length, km2: Math.round(areaSum / 1e4) / 100, byKind: {} };
  for (const p of kept) totals[tile].byKind[p.k] = (totals[tile].byKind[p.k] || 0) + 1;
  console.log(`${tile}: ${kept.length} forest polys, ${totals[tile].km2} km2  ${JSON.stringify(totals[tile].byKind)}`);
}

fs.mkdirSync(path.dirname(OUT), { recursive: true });
fs.writeFileSync(OUT, JSON.stringify(out));
const size = fs.statSync(OUT).size;
const totalKm2 = Object.values(totals).reduce((s, t) => s + t.km2, 0);
const totalPolys = Object.values(totals).reduce((s, t) => s + t.polys, 0);
console.log(`\nWrote ${OUT} (${(size / 1024).toFixed(1)} KB): ${totalPolys} polygons, ${totalKm2.toFixed(1)} km2 forest`);
