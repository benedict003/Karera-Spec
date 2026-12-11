/**
 * Chase camera. Runs at display rate on purpose: the car steps at 12 fps, the
 * road scrolls at 60, and the camera glides. That contrast is what makes the
 * stop-motion read as style rather than as a stutter.
 */

import * as THREE from 'three';

export interface CameraTarget {
  x: number;
  y: number;
  z: number;
  heading: number;
  speed: number;
}

export class CameraRig {
  readonly camera: THREE.PerspectiveCamera;
  private readonly position = new THREE.Vector3();
  private readonly look = new THREE.Vector3();
  private readonly desiredPos = new THREE.Vector3();
  private readonly desiredLook = new THREE.Vector3();
  private shakeAmount = 0;
  private shakePhase = 0;
  private initialised = false;

  constructor(camera: THREE.PerspectiveCamera) {
    this.camera = camera;
  }

  reset(target: CameraTarget): void {
    this.computeDesired(target);
    this.position.copy(this.desiredPos);
    this.look.copy(this.desiredLook);
    this.initialised = true;
    this.apply(0);
  }

  shake(amount: number): void {
    this.shakeAmount = Math.min(1.2, this.shakeAmount + amount);
  }

  private computeDesired(t: CameraTarget): void {
    const fx = Math.sin(t.heading);
    const fz = Math.cos(t.heading);
    // Close and low: the car is the subject, the road is the set.
    const back = 7.1 + t.speed * 0.048;
    const up = 2.55 + t.speed * 0.012;
    this.desiredPos.set(t.x - fx * back, t.y + up, t.z - fz * back);
    this.desiredLook.set(t.x + fx * 9.5, t.y + 1.15, t.z + fz * 9.5);
  }

  update(dt: number, target: CameraTarget): void {
    if (!this.initialised) {
      this.reset(target);
      return;
    }
    this.computeDesired(target);

    // Exponential smoothing: frame-rate independent and never overshoots.
    // When the desired spot swings far (U-turn), chase faster so the camera
    // arcs around the car instead of cutting through it.
    const dist = this.position.distanceTo(this.desiredPos);
    const follow = 1 - Math.exp(-(dist > 6 ? 14 : 7.5) * dt);
    const aim = 1 - Math.exp(-9.5 * dt);
    this.position.lerp(this.desiredPos, follow);
    this.look.lerp(this.desiredLook, aim);

    this.shakeAmount *= Math.exp(-6 * dt);
    this.shakePhase += dt * 44;
    // Never dip under the car's own ground level: over a crest or offroad
    // the smoothed camera can otherwise clip through the apron (black void).
    if (this.position.y < target.y + 0.7) this.position.y = target.y + 0.7;
    this.apply(dt);
  }

  private apply(dt: number): void {
    const s = this.shakeAmount;
    if (s > 0.001) {
      const nx = Math.sin(this.shakePhase * 1.7) * s * 0.28;
      const ny = Math.cos(this.shakePhase * 2.3) * s * 0.22;
      this.camera.position.set(this.position.x + nx, this.position.y + ny, this.position.z);
    } else {
      this.camera.position.copy(this.position);
    }
    void dt;
    this.camera.up.set(0, 1, 0);
    this.camera.lookAt(this.look);
  }
}
