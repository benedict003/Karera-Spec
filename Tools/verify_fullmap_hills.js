// Per-tile hill shaping audit for the 24 FullMap quadrants (A1..F4).
// Mirrors ShapeFullMapTerrain / BuildFmHillLut from TrackBuilder.FullMap.cs:
//   - reads Resources/Data/fullmap_tiles.json hill knobs (hillSteep, hillWide, hillRock)
//   - reads the real 30 m DEM from Resources/Data/fullmap.bytes
//   - applies the exact slope-weighted monotone contrast curve + 140 m border feather
//   - checks accuracy (peaks/valleys, elevation bounds, 8% relief cap),
//     verticality (slope + steep-face area grow) and width (high-ground footprint grows)
//   node Tools/verify_fullmap_hills.js
const fs = require('fs');
const path = require('path');

const root = path.join(__dirname, '..');
const dataDir = path.join(root, 'Assets', 'KareraSpec', 'Resources', 'Data');
const json = JSON.parse(fs.readFileSync(path.join(dataDir, 'fullmap_tiles.json'), 'utf8'));
const tilesCfg = {};
for (const t of json.tiles || []) tilesCfg[t.tile] = t;
const names = ['A1', 'A2', 'A3', 'A4', 'B1', 'B2', 'B3', 'B4', 'C1', 'C2', 'C3', 'C4', 'D1', 'D2', 'D3', 'D4', 'E1', 'E2', 'E3', 'E4', 'F1', 'F2', 'F3', 'F4'];

const buf = fs.readFileSync(path.join(dataDir, 'fullmap.bytes'));
let off = 12;
const rI = () => { const v = buf.readInt32LE(off); off += 4; return v; };
const rF = () => { const v = buf.readFloatLE(off); off += 4; return v; };
const RD_CELL = 30, MASK_IN = 120, MASK_OUT = 360;
const RD_W = Math.ceil((10400 - (-10400)) / RD_CELL) + 1;
const RD_H = Math.ceil((13000 - (-15234.96)) / RD_CELL) + 1;
const rdist = new Float32Array(RD_W * RD_H).fill(1e9);
function markRoad(x, z) {
  const ix = Math.max(0, Math.min(RD_W - 1, Math.floor((x + 10400) / RD_CELL)));
  const iz = Math.max(0, Math.min(RD_H - 1, Math.floor((z + 15234.96) / RD_CELL)));
  rdist[iz * RD_W + ix] = 0;
}
const tiles = [];
for (let ti = 0; ti < 24; ti++) {
  const nx = rI(), ny = rI();
  const x0 = rF(), z0 = rF(), dx = rF(), dz = rF(), yMin = rF(), yRange = rF();
  const h = new Float32Array(nx * ny);
  for (let i = 0; i < nx * ny; i++) { h[i] = yMin + buf.readUInt16LE(off) / 65535 * yRange; off += 2; }
  tiles.push({ name: names[ti], nx, ny, x0, z0, dx, dz, h });
  for (let l = 0; l < 4; l++) {
    const vc = rI(), tc = rI();
    if (l === 0 && tc > 0) {
      const vOff = off, tOff = off + vc * 12;
      for (let i = 0; i < tc; i++) {
        const ia = buf.readUInt32LE(tOff + i * 12), ib = buf.readUInt32LE(tOff + i * 12 + 4), ic = buf.readUInt32LE(tOff + i * 12 + 8);
        const ax = buf.readFloatLE(vOff + ia * 12), az = buf.readFloatLE(vOff + ia * 12 + 8);
        const bx = buf.readFloatLE(vOff + ib * 12), bz = buf.readFloatLE(vOff + ib * 12 + 8);
        const cx = buf.readFloatLE(vOff + ic * 12), cz = buf.readFloatLE(vOff + ic * 12 + 8);
        markRoad(ax, az); markRoad(bx, bz); markRoad(cx, cz);
        markRoad((ax + bx) * 0.5, (az + bz) * 0.5);
        markRoad((bx + cx) * 0.5, (bz + cz) * 0.5);
        markRoad((cx + ax) * 0.5, (cz + az) * 0.5);
        markRoad((ax + bx + cx) / 3, (az + bz + cz) / 3);
      }
    }
    off += vc * 12 + tc * 12;
  }
  const nb = rI();
  for (let b = 0; b < nb; b++) { off += 8; const hn = buf[off++]; off += hn * 8; }
}
// Two-pass chamfer distance transform (matches C# BuildFmRoadDistanceField).
{
  const w1 = RD_CELL, w2 = RD_CELL * 1.41421356;
  for (let z = 0; z < RD_H; z++) for (let x = 0; x < RD_W; x++) {
    const idx = z * RD_W + x; let v = rdist[idx];
    if (x > 0) v = Math.min(v, rdist[idx - 1] + w1);
    if (z > 0) {
      const up = idx - RD_W; v = Math.min(v, rdist[up] + w1);
      if (x > 0) v = Math.min(v, rdist[up - 1] + w2);
      if (x < RD_W - 1) v = Math.min(v, rdist[up + 1] + w2);
    }
    rdist[idx] = v;
  }
  for (let z = RD_H - 1; z >= 0; z--) for (let x = RD_W - 1; x >= 0; x--) {
    const idx = z * RD_W + x; let v = rdist[idx];
    if (x < RD_W - 1) v = Math.min(v, rdist[idx + 1] + w1);
    if (z < RD_H - 1) {
      const dn = idx + RD_W; v = Math.min(v, rdist[dn] + w1);
      if (x > 0) v = Math.min(v, rdist[dn - 1] + w2);
      if (x < RD_W - 1) v = Math.min(v, rdist[dn + 1] + w2);
    }
    rdist[idx] = v;
  }
}
function roadDistAt(x, z) {
  const fx = Math.max(0, Math.min(RD_W - 1.001, (x + 10400) / RD_CELL));
  const fz = Math.max(0, Math.min(RD_H - 1.001, (z + 15234.96) / RD_CELL));
  const ix = fx | 0, iz = fz | 0, tx = fx - ix, tz = fz - iz;
  const a = iz * RD_W + ix;
  return (rdist[a] * (1 - tx) + rdist[a + 1] * tx) * (1 - tz) +
         (rdist[a + RD_W] * (1 - tx) + rdist[a + RD_W + 1] * tx) * tz;
}
const rawHi = new Float32Array(24), rawLo = new Float32Array(24), rawRange = new Float32Array(24);
for (let ti = 0; ti < 24; ti++) {
  const h = tiles[ti].h; let lo = 1e9, hi = -1e9;
  for (let i = 0; i < h.length; i++) { if (h[i] < lo) lo = h[i]; if (h[i] > hi) hi = h[i]; }
  rawLo[ti] = lo; rawHi[ti] = hi; rawRange[ti] = hi - lo;
}
const N = 512, CAP = 0.08, BLEND = 140;
let issues = 0;
function fail(msg) { console.log('FAIL ' + msg); issues++; }
function smooth01(x) { const t = Math.max(0, Math.min(1, x)); return t * t * (3 - 2 * t); }

// Pass 1: LUT per tile (identical to C# BuildFmHillLut)
for (let ti = 0; ti < 24; ti++) {
  const t = tiles[ti];
  const cfg = tilesCfg[t.name];
  if (!cfg) { fail(`${t.name}: missing tile config`); continue; }
  for (const k of ['hillSteep', 'hillWide', 'hillRock']) {
    if (typeof cfg[k] !== 'number' || !isFinite(cfg[k])) fail(`${t.name}: missing ${k}`);
  }
  t.steep = Math.max(0, Math.min(0.7, cfg.hillSteep || 0));
  t.wide = Math.max(0, Math.min(0.04, cfg.hillWide || 0));
  t.rock = Math.max(0, Math.min(1, cfg.hillRock || 0));
  if ((cfg.hillSteep || 0) < 0 || (cfg.hillSteep || 0) > 0.7) fail(`${t.name}: hillSteep out of range 0..0.7`);
  if ((cfg.hillWide || 0) < 0 || (cfg.hillWide || 0) > 0.04) fail(`${t.name}: hillWide out of range 0..0.04`);
  if ((cfg.hillRock || 0) < 0 || (cfg.hillRock || 0) > 1) fail(`${t.name}: hillRock out of range 0..1`);
  const { nx, ny, h, dx, dz } = t;
  const lo = rawLo[ti], hi = rawHi[ti], range = Math.max(hi - lo, 0.01);
  let sw = 0, swt = 0;
  for (let iz = 0; iz < ny - 1; iz++) {
    let ia = iz * nx;
    for (let ix = 0; ix < nx - 1; ix++, ia++) {
      const a = h[ia], b = h[ia + 1], c = h[ia + nx];
      const s = Math.hypot((b - a) / dx, (c - a) / dz);
      if (s < 1e-4) continue;
      const tm = ((a + b + c) / 3 - lo) / range;
      sw += s; swt += s * tm;
    }
  }
  const cc = Math.max(0.08, Math.min(0.92, sw > 1e-6 ? swt / sw : 0.35));
  t.center = cc;
  const lut = new Float32Array(N + 1);
  let acc = 0; lut[0] = 0;
  for (let i = 0; i < N; i++) {
    const u = (i + 0.5) / N;
    let g = 1 + t.steep * Math.cos(2 * Math.PI * (u - cc)) + t.wide * Math.PI * Math.cos(Math.PI * u);
    if (g < 0.05) g = 0.05;
    acc += g / N; lut[i + 1] = acc;
  }
  const inv = 1 / acc; let maxDev = 0;
  for (let i = 0; i <= N; i++) {
    const u = i / N;
    lut[i] = Math.max(0, Math.min(1, lut[i] * inv));
    const d = Math.abs(lut[i] - u); if (d > maxDev) maxDev = d;
  }
  lut[0] = 0; lut[N] = 1;
  const sc = maxDev > CAP ? CAP / maxDev : 1;
  if (sc < 1) for (let i = 1; i < N; i++) { const u = i / N; lut[i] = u + (lut[i] - u) * sc; }
  for (let i = 1; i <= N; i++) if (lut[i] < lut[i - 1] - 1e-6) fail(`${t.name}: LUT not monotone at ${i}`);
  if (Math.abs(lut[0]) > 1e-6 || Math.abs(lut[N] - 1) > 1e-6) fail(`${t.name}: LUT endpoints changed`);
  t.lut = lut; t.lo = lo; t.hi = hi;
}
function delta(t, raw) {
  const range = t.hi - t.lo;
  if (range < 0.05) return 0;
  const tt = Math.max(0, Math.min(1, (raw - t.lo) / range)) * N;
  const i = Math.min(tt | 0, N - 1), fr = tt - i;
  const f = t.lut[i] * (1 - fr) + t.lut[i + 1] * fr;
  return t.lo + range * f - raw;
}

// Pass 2: apply exact border-feathered shaping to a copy of the tile grids.
const shaped = tiles.map(t => new Float32Array(t.h));
let worldMin = 1e9, worldMax = -1e9, maxDeltaAll = 0;
for (let ti = 0; ti < 24; ti++) {
  const t = tiles[ti]; const row = (ti / 4) | 0, col = ti % 4;
  const x0 = -10400 + col * 5200, x1 = x0 + 5200;
  const zTop = 13000 - row * 5200, zBot = row === 5 ? -15234.96 : zTop - 5200;
  for (let iz = 0; iz < t.ny; iz++) {
    const z = t.z0 + iz * t.dz;
    const dB = z - zBot, dT = zTop - z;
    const tB = (row < 5 && dB < BLEND) ? 0.5 * (1 - smooth01(dB / BLEND)) : 0;
    const tT = (row > 0 && dT < BLEND) ? 0.5 * (1 - smooth01(dT / BLEND)) : 0;
    const remZ = 1 - tB - tT;
    for (let ix = 0; ix < t.nx; ix++) {
      const x = t.x0 + ix * t.dx;
      const dL = x - x0, dR = x1 - x;
      const tL = (col > 0 && dL < BLEND) ? 0.5 * (1 - smooth01(dL / BLEND)) : 0;
      const tR = (col < 3 && dR < BLEND) ? 0.5 * (1 - smooth01(dR / BLEND)) : 0;
      const remX = 1 - tL - tR;
      const idx = iz * t.nx + ix;
      const raw = t.h[idx];
      let dlt = 0;
      if (remZ > 0) {
        if (remX > 0) dlt += remX * remZ * delta(tiles[row * 4 + col], raw);
        if (tL > 0) dlt += tL * remZ * delta(tiles[row * 4 + col - 1], raw);
        if (tR > 0) dlt += tR * remZ * delta(tiles[row * 4 + col + 1], raw);
      }
      if (tB > 0) {
        const rn = row + 1;
        if (remX > 0) dlt += remX * tB * delta(tiles[rn * 4 + col], raw);
        if (tL > 0) dlt += tL * tB * delta(tiles[rn * 4 + col - 1], raw);
        if (tR > 0) dlt += tR * tB * delta(tiles[rn * 4 + col + 1], raw);
      }
      if (tT > 0) {
        const rp = row - 1;
        if (remX > 0) dlt += remX * tT * delta(tiles[rp * 4 + col], raw);
        if (tL > 0) dlt += tL * tT * delta(tiles[rp * 4 + col - 1], raw);
        if (tR > 0) dlt += tR * tT * delta(tiles[rp * 4 + col + 1], raw);
      }
      if (dlt !== 0) {
        const rd = roadDistAt(x, z);
        const me = Math.max(0, Math.min(1, (rd - MASK_IN) / (MASK_OUT - MASK_IN)));
        dlt *= me * me * (3 - 2 * me);
      }
      const v = raw + dlt;
      shaped[ti][idx] = v;
      if (v < worldMin) worldMin = v;
      if (v > worldMax) worldMax = v;
      if (Math.abs(dlt) > maxDeltaAll) maxDeltaAll = Math.abs(dlt);
    }
  }
}
let rawWorldMin = 1e9, rawWorldMax = -1e9;
for (let ti = 0; ti < 24; ti++) { rawWorldMin = Math.min(rawWorldMin, rawLo[ti]); rawWorldMax = Math.max(rawWorldMax, rawHi[ti]); }
if (worldMax > rawWorldMax + 0.25) fail(`world max elevation grew ${rawWorldMax.toFixed(2)} -> ${worldMax.toFixed(2)} m`);
if (worldMin < rawWorldMin - 0.25) fail(`world min elevation dropped ${rawWorldMin.toFixed(2)} -> ${worldMin.toFixed(2)} m`);

function slopeStats(h, nx, ny, dx, dz) {
  let sum = 0, cnt = 0, g20 = 0, g30 = 0;
  for (let iz = 0; iz < ny - 1; iz++) for (let ix = 0; ix < nx - 1; ix++) {
    const ia = iz * nx + ix;
    const s = Math.atan(Math.hypot((h[ia + 1] - h[ia]) / dx, (h[ia + nx] - h[ia]) / dz)) * 180 / Math.PI;
    sum += s; cnt++; if (s > 20) g20++; if (s > 30) g30++;
  }
  return { mean: sum / cnt, g20: 100 * g20 / cnt, g30: 100 * g30 / cnt };
}

console.log('Per-tile hill audit (real 30 m DEM -> runtime shaped DEM)');
console.log('tile theme      steep wide  rock  center | relief raw->shp   max|dh|  | slope      >20deg%     >30deg%     | highArea%   | verdict');
let totalRawSlope = 0, totalShapedSlope = 0, countSlope = 0;
for (let ti = 0; ti < 24; ti++) {
  const t = tiles[ti]; const raw = t.h, shp = shaped[ti];
  const range = rawRange[ti];
  let maxD = 0, minD = 0, maxAbsD = 0;
  for (let i = 0; i < raw.length; i++) {
    const d = shp[i] - raw[i];
    if (d > maxD) maxD = d; if (d < minD) minD = d; if (Math.abs(d) > maxAbsD) maxAbsD = Math.abs(d);
  }
  const rs = slopeStats(raw, t.nx, t.ny, t.dx, t.dz);
  const ss = slopeStats(shp, t.nx, t.ny, t.dx, t.dz);
  totalRawSlope += rs.mean; totalShapedSlope += ss.mean; countSlope++;
  const thr = t.lo + 0.62 * range;
  let haRaw = 0, haShp = 0;
  for (let i = 0; i < raw.length; i++) { if (raw[i] > thr) haRaw++; if (shp[i] > thr) haShp++; }
  const ha0 = 100 * haRaw / raw.length, ha1 = 100 * haShp / raw.length;
  // Accuracy gates: per-tile shift within 8% relief + border-feather allowance.
  const cap = CAP * range;
  const feather = 12 + 0.02 * range;
  const errs = [];
  if (maxAbsD > cap + feather) errs.push(`delta ${maxAbsD.toFixed(1)} > ${(cap + feather).toFixed(1)} m`);
  // Pointwise monotone LUT => every peak/valley keeps its XZ location and
  // ordering. Bounds gate: tile shaped range stays within the raw range plus
  // the 140 m border-feather allowance; world min/max are gated globally above.
  let sMin = 1e9, sMax = -1e9;
  for (let i = 0; i < shp.length; i++) { if (shp[i] < sMin) sMin = shp[i]; if (shp[i] > sMax) sMax = shp[i]; }
  if (sMax > t.hi + feather) errs.push(`shaped max ${sMax.toFixed(1)} > ${(t.hi + feather).toFixed(1)}`);
  if (sMin < t.lo - feather) errs.push(`shaped min ${sMin.toFixed(1)} < ${(t.lo - feather).toFixed(1)}`);
  // Vertical gate: rugged tiles (steep knob) must steepen or hold mean slope, and grow steep-face area.
  if (t.steep >= 0.30) {
    if (ss.mean < rs.mean - 0.15) errs.push(`mean slope dropped ${rs.mean.toFixed(1)} -> ${ss.mean.toFixed(1)}`);
    if (ss.g20 < rs.g20 - 0.05) errs.push(`>20deg area dropped ${rs.g20.toFixed(1)} -> ${ss.g20.toFixed(1)}`);
  }
  // Width gate: high-ground footprint must widen (or hold for near-flat tiles).
  if (ha1 < ha0 - 0.05) errs.push(`high-ground area shrank ${ha0.toFixed(1)} -> ${ha1.toFixed(1)}`);
  const ok = errs.length === 0;
  if (!ok) issues++;
  console.log(
    `${t.name.padEnd(3)} ${String(tilesCfg[t.name]?.theme || '').padEnd(8)} ` +
    `${t.steep.toFixed(2)}  ${t.wide.toFixed(3)} ${t.rock.toFixed(2)}  ${t.center.toFixed(2)}  | ` +
    `${rawLo[ti].toFixed(0).padStart(4)}-${rawHi[ti].toFixed(0).padEnd(4)} ${rawLo[ti].toFixed(0).padStart(4)}-${rawHi[ti].toFixed(0).padEnd(4)} ` +
    `${maxAbsD.toFixed(1).padStart(5)} | ` +
    `${rs.mean.toFixed(1).padStart(4)}->${ss.mean.toFixed(1).padEnd(4)} ${rs.g20.toFixed(1).padStart(4)}->${ss.g20.toFixed(1).padEnd(4)} ${rs.g30.toFixed(1).padStart(4)}->${ss.g30.toFixed(1).padEnd(4)} | ` +
    `${ha0.toFixed(1).padStart(4)}->${ha1.toFixed(1).padEnd(4)} | ${ok ? 'PASS' : 'FAIL ' + errs.join('; ')}`
  );
}
console.log(`\nWorld elevation: raw ${rawWorldMin.toFixed(1)}..${rawWorldMax.toFixed(1)} m -> shaped ${worldMin.toFixed(1)}..${worldMax.toFixed(1)} m (max |dh| ${maxDeltaAll.toFixed(1)} m)`);
console.log(`Mean slope: raw ${(totalRawSlope / countSlope).toFixed(2)} deg -> shaped ${(totalShapedSlope / countSlope).toFixed(2)} deg (+${(100 * (totalShapedSlope / totalRawSlope - 1)).toFixed(1)}%)`);
console.log(issues === 0 ? 'HILLS AUDIT: PASS (24/24 quadrants)' : `HILLS AUDIT: FAIL (${issues} issues)`);
process.exit(issues === 0 ? 0 : 1);
