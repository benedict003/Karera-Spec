/**
 * Colyseus state schema. This is the only thing that crosses the wire on a
 * patch, so it stays flat, numeric and small: 20 Hz across 8 cars is about
 * 320 bytes per patch.
 *
 * The server's own simulation state lives in `RaceRoom` as plain objects from
 * `@clay/shared`. This schema is a projection of it, never the source of truth.
 */

import { MapSchema, Schema, type } from '@colyseus/schema';

export class CarView extends Schema {
  @type('number') s = 0;
  @type('number') laneX = 0;
  @type('number') speed = 0;
  @type('number') steer = 0;
  @type('uint8') nitroCharges = 0;
  @type('number') fuel = 0;
  @type('uint8') lap = 0;
  @type('uint8') place = 0;
  @type('uint8') carIndex = 0;
  @type('string') name = '';
  @type('string') carId = '';
  @type('boolean') finished = false;
  @type('boolean') isBot = false;
  @type('boolean') connected = true;
  @type('number') bestLap = 0;
  /** 0 road, 1 offroad, 2 pit, 3 wall. Mirrors CarState['zone']. */
  @type('uint8') zone = 0;
  @type('boolean') drafting = false;
}

export class RaceState extends Schema {
  /** 0 lobby, 1 car select, 2 countdown, 3 racing, 4 results. */
  @type('uint8') phase = 0;
  @type('number') countdown = 0;
  @type('number') raceTime = 0;
  @type('string') trackId = '';
  @type('uint8') laps = 3;
  @type('boolean') nitroEnabled = true;
  @type('string') hostId = '';
  @type('uint8') humanCount = 0;
  @type({ map: CarView }) cars = new MapSchema<CarView>();
}

export const PHASE_CODE = {
  lobby: 0,
  select: 1,
  countdown: 2,
  racing: 3,
  results: 4,
} as const;

export type PhaseName = keyof typeof PHASE_CODE;

export function phaseName(code: number): PhaseName {
  const found = (Object.keys(PHASE_CODE) as PhaseName[]).find((k) => PHASE_CODE[k] === code);
  return found ?? 'lobby';
}

export const ZONE_CODE: Record<string, number> = {
  road: 0,
  offroad: 1,
  pit: 2,
  wall: 3,
};
