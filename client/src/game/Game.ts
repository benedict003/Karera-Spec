/**
 * The game: owns the stage, the session, the stepped animators and the frame.
 *
 * The rule this file enforces is that simulation runs at a fixed 1/60 step while
 * rendering runs at whatever the display does. Every cosmetic value is read
 * through a quantised clock on top of that, which is what produces the
 * stop-motion look without the controls feeling stepped.
 */

import * as THREE from 'three';
import {
  BOT_TIERS,
  CARS,
  STARTER_CAR,
  TRACKS,
  botInput,
  carIndexById,
  carPose,
  carStats,
  frameAt,
  getTrack,
  unlockedCarIds,
  type CarState,
  type PlayerProfile,
  type RaceEvent,
  type RaceResultInput,
  type TrackProfile,
} from '@clay/shared';
import type { CarRig } from './CarMesh.js';
import { createCarMesh } from './CarMesh.js';
import { CameraRig } from './CameraRig.js';
import { linearColor, loadClayTextures, type ClayTextures } from './ClayTextures.js';
import type { DriveInput } from './Input.js';
import { InputController } from './Input.js';
import { ParticlePool } from './Particles.js';
import { FIXED_DT, SoloSession, type RaceSession } from './Session.js';
import { SteppedClock } from './SteppedClock.js';
import { detectQuality, QUALITY, Stage } from './Stage.js';
import { buildSky, buildTrack, type TrackScene } from './TrackMesh.js';
import { GameAudio } from '../audio/Audio.js';
import { Hud } from '../ui/Hud.js';
import { MainMenu } from '../ui/MainMenu.js';
import { Screens, type ResultsRow } from '../ui/Screens.js';
import { ProfileService } from '../net/Profiles.js';

export type Phase =
  | 'boot'
  | 'menu'
  | 'profiles'
  | 'garage'
  | 'countdown'
  | 'racing'
  | 'finished'
  | 'results'
  | 'paused';

const COUNTDOWN_SECONDS = 3.6;

export interface RaceConfig {
  trackId: string;
  carIndex: number;
  laps: number;
  bots: number;
  nitroEnabled: boolean;
}

const DEFAULT_CONFIG: RaceConfig = {
  trackId: 'canyon',
  carIndex: 0,
  laps: 3,
  bots: 4,
  nitroEnabled: true,
};

interface CarVisual {
  rig: CarRig;
  topSpeed: number;
  seed: number;
  exhaustOffset: THREE.Vector3;
  /** Accumulated wheel rotation, advanced only on the wheel clock's steps. */
  spin: number;
}

export class Game {
  private readonly stage: Stage;
  private readonly cameraRig: CameraRig;
  private readonly input = new InputController();
  private readonly audio = new GameAudio();
  private readonly hud: Hud;
  private readonly screens: Screens;
  private readonly menu: MainMenu;
  private readonly profiles = new ProfileService();
  private readonly particles: ParticlePool;
  private readonly sun: THREE.DirectionalLight;
  private readonly sunTarget = new THREE.Object3D();
  /** Cool fill that follows the camera so the car is never a silhouette. */
  private readonly fill: THREE.DirectionalLight;
  private readonly fillTarget = new THREE.Object3D();

  private tex: ClayTextures;
  private track: TrackScene | null = null;
  private sky: THREE.Mesh | null = null;
  private meta = TRACKS[0]!;
  private profile: TrackProfile;

  private session: RaceSession | null = null;
  private readonly visuals = new Map<string, CarVisual>();

  private readonly bodyClock = new SteppedClock(12);
  private readonly wheelClock = new SteppedClock(15);
  private readonly fxClock = new SteppedClock(12);

  private phase: Phase = 'boot';
  private accumulator = 0;
  private raceTime = 0;
  private countdown = COUNTDOWN_SECONDS;
  private finishTimer = 0;
  private config: RaceConfig = { ...DEFAULT_CONFIG };
  private lastFrame = 0;
  private raf = 0;
  private fpsSamples: number[] = [];
  private showPerf = new URLSearchParams(location.search).has('perf');
  /** Drives the player car with the bot brain. Used by the soak script. */
  private autodrive = new URLSearchParams(location.search).has('autodrive');
  private paused = false;
  private disposed = false;
  private lastCountdownLabel = '';
  /** The driver this browser is playing as. */
  private driver: PlayerProfile | null = null;
  private qualityChoice: string = readStored('clay.quality') ?? 'auto';

  private constructor(
    canvas: HTMLCanvasElement,
    uiRoot: HTMLElement,
    tex: ClayTextures,
    qualityTier: 'low' | 'medium' | 'high',
  ) {
    this.stage = new Stage(canvas, QUALITY[qualityTier]);
    this.cameraRig = new CameraRig(this.stage.camera);
    this.tex = tex;
    this.meta = TRACKS[0]!;
    this.profile = getTrack(this.meta.id);

    this.sun = new THREE.DirectionalLight(0xffd9a0, 4.4);
    this.sun.castShadow = true;
    this.configureSun();
    this.stage.scene.add(this.sun, this.sunTarget);
    this.sun.target = this.sunTarget;
    this.fill = new THREE.DirectionalLight(0xbcd4f0, 0.85);
    this.stage.scene.add(this.fill, this.fillTarget);
    this.fill.target = this.fillTarget;

    // Low fill, high key. A diorama under one warm lamp, not an overcast noon.
    const hemi = new THREE.HemisphereLight(0xa8c4e0, 0x4a2f21, 0.34);
    this.stage.scene.add(hemi);

    this.particles = new ParticlePool(this.stage, this.stage.quality.maxParticles);
    this.stage.scene.add(this.particles.object);

    this.hud = new Hud(
      uiRoot,
      (button, down) => this.input.setTouchButton(button, down),
      (v) => this.input.setTouchSteer(v),
    );
    this.screens = new Screens(uiRoot);
    this.menu = new MainMenu(uiRoot);

    this.input.attach();
    this.input.onPause = () => this.togglePause();
    this.input.onRestart = () => this.restart();
    this.input.onMute = () => this.audio.setMuted(!this.audio.isMuted);

    this.stage.onTierDrop = (preset) => {
      this.hud.setPerf(`quality dropped to ${preset.tier}`);
    };
    window.addEventListener('resize', this.onResize);
  }

  static async create(canvas: HTMLCanvasElement, uiRoot: HTMLElement): Promise<Game> {
    const tier = detectQuality();
    const tex = await loadClayTextures(tier === 'low' ? 1 : tier === 'medium' ? 2 : 4);
    const game = new Game(canvas, uiRoot, tex, tier);
    game.buildWorld();
    // The menu needs the profile list before it can draw, so this is the one
    // place a network round trip delays the first frame.
    await game.profiles.list();
    game.driver = game.profiles.selected;
    game.applyQuality(game.qualityChoice, false);
    game.showTitle();
    game.lastFrame = performance.now();
    game.raf = requestAnimationFrame(game.frame);
    return game;
  }

  private configureSun(): void {
    const size = this.stage.quality.shadows ? (this.stage.quality.shadowMapSize >= 2048 ? 90 : 64) : 1;
    this.sun.shadow.mapSize.set(this.stage.quality.shadowMapSize, this.stage.quality.shadowMapSize);
    const cam = this.sun.shadow.camera;
    cam.left = -size;
    cam.right = size;
    cam.top = size;
    cam.bottom = -size;
    cam.near = 1;
    cam.far = 320;
    cam.updateProjectionMatrix();
    this.sun.shadow.bias = -0.0008;
    this.sun.shadow.normalBias = 0.03;
    this.sun.shadow.radius = 2.5;
    this.sun.castShadow = this.stage.quality.shadows;
  }

  private readonly onResize = () => {
    this.stage.resize();
    this.configureSun();
  };

  /** Rebuilds track-dependent scene content. Safe to call on a track change. */
  private buildWorld(): void {
    if (this.track) {
      this.stage.scene.remove(this.track.group);
      this.track.group.traverse((o) => {
        if (o instanceof THREE.Mesh) {
          o.geometry.dispose();
        }
      });
      this.track = null;
    }
    if (this.sky) {
      this.stage.scene.remove(this.sky);
      this.sky.geometry.dispose();
      (this.sky.material as THREE.Material).dispose();
      this.sky = null;
    }

    const pal = this.meta.palette;
    const skyTop = linearColor(pal.sky);
    const skyLow = linearColor(pal.fog);
    this.sky = buildSky(
      [skyTop.r, skyTop.g, skyTop.b],
      [skyLow.r * 1.15, skyLow.g * 1.1, skyLow.b * 1.05],
    );
    this.stage.scene.add(this.sky);
    // Fog starts close enough that the apron edge never shows, and ends before
    // the sky shell so the horizon reads as haze rather than a hard cut.
    this.stage.scene.fog = new THREE.Fog(skyLow.getHex(), 90, 380);
    this.track = buildTrack(this.stage, this.profile, this.tex);
    this.stage.scene.add(this.track.group);
  }

  private hideScreens(): void {
    this.screens.hide();
    this.menu.hide();
  }

  private showTitle(): void {
    this.setPhase('menu');
    this.hud.setLive(false);
    this.screens.hide();
    this.menu.showTitle(
      {
        profile: this.driver,
        mode: this.profiles.mode,
        quality: this.qualityChoice,
        muted: this.audio.isMuted,
      },
      {
        onRace: () => this.startFromMenu(),
        onGarage: () => this.startFromMenu(),
        onProfiles: () => void this.showProfiles(),
        onHowTo: () => this.menu.showHowTo(() => this.showTitle()),
        onQuality: (tier) => this.applyQuality(tier),
        onMute: (muted) => {
          this.audio.setMuted(muted);
          this.showTitle();
        },
      },
    );
  }

  /** Race and Garage both need a driver, so both funnel through here. */
  private startFromMenu(): void {
    if (!this.driver) {
      void this.showProfiles();
      return;
    }
    void this.audio.start();
    this.showGarage();
  }

  private async showProfiles(): Promise<void> {
    this.setPhase('profiles');
    this.hud.setLive(false);
    this.screens.hide();
    await this.profiles.list();
    this.driver = this.profiles.selected;
    this.menu.showProfiles(
      {
        profiles: this.profiles.profiles,
        mode: this.profiles.mode,
        selectedId: this.driver?.id ?? null,
      },
      {
        onBack: () => this.showTitle(),
        onSelect: (id) => {
          this.profiles.select(id);
          this.driver = this.profiles.selected;
          void this.audio.start();
          this.showGarage();
        },
        onCreate: async (name) => {
          try {
            this.driver = await this.profiles.create(name);
            void this.audio.start();
            this.showGarage();
            return null;
          } catch (err) {
            return err instanceof Error ? err.message : 'Could not create that driver.';
          }
        },
      },
    );
  }

  private showGarage(): void {
    this.setPhase('garage');
    this.hud.setLive(false);
    this.menu.hide();

    const races = this.driver?.races ?? 0;
    const open = unlockedCarIds(races);
    const wanted = this.driver ? carIndexById(this.driver.carId) : carIndexById(STARTER_CAR);
    // A saved car that is somehow locked falls back to the starter rather than
    // starting a race the rules say cannot happen.
    const carIndex = open.includes(CARS[wanted]!.id) ? wanted : carIndexById(STARTER_CAR);
    this.config = { ...this.config, carIndex };
    this.screens.setSelectedCar(carIndex);

    this.screens.showGarage(this.meta, this.profile.length, {
      driverName: this.driver?.name ?? 'Guest',
      races,
      selectedCar: carIndex,
      onStart: (chosen) => {
        this.config = { ...this.config, carIndex: chosen };
        void this.audio.start();
        this.startRace();
      },
      onBack: () => this.showTitle(),
    });
  }

  /** Applies a tier, or picks one when asked for automatic. */
  private applyQuality(choice: string, redraw = true): void {
    this.qualityChoice = choice;
    try {
      localStorage.setItem('clay.quality', choice);
    } catch {
      // Storage blocked. The choice holds for this session.
    }
    const tier =
      choice === 'low' || choice === 'medium' || choice === 'high' ? choice : detectQuality();
    Object.assign(this.stage.quality, QUALITY[tier]);
    this.stage.resize();
    this.stage.renderer.shadowMap.enabled = this.stage.quality.shadows;
    if (redraw && this.phase === 'menu') this.showTitle();
  }

  startRace(): void {
    this.clearRace();
    this.hideScreens();
    this.particles.clear();

    this.session = new SoloSession({
      profile: this.profile,
      carIndex: this.config.carIndex,
      laps: this.config.laps,
      bots: this.config.bots,
      nitroEnabled: this.config.nitroEnabled,
      playerName: this.driver?.name ?? 'You',
    });

    for (let i = 0; i < this.session.cars.length; i++) {
      const car = this.session.cars[i]!;
      const stats = carStats(car.carIndex);
      const rig = createCarMesh(this.stage, this.tex, stats);
      this.stage.scene.add(rig.root);
      this.visuals.set(car.id, {
        rig,
        topSpeed: stats.topSpeed,
        seed: i * 1.37,
        exhaustOffset: new THREE.Vector3(0, 0.5, -2.1),
        spin: 0,
      });
    }

    this.raceTime = 0;
    this.accumulator = 0;
    this.countdown = COUNTDOWN_SECONDS;
    this.finishTimer = 0;
    this.paused = false;
    this.bodyClock.reset();
    this.wheelClock.reset();
    this.fxClock.reset();

    this.hud.setLive(true);
    this.hud.showTouch(matchMedia('(pointer: coarse)').matches);
    this.updateVisuals(0);
    this.cameraRig.reset(this.cameraTarget(this.session.player));
    this.setPhase('countdown');
  }

  restart(): void {
    // Only from a race. Anywhere else R would quietly start one behind the menu.
    if (this.phase !== 'racing' && this.phase !== 'finished' && this.phase !== 'paused') return;
    this.startRace();
  }

  private returnToMenu(): void {
    this.clearRace();
    this.hud.setLive(false);
    this.showTitle();
  }

  private clearRace(): void {
    for (const [, visual] of this.visuals) {
      this.stage.scene.remove(visual.rig.root);
      visual.rig.dispose();
    }
    this.visuals.clear();
    this.session = null;
  }

  private togglePause(): void {
    if (this.phase !== 'racing' && this.phase !== 'countdown') return;
    this.paused = !this.paused;
    if (this.paused) {
      this.setPhase('paused');
      this.screens.showPause(
        () => {
          this.paused = false;
          this.screens.hide();
          this.setPhase('racing');
        },
        () => this.restart(),
        () => this.returnToMenu(),
      );
    } else {
      this.screens.hide();
      this.setPhase('racing');
    }
  }

  private setPhase(phase: Phase): void {
    this.phase = phase;
    if (phase === 'countdown') {
      this.hud.message('3', 'lights out in a moment', 0.9);
      this.audio.blip(420, 0.1, 0.1);
    }
  }

  private cameraTarget(car: CarState) {
    const pose = carPose(this.profile, car.s, car.laneX);
    return { x: pose.x, y: pose.y, z: pose.z, heading: pose.heading, speed: car.speed };
  }

  private readonly frame = (now: number) => {
    if (this.disposed) return;
    this.raf = requestAnimationFrame(this.frame);
    const dt = Math.min(0.05, Math.max(0.0005, (now - this.lastFrame) / 1000));
    this.lastFrame = now;

    this.stage.watchFrameTime(dt);
    this.tick(dt);

    this.updateVisuals(dt);
    this.updateCamera(dt);
    this.updateHud(dt);
    this.updateAudio();
    this.stage.render(now / 1000);

    if (this.showPerf) this.reportPerf(dt);
  };

  private tick(dt: number): void {
    this.bodyClock.update(dt);
    this.wheelClock.update(dt);
    this.fxClock.update(dt);

    if (!this.session || this.paused) return;

    if (this.phase === 'countdown') {
      this.countdown -= dt;
      const n = Math.ceil((this.countdown - 0.6) / 1);
      if (this.countdown > 0.6) {
        const label = String(Math.max(1, Math.min(3, n)));
        if (this.hud && label !== this.lastCountdownLabel) {
          this.lastCountdownLabel = label;
          this.hud.message(label, '', 0.8);
          this.audio.blip(420 + (3 - Number(label)) * 90, 0.1, 0.1);
        }
      } else if (this.countdown <= 0.6 && this.countdown > 0) {
        if (this.lastCountdownLabel !== 'GO') {
          this.lastCountdownLabel = 'GO';
          this.hud.message('GO', '', 0.85);
          this.audio.blip(880, 0.2, 0.13);
        }
      }
      if (this.countdown <= 0) {
        this.setPhase('racing');
        this.lastCountdownLabel = '';
      }
    }

    const driving = this.phase === 'racing' || this.phase === 'finished';
    let input: DriveInput = driving
      ? this.input.read(dt)
      : { steer: 0, throttle: 0, brake: 0, nitro: false };
    if (driving && this.autodrive) {
      input = botInput(
        this.session.player,
        {
          profile: this.profile,
          cars: this.session.cars,
          laps: this.config.laps,
          nitroEnabled: this.config.nitroEnabled,
        },
        BOT_TIERS.ace,
      );
    }
    this.session.setInput(input);

    this.accumulator += dt;
    let steps = 0;
    while (this.accumulator >= FIXED_DT && steps < 5) {
      const events = this.session.step(FIXED_DT, this.raceTime);
      this.handleEvents(events);
      this.raceTime += FIXED_DT;
      this.accumulator -= FIXED_DT;
      steps++;
    }
    if (steps === 5) this.accumulator = 0;

    if (this.phase === 'racing') {
      const finished = this.session.cars.filter((c) => c.finished).length;
      if (this.session.player.finished || finished === this.session.cars.length) {
        this.setPhase('finished');
        this.finishTimer = 0;
        this.hud.message(
          this.session.player.place === 1 ? 'Win' : `P${this.session.player.place}`,
          'race complete',
          2.2,
        );
      }
    } else if (this.phase === 'finished') {
      this.finishTimer += dt;
      if (this.finishTimer > 1.6) {
        this.setPhase('results');
        this.showResults();
      }
    }
  }

  private handleEvents(events: RaceEvent[]): void {
    for (const e of events) {
      switch (e.kind) {
        case 'lap':
          if (e.id === this.session?.playerId) {
            this.hud.message(`Lap ${e.lap}`, `${e.time.toFixed(2)}s`, 1.1);
            this.audio.blip(700, 0.08, 0.09);
          }
          break;
        case 'bump':
          this.audio.bump(e.strength);
          if (e.a === this.session?.playerId || e.b === this.session?.playerId) {
            this.cameraRig.shake(0.5 * e.strength);
          }
          break;
        case 'nitro':
          if (e.id === this.session?.playerId) this.audio.setNitro(e.on);
          break;
        case 'dry':
          if (e.id === this.session?.playerId) this.hud.message('Dry tank', 'find the pit lane', 1.6);
          break;
        case 'pit':
          if (e.id === this.session?.playerId) {
            this.hud.message(e.state === 'enter' ? 'Pit lane' : 'Back out', '', 0.9);
          }
          break;
        case 'finish':
          break;
      }
    }
  }

  private updateVisuals(dt: number): void {
    if (!this.session) return;
    const stepTime = this.bodyClock.time;

    for (const car of this.session.cars) {
      const visual = this.visuals.get(car.id);
      if (!visual) continue;
      const pose = carPose(this.profile, car.s, car.laneX);
      const root = visual.rig.root;
      root.position.set(pose.x, pose.y, pose.z);
      root.rotation.order = 'YXZ';
      root.rotation.y = pose.heading;
      root.rotation.x = -Math.atan(pose.slope);

      const speedT = Math.min(1, car.speed / visual.topSpeed);
      const bounce = (0.012 + speedT * 0.035) * (0.6 + speedT);
      const wobble = Math.sin(stepTime * 7.3 + visual.seed * 6.2);
      const body = visual.rig.body;
      body.position.y = Math.abs(wobble) * bounce;
      body.rotation.z = -car.steer * (0.05 + speedT * 0.05) + wobble * 0.006;
      body.rotation.x = -wobble * 0.012 * speedT - (car.nitroActive ? 0.02 : 0);

      // Wheel spin advances only on the wheel clock's steps, so it reads as
      // stop-motion rather than a smooth blur.
      if (this.wheelClock.advanced) {
        visual.spin += (car.speed * (1 / 15)) / visual.rig.wheelRadius;
      }
      visual.rig.setWheelAngle(-visual.spin);
    }

    this.updateParticles(dt);
  }

  private updateParticles(dt: number): void {
    if (!this.session) {
      this.particles.update(dt, false);
      return;
    }
    const stepped = this.fxClock.advanced;
    if (stepped) {
      for (const car of this.session.cars) {
        const visual = this.visuals.get(car.id);
        if (!visual) continue;
        const root = visual.rig.root;
        const back = visual.exhaustOffset.clone();
        root.localToWorld(back);
        const fx = Math.sin(root.rotation.y);
        const fz = Math.cos(root.rotation.y);

        if (car.nitroActive) {
          for (let k = 0; k < 3; k++) {
            this.particles.spawn(
              back.x + (Math.random() - 0.5) * 0.4,
              back.y + (Math.random() - 0.5) * 0.3,
              back.z + (Math.random() - 0.5) * 0.4,
              -fx * 6 + (Math.random() - 0.5) * 2,
              1.5 + Math.random() * 2,
              -fz * 6 + (Math.random() - 0.5) * 2,
              0.26 + Math.random() * 0.14,
              0.3,
              k === 0 ? 2 : 1,
            );
          }
        } else if (car.speed > 6 && Math.random() < 0.5) {
          this.particles.spawn(
            back.x,
            back.y,
            back.z,
            -fx * 1.6,
            0.7 + Math.random(),
            -fz * 1.6,
            0.09 + Math.random() * 0.06,
            0.42,
            0,
          );
        }

        if (car.zone === 'offroad' && car.speed > 8) {
          this.particles.spawn(
            back.x,
            back.y - 0.35,
            back.z,
            (Math.random() - 0.5) * 3,
            1.6 + Math.random() * 1.6,
            (Math.random() - 0.5) * 3,
            0.24 + Math.random() * 0.18,
            0.55,
            3,
          );
        }
      }
    }
    this.particles.update(dt, stepped);
  }

  private updateCamera(dt: number): void {
    if (!this.session) return;
    const target = this.cameraTarget(this.session.player);
    this.cameraRig.update(dt, target);
    const curve = frameAt(this.profile, this.session.player.s + 62).curvature;
    this.stage.updateBendFor(this.stage.camera, curve);

    // Keep the shadow frustum tight around the player, otherwise a 2 km track
    // needs a shadow map the size of a football pitch.
    const px = target.x;
    const pz = target.z;
    this.sun.position.set(px + 58, target.y + 62, pz + 26);
    this.sunTarget.position.set(px, target.y, pz);
    this.sunTarget.updateMatrixWorld();

    // Fill from the camera side. Without it the shadowed flank of every car is
    // almost black, because the key light is fixed in world space.
    const cam = this.stage.camera.position;
    this.fill.position.set(cam.x, cam.y + 6, cam.z);
    this.fillTarget.position.set(px, target.y + 0.8, pz);
    this.fillTarget.updateMatrixWorld();

    // Nitro flares the post pass a little.
    const boost = this.session.player.nitroActive ? 1 : 0;
    this.stage.post.setBoost(boost);
  }

  private updateHud(dt: number): void {
    if (!this.session) return;
    const p = this.session.player;
    const stats = carStats(p.carIndex);
    this.hud.update(dt, {
      place: p.place,
      total: this.session.cars.length,
      lap: p.lap,
      laps: this.config.laps,
      time: this.raceTime,
      speed: p.speed,
      maxSpeed: stats.topSpeed * 1.2,
      fuel01: p.fuel / stats.fuelCapacity,
      fuelLitres: p.fuel,
      fuelCapacity: stats.fuelCapacity,
      nitroCharges: p.nitroCharges,
      nitroMax: stats.nitroCharges,
      nitroActive: p.nitroActive,
      draft: p.drafting,
      offroad: p.zone === 'offroad',
      inPit: p.zone === 'pit',
    });
  }

  private updateAudio(): void {
    if (!this.session) return;
    const p = this.session.player;
    const stats = carStats(p.carIndex);
    const rpm = Math.min(1, p.speed / stats.topSpeed);
    const load = this.input.read(0).throttle;
    this.audio.setEngine(rpm, load, this.phase === 'racing' || this.phase === 'finished');
  }

  private showResults(): void {
    if (!this.session) return;
    const me = this.session.player;
    const result: RaceResultInput = {
      bestLapMs: Math.round(me.bestLap * 1000),
      place: me.place,
      finished: me.finished,
      carId: CARS[me.carIndex]!.id,
    };
    // Recorded before the results draw, so the garage already reflects it if the
    // player opens it straight away.
    void this.profiles.recordResult(result).then((updated) => {
      if (updated) this.driver = updated;
    });
    const rows: ResultsRow[] = this.session.cars
      .slice()
      .sort((a, b) => a.place - b.place)
      .map((car) => ({
        place: car.place,
        name:
          car.id === this.session!.playerId
            ? (this.driver?.name ?? 'You')
            : car.name,
        carIndex: car.carIndex,
        time: car.finishTime,
        bestLap: car.bestLap,
        isYou: car.id === this.session!.playerId,
        isBot: car.isBot,
      }));
    this.screens.showResults(
      rows,
      () => this.startRace(),
      () => this.showGarage(),
    );
  }

  private reportPerf(dt: number): void {
    this.fpsSamples.push(dt);
    if (this.fpsSamples.length < 30) return;
    const avg = this.fpsSamples.reduce((a, b) => a + b, 0) / this.fpsSamples.length;
    this.fpsSamples = [];
    const info = this.stage.info;
    this.hud.setPerf(
      `${(1 / avg).toFixed(0)} fps · ${info.calls} calls · ${(info.triangles / 1000).toFixed(0)}k tris · ${this.stage.quality.tier}`,
    );
  }

  /** Exposed for the smoke test in scripts/. */
  get debug(): {
    phase: Phase;
    cars: number;
    speed: number;
    place: number;
    trackLength: number;
    cars_finished: number;
  } {
    return {
      phase: this.phase,
      cars: this.session?.cars.length ?? 0,
      speed: this.session?.player.speed ?? 0,
      place: this.session?.player.place ?? 0,
      trackLength: this.profile.length,
      cars_finished: this.session?.cars.filter((c) => c.finished).length ?? 0,
    };
  }

  dispose(): void {
    this.disposed = true;
    cancelAnimationFrame(this.raf);
    window.removeEventListener('resize', this.onResize);
    this.input.detach();
    this.audio.dispose();
    this.clearRace();
    this.particles.dispose();
    this.stage.post.dispose();
    this.stage.renderer.dispose();
  }
}

/** localStorage read that survives private mode. */
function readStored(key: string): string | null {
  try {
    return localStorage.getItem(key);
  } catch {
    return null;
  }
}
