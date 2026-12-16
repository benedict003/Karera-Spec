# Karera Spec - Repository Agent Notes

## Purpose
Unity 6.7 URP project that ships the FullMap TerraPrinter world (Quirino, PH,
24 source tiles), converts those tiles to runtime bytes, and verifies
road/terrain grounding with editor-side audit suites. The older point-to-point
quirino/malico tracks are retired; `tracks.json` contains only `fullmap`.

## Layout
- `Assets/KareraSpec/Scripts/Track/` — track/FullMap builders and factories.
- `Assets/KareraSpec/Editor/` — verification entry points (`RoadGroundAudit`,
  `VerifyAll`, ...).
- `Assets/KareraSpec/Resources/Data/` — runtime JSON/bytes (tracks, fullmap,
  per-tile themes).
- `Assets/KareraSpec/Resources/Models/` — FBX packs from the user Downloads
  (HousesPack, Buildings, TreesPack, GrassPack, Props, Railings, CityKit).
- `Assets/KareraSpec/Resources/Textures/` — pack textures, including
  `grey.png` + `Barrier_Yellow_Left/Right.png` for the railing barriers and
  `citykit_pavement.jpg` for the modular city-kit plazas.
- `Docs/` — audit and design records.
- `AGENTS.md` (this file) and `Docs/AgentsCookbook.md` (workflow).

## Commands
Unity batchmode (Windows):
- Smoke: `KareraSpec.Editor.RoadGroundAudit.RunTilesSmoke`
- Full tile sweep: `KareraSpec.Editor.RoadGroundAudit.RunTiles`
- Verify suite: `KareraSpec.Editor.VerifyAll.RunRelevant` (FullMap-only;
  MapCheckVerify and classic RoadGround tests log SKIP as retired)
- Player build: `KareraSpec.Editor.KareraSceneSetup.BuildWindowsPlayer`

## FullMap architecture (quick map)
- 650 m cells, 32 x 44 = 1,408 cells; one merged cell mesh per LOD
  (`FmCell_{ci}_{cz}_L{lod}`), single shared `Karera/Lite` world material,
  LOD0/1/2 streamed, LOD3 terrain only.
- Road/terrain/skirt/overlays/vegetation merged into the cell mesh; roadside
  props are emitted into a separate shadow-casting mesh (`FmObj_*`) at LOD0.
- Per-cell dressing batch (`FmTex_{ci}_{cz}`) with submeshes for textured
  HousesPack atlas houses, TreesPack gradient trees, mango/banana cutout
  (URP Lit alpha-cutout) and GrassPack tufts (Karera/Lite wind via vertex
  colour alpha).
- Vertex-coloured Props models (parked cars, yard trees, rocks, roadwork
  cones/barriers) merge into the cell mesh with procedural recolouring.
- Per-tile theme config: `Assets/KareraSpec/Resources/Data/fullmap_tiles.json`
  (see `Docs/AgentsCookbook.md`).
- Horizon: one always-on `FullMapFarTerrain` collar (138x169 verts, 46,032
  tris, 6 km outside the bounds, sunk 120 m) shares the cell terrain palette;
  fog ends at 4,200 m and the camera far clip is 6,200 m.
- Whole-map overlay (`M`): cached 1,536² overview cropped to the world rect
  in a 1220×760 landscape viewport, default 2.31× zoom centered on the player,
  drag-pan + wheel-zoom + `−/+/FIT/CAR` controls, A1..F4 labels and a
  **teleport to tile** grid (`GameManager.TeleportToTile` →
  `TrackBuilder.TryTeleportPointInTile`); `N` toggles mute.
- Minimap road classes (`FullMapMapStyle`): 4-lane main (amber), 2-lane + bike
  (teal), 2-lane (sky blue), 1-lane (sand); shared by HUD minimap, overview
  and legend. Audit: `node Tools/verify_fullmap_road_classes.js`.
- City-kit plazas: `CityKitFactory` pavement slabs placed as terrain-conformed
  2×2 plazas in LOD0 cells across all quadrants by `FullMapDressing`, cleared
  from roads/water/trails/buildings.
- City-kit road skin (all roads, all 24 quadrants, LOD0): `FmEmitCityKitRoads`
  paints kit asphalt/lane tiles (1-lane plain, 2-lane white edges, 2+bike yellow
  centre, 4-lane dashed centre) over the runtime road mesh in `FmTex_*` (+4.5
  to 15 mm); collision/OSM road geometry untouched. Cookbook notes + brainstorm:
  `Docs/AgentsCookbook.md`.
- Hills per tile (real-DEM anchored): `fullmap_tiles.json` `hillSteep` /
  `hillWide` / `hillRock` feed `ShapeFullMapTerrain` (monotone DEM contrast,
  8% relief cap, 120-360 m road-distance mask); terrain LOD grids are
  24/16/12/8; steep faces get forest/rock colour and denser tree belts.
  Audit: `node Tools/verify_fullmap_hills.js` (24/24); per-tile table:
  `Docs/FullMapHillsPerTile.md`.
- Player scale: cars are true 1:1 real size (`CarVisualFactory` `CarScale=1`,
  AE86 4.21 m / Civic FK8 4.56 m); chase camera `(0, 2.25, -5.4)` m,
  look 1.05 m, hFOV 100 (`Docs/ScaleAudit.md` web research).
- Railings: `RailingBarrierFactory` loads the attached 11-FBX barrier pack;
  FullMap places contiguous spans only on high/dangerous edges (steep drops,
  sharp bend-outs, water edges) every 2.4 m, with LOD0 FBX models merged into
  `FmTex_*`, LOD1 procedural beams, and LOD0 `FmRailCol_*` + `GuardRail`
  collision walls. Audit gate: `OBJGROUND railPost float <= 2%`.
- Landscape/driving: terrain vertex-tint field/forest/highland patches;
  denser trees/grass/flowers/rocks; easier-driving grip/steer/TCS/ESC/brakes
  and forgiving surfaces (`CarTuningVerify` mirrors the rear-grip formulas).
- Map check: `node Tools/verify_fullmap_osm.js` compares `fullmap.bytes`
  roads against a fresh OSM extract in the real-world rect (public roads
  median 0.00 m, p99 0.20 m, 99.9% <= 10 m).

## Audit gates (RoadGroundAudit.RunTiles)
- ROADGAP: min >= -0.20, buried <= 0.1%; target p50 in [0, 0.8], p95 <= 2,
  p99 <= 4, gt3 < 1%, gt5 <= 0.05%; steep-tile allowance (srcP95 > 4:
  p95 <= 2.5, gt3 <= 6%, gt5 <= 0.6%).
- SKIRT: float > 0.05 <= 2%, float > 0.5 <= 0.5%.
- SEAM: bandMin >= -0.20, bandP95 <= max(p95+2.5, srcP95+0.5).
- OBJ grounding: post kinds 0-5,7 float > 0.25 m <= 2%; car surface/bury
  tolerances per kind; town streetlight spacing WARN only.
- CELLS: all cells in the tile's 2x2 block centres must exist.

## Recovery (FullMap)
- `RespawnPlayer` uses `TrackBuilder.TryNearestRoadPoint` for the FullMap in
  race and free drive.
- `TryNearestRoadPoint` searches road triangles ring-by-ring (exact
  `ClosestOnTriXZ` nearest point, nudged toward the triangle centroid), then
  orients the car along the best road edge (flipped toward the car's
  preferred forward).
- `UpdateRaceProgress` samples the distance to the nearest road every
  ~0.3 s; warn past 70 m and return after 2.5 s or when past 90 m.
