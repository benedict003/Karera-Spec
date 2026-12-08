/**
 * Wire types. These are the only shapes that cross the network boundary, so
 * both sides validate against them and neither side invents a field.
 */

import type { RacePhase } from './race.js';

export interface RoomOptions {
  roomName: string;
  isPrivate: boolean;
  /** Short join code, only used when isPrivate. */
  code: string | null;
  trackId: string;
  laps: number;
  maxPlayers: number;
  botFill: boolean;
  nitroEnabled: boolean;
}

export const DEFAULT_OPTIONS: RoomOptions = {
  roomName: 'Clay Cup',
  isPrivate: false,
  code: null,
  trackId: 'canyon',
  laps: 3,
  maxPlayers: 8,
  botFill: true,
  nitroEnabled: true,
};

export interface RoomSummary {
  roomId: string;
  name: string;
  trackId: string;
  clients: number;
  maxClients: number;
  isPrivate: boolean;
  phase: RacePhase;
  pingMs: number;
}

/** Client to server, 20 Hz. Ints, so the payload stays tiny. */
export interface InputMessage {
  /** Monotonic sequence number, so the server can drop stale packets. */
  seq: number;
  /** -1..1 scaled to int8. */
  steer: number;
  /** 0..1 */
  throttle: number;
  /** 0..1 */
  brake: number;
  /** 0 or 1 */
  nitro: number;
}

export interface JoinOptions {
  name: string;
  carIndex: number;
  /** Reconnect token from a previous session, if any. */
  token: string | null;
}

export interface ClientEvent {
  kind: 'lap' | 'finish' | 'bump' | 'pit' | 'nitro' | 'dry' | 'phase';
  id?: string;
  a?: string;
  b?: string;
  value?: number;
  text?: string;
}

export const PROTOCOL = {
  /** Server patch rate in milliseconds. */
  patchRateMs: 50,
  /** Server simulation rate in milliseconds. */
  tickMs: 1000 / 60,
  /** Client input send rate in milliseconds. */
  inputRateMs: 50,
  /** How far in the past remote cars are drawn, in milliseconds. */
  interpDelayMs: 100,
  /** A client may push at most this many nitro charges per race. */
  maxNitroPerRace: 3,
} as const;

export function validateOptions(input: Partial<RoomOptions>): RoomOptions {
  const o = { ...DEFAULT_OPTIONS, ...input };
  return {
    roomName: String(o.roomName).slice(0, 28) || 'Clay Cup',
    isPrivate: Boolean(o.isPrivate),
    code: o.isPrivate ? normaliseCode(o.code) : null,
    trackId: String(o.trackId),
    laps: clampInt(o.laps, 1, 9, DEFAULT_OPTIONS.laps),
    maxPlayers: clampInt(o.maxPlayers, 2, 20, DEFAULT_OPTIONS.maxPlayers),
    botFill: Boolean(o.botFill),
    nitroEnabled: Boolean(o.nitroEnabled),
  };
}

function clampInt(v: unknown, lo: number, hi: number, fallback: number): number {
  const n = Math.round(Number(v));
  if (!Number.isFinite(n)) return fallback;
  return Math.min(hi, Math.max(lo, n));
}

const CODE_ALPHABET = 'ABCDEFGHJKLMNPQRSTUVWXYZ23456789';

export function makeCode(rng: () => number = Math.random): string {
  let s = '';
  for (let i = 0; i < 5; i++) {
    s += CODE_ALPHABET[Math.floor(rng() * CODE_ALPHABET.length)];
  }
  return s;
}

function normaliseCode(code: string | null): string | null {
  if (!code) return null;
  const cleaned = code.toUpperCase().replace(/[^A-Z0-9]/g, '').slice(0, 5);
  return cleaned.length === 5 ? cleaned : null;
}
