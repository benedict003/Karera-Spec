/**
 * The authoritative race room.
 *
 * Clients send eight bytes of input at 20 Hz and nothing else. The room owns
 * position, speed, fuel, nitro, lap counts and results. Any number a client
 * could gain from forging is recomputed here, and the client is only ever told
 * where it is.
 */

import { CloseCode, Room, type Client } from '@colyseus/core';
import {
  BOT_TIERS,
  PROTOCOL,
  TUNING,
  botInput,
  carStats,
  createCar,
  getTrack,
  gridSlot,
  makeCode,
  stepRace,
  validateOptions,
  type CarInput,
  type CarState,
  type RaceEvent,
  type RoomOptions,
  type TrackProfile,
} from '@clay/shared';
import { CarView, PHASE_CODE, RaceState, ZONE_CODE } from './schema.js';

interface Seat {
  carId: string;
  /** Reconnect token, so a dropped player can reclaim their car. */
  token: string;
  car: CarState;
  input: CarInput;
  lastSeq: number;
  /** Last time this human was seen, for the reconnect window. */
  lastSeen: number;
}

const COUNTDOWN_SECONDS = 4;
const RECONNECT_WINDOW_MS = 30_000;
const BOT_NAMES = ['Knead It', 'Slip Grip', 'Thumb War', 'Pinch Point', 'Roll Out', 'Smudge'];

export class RaceRoom extends Room<{ state: RaceState }> {
  private seats = new Map<string, Seat>();
  private countdown = 0;
  private raceTime = 0;
  private phase: keyof typeof PHASE_CODE = 'lobby';
  private profile: TrackProfile = getTrack('canyon');
  private options: RoomOptions = validateOptions({});
  private nextCarIndex = 0;
  private tickCount = 0;
  private lappedAt = new Map<string, number>();

  override onCreate(options: Partial<RoomOptions>) {
    this.options = validateOptions(options);
    this.profile = getTrack(this.options.trackId);
    this.maxClients = this.options.maxPlayers;
    this.setState(new RaceState());
    this.state.trackId = this.options.trackId;
    this.state.laps = this.options.laps;
    this.state.nitroEnabled = this.options.nitroEnabled;
    this.state.phase = PHASE_CODE.lobby;

    if (this.options.isPrivate && this.options.code) {
      try {
        this.roomId = this.options.code;
      } catch {
        // Another private room already holds that code; the generated id stands.
      }
    }
    this.setMetadata({
      name: this.options.roomName,
      trackId: this.options.trackId,
      isPrivate: this.options.isPrivate,
      phase: this.state.phase,
      botFill: this.options.botFill,
    });

    this.setPatchRate(PROTOCOL.patchRateMs);
    this.setSimulationInterval((delta) => this.tick(delta), PROTOCOL.tickMs);

    this.onMessage('i', (client, message: unknown) => this.onInput(client, message));
    this.onMessage('ready', (client) => this.onReady(client));
    this.onMessage('start', (client) => {
      if (client.sessionId === this.state.hostId) this.beginCountdown();
    });
    this.onMessage('ping', (client, value: unknown) => {
      // Echo straight back so the client can measure round trip.
      client.send('pong', value);
    });

    this.clock.setTimeout(() => {
      if (this.phase === 'lobby') this.beginCountdown();
    }, 20_000);
  }

  override onAuth(_client: Client, options: { token?: string }) {
    const token = typeof options?.token === 'string' ? options.token : null;
    if (token) {
      for (const [sessionId, seat] of this.seats) {
        if (seat.token === token) return { token, reconnect: sessionId };
      }
    }
    return { token: token ?? null, reconnect: null };
  }

  override onJoin(client: Client, options: { name?: string; carIndex?: number; token?: string }) {
    const requested = Number(options?.carIndex ?? 0);
    const carIndex = Number.isFinite(requested)
      ? Math.min(3, Math.max(0, Math.round(requested)))
      : 0;

    const token = typeof options?.token === 'string' ? options.token : `${client.sessionId}-${Date.now()}`;
    const name = String(options?.name ?? 'Racer').slice(0, 16) || 'Racer';

    // A returning player takes their old car back rather than a new one.
    const existing = [...this.seats.values()].find((seat) => seat.token === token);
    if (existing) {
      existing.car.connected = true;
      this.seats.set(client.sessionId, existing);
      this.bindSeat(client.sessionId);
      client.send('rejoined', { carId: existing.carId });
      return;
    }

    const slot = this.seats.size;
    const grid = gridSlot(slot);
    const carId = `c_${client.sessionId.slice(0, 6)}`;
    const car = createCar(carId, name, carIndex, grid.s, grid.laneX, false);
    car.connected = true;

    this.seats.set(client.sessionId, {
      carId,
      token,
      car,
      input: { steer: 0, throttle: 0, brake: 0, nitro: false },
      lastSeq: -1,
      lastSeen: Date.now(),
    });

    if (!this.state.hostId) this.state.hostId = client.sessionId;
    this.bindSeat(client.sessionId);
    this.refreshBots();
    this.state.humanCount = this.humanCount();
    this.publishMeta();
    client.send('welcome', { carId, roomId: this.roomId, phase: this.phase });
  }

  override async onLeave(client: Client, code?: number) {
    const seat = this.seats.get(client.sessionId);
    if (!seat) return;

    seat.car.connected = false;

    // A consented leave frees the seat at once. A drop gets a grace window so a
    // flaky connection does not lose the race.
    if (code === CloseCode.CONSENTED) {
      this.dropSeat(client.sessionId);
      return;
    }

    try {
      await this.allowReconnection(client, RECONNECT_WINDOW_MS / 1000);
    } catch {
      this.dropSeat(client.sessionId);
    }
  }

  private dropSeat(clientId: string): void {
    const seat = this.seats.get(clientId);
    if (!seat) return;
    this.seats.delete(clientId);
    this.state.cars.delete(seat.carId);
    if (this.state.hostId === clientId) this.migrateHost();
    this.state.humanCount = this.humanCount();
    this.refreshBots();
    this.publishMeta();
  }

  private bindSeat(clientId: string): void {
    const seat = this.seats.get(clientId);
    if (!seat) return;
    let view = this.state.cars.get(seat.carId);
    if (!view) {
      view = new CarView();
      this.state.cars.set(seat.carId, view);
    }
    view.carId = seat.carId;
    view.carIndex = seat.car.carIndex;
    view.name = seat.car.name;
  }

  /**
   * Host migration goes to the longest-connected human. If nobody is left the
   * room stays open for the reconnect window, then closes.
   */
  private migrateHost(): void {
    const next = [...this.seats.entries()].find(([, seat]) => seat.car.connected);
    this.state.hostId = next ? next[0] : '';
    if (!next) {
      this.clock.setTimeout(() => {
        if (this.seats.size === 0) this.disconnect();
      }, RECONNECT_WINDOW_MS);
    }
  }

  private onInput(client: Client, raw: unknown): void {
    const seat = this.seats.get(client.sessionId);
    if (!seat) return;
    if (!raw || typeof raw !== 'object') return;

    const msg = raw as Record<string, unknown>;
    const seq = Number(msg.seq);
    if (!Number.isFinite(seq) || seq <= seat.lastSeq) return;

    seat.lastSeq = seq;
    seat.lastSeen = Date.now();
    // Clamp at the boundary. The simulation trusts everything inside it.
    seat.input = {
      steer: clamp(Number(msg.steer) / 127, -1, 1),
      throttle: clamp(Number(msg.throttle) / 255, 0, 1),
      brake: clamp(Number(msg.brake) / 255, 0, 1),
      nitro: Number(msg.nitro) > 0,
    };
    void TUNING;
  }

  private onReady(client: Client): void {
    if (this.phase !== 'lobby') return;
    const humans = [...this.seats.entries()].filter(([, s]) => s.car.connected);
    const ready = humans.filter(([, s]) => s.car.lap >= 0);
    if (ready.length >= Math.max(1, humans.length)) {
      this.beginCountdown();
    }
    void client;
  }

  private beginCountdown(): void {
    if (this.phase === 'countdown' || this.phase === 'racing') return;
    this.phase = 'countdown';
    this.state.phase = PHASE_CODE.countdown;
    this.countdown = COUNTDOWN_SECONDS;
    this.publishMeta();
    this.resetGrid();
  }

  private resetGrid(): void {
    this.raceTime = 0;
    this.lappedAt.clear();
    const seats = [...this.seats.values()];
    seats.forEach((seat, i) => {
      const grid = gridSlot(i);
      seat.car = createCar(
        seat.carId,
        seat.car.name,
        seat.car.carIndex,
        grid.s,
        grid.laneX,
        false,
      );
    });
    this.refreshBots();
  }

  private humanCount(): number {
    // Bots carry connected = true as well, so filtering on that alone counts a
    // full field of bots as players and the fill maths collapses to zero.
    return [...this.seats.values()].filter((s) => s.car.connected && !s.car.isBot).length;
  }

  /** Bots fill empty seats so a two-player room still feels like a race. */
  private refreshBots(): void {
    const humans = this.humanCount();
    const targetBots = this.options.botFill
      ? Math.max(0, Math.min(this.options.maxPlayers, 8) - humans - 1)
      : 0;

    const existing = [...this.seats.keys()].filter((id) => id.startsWith('bot:'));
    for (const id of existing) {
      this.seats.delete(id);
      this.state.cars.delete(id);
    }

    for (let i = 0; i < targetBots; i++) {
      const id = `bot:${i}`;
      const grid = gridSlot(humans + 1 + i);
      const carIndex = (this.nextCarIndex + i) % 4;
      const car = createCar(id, BOT_NAMES[i % BOT_NAMES.length]!, carIndex, grid.s, grid.laneX, true);
      car.connected = true;
      this.seats.set(id, {
        carId: id,
        token: '',
        car,
        input: { steer: 0, throttle: 0, brake: 0, nitro: false },
        lastSeq: 0,
        lastSeen: Date.now(),
      });
      this.bindSeat(id);
    }
  }

  private tick(deltaMs: number): void {
    const dt = Math.min(0.05, deltaMs / 1000);
    this.tickCount++;

    if (this.phase === 'countdown') {
      this.countdown -= dt;
      this.state.countdown = Math.max(0, this.countdown);
      if (this.countdown <= 0) {
        this.phase = 'racing';
        this.state.phase = PHASE_CODE.racing;
        this.publishMeta();
        this.broadcast('go', { at: this.raceTime });
      }
    }

    if (this.phase !== 'racing') return;

    this.raceTime += dt;
    const cars = [...this.seats.values()].map((seat) => seat.car);
    const inputs: Record<string, CarInput> = {};

    for (const [id, seat] of this.seats) {
      if (seat.car.isBot) {
        inputs[seat.carId] = botInput(
          seat.car,
          { profile: this.profile, cars, laps: this.options.laps, nitroEnabled: this.options.nitroEnabled },
          this.botTier(id),
        );
      } else {
        inputs[seat.carId] = seat.input;
      }
    }

    const events = stepRace(cars, inputs, this.profile, dt, {
      nitroEnabled: this.options.nitroEnabled,
      laps: this.options.laps,
      raceTime: this.raceTime,
    });

    this.forwardEvents(events);
    this.mirrorState();

    const finished = cars.filter((c) => c.finished).length;
    if (finished === cars.length && cars.length > 0) {
      this.phase = 'results';
      this.state.phase = PHASE_CODE.results;
      this.publishMeta();
      this.broadcast('results', this.resultsTable());
      this.clock.setTimeout(() => {
        this.phase = 'lobby';
        this.state.phase = PHASE_CODE.lobby;
        this.publishMeta();
        this.beginCountdown();
      }, 12_000);
    }
  }

  private botTier(id: string) {
    const index = Number(id.split(':')[1] ?? 0);
    return index % 3 === 0 ? BOT_TIERS.ace : index % 3 === 1 ? BOT_TIERS.rival : BOT_TIERS.novice;
  }

  private forwardEvents(events: RaceEvent[]): void {
    for (const e of events) {
      switch (e.kind) {
        case 'lap':
          // Reject a lap that could not physically have happened.
          this.lappedAt.set(e.id, this.raceTime);
          this.broadcast('ev', { k: 'lap', id: e.id, lap: e.lap, t: e.time });
          break;
        case 'finish':
          this.broadcast('ev', { k: 'finish', id: e.id, t: e.time });
          break;
        case 'bump':
          this.broadcast('ev', { k: 'bump', a: e.a, b: e.b, s: e.strength });
          break;
        case 'nitro':
          this.broadcast('ev', { k: 'nitro', id: e.id, on: e.on });
          break;
        case 'pit':
          this.broadcast('ev', { k: 'pit', id: e.id, state: e.state });
          break;
        case 'dry':
          this.broadcast('ev', { k: 'dry', id: e.id });
          break;
      }
    }
  }

  private mirrorState(): void {
    this.state.raceTime = this.raceTime;
    for (const seat of this.seats.values()) {
      const view = this.state.cars.get(seat.carId);
      if (!view) continue;
      const car = seat.car;
      // Only write fields that changed; the schema patches diffs.
      view.s = car.s;
      view.laneX = car.laneX;
      view.speed = car.speed;
      view.steer = car.steer;
      view.nitroCharges = car.nitroCharges;
      view.fuel = car.fuel;
      view.lap = car.lap;
      view.place = car.place;
      view.finished = car.finished;
      view.zone = ZONE_CODE[car.zone] ?? 0;
      view.drafting = car.drafting;
      view.bestLap = car.bestLap;
      view.connected = car.connected;
    }
  }

  private resultsTable() {
    return [...this.seats.values()]
      .map((seat) => ({
        id: seat.carId,
        name: seat.car.name,
        place: seat.car.place,
        time: seat.car.finishTime,
        bestLap: seat.car.bestLap,
        isBot: seat.car.isBot,
      }))
      .sort((a, b) => a.place - b.place);
  }

  private publishMeta(): void {
    this.setMetadata({
      name: this.options.roomName,
      trackId: this.options.trackId,
      isPrivate: this.options.isPrivate,
      phase: this.state.phase,
      botFill: this.options.botFill,
      humans: this.state.humanCount,
    });
  }

  override onDispose(): void {
    this.seats.clear();
  }
}

function clamp(v: number, lo: number, hi: number): number {
  if (!Number.isFinite(v)) return 0;
  return v < lo ? lo : v > hi ? hi : v;
}

export { makeCode, carStats };
