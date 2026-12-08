/**
 * The HTTP API beside the room port: lobby list, health and player profiles.
 *
 * Colyseus owns every request on the room server, so this runs on its own port.
 * A reverse proxy in front of both is the production shape.
 */

import { createServer, type IncomingMessage, type Server, type ServerResponse } from 'node:http';
import { matchMaker } from '@colyseus/core';
import type { PlayerProfile } from '@clay/shared';
import { ProfileError, type ProfileStore } from './profiles.js';

const MAX_BODY = 4096;

export interface ApiOptions {
  corsOrigin: string;
  store: ProfileStore;
}

export function createApiServer(options: ApiOptions): Server {
  return createServer((req, res) => {
    void handle(req, res, options).catch((err: unknown) => {
      if (res.headersSent) return;
      if (err instanceof ProfileError) {
        sendJson(res, err.status, { error: err.message }, options.corsOrigin);
        return;
      }
      console.error('[api]', err);
      sendJson(res, 500, { error: 'Server error.' }, options.corsOrigin);
    });
  });
}

async function handle(
  req: IncomingMessage,
  res: ServerResponse,
  options: ApiOptions,
): Promise<void> {
  const origin = options.corsOrigin;
  if (req.method === 'OPTIONS') {
    res.writeHead(204, corsHeaders(origin));
    res.end();
    return;
  }

  const url = new URL(req.url ?? '/', 'http://localhost');
  const path = url.pathname.replace(/\/+$/, '') || '/';

  if (path === '/healthz' && req.method === 'GET') {
    sendJson(
      res,
      200,
      {
        ok: true,
        uptime: Math.round(process.uptime()),
        memoryMb: Math.round(process.memoryUsage().rss / 1024 / 1024),
      },
      origin,
    );
    return;
  }

  if (path === '/rooms' && req.method === 'GET') {
    sendJson(res, 200, await listRooms(), origin);
    return;
  }

  if (path === '/profiles' && req.method === 'GET') {
    sendJson(res, 200, { profiles: options.store.list() }, origin);
    return;
  }

  if (path === '/profiles' && req.method === 'POST') {
    const body = await readJson(req);
    const name = typeof body?.name === 'string' ? body.name : '';
    const profile = await options.store.create(name);
    sendJson(res, 201, { profile }, origin);
    return;
  }

  const match = /^\/profiles\/([A-Za-z0-9_-]{1,40})(\/result)?$/.exec(path);
  if (match) {
    const id = match[1]!;
    const isResult = Boolean(match[2]);

    if (!isResult && req.method === 'GET') {
      const profile = options.store.get(id);
      if (!profile) throw new ProfileError('No such driver.', 404);
      sendJson(res, 200, { profile }, origin);
      return;
    }

    if (!isResult && req.method === 'DELETE') {
      await options.store.remove(id);
      sendJson(res, 200, { ok: true }, origin);
      return;
    }

    if (isResult && req.method === 'POST') {
      const body = await readJson(req);
      const profile = await options.store.recordResult(id, body);
      sendJson(res, 200, { profile }, origin);
      return;
    }
  }

  sendJson(res, 404, { error: 'Not found.' }, origin);
}

async function listRooms(): Promise<Array<Record<string, unknown>>> {
  const rooms = await matchMaker.query({ name: 'race' });
  return rooms.map((room) => {
    const meta = (room.metadata ?? {}) as Record<string, unknown>;
    return {
      roomId: room.roomId,
      name: String(meta.name ?? 'Clay Cup'),
      trackId: String(meta.trackId ?? 'canyon'),
      clients: room.clients,
      maxClients: room.maxClients,
      isPrivate: Boolean(meta.isPrivate),
      phase: Number(meta.phase ?? 0),
    };
  });
}

function corsHeaders(origin: string): Record<string, string> {
  return {
    'access-control-allow-origin': origin,
    'access-control-allow-headers': 'content-type',
    'access-control-allow-methods': 'GET,POST,DELETE,OPTIONS',
  };
}

function sendJson(res: ServerResponse, status: number, body: unknown, origin: string): void {
  const payload = JSON.stringify(body);
  res.writeHead(status, {
    ...corsHeaders(origin),
    'content-type': 'application/json',
    'content-length': Buffer.byteLength(payload),
    'cache-control': 'no-store',
  });
  res.end(payload);
}

async function readJson(req: IncomingMessage): Promise<Record<string, unknown> | null> {
  const chunks: Buffer[] = [];
  let size = 0;
  for await (const chunk of req) {
    const buf = chunk as Buffer;
    size += buf.length;
    if (size > MAX_BODY) throw new ProfileError('Body too large.', 413);
    chunks.push(buf);
  }
  if (size === 0) return null;
  try {
    const parsed: unknown = JSON.parse(Buffer.concat(chunks).toString('utf8'));
    return parsed && typeof parsed === 'object' ? (parsed as Record<string, unknown>) : null;
  } catch {
    throw new ProfileError('Body is not JSON.', 400);
  }
}

export type { PlayerProfile };
