/**
 * Player progress and the rules that decide what a driver may pick.
 *
 * Both the menu and the server read these, so a locked car cannot be chosen by
 * editing the client: the race room re-checks the profile it is handed.
 */

import type { CarId } from './cars.js';
import { CARS } from './cars.js';

/**
 * The one car a new driver gets. The Coupe is the most forgiving of the four:
 * highest grip, strongest brakes, and a fuel burn that survives a missed pit.
 */
export const STARTER_CAR: CarId = 'coupe';

/** Races completed before each car unlocks. Zero means always available. */
export const CAR_UNLOCKS: Record<CarId, number> = {
  coupe: 0,
  eco: 3,
  speedster: 6,
  turbo: 10,
};

export function isCarUnlocked(id: CarId, races: number): boolean {
  return races >= CAR_UNLOCKS[id];
}

export function unlockedCarIds(races: number): CarId[] {
  return CARS.filter((car) => isCarUnlocked(car.id, races)).map((car) => car.id);
}

/** How many more races until this car opens up. Zero when it is already open. */
export function racesUntilUnlocked(id: CarId, races: number): number {
  return Math.max(0, CAR_UNLOCKS[id] - races);
}

export interface PlayerProfile {
  id: string;
  name: string;
  /** Epoch milliseconds. */
  createdAt: number;
  /** Races completed, which is what drives unlocks. */
  races: number;
  wins: number;
  /** Best lap in milliseconds across every track. Zero until one is set. */
  bestLapMs: number;
  /** Last car this driver used, so the garage opens on it. */
  carId: CarId;
}

export const NAME_MIN = 2;
export const NAME_MAX = 16;
export const MAX_PROFILES = 40;

/** Shared so the menu and the API reject the same names for the same reasons. */
export function validateName(raw: string, taken: string[] = []): string | null {
  const name = raw.trim().replace(/\s+/g, ' ');
  if (name.length < NAME_MIN) return `Use at least ${NAME_MIN} characters.`;
  if (name.length > NAME_MAX) return `Keep it to ${NAME_MAX} characters or fewer.`;
  if (!/^[\p{L}\p{N} '._-]+$/u.test(name)) {
    return 'Letters, numbers, spaces, apostrophes, dots, dashes and underscores only.';
  }
  if (taken.some((t) => t.toLowerCase() === name.toLowerCase())) {
    return 'That name is already driving.';
  }
  return null;
}

export function normaliseName(raw: string): string {
  return raw.trim().replace(/\s+/g, ' ').slice(0, NAME_MAX);
}

export function newProfile(id: string, name: string, now = Date.now()): PlayerProfile {
  return {
    id,
    name: normaliseName(name),
    createdAt: now,
    races: 0,
    wins: 0,
    bestLapMs: 0,
    carId: STARTER_CAR,
  };
}

export interface RaceResultInput {
  /** Best lap of the race in milliseconds, zero if none was set. */
  bestLapMs: number;
  place: number;
  finished: boolean;
  carId: CarId;
}

/** Pure, so the server can apply it and the client can preview it. */
export function applyRaceResult(profile: PlayerProfile, result: RaceResultInput): PlayerProfile {
  const races = profile.races + (result.finished ? 1 : 0);
  const bestLapMs =
    result.bestLapMs > 0 && (profile.bestLapMs === 0 || result.bestLapMs < profile.bestLapMs)
      ? result.bestLapMs
      : profile.bestLapMs;
  return {
    ...profile,
    races,
    wins: profile.wins + (result.finished && result.place === 1 ? 1 : 0),
    bestLapMs,
    carId: result.carId,
  };
}

export function formatLap(ms: number): string {
  if (!Number.isFinite(ms) || ms <= 0) return '-';
  const totalSeconds = ms / 1000;
  const m = Math.floor(totalSeconds / 60);
  const s = Math.floor(totalSeconds % 60);
  const cs = Math.floor((totalSeconds % 1) * 100);
  return `${m}:${String(s).padStart(2, '0')}.${String(cs).padStart(2, '0')}`;
}
