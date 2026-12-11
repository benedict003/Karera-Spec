/**
 * The database: one SQLite file, opened with Node's built-in driver.
 *
 * `node:sqlite` is part of the runtime, so there is no native module to compile
 * and nothing to run beside the game. The whole player database is one file,
 * which is also the whole backup: copy it and you have every driver, their
 * garage and their wallet.
 *
 * Schema changes are versioned through `PRAGMA user_version` and applied in a
 * transaction, so a half-applied migration cannot leave the file unusable.
 */

import { mkdirSync } from 'node:fs';
import { dirname } from 'node:path';
import { DatabaseSync } from 'node:sqlite';

export interface Migration {
  version: number;
  label: string;
  sql: string;
}

/**
 * Version 1 is the profile, garage, wallet and race log. Money is stored on the
 * profile as a balance and every movement is also written to `wallet`, so a
 * balance can always be explained from the ledger rather than trusted.
 */
export const MIGRATIONS: Migration[] = [
  {
    version: 1,
    label: 'profiles, garage, wallet, race log',
    sql: `
      CREATE TABLE profiles (
        id          TEXT PRIMARY KEY,
        name        TEXT NOT NULL COLLATE NOCASE UNIQUE,
        created_at  INTEGER NOT NULL,
        races       INTEGER NOT NULL DEFAULT 0,
        wins        INTEGER NOT NULL DEFAULT 0,
        best_lap_ms INTEGER NOT NULL DEFAULT 0,
        -- The car the driver last raced. Re-checked against the garage on write.
        car_id      TEXT NOT NULL,
        -- Integer credits. A balance below zero is a bug, not a debt.
        money       INTEGER NOT NULL CHECK (money >= 0)
      );

      CREATE TABLE garage (
        profile_id  TEXT NOT NULL REFERENCES profiles(id) ON DELETE CASCADE,
        car_id      TEXT NOT NULL,
        acquired_at INTEGER NOT NULL,
        price_paid  INTEGER NOT NULL DEFAULT 0,
        PRIMARY KEY (profile_id, car_id)
      );

      CREATE TABLE wallet (
        id         INTEGER PRIMARY KEY AUTOINCREMENT,
        profile_id TEXT NOT NULL REFERENCES profiles(id) ON DELETE CASCADE,
        kind       TEXT NOT NULL CHECK (kind IN ('start', 'race', 'purchase')),
        amount     INTEGER NOT NULL,
        balance    INTEGER NOT NULL CHECK (balance >= 0),
        detail     TEXT NOT NULL DEFAULT '',
        at         INTEGER NOT NULL
      );
      CREATE INDEX wallet_by_profile ON wallet (profile_id, id);

      CREATE TABLE race_log (
        id          INTEGER PRIMARY KEY AUTOINCREMENT,
        profile_id  TEXT NOT NULL REFERENCES profiles(id) ON DELETE CASCADE,
        at          INTEGER NOT NULL,
        car_id      TEXT NOT NULL,
        place       INTEGER NOT NULL,
        finished    INTEGER NOT NULL,
        best_lap_ms INTEGER NOT NULL,
        payout      INTEGER NOT NULL
      );
      CREATE INDEX race_log_by_profile ON race_log (profile_id, id);
    `,
  },
  {
    version: 2,
    label: 'garage tuning levels and custom paint',
    sql: `
      ALTER TABLE garage ADD COLUMN engine_lvl INTEGER NOT NULL DEFAULT 0;
      ALTER TABLE garage ADD COLUMN tires_lvl INTEGER NOT NULL DEFAULT 0;
      ALTER TABLE garage ADD COLUMN weight_lvl INTEGER NOT NULL DEFAULT 0;
      ALTER TABLE garage ADD COLUMN paint TEXT NOT NULL DEFAULT '';
    `,
  },
  {
    version: 3,
    label: 'driver login passwords (scrypt hashes, empty = no password)',
    sql: `
      ALTER TABLE profiles ADD COLUMN password_hash TEXT NOT NULL DEFAULT '';
    `,
  },
];

/** Opens (or creates) the file and brings the schema up to date. */
export function openDatabase(file: string): DatabaseSync {
  if (file !== ':memory:') {
    mkdirSync(dirname(file), { recursive: true });
  }
  const db = new DatabaseSync(file);
  // WAL keeps a reader (the lobby list) from blocking a writer (a race result).
  db.exec('PRAGMA journal_mode = WAL;');
  db.exec('PRAGMA foreign_keys = ON;');
  db.exec('PRAGMA busy_timeout = 5000;');
  migrate(db);
  return db;
}

export function schemaVersion(db: DatabaseSync): number {
  const row = db.prepare('PRAGMA user_version').get();
  return Number(row?.['user_version'] ?? 0);
}

/** Applies every migration newer than the file, each one atomically. */
export function migrate(db: DatabaseSync): number {
  let version = schemaVersion(db);
  for (const step of [...MIGRATIONS].sort((a, b) => a.version - b.version)) {
    if (step.version <= version) continue;
    db.exec('BEGIN IMMEDIATE');
    try {
      db.exec(step.sql);
      // PRAGMA does not take a bound parameter; the value is our own integer.
      db.exec(`PRAGMA user_version = ${Math.trunc(step.version)}`);
      db.exec('COMMIT');
    } catch (err) {
      db.exec('ROLLBACK');
      throw new Error(`migration ${step.version} (${step.label}) failed: ${(err as Error).message}`);
    }
    version = step.version;
  }
  return version;
}

/**
 * Runs `fn` inside a write transaction and rolls back if it throws. Used for
 * every change that touches more than one table, which is all of them: a
 * purchase writes the balance, the garage and the ledger or writes nothing.
 */
export function transaction<T>(db: DatabaseSync, fn: () => T): T {
  db.exec('BEGIN IMMEDIATE');
  try {
    const result = fn();
    db.exec('COMMIT');
    return result;
  } catch (err) {
    db.exec('ROLLBACK');
    throw err;
  }
}
