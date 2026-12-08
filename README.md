# Clay Circuit

A stop-motion clay arcade racer for the browser. Three laps, one tank that will
not last, a pit lane you have to steer into, and a world that curls away over the
horizon like a slab of modelling clay on a table.

Everything here is original: names, cars, tracks, models, textures, sound. The
*feel* is 16-bit arcade racing. Nothing is taken from any existing game or show.

![phase](https://img.shields.io/badge/phase-1%20vertical%20slice-dc5a34)

## What works today

- A main menu, a driver profile picked by name from the profile list, and a
  garage where only the starter car is available until you finish races.

- A full three-lap race against four bots, from the garage screen to the results.
- Clay world: one baked fingerprint normal and roughness map on every surface,
  matte saturated palette carried in vertex colours.
- Stop motion: car bodies and wheels step at 12 and 15 fps while the camera and
  road scroll at display rate.
- Curved world: the road bends toward the corner ahead and dips over the
  horizon, with a matching shadow depth material so shadows stay attached.
- Nitro, fuel, a pit lane with an entry ramp, drafting, car-to-car contact, laps,
  positions, results.
- Tilt-shift post pass, three quality tiers with automatic drop.
- A Colyseus server that owns the simulation (phase 2 groundwork, see below).

## Quick start

```bash
npm install

npm run dev          # client on http://localhost:5173
npm run dev:server   # Colyseus on :2567, profiles and lobby API on :2568
npm test             # simulation and track tests
npm run typecheck    # every workspace
npm run build        # client bundle + server typecheck
npm run preview      # serve the built client on :4173
```

Query flags, useful while working on the game:

| Flag | Effect |
|---|---|
| `?perf=1` | frame time, draw calls, triangles, active tier |
| `?q=low` / `?q=medium` / `?q=high` | force a quality tier |
| `?autodrive=1` | the bot drives your car, for soak runs |

## Assets

All geometry and textures are generated from scripts. Nothing is hand-placed in
a `.blend` file that only exists on one machine.

```bash
# Inside Blender's scripting tab, or headless:
blender --background --python blender/build_all.py

# Individual steps
blender --background --python blender/clay_maps.py -- --size 1024 --out client/public/tex
blender --background --python blender/cars.py
blender --background --python blender/props.py
```

`blender/clay_maps.py` bakes the two maps the whole look depends on. It writes
`clay_normal.png`, `clay_rough.png` and a debug height field. The bake is
seamless, so it tiles at about a metre and never shows a join.

Exports land in `assets/models`: four cars at 1.7k triangles each, six props
under 1k, three crew figures. Combined 116 KB with Draco compression and the
shared maps left out, because the game already owns them.

Blender's glTF exporter does not write KTX2. The maps ship as PNG today; the
KTX2 step is `toktx` in CI, listed in `docs/PLAN.md` as the remaining piece of
the phase 3 budget work.

## Controls

| Action | Keyboard | Touch | Gamepad |
|---|---|---|---|
| Throttle | W / Up | Go | RT |
| Brake | S / Down | Brake | LT |
| Steer | A D / Left Right | arrows | left stick |
| Nitro | Space / Shift | Nitro | A or RB |
| Pause | P / Esc | - | - |
| Restart | R | - | - |
| Mute | M | - | - |

## Layout

```
shared/    simulation, track profile, car stats, wire types, bot driver
client/    three.js game, shaders, HUD, audio
server/    Colyseus room, schema, lobby API
blender/   asset scripts, headless safe
docs/      plan, progress log, decision ledger
```

The important boundary is `shared/race.ts`. The server, your local prediction and
the bots all call the same `stepRace`. There is no second implementation of the
rules, so a car cannot be fast in one place and slow in another.

## Architecture in one paragraph

A car has two numbers that matter: `s`, how far it has travelled, and `laneX`,
how far it is from the centreline in road half-widths. Everything else is derived
from those two and the track profile, which is a spline resampled at one metre
intervals. The renderer turns `(s, laneX)` into a position and orientation, the
AI reads the same profile to find the racing line, and the network only ever sends
input one way and state the other.

## Deployment

Client is static. Server is a long-running Node process with WebSockets. See
`docs/PLAN.md` section 9 for the full shape.

```bash
# client
npm run build --workspace @clay/client
# -> client/dist, serve from any static host

# server
PORT=2567 HEALTH_PORT=2568 CORS_ORIGIN=https://your.site npm run start --workspace @clay/server
```

The client reads `VITE_SERVER_URL` at build time. Without it, the game runs in
single player and never opens a socket.

## Status

Phase 1 is done and verified in a real browser. Phase 2 has its server side
built and tested: rooms, authoritative simulation, input, bot fill, host
migration, reconnect window, and a lobby list endpoint. The lobby browser UI is
the next piece of work. `docs/PROGRESS.md` has the measurements and the known
issues.

## Player profiles

Profiles live on the server so a driver keeps their cars and best laps between
sessions and between devices on the same network.

```
data/profiles.json    the whole database: an array of profiles
```

| Method | Path | Purpose |
|---|---|---|
| GET | /profiles | list, newest first |
| POST | /profiles | create, body `{ name }` |
| GET | /profiles/:id | one profile |
| POST | /profiles/:id/result | record a race, body `{ bestLapMs, place, finished, carId }` |
| DELETE | /profiles/:id | remove |
| GET | /rooms | lobby list for the room browser |

`DATA_DIR` sets where the file lives. Point it at a mounted volume on Fly.io or
the file is lost on redeploy.

If the API cannot be reached the client falls back to `localStorage` and the menu
says so. The game never refuses to start because a profile server is down.

Unlocks are decided in `shared/src/progress.ts`, so the garage and the server
agree. A new driver has the White Coupe. The Cyan Eco opens at 3 races, the Red
Speedster at 6 and the Purple Turbo at 10.

### Security

There is no authentication yet. Anyone who can reach the API can create a driver
or post a result for any id. Keep the API off the public internet until sessions
exist, or put it behind an access control layer.
