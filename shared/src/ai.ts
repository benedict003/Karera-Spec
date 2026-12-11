/**
 * Bot driver. Reads the same track profile and car state the server has, and
 * returns an ordinary `CarInput`, so a bot is indistinguishable from a human in
 * the simulation. No bot-only physics path exists.
 *
 * Skill scales look-ahead, how hard the bot commits to the inside line and how
 * late it brakes, which is the difference a player actually feels.
 */

import { carStats } from './cars.js';
import type { CarInput, CarState } from './race.js';
import { TUNING, steerAuthorityAt } from './race.js';
import { frameAt, wrapDistance, type PitLane, type TrackProfile } from './track.js';

export interface BotSkill {
  /** 0 novice, 1 alien. */
  skill: number;
  /** 0 cautious, 1 will lean on you. */
  aggression: number;
}

export const BOT_TIERS: Record<'novice' | 'rival' | 'ace', BotSkill> = {
  novice: { skill: 0.25, aggression: 0.2 },
  rival: { skill: 0.65, aggression: 0.55 },
  ace: { skill: 1.0, aggression: 0.8 },
};

function clamp(v: number, lo: number, hi: number): number {
  return v < lo ? lo : v > hi ? hi : v;
}

/** Every bot keeps a small personal offset so a pack does not drive as one car. */
export function botSeed(id: string): number {
  let h = 2166136261;
  for (let i = 0; i < id.length; i++) {
    h ^= id.charCodeAt(i);
    h = Math.imul(h, 16777619);
  }
  return ((h >>> 0) % 1000) / 1000;
}

export interface BotContext {
  profile: TrackProfile;
  cars: CarState[];
  laps: number;
  nitroEnabled: boolean;
}

/**
 * Called at the same tick rate as the simulation. Holds no state of its own
 * beyond a little hysteresis derived from the current input, so it is safe to
 * run on the server where cars come and go.
 */
export function botInput(
  car: CarState,
  ctx: BotContext,
  skill: BotSkill,
): CarInput {
  const stats = carStats(car.carIndex);
  const p = ctx.profile;
  const seed = botSeed(car.id);
  const s = wrapDistance(car.s, p.length);

  const lookMeters = 14 + car.speed * (0.55 + skill.skill * 0.45);

  // Racing line: aim for the inside of the corner that is coming, scaled by
  // how much road there is to use.
  const linePoint = frameAt(p, s + lookMeters * 0.8);
  const inside = clamp(-linePoint.curvature * 150, -0.62, 0.62) * p.def.aiLine;
  const wobble = (seed - 0.5) * 0.18 * (1 - skill.skill);
  let laneTarget = inside + wobble;

  // Do not sit in a rival's lane. Prefer the side with more room.
  let blocking: CarState | null = null;
  for (const other of ctx.cars) {
    if (other.id === car.id) continue;
    const ahead = other.s - car.s;
    if (ahead > 0 && ahead < 18 && Math.abs(other.laneX - car.laneX) < 0.42) {
      if (!blocking || ahead < other.s - car.s) blocking = other;
    }
  }
  if (blocking) {
    const pull = (0.55 + skill.aggression * 0.35) * (1 - skill.skill * 0.15);
    laneTarget = clamp(blocking.laneX > 0 ? blocking.laneX - pull : blocking.laneX + pull, -1.05, 1.05);
  }

  // Fuel stop. The decision uses the distance still to run, not a fixed
  // threshold, so a thirsty car stops earlier than a sipper.
  const pit = nextPit(p, s);
  let pitCommit = false;
  let stopHere: PitLane | null = null;
  if (pit) {
    const toEntry = wrapDistance(pit.start - s, p.length);
    const pastEntry = wrapDistance(s - pit.start, p.length);
    const avgSpeed = Math.max(12, stats.topSpeed * 0.62);
    const litresPerLap = (stats.fuelBurn + TUNING.fuelIdle) * (p.length / avgSpeed);
    const lapsToRun = ctx.laps - car.lap - 1 + (1 - s / p.length);
    const fuelNeeded = lapsToRun * litresPerLap + 1.5;
    // Commit only on the approach, and stay committed only inside the lane.
    // Leaving the window without this bound parks the bot off-road past the exit.
    const insideLane = pastEntry >= 0 && pastEntry <= pit.end - pit.start;
    const approaching = toEntry < 45 || insideLane;
    if (approaching && car.fuel < fuelNeeded) {
      pitCommit = true;
      stopHere = pit;
      laneTarget = pit.side * 1.22;
    }
  }

  const laneError = laneTarget - car.laneX;

  // Exact feed-forward: the steer that exactly cancels the corner's outward
  // push, so the proportional term only has to close the gap to the line.
  // Simulation applies laneAccel = steer * authority - curvature * v^2 * k / hw.
  const centri = (linePoint.curvature * car.speed * car.speed * TUNING.centrifugal) / linePoint.halfWidth;
  const authority = steerAuthorityAt(stats, car.speed);
  const ff = clamp(centri / Math.max(authority, 0.001), -0.85, 0.85);
  let steer = clamp(laneError * (2.1 + skill.skill * 1.3) + ff, -1, 1);
  if (pitCommit) steer = clamp(laneError * 2.6 + ff, -1, 1);

  // Corner speed, with braking distance taken into account: the speed allowed
  // now is whatever lets the car slow to each upcoming corner in time.
  const horizon = 30 + car.speed * (1.2 + skill.skill * 1.6);
  const decel = stats.brake * (0.72 + skill.skill * 0.22);
  let targetSpeed = stats.topSpeed;
  const steps = 12;
  for (let i = 0; i <= steps; i++) {
    const d = (horizon * i) / steps;
    const f = i === 0 ? linePoint : frameAt(p, s + d);
    const k = Math.abs(f.curvature);
    if (k < 1e-4) continue;
    const limit = Math.sqrt(
      (TUNING.lateralGrip * stats.grip * (0.84 + skill.skill * 0.2)) / k,
    );
    targetSpeed = Math.min(targetSpeed, Math.sqrt(limit * limit + 2 * decel * d));
  }
  if (stopHere) targetSpeed = Math.min(targetSpeed, stopHere.speedLimit * 0.95);
  if (car.fuel < 3 && !pitCommit) targetSpeed *= 0.8;

  let throttle = 1;
  let brake = 0;
  const over = car.speed - targetSpeed;
  if (over > 0.6) {
    brake = clamp(over / (5 + skill.skill * 6), 0, 1);
    throttle = 0;
  } else if (over > -1.5) {
    throttle = 0.55;
  }

  // Spend nitro only on a straight, which is where it is worth anything.
  const straightAhead = Math.abs(linePoint.curvature) < 0.004;
  const nitro =
    ctx.nitroEnabled &&
    car.nitroCharges > 0 &&
    car.nitroTimer <= 0 &&
    straightAhead &&
    car.fuel > 5 &&
    car.speed > stats.topSpeed * 0.7 &&
    skill.skill > 0.3;

  return { steer, throttle, brake, nitro };
}

function nextPit(p: TrackProfile, s: number) {
  const pits = p.def.pits;
  if (pits.length === 0) return null;
  let best = pits[0]!;
  let bestGap = Infinity;
  for (const pit of pits) {
    const gap = wrapDistance(pit.start - s, p.length);
    if (gap < bestGap) {
      bestGap = gap;
      best = pit;
    }
  }
  return best;
}
