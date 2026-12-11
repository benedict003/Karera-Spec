/**
 * Procedural clay car.
 *
 * Four cars share one recipe and differ in tint and proportions, which keeps the
 * whole field on two materials and two draw calls per car: one merged body and
 * one instanced set of four wheels.
 *
 * This is the shape the game ships with. A Blender export can replace the body
 * geometry later without touching anything else.
 */

import * as THREE from 'three';
import { mergeGeometries } from 'three/examples/jsm/utils/BufferGeometryUtils.js';
import type { CarStats } from '@clay/shared';
import { clayMaterial, type ClayTextures } from './ClayTextures.js';
import { roundedBox } from './TrackMesh.js';
import type { Stage } from './Stage.js';

export interface CarRig {
  root: THREE.Group;
  /** Pitched, rolled and bounced by the stepped animator. */
  body: THREE.Group;
  wheelRadius: number;
  /** Spin all wheels; `rearAngle` optionally spins the rear axle independently (wheelspin). */
  setWheelAngle(angle: number, rearAngle?: number): void;
  /** Yaw the front wheels by this angle (radians). Optional on rigs whose wheels cannot steer. */
  setSteerAngle?(angle: number): void;
  /**
   * True when body pitch/roll must be sign-flipped: the Trueno's body group
   * lives under a model yawed by π, which conjugates Rx/Rz to their
   * negatives — without this, braking lifts its nose instead of diving it.
   */
  flipBodyPitchRoll?: boolean;
  dispose(): void;
}

interface Shape {
  body: { w: number; h: number; d: number; r: number; y: number };
  cabin: { w: number; h: number; d: number; r: number; y: number; z: number };
  wheelR: number;
  wheelW: number;
  track: number;
  wheelbase: number;
}

/**
 * Proportions per car. A long low speedster next to a short tall coupe reads at
 * a glance, which is the only thing that matters at 200 km/h.
 */
const SHAPES: Record<string, Shape> = {
  speedster: {
    body: { w: 1.94, h: 0.56, d: 4.4, r: 0.26, y: 0.62 },
    cabin: { w: 1.5, h: 0.5, d: 1.7, r: 0.22, y: 1.02, z: -0.32 },
    wheelR: 0.42,
    wheelW: 0.32,
    track: 0.84,
    wheelbase: 0.33,
  },
  coupe: {
    body: { w: 1.86, h: 0.66, d: 4.0, r: 0.3, y: 0.68 },
    cabin: { w: 1.54, h: 0.6, d: 1.9, r: 0.26, y: 1.16, z: -0.18 },
    wheelR: 0.4,
    wheelW: 0.3,
    track: 0.82,
    wheelbase: 0.34,
  },
  turbo: {
    body: { w: 2.0, h: 0.5, d: 4.5, r: 0.24, y: 0.58 },
    cabin: { w: 1.44, h: 0.44, d: 1.6, r: 0.2, y: 0.98, z: -0.36 },
    wheelR: 0.44,
    wheelW: 0.34,
    track: 0.86,
    wheelbase: 0.32,
  },
  eco: {
    body: { w: 1.9, h: 0.74, d: 3.9, r: 0.32, y: 0.72 },
    cabin: { w: 1.56, h: 0.66, d: 2.0, r: 0.28, y: 1.24, z: -0.1 },
    wheelR: 0.38,
    wheelW: 0.28,
    track: 0.82,
    wheelbase: 0.35,
  },
  trueno: {
    body: { w: 1.74, h: 0.58, d: 4.16, r: 0.26, y: 0.64 },
    cabin: { w: 1.48, h: 0.52, d: 1.95, r: 0.2, y: 1.08, z: -0.2 },
    wheelR: 0.4,
    wheelW: 0.3,
    track: 0.84,
    wheelbase: 0.33,
  },
  civic: {
    body: { w: 1.84, h: 0.62, d: 4.05, r: 0.28, y: 0.66 },
    cabin: { w: 1.52, h: 0.58, d: 1.85, r: 0.24, y: 1.12, z: -0.28 },
    wheelR: 0.38,
    wheelW: 0.3,
    track: 0.83,
    wheelbase: 0.36,
  },
  silvia: {
    body: { w: 1.82, h: 0.54, d: 4.35, r: 0.24, y: 0.6 },
    cabin: { w: 1.46, h: 0.46, d: 1.65, r: 0.2, y: 0.97, z: -0.35 },
    wheelR: 0.4,
    wheelW: 0.3,
    track: 0.84,
    wheelbase: 0.34,
  },
  wrx: {
    body: { w: 1.86, h: 0.66, d: 4.35, r: 0.26, y: 0.68 },
    cabin: { w: 1.52, h: 0.56, d: 1.8, r: 0.22, y: 1.13, z: -0.22 },
    wheelR: 0.41,
    wheelW: 0.32,
    track: 0.83,
    wheelbase: 0.34,
  },
  m3: {
    body: { w: 1.84, h: 0.64, d: 4.3, r: 0.24, y: 0.67 },
    cabin: { w: 1.5, h: 0.54, d: 1.75, r: 0.2, y: 1.1, z: -0.24 },
    wheelR: 0.4,
    wheelW: 0.32,
    track: 0.84,
    wheelbase: 0.34,
  },
  mustang: {
    body: { w: 1.96, h: 0.58, d: 4.7, r: 0.26, y: 0.62 },
    cabin: { w: 1.48, h: 0.48, d: 1.55, r: 0.22, y: 1.0, z: -0.42 },
    wheelR: 0.44,
    wheelW: 0.34,
    track: 0.86,
    wheelbase: 0.31,
  },
  rx7: {
    body: { w: 1.78, h: 0.52, d: 4.3, r: 0.3, y: 0.58 },
    cabin: { w: 1.44, h: 0.42, d: 1.7, r: 0.24, y: 0.93, z: -0.38 },
    wheelR: 0.39,
    wheelW: 0.3,
    track: 0.85,
    wheelbase: 0.33,
  },
  supra: {
    body: { w: 1.84, h: 0.54, d: 4.5, r: 0.26, y: 0.6 },
    cabin: { w: 1.46, h: 0.44, d: 1.6, r: 0.22, y: 0.96, z: -0.4 },
    wheelR: 0.42,
    wheelW: 0.32,
    track: 0.85,
    wheelbase: 0.32,
  },
  quattro: {
    body: { w: 1.9, h: 0.68, d: 4.25, r: 0.22, y: 0.7 },
    cabin: { w: 1.54, h: 0.58, d: 1.8, r: 0.2, y: 1.16, z: -0.2 },
    wheelR: 0.41,
    wheelW: 0.33,
    track: 0.85,
    wheelbase: 0.34,
  },
  porsche: {
    body: { w: 1.86, h: 0.56, d: 4.45, r: 0.3, y: 0.62 },
    cabin: { w: 1.42, h: 0.5, d: 1.5, r: 0.24, y: 1.02, z: -0.5 },
    wheelR: 0.42,
    wheelW: 0.34,
    track: 0.86,
    wheelbase: 0.3,
  },
  gtr: {
    body: { w: 1.98, h: 0.6, d: 4.65, r: 0.26, y: 0.64 },
    cabin: { w: 1.5, h: 0.5, d: 1.65, r: 0.22, y: 1.02, z: -0.35 },
    wheelR: 0.44,
    wheelW: 0.34,
    track: 0.87,
    wheelbase: 0.32,
  },
};

function painted(
  geo: THREE.BufferGeometry,
  color: THREE.Color,
): THREE.BufferGeometry {
  const n = geo.getAttribute('position')!.count;
  const arr = new Float32Array(n * 3);
  for (let i = 0; i < n; i++) {
    arr[i * 3 + 0] = color.r;
    arr[i * 3 + 1] = color.g;
    arr[i * 3 + 2] = color.b;
  }
  geo.setAttribute('color', new THREE.BufferAttribute(arr, 3));
  // Merging needs identical attribute sets, so drop anything spare.
  if (!geo.getAttribute('uv')) {
    geo.setAttribute('uv', new THREE.BufferAttribute(new Float32Array(n * 2), 2));
  }
  return geo;
}

export function createCarMesh(stage: Stage, tex: ClayTextures, stats: CarStats): CarRig {
  const shape = SHAPES[stats.id] ?? SHAPES.coupe!;
  const bodyColor = new THREE.Color(stats.bodyColor);
  const accent = new THREE.Color(stats.accentColor);
  const dark = bodyColor.clone().multiplyScalar(0.45);

  const material = stage.bendMaterial(clayMaterial(tex, { scale: 0.55, roughness: 0.92 }));
  const wheelMaterial = stage.bendMaterial(clayMaterial(tex, { scale: 1.6, roughness: 0.98 }));

  const root = new THREE.Group();
  const bodyGroup = new THREE.Group();
  root.add(bodyGroup);

  const put = (geo: THREE.BufferGeometry, x: number, y: number, z: number) => {
    geo.translate(x, y, z);
    return geo;
  };

  const parts: THREE.BufferGeometry[] = [];
  const b = shape.body;
  parts.push(put(painted(roundedBox(b.w, b.h, b.d, b.r, 3), bodyColor), 0, b.y, 0));

  const c = shape.cabin;
  parts.push(
    put(painted(roundedBox(c.w, c.h, c.d, c.r, 3), bodyColor.clone().multiplyScalar(0.62)), 0, c.y, c.z),
  );

  // Glass. Two dark slabs read as a windscreen and a rear window and stop the
  // cabin merging into the body as one red lump.
  const glass = new THREE.Color('#2b2a33').convertSRGBToLinear();
  for (const sz of [-1, 1]) {
    parts.push(
      put(
        painted(roundedBox(c.w * 0.86, c.h * 0.5, 0.08, 0.035, 2), glass),
        0,
        c.y + c.h * 0.12,
        c.z + sz * (c.d * 0.5 - 0.02),
      ),
    );
  }

  // Nose lip, so the front reads as a soft wedge instead of a brick.
  parts.push(
    put(
      painted(roundedBox(b.w * 0.86, 0.2, 0.7, 0.09, 2), accent),
      0,
      b.y - b.h * 0.42,
      b.d * 0.48,
    ),
  );

  // Rear wing and its uprights, except on the hatchback, which wears a lip.
  if (stats.id !== 'trueno') {
    const wingY = b.y + b.h * 0.55 + 0.28;
    parts.push(put(painted(roundedBox(b.w * 0.92, 0.1, 0.36, 0.045, 2), dark), 0, wingY, -b.d * 0.46));
    for (const sx of [-1, 1]) {
      parts.push(put(painted(roundedBox(0.09, 0.3, 0.12, 0.035, 1), dark), sx * b.w * 0.35, wingY - 0.14, -b.d * 0.46));
    }
  }

  // Headlights.
  for (const sx of [-1, 1]) {
    parts.push(
      put(painted(new THREE.IcosahedronGeometry(0.15, 1), accent.clone().multiplyScalar(1.3)), sx * b.w * 0.3, b.y + 0.1, b.d * 0.49),
    );
  }

  // The Trueno wears the panda: black belt, black bonnet, pop-up lights and a
  // hatch lip instead of the big wing every other car gets.
  if (stats.id === 'trueno') {
    const panda = new THREE.Color('#1b1b1f').convertSRGBToLinear();
    parts.push(
      put(painted(roundedBox(b.w * 1.005, 0.13, b.d * 0.94, 0.04, 2), panda), 0, b.y - b.h * 0.3, 0),
    );
    parts.push(
      put(
        painted(roundedBox(b.w * 0.74, 0.022, b.d * 0.3, 0.012, 1), panda),
        0,
        b.y + b.h * 0.5 + 0.004,
        b.d * 0.2,
      ),
    );
    for (const sx of [-1, 1]) {
      parts.push(
        put(
          painted(roundedBox(0.3, 0.09, 0.18, 0.02, 1), panda),
          sx * b.w * 0.29,
          b.y + b.h * 0.5 + 0.045,
          b.d * 0.35,
        ),
      );
    }
    parts.push(
      put(
        painted(roundedBox(b.w * 0.78, 0.05, 0.22, 0.02, 1), panda),
        0,
        b.y + b.h * 0.5 + 0.06,
        -b.d * 0.42,
      ),
    );
  }

  // Box geometry is indexed, the icosahedron headlights are not. Merge wants
  // one or the other, so flatten everything first.
  const flat = parts.map((g) => g.toNonIndexed());
  const bodyGeo = mergeGeometries(flat, false);
  if (!bodyGeo) throw new Error('car body merge failed');
  bodyGeo.computeVertexNormals();
  const bodyMesh = new THREE.Mesh(bodyGeo, material);
  stage.bendMesh(bodyMesh);
  bodyGroup.add(bodyMesh);
  for (const g of parts) g.dispose();
  for (const g of flat) g.dispose();

  // Wheels: one merged geometry, four instances, so the set spins in one call.
  const tyre = new THREE.CylinderGeometry(shape.wheelR, shape.wheelR, shape.wheelW, 12, 2);
  tyre.rotateZ(Math.PI / 2);
  const hub = new THREE.CylinderGeometry(
    shape.wheelR * 0.52,
    shape.wheelR * 0.52,
    shape.wheelW * 1.06,
    10,
    1,
  );
  hub.rotateZ(Math.PI / 2);
  const wheelGeo = mergeGeometries(
    [
      painted(tyre, new THREE.Color('#2a2422')).toNonIndexed(),
      painted(hub, accent).toNonIndexed(),
    ],
    false,
  );
  tyre.dispose();
  hub.dispose();
  if (!wheelGeo) throw new Error('wheel merge failed');
  wheelGeo.computeVertexNormals();

  const wheels = new THREE.InstancedMesh(wheelGeo, wheelMaterial, 4);
  wheels.castShadow = true;
  wheels.receiveShadow = true;
  wheels.customDepthMaterial = (bodyMesh.customDepthMaterial ?? undefined) as
    | THREE.MeshDepthMaterial
    | undefined;
  wheels.frustumCulled = false;
  root.add(wheels);

  const offsets: Array<[number, number]> = [
    [-shape.track, shape.wheelbase],
    [shape.track, shape.wheelbase],
    [-shape.track, -shape.wheelbase],
    [shape.track, -shape.wheelbase],
  ];

  const matrix = new THREE.Matrix4();
  const q = new THREE.Quaternion();
  // YXZ: steer yaw first, then spin about the steered axle.
  const euler = new THREE.Euler(0, 0, 0, 'YXZ');
  const pos = new THREE.Vector3();
  const one = new THREE.Vector3(1, 1, 1);
  let curAngle = 0;
  let curRearAngle = 0;
  let curSteer = 0;

  const applyWheels = (angle: number, steer: number, rearAngle: number) => {
    for (let i = 0; i < 4; i++) {
      // Instances 0 and 1 are the front pair (see offsets above).
      euler.set(i < 2 ? angle : rearAngle, i < 2 ? steer : 0, 0);
      q.setFromEuler(euler);
      const [x, zFraction] = offsets[i]!;
      // Wheelbase is expressed as a fraction of body length.
      pos.set(x, shape.wheelR, zFraction * shape.body.d);
      matrix.compose(pos, q, one);
      wheels.setMatrixAt(i, matrix);
    }
    wheels.instanceMatrix.needsUpdate = true;
  };
  applyWheels(0, 0, 0);

  return {
    root,
    body: bodyGroup,
    wheelRadius: shape.wheelR,
    setWheelAngle(angle: number, rearAngle?: number) {
      curAngle = angle;
      curRearAngle = rearAngle ?? angle;
      applyWheels(angle, curSteer, curRearAngle);
    },
    setSteerAngle(angle: number) {
      curSteer = angle;
      applyWheels(curAngle, angle, curRearAngle);
    },
    dispose() {
      bodyGeo.dispose();
      wheelGeo.dispose();
      material.dispose();
      wheelMaterial.dispose();
    },
  };
}
