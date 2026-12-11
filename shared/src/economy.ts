/**
 * Credits: what a car costs, what a race pays, and who may buy what.
 *
 * One module so the shop, the garage, the results screen and the server cannot
 * disagree. Money is an integer number of credits. No rule here can take a
 * balance below zero, and `buyCar` is pure, so the shop can preview exactly the
 * answer the server will give.
 *
 * Ownership lives here rather than in `progress.ts` because buying is the only
 * way a garage grows now; race counts still drive the payout, not the locks.
 */

import type { CarStats, CarId } from './cars.js';
import { CARS, carIndexById } from './cars.js';
import type { CarTuning, PlayerProfile, UpgradeKind } from './progress.js';

/**
 * What every new driver walks in with. The cheapest car in the shop is the Cyan
 * Eco at 24,000, so the opening balance is roughly a third of the first car:
 * about three days of racing (at ~550 cr a race, ten a day) to the first buy.
 */
export const STARTING_MONEY = 9_000;

/**
 * Prices in credits, by rarity. The starter car is free because it is already
 * in the garage. At average race pay (~550 cr) the first Rare costs about
 * three days of racing (~30 races at ten a day); Epics about a week, Icons
 * the better part of a month. Upgrades (below) are the sink between cars.
 */
export const CAR_PRICES: Record<CarId, number> = {
  coupe: 0,
  eco: 24_000,
  civic: 42_000,
  speedster: 34_000,
  silvia: 52_000,
  turbo: 68_000,
  trueno: 95_000,
  wrx: 85_000,
  m3: 98_000,
  mustang: 165_000,
  rx7: 155_000,
  supra: 185_000,
  quattro: 260_000,
  porsche: 285_000,
  gtr: 340_000,
};

/** Typical credits from one finished mid-field race. The grind yardstick. */
export const AVERAGE_PAYOUT = 550;

/** Races at average pay needed to afford `price` from zero. */
export function racesToAfford(price: number): number {
  return Math.max(1, Math.ceil(price / AVERAGE_PAYOUT));
}

export function carPrice(id: CarId): number {
  return CAR_PRICES[id] ?? 0;
}

/** Paid to every driver who sees the flag, before the place bonus. */
export const RACE_BASE_REWARD = 250;
/** Paid for starting and not finishing, so a bad night still buys a part. */
export const DNF_REWARD = 100;
/** Places 1 to 6. Anything lower, or a huge lobby, pays MIN_PLACE_BONUS. */
export const PLACE_BONUS = [750, 500, 375, 300, 250, 250];
export const MIN_PLACE_BONUS = 200;

export function racePayout(result: { finished: boolean; place: number }): number {
  if (!result.finished) return DNF_REWARD;
  const place = Number.isFinite(result.place) ? Math.max(1, Math.round(result.place)) : 99;
  const bonus = PLACE_BONUS[place - 1] ?? MIN_PLACE_BONUS;
  return RACE_BASE_REWARD + bonus;
}

export interface ShopEntry {
  car: CarStats;
  price: number;
  owned: boolean;
}

/** The catalogue in garage order, with ownership resolved for one driver. */
export function shopCatalogue(profile: PlayerProfile | null): ShopEntry[] {
  return CARS.map((car) => ({
    car,
    price: CAR_PRICES[car.id],
    owned: profile ? profile.ownedCars.includes(car.id) : car.id === 'coupe',
  }));
}

export function ownsCar(profile: PlayerProfile, id: CarId): boolean {
  return profile.ownedCars.includes(id);
}

/** Owned cars in catalogue order, so the garage never reshuffles itself. */
export function ownedCarIds(profile: PlayerProfile): CarId[] {
  return CARS.filter((car) => profile.ownedCars.includes(car.id)).map((car) => car.id);
}

export function cheapestUnownedCar(profile: PlayerProfile): ShopEntry | null {
  const open = shopCatalogue(profile).filter((entry) => !entry.owned);
  open.sort((a, b) => a.price - b.price);
  return open[0] ?? null;
}

export type BuyFailureCode = 'unknown-car' | 'already-owned' | 'not-enough-money';

export interface BuySuccess {
  ok: true;
  /** Credits spent; zero for a car that is free. */
  price: number;
  profile: PlayerProfile;
}

export interface BuyFailure {
  ok: false;
  code: BuyFailureCode;
  message: string;
}

export type BuyResult = BuySuccess | BuyFailure;

/**
 * Pure purchase. Adds the car, takes the money and makes it the current car, so
 * a driver who buys something can drive it on the next screen without a second
 * step. The server applies the returned profile; the shop renders the failure
 * message straight from here.
 */
export function buyCar(profile: PlayerProfile, rawCarId: string): BuyResult {
  const car = CARS.find((c) => c.id === rawCarId);
  if (!car) {
    return { ok: false, code: 'unknown-car', message: 'That car is not in the catalogue.' };
  }
  if (ownsCar(profile, car.id)) {
    return { ok: false, code: 'already-owned', message: `You already own the ${car.name}.` };
  }
  const price = carPrice(car.id);
  if (profile.money < price) {
    const short = price - profile.money;
    return {
      ok: false,
      code: 'not-enough-money',
      message: `Need ${formatCredits(short)} more credits for the ${car.name}.`,
    };
  }
  return {
    ok: true,
    price,
    profile: {
      ...profile,
      money: profile.money - price,
      ownedCars: sortCars([...profile.ownedCars, car.id]),
      carId: car.id,
    },
  };
}

/** Catalogue order, which is also the order the garage draws. */
export function sortCars(ids: CarId[]): CarId[] {
  return ids
    .filter((id, index) => ids.indexOf(id) === index)
    .sort((a, b) => carIndexById(a) - carIndexById(b));
}

/** Highest level any upgrade track reaches. */
export const UPGRADE_MAX = 5;

const UPGRADE_BASE_COST: Record<UpgradeKind, number> = {
  engine: 6_000,
  tires: 4_500,
  weight: 5_000,
};

/** Cost of the next level (level is current level, 0-based). */
export function upgradeCost(kind: UpgradeKind, level: number): number {
  return UPGRADE_BASE_COST[kind] * (level + 1);
}

/** The tuning entry for a car, defaulting every track to stock. */
export function tuningFor(profile: PlayerProfile, carId: CarId): CarTuning {
  return profile.upgrades?.[carId] ?? { engine: 0, tires: 0, weight: 0, paint: '' };
}

export interface UpgradeApplied {
  ok: true;
  cost: number;
  profile: PlayerProfile;
}
export interface UpgradeFailure {
  ok: false;
  message: string;
}

/** Pure upgrade purchase: levels a track up and takes the money, or says why not. */
export function applyUpgrade(
  profile: PlayerProfile,
  rawCarId: string,
  kind: UpgradeKind,
): UpgradeApplied | UpgradeFailure {
  const car = CARS.find((c) => c.id === rawCarId);
  if (!car) return { ok: false, message: 'That car is not in the catalogue.' };
  if (!ownsCar(profile, car.id)) return { ok: false, message: `You do not own the ${car.name}.` };
  const current = tuningFor(profile, car.id);
  const level = current[kind];
  if (level >= UPGRADE_MAX) return { ok: false, message: 'Already fully upgraded.' };
  const cost = upgradeCost(kind, level);
  if (profile.money < cost) {
    return {
      ok: false,
      message: `Need ${formatCredits(cost - profile.money)} more credits for this upgrade.`,
    };
  }
  return {
    ok: true,
    cost,
    profile: {
      ...profile,
      money: profile.money - cost,
      upgrades: {
        ...profile.upgrades,
        [car.id]: { ...current, [kind]: level + 1 },
      },
    },
  };
}

/** Custom paint: a #rrggbb colour for one owned car, or '' for factory paint. */
export function applyPaint(
  profile: PlayerProfile,
  rawCarId: string,
  rawColor: string,
): PlayerProfile | UpgradeFailure {
  const car = CARS.find((c) => c.id === rawCarId);
  if (!car) return { ok: false, message: 'That car is not in the catalogue.' };
  if (!ownsCar(profile, car.id)) return { ok: false, message: `You do not own the ${car.name}.` };
  const color = String(rawColor ?? '').trim().toLowerCase();
  if (color !== '' && !/^#[0-9a-f]{6}$/.test(color)) {
    return { ok: false, message: 'Pick a colour first.' };
  }
  const current = tuningFor(profile, car.id);
  return {
    ...profile,
    upgrades: { ...profile.upgrades, [car.id]: { ...current, paint: color } },
  };
}

export interface TunedMultipliers {
  topSpeed: number;
  accel: number;
  grip: number;
  mass: number;
}

/** What a tuning entry does to a car's stats in the simulation. */
export function tunedMultipliers(entry: CarTuning): TunedMultipliers {
  return {
    topSpeed: 1 + 0.02 * entry.engine,
    accel: 1 + 0.035 * entry.engine + 0.015 * entry.weight,
    grip: 1 + 0.03 * entry.tires,
    mass: 1 - 0.04 * entry.weight,
  };
}

/** "9,000" with a comma group. Integer credits only, never a decimal. */
export function formatCredits(amount: number): string {
  const n = Number.isFinite(amount) ? Math.round(amount) : 0;
  const sign = n < 0 ? '-' : '';
  return sign + String(Math.abs(n)).replace(/\B(?=(\d{3})+(?!\d))/g, ',');
}
