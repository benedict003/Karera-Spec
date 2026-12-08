/**
 * Player profiles on disk.
 *
 * One JSON file, written atomically, keyed by a generated id. This is a
 * deliberate choice for a single-region game server: no database to run, no
 * migration to forget, and the whole file is small enough to rewrite on every
 * change. Swapping in Postgres means reimplementing six methods.
 */

import { randomUUID } from 'node:crypto';
import { mkdir, readFile, rename, writeFile } from 'node:fs/promises';
import { dirname } from 'node:path';
import {
  MAX_PROFILES,
  applyRaceResult,
  newProfile,
  normaliseName,
  validateName,
  type PlayerProfile,
  type RaceResultInput,
} from '@clay/shared';

export class ProfileError extends Error {
  constructor(
    message: string,
    readonly status: number,
  ) {
    super(message);
  }
}

export class ProfileStore {
  private profiles: PlayerProfile[] = [];
  private loaded = false;
  private queue: Promise<unknown> = Promise.resolve();

  constructor(private readonly file: string) {}

  async load(): Promise<void> {
    if (this.loaded) return;
    try {
      const raw = await readFile(this.file, 'utf8');
      const parsed: unknown = JSON.parse(raw);
      this.profiles = Array.isArray(parsed) ? (parsed as PlayerProfile[]) : [];
    } catch (err) {
      const code = (err as NodeJS.ErrnoException).code;
      if (code !== 'ENOENT') {
        console.warn(`[profiles] could not read ${this.file}:`, (err as Error).message);
      }
      this.profiles = [];
    }
    this.loaded = true;
  }

  /** Sorted by most recently created, so the picker shows fresh drivers first. */
  list(): PlayerProfile[] {
    return this.profiles.slice().sort((a, b) => b.createdAt - a.createdAt);
  }

  get(id: string): PlayerProfile | null {
    return this.profiles.find((p) => p.id === id) ?? null;
  }

  async create(rawName: string): Promise<PlayerProfile> {
    if (this.profiles.length >= MAX_PROFILES) {
      throw new ProfileError('The garage is full. Delete a driver first.', 409);
    }
    const name = normaliseName(rawName);
    const problem = validateName(name, this.profiles.map((p) => p.name));
    if (problem) throw new ProfileError(problem, 422);

    const profile = newProfile(randomUUID().replace(/-/g, '').slice(0, 10), name);
    this.profiles.push(profile);
    await this.persist();
    return profile;
  }

  async recordResult(id: string, raw: unknown): Promise<PlayerProfile> {
    const profile = this.get(id);
    if (!profile) throw new ProfileError('No such driver.', 404);

    const input = parseResult(raw);
    const updated = applyRaceResult(profile, input);
    this.profiles = this.profiles.map((p) => (p.id === id ? updated : p));
    await this.persist();
    return updated;
  }

  async remove(id: string): Promise<void> {
    const before = this.profiles.length;
    this.profiles = this.profiles.filter((p) => p.id !== id);
    if (this.profiles.length === before) throw new ProfileError('No such driver.', 404);
    await this.persist();
  }

  private persist(): Promise<void> {
    // Serialise writes so two quick results cannot interleave and corrupt the file.
    this.queue = this.queue.then(async () => {
      await mkdir(dirname(this.file), { recursive: true });
      const tmp = `${this.file}.tmp`;
      await writeFile(tmp, JSON.stringify(this.profiles, null, 2), 'utf8');
      await rename(tmp, this.file);
    });
    return this.queue.then(
      () => undefined,
      (err) => {
        console.error('[profiles] write failed:', (err as Error).message);
      },
    );
  }
}

function parseResult(raw: unknown): RaceResultInput {
  if (!raw || typeof raw !== 'object') throw new ProfileError('Bad result body.', 400);
  const body = raw as Record<string, unknown>;
  const bestLapMs = Number(body.bestLapMs);
  const place = Number(body.place);
  const carId = String(body.carId ?? '');
  const allowed = new Set(['coupe', 'eco', 'speedster', 'turbo']);
  if (!allowed.has(carId)) throw new ProfileError('Unknown car.', 422);
  return {
    bestLapMs: Number.isFinite(bestLapMs) && bestLapMs > 0 ? Math.min(bestLapMs, 3_600_000) : 0,
    place: Number.isFinite(place) ? Math.min(20, Math.max(1, Math.round(place))) : 99,
    finished: body.finished === true,
    carId: carId as RaceResultInput['carId'],
  };
}
