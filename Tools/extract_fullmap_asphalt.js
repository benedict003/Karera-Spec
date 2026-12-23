// Extracts the asphalt road corridors of the FullMap into a compact runtime
// JSON so Karera/RoadSkin can draw them as asphalt instead of concrete slabs.
//
// Usage:
//   node Tools/extract_fullmap_asphalt.js [osm.json] [out.json] [--refresh]
//
// Sources (OpenStreetMap extract, ODbL, same rect/projection as
// verify_fullmap_osm.js, cached at os.tmpdir()/karera_fullmap_osm.json):
//   1. The baked 47.2 km race route (tracks.json fullmap points): the
//      Gundaway -> Diffun -> Cordon road trip corridor (user: asphalt).
//   2. OSM highway ways tagged surface=asphalt.
//   3. Named roads of the two corridors the user reported as asphalt:
//      Gundaway-Burgos Road, Santo Domingo Street, B. Aquino Boulevard,
//      Cordon-Aurora Boundary Road, Cordon-Diffun-Maddela-Aurora Road,
//      Cordon-Raniag Road (Gundaway -> Diffun -> Cordon) and
//      Saguday - Santiago City Road + Magsaysay Street (Mangandingay -> Santiago).
//   4. The unnamed connector ways on those two road chains (by OSM way id):
//      48115045 (Mangandingay secondary), 297468112 (Diffun connector),
//      the Diffun route tertiary ways and the Maharlika/Panganiban link into
//      Santiago City.
//
// Output (JsonUtility-friendly):
//   { "source": "...", "lines": [ { "p": [x0,z0,x1,z1,...] } ] }
// World metres, 0.1 m rounded. Runtime test: road triangle centroid within
// FM_ASPHALT_TOL metres of a line (TrackBuilder.FullMapDressing).
'use strict';
const fs = require('fs');
const path = require('path');
const os = require('os');

const ROOT = path.join(__dirname, '..');
const args = process.argv.slice(2);
const refresh = args.includes('--refresh');
const pos = args.filter(a => !a.startsWith('--'));
const CACHE = pos[0] || path.join(os.tmpdir(), 'karera_fullmap_osm.json');
const OUT = pos[1] || path.join(ROOT, 'Assets', 'KareraSpec', 'Resources', 'Data', 'fullmap_asphalt.json');
const TRACKS = path.join(ROOT, 'Assets', 'KareraSpec', 'Resources', 'Data', 'tracks.json');

const LON0 = 121.41811, LON1 = 121.61350;
const LAT0 = 16.45420, LAT1 = 16.71019;
const X0 = -10400, X1 = 10400, Z0 = -15234.96, Z1 = 13000;
const toW = (lon, lat) => [
  X0 + (lon - LON0) / (LON1 - LON0) * (X1 - X0),
  Z0 + (lat - LAT0) / (LAT1 - LAT0) * (Z1 - Z0),
];

const NAMES = new Set([
  'Gundaway-Burgos Road', 'Santo Domingo Street', 'B. Aquino Boulevard',
  'Cordon-Aurora Boundary Road', 'Cordon-Diffun-Maddela-Aurora Road',
  'Cordon-Raniag Road',
  'Saguday - Santiago City Road', 'Magsaysay Street',
]);
const IDS = new Set([
  48115045, 297468112, 346925850, 346925812, 359309330, 359309332,
  838024852, 968293832, 245252412, 1175782703,
  111579321, 849778195, 1017404551,
]);

async function fetchOsm() {
  if (!refresh && fs.existsSync(CACHE)) {
    const txt = fs.readFileSync(CACHE, 'utf8');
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
      const r = await fetch(ep, {
        method: 'POST',
        headers: { 'User-Agent': 'KareraSpecMapAudit/1.0', 'Accept': 'application/json', 'Content-Type': 'application/x-www-form-urlencoded' },
        body: 'data=' + encodeURIComponent(query),
        signal: AbortSignal.timeout(120000),
      });
      if (!r.ok) throw new Error('HTTP ' + r.status);
      const json = await r.json();
      fs.writeFileSync(CACHE, JSON.stringify(json));
      console.log(`OSM fetch OK from ${new URL(ep).host} (${json.elements.length} ways)`);
      return json;
    } catch (e) { lastErr = e; console.log('OSM endpoint failed', ep, e.message); }
  }
  throw lastErr;
}

(async () => {
  const osm = await fetchOsm();
  const ways = osm.elements.filter(e => e.type === 'way' && e.tags && e.tags.highway && e.geometry && e.geometry.length >= 2);
  const lines = [];
  const reasons = { route: 0, asphaltTag: 0, name: 0, id: 0 };
  const seen = new Set();

  // 1) race route polyline (Gundaway -> Diffun -> Cordon -> Raniag/Santiago)
  const tracks = JSON.parse(fs.readFileSync(TRACKS, 'utf8'));
  const fm = tracks.tracks.find(t => t.id === 'fullmap') || tracks.tracks[0];
  {
    const p = [];
    for (const q of fm.points) { p.push(Math.round(q.x * 10) / 10, Math.round(q.z * 10) / 10); }
    lines.push({ p });
    reasons.route++;
  }

  // 2-4) selected OSM ways
  for (const w of ways) {
    const t = w.tags;
    const isSurf = (t.surface || '').toLowerCase() === 'asphalt';
    const isName = NAMES.has(t.name || '');
    const isId = IDS.has(w.id);
    if (!isSurf && !isName && !isId) continue;
    if (seen.has(w.id)) continue;
    seen.add(w.id);
    if (isSurf) reasons.asphaltTag++;
    if (isName) reasons.name++;
    if (isId) reasons.id++;
    const p = [];
    for (const g of w.geometry) {
      const [x, z] = toW(g.lon, g.lat);
      p.push(Math.round(x * 10) / 10, Math.round(z * 10) / 10);
    }
    if (p.length >= 4) lines.push({ p });
  }

  let segs = 0, lenM = 0;
  for (const l of lines) {
    for (let i = 0; i + 3 < l.p.length; i += 2) {
      segs++;
      lenM += Math.hypot(l.p[i + 2] - l.p[i], l.p[i + 3] - l.p[i + 1]);
    }
  }
  const out = {
    note: 'FullMap asphalt road corridors (world metres) extracted from OpenStreetMap (ODbL) + tracks.json by Tools/extract_fullmap_asphalt.js',
    lines,
  };
  fs.writeFileSync(OUT, JSON.stringify(out));
  console.log(`wrote ${OUT} (${(fs.statSync(OUT).size / 1024).toFixed(0)} KB) lines=${lines.length} routePts=${fm.points.length} osmAsphalt=${reasons.asphaltTag} osmNamed=${reasons.name} osmIds=${reasons.id} segs=${segs} len=${(lenM / 1000).toFixed(1)} km`);
})();
