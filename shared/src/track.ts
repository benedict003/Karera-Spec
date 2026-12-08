/**
 * Track geometry.
 *
 * A track is authored as a closed set of control points. At load we build a
 * centripetal Catmull-Rom spline through them, resample it at 1 m spacing and
 * store the result in typed arrays keyed by distance along the track.
 *
 * Everything in the game reads position from this profile: the road mesh, the
 * barriers, the prop scatter, the AI, the camera and the minimap. Cars never
 * carry a world position of their own, only `s` (distance) and `laneX`.
 */

export type Theme = 'canyon' | 'coast' | 'peaks' | 'city';

export interface TrackPoint {
  x: number;
  z: number;
  /** Metres. Gentle is 0..5, a blind crest is 8..14. */
  elevation: number;
  /** Multiplier on the track's halfWidth at this control point. */
  widthScale: number;
}

export interface PitLane {
  /** Track distance where the pit lane opens. */
  start: number;
  /** Track distance where the pit lane rejoins the road. */
  end: number;
  /** -1 is the left kerb, +1 is the right kerb. */
  side: -1 | 1;
  /** m/s. Above this the car is not refuelling. */
  speedLimit: number;
  /**
   * Metres of taper before `start` where the car may already run wide onto the
   * lane without being treated as off the road. Real circuits have this; without
   * it a car that commits early is punished for the whole approach.
   */
  entryRamp: number;
}

export interface TrackPalette {
  sky: [number, number, number];
  fog: [number, number, number];
  ground: [number, number, number];
  road: [number, number, number];
  kerbA: [number, number, number];
  kerbB: [number, number, number];
  accent: [number, number, number];
}

export interface TrackDef {
  id: string;
  name: string;
  theme: Theme;
  laps: number;
  /** Metres from the centreline to the kerb. */
  halfWidth: number;
  points: TrackPoint[];
  pits: PitLane[];
  palette: TrackPalette;
  propSeed: number;
  /** Bumped into a music seed so each track loops at a different pitch. */
  musicKey: number;
  difficulty: 1 | 2 | 3;
  /** Racing line hint for the AI, 0 = hug the kerbs, 1 = stay centred. */
  aiLine: number;
}

/** A point and orientation on the track. */
export interface Frame {
  x: number;
  y: number;
  z: number;
  /** Unit forward vector in the XZ plane. */
  fx: number;
  fz: number;
  /** Unit right vector in the XZ plane. */
  rx: number;
  rz: number;
  /** Radians, atan2(fx, fz). */
  heading: number;
  /** Signed 1/m. Positive bends toward +X (the driver's right). */
  curvature: number;
  halfWidth: number;
  widthScale: number;
}

export interface TrackProfile {
  def: TrackDef;
  /** Total loop length in metres. */
  length: number;
  /** Number of 1 m samples. */
  count: number;
  ds: number;
  x: Float32Array;
  y: Float32Array;
  z: Float32Array;
  heading: Float32Array;
  curvature: Float32Array;
  halfWidth: Float32Array;
  widthScale: Float32Array;
  /** Precomputed bounding box, used to size the ground plane and minimap. */
  minX: number;
  maxX: number;
  minZ: number;
  maxZ: number;
  maxY: number;
  minY: number;
}

interface V3 {
  x: number;
  y: number;
  z: number;
}

const EPS = 1e-6;

function dist(a: V3, b: V3): number {
  const dx = a.x - b.x;
  const dy = a.y - b.y;
  const dz = a.z - b.z;
  return Math.sqrt(dx * dx + dy * dy + dz * dz);
}

function lerpV(a: V3, b: V3, t: number): V3 {
  return {
    x: a.x + (b.x - a.x) * t,
    y: a.y + (b.y - a.y) * t,
    z: a.z + (b.z - a.z) * t,
  };
}

/**
 * Centripetal Catmull-Rom (alpha = 0.5). Centripetal parameterisation is what
 * keeps a track with unevenly spaced points free of cusps and self loops.
 */
function catmullRom(p0: V3, p1: V3, p2: V3, p3: V3, t: number): V3 {
  const alpha = 0.5;
  const t0 = 0;
  const t1 = t0 + Math.pow(Math.max(dist(p0, p1), EPS), alpha);
  const t2 = t1 + Math.pow(Math.max(dist(p1, p2), EPS), alpha);
  const t3 = t2 + Math.pow(Math.max(dist(p2, p3), EPS), alpha);
  const tt = t1 + (t2 - t1) * t;

  const a1 = lerpV(p0, p1, (tt - t0) / Math.max(t1 - t0, EPS));
  const a2 = lerpV(p1, p2, (tt - t1) / Math.max(t2 - t1, EPS));
  const a3 = lerpV(p2, p3, (tt - t2) / Math.max(t3 - t2, EPS));

  const b1 = lerpV(a1, a2, (tt - t0) / Math.max(t2 - t0, EPS));
  const b2 = lerpV(a2, a3, (tt - t1) / Math.max(t3 - t1, EPS));

  return lerpV(b1, b2, (tt - t1) / Math.max(t2 - t1, EPS));
}

function wrapAngle(a: number): number {
  while (a > Math.PI) a -= Math.PI * 2;
  while (a < -Math.PI) a += Math.PI * 2;
  return a;
}

export function wrapDistance(s: number, length: number): number {
  if (!Number.isFinite(s)) return 0;
  const m = s % length;
  return m < 0 ? m + length : m;
}

const SAMPLES_PER_SEGMENT = 64;

/**
 * Build the distance-indexed profile. Cost is about 1 ms for a 1.8 km track.
 */
export function buildProfile(def: TrackDef): TrackProfile {
  const pts = def.points;
  if (pts.length < 4) throw new Error(`track ${def.id} needs at least 4 points`);

  const cp: V3[] = pts.map((p) => ({ x: p.x, y: p.elevation, z: p.z }));
  const n = cp.length;

  const dense: V3[] = [];
  const denseWidth: number[] = [];

  for (let i = 0; i < n; i++) {
    const p0 = cp[(i - 1 + n) % n]!;
    const p1 = cp[i]!;
    const p2 = cp[(i + 1) % n]!;
    const p3 = cp[(i + 2) % n]!;
    const w1 = pts[i]!.widthScale;
    const w2 = pts[(i + 1) % n]!.widthScale;
    for (let k = 0; k < SAMPLES_PER_SEGMENT; k++) {
      const t = k / SAMPLES_PER_SEGMENT;
      dense.push(catmullRom(p0, p1, p2, p3, t));
      denseWidth.push(w1 + (w2 - w1) * t);
    }
  }

  const m = dense.length;
  const cum = new Float64Array(m + 1);
  for (let i = 0; i < m; i++) {
    const a = dense[i]!;
    const b = dense[(i + 1) % m]!;
    cum[i + 1] = cum[i]! + dist(a, b);
  }
  const length = cum[m]!;
  const count = Math.max(64, Math.round(length));
  const ds = length / count;

  const x = new Float32Array(count);
  const y = new Float32Array(count);
  const z = new Float32Array(count);
  const widthScale = new Float32Array(count);

  let cursor = 0;
  for (let i = 0; i < count; i++) {
    const target = i * ds;
    while (cursor < m - 1 && cum[cursor + 1]! < target) cursor++;
    const segLen = cum[cursor + 1]! - cum[cursor]!;
    const t = segLen > EPS ? (target - cum[cursor]!) / segLen : 0;
    const a = dense[cursor]!;
    const b = dense[(cursor + 1) % m]!;
    x[i] = a.x + (b.x - a.x) * t;
    y[i] = a.y + (b.y - a.y) * t;
    z[i] = a.z + (b.z - a.z) * t;
    widthScale[i] =
      denseWidth[cursor]! + (denseWidth[(cursor + 1) % m]! - denseWidth[cursor]!) * t;
  }

  const heading = new Float32Array(count);
  const curvature = new Float32Array(count);
  const halfWidth = new Float32Array(count);

  for (let i = 0; i < count; i++) {
    const nxt = (i + 1) % count;
    const dx = x[nxt]! - x[i]!;
    const dz = z[nxt]! - z[i]!;
    heading[i] = Math.atan2(dx, dz);
    halfWidth[i] = def.halfWidth * widthScale[i]!;
  }
  for (let i = 0; i < count; i++) {
    const nxt = (i + 1) % count;
    curvature[i] = wrapAngle(heading[nxt]! - heading[i]!) / ds;
  }

  // A one-pass box blur softens curvature so the AI and the bend shader do not
  // react to single-sample noise at control point joins.
  const smooth = new Float32Array(count);
  const radius = 6;
  for (let i = 0; i < count; i++) {
    let sum = 0;
    for (let k = -radius; k <= radius; k++) sum += curvature[(i + k + count) % count]!;
    smooth[i] = sum / (radius * 2 + 1);
  }

  let minX = Infinity;
  let maxX = -Infinity;
  let minZ = Infinity;
  let maxZ = -Infinity;
  let minY = Infinity;
  let maxY = -Infinity;
  for (let i = 0; i < count; i++) {
    if (x[i]! < minX) minX = x[i]!;
    if (x[i]! > maxX) maxX = x[i]!;
    if (z[i]! < minZ) minZ = z[i]!;
    if (z[i]! > maxZ) maxZ = z[i]!;
    if (y[i]! < minY) minY = y[i]!;
    if (y[i]! > maxY) maxY = y[i]!;
  }

  return {
    def,
    length,
    count,
    ds,
    x,
    y,
    z,
    heading,
    curvature: smooth,
    halfWidth,
    widthScale,
    minX,
    maxX,
    minZ,
    maxZ,
    minY,
    maxY,
  };
}

/** Bilinear lookup, `s` wraps. Cheap enough to call per car per frame. */
export function frameAt(p: TrackProfile, s: number): Frame {
  const u = wrapDistance(s, p.length) / p.ds;
  let i0 = Math.floor(u);
  const f = u - i0;
  i0 = ((i0 % p.count) + p.count) % p.count;
  const i1 = (i0 + 1) % p.count;

  const h0 = p.heading[i0]!;
  const h1 = p.heading[i1]!;
  let dh = wrapAngle(h1 - h0);
  const heading = h0 + dh * f;

  return {
    x: p.x[i0]! + (p.x[i1]! - p.x[i0]!) * f,
    y: p.y[i0]! + (p.y[i1]! - p.y[i0]!) * f,
    z: p.z[i0]! + (p.z[i1]! - p.z[i0]!) * f,
    fx: Math.sin(heading),
    fz: Math.cos(heading),
    rx: Math.cos(heading),
    rz: -Math.sin(heading),
    heading,
    curvature: p.curvature[i0]! + (p.curvature[i1]! - p.curvature[i0]!) * f,
    halfWidth: p.halfWidth[i0]! + (p.halfWidth[i1]! - p.halfWidth[i0]!) * f,
    widthScale: p.widthScale[i0]! + (p.widthScale[i1]! - p.widthScale[i0]!) * f,
  };
}

/** Highest curvature (tightest corner) within `lookAhead` metres ahead of `s`. */
export function tightestAhead(p: TrackProfile, s: number, lookAhead: number): number {
  const steps = Math.min(48, Math.max(1, Math.round(lookAhead / p.ds)));
  let worst = 0;
  for (let k = 1; k <= steps; k++) {
    const f = frameAt(p, s + (k * lookAhead) / steps);
    if (Math.abs(f.curvature) > Math.abs(worst)) worst = f.curvature;
  }
  return worst;
}

export function isInPit(p: TrackProfile, s: number): PitLane | null {
  const u = wrapDistance(s, p.length);
  for (const pit of p.def.pits) {
    const from = wrapDistance(pit.start - pit.entryRamp, p.length);
    const inside =
      from <= pit.end ? u >= from && u <= pit.end : u >= from || u <= pit.end;
    if (inside) return pit;
  }
  return null;
}

/** True only in the stretch where a car actually takes on fuel. */
export function isRefuelZone(p: TrackProfile, s: number): boolean {
  const u = wrapDistance(s, p.length);
  for (const pit of p.def.pits) {
    const inside =
      pit.start <= pit.end ? u >= pit.start && u <= pit.end : u >= pit.start || u <= pit.end;
    if (inside) return true;
  }
  return false;
}

/** Author tracks from polar coordinates so the loop always closes. */
export function polarLoop(
  points: Array<{ a: number; r: number; e: number; w: number }>,
): TrackPoint[] {
  return points.map((p) => {
    const rad = (p.a * Math.PI) / 180;
    return {
      x: Math.cos(rad) * p.r,
      z: Math.sin(rad) * p.r,
      elevation: p.e,
      widthScale: p.w,
    };
  });
}
