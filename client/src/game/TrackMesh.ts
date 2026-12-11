/**
 * Builds the whole circuit as a handful of merged meshes plus instanced props.
 *
 * The road is a ribbon built straight from the profile, so its shape is the
 * spline's shape: no vertex-shader bending is involved in where the road goes.
 * Kerbs, aprons and props follow the same frame, which is why they always line
 * up with the surface.
 */

import * as THREE from 'three';
import { frameAt, type TrackProfile } from '@clay/shared';
import { clayMaterial, srgb, type ClayTextures } from './ClayTextures.js';
import type { Stage } from './Stage.js';

const STEP = 2.2;

/** Keeps only the quads whose track distance falls inside [from, to). */
function trimGeometryToDistance(geo: THREE.BufferGeometry, from: number, to: number): void {
  const index = geo.getIndex();
  if (!index) return;
  const kept: number[] = [];
  for (let i = 0; i < index.count; i += 6) {
    const quad = Math.floor(i / 6);
    const s = quad * STEP;
    if (s < from || s >= to) continue;
    for (let k = 0; k < 6; k++) kept.push(index.getX(i + k));
  }
  geo.setIndex(kept);
}

function mulberry32(seed: number): () => number {
  let a = seed >>> 0;
  return () => {
    a = (a + 0x6d2b79f5) >>> 0;
    let t = a;
    t = Math.imul(t ^ (t >>> 15), t | 1);
    t ^= t + Math.imul(t ^ (t >>> 7), t | 61);
    return ((t ^ (t >>> 14)) >>> 0) / 4294967296;
  };
}

interface RibbonOptions {
  /** Inner and outer offset in lane units. */
  from: number;
  to: number;
  yOffset: number;
  /** Colour pairs alternating along the strip, or a single colour. */
  colorA: [number, number, number];
  colorB?: [number, number, number];
  /** Metres per colour change. 0 means no stripe. */
  stripe?: number;
  /** UV metres per tile. */
  uvScale: number;
  /** Drop the outer edge by this much, to give the ground thickness. */
  outerDrop?: number;
}

function buildRibbon(profile: TrackProfile, o: RibbonOptions): THREE.BufferGeometry {
  const count = Math.ceil(profile.length / STEP);
  const positions: number[] = [];
  const normals: number[] = [];
  const uvs: number[] = [];
  const colors: number[] = [];
  const indices: number[] = [];

  // Sample exactly `count` pairs. Sampling one extra closes the loop with a
  // sliver that runs from the end of the track back to the start line, which
  // shows up as a huge triangle lying across the world.
  for (let i = 0; i < count; i++) {
    const s = i * STEP;
    const f = frameAt(profile, s);
    const hw = f.halfWidth;
    const inner = o.from * hw;
    const outer = o.to * hw;
    const drop = o.outerDrop ?? 0;
    const yOuter = f.y + o.yOffset - drop;

    positions.push(f.x + f.rx * inner, f.y + o.yOffset, f.z + f.rz * inner);
    positions.push(f.x + f.rx * outer, yOuter, f.z + f.rz * outer);
    normals.push(0, 1, 0, 0, 1, 0);

    // UVs follow real metres, not a 0..1 stretch. Without this the apron
    // smears one texture tile across 150 m and reads as flat colour.
    const v = s / o.uvScale;
    uvs.push(inner / o.uvScale, v, outer / o.uvScale, v);

    let c = o.colorA;
    if (o.colorB && o.stripe) {
      c = Math.floor(s / o.stripe) % 2 === 0 ? o.colorA : o.colorB;
    }
    colors.push(c[0], c[1], c[2], c[0], c[1], c[2]);
  }

  for (let i = 0; i < count; i++) {
    const next = (i + 1) % count;
    const a = i * 2;
    const b = a + 1;
    const c = next * 2;
    const d = c + 1;
    // Winding keeps the face pointing up for the from < to ordering.
    const flip = o.from < o.to;
    if (flip) {
      indices.push(a, c, b, b, c, d);
    } else {
      indices.push(a, b, c, b, d, c);
    }
  }

  const geo = new THREE.BufferGeometry();
  geo.setAttribute('position', new THREE.Float32BufferAttribute(positions, 3));
  geo.setAttribute('normal', new THREE.Float32BufferAttribute(normals, 3));
  geo.setAttribute('uv', new THREE.Float32BufferAttribute(uvs, 2));
  geo.setAttribute('color', new THREE.Float32BufferAttribute(colors, 3));
  geo.setIndex(indices);
  geo.computeBoundingSphere();
  return geo;
}

/**
 * Instanced props get their tint from instanceColor, but the shared material
 * declares vertex colours, so the geometry still needs a colour attribute.
 * Without it the attribute defaults to zero and every prop renders black.
 */
function whiteVertexColors(geo: THREE.BufferGeometry): THREE.BufferGeometry {
  const n = geo.getAttribute('position')!.count;
  const arr = new Float32Array(n * 3).fill(1);
  geo.setAttribute('color', new THREE.BufferAttribute(arr, 3));
  return geo;
}

/** Rounded, chunky prop shapes. No sharp edges anywhere in the world. */
function roundedBox(w: number, h: number, d: number, r: number, seg = 3): THREE.BufferGeometry {
  const geo = new THREE.BoxGeometry(w, h, d, seg, seg, seg);
  const pos = geo.getAttribute('position') as THREE.BufferAttribute;
  const ix = Math.max(0, w / 2 - r);
  const iy = Math.max(0, h / 2 - r);
  const iz = Math.max(0, d / 2 - r);
  const v = new THREE.Vector3();
  const inner = new THREE.Vector3();
  for (let i = 0; i < pos.count; i++) {
    v.fromBufferAttribute(pos, i);
    inner.set(
      THREE.MathUtils.clamp(v.x, -ix, ix),
      THREE.MathUtils.clamp(v.y, -iy, iy),
      THREE.MathUtils.clamp(v.z, -iz, iz),
    );
    const dir = v.clone().sub(inner);
    const len = dir.length();
    if (len > 1e-5) dir.multiplyScalar(r / len);
    pos.setXYZ(i, inner.x + dir.x, inner.y + dir.y, inner.z + dir.z);
  }
  geo.computeVertexNormals();
  return geo;
}

export interface TrackScene {
  group: THREE.Group;
  /** Total triangles, for the budget overlay. */
  triangles: number;
}

export function buildTrack(
  stage: Stage,
  profile: TrackProfile,
  tex: ClayTextures,
): TrackScene {
  const group = new THREE.Group();
  // Convert the palette to linear once; every buffer below reuses it.
  const pal = {
    sky: srgb(profile.def.palette.sky),
    fog: srgb(profile.def.palette.fog),
    ground: srgb(profile.def.palette.ground),
    road: srgb(profile.def.palette.road),
    kerbA: srgb(profile.def.palette.kerbA),
    kerbB: srgb(profile.def.palette.kerbB),
    accent: srgb(profile.def.palette.accent),
  };
  const density = stage.quality.propDensity;

  const roadMat = stage.bendMaterial(clayMaterial(tex, { scale: 1, roughness: 0.96 }));
  roadMat.normalScale.set(1.15, 1.15);
  const kerbMat = stage.bendMaterial(clayMaterial(tex, { scale: 1.4, roughness: 0.9 }));
  const groundMat = stage.bendMaterial(clayMaterial(tex, { scale: 1, roughness: 0.98 }));
  groundMat.normalScale.set(1.25, 1.25);
  const propMat = stage.bendMaterial(clayMaterial(tex, { scale: 1.1, roughness: 0.95 }));
  const foliageMat = stage.bendMaterial(clayMaterial(tex, { scale: 1.8, roughness: 0.9 }));

  // Road surface.
  const road = new THREE.Mesh(
    buildRibbon(profile, {
      from: -1,
      to: 1,
      yOffset: 0.02,
      colorA: pal.road,
      uvScale: 4,
    }),
    roadMat,
  );
  stage.bendMesh(road);
  group.add(road);

  // Kerbs, both sides, striped.
  for (const side of [-1, 1] as const) {
    const kerb = new THREE.Mesh(
      buildRibbon(profile, {
        from: side * 1.0,
        to: side * 1.16,
        yOffset: 0.06,
        colorA: pal.kerbA,
        colorB: pal.kerbB,
        stripe: 4.4,
        uvScale: 2.4,
      }),
      kerbMat,
    );
    stage.bendMesh(kerb);
    group.add(kerb);
  }

  // Ground apron. It reads as the slab the whole circuit was modelled on.
  // Extent is 14 lanes (~90 m, where fog begins): the old 60-lane aprons
  // overlapped across the whole infield of a ~230 m loop, and free-driving
  // off the road put the camera underneath a foreign sheet (black void).
  for (const side of [-1, 1] as const) {
    const apron = new THREE.Mesh(
      buildRibbon(profile, {
        from: side * 1.16,
        to: side * 14,
        yOffset: -0.04,
        colorA: pal.ground,
        colorB: [pal.ground[0] * 0.92, pal.ground[1] * 0.92, pal.ground[2] * 0.92],
        stripe: 34,
        uvScale: 3.2,
        outerDrop: 1.6,
      }),
      groundMat,
    );
    stage.bendMesh(apron);
    apron.receiveShadow = true;
    apron.castShadow = false;
    group.add(apron);
  }

  // Barrier posts on both kerbs.
  const postStep = 11;
  const postCount = Math.floor(profile.length / postStep) * 2;
  const postGeo = whiteVertexColors(roundedBox(0.36, 0.95, 0.36, 0.14, 2));
  const posts = new THREE.InstancedMesh(postGeo, propMat, postCount);
  const postColor = new THREE.Color();
  const sideColors = [pal.kerbA, pal.kerbB] as const;
  let pi = 0;
  const m = new THREE.Matrix4();
  const q = new THREE.Quaternion();
  const e = new THREE.Euler(0, 0, 0, 'YXZ');
  const pos = new THREE.Vector3();
  for (let s = 0; s < profile.length && pi < postCount; s += postStep) {
    const f = frameAt(profile, s);
    for (const side of [-1, 1] as const) {
      if (pi >= postCount) break;
      const off = side * (f.halfWidth + 0.9) * 1.14;
      pos.set(f.x + f.rx * off, f.y + 0.42, f.z + f.rz * off);
      e.set(0, f.heading, 0);
      q.setFromEuler(e);
      m.compose(pos, q, new THREE.Vector3(1, 1, 1));
      posts.setMatrixAt(pi, m);
      postColor.setRGB(...sideColors[pi % 2 === 0 ? 0 : 1]);
      posts.setColorAt(pi, postColor);
      pi++;
    }
  }
  posts.count = pi;
  stage.bendMesh(posts);
  group.add(posts);

  // Trees. Trunks and canopies are separate instanced meshes so each can carry
  // its own tint without a second material.
  const rng = mulberry32(profile.def.propSeed);
  const treeCount = Math.floor(120 * density);
  const trunkGeo = whiteVertexColors(new THREE.CylinderGeometry(0.26, 0.36, 2.6, 7, 1));
  trunkGeo.translate(0, 1.3, 0);
  const canopyGeo = whiteVertexColors(new THREE.IcosahedronGeometry(1.5, 1));
  canopyGeo.scale(1, 0.86, 1);
  canopyGeo.translate(0, 3.4, 0);

  const trunks = new THREE.InstancedMesh(trunkGeo, propMat, treeCount);
  const canopies = new THREE.InstancedMesh(canopyGeo, foliageMat, treeCount);
  const trunkCol = new THREE.Color('#6b4a32').convertSRGBToLinear();
  const leafCol = new THREE.Color();
  const leafBase = new THREE.Color('#6f9c3f').convertSRGBToLinear();
  const scl = new THREE.Vector3();
  for (let i = 0; i < treeCount; i++) {
    const s = rng() * profile.length;
    const f = frameAt(profile, s);
    const side = rng() < 0.5 ? -1 : 1;
    const off = side * (f.halfWidth * 2.6 + rng() * 22);
    pos.set(f.x + f.rx * off, f.y - 0.2, f.z + f.rz * off);
    const sc = 0.7 + rng() * 0.9;
    scl.set(sc, sc * (0.85 + rng() * 0.4), sc);
    e.set(0, rng() * Math.PI * 2, 0);
    q.setFromEuler(e);
    m.compose(pos, q, scl);
    trunks.setMatrixAt(i, m);
    canopies.setMatrixAt(i, m);
    trunks.setColorAt(i, trunkCol);
    leafCol.copy(leafBase).multiplyScalar(0.78 + rng() * 0.45);
    canopies.setColorAt(i, leafCol);
  }
  stage.bendMesh(trunks);
  stage.bendMesh(canopies);
  group.add(trunks, canopies);

  // Rocks, close to the barrier.
  const rockCount = Math.floor(70 * density);
  const rockGeo = whiteVertexColors(new THREE.DodecahedronGeometry(0.8, 0));
  const rocks = new THREE.InstancedMesh(rockGeo, propMat, rockCount);
  const rockCol = new THREE.Color();
  for (let i = 0; i < rockCount; i++) {
    const s = rng() * profile.length;
    const f = frameAt(profile, s);
    const side = rng() < 0.5 ? -1 : 1;
    // Keep boulders out of the chase camera's lane. At 1.5 half-widths one of
    // them can sit exactly where the camera flies and fill the lower screen.
    const off = side * (f.halfWidth * 2.4 + rng() * 9);
    pos.set(f.x + f.rx * off, f.y + rng() * 0.2, f.z + f.rz * off);
    const sc = 0.4 + rng() * 1.1;
    scl.set(sc * 1.3, sc * 0.75, sc);
    e.set(rng(), rng() * Math.PI, rng());
    q.setFromEuler(e);
    m.compose(pos, q, scl);
    rocks.setMatrixAt(i, m);
    rockCol.setRGB(pal.ground[0] * 1.35, pal.ground[1] * 1.28, pal.ground[2] * 1.2);
    rocks.setColorAt(i, rockCol);
  }
  stage.bendMesh(rocks);
  group.add(rocks);

  // Start line, drawn as a short pale ribbon so the grid has something to aim at.
  const startGeo = buildRibbon(profile, {
    from: -1,
    to: 1,
    yOffset: 0.05,
    colorA: [0.94, 0.93, 0.88],
    uvScale: 2,
  });
  trimGeometryToDistance(startGeo, 0, 3.5);
  const start = new THREE.Mesh(startGeo, kerbMat);
  stage.bendMesh(start);
  group.add(start);

  let triangles = 0;
  group.traverse((o) => {
    if (o instanceof THREE.Mesh) {
      const g = o.geometry as THREE.BufferGeometry;
      const idx = g.getIndex();
      const tri = idx ? idx.count / 3 : (g.getAttribute('position')?.count ?? 0) / 3;
      triangles += tri * (o instanceof THREE.InstancedMesh ? o.count : 1);
    }
  });

  return { group, triangles };
}

/**
 * The sky. A gradient shell, no texture and no fog band, so the palm-tree
 * silhouette stays crisp against it.
 */
export function buildSky(top: [number, number, number], bottom: [number, number, number]): THREE.Mesh {
  const geo = new THREE.SphereGeometry(900, 24, 16);
  const mat = new THREE.ShaderMaterial({
    side: THREE.BackSide,
    depthWrite: false,
    fog: false,
    uniforms: {
      cTop: { value: new THREE.Color(...top) },
      cBottom: { value: new THREE.Color(...bottom) },
    },
    vertexShader: /* glsl */ `
      varying float vH;
      void main() {
        vec4 wp = modelMatrix * vec4(position, 1.0);
        vH = normalize(position).y;
        gl_Position = projectionMatrix * viewMatrix * wp;
      }
    `,
    fragmentShader: /* glsl */ `
      uniform vec3 cTop;
      uniform vec3 cBottom;
      varying float vH;
      void main() {
        float t = smoothstep(-0.08, 0.55, vH);
        gl_FragColor = vec4(mix(cBottom, cTop, t), 1.0);
      }
    `,
  });
  const mesh = new THREE.Mesh(geo, mat);
  mesh.frustumCulled = false;
  return mesh;
}

export { roundedBox };
