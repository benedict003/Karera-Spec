/**
 * The race simulation. One pure step function drives the server, the client's
 * local prediction and the bots, so there is only ever one set of rules.
 *
 * Everything is in track space: `s` is metres travelled (monotonic, never
 * wrapped) and `laneX` is the lateral offset in road half-widths, where -1 and
 * +1 are the kerbs. Nothing here knows about matrices or render order.
 */

import { carStats } from './cars.js';
import { isInPit, isRefuelZone, wrapDistance, type TrackProfile, type PitLane } from './track.js';

export const TUNING = {
  /** Fixed step. Both client and server run exactly this. */
  dt: 1 / 60,
  /** Kerb line in lane units. */
  roadEdge: 1.0,
  /** Outer edge of a pit lane, in lane units. */
  pitOuter: 1.45,
  /** Solid barrier. Hitting it costs speed and knocks the car back. */
  wall: 1.55,
  /** A car body, in metres, for contact tests along s. */
  carLength: 4.6,
  /** Body half width in lane units, for contact tests across laneX. */
  carHalfWidth: 0.36,

  /** Lane acceleration per unit of grip, lane/s^2. */
  steerAccel: 11.5,
  /** Lane velocity damping, 1/s. Sets how quickly a swerve settles. */
  laneDamp: 7.2,
  /** How fast the steer input reaches the wheels, 1/s. */
  steerRate: 9.0,
  /** Speed at which steering reaches full authority. */
  steerFullSpeed: 10,
  /** Outward push in a corner. Multiplies curvature * v^2 / halfWidth. */
  centrifugal: 0.34,
  /** Lateral m/s^2 available per unit grip. Sets the corner speed limit. */
  lateralGrip: 20.0,
  /** How hard excess corner speed is scrubbed, 1/s. */
  cornerScrub: 2.4,

  /** m/s^2 lost to rolling resistance at speed. */
  rollResist: 0.018,
  /** m/s^2 of engine braking when coasting. */
  coastBrake: 2.6,
  /** Extra drag off the road, 1/s. */
  offroadDrag: 0.5,
  /** Speed cap off the road, as a share of the car's top speed. */
  offroadSpeedCap: 0.46,
  /** Throttle authority left when the tank is dry. */
  dryThrottle: 0.32,

  /** Seconds a nitro charge burns. */
  nitroDuration: 1.5,
  /** Extra m/s^2 while burning. */
  nitroAccel: 7.0,
  /** Fuel used per second at idle. */
  fuelIdle: 0.17,
  /** Litres per second added in the pit lane. */
  refuelRate: 11.0,
  /** Largest lane step per tick, so a laggy input cannot teleport a car. */
  maxLaneStepPerTick: 0.09,

  /** Draft window behind another car, metres. */
  draftBehind: 3.0,
  draftAhead: 26.0,
  draftLane: 0.5,
  draftAccel: 1.18,
  draftDrag: 0.55,

  /** Seconds between bump impulses for the same pair. */
  bumpCooldown: 0.28,
} as const;

export interface CarInput {
  /** -1 left, +1 right. */
  steer: number;
  /** 0..1 */
  throttle: number;
  /** 0..1 */
  brake: number;
  nitro: boolean;
}

export const IDLE_INPUT: CarInput = { steer: 0, throttle: 0, brake: 0, nitro: false };

export type RacePhase = 'lobby' | 'select' | 'countdown' | 'racing' | 'results';

export interface CarState {
  id: string;
  name: string;
  carIndex: number;
  /** Metres travelled. Monotonic. Lap is derived from it. */
  s: number;
  /** Lateral offset in half-widths. */
  laneX: number;
  laneVel: number;
  speed: number;
  steer: number;
  fuel: number;
  nitroCharges: number;
  nitroTimer: number;
  /** True while nitro is actually burning this tick. */
  nitroActive: boolean;
  lap: number;
  /** Race clock when the current lap started, for lap splits. */
  lapStart: number;
  bestLap: number;
  finished: boolean;
  finishTime: number;
  place: number;
  /** Zone the car is in this tick. */
  zone: 'road' | 'offroad' | 'pit' | 'wall';
  pitId: number;
  refuelProgress: number;
  drafting: boolean;
  bumpCooldown: number;
  /** Seconds since the last bump, for the visual shake. */
  bumpFlash: number;
  isBot: boolean;
  connected: boolean;
  carLength: number;
}

export type RaceEvent =
  | { kind: 'lap'; id: string; lap: number; time: number }
  | { kind: 'finish'; id: string; place: number; time: number }
  | { kind: 'bump'; a: string; b: string; strength: number }
  | { kind: 'pit'; id: string; state: 'enter' | 'refuel' | 'leave' }
  | { kind: 'nitro'; id: string; on: boolean }
  | { kind: 'dry'; id: string };

export function createCar(
  id: string,
  name: string,
  carIndex: number,
  s = 0,
  laneX = 0,
  isBot = false,
): CarState {
  const stats = carStats(carIndex);
  return {
    id,
    name,
    carIndex,
    s,
    laneX,
    laneVel: 0,
    speed: 0,
    steer: 0,
    fuel: stats.fuelCapacity,
    nitroCharges: stats.nitroCharges,
    nitroTimer: 0,
    nitroActive: false,
    lap: 0,
    lapStart: 0,
    bestLap: 0,
    finished: false,
    finishTime: 0,
    place: 0,
    zone: 'road',
    pitId: -1,
    refuelProgress: 0,
    drafting: false,
    bumpCooldown: 0,
    bumpFlash: 0,
    isBot,
    connected: true,
    carLength: TUNING.carLength,
  };
}

export function lapOf(s: number, length: number): number {
  return Math.floor(Math.max(0, s) / length);
}

export function lateralDistanceMeters(laneX: number, halfWidth: number): number {
  return laneX * halfWidth;
}

function clamp(v: number, lo: number, hi: number): number {
  return v < lo ? lo : v > hi ? hi : v;
}

function pitFor(profile: TrackProfile, s: number): PitLane | null {
  return isInPit(profile, s);
}

/**
 * Advance one car by `dt`. Returns nothing; pushes events into `out`.
 * Pure with respect to everything outside `car`.
 */
function stepCar(
  car: CarState,
  input: CarInput,
  profile: TrackProfile,
  dt: number,
  raceTime: number,
  out: RaceEvent[],
  nitroEnabled: boolean,
  laps: number,
): void {
  const stats = carStats(car.carIndex);

  if (car.bumpCooldown > 0) car.bumpCooldown = Math.max(0, car.bumpCooldown - dt);
  if (car.bumpFlash > 0) car.bumpFlash = Math.max(0, car.bumpFlash - dt);

  // --- steering -----------------------------------------------------------
  const steerTarget = clamp(input.steer, -1, 1);
  car.steer += (steerTarget - car.steer) * Math.min(1, TUNING.steerRate * dt);

  const speedFactor = clamp(car.speed / TUNING.steerFullSpeed, 0, 1);
  const authority = stats.grip * TUNING.steerAccel * speedFactor;
  car.laneVel += car.steer * authority * dt;
  car.laneVel -= car.laneVel * TUNING.laneDamp * dt;

  // --- nitro --------------------------------------------------------------
  const wantNitro = nitroEnabled && input.nitro && !car.finished;
  if (wantNitro && car.nitroTimer <= 0 && car.nitroCharges > 0 && car.fuel > 0.3) {
    car.nitroCharges -= 1;
    car.nitroTimer = TUNING.nitroDuration;
    out.push({ kind: 'nitro', id: car.id, on: true });
  }
  if (car.nitroTimer > 0) {
    car.nitroTimer = Math.max(0, car.nitroTimer - dt);
    if (car.nitroTimer === 0) out.push({ kind: 'nitro', id: car.id, on: false });
  }
  car.nitroActive = car.nitroTimer > 0 && car.fuel > 0;

  // --- longitudinal -------------------------------------------------------
  const dry = car.fuel <= 0;
  const throttle = clamp(input.throttle, 0, 1) * (dry ? TUNING.dryThrottle : 1);
  const brake = clamp(input.brake, 0, 1);

  let top = stats.topSpeed * (car.nitroActive ? 1 + stats.nitroBoost / stats.topSpeed : 1);
  if (car.drafting) top *= 1.02;
  if (dry) top *= 0.55;

  const r = clamp(car.speed / top, 0, 1);
  let accel = stats.accel * throttle * (1 - r * r);
  if (car.nitroActive) accel += TUNING.nitroAccel;
  if (car.drafting) accel *= TUNING.draftAccel;
  if (car.zone === 'offroad') accel *= 0.55;

  if (brake > 0) accel -= stats.brake * brake;
  else if (throttle < 0.05) accel -= TUNING.coastBrake;

  accel -= car.speed * TUNING.rollResist;

  car.speed = Math.max(0, car.speed + accel * dt);
  if (car.speed > top) car.speed += (top - car.speed) * Math.min(1, 3.0 * dt);

  // --- corner speed limit -------------------------------------------------
  const u = wrapDistance(car.s, profile.length);
  const idx = Math.min(profile.count - 1, Math.max(0, Math.round(u / profile.ds) % profile.count));
  const curvature = profile.curvature[idx]!;
  const halfWidth = profile.halfWidth[idx]!;
  const absCurv = Math.abs(curvature);
  if (absCurv > 1e-4) {
    const cornerLimit = Math.sqrt((TUNING.lateralGrip * stats.grip) / absCurv);
    const excess = car.speed - cornerLimit;
    if (excess > 0) car.speed -= excess * Math.min(1, TUNING.cornerScrub * dt);
  }

  // Centrifugal push, outward from the corner.
  car.laneVel -= (curvature * car.speed * car.speed * TUNING.centrifugal) / halfWidth * dt;

  // --- lateral integration ------------------------------------------------
  const beforeX = car.laneX;
  car.laneX += car.laneVel * dt;
  const stepSize = car.laneX - beforeX;
  if (Math.abs(stepSize) > TUNING.maxLaneStepPerTick) {
    car.laneX = beforeX + Math.sign(stepSize) * TUNING.maxLaneStepPerTick;
    car.laneVel *= 0.5;
  }

  // --- zone ---------------------------------------------------------------
  const pit = pitFor(profile, car.s);
  car.pitId = -1;
  let zone: CarState['zone'] = 'road';
  const sideDist = pit ? car.laneX * pit.side : 0;
  if (pit && sideDist >= TUNING.roadEdge && sideDist <= TUNING.pitOuter) {
    zone = 'pit';
    car.pitId = 1;
  } else if (Math.abs(car.laneX) > TUNING.roadEdge) {
    zone = 'offroad';
  }

  if (Math.abs(car.laneX) >= TUNING.wall) {
    car.laneX = Math.sign(car.laneX) * TUNING.wall;
    car.laneVel = -car.laneVel * 0.25;
    car.speed *= 1 - Math.min(0.5, 1.6 * dt);
    zone = 'wall';
  }
  const prevZone = car.zone;
  car.zone = zone;

  if (zone === 'offroad') {
    // A cap reads as "you are losing time" instead of the crawl a hard drag
    // produces, which used to pin a car at walking pace with no way out.
    const cap = stats.topSpeed * TUNING.offroadSpeedCap;
    if (car.speed > cap) car.speed -= (car.speed - cap) * Math.min(1, 2.4 * dt);
    car.speed -= car.speed * TUNING.offroadDrag * dt;
    car.laneVel *= 1 - 2.0 * dt;
  }

  // --- pit stop -----------------------------------------------------------
  const wasPit = prevZone === 'pit';
  const canRefuel = zone === 'pit' && pit !== null && isRefuelZone(profile, car.s);
  if (zone === 'pit' && pit) {
    if (!wasPit) out.push({ kind: 'pit', id: car.id, state: 'enter' });
    if (canRefuel && car.speed <= pit.speedLimit && car.fuel < stats.fuelCapacity - 0.01) {
      car.fuel = Math.min(stats.fuelCapacity, car.fuel + TUNING.refuelRate * dt);
    }
    car.refuelProgress = car.fuel / stats.fuelCapacity;
    car.speed = Math.min(car.speed, pit.speedLimit * 1.2);
  } else if (wasPit) {
    out.push({ kind: 'pit', id: car.id, state: 'leave' });
    car.refuelProgress = car.fuel / stats.fuelCapacity;
  } else {
    car.refuelProgress = car.fuel / stats.fuelCapacity;
  }

  // --- fuel ---------------------------------------------------------------
  if (!car.finished) {
    const burn = TUNING.fuelIdle + stats.fuelBurn * throttle;
    const before = car.fuel;
    car.fuel = Math.max(0, car.fuel - burn * dt);
    if (before > 0 && car.fuel === 0) out.push({ kind: 'dry', id: car.id });
  }

  // --- advance along the track -------------------------------------------
  car.s += car.speed * dt;
  const lap = lapOf(car.s, profile.length);
  if (lap !== car.lap) {
    car.lap = lap;
    if (lap > 0 && !car.finished) {
      const split = car.lapStart > 0 ? raceTime - car.lapStart : raceTime;
      car.lapStart = raceTime;
      if (split > 1 && (car.bestLap === 0 || split < car.bestLap)) car.bestLap = split;
      out.push({ kind: 'lap', id: car.id, lap, time: split });
    }
  }
  const target = laps * profile.length;
  if (!car.finished && car.s >= target) {
    car.finished = true;
    car.finishTime = raceTime;
    out.push({ kind: 'finish', id: car.id, place: 0, time: raceTime });
  }
}

/**
 * Advance the whole field. `inputs` is keyed by car id. Missing inputs are idle.
 */
export function stepRace(
  cars: CarState[],
  inputs: Record<string, CarInput>,
  profile: TrackProfile,
  dt: number,
  opts: { nitroEnabled: boolean; laps: number; raceTime: number },
): RaceEvent[] {
  const events: RaceEvent[] = [];

  // Drafting is decided before the step so both cars see the same picture.
  for (const car of cars) {
    car.drafting = false;
    for (const other of cars) {
      if (other === car) continue;
      const ahead = other.s - car.s;
      if (ahead > TUNING.draftBehind && ahead < TUNING.draftAhead) {
        if (Math.abs(other.laneX - car.laneX) < TUNING.draftLane) {
          car.drafting = true;
          break;
        }
      }
    }
  }

  for (const car of cars) {
    const input = inputs[car.id] ?? IDLE_INPUT;
    stepCar(car, input, profile, dt, opts.raceTime, events, opts.nitroEnabled, opts.laps);
  }

  resolveContacts(cars, events);
  updatePlaces(cars);
  return events;
}

/**
 * AABB contact in (s, laneX) space. Cheap, and enough for an arcade bump: the
 * cars separate laterally and both lose a little speed.
 */
function resolveContacts(cars: CarState[], out: RaceEvent[]): void {
  for (let i = 0; i < cars.length; i++) {
    for (let j = i + 1; j < cars.length; j++) {
      const a = cars[i]!;
      const b = cars[j]!;
      const ds = Math.abs(b.s - a.s);
      if (ds > TUNING.carLength) continue;
      const dl = b.laneX - a.laneX;
      const overlap = TUNING.carHalfWidth * 2 - Math.abs(dl);
      if (overlap <= 0) continue;

      const dir = dl === 0 ? (a.s < b.s ? -1 : 1) : Math.sign(dl);

      const ma = carStats(a.carIndex).mass;
      const mb = carStats(b.carIndex).mass;
      const shareA = mb / (ma + mb);
      const shareB = ma / (ma + mb);

      a.laneX -= dir * overlap * 0.5 * shareA;
      b.laneX += dir * overlap * 0.5 * shareB;
      a.laneVel -= dir * 0.35 * shareA;
      b.laneVel += dir * 0.35 * shareB;

      if (a.bumpCooldown <= 0 && b.bumpCooldown <= 0) {
        const strength = Math.min(1, 0.35 + Math.abs(a.speed - b.speed) / 30);
        a.speed *= 0.97;
        b.speed *= 0.97;
        a.bumpCooldown = TUNING.bumpCooldown;
        b.bumpCooldown = TUNING.bumpCooldown;
        a.bumpFlash = 0.25;
        b.bumpFlash = 0.25;
        out.push({ kind: 'bump', a: a.id, b: b.id, strength });
      }
    }
  }
}

/** Finishers first by time, then everyone else by distance covered. */
export function updatePlaces(cars: CarState[]): void {
  const order = cars.slice().sort((a, b) => {
    if (a.finished && b.finished) return a.finishTime - b.finishTime;
    if (a.finished) return -1;
    if (b.finished) return 1;
    return b.s - a.s;
  });
  for (let i = 0; i < order.length; i++) order[i]!.place = i + 1;
}

/**
 * Grid slot in track space. Negative `s` parks the car behind the start line,
 * so crossing it the first time is lap 1 and the race distance stays exact.
 */
export function gridSlot(slot: number): { s: number; laneX: number } {
  const row = Math.floor(slot / 2);
  const side = slot % 2 === 0 ? -0.42 : 0.42;
  const back = 8 + row * 9;
  return { s: -back, laneX: side };
}
