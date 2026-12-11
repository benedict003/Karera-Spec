/**
 * Free-drive physics: a planar car with a real velocity vector, used by the
 * solo Free Roam mode. The race sim stays in track space (s/laneX) where lap
 * logic is exact; free drive trades that for a heading the player owns:
 * U-turns anywhere, reverse gear, handbrake slides, and offroad wandering.
 *
 * Progress (`s`, `laneX`) is still derived by projecting the car onto the
 * track spline every tick, so the minimap, pit lane, zones and wrong-way
 * detection all read the same track data as race mode.
 */

import { carStats, type CarStats } from './cars.js';
import { frameAt, isInPit, isRefuelZone, wrapDistance, type TrackProfile } from './track.js';
import { brakeFadeFactor, stepGearbox, type CarInput } from './race.js';

export const FREE_TUNING = {
  /** Lateral velocity decay on tarmac, 1/s. */
  roadLatGrip: 9.0,
  /** Lateral velocity decay on dirt. Lower = slides further. */
  dirtLatGrip: 4.2,
  /** Lateral decay while the handbrake is held (locked rear axle, ~kinetic). */
  handbrakeLatGrip: 1.15,
  /** m/s^2 of reverse acceleration when braking from a standstill. */
  reverseAccel: 5.5,
  /** Reverse speed cap, m/s. */
  reverseMax: 12,
  /**
   * Handbrake deceleration toward a stop, m/s^2. A locked rear axle mostly
   * slides sideways (kinetic friction along the velocity vector), so forward
   * scrub is moderate — the car rotates around its velocity instead of
   * stopping dead, which is what makes a handbrake drift sustainable.
   */
  handbrakeDecel: 4.2,
  /** Wheelbase for the bicycle yaw model, metres. */
  wheelbase: 2.6,
  /** Gravity fraction felt through the road slope. */
  slopeGravity: 0.55,
  /** Soft boundary: beyond this many lanes from the centreline the world pushes back. */
  boundLane: 6,
  /** Hard boundary: beyond this, respawn on the centreline. */
  respawnLane: 14,
} as const;

/**
 * Road-wheel lock (radians) available at a given speed: generous lock for
 * parking manoeuvres fading to a small high-speed lock. Shared with the
 * client so the rendered front wheels match the physics steering.
 */
export function roadWheelLock(speed: number): number {
  return 0.52 / (1 + (Math.abs(speed) / 14.5) ** 2) + 0.05;
}

/**
 * Driver steer input (-1..1) shaped into a road-wheel angle: a progressive
 * curve (fine control near centre, full lock at the ends — the linearity
 * shaping arcade steering uses) times the speed-sensitive lock above.
 */
export function steeredAngle(steer: number, speed: number): number {
  const s = clamp(steer, -1, 1);
  return Math.sign(s) * Math.pow(Math.abs(s), 1.2) * roadWheelLock(speed);
}

/**
 * Surface database (per-axle sampling): effective grip mu, rolling
 * resistance and drive efficiency per ground type. Offroad ground differs
 * per circuit — canyon sand, coast gravel, peaks grass.
 */
export interface SurfaceProps {
  id: 'road' | 'pit' | 'gravel' | 'grass' | 'sand';
  /** Friction coefficient multiplier on the car's grip stat. */
  mu: number;
  /** Rolling-resistance multiplier vs tarmac. */
  rolling: number;
  /** Fraction of drive force the surface lets through. */
  driveEff: number;
  /** Lateral velocity decay base (cornering-stiffness stand-in), 1/s. */
  latGrip: number;
}

export const SURFACES: Record<SurfaceProps['id'], SurfaceProps> = {
  road: { id: 'road', mu: 1, rolling: 1, driveEff: 1, latGrip: FREE_TUNING.roadLatGrip },
  pit: { id: 'pit', mu: 1, rolling: 1, driveEff: 1, latGrip: FREE_TUNING.roadLatGrip },
  gravel: { id: 'gravel', mu: 0.62, rolling: 1.5, driveEff: 0.85, latGrip: 5.2 },
  grass: { id: 'grass', mu: 0.48, rolling: 1.9, driveEff: 0.78, latGrip: 4.4 },
  sand: { id: 'sand', mu: 0.38, rolling: 2.3, driveEff: 0.68, latGrip: 3.6 },
};

function offroadSurface(trackId: string): SurfaceProps {
  return trackId === 'canyon' ? SURFACES.sand : trackId === 'peaks' ? SURFACES.grass : SURFACES.gravel;
}

export interface FreeCarState {
  /** World position on the ground plane. */
  x: number;
  z: number;
  /** Car heading, atan2 convention matching the track (rotation.y). */
  heading: number;
  /** World velocity. */
  vx: number;
  vz: number;
  /** Smoothed steer, lane-space sign (matches race inputs). */
  steer: number;
  /** Forward speed along the car's heading (signed; negative is reverse). */
  speed: number;
  /** Lateral velocity relative to the car's heading. */
  lateralVel: number;
  /** Track-space projection: metres travelled (unwrapped) and lane units. */
  s: number;
  laneX: number;
  zone: 'road' | 'offroad' | 'pit';
  fuel: number;
  nitroCharges: number;
  nitroTimer: number;
  nitroActive: boolean;
  /** Moving against the track's direction of travel. */
  wrongWay: boolean;
  /** Per-axle friction-circle saturation 0..1.4 (visuals + tests). */
  frontSat: number;
  rearSat: number;
  /** Surface grip sampled under each axle this tick (telemetry + tests). */
  frontMu: number;
  rearMu: number;
  frontSurface: string;
  rearSurface: string;
  /** Driven-wheel slip intensity 0..1.4 (wheelspin visuals/smoke). */
  wheelSlip: number;
  /** Gearbox: -1 reverse, 1..6 forward. */
  gear: number;
  rpm01: number;
  shiftTimer: number;
  /** Brake heat 0..1 and axle lockup flags from the last tick. */
  brakeTemp: number;
  frontLocked: boolean;
  rearLocked: boolean;
  /** Sustained-lock timers (ABS cycling must not trip the lock flags). */
  lockTimeF: number;
  lockTimeR: number;
  /** Current yaw rate (inertia-smoothed), rad/s. */
  yawRate: number;
  /** Body sideslip angle: velocity direction vs heading, radians. */
  slipAngle: number;
  /** Rear-axle slip angle estimate (Pacejka falloff input), radians. */
  rearSlipAngle: number;
  /** Reverse engaged by a fresh front-pedal press at a standstill. */
  reverseEngaged: boolean;
  /** Seconds left of stability-assist suppression after a handbrake pull. */
  assistSuppress: number;
  /** Previous tick's front brake demand (pedal edge detection). */
  prevFrontBrake: number;
  /** Per-wheel spin (rad/s) FL/FR/RL/RR and suspension compression (m). */
  wheelSpin: number[];
  wheelComp: number[];
  /** Chassis vertical state driving suspension loads. */
  chassisY: number;
  chassisVy: number;
  /** Chassis pitch (nose-up positive) from suspension moments. */
  chassisPitch: number;
  chassisPitchVel: number;
  /** Previous tick chassis accelerations (heading frame) for load transfer. */
  prevLongA: number;
  prevLatA: number;
  bumpFlash: number;
  /** Nearest track sample (float index) the projection is anchored to. */
  idxFloat: number;
}

function clamp(v: number, lo: number, hi: number): number {
  return v < lo ? lo : v > hi ? hi : v;
}

function wrapAngle(a: number): number {
  while (a > Math.PI) a -= Math.PI * 2;
  while (a < -Math.PI) a += Math.PI * 2;
  return a;
}

export function createFreeCar(
  profile: TrackProfile,
  carIndex: number,
  s0: number,
  laneX0: number,
): FreeCarState {
  const stats = carStats(carIndex);
  const f = frameAt(profile, s0);
  return {
    x: f.x + f.rx * laneX0 * f.halfWidth,
    z: f.z + f.rz * laneX0 * f.halfWidth,
    heading: f.heading,
    vx: 0,
    vz: 0,
    steer: 0,
    speed: 0,
    lateralVel: 0,
    s: s0,
    laneX: laneX0,
    zone: 'road',
    fuel: stats.fuelCapacity,
    nitroCharges: stats.nitroCharges,
    nitroTimer: 0,
    nitroActive: false,
    wrongWay: false,
    frontSat: 0,
    rearSat: 0,
    frontMu: 1,
    rearMu: 1,
    frontSurface: 'road',
    rearSurface: 'road',
    wheelSlip: 0,
    gear: 1,
    rpm01: 0.12,
    shiftTimer: 0,
    brakeTemp: 0,
    frontLocked: false,
    rearLocked: false,
    lockTimeF: 0,
    lockTimeR: 0,
    yawRate: 0,
    slipAngle: 0,
    rearSlipAngle: 0,
    reverseEngaged: false,
    assistSuppress: 0,
    prevFrontBrake: 0,
    wheelSpin: [0, 0, 0, 0],
    wheelComp: [0.09, 0.09, 0.09, 0.09],
    chassisY: f.y + 0.51,
    chassisVy: 0,
    chassisPitch: Math.atan(
      (frameAt(profile, s0 + profile.ds).y - frameAt(profile, s0 - profile.ds).y) /
        (2 * profile.ds),
    ),
    chassisPitchVel: 0,
    prevLongA: 0,
    prevLatA: 0,
    bumpFlash: 0,
    idxFloat: ((wrapDistance(s0, profile.length) / profile.ds) % profile.count + profile.count) % profile.count,
  };
}

/** Nearest track sample index to (x,z), searching around the last known one. */
function nearestIndex(p: TrackProfile, x: number, z: number, last: number): number {
  const count = p.count;
  const window = 90;
  let best = ((Math.round(last) % count) + count) % count;
  let bestD = Infinity;
  let atEdge = false;
  for (let o = -window; o <= window; o++) {
    const i = (((best + o) % count) + count) % count;
    const dx = x - p.x[i]!;
    const dz = z - p.z[i]!;
    const d = dx * dx + dz * dz;
    if (d < bestD) {
      bestD = d;
      best = i;
      atEdge = Math.abs(o) >= window;
    }
  }
  if (atEdge) {
    // Teleported or spun far out: fall back to a full scan.
    for (let i = 0; i < count; i++) {
      const dx = x - p.x[i]!;
      const dz = z - p.z[i]!;
      const d = dx * dx + dz * dz;
      if (d < bestD) {
        bestD = d;
        best = i;
      }
    }
  }
  return best;
}

/** Surface under a point, sampled per axle so straddling the edge splits grip. */
function surfaceAt(profile: TrackProfile, x: number, z: number, hint: number): SurfaceProps {
  const idx = nearestIndex(profile, x, z, hint);
  const f = frameAt(profile, idx * profile.ds);
  const lat = ((x - f.x) * f.rx + (z - f.z) * f.rz) / Math.max(1, f.halfWidth);
  const along = (x - f.x) * f.fx + (z - f.z) * f.fz;
  const pit = isInPit(profile, idx * profile.ds + along);
  if (pit && lat * pit.side >= 0.95 && lat * pit.side <= 1.55) return SURFACES.pit;
  if (Math.abs(lat) <= 1.02) return SURFACES.road;
  return offroadSurface(profile.def.id);
}

/**
 * Advances the free car one tick. `stats` should already have tuning applied
 * (see `effectiveStats` in race.ts, minus mass which free drive does not use).
 */
export function stepFreeCar(
  car: FreeCarState,
  input: CarInput,
  profile: TrackProfile,
  stats: CarStats,
  dt: number,
): void {
  const handbrake = input.handbrake === true;
  if (car.bumpFlash > 0) car.bumpFlash = Math.max(0, car.bumpFlash - dt);
  // A handbrake pull is a deliberate drift initiation: suppress the
  // stability assist briefly after release so it never fights the slide
  // the driver just asked for (it re-arms once the car straightens out).
  if (handbrake) car.assistSuppress = 1.6;
  else if (car.assistSuppress > 0) car.assistSuppress = Math.max(0, car.assistSuppress - dt);

  // --- projection onto the track (zone, surface, progress) ------------------
  const idx = nearestIndex(profile, car.x, car.z, car.idxFloat);
  const f = frameAt(profile, idx * profile.ds);
  const along = (car.x - f.x) * f.fx + (car.z - f.z) * f.fz;
  const lat = (car.x - f.x) * f.rx + (car.z - f.z) * f.rz;
  const idxFloatNow = idx + along / profile.ds;
  let dIdx = idxFloatNow - car.idxFloat;
  const half = profile.count / 2;
  if (dIdx > half) dIdx -= profile.count;
  if (dIdx < -half) dIdx += profile.count;
  if (Math.abs(dIdx) > 120) {
    // Arm switch (cut across the infield to another part of the loop): resync
    // progress to the nearest lap of the new anchor instead of accumulating
    // a teleport jump.
    const wrappedS = idxFloatNow * profile.ds;
    const laps = Math.round((car.s - wrappedS) / profile.length);
    car.s = wrappedS + laps * profile.length;
  } else {
    // Progress can never advance faster than the car actually travels.
    const speedNow = Math.hypot(car.vx, car.vz);
    const maxDelta = (speedNow * dt * 2.5) / profile.ds + 1;
    dIdx = clamp(dIdx, -maxDelta, maxDelta);
    car.s += dIdx * profile.ds;
  }
  car.idxFloat = idxFloatNow;
  const halfWidth = Math.max(1, f.halfWidth);
  car.laneX = lat / halfWidth;

  const wrappedS = wrapDistance(car.s, profile.length);
  const pit = isInPit(profile, car.s);
  let zone: FreeCarState['zone'] = 'road';
  if (pit && car.laneX * pit.side >= 0.95 && car.laneX * pit.side <= 1.55) {
    zone = 'pit';
  } else if (Math.abs(car.laneX) > 1.02) {
    zone = 'offroad';
  }
  car.zone = zone;

  // Per-axle surface sampling: front and rear tyres each see the ground
  // under them (plan Phase 5 — split-friction surfaces split the grip).
  const hsx = Math.sin(car.heading);
  const hsz = Math.cos(car.heading);
  const frontSurf = surfaceAt(profile, car.x + hsx * 1.3, car.z + hsz * 1.3, idx);
  const rearSurf = surfaceAt(profile, car.x - hsx * 1.3, car.z - hsz * 1.3, idx);
  car.frontMu = frontSurf.mu;
  car.rearMu = rearSurf.mu;
  car.frontSurface = frontSurf.id;
  car.rearSurface = rearSurf.id;
  const muSurfAvg = (frontSurf.mu + rearSurf.mu) / 2;

  const slope =
    (frameAt(profile, car.s + profile.ds).y - frameAt(profile, car.s - profile.ds).y) /
    (2 * profile.ds);

  // --- steering -------------------------------------------------------------
  // Smoothed like a real steering rack: quick at low speed (parking-lot
  // flicks), damped at high speed so keyboard taps don't twitch the car at
  // autobahn velocity (speed-sensitive steering, Forza-style).
  const steerTarget = clamp(input.steer, -1, 1);
  const steerRate = 11 - 6 * clamp(Math.abs(car.speed) / Math.max(stats.topSpeed, 1), 0, 1);
  car.steer += (steerTarget - car.steer) * Math.min(1, steerRate * dt);

  // --- nitro ----------------------------------------------------------------
  if (input.nitro && car.nitroTimer <= 0 && car.nitroCharges > 0 && car.fuel > 0.3) {
    car.nitroCharges -= 1;
    car.nitroTimer = 1.5;
  }
  if (car.nitroTimer > 0) car.nitroTimer = Math.max(0, car.nitroTimer - dt);
  car.nitroActive = car.nitroTimer > 0 && car.fuel > 0;

  // --- velocity decomposition (inertia lives here) ---------------------------
  const fx = Math.sin(car.heading);
  const fz = Math.cos(car.heading);
  const rx = Math.cos(car.heading);
  const rz = -Math.sin(car.heading);
  let vf = car.vx * fx + car.vz * fz;
  let vl = car.vx * rx + car.vz * rz;

  // --- longitudinal forces ----------------------------------------------------
  const dry = car.fuel <= 0;
  const throttle = clamp(input.throttle, 0, 1) * (dry ? 0.32 : 1);
  const brake = clamp(input.brake, 0, 1); // front pedal (S), also the reverse trigger
  const rearBrake01 = clamp(input.rearBrake ?? input.brake, 0, 1); // Space pedal
  const top = stats.topSpeed * (car.nitroActive ? 1 + stats.nitroBoost / stats.topSpeed : 1);
  const r = clamp(Math.abs(vf) / Math.max(top, 0.001), 0, 1);
  // Downforce grows with speed^2 up to the car's profile strength.
  const dfMul = 1 + stats.downforce * clamp((Math.abs(vf) / Math.max(top, 1)) ** 2, 0, 1) * 0.3;

  // Gearbox: reverse is its own gear; forward gears shift automatically
  // unless the driver took manual control (input.manualGears).
  let gearTorque = 1;
  if (vf < -0.5) {
    car.gear = -1;
    car.rpm01 = clamp(0.12 + 0.88 * (Math.abs(vf) / FREE_TUNING.reverseMax), 0, 1);
  } else {
    gearTorque = stepGearbox(car, vf, top, input.manualGears === true, input.shift ?? 0, dt, throttle);
  }

  // Reverse engages only on a fresh front-pedal press at a standstill.
  // Holding S down through a stop must simply stop (the old behaviour
  // creeped into reverse the moment speed fell below the crawl threshold).
  if (brake < 0.05) car.reverseEngaged = false;
  else if (!car.reverseEngaged && car.prevFrontBrake < 0.05 && Math.abs(vf) < 0.8) {
    car.reverseEngaged = true;
  }
  car.prevFrontBrake = brake;

  // --- wheel torque requests (per-wheel motor/brake torque, N at contact) ---
  const mass = stats.mass;
  const drive = stats.drive;
  const frontShare = drive === 'f' ? 1 : drive === 'a' ? 0.6 : 0;
  const rearShare = drive === 'r' ? 1 : drive === 'a' ? 0.4 : 0;
  // Total drive force demand from the engine/gearbox curve; the wheel model
  // below turns it into per-wheel torque and lets tyre grip arbitrate.
  let driveForceN = 0;
  if (throttle > 0) driveForceN = stats.accel * mass * throttle * (1 - r * r) * gearTorque;
  if (car.nitroActive) driveForceN += 7 * mass;
  if (car.reverseEngaged && brake > 0) driveForceN -= FREE_TUNING.reverseAccel * mass * brake;
  if (driveForceN > 0) {
    // Surface drive efficiency, then launch shaping by drivetrain (AWD puts
    // power down best; FWD bogs as load transfers rearward).
    driveForceN *= (frontSurf.driveEff + rearSurf.driveEff) / 2;
    if (vf < 18) {
      const launch =
        muSurfAvg < 0.99
          ? drive === 'a'
            ? 0.95
            : drive === 'r'
              ? 0.72
              : 0.58
          : drive === 'a'
            ? 1
            : drive === 'r'
              ? 0.92
              : 0.85;
      driveForceN *= launch;
    }
  }
  const brakeHeatEff = brakeFadeFactor(car.brakeTemp);
  const absOnB = input.abs !== false;
  const rearShareB = brake > 0.05 ? 0.38 : 0.55;
  const brakeForceFN = stats.brake * 0.62 * brake * brakeHeatEff * mass;
  // In reverse the front pedal is the reverse request: only an explicit
  // Space press still brakes the rear axle then.
  const rearBrakeEff = car.reverseEngaged ? clamp(input.rearBrake ?? 0, 0, 1) : rearBrake01;
  const brakeForceRN = stats.brake * rearShareB * rearBrakeEff * brakeHeatEff * mass;
  car.brakeTemp = clamp(
    car.brakeTemp +
      (0.62 * brake + rearShareB * rearBrake01) * clamp(Math.abs(vf) / 40, 0, 1) * 0.55 * dt -
      (0.015 + Math.abs(vf) * 0.0015) * dt,
    0,
    1,
  );
  const engineBraking = throttle < 0.05 && brake < 0.05 && rearBrake01 < 0.05 && !handbrake && vf > 0;

  // === 4-wheel vehicle model (WheelCollider-style) ===========================
  // Each wheel: suspension raycast against the ground (spring-damper normal
  // load), slip ratio from wheel spin, slip angle from wheel heading,
  // Unity-style friction curves (extremum -> asymptote), combined-slip
  // circle, motor/brake torque with spin dynamics. Forces apply at the
  // contact patches; chassis linear + yaw motion integrate from them.
  // Load transfer moves normal load between wheels, so grip follows weight.
  const WHEEL_R = 0.32;
  const SUSP_REST = 0.6;
  const SUSP_TRAVEL = 0.42;
  const SUSP_K = 32000;
  const SUSP_C = 5200;
  const HCG = 0.45;
  const TRACK_HALF = 0.8;
  const AXLE_HALF = FREE_TUNING.wheelbase / 2;
  const WHEEL_GEAR_RATIOS = [3.4, 2.2, 1.65, 1.3, 1.05, 0.9];
  const Iz = mass * ((FREE_TUNING.wheelbase ** 2 + (TRACK_HALF * 2) ** 2) / 12) * 1.05;

  const groundAt = (x: number, z: number, hint: number) => {
    const gi = nearestIndex(profile, x, z, hint);
    const gf = frameAt(profile, gi * profile.ds);
    const glat = ((x - gf.x) * gf.rx + (z - gf.z) * gf.rz) / Math.max(1, gf.halfWidth);
    const alongG = (x - gf.x) * gf.fx + (z - gf.z) * gf.fz;
    const pitG = isInPit(profile, gi * profile.ds + alongG);
    const surf =
      pitG && glat * pitG.side >= 0.95 && glat * pitG.side <= 1.55
        ? SURFACES.pit
        : Math.abs(glat) <= 1.02
          ? SURFACES.road
          : offroadSurface(profile.def.id);
    const lane = Math.abs(glat);
    const drop = lane <= 1.16 ? 0 : 1.6 * Math.min(1, (lane - 1.16) / (14 - 1.16));
    // Interpolate road height at the exact sample (not the nearest index's
    // height): nearest-sample heights step discretely and would make the
    // suspension damper explode on every sample crossing.
    const roadY = frameAt(profile, gi * profile.ds + alongG).y;
    return { y: lane <= 1.16 ? roadY : roadY - 0.04 - drop, surf };
  };

  const frictionCurve = (s: number, exSlip: number, exVal: number, asSlip: number, asVal: number) => {
    const a = Math.abs(s);
    if (a >= asSlip) return Math.sign(s) * asVal;
    if (a <= exSlip) return (Math.sign(s) * exVal * a) / exSlip;
    return Math.sign(s) * (exVal + (asVal - exVal) * ((a - exSlip) / (asSlip - exSlip)));
  };

  const baseSteer = steeredAngle(car.steer, vf);
  const ackermann = (side: number) => {
    if (Math.abs(baseSteer) < 0.01) return baseSteer;
    const radius = FREE_TUNING.wheelbase / Math.tan(Math.abs(baseSteer));
    const inner = Math.atan(FREE_TUNING.wheelbase / Math.max(radius - TRACK_HALF, 0.5));
    const outer = Math.atan(FREE_TUNING.wheelbase / (radius + TRACK_HALF));
    return Math.sign(baseSteer) * (Math.sign(baseSteer) * side > 0 ? inner : outer);
  };

  interface WheelDef {
    right: number;
    fwd: number;
    steerable: boolean;
    driveShare: number;
  }
  const wheelDefs: WheelDef[] = [
    { right: TRACK_HALF, fwd: AXLE_HALF, steerable: true, driveShare: frontShare / 2 },
    { right: -TRACK_HALF, fwd: AXLE_HALF, steerable: true, driveShare: frontShare / 2 },
    { right: TRACK_HALF, fwd: -AXLE_HALF, steerable: false, driveShare: rearShare / 2 },
    { right: -TRACK_HALF, fwd: -AXLE_HALF, steerable: false, driveShare: rearShare / 2 },
  ];

  // Suspension: each wheel raycasts to its ground point; spring-damper load.
  const wheelData = wheelDefs.map((def, i) => {
    const px = car.x + rx * def.right + fx * def.fwd;
    const pz = car.z + rz * def.right + fz * def.fwd;
    const g = groundAt(px, pz, idx);
    const mountY = car.chassisY + Math.sin(car.chassisPitch) * def.fwd;
    const compRaw = SUSP_REST - (mountY - g.y);
    const comp = clamp(compRaw, 0, SUSP_TRAVEL);
    const compVel = dt > 0 ? clamp((comp - car.wheelComp[i]!) / dt, -3, 3) : 0;
    car.wheelComp[i] = comp;
    let fzN = comp > 0 ? SUSP_K * comp + SUSP_C * compVel : 0;
    if (compRaw > SUSP_TRAVEL) fzN += (compRaw - SUSP_TRAVEL) * SUSP_K * 3;
    return { def, px, pz, ground: g, comp, fzN: Math.max(0, fzN) };
  });
  let sumFz = 0;
  for (const wd of wheelData) sumFz += wd.fzN;
  car.chassisVy += (sumFz / mass - 9.81) * dt;
  car.chassisY += car.chassisVy * dt;
  const minGroundY = Math.min(...wheelData.map((w) => w.ground.y)) + 0.18;
  if (car.chassisY < minGroundY) {
    car.chassisY = minGroundY;
    car.chassisVy = Math.max(0, car.chassisVy);
  }
  // Lateral load transfer from last tick's acceleration (longitudinal
  // transfer emerges from the pitch dynamics below), then clamp at zero.
  const transferLat = (mass * car.prevLatA * HCG) / (TRACK_HALF * 2);
  for (const wd of wheelData) {
    wd.fzN = Math.max(0, wd.fzN + (wd.def.right > 0 ? -transferLat : transferLat));
  }
  // Static weight distribution by layout: FWD carries the nose, RWD the
  // tail. This is what makes FWD push and RWD rotate at the limit (the
  // loaded axle saturates first, amplified by tire load sensitivity).
  const biasF = drive === 'f' ? 1.18 : drive === 'a' ? 1.08 : 0.97;
  for (const wd of wheelData) wd.fzN *= wd.def.fwd > 0 ? biasF : 2 - biasF;

  // Tire forces, wheel spin dynamics, chassis integration.
  let totalFx = 0;
  let totalFz = 0;
  let yawTorque = 0;
  let pitchTorque = 0;
  let longForceSum = 0;
  let frontSatSum = 0;
  let rearSatSum = 0;
  let rearAlphaSum = 0;
  let maxDrivenKappa = 0;
  let anyFrontLocked = false;
  let anyRearLocked = false;
  for (let i = 0; i < 4; i++) {
    const wd = wheelData[i]!;
    const w = wd.def;
    const pvx = car.vx + car.yawRate * (w.fwd * rx - w.right * fx);
    const pvz = car.vz + car.yawRate * (w.fwd * rz - w.right * fz);
    const delta = w.steerable ? ackermann(w.right) : 0;
    const cosD = Math.cos(delta);
    const sinD = Math.sin(delta);
    const wfx = cosD * fx + sinD * rx;
    const wfz = cosD * fz + sinD * rz;
    const wrx = cosD * rx - sinD * fx;
    const wrz = cosD * rz - sinD * fz;
    const vLong = pvx * wfx + pvz * wfz;
    const vLat = pvx * wrx + pvz * wrz;
    const omega = car.wheelSpin[i]!;
    const spinSpeed = omega * WHEEL_R;
    const kappa = clamp(
      (spinSpeed - vLong) / Math.max(Math.abs(vLong), Math.abs(spinSpeed), 3.0),
      -1,
      1,
    );
    const alpha = Math.atan2(vLat, Math.max(Math.abs(vLong), 1));
    // Tire load sensitivity: peak force grows slower than normal load, so a
    // heavily loaded axle is less effective per newton — the physical root
    // of FWD push under power and of speed-sensitive balance shifts.
    const loadFactor = clamp(Math.pow(2200 / Math.max(wd.fzN, 50), 0.25), 0.75, 1.25);
    const muW = wd.ground.surf.mu * stats.grip * dfMul * loadFactor;
    const grounded = wd.comp > 0 && wd.fzN > 0;
    // A locked wheel (brake torque held it at ~0 spin while moving) behaves
    // as kinetic friction along the slip-velocity direction: mostly
    // longitudinal at small slip angles, which is what frees the tail under
    // the handbrake/rear brake instead of the lateral curve's asymptote.
    const wheelLocked = Math.abs(omega) < 0.6 && Math.abs(vLong) > 3;
    const capF = muW * wd.fzN;
    let Fx = 0;
    let Fy = 0;
    if (grounded && wheelLocked) {
      const svLong = vLong - spinSpeed;
      const svMag = Math.hypot(svLong, vLat);
      if (svMag > 0.01) {
        Fx = (-0.62 * capF * svLong) / svMag;
        Fy = (-0.62 * capF * vLat) / svMag;
      }
    } else if (grounded) {
      Fx = wd.fzN * muW * frictionCurve(kappa, 0.15, 1.0, 0.5, 0.7);
      Fy =
        -wd.fzN *
        muW *
        frictionCurve(alpha, stats.peakSlip, 1.0, stats.peakSlip + 0.45, 0.62) *
        stats.cornerStiffness;
    }
    const mag = Math.hypot(Fx, Fy);
    if (mag > capF && mag > 0) {
      const s = capF / mag;
      Fx *= s;
      Fy *= s;
    }
    const Fwx = wfx * Fx + wrx * Fy;
    const Fwz = wfz * Fx + wrz * Fy;
    totalFx += Fwx;
    totalFz += Fwz;
    yawTorque += (wd.pz - car.z) * Fwx - (wd.px - car.x) * Fwz;
    pitchTorque += w.fwd * wd.fzN;
    longForceSum += Fx;
    const util = grounded && capF > 1 ? clamp(Math.hypot(Fx, Fy) / capF, 0, 1.4) : 0;
    if (w.fwd > 0) frontSatSum += util;
    else {
      rearSatSum += util;
      rearAlphaSum += Math.abs(alpha);
    }
    if (w.driveShare > 0 && grounded) maxDrivenKappa = Math.max(maxDrivenKappa, Math.abs(kappa));
    // Brake torque (front pedal / rear pedal / handbrake). In reverse the
    // front pedal is the reverse request, not a brake. The handbrake acts
    // directly on the rear axle and bypasses ABS modulation below.
    const pedalBrakeT =
      (w.fwd > 0 ? (car.reverseEngaged ? 0 : brakeForceFN) : brakeForceRN) * WHEEL_R * 0.5;
    const handbrakeT = handbrake && w.fwd < 0 ? 2200 * (mass / 1200) : 0;
    let brakeT = pedalBrakeT + handbrakeT;
    // Wheel spin dynamics, substepped for stability at low speed. Driven
    // wheels carry reflected driveline inertia (engine inertia × gear²),
    // which is what keeps launch wheelspin bounded in low gears.
    const gearRatio = WHEEL_GEAR_RATIOS[clamp(car.gear, 1, 6) - 1]!;
    const wheelI = w.driveShare > 0 ? 1.1 + 2.2 * gearRatio * gearRatio : 2.0;
    const rollDamp = w.driveShare > 0 ? 4 : 1.5;
    let om = omega;
    const subDt = dt / 4;
    for (let s = 0; s < 4; s++) {
      const ss = om * WHEEL_R;
      const kap = clamp((ss - vLong) / Math.max(Math.abs(vLong), Math.abs(ss), 3.0), -1, 1);
      const fxSub = grounded ? wd.fzN * muW * frictionCurve(kap, 0.15, 1.0, 0.5, 0.7) : 0;
      let driveTs = driveForceN * WHEEL_R * w.driveShare;
      if (input.tcs !== false && driveTs > 0 && kap > 0.28 && grounded) {
        driveTs *= clamp(1 - (kap - 0.28) * 1.8, 0.3, 1);
      }
      let brakeTs = pedalBrakeT;
      // Proportional ABS on the pedal torque only: release progressively
      // past the slip peak so the wheel rides the peak instead of locking.
      if (absOnB && brakeTs > 0 && kap < -0.15) {
        brakeTs *= clamp(1 - (-0.15 - kap) * 4.5, 0.02, 1);
      }
      brakeTs += handbrakeT;
      const bSign = om > 0.01 ? 1 : om < -0.01 ? -1 : 0;
      om += ((driveTs - brakeTs * bSign - fxSub * WHEEL_R - om * rollDamp) / wheelI) * subDt;
      om = clamp(om, -35, 70);
    }
    if (brakeT > 0 && Math.abs(om) < 0.4 && Math.abs(vLong) < 0.6) om = 0;
    car.wheelSpin[i] = om;
    const locked = brakeT > 0 && Math.abs(car.wheelSpin[i]!) < 0.6 && Math.abs(vLong) > 3;
    if (w.fwd > 0) anyFrontLocked ||= locked;
    else anyRearLocked ||= locked;
  }
  // Pitch dynamics: suspension moments plus the longitudinal-force moment
  // about the CG (accel squats, braking dives) — this is what moves normal
  // load longitudinally, replacing the old explicit transfer term.
  const Ipitch = (mass * FREE_TUNING.wheelbase ** 2 * 1.15) / 12;
  pitchTorque += longForceSum * HCG;
  car.chassisPitchVel += (pitchTorque / Ipitch) * dt;
  car.chassisPitch = clamp(car.chassisPitch + car.chassisPitchVel * dt, -0.4, 0.4);
  car.frontSat = clamp(frontSatSum / 2, 0, 1.4);
  car.rearSat = clamp(rearSatSum / 2, 0, 1.6);
  car.wheelSlip = clamp(maxDrivenKappa * 1.25, 0, 1.4);
  car.lockTimeF = anyFrontLocked ? car.lockTimeF + dt : Math.max(0, car.lockTimeF - dt);
  car.lockTimeR = anyRearLocked ? car.lockTimeR + dt : Math.max(0, car.lockTimeR - dt);
  car.frontLocked = car.lockTimeF > 0.25;
  car.rearLocked = car.lockTimeR > 0.25 || (handbrake && Math.abs(vf) > 3);
  car.rearSlipAngle = rearAlphaSum / 2;

  let ax = totalFx / mass;
  let az = totalFz / mass;
  const speedMag0 = Math.hypot(car.vx, car.vz);
  ax -= stats.aeroDrag * speedMag0 * car.vx;
  az -= stats.aeroDrag * speedMag0 * car.vz;
  const rollAvg = (frontSurf.rolling + rearSurf.rolling) / 2;
  ax -= car.vx * 0.018 * rollAvg;
  az -= car.vz * 0.018 * rollAvg;
  ax -= f.fx * slope * 9.81 * FREE_TUNING.slopeGravity;
  az -= f.fz * slope * 9.81 * FREE_TUNING.slopeGravity;
  if (engineBraking) {
    ax -= fx * 2.6;
    az -= fz * 2.6;
  }
  // Stability assist: corrective yaw damping when sliding big angles
  // without drift intent (saturated-rear drifts and handbrake slides are
  // exempt, and a post-handbrake grace window protects flicks).
  const assistFactor =
    !handbrake && car.rearSat < 1.15 && car.assistSuppress <= 0 && input.stability !== false
      ? clamp((Math.abs(car.slipAngle) - 0.3) / 0.45, 0, 1)
      : 0;
  car.vx += ax * dt;
  car.vz += az * dt;
  car.yawRate = clamp(
    car.yawRate + ((yawTorque - Iz * 5.0 * car.yawRate * assistFactor) / Iz) * dt,
    -2.6,
    2.6,
  );
  car.prevLongA = ax * fx + az * fz;
  car.prevLatA = ax * rx + az * rz;

  // Top-speed / reverse clamp + static friction in the pre-yaw frame.
  let vfNow = car.vx * fx + car.vz * fz;
  let vlNow = car.vx * rx + car.vz * rz;
  if (vfNow > top) vfNow += (top - vfNow) * Math.min(1, 3 * dt);
  vfNow = clamp(vfNow, -FREE_TUNING.reverseMax, Math.max(top, 0) * 1.05);
  if (throttle < 0.05 && brake < 0.05 && !handbrake && Math.abs(vfNow) < 0.8) vfNow = 0;
  // A held brake pedal also holds the car at a standstill on a slope
  // (unless it just engaged reverse) instead of creeping backward.
  if ((brake > 0.05 || rearBrake01 > 0.05) && !car.reverseEngaged && Math.abs(vfNow) < 0.8) {
    vfNow = 0;
  }
  car.vx = fx * vfNow + rx * vlNow;
  car.vz = fz * vfNow + rz * vlNow;
  vf = vfNow;
  vl = vlNow;
  car.heading = wrapAngle(car.heading + car.yawRate * dt);
  car.x += car.vx * dt;
  car.z += car.vz * dt;
  car.slipAngle = Math.atan2(vl, Math.max(Math.abs(vf), 0.001));

  // (heading/position already integrated in the wheel model above.)

  // --- world boundary ------------------------------------------------------------
  // The modelled world is the circuit corridor; beyond it the apron ends and
  // overlapping ground sheets from other parts of the loop take over. Push
  // back progressively from boundLane, and respawn at the hard limit so the
  // car can never be lost (or stranded on an empty tank) out in the void.
  if (!Number.isFinite(car.x) || !Number.isFinite(car.z) || Math.abs(car.laneX) > FREE_TUNING.respawnLane) {
    const fwd = frameAt(profile, car.s);
    car.x = fwd.x;
    car.z = fwd.z;
    car.heading = fwd.heading;
    car.vx = 0;
    car.vz = 0;
    car.laneX = 0;
  } else if (Math.abs(car.laneX) > FREE_TUNING.boundLane) {
    const excess = Math.abs(car.laneX) - FREE_TUNING.boundLane;
    const outward = (car.vx * f.rx + car.vz * f.rz) * Math.sign(car.laneX);
    const push = (excess * 10 + Math.max(0, outward) * 3) * Math.sign(car.laneX);
    car.vx -= f.rx * push * dt;
    car.vz -= f.rz * push * dt;
  }

  car.speed = vf;
  car.lateralVel = vl;

  // --- pit lane -------------------------------------------------------------------
  if (zone === 'pit' && pit) {
    if (isRefuelZone(profile, car.s) && Math.abs(vf) <= pit.speedLimit && car.fuel < stats.fuelCapacity - 0.01) {
      car.fuel = Math.min(stats.fuelCapacity, car.fuel + 11 * dt);
    }
    if (vf > pit.speedLimit * 1.2) {
      const clamped = Math.max(pit.speedLimit * 1.2, vf - 20 * dt);
      const scale = clamped / Math.max(Math.abs(vf), 0.001);
      car.vx *= scale;
      car.vz *= scale;
      car.speed = clamped * Math.sign(vf);
    }
  }

  // --- fuel ----------------------------------------------------------------------
  const burn = 0.17 + stats.fuelBurn * throttle;
  car.fuel = Math.max(0, car.fuel - burn * dt);

  // --- wrong way -------------------------------------------------------------------
  const vAlongTrack = car.vx * f.fx + car.vz * f.fz;
  car.wrongWay = vAlongTrack < -2.5;
  void wrappedS;
}
