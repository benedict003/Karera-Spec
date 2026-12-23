# Karera Full Map — 24-tile TerraPrinter world

## Source data

Attached archive: `karera-FULL-map-tiles.zip` (24 TerraPrinter 3MF tiles, project
"Philippines"). Layout: 4 columns (1–4, west→east) × 6 rows (A–F, north→south).
Real-world selection rect: lon 121.41811–121.61350, lat 16.45420–16.71019
(Quirino / Isabela foothills, Philippines).

Scale calibration from `layout.txt`: 1 mm = 26 m horizontally; vertical
exaggeration 1.7×; base elevation 51 m at printed z = 5 mm (5 mm base slab):

- `world X = (tileCenterX_mm + localX_mm) * 26` (east)
- `world Z = (tileCenterY_mm + localY_mm) * 26` (north)
- `world Y = 51 + (z_mm - 5) * 26 / 1.7` (metres)
- Tile column centres X = −300, −100, +100, +300 mm; row centres A–E =
  +400, +200, 0, −200, −400 mm; row F centre = −542.98 mm (top edge flush with
  row E bottom, bottom row is shorter: 85.96 mm = 2,235 m).
- Final world size: **20.8 km × 28.23 km** (587 km²), 1:1 real scale.

### Tile inventory (all 24 tiles parsed)

| Layer | Tiles | Vertices | Triangles | Notes |
|---|---:|---:|---:|---|
| Terrain | 24 | 1,322,350 | 2,644,604 | surface is a regular 175×170 grid (F row 175×73) + 5 mm base slab |
| Buildings | 24 | 873,984 | 1,508,622 | 58,053 building components; print extrusion ~28 m, normalised to houses |
| Roads | 24 | 183,771 | 350,106 | 83,163 upward top faces; 1,418 km of centreline ribbons |
| Parks | 23 | 133,104 | 264,808 | |
| Water | 24 | 81,637 | 160,176 | rivers / water bodies |
| Trails | 23 | 77,916 | 150,172 | tracks / footways |
| Dams + Airports | 2 + 2 | 88 | 156 | negligible |
| **Total** | 24 | **2,672,850** | **5,078,644** | 5.08 M triangles raw |

## What was corrected / compared

### 1. Tile seams
Adjacent tiles did not match perfectly on north–south column seams: measured
height mismatch up to **9.45 m** (B1/B2), while row seams A–E/F were exact (0.00 m).
The converter averages shared column edge nodes and welds shared row/seam edges
(`weldSeamsMin`) so the 24 tiles render as one continuous terrain with no cracks.
Buried-road spots (807 road vertices under the 30 m terrain interpolation) get
their containing terrain cells lowered below the road surface; residual lift is
≤ 0.17 m. Roads otherwise keep their true smooth DEM elevation (median 3.5 m
above the coarse 30 m grid) and receive runtime side skirts down to terrain.

### 2. Real-world road accuracy (OSM comparison)
The TerraPrinter Roads layer is generated from OpenStreetMap. Verified against a
fresh OpenStreetMap API extract (`api.openstreetmap.org/api/0.6/map`) for tile
F2 (route area): 58 highway ways / 1,208 sample points.

- Tile road centreline vs OSM highway geometry: **median 0.49 m**, **84.4 % within
  10 m**; by usable highway class: secondary median 0.2 m / p90 0.8 m, tertiary
  median 0.5 m / p90 0.6 m, unclassified median 0.5 m, residential median 0.4 m.
  (Track/footway ways are not missing: TerraPrinter places them in its separate
  Trails layer.)
- OSM names identified in the route corridor: **Gundaway–Burgos Road** (tertiary),
  **Burgos–Dibibi Road**, **Villamor–Burgos Road** (secondary).
- Race route: **47.2 km cross-map real-road road trip** (4,724 control
  samples, 47,158 m) from E3 (Gundaway) north to A3 (Cordon/Raniag),
  following real named OSM roads end-to-end:
  **Gundaway–Burgos Road → Burgos–Dibibi Road → Villamor–Burgos Road →
  Zamora–Villamor Road → Quirino Capitol Road → Cordon–Aurora Boundary Road →
  Cordon–Raniag Road**, crossing 10 tiles (E3, F3, F2, E2, D2, D3, C2, B2,
  A2, A3) with elevation 84.6–266.1 m. 2,676 OSM-sampled route points match
  the tile road meshes at median/p99 0.00 m (max 4.34 m, zero fallbacks).
- Road widths in the 3MF are print-exaggerated (median 13 m, a constant FDM
  minimum). Every one of the **3,786 standard road components** was matched to
  its OpenStreetMap way and resized around the exact OSM centreline to the real
  road width from OSM `width` / `lanes` / highway class
  (`Tools/fullmap_road_widths.json`): residential 6.5→**4.9 m**, unclassified
  6.5→**5.6 m**, tertiary 7.8→**6.2 m**, secondary 9.1→**6.8 m**, primary
  10.4→**7.1 m**, trunk 11.7→**10.4 m**, service 5.5→**3.8 m** (previously
  every class was ×0.5 and 20–45 % too wide). Alignment/topology are untouched.
- **Per-tile audit:** all 24 quadrants were compared against fresh OSM extracts
  — public-road alignment median **0.09–0.45 m** per tile, p90 **0.46–1.21 m**,
  95.2–99.8 % within 10 m; exceptions are private gated roads (A3 Camella
  subdivision), service driveways filtered by TerraPrinter, and clipped
  tile-edge slivers. Full table: `Docs/FullMapTileAudit.md`.
- Building heights are print-exaggerated (median printed height 28.5 m in real
  metres, p10–p90 only 26.9–30.7 m — a near-uniform minimum print extrusion
  carrying no real height signal). Runtime height therefore derives from the
  footprint area (median 58 m² → ~3.2 m single-storey, large footprints to
  ~9 m, deterministic jitter), clamped 2.6–9.0 m, with varied wall/roof
  colours; footprint hulls follow OSM geometry. (Corrected 2026-12-15: the
  previous printed-height scaling clamped 100% of buildings to 8.5 m.
  See `Docs/ScaleAudit.md`.)
- Water/parks/trails are source meshes; water, parks and trails are draped onto
  the rendered terrain surface (+0.16 m) so they never float or wall off.

### 3. Converted runtime dataset
`Tools/convert_fullmap.js` reads the 24 3MF files straight from the ZIP and
writes `Assets/KareraSpec/Resources/Data/fullmap.bytes` (**9.54 MB**, little-endian
`KFM1` v2): terrain heights (uint16 quantised), Roads / Water / Parks / Trails
world-space top meshes, and 58,053 building hull prisms. Reproduce with:

```
node Tools/convert_fullmap.js "path/to/karera-FULL-map-tiles.zip"
```

## Runtime design (performance)

Research summary: Unity 6000.7 URP large-world guidance for Intel UHD integrated
GPUs — stream a ring (never load all tiles), chunk/merge geometry, 3 LODs,
vertex colour/atlas instead of per-object textures, colliders only near the
player, zero per-frame GC, fog-limited draw distance. Main references:

- Unity 6.7 URP performance: https://docs.unity.com/en-us/engine/6000.7/manual/render-pipelines/universal-render-pipeline/introduction/configure-for-better-performance
- URP settings to improve performance: https://docs.unity.com/en-us/engine/6000.7/manual/analysis/graphics-performance-profiling/in-urp/optimize-for-better-performance
- Optimize draw calls / batching: https://docs.unity.com/en-us/engine/6000.7/manual/analysis/graphics-performance-profiling/reduce-draw-calls/optimizing-draw-calls-choose-method
- GPU Resident Drawer considerations: https://docs.unity.com/en-us/engine/6000.7/manual/analysis/graphics-performance-profiling/in-urp/reduce-draw-calls-urp/reduce-rendering-work-on-cpu/gpu-resident-drawer-performance
- Mesh LOD: https://docs.unity.com/en-us/engine/6000.7/manual/analysis/graphics-performance-profiling/lod/mesh-lod/mesh-lod-introduction
- Collider types / performance: https://docs.unity.com/en-us/engine/6000.7/manual/physics-section/physics-overview/physics-optimization/cpu/collider-types
- Async loading priority: https://docs.unity.com/en-us/engine/6000.7/script-reference/unityengine/application/backgroundloadingpriority
- Shadow optimisation (URP): https://docs.unity.com/en-us/engine/6000.7/manual/lighting-overview/lighting/shadows-in-urp/shadows-optimization

Implemented in `Scripts/Track/TrackBuilder.FullMap.cs`:

- **650 m uniform cells** (32 × 44 = 1,408) aligned to tile columns; load radius
  **4,550 m**, unload radius **5,000 m** (hysteresis), built over frames
  (2 cells / 2.5 ms per frame) by a nearest-first queue; spawn preloads within
  1,400 m synchronously. Cells are parented under the existing `Track_*` root
  and torn down cleanly on menu return.
- **4 LODs** by distance to cell bounds (big-map sightlines to 4.2 km):
  - LOD0 < 400 m: terrain 20×20, road top + sloped embankments, water, parks,
    trails, buildings, 38 full-detail nature-pack trees, MeshColliders.
  - LOD1 < 900 m: terrain 10×10, all overlays/buildings, 24 proxy trees, no
    colliders.
  - LOD2 < 2,800 m: terrain 5×5, road tops, water, buildings, 12 proxy trees
    (roads/towns stay visible well into the haze).
  - LOD3 > 2,800 m: terrain 4×4 horizon silhouette only.
  Fog ends at **4,200 m** for the full map. A one-draw-call distant collar
  (138×169 verts, **46,032 tris**, 6 km beyond the world bounds, 120 m below
  the streamed LODs) keeps the ground closing the horizon past the streamed
  ring; the camera far plane is **6,200 m** so that collar is never clipped.
- **Full-map overlay (`M`)**: a 1,536² whole-world overview (all 24 tiles,
  parks/water, 2 px-dilated road mask, orange route spine, player arrow with
  dark outline). It is painted once on first open (**208 ms** measured) and
  cached; only the player/bot markers update. A right-side **TELEPORT TO TILE**
  panel adds a 4×6 grid A1..F4 (north-up); clicking a tile places the car on
  the nearest road inside that tile, snaps the streamed cells/camera, clears
  velocity and highlights the current tile (`TeleportToTile` /
  `TryTeleportPointInTile`; race/lap progress is preserved). `N` toggles mute.
- **One merged mesh per cell** with vertex colours + one shared `Karera/Lite`
  material (1 draw call per cell, no per-building/per-tree GameObjects).
  Buildings are extruded hull prisms with per-building deterministic wall/roof
  colours; road embankments are sloped green banks hiding the coarse-grid gap;
  terrain/roads use linear vertex colours tuned for the existing ACES/post
  pipeline. Low-poly Nature Pack trees/bushes are scattered deterministically
  per cell (forest noise + elevation, clearing roads/water/trails/buildings and
  steep slopes); full meshes at LOD0, 5–16-tri proxies further out.
- **Physics near only**: LOD0 cells get MeshColliders for terrain (`SurfaceGrass`),
  road tops (`SurfaceDry`) and buildings (untagged → wall bounce); at most a
  handful of cells fit inside the 400 m LOD0 radius (well under the researched
  ≤18-collider budget). Road top winding is corrected for Unity's handedness so
  the static MeshCollider is solid from above.
- **Data**: one 9.54 MB TextAsset; parsed once per race on load into compact
  arrays; tiles are bucketed into cell triangle lists once. Mesh objects are
  released when cells unload.
- **Road-trip presentation**: dashed centre line along the 47 km route, checkered
  start/finish strips at both ends, live local road-network minimap (1,024²,
  repainted every 0.8 s / 45 m showing roads, water, parks, trails, buildings,
  route accent and player arrow), and a HUD road-trip readout
  (`Road trip 12.4 / 47.2 km` in Race, route length/time in Free Drive).
- **Gameplay**: **Full Map – Quirino (OSM)** is the shipping track and supports
  both Race (47.2 km real-road road trip sprint with bots/HUD/finish) and Free
  Drive (open world, no lateral net; `R`/`F` returns to the nearest real road).
  `TrackProfile` has a raw-polyline mode for real roads (no corner
  rounding/Catmull smoothing). Menu labels show `47.2 km`; sprint tracks show
  `RACE (SPRINT)`.

## Verification

- `VerifyAll.RunRelevant` (FullMap-only; final re-run after the hills /
  per-tile terrain / 1:1 player-scale pass): **30/30 pass**
  (RoadGroundAudit fullmap 2, Horizon 4 incl. the far-collar mesh/material,
  Lighting 6, Minimap 9, Grass 2, CarTuning 3, Camera 6). `MapCheckVerify` and
  the classic quirino/malico RoadGround tests are retired with those tracks and
  log `SKIP`; the shipping tile sweep `RoadGroundAudit.RunTiles` is
  **24/24 PASS**, 1,408 cells, **221.2 s** final run (the `UploadMeshData(true)` foliage/mesh pass cut the 479 s run even as oak trees grew ~10x to 164,241; all 24 tile audits pass) (all `OBJGROUND
  railPost` grounding gates pass), with **TILEAUDIT CITYKIT cells=386
  quadrants=24/24 | roadCells=1132 roadQuadrants=24/24
  roadOverlayTris=2,558,292** confirming the modular pavement plazas and
  kit road skin reach every tile, and **TILEAUDIT CITYBLD modelCells=853 modelQuadrants=24/24 models=51,624 (urban buildings replaced with real city2/Buildings.obj zip models) | bldCells=766 bldQuadrants=24/24 bldModels=2,675 (Buildings.obj high-detail)** confirming every urban hull is a real zip model (no generated facade boxes) across all 24 quadrants. The complete-replacement kit is 33 CityLowRise models from city buildings 2.rar on one shared 2048² atlas + 15 Buildings.obj models; per-cell triangle budgets 16-52k LOD0 / 5-18k LOD1 with cheapest 22-tri fallback; FBX meta isReadable=1 + Z-up→Y-up mesh conversion fixed player visibility.
  **Real building sizes** (OSM levels/height + footprint low-rise model,
  prefab uniform-scale fit, 18 m cap): every tile logs `TILEAUDIT <tile> BLD`
  with `over18=0`; per-tile height medians are 3.41–6.20 m and the max is
  15.8 m (5-storey Capitol Plaza Hotel in D3; Santiago City A3 3–5F tagged
  buildings). **Brand signage**: **TILEAUDIT BRAND signCells=683 signQuadrants=24/24 signs=2,449 osmNamedHulls=196** using one shared 2048²
  atlas (`brand_signs.jpg`, 64 cells: 36 real PH brands + storefront/civic
  signs); `node Tools/verify_fullmap_buildings.js` is **24/24 PASS** and
  `Docs/FullMapBuildingsPerTile.md` lists per-quadrant hull/footprint/tag/brand
  coverage. Road-edge shoulders are visual-only flat aprons merged into the
  cell mesh and leave all road/skirt/seam gates unchanged.
  `node Tools/verify_fullmap_hills.js` is **24/24 PASS** (world elevation
  66.5-822.0 m unchanged; mean slope +6.5%); `verify_fullmap_road_classes.js`
  PASS.
- Oak trees: Blender-exported pack (3 tree variants + bush, shared bark/foliage materials) placed across all 24 quadrants with per-tile oaks knobs: **TILEAUDIT OAKS treeCells=1401 treeQuadrants=24/24 trees=164,241 | bushCells=1397 bushQuadrants=24/24 bushes=2,720**, OAKS AUDIT: PASS 24/24 (Docs/FullMapOaksPerTile.md); full sweep 221 s (1,408 cells). **Forest accuracy:** `Tools/extract_fullmap_forests.js` turns the cached OSM XML extracts into `fullmap_forests.json` (**875 polygons, 56.8 km²** of natural=wood / landuse=forest / scrub / park / orchard / protected land cover - the same open data Google Maps draws forest from), and `FullMapForests` masks cells so real forests fill (260 trees in a forest cell vs ~80 open-field) while open land keeps a light scatter. **10x tree count** (`OakDensityScale`): full-detail oaks stay capped by each cell's triangle budget and the overflow plus far LOD1 emit a 10-tri crossed-quad canopy card (`OakFactory.Far`), so 164,241 oaks cost about the same as 17k; trees only exist in streamed LOD0 (< 400 m) / LOD1 (< 900 m) cells around the camera. Per-tile placement also uses grove-noise clumps, elevation/slope limits, road/water/trail/building clearance and urban skip; LOD1 is a deterministic position prefix.
- Foliage performance pass (researched, applied): removed the unused shadow-map sampling and instancing variants from `Karera/Foliage` (sky ambient now per-vertex), back-face culling on bark, preserve-coverage mips + alpha dilation on the leaf textures, no GPU-instancing variants on the merged materials, and `UploadMeshData(true)` on every `FmTex_*` mesh. In-game FPS probe on Intel UHD with the 10x forest: **~55 FPS average** (mostly 50-60, dips only on teleport/streaming), no exceptions.
- **Narrower roads (length still Google-Maps accurate)**: `Tools/convert_fullmap.js` now draws every carriageway at `ROAD_WIDTH_SCALE` (0.36) of its real OSM width. Each cross-section pair is scaled symmetrically around its midpoint, so the road centreline/length is untouched: `verify_fullmap_osm.js` public roads median 0.00 m, p99 0.31 m, 99.9% <= 10 m (identical to the pre-change baseline). The regenerated binary exposed two issues that are now fixed in the pipeline: floating road sections over the coarse 30 m terrain grid (the converter raises terrain under floating road vertices - overlay max delta 13.04 m -> 0.60 m) and stale baked route elevations in `tracks.json` (new `Tools/snap_fullmap_route.js` re-snaps all 4,724 route points to the current road; `fullmap.routeOnRoad` PASS, min -0.62 m). `FullMapMapStyle.KindOfWidth` divides measured widths by the same scale so lane-count map classes and kit lane patterns stay correct (`verify_fullmap_road_classes.js` ROADCLASS AUDIT PASS, 4-lane/2-lane classes preserved). RoadGroundAudit.RunTiles 24/24 still passes (ROADGAP/SKIRT/SEAM gates unaffected by narrower tops).
- Player build succeeds with 0 compile errors (**193.2 MB**). Live 24-quadrant tour via the tile teleport grid: 56-60 FPS, no exceptions, real zip-model buildings at realistic 1-5 storey heights (varied houses, shops, apartments and mid-rise towers instead of uniform facade boxes) and crisp brand/place fascia signs (e.g. Mang Inasal sign on a C3 OSM storefront; OSM-tagged brands mapped where OSM building ways exist). Road lane lines are continuous after the source-frame full-width kit mapping fix (no duplicated half-width lines or panel-seam gaps).
- Live player checks on Intel UHD: **60 FPS** once the spawn stream settles
  (28 FPS briefly during the initial 23-cell preload), with the 4.2 km
  sightline ring (LOD0–LOD3), local road-network minimap, merged vegetation and
  buildings; streaming builds/updates cells without exceptions; free-drive
  respawn lands upright on real roads; race mode launches with 6 racers and
  sprint HUD.
- **World edge / horizon**: the always-on far-terrain collar is 138×169 verts,
  **46,032 tris in one draw call**, covers 6 km beyond the world bounds and is
  sunk 120 m below the streamed LODs. With fog ending at 4,200 m it reads as a
  fog-coloured horizon rather than a cut against the sky; `farClipPlane` was
  raised from 4,000 m to **6,200 m**, so the clip plane now sits well past the
  fog end (the old plane cut the ground before the 4.2 km fog finished). The
  collar shares `Karera/Lite` and the cell terrain tint (`FmTerrainColor`) to
  avoid a colour seam.
- **Framing / scale**: close chase rig (0, 0.70, -2.25) m, look height 0.25 m, horizontal FOV 100 deg, slope-follow/ground-clearance rig (see ScaleAudit), car visual scale **0.2625** (0.375 reduced 30%, small-world pass matching the 0.36x drawn road width; AE86 ~3.39 m / Civic FK8 ~4.56 m at 1:1 after scale). The camera follows the smaller car so it stays readable while the delayed chase follow keeps orbiting/following it; CameraVerify gates the offsets against code and saved scenes. Roadside props are 0.20x (`FullMapMapStyle.PropScale`), buildings untouched. Road centreline/length remains Google-Maps accurate (median 0.00 m vs OSM); only the drawn width is scaled.
- **Main menu lobby (2026-12-16)**: reference-inspired full-bleed game lobby
  over a tropical 3D diorama (checker-tile plaza, palm trees, flower-bed
  border, stylised rocks, hazy hills, cloud sky). Edge-anchored cards: driver
  profile/level, event banners, fleet/credits, garage/free-drive/help/settings
  navigation, live current-ride/route/event cards, circular quick buttons,
  road feed, mode toggle, best-lap strip and a large START button. The garage
  shares the same diorama. Menu showcase camera is now a closer, lower front
  three-quarter: `orbitRadius 5.6 m`, `orbitHeight 1.45 m`, look height 0.58 m,
  vertical FOV 46°; the car is yawed **-32°** so its nose points screen-right
  toward the camera side (matching the image-2 sketch). `CameraVerify` gates
  the menu framing and all three scenes carry the serialized values.
## FullMap dressing + recovery (2026-12-15)

- FullMap now consumes the downloaded object packs via the per-tile theme
  config (`Assets/KareraSpec/Resources/Data/fullmap_tiles.json`) and a new
  `TrackBuilder.FullMapDressing` partial: HousesPack atlas houses replace a
  budgeted subset of hull prisms, BuildingFactory / gas_station landmarks,
  TreesPack gradient trees, mango/banana cutout (URP Lit alpha-cutout), GrassPack
  tufts (Karera/Lite wind via vertex alpha), Nature Pack understory, Props
  yard trees/rocks, imported cars/signs/lamp heads, and sparse roadwork
  clusters.
- Recovery: `RespawnPlayer` uses `TrackBuilder.TryNearestRoadPoint` on the
  FullMap (race and free drive); the nearest-road search is ring-by-ring,
  nudged toward the triangle centroid, then oriented along the best road
  edge. `UpdateRaceProgress` samples every 0.25 s. Races start the off-road
  warn/timer past 20 m and return after 1.2 s, past 20 m (was 22 m), or when
  far below the road; the flipped-car return is races only. Free Drive has no
  automatic off-road return, so the player can drive anywhere; map-edge/
  fall-through and flipped-car safety returns are separate.
  Workflow notes: `AGENTS.md`, `Docs/AgentsCookbook.md`.

## Railing pack, landscape, easier driving and map accuracy (2026-12-17)

### Railings (attached `railings-fbx.zip` + `railings-texture.zip`)
- Imported all 11 barrier FBX variants (`Barrier_Long/Double/Short` ×
  `Metal/Left/Right`) into `Resources/Models/Railings/` and the three
  textures (`grey.png`, `Barrier_Yellow_Left/Right.png`) into
  `Resources/Textures/`; `RailingBarrierFactory` bakes the FBX root 100×
  scale to metre scale (0.48–0.95 m long, 0.46–0.58 m tall, 664–1,304 tris),
  binds grey metal / alpha-tested yellow chevron materials by slot name.
- FullMap placement is now strictly hazard-driven: each road-edge chain is
  scanned every 2.4 m and gets a barrier only on a genuine high edge
  (terrain drop ≥3.2 m at 4 m, ≥4.0 m at 8 m, ≥6.2 m at 14 m or ≥10.5 m at
  24 m), the outside of a sharp bend (heading change ≥26° with ≥2.2 m drop),
  or a water/levee drop (≥1.6 m within 12 m). Short gaps close up to ~7 m,
  stubs under ~12 m are dropped. Result: **1,465 spans, 20,057 barrier
  segments, 48.1 km** of railing (3.4 % of the 1,418 km road network);
  double-height / yellow warning variants are used at high drops, wet edges
  and span ends.
- Near LOD0 barriers are merged into the cell's textured `FmTex_*` batch
  (single GO per cell, shadows on), LOD1 keeps simplified procedural beams,
  a dark concrete footing fills embankment gaps, and every LOD0 railing run
  also emits a `FmRailCol_*` MeshCollider with `GuardRail` slide physics so
  a car that reaches a dangerous edge is caught instead of falling through.
  `OBJGROUND railPost` grounding gate passes.

### Landscape beyond the roads
- `FmTerrainColor` (shared with the distant horizon collar) now paints
  lowland meadow/pasture/rice-field parcels, dry-field patches, darker
  broadleaf forest-floor patches, highland tints and rock bands from
  multi-scale noise instead of a flat green ramp.
- Dressing density raised across all 24 tiles: Nature Pack trees 34→52/cell
  at LOD0 (24 at LOD1, 15 at LOD2), understory 34→58, TreesPack gradient
  trees 6→9, flower bushes 5→8, GrassPack tufts 70→105, plus more
  mangos/banana/rocks/palms within per-cell vertex/triangle guards.
- Ground-cover overlays (water/parks/trails) are emitted before the road and
  skirt so areas under carriageways can no longer overdraw asphalt at
  near-level junctions.
- Fixed `FmEmitModel` per-vertex colouring (a short colour list had aborted
  `Mesh.SetColors` on every prop-bearing cell, 1,536 error logs in the old
  full sweep); the final 24-tile sweep has **0** such errors and all roadside
  props upload complete colours.

### Easier driving
- `VehicleController`: tyre grip multiplier 1.20→1.32, side-grip scale
  1.0→1.08 (drift profile 1.0), brakes ×1.16, low-speed lock +2°, high-speed
  lock 5.5°, speed lock falloff 0.14→0.115, steering response/return rates
  ×1.30; TCS triggers earlier (0.18→0.12) and cuts harder; ABS triggers
  earlier (−0.22→−0.16) and releases more; ESC yaw damping 2.6–3.8→3.2–4.6,
  torque cap 2.64→3.10; rear-grip hold loss 0.22–0.34→0.14–0.24, drift
  scale 0.75–1.15→0.72–1.05, wheelspin loss 0.14–0.26→0.10–0.22.
- `VehicleSurface`: wet/gravel/dirt/grass/mud grip raised (e.g. grass
  0.52→0.66, mud 0.40→0.54) and rolling drag reduced; going slightly wide is
  recoverable. `CarTuningVerify` mirrors the new rear-grip formulas and
  passes 3/3. The new `FmRailCol_*` walls catch cars at high edges.

### Map accuracy check against Google Maps / OSM (2026-12-17)
- Added `Tools/verify_fullmap_osm.js`. It pulls every highway in the
  FullMap real-world rectangle (lon 121.41811–121.61350, lat
  16.45420–16.71019) from Overpass and measures each OSM geometry point to
  the nearest road-top triangle in `fullmap.bytes`.
  Fresh extract: **5,610 highway ways, 476 named roads, 50,295 public-highway
  sample points** → median **0.00 m**, p99 **0.20 m**, **99.8 % within 5 m**,
  **99.9 % within 10 m**; 24 public points >25 m (0.05 %, remote/clipped OSM
  stubs; one remote residential way lies beyond the 150 m triangle search
  grid and is reported as a 999 m sentinel). Per class
  ≤10 m: residential 99.8 %, unclassified/tertiary 99.9 %, secondary /
  primary / trunk / links 100 %.
- Google Maps spot checks via the browser at the route waypoints confirm the
  real-world placement: start 16.4860,121.5290 = Del Pilar/Cabarroguis;
  16.5332,121.5034 = Diffun/Ricarte Sur/San Marcos; 16.6871,121.4915 =
  Cordon (Maharlika Hwy/Cordon-Diffun–Ma. Aurora Rd); end 16.7029,121.5224
  = Santiago/Ambalatungan (Santiago Bypass/AH26). The FullMap road network
  and place layout match Google Maps; Google has no public survey API, so
  the metric comparison uses the same public OSM network Google Maps
  displays.
- Known residual: a small local terrain/skirt poke remains at one near-level
  junction just ahead of the southern start grid (converter grade/bench
  source residual; road centreline alignment is unaffected).

## Minimap road classes, interactive landscape map, city-builder kit (2026-12-17)

### Colour-coded road classes (HUD minimap + full map)
- `FullMapMapStyle` classifies each road triangle's width (runtime triangles
  are `SmoothFmRoadMesh` 1→4 subdivided, so shortest edge × 2 recovers the
  converter width) into four classes, used consistently by the local HUD
  minimap, the full-map overview, the tile overview and the legend:
  - **4-lane main road** (≥9.0 m, trunk/highways): amber `#FFB440`, widest.
  - **2-lane + bike lane** (6.0–9.0 m, primary/secondary/tertiary): teal `#40D4BE`.
  - **2-lane road** (4.5–6.0 m, residential/unclassified/local): sky blue `#7CB4FF`.
  - **1-lane road** (<4.5 m, service/access): warm sand `#B4AC9A`.
- Overview road masks are dilated per class (7/5/3/3 px at 1536²) so major
  roads read heavier than local lanes; route spine is hot pink `#FF4E7C`
  with dark casing and white start/finish discs; faint 4×6 tile grid and
  A1..F4 labels help map the teleport grid; parks, water, trails, buildings
  tuned to a dark slate baseline.
- `node Tools/verify_fullmap_road_classes.js` audits all 24 quadrants from
  `fullmap_road_widths.json` + `fullmap.bytes`: 24/24 quadrants have road
  triangles (min F4 810), 83,420 runtime-classified triangles
  (4-lane 1,178 · 2+bike 19,361 · 2-lane 58,199 · 1-lane 4,682; 96 odd
  junction/fan triangles flagged informational, 0 invalid), **PASS**.
  The full 24-tile sweep confirms the city-kit plazas cover all quadrants
  (`TILEAUDIT CITYKIT cells=386 quadrants=24/24`).

### Interactive landscape full map (`M`)
- The `M` overlay is now a **1220×760 landscape viewport** (clipped with
  `RectMask2D`) showing the overview cropped to the exact 20.8 × 28.2 km
  world rectangle (no empty side bands). Default zoom is **2.31×** (fills
  the width, centered on the player) so the map opens zoomed in and can be
  panned through the world; zoom out to 1.00× (FIT) shows the whole map.
- Controls: drag to pan (both axes, clamped to map edges), mouse wheel to
  zoom around the cursor (1.0×–4.5×), on-screen `− / + / FIT / CAR` buttons,
  live zoom pill and hint bar. Tile teleport grid remains on the right; a
  tile click teleports, snaps the car/camera and focuses the map on the car.
- `FullMapPanZoom` forwards pointer drag/scroll to the UI; panned labels and
  player/bot markers stay attached to map coordinates. Measured 60 FPS in
  player with the overview built in ~275 ms (once, cached).

### Modular city-builder kit (all 24 quadrants)
- Imported three pavement pieces extracted from the attached
  `modular-kit-city-builder-starter-kit` FBX (two 5.7 m square paving slabs
  and one 8 x 17 m plaza patch; 2/2/6 tris) plus the kit atlas (4096 downscaled
  to 1024 JPEG, `citykit_pavement.jpg`) into `Resources/Models/CityKit/` via
  `CityKitFactory`. The kit is a modular road/pavement/arch-bridge showcase;
  its road-surface tiles are now applied to every road of every quadrant while
  the real OSM road geometry, collision and OSM accuracy stay untouched.
- **Procedural road skin on all roads (all quadrants, LOD0)**:
  `FmEmitCityKitRoads` (`TrackBuilder.FullMapDressing.cs`) emits the runtime
  road mesh into the cell `FmTex_*` batch using `Karera/RoadSkin`
  (`CityKitFactory.RoadMat()`). The old city-kit atlas road panels (lines only
  ~2 px wide in the 1024² atlas, stretched at 0.36x road width, wobbly from
  per-triangle lateral flips) are retired. `Tools/convert_fullmap.js` now bakes
  ribbon attributes into `Resources/Data/fullmap_roadskin.bytes` (KRS1, 19
  B/tri, 193,430 tris): road kind (0 Lane1 plain, 1 TwoLane white edges +
  dashed centre, 2 TwoLaneBike yellow centre + white edges, 3 FourLane yellow
  centre + dashed lane dividers + white edges), lateral `lf` 0..1 across the
  drawn carriageway, drawn width in metres, and cumulative centreline arc
  length `lon` — from the original converter ribbon stations, so coordinates
  stay continuous along every road (no mirror flips on the quad diagonal).
  Road geometry is **spline-densified**: the old TerraPrinter station chords
  (median 16–35 m) rendered bends as angular polylines, so step 6 rebuilds
  each parsed ribbon from a centripetal Catmull-Rom curve through the
  elevation-solved stations, adaptively splitting curved spans into short
  cross-sections (sag > 0.10 m or bend > 7°; 34,027 of 41,563 spans split,
  96,438 out-segments) while keeping every original station exact (widths,
  seams, junction heights, bridges). Curves now read smooth and follow the
  OSM/Google-Maps alignment (public OSM nodes: median 0.00 m, p95 0.00,
  p99 0.71 m, 99.8% within 5 m of the road surface).
  `TrackBuilder` loads the sidecar (`LoadFmRoadSkin`), Loop subdivision
  interpolates `FmMesh.skinLf/skinLon/skinWidth`, and `FmEmitCityKitRoads`
  writes UV=(lf, lon) and vertex colour (width/8, kind) instead of atlas UVs.
  The shader samples `cement_road` in world XZ (seamless concrete/asphalt
  grain) and draws thin anti-aliased `fwidth` lane lines in road space
  (edges half-width 0.024 m inset 0.12 m, yellow centre 0.028, dashed white
  centre 0.024, dividers 0.022; dashed 2.6 m / 3.4 m period, lines placed by
  real metres from the encoded width). A geometric fallback in
  `BuildFmRoadSkinSource` still works if the sidecar is missing or out of
  sync. The old full-map route-spine cream dash mesh (`BuildFullMapRoadLines`)
  is removed: its dashes sat on the 47 km route profile rather than the road
  surface, showing as floating white/cream broken lines; the shader now owns
  every lane marking. Each runtime road triangle is lifted/subdivided with the
  same rules as `AddFmOverlay`/`EmitRoad` and sits a constant +0.045 m above
  the drawn road so cell road never pokes through and the checkered start
  strips (+0.20 m) remain on top. The lift must be constant (a former
  per-triangle 0–10.5 mm hash offset opened camera-facing slivers along shared
  triangle edges, which read as dark seams down the yellow centre line);
  `FmRefY` always uses the owning cell's conformed grid so shared cell-border
  vertices get the same lift on both sides, and at LOD0 returns the conformed
  grid directly (no raw-DEM floor lifting roads above the drawn terrain;
  VerifyAll route gap min -0.28 m, roadAboveTerrain p95 0.20 m). The skin
  rides in the existing `FmTex_*` merged mesh (one extra submesh / draw call on
  road cells); no new GameObjects or colliders. Drape layers
  (water/parks/trails) are subdivided to ≤1.4 m edges near roads; road-top
  triangles from the cell + 3×3 neighbour cells are merged and each leaf
  overlapping one that sits above the converter road-top elevation is tucked
  whole to `min(gridY-0.40, rawRoadY-0.30)` (32 m bucket-grid accelerated), so
  river/lake/trail planes no longer paint over roads at teleport points (E2
  trail, D1 lakeside road) at any LOD while bridges high above the drape stay
  untouched. The road shader is listed in
  `ProjectSettings/GraphicsSettings.asset` `m_AlwaysIncludedShaders`.
- `FullMapDressing` also places a deterministic 2x2 cluster (11.4 m square) of
  textured kit pavement slabs in LOD0 cells across all quadrants, weighted by
  `houses` + town/farmland themes; every vertex is conformed to the terrain
  grid (+7 cm) and the candidate is rejected unless the centre and outer
  corners clear roads (>=4.8-8.5 m), water, trails and buildings.
- Coverage / audit: `RoadGroundAudit.RunTiles` logs
  `TILEAUDIT CITYKIT cells=386 quadrants=24/24 | roadCells=1132
  roadQuadrants=24/24 roadOverlayTris=851,057 (kit road skin, all roads)`
  in the final 24/24 PASS run (spline-densified road geometry: 193,430 base
  road tris vs 83,420; `verify_fullmap_road_classes.js` PASS).

## Hills per tile, real-DEM contrast, player scale 1:1 (2026-12-16)

### Hills — more vertical, wider, real-DEM anchored
- `ShapeFullMapTerrain` warps the real 30 m DEM per tile with a monotone
  curve (`hillSteep` slope-contrast around each tile's slope-weighted
  hillside fraction, `hillWide` high-ground widening, `hillRock` cliff rock
  exposure) capped at 8% of tile relief (max |dh| 53.9 m). Peaks/valleys keep
  their exact XZ locations and endpoint heights; world elevation stays
  66.5-822.0 m. A global 30 m road-distance field fades the warp to zero
  within 120 m of any road and fully in beyond 360 m, so road benches,
  skirts, props and audits retain raw-DEM behavior.
- Terrain LOD grids refined from 20/10/8/4 to **24/16/12/8**; steep faces get
  forest-darkening + rock/cliff strata; rugged tiles get denser tree belts
  (slopes up to 40 deg); draped water/parks/trails tuck under cliffs.
- All 24 tiles tuned one-by-one in `fullmap_tiles.json` and checked against
  Google Maps terrain/satellite (flat Cagayan Valley centre-east vs forested
  Cordillera/Caraballo ridges west/south). Per-tile table and audit:
  `Docs/FullMapHillsPerTile.md`; `node Tools/verify_fullmap_hills.js`
  **24/24 PASS**, mean slope 7.88 -> 8.39 deg (+6.5%), >30 deg steep area
  C1 4.8 -> 11.5%, F1 4.1 -> 9.5%, high-ground footprint +20-70% in the
  hill tiles.

### Player size for real-life immersion (web research + 1:1 restore)
- Web references: Toyota AE86 4,205-4,215 x 1,625 x 1,335 mm, wheelbase
  2,400 mm; Honda Civic Type R FK8 4,557 x 1,877 x 1,434 mm, wheelbase
  2,700 mm (Wikipedia); modern adult human height ~1.6-1.8 m makes a real
  car roof (1.24-1.48 m) chest height; open-world racing chase framing sits
  ~2-2.5 m up / 4.5-5.5 m back / hFOV 90-100 (GTA/Forza-class).
- `CarVisualFactory` `CarScale` restored from 0.64 (where a 4.21 m AE86
  rendered ~2.7 m long) to **1.0**; wheel rig, body collider and
  WheelColliders are all real size. Chase camera re-framed to
  `(0, 2.25, -5.4)` m, look height 1.05 m, hFOV 100 (code, saved
  `KareraSpec.unity` and KareraSceneSetup synced; CameraVerify bounds
  updated). The car now covers ~22-26% of screen width between lens and
  rear bumper, reading naturally beside 7 m streetlights, 3.2-9 m buildings
  and real 4.9-12.8 m carriageways. Details: `Docs/ScaleAudit.md`.
  Later small-world pass: roads drawn at 0.72x width (centreline/length
  unchanged, OSM-accurate) and cars at 0.75x with proportional suspension;
  the camera stayed at `(0, 2.9, -7.6)` so the car reads ~7-8% of screen
  width. See `Docs/ScaleAudit.md` "Small-world scale".
