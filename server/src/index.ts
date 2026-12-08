/**
 * Server entry point.
 *
 * Colyseus serves the room list and matchmaking over its own HTTP API, so the
 * client's room browser is `client.getAvailableRooms()` and there is no second
 * endpoint to keep in sync.
 *
 * Health lives on its own port on purpose: Colyseus attaches a request listener
 * to whatever server it is handed, and a second listener on the same server
 * double-writes the response and throws ERR_HTTP_HEADERS_SENT.
 */

import { createServer } from 'node:http';
import { Server, matchMaker } from '@colyseus/core';
import { WebSocketTransport } from '@colyseus/ws-transport';
import { RaceRoom } from './RaceRoom.js';

const PORT = Number(process.env.PORT ?? 2567);
const HEALTH_PORT = Number(process.env.HEALTH_PORT ?? PORT + 1);
const CORS_ORIGIN = process.env.CORS_ORIGIN ?? '*';

// No request handler here: Colyseus owns every request on this server.
const http = createServer();

const gameServer = new Server({
  transport: new WebSocketTransport({ server: http }),
});

gameServer.define('race', RaceRoom);

const CORS = {
  'access-control-allow-origin': CORS_ORIGIN,
  'access-control-allow-headers': 'content-type',
  'access-control-allow-methods': 'GET,POST,OPTIONS',
};

/**
 * The 0.18 SDK has no client-side room listing, so the lobby browser reads this
 * endpoint. It sits beside health rather than on the room port because Colyseus
 * owns every request on that one.
 */
async function listRooms(): Promise<string> {
  const rooms = await matchMaker.query({ name: 'race' });
  return JSON.stringify(
    rooms.map((room) => ({
      roomId: room.roomId,
      name: String((room.metadata as Record<string, unknown>)?.name ?? 'Clay Cup'),
      trackId: String((room.metadata as Record<string, unknown>)?.trackId ?? 'canyon'),
      clients: room.clients,
      maxClients: room.maxClients,
      isPrivate: Boolean((room.metadata as Record<string, unknown>)?.isPrivate),
      phase: Number((room.metadata as Record<string, unknown>)?.phase ?? 0),
    })),
  );
}

const health = createServer((req, res) => {
  if (req.method === 'OPTIONS') {
    res.writeHead(204, CORS);
    res.end();
    return;
  }
  if (req.url === '/rooms') {
    void listRooms()
      .then((body) => {
        res.writeHead(200, { ...CORS, 'content-type': 'application/json' });
        res.end(body);
      })
      .catch((err) => {
        res.writeHead(500, { ...CORS, 'content-type': 'application/json' });
        res.end(JSON.stringify({ error: String(err) }));
      });
    return;
  }
  if (req.url === '/healthz') {
    res.writeHead(200, { ...CORS, 'content-type': 'application/json' });
    res.end(
      JSON.stringify({
        ok: true,
        uptime: Math.round(process.uptime()),
        memoryMb: Math.round(process.memoryUsage().rss / 1024 / 1024),
      }),
    );
    return;
  }
  res.writeHead(404, { 'content-type': 'text/plain' });
  res.end('not found\n');
});

void gameServer.listen(PORT).then(() => {
  console.log(`Clay Circuit rooms on :${PORT} (cors ${CORS_ORIGIN})`);
});

health.listen(HEALTH_PORT, () => {
  console.log(`health on :${HEALTH_PORT}`);
});

const shutdown = (signal: string) => {
  console.log(`${signal} received, draining`);
  health.close();
  void gameServer.gracefullyShutdown(false).then(() => process.exit(0));
  setTimeout(() => process.exit(1), 10_000);
};

process.on('SIGTERM', () => shutdown('SIGTERM'));
process.on('SIGINT', () => shutdown('SIGINT'));
