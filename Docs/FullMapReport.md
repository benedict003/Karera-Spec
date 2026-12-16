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
  cached; only the player/bot markers update. `N` toggles mute.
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

- `VerifyAll.RunRelevant` (2026-12-16, FullMap-only; re-run after the lobby
  pass): **30/30 pass**
  (RoadGroundAudit fullmap 2, Horizon 4 incl. the far-collar mesh/material,
  Lighting 6, Minimap 9, Grass 2, CarTuning 3, Camera 4). `MapCheckVerify` and
  the classic quirino/malico RoadGround tests are retired with those tracks and
  log `SKIP`; the shipping tile sweep remains `RoadGroundAudit.RunTiles`
  (**24/24 PASS**, 1,408 cells, 95.2 s final run), and `RunTilesSmoke`
  (A3/C1/F4, 195 cells) passes 3/3 in **29.7 s**.
- Player build succeeds with 0 compile errors (**158.5 MB**).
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
- **Framing / scale**: chase rig `(0, 1.95, -4.1)` m, look height 0.95 m,
  horizontal FOV 100°, car visual scale **0.64**. At the 2.68 m camera-to-rear-
  bumper distance the 1.15 m body spans ~18% of the screen width (was ~38% at
  the old 2.8 m / 0.7× rig), so the road and landscape dominate. `CameraVerify`
  gates the offsets against code and all three scenes.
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
  edge; `UpdateRaceProgress` auto-returns a car >70 m from any road after
  2.5 s (or immediately past 90 m). Workflow notes: `AGENTS.md`,
  `Docs/AgentsCookbook.md`.
