# Visual Baseline — Karera Spec (Phase 0 Audit)

Date: 2026-12-13 · Scope: audit only, no project changes.
Test machine note: this workstation runs an **Intel UHD Graphics** iGPU (D3D11),
so the game's weak-GPU path is the one exercised (`ConfigureSun: weakGpu=True`).

## Engine & render pipeline

| Item | Finding |
|---|---|
| Unity version | **6000.7.0f1** (`ProjectSettings/ProjectVersion.txt`) |
| Render pipeline | **Built-in Render Pipeline** — no URP/HDRP package in `Packages/manifest.json`; `GraphicsSettings.m_CustomRenderPipeline = {fileID: 0}` |
| Color space | **Gamma** (`ProjectSettings.asset m_ActiveColorSpace: 0`) — Linear not set |
| Post-processing | **None** — no PostProcess/Volume packages or components anywhere |
| Quality tiers | Stock Unity tiers (Very Low → Ultra) in `QualitySettings.asset`; runtime overrides shadow settings per GPU (see Lighting) |
| Scenes | `Assets/Scenes/KareraSpec.unity` (only scene in build), `KareraSpecTest.unity`, `KareraSpecPhysicsTest.unity` |
| Assets | 107 FBX models, 24 textures, 25 C# scripts, **1** `.mat` asset (`Resources/Materials/Smoke.mat`) — almost all materials are created at runtime in code |

## Materials & shaders in use

| Shader | Used by | Notes |
|---|---|---|
| `Karera/Lite` (custom, in-repo) | Terrain, roadside vegetation, merged scenery, props via `MatUtil.CreateLite` | Cheap diffuse: vertex colour, fog, shadow receive, instancing. Always Included. Falls back to Mobile/Diffuse → Standard |
| `Karera/SkyClouds` (custom, in-repo) | Race skybox (assigned at runtime from palette) | Procedural gradient + sun glow + drifting fbm clouds. Always Included |
| `Standard` | Cars (paint), houses pack, banana/mango materials, skid marks (`MatUtil.Create`, `Shader.Find("Standard")` with URP-Lit fallback already coded) | Per-pixel lighting, the main cost on large car/house surfaces |
| `Sprites/Default`, `Unlit/Transparent`, `Particles/Standard Unlit` | Speed lines, smoke, impact FX | Cheap unlit particles |

## Lighting setup

- **One Directional Light** in `KareraSpec.unity`: white, intensity 1.0 in scene
  (runtime sets 1.15), rotation ≈ (50°, −30°, ~0°), colour temperature unused.
- Scene asset has shadows **off** (`m_Shadows.m_Type: 0`); `GameManager.ConfigureSun()` enables them at runtime:
  - Weak GPU (Intel UHD/Iris, <2.5 GB VRAM): **hard shadows, 1024 map, 110 m, 1 cascade**
  - Strong GPU: soft shadows, 2048 map, 170 m, 2 cascades
  - Close-fit projection, strength 0.85, bias 0.05, normal bias 0.6 (both tiers)
- **Ambient:** runtime `AmbientMode.Flat`, colour = lerp(palette sky, white, 0.35) — no gradient ambient, hence the flat/washed look.
- **No baked lighting at all:** no lightmaps, no Light Probes, no Reflection Probes (grep: zero hits). Dynamic objects (car) get only sun + flat ambient — matte car problem confirmed.
- **Fog:** runtime Linear fog in races (220 m → 950 m, palette colour); off in menus. Scene asset fog is off/0.5-grey.
- **Sky:** scene default skybox replaced at runtime by `Karera/SkyClouds` material built from the track palette.

## Post-processing

None. No tonemapping, bloom, vignette or colour grading — image goes straight from Gamma-space lighting to screen. This is the biggest single contributor to the washed-out look.

## Particle systems & effects inventory

| System | Implementation | Notes / known issues |
|---|---|---|
| Tyre smoke | `VehicleSmoke` — 1 world-space ParticleSystem per wheel, slip-driven | OK; pools not used (persistent systems) |
| Skid marks | `VehicleSkidMarks` — pooled 200 **cube** segments, Standard fade material, ~7 s fade | **Thick grey cubes; emission checks slip only — marks appear at standstill** (Phase 7 target) |
| Impact FX | `VehicleImpactFX` — sparks/dust/debris bursts (billboard + mesh chips) | Pooled bursts, fine |
| Speed lines | `ChaseCamera` stretch-billboard particles, emission ∝ speed factor | OK |
| Exhaust flame | **None** | Phase 6 addition |

## Performance architecture already in place (keep during upgrade)

- **PropCuller:** distance-culls registered prop roots (hide >520 m / show <380 m) — renderers + colliders + behaviours. Houses, trees, street props, grass chunks registered.
- **Merged geometry:** roadside vegetation merged to one mesh (37,958 tris on Quirino); grass pack merged per 60 m chunk (158,654 tris total / 118 chunks, frustum-culled per chunk).
- **Shadow discipline:** houses/buildings/bushes `shadowCastingMode = Off`; pines cast (cascade-culled).
- **Terrain/road:** single ribbon meshes (~105k tris terrain strip at 2 m steps, always drawn — whole-track bounds).
- Locked counts on Quirino: 567 houses, ~1,200 Philippine trees, 57 parked cars / 73 bikes / 3 jeepneys, 207 fence segments — almost all culler-managed.

## Baseline metrics (main track scene)

Measured on this Intel UHD machine, 1080p-class window, player build:

| Metric | Baseline | Method / caveat |
|---|---|---|
| FPS | **60 (HUD-reported, display-capped)** | In-game FPS counter, multiple captures |
| GPU type path | Weak-GPU tier (hard shadows 1024 @ 110 m, 1 cascade) | `ConfigureSun` log line |
| CPU ms / GPU ms | **Not captured** | Headless batch player has no Profiler/Stats access; capture in Editor (Stats window + Profiler, same camera spot) at Phase 1 kickoff before/after each change |
| Draw calls / SetPass | **Not captured** (est. few hundred visible; culler limits active props to ~520 m radius) | Frame Debugger in Editor |
| Triangles (visible, est.) | ~300–600k typical chase view | Sum of logged totals: terrain ~105k (always drawn) + road/kerbs ~25k + vegetation 38k + grass visible chunks ~30–60k + culled houses/trees within 520 m |

## Known visual issues (mapped to the upgrade brief)

1. **Washed-out/flat:** Gamma colour space + flat ambient + no tonemapping/grading.
2. **Weak shadows:** hard 1-cascade 1024 on iGPU tier; no baked AO/contact grounding beyond real-time shadow.
3. **Flat grass:** improving — textured ground (9 m tile) + grass-pack tufts landed recently, but ribbon texture reads smooth at grazing angles.
4. **Empty horizon:** far plane is flat textured green to the fog line; no hill/mountain layers; sky shader has clouds but no haze banding control per preset.
5. **Matte car:** Standard paint (metallic 0.15 / smoothness 0.55), no reflection probe, no clear-coat fresnel, windows are plain dark.
6. **Skid marks:** thick grey pooled cubes, emit at standstill.
7. **Debug overlay:** Tab-toggle telemetry text top-left overlapping the Lap/Position panel.

## Phase 1 implications (risks to plan around)

- Built-in → URP migration must port/replace **2 custom shaders** (`Karera/Lite`, `Karera/SkyClouds`) or terrain/sky turn pink; `MatUtil.Create` already has a `"Universal Render Pipeline/Lit"` fallback by name.
- Runtime `Shader.Find` calls are name-based — after URP, "Standard" won't exist; all call sites must be audited.
- Given the heavy runtime-material architecture (1 `.mat` asset), the URP Render Pipeline Converter will have little to convert — materials are code-created; the work is mostly shader + pipeline-asset + quality-tier setup.
- Baseline FPS on the iGPU tier must not regress vs the 60 FPS above; measure draw calls/GPU ms in the Editor during Phase 1 setup.
