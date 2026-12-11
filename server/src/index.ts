/**
 * Server entry point.
 *
 * Two ports on purpose: Colyseus owns every request on the room port, so the
 * lobby list, health and the player profile API run beside it. A reverse proxy
 * in front of both is the production shape, and it is what lets the client use
 * one origin.
 *
 *   PORT         rooms and matchmaking (websocket + its own http API)
 *   API_PORT     /healthz, /rooms, /profiles
 */

import { createServer } from 'node:http';
import { Server } from '@colyseus/core';
import { WebSocketTransport } from '@colyseus/ws-transport';
import { dirname, join } from 'node:path';
import { fileURLToPath } from 'node:url';
import { RaceRoom } from './RaceRoom.js';
import { ProfileStore } from './profiles.js';
import { createApiServer } from './api.js';

const PORT = Number(process.env.PORT ?? 2567);
const API_PORT = Number(process.env.API_PORT ?? process.env.HEALTH_PORT ?? PORT + 1);
const CORS_ORIGIN = process.env.CORS_ORIGIN ?? '*';
// The repo-root data dir (the README's data/clay.db), wherever the server was
// launched from: npm workspaces run scripts with cwd=server/, and a cwd-based
// default silently opened server/data/clay.db instead, hiding every driver
// saved in the real database.
const DATA_DIR =
  process.env.DATA_DIR ??
  join(dirname(fileURLToPath(import.meta.url)), '..', '..', 'data');
const DB_FILE = process.env.DB_FILE ?? join(DATA_DIR, 'clay.db');

// No request handler here: Colyseus owns every request on this server.
const http = createServer();

const gameServer = new Server({
  transport: new WebSocketTransport({ server: http }),
});

gameServer.define('race', RaceRoom);

// The legacy JSON file is only read once, to import it into an empty database.
const store = new ProfileStore(DB_FILE, join(DATA_DIR, 'profiles.json'));
const api = createApiServer({ corsOrigin: CORS_ORIGIN, store });

void store
  .load()
  .then(() => {
    api.listen(API_PORT, () => {
      console.log(`api on :${API_PORT}  database ${DB_FILE}`);
    });
  })
  .catch((err: unknown) => {
    console.error('could not open the player database:', err);
    process.exit(1);
  });

void gameServer.listen(PORT).then(() => {
  console.log(`Karera Spec rooms on :${PORT} (cors ${CORS_ORIGIN})`);
});

const shutdown = (signal: string) => {
  console.log(`${signal} received, draining`);
  api.close();
  store.close();
  void gameServer.gracefullyShutdown(false).then(() => process.exit(0));
  setTimeout(() => process.exit(1), 10_000);
};

process.on('SIGTERM', () => shutdown('SIGTERM'));
process.on('SIGINT', () => shutdown('SIGINT'));
