/**
 * Single fullscreen pass: tilt-shift blur toward the horizon, warm grade,
 * vignette and a little grain. One extra draw call and one render target, which
 * is why it stays affordable on a phone once the render scale is dropped.
 */

import * as THREE from 'three';

const VERT = /* glsl */ `
varying vec2 vUv;
void main() {
  vUv = uv;
  gl_Position = vec4(position.xy, 0.0, 1.0);
}
`;

const FRAG = /* glsl */ `
precision highp float;
uniform sampler2D tDiffuse;
uniform vec2 uResolution;
uniform float uFocus;
uniform float uStrength;
uniform float uVignette;
uniform float uGrain;
uniform float uTime;
uniform float uBoost;
uniform vec3 uTint;
varying vec2 vUv;

vec3 sampleBlur(vec2 uv, float r) {
  vec2 px = r / uResolution;
  vec3 acc = texture2D(tDiffuse, uv).rgb * 0.28;
  acc += texture2D(tDiffuse, uv + vec2(px.x, 0.0)).rgb * 0.11;
  acc += texture2D(tDiffuse, uv - vec2(px.x, 0.0)).rgb * 0.11;
  acc += texture2D(tDiffuse, uv + vec2(0.0, px.y)).rgb * 0.11;
  acc += texture2D(tDiffuse, uv - vec2(0.0, px.y)).rgb * 0.11;
  acc += texture2D(tDiffuse, uv + px * 0.72).rgb * 0.07;
  acc += texture2D(tDiffuse, uv - px * 0.72).rgb * 0.07;
  acc += texture2D(tDiffuse, uv + vec2(px.x, -px.y) * 0.72).rgb * 0.07;
  acc += texture2D(tDiffuse, uv + vec2(-px.x, px.y) * 0.72).rgb * 0.07;
  return acc;
}

void main() {
  vec3 col = texture2D(tDiffuse, vUv).rgb;

  // The sharp band sits low, where the car is. Everything above it softens,
  // which is what sells the miniature.
  float blurAmount = smoothstep(uFocus, uFocus + 0.42, vUv.y) * uStrength;
  if (blurAmount > 0.35) {
    col = mix(col, sampleBlur(vUv, blurAmount), 0.92);
  }

  col *= uTint;
  // Nitro pushes a warm bloom-ish lift through the whole frame.
  col += uBoost * vec3(0.16, 0.07, 0.02);

  float d = distance(vUv, vec2(0.5, 0.52));
  col *= 1.0 - uVignette * smoothstep(0.42, 0.92, d);

  float grain = fract(sin(dot(vUv * uResolution + uTime, vec2(12.9898, 78.233))) * 43758.5453);
  col += (grain - 0.5) * uGrain;

  col = max(col, vec3(0.0));
  col = pow(col, vec3(1.0 / 2.2));
  gl_FragColor = vec4(col, 1.0);
}
`;

export class PostChain {
  readonly target: THREE.WebGLRenderTarget;
  private readonly quadScene: THREE.Scene;
  private readonly quadCamera: THREE.OrthographicCamera;
  private readonly material: THREE.ShaderMaterial;
  enabled = true;

  constructor(width: number, height: number) {
    this.target = new THREE.WebGLRenderTarget(width, height, {
      type: THREE.HalfFloatType,
      colorSpace: THREE.LinearSRGBColorSpace,
      depthBuffer: true,
      stencilBuffer: false,
      samples: 0,
    });

    this.material = new THREE.ShaderMaterial({
      vertexShader: VERT,
      fragmentShader: FRAG,
      depthTest: false,
      depthWrite: false,
      toneMapped: false,
      uniforms: {
        tDiffuse: { value: this.target.texture },
        uResolution: { value: new THREE.Vector2(width, height) },
        uFocus: { value: 0.44 },
        uStrength: { value: 3.2 },
        uVignette: { value: 0.34 },
        uGrain: { value: 0.022 },
        uTime: { value: 0 },
        uBoost: { value: 0 },
        uTint: { value: new THREE.Color(1.03, 1.0, 0.95) },
      },
    });

    this.quadCamera = new THREE.OrthographicCamera(-1, 1, 1, -1, 0, 1);
    this.quadScene = new THREE.Scene();
    const quad = new THREE.Mesh(new THREE.PlaneGeometry(2, 2), this.material);
    quad.frustumCulled = false;
    this.quadScene.add(quad);
  }

  setSize(width: number, height: number): void {
    this.target.setSize(width, height);
    (this.material.uniforms.uResolution!.value as THREE.Vector2).set(width, height);
  }

  setQuality(opts: { strength: number; focus: number; vignette: number; grain: number }): void {
    this.material.uniforms.uFocus!.value = opts.focus;
    this.material.uniforms.uStrength!.value = opts.strength;
    this.material.uniforms.uVignette!.value = opts.vignette;
    this.material.uniforms.uGrain!.value = opts.grain;
  }

  setBoost(v: number): void {
    this.material.uniforms.uBoost!.value = v;
  }

  render(renderer: THREE.WebGLRenderer, scene: THREE.Scene, camera: THREE.Camera, time: number): void {
    this.material.uniforms.uTime!.value = time;
    if (!this.enabled) {
      renderer.setRenderTarget(null);
      renderer.render(scene, camera);
      return;
    }
    renderer.setRenderTarget(this.target);
    renderer.clear();
    renderer.render(scene, camera);
    renderer.setRenderTarget(null);
    renderer.render(this.quadScene, this.quadCamera);
  }

  dispose(): void {
    this.target.dispose();
    this.material.dispose();
  }
}
