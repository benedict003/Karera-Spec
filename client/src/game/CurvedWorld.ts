/**
 * Camera-relative curved world.
 *
 * The track's own curves and hills are real geometry, built from the spline in
 * `shared/track.ts`. This adds the part that makes the world read as a slab of
 * clay on a table: beyond a few metres, geometry is bent away from the camera.
 * Distant road swings toward the next corner and dips below the horizon line.
 *
 * The bend is a world-space displacement so the shadow pass can apply the exact
 * same function and shadows stay attached to their objects.
 */

import * as THREE from 'three';

export interface BendUniforms {
  uBendOrigin: { value: THREE.Vector3 };
  uBendRight: { value: THREE.Vector3 };
  uBendUp: { value: THREE.Vector3 };
  uBendFwd: { value: THREE.Vector3 };
  /** Metres of sideways swing at the far end of the falloff. */
  uBendCurve: { value: number };
  /** Metres of downward dip at the far end of the falloff. */
  uBendDrop: { value: number };
}

export function createBendUniforms(): BendUniforms {
  return {
    uBendOrigin: { value: new THREE.Vector3() },
    uBendRight: { value: new THREE.Vector3(1, 0, 0) },
    uBendUp: { value: new THREE.Vector3(0, 1, 0) },
    uBendFwd: { value: new THREE.Vector3(0, 0, 1) },
    uBendCurve: { value: 0 },
    uBendDrop: { value: 7 },
  };
}

const DECLARATIONS = /* glsl */ `
uniform vec3 uBendOrigin;
uniform vec3 uBendRight;
uniform vec3 uBendUp;
uniform vec3 uBendFwd;
uniform float uBendCurve;
uniform float uBendDrop;

vec3 clayBend(vec3 wp) {
  float d = dot(wp - uBendOrigin, uBendFwd);
  // Nothing moves near the camera, everything moves far away. The square keeps
  // the near field perfectly stable, which is what stops the car looking like
  // it is skating.
  float t = clamp((d - 8.0) * 0.0031, 0.0, 1.6);
  float k = t * t;
  return wp + uBendRight * (uBendCurve * k) + uBendUp * (-uBendDrop * k);
}
`;

const PROJECT = /* glsl */ `
vec4 clayWorld = vec4(transformed, 1.0);
#ifdef USE_BATCHING
  clayWorld = batchingMatrix * clayWorld;
#endif
#ifdef USE_INSTANCING
  clayWorld = instanceMatrix * clayWorld;
#endif
clayWorld.xyz = clayBend((modelMatrix * clayWorld).xyz);
vec4 mvPosition = viewMatrix * clayWorld;
gl_Position = projectionMatrix * mvPosition;
`;

const CACHE_KEY = 'clay-bend-1';

/** Shared by every bent material, including the shadow depth material. */
export function applyClayBend<T extends THREE.Material>(material: T, u: BendUniforms): T {
  material.onBeforeCompile = (shader) => {
    shader.uniforms.uBendOrigin = u.uBendOrigin;
    shader.uniforms.uBendRight = u.uBendRight;
    shader.uniforms.uBendUp = u.uBendUp;
    shader.uniforms.uBendFwd = u.uBendFwd;
    shader.uniforms.uBendCurve = u.uBendCurve;
    shader.uniforms.uBendDrop = u.uBendDrop;
    shader.vertexShader = shader.vertexShader
      .replace('#include <common>', `#include <common>\n${DECLARATIONS}`)
      .replace('#include <project_vertex>', PROJECT);
  };
  material.customProgramCacheKey = () => CACHE_KEY;
  return material;
}

/**
 * A depth material that bends identically. Shadows would drift off their
 * casters without this.
 */
export function bentDepthMaterial(u: BendUniforms): THREE.MeshDepthMaterial {
  return applyClayBend(new THREE.MeshDepthMaterial({ depthPacking: THREE.RGBADepthPacking }), u);
}

export interface BendFrame {
  camera: THREE.Camera;
  /** Track curvature about 60 m ahead, 1/m. */
  curveAhead: number;
  /** Quality multiplier, 0 disables the effect. */
  strength: number;
}

const fwd = new THREE.Vector3();
const right = new THREE.Vector3();
const up = new THREE.Vector3();

export function updateBend(u: BendUniforms, f: BendFrame): void {
  const cam = f.camera;
  cam.getWorldPosition(u.uBendOrigin.value);
  cam.getWorldDirection(fwd);
  fwd.y = 0;
  if (fwd.lengthSq() < 1e-6) fwd.set(0, 0, 1);
  fwd.normalize();
  right.crossVectors(fwd, THREE.Object3D.DEFAULT_UP).normalize();
  up.crossVectors(right, fwd).normalize();

  u.uBendFwd.value.copy(fwd);
  u.uBendRight.value.copy(right);
  u.uBendUp.value.copy(up);

  // Swing into the corner the player is about to meet, capped so a hairpin
  // does not throw the horizon off the screen.
  const curve = THREE.MathUtils.clamp(-f.curveAhead * 900, -7, 7);
  u.uBendCurve.value += (curve * f.strength - u.uBendCurve.value) * 0.08;
  u.uBendDrop.value = 7 * f.strength;
}
