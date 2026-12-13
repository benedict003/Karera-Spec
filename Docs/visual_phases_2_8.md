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
