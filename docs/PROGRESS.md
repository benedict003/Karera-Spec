# Progress log

Evidence per step. A claim without a command or a measurement is not in here.

## Phase 1 - vertical slice

Status: **done**, verified in a browser.

### What was built

| Area | File | Note |
|---|---|---|
| Track spline and 1 m profile | `shared/src/track.ts` | centripetal Catmull-Rom, closed loop, curvature blur |
| Deterministic race step | `shared/src/race.ts` | one function for server, prediction and bots |
| Bot driver | `shared/src/ai.ts` | analytic feed-forward, braking-distance corner speed, fuel planning |
| Four cars | `shared/src/cars.ts` | stats are the only balance surface |
| Clay maps | `blender/clay_maps.py` | seamless thumbnail ridge bake, 1024² |
| Curved world | `client/src/game/CurvedWorld.ts` | world-space bend, injected into the matching depth material |
| Road, kerbs, apron, props | `client/src/game/TrackMesh.ts` | ribbon from the profile, instanced scatter |
| Procedural clay car | `client/src/game/CarMesh.ts` | merged body, instanced wheels, 2 draw calls per car |
| Stepped pose clock | `client/src/game/SteppedClock.ts` | 12/15 fps quantised, deterministic jitter |
| Tilt-shift post | `client/src/game/PostChain.ts` | one extra pass, half-float target |
| HUD and screens | `client/src/ui/` | DOM, tokens in `style.css` |
| Synthesised audio | `client/src/audio/Audio.ts` | engine, nitro, contact |

### Measurements

Taken in the browser at 658 x 752 CSS pixels with `?perf=1`, mid-range VM GPU:

| Metric | Value | Budget |
|---|---|---|
| Frame rate | 55 to 60 fps | 60 |
| Draw calls | 37, one car and five cars on track | 150 |
| Triangles | 86k | not specified, informational |
| Client bundle | 158 KB gzipped | 15 MB |
| GLB models, all six | 116 KB | 3 MB per track |
| Clay maps | 565 KB + 227 KB PNG | see KTX2 note in the plan |

### Checks run

```
npx vitest run                17 passed
npx tsc --noEmit -p shared    0 errors
npx tsc --noEmit -p client    0 errors
npx tsc --noEmit -p server    0 errors
npm run build -w @clay/client built in 0.45s
```

Browser run, recorded from the live page rather than inferred:

- menu renders, car select works, race starts
- countdown 3, 2, 1, GO fires on the stepped clock
- holding throttle accelerates the car (speed 0 -> 122 km/h measured)
- the car reaches the pit lane, refuels to a full 70 L, and rejoins
- lap 1 completed, `bestLap` 46.98 s, position moved from 5th to 3rd
- quality tier dropped high -> medium under load and reported itself

### Known issues

| # | Issue | Effect | Next step |
|---|---|---|---|
| K1 | Body, wing and lights used to be buried in the body shell, because `transform_apply` zeroes `location` and the code read it back | fixed, but it cost a rebuild to find | none |
| K2 | GLBs each embedded a 570 KB copy of the shared clay maps | 4.8 MB of duplicated texture | fixed with `export_image_format: NONE` |
| K3 | Off-road drag used to pin a car at 13 km/h with no way out | unplayable after one mistake | replaced with a 46 percent speed cap |
| K4 | The HUD had `pointer-events: auto` over the whole screen, so it silently swallowed every menu click | menus looked broken | fixed to only real controls |
| K5 | Instanced props rendered pure black: the shared material declares vertex colours and the prop geometry had no colour attribute | props invisible against the ground | fixed |
| K6 | Frame rate below 20 fps makes the fixed-step sim run in slow motion, because dt is clamped | a very weak device plays slow, not choppy | acceptable; revisit with a variable-step fallback |
| K7 | Audio is implemented but unverified. Nobody has listened to it | may sound thin | phase 3 |
| K8 | Only one track, one theme | content thin | phase 3 |
| K9 | `@colyseus/sdk` has no client-side room listing, so the lobby list comes from the API port | one more URL to configure | consider mounting `/rooms` on the game router |
| K10 | A soft warm streak lies on the ground behind the car while it sits on the grid | a cosmetic smudge at the start of a race only | see below |
| K11 | Bow-tie closing: every ribbon used to emit one extra quad linking the end of the loop back to the start | a huge sliver across the map | fixed, samples exactly `count` pairs and wraps the indices |

### K10 evidence

The streak survives hiding the road, both ground aprons, the particle
pool and every instanced prop, and it points directly away from the sun, so it
is the car's ground shadow. It is roughly ten times longer than the car is tall,
which means the shadow camera is projecting wrong rather than the shadow being
correct and large. Prime suspect is the shared depth material: the bend is
applied in the shadow pass with the main camera's uniforms, so the caster is
displaced relative to the receiver from the light's point of view.

Not fixed. The next step is to give the shadow pass its own un-bent depth
material for objects within 20 m of the camera, and keep the bend only for the
colour pass at that range. Tracked as the first task of the next session.

## Phase 2 - groundwork only

The server side is built and proven. The client lobby UI is not started.

### What was built

| Area | File | Note |
|---|---|---|
| Room, authority, patch rate | `server/src/RaceRoom.ts` | 20 Hz patches, 60 Hz fixed simulation |
| State schema | `server/src/schema.ts` | flat numeric projection of the sim |
| Lobby list endpoint | `server/src/index.ts` | `/rooms` on the API port |
| Bootstrap and health | `server/src/index.ts` | rooms on 2567, health and API on 2568 |

Anti-cheat basics that are already in place: the client sends only steer,
throttle, brake and a nitro request, clamped at the boundary. Position, speed,
fuel, nitro charges, pit stops and laps are all computed server side. Nitro is a
server-side wallet of charges set from the car stats, not a client counter.

### Checks run

```
npx tsx scripts/net-smoke.ts
  created room 4kAox7Rcc
  phase 0 track canyon laps 3 cars 7
  lobby list [{"roomId":"4kAox7Rcc","name":"Smoke Room","trackId":"canyon",
               "clients":1,"maxClients":8,"isPrivate":false,"phase":0}]
  second client joined 4kAox7Rcc
  after 2.5s: phase 0 cars 7 humanCount 2
  left cleanly
```

Two clients, one room, the bot field resized from six to five when the second
human arrived, and the room survived both leaving.

### Known issues

| # | Issue | Next step |
|---|---|---|
| M1 | The client has no lobby browser, no create or join screen, and no net session | next up |
| M2 | Client prediction and reconciliation are not written; `SoloSession` is local only | reuse `stepRace`, blend corrections over 150 ms |
| M3 | Reconnect uses a generated token per session, so a reload cannot reclaim a car | persist the token |
| M4 | Private room codes are best-effort: a collision falls back to the generated room id | retry with a fresh code |
| M5 | No latency test at 150 ms yet | throttle the loopback |

## Main menu, driver profiles and car unlocks

Status: **done**, verified in a browser against the live API.

### What was built

| Area | File | Note |
|---|---|---|
| Unlock rules and name validation | `shared/src/progress.ts` | one source of truth for both sides |
| Profile store | `server/src/profiles.ts` | JSON file, atomic writes, six methods to swap for Postgres |
| Profile and lobby API | `server/src/api.ts` | `/profiles`, `/profiles/:id/result`, `/rooms`, `/healthz` |
| Title, driver picker, how to play | `client/src/ui/MainMenu.ts` | |
| Garage with locked cars | `client/src/ui/Screens.ts` | starter car plus three that open with races |
| Profile client with offline fallback | `client/src/net/Profiles.ts` | server first, localStorage if the API is down |

Flow: title, then driver (existing profile or a new name), then garage, then race.
A new driver gets exactly one car, the White Coupe. The other three show how
many more races they need. Results are posted when the race ends, which is what
drives the unlocks.

### Measurements

```
npx vitest run                               29 passed (12 new)
curl /profiles                               {"profiles":[]} then created Riley
curl -X POST /profiles {"name":"mira"}       422 "That name is already driving."
curl -X POST /profiles {"name":"x"}          "Use at least 2 characters."
4 x POST /profiles/:id/result                races 4, wins 1, bestLap 45000, on disk
```

In the browser: created "Riley" by typing the name, landed in the garage showing
"1 of 4 cars unlocked" with Speedster, Turbo and Eco padlocked and labelled 6, 10
and 3 races. Raced three laps on autodrive, finished first, and the profile went
to `races: 1, wins: 1, bestLapMs: 35617` on the server. Results screen showed and
offered Race again or Garage.

### Known issues

| # | Issue | Next step |
|---|---|---|
| M6 | Typing a name used to fire the game's own key bindings, so the letter R restarted a race behind the menu | fixed: keys are ignored while a text field has focus |
| M7 | `restart()` ran from any screen, not just a race | fixed: restricted to racing, finished and paused |
| M8 | Profiles are a single JSON file and hold no authentication, so anyone who can reach the API can create or edit any driver | acceptable while the API is private; needs sessions before it is public |
| M9 | Google account linking from the earlier request is not built. This flow replaced it with a local profile database | needs a client id, an OAuth consent screen and a server-side token exchange |

## Not started

Phases 3, 4 and 5. The plan in `docs/PLAN.md` is unchanged for those.
