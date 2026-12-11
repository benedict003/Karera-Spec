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
  ownedCarIds,
  racePayout,
  steeredAngle,
  tunedMultipliers,
  tuningFor,
  updatePlaces,
  type Drivetrain,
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
import { CarPreview } from './CarPreview.js';
import { createGlbRig, loadCarModels } from './CarModels.js';
import { ParticlePool } from './Particles.js';
import { SkidMarks } from './SkidMarks.js';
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
  | 'shop'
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
  /** 'race' = track-space laps; 'free' = planar free roam on the same track. */
  mode: 'race' | 'free';
}

const DEFAULT_CONFIG: RaceConfig = {
  trackId: 'canyon',
  carIndex: 0,
  laps: 3,
  bots: 4,
  nitroEnabled: true,
  mode: 'race',
};

function clamp(v: number, lo: number, hi: number): number {
  return v < lo ? lo : v > hi ? hi : v;
}

interface CarVisual {
  rig: CarRig;
  topSpeed: number;
  seed: number;
  exhaustOffset: THREE.Vector3;
  /** Accumulated wheel rotation, advanced only on the wheel clock's steps. */
  spin: number;
  /** Rear-axle wheel rotation (driven-axle slip makes it diverge from `spin`). */
  spinRear: number;
  drive: Drivetrain;
  /** Looseness 0..1 (the car's `drift` stat), for visual slip. */
  drift: number;
  // Sprung bodywork state (GTA IV-style roll/pitch/heave springs).
  roll: number;
  rollVel: number;
  pitch: number;
  pitchVel: number;
  heave: number;
  heaveVel: number;
  /** Smoothed longitudinal acceleration, m/s^2. */
  longA: number;
  /** Last skid-mark contact point per wheel [FL, FR, RL, RR], null when not locking. */
  skidPrev: Array<THREE.Vector3 | null>;
  prevSpeed: number;
  prevSlope: number;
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
  private readonly skidMarks: SkidMarks;
  private lastInput: DriveInput | null = null;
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
  /** The car on the hub screen, drawn with the racing mesh on its own canvas. */
  private hubPreview: CarPreview | null = null;
  private garagePreview: CarPreview | null = null;
  private readonly telemetry: Array<Record<string, number | string>> = [];
  private showTelemetry = false;
  /** Cached Blender car models by id, cloned for the hub and the grid. */
  private carModels = new Map<string, THREE.Object3D>();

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
  /** Garage focus car while tuning; -1 means the driver's current car. */
  private garageFocus = -1;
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
    const storedTrack = readStored('clay.track');
    this.meta = TRACKS.find((t) => t.id === storedTrack) ?? TRACKS[0]!;
    this.config = {
      ...this.config,
      trackId: this.meta.id,
      mode: readStored('clay.mode') === 'free' ? 'free' : 'race',
    };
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
    this.skidMarks = new SkidMarks(this.stage);
    this.stage.scene.add(this.skidMarks.object);

    this.hud = new Hud(
      uiRoot,
      (button, down) => this.input.setTouchButton(button, down),
      (v) => this.input.setTouchSteer(v),
    );
    this.hud.setMinimapTrack(this.profile);
    this.screens = new Screens(uiRoot);
    this.menu = new MainMenu(uiRoot);

    this.input.attach();
    this.input.onPause = () => this.togglePause();
    this.input.onRestart = () => this.restart();
    this.input.onMute = () => this.audio.setMuted(!this.audio.isMuted);
    this.input.onGearMode = (manual) => {
      this.hud.message(manual ? 'Manual gears' : 'Automatic gears', 'E/Q shift · T toggles', 1.4);
    };
    this.input.onAbsMode = (on) => {
      this.hud.message(on ? 'ABS on' : 'ABS off', on ? 'wheels will not lock' : 'axles can lock — brake gently', 1.4);
    };
    this.input.onTcsMode = (on) => {
      this.hud.message(on ? 'TCS on' : 'TCS off', on ? 'wheelspin limited' : 'driven wheels free to spin', 1.4);
    };
    this.input.onStabilityMode = (on) => {
      this.hud.message(on ? 'Stability on' : 'Stability off', on ? 'ESC yaw assist armed' : 'slides are yours alone', 1.4);
    };

    // Telemetry (plan Phase 9): every frame's physics state is recorded to a
    // ring buffer, exposed for CSV export in the console as
    // window.__kareraTelemetry, and overlaid with the ` key when wanted.
    const telemetryWindow = window as unknown as { __kareraTelemetry?: unknown };
    telemetryWindow.__kareraTelemetry = {
      samples: this.telemetry,
      csv: () => {
        const rows = this.telemetry;
        if (rows.length === 0) return '';
        const keys = Object.keys(rows[0]!);
        return [keys.join(','), ...rows.map((r) => keys.map((k) => String(r[k] ?? '')).join(','))].join('\n');
      },
      clear: () => {
        this.telemetry.length = 0;
      },
    };
    window.addEventListener('keydown', (e) => {
      if (e.code !== 'Backquote' || e.repeat) return;
      const t = e.target as HTMLElement | null;
      if (t && (t.tagName === 'INPUT' || t.tagName === 'TEXTAREA' || t.tagName === 'SELECT')) return;
      this.showTelemetry = !this.showTelemetry;
      if (!this.showTelemetry) this.hud.setPerf(null);
    });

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
    // The menu needs the profile list and the hero car before it can draw, so
    // this is the one place loading delays the first frame.
    const [, models] = await Promise.all([game.profiles.list(), loadCarModels()]);
    game.carModels = models;
    game.applyQuality(game.qualityChoice, false);
    // Login gate: on the profile server, a returning browser with a live
    // session goes straight to the hub; everyone else logs in first.
    // Local/offline mode has no accounts, so it keeps the instant picker.
    const needsLogin =
      game.profiles.mode === 'server' &&
      game.profiles.profiles.length > 0 &&
      !game.profiles.hasSession();
    if (needsLogin) {
      game.driver = null;
      void game.showProfiles();
    } else {
      game.driver = game.profiles.selected;
      game.showTitle();
    }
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

  /** Switches track: profile, scene contents and minimap all follow. */
  private setTrack(id: string): void {
    const def = TRACKS.find((t) => t.id === id);
    if (!def || def.id === this.meta.id) return;
    this.meta = def;
    this.profile = getTrack(def.id);
    this.config = { ...this.config, trackId: def.id };
    try {
      localStorage.setItem('clay.track', def.id);
    } catch {
      // Storage blocked. The choice holds for this session.
    }
    this.buildWorld();
    this.hud.setMinimapTrack(this.profile);
  }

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
    // A rebuilt world follows the current phase: menus never show the track
    // (e.g. switching track from the hub must not put the circuit behind it).
    this.setWorldVisible(this.isRacePhase());
  }

  private hideScreens(): void {
    this.screens.hide();
    this.menu.hide();
    this.disposeHubPreview();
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
        selectedTrackId: this.config.trackId,
        selectedMode: this.config.mode,
      },
      {
        onTrack: (id) => {
          this.setTrack(id);
          this.showTitle();
        },
        onMode: (mode) => {
          this.config = { ...this.config, mode };
          try {
            localStorage.setItem('clay.mode', mode);
          } catch {
            // Storage blocked. The choice holds for this session.
          }
          this.showTitle();
        },
        onPlay: () => this.playFromMenu(),
        onGarage: () => this.startFromMenu(),
        onShop: () => this.showShop(),
        onProfiles: () => void this.showProfiles(),
        onHowTo: () => this.menu.showHowTo(() => this.showTitle()),
        // The select already shows the choice; redrawing the hub here would only
        // close the settings sheet it was changed in.
        onQuality: (tier) => this.applyQuality(tier, false),
        onMute: (muted) => this.audio.setMuted(muted),
        onLogout: () => {
          this.profiles.logout();
          this.driver = null;
          void this.showProfiles();
        },
        onSetPassword: async (password) => {
          try {
            this.driver = await this.profiles.setPassword(password);
            return null;
          } catch (err) {
            return err instanceof Error ? err.message : 'That password did not save.';
          }
        },
        onCarCanvas: (canvas) => this.mountHubPreview(canvas),
      },
    );
  }

  /**
   * Draws the profile's current car on the hub canvas with `createCarMesh`, the
   * same builder the race uses, so the menu cannot show a car the grid does not.
   */
  private mountHubPreview(canvas: HTMLCanvasElement): void {
    this.disposeHubPreview();
    const stats = carStats(carIndexById(this.driver?.carId ?? STARTER_CAR));
    try {
      this.hubPreview = new CarPreview(canvas, this.tex, stats, this.carModels.get(stats.id));
    } catch (err) {
      // A second GL context can fail on a weak device; the hub still works.
      console.warn('[hub] car preview unavailable:', (err as Error).message);
      this.hubPreview = null;
    }
  }

  /**
   * Draws the garage-focused car on the podium canvas: same builders as the
   * hub and the grid, with the car's fitted tuning and custom paint applied
   * (Blender GLB cars keep their factory finish, like the race rigs).
   */
  private mountGaragePreview(canvas: HTMLCanvasElement, carIndex: number): void {
    this.disposeHubPreview();
    const base = carStats(carIndex);
    const entry = this.driver ? tuningFor(this.driver, base.id) : undefined;
    const mult = entry ? tunedMultipliers(entry) : undefined;
    const stats = {
      ...base,
      topSpeed: base.topSpeed * (mult?.topSpeed ?? 1),
      accel: base.accel * (mult?.accel ?? 1),
      grip: base.grip * (mult?.grip ?? 1),
      bodyColor: entry?.paint && !this.carModels.has(base.id) ? entry.paint : base.bodyColor,
    };
    try {
      this.garagePreview = new CarPreview(canvas, this.tex, stats, this.carModels.get(base.id));
    } catch (err) {
      console.warn('[garage] car preview unavailable:', (err as Error).message);
      this.garagePreview = null;
    }
  }

  private disposeHubPreview(): void {
    this.hubPreview?.dispose();
    this.hubPreview = null;
    this.garagePreview?.dispose();
    this.garagePreview = null;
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

  /**
   * Play from the hub: straight into a race, in the car the profile says is in
   * use. No garage detour, because the hub already showed that car.
   */
  private playFromMenu(): void {
    const driver = this.driver;
    if (!driver) {
      void this.showProfiles();
      return;
    }
    const owned = ownedCarIds(driver);
    const wanted = carIndexById(driver.carId);
    this.config = {
      ...this.config,
      carIndex: owned.includes(CARS[wanted]!.id) ? wanted : carIndexById(STARTER_CAR),
    };
    void this.audio.start();
    this.startRace();
  }

  private async showProfiles(): Promise<void> {
    this.setPhase('profiles');
    this.hud.setLive(false);
    this.screens.hide();
    this.disposeHubPreview();
    await this.profiles.list();
    // Deliberately no auto-select here: at the login gate the driver stays
    // null until a password checks out (or a passwordless driver is picked).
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
        onLogin: async (id, password) => {
          try {
            this.driver = await this.profiles.login(id, password);
            void this.audio.start();
            this.showTitle();
            return null;
          } catch (err) {
            return err instanceof Error ? err.message : 'Wrong driver or password.';
          }
        },
        onCreate: async (name, password) => {
          try {
            this.driver = await this.profiles.create(name, password);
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
    this.disposeHubPreview();

    const driver = this.driver;
    if (!driver) {
      void this.showProfiles();
      return;
    }

    const owned = ownedCarIds(driver);
    const wanted = carIndexById(driver.carId);
    // A saved car that is somehow not in the garage falls back to the starter
    // rather than starting a race the rules say cannot happen.
    const driverIndex = owned.includes(CARS[wanted]!.id) ? wanted : carIndexById(STARTER_CAR);
    const focus =
      this.garageFocus >= 0 && owned.includes(CARS[this.garageFocus]!.id)
        ? this.garageFocus
        : driverIndex;
    this.config = { ...this.config, carIndex: driverIndex };
    this.screens.setSelectedCar(focus);

    this.screens.showGarage(this.meta, this.profile.length, {
      driver,
      selectedCar: focus,
      // Picking a car in All Cars makes it the CURRENT car: persisted on the
      // profile, so the main-menu hub (and every race) uses it from now on.
      onPick: (idx) => {
        this.garageFocus = idx;
        const carId = CARS[idx]!.id;
        void this.profiles
          .setCar(carId)
          .then((updated) => {
            this.driver = updated;
            this.config = { ...this.config, carIndex: idx };
            this.showGarage();
          })
          .catch((err: unknown) => {
            const status = (err as { status?: number })?.status;
            if (status === 401) {
              // Login session expired (e.g. server restarted): the car did
              // NOT change — send the driver back to log in, then they can
              // pick again with a live session.
              this.driver = null;
              void this.showProfiles();
              return;
            }
            this.showGarage();
            const el = document.querySelector('[data-tune-error]');
            if (el) el.textContent = 'Could not make that your current car — try again.';
          });
      },
      onGarageCanvas: (canvas) => this.mountGaragePreview(canvas, focus),
      onUpgrade: async (carId, kind) => {
        try {
          this.driver = await this.profiles.upgrade(carId, kind);
          this.garageFocus = carIndexById(carId);
          this.showGarage();
          return null;
        } catch (err) {
          return err instanceof Error ? err.message : 'That upgrade did not go through.';
        }
      },
      onPaint: async (carId, color) => {
        try {
          this.driver = await this.profiles.paint(carId, color);
          this.garageFocus = carIndexById(carId);
          this.showGarage();
          return null;
        } catch (err) {
          return err instanceof Error ? err.message : 'That paint did not save.';
        }
      },
      onStart: (chosen) => {
        this.config = { ...this.config, carIndex: chosen };
        void this.audio.start();
        this.startRace();
      },
      onShop: () => this.showShop(),
      onBack: () => this.showTitle(),
    });
  }

  /**
   * The shop. Buying goes through the profile service, which asks the server and
   * falls back to the same shared rules offline; either way the screen redraws
   * from the profile that comes back, never from a locally guessed balance.
   */
  private showShop(): void {
    const driver = this.driver;
    if (!driver) {
      void this.showProfiles();
      return;
    }
    this.setPhase('shop');
    this.hud.setLive(false);
    this.menu.hide();
    this.disposeHubPreview();

    this.screens.setShopSelected(driver.carId);
    this.screens.showShop({
      driver,
      onBuy: async (carId) => {
        try {
          const updated = await this.profiles.buy(carId);
          this.driver = updated;
          this.config = { ...this.config, carIndex: carIndexById(updated.carId) };
          this.screens.setSelectedCar(this.config.carIndex);
          // Bought: straight into the garage with the new car selected.
          this.showGarage();
          return null;
        } catch (err) {
          return err instanceof Error ? err.message : 'That purchase did not go through.';
        }
      },
      onGarage: () => this.showGarage(),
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
    this.skidMarks.clear();

    // Remember the car for the next session. Fire and forget: a race must start
    // even when the profile server has gone quiet.
    void this.profiles.setCar(CARS[this.config.carIndex]!.id).catch(() => undefined);

    this.session = new SoloSession({
      profile: this.profile,
      carIndex: this.config.carIndex,
      laps: this.config.laps,
      bots: this.config.bots,
      nitroEnabled: this.config.nitroEnabled,
      playerName: this.driver?.name ?? 'You',
      // The player always drives with planar free physics (can turn around,
      // camera follows the car); Race mode just enforces laps on top of it.
      free: true,
      roam: this.config.mode === 'free',
    });
    // Grid places for the countdown HUD (sim places only update while racing).
    updatePlaces(this.session.cars);

    for (let i = 0; i < this.session.cars.length; i++) {
      const car = this.session.cars[i]!;
      const stats = carStats(car.carIndex);
      let rigStats = stats;
      if (car.id === this.session.playerId && this.driver) {
        const entry = tuningFor(this.driver, stats.id);
        car.tuned = tunedMultipliers(entry);
        if (entry.paint && !this.carModels.has(stats.id)) {
          rigStats = { ...stats, bodyColor: entry.paint };
        }
      }
      const glb = this.carModels.get(stats.id);
      const rig = glb
        ? createGlbRig(glb, this.stage)
        : createCarMesh(this.stage, this.tex, rigStats);
      this.stage.scene.add(rig.root);
      this.visuals.set(car.id, {
        rig,
        topSpeed: stats.topSpeed * (car.tuned?.topSpeed ?? 1),
        seed: i * 1.37,
        exhaustOffset: new THREE.Vector3(0, 0.5, -2.1),
        spin: 0,
        spinRear: 0,
        drive: stats.drive,
        drift: stats.drift,
        roll: 0,
        rollVel: 0,
        pitch: 0,
        pitchVel: 0,
        heave: 0,
        heaveVel: 0,
        longA: 0,
        prevSpeed: 0,
        prevSlope: 0,
        skidPrev: [null, null, null, null],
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
    this.particles.clear();
    this.skidMarks.clear();
    this.session = null;
  }

  private isRacePhase(): boolean {
    return (
      this.phase === 'countdown' ||
      this.phase === 'racing' ||
      this.phase === 'paused' ||
      this.phase === 'finished' ||
      this.phase === 'results'
    );
  }

  /**
   * The race world (track, sky, effects) is only visible during a race.
   * Menus sit over a clean backdrop instead of the live circuit — most
   * visibly after Esc → Main Menu, where the chase camera used to leave
   * the track staring through the hub.
   */
  private setWorldVisible(visible: boolean): void {
    if (this.track) this.track.group.visible = visible;
    if (this.sky) this.sky.visible = visible;
    this.particles.object.visible = visible;
    this.skidMarks.object.visible = visible;
    this.stage.renderer.setClearColor(visible ? 0x140f0c : 0x241610, 1);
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
    this.setWorldVisible(this.isRacePhase());
    if (phase === 'countdown') {
      this.hud.message('3', 'lights out in a moment', 0.9);
      this.audio.blip(420, 0.1, 0.1);
    }
  }

  private cameraTarget(car: CarState) {
    // Free roam: the camera follows the car's own heading, not the track's,
    // so U-turns swing the chase view around with the car.
    if (car.id === this.session?.playerId) {
      const free = this.session.freePose?.();
      if (free) return { x: free.x, y: free.y, z: free.z, heading: free.heading, speed: Math.abs(car.speed) };
    }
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
    // The hub car has its own canvas above the game; only one of them draws at a
    // time because the preview exists only while the hub is open.
    this.hubPreview?.render();
    this.garagePreview?.render();

    this.sampleTelemetry();
    if (this.showTelemetry && this.session) {
      const fc = this.session.freeState?.();
      const p = this.session.player;
      this.hud.setPerf(
        fc
          ? `tel ${Math.round(Math.abs(p.speed) * 3.6)} km/h · latG ${((p.speed * fc.yawRate) / 9.81).toFixed(2)} · yaw ${fc.yawRate.toFixed(2)} · slip ${((fc.slipAngle * 180) / Math.PI).toFixed(0)}° · F ${fc.frontSurface} μ${fc.frontMu.toFixed(2)} · R ${fc.rearSurface} μ${fc.rearMu.toFixed(2)} · sat ${fc.frontSat.toFixed(2)}/${fc.rearSat.toFixed(2)}`
          : '',
      );
    } else if (this.showPerf) this.reportPerf(dt);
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
      : {
          steer: 0,
          throttle: 0,
          brake: 0,
          nitro: false,
          handbrake: false,
          rearBrake: false,
          shift: 0,
          manualGears: false,
          abs: true,
          tcs: true,
          stability: true,
        };
    if (driving && this.autodrive) {
      const bot = botInput(
        this.session.player,
        {
          profile: this.profile,
          cars: this.session.cars,
          laps: this.config.laps,
          nitroEnabled: this.config.nitroEnabled,
        },
        BOT_TIERS.ace,
      );
      input = {
        ...bot,
        handbrake: false,
        rearBrake: bot.brake > 0,
        shift: 0,
        manualGears: false,
        abs: true,
      };
    }
    this.lastInput = input;
    this.session.setInput(input);

    // The simulation only runs once the race is live. Stepping during the
    // 3-2-1 count let the bots launch before GO while the player was held.
    if (driving) {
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
    } else {
      this.accumulator = 0;
    }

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

    const sdt = Math.min(dt, 1 / 30);

    for (const car of this.session.cars) {
      const visual = this.visuals.get(car.id);
      if (!visual) continue;
      const free =
        car.id === this.session.playerId ? this.session.freePose?.() : undefined;
      const pose = free ?? carPose(this.profile, car.s, car.laneX);
      const root = visual.rig.root;
      const speedT = Math.min(1, Math.abs(car.speed) / visual.topSpeed);

      // GTA IV-style sprung bodywork: roll, pitch and heave are underdamped
      // springs chasing lateral/longitudinal acceleration and slope change,
      // so the shell leans, dives and squats with a soft overshoot and settle
      // instead of snapping to a posed angle.
      if (sdt > 0) {
        const latTarget = clamp(car.laneVel * car.speed * 0.0016, -0.17, 0.17);
        visual.rollVel += ((latTarget - visual.roll) * 38 - visual.rollVel * 8.2) * sdt;
        visual.roll += visual.rollVel * sdt;

        const instA = (car.speed - visual.prevSpeed) / sdt;
        visual.longA += (instA - visual.longA) * Math.min(1, sdt * 7);
        // Brake dive with ~30% anti-dive geometry: longitudinal braking
        // pitch is reduced, acceleration squat is not.
        const diveFactor = visual.longA < 0 ? 0.7 : 1;
        const pitchTarget =
          clamp(-visual.longA * 0.0062 * diveFactor, -0.075, 0.075) - (car.nitroActive ? 0.015 : 0);
        visual.pitchVel += ((pitchTarget - visual.pitch) * 30 - visual.pitchVel * 7.4) * sdt;
        visual.pitch += visual.pitchVel * sdt;

        const slopeRate = (pose.slope - visual.prevSlope) * car.speed;
        const heaveTarget = clamp(-slopeRate * 0.007, -0.05, 0.07);
        visual.heaveVel += ((heaveTarget - visual.heave) * 22 - visual.heaveVel * 6.5) * sdt;
        visual.heave += visual.heaveVel * sdt;
      }
      visual.prevSpeed = car.speed;
      visual.prevSlope = pose.slope;

      // Drift pose: the nose yaws into the slide, growing with lateral
      // velocity and the car's looseness, fading in with speed.
      const slipYaw = clamp(car.laneVel * 0.05 * (0.5 + visual.drift), -0.12, 0.12) * speedT;
      root.position.set(pose.x, pose.y, pose.z);
      root.rotation.order = 'YXZ';
      root.rotation.y = pose.heading + slipYaw;
      root.rotation.x = -Math.atan(pose.slope);

      const bounce =
        (0.012 + speedT * 0.035) * (0.6 + speedT) * (car.zone === 'offroad' ? 1.9 : 1);
      const wobble = Math.sin(stepTime * 7.3 + visual.seed * 6.2);
      const body = visual.rig.body;
      body.position.y = Math.abs(wobble) * bounce + visual.heave;
      const bodySign = visual.rig.flipBodyPitchRoll ? -1 : 1;
      body.rotation.z = (visual.roll + wobble * 0.006) * bodySign;
      body.rotation.x = (visual.pitch - wobble * 0.012 * speedT) * bodySign;

      // Front wheels turn with the driver; lock falls away at speed, like the
      // steering authority in the simulation.
      visual.rig.setSteerAngle?.(steeredAngle(car.steer, car.speed));

      // Wheel spin advances only on the wheel clock's steps, so it reads as
      // stop-motion rather than a smooth blur. Driven axles spin faster than
      // road speed under launch/slide (wheelspin), by drivetrain.
      if (this.wheelClock.advanced) {
        const stepDt = 1 / 15;
        const freeSlip = car.wheelSlip ?? 0;
        const launch = clamp(visual.longA, 0, 10) * 0.7 * (Math.abs(car.speed) < 16 ? 1 : 0.3);
        const slideSpin = Math.max(0, Math.abs(car.laneVel) - 1.35) * 4;
        const extra = freeSlip > 0.01 ? freeSlip * 9 : launch + slideSpin;
        const frontExtra = visual.drive === 'r' ? 0 : extra;
        const rearExtra = visual.drive === 'f' ? 0 : extra;
        visual.spin += ((car.speed + frontExtra) * stepDt) / visual.rig.wheelRadius;
        visual.spinRear += ((car.speed + rearExtra) * stepDt) / visual.rig.wheelRadius;
      }
      visual.rig.setWheelAngle(-visual.spin, -visual.spinRear);

      // Skid marks: lay segments at wheels that are locking under hard
      // braking (front pedal / rear pedal / handbrake) or sliding saturated.
      {
        const absSpeed = Math.abs(car.speed);
        let frontLock = false;
        let rearLock = false;
        if (car.id === this.session.playerId && this.lastInput) {
          const inp = this.lastInput;
          frontLock =
            absSpeed > 6 &&
            (car.frontLocked || inp.handbrake || (inp.brake > 0.65 && !inp.abs));
          rearLock =
            absSpeed > 6 &&
            (car.rearLocked || inp.handbrake || (inp.rearBrake && !inp.abs) || (car.rearSat ?? 0) > 0.95);
          if ((car.frontSat ?? 0) > 1.15) frontLock = true;
        } else {
          // Bots run ABS: their wheels only mark when an axle actually locks
          // or the rear breaks away in a slide.
          frontLock = car.frontLocked === true;
          rearLock = car.rearLocked === true || (Math.abs(car.laneVel) > 2.2 && absSpeed > 6);
        }
        const locking = [frontLock, frontLock, rearLock, rearLock];
        if (locking.some(Boolean)) {
          root.updateMatrixWorld(true);
          const offsets: Array<[number, number]> = [
            [-0.78, 1.3],
            [0.78, 1.3],
            [-0.78, -1.3],
            [0.78, -1.3],
          ];
          for (let w = 0; w < 4; w++) {
            if (!locking[w]) {
              visual.skidPrev[w] = null;
              continue;
            }
            const [ox, oz] = offsets[w]!;
            const wp = new THREE.Vector3(ox, 0, oz);
            root.localToWorld(wp);
            const prev = visual.skidPrev[w];
            if (prev && wp.distanceTo(prev) > 0.35) this.skidMarks.addSegment(prev, wp);
            visual.skidPrev[w] = wp;
          }
        } else {
          visual.skidPrev = [null, null, null, null];
        }
      }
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

        // Driven-wheel smoke: only the wheels that are actually spinning up.
        const slip = Math.max(
          car.wheelSlip ?? 0,
          (car.rearSat ?? 0) > 0.95 ? 0.85 : 0,
          Math.abs(car.laneVel) > 1.5 && car.speed > 4 ? 0.7 : 0,
        );
        if (slip > 0.45 && Math.abs(car.speed) > 2 && Math.random() < 0.75) {
          const driven: Array<[number, number]> = [];
          if (visual.drive !== 'f') driven.push([-0.8, -1.35], [0.8, -1.35]);
          if (visual.drive !== 'r') driven.push([-0.8, 1.35], [0.8, 1.35]);
          const pick = driven[Math.floor(Math.random() * driven.length)]!;
          const wp = new THREE.Vector3(pick[0], 0.25, pick[1]);
          root.localToWorld(wp);
          this.particles.spawn(
            wp.x,
            wp.y,
            wp.z,
            (Math.random() - 0.5) * 1.5,
            1.2 + Math.random(),
            (Math.random() - 0.5) * 1.5,
            0.3 + Math.random() * 0.25,
            0.55,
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

  /** Records one telemetry sample per frame (plan Phase 9 ring buffer). */
  private sampleTelemetry(): void {
    const fc = this.session?.freeState?.();
    if (!fc) return;
    this.telemetry.push({
      t: this.raceTime.toFixed(3),
      speed: fc.speed.toFixed(2),
      latG: ((fc.speed * fc.yawRate) / 9.81).toFixed(3),
      yawRate: fc.yawRate.toFixed(3),
      slipDeg: ((fc.slipAngle * 180) / Math.PI).toFixed(1),
      rpm01: fc.rpm01.toFixed(3),
      gear: fc.gear,
      frontSat: fc.frontSat.toFixed(3),
      rearSat: fc.rearSat.toFixed(3),
      wheelSlip: fc.wheelSlip.toFixed(3),
      brakeTemp: fc.brakeTemp.toFixed(3),
      frontSurface: fc.frontSurface,
      rearSurface: fc.rearSurface,
      frontMu: fc.frontMu.toFixed(2),
      rearMu: fc.rearMu.toFixed(2),
      zone: fc.zone,
    });
    if (this.telemetry.length > 3600) this.telemetry.splice(0, this.telemetry.length - 3600);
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
      wrongWay: this.session.wrongWay?.() ?? false,
      gearText: p.gear < 0 ? 'R' : String(p.gear),
      rpm01: p.rpm01 ?? 0.12,
      // Sim revs are normalised (0.12 = idle, 1 = redline); map onto this
      // car's real idle/redline for the tachometer dial.
      rpmValue:
        stats.idleRpm +
        Math.max(0, Math.min(1, ((p.rpm01 ?? 0.12) - 0.12) / 0.88)) * (stats.redlineRpm - stats.idleRpm),
      redline01: stats.redlineRpm / 8000,
      drift: (() => {
        const latMps = this.session.free
          ? Math.abs(p.laneVel)
          : Math.abs(p.laneVel) * this.profile.def.halfWidth;
        const beta = Math.atan2(latMps, Math.max(Math.abs(p.speed), 0.001));
        return Math.abs(p.speed) > 8 && beta > 0.32;
      })(),
    });
    this.hud.drawMinimap(
      this.session.cars.map((c) => {
        const pose = carPose(this.profile, c.s, c.laneX);
        return { x: pose.x, z: pose.z, you: c.id === this.session!.playerId };
      }),
    );
  }

  private updateAudio(): void {
    if (!this.session) return;
    const p = this.session.player;
    const stats = carStats(p.carIndex);
    const rpm = Math.max(0, Math.min(1, p.rpm01 ?? Math.min(1, p.speed / stats.topSpeed)));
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
    const payout = racePayout(result);
    this.screens.showResults(rows, {
      onRestart: () => this.startRace(),
      onMenu: () => this.showGarage(),
      payout,
      // The same rule the server applies, so the number on screen is the number
      // that lands in the wallet a moment later.
      balance: (this.driver?.money ?? 0) + payout,
    });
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
    this.disposeHubPreview();
    this.clearRace();
    this.particles.dispose();
    this.skidMarks.dispose();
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
