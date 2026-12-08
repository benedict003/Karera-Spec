# Clay Circuit - development plan

A 3D claymation-style arcade racing game for the browser, with a lobby, up to 20 cars
per race and a Colyseus authoritative server. The reference feel is a 16-bit top-down
racer rebuilt as a stop-motion diorama: nitro, fuel, pit stops, rival cars, and a world
that curls away over the horizon like a slab of modelling clay on a table.

Working name: **Clay Circuit**. All names, cars, tracks, copy, models, textures, music
and sound are original. Nothing is taken from the property that inspired the feel.

---

## 0. What "done" means

A public URL where a stranger can open the page on a mid-range laptop or a recent phone,
pick a car, race four laps against seven other people, and see a stop-motion clay world
hold 60 fps. The server decides the result. Every asset is ours.

Scope guardrails, in priority order:

1. The clay look is the product. If it reads as generic low-poly, the project failed.
2. It must feel fast and readable within ten seconds of the countdown.
3. Multiplayer must not be able to corrupt a race result.

---

## 1. Assumptions and decisions

Made now so phase 1 can start. Each one is cheap to reverse and noted where it matters.

| # | Assumption | Why | Cost if wrong |
|---|---|---|---|
| A1 | Desktop and mobile browsers with WebGL2. WebGL1 is not supported. | Instancing, UBOs and the curved-world shader all want WebGL2. | A small segment of old phones cannot play. |
| A2 | 8 cars default, 20 configurable. | 20 requires tighter netcode budgets and more draw calls. | Config change only. |
| A3 | Steering is analogue on one axis. No per-wheel physics, no tyre model. | The spec asks for 1D/2D track coordinates and arcade feel. | Would need a physics engine, out of scope. |
| A4 | Track geometry is a closed Catmull-Rom loop sampled to a distance-indexed profile. Curves and hills are real geometry; a camera-relative vertex bend adds the diorama curl. | Real geometry keeps shadows, culling and prop placement honest. The bend stays a look layer. | Reverting the bend is one quality flag. |
| A5 | Textures ship as KTX2 (Basis), geometry as Meshopt-compressed GLB. | Smaller than Draco for our small meshes and decodes faster. Draco stays as an option in the export preset. | Export flag. |
| A6 | `trackDistance` + `laneX` is the only car position. Everything else is derived. | Keeps netcode at ~40 bytes per car per patch and makes cheating measurable. | None; this is the intended design. |
| A7 | Bots run on the server, driven by the same `stepRace` function as humans. | One simulation, one set of rules, no bot-only code path to maintain. | None. |
| A8 | Audio is synthesised with WebAudio, no sample files. | Zero download cost, zero licensing risk, and engine pitch maps naturally to RPM. | Swap in recorded samples later if it sounds thin. |
| A9 | Assets are built by `blender/*.py` run either through Blender MCP or headless `blender --background`. | Both paths produce the same .blend and .glb, so the pipeline is reproducible in CI. | None. |
| A10 | Hosting is a static client on Cloudflare Pages and the server on Fly.io with a single region. | Cheapest path to a public URL; Colyseus needs a WebSocket-capable host. | Multi-region later. |

### Deliberate deviation from the brief

The brief asks for a curved-world vertex shader that bends the road for hills, crests
and turns. Phase 1 implements curvature and elevation as sampled geometry from the
track spline, then applies a camera-relative vertex bend on top, driven by the track's
own curvature about 60 m ahead of the player. The result on screen is the requested
effect, and car position, collisions and AI stay on the cheap 1D model. This choice is
recorded in `.ds-ledger.tsv` with the reason, because a pure shader-only bend would put
collision geometry and visible geometry out of sync.

---

## 2. Architecture

### 2.1 Runtime shape

```mermaid
flowchart LR
  subgraph Browser
    UI[Menus, HUD, touch controls]
    INPUT[Input sampler]
    NET[Colyseus client]
    PRED[Local prediction]
    INTERP[Remote interpolation]
    SIM[shared/race stepRace]
    SCENE[Three.js scene]
    POST[Tilt-shift + grade pass]
  end

  subgraph Server["Node + Colyseus"]
    LOBBY[Lobby registry]
    ROOM[RaceRoom]
    AUTH[Authority: lap, fuel, nitro, bump]
    BOTS[Bot driver]
  end

  subgraph Build["Asset pipeline"]
    BL[Blender + bpy scripts]
    GLB[GLB + Meshopt]
    KTX[KTX2 textures]
    CDN[Static host]
  end

  INPUT --> SIM
  NET -->|input, 20 Hz| ROOM
  ROOM --> AUTH
  AUTH -->|state patch, 20 Hz| NET
  NET --> INTERP
  NET --> PRED
  PRED --> SCENE
  INTERP --> SCENE
  SIM --> PRED
  AUTH --- BOTS
  LOBBY --- ROOM
  BL --> GLB --> CDN
  BL --> KTX --> CDN
  CDN --> SCENE
  SCENE --> POST
  UI --> INPUT
```

### 2.2 Authority split

| Concern | Owner | Note |
|---|---|---|
| Steering, throttle, brake, nitro request | Client | Raw input only, 8 bytes at 20 Hz. |
| Speed, position, lateral offset | Server | Client predicts, server corrects. |
| Nitro count, fuel, pit refuel | Server | Client shows a request; the server decides. |
| Car-to-car bumps | Server | Client shows a soft response for feel. |
| Lap count, finish order | Server | Only counts a crossing backed by a valid position delta. |
| Camera, particles, animation phase | Client | Cosmetic, never shared. |

### 2.3 Simulation loop

One pure function, `stepRace(cars, inputs, track, dt)`, lives in `/shared`. The server
runs it at a fixed 60 Hz tick, and the client runs the same function for the local car
only (prediction) and for all cars in single player. Because the function is pure and
deterministic given inputs and dt, there is no second implementation to keep in sync.

Fixed timestep 1/60, accumulator, max 5 catch-up steps per frame.

### 2.4 Client frame

```
rAF
 |- sample input
 |- send input (20 Hz accumulated)
 |- step local prediction (fixed 1/60 accumulator)
 |- interpolate remote cars (render 100 ms in the past)
 |- stepped animation clock (12-15 fps quantised poses)
 |- smooth camera (spring follow, never stepped)
 |- render scene -> post pass -> grade + vignette
```

The stepped clock only touches pose values on cars, crowd and exhaust. Camera motion,
road scrolling, wheel blur and the HUD stay at display rate. That contrast is the whole
stop-motion illusion.

---

## 3. Folder structure

```
racing_game/
  package.json                 npm workspaces root
  tsconfig.base.json
  README.md
  docs/
    PLAN.md                    this file
    PROGRESS.md                phase log, evidence per step
    LEDGER.tsv                 decision log
  shared/
    src/
      track.ts                 TrackDef, spline sampling, curvature lookup
      tracks/                  one file per themed track
      cars.ts                  the four car stat blocks
      race.ts                  stepRace, bump resolution, drafting, laps
      protocol.ts              message and option types
      schema.ts                Colyseus state schema, shared by client and server
      index.ts
  client/
    index.html
    src/
      main.ts
      game/
        Game.ts                owns the frame loop
        Renderer.ts            WebGL2 renderer, quality tiers, post chain
        PostChain.ts           tilt-shift, grade, vignette
        CurvedWorld.ts         shader chunk injection, shared uniforms
        ClayTextures.ts        procedural fingerprint normal + roughness
        TrackMesh.ts           road ribbon, kerbs, barriers, props from instances
        CarMesh.ts             procedural clay car, GLB swap-in
        SteppedClock.ts        12-15 fps pose quantiser
        CameraRig.ts           spring follow, look-ahead, shake
        Particles.ts           nitro flames, exhaust, dust
        Input.ts               keyboard, gamepad, touch
      ui/                      menus, HUD, lobby browser, results
      net/Client.ts            Colyseus connection, reconnect
      audio/Audio.ts           WebAudio engine, nitro, crowd, music loop
  server/
    src/
      index.ts                 bootstraps Colyseus + express health
      RaceRoom.ts              authoritative room
      LobbyRoom.ts             room list for the browser
      BotDriver.ts
  blender/
    clay_maps.py               bake fingerprint normal + roughness
    cars.py                    four car base meshes
    props.py                   six props
    pitcrew.py                 crew figures and poses
    export_presets.py          glTF + Meshopt/KTX2 presets
    build_all.py               one command, headless safe
  assets/                      generated .glb and .ktx2 land here, committed
```

---

## 4. Data schemas

### 4.1 Track definition (`shared/src/track.ts`)

A track is control points plus tuning. Everything else is derived at load, so a track
is one small JSON file with no binary geometry.

```ts
export type Theme = 'canyon' | 'coast' | 'peaks' | 'city';

export interface TrackPoint {
  x: number;        // metres, world plane
  z: number;
  elevation: number; // metres, -1 for a dip, +1 for a crest, gentle
  widthScale: number; // 1 = nominal half width, 0.7 pinches, 1.4 opens
}

export interface PitLane {
  start: number;    // track distance where the pit entry begins
  end: number;
  side: -1 | 1;     // -1 is the left kerb
  speedLimit: number; // m/s, exceeding it cancels refuelling
}

export interface TrackDef {
  id: string;
  name: string;
  theme: Theme;
  laps: number;
  halfWidth: number;      // metres from centreline to kerb
  points: TrackPoint[];   // closed loop, Catmull-Rom
  pits: PitLane[];
  palette: {
    sky: [number, number, number];
    fog: [number, number, number];
    ground: [number, number, number];
    road: [number, number, number];
    kerbA: [number, number, number];
    kerbB: [number, number, number];
  };
  propSeed: number;  // deterministic scatter of trees, rocks, signs
  musicKey: number;  // transposition seed for the generated loop
  difficulty: 1 | 2 | 3;
}
```

Derived at runtime into a `TrackProfile` with typed arrays indexed by sample:

```ts
export interface TrackProfile {
  length: number;        // metres, closed loop
  samples: number;
  x: Float32Array;       // centreline, 1 m spacing
  y: Float32Array;       // elevation
  z: Float32Array;
  heading: Float32Array; // radians
  curvature: Float32Array; // 1/m, signed, for centrifugal force and the bend
  halfWidth: Float32Array;
  at(s: number): Frame;  // wraps, lerped
}
```

`Frame` carries position, heading, up, right and curvature at a distance. Cars, props,
AI, the minimap and the camera all read from it. This is the single source of truth for
where anything is on the track.

### 4.2 Car stats (`shared/src/cars.ts`)

```ts
export interface CarStats {
  id: 'speedster' | 'coupe' | 'turbo' | 'eco';
  name: string;
  bodyColor: string;   // hex, applied as vertex tint and material colour
  accentColor: string;
  topSpeed: number;    // m/s at full throttle
  accel: number;       // m/s^2 at zero speed
  grip: number;        // lateral authority, 0..1.4
  fuelBurn: number;    // litres per second at full throttle
  fuelCapacity: number;
  nitroBoost: number;  // extra m/s at the top end while nitro is lit
  mass: number;        // affects bump impulse sharing
  drift: number;       // 0 planted, 1 loose tail
}
```

### 4.3 Race state (`shared/src/race.ts`)

```ts
export interface CarState {
  id: string;
  s: number;          // track distance, metres, monotonic modulo length
  laneX: number;      // -1 kerb to +1 kerb, can exceed when off road
  speed: number;      // m/s
  steer: number;      // -1..1, smoothed
  nitroFrames: number;
  fuel: number;       // litres
  lap: number;
  lapProgress: number;
  finished: boolean;
  finishTime: number;
  inPit: boolean;
  refuel: number;     // 0..1 progress of the current stop
  bumpTimer: number;
}
```

### 4.4 Colyseus state (`shared/src/schema.ts`)

Patch rate 20 Hz. Total 8 cars is 8 x ~40 bytes = 320 bytes per patch plus framing.

```ts
class CarSchema extends Schema {
  @type('number') s = 0;
  @type('number') laneX = 0;
  @type('number') speed = 0;
  @type('number') steer = 0;
  @type('uint8') nitroFrames = 0;
  @type('number') fuel = 0;
  @type('uint8') lap = 0;
  @type('boolean') finished = false;
  @type('uint8') carIndex = 0;
  @type('string') name = '';
  @type('boolean') connected = true;
  @type('boolean') isBot = false;
}

class RaceState extends Schema {
  @type('uint8') phase = 0;            // 0 lobby, 1 car select, 2 countdown, 3 racing, 4 results
  @type('number') countdown = 0;
  @type('number') raceTime = 0;
  @type({ map: CarSchema }) cars = new MapSchema<CarSchema>();
  @type('string') trackId = '';
  @type('uint8') laps = 3;
  @type('boolean') nitroEnabled = true;
  @type('string') hostId = '';
  @type('uint8') humanCount = 0;
}
```

Input messages go the other way, 8 bytes fixed layout, not schema:

```ts
// client -> server, 'i' room message
{ seq: number; steer: int8; throttle: uint8; brake: uint8; nitro: uint8 }
```

Server to client beyond the schema patch:

```ts
'event' -> { kind: 'countdown', v: 3 } | { kind: 'lap', id, lap, time }
         | { kind: 'bump', a, b, strength } | { kind: 'finish', id, place }
         | { kind: 'pit', id, phase: 'enter' | 'refuel' | 'leave' }
         | { kind: 'assist', id, kind: 'draft' | 'nitro', on: boolean }
```

### 4.5 Room options and lobby entry

```ts
export interface RoomOptions {
  roomName: string;
  isPrivate: boolean;
  code: string | null;      // 5 chars when private
  trackId: string;
  laps: number;             // 2..9
  maxPlayers: number;       // 2..20
  botFill: boolean;
  nitroEnabled: boolean;
  driftAssist: boolean;
}

export interface RoomSummary {
  roomId: string;
  name: string;
  trackId: string;
  clients: number;
  maxClients: number;
  isPrivate: boolean;
  phase: number;
  pingMs: number;
}
```

---

## 5. Performance budgets

| Item | Budget | Measured by |
|---|---|---|
| Frame time, mid-range laptop, high | under 16.6 ms | in-game profiler overlay |
| Frame time, recent phone, low | under 16.6 ms at 0.75 render scale | overlay on the device |
| Triangles per car | 8000 or fewer | `renderer.info` |
| Triangles per prop | 2000 or fewer | export report from Blender |
| Draw calls | 150 or fewer | `renderer.info.render.calls` |
| Materials | 8 or fewer | material count check |
| Initial download | 15 MB or less, gzipped | build report |
| Track asset bundle | 3 MB or less per track, lazy | network panel |
| Patches per second | 20, under 400 bytes at 8 cars | server metrics |
| Server memory | 60 MB plus 1.5 MB per room | `process.memoryUsage` |

Quality tiers select: render scale, shadow map size, post on or off, prop density,
particle count, bend strength.

---

## 6. Risk list

Likelihood and impact are high, medium or low. Every risk carries the mitigation that
lands before it can hurt, and the point in the schedule where it is checked.

| # | Risk | L | I | Mitigation | Checked |
|---|---|---|---|---|---|
| R1 | The clay look reads as plain low-poly | M | H | Build the fingerprint normal and roughness map first, in phase 1, and judge the car against a grey untextured control. Matte roughness above 0.8, one shared map, vertex tint only. | Phase 1 gate |
| R2 | Curved-world vertex bend breaks shadow alignment | M | M | Inject the identical bend function into the shadow depth material, share one uniform object across materials, and keep bend strength 0 at the near plane. | Phase 1 gate |
| R3 | Stop-motion stepping makes controls feel laggy | M | H | Only pose values step. Camera, input, physics and road scroll run at display rate. Test with a 12 fps option and pick the feel. | Phase 1 gate |
| R4 | Client prediction and server diverge, cars snap | H | H | Prediction runs the same `stepRace`. Server corrects with a soft blend over 150 ms, never a teleport, unless the error exceeds 4 m. | Phase 2 gate |
| R5 | 20 cars blow the draw call budget | M | M | Instanced meshes for cars, trees, barriers, crowd. One material family. Cars are 8 meshes each only if GLB forces it; otherwise one merged mesh plus four wheel instances. | Phase 3 gate |
| R6 | Mobile thermal throttle | H | M | Render scale 0.75, post off, shadows 1024, prop density 40 percent, particle cap 64. Auto-detect on the first 120 frames. | Phase 4 gate |
| R7 | Fuel and pit tuning makes the race unwinnable or trivial | M | M | Expose every number in `cars.ts` and `track.ts`, run a headless 8-car soak in CI, assert every race has a pit stop and a finish inside the target time. | Phase 4 gate |
| R8 | Cheating by forging input or position | M | H | Server ignores any client position. Nitro is a server-side millisecond wallet. Lap counts need a monotonic distance delta. Two laps in under 20 s is rejected. | Phase 5 gate |
| R9 | Disconnects orphan a room or a host | M | M | Reconnect window of 30 s keyed by a session token. Host migration to the lowest connected human. Empty room closes after 20 s. | Phase 2 gate |
| R10 | KTX2 or Meshopt decoding blocks the main thread | L | M | Worker-based decoders from three's bundled loader modules, decoded once per asset and cached. Show a loading bar. | Phase 3 gate |
| R11 | Blender MCP unavailable | M | M | All asset work is a `blender/*.py` script that runs headless too. MCP is a convenience, not the pipeline. | Phase 1 |
| R12 | Procedural audio sounds cheap | M | M | Layer two detuned oscillators per engine, a noise bed for wind, filter opening with speed. Keep a hook for sample swap-in. | Phase 3 gate |
| R13 | Fog, DOF and the bend hide the road on low tiers | M | H | Kerbs and barrier posts stay high-contrast at every tier. Bend strength scales with tier. Fog start is a tier value. | Phase 1 gate |
| R14 | Scope creep into a sim racer | H | H | Every feature is checked against one question: does it make a 10-second run more fun or more readable? No tyre model, no gears, no setup screen. | Weekly |

---

## 7. Phase plan

Estimates are working days for one engineer, including the checks. Each phase ends with
its acceptance test run and recorded in `docs/PROGRESS.md`.

### Phase 1 - Vertical slice (8 days)

| Task | Est | Acceptance check |
|---|---|---|
| 1.1 Workspace, tsconfig, vite, shared types | 0.5 | `npm run typecheck` passes |
| 1.2 Track spline, sampling, curvature, unit tests | 1.0 | `npm test` passes the spline closure and arc-length tests |
| 1.3 Procedural fingerprint normal + roughness map | 1.0 | map renders on a sphere, ridges visible at 1x, no seams |
| 1.4 Road ribbon, kerbs, barriers, ground from the profile | 1.0 | full lap visible, no gaps, no z-fighting |
| 1.5 Procedural clay car, wheels, stepped animation | 1.0 | car reads as clay, body pitches on bumps |
| 1.6 Race sim: throttle, steer, grip, off-road, laps | 1.0 | a full lap counts, off-road slows the car |
| 1.7 Nitro, fuel, pit lane, refuel, HUD | 1.0 | fuel runs out in about a lap and a half, pit refuels |
| 1.8 Camera spring, tilt-shift post, quality tiers | 0.5 | 60 fps at 1080p on the dev machine |
| 1.9 AI opponents for the slice | 1.0 | three bots complete a lap without leaving the road |

**Acceptance:** a full three-lap race against three bots is playable at 60 fps, the clay
material and fingerprint map are clearly visible in a screenshot, and stepping is
visible on the car while the camera stays smooth.

### Phase 2 - Multiplayer and lobby (5 days)

| Task | Est | Acceptance check |
|---|---|---|
| 2.1 Colyseus server, RaceRoom, schema, 20 Hz patch | 1.0 | `npm run server` accepts two connections |
| 2.2 Input messages, server simulation, correction | 1.0 | 4 tabs race together |
| 2.3 Lobby browser: list, create, join by code, quick play | 1.0 | private room hidden from the list, code joins it |
| 2.4 Interpolation and local prediction | 1.0 | smooth at 150 ms simulated latency |
| 2.5 Bot fill, host migration, reconnect, spectate | 1.0 | kill a tab, the host moves, rejoin restores the car |

**Acceptance:** four browser tabs on a throttled 150 ms link race smoothly, the
server decides every result, and killing the host migrates the room.

### Phase 3 - Content, art polish, audio (6 days)

| Task | Est | Acceptance check |
|---|---|---|
| 3.1 Blender: four cars, six props, pit crew | 1.5 | tri counts under budget, GLB loads in the game |
| 3.2 Four themed tracks | 1.5 | each track has a distinct palette, prop set and shape |
| 3.3 Crowd, stands, signs, instancing scatters | 1.0 | draw calls stay under 150 on every track |
| 3.4 Audio: engine, nitro, crowd, clay-stomp loop | 1.0 | audio follows throttle and speed |
| 3.5 Podium scene and results screen | 1.0 | top three step through a podium pose |

**Acceptance:** every track is visually distinct, all budgets hold, and the first load
of a track is under 15 MB.

### Phase 4 - Feel and balance (5 days)

| Task | Est | Acceptance check |
|---|---|---|
| 4.1 Car stat tuning pass | 1.0 | no car wins more than 35 percent of 200 simulated races |
| 4.2 AI tiers, rubber banding that is not visible | 1.0 | a novice finishes within 8 s of a veteran bot |
| 4.3 Drafting, bumps, camera shake, particles | 1.0 | drafting shows a boost and a visual cue |
| 4.4 Mobile controls and layout | 1.0 | a full lap is playable with thumbs only |
| 4.5 UI polish, accessibility pass | 1.0 | contrast 4.5:1, focus rings, reduced motion respected |

**Acceptance:** the playtest checklist passes and no single car dominates.

### Phase 5 - Hardening and launch (5 days)

| Task | Est | Acceptance check |
|---|---|---|
| 5.1 Load test, 50 rooms and 400 cars | 1.0 | p95 patch latency under 50 ms |
| 5.2 Anti-cheat checks | 1.0 | a scripted cheater gains no positions |
| 5.3 Reconnect and error reporting | 1.0 | crashes surface with a stack and a session id |
| 5.4 Deploy scripts, quality auto-detect | 1.0 | one command deploys client and server |
| 5.5 Soak and a public URL | 1.0 | 24 hours with no leak and no room leak |

**Acceptance:** public URL, 24 hour soak, memory flat.

Total: 29 working days.

---

## 8. Test strategy

| Layer | Tool | What it covers |
|---|---|---|
| Pure sim | vitest in `/shared` | laps, fuel, nitro wallet, bump resolution, pit refuel, determinism |
| Track | vitest | loop closure within 1 m, monotonic arc length, curvature sign |
| Protocol | vitest | message round trip, option validation, code generation |
| Server | vitest plus a real room | join, leave, host migration, invalid input rejected |
| Client build | `vite build` | types, bundle budget, no missing asset |
| Visual | screenshot diff in the browser | clay look, HUD legibility, each tier renders |
| Feel | manual checklist | 10 second test, corner readability, mobile thumbs |

The sim soak that matters: 8 cars, 3 tracks, 200 seeded races, assert every race finishes,
nobody leaves the road for more than 2 s, and at least one pit stop per race.

---

## 9. Deployment

```
Cloudflare Pages          Fly.io (single region, 1 GB)
  client dist/              server, 2 machines
  assets/*.glb, *.ktx2      /healthz, /colyseus
  immutable cache           sticky by room
```

Environment: `PORT`, `CORS_ORIGIN`, `NODE_ENV`. Client reads `VITE_SERVER_URL` at build
time with a same-origin default.

Rollback is a redeploy of the previous image tag. Rooms drain, they are not killed.

---

## 10. Open choices for the owner

These are judgement calls, not blockers. Defaults are set and everything proceeds.

1. Game name. Using **Clay Circuit** until told otherwise.
2. Whether the pit stop is a lane the player must reach, or a button prompt in a zone.
   Default: a lane, because the brief asks for the risk of hitting barriers.
3. Whether 20-car races ship at launch or stay behind a room option. Default: behind an
   option, with 8 as the public default.
4. Whether ranked play exists at launch. Default: no.
