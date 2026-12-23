'use strict';
// FullMap Map Editor - local server (no dependencies; run with node).
// Serves the browser editor UI and reads/writes the FullMap data:
//   - Assets/KareraSpec/Resources/Data/fullmap.bytes  (terrain DEM + overlays; read only)
//   - Assets/StreamingAssets/fullmap_edits.json        (editor edits; written on Save)
//   - Builds/KareraSpec/KareraSpec_Data/StreamingAssets/fullmap_edits.json (mirror if built)
// The game reads StreamingAssets/fullmap_edits.json at FullMap load, so edits
// apply to the next race without a rebuild.

const http = require('http');
const fs = require('fs');
const path = require('path');
const zlib = require('zlib');
const cp = require('child_process');

const PORT = 47800;
const ROOT = path.resolve(__dirname, '..', '..');
const RES = path.join(ROOT, 'Assets', 'KareraSpec', 'Resources');
const DATA = path.join(RES, 'Data');
const STREAM = path.join(ROOT, 'Assets', 'StreamingAssets');
const EDITS = path.join(STREAM, 'fullmap_edits.json');
const BUILD_STREAM = path.join(ROOT, 'Builds', 'KareraSpec', 'KareraSpec_Data', 'StreamingAssets');
const FULLMAP = path.join(DATA, 'fullmap.bytes');
const CACHE = path.join(__dirname, 'cache');
const BACKUPS = path.join(__dirname, 'backups');

const MIN_X = -10400, MAX_X = 10400, MIN_Z = -15234.96, MAX_Z = 13000;
const STEP = 25;
const NX = Math.floor((MAX_X - MIN_X) / STEP) + 1;
const NZ = Math.floor((MAX_Z - MIN_Z) / STEP) + 1;

// ---------------------------------------------------------------- data load
function parseFullMap() {
  const b = fs.readFileSync(FULLMAP);
  if (b.toString('ascii', 0, 4) !== 'KFM1') throw new Error('fullmap.bytes: bad magic');
  const ver = b.readInt32LE(4), tileCount = b.readInt32LE(8);
  if (ver !== 2 || tileCount !== 24) throw new Error('fullmap.bytes: version/tile mismatch');
  let o = 12;
  const tiles = [];
  for (let ti = 0; ti < 24; ti++) {
    const nx = b.readInt32LE(o), ny = b.readInt32LE(o + 4);
    const x0 = b.readFloatLE(o + 8), z0 = b.readFloatLE(o + 12);
    const dx = b.readFloatLE(o + 16), dz = b.readFloatLE(o + 20);
    const yMin = b.readFloatLE(o + 24), yRange = b.readFloatLE(o + 28);
    o += 32;
    const h = new Float32Array(nx * ny);
    for (let i = 0; i < nx * ny; i++) h[i] = yMin + b.readUInt16LE(o + i * 2) / 65535 * yRange;
    o += nx * ny * 2;
    const layers = [];
    for (let l = 0; l < 4; l++) {
      const vc = b.readInt32LE(o), tc = b.readInt32LE(o + 4); o += 8;
      const verts = new Float32Array(b.buffer.slice(b.byteOffset + o, b.byteOffset + o + vc * 12)); o += vc * 12;
      const tris = new Uint32Array(b.buffer.slice(b.byteOffset + o, b.byteOffset + o + tc * 12)); o += tc * 12;
      layers.push({ verts, tris });
    }
    const bc = b.readInt32LE(o); o += 4;
    for (let i = 0; i < bc; i++) { o += 8; const hn = b.readUInt8(o); o += 1 + hn * 8; }
    tiles.push({ nx, ny, x0, z0, dx, dz, yMin, yRange, h, layers });
  }
  return tiles;
}

function makeHeightSampler(tiles) {
  return function heightAt(wx, wz) {
    if (wx < MIN_X || wx > MAX_X || wz < MIN_Z || wz > MAX_Z) return 0;
    const col = Math.max(0, Math.min(3, Math.floor((wx - MIN_X) / 5200)));
    let row;
    if (wz >= -13000) row = Math.max(0, Math.min(4, Math.floor((13000 - wz) / 5200)));
    else row = 5;
    const t = tiles[row * 4 + col];
    let fx = (wx - t.x0) / t.dx, fz = (wz - t.z0) / t.dz;
    fx = Math.max(0, Math.min(t.nx - 1.001, fx));
    fz = Math.max(0, Math.min(t.ny - 1.001, fz));
    const ix = Math.floor(fx), iz = Math.floor(fz), tx = fx - ix, tz = fz - iz, a = iz * t.nx + ix;
    const h00 = t.h[a], h10 = t.h[a + 1], h01 = t.h[a + t.nx], h11 = t.h[a + t.nx + 1];
    const a0 = h00 + (h10 - h00) * tx, a1 = h01 + (h11 - h01) * tx;
    return a0 + (a1 - a0) * tz;
  };
}

// ---------------------------------------------------------------- PNG encode
let _crcTable = null;
function crc32(buf) {
  if (!_crcTable) {
    _crcTable = new Uint32Array(256);
    for (let n = 0; n < 256; n++) {
      let c = n;
      for (let k = 0; k < 8; k++) c = (c & 1) ? (0xEDB88320 ^ (c >>> 1)) : (c >>> 1);
      _crcTable[n] = c >>> 0;
    }
  }
  let c = 0xFFFFFFFF;
  for (let i = 0; i < buf.length; i++) c = _crcTable[(c ^ buf[i]) & 0xFF] ^ (c >>> 8);
  return (c ^ 0xFFFFFFFF) >>> 0;
}
function pngChunk(type, data) {
  const len = Buffer.alloc(4); len.writeUInt32BE(data.length, 0);
  const td = Buffer.concat([Buffer.from(type, 'ascii'), data]);
  const crc = Buffer.alloc(4); crc.writeUInt32BE(crc32(td), 0);
  return Buffer.concat([len, td, crc]);
}
function pngEncode(W, H, rgba) {
  const raw = Buffer.alloc((W * 4 + 1) * H);
  for (let y = 0; y < H; y++) {
    raw[y * (W * 4 + 1)] = 0;
    Buffer.from(rgba.buffer, rgba.byteOffset + y * W * 4, W * 4).copy(raw, y * (W * 4 + 1) + 1);
  }
  const ihdr = Buffer.alloc(13);
  ihdr.writeUInt32BE(W, 0); ihdr.writeUInt32BE(H, 4);
  ihdr[8] = 8; ihdr[9] = 6; ihdr[10] = 0; ihdr[11] = 0; ihdr[12] = 0;
  return Buffer.concat([
    Buffer.from([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]),
    pngChunk('IHDR', ihdr),
    pngChunk('IDAT', zlib.deflateSync(raw, { level: 6 })),
    pngChunk('IEND', Buffer.alloc(0)),
  ]);
}

// ------------------------------------------------------- overlays raster
function buildOverlaysPng(tiles) {
  const W = 1600, H = Math.round(W * (MAX_Z - MIN_Z) / (MAX_X - MIN_X));
  const px = new Uint8Array(W * H * 4);
  const sx = wx => (wx - MIN_X) / (MAX_X - MIN_X) * W;
  const sy = wz => (MAX_Z - wz) / (MAX_Z - MIN_Z) * H;
  const blend = (idx, r, g, b, a) => {
    const dr = px[idx], dg = px[idx + 1], db = px[idx + 2], da = px[idx + 3] / 255;
    const oa = a + da * (1 - a);
    if (oa <= 0) return;
    px[idx] = Math.round((r * a + dr * da * (1 - a)) / oa);
    px[idx + 1] = Math.round((g * a + dg * da * (1 - a)) / oa);
    px[idx + 2] = Math.round((b * a + db * da * (1 - a)) / oa);
    px[idx + 3] = Math.round(oa * 255);
  };
  function fillLayer(m, r, g, b, a) {
    const { verts, tris } = m;
    if (!tris || tris.length === 0) return;
    for (let ti = 0; ti < tris.length; ti += 3) {
      const i0 = tris[ti] * 3, i1 = tris[ti + 1] * 3, i2 = tris[ti + 2] * 3;
      const x0 = sx(verts[i0]), y0 = sy(verts[i0 + 2]);
      const x1 = sx(verts[i1]), y1 = sy(verts[i1 + 2]);
      const x2 = sx(verts[i2]), y2 = sy(verts[i2 + 2]);
      let bx0 = Math.max(0, Math.floor(Math.min(x0, x1, x2)));
      let bx1 = Math.min(W - 1, Math.ceil(Math.max(x0, x1, x2)));
      let by0 = Math.max(0, Math.floor(Math.min(y0, y1, y2)));
      let by1 = Math.min(H - 1, Math.ceil(Math.max(y0, y1, y2)));
      if (bx1 < bx0 || by1 < by0) continue;
      const d = (y1 - y2) * (x0 - x2) + (x2 - x1) * (y0 - y2);
      if (Math.abs(d) < 1e-9) continue;
      for (let py = by0; py <= by1; py++) {
        for (let pxx = bx0; pxx <= bx1; pxx++) {
          const cx = pxx + 0.5, cy = py + 0.5;
          const l0 = ((y1 - y2) * (cx - x2) + (x2 - x1) * (cy - y2)) / d;
          const l1 = ((y2 - y0) * (cx - x2) + (x0 - x2) * (cy - y2)) / d;
          const l2 = 1 - l0 - l1;
          if (l0 < -0.02 || l1 < -0.02 || l2 < -0.02) continue;
          blend((py * W + pxx) * 4, r, g, b, a);
        }
      }
    }
  }
  for (const t of tiles) {
    fillLayer(t.layers[2], 70, 150, 70, 0.42);   // Parks (under water/roads)
    fillLayer(t.layers[1], 60, 120, 200, 0.62);  // Water
    fillLayer(t.layers[3], 180, 150, 90, 0.55);  // Trails
  }
  for (const t of tiles) fillLayer(t.layers[0], 60, 60, 64, 0.95); // Roads on top
  for (const t of tiles) fillLayer(t.layers[0], 150, 150, 150, 0.35);
  return { buf: pngEncode(W, H, px), W, H };
}

// ---------------------------------------------------------------- discovery
function listModels() {
  const base = path.join(RES, 'Models');
  const skip = new Set(['CityBuildings', 'CityLowRise', 'CityLowRiseLod']);
  const out = [];
  function walk(dir, rel) {
    for (const e of fs.readdirSync(dir, { withFileTypes: true })) {
      if (e.name.startsWith('.') || e.name.endsWith('.meta')) continue;
      if (e.isDirectory()) {
        if (!rel && skip.has(e.name)) continue;
        walk(path.join(dir, e.name), rel ? rel + '/' + e.name : e.name);
      } else if (/\.fbx$/i.test(e.name)) {
        out.push(rel ? rel + '/' + e.name.replace(/\.fbx$/i, '') : e.name.replace(/\.fbx$/i, ''));
      }
    }
  }
  if (fs.existsSync(base)) walk(base, '');
  out.sort((a, b) => a.localeCompare(b));
  return out;
}

function listTextures() {
  const base = path.join(RES, 'Textures');
  const out = [];
  function walk(dir, rel) {
    for (const e of fs.readdirSync(dir, { withFileTypes: true })) {
      if (e.name.startsWith('.') || e.name.endsWith('.meta')) continue;
      if (e.isDirectory()) walk(path.join(dir, e.name), rel ? rel + '/' + e.name : e.name);
      else if (/\.(png|jpe?g)$/i.test(e.name)) {
        const id = 'Textures/' + (rel ? rel + '/' + e.name : e.name).replace(/\.(png|jpe?g)$/i, '');
        out.push({ id, url: '/tex?p=' + encodeURIComponent(id) });
      }
    }
  }
  if (fs.existsSync(base)) walk(base, '');
  out.sort((a, b) => a.id.localeCompare(b.id));
  return out;
}

// ---------------------------------------------------------------- state
let TILES = null, OVERLAYS = null, META = null;
function ensureLoaded() {
  if (TILES) return;
  TILES = parseFullMap();
  const hs = makeHeightSampler(TILES);
  // world height grid (25 m) for the editor
  const grid = new Float32Array(NX * NZ);
  let hmin = Infinity, hmax = -Infinity;
  for (let j = 0; j < NZ; j++) {
    const wz = MIN_Z + j * STEP;
    for (let i = 0; i < NX; i++) {
      const v = hs(MIN_X + i * STEP, wz);
      grid[j * NX + i] = v;
      if (v < hmin) hmin = v;
      if (v > hmax) hmax = v;
    }
  }
  META = {
    minX: MIN_X, maxX: MAX_X, minZ: MIN_Z, maxZ: MAX_Z, step: STEP, nx: NX, nz: NZ,
    cell: 650, heightMin: hmin, heightMax: hmax,
    models: listModels(), textures: listTextures(),
  };
  // overlays PNG (cached on disk until fullmap.bytes changes)
  const cachePng = path.join(CACHE, 'overlays.png');
  const cacheMeta = path.join(CACHE, 'overlays.json');
  const srcM = fs.statSync(FULLMAP).mtimeMs;
  let ok = false;
  try {
    const cm = JSON.parse(fs.readFileSync(cacheMeta, 'utf8'));
    if (cm.mtime === srcM && fs.existsSync(cachePng)) { OVERLAYS = fs.readFileSync(cachePng); ok = true; }
  } catch (e) { /* rebuild */ }
  if (!ok) {
    console.log('FullMapEditor: rasterizing overlays (first run)...');
    const o = buildOverlaysPng(TILES);
    fs.mkdirSync(CACHE, { recursive: true });
    fs.writeFileSync(cachePng, o.buf);
    fs.writeFileSync(cacheMeta, JSON.stringify({ mtime: srcM, W: o.W, H: o.H }));
    OVERLAYS = o.buf;
  }
  META._heights = grid;
  console.log(`FullMapEditor: loaded map ${NX}x${NZ} grid (${STEP} m), models=${META.models.length} textures=${META.textures.length}`);
}

// ---------------------------------------------------------------- edits I/O
function defaultEdits() { return { version: 1, heightPatches: [], objects: [], roads: [], textures: [] }; }
function readEdits() {
  try {
    if (fs.existsSync(EDITS)) {
      const o = JSON.parse(fs.readFileSync(EDITS, 'utf8'));
      return {
        version: 1,
        heightPatches: Array.isArray(o.heightPatches) ? o.heightPatches : [],
        objects: Array.isArray(o.objects) ? o.objects : [],
        roads: Array.isArray(o.roads) ? o.roads : [],
        textures: Array.isArray(o.textures) ? o.textures : [],
      };
    }
  } catch (e) { console.error('FullMapEditor: edits read failed: ' + e.message); }
  return defaultEdits();
}
function pruneBackups() {
  try {
    const files = fs.readdirSync(BACKUPS).filter(f => f.startsWith('edits_')).sort();
    while (files.length > 15) fs.unlinkSync(path.join(BACKUPS, files.shift()));
  } catch (e) { /* ignore */ }
}
function writeEdits(raw) {
  let o;
  try { o = JSON.parse(raw); } catch (e) { throw new Error('bad json: ' + e.message); }
  const clean = {
    version: 1,
    heightPatches: Array.isArray(o.heightPatches) ? o.heightPatches : [],
    objects: Array.isArray(o.objects) ? o.objects : [],
    roads: Array.isArray(o.roads) ? o.roads : [],
    textures: Array.isArray(o.textures) ? o.textures : [],
  };
  fs.mkdirSync(STREAM, { recursive: true });
  if (fs.existsSync(EDITS)) {
    try {
      fs.mkdirSync(BACKUPS, { recursive: true });
      fs.copyFileSync(EDITS, path.join(BACKUPS, 'edits_' + Date.now() + '.json'));
      pruneBackups();
    } catch (e) { /* ignore */ }
  }
  const json = JSON.stringify(clean);
  fs.writeFileSync(EDITS, json);
  let mirrored = false;
  try {
    const buildData = path.dirname(BUILD_STREAM);
    if (fs.existsSync(buildData)) {
      fs.mkdirSync(BUILD_STREAM, { recursive: true });
      fs.writeFileSync(path.join(BUILD_STREAM, 'fullmap_edits.json'), json);
      mirrored = true;
    }
  } catch (e) { console.error('FullMapEditor: build mirror failed: ' + e.message); }
  return { bytes: json.length, mirrored, objects: clean.objects.length, roads: clean.roads.length, textures: clean.textures.length, heightPatches: clean.heightPatches.length };
}

// ---------------------------------------------------------------- HTTP
const MIME = { '.html': 'text/html; charset=utf-8', '.js': 'application/javascript; charset=utf-8', '.css': 'text/css; charset=utf-8', '.png': 'image/png', '.jpg': 'image/jpeg', '.jpeg': 'image/jpeg' };
function send(res, code, type, body) {
  res.writeHead(code, { 'Content-Type': type, 'Cache-Control': 'no-store' });
  res.end(body);
}
function readBody(req) {
  return new Promise((resolve, reject) => {
    const chunks = []; let size = 0;
    req.on('data', c => { size += c.length; if (size > 64 * 1024 * 1024) { reject(new Error('too large')); req.destroy(); return; } chunks.push(c); });
    req.on('end', () => resolve(Buffer.concat(chunks).toString('utf8')));
    req.on('error', reject);
  });
}

const server = http.createServer(async (req, res) => {
  try {
    ensureLoaded();
    const u = new URL(req.url, 'http://127.0.0.1');
    const p = u.pathname;
    if (p === '/' || p === '/index.html') return send(res, 200, MIME['.html'], fs.readFileSync(path.join(__dirname, 'index.html')));
    if (p === '/app.js') return send(res, 200, MIME['.js'], fs.readFileSync(path.join(__dirname, 'app.js')));
    if (p === '/style.css') return send(res, 200, MIME['.css'], fs.readFileSync(path.join(__dirname, 'style.css')));
    if (p === '/api/meta') {
      const m = Object.assign({}, META); delete m._heights;
      return send(res, 200, 'application/json', JSON.stringify(m));
    }
    if (p === '/api/heights.bin') {
      const g = META._heights;
      return send(res, 200, 'application/octet-stream', Buffer.from(g.buffer, g.byteOffset, g.byteLength));
    }
    if (p === '/api/overlays.png') return send(res, 200, MIME['.png'], OVERLAYS);
    if (p === '/api/edits' && req.method === 'GET') return send(res, 200, 'application/json', JSON.stringify(readEdits()));
    if (p === '/api/edits' && req.method === 'POST') {
      try {
        const body = await readBody(req);
        const r = writeEdits(body);
        console.log(`FullMapEditor: saved edits (${r.bytes} bytes, objects=${r.objects} roads=${r.roads} textures=${r.textures} patches=${r.heightPatches}${r.mirrored ? ', mirrored to build' : ''})`);
        return send(res, 200, 'application/json', JSON.stringify({ ok: true, result: r }));
      } catch (e) {
        return send(res, 400, 'application/json', JSON.stringify({ ok: false, error: e.message }));
      }
    }
    if (p === '/tex') {
      const id = u.searchParams.get('p') || '';
      if (!/^Textures\/[A-Za-z0-9_\-./ ]+$/.test(id) || id.includes('..')) return send(res, 404, 'text/plain', 'no');
      const base = path.join(RES, 'Textures');
      let file = path.join(RES, id);
      if (!fs.existsSync(file)) {
        let found = null;
        for (const ext of ['.png', '.jpg', '.jpeg', '.PNG', '.JPG']) if (fs.existsSync(file + ext)) { found = file + ext; break; }
        if (!found) return send(res, 404, 'text/plain', 'not found');
        file = found;
      }
      if (!path.resolve(file).startsWith(path.resolve(base))) return send(res, 403, 'text/plain', 'no');
      return send(res, 200, MIME[path.extname(file).toLowerCase()] || 'application/octet-stream', fs.readFileSync(file));
    }
    send(res, 404, 'text/plain', 'not found');
  } catch (e) {
    console.error('FullMapEditor server error: ' + (e && e.stack || e));
    try { send(res, 500, 'text/plain', 'server error: ' + (e && e.message)); } catch (_) { /* ignore */ }
  }
});

server.on('error', (e) => {
  if (e && e.code === 'EADDRINUSE') {
    console.log(`FullMapEditor: port ${PORT} already in use - opening existing editor window.`);
    if (!process.env.NO_OPEN) cp.spawn('cmd', ['/c', 'start', '""', `http://127.0.0.1:${PORT}/`], { detached: true, stdio: 'ignore' }).unref();
    setTimeout(() => process.exit(0), 800);
  } else {
    console.error(e); process.exit(1);
  }
});

server.listen(PORT, '127.0.0.1', () => {
  console.log(`FullMapEditor ready: http://127.0.0.1:${PORT}/`);
  console.log(`  edits file : ${EDITS}`);
  if (!process.env.NO_OPEN)
    cp.spawn('cmd', ['/c', 'start', '""', `http://127.0.0.1:${PORT}/`], { detached: true, stdio: 'ignore' }).unref();
});
