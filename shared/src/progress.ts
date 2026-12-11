/**
 * Player profile and the rules that decide what a driver may pick.
 *
 * Both the menu and the server read these, so a car that is not owned cannot be
 * chosen by editing the client: the shop and the race room re-check the profile.
 *
 * Cars are bought, not unlocked by race count. `docs/LEDGER.tsv` records the
 * change; the old 3/6/10 race thresholds are gone on purpose.
 */

import type { CarId } from './cars.js';
import { CARS } from './cars.js';
import {
  STARTING_MONEY,
  racePayout,
  sortCars,
} from './economy.js';

/**
 * The one car a new driver owns. The Coupe is the most forgiving of the four:
 * highest grip, strongest brakes, and a fuel burn that survives a missed pit.
 */
export const STARTER_CAR: CarId = 'coupe';

export type UpgradeKind = 'engine' | 'tires' | 'weight';

/** Per-car tuning and custom paint, keyed by car id in `PlayerProfile.upgrades`. */
export interface CarTuning {
  /** 0..5 */
  engine: number;
  /** 0..5 */
  tires: number;
  /** 0..5 */
  weight: number;
  /** '' for factory paint, else #rrggbb. */
  paint: string;
}

export type TuningMap = Partial<Record<CarId, CarTuning>>;

export interface PlayerProfile {
  id: string;
  name: string;
  /** Epoch milliseconds. */
  createdAt: number;
  /** Races completed. Drives the payout history and the garage summary. */
  races: number;
  wins: number;
  /** Best lap in milliseconds across every track. Zero until one is set. */
  bestLapMs: number;
  /** The car this driver last raced, so the garage opens on it. */
  carId: CarId;
  /** Spendable credits. Integer, never negative. */
  money: number;
  /** Cars in the garage, catalogue order. The starter is in it from day one. */
  ownedCars: CarId[];
  /** Upgrade levels and custom paint per car. Absent entry = fully stock. */
  upgrades?: TuningMap;
  /** True when this driver has a login password. The hash never leaves the server. */
  passwordSet?: boolean;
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

/**
 * The one car a driver starts with and the credits that buy the second. Kept
 * together so the first screen after creating a driver can promise both.
 */
export function newProfile(id: string, name: string, now = Date.now()): PlayerProfile {
  return {
    id,
    name: normaliseName(name),
    createdAt: now,
    races: 0,
    wins: 0,
    bestLapMs: 0,
    carId: STARTER_CAR,
    money: STARTING_MONEY,
    ownedCars: [STARTER_CAR],
    upgrades: {},
    passwordSet: false,
  };
}

function clampLevel(v: unknown): number {
  const n = Math.round(Number(v));
  return Number.isFinite(n) ? Math.max(0, Math.min(5, n)) : 0;
}

function repairUpgrades(raw: unknown, owned: CarId[]): TuningMap {
  if (!raw || typeof raw !== 'object') return {};
  const source = raw as Record<string, unknown>;
  const out: TuningMap = {};
  for (const carId of owned) {
    const entry = source[carId];
    if (!entry || typeof entry !== 'object') continue;
    const e = entry as Record<string, unknown>;
    const paint = typeof e.paint === 'string' && /^#[0-9a-f]{6}$/i.test(e.paint) ? e.paint.toLowerCase() : '';
    const tuning: CarTuning = {
      engine: clampLevel(e.engine),
      tires: clampLevel(e.tires),
      weight: clampLevel(e.weight),
      paint,
    };
    if (tuning.engine || tuning.tires || tuning.weight || tuning.paint) out[carId] = tuning;
  }
  return out;
}

/**
 * Fills in fields that older saves do not have: a profile from before credits
 * existed gets the opening balance and the starter car, never NaN and never an
 * empty garage. Returns null only when the object is not a profile at all.
 */
export function repairProfile(raw: unknown): PlayerProfile | null {
  if (!raw || typeof raw !== 'object') return null;
  const value = raw as Record<string, unknown>;
  const id = typeof value.id === 'string' ? value.id : '';
  const name = typeof value.name === 'string' ? value.name : '';
  if (!id || !name) return null;

  const idKnown = (car: unknown): car is CarId =>
    typeof car === 'string' && CARS.some((c) => c.id === car);

  const saved = idKnown(value.carId) ? value.carId : STARTER_CAR;
  const listed = Array.isArray(value.ownedCars) ? value.ownedCars.filter(idKnown) : [];
  // A car saved as "current" but missing from the garage means the garage list is
  // the stale half; keep both rather than silently switching the driver's car.
  const owned = sortCars([STARTER_CAR, ...listed, saved]);
  const money = Number(value.money);

  return {
    id,
    name: normaliseName(name),
    createdAt: numberOr(value.createdAt, Date.now()),
    races: Math.max(0, numberOr(value.races, 0)),
    wins: Math.max(0, numberOr(value.wins, 0)),
    bestLapMs: Math.max(0, numberOr(value.bestLapMs, 0)),
    carId: owned.includes(saved) ? saved : STARTER_CAR,
    money: Number.isFinite(money) && money >= 0 ? Math.round(money) : STARTING_MONEY,
    ownedCars: owned,
    upgrades: repairUpgrades(value.upgrades, owned),
    passwordSet: value.passwordSet === true,
  };
}

function numberOr(value: unknown, fallback: number): number {
  const n = Number(value);
  return Number.isFinite(n) ? n : fallback;
}

export interface RaceResultInput {
  /** Best lap of the race in milliseconds, zero if none was set. */
  bestLapMs: number;
  place: number;
  finished: boolean;
  carId: CarId;
}

/**
 * Pure, so the server can apply it and the client can preview it. Pays the race
 * out in the same step that records it: a result and its credits cannot drift
 * apart, because there is only one call.
 */
export function applyRaceResult(profile: PlayerProfile, result: RaceResultInput): PlayerProfile {
  const finished = result.finished === true;
  const bestLapMs =
    result.bestLapMs > 0 && (profile.bestLapMs === 0 || result.bestLapMs < profile.bestLapMs)
      ? result.bestLapMs
      : profile.bestLapMs;
  const driven = profile.ownedCars.includes(result.carId) ? result.carId : profile.carId;
  return {
    ...profile,
    races: profile.races + (finished ? 1 : 0),
    wins: profile.wins + (finished && result.place === 1 ? 1 : 0),
    bestLapMs,
    carId: driven,
    money: profile.money + racePayout({ finished, place: result.place }),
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
