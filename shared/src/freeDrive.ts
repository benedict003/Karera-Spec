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
import { brakeAxleForce, brakeFadeFactor, stepGearbox, type CarInput } from './race.js';

export const FREE_TUNING = {
  /** Lateral velocity decay on tarmac, 1/s. */
  roadLatGrip: 9.0,
  /** Lateral velocity decay on dirt. Lower = slides further. */
  dirtLatGrip: 4.2,
  /** Lateral decay while the handbrake is held (locked rear axle, ~kinetic). */
  handbrakeLatGrip: 1.15,
  /** m/s^2 of reverse acceleration when braking from a standstill. */
  reverseAccel: 4.5,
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
    wheelSlip: 0,
    gear: 1,
    rpm01: 0.12,
    shiftTimer: 0,
    brakeTemp: 0,
    frontLocked: false,
    rearLocked: false,
    yawRate: 0,
    slipAngle: 0,
    rearSlipAngle: 0,
    reverseEngaged: false,
    assistSuppress: 0,
    prevFrontBrake: 0,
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
  const dirt = zone === 'offroad';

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

  // Gearbox: reverse is its own gear; forward gears shift automatically
  // unless the driver took manual control (input.manualGears).
  let gearTorque = 1;
  if (vf < -0.5) {
    car.gear = -1;
    car.rpm01 = clamp(0.12 + 0.88 * (Math.abs(vf) / FREE_TUNING.reverseMax), 0, 1);
  } else {
    gearTorque = stepGearbox(car, vf, top, input.manualGears === true, input.shift ?? 0, dt, throttle);
  }

  let accel = 0;
  if (throttle > 0) accel = stats.accel * throttle * (1 - r * r) * gearTorque;
  if (car.nitroActive) accel += 7;
  // Reverse engages only on a fresh front-pedal press at a standstill.
  // Holding S down through a stop must simply stop (the old behaviour
  // creeped into reverse the moment speed fell below the crawl threshold).
  if (brake < 0.05) car.reverseEngaged = false;
  else if (!car.reverseEngaged && car.prevFrontBrake < 0.05 && Math.abs(vf) < 0.8) {
    car.reverseEngaged = true;
  }
  car.prevFrontBrake = brake;

  // Per-axle braking against grip caps, with fade. Load estimate comes from
  // the pedals this tick; ABS clamps demand to each axle's cap, without it
  // an over-demanded axle locks (force falls to ~65% of cap, steering/slide
  // consequences follow through frontSat/rearSat below).
  const brakeHeatEff = brakeFadeFactor(car.brakeTemp);
  const absOnB = input.abs !== false;
  const rearShareB = brake > 0.05 ? 0.38 : 0.55;
  const estDecel = stats.brake * (0.62 * brake + rearShareB * rearBrake01) * brakeHeatEff;
  const estAccelForLoad = throttle * stats.accel * (1 - r * r) - estDecel;
  const frontLoadB = clamp(0.5 - clamp(estAccelForLoad / 9.81, -0.4, 0.4) * 0.45, 0.25, 0.75);
  const muB = dirt ? 0.55 : 1;
  const fBrakeRes = brakeAxleForce(
    stats.brake * 0.62 * brake * brakeHeatEff,
    stats.brake * stats.grip * muB * frontLoadB * 1.24,
    absOnB,
  );
  const rBrakeRes = brakeAxleForce(
    stats.brake * rearShareB * rearBrake01 * brakeHeatEff,
    stats.brake * stats.grip * muB * (1 - frontLoadB) * 1.24,
    absOnB,
  );
  car.frontLocked = fBrakeRes.locked;
  car.rearLocked = rBrakeRes.locked || (handbrake && Math.abs(vf) > 3);
  car.brakeTemp = clamp(
    car.brakeTemp +
      (0.62 * brake + rearShareB * rearBrake01) * clamp(Math.abs(vf) / 40, 0, 1) * 0.55 * dt -
      (0.015 + Math.abs(vf) * 0.0015) * dt,
    0,
    1,
  );

  if (brake > 0) {
    if (car.reverseEngaged) {
      accel -= FREE_TUNING.reverseAccel * brake;
    } else if (vf > 0.6) {
      accel -= fBrakeRes.force + rBrakeRes.force;
    }
    // else: front brake at a standstill holds the car; no creep into reverse.
  } else if (rearBrake01 > 0 && vf > 0.6) {
    // Rear pedal alone: gentle rear-only decel, rear axle unloads and rotates.
    accel -= rBrakeRes.force;
  } else if (throttle < 0.05 && vf > 0) {
    accel -= 2.6;
  }
  if (dirt) accel *= 0.75;
  // Launch traction by drivetrain: AWD puts power down best, FWD bogs as
  // load transfers rearward, RWD sits in between (better on dirt than FWD).
  if (accel > 0 && vf < 18) {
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
  accel -= vf * 0.018;
  accel -= slope * 9.81 * FREE_TUNING.slopeGravity;
  vf += accel * dt;
  if (handbrake) {
    const drop = FREE_TUNING.handbrakeDecel * dt;
    vf = Math.abs(vf) <= drop ? 0 : vf - Math.sign(vf) * drop;
  }
  if (vf > top) vf += (top - vf) * Math.min(1, 3 * dt);
  vf = clamp(vf, -FREE_TUNING.reverseMax, Math.max(top, 0) * 1.05);
  // Static friction: with no pedals pressed the car stays parked instead of
  // creeping downhill forever (and rolling out of the world on an empty tank).
  if (throttle < 0.05 && brake < 0.05 && !handbrake && Math.abs(vf) < 0.8) {
    vf = 0;
  }

  // --- drivetrain: per-axle friction circle ----------------------------------
  // Longitudinal load transfer (accel → rear load up) plus drive force at
  // the driven axle spends that axle's lateral capacity. Front saturation
  // kills yaw (FWD-style push on power); rear saturation frees it (RWD-style
  // rotation and slide). AWD splits drive force across both axles.
  const drive = stats.drive;
  const frontFrac = clamp(0.5 - clamp(accel / 9.81, -0.4, 0.4) * 0.45, 0.25, 0.75);
  const rearFrac = 1 - frontFrac;
  const mu = dirt ? 0.55 : 1;
  const power01 = throttle * (1 - r * r) * (car.nitroActive ? 1.3 : 1);
  const frontShare = drive === 'f' ? 1 : drive === 'a' ? 0.45 : 0;
  const rearShare = drive === 'r' ? 1 : drive === 'a' ? 0.55 : 0;
  // Steady-state bicycle model with an understeer gradient: yaw gain
  // r/δ = v / (L + K·v²). K>0 (front-heavy FWD) needs ever more lock as
  // speed rises and is directionally stable; K≈0 RWD stays responsive to
  // high speed; AWD sits between. Characteristic speeds √(L/K): ~27 m/s
  // FWD, ~38 AWD, ~66 RWD. The shaped road-wheel angle carries its own
  // speed-sensitive lock, so turn-in stays progressive at every speed.
  const kUs = drive === 'f' ? 0.0035 : drive === 'a' ? 0.0018 : 0.0006;
  let yawRate =
    (vf * Math.tan(steeredAngle(car.steer, vf))) /
    (FREE_TUNING.wheelbase + kUs * vf * vf);
  yawRate *= dirt ? 0.85 : 1;
  if (handbrake) yawRate *= 2.1;
  yawRate = clamp(yawRate, -2.4, 2.4);
  // Saturation must be judged against the yaw the tyres can actually
  // deliver (the lateral-accel cap at balance=1), not the raw kinematic
  // demand: at full lock the kinematic yaw asks for 2-3x the tyre cap, so
  // uncapped demand reads every axle as saturated, collapses lateral grip,
  // and the car slides sideways instead of turning. Capping first keeps
  // normal full-lock cornering grippy (~10° slip) while genuine saturation
  // (drive force, locked wheels, low mu) still trips the drift regime.
  const cap0 = Math.min(
    2.6,
    (mu * 9.81 * stats.grip * 1.15) / Math.max(Math.hypot(vf, vl), 4),
  );
  const latDemand = Math.abs(vf * clamp(yawRate, -cap0, cap0));
  // Demand is scaled (0.22) because the kinematic bicycle yaw asks for more
  // lateral accel than tyres can ever deliver at full lock; what matters for
  // balance is how close each axle is to its share of the remaining capacity
  // after drive force has taken its cut (friction circle).
  let frontSat = clamp(
    (latDemand * 0.22 * frontFrac + frontShare * power01 * 4.4 + brake * 1.2) /
      Math.max(mu * 9.81 * frontFrac * stats.grip, 0.5),
    0,
    1.4,
  );
  let rearSat = clamp(
    (latDemand * 0.22 * rearFrac + rearShare * power01 * 4.4 + rearBrake01 * 2.0) /
      Math.max(mu * 9.81 * rearFrac * stats.grip, 0.5),
    0,
    1.4,
  );
  // Balance factor: rear saturation frees rotation, front saturation kills
  // it. The tyre lateral-accel cap itself moves with the balance — a loose
  // rear axle lets the car yaw past the nominal cap, a saturated front
  // axle caps yaw below it (push-wide).
  if (car.frontLocked) frontSat = Math.max(frontSat, 1.25);
  if (car.rearLocked) rearSat = Math.max(rearSat, 1.3);

  // Drift initiation assists (real techniques, emergent from load transfer):
  // power-over (RWD throttle saturates the rear) and lift-off (throttle cut
  // at speed loads the front and lightens the rear).
  if (drive === 'r') rearSat += power01 * 0.22;
  if (throttle < 0.05 && Math.abs(vf) > 10 && Math.abs(car.steer) > 0.3) rearSat += 0.18;
  rearSat = clamp(rearSat, 0, 1.6);

  // Slip angles (Pacejka-lite): lateral force peaks at ~10-12° of slip angle
  // and falls off toward kinetic friction (~60-65% of peak) past it. The
  // rear axle past its peak is what makes a drift sustainable instead of
  // self-correcting: less rear force → the tail keeps swinging.
  car.slipAngle = Math.atan2(vl, Math.max(Math.abs(vf), 0.001));
  const rearSlip = Math.atan2(Math.abs(vl) + Math.abs(car.yawRate) * 1.3, Math.max(Math.abs(vf), 1));
  car.rearSlipAngle = rearSlip;
  const rearGripFactor = 1 - 0.68 * clamp((rearSlip - 0.24) / 0.38, 0, 1);
  const balance =
    (1 + 0.9 * Math.max(0, rearSat - 0.55)) / (1 + 0.8 * Math.max(0, frontSat - 0.55));
  yawRate *= balance;
  // Trail-braking on the rear pedal rotates the car (rear axle lightening).
  if (Math.abs(vf) > 3) yawRate *= 1 + 0.15 * rearBrake01;
  // Stability assist (the arcade "normal steering" behaviour): when the car
  // is sliding big angles WITHOUT an intentional drift (rear axle not
  // saturated, no handbrake), bleed off yaw demand so the slide is caught
  // early instead of winding into a spin. Saturated-rear drifts and
  // counter-steer recoveries are untouched — assist never fights the driver
  // out of a drift they are powering or catching.
  if (!handbrake && rearSat < 1.15 && car.assistSuppress <= 0) {
    yawRate *= clamp(1 - 0.45 * clamp((Math.abs(car.slipAngle) - 0.3) / 0.45, 0, 1), 0.55, 1);
  }
  // Lateral-accel cap on yaw: turn rate ≤ latAccel / speed, using total
  // velocity magnitude — dividing by the forward component alone lets the
  // cap explode as slip angle grows (vf collapses) and the car spins.
  const speedMag = Math.hypot(vf, vl);
  const maxLatYaw = Math.min(
    2.6,
    ((mu * 9.81 * stats.grip * 1.15) / Math.max(speedMag, 4)) *
      clamp(balance, 0.75, handbrake ? 2.2 : 1.3),
  );
  yawRate = clamp(yawRate, -maxLatYaw, maxLatYaw);
  // Yaw inertia: rotation approaches its target through a lag that stretches
  // while the rear is loose — the pendulum keeps the car rotating through
  // the slide until counter-steer (negative target) catches it.
  const yawResponse = rearGripFactor < 0.7 ? 4.5 : 13;
  car.yawRate += (yawRate - car.yawRate) * Math.min(1, yawResponse * dt);
  car.frontSat = frontSat;
  car.rearSat = rearSat;
  car.wheelSlip = clamp(
    Math.max(frontShare, rearShare) * power01 * (Math.abs(vf) < 8 ? 1.25 : 0.75) * (dirt ? 1.3 : 1),
    0,
    1.4,
  );

  // --- lateral grip: velocity sideways decays, slower on dirt / handbrake ----
  // The decay rate is the cornering-stiffness stand-in. It collapses as the
  // REAR axle saturates (friction circle spent on drive/brake force, or
  // locked): past ~100% rear saturation the rear tyres can no longer pull
  // the velocity vector around, only the front axle steers it — slip angle
  // then holds at 25-40° while the driver counter-steers (the drift
  // equilibrium from the vehicle-dynamics literature: countersteer + large
  // sideslip + rear wheelspin). Cars with a loose `drift` stat lose the
  // rear a little sooner.
  const rearSatFactor = clamp(1.38 - rearSat * 1.15, 0.1, 1);
  // ESC-lite sideslip damping: big slip angles without drift intent (rear
  // not saturated, no handbrake) get extra yaw/slip damping — the real
  // bicycle model's rear-tyre restoring moment, and what keeps panic
  // swerves/slaloms bounded without a spin. Power/handbrake drifts exempt.
  const escFactor =
    !handbrake && rearSat < 1.15 && car.assistSuppress <= 0
      ? 1 + 1.6 * clamp((Math.abs(car.slipAngle) - 0.35) / 0.5, 0, 1)
      : 1;
  const latBase =
    (handbrake
      ? FREE_TUNING.handbrakeLatGrip
      : dirt
        ? FREE_TUNING.dirtLatGrip
        : FREE_TUNING.roadLatGrip) *
    (0.8 + 0.2 * stats.grip);
  let latGrip =
    latBase *
    (1.15 - stats.drift * 0.5) *
    rearSatFactor *
    escFactor *
    clamp(1 - 0.45 * rearBrake01 * clamp(Math.abs(vf) / 20, 0, 1), 0.4, 1) *
    (0.38 + 0.62 * rearGripFactor);
  // Front-axle floor: the front tyres still steer the velocity vector even
  // when the rear is saturated/locked (rear brake, power slide). Without
  // this floor the velocity barely rotates while the heading spins under
  // it and the car ends up travelling sideways at a crawl (the classic
  // W+D+Space trap). The floor scales with front load share and how much
  // of the front friction circle is still free, so FWD power-push and
  // RWD power drifts (light front, ~0.35-0.45 share) keep their character.
  if (!handbrake) {
    // Front saturation for the floor uses the CAPPED yaw demand: the raw
    // kinematic yaw at full lock looks like it saturates the front axle,
    // but the cap already limited what the tyres are asked for.
    const frontSatCapped = clamp(
      (Math.abs(vf * yawRate) * 0.22 * frontFrac +
        frontShare * power01 * 4.4 +
        brake * 1.2) /
        Math.max(mu * 9.81 * frontFrac * stats.grip, 0.5),
      0,
      1.4,
    );
    const frontFloor =
      latBase *
      frontFrac *
      clamp(1.15 - frontSatCapped, 0.1, 1) *
      (0.2 + 0.18 * rearBrake01);
    latGrip = Math.max(latGrip, frontFloor);
  }
  vl *= Math.exp(-latGrip * dt);

  // Recompose in the pre-yaw frame; the yaw below then turns the car under
  // its own velocity, which is exactly what produces drift angles.
  car.vx = fx * vf + rx * vl;
  car.vz = fz * vf + rz * vl;

  // --- apply bicycle yaw (computed with the friction-circle balance above) ----
  car.heading = wrapAngle(car.heading + car.yawRate * dt);

  // --- integrate ----------------------------------------------------------------
  car.x += car.vx * dt;
  car.z += car.vz * dt;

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
