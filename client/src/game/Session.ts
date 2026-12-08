/**
 * A race session owns the authoritative car list and steps it. Solo does this
 * locally against bots; the networked session in phase 2 implements the same
 * interface, so the renderer never learns which one it has.
 */

import {
  BOT_TIERS,
  TUNING,
  botInput,
  createCar,
  gridSlot,
  stepRace,
  type CarInput,
  type CarState,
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
}

export interface RaceSession {
  readonly cars: CarState[];
  readonly playerId: string;
  readonly player: CarState;
  setInput(input: DriveInput): void;
  step(dt: number, raceTime: number): RaceEvent[];
}

export class SoloSession implements RaceSession {
  readonly cars: CarState[] = [];
  readonly player: CarState;
  readonly playerId = 'player';
  private input: DriveInput = { steer: 0, throttle: 0, brake: 0, nitro: false };
  private readonly profile: TrackProfile;
  private readonly laps: number;
  private readonly nitroEnabled: boolean;

  constructor(opts: SessionOptions) {
    this.profile = opts.profile;
    this.laps = opts.laps;
    this.nitroEnabled = opts.nitroEnabled;

    const slot0 = gridSlot(0);
    this.player = createCar(this.playerId, opts.playerName, opts.carIndex, slot0.s, slot0.laneX, false);
    this.cars.push(this.player);

    for (let i = 0; i < opts.bots; i++) {
      const slot = gridSlot(i + 1);
      // Bots cover the car classes so the field looks varied on the grid.
      const carIndex = (opts.carIndex + 1 + i) % 4;
      const bot = createCar(`bot${i}`, botName(i), carIndex, slot.s, slot.laneX, true);
      this.cars.push(bot);
    }
  }

  setInput(input: DriveInput): void {
    this.input = input;
  }

  step(dt: number, raceTime: number): RaceEvent[] {
    const inputs: Record<string, CarInput> = {
      [this.playerId]: {
        steer: this.input.steer,
        throttle: this.input.throttle,
        brake: this.input.brake,
        nitro: this.input.nitro,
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
}

const BOT_NAMES = ['Knead It', 'Slip Grip', 'Thumb War', 'Pinch Point', 'Roll Out', 'Smudge'];

function botName(i: number): string {
  return BOT_NAMES[i % BOT_NAMES.length]!;
}

export const FIXED_DT = TUNING.dt;
