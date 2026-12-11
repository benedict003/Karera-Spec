import { describe, expect, it } from 'vitest';
import {
  AVERAGE_PAYOUT,
  CARS,
  CAR_PRICES,
  PLACE_BONUS,
  RACE_BASE_REWARD,
  STARTING_MONEY,
  STARTER_CAR,
  applyRaceResult,
  buyCar,
  carPrice,
  cheapestUnownedCar,
  formatCredits,
  newProfile,
  normaliseName,
  ownedCarIds,
  racePayout,
  repairProfile,
  shopCatalogue,
  validateName,
} from '@clay/shared';

describe('a new driver', () => {
  const driver = newProfile('p1', 'Mira', 1000);

  it('starts with the starter car and the opening balance', () => {
    expect(driver.money).toBe(STARTING_MONEY);
    expect(driver.ownedCars).toEqual([STARTER_CAR]);
    expect(ownedCarIds(driver)).toEqual([STARTER_CAR]);
  });

  it('cannot afford the first car yet: it takes about three days of racing', () => {
    const first = cheapestUnownedCar(driver);
    expect(first).not.toBeNull();
    expect(first!.price).toBeGreaterThan(0);
    expect(first!.price).toBeGreaterThan(driver.money);
    // At average race pay the gap is roughly 25-30 races: about three days
    // at ten races a day.
    const gap = first!.price - driver.money;
    const races = Math.ceil(gap / AVERAGE_PAYOUT);
    expect(races).toBeGreaterThanOrEqual(20);
    expect(races).toBeLessThanOrEqual(35);
  });

  it('cannot afford every car at once, or the prices mean nothing', () => {
    const total = CARS.filter((c) => c.id !== STARTER_CAR).reduce(
      (sum, c) => sum + carPrice(c.id),
      0,
    );
    expect(total).toBeGreaterThan(STARTING_MONEY);
  });
});

describe('buying a car', () => {
  const driver = newProfile('p1', 'Mira', 1000);

  it('takes the price, adds the car and selects it', () => {
    const rich = { ...driver, money: 100_000 };
    const result = buyCar(rich, 'eco');
    expect(result.ok).toBe(true);
    if (!result.ok) return;
    expect(result.price).toBe(CAR_PRICES.eco);
    expect(result.profile.money).toBe(100_000 - CAR_PRICES.eco);
    expect(result.profile.ownedCars).toEqual([STARTER_CAR, 'eco']);
    expect(result.profile.carId).toBe('eco');
  });

  it('refuses a car that is already in the garage', () => {
    const result = buyCar(driver, STARTER_CAR);
    expect(result.ok).toBe(false);
    if (result.ok) return;
    expect(result.code).toBe('already-owned');
  });

  it('refuses a car the driver cannot pay for', () => {
    const result = buyCar(driver, 'turbo');
    expect(result.ok).toBe(false);
    if (result.ok) return;
    expect(result.code).toBe('not-enough-money');
    expect(result.message).toMatch(/more credits/);
  });

  it('refuses an id that is not a car', () => {
    const result = buyCar(driver, 'hovercraft');
    expect(result.ok).toBe(false);
    if (result.ok) return;
    expect(result.code).toBe('unknown-car');
  });

  it('never mutates the profile it was given', () => {
    buyCar(driver, 'eco');
    expect(driver.money).toBe(STARTING_MONEY);
    expect(driver.ownedCars).toEqual([STARTER_CAR]);
  });

  it('marks owned cars in the shop catalogue', () => {
    const after = buyCar({ ...driver, money: 100_000 }, 'eco');
    expect(after.ok).toBe(true);
    if (!after.ok) return;
    const catalogue = shopCatalogue(after.profile);
    expect(catalogue.find((e) => e.car.id === 'eco')!.owned).toBe(true);
    expect(catalogue.find((e) => e.car.id === 'turbo')!.owned).toBe(false);
  });
});

describe('race payout', () => {
  it('pays the base reward plus the place bonus', () => {
    expect(racePayout({ finished: true, place: 1 })).toBe(RACE_BASE_REWARD + PLACE_BONUS[0]);
    expect(racePayout({ finished: true, place: 3 })).toBe(RACE_BASE_REWARD + PLACE_BONUS[2]);
  });

  it('pays less for a big lobby place than a podium', () => {
    expect(racePayout({ finished: true, place: 7 })).toBeLessThan(
      racePayout({ finished: true, place: 6 }),
    );
  });

  it('pays a small amount for not finishing', () => {
    const dnf = racePayout({ finished: false, place: 1 });
    expect(dnf).toBeGreaterThan(0);
    expect(dnf).toBeLessThan(racePayout({ finished: true, place: 1 }));
  });
});

describe('results', () => {
  const base = newProfile('p1', 'Mira', 1000);

  it('counts a finished race, a win and the credits', () => {
    const after = applyRaceResult(base, {
      bestLapMs: 40_000,
      place: 1,
      finished: true,
      carId: 'coupe',
    });
    expect(after.races).toBe(1);
    expect(after.wins).toBe(1);
    expect(after.bestLapMs).toBe(40_000);
    expect(after.money).toBe(base.money + racePayout({ finished: true, place: 1 }));
  });

  it('does not count a race the driver did not finish, but still pays', () => {
    const after = applyRaceResult(base, {
      bestLapMs: 0,
      place: 4,
      finished: false,
      carId: 'coupe',
    });
    expect(after.races).toBe(0);
    expect(after.wins).toBe(0);
    expect(after.money).toBe(base.money + racePayout({ finished: false, place: 4 }));
  });

  it('keeps the fastest lap only', () => {
    const first = applyRaceResult(base, {
      bestLapMs: 40_000,
      place: 2,
      finished: true,
      carId: 'coupe',
    });
    const slower = applyRaceResult(first, {
      bestLapMs: 45_000,
      place: 3,
      finished: true,
      carId: 'coupe',
    });
    const faster = applyRaceResult(slower, {
      bestLapMs: 38_500,
      place: 3,
      finished: true,
      carId: 'eco',
    });
    expect(slower.bestLapMs).toBe(40_000);
    expect(faster.bestLapMs).toBe(38_500);
  });

  it('does not switch a driver into a car they do not own', () => {
    const after = applyRaceResult(base, {
      bestLapMs: 40_000,
      place: 2,
      finished: true,
      carId: 'turbo',
    });
    expect(after.carId).toBe(STARTER_CAR);
    expect(after.ownedCars).toEqual([STARTER_CAR]);
  });

  it('does not mutate the profile it was given', () => {
    applyRaceResult(base, { bestLapMs: 10_000, place: 1, finished: true, carId: 'turbo' });
    expect(base.races).toBe(0);
    expect(base.bestLapMs).toBe(0);
    expect(base.money).toBe(STARTING_MONEY);
  });
});

describe('older saves', () => {
  it('gives a profile from before credits the opening balance and its car', () => {
    const legacy = {
      id: 'abc',
      name: 'Riley',
      createdAt: 5,
      races: 6,
      wins: 2,
      bestLapMs: 35_000,
      carId: 'speedster',
    };
    const repaired = repairProfile(legacy);
    expect(repaired).not.toBeNull();
    expect(repaired!.money).toBe(STARTING_MONEY);
    expect(repaired!.ownedCars).toContain(STARTER_CAR);
    expect(repaired!.ownedCars).toContain('speedster');
    expect(repaired!.races).toBe(6);
  });

  it('drops nonsense money and keeps the garage usable', () => {
    const repaired = repairProfile({
      id: 'abc',
      name: 'Riley',
      money: Number.NaN,
      ownedCars: ['turbo', 'nonsense'],
      carId: 'eco',
    });
    expect(repaired!.money).toBe(STARTING_MONEY);
    expect(repaired!.ownedCars).toEqual([STARTER_CAR, 'eco', 'turbo']);
    expect(repaired!.carId).toBe('eco');
  });

  it('rejects anything that is not a profile', () => {
    expect(repairProfile(null)).toBeNull();
    expect(repairProfile({ name: 'No id' })).toBeNull();
  });
});

describe('names', () => {
  it('accepts an ordinary name', () => {
    expect(validateName('Mira')).toBeNull();
    expect(validateName("O'Neil Jr.")).toBeNull();
  });

  it('rejects too short, too long, empty and rude punctuation', () => {
    expect(validateName('a')).toMatch(/at least/);
    expect(validateName('   ')).toMatch(/at least/);
    expect(validateName('x'.repeat(40))).toMatch(/characters or fewer/);
    expect(validateName('<script>')).toMatch(/Letters, numbers/);
  });

  it('rejects a duplicate regardless of case', () => {
    expect(validateName('mira', ['Mira'])).toMatch(/already driving/);
  });

  it('collapses whitespace', () => {
    expect(normaliseName('  Big   Grader  ')).toBe('Big Grader');
  });
});

describe('credits formatting', () => {
  it('groups thousands and never shows a fraction', () => {
    expect(formatCredits(9000)).toBe('9,000');
    expect(formatCredits(19_500.4)).toBe('19,500');
    expect(formatCredits(0)).toBe('0');
    expect(formatCredits(-250)).toBe('-250');
    expect(formatCredits(Number.NaN)).toBe('0');
  });
});
