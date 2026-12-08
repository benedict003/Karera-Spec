/**
 * Chunky clay blobs for exhaust, nitro flame and off-road dust.
 *
 * Particles are opaque and shrink to nothing instead of fading, which suits a
 * stop-motion model: a puff of clay gets smaller, it does not turn transparent.
 * One InstancedMesh for the whole pool, one draw call.
 */

import * as THREE from 'three';
import type { Stage } from './Stage.js';

interface Particle {
  x: number;
  y: number;
  z: number;
  vx: number;
  vy: number;
  vz: number;
  life: number;
  maxLife: number;
  size: number;
  spin: number;
  kind: number;
}

const KIND_COLORS = [
  new THREE.Color('#b3aa9c'), // exhaust
  new THREE.Color('#f2a33c'), // nitro core
  new THREE.Color('#ffd27a'), // nitro tip
  new THREE.Color('#c9a06a'), // dust
];

export class ParticlePool {
  private readonly mesh: THREE.InstancedMesh;
  private readonly particles: Particle[] = [];
  private readonly capacity: number;
  private cursor = 0;
  private readonly matrix = new THREE.Matrix4();
  private readonly quat = new THREE.Quaternion();
  private readonly euler = new THREE.Euler(0, 0, 0, 'XYZ');
  private readonly pos = new THREE.Vector3();
  private readonly scale = new THREE.Vector3();

  constructor(stage: Stage, capacity: number) {
    this.capacity = capacity;
    const geo = new THREE.IcosahedronGeometry(0.5, 0);
    const mat = new THREE.MeshStandardMaterial({
      roughness: 0.95,
      metalness: 0,
      vertexColors: false,
      flatShading: true,
    });
    this.mesh = new THREE.InstancedMesh(geo, mat, capacity);
    this.mesh.frustumCulled = false;
    this.mesh.castShadow = false;
    this.mesh.receiveShadow = false;
    this.mesh.instanceMatrix.setUsage(THREE.DynamicDrawUsage);
    stage.bendMesh(this.mesh);
    this.mesh.castShadow = false;

    for (let i = 0; i < capacity; i++) {
      this.particles.push({
        x: 0,
        y: -999,
        z: 0,
        vx: 0,
        vy: 0,
        vz: 0,
        life: 0,
        maxLife: 1,
        size: 0,
        spin: 0,
        kind: 0,
      });
      this.mesh.setColorAt(i, KIND_COLORS[0]!);
      this.matrix.makeScale(0, 0, 0);
      this.mesh.setMatrixAt(i, this.matrix);
    }
    this.mesh.instanceMatrix.needsUpdate = true;
    if (this.mesh.instanceColor) this.mesh.instanceColor.needsUpdate = true;
  }

  get object(): THREE.InstancedMesh {
    return this.mesh;
  }

  spawn(
    x: number,
    y: number,
    z: number,
    vx: number,
    vy: number,
    vz: number,
    size: number,
    life: number,
    kind: number,
  ): void {
    const index = this.cursor;
    this.cursor = (this.cursor + 1) % this.capacity;
    const p = this.particles[index]!;
    p.x = x;
    p.y = y;
    p.z = z;
    p.vx = vx;
    p.vy = vy;
    p.vz = vz;
    p.life = life;
    p.maxLife = life;
    p.size = size;
    p.spin = Math.random() * Math.PI * 2;
    p.kind = kind;
    this.mesh.setColorAt(index, KIND_COLORS[kind] ?? KIND_COLORS[0]!);
    if (this.mesh.instanceColor) this.mesh.instanceColor.needsUpdate = true;
  }

  update(dt: number, stepped: boolean): void {
    let dirty = false;
    for (let i = 0; i < this.capacity; i++) {
      const p = this.particles[i]!;
      if (p.life <= 0) {
        if (p.size !== 0) {
          p.size = 0;
          this.matrix.makeScale(0, 0, 0);
          this.mesh.setMatrixAt(i, this.matrix);
          dirty = true;
        }
        continue;
      }
      p.life -= dt;
      p.x += p.vx * dt;
      p.y += p.vy * dt;
      p.z += p.vz * dt;
      p.vy += 3.5 * dt;
      p.vx *= 1 - 1.6 * dt;
      p.vz *= 1 - 1.6 * dt;

      const t = Math.max(0, p.life / p.maxLife);
      const s = p.size * Math.pow(t, 0.55);
      if (s <= 0.001) {
        this.matrix.makeScale(0, 0, 0);
      } else {
        p.spin += dt * 2.2;
        this.euler.set(p.spin, p.spin * 0.7, 0);
        this.quat.setFromEuler(this.euler);
        this.pos.set(p.x, p.y, p.z);
        this.scale.set(s, s * 0.85, s);
        this.matrix.compose(this.pos, this.quat, this.scale);
      }
      this.mesh.setMatrixAt(i, this.matrix);
      dirty = true;
    }
    if (dirty || !stepped) this.mesh.instanceMatrix.needsUpdate = true;
  }

  clear(): void {
    for (const p of this.particles) p.life = 0;
    this.update(0, true);
  }

  dispose(): void {
    this.mesh.geometry.dispose();
    (this.mesh.material as THREE.Material).dispose();
  }
}
