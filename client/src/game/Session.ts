/**
 * A race session owns the authoritative car list and steps it. Solo does this
 * locally against bots; the networked session in phase 2 implements the same
 * interface, so the renderer never learns which one it has.
 */

import {
  BOT_TIERS,
  CARS,
  TUNING,
  botInput,
  carPose,
  createCar,
  createFreeCar,
  effectiveStats,
  frameAt,
  gridSlot,
  lapOf,
  stepFreeCar,
  stepRace,
  updatePlaces,
  type CarInput,
  type CarState,
  type FreeCarState,
  type RaceEvent,
  type TrackProfile,
} from '@clay/shared';
import type { DriveInput } from './Input.js';

export interface SessionOptions {
  profile: TrackProfile;
  carIndex: number;
  laps: number;
  bots: number;
  nitroEnabled: boolean;
  playerName: string;
  /** Player drives with planar free physics (both modes); bots keep racing. */
  free?: boolean;
  /** Free Roam: no lap finish for the player. Race mode enforces laps. */
  roam?: boolean;
}

export interface PlayerPoseLike {
  x: number;
  y: number;
  z: number;
  heading: number;
  slope: number;
}

export interface RaceSession {
  readonly cars: CarState[];
  readonly playerId: string;
  readonly player: CarState;
  readonly free?: boolean;
  freePose?(): PlayerPoseLike | undefined;
  freeState?(): FreeCarState | null;
  wrongWay?(): boolean;
  setInput(input: DriveInput): void;
  step(dt: number, raceTime: number): RaceEvent[];
}

export class SoloSession implements RaceSession {
  readonly cars: CarState[] = [];
  readonly player: CarState;
  readonly playerId = 'player';
  readonly free: boolean;
  readonly roam: boolean;
  private freeCar: FreeCarState | null = null;
  private input: DriveInput = {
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
  private readonly profile: TrackProfile;
  private readonly laps: number;
  private readonly nitroEnabled: boolean;

  constructor(opts: SessionOptions) {
    this.profile = opts.profile;
    this.laps = opts.laps;
    this.nitroEnabled = opts.nitroEnabled;

    this.free = opts.free === true;
    this.roam = opts.roam === true;
    const slot0 = gridSlot(0);
    this.player = createCar(this.playerId, opts.playerName, opts.carIndex, slot0.s, slot0.laneX, false);
    if (this.free) {
      this.freeCar = createFreeCar(opts.profile, opts.carIndex, slot0.s, slot0.laneX);
    }
    this.cars.push(this.player);

    for (let i = 0; i < opts.bots; i++) {
      const slot = gridSlot(i + 1);
      // Bots cover the whole catalogue so the field looks varied on the grid.
      const carIndex = (opts.carIndex + 1 + i) % CARS.length;
      const bot = createCar(`bot${i}`, botName(i), carIndex, slot.s, slot.laneX, true);
      this.cars.push(bot);
    }
  }

  setInput(input: DriveInput): void {
    this.input = input;
  }

  /** Full free-car state for telemetry/debug overlays (player car only). */
  freeState(): FreeCarState | null {
    return this.freeCar;
  }

  freePose(): PlayerPoseLike | undefined {
    if (!this.freeCar) return undefined;
    const fc = this.freeCar;
    const f = frameAt(this.profile, fc.s);
    const ahead = frameAt(this.profile, fc.s + 5);
    const behind = frameAt(this.profile, fc.s - 5);
    // Ground height follows the apron ribbon: road level on the road, then a
    // linear drop to the apron edge (1.6 m at lane 14) offroad. Using raw
    // road height offroad floated/sank the car relative to the visible dirt.
    const lane = Math.abs(fc.laneX);
    const drop = lane <= 1.16 ? 0 : 1.6 * Math.min(1, (lane - 1.16) / (14 - 1.16));
    const y = lane <= 1.16 ? f.y : f.y - 0.04 - drop;
    return { x: fc.x, y, z: fc.z, heading: fc.heading, slope: (ahead.y - behind.y) / 10 };
  }

  wrongWay(): boolean {
    return this.freeCar?.wrongWay ?? false;
  }

  step(dt: number, raceTime: number): RaceEvent[] {
    if (this.free && this.freeCar) return this.stepFree(dt, raceTime);

    const inputs: Record<string, CarInput> = {
      [this.playerId]: {
        steer: this.input.steer,
        throttle: this.input.throttle,
        brake: this.input.brake,
        nitro: this.input.nitro,
        handbrake: this.input.handbrake,
        rearBrake: this.input.rearBrake ? 1 : 0,
        abs: this.input.abs,
        shift: this.input.shift,
        manualGears: this.input.manualGears,
      },
    };

    for (let i = 1; i < this.cars.length; i++) {
      const bot = this.cars[i]!;
      const tier = i % 3 === 0 ? BOT_TIERS.ace : i % 3 === 1 ? BOT_TIERS.rival : BOT_TIERS.novice;
      inputs[bot.id] = botInput(
        bot,
        { profile: this.profile, cars: this.cars, laps: this.laps, nitroEnabled: this.nitroEnabled },
        tier,
      );
    }

    return stepRace(this.cars, inputs, this.profile, dt, {
      nitroEnabled: this.nitroEnabled,
      laps: this.laps,
      raceTime,
    });
  }

  private stepFree(dt: number, raceTime: number): RaceEvent[] {
    const fc = this.freeCar!;
    const events: RaceEvent[] = [];
    const bots = this.cars.slice(1);
    const inputs: Record<string, CarInput> = {};
    for (let i = 0; i < bots.length; i++) {
      const bot = bots[i]!;
      const tier = (i + 1) % 3 === 0 ? BOT_TIERS.ace : (i + 1) % 3 === 1 ? BOT_TIERS.rival : BOT_TIERS.novice;
      inputs[bot.id] = botInput(
        bot,
        {
          profile: this.profile,
          cars: this.cars,
          laps: this.roam ? 999 : this.laps,
          nitroEnabled: this.nitroEnabled,
        },
        tier,
      );
    }
    events.push(
      ...stepRace(bots, inputs, this.profile, dt, {
        nitroEnabled: this.nitroEnabled,
        laps: this.roam ? 999 : this.laps,
        raceTime,
      }),
    );

    stepFreeCar(
      fc,
      {
        steer: this.input.steer,
        throttle: this.input.throttle,
        brake: this.input.brake,
        nitro: this.input.nitro,
        handbrake: this.input.handbrake,
        rearBrake: this.input.rearBrake ? 1 : 0,
        abs: this.input.abs,
        shift: this.input.shift,
        manualGears: this.input.manualGears,
      },
      this.profile,
      effectiveStats(this.player),
      dt,
    );

    // World-space bumps against the rail-driven bots.
    for (const bot of bots) {
      const bp = carPose(this.profile, bot.s, bot.laneX);
      const dx = fc.x - bp.x;
      const dz = fc.z - bp.z;
      const d2 = dx * dx + dz * dz;
      if (d2 < 2.4 * 2.4 && d2 > 1e-6) {
        const d = Math.sqrt(d2);
        const nx = dx / d;
        const nz = dz / d;
        fc.x += nx * (2.4 - d);
        fc.z += nz * (2.4 - d);
        const vn = fc.vx * nx + fc.vz * nz;
        if (vn < 0) {
          fc.vx -= 1.6 * vn * nx;
          fc.vz -= 1.6 * vn * nz;
        }
        fc.bumpFlash = 0.25;
        events.push({ kind: 'bump', a: this.playerId, b: bot.id, strength: 0.6 });
      }
    }

    // Mirror the free state into the shared car record the HUD/render read.
    const p = this.player;
    p.s = fc.s;
    p.laneX = fc.laneX;
    p.laneVel = fc.lateralVel;
    p.speed = fc.speed;
    p.steer = fc.steer;
    p.fuel = fc.fuel;
    p.nitroCharges = fc.nitroCharges;
    p.nitroTimer = fc.nitroTimer;
    p.nitroActive = fc.nitroActive;
    p.zone = fc.zone;
    p.bumpFlash = fc.bumpFlash;
    p.wheelSlip = fc.wheelSlip;
    p.frontSat = fc.frontSat;
    p.rearSat = fc.rearSat;
    p.gear = fc.gear;
    p.rpm01 = fc.rpm01;
    p.shiftTimer = fc.shiftTimer;
    p.brakeTemp = fc.brakeTemp;
    p.frontLocked = fc.frontLocked;
    p.rearLocked = fc.rearLocked;
    p.lap = lapOf(fc.s, this.profile.length);
    if (!this.roam && !p.finished && fc.s >= this.laps * this.profile.length) {
      p.finished = true;
      p.finishTime = raceTime;
      events.push({ kind: 'finish', id: this.playerId, place: 0, time: raceTime });
    }
    updatePlaces(this.cars);
    return events;
  }
}

const BOT_NAMES = ['Knead It', 'Slip Grip', 'Thumb War', 'Pinch Point', 'Roll Out', 'Smudge'];

function botName(i: number): string {
  return BOT_NAMES[i % BOT_NAMES.length]!;
}

export const FIXED_DT = TUNING.dt;
