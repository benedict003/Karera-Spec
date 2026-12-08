/**
 * Everything that owns GPU state: the renderer, the scene, the camera and the
 * post pass. Also the one place that knows about quality tiers, so the rest of
 * the game can ask "do I get shadows?" instead of guessing.
 */

import * as THREE from 'three';
import { PostChain } from './PostChain.js';
import {
  applyClayBend,
  bentDepthMaterial,
  createBendUniforms,
  updateBend,
  type BendUniforms,
} from './CurvedWorld.js';

export type QualityTier = 'low' | 'medium' | 'high';

export interface QualityPreset {
  tier: QualityTier;
  renderScale: number;
  shadows: boolean;
  shadowMapSize: number;
  post: boolean;
  blurStrength: number;
  propDensity: number;
  maxParticles: number;
  bendStrength: number;
  anisotropy: number;
}

export const QUALITY: Record<QualityTier, QualityPreset> = {
  low: {
    tier: 'low',
    renderScale: 0.75,
    shadows: false,
    shadowMapSize: 1024,
    post: false,
    blurStrength: 0,
    propDensity: 0.35,
    maxParticles: 48,
    bendStrength: 0.45,
    anisotropy: 1,
  },
  medium: {
    tier: 'medium',
    renderScale: 0.9,
    shadows: true,
    shadowMapSize: 1024,
    post: true,
    blurStrength: 3.4,
    propDensity: 0.7,
    maxParticles: 96,
    bendStrength: 0.8,
    anisotropy: 2,
  },
  high: {
    tier: 'high',
    renderScale: 1,
    shadows: true,
    shadowMapSize: 2048,
    post: true,
    blurStrength: 5.2,
    propDensity: 1,
    maxParticles: 160,
    bendStrength: 1,
    anisotropy: 4,
  },
};

/**
 * Guesses from the hardware strings rather than benchmarking, because a hitch in
 * the first second is worse than a conservative preset. The game also watches
 * frame time and drops a tier if it cannot hold 50 fps.
 */
export function detectQuality(): QualityTier {
  const forced = new URLSearchParams(location.search).get('q');
  if (forced === 'low' || forced === 'medium' || forced === 'high') return forced;
  const dpr = window.devicePixelRatio || 1;
  const small = Math.min(window.innerWidth, window.innerHeight) < 540;
  const cores = navigator.hardwareConcurrency ?? 4;
  if (small || cores <= 4 || dpr > 2.5) return 'low';
  if (cores >= 8 && dpr <= 2) return 'high';
  return 'medium';
}

export class Stage {
  readonly renderer: THREE.WebGLRenderer;
  readonly scene: THREE.Scene;
  readonly camera: THREE.PerspectiveCamera;
  readonly bend: BendUniforms;
  readonly quality: QualityPreset;
  readonly post: PostChain;
  private readonly depthMaterial: THREE.MeshDepthMaterial;
  private bendMaterials: THREE.Material[] = [];
  private frameSamples: number[] = [];
  private tierDropCooldown = 0;
  onTierDrop?: (preset: QualityPreset) => void;

  constructor(canvas: HTMLCanvasElement, quality: QualityPreset) {
    this.quality = { ...quality };
    this.renderer = new THREE.WebGLRenderer({
      canvas,
      antialias: quality.renderScale >= 1,
      powerPreference: 'high-performance',
      stencil: false,
      alpha: false,
    });
    this.renderer.outputColorSpace = THREE.SRGBColorSpace;
    this.renderer.toneMapping = THREE.NeutralToneMapping;
    this.renderer.toneMappingExposure = 1.05;
    this.renderer.shadowMap.enabled = quality.shadows;
    // PCFSoftShadowMap was removed in three r187; PCF still gives a soft edge
    // once the radius is set on the shadow.
    this.renderer.shadowMap.type = THREE.PCFShadowMap;
    this.renderer.setClearColor(0x140f0c, 1);
    // The post pass issues its own draw, so the automatic per-render reset would
    // report one call. Frame totals are what the budget is written against.
    this.renderer.info.autoReset = false;

    this.scene = new THREE.Scene();
    this.camera = new THREE.PerspectiveCamera(62, 1, 0.4, 1400);
    this.bend = createBendUniforms();
    this.depthMaterial = bentDepthMaterial(this.bend);
    this.post = new PostChain(1, 1);

    this.resize();
  }

  /** Every material must pass through here to take part in the bend. */
  bendMaterial<T extends THREE.Material>(material: T): T {
    applyClayBend(material, this.bend);
    this.bendMaterials.push(material);
    return material;
  }

  /** Attach the matching depth material so shadows bend with the geometry. */
  bendMesh(mesh: THREE.Mesh | THREE.InstancedMesh): void {
    mesh.castShadow = true;
    mesh.receiveShadow = true;
    mesh.customDepthMaterial = this.depthMaterial;
  }

  get bentMaterialCount(): number {
    return this.bendMaterials.length;
  }

  resize(): void {
    const w = window.innerWidth;
    const h = window.innerHeight;
    const scale = this.quality.renderScale * Math.min(window.devicePixelRatio || 1, 2);
    this.renderer.setPixelRatio(scale);
    this.renderer.setSize(w, h, false);
    this.camera.aspect = w / h;
    this.camera.updateProjectionMatrix();
    const size = new THREE.Vector2();
    this.renderer.getDrawingBufferSize(size);
    this.post.setSize(size.x, size.y);
    this.post.enabled = this.quality.post;
    this.post.setQuality({
      strength: this.quality.blurStrength * (size.y / 900),
      focus: 0.42,
      vignette: this.quality.tier === 'low' ? 0.24 : 0.34,
      grain: 0.02,
    });
  }

  updateBendFor(camera: THREE.Camera, curveAhead: number): void {
    updateBend(this.bend, {
      camera,
      curveAhead,
      strength: this.quality.bendStrength,
    });
  }

  render(time: number): void {
    this.renderer.info.reset();
    this.post.render(this.renderer, this.scene, this.camera, time);
  }

  /** Called once per frame with the real delta. Drops a tier once, then stops. */
  watchFrameTime(dt: number): void {
    if (this.tierDropCooldown > 0) {
      this.tierDropCooldown -= dt;
      return;
    }
    this.frameSamples.push(dt);
    if (this.frameSamples.length < 120) return;
    this.frameSamples.sort((a, b) => a - b);
    const p90 = this.frameSamples[Math.floor(this.frameSamples.length * 0.9)]!;
    this.frameSamples.length = 0;
    if (p90 <= 1 / 50) return;
    if (this.quality.tier === 'high') {
      Object.assign(this.quality, QUALITY.medium);
    } else if (this.quality.tier === 'medium') {
      Object.assign(this.quality, QUALITY.low);
    } else {
      return;
    }
    this.tierDropCooldown = 8;
    this.resize();
    this.renderer.shadowMap.enabled = this.quality.shadows;
    this.onTierDrop?.(this.quality);
  }

  get info(): { calls: number; triangles: number } {
    const r = this.renderer.info.render;
    return { calls: r.calls, triangles: r.triangles };
  }
}
