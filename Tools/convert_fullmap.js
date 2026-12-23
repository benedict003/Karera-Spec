// Converts the 24 TerraPrinter "karera-FULL-map-tiles" 3MF tiles into one
// compact runtime binary for Unity: Resources/Data/fullmap.bytes.
//
// Usage: node Tools/convert_fullmap.js "C:/path/to/karera-FULL-map-tiles.zip"
//        [output.bytes] [--stats out.json]
// Road widths come from Tools/fullmap_road_widths.json (per-tile OSM class /
// lanes / width audit overrides); unmatched tiny components use a calibrated
// raw-width fallback.
//
// Coordinate mapping (per layout.txt):
//   - 24 tiles A1..F4, 4 columns (west->east) x 6 rows (north->south).
//   - 1 mm = 26 m horizontally, vertical exaggeration 1.7x, base elevation 51 m
//     at printed z = 5 mm (5 mm base slab): elevation_m = 51 + (z_mm - 5) * 26 / 1.7
//   - tile local (x,y) in [-100,100] mm (row F y in [-42.98,42.98]); four
//     columns centred at x = -300,-100,100,300 mm; rows A..E centred at
//     y = 400,200,0,-200,-400 mm; row F centre -542.98 mm (top edge flush with
//     row E bottom).
//   - world X east, Z north, Y up (metres, 1:1 real scale).
//
// Output binary (little-endian):
//   magic "KFM1", int32 version(2), int32 tileCount(24)
//   per tile:
//     int32 nx, ny; float x0,z0,dx,dz; float yMin,yRange;
//     uint16 heights[ny*nx]  (row-major, row 0 = south edge, col 0 = west edge)
//     for each overlay layer [Roads, Water, Parks, Trails]:
//       int32 vertCount, int32 triCount; float verts[vertCount*3];
//       uint32 indices[triCount*3]
//     int32 buildingCount;
//       per building: float baseY, topY; uint8 hullN; float hullXZ[hullN*2]

'use strict';
const fs = require('fs');
const zlib = require('zlib');

const MODEL_DIR = 'C:/Users/benedict/AppData/Local/Temp/opencode/tiles_extracted/';
const IN_ZIP = process.argv[2] || 'C:/Users/benedict/Downloads/karera-FULL-map-tiles.zip';
const OUT_BIN = process.argv[3] && !process.argv[3].startsWith('--')
  ? process.argv[3]
  : 'D:/Racing_Game/Assets/KareraSpec/Resources/Data/fullmap.bytes';
let STATS_OUT = null;
for (let i = 0; i < process.argv.length; i++) {
  if (process.argv[i] === '--stats' && process.argv[i + 1]) STATS_OUT = process.argv[i + 1];
}

const ORDER = ['A1','A2','A3','A4','B1','B2','B3','B4','C1','C2','C3','C4','D1','D2','D3','D4','E1','E2','E3','E4','F1','F2','F3','F4'];
const ELEV_BASE = 51.0, MM_H = 26.0, VE = 1.7, VSCALE = MM_H / VE;
const elevOf = zmm => ELEV_BASE + (zmm - 5.0) * VSCALE;
// Print widths are exaggerated for FDM visibility (median 0.5 mm = 13 m).
// Real target widths per road component come from OpenStreetMap class/lanes/
// width tags (Tools/fullmap_road_widths.json, produced by the per-tile OSM
// audit); unmatched components use a calibrated raw-width fallback.
let ROAD_WIDTH_OVERRIDES = {};
try {
  ROAD_WIDTH_OVERRIDES = JSON.parse(fs.readFileSync(require('path').join(__dirname, 'fullmap_road_widths.json'), 'utf8'));
} catch (e) { ROAD_WIDTH_OVERRIDES = {}; }
const ROAD_WIDTH_MIN = 3.5, ROAD_WIDTH_MAX = 16.0;
// Visual carriageway scale. Default 1.0 = real OSM/Google-Maps lane widths
// (cars, props and camera are 1:1 too). The centreline and length are never
// changed; a debug run can still narrow the drawn width with
// ROAD_WIDTH_SCALE=0.5 node Tools/convert_fullmap.js ...
const ROAD_WIDTH_SCALE = Math.max(0.3, Math.min(1.5, parseFloat(process.env.ROAD_WIDTH_SCALE || '1.0') || 1.0));
function fallbackRoadWidth(rawM) {
  if (rawM <= 11.8) return 4.0;   // service / alleys
  if (rawM <= 13.4) return 5.4;   // residential / unclassified
  if (rawM <= 15.0) return 6.1;
  if (rawM <= 16.4) return 6.2;   // tertiary
  if (rawM <= 19.2) return 6.8;   // secondary
  if (rawM <= 22.0) return 7.2;   // primary
  if (rawM <= 25.0) return 10.4;  // trunk
  return Math.max(10.0, Math.min(ROAD_WIDTH_MAX, rawM * 0.5));
}
let overrideHits = 0, overrideMiss = 0;

// ---------------- tiny ZIP reader (stored/deflated) ----------------
function readZipBuf(buf) {
  let eocd = -1;
  for (let i = buf.length - 22; i >= Math.max(0, buf.length - 22 - 65536); i--) {
    if (buf.readUInt32LE(i) === 0x06054b50) { eocd = i; break; }
  }
  if (eocd < 0) throw new Error('zip: EOCD not found');
  const count = buf.readUInt16LE(eocd + 10);
  const cdOff = buf.readUInt32LE(eocd + 16);
  const entries = {};
  let p = cdOff;
  for (let i = 0; i < count; i++) {
    if (buf.readUInt32LE(p) !== 0x02014b50) throw new Error('zip: bad central dir at ' + p);
    const method = buf.readUInt16LE(p + 10);
    const compSize = buf.readUInt32LE(p + 20);
    const nameLen = buf.readUInt16LE(p + 28), extraLen = buf.readUInt16LE(p + 30), commentLen = buf.readUInt16LE(p + 32);
    const localOff = buf.readUInt32LE(p + 42);
    const name = buf.toString('utf8', p + 46, p + 46 + nameLen);
    entries[name] = { method, compSize, localOff };
    p += 46 + nameLen + extraLen + commentLen;
  }
  return { buf, entries };
}
function zipExtract(zip, name) {
  const e = zip.entries[name];
  if (!e) return null;
  const p = e.localOff, buf = zip.buf;
  if (buf.readUInt32LE(p) !== 0x04034b50) throw new Error('zip: bad local header');
  const nameLen = buf.readUInt16LE(p + 26), extraLen = buf.readUInt16LE(p + 28);
  const data = buf.subarray(p + 30 + nameLen + extraLen, p + 30 + nameLen + extraLen + e.compSize);
  if (e.method === 0) return data;
  if (e.method === 8) return zlib.inflateRawSync(data);
  throw new Error('zip: unsupported compression method ' + e.method);
}

// ---------------- 3MF parsing ----------------
function getObj(xml, substr) {
  const re = /<object\b[^>]*>([\s\S]*?)<\/object>/g;
  let m;
  while ((m = re.exec(xml))) {
    const head = m[0].slice(0, m[0].indexOf('>'));
    if (head.includes(substr)) return m[1];
  }
  return null;
}
function parseMesh(body) {
  const vs = [], tris = [];
  let m;
  const vre = /<vertex\s+x="([^"]+)"\s+y="([^"]+)"\s+z="([^"]+)"/g;
  while ((m = vre.exec(body))) vs.push([+m[1], +m[2], +m[3]]);
  const tre = /<triangle\s+v1="(\d+)"\s+v2="(\d+)"\s+v3="(\d+)"/g;
  while ((m = tre.exec(body))) tris.push([+m[1], +m[2], +m[3]]);
  return { vs, tris };
}
function tileCenterMm(idx) {
  const ci = idx % 4, ri = Math.floor(idx / 4);
  return [-300 + ci * 200, ri < 5 ? 400 - ri * 200 : -542.98];
}

// Extract top surface triangles from a flat layer mesh. Top triangles are
// detected in the ORIGINAL mesh coordinates (before optional width scaling)
// so scaled road skirts/sides can never be misclassified as top faces.
// When vertexAttr is supplied (road layers), a parallel per-triangle skin
// array is returned: { kind, corners:[{lf,lon,width,kind} x3] } aligned 1:1
// with the emitted index triples, built from the exact ribbon stations.
function extractTopMeshFromVerts(vs, tris, cx, cy, posByIndex, prefiltered, vertexAttr) {
  const map = new Map(), outV = [], outI = [];
  const skin = vertexAttr ? [] : null;
  let skinFallback = 0;
  const add = idx => {
    const q = posByIndex ? posByIndex[idx] : vs[idx];
    const wx = (cx + q[0]) * MM_H, wy = elevOf(q[2]), wz = (cy + q[1]) * MM_H;
    const k = wx.toFixed(2) + ',' + wy.toFixed(2) + ',' + wz.toFixed(2);
    let id = map.get(k);
    if (id === undefined) { id = outV.length / 3; map.set(k, id); outV.push(wx, wy, wz); }
    return id;
  };
  for (const [a, b, c] of tris) {
    if (!prefiltered) {
      const A = vs[a], B = vs[b], C = vs[c];
      const nz = (B[0] - A[0]) * (C[1] - A[1]) - (B[1] - A[1]) * (C[0] - A[0]);
      if (nz <= 1e-9) continue;
    }
    const ia = add(a), ib = add(b), ic = add(c);
    if (ia !== ib && ib !== ic && ia !== ic) {
      outI.push(ia, ib, ic);
      if (skin) {
        const A = vertexAttr.get(a), B = vertexAttr.get(b), C = vertexAttr.get(c);
        if (A && B && C) {
          skin.push({ kind: A.kind, corners: [A, B, C] });
        } else {
          // Defensive fallback: geometric lateral/longitudinal frame (plain).
          const qa = posByIndex ? posByIndex[a] : vs[a];
          const qb = posByIndex ? posByIndex[b] : vs[b];
          const qc = posByIndex ? posByIndex[c] : vs[c];
          const wx = i => (cx + i[0]) * MM_H, wz = i => (cy + i[1]) * MM_H;
          const ax = wx(qa), az = wz(qa), bx = wx(qb), bz = wz(qb), cxw = wx(qc), czw = wz(qc);
          const l01 = Math.hypot(bx - ax, bz - az), l12 = Math.hypot(cxw - bx, czw - bz), l20 = Math.hypot(ax - cxw, az - czw);
          let e0, e1, e2, sl;
          if (l01 <= l12 && l01 <= l20) { e0 = 0; e1 = 1; e2 = 2; sl = l01; }
          else if (l12 <= l01 && l12 <= l20) { e0 = 1; e1 = 2; e2 = 0; sl = l12; }
          else { e0 = 2; e1 = 0; e2 = 1; sl = l20; }
          const px = [ax, bx, cxw], pz = [az, bz, czw];
          const nlx = sl > 1e-6 ? (px[e1] - px[e0]) / sl : 1, nlz = sl > 1e-6 ? (pz[e1] - pz[e0]) / sl : 0;
          const lfs = [0, 0, 0]; lfs[e0] = 0; lfs[e1] = 1;
          lfs[e2] = sl > 1e-6 ? ((px[e2] - px[e0]) * nlx + (pz[e2] - pz[e0]) * nlz) / sl : 0;
          let tx = -nlz, tz = nlx;
          if (tx < -1e-5 || (Math.abs(tx) <= 1e-5 && tz < 0)) { tx = -tx; tz = -tz; }
          const w = Math.max(0.5, Math.min(8, sl));
          const corners = [0, 1, 2].map(k => ({ lf: Math.max(0, Math.min(1, lfs[k])), lon: px[k] * tx + pz[k] * tz, width: w, kind: 0 }));
          skin.push({ kind: 0, corners });
          skinFallback++;
        }
      }
    }
  }
  if (skin) extractTopMeshFromVerts.lastSkinFallback = skinFallback;
  return skin
    ? { verts: new Float32Array(outV), tris: new Uint32Array(outI), skin }
    : { verts: new Float32Array(outV), tris: new Uint32Array(outI) };
}

// Road ribbon preparation: component-wise width normalization (OSM class
// overrides) + station extraction for the global altitude/seam solver.
// Standard TerraPrinter ribbon components start with an 8-vertex cap block
// (4 top corners + 4 bottom corners), followed by 4-vertex stations (2 top
// edge + 2 bottom). Top/bottom blocks are identified by height + top-triangle
// topology so both orientations are handled.
const ROAD_COMPONENTS = [];
// Per-tile road ribbon skin attributes keyed by ORIGINAL source vertex index:
// { lf (0 edge A .. 1 edge B), lon (centreline arc length, m), width (drawn
// carriageway width, m), kind (0 Lane1, 1 TwoLane, 2 TwoLaneBike, 3 FourLane) }.
const ROAD_VERTEX_ATTR = Array.from({ length: 24 }, () => new Map());
let roadOrientationSwaps = 0;
function extractRoads(body, cx, cy, tileId, tileIdx) {
  if (!body) return { empty: true, cx, cy, tileId, tileIdx };
  const { vs, tris } = parseMesh(body);
  const n = vs.length;
  const par = new Int32Array(n);
  for (let i = 0; i < n; i++) par[i] = i;
  const find = a => { while (par[a] !== a) { par[a] = par[par[a]]; a = par[a]; } return a; };
  for (const [a, b, c] of tris) {
    let ra = find(a), rb = find(b), rc = find(c);
    if (ra !== rb) par[rb] = ra;
    ra = find(a);
    if (ra !== rc) par[rc] = ra;
  }
  const comps = new Map();
  for (let i = 0; i < n; i++) {
    const r = find(i);
    let c = comps.get(r);
    if (!c) { c = []; comps.set(r, c); }
    c.push(i);
  }
  const topTris = tris.filter(([a, b, c]) => {
    const A = vs[a], B = vs[b], C = vs[c];
    return (B[0] - A[0]) * (C[1] - A[1]) - (B[1] - A[1]) * (C[0] - A[0]) > 1e-9;
  });
  const edgeThirds = new Map();
  const addEdgeThird = (a, b, c) => {
    const k = a < b ? ((a >>> 0) * 4294967296 + b) : ((b >>> 0) * 4294967296 + a);
    let arr = edgeThirds.get(k);
    if (!arr) { arr = []; edgeThirds.set(k, arr); }
    arr.push(c);
  };
  for (const [a, b, c] of topTris) { addEdgeThird(a, b, c); addEdgeThird(b, c, a); addEdgeThird(c, a, b); }

  const scaled = new Array(n);
  const topClass = new Uint8Array(n);
  let skippedSmall = 0, skippedVerts = 0;
  const tileOverrides = ROAD_WIDTH_OVERRIDES[tileId] || null;
  for (const vi of comps.values()) {
    vi.sort((a, b) => a - b);
    const contiguous = vi[vi.length - 1] - vi[0] + 1 === vi.length;
    if (!contiguous || vi.length % 4 !== 0 || vi.length < 8) {
      skippedSmall++; skippedVerts += vi.length;
      for (const i of vi) scaled[i] = vs[i];
      continue;
    }
    for (const i of vi) topClass[i] = 2;
    const qf = vi.slice(0, 4).map(i => vs[i]).sort((a, b) => b[2] - a[2]);
    const ql = vi.slice(vi.length - 4).map(i => vs[i]).sort((a, b) => b[2] - a[2]);
    const key = ((cx + (qf[0][0] + qf[1][0]) * 0.5) * MM_H).toFixed(1) + ',' +
                ((cy + (qf[0][1] + qf[1][1]) * 0.5) * MM_H).toFixed(1) + '>' +
                ((cx + (ql[0][0] + ql[1][0]) * 0.5) * MM_H).toFixed(1) + ',' +
                ((cy + (ql[0][1] + ql[1][1]) * 0.5) * MM_H).toFixed(1);
    let rawMed = 0, rawCnt = 0;
    for (let s = 8; s < vi.length; s += 4) {
      const g = vi.slice(s, s + 4).sort((a, b) => vs[b][2] - vs[a][2]);
      rawMed += Math.hypot(vs[g[0]][0] - vs[g[1]][0], vs[g[0]][1] - vs[g[1]][1]) * MM_H; rawCnt++;
    }
    rawMed = rawCnt ? rawMed / rawCnt : 13.0;
    let targetW, cls = 'unclassified';
    const entry = tileOverrides ? tileOverrides[key] : undefined;
    if (entry !== undefined) {
      if (Array.isArray(entry)) { targetW = entry[0]; cls = entry[1] || 'unclassified'; }
      else targetW = entry;
      overrideHits++;
    } else { targetW = fallbackRoadWidth(rawMed); overrideMiss++; }
    // targetW stays the REAL OSM width (audit metadata); only the drawn
    // carriageway below is scaled by ROAD_WIDTH_SCALE.
    targetW = Math.max(ROAD_WIDTH_MIN, Math.min(ROAD_WIDTH_MAX, targetW));

    const applyPair = (ia, ib) => {
      const A = vs[ia], B = vs[ib];
      const mx = (A[0] + B[0]) * 0.5, my = (A[1] + B[1]) * 0.5;
      const wM = Math.hypot(A[0] - B[0], A[1] - B[1]) * MM_H;
      const keepWide = (wM > 25.0 ? Math.min(ROAD_WIDTH_MAX, Math.max(10.0, wM * 0.5)) : targetW) * ROAD_WIDTH_SCALE;
      const sc = (wM > 0.01 && wM <= 40) ? keepWide / wM : 1;
      scaled[ia] = [mx + (A[0] - mx) * sc, my + (A[1] - my) * sc, A[2]];
      scaled[ib] = [mx + (B[0] - mx) * sc, my + (B[1] - my) * sc, B[2]];
    };

    const stations = [];
    const addPairStation = (ia, ib) => {
      const A = vs[ia], B = vs[ib];
      const mx = (A[0] + B[0]) * 0.5, my = (A[1] + B[1]) * 0.5, mz = (A[2] + B[2]) * 0.5;
      stations.push({ ia, ib, pt: [(cx + mx) * MM_H, elevOf(mz), (cy + my) * MM_H] });
    };

    // --- first 8 vertices: cap block (4 top corners + 4 bottom corners) ---
    const first8 = vi.slice(0, 8);
    const ordered8 = first8.slice().sort((a, b) => vs[b][2] - vs[a][2]);
    const top4 = ordered8.slice(0, 4);
    const bot4 = ordered8.slice(4);
    for (const i of top4) topClass[i] = 1;
    const posOf = new Map(vi.map((v, k) => [v, k]));
    let conn = null;
    for (let i = 0; i < 4 && !conn; i++) for (let j = i + 1; j < 4 && !conn; j++) {
      const a = top4[i], b = top4[j];
      const k = a < b ? ((a >>> 0) * 4294967296 + b) : ((b >>> 0) * 4294967296 + a);
      const arr = edgeThirds.get(k);
      if (arr && arr.some(c => posOf.has(c) && posOf.get(c) >= 8)) conn = [a, b];
    }
    if (conn) {
      const startPair = top4.filter(v => v !== conn[0] && v !== conn[1]);
      if (startPair.length === 2) { applyPair(startPair[0], startPair[1]); addPairStation(startPair[0], startPair[1]); }
      applyPair(conn[0], conn[1]); addPairStation(conn[0], conn[1]);
    } else {
      const t = top4.map(v => vs[v]);
      const d = (p, q) => Math.hypot(p[0] - q[0], p[1] - q[1]);
      const e = [[0,1],[0,2],[0,3],[1,2],[1,3],[2,3]].map(([a,b])=>({a,b,d:d(t[a],t[b])})).sort((x,y)=>x.d-y.d);
      const a1 = e[0].a, b1 = e[0].b;
      const rem = [0,1,2,3].filter(k => k !== a1 && k !== b1);
      const e2 = e.find(x => (x.a === rem[0] && x.b === rem[1]) || (x.a === rem[1] && x.b === rem[0]));
      applyPair(top4[a1], top4[b1]); addPairStation(top4[a1], top4[b1]);
      applyPair(top4[e2.a], top4[e2.b]); addPairStation(top4[e2.a], top4[e2.b]);
    }
    for (const i of bot4) scaled[i] = vs[i];

    // --- remaining stations: groups of 4 (2 top edge + 2 bottom) ---
    for (let s = 8; s < vi.length; s += 4) {
      const g = vi.slice(s, s + 4);
      const q = g.map(i => ({ i, p: vs[i] })).sort((a, b) => b.p[2] - a.p[2]);
      topClass[q[0].i] = 1; topClass[q[1].i] = 1;
      applyPair(q[0].i, q[1].i);
      scaled[q[2].i] = q[2].p; scaled[q[3].i] = q[3].p;
      addPairStation(q[0].i, q[1].i);
    }
    if (stations.length >= 2) {
      let len = 0;
      for (let i = 1; i < stations.length; i++) len += Math.hypot(stations[i].pt[0] - stations[i - 1].pt[0], stations[i].pt[2] - stations[i - 1].pt[2]);
      // Consistent cross-section orientation along the ribbon (edge A stays
      // on the same side) so lateral coordinates never twist between stations.
      for (let k = 1; k < stations.length; k++) {
        const prev = stations[k - 1], cur = stations[k];
        const pA = scaled[prev.ia], pB = scaled[prev.ib];
        const cA = scaled[cur.ia], cB = scaled[cur.ib];
        if ((cA[0] - cB[0]) * (pA[0] - pB[0]) + (cA[1] - cB[1]) * (pA[1] - pB[1]) < 0) {
          const tmp = cur.ia; cur.ia = cur.ib; cur.ib = tmp;
          roadOrientationSwaps++;
        }
      }
      // Skin attributes: lf 0/1 on the two ribbon edges, lon = cumulative
      // centreline arc length (station midpoints), width = drawn carriageway
      // width, kind = FullMapMapStyle.KindOfWidth(drawnWidth) class.
      const stW = stations.map(st => {
        const A = scaled[st.ia], B = scaled[st.ib];
        return Math.hypot(A[0] - B[0], A[1] - B[1]) * MM_H;
      });
      const sortedW = stW.slice().sort((a, b) => a - b);
      const medW = sortedW[sortedW.length >> 1] || 1;
      const realW = medW / ROAD_WIDTH_SCALE;
      const kind = realW >= 9.0 ? 3 : realW >= 6.0 ? 2 : realW >= 4.5 ? 1 : 0;
      const attrMap = ROAD_VERTEX_ATTR[tileIdx];
      let lon = 0;
      for (let k = 0; k < stations.length; k++) {
        const st = stations[k];
        if (k > 0) {
          const pp = stations[k - 1].pt, cp = st.pt;
          lon += Math.hypot(cp[0] - pp[0], cp[2] - pp[2]);
        }
        const w = Math.max(0.5, stW[k]);
        attrMap.set(st.ia, { lf: 0, lon, width: w, kind });
        attrMap.set(st.ib, { lf: 1, lon, width: w, kind });
        st.skinLon = lon; st.skinKind = kind;
      }
      ROAD_COMPONENTS.push({ tile: tileId, tileIdx, cx, cy, scaled, stations, width: targetW, cls, len });
    }
  }
  const cleanTopTris = topTris.filter(([a, b, c]) => topClass[a] !== 2 && topClass[b] !== 2 && topClass[c] !== 2);
  if (skippedSmall) console.log('SKIPCOMP', tileId, 'n=' + skippedSmall, 'verts=' + skippedVerts);
  return { vs, topTris: cleanTopTris, scaled, cx, cy, tileId, tileIdx };
}

function extractTopMesh(body, cx, cy) {
  if (!body) return { verts: new Float32Array(0), tris: new Uint32Array(0) };
  const { vs, tris } = parseMesh(body);
  return extractTopMeshFromVerts(vs, tris, cx, cy, null);
}

function cross(o, a, b) { return (a[0] - o[0]) * (b[1] - o[1]) - (a[1] - o[1]) * (b[0] - o[0]); }
function convexHull(points) {
  const pts = points.map(p => [p[0], p[1]]).sort((a, b) => a[0] - b[0] || a[1] - b[1]);
  const uniq = [];
  for (const p of pts) {
    if (!uniq.length || Math.hypot(p[0] - uniq[uniq.length - 1][0], p[1] - uniq[uniq.length - 1][1]) > 1e-4) uniq.push(p);
  }
  if (uniq.length <= 2) return uniq;
  const lower = [];
  for (const p of uniq) { while (lower.length >= 2 && cross(lower[lower.length - 2], lower[lower.length - 1], p) <= 0) lower.pop(); lower.push(p); }
  const upper = [];
  for (let i = uniq.length - 1; i >= 0; i--) { const p = uniq[i]; while (upper.length >= 2 && cross(upper[upper.length - 2], upper[upper.length - 1], p) <= 0) upper.pop(); upper.push(p); }
  lower.pop(); upper.pop();
  return lower.concat(upper);
}
function polyArea(poly) {
  let a = 0;
  for (let i = 0; i < poly.length; i++) { const p = poly[i], q = poly[(i + 1) % poly.length]; a += p[0] * q[1] - q[0] * p[1]; }
  return Math.abs(a) * 0.5;
}
function extractBuildings(body, cx, cy) {
  if (!body) return { buildings: [], skipped: 0 };
  const { vs, tris } = parseMesh(body);
  const n = vs.length;
  const par = new Int32Array(n);
  for (let i = 0; i < n; i++) par[i] = i;
  const find = a => { while (par[a] !== a) { par[a] = par[par[a]]; a = par[a]; } return a; };
  for (const [a, b, c] of tris) {
    let ra = find(a), rb = find(b), rc = find(c);
    if (ra !== rb) par[rb] = ra;
    ra = find(a);
    if (ra !== rc) par[rc] = ra;
  }
  const comps = new Map();
  for (let i = 0; i < n; i++) {
    const r = find(i);
    let c = comps.get(r);
    if (!c) { c = { vi: [] }; comps.set(r, c); }
    c.vi.push(i);
  }
  const out = [];
  let skipped = 0;
  for (const c of comps.values()) {
    if (c.vi.length < 4) { skipped++; continue; }
    let minz = 1e9, maxz = -1e9;
    const pts = [];
    for (const i of c.vi) {
      const p = vs[i];
      if (p[2] < minz) minz = p[2];
      if (p[2] > maxz) maxz = p[2];
      pts.push([p[0], p[1]]);
    }
    const seen = new Set(), uniq = [];
    for (const p of pts) { const k = p[0].toFixed(2) + ',' + p[1].toFixed(2); if (!seen.has(k)) { seen.add(k); uniq.push(p); } }
    const hull = convexHull(uniq);
    const area = polyArea(hull) * MM_H * MM_H;
    const hM = (maxz - minz) * VSCALE;
    if (hull.length < 3 || area < 6 || area > 200000 || hM < 1.5) { skipped++; continue; }
    out.push({
      baseY: elevOf(minz) - 0.6,
      topY: elevOf(maxz),
      hull: hull.map(p => [(cx + p[0]) * MM_H, (cy + p[1]) * MM_H]),
    });
  }
  return { buildings: out, skipped };
}

// ---------------------------------------------------------------------------
// Global road altitude / seam solver + terrain conformity
// ---------------------------------------------------------------------------
function tileBoundsW(idx) {
  const ci = idx % 4, ri = Math.floor(idx / 4);
  const xc = -300 + ci * 200, yc = ri < 5 ? 400 - ri * 200 : -542.98, hy = ri < 5 ? 100 : 42.98;
  return [(xc - 100) * MM_H, (yc - hy) * MM_H, (xc + 100) * MM_H, (yc + hy) * MM_H];
}
function gradeLimitForClass(cls) {
  switch (cls) {
    case 'trunk': case 'trunk_link': case 'primary': case 'primary_link': case 'secondary': case 'secondary_link': return 0.09;
    case 'tertiary': case 'tertiary_link': return 0.10;
    case 'service': return 0.12;
    default: return 0.11; // unclassified / residential / living_street / road
  }
}
function finalizeRoadNetwork(tiles) {
  const comps = ROAD_COMPONENTS;
  let maxShift = 0, sumShift = 0, shiftCnt = 0;
  for (let ci = 0; ci < comps.length; ci++) comps[ci].id = ci;

  // ---- 1) match road endpoints across adjacent tile seams (one-to-one) ----
  const compEnds = comps.map(comp => {
    const st = comp.stations; const n = st.length;
    const p0 = st[0].pt, p1 = st[1].pt, pl = st[n - 1].pt, pm = st[n - 2].pt;
    let d0x = p0[0] - p1[0], d0z = p0[2] - p1[2], l0 = Math.hypot(d0x, d0z) || 1;
    let d1x = pl[0] - pm[0], d1z = pl[2] - pm[2], l1 = Math.hypot(d1x, d1z) || 1;
    return [
      { comp, ei: 0, si: 0, pt: p0, out: [d0x / l0, d0z / l0], match: null },
      { comp, ei: 1, si: n - 1, pt: pl, out: [d1x / l1, d1z / l1], match: null },
    ];
  });
  const candPool = [];
  for (let ti = 0; ti < 24; ti++) {
    const id = ORDER[ti], ci = ti % 4, ri = Math.floor(ti / 4), b = tileBoundsW(ti);
    // right (east) neighbor
    if (ci < 3) {
      const nt = ti + 1, nb = tileBoundsW(nt);
      const E1 = []; const E2 = [];
      for (const e of compEnds) for (const ep of e) {
        if (ep.comp.tileIdx === ti && Math.abs(ep.pt[0] - b[2]) <= 45) E1.push(ep);
        if (ep.comp.tileIdx === nt && Math.abs(ep.pt[0] - nb[0]) <= 45) E2.push(ep);
      }
      for (const a of E1) for (const b2 of E2) {
        const dot = a.out[0] * b2.out[0] + a.out[1] * b2.out[1];
        if (dot > -0.12) continue;
        const d = Math.hypot(a.pt[0] - b2.pt[0], a.pt[2] - b2.pt[2]);
        if (d <= 38) candPool.push({ a, b: b2, d, dot });
      }
    }
    // south (down) neighbor
    if (ri < 5) {
      const nt = ti + 4, nb = tileBoundsW(nt);
      const E1 = []; const E2 = [];
      for (const e of compEnds) for (const ep of e) {
        if (ep.comp.tileIdx === ti && Math.abs(ep.pt[2] - b[1]) <= 45) E1.push(ep);
        if (ep.comp.tileIdx === nt && Math.abs(ep.pt[2] - nb[3]) <= 45) E2.push(ep);
      }
      for (const a of E1) for (const b2 of E2) {
        const dot = a.out[0] * b2.out[0] + a.out[1] * b2.out[1];
        if (dot > -0.12) continue;
        const d = Math.hypot(a.pt[0] - b2.pt[0], a.pt[2] - b2.pt[2]);
        if (d <= 38) candPool.push({ a, b: b2, d, dot });
      }
    }
  }
  candPool.sort((x, y) => (x.d - y.d) || (x.dot - y.dot));
  const seamPairs = [];
  for (const c of candPool) {
    if (c.a.match || c.b.match) continue;
    c.a.match = c.b; c.b.match = c.a; seamPairs.push({ a: c.a, b: c.b, gap: c.d });
  }

  // ---- 2) chains of components joined across tile seams ----
  const visited = new Set();
  const chains = [];
  for (const comp of comps) {
    if (visited.has(comp.id)) continue;
    const ends = compEnds[comp.id];
    let entryEi = !ends[0].match ? 0 : (!ends[1].match ? 1 : 0);
    const chain = [];
    let cur = comp;
    while (cur && !visited.has(cur.id)) {
      visited.add(cur.id);
      const st = cur.stations, n = st.length;
      if (entryEi === 0) { for (let k = 0; k < n; k++) chain.push({ comp: cur, si: k }); }
      else { for (let k = n - 1; k >= 0; k--) chain.push({ comp: cur, si: k }); }
      const exitEp = compEnds[cur.id][entryEi ^ 1];
      const nxt = exitEp.match;
      if (!nxt) break;
      cur = nxt.comp; entryEi = nxt.ei;
    }
    if (chain.length >= 2) chains.push(chain);
  }

  // ---- 3) smooth + grade-limit each chain ----
  const limitProfile = (yStart, segLim, s) => {
    const n = yStart.length; const y = yStart.slice();
    for (let it = 0; it < 600; it++) {
      let maxViol = 0;
      for (let i = 1; i <= n - 2; i++) {
        const lim = segLim[i] * (s[i] - s[i - 1]);
        const dy = y[i] - y[i - 1];
        if (dy > lim) { y[i] -= dy - lim; if (dy - lim > maxViol) maxViol = dy - lim; }
        else if (dy < -lim) { y[i] += -dy - lim; if (-dy - lim > maxViol) maxViol = -dy - lim; }
      }
      for (let i = n - 2; i >= 1; i--) {
        const lim = segLim[i + 1] * (s[i + 1] - s[i]);
        const dy = y[i] - y[i + 1];
        if (dy > lim) { y[i] -= dy - lim; if (dy - lim > maxViol) maxViol = dy - lim; }
        else if (dy < -lim) { y[i] += -dy - lim; if (-dy - lim > maxViol) maxViol = -dy - lim; }
      }
      if (maxViol < 0.004) break;
    }
    return y;
  };
  const MAX_SHIFT = 8.0;
  for (const chain of chains) {
    const n = chain.length;
    const xz = new Array(n), y0 = new Array(n);
    for (let i = 0; i < n; i++) {
      const st = chain[i].comp.stations[chain[i].si];
      xz[i] = [st.pt[0], st.pt[2]]; y0[i] = st.pt[1];
    }
    const s = new Array(n); s[0] = 0;
    for (let i = 1; i < n; i++) s[i] = s[i - 1] + Math.max(0.2, Math.hypot(xz[i][0] - xz[i - 1][0], xz[i][1] - xz[i - 1][1]));
    let y = y0.slice();
    // Gaussian smooth along arc length; chain endpoints stay anchored.
    if (n >= 3 && s[n - 1] > 20) {
      const sigma = 22, radu = 66, ys = y0.slice();
      for (let i = 1; i < n - 1; i++) {
        let sw = 0, sy = 0;
        for (let k = 0; k < n; k++) {
          const d = s[k] - s[i]; if (Math.abs(d) > radu) continue;
          const w = Math.exp(-(d * d) / (2 * sigma * sigma)); sw += w; sy += y0[k] * w;
        }
        ys[i] = sy / sw;
      }
      y = ys;
    }
    const ySmooth = y.slice();
    // Very short chains (stubs / short segments) cannot redistribute grade with
    // anchored ends; allow both ends to shift to kill near-vertical spikes.
    if (s[n - 1] <= 30 && n >= 2) {
      let total = s[n - 1];
      let maxAvg = 0;
      for (let i = 1; i < n; i++) maxAvg = Math.max(maxAvg, Math.abs(ySmooth[i] - ySmooth[i - 1]) / (s[i] - s[i - 1]));
      if (maxAvg > 0.18) {
        const capS = 0.16;
        const yf = ySmooth.slice();
        for (let it = 0; it < 120; it++) {
          let mv = 0;
          for (let i = 1; i < n; i++) {
            const lim = capS * (s[i] - s[i - 1]);
            const dy = yf[i] - yf[i - 1];
            let adj = 0;
            if (dy > lim) adj = (dy - lim) * 0.5;
            else if (dy < -lim) adj = (dy + lim) * 0.5;
            if (adj !== 0) { yf[i] -= adj; yf[i - 1] += adj; const a = Math.abs(adj); if (a > mv) mv = a; }
          }
          if (mv < 0.002) break;
        }
        for (let i = 0; i < n; i++) {
          const ref = chain[i]; const st = ref.comp.stations[ref.si];
          st.pt[1] = yf[i];
          const d = Math.abs(yf[i] - y0[i]); if (d > maxShift) maxShift = d; sumShift += d; shiftCnt++;
        }
        continue;
      }
    }
    // Per-segment class cap, raised just enough by the chain's own grade
    // distribution so real mountain climbs stay near the DEM. If limiting
    // would drag the road more than MAX_SHIFT from the smoothed profile the
    // cap is relaxed until the real climb is preserved (hard spikes >~20%
    // still get removed first because the limiter only redistributes).
    const classLim = new Array(n);
    for (let i = 1; i < n; i++) classLim[i] = 0.5 * (gradeLimitForClass(chain[i - 1].comp.cls) + gradeLimitForClass(chain[i].comp.cls));
    const grades = [];
    for (let i = 1; i < n; i++) grades.push({ g: Math.abs(y[i] - y[i - 1]) / (s[i] - s[i - 1]), ds: s[i] - s[i - 1] });
    let totalDs = 0, sumG = 0, maxG = 0;
    for (const q of grades) { totalDs += q.ds; sumG += q.g * q.ds; if (q.g > maxG) maxG = q.g; }
    const avgG = totalDs > 0 ? sumG / totalDs : 0;
    grades.sort((a, b) => a.g - b.g);
    let acc = 0, q92 = 0;
    for (const q of grades) { acc += q.ds; if (acc >= totalDs * 0.92) { q92 = q.g; break; } }
    let cap = Math.max(avgG * 1.02, q92 * 1.02, 0.07);
    let yFin = ySmooth;
    for (let attempt = 0; attempt < 12; attempt++) {
      const segLim = new Array(n);
      for (let i = 1; i < n; i++) segLim[i] = Math.max(classLim[i], cap);
      yFin = limitProfile(ySmooth, segLim, s);
      let ms = 0;
      for (let i = 0; i < n; i++) { const d = Math.abs(yFin[i] - ySmooth[i]); if (d > ms) ms = d; }
      if (ms <= MAX_SHIFT || cap >= maxG) break;
      cap = Math.max(cap * 1.35, 0.07 + 0.01 * attempt);
      if (cap >= maxG) { break; }
    }
    for (let i = 0; i < n; i++) {
      const ref = chain[i]; const st = ref.comp.stations[ref.si];
      st.pt[1] = yFin[i];
      const d = Math.abs(yFin[i] - y0[i]); if (d > maxShift) maxShift = d; sumShift += d; shiftCnt++;
    }
  }

  // ---- 4) reconcile junction + seam heights between different components ----
  {
    const offsets = new Int32Array(comps.length);
    let totalSt = 0;
    for (const comp of comps) { offsets[comp.id] = totalSt; totalSt += comp.stations.length; }
    const recs = new Array(totalSt);
    const cell = 10, smap = new Map();
    for (const comp of comps) {
      for (let si = 0; si < comp.stations.length; si++) {
        const st = comp.stations[si];
        const rec = { x: st.pt[0], y: st.pt[1], z: st.pt[2], comp: comp.id, si, tile: comp.tile, cls: comp.cls, target: undefined, station: st };
        rec.id = offsets[comp.id] + si; recs[rec.id] = rec;
        const k = Math.floor(rec.x / cell) + ',' + Math.floor(rec.z / cell);
        let arr = smap.get(k); if (!arr) { arr = []; smap.set(k, arr); } arr.push(rec);
      }
    }
    const par = new Int32Array(totalSt); for (let i = 0; i < totalSt; i++) par[i] = i;
    const find = x => { while (par[x] !== x) { par[x] = par[par[x]]; x = par[x]; } return x; };
    const uni = (x, y) => { x = find(x); y = find(y); if (x !== y) par[y] = x; };
    // seam pairs share one height
    for (const p of seamPairs) uni(offsets[p.a.comp.id] + p.a.si, offsets[p.b.comp.id] + p.b.si);
    // road junctions: stations of different components within 4 m horizontally
    let closePairs = 0;
    for (const arr of smap.values()) for (const a of arr) {
      const cx = Math.floor(a.x / cell), cz = Math.floor(a.z / cell);
      for (let ix = cx - 1; ix <= cx + 1; ix++) for (let iz = cz - 1; iz <= cz + 1; iz++) {
        const b2 = smap.get(ix + ',' + iz); if (!b2) continue;
        for (const b of b2) {
          if (b.comp === a.comp || b.id <= a.id) continue;
          if (Math.hypot(a.x - b.x, a.z - b.z) <= 6.5) { uni(a.id, b.id); closePairs++; }
        }
      }
    }
    const clusters = new Map();
    for (const rec of recs) { const rt = find(rec.id); let c = clusters.get(rt); if (!c) { c = []; clusters.set(rt, c); } c.push(rec); }
    let junctionClusters = 0, junctionBad = 0, maxJuncDY = 0, movedStations = 0, maxClusterSize = 0, maxClusterSpan = 0, bigClusters = 0;
    for (const mem of clusters.values()) {
      if (mem.length < 2) continue;
      const compsSet = new Set(mem.map(m => m.comp));
      if (compsSet.size < 2) continue;
      let mn = 1e9, mx = -1e9;
      for (const m of mem) { if (m.y < mn) mn = m.y; if (m.y > mx) mx = m.y; }
      const dy0 = mx - mn;
      if (dy0 > 0.5) junctionBad++;
      if (dy0 > maxJuncDY) maxJuncDY = dy0;
      let mnx = 1e9, mxx = -1e9, mnz = 1e9, mxz = -1e9;
      for (const m of mem) { if (m.x < mnx) mnx = m.x; if (m.x > mxx) mxx = m.x; if (m.z < mnz) mnz = m.z; if (m.z > mxz) mxz = m.z; }
      const span = Math.max(mxx - mnx, mxz - mnz);
      if (mem.length > maxClusterSize) maxClusterSize = mem.length; if (span > maxClusterSpan) maxClusterSpan = span; if (span > 20) bigClusters++;
      // per-component mean, then average across components
      const byComp = new Map();
      for (const m of mem) { let s0 = byComp.get(m.comp); if (!s0) { s0 = { sum: 0, n: 0 }; byComp.set(m.comp, s0); } s0.sum += m.y; s0.n++; }
      let tsum = 0, tn = 0;
      for (const s0 of byComp.values()) { tsum += s0.sum / s0.n; tn++; }
      const target = tsum / tn;
      junctionClusters++;
      for (const m of mem) { if (Math.abs(target - m.y) > 0.01) movedStations++; m.target = target; }
    }
    // map stations to their chain positions, then spread the target heights
    const stChain = new Map();
    for (const chain of chains) for (let i = 0; i < chain.length; i++) {
      const st = chain[i].comp.stations[chain[i].si];
      stChain.set(st, { chain, i });
    }
    let maxSpread = 0;
    for (const chain of chains) {
      const n = chain.length;
      const anchors = [];
      for (let i = 0; i < n; i++) {
        const ref = chain[i]; const rec = recs[offsets[ref.comp.id] + ref.si];
        if (rec && rec.target !== undefined) anchors.push({ i, target: rec.target });
      }
      if (!anchors.length) continue;
      const s = new Array(n); s[0] = 0;
      const xzs = chain.map(r => r.comp.stations[r.si].pt);
      for (let i = 1; i < n; i++) s[i] = s[i - 1] + Math.max(0.2, Math.hypot(xzs[i][0] - xzs[i - 1][0], xzs[i][2] - xzs[i - 1][2]));
      const y = xzs.map(p => p[1]);
      const sigma = 22, radu = 66;
      for (let outer = 0; outer < 8; outer++) {
        let maxRes = 0;
        for (const an of anchors) {
          const delta = an.target - y[an.i];
          if (Math.abs(delta) < 0.005) continue;
          for (let k = 0; k < n; k++) {
            const ds = s[k] - s[an.i];
            if (Math.abs(ds) > radu) continue;
            y[k] += delta * Math.exp(-(ds * ds) / (2 * sigma * sigma));
          }
        }
        for (const an of anchors) { const r = Math.abs(an.target - y[an.i]); if (r > maxRes) maxRes = r; }
        if (maxRes < 0.01) break;
      }
      for (const an of anchors) y[an.i] = an.target;
      for (let i = 0; i < n; i++) {
        const st = chain[i].comp.stations[chain[i].si];
        const d = Math.abs(y[i] - st.pt[1]); if (d > maxSpread) maxSpread = d;
        st.pt[1] = y[i];
      }
    }
    console.log(`junction solve: closePairs=${closePairs} clusters=${junctionClusters} mismatch>0.5m=${junctionBad} maxDY=${maxJuncDY.toFixed(1)}m movedStations=${movedStations} maxSpread=${maxSpread.toFixed(2)}m maxClusterSize=${maxClusterSize} maxClusterSpan=${maxClusterSpan.toFixed(1)}m bigClusters=${bigClusters}`);
  }
  // ---- 4b) reconcile crossing / T-junction arms ----
  // Station clustering above only links stations within 6.5 m; most ribbon
  // crossings happen mid-segment (stations sit 16-35 m apart), so two roads
  // can cross at different solved heights (measured up to 2.8 m steps). The
  // higher arm then becomes a wall at the junction and the terrain bench
  // follows it across the lower road. Find every segment-segment crossing and
  // endpoint-on-segment T junction between different components, cluster them
  // into junctions, and relax both arms' station heights with a smooth arc-
  // length taper until every arm passes through the junction height.
  {
    for (const comp of comps) {
      const st = comp.stations, n = st.length;
      const s = new Array(n); s[0] = 0;
      for (let k = 1; k < n; k++) s[k] = s[k - 1] + Math.max(0.2, Math.hypot(st[k].pt[0] - st[k - 1].pt[0], st[k].pt[2] - st[k - 1].pt[2]));
      comp._s = s;
    }
    const CELL = 40, segMap = new Map(), segs = [];
    for (const comp of comps) {
      const st = comp.stations;
      for (let i = 0; i + 1 < st.length; i++) {
        const a = st[i].pt, b = st[i + 1].pt;
        const id = segs.length;
        segs.push({ comp, i, ax: a[0], az: a[2], bx: b[0], bz: b[2] });
        const mnx = Math.floor(Math.min(a[0], b[0]) / CELL), mxx = Math.floor(Math.max(a[0], b[0]) / CELL);
        const mnz = Math.floor(Math.min(a[2], b[2]) / CELL), mxz = Math.floor(Math.max(a[2], b[2]) / CELL);
        for (let ix = mnx; ix <= mxx; ix++) for (let iz = mnz; iz <= mxz; iz++) {
          const k = ix + ',' + iz; let arr = segMap.get(k); if (!arr) { arr = []; segMap.set(k, arr); } arr.push(id);
        }
      }
    }
    const events = [];
    const seenPair = new Set();
    const addEvent = (ca, ia, u, cb, ib, v, x, z) => {
      const key = ca.id + ':' + ia + ':' + cb.id + ':' + ib;
      if (seenPair.has(key)) return;
      seenPair.add(key);
      const ya = yAt(ca, ia, u), yb = yAt(cb, ib, v);
      events.push({ ca, ia, u, cb, ib, v, x, z, ya, yb, H: 0.5 * (ya + yb) });
    };
    function yAt(comp, i, t) {
      const a = comp.stations[i].pt[1], b = comp.stations[i + 1].pt[1];
      return a + (b - a) * t;
    }
    const testPair = (A, B) => {
      if (A.comp === B.comp) return;
      const dax = A.bx - A.ax, daz = A.bz - A.az, dbx = B.bx - B.ax, dbz = B.bz - B.az;
      const den = dax * dbz - daz * dbx;
      if (Math.abs(den) > 1e-7 * Math.max(1, Math.hypot(dax, daz) * Math.hypot(dbx, dbz))) {
        const qx = B.ax - A.ax, qz = B.az - A.az;
        const u = (qx * dbz - qz * dbx) / den;
        const v = (qx * daz - qz * dax) / den;
        if (u >= -0.001 && u <= 1.001 && v >= -0.001 && v <= 1.001) {
          const uc = Math.max(0, Math.min(1, u)), vc = Math.max(0, Math.min(1, v));
          addEvent(A.comp, A.i, uc, B.comp, B.i, vc, A.ax + dax * uc, A.az + daz * uc);
        }
      }
      // T junction: endpoint of one arm near the interior of the other.
      const testEnd = (P, Q, compP, iP, uP) => {
        const vx = Q.bx - Q.ax, vz = Q.bz - Q.az, L2 = vx * vx + vz * vz;
        if (L2 < 0.01) return;
        const v = ((P[0] - Q.ax) * vx + (P[1] - Q.az) * vz) / L2;
        if (v < 0.03 || v > 0.97) return;
        const px = Q.ax + vx * v, pz = Q.az + vz * v;
        if (Math.hypot(P[0] - px, P[1] - pz) > 12) return;
        addEvent(compP, iP, uP, Q.comp, Q.i, v, px, pz);
      };
      testEnd([A.ax, A.az], B, A.comp, A.i, 0);
      testEnd([A.bx, A.bz], B, A.comp, A.i, 1);
      testEnd([B.ax, B.az], A, B.comp, B.i, 0);
      testEnd([B.bx, B.bz], A, B.comp, B.i, 1);
      // Shallow merges / overlapping strips: probe interior points of each
      // segment against the other segment interior (near-parallel arms can
      // overlap for tens of metres without an edge-edge crossing).
      const testSamples = (P, Q, compP, iP) => {
        const vx = Q.bx - Q.ax, vz = Q.bz - Q.az, L2 = vx * vx + vz * vz;
        if (L2 < 0.01) return;
        for (const t of [0.2, 0.35, 0.5, 0.65, 0.8]) {
          const px = P.ax + (P.bx - P.ax) * t, pz = P.az + (P.bz - P.az) * t;
          const v = ((px - Q.ax) * vx + (pz - Q.az) * vz) / L2;
          if (v < 0.02 || v > 0.98) continue;
          const qx = Q.ax + vx * v, qz = Q.az + vz * v;
          if (Math.hypot(px - qx, pz - qz) > 6.5) continue;
          addEvent(compP, iP, t, Q.comp, Q.i, v, (px + qx) * 0.5, (pz + qz) * 0.5);
        }
      };
      testSamples(A, B, A.comp, A.i);
      testSamples(B, A, B.comp, B.i);
    };
    const seenPairPair = new Set();
    for (const arr of segMap.values()) {
      for (let p = 0; p < arr.length; p++) for (let q = p + 1; q < arr.length; q++) {
        const ia = arr[p], ib = arr[q];
        const pk = ia < ib ? ia * 1000003 + ib : ib * 1000003 + ia;
        if (seenPairPair.has(pk)) continue; seenPairPair.add(pk);
        testPair(segs[ia], segs[ib]);
      }
    }
    // Cluster crossing events into junctions (20 m linkage) and share one
    // height per junction so 3- and 4-way arms all meet at the same level.
    const E = events.length;
    const epar = new Int32Array(E); for (let i = 0; i < E; i++) epar[i] = i;
    const efind = x => { while (epar[x] !== x) { epar[x] = epar[epar[x]]; x = epar[x]; } return x; };
    const ehash = new Map();
    for (let i = 0; i < E; i++) {
      const e = events[i];
      const gx = Math.floor(e.x / 20), gz = Math.floor(e.z / 20);
      for (let ix = gx - 1; ix <= gx + 1; ix++) for (let iz = gz - 1; iz <= gz + 1; iz++) {
        const a = ehash.get(ix + ',' + iz); if (!a) continue;
        for (const j of a) {
          if (Math.hypot(events[j].x - e.x, events[j].z - e.z) <= 20) {
            const ri = efind(i), rj = efind(j); if (ri !== rj) epar[rj] = ri;
          }
        }
      }
      const k = gx + ',' + gz; let a = ehash.get(k); if (!a) { a = []; ehash.set(k, a); } a.push(i);
    }
    const hsum = new Map(), hcnt = new Map();
    for (let i = 0; i < E; i++) { const r = efind(i); hsum.set(r, (hsum.get(r) || 0) + events[i].H); hcnt.set(r, (hcnt.get(r) || 0) + 1); }
    for (let i = 0; i < E; i++) { const r = efind(i); events[i].H = hsum.get(r) / hcnt.get(r); }
    let maxBefore = 0, sumBefore = 0;
    for (const ev of events) { const d = Math.abs(ev.ya - ev.yb); if (d > maxBefore) maxBefore = d; sumBefore += d; }
    // Relax with a smooth arc-length taper: each iteration collects every
    // crossing's height error into a weighted (Gaussian) per-station
    // accumulator, then applies the weighted average shift. Using a weighted
    // projection instead of independent Gauss-Seidel updates keeps
    // closely-spaced multi-arm junctions stable.
    const SIGMA = 18, RAD = 60;
    for (const comp of comps) { comp._acc = new Float64Array(comp.stations.length); comp._ws = new Float64Array(comp.stations.length); }
    let itUsed = 0, lastErr = 0;
    for (let it = 0; it < 24; it++) {
      let maxErr = 0; itUsed = it + 1;
      for (const comp of comps) { comp._acc.fill(0); comp._ws.fill(0); }
      for (const ev of events) {
        for (let arm = 0; arm < 2; arm++) {
          const comp = arm === 0 ? ev.ca : ev.cb, i = arm === 0 ? ev.ia : ev.ib, t = arm === 0 ? ev.u : ev.v;
          const st = comp.stations;
          const err = ev.H - (st[i].pt[1] + (st[i + 1].pt[1] - st[i].pt[1]) * t);
          const ae = Math.abs(err); if (ae > maxErr) maxErr = ae;
          if (ae < 0.004) continue;
          const s = comp._s, s0 = s[i] + t * (s[i + 1] - s[i]);
          const acc = comp._acc, ws = comp._ws;
          for (let k = 0; k < st.length; k++) {
            const ds = s[k] - s0;
            if (Math.abs(ds) > RAD) continue;
            const w = Math.exp(-(ds * ds) / (2 * SIGMA * SIGMA));
            if (w < 0.002) continue;
            acc[k] += err * w; ws[k] += w;
          }
        }
      }
      for (const comp of comps) {
        const st = comp.stations, acc = comp._acc, ws = comp._ws;
        for (let k = 0; k < st.length; k++) if (ws[k] > 1e-6) st[k].pt[1] += acc[k] / ws[k];
      }
      lastErr = maxErr;
      if (maxErr < 0.01) break;
    }
    // ---- 4c) final road profile conditioning (smooth pointy bumps) ----
    // The relax above meets crossing arms by shifting station heights with
    // a Gaussian window; on steep/offset crossings that left abrupt 20-200 %
    // grade spikes and >90 deg elevation kinks (the "pointy bumps" seen in
    // game), and step 3's cap relaxation also kept some steep steps. Now that
    // all height solves are final, condition every chain profile:
    //  1) Gaussian low-pass along arc length rounds single-station spikes
    //     (clamped ends move too, so dead-end tips smooth instead of staying
    //     pinned at raw DEM heights)
    //  2) symmetric taut-string grade limit (both ends free) with the cap
    //     taken from the chain's own grade level, so real climbs survive but
    //     wall-like bumps spread out along the road
    //  3) re-project the crossing/junction constraints with a LONG window
    //     (sigma 30 m) so arms still meet without a steep step
    {
      const chainS = (chain) => {
        const P = chain.map(r => r.comp.stations[r.si].pt);
        const n = P.length;
        const s = new Array(n); s[0] = 0;
        for (let i = 1; i < n; i++) s[i] = s[i - 1] + Math.max(0.2, Math.hypot(P[i][0] - P[i - 1][0], P[i][2] - P[i - 1][2]));
        return { P, n, s };
      };
      const smoothChains = () => {
        const SIG = 16, RAD = 48;
        for (const chain of chains) {
          if (chain.length < 3) continue;
          const { P, n, s } = chainS(chain);
          for (let pass = 0; pass < 2; pass++) {
            const yin = P.map(p => p[1]);
            for (let i = 0; i < n; i++) {
              let sw = 0, sy = 0;
              for (let k = 0; k < n; k++) {
                const d = s[k] - s[i];
                if (Math.abs(d) > RAD) continue;
                const w = Math.exp(-(d * d) / (2 * SIG * SIG));
                sw += w; sy += yin[k] * w;
              }
              P[i][1] = sy / sw;
            }
          }
        }
      };
      const gradeLimitChains = () => {
        for (const chain of chains) {
          if (chain.length < 2) continue;
          const { P, n, s } = chainS(chain);
          const gs = [];
          let sumG = 0, totDs = 0;
          for (let i = 1; i < n; i++) {
            const ds = s[i] - s[i - 1];
            const g = Math.abs(P[i][1] - P[i - 1][1]) / ds;
            gs.push(g); sumG += g * ds; totDs += ds;
          }
          const avgG = totDs > 0 ? sumG / totDs : 0;
          gs.sort((a, b) => a - b);
          const q85 = gs[Math.min(gs.length - 1, Math.floor(gs.length * 0.85))] || 0;
          const cap = Math.max(avgG * 1.05, Math.min(0.25, Math.max(0.11, avgG * 1.15, q85 * 1.10)));
          const lim = new Array(n);
          for (let i = 1; i < n; i++) {
            const cls = 0.5 * (gradeLimitForClass(chain[i - 1].comp.cls) + gradeLimitForClass(chain[i].comp.cls));
            lim[i] = Math.max(cap, cls);
          }
          const y = P.map(p => p[1]);
          for (let it = 0; it < 400; it++) {
            let mv = 0;
            for (let i = 1; i < n; i++) {
              const mx = lim[i] * (s[i] - s[i - 1]);
              const dy = y[i] - y[i - 1];
              if (Math.abs(dy) > mx + 1e-6) {
                const ex = (Math.abs(dy) - mx) * 0.5 * Math.sign(dy);
                y[i] -= ex; y[i - 1] += ex;
                if (Math.abs(ex) > mv) mv = Math.abs(ex);
              }
            }
            if (mv < 0.002) break;
          }
          for (let i = 0; i < n; i++) P[i][1] = y[i];
        }
      };
      const accE = comps.map(c => new Float64Array(c.stations.length));
      const wsE = comps.map(c => new Float64Array(c.stations.length));
      const projectEvents = (SIG, RAD, iters) => {
        for (let it = 0; it < iters; it++) {
          for (const comp of comps) { accE[comp.id].fill(0); wsE[comp.id].fill(0); }
          let maxErr = 0;
          for (const ev of events) {
            for (let arm = 0; arm < 2; arm++) {
              const comp = arm === 0 ? ev.ca : ev.cb, i = arm === 0 ? ev.ia : ev.ib, t = arm === 0 ? ev.u : ev.v;
              const st = comp.stations;
              const err = ev.H - (st[i].pt[1] + (st[i + 1].pt[1] - st[i].pt[1]) * t);
              const ae = Math.abs(err); if (ae > maxErr) maxErr = ae;
              if (ae < 0.004) continue;
              // The shorter arm absorbs most of the height correction (it can
              // ramp along its own length), so long through-roads keep their
              // smooth profile instead of warping into a wall near crossings.
              const na = ev.ca.stations.length, nb = ev.cb.stations.length;
              const armW = 2 * (arm === 0 ? nb : na) / Math.max(1, na + nb);
              const s = comp._s, s0 = s[i] + t * (s[i + 1] - s[i]);
              const a = accE[comp.id], w = wsE[comp.id];
              for (let k = 0; k < st.length; k++) {
                const ds = s[k] - s0; if (Math.abs(ds) > RAD) continue;
                const ww = Math.exp(-(ds * ds) / (2 * SIG * SIG)) * armW;
                if (ww < 0.002) continue;
                a[k] += err * ww; w[k] += ww;
              }
            }
          }
          for (const comp of comps) {
            const st = comp.stations, a = accE[comp.id], w = wsE[comp.id];
            for (let k = 0; k < st.length; k++) if (w[k] > 1e-6) st[k].pt[1] += a[k] / w[k];
          }
          if (maxErr < 0.01) break;
        }
      };
      const smoothChainsLight = () => {
        const SIG = 8, RAD = 24;
        for (const chain of chains) {
          if (chain.length < 3) continue;
          const { P, n, s } = chainS(chain);
          const yin = P.map(p => p[1]);
          for (let i = 0; i < n; i++) {
            let sw = 0, sy = 0;
            for (let k = 0; k < n; k++) {
              const d = s[k] - s[i];
              if (Math.abs(d) > RAD) continue;
              const w = Math.exp(-(d * d) / (2 * SIG * SIG));
              sw += w; sy += yin[k] * w;
            }
            P[i][1] = sy / sw;
          }
        }
      };
      for (let round = 0; round < 4; round++) {
        smoothChains();
        gradeLimitChains();
        projectEvents(30, 90, 4);
      }
      // Final: settle the crossing constraints, soften the last projection a
      // little, then keep the grade cap (no sharp bump can survive).
      projectEvents(30, 90, 2);
      smoothChainsLight();
      gradeLimitChains();
      let maxG = 0, steepN = 0, kinkN = 0, maxK = 0, segN = 0;
      for (const chain of chains) {
        const P = chain.map(r => r.comp.stations[r.si].pt);
        for (let i = 1; i < P.length; i++) {
          const ds = Math.hypot(P[i][0] - P[i - 1][0], P[i][2] - P[i - 1][2]);
          if (ds < 0.3) continue;
          const g = Math.abs(P[i][1] - P[i - 1][1]) / ds; segN++;
          if (g > 0.20) steepN++; if (g > maxG) maxG = g;
          if (i + 1 < P.length) {
            const d2 = Math.hypot(P[i + 1][0] - P[i][0], P[i + 1][2] - P[i][2]);
            if (d2 >= 0.3) {
              const dg = Math.abs(Math.atan2(P[i + 1][1] - P[i][1], d2) - Math.atan2(P[i][1] - P[i - 1][1], ds)) * 180 / Math.PI;
              if (dg > 15) kinkN++; if (dg > maxK) maxK = dg;
            }
          }
        }
      }
      console.log(`road profile smooth: chains=${chains.length} segs=${segN} steep>20%=${steepN} maxGrade=${(maxG * 100).toFixed(0)}% kinks>15deg=${kinkN} maxKink=${maxK.toFixed(1)}deg`);
    }
    let maxAfter = 0, sumAfter = 0, over = 0;
    const worst = [];
    for (const ev of events) {
      const ya = yAt(ev.ca, ev.ia, ev.u), yb = yAt(ev.cb, ev.ib, ev.v);
      ev.after = Math.abs(ya - yb); if (ev.after > maxAfter) maxAfter = ev.after; sumAfter += ev.after;
      if (ev.after > 0.3) { over++; if (worst.length < 6) worst.push(`(${ev.x.toFixed(0)},${ev.z.toFixed(0)})=${ev.after.toFixed(2)}`); }
    }
    console.log(`crossing solve: events=${E} junctions=${hsum.size} iters=${itUsed} lastMaxErr=${lastErr.toFixed(2)}m mismatchBefore max=${maxBefore.toFixed(2)}m mean=${(sumBefore / Math.max(1, E)).toFixed(2)}m -> after max=${maxAfter.toFixed(2)}m mean=${(sumAfter / Math.max(1, E)).toFixed(3)}m over0.3=${over} ${worst.join(' ')}`);
    if (process.env.DEBUG_X) {
      const [dx, dz] = process.env.DEBUG_X.split(',').map(Number);
      for (const ev of events) if (Math.hypot(ev.x - dx, ev.z - dz) < 60) {
        const ya = yAt(ev.ca, ev.ia, ev.u), yb = yAt(ev.cb, ev.ib, ev.v);
        console.log(`  DBG (${ev.x.toFixed(0)},${ev.z.toFixed(0)}) H=${ev.H.toFixed(2)} ya=${ya.toFixed(2)} yb=${yb.toFixed(2)} A=c${ev.ca.id}/s${ev.ia}/${ev.u.toFixed(2)}/n${ev.ca.stations.length} B=c${ev.cb.id}/s${ev.ib}/${ev.v.toFixed(2)}/n${ev.cb.stations.length}`);
      }
      for (const comp of comps) {
        let mn = 1e9, mx = -1e9, near = 0;
        for (const st of comp.stations) { if (Math.hypot(st.pt[0] - dx, st.pt[2] - dz) < 80) { near++; mn = Math.min(mn, st.pt[1]); mx = Math.max(mx, st.pt[1]); } }
        if (near) console.log(`  DBGC c${comp.id} tile=${comp.tile} cls=${comp.cls} w=${comp.width.toFixed(1)} n=${comp.stations.length} near=${near} y=${mn.toFixed(2)}..${mx.toFixed(2)}`);
      }
    }
  }
  // exact seam equality after spreading (pairs already share targets)
  for (const p of seamPairs) {
    const sa = p.a.comp.stations[p.a.si], sb = p.b.comp.stations[p.b.si];
    const avg = (sa.pt[1] + sb.pt[1]) * 0.5;
    sa.pt[1] = avg; sb.pt[1] = avg;
  }

  // ---- 5) write final station elevations into scaled ribbon vertices ----
  for (const comp of comps) {
    for (const st of comp.stations) {
      const y = st.pt[1];
      const zmm = 5 + (y - ELEV_BASE) / VSCALE;
      comp.scaled[st.ia][2] = zmm; comp.scaled[st.ib][2] = zmm;
    }
  }
  const worldOf = (comp, idx) => {
    const q = comp.scaled[idx];
    return [(comp.cx + q[0]) * MM_H, elevOf(q[2]), (comp.cy + q[1]) * MM_H];
  };
  const attrOf = (comp, idx) => ROAD_VERTEX_ATTR[comp.tileIdx].get(idx);
  const angDiff = (a, b) => { let d = a - b; while (d > Math.PI) d -= 2 * Math.PI; while (d < -Math.PI) d += 2 * Math.PI; return d; };

  // ---- 6) materialize road top meshes from spline-densified ribbons ----
  // The TerraPrinter stations are sparse (median chord 16-35 m), so bends
  // rendered as angular polylines. Rebuild every parsed ribbon from a
  // centripetal Catmull-Rom curve through the elevation-solved stations:
  // straight chords stay 1 quad, bends are adaptively split into short
  // cross-sections whose offset follows the smooth tangent (adds polygons
  // exactly where the road curves, keeping the OSM alignment: the curve
  // passes through every original station, so widths/seams/junctions/bridges
  // stay exact at the station positions).
  const denseStats = { comps: 0, srcSegs: 0, curvySegs: 0, outSegs: 0, skippedTris: 0 };
  {
    const tileRoads = tiles.map(() => ({ verts: [], tris: [], skin: [], ctrl: [], denseMap: [] }));
    const compVertSets = tiles.map(() => new Set());
    for (const comp of comps) {
      const cs = compVertSets[comp.tileIdx];
      for (const st of comp.stations) { cs.add(st.ia); cs.add(st.ib); }
    }
    for (const comp of comps) {
      const S = comp.stations.length;
      if (S < 2) continue;
      const dst = tileRoads[comp.tileIdx];
      const P = new Array(S), WL = new Array(S), WR = new Array(S), Y = new Array(S);
      const HW = new Array(S), W0 = new Array(S), LON = new Array(S), KIND = new Array(S);
      for (let i = 0; i < S; i++) {
        const st = comp.stations[i];
        const L = worldOf(comp, st.ia), R = worldOf(comp, st.ib);
        WL[i] = L; WR[i] = R;
        const a = attrOf(comp, st.ia), b = attrOf(comp, st.ib);
        const w = Math.hypot(R[0] - L[0], R[2] - L[2]);
        HW[i] = Math.max(0.25, w * 0.5);
        W0[i] = w > 0.5 ? w : (a ? a.width : 2);
        P[i] = [(L[0] + R[0]) * 0.5, (L[2] + R[2]) * 0.5];
        Y[i] = (L[1] + R[1]) * 0.5;
        LON[i] = a ? a.lon : (b ? b.lon : 0);
        KIND[i] = a ? a.kind : 0;
      }
      const extP = i => {
        if (i < 0) return [2 * P[0][0] - P[1][0], 2 * P[0][1] - P[1][1]];
        if (i >= S) return [2 * P[S - 1][0] - P[S - 2][0], 2 * P[S - 1][1] - P[S - 2][1]];
        return P[i];
      };
      // centripetal Catmull-Rom evaluation on segment i (between P[i], P[i+1])
      const evalSeg = (i, u) => {
        const p0 = extP(i - 1), p1 = P[i], p2 = P[i + 1], p3 = extP(i + 2);
        const d01 = Math.max(0.05, Math.hypot(p1[0] - p0[0], p1[1] - p0[1]));
        const d12 = Math.max(0.05, Math.hypot(p2[0] - p1[0], p2[1] - p1[1]));
        const d23 = Math.max(0.05, Math.hypot(p3[0] - p2[0], p3[1] - p2[1]));
        const t0 = 0, t1 = Math.sqrt(d01), t2 = t1 + Math.sqrt(d12), t3 = t2 + Math.sqrt(d23);
        const t = t1 + Math.max(0, Math.min(1, u)) * (t2 - t1);
        const A1x = ((t1 - t) * p0[0] + (t - t0) * p1[0]) / (t1 - t0);
        const A1z = ((t1 - t) * p0[1] + (t - t0) * p1[1]) / (t1 - t0);
        const A2x = ((t2 - t) * p1[0] + (t - t1) * p2[0]) / (t2 - t1);
        const A2z = ((t2 - t) * p1[1] + (t - t1) * p2[1]) / (t2 - t1);
        const A3x = ((t3 - t) * p2[0] + (t - t2) * p3[0]) / (t3 - t2);
        const A3z = ((t3 - t) * p2[1] + (t - t2) * p3[1]) / (t3 - t2);
        const B1x = ((t2 - t) * A1x + (t - t0) * A2x) / (t2 - t0);
        const B1z = ((t2 - t) * A1z + (t - t0) * A2z) / (t2 - t0);
        const B2x = ((t3 - t) * A2x + (t - t1) * A3x) / (t3 - t1);
        const B2z = ((t3 - t) * A2z + (t - t1) * A3z) / (t3 - t1);
        return [((t2 - t) * B1x + (t - t1) * B2x) / (t2 - t1), ((t2 - t) * B1z + (t - t1) * B2z) / (t2 - t1)];
      };
      const ptSegDist = (px, pz, ax, az, bx, bz) => {
        const vx = bx - ax, vz = bz - az, L = vx * vx + vz * vz;
        let t = L > 1e-9 ? ((px - ax) * vx + (pz - az) * vz) / L : 0;
        t = Math.max(0, Math.min(1, t));
        return Math.hypot(px - (ax + vx * t), pz - (az + vz * t));
      };
      const out = [];
      for (let i = 0; i < S; i++) {
        out.push({ L: WL[i], R: WR[i], w: W0[i], lon: LON[i], kind: KIND[i], ctrl: true, st: i });
        if (i >= S - 1) break;
        const p1 = P[i], p2 = P[i + 1];
        const chord = Math.hypot(p2[0] - p1[0], p2[1] - p1[1]);
        denseStats.srcSegs++;
        if (chord < 0.3) continue;
        let sag = 0;
        for (const u of [0.25, 0.5, 0.75]) {
          const q = evalSeg(i, u);
          const d = ptSegDist(q[0], q[1], p1[0], p1[1], p2[0], p2[1]);
          if (d > sag) sag = d;
        }
        const hIn = Math.atan2(p2[1] - p1[1], p2[0] - p1[0]);
        const angL = i > 0 ? Math.abs(angDiff(hIn, Math.atan2(p1[1] - P[i - 1][1], p1[0] - P[i - 1][0]))) : 0;
        const angR = i < S - 2 ? Math.abs(angDiff(Math.atan2(P[i + 2][1] - p2[1], P[i + 2][0] - p2[0]), hIn)) : 0;
        const angDeg = 0.5 * (angL + angR) * 180 / Math.PI;
        let nSub = 1;
        if (sag > 0.10 || angDeg > 7) {
          nSub = Math.max(2, Math.min(10, Math.ceil(Math.max(sag / 0.28, angDeg / 16, chord / 32))));
          denseStats.curvySegs++;
        }
        denseStats.outSegs += nSub;
        if (nSub < 2) continue;
        const ex = WR[i][0] - WL[i][0], ez = WR[i][2] - WL[i][2];
        const ex2 = WR[i + 1][0] - WL[i + 1][0], ez2 = WR[i + 1][2] - WL[i + 1][2];
        for (let k = 1; k < nSub; k++) {
          const u = k / nSub;
          const c = evalSeg(i, u);
          const a0 = evalSeg(i, Math.max(0, u - 0.02)), a1 = evalSeg(i, Math.min(1, u + 0.02));
          let tx = a1[0] - a0[0], tz = a1[1] - a0[1];
          if (Math.hypot(tx, tz) < 1e-6) { tx = p2[0] - p1[0]; tz = p2[1] - p1[1]; }
          let nx = tz, nz = -tx;
          const nl = Math.hypot(nx, nz) || 1; nx /= nl; nz /= nl;
          const refx = ex * (1 - u) + ex2 * u, refz = ez * (1 - u) + ez2 * u;
          if (nx * refx + nz * refz < 0) { nx = -nx; nz = -nz; }
          const hw = HW[i] * (1 - u) + HW[i + 1] * u;
          const y = Y[i] * (1 - u) + Y[i + 1] * u;
          out.push({
            L: [c[0] - nx * hw, y, c[1] - nz * hw],
            R: [c[0] + nx * hw, y, c[1] + nz * hw],
            w: W0[i] * (1 - u) + W0[i + 1] * u,
            lon: LON[i] * (1 - u) + LON[i + 1] * u,
            kind: KIND[i],
            ctrl: false, seg: i, u,
          });
        }
      }
      const baseV = dst.verts.length / 3;
      for (const s of out) {
        dst.verts.push(s.L[0], s.L[1], s.L[2], s.R[0], s.R[1], s.R[2]);
        dst.ctrl.push(s.ctrl ? 1 : 0, s.ctrl ? 1 : 0);
      }
      // map intermediate station vertices to their surrounding original
      // station control vertices (terrain feedback / road lift only runs on
      // control verts; intermediates follow the lifted control heights)
      const ctrlL = new Array(S), ctrlR = new Array(S);
      for (let j = 0; j < out.length; j++) {
        const s = out[j];
        s._viL = baseV + j * 2; s._viR = s._viL + 1;
        if (s.ctrl) { ctrlL[s.st] = s._viL; ctrlR[s.st] = s._viR; }
      }
      for (let j = 0; j < out.length; j++) {
        const s = out[j];
        if (s.ctrl) continue;
        dst.denseMap.push({ li: s._viL, ri: s._viR, l0: ctrlL[s.seg], r0: ctrlR[s.seg], l1: ctrlL[s.seg + 1], r1: ctrlR[s.seg + 1], u: s.u });
      }
      const corner = (s, lf) => ({ lf, lon: s.lon, width: Math.max(0.2, Math.min(16, s.w)), kind: s.kind });
      const tri = (ia, ib, ic, pa, pb, pc, ca, cb, cc) => {
        const e1x = pb[0] - pa[0], e1z = pb[2] - pa[2];
        const e2x = pc[0] - pa[0], e2z = pc[2] - pa[2];
        const cy = e1z * e2x - e1x * e2z;
        if (Math.abs(cy) < 1e-6) return;
        // drop needle slivers (a few cape/tip stations collapse the ribbon
        // width to ~3 cm; audit rejects triangles with an edge <= 0.05 m)
        const ebc = Math.hypot(pc[0] - pb[0], pc[2] - pb[2]);
        const eca = Math.hypot(pa[0] - pc[0], pa[2] - pc[2]);
        const eab = Math.hypot(pb[0] - pa[0], pb[2] - pa[2]);
        if (Math.min(ebc, Math.min(eca, eab)) < 0.06) return;
        // converter top faces must have world cross.y < 0 (runtime flips them up)
        if (cy < 0) {
          dst.tris.push(ia, ib, ic);
          dst.skin.push({ kind: ca.kind, corners: [ca, cb, cc] });
        } else {
          dst.tris.push(ia, ic, ib);
          dst.skin.push({ kind: ca.kind, corners: [ca, cc, cb] });
        }
      };
      for (let j = 0; j + 1 < out.length; j++) {
        const s0 = out[j], s1 = out[j + 1];
        const iL0 = baseV + j * 2, iR0 = iL0 + 1, iL1 = iL0 + 2, iR1 = iL0 + 3;
        tri(iL0, iL1, iR1, s0.L, s1.L, s1.R, corner(s0, 0), corner(s1, 0), corner(s1, 1));
        tri(iL0, iR1, iR0, s0.L, s1.R, s0.R, corner(s0, 0), corner(s1, 1), corner(s0, 1));
      }
      comp._smoothPts = out.map(s => [(s.L[0] + s.R[0]) * 0.5, (s.L[1] + s.R[1]) * 0.5, (s.L[2] + s.R[2]) * 0.5]);
      denseStats.comps++;
    }
    // skipped/unparsed tiny components keep their original triangles + fallback frame
    for (const t of tiles) {
      const b = t.roadBuild;
      if (!b || b.empty) continue;
      const cs = compVertSets[t.idx];
      const extraTris = b.topTris.filter(([a, b2, c]) => !cs.has(a) && !cs.has(b2) && !cs.has(c));
      if (!extraTris.length) continue;
      const m = extractTopMeshFromVerts(b.vs, extraTris, b.cx, b.cy, b.scaled, true, null);
      const dst = tileRoads[t.idx];
      const baseV = dst.verts.length / 3;
      for (let i = 0; i < m.verts.length; i++) dst.verts.push(m.verts[i]);
      for (let i = 0; i < m.verts.length / 3; i++) dst.ctrl.push(1);
      for (let ti = 0; ti < m.tris.length / 3; ti++) {
        const a = m.tris[ti * 3], b2 = m.tris[ti * 3 + 1], c = m.tris[ti * 3 + 2];
        const ax = m.verts[a * 3], az = m.verts[a * 3 + 2], bx = m.verts[b2 * 3], bz = m.verts[b2 * 3 + 2], cxw = m.verts[c * 3], czw = m.verts[c * 3 + 2];
        const l01 = Math.hypot(bx - ax, bz - az), l12 = Math.hypot(cxw - bx, czw - bz), l20 = Math.hypot(ax - cxw, az - czw);
        let e0, e1, e2, sl;
        if (l01 <= l12 && l01 <= l20) { e0 = 0; e1 = 1; e2 = 2; sl = l01; }
        else if (l12 <= l01 && l12 <= l20) { e0 = 1; e1 = 2; e2 = 0; sl = l12; }
        else { e0 = 2; e1 = 0; e2 = 1; sl = l20; }
        const px = [ax, bx, cxw], pz = [az, bz, czw];
        const nlx = sl > 1e-6 ? (px[e1] - px[e0]) / sl : 1, nlz = sl > 1e-6 ? (pz[e1] - pz[e0]) / sl : 0;
        const lfs = [0, 0, 0]; lfs[e0] = 0; lfs[e1] = 1;
        lfs[e2] = sl > 1e-6 ? ((px[e2] - px[e0]) * nlx + (pz[e2] - pz[e0]) * nlz) / sl : 0;
        let tx = -nlz, tz = nlx;
        if (tx < -1e-5 || (Math.abs(tx) <= 1e-5 && tz < 0)) { tx = -tx; tz = -tz; }
        const w = Math.max(0.5, Math.min(8, sl));
        const corners = [0, 1, 2].map(k => ({ lf: Math.max(0, Math.min(1, lfs[k])), lon: px[k] * tx + pz[k] * tz, width: w, kind: 0 }));
        dst.tris.push(baseV + a, baseV + b2, baseV + c);
        dst.skin.push({ kind: 0, corners });
        denseStats.skippedTris++;
      }
    }
    for (const t of tiles) {
      const r = tileRoads[t.idx];
      t.layers.Roads = { verts: new Float32Array(r.verts), tris: new Uint32Array(r.tris) };
      t.roadSkin = r.skin;
      t.roadSkinFallback = 0;
      t.roadCtrl = new Uint8Array(r.ctrl);
      t._roadDenseMap = r.denseMap;
    }
    console.log(`road spline densify: comps=${denseStats.comps} srcSegs=${denseStats.srcSegs} curvySegs=${denseStats.curvySegs} outSegs=${denseStats.outSegs} roadTris=${tiles.reduce((a, t) => a + t.layers.Roads.tris.length / 3, 0)} skippedTris=${denseStats.skippedTris}`);
  }

  // ---- 7) stitch seam gaps with bridge quads + extra conform samples ----
  const bridgeVerts = Array.from({ length: 24 }, () => []);
  const bridgeTris = Array.from({ length: 24 }, () => []);
  const bridgeSkin = Array.from({ length: 24 }, () => []);
  const extraSamples = [];
  let bridged = 0;
  for (const p of seamPairs) {
    const sa = p.a.comp.stations[p.a.si], sb = p.b.comp.stations[p.b.si];
    const A0 = worldOf(p.a.comp, sa.ia), A1 = worldOf(p.a.comp, sa.ib);
    const B0 = worldOf(p.b.comp, sb.ia), B1 = worldOf(p.b.comp, sb.ib);
    const aAt0 = attrOf(p.a.comp, sa.ia), aAt1 = attrOf(p.a.comp, sa.ib);
    const bAt0 = attrOf(p.b.comp, sb.ia), bAt1 = attrOf(p.b.comp, sb.ib);
    const d00 = Math.hypot(A0[0] - B0[0], A0[2] - B0[2]) + Math.hypot(A1[0] - B1[0], A1[2] - B1[2]);
    const d01 = Math.hypot(A0[0] - B1[0], A0[2] - B1[2]) + Math.hypot(A1[0] - B0[0], A1[2] - B0[2]);
    let BL, BR, bAtL, bAtR;
    if (d00 <= d01) { BL = B0; BR = B1; bAtL = bAt0; bAtR = bAt1; }
    else { BL = B1; BR = B0; bAtL = bAt1; bAtR = bAt0; }
    // bridge quad A0-A1-BR-BL (top face); drop degenerate
    const ca = [(A0[0] + A1[0]) * 0.5, (A0[1] + A1[1]) * 0.5, (A0[2] + A1[2]) * 0.5];
    const cb = [(B0[0] + B1[0]) * 0.5, (B0[1] + B1[1]) * 0.5, (B0[2] + B1[2]) * 0.5];
    const gapLen = Math.hypot(ca[0] - cb[0], ca[2] - cb[2]);
    const baseLon = aAt0 ? aAt0.lon : 0;
    const bAtLb = bAtL ? { lf: bAtL.lf, lon: baseLon + gapLen, width: bAtL.width, kind: bAtL.kind } : null;
    const bAtRb = bAtR ? { lf: bAtR.lf, lon: baseLon + gapLen, width: bAtR.width, kind: bAtR.kind } : null;
    const cornerA = (pt, at) => ({ pt, at: at || { lf: 0, lon: baseLon, width: 2, kind: 0 } });
    const a0 = cornerA(A0, aAt0), a1 = cornerA(A1, aAt1), bl = cornerA(BL, bAtLb), br = cornerA(BR, bAtRb);
    const kind = aAt0 ? aAt0.kind : 0;
    const tris = [[a0, a1, br], [a0, br, bl]];
    const ti = p.a.comp.tileIdx;
    const bv = bridgeVerts[ti], bt = bridgeTris[ti], bs = bridgeSkin[ti];
    for (const tri of tris) {
      // converter top faces have world cross.y < 0 (runtime flips them up)
      const P0 = tri[0].pt, P1 = tri[1].pt, P2 = tri[2].pt;
      const e1 = [P1[0] - P0[0], P1[1] - P0[1], P1[2] - P0[2]];
      const e2 = [P2[0] - P0[0], P2[1] - P0[1], P2[2] - P0[2]];
      const cy = e1[2] * e2[0] - e1[0] * e2[2];
      let Q1 = 1, Q2 = 2;
      if (cy > 0) { Q1 = 2; Q2 = 1; }
      const base = bv.length / 3;
      const q1 = tri[Q1].pt, q2 = tri[Q2].pt;
      bv.push(P0[0], P0[1], P0[2], q1[0], q1[1], q1[2], q2[0], q2[1], q2[2]);
      bt.push(base, base + 1, base + 2);
      bs.push({ kind, corners: [tri[0].at, tri[Q1].at, tri[Q2].at] });
    }
    // midpoint samples for terrain conformity under the bridge
    const nsub = Math.max(1, Math.round(gapLen / 6));
    for (let k = 0; k <= nsub; k++) {
      const t = nsub ? k / nsub : 0.5;
      extraSamples.push([ca[0] + (cb[0] - ca[0]) * t, ca[1] + (cb[1] - ca[1]) * t, ca[2] + (cb[2] - ca[2]) * t]);
    }
    bridged++;
  }
  for (let ti = 0; ti < 24; ti++) {
    if (!bridgeTris[ti].length) continue;
    const m = tiles[ti].layers.Roads;
    const nv = m.verts.length / 3, addV = bridgeVerts[ti].length / 3;
    const verts = new Float32Array((nv + addV) * 3);
    verts.set(m.verts, 0); verts.set(bridgeVerts[ti], nv * 3);
    const tris = new Uint32Array(m.tris.length + bridgeTris[ti].length);
    tris.set(m.tris, 0);
    for (let i = 0; i < bridgeTris[ti].length; i++) tris[m.tris.length + i] = bridgeTris[ti][i] + nv;
    tiles[ti].layers.Roads = { verts, tris };
    tiles[ti].roadSkin = (tiles[ti].roadSkin || []).concat(bridgeSkin[ti]);
    const oldCtrl = tiles[ti].roadCtrl || new Uint8Array(nv);
    const ctrl = new Uint8Array(nv + addV);
    ctrl.set(oldCtrl.subarray(0, nv), 0);
    ctrl.fill(1, nv);
    tiles[ti].roadCtrl = ctrl;
  }
  // expose data for terrain conformity
  finalizeRoadNetwork.seamPairs = seamPairs;
  finalizeRoadNetwork.extraSamples = extraSamples;
  finalizeRoadNetwork.chains = chains;
  let seamMaxGap = 0, seamGapSum = 0;
  for (const p of seamPairs) { const a = p.a.pt, b = p.b.pt; const g = Math.hypot(a[0] - b[0], a[2] - b[2]); if (g > seamMaxGap) seamMaxGap = g; seamGapSum += g; }
  console.log(`road altitude solve: comps=${comps.length} chains=${chains.length} seamPairs=${seamPairs.length} seamBridgeQuads=${bridged} seamMaxGap=${seamMaxGap.toFixed(1)}m meanShift=${(sumShift / Math.max(1, shiftCnt)).toFixed(2)}m maxShift=${maxShift.toFixed(1)}m`);
}

function conformTerrainToRoads(tiles) {
  // ---- road samples: centerlines resampled every 6 m + road top vertices + bridges ----
  const samples = [];
  const addPolyline = pts => {
    // resample polyline at ~6 m
    let total = 0; const cum = [0];
    for (let i = 1; i < pts.length; i++) { total += Math.hypot(pts[i][0] - pts[i - 1][0], pts[i][2] - pts[i - 1][2]); cum.push(total); }
    if (total < 0.5) { samples.push(pts[0].slice()); return; }
    const steps = Math.max(1, Math.round(total / 6));
    let seg = 0;
    for (let k = 0; k <= steps; k++) {
      const target = total * k / steps;
      while (seg < pts.length - 2 && cum[seg + 1] < target) seg++;
      const a = pts[seg], b = pts[seg + 1];
      const sl = Math.max(1e-6, cum[seg + 1] - cum[seg]);
      const t = Math.max(0, Math.min(1, (target - cum[seg]) / sl));
      samples.push([a[0] + (b[0] - a[0]) * t, a[1] + (b[1] - a[1]) * t, a[2] + (b[2] - a[2]) * t]);
    }
  };
  for (const comp of ROAD_COMPONENTS) addPolyline(comp.stations.map(st => st.pt));
  for (const s of (finalizeRoadNetwork.extraSamples || [])) samples.push(s);
  // include road top-surface control vertices (original stations + skipped
  // comps + bridges) for edge coverage; dense spline intermediates are skipped
  // so the 30 m terrain bench stays identical to the station-level pipeline
  for (const t of tiles) {
    const v = t.layers.Roads.verts, ctrl = t.roadCtrl;
    for (let vi = 0; vi < v.length / 3; vi++) {
      if (ctrl && !ctrl[vi]) continue;
      samples.push([v[vi * 3], v[vi * 3 + 1], v[vi * 3 + 2]]);
    }
  }
  const hash = buildHash(samples, 32);
  let changed = 0, maxRise = 0, maxDrop = 0;
  for (const t of tiles) {
    for (let iz = 0; iz < t.ny; iz++) {
      const wz = t.z0 + iz * t.dz;
      for (let ix = 0; ix < t.nx; ix++) {
        const wx = t.x0 + ix * t.dx;
        const nr = nearest(hash, wx, wz, 38);
        if (!nr) continue;
        const w = 1 - smooth(23, 37, nr.d);
        if (w <= 0.001) continue;
        const idx = iz * t.nx + ix;
        const cur = t.h[idx];
        const target = nr.pt[1] - 0.30;
        const next = cur + (target - cur) * w;
        if (next > cur + 0.02) maxRise = Math.max(maxRise, next - cur);
        else if (next < cur - 0.02) maxDrop = Math.max(maxDrop, cur - next);
        if (Math.abs(next - cur) > 0.01) changed++;
        t.h[idx] = next;
      }
    }
  }
  // average shared terrain edge nodes again so seams stay exact
  for (let idx = 0; idx < 24; idx++) {
    const ci = idx % 4;
    if (ci < 3) {
      const a = tiles[idx], b = tiles[idx + 1];
      for (let r = 0; r < a.ny; r++) {
        const ia = r * a.nx + (a.nx - 1), ib = r * b.nx;
        const avg = (a.h[ia] + b.h[ib]) * 0.5; a.h[ia] = avg; b.h[ib] = avg;
      }
    }
  }
  for (let idx = 0; idx < 20; idx++) {
    const a = tiles[idx], b = tiles[idx + 4];
    for (let c = 0; c < a.nx; c++) {
      const ia = c, ib = (b.ny - 1) * b.nx + c;
      const avg = (a.h[ia] + b.h[ib]) * 0.5; a.h[ia] = avg; b.h[ib] = avg;
    }
  }
  console.log(`terrain conform to roads: samples=${samples.length} nodesChanged=${changed} maxRise=${maxRise.toFixed(1)}m maxDrop=${maxDrop.toFixed(1)}m`);
}

// ---------------------------------------------------------------------------
// Terrain seam transition blending (multi-row) + building/road clearance
// ---------------------------------------------------------------------------
function blendTerrainSeams(tiles, band = 3) {
  const w = k => (band + 1 - k) / (band + 1);
  for (let idx = 0; idx < 24; idx++) {
    const ci = idx % 4;
    if (ci < 3) {
      const a = tiles[idx], b = tiles[idx + 1];
      for (let r = 0; r < a.ny; r++) {
        const ia = r * a.nx + (a.nx - 1), ib = r * b.nx;
        const oa = a.h[ia], ob = b.h[ib], avg = (oa + ob) * 0.5;
        const da = avg - oa, db = avg - ob;
        for (let k = 0; k <= band; k++) {
          a.h[r * a.nx + (a.nx - 1 - k)] += da * w(k);
          b.h[r * b.nx + k] += db * w(k);
        }
      }
    }
  }
  for (let idx = 0; idx < 20; idx++) {
    const a = tiles[idx], b = tiles[idx + 4];
    if (a.nx !== b.nx) continue;
    for (let c = 0; c < a.nx; c++) {
      const ia = 0 * a.nx + c, ib = (b.ny - 1) * b.nx + c;
      const oa = a.h[ia], ob = b.h[ib], avg = (oa + ob) * 0.5;
      const da = avg - oa, db = avg - ob;
      for (let k = 0; k <= band; k++) {
        a.h[k * a.nx + c] += da * w(k);
        b.h[(b.ny - 1 - k) * b.nx + c] += db * w(k);
      }
    }
  }
}
function clearBuildingsOffRoads(tiles) {
  const cell = 40, hash = new Map();
  let triCount = 0;
  for (const t of tiles) {
    const v = t.layers.Roads.verts, tri = t.layers.Roads.tris;
    for (let i = 0; i + 2 < tri.length; i += 3) {
      const A = [v[tri[i] * 3], v[tri[i] * 3 + 2]], B = [v[tri[i + 1] * 3], v[tri[i + 1] * 3 + 2]], C = [v[tri[i + 2] * 3], v[tri[i + 2] * 3 + 2]];
      const minx = Math.min(A[0], B[0], C[0]) - 2, maxx = Math.max(A[0], B[0], C[0]) + 2;
      const minz = Math.min(A[1], B[1], C[1]) - 2, maxz = Math.max(A[1], B[1], C[1]) + 2;
      const id = triCount++;
      for (let ix = Math.floor(minx / cell); ix <= Math.floor(maxx / cell); ix++)
        for (let iz = Math.floor(minz / cell); iz <= Math.floor(maxz / cell); iz++) {
          const k = ix + ',' + iz; let arr = hash.get(k); if (!arr) { arr = []; hash.set(k, arr); } arr.push(id);
        }
      hash._tris = hash._tris || []; hash._tris.push([A, B, C]);
    }
  }
  const tris = hash._tris || [];
  const segInt = (a, b, c, d) => {
    const orient = (p, q, r) => (q[0] - p[0]) * (r[1] - p[1]) - (q[1] - p[1]) * (r[0] - p[0]);
    const o1 = orient(a, b, c), o2 = orient(a, b, d), o3 = orient(c, d, a), o4 = orient(c, d, b);
    return (o1 > 0) !== (o2 > 0) && (o3 > 0) !== (o4 > 0);
  };
  const ptSegD2 = (p, a, b) => {
    const vx = b[0] - a[0], vz = b[1] - a[1], L = vx * vx + vz * vz;
    let t = L > 1e-9 ? ((p[0] - a[0]) * vx + (p[1] - a[1]) * vz) / L : 0; t = Math.max(0, Math.min(1, t));
    const dx = p[0] - (a[0] + vx * t), dz = p[1] - (a[1] + vz * t); return dx * dx + dz * dz;
  };
  const ptIn = (poly, p) => {
    let inside = false;
    for (let i = 0, j = poly.length - 1; i < poly.length; j = i++) {
      const xi = poly[i][0], zi = poly[i][1], xj = poly[j][0], zj = poly[j][1];
      if (((zi > p[1]) !== (zj > p[1])) && (p[0] < (xj - xi) * (p[1] - zi) / (zj - zi) + xi)) inside = !inside;
    }
    return inside;
  };
  const ptInTri = (p, T) => {
    const [A, B, C] = T;
    const d1 = (p[0] - B[0]) * (A[1] - B[1]) - (A[0] - B[0]) * (p[1] - B[1]);
    const d2 = (p[0] - C[0]) * (B[1] - C[1]) - (B[0] - C[0]) * (p[1] - C[1]);
    const d3 = (p[0] - A[0]) * (C[1] - A[1]) - (C[0] - A[0]) * (p[1] - A[1]);
    const neg = d1 < 0 || d2 < 0 || d3 < 0, pos = d1 > 0 || d2 > 0 || d3 > 0;
    return !(neg && pos);
  };
  const conflict = (hull, T) => {
    const [A, B, C] = T;
    for (let i = 0; i < hull.length; i++) {
      const h0 = hull[i], h1 = hull[(i + 1) % hull.length];
      if (segInt(h0, h1, A, B) || segInt(h0, h1, B, C) || segInt(h0, h1, C, A)) return true;
      if (ptSegD2(h0, A, B) < 1.44 || ptSegD2(h0, B, C) < 1.44 || ptSegD2(h0, C, A) < 1.44) return true;
    }
    for (const P of [A, B, C, [(A[0] + B[0] + C[0]) / 3, (A[1] + B[1] + C[1]) / 3]]) {
      if (ptIn(hull, P)) return true;
      for (let i = 0; i < hull.length; i++) {
        const h0 = hull[i], h1 = hull[(i + 1) % hull.length];
        if (ptSegD2(P, h0, h1) < 1.44) return true;
      }
    }
    if (ptInTri(hull[0], [A, B, C])) return true;
    return false;
  };
  let dropped = 0, huge = 0, kept = 0;
  for (const t of tiles) {
    const out = [];
    for (const b of t.buildings) {
      const hull = [];
      for (const p of b.hull) hull.push([p[0], p[1]]);
      if (hull.length < 3) { dropped++; continue; }
      let minx = 1e9, maxx = -1e9, minz = 1e9, maxz = -1e9;
      for (const p of hull) { if (p[0] < minx) minx = p[0]; if (p[0] > maxx) maxx = p[0]; if (p[1] < minz) minz = p[1]; if (p[1] > maxz) maxz = p[1]; }
      if (Math.max(maxx - minx, maxz - minz) > 85) { huge++; dropped++; continue; }
      const ids = new Set();
      for (let ix = Math.floor((minx - 2) / cell); ix <= Math.floor((maxx + 2) / cell); ix++)
        for (let iz = Math.floor((minz - 2) / cell); iz <= Math.floor((maxz + 2) / cell); iz++) {
          const arr = hash.get(ix + ',' + iz); if (arr) for (const id of arr) ids.add(id);
        }
      let bad = false;
      for (const id of ids) { if (conflict(hull, tris[id])) { bad = true; break; } }
      if (bad) { dropped++; continue; }
      out.push(b); kept++;
    }
    t.buildings = out;
  }
  console.log(`building/road clearance: kept=${kept} dropped=${dropped} (giantHulls=${huge}) roadTris=${triCount}`);
}

// ---------------- load all 24 tiles ----------------
const zipName = IN_ZIP.replace(/\\/g, '/');
let zip = null;
try { zip = readZipBuf(fs.readFileSync(IN_ZIP)); } catch (e) { zip = null; }
function getModelXml(id) {
  if (zip) {
    const key = Object.keys(zip.entries).find(k => k.includes('tile-' + id + '-') && k.endsWith('.3mf'));
    if (key) {
      const inner = zipExtract(zip, key);
      const iz = readZipBuf(inner);
      const xml = zipExtract(iz, '3D/3dmodel.model');
      if (xml) return xml.toString('utf8');
    }
  }
  return fs.readFileSync(MODEL_DIR + id + '.model', 'utf8');
}

const tiles = [];
for (let idx = 0; idx < 24; idx++) {
  const id = ORDER[idx], [cx, cy] = tileCenterMm(idx);
  const xml = getModelXml(id);
  const tv = parseMesh(getObj(xml, 'Terrain')).vs.filter(p => p[2] > 5.01);
  const ux = [...new Set(tv.map(p => p[0].toFixed(3)))].map(Number).sort((a, b) => a - b);
  const uy = [...new Set(tv.map(p => p[1].toFixed(3)))].map(Number).sort((a, b) => a - b);
  const nx = ux.length, ny = uy.length;
  const h = new Float64Array(nx * ny);
  const xim = new Map(ux.map((x, i) => [x.toFixed(3), i]));
  const yim = new Map(uy.map((y, i) => [y.toFixed(3), i]));
  for (const p of tv) {
    const ix = xim.get(p[0].toFixed(3)), iy = yim.get(p[1].toFixed(3));
    if (ix !== undefined && iy !== undefined) h[iy * nx + ix] = elevOf(p[2]);
  }
  const roadBuild = extractRoads(getObj(xml, 'Roads'), cx, cy, id, idx);
  const layers = {
    Roads: null,
    Water: extractTopMesh(getObj(xml, 'Water'), cx, cy),
    Parks: extractTopMesh(getObj(xml, 'Parks'), cx, cy),
    Trails: extractTopMesh(getObj(xml, 'Trails'), cx, cy),
  };
  const bres = extractBuildings(getObj(xml, 'Buildings'), cx, cy);
  tiles.push({
    idx, id, cx, cy, nx, ny, ux, uy, h,
    x0: (cx + ux[0]) * MM_H, z0: (cy + uy[0]) * MM_H,
    dx: (ux[nx - 1] - ux[0]) / (nx - 1) * MM_H,
    dz: (uy[ny - 1] - uy[0]) / (ny - 1) * MM_H,
    layers, roadBuild, buildings: bres.buildings, skipped: bres.skipped,
  });
  process.stdout.write(id + ' ');
}
console.log('\nloaded 24 tiles from ' + (zip ? '3MF zip' : 'extracted models'));
console.log(`road widths: OSM-matched components ${overrideHits}, fallback components ${overrideMiss}`);

// ---------------- seam blending (multi-row transition; columns differed up to 9.45 m) ----------------
blendTerrainSeams(tiles, 3);

function sampleGrid(t, wx, wz) {
  const fx = (wx - t.x0) / t.dx, fz = (wz - t.z0) / t.dz;
  if (fx < 0 || fz < 0 || fx > t.nx - 1 || fz > t.ny - 1) return NaN;
  const ix = Math.min(t.nx - 2, Math.floor(fx)), iz = Math.min(t.ny - 2, Math.floor(fz));
  const tx = fx - ix, tz = fz - iz;
  const a = t.h[iz * t.nx + ix], b = t.h[iz * t.nx + ix + 1], c = t.h[(iz + 1) * t.nx + ix], d = t.h[(iz + 1) * t.nx + ix + 1];
  return (a + (b - a) * tx) + ((c + (d - c) * tx) - (a + (b - a) * tx)) * tz;
}
const smooth = (a, b, x) => { const t = Math.max(0, Math.min(1, (x - a) / (b - a))); return t * t * (3 - 2 * t); };

// ---------------- road altitude/seam solve + terrain conformity ----------------
finalizeRoadNetwork(tiles);
conformTerrainToRoads(tiles);
clearBuildingsOffRoads(tiles);

// ---------------- water: carve shallow channels into the 30 m terrain grid ----------------
// Tile water surfaces sit slightly above fine DEM but the 30 m terrain grid
// can cover narrow rivers/lakes. Lower nearby grid nodes just below the water
// surface so water is always visible on top of terrain.
const waterPts = [];
for (const t of tiles) {
  const wv = t.layers.Water.verts;
  for (let i = 0; i < wv.length; i += 3) waterPts.push([wv[i], wv[i + 1], wv[i + 2]]);
}
function buildHash(pts, cell) {
  const map = new Map();
  for (let i = 0; i < pts.length; i++) {
    const p = pts[i];
    const k = Math.floor(p[0] / cell) + ',' + Math.floor(p[2] / cell);
    let a = map.get(k);
    if (!a) { a = []; map.set(k, a); }
    a.push(i);
  }
  return { map, cell, pts };
}
function nearest(hash, wx, wz, maxR) {
  const { map, cell, pts } = hash;
  const cx = Math.floor(wx / cell), cz = Math.floor(wz / cell);
  const rad = Math.ceil(maxR / cell);
  let best = null, bd2 = maxR * maxR;
  for (let iz = cz - rad; iz <= cz + rad; iz++) {
    for (let ix = cx - rad; ix <= cx + rad; ix++) {
      const a = map.get(ix + ',' + iz);
      if (!a) continue;
      for (const i of a) {
        const p = pts[i];
        const dx = wx - p[0], dz = wz - p[2];
        const d2 = dx * dx + dz * dz;
        if (d2 <= bd2) { bd2 = d2; best = p; }
      }
    }
  }
  return best ? { pt: best, d: Math.sqrt(bd2) } : null;
}
// Lower all 4 corner nodes of the 30 m terrain cell containing each point
// (points = [wx, surfaceY, wz]) so the bilinear terrain cell is guaranteed
// below the surface. Seam-shared edges are re-welded after carving.
function carveCellsBelow(surfaceYOffset, points) {
  let cells = 0, nodes = 0;
  for (const t of tiles) {
    const pts = points[t.idx];
    if (!pts || !pts.length) continue;
    for (const p of pts) {
      const fx = (p[0] - t.x0) / t.dx, fz = (p[2] - t.z0) / t.dz;
      if (fx < 0 || fz < 0 || fx > t.nx - 1 || fz > t.ny - 1) continue;
      const ix = Math.min(t.nx - 2, Math.max(0, Math.floor(fx)));
      const iz = Math.min(t.ny - 2, Math.max(0, Math.floor(fz)));
      const target = p[1] - surfaceYOffset;
      cells++;
      for (const [dx, dz] of [[0, 0], [1, 0], [0, 1], [1, 1]]) {
        const k = (iz + dz) * t.nx + (ix + dx);
        if (target < t.h[k]) { t.h[k] = target; nodes++; }
      }
    }
  }
  return { cells, nodes };
}
// Raise terrain nodes under floating road vertices (the buried-road carve
// only ever lowers terrain; with a narrow drawn carriageway some cells stay
// below the road, which ROADGAP reports as gt5 spikes). Never lowers the road.
function raiseCellsTowardRoad(points, clearance) {
  let cells = 0, nodes = 0;
  for (const t of tiles) {
    const pts = points[t.idx];
    if (!pts || !pts.length) continue;
    for (const p of pts) {
      const fx = (p[0] - t.x0) / t.dx, fz = (p[2] - t.z0) / t.dz;
      if (fx < 0 || fz < 0 || fx > t.nx - 1 || fz > t.ny - 1) continue;
      const ix = Math.min(t.nx - 2, Math.max(0, Math.floor(fx)));
      const iz = Math.min(t.ny - 2, Math.max(0, Math.floor(fz)));
      const target = p[1] - clearance;
      cells++;
      // Hard clamp like carveCellsBelow: bilinear terrain between nodes can
      // never exceed the max node, so this bounds the road-above-terrain gap.
      for (const [ddx, ddz] of [[0, 0], [1, 0], [0, 1], [1, 1]]) {
        const k = (iz + ddz) * t.nx + (ix + ddx);
        if (target > t.h[k]) { t.h[k] = target; nodes++; }
      }
    }
  }
  return { cells, nodes };
}
function weldSeamsMax() {
  for (let idx = 0; idx < 24; idx++) {
    const ci = idx % 4;
    if (ci < 3) {
      const a = tiles[idx], b = tiles[idx + 1];
      for (let r = 0; r < a.ny; r++) {
        const ia = r * a.nx + (a.nx - 1), ib = r * b.nx;
        const m = Math.max(a.h[ia], b.h[ib]);
        a.h[ia] = m; b.h[ib] = m;
      }
    }
  }
  for (let idx = 0; idx < 20; idx++) {
    const a = tiles[idx], b = tiles[idx + 4];
    for (let c = 0; c < a.nx; c++) {
      const ia = c, ib = (b.ny - 1) * b.nx + c;
      const m = Math.max(a.h[ia], b.h[ib]);
      a.h[ia] = m; b.h[ib] = m;
    }
  }
}
function weldSeamsMin() {
  for (let idx = 0; idx < 24; idx++) {
    const ci = idx % 4;
    if (ci < 3) {
      const a = tiles[idx], b = tiles[idx + 1];
      for (let r = 0; r < a.ny; r++) {
        const ia = r * a.nx + (a.nx - 1), ib = r * b.nx;
        const m = Math.min(a.h[ia], b.h[ib]);
        a.h[ia] = m; b.h[ib] = m;
      }
    }
  }
  for (let idx = 0; idx < 20; idx++) {
    const a = tiles[idx], b = tiles[idx + 4];
    for (let c = 0; c < a.nx; c++) {
      const ia = c, ib = (b.ny - 1) * b.nx + c;
      const m = Math.min(a.h[ia], b.h[ib]);
      a.h[ia] = m; b.h[ib] = m;
    }
  }
}

// (Water is draped as a surface overlay onto the terrain at the end; no terrain carve.)

// ---------------- buried-road carve ----------------
// Mostly roads sit 1-5 m ABOVE the coarse 30 m terrain grid (skirted at
// runtime); only ~1% of road vertices are buried under the interpolated grid
// (cuts/ridges). Lower the containing terrain cells below those vertices
// instead of lifting the road (keeps the true road grade smooth).
let roadCarveCells = 0, roadCarveNodes = 0, buriedLeft = 0;
for (let pass = 0; pass < 4; pass++) {
  const buriedByTile = tiles.map(() => []);
  let count = 0;
  for (const t of tiles) {
    const rv = t.layers.Roads.verts, ctrl = t.roadCtrl;
    for (let vi = 0; vi < rv.length / 3; vi++) {
      if (ctrl && !ctrl[vi]) continue;
      const i = vi * 3;
      const ty = sampleGrid(t, rv[i], rv[i + 2]);
      if (!isNaN(ty) && rv[i + 1] < ty - 0.05) { buriedByTile[t.idx].push([rv[i], rv[i + 1], rv[i + 2]]); count++; }
    }
  }
  buriedLeft = count;
  if (!count) break;
  const r = carveCellsBelow(0.35, buriedByTile);
  roadCarveCells += r.cells; roadCarveNodes += r.nodes;
  weldSeamsMin();
}
console.log('buried-road carve passes done; remaining buried vertices:', buriedLeft, 'cells:', roadCarveCells, 'nodes:', roadCarveNodes);

// ---------------- floating-road terrain raise ----------------
// Road vertices more than 0.6 m above the interpolated grid get the terrain
// raised to (road - 0.35 m) so the drawn road never floats over a void
// (ROADGAP gt5 gate). Two passes, then weld seams with max so neighbours match.
{
  let floatVerts = 0, raisedNodes = 0;
  for (let pass = 0; pass < 2; pass++) {
    const floatByTile = tiles.map(() => []);
    floatVerts = 0;
    for (const t of tiles) {
      const rv = t.layers.Roads.verts, ctrl = t.roadCtrl;
      for (let vi = 0; vi < rv.length / 3; vi++) {
        if (ctrl && !ctrl[vi]) continue;
        const i = vi * 3;
        const ty = sampleGrid(t, rv[i], rv[i + 2]);
        if (!isNaN(ty) && rv[i + 1] > ty + 0.6) { floatByTile[t.idx].push([rv[i], rv[i + 1], rv[i + 2]]); floatVerts++; }
      }
    }
    if (!floatVerts) break;
    const rr = raiseCellsTowardRoad(floatByTile, 0.35);
    raisedNodes += rr.nodes;
    weldSeamsMax();
  }
  console.log('floating-road terrain raise: remaining floating verts:', floatVerts, 'nodes raised:', raisedNodes);
}

// ---------------- conform overlays to the terrain ----------------
// Road control vertices (original stations, skipped comps, bridges) are lifted
// if the 30 m terrain pokes above them (same rule as the station-level
// pipeline); dense spline intermediates then follow the lifted control
// heights along their segment so the curved ribbon grade stays continuous.
let roadLifted = 0, roadMaxLift = 0, waterLifted = 0, waterMaxLift = 0;
for (const t of tiles) {
  const rv = t.layers.Roads.verts, ctrl = t.roadCtrl;
  for (let vi = 0; vi < rv.length / 3; vi++) {
    if (ctrl && !ctrl[vi]) continue;
    const i = vi * 3;
    const ty = sampleGrid(t, rv[i], rv[i + 2]);
    if (!isNaN(ty) && rv[i + 1] < ty + 0.12) {
      roadMaxLift = Math.max(roadMaxLift, ty + 0.12 - rv[i + 1]);
      rv[i + 1] = ty + 0.12; roadLifted++;
    }
  }
  if (t._roadDenseMap) {
    for (const e of t._roadDenseMap) {
      rv[e.li * 3 + 1] = rv[e.l0 * 3 + 1] + (rv[e.l1 * 3 + 1] - rv[e.l0 * 3 + 1]) * e.u;
      rv[e.ri * 3 + 1] = rv[e.r0 * 3 + 1] + (rv[e.r1 * 3 + 1] - rv[e.r0 * 3 + 1]) * e.u;
    }
  }
  // Water is a flat colour surface overlay -> drape onto terrain (rivers/lakes
  // stay visible on the 30 m grid and never float or wall off).
  const wv = t.layers.Water.verts;
  for (let i = 0; i < wv.length; i += 3) {
    const ty = sampleGrid(t, wv[i], wv[i + 2]);
    if (!isNaN(ty)) { wv[i + 1] = ty + 0.12; waterLifted++; }
  }
  // Parks and trails are flat colour inlays -> drape onto terrain.
  for (const layer of ['Parks', 'Trails']) {
    const v = t.layers[layer].verts;
    for (let i = 0; i < v.length; i += 3) {
      const ty = sampleGrid(t, v[i], v[i + 2]);
      if (!isNaN(ty)) v[i + 1] = ty + 0.12;
    }
  }
  // Ground buildings on the conformed terrain: extend the wall base down to
  // the lowest corner and keep roofs clear if terrain rose around a house.
  for (const b of t.buildings) {
    let mn = 1e9, mx = -1e9;
    for (const p of b.hull) { const ty = sampleGrid(t, p[0], p[1]); if (!isNaN(ty)) { if (ty < mn) mn = ty; if (ty > mx) mx = ty; } }
    if (mn < 1e8) {
      b.baseY = Math.min(b.baseY, mn - 0.8);
      b.topY = Math.max(b.topY, mx + 2.5);
    }
  }
}
console.log(`road lifted: ${roadLifted} maxLift=${roadMaxLift.toFixed(2)}m; water lifted: ${waterLifted} maxLift=${waterMaxLift.toFixed(2)}m`);

// ---------------- validation stats ----------------
const stats = { layers: {}, overlayDelta: {}, tiles: [], roadLifted };
for (const layer of ['Roads', 'Water', 'Parks', 'Trails']) stats.overlayDelta[layer] = { n: 0, sum: 0, min: 1e9, max: -1e9, below03: 0 };
for (const layer of ['Roads', 'Water', 'Parks', 'Trails']) stats.layers[layer] = { v: 0, t: 0 };
let totalBuildings = 0;
for (const t of tiles) {
  let ymin = 1e9, ymax = -1e9;
  for (const v of t.h) { if (v < ymin) ymin = v; if (v > ymax) ymax = v; }
  t._ymin = ymin; t._ymax = ymax;
  for (const layer of ['Roads', 'Water', 'Parks', 'Trails']) {
    const m = t.layers[layer], v = m.verts;
    stats.layers[layer].v += v.length / 3;
    stats.layers[layer].t += m.tris.length / 3;
    const od = stats.overlayDelta[layer];
    for (let i = 0; i < v.length; i += 3) {
      const d = v[i + 1] - sampleGrid(t, v[i], v[i + 2]);
      if (isNaN(d)) continue;
      od.n++; od.sum += d;
      if (d < od.min) od.min = d;
      if (d > od.max) od.max = d;
      if (d < -0.3) od.below03++;
    }
  }
  totalBuildings += t.buildings.length;
  stats.tiles.push({ id: t.id, nx: t.nx, ny: t.ny, ymin: +ymin.toFixed(1), ymax: +ymax.toFixed(1), buildings: t.buildings.length });
}
stats.buildings = totalBuildings;
for (const [k, v] of Object.entries(stats.overlayDelta)) {
  console.log(`overlay ${k}: tris=${stats.layers[k].t} avgDelta=${(v.sum / Math.max(1, v.n)).toFixed(2)}m min=${v.min.toFixed(2)}m max=${v.max.toFixed(2)}m below-0.3m=${v.below03}/${v.n}`);
}
console.log('buildings:', totalBuildings);

// ---------------- write binary ----------------
const chunks = [];
const hdr = Buffer.alloc(8);
hdr.write('KFM1', 0, 'ascii');
hdr.writeInt32LE(2, 4);
chunks.push(hdr);
const wI = v => { const b = Buffer.alloc(4); b.writeInt32LE(v | 0); return b; };
const wF = v => { const b = Buffer.alloc(4); b.writeFloatLE(v); return b; };
const wFA = a => { const b = Buffer.alloc(a.length * 4); for (let i = 0; i < a.length; i++) b.writeFloatLE(a[i], i * 4); return b; };
const wUA = a => { const b = Buffer.alloc(a.length * 4); for (let i = 0; i < a.length; i++) b.writeUInt32LE(a[i], i * 4); return b; };
chunks.push(wI(24));
for (const t of tiles) {
  const ymin = t._ymin, yr = Math.max(0.001, t._ymax - ymin);
  const qh = new Uint16Array(t.nx * t.ny);
  for (let i = 0; i < t.h.length; i++) qh[i] = Math.max(0, Math.min(65535, Math.round((t.h[i] - ymin) / yr * 65535)));
  chunks.push(wI(t.nx), wI(t.ny), wF(t.x0), wF(t.z0), wF(t.dx), wF(t.dz), wF(ymin), wF(yr));
  chunks.push(Buffer.from(qh.buffer));
  for (const layer of ['Roads', 'Water', 'Parks', 'Trails']) {
    const m = t.layers[layer];
    chunks.push(wI(m.verts.length / 3), wI(m.tris.length / 3));
    chunks.push(wFA(m.verts), wUA(m.tris));
  }
  chunks.push(wI(t.buildings.length));
  for (const b of t.buildings) {
    chunks.push(wF(b.baseY), wF(b.topY), Buffer.from([Math.min(255, b.hull.length)]));
    const hx = [];
    for (const p of b.hull) hx.push(p[0], p[1]);
    chunks.push(wFA(hx));
  }
}
const buf = Buffer.concat(chunks);
fs.mkdirSync(require('path').dirname(OUT_BIN), { recursive: true });
fs.writeFileSync(OUT_BIN, buf);
if (STATS_OUT) fs.writeFileSync(STATS_OUT, JSON.stringify(stats, null, 1));
console.log(`wrote ${OUT_BIN} (${(buf.length / 1048576).toFixed(2)} MB)`);

// ---------------- write road-skin sidecar (KRS1) ----------------
// Runtime road texture/lane-line attributes aligned 1:1 with each tile's
// Roads triangles in fullmap.bytes:
//   magic "KRS1", int32 version(1), int32 tileCount(24)
//   per tile: int32 triCount;
//     per triangle: uint8 kind (0 Lane1, 1 TwoLane, 2 TwoLaneBike, 3 FourLane);
//       3 corners in index order: uint8 lf*255, uint8 width/16*255, float32 lon
const SKIN_OUT = OUT_BIN.replace(/\.bytes$/i, '') + '_roadskin.bytes';
{
  const skinChunks = [];
  const sh = Buffer.alloc(12);
  sh.write('KRS1', 0, 'ascii');
  sh.writeInt32LE(1, 4);
  sh.writeInt32LE(24, 8);
  skinChunks.push(sh);
  let totalTris = 0, fallbackTris = 0, bridgeTrisCount = 0, badLf = 0, badLon = 0;
  const kindCounts = [0, 0, 0, 0];
  for (const t of tiles) {
    const tris = t.layers.Roads.tris;
    const tc = tris.length / 3;
    const skin = t.roadSkin || [];
    const tb = Buffer.alloc(4 + tc * 19);
    tb.writeInt32LE(tc, 0);
    let off = 4;
    for (let i = 0; i < tc; i++) {
      const s = skin[i];
      if (!s) {
        // should not happen; emit plain fallback
        fallbackTris++;
        tb.writeUInt8(0, off++);
        for (let k = 0; k < 3; k++) { tb.writeUInt8(k === 1 ? 255 : 0, off++); tb.writeUInt8(64, off++); tb.writeFloatLE(0, off); off += 4; }
        continue;
      }
      const kd = Math.max(0, Math.min(3, s.kind | 0));
      kindCounts[kd]++;
      tb.writeUInt8(kd, off++);
      for (let k = 0; k < 3; k++) {
        const c = s.corners[k];
        let lf = Number.isFinite(c.lf) ? c.lf : 0;
        if (lf < -0.01 || lf > 1.01) badLf++;
        lf = Math.max(0, Math.min(1, lf));
        const w = Number.isFinite(c.width) ? Math.max(0.2, Math.min(16, c.width)) : 2;
        let lon = Number.isFinite(c.lon) ? c.lon : 0;
        if (!Number.isFinite(c.lon)) badLon++;
        tb.writeUInt8(Math.round(lf * 255), off++);
        tb.writeUInt8(Math.round(w / 16 * 255), off++);
        tb.writeFloatLE(lon, off); off += 4;
      }
    }
    skinChunks.push(tb);
    totalTris += tc;
  }
  const sbuf = Buffer.concat(skinChunks);
  fs.writeFileSync(SKIN_OUT, sbuf);
  console.log(`wrote ${SKIN_OUT} (${(sbuf.length / 1048576).toFixed(2)} MB) roadSkinTris=${totalTris} fallback=${fallbackTris} kinds=[${kindCounts.join(',')}] orientationSwaps=${roadOrientationSwaps} badLf=${badLf} badLon=${badLon}`);
}

