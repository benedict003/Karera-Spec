import { describe, expect, it } from 'vitest';
import {
  CAR_UNLOCKS,
  STARTER_CAR,
  applyRaceResult,
  isCarUnlocked,
  newProfile,
  normaliseName,
  unlockedCarIds,
  validateName,
} from '@clay/shared';

describe('car unlocks', () => {
  it('gives a new driver exactly one car', () => {
    const open = unlockedCarIds(0);
    expect(open).toEqual([STARTER_CAR]);
    expect(isCarUnlocked(STARTER_CAR, 0)).toBe(true);
  });

  it('still only gives the starter at one race fewer than the first unlock', () => {
    const firstPaid = Math.min(...Object.values(CAR_UNLOCKS).filter((n) => n > 0));
    expect(unlockedCarIds(firstPaid - 1)).toEqual([STARTER_CAR]);
    expect(unlockedCarIds(firstPaid).length).toBe(2);
  });

  it('unlocks everything once the last threshold is met', () => {
    const last = Math.max(...Object.values(CAR_UNLOCKS));
    expect(unlockedCarIds(last).length).toBe(4);
  });

  it('never unlocks a car early for any race count', () => {
    for (let races = 0; races < 20; races++) {
      for (const [id, needed] of Object.entries(CAR_UNLOCKS)) {
        expect(isCarUnlocked(id as keyof typeof CAR_UNLOCKS, races)).toBe(races >= needed);
      }
    }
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

describe('race results', () => {
  const base = newProfile('p1', 'Mira', 1000);

  it('counts a finished race and a win', () => {
    const after = applyRaceResult(base, {
      bestLapMs: 40_000,
      place: 1,
      finished: true,
      carId: 'coupe',
    });
    expect(after.races).toBe(1);
    expect(after.wins).toBe(1);
    expect(after.bestLapMs).toBe(40_000);
  });

  it('does not count a race the driver did not finish', () => {
    const after = applyRaceResult(base, {
      bestLapMs: 0,
      place: 4,
      finished: false,
      carId: 'coupe',
    });
    expect(after.races).toBe(0);
    expect(after.wins).toBe(0);
    expect(after.bestLapMs).toBe(0);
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
    expect(faster.carId).toBe('eco');
  });

  it('does not mutate the profile it was given', () => {
    applyRaceResult(base, { bestLapMs: 10_000, place: 1, finished: true, carId: 'turbo' });
    expect(base.races).toBe(0);
    expect(base.bestLapMs).toBe(0);
  });
});
