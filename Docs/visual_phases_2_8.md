# Visual Upgrade — Phases 2–8 Summary

Date: 2026-12-13 · Follows `visual_baseline.md` (Phase 0). All changes keep the
integrated-GPU rules: no SSAO/DOF/SSR/volumetric fog/real-time GI, shadow
cascades capped at 1 (weak) / 2 (strong), no per-frame managed allocations in
new code, tunables as public fields. Vehicle physics untouched throughout.

| Phase | Commit | What changed |
|---|---|---|
| 2 Lighting | `804f786` | Warm palette-tinted sun; trilight gradient ambient (replaces flat); 3 reflection cubemaps rendered once per race; build-time vertex AO on terrain (contact + hollow). |
| 3 Post | `96bc90f` | Runtime global Volume: ACES tonemapping, exposure +0.9, contrast/saturation grade, warm WB, vignette. Bloom strong-GPU only. Main scene resaved so serialized defaults reach player builds (scene-cache gotcha, see below). |
| 4 Horizon | `1a4a804` | Far-ground hills ramping with distance from road (margin 300→550 m), 180-segment fog-blended ridge ring beyond the grid, sky haze band per palette, fog end 950→1500 m. Lite shader `_Cull` support. |
| 5 Car paint | `79760aa` | Specular-workflow paint (F0 0.5, smoothness 0.82) via `MatUtil.CreatePaint`; mirror glass; FBX glass/tyre slots cloned+tuned (registered for disposal). |
| 6 Exhaust | `8645d1f` | Tailpipes + flame anchors in both factory paths; `VehicleExhaustFlame` particles on baked additive `Flame.mat`; throttle/RPM/nitro driven with liftoff backfire pop. |
| 7 Skids | `f46f749` | Skid marks rebuilt as one 2048-quad dynamic mesh (baked `Skid.mat`), unified smoke intensity, surface gating (none on grass/mud), 7 s vertex-alpha fade, root leak fixed. |
| 8 Polish | `183ec52` | Grass per-instance tint + blade-height weights, opt-in Lite wind sway (grass only), aniso 8, chromatic terrain patches; telemetry overlay moved below the lap panel, resolution-scaled, font cached. |

## Verification harnesses (kept in `Assets/KareraSpec/Editor/`)

- `LightingVerify` 6/6 · `PostFxVerify` 4/4 · `HorizonVerify` 4/4 ·
  `CarPaintVerify` 3/3 · `ExhaustVerify` 4/4 · `SkidVerify` 3/3 ·
  `GrassVerify` 2/2 · `MinimapVerify` 12/12 (Phase 1g regression).
- Each phase: player build succeeded + scripted drive run (`test_quirino.ps1`)
  with a clean Player.log. Screenshot colour metrics were used where the
  effect is photographic (Phase 2 warmth R−B +4.5…4.8; Phase 3 saturation
  +32…47%, sky 249→232).

## Gotchas learned

1. **Scene-cache staleness:** player builds cache the serialized scene by file
   hash. Changing a public field's default in code does NOT reach the player
   until the scene is resaved (`PostFxVerify.ResaveScene`). Symptom: Player.log
   printing old tunables despite a fresh DLL.
2. **`LightProbeGroup.probePositions` is Editor-only** in Unity 6 (no runtime
   setter, no `LightProbe` component). Player builds use trilight SH ambient +
   reflection probes instead; the lattice is created in Editor builds only.
3. **ReflectionProbe API (Unity 6):** `refreshMode = ViaScripting` is the
   on-demand equivalent of the old `updateType`.
4. Runtime `Shader.Find` materials risk stripping in player builds — effects
   use baked assets (`Smoke.mat` pattern): `Flame.mat`, `Skid.mat`, created by
   `KareraSceneSetup.Ensure*Assets` (also called from the player build entry).
5. `EnsureComponents` adds components during the controller's `Awake`, before
   `CarVisualFactory` wires fields like `exhaustTips` — effects must lazy-init
   (Start/retry), not assume wiring in Awake.

## Post-audit fixes (swarm verification + final QA, 2026-12-13)

- `Flame.mat` additive repair (`b17a930`): blend props are Float-typed;
  `SetInt` silently no-ops. Verified in player log (`srcBlend=5 dstBlend=1`).
  The Editor particles GUI rewrites `_DstBlend` in memory on load — player
  builds are unaffected.
- Sky dome counter-rotation (`0d8dd94`): clouds were glued to the camera.
  Alignment now runs in `SkyDomeAligner` (`[DefaultExecutionOrder(100)]`, on
  the dome) so it always counters the final camera rotation incl. shake —
  a GameManager `LateUpdate` could lag one frame behind the chase cam.
- Final QA bug fixes: skid emit anchor (slow slides starved / fast slides
  grew unbounded quads — anchor now advances on emit, follows only when
  gripping); flame `sharedMaterial` (no per-emitter clone leak) + owned
  fallback clone destroyed in `OnDestroy`; sky material reused across races
  (destroyed in `OnDestroy`), dome deactivated + skybox cleared in
  menu/garage; post `VolumeProfile` reused instead of orphaned; camera far
  plane 1000→4000 m so the Phase-4 ridge ring isn't clipped; rock FBX
  `isReadable=1` so rock `MeshCollider`s build (878 log-spam lines → 0).
  Final player log: 208 lines, 0 exceptions, 0 warnings.

## Track roster change (2026-12-13, later)

Canyon Scramble, Coast and Peaks were removed. The game now ships exactly two
tracks in `Resources/Data/tracks.json` (and the code-generated fallback track
was deleted — missing JSON now logs an error instead of inventing a circuit):

- **Cabarroguis Loop (quirino)** — unchanged real OSM loop, 7025 m.
- **Malico (Corlandia-Kalit)** — new 5859 m mountain loop digitized from the
  Malico road (Villa Verde Trail, San Nicolas, Pangasinan): hero leg traces
  Corlandia Farm → Malico Rock View → Cup of Stories summit switchbacks →
  Sang-Atan → Tamang di Kalit View Deck, closed by a southern valley return
  leg (invented, lower elevation). Elevations compressed from the real
  ~1,675 m pass to a 14–104 m game profile (local grades ≤ ~7.7%, tight
  hairpins like the real zigzag; `TrackGeometryReport` parity with Quirino).
  Theme `peaks` for full mountain horizon amplitude. Verified in-game:
  track builds, 1172 pines / 491 houses placed, clean drive log, minimap
  texture passes (`MinimapVerify` now covers quirino + malico). Satellite
  check (Esri World Imagery, Malico 16.1573N 120.8267E): the real road is
  near-empty mountain with one village cluster (~73 households) amid deeply
  dissected brown/grey ridges — mountain tracks therefore use one summit
  village cluster + sparse farm scatter (76 houses on Malico vs 491 before),
  slope-based exposed-rock tint on ribbon/far-ground/ridge crests, and the
  Quirino-OSM scenery streets are gated to Quirino only. Mountain
  shaping was later steepened from Street View analysis of the real pass
  (bench-cut slopes rising right beside the road, deep valley drop-offs,
  clouds at summit level): peaks theme now uses a tight 15 m road corridor,
  hills ramping from 30 m out at gain 150, ridge tops ~253 m — verified by
  `MapCheckVerify` (seam/kerb/asphalt-safety all pass on both tracks).
