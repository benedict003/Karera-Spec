// Extracts real farm-field polygons from the cached OSM XML extracts
// (osm_A1.xml .. osm_F4.xml) into a compact runtime JSON used by
// FullMapDressing to fill real fields with corn and tint tilled ground.
//
// Usage: node Tools/extract_fullmap_farmland.js [osmDir] [out.json]
//
// Projection is identical to Tools/verify_fullmap_osm.js / fullmap.bytes:
//   lon -> X = X0 + (lon-LON0)/(LON1-LON0)*(X1-X0)   (east)
//   lat -> Z = Z0 + (lat-LAT0)/(LAT1-LAT0)*(Z1-Z0)   (north)
//
// OSM has no corn/maize crop tag in this extract (only one crop=rice way),
// so fields come from real `landuse=farmland` outlines, and the crop class is
// derived from the terrain the field sits on (DEM in fullmap.bytes):
//   - `corn`    : upland fields above the paddy valley floor, flat or on the
//                 rolling-to-hilly slopes (elev >= CORN_ELEV, slope <=
//                 CORN_SLOPE). Quirino corn is rainfed upland corn: NVSU
//                 (2016) reports most corn areas on sloping land (province
//                 >2/3 slopes over 18 %), DA lists upland sloping and
//                 rolling-to-hilly corn agro-ecologies (16-32 % = 9-18 deg),
//                 so hills and mountain-side fields (250-500 m) count.
//   - `paddy`   : low flat valley-floor fields (rice / irrigated paddies),
//                 or any field explicitly tagged crop=rice.
//   - `farmland`: remaining fields: lowland fields outside the flat paddy
//                 band (valley floor, 4-12 deg) and very steep plots > 22 deg.
// Output (JsonUtility-friendly, no jagged arrays):
//   { kinds: ["corn","paddy","farmland"],
//     tiles: [ { tile:"A1", polys: [
//        { k, e, s, a, o:[x0,z0,x1,z1,...], h:[...holes...], hc:[verts per hole] }
//     ] } ] }
//   k = kind index, e = mean elevation (m), s = mean slope (deg), a = area m2.

'use strict';
const fs = require('fs');
const path = require('path');

const OSM_DIR = process.argv[2] || 'C:/Users/benedict/AppData/Local/Temp/opencode/';
const OUT = process.argv[3] || path.join(__dirname, '..', 'Assets', 'KareraSpec', 'Resources', 'Data', 'fullmap_farmland.json');
const BIN = path.join(__dirname, '..', 'Assets', 'KareraSpec', 'Resources', 'Data', 'fullmap.bytes');

const LON0 = 121.41811, LON1 = 121.61350;
const LAT0 = 16.45420, LAT1 = 16.71019;
const X0 = -10400, X1 = 10400, Z0 = -15234.96, Z1 = 13000;
const toW = (lon, lat) => [
  X0 + (lon - LON0) / (LON1 - LON0) * (X1 - X0),
  Z0 + (lat - LAT0) / (LAT1 - LAT0) * (Z1 - Z0),
];

const TILES = ['A1','A2','A3','A4','B1','B2','B3','B4','C1','C2','C3','C4','D1','D2','D3','D4','E1','E2','E3','E4','F1','F2','F3','F4'];
const KINDS = ['corn', 'paddy', 'farmland'];

// Crop classification thresholds (metres above sea level, degrees).
const CORN_ELEV = 150;        // upland above the flat paddy valley floor
const CORN_SLOPE = 22;        // rolling-to-hilly upland corn (9-18 deg typical, >22 deg cliffs)
const PADDY_ELEV = 150;       // flat valley floor
const PADDY_SLOPE = 4;

// ---------------- terrain DEM + road triangles from fullmap.bytes ----------------
function readFullMap(file) {
  const buf = fs.readFileSync(file);
  if (buf.toString('ascii', 0, 4) !== 'KFM1') throw new Error('not a KFM1 fullmap.bytes');
  let off = 12;
  const rI = () => { const v = buf.readInt32LE(off); off += 4; return v; };
  const rF = () => { const v = buf.readFloatLE(off); off += 4; return v; };
  const tiles = [];
  const roads = [];
  for (let t = 0; t < 24; t++) {
    const nx = rI(), ny = rI();
    const x0 = rF(), z0 = rF(), dx = rF(), dz = rF(), yMin = rF(), yRange = rF();
    const h = new Float32Array(nx * ny);
    for (let i = 0; i < nx * ny; i++) { h[i] = yMin + buf.readUInt16LE(off) / 65535 * yRange; off += 2; }
    tiles.push({ nx, ny, x0, z0, dx, dz, h });
    for (let l = 0; l < 4; l++) {
      const vc = rI(), tc = rI();
      const vOff = off; off += vc * 12;
      const tOff = off;
      if (l === 0) {
        for (let i = 0; i < tc; i++) {
          const ia = buf.readUInt32LE(tOff + i * 12), ib = buf.readUInt32LE(tOff + i * 12 + 4), ic = buf.readUInt32LE(tOff + i * 12 + 8);
          roads.push(
            buf.readFloatLE(vOff + ia * 12), buf.readFloatLE(vOff + ia * 12 + 8),
            buf.readFloatLE(vOff + ib * 12), buf.readFloatLE(vOff + ib * 12 + 8),
            buf.readFloatLE(vOff + ic * 12), buf.readFloatLE(vOff + ic * 12 + 8));
        }
      }
      off += tc * 12;
    }
    const nb = rI();
    for (let b = 0; b < nb; b++) { off += 8; const hn = buf[off++]; off += hn * 8; }
  }
  return { tiles, roads };
}

function makeHeightSampler(fm) {
  // tile rects: from the first tile's origin, 4 columns x 6 rows, 5200 m cells
  const TILE_W = 5200, TILE_H = 5200;
  return (x, z) => {
    const col = Math.max(0, Math.min(3, Math.floor((x - X0) / TILE_W)));
    const dNorth = Z1 - z;
    const row = dNorth < TILE_H * 5 ? Math.max(0, Math.min(4, Math.floor(Math.max(0, dNorth) / TILE_H))) : 5;
    const t = fm.tiles[row * 4 + col];
    if (!t) return 0;
    const fx = Math.max(0, Math.min(t.nx - 1.001, (x - t.x0) / t.dx));
    const fz = Math.max(0, Math.min(t.ny - 1.001, (z - t.z0) / t.dz));
    const ix = Math.floor(fx), iz = Math.floor(fz), tx = fx - ix, tz = fz - iz;
    const i00 = iz * t.nx + ix;
    const a = t.h[i00], b = t.h[i00 + 1], c = t.h[i00 + t.nx], d = t.h[i00 + t.nx + 1];
    return (a * (1 - tx) + b * tx) * (1 - tz) + (c * (1 - tx) + d * tx) * tz;
  };
}

function makeRoadDist(fm) {
  const CS = 150, grid = new Map();
  const r = fm.roads;
  for (let ti = 0; ti < r.length; ti += 6) {
    const mnx = Math.min(r[ti], r[ti + 2], r[ti + 4]), mxx = Math.max(r[ti], r[ti + 2], r[ti + 4]);
    const mnz = Math.min(r[ti + 1], r[ti + 3], r[ti + 5]), mxz = Math.max(r[ti + 1], r[ti + 3], r[ti + 5]);
    for (let ix = Math.floor(mnx / CS); ix <= Math.floor(mxx / CS); ix++)
      for (let iz = Math.floor(mnz / CS); iz <= Math.floor(mxz / CS); iz++) {
        const k = ix + ',' + iz; let a = grid.get(k); if (!a) { a = []; grid.set(k, a); } a.push(ti);
      }
  }
  function dSeg(px, pz, ax, az, bx, bz) {
    const vx = bx - ax, vz = bz - az, L = vx * vx + vz * vz;
    let t = L > 1e-9 ? ((px - ax) * vx + (pz - az) * vz) / L : 0;
    t = Math.max(0, Math.min(1, t));
    return Math.hypot(px - (ax + vx * t), pz - (az + vz * t));
  }
  return (px, pz) => {
    const cx = Math.floor(px / CS), cz = Math.floor(pz / CS);
    let best = 1e9;
    for (let dx = -1; dx <= 1; dx++) for (let dz = -1; dz <= 1; dz++) {
      const a = grid.get((cx + dx) + ',' + (cz + dz)); if (!a) continue;
      for (const ti of a) {
        let d = dSeg(px, pz, r[ti], r[ti + 1], r[ti + 2], r[ti + 3]);
        d = Math.min(d, dSeg(px, pz, r[ti + 2], r[ti + 3], r[ti + 4], r[ti + 5]));
        d = Math.min(d, dSeg(px, pz, r[ti + 4], r[ti + 5], r[ti], r[ti + 1]));
        if (d < best) best = d;
      }
    }
    return best;
  };
}

// -------- tiny streaming XML scanner (same as extract_fullmap_forests.js) --------
function parseXml(file) {
  const nodes = new Map();
  const ways = new Map();
  const rels = new Map();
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
  const out = [pts[0]];
  dp(pts.concat([pts[0]]), 0, pts.length, out);
  return out;
}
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
function pointInRing(ring, x, z) {
  let inside = false;
  for (let i = 0, j = ring.length - 1; i < ring.length; j = i++) {
    const xi = ring[i][0], zi = ring[i][1], xj = ring[j][0], zj = ring[j][1];
    if (((zi > z) !== (zj > z)) && (x < (xj - xi) * (z - zi) / (zj - zi) + xi)) inside = !inside;
  }
  return inside;
}

// -------- main --------
const fm = readFullMap(BIN);
const hAt = makeHeightSampler(fm);
const roadDist = makeRoadDist(fm);
const worldRect = [X0, Z0, X1, Z1];
const out = { kinds: KINDS, tiles: [] };
const totals = { byKind: {}, km2: 0, km2ByKind: {}, near40km2: 0, elevHist: new Array(12).fill(0), areaByElev: new Array(12).fill(0) };

for (const tile of TILES) {
  const file = path.join(OSM_DIR, `osm_${tile}.xml`);
  if (!fs.existsSync(file)) { console.log(`missing ${file}`); continue; }
  const { nodes, ways, rels } = parseXml(file);
  const polys = [];
  const pt = (id) => { const n = nodes.get(id); return n ? toW(n[0], n[1]) : null; };
  const isFarm = (t) => t.landuse === 'farmland';

  for (const [id, w] of ways) {
    if (!isFarm(w.tags)) continue;
    if (w.refs.length < 4) continue;
    const ring = w.refs.map(pt);
    if (ring.some(p => !p)) continue;
    if (ring[0][0] !== ring[ring.length - 1][0] || ring[0][1] !== ring[ring.length - 1][1]) ring.push(ring[0]);
    const bb = ringBBox(ring);
    if (!bboxOverlap(bb, worldRect)) continue;
    polys.push({ o: ring, h: [], crop: w.tags.crop || '' });
  }
  for (const [, rel] of rels) {
    if (!isFarm(rel.tags)) continue;
    const outer = [], inner = [];
    for (const m of rel.members) {
      if (m.type !== 'way') continue;
      const w = ways.get(m.ref); if (!w) continue;
      const ring = w.refs.map(pt);
      if (ring.some(p => !p)) continue;
      if (ring[0][0] !== ring[ring.length - 1][0] || ring[0][1] !== ring[ring.length - 1][1]) ring.push(ring[0]);
      (m.role === 'inner' ? inner : outer).push(ring);
    }
    const outerRings = stitchRings(outer).concat(outer.filter(r => r[0].join() === r[r.length - 1].join()));
    const innerRings = stitchRings(inner).concat(inner.filter(r => r[0].join() === r[r.length - 1].join()));
    const seen = new Set();
    for (const o of outerRings) {
      const key = o[0].join() + '|' + o.length;
      if (seen.has(key)) continue; seen.add(key);
      const bb = ringBBox(o);
      if (!bboxOverlap(bb, worldRect)) continue;
      const holes = innerRings.filter(h => bboxOverlap(ringBBox(h), bb) && ringArea(h) * ringArea(o) < 0);
      polys.push({ o, h: holes, crop: rel.tags.crop || '' });
    }
  }

  const kept = [];
  let areaSum = 0;
  for (const p of polys) {
    const o = simplify(p.o, 2.5);
    if (o.length < 4) continue;
    const h = p.h.map(r => simplify(r, 2.5)).filter(r => r.length >= 4);
    const area = Math.abs(ringArea(o)) - h.reduce((s, r) => s + Math.abs(ringArea(r)), 0);
    if (area < 400) continue;          // ignore scraps (< 400 m2)
    const bb = ringBBox(o);
    // sample DEM inside the outer ring bbox (grid step 40 m, inside outer, outside holes)
    let n = 0, eSum = 0, sSum = 0;
    for (let z = bb[1] + 20; z < bb[3]; z += 40) {
      for (let x = bb[0] + 20; x < bb[2]; x += 40) {
        if (!pointInRing(o, x, z)) continue;
        if (h.some(r => pointInRing(r, x, z))) continue;
        const e = hAt(x, z);
        const gx = (hAt(x + 15, z) - hAt(x - 15, z)) / 30, gz = (hAt(x, z + 15) - hAt(x, z - 15)) / 30;
        eSum += e; sSum += Math.atan(Math.hypot(gx, gz)) * 180 / Math.PI; n++;
      }
    }
    const e = n ? eSum / n : hAt((bb[0] + bb[2]) * 0.5, (bb[1] + bb[3]) * 0.5);
    const sl = n ? sSum / n : 0;
    // crop class from terrain evidence
    let kind;
    if (p.crop === 'rice') kind = 'paddy';
    else if (e >= CORN_ELEV && sl <= CORN_SLOPE) kind = 'corn';
    else if (e < PADDY_ELEV && sl <= PADDY_SLOPE) kind = 'paddy';
    else kind = 'farmland';
    const cx = (bb[0] + bb[2]) * 0.5, cz = (bb[1] + bb[3]) * 0.5;
    const rd = roadDist(cx, cz);
    areaSum += area;
    totals.km2 += area / 1e6;
    totals.km2ByKind[kind] = (totals.km2ByKind[kind] || 0) + area / 1e6;
    totals.byKind[kind] = (totals.byKind[kind] || 0) + 1;
    if (rd <= 40) totals.near40km2 += area / 1e6;
    const eb = Math.max(0, Math.min(11, Math.floor((e - 80) / 25)));
    totals.elevHist[eb]++; totals.areaByElev[eb] += area / 1e4;
    const flat = ring => { const a = []; for (const [x, z] of ring) a.push(Math.round(x * 10) / 10, Math.round(z * 10) / 10); return a; };
    kept.push({
      k: KINDS.indexOf(kind), e: Math.round(e * 10) / 10, s: Math.round(sl * 10) / 10, a: Math.round(area),
      o: flat(o), h: h.flatMap(flat), hc: h.map(r => r.length),
    });
  }
  out.tiles.push({ tile, polys: kept });
  const kb = {};
  for (const p of kept) { const k = KINDS[p.k]; kb[k] = (kb[k] || 0) + 1; }
  console.log(`${tile}: ${kept.length} fields, ${(areaSum / 1e6).toFixed(1)} km2  ${JSON.stringify(kb)}`);
}

fs.mkdirSync(path.dirname(OUT), { recursive: true });
fs.writeFileSync(OUT, JSON.stringify(out));
const size = fs.statSync(OUT).size;
console.log(`\nWrote ${OUT} (${(size / 1024).toFixed(1)} KB): ${Object.values(totals.byKind).reduce((a, b) => a + b, 0)} farm fields, ${totals.km2.toFixed(1)} km2`);
console.log('by kind:', JSON.stringify(totals.byKind), ' km2:', JSON.stringify(Object.fromEntries(Object.entries(totals.km2ByKind).map(([k, v]) => [k, +v.toFixed(2)]))));
console.log(`fields within 40 m of a road: ${totals.near40km2.toFixed(2)} km2`);
console.log('elev buckets (m, 25 m from 80): count', JSON.stringify(totals.elevHist));
console.log('elev buckets area ha:', JSON.stringify(totals.areaByElev.map(v => Math.round(v))));
