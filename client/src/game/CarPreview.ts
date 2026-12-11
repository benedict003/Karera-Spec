/**
 * The car on the hub screen, rendered with the same mesh the race uses.
 *
 * A small second renderer with its own canvas keeps the hub's car sharp above the
 * DOM overlay and independent of the track scene behind it. It imports
 * `createCarMesh`, so the car in the menu cannot drift from the car on the grid:
 * same proportions, same clay material, same livery colours.
 *
 * The car is parked, not on a turntable: it holds one fixed three-quarter hero
 * pose for as long as the hub is open. A rotating car meant the player rarely
 * saw the angle the car was bought for, and made different visits to the hub
 * show different cars.
 *
 * The preview gets its own small studio: a room environment to reflect in (the
 * Trueno's clearcoat paint, chrome and glass have nothing to reflect without
 * one and go flat black), a key/fill/rim light trio, and a soft shadow on a
 * plinth disc. None of this exists in the race scene, so the menu car reads as
 * a showroom piece while the grid car stays clay.
 */

import * as THREE from 'three';
import { RoomEnvironment } from 'three/examples/jsm/environments/RoomEnvironment.js';
import type { CarStats } from '@clay/shared';
import { createCarMesh, type CarRig } from './CarMesh.js';
import { type ClayTextures } from './ClayTextures.js';
import { createGlbRig } from './CarModels.js';
import type { Stage } from './Stage.js';

/** The preview needs none of the curved-world machinery. */
const FLAT_STAGE = {
  bendMaterial: <T extends THREE.Material>(material: T): T => material,
  bendMesh: () => undefined,
} as unknown as Stage;

/**
 * Yaw of the parked hero pose. The camera sits 37 degrees off the car's nose
 * axis, so this counter-turn keeps the relative angle near 50 degrees: front
 * and one flank read together, the Trueno's pop-up lamps and badge on the nose
 * and the panda stripe along the side. (Yawing the nose onto the camera axis
 * instead gives a flat, dead-front mugshot.)
 */
const HERO_ANGLE = 0.05;

/** Soft radial falloff for the contact shadow: white centre to black edge. */
function contactShadowTexture(): THREE.Texture {
  const canvas = document.createElement('canvas');
  canvas.width = canvas.height = 256;
  const ctx = canvas.getContext('2d')!;
  const gradient = ctx.createRadialGradient(128, 128, 10, 128, 128, 128);
  gradient.addColorStop(0, '#ffffff');
  gradient.addColorStop(0.55, '#8a8a8a');
  gradient.addColorStop(1, '#000000');
  ctx.fillStyle = gradient;
  ctx.fillRect(0, 0, 256, 256);
  const tex = new THREE.CanvasTexture(canvas);
  tex.colorSpace = THREE.NoColorSpace;
  return tex;
}

export class CarPreview {
  private readonly renderer: THREE.WebGLRenderer;
  private readonly scene = new THREE.Scene();
  private readonly camera: THREE.PerspectiveCamera;
  private readonly rig: CarRig;
  private readonly floor: THREE.Mesh;
  private readonly plinth: THREE.Mesh;
  private readonly envMap: THREE.Texture;
  private readonly onResize = () => this.resize();
  private disposed = false;

  constructor(
    private readonly canvas: HTMLCanvasElement,
    tex: ClayTextures,
    stats: CarStats,
    model?: THREE.Object3D,
  ) {
    this.renderer = new THREE.WebGLRenderer({
      canvas,
      antialias: true,
      alpha: true,
      powerPreference: 'low-power',
    });
    this.renderer.outputColorSpace = THREE.SRGBColorSpace;
    this.renderer.toneMapping = THREE.NeutralToneMapping;
    this.renderer.toneMappingExposure = 0.98;
    this.renderer.shadowMap.enabled = true;
    this.renderer.shadowMap.type = THREE.PCFSoftShadowMap;
    this.renderer.setClearColor(0x000000, 0);

    // Studio reflections for paint, chrome, glass and alloy. The canvas stays
    // transparent; only the reflections are added, not a visible room.
    const pmrem = new THREE.PMREMGenerator(this.renderer);
    this.envMap = pmrem.fromScene(new RoomEnvironment(), 0.04).texture;
    this.scene.environment = this.envMap;
    this.scene.environmentIntensity = 0.5;
    pmrem.dispose();

    // Close, low and from the front-right: the car fills the canvas instead of
    // sitting in it, at roughly the height a person crouching by the wing sees.
    this.camera = new THREE.PerspectiveCamera(33, 1, 0.1, 60);
    this.camera.position.set(2.55, 1.18, 3.45);
    // Aim low so the car sits high in the canvas: aiming at its centre put the
    // wheels on the canvas's bottom edge and clipped the contact shadow in a
    // straight line against the title below.
    this.camera.lookAt(0, 0.36, 0);

    const hemi = new THREE.HemisphereLight(0xffe8d2, 0x4a2f21, 0.5);
    this.scene.add(hemi);

    const key = new THREE.DirectionalLight(0xfff0dc, 2.3);
    key.position.set(4.5, 7, 5);
    key.castShadow = true;
    key.shadow.mapSize.set(1024, 1024);
    key.shadow.camera.left = -5;
    key.shadow.camera.right = 5;
    key.shadow.camera.top = 5;
    key.shadow.camera.bottom = -5;
    key.shadow.camera.near = 0.5;
    key.shadow.camera.far = 24;
    key.shadow.bias = -0.0006;
    this.scene.add(key);

    const fill = new THREE.DirectionalLight(0xbcd4f0, 0.8);
    fill.position.set(-5, 3, -4);
    this.scene.add(fill);

    // Rim from behind-left so the black glass and cladding separate from the
    // similarly dark side facing the camera.
    const rim = new THREE.DirectionalLight(0xfff4e0, 1.8);
    rim.position.set(-3.5, 2.2, -5.5);
    this.scene.add(rim);

    this.floor = new THREE.Mesh(
      new THREE.PlaneGeometry(12, 12),
      new THREE.ShadowMaterial({ color: 0x1a0f0a, opacity: 0.4 }),
    );
    this.floor.rotation.x = -Math.PI / 2;
    this.floor.receiveShadow = true;
    this.scene.add(this.floor);

    // A soft contact shadow under the car, aligned with the hero yaw. It
    // grounds the pose (the bare directional shadow floated on the hub's
    // backdrop) and, unlike a solid disc, has no hard rim to read as a slab
    // bleeding off the edge of the canvas.
    const contact = new THREE.Mesh(
      new THREE.CircleGeometry(2.6, 48),
      new THREE.MeshBasicMaterial({
        color: 0x140b06,
        alphaMap: contactShadowTexture(),
        transparent: true,
        opacity: 0.36,
        depthWrite: false,
      }),
    );
    contact.rotation.x = -Math.PI / 2;
    contact.position.y = 0.002;
    // Squeeze the circle across the car so the pool follows its footprint.
    contact.scale.set(0.5, 1, 1);
    const contactGroup = new THREE.Group();
    contactGroup.rotation.y = HERO_ANGLE;
    contactGroup.add(contact);
    this.plinth = contact;
    this.scene.add(contactGroup);

    // Cars with a Blender GLB use it; everything else is the clay car.
    this.rig =
      model
        ? createGlbRig(model)
        : createCarMesh(FLAT_STAGE, tex, stats);
    this.rig.root.traverse((node) => {
      if (node instanceof THREE.Mesh) {
        node.castShadow = true;
        node.receiveShadow = true;
      }
    });
    // Parked: a spoke pointing straight up reads as deliberate, where a random
    // stopped angle looks like the wheel fell where it stopped.
    this.rig.setWheelAngle(0);
    // A touch of parked lock reads as a showroom turn of the wheel.
    this.rig.setSteerAngle?.(0.18);
    this.rig.root.rotation.y = HERO_ANGLE;
    this.scene.add(this.rig.root);

    window.addEventListener('resize', this.onResize);
    this.resize();
  }

  resize(): void {
    if (this.disposed) return;
    const rect = this.canvas.getBoundingClientRect();
    const width = Math.max(1, rect.width);
    const height = Math.max(1, rect.height);
    const dpr = Math.min(window.devicePixelRatio || 1, 2);
    this.renderer.setPixelRatio(dpr);
    this.renderer.setSize(width, height, false);
    this.camera.aspect = width / height;
    this.camera.updateProjectionMatrix();
  }

  render(): void {
    if (this.disposed) return;
    // Static pose, redrawn each frame like the rest of the game; the cost is
    // one car on a small canvas and it keeps resize handling trivial.
    this.renderer.render(this.scene, this.camera);
  }

  dispose(): void {
    if (this.disposed) return;
    this.disposed = true;
    window.removeEventListener('resize', this.onResize);
    this.rig.dispose();
    this.rig.root.removeFromParent();
    this.floor.geometry.dispose();
    (this.floor.material as THREE.Material).dispose();
    this.plinth.geometry.dispose();
    (this.plinth.material as THREE.MeshBasicMaterial).alphaMap?.dispose();
    (this.plinth.material as THREE.Material).dispose();
    this.envMap.dispose();
    this.scene.clear();
    this.renderer.dispose();
    this.renderer.forceContextLoss();
  }
}
