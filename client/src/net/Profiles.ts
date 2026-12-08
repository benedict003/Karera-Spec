/**
 * Player profiles.
 *
 * Tries the API first. If the API cannot be reached, the game keeps working and
 * stores profiles in this browser instead, clearly labelled in the UI. A racing
 * game that refuses to start because a profile server is down is a bad game.
 */

import {
  applyRaceResult,
  newProfile,
  normaliseName,
  type PlayerProfile,
  type RaceResultInput,
} from '@clay/shared';

export type StoreMode = 'server' | 'local' | 'unknown';

const SELECTED_KEY = 'clay.selectedProfile';
const LOCAL_KEY = 'clay.localProfiles';
const TIMEOUT_MS = 2500;

function defaultApiBase(): string {
  const fromEnv = import.meta.env.VITE_API_URL;
  if (typeof fromEnv === 'string' && fromEnv.length > 0) return fromEnv.replace(/\/+$/, '');
  const { protocol, hostname } = location;
  // The API sits one port above the room port in the reference deployment.
  return `${protocol}//${hostname}:2568`;
}

export class ProfileService {
  private readonly apiBase: string;
  private modeValue: StoreMode = 'unknown';
  private cached: PlayerProfile[] = [];
  private selectedId: string | null = null;

  constructor(apiBase = defaultApiBase()) {
    this.apiBase = apiBase;
    try {
      this.selectedId = localStorage.getItem(SELECTED_KEY);
    } catch {
      this.selectedId = null;
    }
  }

  get mode(): StoreMode {
    return this.modeValue;
  }

  get apiUrl(): string {
    return this.apiBase;
  }

  get selected(): PlayerProfile | null {
    if (!this.selectedId) return null;
    return this.cached.find((p) => p.id === this.selectedId) ?? null;
  }

  get profiles(): PlayerProfile[] {
    return this.cached;
  }

  select(id: string | null): void {
    this.selectedId = id;
    try {
      if (id) localStorage.setItem(SELECTED_KEY, id);
      else localStorage.removeItem(SELECTED_KEY);
    } catch {
      // Private mode, or storage disabled. Selection still works for this session.
    }
  }

  async list(): Promise<PlayerProfile[]> {
    if (this.modeValue === 'local') {
      this.cached = readLocal();
      this.pruneSelection();
      return this.cached;
    }
    try {
      const data = await request<{ profiles: PlayerProfile[] }>(`${this.apiBase}/profiles`);
      this.cached = data.profiles ?? [];
      this.modeValue = 'server';
    } catch {
      this.modeValue = 'local';
      this.cached = readLocal();
    }
    this.pruneSelection();
    return this.cached;
  }

  async create(rawName: string): Promise<PlayerProfile> {
    const name = normaliseName(rawName);
    if (this.modeValue === 'local') return this.createLocal(name);
    try {
      const data = await request<{ profile: PlayerProfile }>(`${this.apiBase}/profiles`, {
        method: 'POST',
        body: { name },
      });
      this.cached = [data.profile, ...this.cached];
      this.select(data.profile.id);
      return data.profile;
    } catch (err) {
      if (err instanceof ApiError) throw err;
      this.modeValue = 'local';
      return this.createLocal(name);
    }
  }

  async recordResult(result: RaceResultInput): Promise<PlayerProfile | null> {
    const current = this.selected;
    if (!current) return null;

    if (this.modeValue === 'local') return this.recordLocal(current, result);

    try {
      const data = await request<{ profile: PlayerProfile }>(
        `${this.apiBase}/profiles/${current.id}/result`,
        { method: 'POST', body: result },
      );
      this.replace(data.profile);
      return data.profile;
    } catch (err) {
      if (err instanceof ApiError) return null;
      this.modeValue = 'local';
      return this.recordLocal(current, result);
    }
  }

  private createLocal(name: string): PlayerProfile {
    const profile = newProfile(localId(), name);
    const all = [profile, ...readLocal()];
    writeLocal(all);
    this.cached = all;
    this.modeValue = 'local';
    this.select(profile.id);
    return profile;
  }

  private recordLocal(profile: PlayerProfile, result: RaceResultInput): PlayerProfile {
    const updated = applyRaceResult(profile, result);
    const all = readLocal().map((p) => (p.id === profile.id ? updated : p));
    writeLocal(all);
    this.replace(updated);
    return updated;
  }

  private replace(profile: PlayerProfile): void {
    const found = this.cached.some((p) => p.id === profile.id);
    this.cached = found
      ? this.cached.map((p) => (p.id === profile.id ? profile : p))
      : [profile, ...this.cached];
  }

  private pruneSelection(): void {
    if (this.selectedId && !this.cached.some((p) => p.id === this.selectedId)) {
      this.select(this.cached[0]?.id ?? null);
    }
  }
}

class ApiError extends Error {
  constructor(
    message: string,
    readonly status: number,
  ) {
    super(message);
  }
}

async function request<T>(
  url: string,
  init: { method?: string; body?: unknown } = {},
): Promise<T> {
  const controller = new AbortController();
  const timer = setTimeout(() => controller.abort(), TIMEOUT_MS);
  try {
    const res = await fetch(url, {
      method: init.method ?? 'GET',
      headers: init.body ? { 'content-type': 'application/json' } : undefined,
      body: init.body ? JSON.stringify(init.body) : undefined,
      signal: controller.signal,
    });
    const data: unknown = await res.json().catch(() => null);
    if (!res.ok) {
      const message =
        data && typeof data === 'object' && 'error' in data
          ? String((data as { error: unknown }).error)
          : `Request failed (${res.status}).`;
      throw new ApiError(message, res.status);
    }
    return data as T;
  } finally {
    clearTimeout(timer);
  }
}

function readLocal(): PlayerProfile[] {
  try {
    const raw = localStorage.getItem(LOCAL_KEY);
    const parsed: unknown = raw ? JSON.parse(raw) : [];
    return Array.isArray(parsed) ? (parsed as PlayerProfile[]) : [];
  } catch {
    return [];
  }
}

function writeLocal(profiles: PlayerProfile[]): void {
  try {
    localStorage.setItem(LOCAL_KEY, JSON.stringify(profiles));
  } catch {
    // Storage full or blocked. The profile lives for this session only.
  }
}

function localId(): string {
  return `local_${Math.random().toString(36).slice(2, 10)}`;
}
