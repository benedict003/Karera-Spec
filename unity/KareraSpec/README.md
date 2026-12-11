# Karera Spec — Unity project

Unity 6 (6000.7.0f1) twin of the web game in `../../` (client + shared).
The web game stays the source of truth for data (`shared/src/cars.ts`,
`economy.ts`, `tracks/*`); Unity loads exported copies and ports the rules.

## Open & play

1. Unity Hub → Projects → Add project from disk → select this `KareraSpec` folder
   (editor **6000.7.0f1**, free Personal license after signing in to Hub).
2. First import takes a few minutes. Then menu: **Karera Spec → Build Game Scene**
   (creates `Assets/Scenes/KareraSpec.unity`: camera + light + GameManager —
   tracks, cars and UI are generated at runtime).
3. Press **Play**. Main menu on the garage podium → pick track/mode → Start Race,
   or Garage & Shop to browse/buy/upgrade/paint cars.

Legacy vehicle test: **Karera Spec → Set Up Test Scene** builds the old flat
ground/road test with a procedural Coupe.

## Controls (same as the web game)

`W` throttle · `S` front brake (hold at standstill = reverse) · `Space` rear brake ·
`A/D` steer · `Shift` nitro · `H` handbrake · `E/Q` manual shifts · `T` auto/manual ·
`B` ABS · `C` TCS · `V` stability · `R` restart race · `F` reset to track centre ·
`Esc`/`P` pause · `M` mute

## Folder map

```
Assets/KareraSpec/
  Resources/Data/     cars.json, tracks.json (exported — do not hand-edit)
  Resources/Models/   trueno.fbx, civic.fbx (converted from the web GLBs)
  Scenes/             KareraSpec.unity (built), KareraSpecTest.unity (legacy test)
  Scripts/
    Data/             GameData (catalogue/economy), ProfileStore (local save)
    Vehicle/          VehicleController (WheelCollider physics, telemetry),
                      CarVisualFactory (FBX cars auto-oriented by named wheel
                      nodes; procedural cars for the other 13)
    Track/            TrackBuilder (centripetal Catmull-Rom port of
                      shared/src/track.ts: road mesh + collider, kerbs, rails,
                      pit lane, props, start gantry, closest-point queries)
    Camera/           ChaseCamera (race chase + podium orbit)
    Game/             GameManager (menu/garage/countdown/race/pause/results,
                      laps, bots, fuel/pits, payouts), BotDriver (spline AI),
                      EngineAudio (procedural engine loop)
    UI/               KareraUI (all menus/HUD built in code, generated minimap)
  Editor/             KareraSceneSetup (Build Game Scene / Test Scene / Verify Models)
```

Repo-level tools (outside the Unity project):

- `unity/tools/export-data.ts` — `npx tsx unity/tools/export-data.ts` from repo root
  regenerates `Resources/Data/*.json` from `shared/src`.
- `unity/tools/export-fbx.py` — Blender script converting
  `client/public/models/{trueno,civic}.glb` → `Resources/Models/*.fbx`
  (rotation baked, separate wheel nodes kept).

## What's ported

- All **15 cars** (stats, rarities, prices, economy payouts, upgrade costs/levels,
  tuned multipliers from `economy.ts`), local profile with web pacing
  (9,000 cr start, Coupe owned) — plus a clearly-labelled dev grant in the menu.
- All **3 tracks** with the exact spline algorithm, palettes, pit lanes, props.
- 4-wheel WheelCollider vehicle model: split pedals, handbrake bypassing ABS,
  per-wheel ABS/TCS, Ackermann + speed-sensitive steering, gears/rev limiter,
  aero drag + downforce, nitro charges, fuel + pit refuelling, stability assist,
  procedural engine audio.
- Race flow: podium menu/garage (track hidden), grid start with 5 spline bots,
  countdown, 3 laps, positions, lap/best timing, DNF/finish payouts, results,
  pause/restart. Free Drive mode (no bots/laps/fuel).
- Trueno AE86 + Civic Type R FL5 detailed models; other cars are procedural
  clay-style builds using each car's catalogue colours/profile.

## Not yet ported

- Online multiplayer rooms + server accounts (Unity profile is local PlayerPrefs).
- Skidmarks, brake fade/heat, dynamic weather/time-of-day, music.
- Detailed GLB-quality models for the other 13 cars (procedural until modelled).
- PlayMode parity tests vs `shared/src/freeDrive.test.ts` (see `docs/VEHICLE_PHYSICS.md`).
