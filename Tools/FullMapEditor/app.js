'use strict';
// Karera FullMap Editor - browser client (2D map editor over the FullMap data).

let META = null, HEIGHTS = null, BASE = null, DELTAS = null, EDITS = null, OVERLAYS = null;
let W = 0, H = 0, DPR = 1;
let terrainCanvas = null, terrainCtx = null, terrainImg = null, terrainDirty = false;
let dirty = false, idSeq = 1;
let modelFilter = '';
const undoStack = [];

const canvas = document.getElementById('map');
const ctx = canvas.getContext('2d');
const view = { cx: 0, cz: -1100, scale: 0.03 };
const S = {
  mode: 'pan', htool: 'raise', brush: 60, strength: 2, flattenH: 0,
  roadWidth: 6, texSize: 30,
  selectedModel: null, selectedTexture: null, objectTex: '',
  sel: null, roadDraft: null, drag: null, space: false, cursorWorld: null,
};
const MODE_TIPS = {
  pan: 'Pan: drag. Zoom: wheel. Inspect: click objects to select them.',
  height: 'Height: drag on the map to sculpt. Pick Raise / Lower / Smooth / Flatten on the left.',
  object: 'Objects: pick a model on the left, click the map to place. Click an object to select and drag it.',
  remove: 'Remove: click a placed object, road or texture patch to delete it.',
  road: 'Roads: click to add points. Double-click or Enter finishes. Right-click or Esc cancels.',
  texture: 'Textures: pick a texture on the left, click the map to place a ground patch.',
};

// ------------------------------------------------------------- helpers
const w2sx = x => (x - view.cx) * view.scale + W / 2;
const w2sy = z => H / 2 - (z - view.cz) * view.scale;
const s2wx = px => (px - W / 2) / view.scale + view.cx;
const s2wz = py => (H / 2 - py) / view.scale + view.cz;
const round2 = v => Math.round(v * 100) / 100;
const r1 = v => Math.round(v * 10) / 10;

function heightGridAt(wx, wz) {
  const fx = (wx - META.minX) / META.step, fz = (wz - META.minZ) / META.step;
  const i = Math.max(0, Math.min(META.nx - 1, Math.round(fx)));
  const j = Math.max(0, Math.min(META.nz - 1, Math.round(fz)));
  return HEIGHTS[j * META.nx + i];
}

function setStatus(msg, cls) {
  const el = document.getElementById('status');
  el.textContent = msg; el.className = 'status ' + (cls || '');
}
function setDirty() { dirty = true; setStatus('Unsaved changes. Press Save to write them to the game.', ''); }
function setTip() { document.getElementById('modeTip').textContent = MODE_TIPS[S.mode] || ''; }

// ------------------------------------------------------------- terrain render
const COLORS = [
  [56, 98, 50], [78, 114, 54], [112, 122, 62], [142, 132, 88], [168, 160, 142], [198, 194, 184],
];
function terrainColor(t) {
  t = Math.max(0, Math.min(1, t));
  const n = COLORS.length - 1, f = t * n, i = Math.min(n - 1, Math.floor(f)), k = f - i;
  const a = COLORS[i], b = COLORS[i + 1];
  return [a[0] + (b[0] - a[0]) * k, a[1] + (b[1] - a[1]) * k, a[2] + (b[2] - a[2]) * k];
}
function renderTerrainAll() {
  const nx = META.nx, nz = META.nz, img = terrainImg.data;
  const hmin = META.heightMin, hr = Math.max(1, META.heightMax - hmin);
  const st = META.step;
  // Light from the north-west, high in the sky.
  const Lx = -0.55, Ly = 0.75, Lz = 0.45, Ll = Math.sqrt(Lx * Lx + Ly * Ly + Lz * Lz);
  for (let j = 0; j < nz; j++) {
    const jm = Math.max(0, j - 1) * nx, jp = Math.min(nz - 1, j + 1) * nx, jr = j * nx;
    const r = nz - 1 - j;
    for (let i = 0; i < nx; i++) {
      const h = HEIGHTS[jr + i];
      const hl = HEIGHTS[jr + Math.max(0, i - 1)], hr2 = HEIGHTS[jr + Math.min(nx - 1, i + 1)];
      const hd = HEIGHTS[jm + i], hu = HEIGHTS[jp + i];
      const dx = (hr2 - hl) / (2 * st), dz = (hu - hd) / (2 * st);
      const nl = Math.sqrt(dx * dx + 1 + dz * dz);
      const dot = ((-dx) * Lx + Ly + (-dz) * Lz) / (nl * Ll);
      const shade = 0.52 + 0.62 * Math.max(0, dot);
      const c = terrainColor((h - hmin) / hr);
      const idx = (r * nx + i) * 4;
      img[idx] = Math.min(255, c[0] * shade);
      img[idx + 1] = Math.min(255, c[1] * shade);
      img[idx + 2] = Math.min(255, c[2] * shade);
      img[idx + 3] = 255;
    }
  }
  terrainCtx.putImageData(terrainImg, 0, 0);
}

// ------------------------------------------------------------- drawing
function resizeCanvas() {
  const stage = document.getElementById('stage');
  const cw = stage.clientWidth, ch = stage.clientHeight;
  if (cw <= 0 || ch <= 0) return;
  DPR = window.devicePixelRatio || 1;
  if (W === cw && H === ch) return;
  W = cw; H = ch;
  canvas.width = Math.max(1, Math.round(cw * DPR));
  canvas.height = Math.max(1, Math.round(ch * DPR));
}
function fitView() {
  const s = Math.min(W / ((META.maxX - META.minX) * 1.04), H / ((META.maxZ - META.minZ) * 1.04));
  view.scale = s;
  view.cx = (META.minX + META.maxX) / 2;
  view.cz = (META.minZ + META.maxZ) / 2;
}

function drawCells(c) {
  const s = view.scale, cell = META.cell;
  // cell grid lines
  const lw = Math.max(1, s * 2);
  c.lineWidth = lw;
  c.strokeStyle = 'rgba(255,255,255,0.14)';
  c.beginPath();
  for (let x = META.minX; x <= META.maxX + 1; x += cell) { const sx = w2sx(x); c.moveTo(sx, w2sy(META.maxZ)); c.lineTo(sx, w2sy(META.minZ)); }
  for (let z = META.minZ; z <= META.maxZ + 1; z += cell) { const sy = w2sy(z); c.moveTo(w2sx(META.minX), sy); c.lineTo(w2sx(META.maxX), sy); }
  c.stroke();
  // tile labels A1..F4
  const rowLetter = z => z >= 7800 ? 'A' : z >= 2600 ? 'B' : z >= -2600 ? 'C' : z >= -7800 ? 'D' : z >= -13000 ? 'E' : 'F';
  c.font = 'bold 12px Segoe UI, sans-serif';
  c.textAlign = 'center'; c.textBaseline = 'middle';
  for (let col = 0; col < 4; col++)
    for (let row = 0; row < 6; row++) {
      let z0, z1;
      if (row < 5) { z1 = 13000 - row * 5200; z0 = z1 - 5200; } else { z1 = -13000; z0 = META.minZ; }
      const x0 = META.minX + col * 5200, x1 = x0 + 5200;
      const sx = w2sx((x0 + x1) / 2), sy = w2sy((z0 + z1) / 2);
      if (sx < -30 || sx > W + 30 || sy < -30 || sy > H + 30) continue;
      c.fillStyle = 'rgba(0,0,0,0.55)';
      c.fillText(rowLetter((z0 + z1) / 2) + (col + 1), sx + 1, sy + 1);
      c.fillStyle = 'rgba(255,240,190,0.85)';
      c.fillText(rowLetter((z0 + z1) / 2) + (col + 1), sx, sy);
    }
}

function folderColor(model) {
  const f = model.includes('/') ? model.split('/')[0] : 'root';
  const cs = { HousesPack: '#f2b134', Buildings: '#e07b52', Props: '#59c3d9', TreesPack: '#57c26b', GrassPack: '#8fd45a', CityKit: '#b58be0', Railings: '#adb8c2', root: '#ffd166' };
  return cs[f] || '#c9d4de';
}

function objScale(o) {
  const sx = o.sx > 0.001 ? o.sx : 1;
  return Math.max(4, Math.min(40, 4 + 6 * Math.log10(1 + Math.abs(sx - 1) * 9)));
}
function drawObject(c, o) {
  const sx = w2sx(o.x), sy = w2sy(o.z);
  if (sx < -40 || sx > W + 40 || sy < -40 || sy > H + 40) return;
  const sel = S.sel && S.sel.type === 'object' && S.sel.id === o.id;
  const rad = objScale(o);
  const yaw = (o.yaw || 0) * Math.PI / 180;
  c.beginPath();
  c.moveTo(sx, sy);
  c.lineTo(sx + Math.sin(yaw) * rad * 1.3, sy - Math.cos(yaw) * rad * 1.3);
  c.strokeStyle = sel ? '#ffffff' : 'rgba(10,14,18,0.85)';
  c.lineWidth = 2; c.stroke();
  c.beginPath();
  c.arc(sx, sy, rad, 0, Math.PI * 2);
  c.fillStyle = folderColor(o.model);
  c.globalAlpha = 0.92; c.fill(); c.globalAlpha = 1;
  c.lineWidth = sel ? 2.5 : 1.2;
  c.strokeStyle = sel ? '#ffffff' : 'rgba(10,14,18,0.9)';
  c.stroke();
  if (sel) {
    const label = o.model.split('/').pop();
    c.font = '12px Segoe UI, sans-serif'; c.textAlign = 'center'; c.textBaseline = 'bottom';
    c.fillStyle = 'rgba(0,0,0,0.7)';
    const tw = c.measureText(label).width + 8;
    c.fillRect(sx - tw / 2, sy - rad - 20, tw, 16);
    c.fillStyle = '#fff'; c.fillText(label, sx, sy - rad - 5);
  }
}

const _texImgCache = new Map();
function texImage(id) {
  if (!_texImgCache.has(id)) {
    const it = META.textures.find(t => t.id === id);
    const img = new Image();
    img._ok = false;
    if (it) { img.onload = () => { img._ok = true; requestDraw(); }; img.src = it.url; }
    _texImgCache.set(id, img);
  }
  return _texImgCache.get(id);
}
function drawTexPatch(c, tx) {
  const sel = S.sel && S.sel.type === 'texture' && S.sel.id === tx.id;
  const hs = (tx.size || 30) / 2;
  const yaw = (tx.yaw || 0) * Math.PI / 180;
  const cs = Math.cos(yaw), sn = Math.sin(yaw);
  const ptr = (lx, lz) => [w2sx(tx.x + lx * cs + lz * sn), w2sy(tx.z - lx * sn + lz * cs)];
  const p0 = ptr(-hs, hs), p1 = ptr(hs, hs), p2 = ptr(hs, -hs), p3 = ptr(-hs, -hs);
  c.save();
  c.beginPath(); c.moveTo(p0[0], p0[1]); c.lineTo(p1[0], p1[1]); c.lineTo(p2[0], p2[1]); c.lineTo(p3[0], p3[1]); c.closePath();
  const img = texImage(tx.tex);
  if (img && img._ok) {
    try {
      c.globalAlpha = 0.62;
      const m = [p1[0] - p0[0], p1[1] - p0[1], p2[0] - p0[0], p2[1] - p0[1], p0[0], p0[1]];
      // simple affine approx (parallelogram) for preview
      c.save();
      c.transform(m[0] / 100, m[1] / 100, m[2] / 100, m[3] / 100, m[4], m[5]);
      c.drawImage(img, 0, 0, 100, 100);
      c.restore();
    } catch (e) { /* ignore */ }
    c.globalAlpha = 1;
  }
  c.lineWidth = sel ? 2.5 : 1.2;
  c.strokeStyle = sel ? '#ffffff' : 'rgba(240,200,60,0.8)';
  c.stroke();
  c.restore();
}

function strokePolyline(c, pts, width, sel) {
  c.lineJoin = 'round'; c.lineCap = 'round';
  c.beginPath();
  for (let i = 0; i + 1 < pts.length; i += 2) {
    const sx = w2sx(pts[i]), sy = w2sy(pts[i + 1]);
    if (i === 0) c.moveTo(sx, sy); else c.lineTo(sx, sy);
  }
  const lw = Math.max(2, width * view.scale);
  c.strokeStyle = sel ? '#9fd8ff' : '#2c2f33';
  c.lineWidth = lw + Math.max(2, lw * 0.25) + 2;
  c.stroke();
  c.strokeStyle = sel ? '#d6efff' : '#b9b8ae';
  c.lineWidth = lw;
  c.stroke();
  if (lw > 8) {
    c.setLineDash([lw * 0.9, lw * 0.9]);
    c.strokeStyle = sel ? 'rgba(40,90,140,0.9)' : 'rgba(250,240,180,0.75)';
    c.lineWidth = Math.max(1, lw * 0.08);
    c.stroke();
    c.setLineDash([]);
  }
}
function drawRoad(c, r, sel) {
  if (!r.pts || r.pts.length < 2) return;
  strokePolyline(c, r.pts, r.width || 6, sel);
  if (sel) {
    for (let i = 0; i + 1 < r.pts.length; i += 2) {
      const sx = w2sx(r.pts[i]), sy = w2sy(r.pts[i + 1]);
      c.beginPath(); c.arc(sx, sy, 5, 0, Math.PI * 2);
      c.fillStyle = '#ffffff'; c.fill();
      c.strokeStyle = '#1a6fb0'; c.lineWidth = 2; c.stroke();
    }
  }
}
function drawRoadDraft(c) {
  const d = S.roadDraft;
  const pts = d.pts.slice();
  if (S.cursorWorld) pts.push(S.cursorWorld.x, S.cursorWorld.z);
  strokePolyline(c, pts, d.width, true);
}

function drawBrush(c) {
  const w = S.cursorWorld;
  const rad = (S.mode === 'height' ? S.brush : S.texSize / 2) * view.scale;
  c.beginPath(); c.arc(w2sx(w.x), w2sy(w.z), Math.max(2, rad), 0, Math.PI * 2);
  c.strokeStyle = S.mode === 'height' ? 'rgba(255,220,90,0.95)' : 'rgba(120,220,255,0.95)';
  c.lineWidth = 1.5; c.stroke();
  c.fillStyle = S.mode === 'height' ? 'rgba(255,220,90,0.10)' : 'rgba(120,220,255,0.12)';
  c.fill();
}

function drawScaleBar(c) {
  const s = view.scale;
  let dist = 1000;
  for (const d of [10, 20, 50, 100, 200, 500, 1000, 2000, 5000, 10000]) { dist = d; if (d * s >= 70) break; }
  const px = dist * s, x1 = W - 20, x0 = x1 - px, y = H - 20;
  c.strokeStyle = 'rgba(0,0,0,0.7)'; c.lineWidth = 4;
  c.beginPath(); c.moveTo(x0, y); c.lineTo(x1, y); c.moveTo(x0, y - 5); c.lineTo(x0, y + 5); c.moveTo(x1, y - 5); c.lineTo(x1, y + 5); c.stroke();
  c.strokeStyle = '#fff'; c.lineWidth = 2;
  c.beginPath(); c.moveTo(x0, y); c.lineTo(x1, y); c.moveTo(x0, y - 5); c.lineTo(x0, y + 5); c.moveTo(x1, y - 5); c.lineTo(x1, y + 5); c.stroke();
  c.font = '12px Segoe UI, sans-serif'; c.textAlign = 'center'; c.textBaseline = 'bottom';
  c.fillStyle = '#fff'; c.fillText(dist >= 1000 ? (dist / 1000) + ' km' : dist + ' m', (x0 + x1) / 2, y - 6);
}

function draw() {
  resizeCanvas();
  if (W > 0 && H > 0 && !(view.scale > 0) && META) fitView();
  ctx.setTransform(DPR, 0, 0, DPR, 0, 0);
  ctx.fillStyle = '#0b1016';
  ctx.fillRect(0, 0, W, H);
  const s = view.scale;
  ctx.imageSmoothingEnabled = s < 0.25;
  ctx.drawImage(terrainCanvas, w2sx(META.minX - META.step / 2), w2sy(META.maxZ + META.step / 2), META.nx * META.step * s, META.nz * META.step * s);
  ctx.globalAlpha = 0.92;
  ctx.drawImage(OVERLAYS, w2sx(META.minX), w2sy(META.maxZ), (META.maxX - META.minX) * s, (META.maxZ - META.minZ) * s);
  ctx.globalAlpha = 1;
  if (document.getElementById('gridChk').checked) drawCells(ctx);
  for (const tx of EDITS.textures) drawTexPatch(ctx, tx);
  for (const r of EDITS.roads) drawRoad(ctx, r, S.sel && S.sel.type === 'road' && S.sel.id === r.id);
  if (S.roadDraft) drawRoadDraft(ctx);
  for (const o of EDITS.objects) drawObject(ctx, o);
  if (S.cursorWorld && !(S.drag && S.drag.type === 'pan')) drawBrush(ctx);
  drawScaleBar(ctx);
}
let drawQueued = false;
function requestDraw() {
  if (drawQueued) return;
  drawQueued = true;
  requestAnimationFrame(tick);
}
function tick() {
  drawQueued = false;
  if (terrainDirty) { terrainDirty = false; renderTerrainAll(); }
  draw();
}

// ------------------------------------------------------------- undo
function pushUndoState() {
  undoStack.push({
    type: 'state',
    snap: JSON.stringify({ objects: EDITS.objects, roads: EDITS.roads, textures: EDITS.textures, sel: S.sel }),
  });
  if (undoStack.length > 80) undoStack.shift();
}
function pushHeightUndo() {
  const entry = { type: 'heights', vals: new Map() };
  undoStack.push(entry);
  if (undoStack.length > 80) undoStack.shift();
  return entry;
}
function undo() {
  const e = undoStack.pop();
  if (!e) { setStatus('Nothing to undo.', ''); return; }
  if (e.type === 'state') {
    const o = JSON.parse(e.snap);
    EDITS.objects = o.objects; EDITS.roads = o.roads; EDITS.textures = o.textures; S.sel = o.sel;
    refreshInspector();
  } else if (e.type === 'heights') {
    for (const [idx, v] of e.vals) { HEIGHTS[idx] = v[0]; DELTAS[idx] = v[1]; }
    terrainDirty = true;
  }
  updateStats(); setDirty(); requestDraw();
}

// ------------------------------------------------------------- height brush
function applyHeightBrush(wx, wz, dt, undoEntry) {
  const { nx, nz, step, minX, minZ } = META;
  const r = S.brush;
  const i0 = Math.max(0, Math.floor((wx - r - minX) / step)), i1 = Math.min(nx - 1, Math.ceil((wx + r - minX) / step));
  const j0 = Math.max(0, Math.floor((wz - r - minZ) / step)), j1 = Math.min(nz - 1, Math.ceil((wz + r - minZ) / step));
  for (let j = j0; j <= j1; j++) {
    const z = minZ + j * step;
    for (let i = i0; i <= i1; i++) {
      const x = minX + i * step;
      const d = Math.hypot(x - wx, z - wz);
      if (d > r) continue;
      const f = 0.5 + 0.5 * Math.cos(Math.PI * d / r);
      const idx = j * nx + i;
      const cur = HEIGHTS[idx];
      let delta = 0;
      if (S.htool === 'raise') delta = S.strength * f * dt;
      else if (S.htool === 'lower') delta = -S.strength * f * dt;
      else if (S.htool === 'smooth') {
        const l = HEIGHTS[j * nx + Math.max(0, i - 1)], rr = HEIGHTS[j * nx + Math.min(nx - 1, i + 1)];
        const u = HEIGHTS[Math.max(0, j - 1) * nx + i], dn = HEIGHTS[Math.min(nz - 1, j + 1) * nx + i];
        delta = ((l + rr + u + dn) / 4 - cur) * f * Math.min(1, dt * 6);
      } else if (S.htool === 'flatten') {
        delta = (S.flattenH - cur) * f * Math.min(1, dt * 5);
      }
      if (delta === 0) continue;
      if (undoEntry && !undoEntry.vals.has(idx)) undoEntry.vals.set(idx, [cur, DELTAS[idx]]);
      HEIGHTS[idx] = cur + delta;
      DELTAS[idx] += delta;
    }
  }
  terrainDirty = true;
}

// ------------------------------------------------------------- hit tests
function hitObject(px, py) {
  for (let i = EDITS.objects.length - 1; i >= 0; i--) {
    const o = EDITS.objects[i];
    const dx = w2sx(o.x) - px, dy = w2sy(o.z) - py;
    const rad = objScale(o) + 3;
    if (dx * dx + dy * dy <= rad * rad) return o;
  }
  return null;
}
function hitTexture(px, py) {
  for (let i = EDITS.textures.length - 1; i >= 0; i--) {
    const t = EDITS.textures[i];
    const dx = s2wx(px) - t.x, dz = s2wz(py) - t.z;
    const yaw = -(t.yaw || 0) * Math.PI / 180;
    const lx = dx * Math.cos(yaw) + dz * Math.sin(yaw), lz = -dx * Math.sin(yaw) + dz * Math.cos(yaw);
    const hs = (t.size || 30) / 2;
    if (Math.abs(lx) <= hs && Math.abs(lz) <= hs) return t;
  }
  return null;
}
function distSegPx(px, py, ax, ay, bx, by) {
  const dx = bx - ax, dy = by - ay;
  const l2 = dx * dx + dy * dy;
  let t = l2 > 0 ? ((px - ax) * dx + (py - ay) * dy) / l2 : 0;
  t = Math.max(0, Math.min(1, t));
  return Math.hypot(px - (ax + dx * t), py - (ay + dy * t));
}
function hitRoad(px, py) {
  for (let k = EDITS.roads.length - 1; k >= 0; k--) {
    const r = EDITS.roads[k];
    const tol = Math.max(6, (r.width || 6) * view.scale * 0.5 + 3);
    for (let i = 0; i + 3 < r.pts.length; i += 2) {
      const d = distSegPx(px, py, w2sx(r.pts[i]), w2sy(r.pts[i + 1]), w2sx(r.pts[i + 2]), w2sy(r.pts[i + 3]));
      if (d <= tol) return r;
    }
  }
  return null;
}
function hitRoadVertex(px, py, r) {
  for (let i = 0; i + 1 < r.pts.length; i += 2) {
    if (Math.hypot(w2sx(r.pts[i]) - px, w2sy(r.pts[i + 1]) - py) <= 9) return i;
  }
  return -1;
}

// ------------------------------------------------------------- editing ops
function nextId() {
  let m = 0;
  for (const o of EDITS.objects) m = Math.max(m, o.id || 0);
  for (const r of EDITS.roads) m = Math.max(m, r.id || 0);
  for (const t of EDITS.textures) m = Math.max(m, t.id || 0);
  return Math.max(idSeq, m + 1);
}
function selObj() { return S.sel && S.sel.type === 'object' ? EDITS.objects.find(o => o.id === S.sel.id) : null; }
function selRoad() { return S.sel && S.sel.type === 'road' ? EDITS.roads.find(r => r.id === S.sel.id) : null; }
function selTex() { return S.sel && S.sel.type === 'texture' ? EDITS.textures.find(t => t.id === S.sel.id) : null; }

function finishRoad() {
  const d = S.roadDraft;
  if (!d) return;
  S.roadDraft = null;
  if (d.pts.length < 4) { setStatus('Road needs at least 2 points.', 'err'); requestDraw(); return; }
  pushUndoState();
  const r = { id: nextId(), width: d.width, kind: 1, pts: d.pts };
  EDITS.roads.push(r);
  S.sel = { type: 'road', id: r.id };
  refreshInspector(); updateStats(); setDirty(); requestDraw();
  setStatus('Road added.', 'ok');
}
function cancelRoad() {
  if (S.roadDraft) { S.roadDraft = null; setStatus('Road cancelled.', ''); requestDraw(); }
}

function deleteSelection() {
  if (!S.sel) return;
  pushUndoState();
  if (S.sel.type === 'object') EDITS.objects = EDITS.objects.filter(o => o.id !== S.sel.id);
  else if (S.sel.type === 'road') EDITS.roads = EDITS.roads.filter(r => r.id !== S.sel.id);
  else if (S.sel.type === 'texture') EDITS.textures = EDITS.textures.filter(t => t.id !== S.sel.id);
  S.sel = null;
  refreshInspector(); updateStats(); setDirty(); requestDraw();
}

function duplicateSelection() {
  const o = selObj();
  if (!o) return;
  pushUndoState();
  const c = Object.assign({}, o, { id: nextId(), x: round2(o.x + 12), z: round2(o.z + 12) });
  EDITS.objects.push(c);
  S.sel = { type: 'object', id: c.id };
  refreshInspector(); updateStats(); setDirty(); requestDraw();
}

function refreshInspector() {
  const el = document.getElementById('inspector');
  const o = selObj(), r = selRoad(), t = selTex();
  if (!o && !r && !t) { el.innerHTML = '<p class="hint">Nothing selected. Click an object, road or texture patch on the map.</p>'; return; }
  let h = '';
  if (o) {
    const folder = o.model.includes('/') ? o.model.split('/')[0] : '(root)';
    h += `<h3>Object</h3><div class="name">${o.model}</div>`;
    h += `<div class="row"><span>Folder</span><span>${folder}</span></div>`;
    h += `<div class="row"><span>X (m)</span><input type="number" step="0.1" data-f="x" value="${r1(o.x)}"></div>`;
    h += `<div class="row"><span>Z (m)</span><input type="number" step="0.1" data-f="z" value="${r1(o.z)}"></div>`;
    h += `<div class="row"><span>Y offset</span><input type="number" step="0.1" data-f="y" value="${r1(o.y || 0)}"></div>`;
    h += `<div class="row"><span>Yaw (deg)</span><input type="number" step="5" data-f="yaw" value="${r1(o.yaw || 0)}"></div>`;
    h += `<div class="row"><span>Scale X</span><input type="number" step="0.05" min="0.02" data-f="sx" value="${r1(o.sx || 1)}"></div>`;
    h += `<div class="row"><span>Scale Y</span><input type="number" step="0.05" min="0.02" data-f="sy" value="${r1(o.sy || 1)}"></div>`;
    h += `<div class="row"><span>Scale Z</span><input type="number" step="0.05" min="0.02" data-f="sz" value="${r1(o.sz || 1)}"></div>`;
    h += `<div class="row"><span>Link XYZ</span><input type="checkbox" id="linkScale" checked></div>`;
    h += `<div class="row"><span>Texture</span><select data-f="tex"><option value="">(default)</option>`;
    for (const tx of META.textures) h += `<option value="${tx.id}" ${o.tex === tx.id ? 'selected' : ''}>${tx.id.replace('Textures/', '')}</option>`;
    h += `</select></div>`;
    h += `<div class="btns">
      <button data-act="rot-">Rot -15</button><button data-act="rot+">Rot +15</button>
      <button data-act="mag-">Smaller</button><button data-act="mag+">Bigger</button>
      <button data-act="copy">Duplicate</button><button data-act="del" class="danger" style="margin-top:0">Delete</button></div>`;
  } else if (r) {
    h += `<h3>Road</h3><div class="name">Road #${r.id}</div>`;
    h += `<div class="row"><span>Width (m)</span><input type="number" step="0.5" min="1" max="40" data-rf="width" value="${r.width || 6}"></div>`;
    h += `<div class="row"><span>Points</span><span>${r.pts.length / 2}</span></div>`;
    h += `<div class="btns"><button data-act="del" class="danger" style="margin-top:0">Delete road</button></div>`;
    h += `<p class="hint">Drag the white points on the map to move them.</p>`;
  } else if (t) {
    h += `<h3>Texture patch</h3>`;
    h += `<div class="row"><span>Texture</span><select data-tf="tex">`;
    for (const tx of META.textures) h += `<option value="${tx.id}" ${t.tex === tx.id ? 'selected' : ''}>${tx.id.replace('Textures/', '')}</option>`;
    h += `</select></div>`;
    h += `<div class="row"><span>X (m)</span><input type="number" step="0.1" data-tf="x" value="${r1(t.x)}"></div>`;
    h += `<div class="row"><span>Z (m)</span><input type="number" step="0.1" data-tf="z" value="${r1(t.z)}"></div>`;
    h += `<div class="row"><span>Size (m)</span><input type="number" step="1" min="2" max="600" data-tf="size" value="${r1(t.size || 30)}"></div>`;
    h += `<div class="row"><span>Yaw (deg)</span><input type="number" step="5" data-tf="yaw" value="${r1(t.yaw || 0)}"></div>`;
    h += `<div class="btns"><button data-act="del" class="danger" style="margin-top:0">Delete patch</button></div>`;
  }
  el.innerHTML = h;

  // wire inspector inputs
  const link = el.querySelector('#linkScale');
  el.querySelectorAll('input[data-f]').forEach(inp => {
    inp.addEventListener('change', () => {
      const o2 = selObj(); if (!o2) return;
      pushUndoState();
      const f = inp.dataset.f; let v = parseFloat(inp.value); if (!isFinite(v)) return;
      if (f === 'sx' || f === 'sy' || f === 'sz') v = Math.max(0.02, v);
      o2[f] = v;
      if (link && link.checked && (f === 'sx' || f === 'sy' || f === 'sz')) { o2.sx = o2.sy = o2.sz = v; refreshInspector(); }
      updateStats(); setDirty(); requestDraw();
    });
  });
  const texSel = el.querySelector('select[data-f="tex"]');
  if (texSel) texSel.addEventListener('change', () => {
    const o2 = selObj(); if (!o2) return;
    pushUndoState(); o2.tex = texSel.value; setDirty(); requestDraw();
  });
  el.querySelectorAll('[data-rf]').forEach(inp => inp.addEventListener('change', () => {
    const r2 = selRoad(); if (!r2) return;
    pushUndoState(); const v = parseFloat(inp.value); if (isFinite(v)) r2.width = Math.max(1, Math.min(40, v));
    setDirty(); requestDraw();
  }));
  el.querySelectorAll('[data-tf]').forEach(inp => inp.addEventListener('change', () => {
    const t2 = selTex(); if (!t2) return;
    pushUndoState(); const f = inp.dataset.tf;
    if (f === 'tex') t2.tex = inp.value;
    else { const v = parseFloat(inp.value); if (isFinite(v)) t2[f] = f === 'size' ? Math.max(2, Math.min(600, v)) : v; }
    setDirty(); requestDraw();
  }));
  el.querySelectorAll('button[data-act]').forEach(b => b.addEventListener('click', () => {
    const a = b.dataset.act, o2 = selObj();
    if (a === 'del') { deleteSelection(); return; }
    if (!o2) return;
    pushUndoState();
    if (a === 'rot-') o2.yaw = round2((o2.yaw || 0) - 15);
    if (a === 'rot+') o2.yaw = round2((o2.yaw || 0) + 15);
    if (a === 'mag-') { const s = Math.max(0.05, (o2.sx || 1) * 0.9); o2.sx = o2.sy = o2.sz = round2(s); }
    if (a === 'mag+') { const s = Math.min(200, (o2.sx || 1) * 1.1); o2.sx = o2.sy = o2.sz = round2(s); }
    if (a === 'copy') { duplicateSelection(); return; }
    refreshInspector(); setDirty(); requestDraw();
  }));
}

function updateStats() {
  let edited = 0;
  if (DELTAS) for (let i = 0; i < DELTAS.length; i++) if (Math.abs(DELTAS[i]) > 0.005) edited++;
  document.getElementById('stats').innerHTML =
    `Objects: ${EDITS.objects.length}<br>Roads: ${EDITS.roads.length}<br>Texture patches: ${EDITS.textures.length}<br>Edited height nodes: ${edited}`;
}

// ------------------------------------------------------------- pointer input
canvas.addEventListener('contextmenu', e => e.preventDefault());
canvas.addEventListener('pointerdown', e => {
  if (!EDITS) return;
  try { canvas.setPointerCapture(e.pointerId); } catch (_) { /* ignore */ }
  const px = e.offsetX, py = e.offsetY;
  if (e.button === 2 && S.mode === 'road' && S.roadDraft) { cancelRoad(); return; }
  if (e.button === 1 || e.button === 2 || S.space || S.mode === 'pan') {
    S.drag = { type: 'pan', sx: px, sy: py, cx: view.cx, cz: view.cz };
    canvas.style.cursor = 'grabbing';
    return;
  }
  if (e.button !== 0) return;
  const wx = s2wx(px), wz = s2wz(py);
  if (S.mode === 'height') {
    S.flattenH = heightGridAt(wx, wz);
    const entry = pushHeightUndo();
    S.drag = { type: 'height', entry, lastT: performance.now() };
    applyHeightBrush(wx, wz, 0.02, entry);
    requestDraw();
    return;
  }
  if (S.mode === 'object') {
    const o = hitObject(px, py);
    if (o) {
      S.sel = { type: 'object', id: o.id };
      S.drag = { type: 'object', id: o.id, dx: o.x - wx, dz: o.z - wz, moved: false, pushed: true };
      pushUndoState();
      refreshInspector(); requestDraw();
      return;
    }
    if (!S.selectedModel) { setStatus('Pick a model in the left panel first.', 'err'); return; }
    pushUndoState();
    const obj = { id: nextId(), model: S.selectedModel, tex: S.objectTex || '', x: round2(wx), z: round2(wz), y: 0, yaw: 0, sx: 1, sy: 1, sz: 1 };
    EDITS.objects.push(obj);
    S.sel = { type: 'object', id: obj.id };
    S.drag = { type: 'object', id: obj.id, dx: 0, dz: 0, moved: false, pushed: false };
    refreshInspector(); updateStats(); setDirty(); requestDraw();
    return;
  }
  if (S.mode === 'remove') {
    const o = hitObject(px, py);
    if (o) { pushUndoState(); EDITS.objects = EDITS.objects.filter(x => x !== o); if (S.sel && S.sel.id === o.id) S.sel = null; refreshInspector(); updateStats(); setDirty(); requestDraw(); return; }
    const tx = hitTexture(px, py);
    if (tx) { pushUndoState(); EDITS.textures = EDITS.textures.filter(x => x !== tx); if (S.sel && S.sel.id === tx.id) S.sel = null; refreshInspector(); updateStats(); setDirty(); requestDraw(); return; }
    const r = hitRoad(px, py);
    if (r) { pushUndoState(); EDITS.roads = EDITS.roads.filter(x => x !== r); if (S.sel && S.sel.id === r.id) S.sel = null; refreshInspector(); updateStats(); setDirty(); requestDraw(); return; }
    return;
  }
  if (S.mode === 'road') {
    if (!S.roadDraft) {
      const r = hitRoad(px, py);
      if (r) { S.sel = { type: 'road', id: r.id }; refreshInspector(); requestDraw(); return; }
      S.sel = null; refreshInspector();
      S.roadDraft = { width: parseFloat(document.getElementById('roadWidth').value) || 6, kind: 1, pts: [round2(wx), round2(wz)] };
      requestDraw();
    } else {
      const pts = S.roadDraft.pts;
      const lx = pts[pts.length - 2], lz = pts[pts.length - 1];
      if (Math.hypot(wx - lx, wz - lz) > 0.5) { pts.push(round2(wx), round2(wz)); requestDraw(); }
    }
    return;
  }
  if (S.mode === 'texture') {
    const tx = hitTexture(px, py);
    if (tx) {
      S.sel = { type: 'texture', id: tx.id };
      S.drag = { type: 'texture', id: tx.id, dx: tx.x - wx, dz: tx.z - wz, moved: false, pushed: true };
      pushUndoState();
      refreshInspector(); requestDraw();
      return;
    }
    if (!S.selectedTexture) { setStatus('Pick a texture in the left panel first.', 'err'); return; }
    pushUndoState();
    const t = { id: nextId(), tex: S.selectedTexture, x: round2(wx), z: round2(wz), size: S.texSize, yaw: 0 };
    EDITS.textures.push(t);
    S.sel = { type: 'texture', id: t.id };
    refreshInspector(); updateStats(); setDirty(); requestDraw();
    return;
  }
});
canvas.addEventListener('dblclick', e => {
  if (S.mode === 'road' && S.roadDraft) finishRoad();
});
canvas.addEventListener('pointermove', e => {
  if (!EDITS) return;
  const px = e.offsetX, py = e.offsetY;
  const wx = s2wx(px), wz = s2wz(py);
  S.cursorWorld = { x: wx, z: wz };
  document.getElementById('cursor').textContent = `x ${Math.round(wx)}  z ${Math.round(wz)}  h ${heightGridAt(wx, wz).toFixed(1)} m`;
  const d = S.drag;
  if (d) {
    if (d.type === 'pan') {
      view.cx = d.cx - (px - d.sx) / view.scale;
      view.cz = d.cz + (py - d.sy) / view.scale;
    } else if (d.type === 'height') {
      const now = performance.now();
      const dt = Math.max(0.001, Math.min(0.05, (now - d.lastT) / 1000));
      d.lastT = now;
      applyHeightBrush(wx, wz, dt, d.entry);
    } else if (d.type === 'object') {
      const o = EDITS.objects.find(x => x.id === d.id);
      if (o) { const nx = round2(wx + d.dx), nz = round2(wz + d.dz); if (nx !== o.x || nz !== o.z) { o.x = nx; o.z = nz; d.moved = true; } }
    } else if (d.type === 'texture') {
      const t = EDITS.textures.find(x => x.id === d.id);
      if (t) { const nx = round2(wx + d.dx), nz = round2(wz + d.dz); if (nx !== t.x || nz !== t.z) { t.x = nx; t.z = nz; d.moved = true; } }
    } else if (d.type === 'roadvert') {
      const r = EDITS.roads.find(x => x.id === d.id);
      if (r && d.vi != null) { r.pts[d.vi] = round2(wx); r.pts[d.vi + 1] = round2(wz); d.moved = true; }
    }
  } else if (S.mode === 'road' && !S.roadDraft) {
    // start dragging a vertex of the selected road
    const r = S.sel && S.sel.type === 'road' ? selRoad() : null;
    canvas.style.cursor = r && hitRoadVertex(px, py, r) >= 0 ? 'move' : (hitRoad(px, py) ? 'pointer' : 'crosshair');
  } else if (S.mode === 'object' || S.mode === 'remove' || S.mode === 'texture') {
    canvas.style.cursor = (hitObject(px, py) || hitTexture(px, py) || (S.mode === 'remove' && hitRoad(px, py))) ? 'pointer' : 'crosshair';
  }
  if (S.roadDraft) { requestDraw(); }
  requestDraw();
});
canvas.addEventListener('pointerdown', e => {
  // second handler: start road vertex drag when road mode + selected road + vertex hit
  if (e.button !== 0 || S.mode !== 'road' || S.roadDraft || !S.sel || S.sel.type !== 'road') return;
  const r = selRoad(); if (!r) return;
  const vi = hitRoadVertex(e.offsetX, e.offsetY, r);
  if (vi >= 0) {
    pushUndoState();
    S.drag = { type: 'roadvert', id: r.id, vi, moved: false, pushed: true };
  }
});
canvas.addEventListener('pointerup', e => {
  const d = S.drag;
  S.drag = null;
  canvas.style.cursor = 'crosshair';
  if (!d) return;
  if (d.type === 'pan') { requestDraw(); return; }
  if (d.type === 'height') { updateStats(); setDirty(); return; }
  if (d.pushed) {
    if (!d.moved) undoStack.pop(); // selection click only, not a change
    else { setDirty(); updateStats(); }
  }
  if (d.type === 'object' || d.type === 'texture' || d.type === 'roadvert') refreshInspector();
  requestDraw();
});
canvas.addEventListener('wheel', e => {
  e.preventDefault();
  const px = e.offsetX, py = e.offsetY;
  const wx = s2wx(px), wz = s2wz(py);
  const k = Math.exp(-e.deltaY * 0.0012);
  const ns = Math.max(0.005, Math.min(6, view.scale * k));
  view.scale = ns;
  view.cx = wx - (px - W / 2) / ns;
  view.cz = wz - (H / 2 - py) / ns;
  requestDraw();
}, { passive: false });

// ------------------------------------------------------------- keyboard
window.addEventListener('keydown', e => {
  const tag = (e.target && e.target.tagName) || '';
  const typing = tag === 'INPUT' || tag === 'SELECT' || tag === 'TEXTAREA';
  if ((e.ctrlKey || e.metaKey) && e.key.toLowerCase() === 'z') { e.preventDefault(); undo(); return; }
  if ((e.ctrlKey || e.metaKey) && e.key.toLowerCase() === 's') { e.preventDefault(); saveEdits(); return; }
  if (e.code === 'Space') { S.space = true; if (!typing) e.preventDefault(); return; }
  if (typing) return;
  if (e.key === 'Delete' || e.key === 'Backspace') { e.preventDefault(); deleteSelection(); return; }
  if (e.key === 'Enter') { if (S.roadDraft) finishRoad(); return; }
  if (e.key === 'Escape') { if (S.roadDraft) cancelRoad(); else { S.sel = null; refreshInspector(); requestDraw(); } return; }
  const modes = ['pan', 'height', 'object', 'remove', 'road', 'texture'];
  if (e.key >= '1' && e.key <= '6') setMode(modes[parseInt(e.key, 10) - 1]);
});
window.addEventListener('keyup', e => { if (e.code === 'Space') S.space = false; });

// ------------------------------------------------------------- UI wiring
function setMode(m) {
  if (m === S.mode) return;
  if (S.roadDraft && m !== 'road') cancelRoad();
  S.mode = m;
  document.querySelectorAll('#modebar button').forEach(b => b.classList.toggle('active', b.dataset.mode === m));
  document.getElementById('panelHeight').style.display = m === 'height' ? '' : 'none';
  document.getElementById('panelObject').style.display = m === 'object' ? '' : 'none';
  document.getElementById('panelRoad').style.display = m === 'road' ? '' : 'none';
  document.getElementById('panelTexture').style.display = m === 'texture' ? '' : 'none';
  setTip(); requestDraw();
}
document.querySelectorAll('#modebar button').forEach(b => b.addEventListener('click', () => setMode(b.dataset.mode)));
document.querySelectorAll('#heightTools button').forEach(b => b.addEventListener('click', () => {
  S.htool = b.dataset.htool;
  document.querySelectorAll('#heightTools button').forEach(x => x.classList.toggle('active', x === b));
}));
document.getElementById('brushRange').addEventListener('input', e => { S.brush = parseFloat(e.target.value); document.getElementById('brushVal').textContent = S.brush + ' m'; requestDraw(); });
document.getElementById('strengthRange').addEventListener('input', e => { S.strength = parseFloat(e.target.value); document.getElementById('strengthVal').textContent = S.strength.toFixed(1) + ' m/s'; });
document.getElementById('texSizeRange').addEventListener('input', e => { S.texSize = parseFloat(e.target.value); document.getElementById('texSizeVal').textContent = S.texSize + ' m'; requestDraw(); });
document.getElementById('roadWidth').addEventListener('change', e => { S.roadWidth = parseFloat(e.target.value) || 6; });
document.getElementById('gridChk').addEventListener('change', requestDraw);
document.getElementById('undoBtn').addEventListener('click', undo);
document.getElementById('saveBtn').addEventListener('click', saveEdits);
document.getElementById('reloadBtn').addEventListener('click', () => loadEdits(true));
document.getElementById('modelSearch').addEventListener('input', e => { modelFilter = e.target.value; buildModelList(); });
document.getElementById('objectTex').addEventListener('change', e => { S.objectTex = e.target.value; });
document.getElementById('finishRoadBtn').addEventListener('click', finishRoad);
document.getElementById('cancelRoadBtn').addEventListener('click', cancelRoad);
document.getElementById('resetBtn').addEventListener('click', () => {
  if (!confirm('Clear ALL editor edits (objects, roads, textures, heights)? Save afterwards to apply.')) return;
  pushUndoState();
  EDITS.objects = []; EDITS.roads = []; EDITS.textures = [];
  HEIGHTS.set(BASE); DELTAS.fill(0);
  S.sel = null; S.roadDraft = null;
  refreshInspector(); updateStats(); setDirty(); terrainDirty = true; requestDraw();
});

function buildModelList() {
  const q = modelFilter.trim().toLowerCase();
  const list = document.getElementById('modelList');
  list.innerHTML = '';
  let cur = null;
  for (const id of META.models) {
    if (q && !id.toLowerCase().includes(q)) continue;
    const folder = id.includes('/') ? id.split('/')[0] : '(root)';
    if (folder !== cur) { cur = folder; const g = document.createElement('div'); g.className = 'group'; g.textContent = folder; list.appendChild(g); }
    const d = document.createElement('div');
    d.className = 'item' + (S.selectedModel === id ? ' sel' : '');
    d.textContent = id.includes('/') ? id.slice(id.indexOf('/') + 1) : id;
    d.title = id;
    d.addEventListener('click', () => { S.selectedModel = id; buildModelList(); });
    list.appendChild(d);
  }
}
function buildTextureList() {
  const grid = document.getElementById('textureList'); grid.innerHTML = '';
  for (const tx of META.textures) {
    const d = document.createElement('div');
    d.className = 'tx' + (S.selectedTexture === tx.id ? ' sel' : '');
    d.title = tx.id;
    const img = document.createElement('img'); img.loading = 'lazy'; img.src = tx.url; img.alt = '';
    const sp = document.createElement('span'); sp.textContent = tx.id.split('/').pop();
    d.appendChild(img); d.appendChild(sp);
    d.addEventListener('click', () => { S.selectedTexture = tx.id; buildTextureList(); });
    grid.appendChild(d);
  }
  const sel = document.getElementById('objectTex');
  sel.innerHTML = '<option value="">(default)</option>';
  for (const tx of META.textures) {
    const o = document.createElement('option'); o.value = tx.id; o.textContent = tx.id.replace('Textures/', '');
    sel.appendChild(o);
  }
}

// ------------------------------------------------------------- save / load
function buildPatches() {
  const { nx, nz, step, minX, minZ } = META;
  let i0 = nx, j0 = nz, i1 = -1, j1 = -1;
  for (let j = 0; j < nz; j++)
    for (let i = 0; i < nx; i++)
      if (Math.abs(DELTAS[j * nx + i]) > 0.005) { if (i < i0) i0 = i; if (i > i1) i1 = i; if (j < j0) j0 = j; if (j > j1) j1 = j; }
  if (i1 < 0) return [];
  const pnx = i1 - i0 + 1, pnz = j1 - j0 + 1;
  const d = new Array(pnx * pnz);
  for (let j = 0; j < pnz; j++)
    for (let i = 0; i < pnx; i++) {
      const v = DELTAS[(j0 + j) * nx + (i0 + i)];
      d[j * pnx + i] = Math.round(v * 100) / 100;
    }
  return [{ x0: minX + i0 * step, z0: minZ + j0 * step, step, nx: pnx, nz: pnz, d }];
}

function normalizeEdits() {
  if (!EDITS || typeof EDITS !== 'object') EDITS = {};
  for (const k of ['heightPatches', 'objects', 'roads', 'textures']) if (!Array.isArray(EDITS[k])) EDITS[k] = [];
  for (const o of EDITS.objects) {
    o.id = o.id || 0; o.model = o.model || ''; o.tex = o.tex || '';
    o.x = +o.x || 0; o.z = +o.z || 0; o.y = +o.y || 0; o.yaw = +o.yaw || 0;
    o.sx = o.sx > 0 ? +o.sx : 1; o.sy = o.sy > 0 ? +o.sy : 1; o.sz = o.sz > 0 ? +o.sz : 1;
  }
  for (const r of EDITS.roads) { r.id = r.id || 0; r.width = r.width > 0 ? +r.width : 6; r.kind = r.kind || 1; if (!Array.isArray(r.pts)) r.pts = []; }
  for (const t of EDITS.textures) { t.id = t.id || 0; t.tex = t.tex || ''; t.x = +t.x || 0; t.z = +t.z || 0; t.size = t.size > 0 ? +t.size : 30; t.yaw = +t.yaw || 0; }
  idSeq = 1;
  for (const o of EDITS.objects) idSeq = Math.max(idSeq, o.id + 1);
  for (const r of EDITS.roads) idSeq = Math.max(idSeq, r.id + 1);
  for (const t of EDITS.textures) idSeq = Math.max(idSeq, t.id + 1);
}

function applyLoadedPatches() {
  HEIGHTS.set(BASE); DELTAS.fill(0);
  const { nx, nz, step, minX, minZ } = META;
  for (const p of EDITS.heightPatches) {
    if (!p || !Array.isArray(p.d) || !(p.nx >= 2) || !(p.nz >= 2) || !(p.step > 0)) continue;
    const x1 = p.x0 + (p.nx - 1) * p.step, z1 = p.z0 + (p.nz - 1) * p.step;
    const i0 = Math.max(0, Math.ceil((p.x0 - minX) / step)), i1 = Math.min(nx - 1, Math.floor((x1 - minX) / step));
    const j0 = Math.max(0, Math.ceil((p.z0 - minZ) / step)), j1 = Math.min(nz - 1, Math.floor((z1 - minZ) / step));
    for (let j = j0; j <= j1; j++) {
      const wz = minZ + j * step;
      const fz = (wz - p.z0) / p.step;
      const kz = Math.min(p.nz - 2, Math.floor(fz)), tz = fz - kz;
      for (let i = i0; i <= i1; i++) {
        const wx = minX + i * step, fx = (wx - p.x0) / p.step;
        const kx = Math.min(p.nx - 2, Math.floor(fx)), tx = fx - kx;
        const a = kz * p.nx + kx;
        const d = (p.d[a] * (1 - tx) + p.d[a + 1] * tx) * (1 - tz) + (p.d[a + p.nx] * (1 - tx) + p.d[a + p.nx + 1] * tx) * tz;
        const idx = j * nx + i;
        HEIGHTS[idx] += d; DELTAS[idx] += d;
      }
    }
  }
}

async function loadEdits(showMsg) {
  try {
    EDITS = await (await fetch('/api/edits')).json();
    normalizeEdits();
    S.sel = null; S.roadDraft = null; undoStack.length = 0;
    applyLoadedPatches();
    terrainDirty = true;
    refreshInspector(); updateStats();
    if (showMsg) setStatus('Reloaded edits from disk.', 'ok');
  } catch (e) { setStatus('Reload failed: ' + e.message, 'err'); }
  requestDraw();
}

async function saveEdits() {
  if (!EDITS) return;
  setStatus('Saving...', '');
  const payload = { version: 1, heightPatches: buildPatches(), objects: EDITS.objects, roads: EDITS.roads, textures: EDITS.textures };
  try {
    const res = await fetch('/api/edits', { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(payload) });
    const r = await res.json();
    if (r.ok) {
      dirty = false;
      const q = r.result;
      setStatus(`Saved: ${q.objects} objects, ${q.roads} roads, ${q.textures} textures, ${q.heightPatches} height patch(es)${q.mirrored ? ' (copied to built game)' : ''}. Load the FullMap in-game to see it.`, 'ok');
    } else setStatus('Save failed: ' + r.error, 'err');
  } catch (e) { setStatus('Save failed: ' + e.message, 'err'); }
}

// ------------------------------------------------------------- boot
(async function boot() {
  try {
    META = await (await fetch('/api/meta')).json();
    const hb = await (await fetch('/api/heights.bin')).arrayBuffer();
    HEIGHTS = new Float32Array(hb);
    BASE = HEIGHTS.slice();
    DELTAS = new Float32Array(HEIGHTS.length);
    OVERLAYS = new Image();
    OVERLAYS.src = '/api/overlays.png';
    await OVERLAYS.decode();
    terrainCanvas = document.createElement('canvas');
    terrainCanvas.width = META.nx; terrainCanvas.height = META.nz;
    terrainCtx = terrainCanvas.getContext('2d');
    terrainImg = terrainCtx.createImageData(META.nx, META.nz);
    resizeCanvas(); fitView();
    buildModelList(); buildTextureList();
    document.querySelector('#heightTools button[data-htool="raise"]').classList.add('active');
    setMode('pan');
    // setMode('pan') returns early if already pan; force UI state
    document.querySelectorAll('#modebar button').forEach(b => b.classList.toggle('active', b.dataset.mode === 'pan'));
    setTip();
    await loadEdits(false);
    renderTerrainAll();
    requestDraw();
    setStatus('Ready. Changes are written to the game by Save.', 'ok');
  } catch (e) {
    console.error(e);
    setStatus('Load failed: ' + e.message, 'err');
  }
  setInterval(() => { document.getElementById('viewinfo').textContent = `zoom ${(view.scale * 1000).toFixed(0)} px/km`; }, 400);
})();
