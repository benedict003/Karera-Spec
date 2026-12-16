// Independent FullMap accuracy check against a fresh OpenStreetMap extract
// (the same public road network Google Maps displays, ODbL).
//
// Usage:
//   node Tools/verify_fullmap_osm.js [fullmap.bytes] [--cache osm.json] [--refresh]
//
// Queries Overpass for every highway in the FullMap's real-world rectangle,
// projects each OSM geometry node into FullMap world coordinates and measures
// its XZ distance to the nearest FullMap road-top triangle.
const fs = require('fs');
const path = require('path');

const LON0 = 121.41811, LON1 = 121.61350;
const LAT0 = 16.45420, LAT1 = 16.71019;
const X0 = -10400, X1 = 10400, Z0 = -15234.96, Z1 = 13000;
const PUBLIC = new Set([
  'motorway', 'trunk', 'primary', 'secondary', 'tertiary',
  'unclassified', 'residential', 'living_street',
  'motorway_link', 'trunk_link', 'primary_link', 'secondary_link', 'tertiary_link',
]);

const args = process.argv.slice(2);
const cacheIdx = args.indexOf('--cache');
const cachePath = cacheIdx >= 0 ? args[cacheIdx + 1] : path.join(require('os').tmpdir(), 'karera_fullmap_osm.json');
const binPath = args.find((a, i) => !a.startsWith('--') && !(cacheIdx >= 0 && i === cacheIdx + 1))
  || path.join(__dirname, '..', 'Assets', 'KareraSpec', 'Resources', 'Data', 'fullmap.bytes');
const refresh = args.includes('--refresh');

const toW = (lon, lat) => [
  X0 + (lon - LON0) / (LON1 - LON0) * (X1 - X0),
  Z0 + (lat - LAT0) / (LAT1 - LAT0) * (Z1 - Z0),
];

function readRoads(file) {
  const buf = fs.readFileSync(file);
  if (buf.toString('ascii', 0, 4) !== 'KFM1') throw new Error('not a KFM1 fullmap.bytes');
  let off = 12;
  const rI = () => { const v = buf.readInt32LE(off); off += 4; return v; };
  const rF = () => { const v = buf.readFloatLE(off); off += 4; return v; };
  const tris = [];
  for (let t = 0; t < 24; t++) {
    const nx = rI(), ny = rI();
    rF(); rF(); rF(); rF(); rF(); rF();
    off += nx * ny * 2;
    for (let l = 0; l < 4; l++) {
      const vc = rI(), tc = rI();
      const vOff = off;
      off += vc * 12;
      const tOff = off;
      if (l === 0) {
        for (let i = 0; i < tc; i++) {
          const ia = buf.readUInt32LE(tOff + i * 12);
          const ib = buf.readUInt32LE(tOff + i * 12 + 4);
          const ic = buf.readUInt32LE(tOff + i * 12 + 8);
          tris.push(
            buf.readFloatLE(vOff + ia * 12), buf.readFloatLE(vOff + ia * 12 + 8),
            buf.readFloatLE(vOff + ib * 12), buf.readFloatLE(vOff + ib * 12 + 8),
            buf.readFloatLE(vOff + ic * 12), buf.readFloatLE(vOff + ic * 12 + 8),
          );
        }
      }
      off += tc * 12;
    }
    const nb = rI();
    for (let b = 0; b < nb; b++) {
      off += 8;
      const hn = buf[off++];
      off += hn * 8;
    }
  }
  return tris;
}

function distSeg(px, pz, ax, az, bx, bz) {
  const vx = bx - ax, vz = bz - az;
  const L = vx * vx + vz * vz;
  let t = L > 1e-9 ? ((px - ax) * vx + (pz - az) * vz) / L : 0;
  t = Math.max(0, Math.min(1, t));
  const dx = px - (ax + vx * t), dz = pz - (az + vz * t);
  return Math.hypot(dx, dz);
}

function insideTri(px, pz, ax, az, bx, bz, cx, cz) {
  const d1 = (px - bx) * (az - bz) - (ax - bx) * (pz - bz);
  const d2 = (px - cx) * (bz - cz) - (bx - cx) * (pz - cz);
  const d3 = (px - ax) * (cz - az) - (cx - ax) * (pz - az);
  const neg = d1 < 0 || d2 < 0 || d3 < 0;
  const pos = d1 > 0 || d2 > 0 || d3 > 0;
  return !(neg && pos);
}

async function fetchOsm() {
  if (!refresh && fs.existsSync(cachePath)) {
    const txt = fs.readFileSync(cachePath, 'utf8');
    if (txt.length > 1000) return JSON.parse(txt);
  }
  const bbox = [LAT0 - 0.002, LON0 - 0.002, LAT1 + 0.002, LON1 + 0.002].map(v => v.toFixed(5)).join(',');
  const query = `[out:json][timeout:120];way["highway"](${bbox});out geom;`;
  const endpoints = [
    'https://overpass.kumi.systems/api/interpreter',
    'https://overpass-api.de/api/interpreter',
  ];
  let lastErr = null;
  for (const ep of endpoints) {
    try {
      const t0 = Date.now();
      const r = await fetch(ep, {
        method: 'POST',
        headers: { 'User-Agent': 'KareraSpecMapAudit/1.0', 'Accept': 'application/json', 'Content-Type': 'application/x-www-form-urlencoded' },
        body: 'data=' + encodeURIComponent(query),
        signal: AbortSignal.timeout(120000),
      });
      if (!r.ok) throw new Error('HTTP ' + r.status);
      const json = await r.json();
      fs.writeFileSync(cachePath, JSON.stringify(json));
      console.log(`OSM fetch OK from ${new URL(ep).host} in ${((Date.now() - t0) / 1000).toFixed(1)}s (${json.elements.length} ways)`);
      return json;
    } catch (e) { lastErr = e; console.log('OSM endpoint failed', ep, e.message); }
  }
  throw lastErr;
}

(async () => {
  const tris = readRoads(binPath);
  console.log(`FullMap ${path.basename(binPath)}: ${tris.length / 6} road triangles`);
  const grid = new Map();
  const CS = 150;
  const key = (ix, iz) => ix + ',' + iz;
  for (let ti = 0; ti < tris.length; ti += 6) {
    const ax = tris[ti], az = tris[ti + 1], bx = tris[ti + 2], bz = tris[ti + 3], cx = tris[ti + 4], cz = tris[ti + 5];
    const mnx = Math.min(ax, bx, cx), mxx = Math.max(ax, bx, cx);
    const mnz = Math.min(az, bz, cz), mxz = Math.max(az, bz, cz);
    for (let ix = Math.floor(mnx / CS); ix <= Math.floor(mxx / CS); ix++)
      for (let iz = Math.floor(mnz / CS); iz <= Math.floor(mxz / CS); iz++) {
        const k = key(ix, iz); let a = grid.get(k); if (!a) { a = []; grid.set(k, a); } a.push(ti);
      }
  }
  function nearestRoad(px, pz) {
    const cx = Math.floor(px / CS), cz = Math.floor(pz / CS);
    let best = Infinity;
    for (let dx = -1; dx <= 1; dx++) for (let dz = -1; dz <= 1; dz++) {
      const a = grid.get(key(cx + dx, cz + dz)); if (!a) continue;
      for (const ti of a) {
        const ax = tris[ti], az = tris[ti + 1], bx = tris[ti + 2], bz = tris[ti + 3], cx2 = tris[ti + 4], cz2 = tris[ti + 5];
        if (insideTri(px, pz, ax, az, bx, bz, cx2, cz2)) return 0;
        let d = distSeg(px, pz, ax, az, bx, bz);
        d = Math.min(d, distSeg(px, pz, bx, bz, cx2, cz2));
        d = Math.min(d, distSeg(px, pz, cx2, cz2, ax, az));
        if (d < best) best = d;
      }
    }
    // No road triangle within ~450 m: report a finite sentinel so percentiles
    // remain readable (these are remote OSM stubs absent from TerraPrinter).
    return best === Infinity ? 999 : best;
  }

  const osm = await fetchOsm();
  const all = [], pub = [], byClass = {}, outliers = [];
  let waysIn = 0, named = new Set();
  for (const el of osm.elements) {
    if (el.type !== 'way' || !el.geometry || !el.tags || !el.tags.highway) continue;
    const cls = el.tags.highway;
    const access = el.tags.access || '';
    const pts = el.geometry.map(g => toW(g.lon, g.lat))
      .filter(([x, z]) => x >= X0 && x <= X1 && z >= Z0 && z <= Z1);
    if (pts.length < 2) continue;
    waysIn++;
    if (el.tags.name || el.tags.ref) named.add(el.tags.name || el.tags.ref);
    const isPublic = PUBLIC.has(cls) && access !== 'private' && access !== 'no';
    for (const [x, z] of pts) {
      const d = nearestRoad(x, z);
      all.push({ d, cls, name: el.tags.name || '', ref: el.tags.ref || '', x, z });
      if (isPublic) {
        pub.push(d);
        if (!byClass[cls]) byClass[cls] = [];
        byClass[cls].push(d);
        if (d > 25) outliers.push({ d, cls, name: el.tags.name || '', ref: el.tags.ref || '', x, z });
      }
    }
  }
  const q = (a, p) => { const s = a.slice().sort((x, y) => x - y); return s[Math.floor((s.length - 1) * p)] || 0; };
  const stats = (a) => {
    const s = a.slice().sort((x, y) => x - y);
    return {
      n: s.length,
      med: q(s, 0.5), p75: q(s, 0.75), p90: q(s, 0.9), p95: q(s, 0.95), p99: q(s, 0.99),
      max: q(s, 1), within5: 100 * s.filter(d => d <= 5).length / Math.max(1, s.length),
      within10: 100 * s.filter(d => d <= 10).length / Math.max(1, s.length),
    };
  };
  const f = v => v.toFixed(2);
  const ps = stats(pub);
  console.log(`OSM ways in rect: ${waysIn}, distinct named roads: ${named.size}`);
  console.log(`PUBLIC highway sample points: n=${ps.n}  median=${f(ps.med)} m  p75=${f(ps.p75)}  p90=${f(ps.p90)}  p95=${f(ps.p95)}  p99=${f(ps.p99)}  max=${f(ps.max)}  <=5m=${ps.within5.toFixed(1)}%  <=10m=${ps.within10.toFixed(1)}%`);
  for (const cls of Object.keys(byClass).sort((a, b) => byClass[b].length - byClass[a].length)) {
    const st = stats(byClass[cls]);
    console.log(`  ${cls.padEnd(16)} n=${String(st.n).padStart(5)}  med=${f(st.med).padStart(5)}  p90=${f(st.p90).padStart(5)}  p99=${f(st.p99).padStart(6)}  <=10m=${st.within10.toFixed(1)}%`);
  }
  const as = stats(all.map(o => o.d));
  console.log(`ALL highway classes (incl. service/private/tracks): n=${as.n}  median=${f(as.med)} m  p90=${f(as.p90)}  <=10m=${as.within10.toFixed(1)}%`);
  console.log(`Public points >25m: ${outliers.length} (${(100 * outliers.length / Math.max(1, ps.n)).toFixed(2)}%)`);
  outliers.sort((a, b) => b.d - a.d);
  for (const o of outliers.slice(0, 10))
    console.log(`  ${o.d.toFixed(1)}m  ${o.cls}  ${o.ref} ${o.name}  at (${o.x.toFixed(0)}, ${o.z.toFixed(0)})`);
})();
