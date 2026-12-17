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
  (HousesPack, Buildings, TreesPack, GrassPack, Props, Railings, CityKit,
  CityBuildings, CityLowRise).
- `Assets/KareraSpec/Resources/Textures/` — pack textures, including
  `grey.png` + `Barrier_Yellow_Left/Right.png` for the railing barriers,
  `citykit_pavement.jpg` for the modular city-kit plazas, and
  `CityBuildings/city_buildings_atlas.jpg` (shared 2048² atlas for the 15
  `CityBuildings/city_*.fbx`) and
  `CityLowRise/city_lowrise_atlas.jpg` (shared 2048² atlas for the 33
  `CityLowRise/lowrise_*.fbx` zip building kit).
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
- Urban fill (all 24 quadrants, complete zip-model replacement): OSM building
  hull count per cell classifies urban cells (>=5 hulls; 853 cells). Every
  urban hull is emitted as a REAL model from the attached zip kits —
  `CityLowRise` (33 complete buildings from `city buildings 2.rar` /
  ciudadortogonal.26.blend, 22–303 tris each, one shared 2048² atlas
  `city_lowrise_atlas.jpg`) and `CityBuildings` (15 Buildings.obj models,
  shared `city_buildings_atlas.jpg`) — instead of generated facade boxes (no
  `FmEmitUrbanHull`/facade texture; old city_facade/city_roof removed). FBX
  city meshes keep Blender Z-up data, so `CityBuildingFactory.FromCityPrefab`
  converts `(x,y,z)→(x,z,-y)` to base-centred Y-up clones; all Models FBX
  metas now have `isReadable: 1` so runtime `FmTexAddMesh` can read vertices.
  `FmPlanBuilding` picks the best footprint+real-height fit within per-cell
  triangle budgets (LOD0 16–52k, LOD1 5–18k by hull density) and falls back to
  the cheapest 22-tri zip model after budget, so no urban hull reverts to a
  prism: **51,624 urban models** (2,675 Buildings.obj high-detail) in 853
  cells, all 24 quadrants, box colliders. **Real size:** `FullMapBuildingRules`
  heights use OSM `building:levels`/`height` when matched (1,293 tag entries,
  196 named/branded hulls) or the footprint low-rise model (clamp 2.8–18 m);
  per-tile medians 3.4–6.2 m, max 15.8 m, over18=0. **Brands:** `BrandSignAtlas`
  + `brand_signs.json` (64-cell atlas, 36 real PH brands + storefront/civic
  signs) emits fascia quads in `FmTex_*` on OSM named/branded models and
  density-scaled curated streetfronts: 2,449 signs in 683 cells, 24/24
  quadrants. Audit logs: `TILEAUDIT CITYBLD modelCells/.../models | bldCells/
  .../bldModels`, `TILEAUDIT <tile> BLD ... models=...` (per quadrant, fails if
  buildings==0 / signs==0 / height>18 m), `TILEAUDIT BRAND`; per-tile table
  `Docs/FullMapBuildingsPerTile.md`, data audit
  `node Tools/verify_fullmap_buildings.js`.
- Road-edge shoulders: `AddSkirtEdge` stores a flat 2.6 m apron per road
  boundary edge; `AddFmShoulders` emits it at road-edge grade with an outer drop
  to terrain into the cell mesh (LOD0/1, visual-only, no collider), urban
  concrete vs rural earth palette keyed by hull density, skipping edges whose
  terrain drops > 1.8 m so the earth skirt bank owns cliffs. Not in
  `FmRoadCol_*`; colours avoid the exact skirt palette (ROADGAP/SKIRT/SEAM
  unaffected).
- City-kit plazas: `CityKitFactory` pavement slabs placed as terrain-conformed
  2×2 plazas in LOD0 cells across all quadrants by `FullMapDressing`, cleared
  from roads/water/trails/buildings.
- Procedural road skin (all roads, all 24 quadrants, LOD0): `FmEmitCityKitRoads`
  emits the runtime road mesh into `FmTex_*` using `Karera/RoadSkin`
  (`CityKitFactory.RoadMat()`); collision/OSM road geometry untouched. The
  converter bakes per-ribbon skin attributes into
  `Resources/Data/fullmap_roadskin.bytes` (KRS1, 3.51 MB, 19 B/tri): road kind
  (0 Lane1 plain, 1 TwoLane white edges + dashed centre, 2 TwoLaneBike yellow
  centre + white edges, 3 FourLane yellow centre + dashed dividers + white
  edges), corner `lf` 0..1 across the drawn carriageway, drawn width (m) and
  centreline arc length `lon` (m), aligned 1:1 with the converter's road
  triangles. **Road geometry is spline-densified**: the converter rebuilds
  every TerraPrinter ribbon from a centripetal Catmull-Rom curve through the
  elevation-solved stations, adaptively splitting bends into short
  cross-sections (`curvySegs`/`outSegs`, 193,430 road tris vs 83,420
  station-chord tris) while keeping every original station exact (widths,
  seams, junctions, bridges) — curves read smooth and follow the OSM/Google
  Maps alignment (median 0.00 m, p99 0.71 m, 99.8% <=5 m in
  `verify_fullmap_osm.js`). The terrain feedback stages (conform, buried
  carve, floating raise, road lift) only run on station-control vertices and
  the spline intermediates follow the lifted control heights.
  `TrackBuilder` loads the sidecar (`LoadFmRoadSkin`), Loop subdivision
  interpolates `skinLf/skinLon/skinWidth`, and `FmEmitCityKitRoads` writes
  UV=(lf, lon) + vertex colour (width, kind) — no atlas panels. The shader
  samples `cement_road` in world XZ (seamless grain) and draws thin
  anti-aliased lane lines from `lf`/`lon`/width/kind (edges 0.024 m half-width
  inset 0.12 m, yellow centre 0.028, dashed white centre 0.024, dividers
  0.022). `BuildFmRoadSkinSource` keeps a geometric fallback if the sidecar is
  missing/out of sync. Skin triangles get a single constant +0.045 m lift
  (never per-triangle random lifts: even 1 cm steps opened camera-facing
  slivers along shared triangle edges that exposed the dark cell road layer as
  seams); `FmRefY` always uses the owning cell's conformed grid so
  road/skin/shoulder vertices shared by two cells lift identically (no
  cell-border step), and at LOD0 returns the bench-conformed grid directly (no
  raw-DEM floor floating roads above the drawn terrain). The old route-spine
  cream dash mesh (`FullMapRoadLines`) is removed — the shader draws all lane
  markings. Drape layers (water/parks/trails) are subdivided to <=1.4 m edges
  near roads and each leaf triangle overlapping a road-top triangle (3x3
  neighbour cells' roadTop merged so spill-over carriageway counts) above the
  converter road-top elevation is tucked whole to min(gridY-0.40,
  rawRoadY-0.30), so overlapping river/lake/trail polygons never cover the
  carriageway at any LOD (bridges above the drape stay clear). The
  road shader GUID is listed in `GraphicsSettings.asset`
  `m_AlwaysIncludedShaders` (keep that line when reverting Unity's
  project-settings churn), together with `Karera/Foliage` (GUID
  `0df2a0f3d7a3d8e4a84f362fa58712d0`, loaded only by `Shader.Find` from
  `OakFactory`; without it the player build renders oak leaf cards as opaque
  black quads). Runtime URP Lit alpha-clip materials (mango leaves, banana
  plants, yellow barrier chevrons) are kept working in builds by the
  `Resources/Materials/AlphaClipKeepAlive.mat` keep-alive asset (URP strips
  unused `_ALPHATEST_ON` variants otherwise). Cookbook notes:
  `Docs/AgentsCookbook.md`.
- Oak trees (Blender oak pack, all 24 quadrants): assets generated from the
  attached `Oak+trees+ZIP.zip` / `oak+tree+files+1.blend` using the live
  Blender session: `Models/TreesPack/oak_tree_0..2.fbx` (thick/round/thin oak,
  1,750–2,586 tris, baked Z-up→Y-up) and `oak_bush.fbx` (2,864 tris after
  card thinning), textures `oak_bark.jpg`, `oak_leaves.png` (RGBA),
  `oak_leaves_bush.png` (RGBA). `OakFactory` shares 2 materials per cell
  (bark + `Karera/Foliage` alpha-cutout leaf cards, no leaf shadow pass) and
  merges meshes into `FmTex_*` (no per-tree GOs/colliders). Per-tile density
  `fullmap_tiles.json` `oaks` (highland/ridge 0.30–0.55, forest 0.80–0.90,
  valley/farmland 0.85–1.30, town 0.45–0.65); deterministic grove-clump
  scatter (FmNoise stand/clump, elevation fade 320–560 m, slope ≤ ~30°,
  road 7.5 m / water 3 m / trail 2.5 m / building 4.5–5.5 m clearance,
  urban-density skip), LOD1 = strict prefix (40%, max 6/8), per-cell
  triangle budgets (38/32/26k LOD0 +8k forest, 16k LOD1 / 20k forest) +
  6k bush budget. **Forest accuracy:** `Tools/extract_fullmap_forests.js`
  extracts natural=wood / landuse=forest / scrub / park / orchard /
  protected polygons from the cached OSM XML extracts into
  `Resources/Data/fullmap_forests.json` (875 polygons, 56.8 km²), and
  `FullMapForests` masks cells (base target x1.9 + 4, max 26 trees/cell,
  acceptance `0.55 + 0.45*weight` inside polygons, light scatter outside)
  so forests fill where Google Maps shows forest. Tree count is x10
  (`OakDensityScale`): full-detail oaks stay capped by the per-cell
  triangle budget and the overflow (plus far LOD1) emits a 10-tri
  crossed-quad canopy card (`OakFactory.Far`), so **TILEAUDIT OAKS
  trees=164,241** costs little. Trees only exist in streamed LOD0
  (< 400 m) / LOD1 (< 900 m) cells around the camera. Leaf textures use
  preserve-coverage mips; `FmTexFinish` calls `UploadMeshData(true)`.
  Audit: `TILEAUDIT <tile> OAK ...`, `TILEAUDIT OAKS ...` (all 24
  quadrants), `node Tools/verify_fullmap_oaks.js`, table
  `Docs/FullMapOaksPerTile.md`. In-game on Intel UHD: ~55 FPS average.
- Hills per tile (real-DEM anchored): `fullmap_tiles.json` `hillSteep` /
  `hillWide` / `hillRock` feed `ShapeFullMapTerrain` (monotone DEM contrast,
  8% relief cap, 120-360 m road-distance mask); terrain LOD grids are
  24/16/12/8; steep faces get forest/rock colour and denser tree belts.
  Audit: `node Tools/verify_fullmap_hills.js` (24/24); per-tile table:
  `Docs/FullMapHillsPerTile.md`.
- Small-world scale: roads are drawn at 0.36x of their real OSM width
  (`ROAD_WIDTH_SCALE` in `Tools/convert_fullmap.js`; centreline and length
  stay Google-Maps accurate - public median 0.00 m, 99.9% <= 10 m) and
  roadside props at 0.20x (`FullMapMapStyle.PropScale`: lamps, poles, signs,
  delineators, railings, avenue trees, sheds, road-works, parked-car
  fallbacks) - **buildings are never scaled**. Cars are 0.2625x (0.375x reduced 30%)
  (`CarVisualFactory` `CarScale`, AE86 4.21 m / Civic FK8 4.56 m at 1:1)
  and the car PHYSICS follows that size (`VehicleController.worldScale`):
  speed limits x L (~57.6 km/h world top for a 220 km/h catalogue car - the
  HUD shows the car's own-scale speed, `DisplaySpeedKmh`, so the dash reads
  the full-size numbers), mass x L³ (~17 kg), spring rates / anti-roll x L²,
  powertrain torque x L⁴, with an overdamped 1.40 ride. Map data is untouched
  (`fullmap.bytes` unchanged). Each car has real drivetrain stats in
  `cars.json` (`engineTorque`, `finalDrive`, `gearRatios`, `peakTorqueRpm`,
  `peakPowerRpm`) driving a torque-curve engine model with timed shifts
  (`VehiclePowertrain`). Close chase camera `(0, 0.70, -2.25)` m, look
  0.25 m, hFOV 100, delayed follow unchanged (`Docs/ScaleAudit.md`).
  Slope-aware rig: camera pitch follows the car/road grade (smoothed, clamped
  ±35°, no roll) so descents lift the camera up-behind the car instead of
  leaving a flat rig blocked by the car; camera and car→camera sight-line are
  lifted clear of `SurfaceGrass`/`SurfaceDry` terrain/road colliders (fixed
  orbit XZ, never pulls in, snaps up/eases down). CameraVerify bounds and
  saved scene synced (6/6 including slope-follow and ground-clearance tests).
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
