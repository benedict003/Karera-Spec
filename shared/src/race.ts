/**
 * The race simulation. One pure step function drives the server, the client's
 * local prediction and the bots, so there is only ever one set of rules.
 *
 * Everything is in track space: `s` is metres travelled (monotonic, never
 * wrapped) and `laneX` is the lateral offset in road half-widths, where -1 and
 * +1 are the kerbs. Nothing here knows about matrices or render order.
 */

import { carStats, type CarStats } from './cars.js';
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
  /**
   * Speed-sensitive steering (GTA IV-style): beyond low speed the effective
   * lock falls away with the square of speed, so the car understeers and
   * needs commitment rather than a yank. Scaled per car by `drift`: tail-happy
   * cars rotate willingly, planted cars push wide.
   */
  steerSpeedFalloff: 0.38,
  /** Speed where speed-sensitive falloff reaches half its coefficient. */
  steerRefSpeed: 32,
  /** Corner-limit change per unit of longitudinal weight transfer. */
  weightTransferGrip: 0.10,
  /** Lane velocity, per unit grip, where the car starts to slide. */
  slideThreshold: 1.55,
  /** m/s^2 scrubbed at full slide, scaled by speed. */
  slideScrub: 3.0,
  /** Outward push in a corner. Multiplies curvature * v^2 / halfWidth. */
  centrifugal: 0.34,
  /** Lateral m/s^2 available per unit grip. Sets the corner speed limit. */
  lateralGrip: 20.0,
  /** How hard excess corner speed is scrubbed, 1/s. */
  cornerScrub: 2.4,
  /** Steering authority kept on dirt (offroad), as a share of tarmac. */
  dirtGrip: 0.55,
  /** Lane settling kept on dirt: less damping, more slide. */
  dirtLaneDamp: 0.7,
  /** Corner-speed limit kept on dirt, as a share of tarmac. */
  dirtCornerGrip: 0.78,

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
  /** -1 left, +1 right (lane space). */
  steer: number;
  /** 0..1 */
  throttle: number;
  /** 0..1 */
  /** Front brake demand 0..1 (the S pedal). */
  brake: number;
  /**
   * Rear brake demand 0..1 (the Space pedal). Absent = linked to `brake`
   * (bots and legacy inputs brake 62% front / 38% rear together).
   */
  rearBrake?: number;
  /** Anti-lock braking. Absent = on. Off lets axles lock past their grip cap. */
  abs?: boolean;
  /** Traction control. Absent = on. Cuts drive torque at high wheel slip. */
  tcs?: boolean;
  /** Stability assist (ESC-lite yaw/sideslip damping). Absent = on. */
  stability?: boolean;
  nitro: boolean;
  /** Rear-axle handbrake: hard decel toward stop, looser settling. */
  handbrake?: boolean;
  /** Manual shift request this tick: -1 down, +1 up. Ignored in automatic mode. */
  shift?: number;
  /** True when the driver shifts gears themselves; absent = automatic. */
  manualGears?: boolean;
}

/**
 * One axle's braking force under the friction-circle cap. Demand beyond the
 * cap locks the wheel without ABS: force falls to ~65% of cap (kinetic
 * friction past the μ peak at 10–20% slip) and the axle stops steering, or
 * stops holding the rear down. With ABS the demand is clamped to the cap
 * (modulating around the peak) and the wheel never locks.
 */
export function brakeAxleForce(
  demand: number,
  cap: number,
  absOn: boolean,
): { force: number; locked: boolean } {
  if (demand <= cap) return { force: demand, locked: false };
  if (absOn) return { force: cap, locked: false };
  return { force: cap * 0.62, locked: true };
}

/** Brake fade factor from accumulated brake temperature (0 cold, 1 glowing). */
export function brakeFadeFactor(temp: number): number {
  const t = clamp((temp - 0.55) / 0.45, 0, 1);
  return 1 - 0.35 * t * t * (3 - 2 * t);
}

/** Gearbox state shared by the race and free-drive simulations. */
export interface GearboxState {
  /** Current forward gear 1..6 (free drive uses -1 for reverse). */
  gear: number;
  /** Engine speed within the gear, 0..1 (0.12 at idle). */
  rpm01: number;
  /** Seconds until the next shift may start (shift lag). */
  shiftTimer: number;
}

/** Top-speed fraction where each gear runs out (6 gears). */
export const GEAR_TOPS = [0.2, 0.36, 0.54, 0.72, 0.88, 1.0];
/** Engine torque multiplier per gear: lower gears punch harder. */
export const GEAR_TORQUE = [1.3, 1.18, 1.06, 0.97, 0.91, 0.86];

/**
 * Advances the gearbox one tick and returns the torque multiplier to apply
 * to engine acceleration this tick. Automatic mode upshifts at 92% of the
 * gear's range and downshifts at 38% (hysteresis, no hunting); manual mode
 * shifts only on request and bounces off the rev limiter at 97%.
 *
 * `throttle01` adds rev flare: at a standstill or low road speed the engine
 * revs toward the blip line under throttle (clutch/neutral behaviour), so
 * the tachometer needle responds to the pedal, not only to road speed. The
 * flare fades as the speed-based revs take over and peaks below the
 * upshift point, so it never triggers a false shift.
 */
export function stepGearbox(
  state: GearboxState,
  speed: number,
  topSpeed: number,
  manual: boolean,
  shiftReq: number,
  dt: number,
  throttle01 = 0,
): number {
  if (state.shiftTimer > 0) state.shiftTimer = Math.max(0, state.shiftTimer - dt);
  const gearIdx = Math.min(6, Math.max(1, Math.round(state.gear))) - 1;
  const frac = clamp(Math.abs(speed) / Math.max(topSpeed, 0.001), 0, 1.05);
  const speedRpm = 0.12 + 0.88 * (frac / GEAR_TOPS[gearIdx]!);
  const flareRoom = clamp(1 - (frac / GEAR_TOPS[gearIdx]!) * 1.3, 0, 1);
  const flareRpm = 0.12 + 0.88 * clamp(throttle01, 0, 1) * 0.65 * flareRoom;
  state.rpm01 = clamp(Math.max(speedRpm, flareRpm), 0, 1);
  state.gear = gearIdx + 1;

  if (state.shiftTimer <= 0) {
    if (manual) {
      if (shiftReq > 0 && state.gear < 6) {
        state.gear += 1;
        state.shiftTimer = 0.28;
      } else if (shiftReq < 0 && state.gear > 1) {
        state.gear -= 1;
        state.shiftTimer = 0.28;
      }
    } else {
      if (state.rpm01 >= 0.92 && state.gear < 6) {
        state.gear += 1;
        state.shiftTimer = 0.28;
      } else if (state.rpm01 <= 0.38 && state.gear > 1) {
        state.gear -= 1;
        state.shiftTimer = 0.28;
      }
    }
  }

  let torque = GEAR_TORQUE[Math.min(6, Math.max(1, state.gear)) - 1]!;
  if (state.shiftTimer > 0) torque *= 0.35;
  if (manual && state.rpm01 >= 0.97) torque *= 0.25;
  if (state.rpm01 <= 0.28 && state.gear > 1) torque *= 0.7;
  return torque;
}

/** A car's stats with its garage tuning multipliers applied (stock if none). */
export function effectiveStats(car: CarState): CarStats {
  const base = carStats(car.carIndex);
  if (!car.tuned) return base;
  return {
    ...base,
    topSpeed: base.topSpeed * car.tuned.topSpeed,
    accel: base.accel * car.tuned.accel,
    grip: base.grip * car.tuned.grip,
  };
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
  /** Garage tuning multipliers for this car. Absent = stock. */
  tuned?: { topSpeed: number; accel: number; grip: number; mass: number };
  /** Gearbox state (see stepGearbox). */
  gear: number;
  rpm01: number;
  shiftTimer: number;
  /** Brake heat 0..1; effectiveness fades as it climbs. */
  brakeTemp: number;
  /** Axle lockup flags from the last tick (prev-tick state at steering time). */
  frontLocked: boolean;
  rearLocked: boolean;
  /** Driven-wheel slip intensity mirrored from free drive (visuals). */
  wheelSlip?: number;
  /** Front/rear friction-circle saturation from free drive (visuals). */
  frontSat?: number;
  rearSat?: number;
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
    gear: 1,
    rpm01: 0.12,
    shiftTimer: 0,
    brakeTemp: 0,
    frontLocked: false,
    rearLocked: false,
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

/**
 * Steering authority (lane/s^2 per unit steer) at a given speed and
 * longitudinal weight transfer. One formula for the sim and the bots'
 * feed-forward, so a bot asks for exactly the lock the physics will deliver.
 * `transfer` is -1 under full braking (front loaded: more turn-in) to +1
 * under full acceleration (rear loaded: front light, less turn-in).
 */
export function steerAuthorityAt(stats: CarStats, speed: number, transfer = 0): number {
  const speedFactor = clamp(speed / TUNING.steerFullSpeed, 0, 1);
  const falloff = TUNING.steerSpeedFalloff * (1.3 - stats.drift);
  const speedAuthority = 1 / (1 + falloff * (speed / TUNING.steerRefSpeed) ** 2);
  const transferMod = 1 - 0.1 * Math.max(0, transfer) + 0.08 * Math.max(0, -transfer);
  return stats.grip * TUNING.steerAccel * speedFactor * speedAuthority * transferMod;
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
  const stats = effectiveStats(car);

  if (car.bumpCooldown > 0) car.bumpCooldown = Math.max(0, car.bumpCooldown - dt);
  if (car.bumpFlash > 0) car.bumpFlash = Math.max(0, car.bumpFlash - dt);

  // --- steering -----------------------------------------------------------
  const steerTarget = clamp(input.steer, -1, 1);
  car.steer += (steerTarget - car.steer) * Math.min(1, TUNING.steerRate * dt);

  // Longitudinal weight transfer, estimated from the pedals and the accel the
  // tapered curve will actually deliver this tick: accelerating loads the
  // rear axle and unloads the front; braking does the reverse.
  const rApprox = clamp(car.speed / stats.topSpeed, 0, 1);
  // Split braking: front pedal (S) carries 62% of brake force, rear pedal
  // (Space) 38%. Rear-only braking unloads the rear axle (trail-brake
  // rotation); front-only loads the nose (turn-in, then washout if locked).
  const frontBrake01 = clamp(input.brake, 0, 1);
  const rearBrake01 = clamp(input.rearBrake ?? input.brake, 0, 1);
  const brakeDecel01 = 0.62 * frontBrake01 + 0.38 * rearBrake01;
  const longAccelEst =
    clamp(input.throttle, 0, 1) * stats.accel * (1 - rApprox * rApprox) -
    brakeDecel01 * stats.brake;
  const transfer = clamp(longAccelEst / 8, -1, 1);

  // Dirt (offroad zone from last tick): far less steering bite.
  const dirt = car.zone === 'offroad';
  // Drivetrain balance: drive force spends lateral capacity at the driven
  // axle. RWD on power rotates (and slides sooner); FWD on power pushes
  // wide; AWD splits the difference.
  const power01 = clamp(input.throttle, 0, 1) * (1 - rApprox * rApprox);
  const drive = stats.drive;
  const driveAuthorityMod =
    drive === 'r'
      ? 1 + 0.1 * power01 - 0.06 * Math.max(0, -transfer)
      : drive === 'f'
        ? 1 - 0.2 * power01
        : 1 - 0.05 * power01;
  const slideDriveBoost =
    drive === 'r'
      ? 1 + 0.35 * power01 + 0.25 * Math.max(0, -transfer)
      : drive === 'f'
        ? 0.8
        : 0.95;
  const slideBoost =
    slideDriveBoost *
    (1 + 0.45 * rearBrake01 * clamp(car.speed / 20, 0, 1)) *
    (car.rearLocked ? 1.8 : 1);
  const authority =
    steerAuthorityAt(stats, car.speed, transfer) *
    driveAuthorityMod *
    (dirt ? TUNING.dirtGrip : 1) *
    (1 - 0.18 * frontBrake01 * clamp(car.speed / 30, 0, 1)) *
    (car.frontLocked ? 0.35 : 1);
  // Breakaway: past the slide threshold the tyres stop settling the car
  // promptly, so it carries lateral velocity and scrubs speed (below). Loose
  // cars (high `drift`) break away sooner and harder.
  const slide =
    clamp(
      (Math.abs(car.laneVel) - TUNING.slideThreshold * stats.grip) / (stats.grip * 1.4),
      0,
      1,
    ) *
    (0.45 + stats.drift) *
    slideBoost;
  const laneDampEff =
    TUNING.laneDamp *
    (1 - Math.min(0.5, slide * 0.45)) *
    (dirt ? TUNING.dirtLaneDamp : 1) *
    (input.handbrake ? 0.55 : 1);
  car.laneVel += car.steer * authority * dt;
  car.laneVel -= car.laneVel * laneDampEff * dt;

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

  let top = stats.topSpeed * (car.nitroActive ? 1 + stats.nitroBoost / stats.topSpeed : 1);
  if (car.drafting) top *= 1.02;
  if (dry) top *= 0.55;

  const r = clamp(car.speed / top, 0, 1);
  const gearTorque = stepGearbox(
    car,
    car.speed,
    top,
    input.manualGears === true,
    input.shift ?? 0,
    dt,
    throttle,
  );
  let accel = stats.accel * throttle * (1 - r * r) * gearTorque;
  if (car.nitroActive) accel += TUNING.nitroAccel;
  if (car.drafting) accel *= TUNING.draftAccel;
  if (car.zone === 'offroad') accel *= 0.55;

  // Launch traction: driven-axle load limits how much engine force reaches
  // the road from low speed. AWD puts it down best; FWD loses axle load as
  // transfer strafes rearward; RWD gains it.
  if (throttle > 0 && car.speed < 18) {
    const launch = dirt
      ? stats.drive === 'a'
        ? 0.95
        : stats.drive === 'r'
          ? 0.72
          : 0.58
      : stats.drive === 'a'
        ? 1
        : stats.drive === 'r'
          ? 0.92
          : 0.85;
    accel *= launch;
  }

  // Per-axle braking against grip caps (friction circle), with fade.
  {
    const frontLoad = clamp(0.5 - transfer * 0.22, 0.28, 0.75);
    const rearLoad = 1 - frontLoad;
    const mu = dirt ? 0.55 : 1;
    const heatEff = brakeFadeFactor(car.brakeTemp);
    const absOn = input.abs !== false;
    const frontDemand = stats.brake * 0.62 * frontBrake01 * heatEff;
    const rearShare = frontBrake01 > 0.05 ? 0.38 : 0.55;
    const rearDemand = stats.brake * rearShare * rearBrake01 * heatEff;
    const frontCap = stats.brake * stats.grip * mu * frontLoad * 1.24;
    const rearCap = stats.brake * stats.grip * mu * rearLoad * 1.24;
    const fRes = brakeAxleForce(frontDemand, frontCap, absOn);
    const rRes = brakeAxleForce(rearDemand, rearCap, absOn);
    car.frontLocked = fRes.locked;
    car.rearLocked = rRes.locked;
    if (brakeDecel01 > 0) accel -= fRes.force + rRes.force;
    else if (throttle < 0.05) accel -= TUNING.coastBrake;
    car.brakeTemp = clamp(
      car.brakeTemp +
        brakeDecel01 * clamp(car.speed / 40, 0, 1) * 0.55 * dt -
        (0.015 + car.speed * 0.0015) * dt,
      0,
      1,
    );
  }

  accel -= car.speed * TUNING.rollResist;

  car.speed = Math.max(0, car.speed + accel * dt);
  if (input.handbrake && car.speed > 0) {
    car.speed = Math.max(0, car.speed - 9 * dt);
  }
  if (car.speed > top) car.speed += (top - car.speed) * Math.min(1, 3.0 * dt);

  // --- corner speed limit -------------------------------------------------
  const u = wrapDistance(car.s, profile.length);
  const idx = Math.min(profile.count - 1, Math.max(0, Math.round(u / profile.ds) % profile.count));
  const curvature = profile.curvature[idx]!;
  const halfWidth = profile.halfWidth[idx]!;
  const absCurv = Math.abs(curvature);
  if (absCurv > 1e-4) {
    // Weight transfer moves the limit too: on the power the front is light
    // and the car pushes wide; trail-braking loads the front and bites.
    const driveCorner =
      stats.drive === 'r'
        ? 1 - 0.14 * Math.max(0, power01) + 0.05 * Math.max(0, -transfer)
        : stats.drive === 'f'
          ? 1 - 0.1 * Math.max(0, power01)
          : 1 - 0.05 * Math.max(0, power01);
    const cornerLimit =
      Math.sqrt((TUNING.lateralGrip * stats.grip) / absCurv) *
      (1 - TUNING.weightTransferGrip * transfer) *
      (dirt ? TUNING.dirtCornerGrip : 1) *
      driveCorner;
    const excess = car.speed - cornerLimit;
    if (excess > 0) car.speed -= excess * Math.min(1, TUNING.cornerScrub * dt);
  }

  // Sliding scrub: a car past breakaway pays speed for its angle.
  if (slide > 0.01) {
    car.speed = Math.max(0, car.speed - slide * TUNING.slideScrub * clamp(car.speed / 40, 0, 1) * dt);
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

      const ma = carStats(a.carIndex).mass * (a.tuned?.mass ?? 1);
      const mb = carStats(b.carIndex).mass * (b.tuned?.mass ?? 1);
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
