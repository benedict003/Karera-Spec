/**
 * The shared clay look. One normal map and one roughness map carry every
 * material in the game; the only thing that differs is the vertex tint. If the
 * baked maps are missing the game still runs on a procedural fallback.
 */

import * as THREE from 'three';

export interface ClayTextures {
  normal: THREE.Texture;
  rough: THREE.Texture;
  /** True when the baked maps loaded, false when the fallback is in use. */
  baked: boolean;
}

const TEX_BASE = `${import.meta.env.BASE_URL}tex/`;

function configure(tex: THREE.Texture, anisotropy: number): THREE.Texture {
  tex.wrapS = THREE.RepeatWrapping;
  tex.wrapT = THREE.RepeatWrapping;
  tex.colorSpace = THREE.NoColorSpace;
  tex.anisotropy = anisotropy;
  tex.needsUpdate = true;
  return tex;
}

/** Small tileable noise, used only when the baked maps cannot be fetched. */
function fallbackNormal(): THREE.DataTexture {
  const n = 128;
  const data = new Uint8Array(n * n * 4);
  let seed = 1234;
  const rand = () => {
    seed = (seed * 1664525 + 1013904223) >>> 0;
    return seed / 4294967296;
  };
  const height = new Float32Array(n * n);
  for (let i = 0; i < height.length; i++) height[i] = rand();
  for (let y = 0; y < n; y++) {
    for (let x = 0; x < n; x++) {
      const i = y * n + x;
      const dx = height[y * n + ((x + 1) % n)]! - height[y * n + ((x + n - 1) % n)]!;
      const dy = height[((y + 1) % n) * n + x]! - height[((y + n - 1) % n) * n + x]!;
      const nx = -dx * 2.5;
      const ny = -dy * 2.5;
      const len = Math.hypot(nx, ny, 1);
      data[i * 4 + 0] = Math.round(((nx / len) * 0.5 + 0.5) * 255);
      data[i * 4 + 1] = Math.round(((ny / len) * 0.5 + 0.5) * 255);
      data[i * 4 + 2] = Math.round(((1 / len) * 0.5 + 0.5) * 255);
      data[i * 4 + 3] = 255;
    }
  }
  const tex = new THREE.DataTexture(data, n, n, THREE.RGBAFormat);
  tex.needsUpdate = true;
  return tex;
}

function fallbackRough(): THREE.DataTexture {
  const n = 16;
  const data = new Uint8Array(n * n * 4);
  for (let i = 0; i < n * n; i++) {
    const v = 215 + ((i * 37) % 24);
    data[i * 4 + 0] = v;
    data[i * 4 + 1] = v;
    data[i * 4 + 2] = v;
    data[i * 4 + 3] = 255;
  }
  const tex = new THREE.DataTexture(data, n, n, THREE.RGBAFormat);
  tex.needsUpdate = true;
  return tex;
}

export async function loadClayTextures(anisotropy: number): Promise<ClayTextures> {
  const loader = new THREE.TextureLoader();
  const load = (file: string) =>
    new Promise<THREE.Texture>((resolve, reject) => {
      loader.load(`${TEX_BASE}${file}`, resolve, undefined, reject);
    });

  try {
    const [normal, rough] = await Promise.all([load('clay_normal.png'), load('clay_rough.png')]);
    return {
      normal: configure(normal, anisotropy),
      rough: configure(rough, anisotropy),
      baked: true,
    };
  } catch {
    console.warn('[clay] baked maps unavailable, using procedural fallback');
    return {
      normal: configure(fallbackNormal(), anisotropy),
      rough: configure(fallbackRough(), anisotropy),
      baked: false,
    };
  }
}

/**
 * The one material family. Every opaque object in the world uses a clone of
 * this, differing only in tint and UV repeat.
 */
export function clayMaterial(
  tex: ClayTextures,
  opts: {
    scale?: number;
    roughness?: number;
    metalness?: number;
    flatShading?: boolean;
    vertexColors?: boolean;
    transparent?: boolean;
  } = {},
): THREE.MeshStandardMaterial {
  const normal = tex.normal.clone();
  const rough = tex.rough.clone();
  const scale = opts.scale ?? 1;
  normal.repeat.set(scale, scale);
  rough.repeat.set(scale, scale);
  normal.needsUpdate = true;
  rough.needsUpdate = true;

  return new THREE.MeshStandardMaterial({
    color: 0xffffff,
    vertexColors: opts.vertexColors ?? true,
    normalMap: normal,
    normalScale: new THREE.Vector2(0.85, 0.85),
    roughnessMap: rough,
    roughness: opts.roughness ?? 0.94,
    metalness: opts.metalness ?? 0.0,
    flatShading: opts.flatShading ?? false,
    dithering: true,
    transparent: opts.transparent ?? false,
  });
}

/**
 * Palette colours are authored as sRGB, the way a human picks them. Three works
 * in linear space, so every number that reaches a buffer or a light has to be
 * converted once, here, or the whole world comes out washed out.
 */
export function srgb(triple: [number, number, number]): [number, number, number] {
  const c = new THREE.Color().setRGB(triple[0], triple[1], triple[2]).convertSRGBToLinear();
  return [c.r, c.g, c.b];
}

export function linearColor(triple: [number, number, number]): THREE.Color {
  const [r, g, b] = srgb(triple);
  return new THREE.Color(r, g, b);
}

/** sRGB hex to a linear rgb triple, for baking into vertex colours. */
export function tint(hex: string, mul = 1): [number, number, number] {
  const c = new THREE.Color(hex);
  c.multiplyScalar(mul);
  return [c.r, c.g, c.b];
}
