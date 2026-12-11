/**
 * Player profiles, wallets and the shop.
 *
 * Tries the API first. If the API cannot be reached, the game keeps working and
 * stores profiles in this browser instead, clearly labelled in the UI. A racing
 * game that refuses to start because a profile server is down is a bad game.
 *
 * The purchase rules come from `@clay/shared`, so the offline fallback charges
 * the same price, refuses the same cars and says the same words as the server.
 */

import {
  applyPaint,
  applyRaceResult,
  applyUpgrade,
  buyCar,
  newProfile,
  normaliseName,
  repairProfile,
  type PlayerProfile,
  type RaceResultInput,
  type UpgradeKind,
} from '@clay/shared';

export type StoreMode = 'server' | 'local' | 'unknown';

const SELECTED_KEY = 'clay.selectedProfile';
const LOCAL_KEY = 'clay.localProfiles';
const TOKEN_KEY = 'clay.sessionToken';
const SESSION_PROFILE_KEY = 'clay.sessionProfile';
const TIMEOUT_MS = 2500;

function storageGet(key: string): string | null {
  try {
    return localStorage.getItem(key);
  } catch {
    return null;
  }
}

function storageSet(key: string, value: string): void {
  try {
    localStorage.setItem(key, value);
  } catch {
    // Storage blocked. The session holds for this page load only.
  }
}

function storageRemove(key: string): void {
  try {
    localStorage.removeItem(key);
  } catch {
    // Nothing to clean up.
  }
}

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

  /** True when a stored login session matches the selected driver. */
  hasSession(): boolean {
    const token = storageGet(TOKEN_KEY);
    const sessionProfile = storageGet(SESSION_PROFILE_KEY);
    return Boolean(token && sessionProfile && sessionProfile === this.selectedId && this.selected);
  }

  /** Logs in by id or driver name + password. Opens the session Game then uses. */
  async login(identifier: string, password: string): Promise<PlayerProfile> {
    if (this.modeValue === 'local') {
      const all = readLocal();
      const found = all.find(
        (p) => p.id === identifier || p.name.toLowerCase() === identifier.trim().toLowerCase(),
      );
      if (!found) throw new Error('Wrong driver or password.');
      this.cached = all;
      this.select(found.id);
      return found;
    }
    const data = await request<{ token: string; profile: PlayerProfile }>(`${this.apiBase}/auth/login`, {
      method: 'POST',
      body: { id: identifier, password },
    });
    const profile = repairProfile(data.profile);
    if (!profile) throw new ApiError('The server sent a profile that cannot be read.', 500);
    storageSet(TOKEN_KEY, data.token);
    storageSet(SESSION_PROFILE_KEY, profile.id);
    this.replace(profile);
    this.select(profile.id);
    this.modeValue = 'server';
    return profile;
  }

  /** Sets the selected driver's password (server verifies the session token). */
  async setPassword(password: string): Promise<PlayerProfile> {
    const current = this.selected;
    if (!current) throw new Error('Pick a driver first.');
    if (this.modeValue === 'local') {
      const updated = { ...current, passwordSet: true };
      this.replaceLocal(updated);
      return updated;
    }
    const data = await request<{ profile: PlayerProfile }>(
      `${this.apiBase}/profiles/${current.id}/password`,
      { method: 'POST', body: { password } },
    );
    const profile = repairProfile(data.profile);
    if (!profile) throw new ApiError('The server could not save that password.', 500);
    this.replace(profile);
    return profile;
  }

  logout(): void {
    storageRemove(TOKEN_KEY);
    storageRemove(SESSION_PROFILE_KEY);
    this.select(null);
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
      this.cached = (data.profiles ?? []).map((p) => repairProfile(p)).filter(isProfile);
      this.modeValue = 'server';
    } catch {
      this.modeValue = 'local';
      this.cached = readLocal();
    }
    this.pruneSelection();
    return this.cached;
  }

  async create(rawName: string, rawPassword?: string): Promise<PlayerProfile> {
    const name = normaliseName(rawName);
    if (this.modeValue === 'local') return this.createLocal(name);
    try {
      const data = await request<{ profile: PlayerProfile }>(`${this.apiBase}/profiles`, {
        method: 'POST',
        body: { name, password: rawPassword || undefined },
      });
      const profile = repairProfile(data.profile);
      if (!profile) throw new ApiError('The server sent a profile that cannot be read.', 500);
      this.replace(profile);
      this.select(profile.id);
      return profile;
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
      const profile = repairProfile(data.profile);
      if (!profile) return null;
      this.replace(profile);
      return profile;
    } catch (err) {
      if (err instanceof ApiError) return null;
      this.modeValue = 'local';
      return this.recordLocal(current, result);
    }
  }

  /**
   * Buys a car. Throws an Error whose message is written for the player, so the
   * shop can put it straight under the cards.
   */
  async buy(rawCarId: string): Promise<PlayerProfile> {
    const current = this.selected;
    if (!current) throw new Error('Pick a driver first.');

    if (this.modeValue === 'local') return this.buyLocal(current, rawCarId);

    try {
      const data = await request<{ profile: PlayerProfile }>(
        `${this.apiBase}/profiles/${current.id}/buy`,
        { method: 'POST', body: { carId: rawCarId } },
      );
      const profile = repairProfile(data.profile);
      if (!profile) throw new ApiError('The server could not complete the purchase.', 500);
      this.replace(profile);
      return profile;
    } catch (err) {
      // A refusal (409/422) is the shop's answer, not a reason to go offline.
      if (err instanceof ApiError) throw err;
      this.modeValue = 'local';
      return this.buyLocal(current, rawCarId);
    }
  }

  /**
   * Remembers the car the driver is using and returns the updated profile.
   * Throws on failure (e.g. an expired login session) so callers that make
   * this a user-facing choice — the garage's "make current car" — can react
   * instead of silently leaving the old car current. Race-start callers
   * catch and ignore: a race must start even when the server has gone quiet.
   */
  async setCar(rawCarId: string): Promise<PlayerProfile> {
    const current = this.selected;
    if (!current) throw new Error('Pick a driver first.');
    if (current.carId === rawCarId) return current;

    if (this.modeValue === 'local') {
      const updated = { ...current, carId: rawCarId as PlayerProfile['carId'] };
      this.replaceLocal(updated);
      return updated;
    }
    const data = await request<{ profile: PlayerProfile }>(
      `${this.apiBase}/profiles/${current.id}/car`,
      { method: 'POST', body: { carId: rawCarId } },
    );
    const profile = repairProfile(data.profile);
    if (!profile) throw new ApiError('The server sent a profile that cannot be read.', 500);
    this.replace(profile);
    return profile;
  }

  /** Levels one upgrade track on a car. Throws a player-facing Error on refusal. */
  async upgrade(rawCarId: string, kind: UpgradeKind): Promise<PlayerProfile> {
    const current = this.selected;
    if (!current) throw new Error('Pick a driver first.');

    if (this.modeValue === 'local') return this.upgradeLocal(current, rawCarId, kind);

    try {
      const data = await request<{ profile: PlayerProfile }>(
        `${this.apiBase}/profiles/${current.id}/upgrade`,
        { method: 'POST', body: { carId: rawCarId, kind } },
      );
      const profile = repairProfile(data.profile);
      if (!profile) throw new ApiError('The server could not take that upgrade.', 500);
      this.replace(profile);
      return profile;
    } catch (err) {
      if (err instanceof ApiError) throw err;
      this.modeValue = 'local';
      return this.upgradeLocal(current, rawCarId, kind);
    }
  }

  /** Saves a custom paint colour for one car ('' is factory paint). */
  async paint(rawCarId: string, color: string): Promise<PlayerProfile> {
    const current = this.selected;
    if (!current) throw new Error('Pick a driver first.');

    if (this.modeValue === 'local') return this.paintLocal(current, rawCarId, color);

    try {
      const data = await request<{ profile: PlayerProfile }>(
        `${this.apiBase}/profiles/${current.id}/paint`,
        { method: 'POST', body: { carId: rawCarId, color } },
      );
      const profile = repairProfile(data.profile);
      if (!profile) throw new ApiError('The server could not save that paint.', 500);
      this.replace(profile);
      return profile;
    } catch (err) {
      if (err instanceof ApiError) throw err;
      this.modeValue = 'local';
      return this.paintLocal(current, rawCarId, color);
    }
  }

  private upgradeLocal(current: PlayerProfile, rawCarId: string, kind: UpgradeKind): PlayerProfile {
    const result = applyUpgrade(current, rawCarId, kind);
    if (!result.ok) throw new ApiError(result.message, 409);
    this.replaceLocal(result.profile);
    return result.profile;
  }

  private paintLocal(current: PlayerProfile, rawCarId: string, color: string): PlayerProfile {
    const result = applyPaint(current, rawCarId, color);
    if ('ok' in result && result.ok === false) {
      throw new ApiError((result as { message: string }).message, 422);
    }
    const profile = result as PlayerProfile;
    this.replaceLocal(profile);
    return profile;
  }

  private buyLocal(current: PlayerProfile, rawCarId: string): PlayerProfile {
    const result = buyCar(current, rawCarId);
    if (!result.ok) throw new ApiError(result.message, 409);
    this.replaceLocal(result.profile);
    return result.profile;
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

  private replaceLocal(profile: PlayerProfile): void {
    const all = readLocal().map((p) => (p.id === profile.id ? profile : p));
    writeLocal(all);
    this.replace(profile);
  }

  private replace(profile: PlayerProfile): void {
    const found = this.cached.some((p) => p.id === profile.id);
    this.cached = found
      ? this.cached.map((p) => (p.id === profile.id ? profile : p))
      : [profile, ...this.cached];
  }

  private pruneSelection(): void {
    if (this.cached.length === 0) {
      if (this.selectedId) this.select(null);
      return;
    }
    // A saved id that no longer exists, or none at all (first visit, or after the
    // last driver was deleted), falls back to the newest driver rather than
    // leaving the hub saying "No driver yet" while profiles exist.
    if (!this.selectedId || !this.cached.some((p) => p.id === this.selectedId)) {
      this.select(this.cached[0]!.id);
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
    const token = storageGet(TOKEN_KEY);
    const headers: Record<string, string> = {};
    if (init.body) headers['content-type'] = 'application/json';
    if (token) headers.authorization = `Bearer ${token}`;
    const res = await fetch(url, {
      method: init.method ?? 'GET',
      headers: Object.keys(headers).length > 0 ? headers : undefined,
      body: init.body ? JSON.stringify(init.body) : undefined,
      signal: controller.signal,
    });
    const data: unknown = await res.json().catch(() => null);
    if (res.status === 401) {
      // Stale session (e.g. server restarted): drop it so the next load
      // shows the login gate instead of failing mutations silently.
      storageRemove(TOKEN_KEY);
      storageRemove(SESSION_PROFILE_KEY);
    }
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
    if (!Array.isArray(parsed)) return [];
    return parsed.map((entry) => repairProfile(entry)).filter(isProfile);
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

function isProfile(value: PlayerProfile | null): value is PlayerProfile {
  return value !== null;
}

function localId(): string {
  return `local_${Math.random().toString(36).slice(2, 10)}`;
}
