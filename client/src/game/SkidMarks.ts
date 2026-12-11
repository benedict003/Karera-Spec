/**
 * Persistent skid marks: dark quad segments laid at the contact patch of
 * locked or slipping wheels, pooled in one InstancedMesh (one draw call).
 * Segments are laid between successive wheel positions, so they follow the
 * car's actual path — including drift angles — and bend with the curved
 * world like every other prop. The pool is a ring buffer: oldest marks are
 * overwritten once capacity is reached.
 */

import * as THREE from 'three';
import type { Stage } from './Stage.js';

export class SkidMarks {
  readonly object: THREE.InstancedMesh;
  private readonly capacity: number;
  private cursor = 0;
  private filled = 0;
  private readonly matrix = new THREE.Matrix4();
  private readonly quat = new THREE.Quaternion();
  private readonly euler = new THREE.Euler(0, 0, 0, 'YXZ');
  private readonly pos = new THREE.Vector3();
  private readonly scale = new THREE.Vector3();

  constructor(stage: Stage, capacity = 1600) {
    this.capacity = capacity;
    const geo = new THREE.PlaneGeometry(0.3, 1);
    geo.rotateX(-Math.PI / 2);
    const mat = stage.bendMaterial(
      new THREE.MeshBasicMaterial({
        color: 0x16110d,
        transparent: true,
        opacity: 0.55,
        depthWrite: false,
        polygonOffset: true,
        polygonOffsetFactor: -2,
        polygonOffsetUnits: -2,
      }),
    );
    this.object = new THREE.InstancedMesh(geo, mat, capacity);
    this.object.frustumCulled = false;
    this.object.count = 0;
    this.object.renderOrder = 2;
    this.object.instanceMatrix.setUsage(THREE.DynamicDrawUsage);
    stage.bendMesh(this.object);
  }

  /** Lays one segment from `from` to `to` (wheel contact points, world space). */
  addSegment(from: THREE.Vector3, to: THREE.Vector3): void {
    const dx = to.x - from.x;
    const dz = to.z - from.z;
    const len = Math.hypot(dx, dz);
    if (len < 1e-4) return;
    this.euler.set(0, Math.atan2(dx, dz), 0);
    this.quat.setFromEuler(this.euler);
    this.pos.set((from.x + to.x) / 2, Math.max(from.y, to.y) + 0.03, (from.z + to.z) / 2);
    this.scale.set(1, 1, len);
    this.matrix.compose(this.pos, this.quat, this.scale);
    this.object.setMatrixAt(this.cursor, this.matrix);
    this.cursor = (this.cursor + 1) % this.capacity;
    this.filled = Math.min(this.capacity, this.filled + 1);
    this.object.count = this.filled;
    this.object.instanceMatrix.needsUpdate = true;
  }

  clear(): void {
    this.cursor = 0;
    this.filled = 0;
    this.object.count = 0;
  }

  dispose(): void {
    this.object.geometry.dispose();
    (this.object.material as THREE.Material).dispose();
  }
}
