# Karera Spec

A stop-motion clay arcade racer for the browser. Three laps, one tank that will
not last, a pit lane you have to steer into, and a world that curls away over the
horizon like a slab of modelling clay on a table.

Everything here is original: names, cars, tracks, models, textures, sound. The
*feel* is 16-bit arcade racing. Nothing is taken from any existing game or show.

![phase](https://img.shields.io/badge/phase-1%20vertical%20slice-dc5a34)

## What works today

- A hub menu: driver name and balance top left, settings top right, the car in
  use across the middle, and Garage, Shop and Play along the bottom, Play on the
  right. Every value on it comes from the saved profile, and the car is drawn
  with the same mesh the race uses.

- A main menu, a driver profile picked by name from the profile list, and a
  garage backed by a SQLite database: name, current car, credits and the cars
  that driver owns.

- A shop. A new driver starts with 9,000 credits, enough for the Cyan Eco at
  8,500; every finish pays credits and a better place pays more.
- Blender-built cars with dedicated GLB models: the Panda Trueno
  (`examples/cars/trueno/trueno.glb`) and the Honda Civic Type R FL5
  (`examples/cars/civic/civic.glb`). Menu preview and race car are the same mesh;
  the other thirteen cars use the procedural clay builder.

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
| Front brake | S / Down | Brake | LT |
| Rear brake | Space | - | B |
| Steer | A D / Left Right | arrows | left stick |
| Nitro | Shift / N | Nitro | A or RB |
| Shift gear (manual) | E up / Q down, T toggles auto/manual | - | - |
| Handbrake | H / Ctrl | - | X |
| ABS toggle | B | - | - |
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

## Player profiles and the shop

Profiles live on the server in SQLite, so a driver keeps their cars, credits
and best laps between sessions and between devices on the same network.

```
data/clay.db    players, garages, wallets and race log (WAL mode)
```

The schema is versioned with `PRAGMA user_version` and migrated in a
transaction on boot (`server/src/db.ts`). Every money movement writes a row to
`wallet` as well as the balance, so a total can be explained rather than
trusted.

| Table | Holds |
|---|---|
| `profiles` | id, name, races, wins, best lap, current car, credit balance |
| `garage` | one row per owned car, with what was paid for it |
| `wallet` | append-only credits ledger: opening balance, race pay, purchases |
| `race_log` | every recorded result and the payout that came with it |

| Method | Path | Purpose |
|---|---|---|
| GET | /profiles | list, newest first |
| POST | /profiles | create, body `{ name }`; opening balance included |
| GET | /profiles/:id | one profile, with `money` and `ownedCars` |
| POST | /profiles/:id/result | record a race, body `{ bestLapMs, place, finished, carId }`; returns `{ profile, payout }` |
| POST | /profiles/:id/buy | buy a car, body `{ carId }`; 409 when the credits are short |
| POST | /profiles/:id/car | remember the car in use, body `{ carId }` |
| DELETE | /profiles/:id | remove the driver, garage, wallet and race log |
| GET | /shop | catalogue for the browser, with prices and ownership |
| GET | /rooms | lobby list for the room browser |

`DATA_DIR` sets where the database lives. Point it at a mounted volume on Fly.io
or the file is lost on redeploy. `DB_FILE` overrides the path itself.

Prices, payouts and the purchase rules live once in `shared/src/economy.ts`, so
the shop, the garage and the server cannot disagree:

Fifteen cars across five rarities (Common → Icon), priced for a long grind:
at average race pay the first buy (Cyan Eco, 24,000 from a 9,000 opening
balance) takes roughly three days of racing; Rares run 34,000–52,000, Epics
68,000–98,000 (the Panda Trueno is Epic at 95,000), Legendaries 155,000–185,000
and Icons 260,000–340,000. The shop shows the exact races-to-afford estimate
for every car.

A finish pays 250 credits plus a place bonus (750 for a win, 500 for second,
down to 200 for a big lobby). Not finishing pays 100. Buying a car selects it.
Garage tuning (Engine/Tires/Weight, five levels each) and custom paint are
per-car, stored in the garage table (schema v2) and applied in the simulation
as stat multipliers; the Trueno's panda livery stays fixed.

Three tracks ship in the registry — Canyon Scramble (1737 m), Coastline
Grand Prix (1900 m) and Forest Rush (1436 m) — selectable in the garage. The
HUD minimap draws the loop, the pit marker and every car's dot.

If the API cannot be reached the client falls back to `localStorage` and the menu
says so, using the same shared rules, so prices and refusals are identical. The
game never refuses to start because a profile server is down.

Blender-built cars ship twice on purpose: `examples/cars/<id>/<id>.glb` is the
asset and `client/public/models/<id>.glb` is the copy the game fetches
(`blender/trueno_ae86.py` and `blender/civic_fl5.py` rebuild both, registered in
`client/src/game/CarModels.ts`). Every car owns a folder under `examples/cars/`:
GLB cars hold their model, studio renders and reference sheet there; procedural
cars have a README pointing at their clay shape and stats.

An older `data/profiles.json` is imported once into an empty database. Drivers
keep their names, races and best laps, get the opening balance, and are granted
the cars the old race-count thresholds had unlocked for them.

### Security

There is no authentication yet. Anyone who can reach the API can create a driver
or post a result for any id. Keep the API off the public internet until sessions
exist, or put it behind an access control layer.
