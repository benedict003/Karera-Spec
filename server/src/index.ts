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
import { join } from 'node:path';
import { RaceRoom } from './RaceRoom.js';
import { ProfileStore } from './profiles.js';
import { createApiServer } from './api.js';

const PORT = Number(process.env.PORT ?? 2567);
const API_PORT = Number(process.env.API_PORT ?? process.env.HEALTH_PORT ?? PORT + 1);
const CORS_ORIGIN = process.env.CORS_ORIGIN ?? '*';
const DATA_DIR = process.env.DATA_DIR ?? join(process.cwd(), 'data');

// No request handler here: Colyseus owns every request on this server.
const http = createServer();

const gameServer = new Server({
  transport: new WebSocketTransport({ server: http }),
});

gameServer.define('race', RaceRoom);

const store = new ProfileStore(join(DATA_DIR, 'profiles.json'));
const api = createApiServer({ corsOrigin: CORS_ORIGIN, store });

void store
  .load()
  .then(() => {
    api.listen(API_PORT, () => {
      console.log(`api on :${API_PORT}  profiles in ${DATA_DIR}`);
    });
  })
  .catch((err: unknown) => {
    console.error('could not start the profile store:', err);
    process.exit(1);
  });

void gameServer.listen(PORT).then(() => {
  console.log(`Clay Circuit rooms on :${PORT} (cors ${CORS_ORIGIN})`);
});

const shutdown = (signal: string) => {
  console.log(`${signal} received, draining`);
  api.close();
  void gameServer.gracefullyShutdown(false).then(() => process.exit(0));
  setTimeout(() => process.exit(1), 10_000);
};

process.on('SIGTERM', () => shutdown('SIGTERM'));
process.on('SIGINT', () => shutdown('SIGINT'));
