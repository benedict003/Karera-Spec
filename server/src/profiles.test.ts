import { mkdtemp, rm, writeFile } from 'node:fs/promises';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { afterEach, beforeEach, describe, expect, it } from 'vitest';
import { CAR_PRICES, STARTING_MONEY, STARTER_CAR, racePayout } from '@clay/shared';
import { ProfileError, ProfileStore } from './profiles.js';

let dir = '';
let dbFile = '';
let store: ProfileStore;

async function open(legacyJson: string | null = null): Promise<ProfileStore> {
  const next = new ProfileStore(dbFile, legacyJson);
  await next.load();
  return next;
}

/** Records `wins` victories (1,000 cr each at current pay) and returns the balance. */
async function earnWins(id: string, wins: number): Promise<number> {
  let money = store.get(id)!.money;
  for (let i = 0; i < wins; i++) {
    const outcome = await store.recordResult(id, {
      bestLapMs: 40_000,
      place: 1,
      finished: true,
      carId: STARTER_CAR,
    });
    money = outcome.profile.money;
  }
  return money;
}

/** Balance needed to afford the Eco: opening money plus 15 wins lands exactly on its price. */
async function earnForEco(id: string): Promise<number> {
  return earnWins(id, Math.ceil((CAR_PRICES.eco - STARTING_MONEY) / racePayout({ finished: true, place: 1 })));
}

beforeEach(async () => {
  dir = await mkdtemp(join(tmpdir(), 'clay-'));
  dbFile = join(dir, 'clay.db');
  store = await open();
});

afterEach(async () => {
  store.close();
  await rm(dir, { recursive: true, force: true });
});

describe('creating a driver', () => {
  it('starts with the starter car, the opening balance and a ledger row', async () => {
    const profile = await store.create('Mira');
    expect(profile.money).toBe(STARTING_MONEY);
    expect(profile.ownedCars).toEqual([STARTER_CAR]);
    expect(profile.carId).toBe(STARTER_CAR);
    // The grind gate: the cheapest shop car costs more than the opening balance.
    expect(CAR_PRICES.eco).toBeGreaterThan(profile.money);
  });

  it('refuses a duplicate name whatever the case', async () => {
    await store.create('Mira');
    await expect(store.create('mira')).rejects.toBeInstanceOf(ProfileError);
  });

  it('survives a restart: the database is the save file', async () => {
    const created = await store.create('Mira');
    store.close();
    store = await open();
    const loaded = store.get(created.id);
    expect(loaded?.name).toBe('Mira');
    expect(loaded?.money).toBe(STARTING_MONEY);
    expect(loaded?.ownedCars).toEqual([STARTER_CAR]);
  });
});

describe('login', () => {
  it('logs in with the right password and refuses the wrong one', async () => {
    const driver = await store.create('Mira', 'correct horse');
    expect(driver.passwordSet).toBe(true);
    const ok = store.login(driver.id, 'correct horse');
    expect(ok?.profile.id).toBe(driver.id);
    expect(ok?.token).toBeTruthy();
    expect(store.login(driver.id, 'wrong')).toBeNull();
    expect(store.get(driver.id)?.passwordSet).toBe(true);
  });

  it('sets a password on a legacy profile and verifies session tokens', async () => {
    const driver = await store.create('Mira');
    expect(driver.passwordSet).toBe(false);
    const updated = await store.setPassword(driver.id, 'newpass');
    expect(updated.passwordSet).toBe(true);
    expect(store.login(driver.id, 'newpass')).not.toBeNull();
    const { token } = store.login(driver.id, 'newpass')!;
    expect(store.verifySession(token, driver.id)).toBe(true);
    expect(store.verifySession(token, 'someone-else')).toBe(false);
    await expect(store.setPassword(driver.id, 'another1', 'wrong')).rejects.toMatchObject({
      status: 401,
    });
  });
});

describe('the shop', () => {
  it('takes the credits and puts the car in the garage', async () => {
    const driver = await store.create('Mira');
    const earned = await earnForEco(driver.id);
    const outcome = await store.buy(driver.id, 'eco');
    expect(outcome.price).toBe(CAR_PRICES.eco);
    expect(outcome.profile.money).toBe(earned - CAR_PRICES.eco);
    expect(outcome.profile.ownedCars).toEqual([STARTER_CAR, 'eco']);
    expect(outcome.profile.carId).toBe('eco');
  });

  it('refuses a car the driver cannot afford', async () => {
    const driver = await store.create('Mira');
    await expect(store.buy(driver.id, 'turbo')).rejects.toMatchObject({ status: 409 });
    expect(store.get(driver.id)?.money).toBe(STARTING_MONEY);
  });

  it('refuses the same car twice', async () => {
    const driver = await store.create('Mira');
    await earnForEco(driver.id);
    await store.buy(driver.id, 'eco');
    await expect(store.buy(driver.id, 'eco')).rejects.toMatchObject({ status: 422 });
  });

  it('keeps the purchase after a restart', async () => {
    const driver = await store.create('Mira');
    const earned = await earnForEco(driver.id);
    await store.buy(driver.id, 'eco');
    store.close();
    store = await open();
    const loaded = store.get(driver.id);
    expect(loaded?.ownedCars).toEqual([STARTER_CAR, 'eco']);
    expect(loaded?.money).toBe(earned - CAR_PRICES.eco);
    expect(loaded?.carId).toBe('eco');
  });
});

describe('races', () => {
  it('records the result and pays the race out', async () => {
    const driver = await store.create('Mira');
    const outcome = await store.recordResult(driver.id, {
      bestLapMs: 40_000,
      place: 1,
      finished: true,
      carId: STARTER_CAR,
    });
    expect(outcome.payout).toBe(racePayout({ finished: true, place: 1 }));
    expect(outcome.profile.races).toBe(1);
    expect(outcome.profile.wins).toBe(1);
    expect(outcome.profile.money).toBe(STARTING_MONEY + outcome.payout);
  });

  it('does not move a driver into a car they do not own', async () => {
    const driver = await store.create('Mira');
    const outcome = await store.recordResult(driver.id, {
      bestLapMs: 0,
      place: 3,
      finished: false,
      carId: 'turbo',
    });
    expect(outcome.profile.carId).toBe(STARTER_CAR);
    expect(outcome.profile.ownedCars).toEqual([STARTER_CAR]);
  });

  it('earns the next car in about three days of podiums', async () => {
    const driver = await store.create('Mira');
    let money = driver.money;
    let races = 0;
    while (money < CAR_PRICES.speedster && races < 60) {
      races++;
      const outcome = await store.recordResult(driver.id, {
        bestLapMs: 40_000,
        place: 2,
        finished: true,
        carId: STARTER_CAR,
      });
      money = outcome.profile.money;
    }
    expect(money).toBeGreaterThanOrEqual(CAR_PRICES.speedster);
    // ~34 second places from the opening balance: three days at ~11 races a day.
    expect(races).toBeGreaterThanOrEqual(25);
    expect(races).toBeLessThanOrEqual(40);
  });
});

describe('the current car', () => {
  it('remembers a car the driver owns', async () => {
    const driver = await store.create('Mira');
    await earnForEco(driver.id);
    await store.buy(driver.id, 'eco');
    const updated = await store.setCar(driver.id, STARTER_CAR);
    expect(updated.carId).toBe(STARTER_CAR);
    expect(store.get(driver.id)?.carId).toBe(STARTER_CAR);
  });

  it('refuses a car the driver does not own', async () => {
    const driver = await store.create('Mira');
    await expect(store.setCar(driver.id, 'turbo')).rejects.toMatchObject({ status: 409 });
  });
});

describe('importing the old JSON file', () => {
  it('keeps names, races and the cars those races had unlocked', async () => {
    store.close();
    const legacy = join(dir, 'profiles.json');
    await writeFile(
      legacy,
      JSON.stringify([
        {
          id: 'old1',
          name: 'Riley',
          createdAt: 1000,
          races: 6,
          wins: 2,
          bestLapMs: 35_000,
          carId: 'speedster',
        },
      ]),
      'utf8',
    );
    await rm(dbFile, { force: true });
    store = await open(legacy);

    const imported = store.get('old1');
    expect(imported?.name).toBe('Riley');
    expect(imported?.races).toBe(6);
    expect(imported?.money).toBe(STARTING_MONEY);
    // Six races used to open the Speedster; the import grants it rather than
    // taking a garage away from a returning driver.
    expect(imported?.ownedCars).toContain('speedster');
    expect(imported?.carId).toBe('speedster');
  });

  it('does nothing when the database already has drivers', async () => {
    await store.create('Mira');
    store.close();
    const legacy = join(dir, 'profiles.json');
    await writeFile(legacy, JSON.stringify([{ id: 'old1', name: 'Riley' }]), 'utf8');
    store = await open(legacy);
    expect(store.list()).toHaveLength(1);
    expect(store.get('old1')).toBeNull();
  });
});

describe('deleting a driver', () => {
  it('removes the profile and everything with it', async () => {
    const driver = await store.create('Mira');
    await earnForEco(driver.id);
    await store.buy(driver.id, 'eco');
    await store.remove(driver.id);
    expect(store.get(driver.id)).toBeNull();
    store.close();
    store = await open();
    expect(store.list()).toHaveLength(0);
  });
});
