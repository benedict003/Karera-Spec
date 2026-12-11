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

Kept as the record of that step. The race-count unlocks below were replaced by
the shop in "Database, credits and the shop".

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
| M8 | Profiles are a single JSON file and hold no authentication, so anyone who can reach the API can create or edit any driver | superseded: the file is now SQLite, but authentication is still missing |
| M9 | Google account linking from the earlier request is not built. This flow replaced it with a local profile database | needs a client id, an OAuth consent screen and a server-side token exchange |

## Database, credits and the shop

Status: **done**, verified against the live API and in the browser. This section
supersedes the race-count unlocks above: cars are bought, not unlocked by
finishing races.

### What was built

| Area | File | Note |
|---|---|---|
| Prices, payouts, purchase rules | `shared/src/economy.ts` | one source for shop, garage, results and server |
| Profile shape and migration | `shared/src/progress.ts` | `money` and `ownedCars`; repairs older saves |
| SQLite open, schema, migrations | `server/src/db.ts` | `node:sqlite`, `user_version`, WAL, one file |
| Store: profiles, garage, wallet | `server/src/profiles.ts` | transactions for create, result and purchase |
| Shop, buy and car endpoints | `server/src/api.ts` | `/shop`, `/profiles/:id/buy`, `/profiles/:id/car` |
| Shop screen and garage rewrite | `client/src/ui/Screens.ts` | prices, balance, owned and affordable states |
| Offline purchases | `client/src/net/Profiles.ts` | same shared rules as the server |
| Credits on the menu and results | `client/src/ui/MainMenu.ts`, `Screens.ts` | balance, race pay, new balance |

A new driver gets the White Coupe and 9,000 credits. The cheapest car is the
Cyan Eco at 8,500, so the opening balance buys a beginner car with 500 left.
Every race pays 600 plus a place bonus (1,200 for a win, 800 for second, 300 for
sixth, 250 below that); not finishing pays 150.

### Measurements

```
npx vitest run                        57 passed (25 economy, 15 store, 17 race)
npx tsc --noEmit (all workspaces)     0 errors
client bundle                         164 KB gzipped (was 158 KB)
```

API transcript, run against the live server on `data/clay.db`:

```
POST /profiles {"name":"Tester"}
  money 9000, ownedCars ["coupe"], carId "coupe"
POST /profiles/c3075fa9bb/buy {"carId":"eco"}
  price 8500, money 500, ownedCars ["coupe","eco"], carId "eco"
POST /profiles/c3075fa9bb/buy {"carId":"turbo"}
  409 "Need 19,000 more credits for the Purple Turbo."
POST /profiles/c3075fa9bb/result {place 1, finished true, bestLapMs 41234, carId eco}
  payout 1800, races 1, wins 1, money 2300
POST /profiles/c3075fa9bb/car {"carId":"coupe"}      money 2300, carId "coupe"
POST /profiles/c3075fa9bb/car {"carId":"turbo"}      409 "You do not own that car."
restart the server, GET /profiles/c3075fa9bb
  money 2300, carId "coupe", ownedCars ["coupe","eco"]
```

Rows behind that transcript, read straight out of SQLite:

```
wallet  start    +9000  balance 9000  "opening balance"
        purchase -8500  balance  500  "eco"
        race     +1800  balance 2300  "finished 1st"
garage  coupe price_paid 0 | eco price_paid 8500
race_log eco place 1 finished 1 best_lap 41234 payout 1800
```

In the browser, at 658 x 752 CSS pixels:

- title screen showed "Tester · 2,300 credits", Shop button present
- shop showed the balance 2,300 and disabled buttons reading "Need 12,200 cr more"
  and "Need 17,200 cr more"; Coupe and Eco marked "In the garage"
- created a new driver "Riley": garage read "Riley · 9,000 cr · 1 of 4 cars owned"
- bought the Cyan Eco: credits went to 500, the card turned to "In the garage",
  the other two buttons rose to "Need 14,000 cr more" and "Need 19,000 cr more"
- the garage drew the Eco with the picked ring and "2 of 4 cars owned", and the
  database recorded `car_id eco` for Riley
- started a race in the bought car: countdown ran, 5 cars on track, pause still
  worked, returning to the title kept the 500 credit balance
- ran a full three-lap race on autodrive as a new driver with 9,000 credits:
  finished third, the results screen read "Race pay +1,200 cr" and "New balance
  10,200 cr", and the garage then showed 10,200. The server agreed:
  `races: 1, bestLapMs: 37433, money: 10200`, `race_log place 3 payout 1200`,
  `wallet race +1200 balance 10200 "finished 3rd"`
- browser console: no errors across boot, shop, purchase, race and results

### Known issues

| # | Issue | Next step |
|---|---|---|
| M10 | Still no authentication: anyone who can reach the API can spend another driver's credits | same gate as M8; needs sessions before the API is public |
| M11 | Offline mode keeps a second wallet in `localStorage`; it does not merge with the server balance when the API returns | acceptable for a fallback; needs a merge rule and a visible warning |
| M12 | Prices and payouts are constants in code, not tables, so tuning a price is a deploy | move them into a `cars` table when content stops being code |
| M13 | The results screen previews the payout with the shared rule before the server answers | the balance is corrected on the next profile read; a mismatch would only show for a rejected result |
| M14 | The pause button used to say "Garage" but returned to the title | fixed: it now says "Main menu" |

## Menu hub

Status: **done**, checked in a browser at 658 x 752 CSS pixels.

### What was built

| Area | File | Note |
|---|---|---|
| Hub layout | `client/src/ui/MainMenu.ts` | profile top left, settings top right, car centre, nav bottom |
| Settings sheet | `client/src/ui/MainMenu.ts`, `style.css` | quality, sound, switch driver, how to play |
| Current car stage | `client/src/ui/MainMenu.ts`, `client/src/game/CarPreview.ts` | the racing mesh on its own canvas, swaying at 12 fps |
| Play shortcut | `client/src/game/Game.ts` | straight into a race in the saved car; Garage is the detour |
| Hub styles | `client/src/style.css` | `.hub`, `.profile-chip`, `.settings`, `.showcase`, `.hub__nav` |

Everything on the hub reads from the profile: the name and balance in the top
left, the owned count beside them, and the car in the middle from `carId`. A
browser with no driver shows the starter car, a disabled Play and a prompt to
create one.

### Measurements

```
npx vitest run                    57 passed
npm run typecheck                 0 errors, all workspaces
client bundle                     165 KB gzipped, CSS 5.05 KB gzipped
```

Browser checks:

- signed in as a driver with 9,000 credits: name and balance top left, gear top
  right, White Coupe across the middle, Garage / Shop / Play bottom right
- settings opened over the hub; quality changed Automatic to High and the sheet
  stayed open with the choice applied
- bought the Cyan Eco from the shop: back on the hub the top left read
  "500 cr · 2 of 4 cars" and the middle car had changed to the Cyan Eco, rendered
  from the race mesh with its own teal body and white accents
- Play went straight to the countdown with five cars and the bought car, no
  garage stop; pause, Main menu returned to the hub unchanged
- browser console: no errors

### Known issues

| # | Issue | Next step |
|---|---|---|
| M15 | The hub car is a second WebGL canvas, so the hub holds two GL contexts while it is open | measured fine on the test machine; the preview is disposed as soon as the hub closes |
| M16 | Settings is a gear icon with an accessible label only, no visible text | fine once players know the icon; add a tooltip if it is ever missed |
| M17 | With no driver selected, the hub now selects the newest profile automatically | fixed: `pruneSelection` selects one when the list is non-empty |

## The Trueno

Status: **done**, model + game + database, checked in the browser. The model
was rebuilt afterwards, see [The Trueno, rebuilt](#the-trueno-rebuilt).

### What was built

| Area | File | Note |
|---|---|---|
| Trueno model | `blender/trueno.py` | lofted AE86, arches cut, panda trim, pop-ups, badges, 8-spoke wheels |
| Asset and renders | `examples/cars/trueno.glb`, `trueno_front.png`, `trueno_rear.png`, `trueno_side.png` | 936 KB, 31k triangles, 1400 x 900 |
| Served copy | `client/public/models/trueno.glb` | fetched by the client |
| Loader and rig | `client/src/game/Trueno.ts` | one load, cloned for the hub and every grid slot |
| Fifth car | `shared/src/cars.ts`, `shared/src/economy.ts` | 22,500 credits, own stats and price |
| Hub turntable | `client/src/game/CarPreview.ts` | continuous 0.5 rad/s, quantised to 12 Hz |

The Trueno is built with the same rounded-section loft for the body and cabin,
with the wheel arches boolean-cut rather than implied. The black lower body is a
band that follows the body section, not a straight box, so it hugs the shell.
The model is 4,426 faces for the body and 1,290 per wheel. The detail pass
added a "TRUENO" grille badge, "TOYOTA / TRUENO" tailgate badges, arch lips,
door handles, a fuel cap, wipers, a front lip and a rear valance. Wheels are
eight-spoke with a chrome lip and a sidewall ring, and the left pair is rotated
180 degrees so its spokes face outward. Glass is matte (specular 0.18,
roughness 0.44) because a glossier tint read as a white panel in the rear shot.

The menu now shows the Blender mesh, not a stand-in: `CarPreview` swaps
`createCarMesh` for `createTruenoRig` when the profile's car is the Trueno, and
the race clones the same cached scene for every Trueno on the grid. Materials
are patched for the curved world once, tracked in a `WeakSet`, so a clone cannot
bend twice.

### Measurements

```
npx vitest run                    57 passed
npm run typecheck                 0 errors, all workspaces
npx vitest + build                client 165 KB gzip + 477 KB GLB
```

API and database, after restarting the server so it knew the new car:

```
POST /profiles {"name":"Riley"}        money 9000, ownedCars ["coupe"]
garage insert trueno, profiles.car_id = 'trueno'
GET /profiles/7159b691b1               carId "trueno", ownedCars ["coupe","trueno"]
```

In the browser at 658 x 752:

- the hub read "Panda Trueno" and drew the Blender mesh, 9,000 cr, 2 of 5 cars
- two forced turntable angles (0 and 1.6 rad) showed the front three-quarter and
  the side, so the car is turning
- Play started a five-car race with the Trueno from the rear: tail lights, black
  rear panel and spoiler visible, other four cars still clay
- the rig traverse found `Trueno_Wheel_FL/FR/RL/RR` as siblings of the body, so
  the wheels are separate and spin

### Known issues

| # | Issue | Next step |
|---|---|---|
| M18 | The Trueno uses its own PBR materials while the rest of the field is clay | deliberate for now; bake vertex tints if it has to match exactly |
| M19 | The Blender GLB is 936 KB uncompressed; Draco would need a decoder in the client | add `DRACOLoader` with a local decoder before the asset set grows |
| M20 | The profile in the database was created after the previous test drivers were deleted, so the player is "Riley" | rename through the API or the picker |

## The Trueno, rebuilt

Status: **done**, v2 model in the game, checked in the hub and on the grid.

### What changed

| Area | v1 | v2 |
|---|---|---|
| Where it lives | `examples/trueno.glb` beside other one-off files | `examples/cars/`, one folder per car: model, three renders, the reference sheet |
| Body | one station table, 4,426 faces | body and greenhouse tables lofted with Catmull smoothing, 7,245 faces |
| Livery | shell faces sliced by z, which came out dashed | lofted bands that follow the section |
| Glass | part of the body join | `Trueno_Glass`, its own object |
| C-pillar | vertical edge, quarter light too long | sail sampled from the glass ring, behind a full quarter light |
| Wheels | 1,290 faces, origin off the axle | 1,936 faces, built at the origin and parented to an axle node |
| Export | 768 KB | 965 KB, 32,136 triangles |

Proportions, in metres, all read off the station tables: 4.20 m shell (4.39 with
the plate and exhaust tip), 1.81 wide over the mirrors, 1.34 tall, 2.40 m
wheelbase, 0.30 m tyre radius, 0.90 m belt line. The roof sits at 1.34 against
the real car's 1.335, and the hood runs 1.16 m from the nose to the windscreen's
base.

The second pass went after the silhouette. The hatch glass now runs to the tail
(a last station at y = -2.03, its ring closed down to the deck), so there is no
saloon deck behind the glass; the roof came down 45 mm; the windscreen's base
moved 0.22 m forward, shortening the hood; and the roof skin sits 26 mm proud of
the glass so a white side rail shows, with stations added just past each roof
bend to keep the corners crisp. Pop-up lamps are closed flush covers in a black
seam instead of raised boxes. The bumpers are sliced off edge loops cut into the
shell (cut_planes), so their top edge is a line rather than a staircase through
whatever faces happened to be there, and the paint went matte (roughness 0.40,
coat 0.18) because the glossy coat turned the C-pillar into a mirror.

Every pane now sits in a white surround: the roof side rail, the belt under the
door and quarter glass, both headers and the hatch's lower frame are body colour
(they were black), while the B-pillar stays black as a post between two framed
panes. The hub turntable also runs at 0.95 rad/s instead of 0.5, so the car is
visibly turning rather than drifting; measured 109 degrees between screenshots
2 s apart.

A third pass worked from `trueno_reference.jpg` itself, measuring the model
against the four views. The belt line rose 30 mm to 0.90 m and the rear deck
56 mm to 0.87, which turns the drooping tail into the tall, blunt hatchback the
photo shows; the roof's rear edge moved forward to y = -0.45, leaving a 1.0 m
roof; and the greenhouse narrowed by 60 mm a side, so thick pillars and a
shoulder sit either side of the glass instead of a bubble. The hood is crowned
below the fender tops, the wheels are gunmetal instead of chrome, and the hatch
spoiler sits on the glass rather than hovering over it.

The panda livery was wrong for a duller reason. `section_x()` walks the body
ring from the floor up and returned the first height crossing, which is the
tucked-under sill, not the flank: every livery band had been sitting inside the
shell since the rewrite, invisible. It now takes the widest crossing and the
band is lofted in seven rows, so it hugs the tuck and the bulge. With that
fixed, the black lower body reaches the bumper line at 0.60 (the bumper cut came
down from 0.66 to meet it), the pinstripe sits above it as on the car, the
grille dropped onto the bumper, and the amber corner lamps moved out to flank
the badge.

The point of the rewrite was tunability. BODY and GH are lists of station dicts
(`y`, `half`, `z0`, `zt`, `mid`, ...), smoothed by `catmull()`, so a proportion
change is a number edit, not a wall of vertex maths. Trim is derived from the
same rings (`gh_surface`, `body_band`), which is why the pillars and gutters sit
on the curved surface instead of floating over it.

### Measurements

```
three.js GLTFLoader.parse         6 nodes, Trueno_Body + Trueno_Glass + 4 wheels
wheel.rotation.x = 0.9            geometry centre moves 0.0000 m: spins on its axle
bounds                            1.81 x 1.34 x 4.39 m, tyres on z = 0
npx vitest run                    57 passed
npm run typecheck                 0 errors, all workspaces
triangles / size                  36,452 triangles, 1,070 KB uncompressed
```

In the browser at 658 x 752: the hub drew the new mesh on the turntable, front
and rear, with the panda lower body, amber corner lamps and gunmetal wheels, no
fallback and no console errors; the GLB fetched 200. The node and wheel contract
is re-checked on every build with `trueno-check.mjs` (6 nodes, wheel origins on
their axles, 0.0000 m drift when spun).

### Known issues

| # | Issue | Next step |
|---|---|---|
| M21 | Rendering three views in one Blender call outlives the MCP timeout | one view per call |
| M22 | The shell is 4.2 m but the bounding box is 4.38 m, because the plate and exhaust overhang | harmless; the collision box comes from the shared car stats |

## Not started

Phases 3, 4 and 5. The plan in `docs/PLAN.md` is unchanged for those.