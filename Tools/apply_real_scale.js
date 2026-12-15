// One-off (2026-12-15) conversion of the two classic tracks from their
// compressed game scales to true 1:1 real-world metres, plus the matching
// scenery-road datasets. Re-running is guarded: it refuses to apply twice.
//
//   Quirino / Cabarroguis Loop: was generated at exactly 0.5x real scale
//     (commit b5fe182, "Half-size Quirino (7.03km)") about origin (0,0),
//     which is lon 121.520 / lat 16.487 (see BuildGasStations). Inverse:
//     x *= 2, z *= 2. Elevations were already real metres and are unchanged.
//   Malico (Corlandia-Kalit sprint): was fitted with
//     game = A + 0.46638 * R(-2.24deg) * (geo - ref), A = (856, 144),
//     elevations already true metres (DEM along-road fit slope 1.006).
//     Inverse about the same anchor: p' = A + (p - A) / 0.46638.
//   Road widths (halfWidth / widthScale / scenery width) are real metres
//   already and are NOT scaled.
//
// Usage: node Tools/apply_real_scale.js [--dry-run]
'use strict';
const fs = require('fs');
const path = require('path');

const DRY = process.argv.includes('--dry-run');
const ROOT = path.join(__dirname, '..');
const r2 = v => Math.round(v * 100) / 100;

function readJson(rel) {
  return JSON.parse(fs.readFileSync(path.join(ROOT, rel), 'utf8'));
}
function writeJson(rel, obj) {
  const p = path.join(ROOT, rel);
  if (DRY) { console.log(`[dry-run] would write ${rel}`); return; }
  fs.writeFileSync(p, JSON.stringify(obj, null, 2) + '\n');
  console.log(`wrote ${rel}`);
}
function polyLen(pts) {
  let L = 0;
  for (let i = 1; i < pts.length; i++) L += Math.hypot(pts[i].x - pts[i - 1].x, pts[i].z - pts[i - 1].z);
  return L;
}

// ---- tracks.json ----
const TRACKS = 'Assets/KareraSpec/Resources/Data/tracks.json';
const data = readJson(TRACKS);
const quirino = data.tracks.find(t => t.id === 'quirino');
const malico = data.tracks.find(t => t.id === 'malico');
if (!quirino || !malico) throw new Error('quirino/malico track missing');

const qLen = polyLen(quirino.points);
const mLen = polyLen(malico.points);
console.log(`before: quirino polyline ${qLen.toFixed(1)} m, malico polyline ${mLen.toFixed(1)} m`);
if (qLen > 10000 || mLen > 4000) {
  throw new Error('tracks already at 1:1 scale (unexpected lengths) - refusing to double-apply');
}

for (const p of quirino.points) { p.x = r2(p.x * 2); p.z = r2(p.z * 2); }

const ANCHOR = { x: 856, z: 144 };
const MALICO_F = 1 / 0.46638;
for (const p of malico.points) {
  p.x = r2(ANCHOR.x + (p.x - ANCHOR.x) * MALICO_F);
  p.z = r2(ANCHOR.z + (p.z - ANCHOR.z) * MALICO_F);
}
console.log(`after:  quirino polyline ${polyLen(quirino.points).toFixed(1)} m, malico polyline ${polyLen(malico.points).toFixed(1)} m`);
writeJson(TRACKS, data);

// ---- scenery roads (flat coordinate pairs) ----
function scaleScenery(rel, fn) {
  const sc = readJson(rel);
  let n = 0;
  for (const road of sc.roads) {
    const c = road.coords;
    for (let i = 0; i + 1 < c.length; i += 2) {
      const [nx, nz] = fn(c[i], c[i + 1]);
      c[i] = r2(nx); c[i + 1] = r2(nz); n++;
    }
  }
  console.log(`${rel}: scaled ${n} points`);
  if (DRY) { console.log(`[dry-run] would write ${rel}`); return; }
  // Preserve the original compact on-disk formats (values are what changed).
  const p = path.join(ROOT, rel);
  if (rel.includes('malico_scenery')) {
    const out = '{\n "roads": [\n' + sc.roads.map(r => '  ' + JSON.stringify(r)).join(',\n') + '\n ]\n}\n';
    fs.writeFileSync(p, out);
  } else {
    fs.writeFileSync(p, JSON.stringify(sc) + '\n');
  }
  console.log(`wrote ${rel}`);
}
scaleScenery('Assets/KareraSpec/Resources/Data/scenery_roads.json', (x, z) => [x * 2, z * 2]);
scaleScenery('Assets/KareraSpec/Resources/Data/malico_scenery_roads.json',
  (x, z) => [ANCHOR.x + (x - ANCHOR.x) * MALICO_F, ANCHOR.z + (z - ANCHOR.z) * MALICO_F]);

// ---- report transformed reference points (for hardcoded C# constants) ----
const qPts = [[296, -1736], [121, -993], [325, -1233]];
console.log('quirino landmark anchors x2:', qPts.map(([x, z]) => `(${x * 2},${z * 2})`).join(' '));
const gas = [[1398.2, -1539.3], [131.1, -2089.9], [147.1, -1799.2], [194.6, -1743.8],
             [685.4, -1606.6], [151.0, -1480.3], [128.1, -1070.6], [388.9, -1665.7]];
console.log('quirino gas stations x2:', gas.map(([x, z]) => `(${r2(x * 2)},${r2(z * 2)})`).join(' '));
const mPts = [['CorlandiaFarm_A', 856, 144], ['MalicoRockView', 528, 179], ['MalicoViewpoint', 370, 253],
              ['CupOfStories', 91, -105], ['start', 1242.3, -42.4], ['end', 260.9, -302.2]];
for (const [name, x, z] of mPts) {
  console.log(`malico ${name}: (${r2(ANCHOR.x + (x - ANCHOR.x) * MALICO_F)}, ${r2(ANCHOR.z + (z - ANCHOR.z) * MALICO_F)})`);
}
const tileBld = [[626.4, 358.9], [633.8, 362.5], [630.2, 379.4], [636.8, 372.9], [625.9, 373.9],
                 [622.7, 385.3], [624.9, 365.3], [617.9, 358.2], [620.8, 355.7]];
console.log('malico village buildings:', tileBld.map(([x, z]) =>
  `(${r2(ANCHOR.x + (x - ANCHOR.x) * MALICO_F)},${r2(ANCHOR.z + (z - ANCHOR.z) * MALICO_F)})`).join(' '));
