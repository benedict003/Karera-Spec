/**
 * Blender-built cars (the Trueno AE86 and the FL5 Civic Type R).
 *
 * Each registered model comes from `examples/cars/<id>/<id>.glb`, built by
 * `blender/<name>.py` and copied into `client/public/models`. Models are
 * loaded once at startup, then cloned for the hub and the grid, so the menu
 * and the race are the same car. Cars without a registered GLB fall back to
 * the procedural clay car.
 *
 * Clones share geometry and materials with the cached scene. That keeps
 * several GLB cars on the grid cheap, and means `dispose()` must not free
 * anything: the cache still owns it.
 */

import * as THREE from 'three';
import { GLTFLoader } from 'three/examples/jsm/loaders/GLTFLoader.js';
import type { CarId } from '@clay/shared';
import type { CarRig } from './CarMesh.js';
import type { Stage } from './Stage.js';

/** Cars with a Blender GLB in client/public/models, by catalogue id. */
const MODEL_FILES: Partial<Record<CarId, string>> = {
  trueno: 'trueno.glb',
  civic: 'civic.glb',
};

/** Materials already patched for the curved world, so a clone cannot double it. */
const bent = new WeakSet<THREE.Material>();

export async function loadCarModels(): Promise<Map<CarId, THREE.Object3D>> {
  const models = new Map<CarId, THREE.Object3D>();
  await Promise.all(
    Object.entries(MODEL_FILES).map(async ([id, file]) => {
      try {
        const gltf = await new GLTFLoader().loadAsync(`${import.meta.env.BASE_URL}models/${file}`);
        gltf.scene.updateMatrixWorld(true);
        models.set(id as CarId, gltf.scene);
      } catch (err) {
        console.warn(`[car-model] ${file} unavailable, falling back to the clay car:`, (err as Error).message);
      }
    }),
  );
  return models;
}

/**
 * Wraps a cached GLB car in the interface the race expects: a root the pose
 * goes on, a body group the bob and roll go on, and wheels that spin/steer.
 * Wheel radius is measured from the first wheel mesh (0.30 m Trueno,
 * 0.321 m Civic) so spin rates match each car's rubber.
 */
export function createGlbRig(source: THREE.Object3D, stage?: Stage): CarRig {
  const root = new THREE.Group();
  const model = source.clone(true);
  // Blender +Y is forward; glTF turns that into -Z, and the game drives +Z.
  model.rotation.y = Math.PI;
  root.add(model);

  const wheels: THREE.Object3D[] = [];
  const frontWheels: THREE.Object3D[] = [];
  for (const child of [...model.children]) {
    if (!/wheel/i.test(child.name)) continue;
    wheels.push(child);
    // Node names are <Car>_Wheel_FL_1 etc.; FL/FR are the steered pair.
    if (/_F[LR]_/i.test(child.name)) frontWheels.push(child);
    child.rotation.order = 'YXZ';
  }

  let wheelRadius = 0.3;
  if (wheels[0]) {
    const box = new THREE.Box3().setFromObject(wheels[0]);
    const size = new THREE.Vector3();
    box.getSize(size);
    wheelRadius = Math.max(size.y, size.z) / 2 || 0.3;
  }

  // Everything that is not a wheel bobs and rolls with the body; wheels stay on
  // the ground and only spin.
  const body = new THREE.Group();
  for (const child of [...model.children]) {
    if (wheels.includes(child)) continue;
    body.add(child);
  }
  model.add(body);

  model.traverse((node) => {
    if (!(node instanceof THREE.Mesh)) return;
    node.castShadow = true;
    node.receiveShadow = true;
    if (!stage) return;
    stage.bendMesh(node);
    const materials = Array.isArray(node.material) ? node.material : [node.material];
    for (const material of materials) {
      if (bent.has(material)) continue;
      stage.bendMaterial(material);
      bent.add(material);
    }
  });

  return {
    root,
    body,
    // Body sits under the pi-yawed model: pitch/roll signs invert (see CarRig).
    flipBodyPitchRoll: true,
    wheelRadius,
    setWheelAngle(angle: number, rearAngle?: number) {
      for (const wheel of frontWheels) wheel.rotation.x = angle;
      for (const wheel of wheels) {
        if (!frontWheels.includes(wheel)) wheel.rotation.x = rearAngle ?? angle;
      }
    },
    setSteerAngle(angle: number) {
      for (const wheel of frontWheels) wheel.rotation.y = angle;
    },
    dispose() {
      // Geometry and materials belong to the cache; the scene drops the clone.
    },
  };
}
