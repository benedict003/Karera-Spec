/**
 * Player profiles, garages and wallets, stored in SQLite.
 *
 * The API still talks to six methods, but they now run against a real database:
 * creates, results and purchases are transactions, so a balance and the garage
 * that came with it cannot disagree. `wallet` is an append-only ledger; the
 * balance on `profiles` is the quick read, the ledger is the explanation.
 *
 * An older `profiles.json` is imported once, on an empty database, so drivers
 * from before credits existed keep their name, races and cars and start with the
 * opening balance.
 */

import { randomBytes, randomUUID, scryptSync, timingSafeEqual } from 'node:crypto';
import { readFile } from 'node:fs/promises';
import {
  CARS,
  MAX_PROFILES,
  STARTING_MONEY,
  STARTER_CAR,
  applyPaint,
  applyRaceResult,
  applyUpgrade,
  buyCar,
  newProfile,
  normaliseName,
  racePayout,
  repairProfile,
  tuningFor,
  validateName,
  type CarId,
  type CarTuning,
  type PlayerProfile,
  type RaceResultInput,
  type TuningMap,
  type UpgradeKind,
} from '@clay/shared';
import type { DatabaseSync } from 'node:sqlite';
import { openDatabase, transaction } from './db.js';

export class ProfileError extends Error {
  constructor(
    message: string,
    readonly status: number,
  ) {
    super(message);
  }
}

interface ProfileRow {
  id: string;
  name: string;
  created_at: number;
  races: number;
  wins: number;
  best_lap_ms: number;
  car_id: string;
  money: number;
  password_hash: string;
}

interface GarageRow {
  profile_id: string;
  car_id: string;
  engine_lvl: number;
  tires_lvl: number;
  weight_lvl: number;
  paint: string;
}

interface GarageState {
  cars: CarId[];
  upgrades: TuningMap;
}

export interface ResultOutcome {
  profile: PlayerProfile;
  /** Credits paid for this race, already included in the balance. */
  payout: number;
}

export interface PurchaseOutcome {
  profile: PlayerProfile;
  price: number;
}

export class ProfileStore {
  private db: DatabaseSync | null = null;
  /** Live login sessions: token -> profile. In-memory by design for a local game. */
  private sessions = new Map<string, { profileId: string; expiresAt: number }>();

  /**
   * @param file      Path to the SQLite file. `:memory:` is used by the tests.
   * @param legacyJson Old single-file store, imported when the database is empty.
   */
  constructor(
    private readonly file: string,
    private readonly legacyJson: string | null = null,
  ) {}

  async load(): Promise<void> {
    if (this.db) return;
    this.db = openDatabase(this.file);
    await this.importLegacy();
  }

  close(): void {
    this.db?.close();
    this.db = null;
  }

  /** Newest first, so the picker shows fresh drivers at the top. */
  list(): PlayerProfile[] {
    const rows = this.require()
      .prepare(
        `SELECT id, name, created_at, races, wins, best_lap_ms, car_id, money, password_hash
           FROM profiles
          ORDER BY created_at DESC`,
      )
      .all() as unknown as ProfileRow[];
    const garages = this.garages();
    return rows.map((row) => rowToProfile(row, garages.get(row.id) ?? { cars: [], upgrades: {} }));
  }

  get(id: string): PlayerProfile | null {
    const row = this.require()
      .prepare(
        `SELECT id, name, created_at, races, wins, best_lap_ms, car_id, money, password_hash
           FROM profiles WHERE id = ?`,
      )
      .get(id) as unknown as ProfileRow | undefined;
    if (!row) return null;
    return rowToProfile(row, this.garageOf(id));
  }

  async create(rawName: string, rawPassword?: string): Promise<PlayerProfile> {
    const db = this.require();
    const count = Number(
      db.prepare('SELECT COUNT(*) AS n FROM profiles').get()?.['n'] ?? 0,
    );
    if (count >= MAX_PROFILES) {
      throw new ProfileError('The garage is full. Delete a driver first.', 409);
    }
    const name = normaliseName(rawName);
    const taken = (
      db.prepare('SELECT name FROM profiles').all() as unknown as Array<{ name: string }>
    ).map((row) => row.name);
    const problem = validateName(name, taken);
    if (problem) throw new ProfileError(problem, 422);
    const password = String(rawPassword ?? '');
    if (password && password.length < 4) {
      throw new ProfileError('Password must be at least 4 characters.', 422);
    }

    const profile = newProfile(randomId(), name);
    if (password) profile.passwordSet = true;
    try {
      transaction(db, () => {
        db.prepare(
          `INSERT INTO profiles (id, name, created_at, races, wins, best_lap_ms, car_id, money, password_hash)
           VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?)`,
        ).run(
          profile.id,
          profile.name,
          profile.createdAt,
          profile.races,
          profile.wins,
          profile.bestLapMs,
          profile.carId,
          profile.money,
          password ? hashPassword(password) : '',
        );
        for (const carId of profile.ownedCars) {
          db.prepare(
            'INSERT INTO garage (profile_id, car_id, acquired_at, price_paid) VALUES (?, ?, ?, 0)',
          ).run(profile.id, carId, profile.createdAt);
        }
        this.logMoney(db, profile, {
          kind: 'start',
          amount: profile.money,
          balance: profile.money,
          detail: 'opening balance',
        });
      });
    } catch (err) {
      // The UNIQUE index on name is the last word on duplicates.
      if (/UNIQUE|constraint/i.test((err as Error).message)) {
        throw new ProfileError('That name is already driving.', 422);
      }
      throw err;
    }
    return profile;
  }

  /** Verifies a password (by id or name) and opens a session. Null on failure. */
  login(identifier: string, password: string): { token: string; profile: PlayerProfile } | null {
    const row = this.require()
      .prepare(
        `SELECT id, name, created_at, races, wins, best_lap_ms, car_id, money, password_hash
           FROM profiles WHERE id = ? OR name = ? COLLATE NOCASE`,
      )
      .get(identifier, identifier) as unknown as ProfileRow | undefined;
    if (!row) return null;
    const stored = String(row.password_hash ?? '');
    if (stored && !verifyPassword(password, stored)) return null;
    const token = randomUUID();
    this.sessions.set(token, {
      profileId: String(row.id),
      expiresAt: Date.now() + 30 * 86_400_000,
    });
    return { token, profile: rowToProfile(row, this.garageOf(String(row.id))) };
  }

  verifySession(token: string | null | undefined, profileId: string): boolean {
    if (!token) return false;
    const session = this.sessions.get(token);
    if (!session) return false;
    if (session.expiresAt < Date.now()) {
      this.sessions.delete(token);
      return false;
    }
    return session.profileId === profileId;
  }

  /** Sets (or changes, with the current password) a driver's login password. */
  async setPassword(id: string, rawPassword: unknown, rawCurrent?: unknown): Promise<PlayerProfile> {
    const db = this.require();
    const profile = this.get(id);
    if (!profile) throw new ProfileError('No such driver.', 404);
    const password = String(rawPassword ?? '');
    if (password.length < 4) throw new ProfileError('Password must be at least 4 characters.', 422);
    const row = db
      .prepare('SELECT password_hash FROM profiles WHERE id = ?')
      .get(id) as unknown as { password_hash: string } | undefined;
    const stored = String(row?.password_hash ?? '');
    if (stored && !verifyPassword(String(rawCurrent ?? ''), stored)) {
      throw new ProfileError('Current password is wrong.', 401);
    }
    db.prepare('UPDATE profiles SET password_hash = ? WHERE id = ?').run(hashPassword(password), id);
    return { ...profile, passwordSet: true };
  }

  /** Sets a password after the API layer has verified a session token. */
  forceSetPassword(id: string, rawPassword: unknown): PlayerProfile {
    const password = String(rawPassword ?? '');
    if (password.length < 4) throw new ProfileError('Password must be at least 4 characters.', 422);
    const profile = this.get(id);
    if (!profile) throw new ProfileError('No such driver.', 404);
    this.require()
      .prepare('UPDATE profiles SET password_hash = ? WHERE id = ?')
      .run(hashPassword(password), id);
    return { ...profile, passwordSet: true };
  }

  async recordResult(id: string, raw: unknown): Promise<ResultOutcome> {
    const db = this.require();
    const profile = this.get(id);
    if (!profile) throw new ProfileError('No such driver.', 404);

    const input = parseResult(raw);
    const updated = applyRaceResult(profile, input);
    const payout = racePayout(input);

    transaction(db, () => {
      db.prepare(
        `UPDATE profiles
            SET races = ?, wins = ?, best_lap_ms = ?, car_id = ?, money = ?
          WHERE id = ?`,
      ).run(updated.races, updated.wins, updated.bestLapMs, updated.carId, updated.money, id);
      db.prepare(
        `INSERT INTO race_log (profile_id, at, car_id, place, finished, best_lap_ms, payout)
         VALUES (?, ?, ?, ?, ?, ?, ?)`,
      ).run(id, Date.now(), input.carId, input.place, input.finished ? 1 : 0, input.bestLapMs, payout);
      if (payout > 0) {
        this.logMoney(db, updated, {
          kind: 'race',
          amount: payout,
          balance: updated.money,
          detail: input.finished ? `finished ${ordinal(input.place)}` : 'did not finish',
        });
      }
    });

    return { profile: updated, payout };
  }

  /** Buys a car for a driver and makes it their current one. */
  async buy(id: string, rawCarId: unknown): Promise<PurchaseOutcome> {
    const db = this.require();
    const profile = this.get(id);
    if (!profile) throw new ProfileError('No such driver.', 404);

    const result = buyCar(profile, String(rawCarId ?? ''));
    if (!result.ok) {
      throw new ProfileError(result.message, result.code === 'not-enough-money' ? 409 : 422);
    }

    transaction(db, () => {
      db.prepare('UPDATE profiles SET money = ?, car_id = ? WHERE id = ?').run(
        result.profile.money,
        result.profile.carId,
        id,
      );
      db.prepare(
        'INSERT INTO garage (profile_id, car_id, acquired_at, price_paid) VALUES (?, ?, ?, ?)',
      ).run(id, result.profile.carId, Date.now(), result.price);
      this.logMoney(db, result.profile, {
        kind: 'purchase',
        amount: -result.price,
        balance: result.profile.money,
        detail: result.profile.carId,
      });
    });

    return { profile: result.profile, price: result.price };
  }

  /** Levels one upgrade track on a car the driver owns, taking the credits. */
  async upgrade(id: string, rawCarId: unknown, rawKind: unknown): Promise<PurchaseOutcome> {
    const db = this.require();
    const profile = this.get(id);
    if (!profile) throw new ProfileError('No such driver.', 404);
    const kind = rawKind as UpgradeKind;
    if (kind !== 'engine' && kind !== 'tires' && kind !== 'weight') {
      throw new ProfileError('Unknown upgrade.', 422);
    }
    const result = applyUpgrade(profile, String(rawCarId ?? ''), kind);
    if (!result.ok) {
      const known = asCarId(String(rawCarId ?? ''));
      throw new ProfileError(result.message, known ? 409 : 422);
    }
    const carId = parseCarId(rawCarId);
    const entry = tuningFor(result.profile, carId);
    transaction(db, () => {
      db.prepare('UPDATE profiles SET money = ? WHERE id = ?').run(result.profile.money, id);
      db.prepare(
        'UPDATE garage SET engine_lvl = ?, tires_lvl = ?, weight_lvl = ? WHERE profile_id = ? AND car_id = ?',
      ).run(entry.engine, entry.tires, entry.weight, id, carId);
      this.logMoney(db, result.profile, {
        kind: 'purchase',
        amount: -result.cost,
        balance: result.profile.money,
        detail: `upgrade:${kind}:${carId}`,
      });
    });
    return { profile: result.profile, price: result.cost };
  }

  /** Saves a custom paint colour for one owned car (free; '' is factory paint). */
  async setPaint(id: string, rawCarId: unknown, rawColor: unknown): Promise<PlayerProfile> {
    const db = this.require();
    const profile = this.get(id);
    if (!profile) throw new ProfileError('No such driver.', 404);
    const result = applyPaint(profile, String(rawCarId ?? ''), String(rawColor ?? ''));
    if ('ok' in result && result.ok === false) {
      throw new ProfileError((result as { message: string }).message, 422);
    }
    const updated = result as PlayerProfile;
    const carId = parseCarId(rawCarId);
    const paint = tuningFor(updated, carId).paint;
    db.prepare('UPDATE garage SET paint = ? WHERE profile_id = ? AND car_id = ?').run(paint, id, carId);
    return updated;
  }

  /** Remembers which car a driver is using, so the garage opens on it. */
  async setCar(id: string, rawCarId: unknown): Promise<PlayerProfile> {
    const db = this.require();
    const profile = this.get(id);
    if (!profile) throw new ProfileError('No such driver.', 404);

    const carId = parseCarId(rawCarId);
    if (!profile.ownedCars.includes(carId)) {
      throw new ProfileError('You do not own that car.', 409);
    }
    db.prepare('UPDATE profiles SET car_id = ? WHERE id = ?').run(carId, id);
    return { ...profile, carId };
  }

  async remove(id: string): Promise<void> {
    const db = this.require();
    const changes = Number(
      db.prepare('DELETE FROM profiles WHERE id = ?').run(id).changes ?? 0,
    );
    if (changes === 0) throw new ProfileError('No such driver.', 404);
  }

  private require(): DatabaseSync {
    if (!this.db) throw new Error('profile store is not open');
    return this.db;
  }

  private garageOf(id: string): GarageState {
    const rows = this.require()
      .prepare(
        `SELECT profile_id, car_id, engine_lvl, tires_lvl, weight_lvl, paint
           FROM garage WHERE profile_id = ?`,
      )
      .all(id) as unknown as GarageRow[];
    return garageStateFromRows(rows);
  }

  /** One query for every garage, grouped, so the list stays O(1) round trips. */
  private garages(): Map<string, GarageState> {
    const rows = this.require()
      .prepare('SELECT profile_id, car_id, engine_lvl, tires_lvl, weight_lvl, paint FROM garage')
      .all() as unknown as GarageRow[];
    const byProfile = new Map<string, GarageRow[]>();
    for (const row of rows) {
      const list = byProfile.get(row.profile_id) ?? [];
      list.push(row);
      byProfile.set(row.profile_id, list);
    }
    const map = new Map<string, GarageState>();
    for (const [id, list] of byProfile) map.set(id, garageStateFromRows(list));
    return map;
  }

  private logMoney(
    db: DatabaseSync,
    profile: PlayerProfile,
    entry: { kind: 'start' | 'race' | 'purchase'; amount: number; balance: number; detail: string },
  ): void {
    db.prepare(
      `INSERT INTO wallet (profile_id, kind, amount, balance, detail, at)
       VALUES (?, ?, ?, ?, ?, ?)`,
    ).run(profile.id, entry.kind, entry.amount, entry.balance, entry.detail, Date.now());
  }

  /**
   * Pulls the old JSON file into an empty database. Cars the driver had already
   * unlocked under the race-count rule are granted, because those thresholds were
   * replaced by prices and nobody should lose a garage they earned.
   */
  private async importLegacy(): Promise<void> {
    if (!this.legacyJson) return;
    const db = this.require();
    const count = Number(db.prepare('SELECT COUNT(*) AS n FROM profiles').get()?.['n'] ?? 0);
    if (count > 0) return;

    let parsed: unknown;
    try {
      parsed = JSON.parse(await readFile(this.legacyJson, 'utf8'));
    } catch (err) {
      if ((err as NodeJS.ErrnoException).code !== 'ENOENT') {
        console.warn(`[profiles] could not read ${this.legacyJson}:`, (err as Error).message);
      }
      return;
    }
    if (!Array.isArray(parsed)) return;

    const profiles = parsed
      .map((entry) => repairProfile(entry))
      .filter((entry): entry is PlayerProfile => entry !== null);
    if (profiles.length === 0) return;

    transaction(db, () => {
      for (const profile of profiles.slice(0, MAX_PROFILES)) {
        const owned = withLegacyUnlocks(profile);
        db.prepare(
          `INSERT INTO profiles (id, name, created_at, races, wins, best_lap_ms, car_id, money)
           VALUES (?, ?, ?, ?, ?, ?, ?, ?)`,
        ).run(
          profile.id,
          profile.name,
          profile.createdAt,
          profile.races,
          profile.wins,
          profile.bestLapMs,
          owned.carId,
          STARTING_MONEY,
        );
        for (const carId of owned.ownedCars) {
          db.prepare(
            'INSERT INTO garage (profile_id, car_id, acquired_at, price_paid) VALUES (?, ?, ?, 0)',
          ).run(profile.id, carId, profile.createdAt);
        }
        this.logMoney(db, profile, {
          kind: 'start',
          amount: STARTING_MONEY,
          balance: STARTING_MONEY,
          detail: 'imported with opening balance',
        });
      }
    });
    console.log(`[profiles] imported ${Math.min(profiles.length, MAX_PROFILES)} drivers from ${this.legacyJson}`);
  }
}

/** The thresholds the old race-count unlocks used, kept only for the import. */
const LEGACY_UNLOCKS: Record<CarId, number> = {
  coupe: 0,
  eco: 3,
  speedster: 6,
  turbo: 10,
  // Added after the race-count unlocks were retired, so no old profile owned one.
  trueno: 99,
  civic: 99,
  silvia: 99,
  wrx: 99,
  m3: 99,
  mustang: 99,
  rx7: 99,
  supra: 99,
  quattro: 99,
  porsche: 99,
  gtr: 99,
};

function withLegacyUnlocks(profile: PlayerProfile): PlayerProfile {
  const cars = CARS.filter(
    (car) => profile.ownedCars.includes(car.id) || profile.races >= LEGACY_UNLOCKS[car.id],
  ).map((car) => car.id);
  return {
    ...profile,
    carId: cars.includes(profile.carId) ? profile.carId : 'coupe',
    ownedCars: cars,
  };
}

function garageStateFromRows(rows: GarageRow[]): GarageState {
  const upgrades: TuningMap = {};
  for (const row of rows) {
    const car = asCarId(row.car_id);
    if (!car) continue;
    const entry: CarTuning = {
      engine: Math.max(0, Math.min(5, Math.round(Number(row.engine_lvl) || 0))),
      tires: Math.max(0, Math.min(5, Math.round(Number(row.tires_lvl) || 0))),
      weight: Math.max(0, Math.min(5, Math.round(Number(row.weight_lvl) || 0))),
      paint: typeof row.paint === 'string' && /^#[0-9a-f]{6}$/i.test(row.paint) ? row.paint.toLowerCase() : '',
    };
    if (entry.engine || entry.tires || entry.weight || entry.paint) upgrades[car] = entry;
  }
  return { cars: toCars(rows.map((r) => r.car_id)), upgrades };
}

function rowToProfile(row: ProfileRow, garage: GarageState): PlayerProfile {
  const owned = garage.cars.length > 0 ? garage.cars : [STARTER_CAR];
  const saved = asCarId(String(row.car_id));
  return {
    id: String(row.id),
    name: String(row.name),
    createdAt: Number(row.created_at),
    races: Number(row.races),
    wins: Number(row.wins),
    bestLapMs: Number(row.best_lap_ms),
    carId: saved && owned.includes(saved) ? saved : owned[0]!,
    money: Math.max(0, Math.round(Number(row.money))),
    ownedCars: owned,
    upgrades: garage.upgrades,
    passwordSet: String(row.password_hash ?? '').length > 0,
  };
}

function hashPassword(password: string): string {
  const salt = randomBytes(16).toString('hex');
  return `${salt}:${scryptSync(password, salt, 64).toString('hex')}`;
}

function verifyPassword(password: string, stored: string): boolean {
  const [salt, hash] = stored.split(':');
  if (!salt || !hash) return false;
  const expected = Buffer.from(hash, 'hex');
  const actual = scryptSync(password, salt, 64);
  return expected.length === actual.length && timingSafeEqual(expected, actual);
}

function asCarId(value: string): CarId | null {
  return CARS.some((car) => car.id === value) ? (value as CarId) : null;
}

/** Catalogue order, so a garage reads the same on every device. */
function toCars(ids: string[]): CarId[] {
  const wanted = new Set(ids);
  return CARS.filter((car) => wanted.has(car.id)).map((car) => car.id);
}

function parseCarId(raw: unknown): CarId {
  const car = asCarId(String(raw ?? ''));
  if (!car) throw new ProfileError('Unknown car.', 422);
  return car;
}

function parseResult(raw: unknown): RaceResultInput {
  if (!raw || typeof raw !== 'object') throw new ProfileError('Bad result body.', 400);
  const body = raw as Record<string, unknown>;
  const bestLapMs = Number(body.bestLapMs);
  const place = Number(body.place);
  const carId = parseCarId(body.carId);
  return {
    bestLapMs: Number.isFinite(bestLapMs) && bestLapMs > 0 ? Math.min(bestLapMs, 3_600_000) : 0,
    place: Number.isFinite(place) ? Math.min(20, Math.max(1, Math.round(place))) : 99,
    finished: body.finished === true,
    carId,
  };
}

function ordinal(place: number): string {
  const suffix =
    place % 100 >= 11 && place % 100 <= 13
      ? 'th'
      : place % 10 === 1
        ? 'st'
        : place % 10 === 2
          ? 'nd'
          : place % 10 === 3
            ? 'rd'
            : 'th';
  return `${place}${suffix}`;
}

function randomId(): string {
  return randomUUID().replace(/-/g, '').slice(0, 10);
}
