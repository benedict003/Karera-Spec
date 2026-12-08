import { Client } from '@colyseus/sdk';

const url = process.env.SERVER_URL ?? 'ws://localhost:2567';

function log(...args: unknown[]) {
  console.log(...args);
}

async function main() {
  const client = new Client(url);
  const room = await client.create('race', {
    roomName: 'Smoke Room',
    isPrivate: false,
    code: null,
    trackId: 'canyon',
    laps: 3,
    maxPlayers: 8,
    botFill: true,
    nitroEnabled: true,
  });
  log('created room', room.roomId);

  await new Promise<void>((resolve) => {
    let done = false;
    room.onStateChange(() => {
      if (!done) {
        done = true;
        resolve();
      }
    });
    setTimeout(resolve, 3000);
  });

  const state = room.state as any;
  log('phase', state.phase, 'track', state.trackId, 'laps', state.laps, 'cars', state.cars?.size);

  const api = process.env.API_URL ?? 'http://localhost:2568';
  const listed = await fetch(`${api}/rooms`).then((r) => r.json());
  log('lobby list', JSON.stringify(listed));

  const joined = await client.joinById(room.roomId, { name: 'Second', carIndex: 2, token: null });
  log('second client joined', joined.roomId);

  await new Promise((r) => setTimeout(r, 2500));
  const s2 = joined.state as any;
  log('after 2.5s: phase', s2?.phase, 'cars', s2?.cars?.size, 'humanCount', s2?.humanCount);

  await joined.leave(true);
  await room.leave(true);
  log('left cleanly');
  process.exit(0);
}

main().catch((e) => {
  console.error('FAILED', e);
  process.exit(1);
});
