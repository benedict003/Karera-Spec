# Agents Cookbook - FullMap Per-Tile Workflow

This cookbook describes how the FullMap (Quirino terrain world) is dressed
with the object packs and how per-tile agents are supposed to work.

## Architecture (short)
- FullMap is a 650 m cell grid (32 x 44 = 1,408 cells) over
  x in [-10400, 12000], z in [-15234.96, 13000].
- LODs: LOD0 < 400 m (grid 24), LOD1 < 900 m (grid 16), LOD2 < 2800 m
  (grid 12), LOD3 > 2800 m (grid 8) - finer grids keep the real DEM ridges,
  steep faces and hill widths instead of smoothing them into low mounds.
- One merged cell mesh per LOD (`FmCell_{ci}_{cz}_L{lod}`), one shared
  `Karera/Lite` material for vertex-coloured geometry; LOD0-only
  shadow-casting roadside mesh (`FmObj_{ci}_{cz}`), LOD0/1 textured
  batch mesh (`FmTex_{ci}_{cz}`), terrain/road/vegetation overlays merged
  into the cell mesh.
- All deterministic choices are seeded from `d.id` and a per-purpose hash,
  so editing only one tile's JSON block does not change other tiles.

## Tile naming
Tile `AB` (A = row, B = column 1..4) follows the audit's `TileNameAt`:
row letter from z (>= 7800 A, >= 2600 B, >= -2600 C, >= -7800 D,
>= -13000 E, else F); column digit from x (cell((x+10400)/5200) + 1).
All 24 tiles A1..F4 exist.

## Tile theme config
File: `Assets/KareraSpec/Resources/Data/fullmap_tiles.json`.
Each entry: `tile`, `theme`, and knobs:
`houses`, `landmarks`, `trees`, `grass`, `flowers`, `understory`, `palms`,
`rocks`, `oaks`, `roadWorks`, plus the per-tile hill character
`hillSteep` (0..0.7), `hillWide` (0..0.04) and `hillRock` (0..1).
Themes: `highland`, `ridge`, `valley`, `forest`, `town`, `farmland`.

Example:
```json
{ "tile": "A1", "theme": "highland", "houses": 0.22, "landmarks": 0.35,
  "trees": 1.20, "grass": 0.75, "flowers": 0.35, "understory": 0.90,
  "palms": 0.15, "rocks": 0.85, "roadWorks": 0.12,
  "hillSteep": 0.42, "hillWide": 0.020, "hillRock": 0.70 }
```

Current per-tile settings (tile | theme | houses | landmarks | trees | grass |
flowers | understory | palms | rocks | roadWorks | hillSteep | hillWide | hillRock):

| Tile | Theme | Houses | Landmarks | Trees | Grass | Flowers | Understory | Palms | Rocks | RoadWorks | HillSteep | HillWide | HillRock |
|---|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|
| A1 | highland | 0.22 | 0.35 | 1.20 | 0.75 | 0.35 | 0.90 | 0.15 | 0.85 | 0.12 | 0.42 | 0.020 | 0.70 |
| A2 | forest | 0.25 | 0.35 | 1.35 | 0.90 | 0.45 | 1.10 | 0.30 | 0.55 | 0.12 | 0.24 | 0.006 | 0.35 |
| A3 | town | 0.72 | 0.85 | 0.75 | 1.05 | 0.80 | 0.85 | 0.85 | 0.25 | 0.22 | 0.26 | 0.007 | 0.35 |
| A4 | farmland | 0.50 | 0.45 | 0.70 | 1.35 | 0.70 | 0.95 | 0.80 | 0.45 | 0.18 | 0.20 | 0.005 | 0.30 |
| B1 | ridge | 0.18 | 0.30 | 1.05 | 0.70 | 0.30 | 0.80 | 0.15 | 0.90 | 0.10 | 0.46 | 0.022 | 0.90 |
| B2 | forest | 0.25 | 0.35 | 1.30 | 0.90 | 0.45 | 1.10 | 0.30 | 0.60 | 0.12 | 0.44 | 0.018 | 0.70 |
| B3 | valley | 0.45 | 0.55 | 0.95 | 1.10 | 0.65 | 1.05 | 0.70 | 0.40 | 0.16 | 0.32 | 0.010 | 0.45 |
| B4 | farmland | 0.52 | 0.45 | 0.70 | 1.35 | 0.70 | 0.95 | 0.80 | 0.45 | 0.18 | 0.20 | 0.005 | 0.30 |
| C1 | highland | 0.20 | 0.32 | 1.18 | 0.72 | 0.32 | 0.85 | 0.15 | 0.90 | 0.10 | 0.48 | 0.024 | 0.95 |
| C2 | forest | 0.28 | 0.38 | 1.30 | 0.92 | 0.48 | 1.10 | 0.35 | 0.60 | 0.12 | 0.46 | 0.020 | 0.80 |
| C3 | town | 0.75 | 0.90 | 0.72 | 1.05 | 0.85 | 0.85 | 0.88 | 0.25 | 0.24 | 0.30 | 0.010 | 0.45 |
| C4 | farmland | 0.52 | 0.48 | 0.70 | 1.35 | 0.72 | 0.95 | 0.82 | 0.45 | 0.18 | 0.20 | 0.005 | 0.30 |
| D1 | highland | 0.22 | 0.35 | 1.15 | 0.78 | 0.35 | 0.90 | 0.18 | 0.85 | 0.12 | 0.44 | 0.020 | 0.80 |
| D2 | valley | 0.42 | 0.50 | 1.00 | 1.10 | 0.62 | 1.05 | 0.68 | 0.45 | 0.16 | 0.42 | 0.018 | 0.65 |
| D3 | valley | 0.48 | 0.58 | 0.95 | 1.15 | 0.68 | 1.05 | 0.75 | 0.40 | 0.17 | 0.34 | 0.012 | 0.50 |
| D4 | farmland | 0.55 | 0.50 | 0.70 | 1.38 | 0.75 | 0.95 | 0.85 | 0.45 | 0.18 | 0.20 | 0.005 | 0.30 |
| E1 | highland | 0.18 | 0.30 | 1.12 | 0.70 | 0.30 | 0.82 | 0.15 | 0.92 | 0.10 | 0.46 | 0.022 | 0.85 |
| E2 | ridge | 0.20 | 0.32 | 1.08 | 0.75 | 0.32 | 0.85 | 0.18 | 0.88 | 0.11 | 0.46 | 0.022 | 0.85 |
| E3 | forest | 0.32 | 0.42 | 1.25 | 0.95 | 0.50 | 1.10 | 0.42 | 0.55 | 0.13 | 0.42 | 0.018 | 0.65 |
| E4 | valley | 0.48 | 0.55 | 0.95 | 1.15 | 0.68 | 1.05 | 0.78 | 0.40 | 0.17 | 0.40 | 0.016 | 0.60 |
| F1 | highland | 0.16 | 0.28 | 1.05 | 0.65 | 0.28 | 0.78 | 0.12 | 0.95 | 0.08 | 0.46 | 0.022 | 0.85 |
| F2 | ridge | 0.18 | 0.28 | 1.02 | 0.68 | 0.28 | 0.80 | 0.15 | 0.90 | 0.09 | 0.46 | 0.022 | 0.80 |
| F3 | forest | 0.28 | 0.38 | 1.20 | 0.88 | 0.45 | 1.05 | 0.35 | 0.60 | 0.10 | 0.44 | 0.020 | 0.80 |
| F4 | valley | 0.45 | 0.52 | 0.95 | 1.10 | 0.65 | 1.00 | 0.72 | 0.42 | 0.16 | 0.42 | 0.018 | 0.75 |

## Object palette (from Downloads)
- HousesPack: house_1..20 (atlas `house_colormap_1024`).
- Buildings: b3..b49 + gas_station.
- GrassPack: grass_1..8.
- TreesPack: mango01..03, acacia, palm, Bush_average, Flower_bush_red/white,
  Tree_average_*, Tree_small_*, Tree_Spruce_*.
- Nature Pack (Low-poly): pine, cypress, columnar, broadleaf, dead,
  bigdead, bush1/2, plant2, rosette, lowleaf, flower, reeds, grasstuft,
  stone1..3, mushroom1/2, log, root.
- Props: sedan, suv, van, truck, delivery, hatchback-sports (parked cars),
  road-sign-stop/street/warning, light-curved/light-square,
  roadtool-cone(+band), construction-barrier/cone/fence, road-side-barrier,
  tree_default/fat/oak/palm/palmBend/palmTall/simple/tall,
  rock_largeA-C, rock_smallA-C, stylized-rock-01..11.

Emission rules:
- Houses replace a budgeted subset of hull-building prisms (shared
  predicate with `AddFmBuildings`; replaced prisms are skipped there).
- Landmarks (Buildings/gas_station) replace rare large-footprint prisms.
- Imported vehicle models are used for parked cars (kind 6 placements).
- Imported road-sign models are used for warning/delineator-style signs
  (kind 2 placements) with procedural post retained for grounding.
- Imported lamp heads are used for streetlights (kind 0).
- Roadwork clusters (construction cones/barriers/fences, roadtool cones,
  road-side barrier) are emitted as kind 4 placements with negative chain
  ids so no guardrail beam connects.

## Object styling rule — FullMap follows Malico, accurate to Google Maps 3D

The FullMap dressing must follow the Malico map's object palette and
placement philosophy, then anchor every object to its real-world location:

- **Same object palette as Malico:** Low-poly Nature Pack (pine, cypress,
  columnar, broadleaf, dead, bigdead, bush1/2, plant2, rosette, lowleaf,
  flower, reeds, grasstuft, stone1..3, mushroom1/2, log, root) for the
  mountain/forest slopes; TreesPack + Philippine trees (mango, acacia, palm,
  Bush_average, Flower_bush_red/white, Tree_average_*, Tree_small_*,
  Tree_Spruce_*) for settlements; HousesPack atlas houses along village
  segments; Kenney city Props (road-signs, light-curved/light-square,
  construction cones/barriers/fence, road-side-barrier, parked vehicles,
  tree_default/fat/oak/palm/*) for roadside furniture.
- **Google Maps 3D accuracy:** place objects at real-world OSM positions for
  each tile's coordinates so the tile matches satellite imagery — town halls,
  churches, schools, markets, sari-sari stores, jeepney terminals, and tree
  lines where they appear on the ground. Do not scatter objects randomly
  across open terrain; follow the road network and settlement footprints.
- **Per-tile ownership:** each agent edits only its own tile's JSON block in
  `fullmap_tiles.json` (theme + density knobs). Placement is deterministic per
  tile (`d.id` seeded), so editing one tile never changes another.
- **Keep the Intel UHD perf budget:** merged cell meshes, LOD0/LOD1/LOD2
  streaming, single shared `Karera/Lite` vertex-colour material; avoid
  per-object GameObjects on FullMap.

## Hill shaping (per tile, real DEM anchored)
- `ShapeFullMapTerrain` (run once in `LoadFullMapData` before roads/skirts are
  bucketed) warps each tile's real 30 m DEM with a monotone curve:
  `f'(t) = 1 + hillSteep*cos(2*pi*(t-c)) + hillWide*pi*cos(pi*t)`, with `c`
  computed per tile as the slope-weighted elevation fraction (where that
  tile's real hillsides actually are). `hillSteep` steepens the hillsides,
  `hillWide` lifts high ground outward (wider hills), and the curve keeps
  `f(0)=0, f(1)=1` so peaks/valleys keep their XZ location. Deviation from
  the true DEM is capped at 8% of the tile relief (max |dh| 53.9 m on C1;
  world elevation range unchanged 66.5-822.0 m); a 140 m border feather
  blends neighbouring tiles seamlessly. A global 30 m road-distance field
  (BuildFmRoadDistanceField) fades the warp out within 120 m of any road
  (full beyond 360 m), keeping road bench/conform/prop audits unchanged.
- Terrain LOD grids were refined from 20/10/8/4 to **24/16/12/8** so the
  shaped ridges render with their real steepness; steep faces get a
  forest-matched dark green belt plus per-tile `hillRock` exposed rock/cliff
  strata (starts ~20 deg, full cliff above ~40 deg); rugged tiles get
  ~1.0-1.38x tree density (slopes up to 40 deg) and draped parks/water/trails
  tuck under steep cliffs instead of hanging as vertical sheets.
- Audit: `node Tools/verify_fullmap_hills.js` reads `fullmap_tiles.json` +
  `fullmap.bytes` and reproduces the exact curve/border feather for all 24
  quadrants: **24/24 PASS**, mean slope 7.88 -> 8.39 deg (+6.5%), steep
  (>30 deg) area e.g. C1 4.8 -> 11.5%, F1 4.1 -> 9.5%, high-ground footprint
  +20-70% in the hill tiles, world elevation range preserved. Shaping is
  masked to zero within 120 m of any road and fades in to 360 m
  (BuildFmRoadDistanceField) so road benches and audits keep raw-DEM behavior.
- **Terrain cell borders (no LOD cracks / cut cliffs)**: neighbouring cells at
  different LOD grids (24/16/12/8) sampled the DEM at different spacings, so
  a 12-grid cell beside an 8-grid cell disagreed by up to ~14 m along the
  shared edge (read as a vertical cut on mountains). `MatchFmCellBorderHeights`
  (after `ConformFullMapCellsToRoads`, and `MatchFmCellBorderAt` after each
  editor conform) writes one canonical border polyline per cell edge (LOD0
  bench-conformed border heights at 8 divisions per edge = the coarsest grid)
  onto EVERY LOD grid of both cells. DEM heights inside cells are unchanged.
- **Far-terrain collar meets the world edge**: `BuildFullMapFarTerrain` grid
  lines pass exactly through the world bounds plus a 40 m inner ring; the
  collar is sunk 120 m only strictly inside the map (hidden under the cells)
  and on the boundary equals the edge DEM height, then continues the edge
  terrain outward and rolls to the floor beyond 600 m. Before this the collar
  was sunk 120 m everywhere, so every mountain at the map edge looked cut by
  a 120 m cliff with smooth bright-green collar outside.
- **Roadside shoulder height rule**: `AddSkirtEdge` stores the road's own
  edge Y (source road vertex height, NOT lifted to the raw DEM) and uses the
  true edge perpendicular (away from the triangle interior) for the outward
  direction. `AddFmShoulders` / skirt tops lift with `FmRoadLiftY` exactly
  like the road mesh and skin, so the grey shoulder apron is always level
  with the road edge; a raw-DEM lift here put the shoulder above the road on
  hill cuts and a centroid-based direction skewed the apron on curves.
- Per-tile tuning workflow: inspect the tile in Google Maps satellite/terrain
  (valley vs forested Cordillera/Sierra foothills), set `hillSteep`,
  `hillWide`, `hillRock` only in that tile's JSON entry, run
  `node Tools/verify_fullmap_hills.js` and keep the per-tile row PASS. Never
  move road/OSM geometry to chase a hill shape. Full 24-tile table:
  `Docs/FullMapHillsPerTile.md`.
- **Carriageway width scale**: `Tools/convert_fullmap.js` draws every road at
  `ROAD_WIDTH_SCALE` (default 0.36) of its real OSM width. Each cross-section
  pair is scaled symmetrically around its midpoint, so the road CENTRELINE
  and length stay exactly the OSM/TerraPrinter geometry -
  `node Tools/verify_fullmap_osm.js` still reports public median 0.00 m,
  p99 0.22 m, 99.9% <= 10 m (unchanged). The per-component `targetW`
  metadata stays the real OSM width. Tune with
  `ROAD_WIDTH_SCALE=0.8 node Tools/convert_fullmap.js`, then rerun
  `RoadGroundAudit.RunTiles` (ROADGAP/SKIRT/SEAM) and
  `verify_fullmap_osm.js`. Never move the road geometry itself.
  After ANY `fullmap.bytes` regen also run
  `node Tools/snap_fullmap_route.js`: the race route in `tracks.json` is
  baked static data, so its elevations must be re-snapped to the new road
  mesh or `VerifyAll`'s `fullmap.routeOnRoad` gate fails at re-solved
  junctions. The converter also raises terrain under floating road
  vertices (`floating-road terrain raise`) so ROADGAP gt5 spikes cannot
  come back from the coarse 30 m grid.

## City-builder kit (modular road tiles + pavement plazas)
- Source: attached `modular-kit-city-builder-starter-kit.zip` (Blender FBX with
  321 meshes / ~198k tris; road/pavement/arch-bridge showcase; atlas
  `modularkit.png` 4096² downscaled to 1024² `Textures/citykit_pavement.jpg`).
- Extracted pieces in `Resources/Models/CityKit/`: `citykit_plaza_0/1` (5.7 m
  square paving slabs) and `citykit_plaza_2` (8 × 17 m plaza patch), loaded by
  `CityKitFactory`.
- **Procedural road skin on all roads (all 24 quadrants, LOD0)**:
  `FmEmitCityKitRoads` (`TrackBuilder.FullMapDressing.cs`) emits the road
  surface into the cell `FmTex_*` batch using `CityKitFactory.RoadMat()` =
  `Karera/RoadSkin` (`Shaders/KareraRoadSkin.shader`, GUID listed in
  `GraphicsSettings.asset` `m_AlwaysIncludedShaders`). The kit atlas road
  panels are retired (citykit_pavement is still used for plazas). Kinds:
  - `Lane1` (0): plain access strip, no lines
  - `TwoLane` (1): solid white edge lines + dashed white centre
  - `TwoLaneBike` (2): solid yellow centre + solid white edge lines
  - `FourLane` (3): solid yellow centre + dashed white dividers at lf 0.25/0.75
    + solid white edge lines
- **Converter-baked ribbon attributes (KRS1 sidecar) + spline-densified road
  geometry**: `Tools/convert_fullmap.js` writes
  `Resources/Data/fullmap_roadskin.bytes` (magic `KRS1`, ver 1, 24 tiles; per
  tile int32 triCount; per tri 1 kind byte + 3 corners × {uint8 lf*255, uint8
  width/8*255, float32 lon}; 19 B/tri, tri order identical to `fullmap.bytes`
  road layers, 193,430 tris). Stations come from the original ribbon component
  (drawn edge A = lf 0, edge B = lf 1, orientation fixed along the ribbon;
  `lon` = cumulative centreline arc length; `width` = drawn station width;
  bridge quads inherit comp A attributes and match comp B by distance). The
  original TerraPrinter stations are sparse (median chord 16–35 m), so step 6
  rebuilds every parsed ribbon from a centripetal Catmull-Rom curve through
  the elevation-solved stations, adaptively splitting bends (`sag > 0.10 m`
  or `bend > 7°`; sub-quads sized by sag/angle/chord, max 10 pieces) and
  offsetting intermediate cross-sections along the smooth tangent; straight
  chords stay 1 quad. Original stations stay exact (widths, seams, junctions,
  bridges). Skipped tiny comps keep their original triangles (needle slivers
  with an edge < 0.06 m dropped). The terrain stages (conform, carved/floating
  road, road lift) run only on station-control verts (`roadCtrl`); dense
  intermediates follow the lifted control heights (`_roadDenseMap`).
  `TrackBuilder` loads the sidecar in `LoadFmRoadSkin`; `SmoothFmRoadMesh`
  Loop 1→4 interpolates width alongside lf/lon; `BucketLayerTriangles` copies
  them into `FmCellData.roadSkin*` parallel to `roadTop`. If the sidecar is
  missing or the tri count mismatches, `BuildFmRoadSkinSource` generates a
  geometric fallback. `fullmap_roadskin.bytes` was regenerated with
  `fullmap.bytes`; `node Tools/verify_fullmap_road_classes.js` PASS (0 invalid
  widths) and `node Tools/verify_fullmap_osm.js` keeps public median 0.00 m,
  p99 0.71 m, 99.8% ≤5 m.
- **Road profile conditioning (smooth roads, Dec 2026)**: user reported
  "pointy bumps" on some roads. Measured on the shipped `fullmap.bytes`: the
  step-4b crossing/junction relax (`SIGMA 18`, `RAD 60`) forced crossing arms
  to one height even on steep or offset crossings, leaving 757 segments
  >20 % grade, 166 >35 %, max grade 207 % and 400 elevation kinks >15°
  (max 92.6°) on the 41,815-station network; step 3's `MAX_SHIFT` cap
  relaxation kept some steep steps too. New step **4c** in
  `Tools/convert_fullmap.js` (inside the 4b block, after its relax loop, before
  step 5 writes station heights) conditions every chain profile with all
  height solves final:
  1. `smoothChains()` — 2 passes of a Gaussian low-pass along arc length
     (sigma 16 m, radius 48 m, clamped ends so dead-end tips smooth too)
  2. `gradeLimitChains()` — symmetric taut-string limit (both ends free) with
     `cap = max(avgG*1.05, min(0.25, max(0.11, avgG*1.15, q85*1.10)))` per
     chain, so real climbs survive but wall-like bumps are spread along the
     road
  3. `projectEvents(30, 90, n)` — the crossing constraints are re-projected
     with a long window (sigma 30 m) and weighted so the shorter arm absorbs
     most of the correction (through-roads keep their smooth profile)
  Order: 4 rounds of smooth + grade limit + project, then project, light
  smooth (sigma 8 m) and a final grade limit. Log:
  `road profile smooth: chains=4106 segs=41815 steep>20%=229 maxGrade=25%
  kinks>15deg=4 maxKink=26.4deg` (remaining >20 % segments are the 25 % cap of
  genuinely steep mountain chains). Converter is deterministic and takes
  ~8 s: `node Tools/convert_fullmap.js` rewrites `fullmap.bytes` +
  `fullmap_roadskin.bytes` byte-identical on rerun; terrain conform / carve /
  float raise run after 4c and stay at 0 buried / 0 floating vertices.
  Trade-off: residual crossing mismatch after conditioning is mean 0.07 m,
  >1 m on 34 of 20,523 events (>2 m on 8) — short side stubs beside steep
  through-roads — accepted so through-roads stay smooth. Runtime
  `FmRoadLiftY` (pointwise grid lift) is unchanged; it only lifts road to
  the bench-conformed grid.
- **Street lights: Downloads street+light pack (Dec 2026)**: user asked to
  put the street light from Downloads into the game. Source: `street+light.fbx`
  + `STREET+LIGHT+TEXTURE.rar` (archived under `Models/sources/street-light/`).
  Analyzed: Blender Z-up FBX, 2 complete ~10.8 m street lights side by side
  (x 1.8..6.1 and x 9.5..13.6) plus a 62 m ground plane, camera and 3 lights;
  pole, fuse box, arm and lamp head as separate meshes; 3 texture JPGs
  (`TexturesCom_MetalBare0174_1_S.jpg` for the galvanised metal,
  `TexturesCom_FuseBox0051_S.jpg` / `_0062_S.jpg` for the fuse box and lamp
  head); the FBX points at the author's `C:\Users\dell\Downloads\` paths.
  New `Tools/import_prop_streetlight.py` keeps lamp A, drops lamp B, plane,
  camera and lights, joins the 5 meshes (2,796 tris), puts the pole base on
  the origin (ground 0), turns the arm to Unity +X, scales to 10.8 m and
  exports `Resources/Models/Props/street-light.fbx` (replaces the old raw
  copy of the same source FBX that sat there byte-for-byte; the classic
  `TrackBuilder.SpawnStreetLight` loader still works because the model is
  still Y-up with its base on the origin); the 3 JPGs are copied
  to `Resources/Textures/StreetLight/streetlight_metal_bare.jpg`,
  `streetlight_fusebox_051.jpg`, `streetlight_fusebox_062.jpg`. New
  `StreetLightFactory` bakes the prefab to root-local space, binds the 3
  textures by material name and returns a `PineVariant` (10.8 m tall, arm
  +X reach 4.07 m). FullMap: `AddFmDressing` step 4c emits one textured lamp
  per kind-0 anchor into `FmTex_*` at LOD0 (scaled to 7.6 m, yaw = anchor
  yaw - 90 deg so the arm reaches over the road, same surface height as the
  procedural prop); `AddFmRoadsideProps` case 0 returns after the ground
  blob disc at LOD0 when `StreetLightFactory.Ensure()` is true, so the
  procedural pole + Kenney lamp head are not doubled. LOD1 keeps the
  procedural pole/head, LOD2 the far crossed card. Log:
  `TrackBuilder: street lights textured cell ci,cz count=N h=7.6m tris=2796`.
- **Railings: connected pieces (Dec 2026)**: user asked railings to connect
  more fluidly. Before, each 2.4 m anchor placed a horizontal barrier centred
  on the station along the tangent (no pitch) -> vertical steps between pieces
  on slopes and inside/outside gaps on bends. Now in `BuildFmRoadAnchors`
  (FullMapProps) each rail anchor stores its piece base line
  (`FmAnchor.railP0*/railP1*`: outward-offset road-edge points at both
  stations with raw edge Y) and is placed at the piece midpoint;
  `FullMapDressing` step 4 lifts both ends with `FmRoadLiftY`, orients the FBX
  along the chord, pitches it with the grade (`Quaternion.Euler(0, yaw,
  pitch)`) and scales X to the chord x1.03 — neighbouring pieces share the
  exact joint point, so runs are continuous on bends and slopes. A rejected
  station (junction/building clearance) now leaves a clean piece-sized opening
  instead of a hole inside a run.
- **Asphalt roads (Dec 2026)**: user reported the Gundaway→Diffun→Cordon
  corridor and the Mangandingay→Santiago City road as asphalt. `Tools/extract_fullmap_asphalt.js`
  writes `Resources/Data/fullmap_asphalt.json` (98 world-metre polylines,
  141 km, from `os.tmpdir()/karera_fullmap_osm.json` + `tracks.json` fullmap
  route): race route polyline, every OSM way tagged `surface=asphalt`, named
  roads (Gundaway-Burgos Road, Santo Domingo Street, B. Aquino Boulevard,
  Cordon-Aurora Boundary Road, Cordon-Diffun-Maddela-Aurora Road,
  Cordon-Raniag Road, Saguday - Santiago City Road, Magsaysay Street) and
  connector way ids (48115045, 297468112, 346925850/346925812, 359309330/359309332,
  838024852, 968293832, 245252412, 1175782703, Magsaysay ways).
  `TrackBuilder` loads it in `LoadFmAsphaltRoads` (spatial grid 100 m) and
  `FmEmitCityKitRoads` sets vertex colour **blue = 255 for asphalt, 0 for
  concrete** on road triangles whose centroid is within 8 m of a line
  (spatial-grid lookup, no per-frame cost). `Karera/RoadSkin` samples
  `asphalt_road.jpg` (256² crop of the user's asphalt photo `1f89c7e3…png`
  left of the yellow line; `_AsphaltTileM` 3.6 m, `_AsphaltColor`
  0.86/0.87/0.90, subtle VNoise tone patches) when blue > 0.5 and skips the
  concrete slab joints/cracks; white/yellow lane lines stay. Concrete roadside
  aprons stay concrete (blue 0). Logs: `asphalt road corridors loaded
  (lines=N segs=N)`, `asphalt road skin in cell ci,cz`. `RoadMat()` sets the
  `_Asphalt*` material properties; `Textures/asphalt_road` is in
  `StreamingAssets/fullmap_editor_textures.txt`. **Trap**: the blue channel
  was free before this (always 255), so the apron colour had to change to
  blue 0 or every apron would draw as asphalt. **Verification trap**: do not
  classify by OSM `surface=asphalt` alone — most corridor ways are untagged
  (or tagged concrete), the named corridor list + race route is the source.
- **Shader line drawing**: `FmEmitCityKitRoads` writes UV = (lf, lon metres)
  and vertex colour r = width/16*255, g = kind*64+32, b = 255. **Concrete slab
  surface (Dec 2026)**: `Karera/RoadSkin` now samples `concrete_road.jpg`
  (the user-supplied grey brushed-concrete slab image, 740×493, copied from
  the chat attachment `d38f5b8f…png`; the stock photo with the shutterstock
  watermark and the street photo were NOT used) in world XZ with square
  pixels: `wuv = (x, z * _TexAspect) / _TileM`, `_TileM` = 4.6 m, `_TexAspect`
  = width/height (1.5) → one tile = 4.6 × 3.07 m; `_Color` = (0.93,0.94,0.96).
  The old `cement_road.jpg` (brown brushed concrete, read as dark brown dirt)
  stays in Resources only as the fallback. On carriageways (kind >= 1) the
  shader adds: transverse contraction joints every 4.6 m (`lon`), a
  longitudinal centre joint (kinds 1-3, plus lane joints at lf 0.25/0.75 on
  kind 3) (`lat`), per-slab tone 0.93..1.05 (hash of `slabId`), a dirt strip
  beside joints, and hairline cracks from value-noise contours in road space
  (longitudinal crack on ~half the slabs, transverse crack on ~20 %). kind 0
  (Lane1 strips + the apron) = plain concrete, no joints/cracks. **Joint
  anti-aliasing trap**: a fixed-width `smoothstep` on a 6-14 cm joint broke it
  into dashes with distance (under one pixel, sampled sparsely); use
  coverage-based edges `1 - smoothstep(h - fwidth(t), h + fwidth(t), t)`
  (h = 0.028 m transverse / 0.024 m longitudinal, darkening 0.74). Cracks use
  `fwidth(n)`-relative bands and fade with `saturate(1 - fwidth(n) * 2.5)` so
  they do not shimmer far away. **Textured roadside apron**:
  `FmEmitConcreteAprons` (called right after `FmEmitCityKitRoads`, same
  `RoadMat` slot) emits the flat 2.6 m shoulder apron from `d.roadShoulder`
  (2 tris per 18-float entry) at `FmRoadLiftY + 0.045`, UV (0,0), colour
  (0, 32, 0) = kind 0 concrete (blue 0 = concrete surface), up-facing winding enforced. It hides the
  vertex-coloured Karera/Lite apron underneath (kept for LOD1+). Log:
  `TrackBuilder: concrete aprons in cell ci,cz (tris=N)`. Lane lines are
  still painted thin in metres from the encoded width using `smoothstep` +
  `fwidth`
  anti-aliasing (edges half-width 0.024 m inset 0.12 m, yellow centre 0.028,
  dashed white centre 0.024, four-lane dividers 0.022; dash 2.6 m / 3.4 m
  period). Skin vertices ride on `FmRoadLiftY` + a **constant 0.045 m** above
  the drawn road (constant is essential: a former per-triangle 0–10.5 mm hash
  offset opened camera-facing slivers at shared triangle edges on low-angle
  views, showing the dark cell road layer as seams along the carriageway
  centre). `FmRefY` always samples the owning cell's conformed grid
  (`FmOwnGridY`) so road/skin/shoulder vertices shared across a cell border
  evaluate the same reference height on both sides (no cell-boundary step);
  at LOD0 it returns the bench-conformed grid directly (no raw-DEM floor that
  floated roads above the drawn terrain; LOD1+ keeps the lift cap clamp).
  Collision, `roadTop` and checkered start strips are untouched; all 24
  quadrants get the skin. The old cream floating route-spine dashes
  (`FullMapRoadLines` mesh) are removed — the shader draws every lane marking.
  Drape layers (parks/trails; water was a drape layer and is now a separate transparent river mesh, see "Rivers and wading") are subdivided to ≤1.4 m edges near roads;
  road-top triangles from the cell and its 3×3 neighbour cells are merged, and
  each leaf triangle overlapping one that would sit above the converter road
  elevation (`rawRoadY`, LOD-independent) is tucked whole to
  `min(gridY-0.40, rawRoadY-0.30)` (32 m bucket grid keeps the 2D tests
  local), so river/lake/trail polygons never cover a road at any LOD while
  bridges well above the drape stay untouched. Bench-conform sample thinning
  uses 4 m buckets (was 10 m) so steep curves and overpasses keep both arms'
  samples.
- **Plazas**: a deterministic 2×2 cluster of kit slabs is placed in LOD0 cells
  across all quadrants, weighted by `houses` + town/farmland themes, terrain-
  conformed and rejected unless clear of roads/water/trails/buildings.
- Perf: everything merges into the existing `FmTex_*` cell mesh (one extra
  submesh/draw call on road cells, shared atlas); LOD1+ keeps the cheap
  vertex-coloured roads. `RoadGroundAudit.RunTiles` logs
  `TILEAUDIT CITYKIT cells=... quadrants=.../24 | roadCells=... roadQuadrants=.../24 roadOverlayTris=...`.

## Urban city buildings (all 24 quadrants) + road-edge shoulders
- Urban classification is data-driven from OSM hull count per cell (>=
  5 hulls = 853 cells / 47,991 hulls), not theme/houses knobs: the densest
  tiles are forest/valley/ridge themes (C2 6,658 hulls, B2 4,915).
- **Complete zip-model replacement**: every urban hull is a real model from
  the attached zip/rar kits - generated facade boxes are gone (`FmEmitUrbanHull`
  and the old city_facade/city_roof textures were removed). `CityBuildingFactory`
  loads:
  - `CityBuildings` (15 `Buildings.obj` models, one shared 2048²
    `city_buildings_atlas.jpg`, 1k–5.5k tris) used mainly for larger/taller
    urban hulls;
  - `CityLowRise` (33 complete buildings extracted from `city buildings 2.rar`
    -> ciudadortogonal.26.blend: 1-storey houses/shops/OXXO stores,
    shophouses, 2–5-storey apartments, white/blue tech towers, red-roof
    blocks; **22–303 tris each, total 6,922 tris**, all sharing one 2048²
    `city_lowrise_atlas.jpg`, metadata fields `category`, `realWorldScale`,
    `realWorldHeight`, `storeysEstimate`). Old per-model lowrise JPGs removed.
  - Both FBX exports store Blender Z-up local mesh coordinates (metadata
    width=X, depth=Y, height=Z); `FromCityPrefab` clones each mesh rotated
    `(x,y,z) -> (x,z,-y)` into a base-centred Y-up mesh (`Size = width, height,
    depth`). All `Resources/Models/**/*.fbx.meta` files were updated to
    `isReadable: 1` (131 metas) because runtime `FmTexAddMesh` reads vertex
    arrays; without this the merged models silently emitted nothing in the
    player build.
  - `FmPlanBuilding` selects a model for every urban hull (>=5 hulls, area>=1):
    `FmPickFittingPrefab`/`FmPrefabScale` score all variants by uniform-scale
    footprint fit (<=1.08× hull area) + real target height (clamped <=16.5 m)
    within per-cell triangle budgets (LOD0 16/24/36/52k and LOD1 5/8/12/18k for
    <20/<40/<80/+80-hull cells); once budget is exhausted `FmPickCheapestPrefab`
    emits the cheapest 22-tri zip model so NO urban hull falls back to a flat
    prism. Result: 51,624 urban models (2,675 high-detail Buildings.obj models)
    in 853 cells, all 24 quadrants, box colliders. LOD2 keeps cheap vertex
    prisms far away.
  - Perf: all 33 CityLowRise models share ONE material slot and CityBuildings
    share one, so each FmTex cell adds only up to 2 building submeshes; the
    per-cell triangle budgets plus the 22-tri fallback keep dense 824-hull
    cells bounded. Live 24-quadrant tour stays 56–60 FPS on Intel UHD.
- **Road-edge shoulders**: `AddSkirtEdge` writes a flat 2.6 m apron
  (`d.roadShoulder`) per boundary edge; `AddFmShoulders` emits subdivided flat
  quads at `FmRoadLiftY` road-edge grade plus an outer vertical earth drop to
  terrain into the LOD0/1 cell mesh (`FmCell_*`, no collider). Urban palette
  (>=5 hull cell) = concrete grey, rural = earth/gravel; segments whose outer
  edge sits >1.8 m above terrain are skipped so cliff edges keep the green
  earth skirt. Shoulder colours are deliberately distinct from exact skirt
  colours (10,18,7)/(12,23,9), so ROADGAP/SKIRT/SEAM audits are unchanged.
  At LOD0 the flat apron is overdrawn by the textured concrete apron
  (`FmEmitConcreteAprons`, `Karera/RoadSkin` kind 0, same concrete as the
  road) so road and roadside read as one continuous concrete surface.
- Audit log: `TILEAUDIT CITYBLD modelCells=... modelQuadrants=.../24
  models=... | bldCells=... bldQuadrants=.../24 bldModels=...` and per tile
  `TILEAUDIT <tile> BLD ... models=...`.
- **Real-life building sizes**: `Assets/KareraSpec/Scripts/Track/FullMapBuildingRules.cs`
  (`HeightFor`) gives true-metre roof heights: OSM `building:levels` →
  `levels*3.05 + 0.55 m` clamped 2.8–18 m (e.g. Capitol Plaza Hotel 5F =
  15.8 m), OSM `height` metres override, otherwise footprint-area model
  (houses 1–2F 3–6 m, shophouses 2–3F, commercial/institutional 2–4F, large
  campus/civic 3–5F). `TrackBuilder.LoadFullMapBuildingTags` matches
  `Resources/Data/fullmap_building_tags.json` entries to nearest hull centroid
  (25 m) and stores levels/height/brand on `FmBuilding`. Prefab scaling
  (`FmPickFittingPrefab`) evaluates all kit variants per hull, normalises
  lowrise by metadata `realWorldScale`, fits footprint to ≤1.08× hull area,
  caps height at real target ×1.08, and picks the best footprint+height match.
  No 20–44 m towers remain; per-tile medians are 3.4–6.2 m, max 15.8 m.
- **Brand-name signage**: `Tools/brand_signs_defs.json` + `Tools/gen_brand_signs.ps1`
  generate `Resources/Textures/BrandSigns/brand_signs.jpg` (2048², 4×16 cells
  of 512×128) and `Resources/Data/brand_signs.json` (rects + `quadrants`
  preferred lists for all 24 tiles). `BrandSignAtlas` loads one shared
  Karera/Lite material (`_Cull 0`, `_FillLight 0.55`). `AddFmDressing` places
  fascia quads on: (a) OSM-matched named/branded hulls (brands like Jollibee,
  BPI, Landbank, Metrobank, PNB, PSBank, Mercury Drug, Petron, Total, Max's,
  Mitsubishi, plus civic places like Quirino Provincial Capitol, Capitol Plaza
  Hotel, Santiago City Hall, Aglipay Municipal Hall, Saint Mark Parish Church),
  and (b) deterministic curated brands from the tile's quadrant list on
  street-facing urban hulls (min 1/2/3 signs for 5+/40+/80+ hull cells). Signs
  sit 0.12 m off the street-facing facade/box side above the ground-floor
  fascia, clamped inside the building height; prefab signs use the actual box
  wall. Diagnostics: `TILEAUDIT <tile> BLD buildings=... signs=... heightMin/Med/Max`,
  `TILEAUDIT BRAND signCells=... signQuadrants=24/24 signs=... osmNamedHulls=...`;
  `node Tools/verify_fullmap_buildings.js --md Docs/FullMapBuildingsPerTile.md`
  checks footprints/tags/brands per quadrant (24/24 PASS).

### Brainstorm — next kit ideas for per-tile agents
- Junction decals: kit63 zebra crosswalk strips and kit07 STOP bars from
  `FmChainPt`/anchors at town junctions (keep below the +0.19 m route dashes
  and start strips).
- Sidewalk / kerb trims: kit10/kit45/kit260 road+kerb showcase pieces as
  footpath strips around the paved plazas in town tiles.
- Arch-bridge landmark: kit181/183/185–187 (≈5.9 m high bridge/truss spans) as
  a rural landmark set-piece on a flat highland/valley tile, off the OSM road
  network and clear of audit foci.
- Optional LOD1 skin for 400–900 m road continuity (watch the Intel UHD draw
  call budget; keep it in `FmTex_*` not new GameObjects).

### Brainstorm — accurate building sizes (Google Maps parity)

Goal: building footprints and heights should read correct against Google Maps
(3D view / Earth), not just internally consistent. Current truth sources:
OSM hulls (footprints, 853 urban cells, 51,624 models) and OSM
`building:levels`/`height` tags (`fullmap_building_tags.json`, 1,293 entries,
196 named/branded hulls); untagged hulls fall back to footprint-fit low-rise
models, everything clamped 2.8–18 m. Where accuracy is weakest: untagged
residential sprawl (most of the map) and heights the tag rules can't know
(churches, gyms, warehouses, tall trees beside roofs fooling the footprint
model pick).

Ranked ideas (cheap + high leverage first):

1. **Per-tile height calibration vs Google Open Buildings (80/20).** Google's
   Open Buildings V3 covers the Philippines (CC-BY 4.0): building polygons +
   `building_height` + presence/confidence. One-off script
   (`Tools/fetch_gob_heights.js`): clip GOB to the 24 source-tile rects, match
   to OSM hulls by centroid within 6 m, compute per-tile median GOB height vs
   drawn median, store a per-tile `heightFactor` in `fullmap_tiles.json`.
   `FullMapBuildingRules` applies the factor to UNTAGGED hulls only (tags stay
   authoritative), clamped 2.8–18 m. Tile skylines then match Google without
   per-building work.
2. **Street-level spot audit (human-in-the-loop, zero data cost).** Per-tile
   agent samples the tallest + 2 median hulls in Google Maps 3D/Street View,
   logs real heights into `fullmap_building_tags.json` as explicit overrides
   (`"heightM"` entries). Extend `TILEAUDIT BLD` to print `overrides=...` and
   flag any drawn height vs override mismatch > 0.5 m. Priority order:
   landmarks/branded (Jollibee, churches, capitol) > town centres > outskirts.
3. **GOB heights bulk (per-building).** Same GOB fetch as (1) but keep every
   matched hull's height (IoU > 0.6 match) in `fullmap_building_tags.json`;
   untagged + unmatched hulls keep the calibrated fallback. Watch: GOB heights
   come from photogrammetry — trees/roofs bias small buildings LOW, so keep
   the 2.8 m floor and sanity-band the ratio vs footprint area.
4. **IfSAR / Phil-LiDAR DSM roof extraction (heaviest, most truthful).**
   NAMRIA/UP-TCAGP open IfSAR DSMs exist for PH: DSM − DTM per hull = real
   roof height, immune to tag absence. Worth it only if (1)–(3) still fail
   per-tile audits; needs a raster pipeline (GDAL) and hull-centroid sampling.
5. **Footprint parity check.** Roads already verify against OSM at median
   0.00 m (`verify_fullmap_osm.js`); buildings should get the same gate:
   sample N hulls/tile, compare drawn footprint edge distance to the OSM hull
   (FmPlanBuilding fits within the hull — assert fit error < 1.5 m) and count
   hulls per urban cell vs GOB presence (catches missing blocks).
6. **Audit gate to freeze it.** New checks in `verify_fullmap_buildings.js`:
   drawn height == tag/override-derived height ±0.5 m for tagged hulls,
   drawn max ≤ 18 m, per-tile `heightFactor` present for 24/24 tiles once (1)
   lands, and `heightMin/Med/Max` logged per tile next to the existing BLD
   line so regressions show up in the per-tile table.

Non-goals: exact per-building truth for all 51k models (Intel UHD budget +
diminishing returns — the chase camera only ever sees a few hundred at once),
and changing the 0.19 m route-dash / fascia-sign stacking rules that depend on
current heights.

## Plants kit + grass.zip foliage (current trees, bushes, roadside grass)
- Current trees, bushes, grass tufts and flowers come from the Shapespark
  low-poly plants kit (`Resources/Models/PlantsKit/kit_tree01_1..kit_tree03_4`,
  `kit_bush_01..05`, `kit_grass_01..03`, `kit_flower_01..04`, `kit_hedge_01`;
  source `Downloads/shapespark-low-poly-plants-kit-double-sided-for-baking.blend`)
  and the grass.zip grass field kit (`Resources/Models/GrassZip/gz_tall_01/02`,
  `gz_needle_01..03`, `gz_sav_01..06`, `gz_plant_01..03`; source
  `Downloads/grass.zip` -> `grass/grass field.blend`, 137 objects, 30 packed
  textures; ground decals, big rosette and particle planes are skipped).
  `OakFactory` is a thin wrapper over `PlantsKitFactory`; `TreePackFactory`
  and `GrassPackFactory` redirect to it (grass = 3 kit + 14 grass.zip = 17
  variants).
- Export rules (temp scripts `export_kit_v2.py` / `export_grasszip.py`): rotate
  mesh data to Y-up `(x,y,z)->(x,z,-y)`, base-centre pivots, dedupe faces, then
  remap leaf-face UVs into a shared 2048 px atlas. `PlantsKitAtlas.png` (as
  shipped, measured): 3 x 3 cells of ~682.67 px (2048/3), 9 sprites, each
  sprite stays inside its cell with empty gutters between cells (x gutters
  648-735 and 1341-1405, y gutters 672-692 and 1353-1391 from the bottom).
  Cell = col + row*3, row 0 = bottom row: row 0 = branch trees (dark branch
  ones brightened in the atlas), row 1 = shrubs (col 2 = bright leafy shrub),
  row 2 = grass-01/02 + flowers. Sampling a whole 1/3 cell is safe.
  (The `export_kit_v2.py` 4x4 / 512 px layout note is stale: kit FBX UVs and
  the shipped PNG are the 3 x 3 layout - e.g. tree01 leaf UVs sit in the
  bottom row, v 0..0.25.) `GrassZipAtlas.png`: 15 photo strips in
  two 960 px rows. Two export traps fixed: (1) capture per-polygon
  `material_index` BEFORE `me.materials.clear()` — clear resets every index to
  0, which paints all leaf cards with `bark.jpg` (trees looked like dark
  slate rocks); clear, append `[bark, atlas]`, then set indices. (2) Clamp
  leaf UVs to 0..1, never wrap (`fract(1.0) = 0` collapses a card edge).
- Verify an export with Blender: re-import the FBX and check
  `matIndexCounts` gives both slot 0 (bark) and slot 1 (atlas) and the atlas
  slot UVs lie inside the tile rects (e.g. tree01 uses u 0..0.50, v 0..0.25).
  Loaded log line: `PlantsKitFactory kit_tree01_1: native 5.06 x 7.39 x 6.17 m`
  (height in Y; old Z-up export read 5.06 x 6.17 x 7.39 and lay flat).
- Materials: `PlantsKitFactory.BarkMat()` (`bark.jpg`), `AtlasLeafMat()`
  (Karera/Foliage, `PlantsKitAtlas`, cutoff 0.35, double-sided, fill 0.62,
  tint 0.92/0.99/0.86) and `GrassZipMat()` (Karera/Foliage,
  `GrassZipAtlas`, cutoff 0.36). Per cell only 2-3 foliage submeshes (leaf
  atlas + bark + grass.zip atlas) in `FmTex_*`. `Karera/Foliage` is loaded
  through `Shader.Find` from `PlantsKitFactory`, so its GUID MUST stay in
  `GraphicsSettings.asset` `m_AlwaysIncludedShaders`.
- Far card (`PlantsKitFactory.Far`, 10 tris): 3 crossed canopy quads on
  cell 5 (col 2, middle row: the bright leafy shrub tile, 2 px inset) +
  2 bark trunk quads. It is used for belt/oak tree budget overflow in the
  near LOD0/LOD1 `FmTex_*` batch and for LOD2 far oaks, so the canopy UV
  must be the real atlas cell. Bug fixed Dec 2026: `TileUv` assumed the
  stale 4x4 / 512 px grid, so tile 8 sampled grass blade tips + a 100 px
  transparent gap + half a shrub - every far card showed a clump of grass
  sprigs floating above the tree crowns (reported as "floating grass in
  this tree" at map cell 17,4, tour t~31 s; the cards were placed
  correctly on the ground, the texture was wrong). Fix = `TileUv` now uses
  the 3 x 3 cells and the canopy uses `FarCanopyCell = 5`.
- Roadside belt (`TrackBuilder.FullMapDressing` section 2c, every road cell):
  density from real land cover = `FullMapForests.WeightAt` 3x3 cell sample +
  slope (`hillSteep`) + elevation + theme; `density = 0.35 + 0.65*cover`,
  urban x0.45, town/farmland x0.80. LOD0 targets per cell: trees 12..36,
  bushes 18..54, grass 100..280; 24% of picks trees, 36% bushes, 60% grass
  hugging the verge 2.2-7.4 m, trees/bushes 3.4-17.4 m. Tree full-mesh
  budget 16k tris, overflow = 10-tri far cards (cap 120); bush variants
  01-04 (skip 555-tri bush_05); grass clump heights normalized (kit
  1.2-1.4 m, grass.zip 0.2-3.7 m native). LOD1 uses 35/30/16% of the
  targets. First logged cell prints cover/density and the placed counts.
- Lush roadside grass + distance falloff (live tiers): LOD0 belt grass
  lives in its own merged meshes, split into sub-cell chunks per cell
  (`FmGrass_{ci}_{cz}_{k}`: 12x12 = 144 chunks for tier 2, 4x4 = 16 for tiers
  1/0; only chunks that get pieces spawn an object; stored in
  `cell.grassChunkGos / grassChunkMeshes`, no colliders) and
  is re-grown while driving when the cell's distance band changes
  (`UpdateFmGrassTiers` in `TrackBuilder.FullMapDressing.cs`).
  Tiers: 2 lush (enter 130 m, keep 105 m; target `Lerp(20000,40000,density)`
  pieces, 640k tri budget), 1 medium (enter 240 m; `Lerp(3500,7000,density)`,
  110k), 0 thin (`Lerp(500,1000,density)`, 18k). The `FmGrass_*` meshes never
  cast shadows (`shadowCastingMode = Off` in `FmBuildGrassChunk`): the fields
  are much denser than the first 650-1150 tuft version and the shadow pass
  stays free. `FmEmitBeltGrass` has its own deterministic lattice/seed per
  chunk (cell id + chunk coords), so a tier rebuild keeps the same kind of cover
  and never moves trees/bushes; `FmGrassChunkShares` gives road-less chunks
  zero share and normalises road-bearing chunks to sum 1, so the cell triangle
  budget is exact. Tier changes are NOT rebuilt in one frame any more: a tier
  change queues an `FmGrassJob` (`FmQueueGrassRebuild`) and `UpdateFmGrassJobs`
  (called from `FullMapTick`) builds ONE chunk per step until
  `FmGrassFrameBudgetMs` (3 ms) is used. Each chunk generates, uploads and
  spawns on its own; the old chunks stay visible until the whole new set is
  ready, then `FmFinishGrassJob` swaps them and destroys the old set.
  `CancelFmGrassJobs` / `DestroyFmGrassChunks` are called from `ClearFmCell`
  and from the `BuildFmCellMesh` cleanup. LOD1 keeps a thin inline copy in `FmTex_*`
  (grass target `Lerp(140,380,density) * Lerp(2.6,0.15,invLerp(70,430,dist))
  * 0.22`, 2k tris budget for LOD1+, max 22 grass.zip/kit tufts).
- **Roadside grass fields (Dec 2026 crowd/lattice pass)**: `FmEmitBeltGrass`
  fills the whole LOD0 roadside band from 2.85 m road clearance out to
  `grassFieldWidth = 24 m * clamp(tile theme grass, 0.6, 1.4)` (highland
  18 m, forest 21.6 m, town 25.2 m, farmland 32.4 m; urban road cells x0.75),
  saved on the cell (`cell.grassFieldWidth`) for tier rebuilds. The band is
  covered by a **jittered lattice** (cell-aligned, full-cell jitter) with
  spacing 0.46 m near / 1.25 m mid / 3.0 m thin, scanned only inside the
  chunk rect expanded by the local road bbox + band width. Every lattice
  point inside `roadGrid.Near(x, z, fieldW)` and `FreeGrass(x, z, 2.85f)`
  becomes ONE piece; candidates are then deterministically shuffled so a
  tight per-chunk budget still covers the whole chunk instead of one corner.
  There are no 8..18-piece blobs any more (the old blobs left bare gaps between
  clumps, reported as patchy grass in the Dec 2026 screenshot). The near
  triangle budget (640k) is split 60 % short **Bermuda** clumps / 40 % taller
  grass.zip + kit cutout tufts (`tallChance = 0.34`); tall tufts use the same
  lattice, so both layers are spread evenly instead of clustered at the road
  edge. Short clumps keep the `0.62..1.05 m` footprint (x1.18 near), low
  `0.80..1.25 * pieceY` height and a slightly lifted tint (208..255, +14 green,
  -8 blue) because the raw blade texture read as dark specks on its own. Tall
  tufts keep `0.40..1.20 m * pieceY` height and x1.15 lateral cards. Road /
  water / trail / building proximity uses the per-job `FmTriGrid` / `FmBldGrid`
  (16 m buckets, `TrackBuilder.FullMap.cs`); the road grid pad is raised to
  `max(4.5, fieldWidth + 1)` because the lattice queries the full band width,
  and the slope gate now samples the conformed `CellY` grid (not raw
  `FmHeightAt`) at the 0.62 threshold. `GrassTris` / `BermudaTris` cache the
  per-variant triangle counts (separate caches: `GrassTris` keys only on list
  length). Logs: `roadside grass cell ci,cz tier=N dist=N grass=N short=S
  tall=T turf=P tris=K` (whole-cell totals at job finish; `tris` excludes the
  2 tris per turf patch) and `grass field cell ci,cz width=W turfPatches=P
  short=S tall=T pieces=N tris=K` (chunk 0,0 only).
- **Bermuda turf (Downloads `bermuda+grass.obj` + `bermuda+grass
  textures.zip`) — short grass clumps + turf ground patches**: the Downloads
  OBJ is one 24.8 x 6.8 m strip of dense short bermuda blades (`Grasses`:
  44,121 blades, 1-3 quads each, 90,759 quads = 181,518 tris, 0.36 m tall =
  1,120 tris/m2; `Tob2` = 6-face ground slab) and the zip holds the ground
  albedo (`d7c9655...jpg`, soil/gravel under turf) + `Bump.jpg`. Both are
  staged in `Models/sources/bermuda-grass/`. The full strip is far too heavy
  for the game, so `Tools/import_bermuda.py` cuts 12 small clump variants
  from the densest 0.40 m cells (`Resources/Models/Bermuda/bermuda_01..12.fbx`,
  Y-up, base-centre, 7-9 blades, 15-16 quads = 30-32 tris each, 0.25-0.67 m
  footprint, 0.15-0.29 m tall). **FBX metas need `isReadable: 1`** (the
  runtime reads vertices; without it the variants load but count 0 tris and
  render empty). `BermudaFactory` (`PackFactories.cs`) loads them onto the
  existing `GrassPackMat` (grass_blade texture, wind) and provides
  `GroundMat()` = Karera/Lite + `Textures/Bermuda/bermuda_ground.jpg`
  (the zip's ground albedo) tinted turf green. `bermuda_ground_bump.jpg` is
  kept in `Resources/Textures/Bermuda/` but NOT wired as a normal map: URP
  strips the `_NORMALMAP` keyword variant of runtime-created Lit materials
  in player builds (see the alpha-clip keep-alive note). In game the short
  clumps are widened to a 0.62-1.05 m footprint (non-uniform scale XZ
  1.35-2.3, Y 0.80-1.25; wider scales turned the blades into giant shards)
  and make up about two thirds of the lattice pieces (60 % of the triangle
  budget), with tall cutout tufts taking the other 40 % of the budget.
- **Turf ground patches** (inside `FmEmitBeltGrass`, before the grass loop):
  opaque 6.4 m quads (`hs = 3.2`) laid over the whole field band from 3.2 m
  to `fieldW`, conformed to the terrain grid through `CellY` +0.045/0.067/
  0.089 m lift (staggered by patch index so overlapping quads never z-fight),
  world-UV tiled (uv = xz * 0.45, 1 tile per 2.2 m), vertex-colour tone
  210..255. Winding is clockwise seen from above: `b0, b0+2, b0+1` /
  `b0, b0+3, b0+2` (the first version was drawn counter-clockwise and was
  back-face culled = invisible). Rejects: centre within 3.2 m / corners
  within 2.7 m of road, water/trails/buildings via block-grid flags, slope
  > ~48 deg. Target `bandArea * 1.25 / 41 m2` where `bandArea = roadTris * 8
  * 2 * (fieldW - 3.2) / 7`; measured whole-cell totals Dec 2026: 163 patches
  in cell 18,5, 55 in cell 11,10. Own RNG stream, so tier rebuilds keep the
  same patches.
- **Performance tuning (Intel UHD, measured in the HUD on tile C3)**: final
  build 60 FPS; near cell 9,610 pieces = 6,581 short + 3,029 tall, 329,974
  tris + 226 turf patches (452 tris); tier-1 neighbours 4,802 pieces /
  165k tris. Turf-overdraw trap: 1.6 m quads at x3 overlap (2,218 patches)
  gave 31 FPS; 5.2 m quads at x1.45 (406) gave 47 FPS; 6.4 m quads at x1.25
  (226) gives 60 FPS. Re-cutting the Bermuda variants from 38-52 tris to
  30-32 tris raised the near cell from 7,239 to 9,610 pieces on the same
  330k budget. Do NOT fix grass density at cell build time: a cell built
  at ~400 m would stay sparse when the player drives up to it.
- **MAX pass measurement (Intel UHD, HUD FPS, cell 12,8 tile E2 ridge)**:
  60 FPS with the near cell at 18,281 pieces (12,331 short + 5,950 tall) =
  640,000 tris (budget 640k); cell 18,5 near = 18,335 pieces / 639,986 tris;
  tile C3 drive test: near cell 19,23 = 18,431 pieces / 639,998 tris, mid
  cell 19,22 = 3,321 pieces / 109,932 tris (110k budget), thin cells = ~510
  pieces / 18,000 tris. Verge grass now visibly crowds the road edge (tall
  yellow-green tufts + short clumps). Near budget was raised from 330k to
  640k and still holds 60 FPS because: grass pixels skip the shadow-map
  fetch, far grass folds down from 121 m and is discarded past 220 m, and
  the far tiers were cut (165k -> 110k mid, 60k -> 18k thin, LOD1 inline
  6k -> 2k). If a denser tile drops below 60, lower the near `triBudget` in
  `FmGrassSpec` first (do not raise far tiers).
- **Grass crowd/lattice measurement (Intel UHD, Dec 2026, current)**: tile E3
  cell 18,5 near = **17,691 pieces (11,697 short + 5,994 tall), 615,252 grass
  tris + 163 turf patches (326 tris)** -> steady `PERF win` 59.2-59.8 FPS
  before the cell was disturbed. Tile E2 cell 11,10 near = **16,748 pieces
  (11,204 short + 5,544 tall), 590,792 grass tris + 55 turf patches** ->
  windows 59.2-60.0 FPS, zero slow frames except one 50 ms frame. Old
  pre-lattice cell 18,5 logged 15,302 pieces, so the same 640k ceiling now
  gives about 16 % more pieces, with tall cards raised to ~34 % of pieces
  (measured 5,994 tall vs ~4.9k before) and spread across the whole band.
  Keep the lattice + 60/40 budget split: spending most of the budget on dark
  low clumps (80/20 test) made tall grass too rare, while the old 8..18-piece
  blobs made the field look patchy. The measured triangle totals stay under
  the 640k budget because the lattice candidate count in these cells runs
  out first (`FmGrassChunkShares` is normalised, so the cap is exact).
- **Avenue trees + ground rule (fix: floating trees near roads)**: every
  road-side tree (belt, avenue, oak, gradient, mango, banana, flowers, grass)
  must stand on the cell's conformed height grid through the local
  `CellY(x,z)` helper (`FmGridHeight(gh, n, (x - x0) * invX, (z - z0) * invZ)`),
  where `fx,fz` run 0..`n` (number of grid cells, 24 at LOD0). NEVER wrap
  those fractions in `Mathf.Clamp01`: that clamps every anchor to `(1,1)` and
  puts the whole cell's avenue trees at the height of one grid node. That
  bug placed the avenue trees of cell 18,4 about 20 m above the road (the
  bright kit trees that floated in the sky above the start road).
  `FmGridHeight` itself clamps to `[0, n - 0.0001]`. An avenue tree
  (anchor kind 5) sits at `CellY(ax, az) - 0.30`. If a tree looks floating,
  log its `baseY` next to `FmHeightAt(ax, az)` first.

## Whole-ground grass (Dec 23 2026) — grass everywhere, detailed only near the player

User request: fill all empty ground with grass, good-looking grass only near
the player, cheap far grass so hills still read as grassy.

### Web research summary (refreshed Dec 2026)
- Ghost of Tsushima (GDC 2021), Horizon, Far Cry, Unreal landscape grass and
  OpenYAMM's `GRASS_LOD.md` all use the same three layers: (1) full-detail
  grass in a small area near the player, (2) fewer, **wider** tufts farther
  out so the ground coverage stays constant while triangle count falls,
  (3) the **ground itself** carries the grass colour/texture where tufts run
  out. Grass density on screen stays constant, not on the ground.
- Unity MDI sample and GPU Gems 2 are about GPU culling / batching. The
  project keeps merged, shadowless, chunked meshes (one draw per chunk).

### What was built (`TrackBuilder.FullMapDressing.cs`)
1. **Near car ring** `UpdateFmCarGrass(car)` (called each `GameManager.Update`
   after `FullMapTick`): up to 900 pieces in a 34 m disc (lattice step
   1.05 m, world-hashed so no shimmer), acceptance 0.40 at the car falling to
   0.06 at the edge. Rebuilds only when the car has moved 6 m, at most every
   0.5 s. Skips roads with `FmGrassDistM` (`FmGrassBladeClear + 0.8 m`),
   corn/paddy fields, and stands on the cell `lod0H` grid.
2. **Whole-cell turf mat** `FmGrassGroundAll`: every land quad of the cell
   terrain grid outside the corridor band gets `BermudaFactory.GroundMat()`
   (opaque, 2 tris per terrain grid cell, same triangle split as the terrain
   mesh, vertex colour = 60 % turf tone + 40 % terrain colour). Skips cliffs
   (`hmx-hmn > diag*0.62`), water, corn/paddy, the corridor band and urban
   cells (>= `FmGrassMatSkipHulls`). Runs at LOD0 (+0.035 lift, under the
   2.5 m corridor mat at 0.055) and LOD1 (+0.055). Cost: 2 tris per grid cell
   (LOD0 512-576 quads typical, LOD1 256).
3. **Open-land tufts**: `FmGrassRho` now has a 0.30 floor past the corridor
   (never zero), so the beyond-clump lattice covers the whole cell instead of
   a ring. Budget split changed from 85/15 to **70 % corridor / 30 % open
   land**; leftover corridor budget still flows to open land. Open tufts are
   taller (0.60-1.40 x pieceY) and 1.5x wider. Every LOD0 cell is queued for
   grass (the `FmGrassCellHasRoad` gate is gone).
4. Far (> 900 m) stays terrain colour only (already green) + the 220 m shader
   pixel cut and far fold.

### Measured (built player, Intel UHD, `-cell 18,5 -perf`)
- Near cell 18,5: 16,060 pieces (2,505 short + 2,384 tall + 11,171 open-land
  clumps = 2,874) = 628,446 tris. Tier 0 neighbour cells: 436-485 pieces /
  17k tris each. Whole-cell mat 416-542 quads per cell.
- FPS: 59.0-60.0 steady in the 5 s windows after the cell loaded (one load
  window at 45-49 FPS while the cell streamed in).

### Traps found during this pass
- **Never use `FmRoadDistAt` for grass placement**: it is a 30 m grid and the
  first car ring built with it put tufts on the asphalt. Use
  `FmGrassDistM(cellData, x, z)` (2.5 m field, `FmGrassBladeClear`).
- The whole-cell mat must copy the terrain triangle split (`i00,i11,i10` /
  `i00,i01,i11`) so it stays parallel to the drawn terrain.
- Player builds live in `Builds/KareraSpec/KareraSpec.exe`: code changes are
  invisible to the user until `KareraSpec.Editor.KareraSceneSetup.BuildWindowsPlayer`
  is re-run in batchmode. Always rebuild before saying a look change is in.

## Far grass dissolve + no-pop travel (Dec 23 2026)

User feedback: near grass is good, but far around the player grass is still
many and looks very low; no spawning/looking wrong while travelling.

### Research (refreshed Dec 23 2026)
- Ghost of Tsushima (GDC 2021): far blades have fewer vertices and near shape
  blends into far; tiles double in size (far grass stands further apart) and
  the near set drops 3 of 4 blades gradually before the switch; past the last
  tile a terrain **texture** carries the field. Horizon: far grass gets
  shorter/calmer (verts pushed toward the ground) so it reads denser per
  pixel. OpenYAMM `GRASS_LOD.md`: keep = (near/d)^2, fixed rank order (no
  flicker), survivors wider, terrain blends to grass colour where tufts thin.
- Dither fade (Epic "Smooth apparition with dithering"; hexaquo grass LOD
  impostors `ALPHA_HASH_SCALE`; UWA 生死狙击2 dither grass fade) replaces hard
  cull or scale pop-in: a screen-space hash threshold dissolves pixels
  gradually and needs no true transparency.
- Chosen for this project: keep merged chunk meshes; fade far grass by dither
  in both shaders, move tier swaps into the faded band, fade the car ring by
  distance from the car, and let the whole-cell turf mat + terrain colour
  carry the far grass look.

### What was built
- `Karera/Foliage` (tall cutout grass cards) previously had **no far code at
  all**: it rendered full size to the horizon. Added `_GrassFarDist`
  (default 0; grass mats set 220 m): tips lower by up to 0.42 x blade height
  from 58 % of D, fragment dither-fades out using interleaved gradient noise
  before the texture fetch. Kit grass now has its own `PlantsKitFactory.
  GrassKitMat()`; trees/bushes keep the shared leaf atlas at 0. `GrassZipMat`
  sets 220 m.
- `Karera/Lite` (`GrassPackMat`, Bermuda clumps, corridor/ring): replaced the
  full flat fold (121 m) + hard `discard` past 220 m with partial fold + the
  same dithered fade 128..220 m.
- Car ring: `_GrassRing` materials (`GrassPackFactory.RingMat`,
  `PlantsKitFactory.GrassZipRingMat`) fade out 22..28 m from the live car
  position. The ring rebuild (every 6 m of travel) only removes tufts that
  were already at >= 28 m (invisible), and new tufts appear 28..34 m away
  invisible, then fade in as the car approaches. Ring tall tufts use
  grass.zip variants (single material, so the override is simple;
  `FmTexAddOak(..., matOverride)`).
- Tier constants (`TrackBuilder.FullMap.cs`): near enter 200 m, near keep
  170 m, mid clear 240 m (was 130/105/170). Cells lose near grass only once
  all their tufts are faded out (> 220 m) and gain it while it is still in
  the fade band, so swaps dither in/out instead of popping.
- Open-land tufts 1.5x -> 1.25x width (stretched cutout cards smeared the
  blade texture at distance). Budgets, 640k cap, turf mat and ring size stay.

### Measured (built player 10:21, same machine)
- `-cell 18,5 -perf`: 60.0 FPS steady in every 5 s window after load (was
  59.0-60.0). Near cell 16,060 pieces / 628,446 tris.
- `-tour 30 -perf` (driving, grass tier swaps running): 58.2-59.8 FPS; 1-2
  slow frames per 5 s window from streaming cell builds (85-113 ms max),
  same as before.

## Fixed grass count — car ring removed, denser near cells (Dec 23 2026)

User feedback: grass still spawns near the player; keep the grass count fixed
with no spawning; keep grass crowded near the player more.

### Cause
- The car ring (`UpdateFmCarGrass`) rebuilt every 6 m of travel and its
  `_GrassRing` dither only hid tufts past 28 m: every rebuild added a new set
  of tufts 28..34 m ahead of the car and they faded in as the car came closer.
  That fade-in is the visible spawning near the player.
- The per-cell grass itself is world-anchored and deterministic; it never
  changes while the car moves inside the cell. Cells only swap tier at
  170..200 m (near enter 200 / keep 170, mid clear 240), where the 220 m far
  fade has already dissolved most of the tufts.

### What was built
- Removed the car ring completely: `UpdateFmCarGrass`, its fields/constants,
  its `GameManager.Update` call, `GrassPackFactory.RingMat`,
  `PlantsKitFactory.GrassZipRingMat`, and the `_GrassRing` fade block in both
  `Karera/Foliage` and `Karera/Lite`. `_KareraGrassCar` stays for the car
  collision push in `Karera/Lite`. `FmTexAddOak(..., matOverride)` stays.
- Grass is now only the permanent per-cell meshes (corridor lattice + open-land
  clumps) and the whole-cell turf mat. No mesh follows the car; the piece
  count only changes at the far tier swaps.
- Crowded near tier (`FmEmitBeltGrass` / `FmGrassSpec`): near piece target
  `Lerp(30000,60000,density)` (was 20-40k), tri budget 760k (was 640k); near
  Bermuda foot x1.32 (was x1.18), near tall card x1.28 (was x1.15); near
  open-land seed acceptance floor 0.5 (was 0.30 rho); near clumps 4..6 tufts
  and 55 % of near open-land tufts are short wide Bermuda clumps so the
  ground reads crowded between the tall tufts. Far tiers unchanged.

### Measured (built player 10:49, Intel UHD, `-cell 18,5 -perf`)
- Near cell 18,5: 21,284 pieces (2,956 short + 2,806 tall + 15,522 open-land
  mixed short/tall, 3,195 clumps) = 752,150 tris (was 16,060 / 628,446).
- FPS after load: 58.8-59.8 steady in every 5 s window (was 59.0-60.0).
  The first window during cell load is 38 FPS, then it settles.
- Neighbour cells unchanged: cell 18,4 / 17,5 tier 0, ~480 pieces / 17k tris.
- Seen in the built window: Free Drive at cell 18,5, near grass along both
  roadsides and on the hillsides, 57 FPS. Driving animation was not viewed;
  the car-ring rebuild that made tufts fade in ahead of the car is gone from
  the code, so no grass mesh is created or moved while driving.

### Research note
- OpenYAMM `GRASS_LOD.md` / Ghost of Tsushima: far grass tiles double in size
  and keep a fixed rank order; near grass density is constant on the ground.
  A toroidal (wrapping) ring mesh can keep a fixed count, but it needs the
  shader to hash and swap tuft variants at the wrap seam, which still pops.
  Permanent per-cell meshes + tier swaps hidden in the far fade band give a
  literally fixed count with no wrap seam, so this pass uses that.

## Grass fill pass — cover layer to 640 m, crowded near fields (Dec 23 2026)

User request: fill up grass and crowd the fields (you cannot see the ground);
near = many and better graphics, far = still many but lowest graphics; check
performance; analyze and verify.

### Analysis (what was wrong before this pass)
- Tier 0 / tier 1 cells had 500-1,000 / 3,500-7,000 pieces, but ALL grass
  cards used `_GrassFarDist` 220 m. Cells past 240 m had their cards faded
  out, so the far pieces were never visible: far hills were only the flat
  whole-cell turf mat (and nothing past 900 m, where AddFmDressing stops).
- Near fields: the 70/30 corridor/open-land split spent most of the 760k
  budget on the 17-24 m roadside strip; plain farmland land mask 0.35 kept
  the open lattice sparse (2.0 m step), so fields looked like flat turf with
  a few tufts.
- A single far fade cannot show far cards and also hide a tier density swap:
  a cell spans 650 m, so a rebuild at rect distance R is visible whenever
  the fade distance is larger than R. Tier 1 -> 0 at 320 m was also a
  visible density change waiting to happen if the fade grew.

### What was built
- **Cover layer** (`FmEmitGrassCover`): fixed low-poly short Bermuda clumps
  (30-32 tris) on a 7 m world lattice over the whole cell, deterministic
  from cell id + lattice node. Emitted in every LOD0 chunk (chunk ownership
  partitions the cell with no gaps), on every tier rebuild, and inline in
  the LOD1 FmTex batch (chunkAxis 1). `GrassPackFactory.CoverMat()` is a
  Karera/Lite copy of the grass material with `_GrassFarDist` 640 m (near
  material stays 220 m). Farmland mask floor 0.55, acceptance 0.72 x mask,
  corn/paddy (mask 0) skipped, road clear 2.85 m, water/trail/building/slope
  tests same as near grass. Clumps 1.15-2.3 m wide, 0.25-0.85 m tall.
- **Tier split**: `FmGrassSpec` now returns the dense near spec only for
  tier 2; tiers 0/1 keep the dummy target so every LOD0 cell still queues,
  but emit cover only. Tier 1/0 rebuilds produce identical cover cards, so
  the 320 m swap is invisible; LOD0<->LOD1 swaps at 400-520 m are identical
  cover cards too, and LOD1->LOD2 (900 m) is past the 640 m fade.
- **Near crowding**: near tri budget 760k -> 1.4M, split 45 % corridor /
  55 % open land (was 70/30); open-land lattice 2.0 -> 1.15 m, rho floor
  0.70, farmland mask floor 0.65; near Bermuda foot x1.32 -> x1.60 (corridor)
  and x1.80 (open land), scale cap 3.2x, tall card x1.28 -> x1.45 (1.45x in
  open land). Target `Lerp(40000,72000,density)`.
- LOD1 inline road-belt grass removed (replaced by the cover layer).

### Verified (built player 11:22, Intel UHD, `-cell 18,5 -perf`)
- Near cell 18,5 tier 2: 39,202 near pieces (3,505 short + 3,350 tall +
  32,347 open-land, 6,608 clumps) = 1,391,450 tris + cover 3,560 pieces /
  112,770 tris = 42,762 pieces / 1,504,220 tris (was 21,284 / 752,150).
- Neighbour cells 18,4 / 19,5 / 17,5 / 18,6 tier 0: 0 near + 3,517-5,023
  cover pieces / 111-159k tris (cover only, fixed).
- LOD1 cover: cells 19,4 2,809 pcs / 88,998 tris, 17,4 2,621 / 83,020,
  19,6 4,457 / 141,194, 17,6 1,730 / 54,804.
- FPS after load: 59.2-59.8 steady in every 5 s window (first load window
  31.3 FPS, was 39-49 during load in earlier passes). No slow frames after
  load in the steady windows.
- Screenshot of the built window at cell 18,5: Free Drive, 60 FPS, dense
  roadside grass both sides, grass clumps across the fields and hillsides.
  Driving was not viewed in this pass; the near layer still swaps only at
  200/240 m inside its 220 m fade and the cover layer is byte-identical
  across rebuilds, so the piece count does not change in view.

### Notes
- `FmTexAddOak(..., matOverride)` puts the cover cards in their own submesh
  with CoverMat; both layers share one chunk mesh (submesh per material).
- Cover determinism caveat: the slope test samples the cell height grid
  (LOD0 24x24 vs LOD1 16x16), so a few cards near the 0.62 slope threshold
  can differ between LOD0 and LOD1; at 400-520 m this is not visible.
- Do not raise `CoverMat` `_GrassFarDist` above ~900 m without also fading
  the LOD1->LOD2 swap, or cover cards will pop at that swap.

## Grass MAX pass — crowded near grass, cheap far pixels, car collisions

User request: more grass, very crowded ground near the player, far grass
with fewer pixels for performance, web research on grass performance, and
grass collisions with the car. Implemented in:
`TrackBuilder.FullMapDressing.cs` (`FmGrassSpec`, `FmEmitBeltGrass`,
`FmTexAddOak`), `TrackBuilder.FullMap.cs` (tier distances), `KareraLite.shader`
(Karera/Lite), `PackFactories.cs` (`GrassPackFactory.Mat`), `GameManager.Update`.

### Web research summary (Unity URP grass performance, refreshed Dec 2026)
- Unity 6.7 manual "Grass and other details" recommends instanced details for
  large grass sets, but instancing only cuts per-object draw overhead. In URP
  Unity's "Choose a method for optimizing draw calls" recommends the SRP
  Batcher (not per-material GPU Instancing) and "Managing GPU usage" names
  overdraw from overlapping opaque/transparent geometry as a main fill-rate
  cost on integrated GPUs.
- Classic GPU Gems 2 ch.1 (virtual botany) batches many billboards into one
  vertex/index buffer per grid cell; Core Techniques ch.20 / modern notes use
  a jittered grid (~Poisson) so density is even without regular rows or blobs.
- Decision for this project: keep the existing merged, shadowless,
  frustum-culled chunk meshes (already one draw per chunk, zero per-blade
  GameObjects) instead of adding a GPU-instancing path, and cut fragment cost
  by spreading cheap low non-cutout clumps + tall cutout cards evenly on a
  jittered lattice, capping tall cards to 40 % of the near tri budget.
- The MAX pass already gives: per-cell distance tiers rebuilt chunk-by-chunk,
  far-tier thinning + shorter blades, shader-side far fold + pixel discard,
  shadow-map skip for grass pixels, and height-weighted vertex alpha so
  wind/fold/car push only bend tips.

### Density tiers (`FmGrassSpec`, near = cell rect within 130 m of player)
| Tier | Pieces target | Tri budget | Lattice step | Blade height |
|---|---:|---:|---:|---:|
| 2 near (LOD0, <=130 m) | Lerp(20000, 40000, density) | 640,000 | 0.46 m | x1.30 |
| 1 mid (LOD0, <=240 m enter) | Lerp(3500, 7000, density) | 110,000 | 1.25 m | x0.95 |
| 0 thin (LOD0, up to 400 m) | Lerp(500, 1000, density) | 18,000 | 3.0 m | x0.62 |

- The lattice step and band membership (`roadGrid.Near(x,z,fieldW)` from
  2.85 m out) replace the old edge-biased random patches. Candidates are
  full-cell jittered, cell-aligned, limited to the local road bbox + band, and
  shuffled before emission. Turf ground patches keep the 6.4 m quad and x1.25
  overlap (opaque, cheap, unchanged).
- Budget split is 60 % short Bermuda clumps / 40 % tall grass.zip+kit cutout
  tufts (`tallChance = 0.34`). A single shared budget made tall cards either
  clustered (blobs) or too rare (80/20 test); the split keeps both layers
  even and bounded.
- `pieceY` scales the height of short Bermuda clumps (`scY`) and tall tufts
  (`targetH`), so far tiers are shorter as well as fewer. `footMul` (1.18
  near) widens the near short-clump footprint (max XZ scale 2.6 near, 2.3
  other tiers) so the near turf reads as a dense mat, not single stalks.
- LOD1 inline grass in `FmTex_*`: target 14 (max 22), tri budget 2,000.
- `FmTexAddOak(..., grassWind: true)` bakes vertex alpha = clamp01(local y /
  `var.Height`) so `windW` is 0 at the root and 1 at the tip. All FullMap
  roadside grass calls (short clumps, tall tufts, inline belt) pass true;
  trees/bushes keep alpha 255 (unchanged).

### Karera/Lite grass shader (wind path only, `_WindStrength > 0.001`)
- New material property `_GrassFarDist` (default 0 = off; `GrassPackMat` sets
  220 m). Vertex: `farT = saturate((camDist - 0.55*D) / (0.45*D))`; tips
  (`windW`) fold down by `farT^2 * windW * 0.85 m` so grass 121-220 m away
  becomes low turf (fewer screen pixels). Fragment: `discard` before the
  texture fetch when camera distance > D, so far grass pixels cost nothing.
- Fragment: grass (`_WindStrength > 0.001`) uses `GetMainLight()` (no
  shadow-map fetch); all other Lite materials still sample shadows.
- Global shader values set every frame in `GameManager.Update`:
  `_KareraGrassCar` = (car x, y, z, push radius 2.4 m; w = 0 when no player
  car) and `_KareraGrassCarFwd` = (forward x, 0, forward z, 0). Vertex: blades
  within a 3.0 m long capsule (t 0 clamp -1.5..1.5 along the car forward) with
  radius 2.4 m fold down (`y -= push * 0.60`) and away from the car axis
  (`xz += dir * push * 0.85`), scaled by `windW` so roots stay planted. This is
  the grass collision with the car body; it is purely visual (no colliders,
  no physics cost). The car on grass still gets the `SurfaceGrass` physics
  (grip x0.55, rolling drag 0.035) from the terrain collider tag.
- `_GrassFarDist` is declared in the `UnityPerMaterial` CBUFFER; the two
  `_KareraGrass*` globals are declared outside it (CPU-set globals). Trap: a
  property added to `Properties` but not declared in the CBUFFER fails
  compile with `undeclared identifier '_GrassFarDist'` (build still says
  Success; check the log for `Shader error`).

### Traps and rules for grass tuning
- Never raise the turf ground-patch overlap above x1.25 (3x overlap dropped
  Intel UHD from 60 to 31 FPS in the earlier pass).
- Double-sided alpha cards are expensive per pixel on Intel UHD: do NOT raise
  the far tier budgets, and keep `shadowCastingMode = Off` on `FmGrass_*` and
  `FmTex_*` LOD0 sources (grass fields never cast shadows).
- A cell's grass is rebuilt as a time-sliced chunk job on tier change (one
  job per cell; one chunk per frame step, `FmGrassFrameBudgetMs` 3 ms); do
  not make the tier boundaries jitter (enter/keep hysteresis pairs in
  `TrackBuilder.FullMap.cs`). Do not replace the jittered lattice with tight
  8..18-piece blobs again: they leave bare gaps between clumps and look
  patchy. Keep the near lattice step at 0.46 m and the 60/40 short/tall split;
  the candidate scan fills the cell budget without exceeding it.
- Per-chunk targets and tri budgets are split by `FmGrassChunkShares`: road-less
  chunks get zero, road-bearing chunks are clamped to [0.25, 5] x equal share
  and normalised to sum 1, so the cell's 640k/110k/18k triangle budget is
  exact and one road-dense chunk still has a bounded build cost. The
  `FmTriGrid` / `FmBldGrid` proximity grids live on the `FmGrassJob` (built
  once per job in `FmQueueGrassRebuild`), never per chunk; the road grid pad
  must cover the full band query (`max(4.5, fieldWidth + 1)`).
  `FmEmitBeltGrass` no longer calls `FmBeginBlockGrid` (its block grid is a
  per-cell-dressing instance grid, and building it for every chunk was a large
  part of the grass generation cost).
- `GrassVerify` (Editor) checks `A.wind_optin` (GrassPackMat wind > 0.03, plain
  Lite material wind = 0) and `B.grass_tint_weights` (FmTex_ grass vertex
  alpha 0..1 and tint luminance range > 0.12); the new `grassWind` baking
  keeps both valid.
- Logs to read: `TrackBuilder: grass field cell ci,cz width=W turfPatches=P
  short=S tall=T pieces=N tris=K` and `TrackBuilder: roadside grass cell
  ci,cz tier=N dist=N grass=N short=S tall=T turf=P tris=K`.

### Grass corridor redesign — plan (Dec 2026, NOT implemented yet)

The dark 6.4 m rectangles beside roads in the Dec 2026 screenshot are the
random turf ground quads in `FmEmitBeltGrass` step 1 (target clamped 64..4000,
axis-aligned, placed by random road-triangle offsets, so sparse cells never
form a mat); the blade band is a binary `roadGrid.Near(x,z,fieldW)` cutoff,
nothing is emitted beyond it, and short Bermuda clumps hide most of the
triangle budget where the camera cannot see them. The proposed replacement is
in **`Docs/GrassCorridorPlan.md`**: a continuous boundary-chain corridor mat
(`_fmChains` persisted from `ChainRoadBoundary`, conformed to `CellY`,
world-tiled turf texture, vertex-colour feather to the terrain palette), plus
a road-distance density curve (verge 1.0 → roadside 0.65 → beyond `Rmax` 0.0,
gated by land cover) on a world-anchored jittered lattice with coarse
beyond-road clump cards, same 640k/110k/18k tri caps and chunk jobs, 3×3
neighbour road merge so corridors do not clip at cell seams. Research sources
and open decisions are in the plan.

## Performance pass — stutter fixes + weak-GPU pipeline (Dec 2026)

User request: "fix the stutter more and improve performance more". Work was
evidence-driven: probes first, then fixes for the measured causes.

### Probes (zero cost without the flags)
- `Assets/KareraSpec/Scripts/Game/KareraPerf.cs`: `KareraPerf.Enabled` (`-perf`),
  `KareraPerf.Add(text)` / `Drain`, `PerfProbe` (5 s windows logged as
  `PERF win t=a-b frames fps avg p50 p95 p99 max over33 over50 over100 gc=g0/g1/g2
  mem=..MB`, plus `PERF slow` for the 3 slowest frames), `TourProbe`.
- `-tour [sec]`: after state Racing and the near queue settled (max 12 s),
  moves the player root along `CurrentProfile` at 24 m/s (logs `PERF tour
  t=.. s=.. pos=.. cell=.. pending=.. nearPending=..`), quits when done.
  `GameManager.Start` always calls `StartRace(false)` for `-tour` (the menu
  may already have built a podium car in `_playerBuilt`, which used to skip
  the race build).
- Events (`-perf`): `build ci,cz ->L.. new/re ms=.. v= tris= terr= ov= bld=
  prop= veg= dress= up= obj= colm= [dress{bld= grad= oak= belt= flow= rich=
  skin= plaza= rail= lamp= texfin=}]`, `grass cell ci,cz tier=.. pieces=..
  gen=.. total=.. ms (chunked over frames)`, `colliders cell ci,cz ms=..`.
  Dressing sub-phase timers live in `AddFmDressing` (`DPhase(k)`, 11 phases).

### Measured (Intel UHD Graphics, 60 s tour, `PERF win` tour windows)
| run | avg FPS | frames >33 ms | >50 ms | >100 ms | worst frame |
|---|---|---|---|---|---|
| baseline (URP_High active, one-frame grass) | 54.8 | 41 | 37 | 15 | 783 ms |
| final (chunked grass + URP_Weak + HUD cache) | 57.9 | 16 | 9 | 3 | 167 ms |
- Baseline grass: tier-2 rebuild of one cell = 665–1184 ms in ONE frame
  (18.2k pieces, 640k tris; linear `FmNearTris` scans per attempt). Final:
  same cell class = 15.3k pieces, 139–209 ms CPU spread over ~144 chunk-frames
  (about 2 s wall, ~2–4 ms/frame). LOD0 cell build `dress` phase fell from
  110–178 ms to 65–85 ms (and from 178 ms baseline on 18,6 to ~85 ms; grass no
  longer runs inside the cell build).
- Boot `StartRace` is still synchronous (~34 s: one 33 s frame before the
  first PERF window). Tour start windows still contain the last LOD0 new
  cells (82 + 135 ms) and the tour waits at most 12 s for the near queue.
- Still open: LOD0/LOD1 existing-cell rebuilds in `ProcessFullMapQueue` are
  synchronous (50–130 ms in one frame; e.g. LOD0 dress `lamp` 12–23 ms,
  `texfin` 19–25 ms, overlay `ov` 7–37 ms; LOD1 re 11–80 ms). Overlay `ov`
  and `FmTexFinish` upload are the top remaining single-frame costs. Follow-up
  would be to split a rebuild over frames (structure first, dressing second)
  or to cut `ov` / lamp geometry cost.

### Changes
- Grass chunk jobs: see the grass notes above (`FmGrassJob`, 12x12 near /
  4x4 far chunks, `FmGrassFrameBudgetMs` 3, `FmGrassChunkShares` clamped
  [0.25, 5] x equal, `FmTriGrid`/`FmBldGrid` per job). Tier-2 piece counts are
  about 83 % (dense cell 18,5: 15.3k vs 18.3k) and 66 % (sparse cell 17,5:
  12.0k vs 18.2k) of the old whole-cell emitter because of the per-chunk budget
  cap; the cap is the knob between density and per-frame cost.
- Weak-GPU URP asset: `Assets/KareraSpec/Resources/Settings/URP_Weak.asset`
  (copy of `URP_High` with `m_MSAA 1`, `m_RenderScale 0.85`, shadow map 1024,
  shadow distance 70 m, 2 cascades, 4 additional lights per object; HDR on,
  same renderer). `GameManager.ConfigureSun` loads it via
  `Resources.Load<UniversalRenderPipelineAsset>("Settings/URP_Weak")` and sets
  `QualitySettings.renderPipeline` when `IsWeakGpu()`. URP reads the pipeline
  asset, NOT `QualitySettings.shadowDistance/Cascades/Resolution` — the old
  weak-GPU shadow tuning in `ConfigureSun` was a no-op for URP rendering
  (the game's active tier is Ultra -> `URP_High`). The log now prints
  `pipeline=URP_Weak (UniversalRenderPipelineAsset)`. Project quality tiers
  are unchanged; strong GPUs keep `URP_High`.
- HUD: `KareraUI.RefreshHud` caches info/assists/gear/speed and uses a
  pre-built `HudInt` string table (0..399); the time label and route text
  still format every frame.

## Oak trees (Blender oak pack, retired: replaced by the plants kit) + per-tile placement
- Source: attached `Oak+trees+ZIP.zip` / `oak+tree+files+1.blend`; generated
  in the live Blender session via MCP (`gen_oak_mcp.py` in temp): appended
  `Thick tree oak joined`, `Tree 4 joined`, `Thin tree joined`, `bush joined`,
  baked transforms, base-centred pivots, split 2 material slots (bark, leaf
  cards), exported Y-up FBX with `bake_space_transform=True`.
- Models: `Resources/Models/TreesPack/oak_tree_0.fbx` (2,540 tris, broad
  19 m native canopy scaled down), `oak_tree_1.fbx` (1,750 tris, 4.86 m
  native), `oak_tree_2.fbx` (2,586 tris, 4.79 m native), `oak_bush.fbx`
  (2,864 tris; 42% duplicate leaf cards thinned). Textures:
  `Resources/Textures/oak_bark.jpg` (512²), `oak_leaves.png` (1024×665 RGBA),
  `oak_leaves_bush.png` (512×914 RGBA). All FBX metas have `isReadable: 1`.
- Real forest land cover (`FullMapForests`): `Tools/extract_fullmap_forests.js`
  parses the cached OSM XML extracts (`osm_A1.xml`..`osm_F4.xml`) and writes
  `Resources/Data/fullmap_forests.json` (875 polygons, 56.8 km²; kinds
  natural=wood / landuse=forest / scrub / park / orchard / protected area,
  weights 1.0/1.0/0.55/0.65/0.45/0.35, holes kept, 2 m simplification,
  0.1 m quantization). Runtime `FullMapForests.WeightAt(x,z)` maps world XZ
  to tile `A1..F4` (same projection as fullmap.bytes) and does bbox +
  even-odd point-in-polygon; `OverlapsRect` gates whole cells. This is the
  same open land-cover data Google Maps draws forest green from.
- Materials: `OakFactory` shares `OakBark` (URP Lit, back-face culled) and
  `OakLeaves` / `OakLeavesBush` (`Karera/Foliage` alpha-cutout, double-sided,
  upward sky ambient evaluated per-vertex/wrap sun, no shadow-map sampling
  or instancing variants, no shadow-caster pass) across every cell;
  `FmTexAddOak` merges them into `FmTex_*` (up to 2 extra submeshes per
  cell, no per-tree GameObjects/colliders). **Build requirement:** the
  `Karera/Foliage` shader is loaded only through `Shader.Find` (no material
  asset references it), so its GUID `0df2a0f3d7a3d8e4a84f362fa58712d0` MUST
  stay in `ProjectSettings/GraphicsSettings.asset` `m_AlwaysIncludedShaders`
  (alongside `Karera/Lite`, `Karera/SkyClouds` and `Karera/RoadSkin`). If it
  is missing from the player build, `Shader.Find` returns null, OakFactory
  falls back to URP Lit, and oak leaf cards render as opaque black/grey quads
  with pale texture blobs instead of cut-out green leaves.
- **URP Lit alpha-clip keep-alive (mango leaves, banana plants, yellow barrier
  chevrons)**: `UniversalRenderPipelineGlobalSettings.asset` has
  `m_StripUnusedVariants: 1`, so any runtime-created URP Lit material that
  only enables `_ALPHATEST_ON` in code loses the cutout variant in a player
  build and renders as opaque cards (dark foliage quads on `tree_mango_*`,
  solid banana leaf cards, opaque yellow chevron sheets). `PackFactories`
  (`MangoLeavesMat`, `BananaFactory.Mat`) and `RailingBarrierFactory` keep the
  original URP Lit look by creating their materials at runtime; the variant is
  preserved by the keep-alive asset `Resources/Materials/AlphaClipKeepAlive.mat`
  (URP Lit, `_ALPHATEST_ON`, `_AlphaClip = 1`, instancing enabled, in
  Resources so it is always built). Do not delete it or disable instancing/
  _ALPHATEST_ON on it; extend it with new keyword sets if other runtime URP
  Lit variants are added.
- Density: `fullmap_tiles.json` `oaks` knob per tile (0.8–1.1
  highland/ridge, 1.5 forest, 0.95–1.3 valley/farmland, 0.45–0.65 town;
  forest-bearing tiles are bumped to match their OSM forest area). Per cell:
  base `target = clamp(round(8*oaks), 1, 12)` trees; cells overlapping a
  real forest polygon use `clamp(round(target*1.9)+4, 10, 26)`; the whole
  target is then scaled x10 (`OakDensityScale`, the 10x tree-count pass).
  LOD1 emits a strict prefix `min(80/120, ceil(0.4*target))` using the same
  fixed random draw order, no bushes. Bushes LOD0 only, target
  `clamp(round(2.5*oaks), 0, 3)` (min 3 in forest cells), 6k tri cap.
  **Performance rule for high tree counts: only camera-near objects load.**
  Trees exist only in streamed LOD0 (< 400 m) / LOD1 (< 900 m) cells, and
  the count above the full-mesh triangle budget becomes a 10-tri
  crossed-quad canopy card (`OakFactory.Far`: 3 leaf quads + 2 trunk quads,
  shared oak materials), so 164k oaks cost about the same as 17k.
- Placement (`AddFmDressing` oak block): deterministic xorshift per cell;
  inside an OSM forest polygon acceptance is `(0.55 + 0.45*forestW) *
  (1 - 0.35*SStep(400,620,h))` (fill real forests, montane forests included),
  elsewhere only a light clumpy scatter `clamp((0.06 + 0.26*stand +
  0.34*clump)*elevW, 0.02, 0.55)` with grove masks
  `SStep(0.30,0.62,FmNoise(x*0.0024,z*0.0024))` and
  `SStep(0.46,0.70,FmNoise(x*0.0065,z*0.0065))` (GLSL-style smoothstep helper
  — Unity `Mathf.SmoothStep(from,to,t)` is an interpolation, not an edge
  threshold!), elevation weight fade 320→560 m (hard cap 620 m), `Free`
  rejection with road 7.5 m / water 3.0 m / trail 2.5 m / buildings
  4.5–5.5 m clearance and slope ny ≥ 0.866 (~30°), urban skip
  `clamp01((hulls-5)/135)*0.55`. Per-cell triangle budgets 38k rural / 32k
  mid / 26k dense at LOD0 (+8k in forest cells), 16k at LOD1 (20k forest)
  plus an 8k LOD0 / 5k LOD1 card budget that is never a limiter. The
  full-vs-card choice never affects acceptance, so LOD1 stays a strict
  prefix of LOD0 positions (detail upgrades, trees never move).
  Flat compact per-submesh oak caches in FmTexAddOak avoid per-tree mesh
  allocations; `FmTexFinish` calls `UploadMeshData(true)` to drop the CPU
  copy. Scale target height 5–10 m (`targetH / variant.Size.y`), width
  jitter ±13%, yaw random, root sunk 0.18 m, subtle vertex tint.
- Diagnostics: `RoadGroundAudit.RunTiles` logs `TILEAUDIT <tile> OAK
  trees=... bushes=... cells=.../... knob=...` for all 24 quadrants and
  `TILEAUDIT OAKS treeCells=... treeQuadrants=24/24 trees=... | bush...`;
  `FAIL OAK` when knob<=0 or trees==0. `node Tools/verify_fullmap_oaks.js
  --log <RunTiles.log> --md Docs/FullMapOaksPerTile.md` validates the 24
  knobs + terrain stats and writes the per-tile table. Current result: all
  24 quadrants covered (see `Docs/FullMapOaksPerTile.md`).
- Techniques for best plan/build (see `Docs/FullMapOaksPerTile.md`):
  deterministic hashed-cell scatter with LOD prefix streams; biome masks
  from existing terrain/road/water/building data (zero new rasters);
  merged `FmTex_*` batch + shared materials; strict per-cell triangle
  budgets; per-tile knob tuning isolated per cell seed; audit-driven
  verification (`TILEAUDIT OAK`, PERF hop timings, player FPS check);
  live-Blender MCP asset generation + validation.
- Chase camera (current framing for the 0.85x car): `ChaseCamera.offset =
  (0, 1.80, -3.85)` with look height 0.70 m, hFOV 100 and the delayed yaw
  follow (drift travel-direction logic unchanged); `KareraSpec.unity`
  serialized offset + `CameraVerify` bounds (horizontal 3.0-6.5, y 1.6-2.8)
  synced. Car size: `CarVisualFactory` `CarScale = 0.85` (15% smaller than
  factory size; visual rig, wheels, collider and physics `worldScale` all
  follow it). When the car scale changes, change the chase rig with it.
- Wheel layout profiles (`CarVisualFactory.WheelProfiles`, applied at the end
  of the `BuildFromModel` wheel block): every model car has its own profile
  `{ Track, Width, Diam, Inset }`. `Track` is a lateral multiplier on the
  authored wheel centres (1 for every profiled car: all packs are authored
  flush, so the wheels stay centred in their arches). Each wheel then shrinks
  about its spin centre (`SteerPivot.localScale` = Width across the tyre,
  Diam for diameter), moves inboard only when its outer face would pass the
  body line (`BodyHalfWidthBetween` − Inset, the body max |x| inside the
  wheel height band), and its centre y follows the new radius so the tyre
  stays on the ground. `WheelRadius` is multiplied by Diam so physics matches
  the visual wheel. Shrink/inset exist because the imported tyres sit as wide
  as the body and the body narrows behind the wheel, so from the chase camera
  they read as separate drums at the fender/bumper corner.

  | car (`cars.json` id) | pack | raw wheel centre X (m) | raw half width front/rear (m) | raw radius (m) | raw outer face front/rear (m) | body max |x| in band (m) | Track | Width | Diam | Inset (m) | fitted outer face front/rear (m) | fitted radius (m) |
  |---|---|---|---|---|---|---|---|---|---|---|---|---|
  | `trueno` (AE86 Trueno) | Fujiwara's Hachiroku OBJ + AE86Textures.zip (4.21 m) | 0.668 | 0.111 / 0.111 | 0.286 | 0.778 / 0.778 | 0.809 | 1 | 1.00 | 1.00 | 0.02 | 0.778 / 0.778 | 0.286 |
  | `civic` (Civic Type R FK8) | FK8 OBJ + textures zip (4.56 m) | 0.796 / 0.796 | 0.140 / 0.140 | 0.349 | 0.936 / 0.936 | 0.952 | 1 | 0.88 | 0.98 | 0.03 | 0.919 / 0.919 | 0.342 |
  | `impreza22b` (Impreza 22B STi) | Forza FBX (4.39 m) | 0.754 / 0.745 | 0.118 / 0.118 | 0.300 | 0.872 / 0.862 | 0.884 | 1 | 0.80 | 0.88 | 0.06 | 0.824 / 0.824 | 0.264 |
  | `wrxsti` (WRX STI 2018) | rigged Forza FBX (4.675 m) | 0.759 / 0.756 | 0.134 / 0.134 | 0.331 | 0.893 / 0.889 | 0.911 | 1 | 0.80 | 0.88 | 0.06 | 0.851 / 0.851 | 0.291 |
  | `gtr35` (GT-R R35 2017) | BeamNG DAE (4.71 m) | 0.801 / 0.802 | 0.125 / 0.146 | 0.327 | 0.926 / 0.947 | 0.953 | 1 | 0.90 | 0.96 | 0.03 | 0.913 / 0.923 | 0.314 |
  | `rx7fc` (Mazda RX-7 FC3S) | single FBX zip (4.3 m) | 0.746 / 0.746 | 0.123 / 0.123 | 0.313 | 0.869 / 0.869 | 0.882 | 1 | 0.90 | 0.96 | 0.03 | 0.852 / 0.852 | 0.300 |
  | `rx7` (Mazda RX-7 FD) | Sketchfab GLB (4.3 m) | 0.731 / 0.731 | 0.151 / 0.151 | 0.327 | 0.882 / 0.882 | 0.901 | 1 | 0.90 | 0.96 | 0.03 | 0.866 / 0.866 | 0.314 |
  | `challenger` (Challenger SRT Hellcat) | OBJ + rar, Touareg wheel mesh (5.03 m) | 0.808 / 0.817 | 0.135 / 0.135 | 0.362 | 0.944 / 0.952 | 0.965 | 1 | 0.90 | 0.96 | 0.03 | 0.929 / 0.935 | 0.348 |
  | `lancer` (Lancer Evolution X) | Blender 2.78 OBJ + rar (4.50 m) | 0.735 / 0.752 | 0.155 / 0.155 | 0.339 | 0.891 / 0.907 | 0.912 | 1 | 0.90 | 0.98 | 0.03 | 0.875 / 0.882 | 0.332 |

  (Lengths are model units before CarScale 0.85; the factory multiplies all
  of them by 0.85. `DefaultWheelProfile` for a model without an entry is
  Track 1, Width 0.80, Diam 0.88, Inset 0.06 = the Impreza 22B / WRX STI
  values. Civic, GT-R R35, RX-7 FC3S and Lancer Evolution X keep almost
  full-size wheels and a 3 cm gap because their packs already fit their
  arches; the 22B, WRX STI and
  22B/WRX STI shrink more to clear their bumpers in the chase view. The
  current Trueno (Fujiwara's Hachiroku pack) uses Width 1.00 / Diam 1.00 /
  Inset 0.02: its wheels are authored flush in the flared arches (raw outer
  0.778 vs body 0.809), so shrinking them made the tyres small with an arch
  gap. `TargetLengths` still
  scales Civic to 4.56 m before the profile is applied. Tune a profile in the
  Blender simulation, then set the same numbers in `WheelProfiles` and this
  table.)
  Wheel placement at runtime (`VehicleController.LateUpdate` wheel block):
  the SteerPivot is a child of `visualRoot` (which carries CarScale 0.85),
  so `_authoredWheelLocal` is in model units. The pivot is placed through the
  `visualRoot` frame (`visualRoot.TransformPoint` / `.rotation`), suspension
  travel from the sim (world metres) is divided by the visualRoot scale, and
  only the non-authored fallback uses the car root frame. Placing pivots
  through the car root put every wheel at 1/0.85 = 17.6 % wider track than
  the fitted model (GT-R R35 rear tyres ~8 cm outside the fenders in game
  even though the editor `VerifyModels` bounds were correct).
  All four wheel groups are single child nodes of their SpinPivot and spin
  about the car-local X axis (`DriveTestProbe` / `VehicleController` update);
  verified with `-driveTest` logs that FL/FR/RL/RR SpinPivot angles change
  while driving.
- Toyota AE86 Sprinter Trueno (`trueno`, Fujiwara's Hachiroku OBJ pack +
  AE86Textures.zip — current car, replaces the older AE86Trueno zip and
  Takumi .blend builds): the Downloads OBJ (`Fujiwara's+Hachiroku.obj`,
  201,599 verts, 245,260 faces / 278,036 tris, 92 named parts: chassis, doors,
  engine bay, full interior with rollcage, seats, dash, steering wheel,
  gauges, tofu boxes in the boot, exhaust) ships **no MTL and no textures**;
  the textures are in `AE86Textures.zip` (10 DDS: badges, Clock, cp,
  coupe_engine_s, cupholder, interiors_details, interiors_details_bl_g, seat,
  Steer, wood + 3 PNG: FujiwaraTofuShop, LicensePlate, carbon_fibre).
  Analysis: OBJ is Y-up, front +Z, left = +X (L-named parts sit at +X:
  Mirror.L, Wheel.Ft.L, Seat.Ft.L), so import with `--left +x` (no `__FL_`
  light anchor); wheels are 4 separate 31k-face objects (`AE86.Wheel.Ft.L`
  etc., centre x ±0.67, radius 0.29, flush with the flared arches); brake
  calipers are separate `AE86.WheelBrake.*` objects (excluded from the
  spinning wheel group by the importer's `is_caliper` check, so they stay on
  the body). Blender 5.3 cannot load the DDS files ("does not have any image
  data"), so they were decoded to PNG with a temp node DXT3/DXT5 decoder
  (`Models/sources/FujiwaraHachiroku/tex/`). The MTL was written from the
  material/texture names (`Fujiwara_Hachiroku.mtl`): textured = Badge->badges,
  Clock->clock, Cupholder->cupholder, Steer->steer, Wood->wood,
  Carbon->carbon_fibre, FujiwaraTofuShop->fujiwara_tofu_shop,
  LicensePlate->license_plate, InteriorDetails->interiors_details,
  Seat->seat, Engine/engine_corolla2/plastic_corolla->coupe_engine_s; rest
  are flat colours (Tire, Chrome, BlackGloss/BlackMatt, light glass, lamp
  lenses). Two material renames are done in the source OBJ+MTL because the
  factory keys on names: `AE86.Window` -> `tint` (starts with "tint" ->
  factory turns it into see-through URP glass; the modelled interior shows)
  and `AE86.HeadlightGlass` -> `Lens_Clear` (keeps headlight lenses clear, not
  dark mirror glass). `--paint-mat "AE86.Paint"` renames the body paint to
  `Paint_White` (garage custom paint). `--no-rims` skips the generated alloy
  rims: this pack already carries 8-spoke rims under Chrome/BlackGloss (the
  auto rim check only looks for "rim" in material names and would add a
  second rim inside the wheel). `CarVisualFactory` trueno tail-light block
  now maps `AE86.Taillight`/`AE86.Brakelight` -> `TailLightRed` (amber
  `AE86.Signal.L/R`, white `AE86.Reverselight` keep their MTL colours).
  **Texture trap**: the FBX was first exported embedded (`embed_textures=True`)
  but Unity did not extract it (no `trueno.fbm/` folder -> textured parts
  imported white/blank, e.g. the licence plate). The importer now copies every
  referenced PNG into `Resources/Models/<id>.fbm/` and exports
  `path_mode="RELATIVE"`, `embed_textures=False`, so Unity imports the 11 PNGs
  as texture assets and links them (same as `import_car_fbx.py`).
  Re-convert:
  `blender --background --factory-startup --python Tools/import_car_obj.py -- --src Models/sources/FujiwaraHachiroku --id trueno --length 4.21 --left +x --paint-mat "AE86.Paint" --no-rims`.
  Result: `trueno.fbx` (10 MB, 4,207 mm long, 1.81 m wide incl. mirrors, 1.29 m
  high) = `Body` (122,976 polys, 39 material slots) + `Wheel_FL/FR/RL/RR`
  (30,571 polys each) + `trueno.fbm/` (11 PNGs). In-game: 60 FPS on Intel UHD,
  plate "群馬 55 お 13-954" and door decal show; `-driveTest` straight/steer/
  handbrake/recover/brake all pass with 4/4 wheels grounded (its overall
  result is FAIL only because the handbrake slide reaches the track's
  off-road auto-return teleport at t=7.37 s, unrelated to the model).
- Subaru Impreza 22B STi (`impreza22b`, Forza-style FBX pack): converted with
  `Tools/import_car_fbx.py` (sibling of the OBJ importer) into
  `Resources/Models/impreza22b.fbx` + `impreza22b.fbm/` textures (clean
  `*.png` names written next to the FBX and referenced relatively — Unity did
  not extract the FBX-embedded copies, and the pack's `*.etc.png` names made
  parts import white). Node names become `Body` + `Wheel_FL/FR/RL/RR` (tyre +
  rim + rotor per corner, origin at wheel centre); `ext` -> `Paint_White`,
  `wheel` -> `Wheel_Rim_Alloy`, `windiws` -> `Glass_Window` (lens meshes get
  `Lens_Clear`); FBX material diffuse colour is copied from the Principled
  base colour so untextured parts do not import white. `TargetLengths`
  4.39 m, `trackWiden` 1 (authored track). Dev flag `-car <id>` drives a
  catalogue car for one run without saving the profile (e.g.
  `-car impreza22b -tile C1`).
- Subaru WRX STI 2018 (`wrxsti`, rigged Forza-style FBX pack): converted with
  the same `Tools/import_car_fbx.py`. This pack is armature-rigged (Armature +
  bone-named empties `Tire / Rim / BrakeDisc / Calliper Front L` ... with
  `polySurfaceN` mesh children): the importer keeps every real mesh at its rest
  world transform, unparents it, and removes the armature, empties, 0-vertex
  meshes and modifiers. Front detection falls back to the FRONT/REAR wheel
  node names when the pack has no bumper nodes. Wheel parts are matched by
  material (`TireBlur` tyre, `TNRRims` rim + brake disc); callipers and their
  badges join the Body. Materials: `...PaintTNR_Material1` -> `Paint_White`,
  `...TNR_Rim89A_Material` -> `Wheel_Rim_Alloy`, `...Window_Material1` ->
  `Glass_Window` (dark tint, alpha 0.45); every other material whose name
  contains *glass* is renamed `lens_*` (`red_glass` -> `red_lens`,
  `orange_glass` -> `orange_lens`, `glass_light` -> `lens_light`,
  `glass_surr` -> `lens_surr`) so `CarVisualFactory` does not turn lamp lenses
  into dark mirror glass. `TargetLengths` 4.675 m, `trackWiden` 1, price
  110,000 cr. Convert with:
  `blender --background --factory-startup --python Tools/import_car_fbx.py --
  --src Models/sources/2018-subaru-wrx-sti.zip --id wrxsti --length 4.675
  --paint-mat "sub:Subaru_WRXSTITNR0_2018PaintTNR_Material1"
  --rim-mat "_TNRRims_89A18NaTNR_Rim89A_Material"
  --glass-mat "sub:Subaru_WRXSTITNR0_2018Window_Material1"`
  (the FBX importer options: `--paint-mat`, `--rim-mat`, `--glass-mat`; the
  glass material is renamed `Glass_Window`, everything else with *glass* in
  the name becomes `lens_*`).
- Nissan Skyline GT-R R35 (`gtr35`, BeamNG-style DAE + DDS pack): the zip
  holds `source/gtr.rar` (one 115 MB `gtr.dae` with EVERY variant part of
  the car: stock, 2012, 2017, Nismo, race, drag, ... plus `r35.fbx/.glb`
  exports of an older mixed config) and loose `.dds` textures. Converted with
  `Tools/import_car_dae.py` (Blender 5.x has no Collada importer, so the
  script parses the DAE itself: positions/normals/UV/triangles per
  `<triangles>` block, interleaved stride from ALL inputs incl. COLOR). The
  `gtr35` preset keeps one coherent 2017 facelift set (body shell, 2017
  bumpers/lights, wing, glass, 2017 dash/seats/steering wheel, stock discs +
  callipers; no engine bay/underbody — hidden, ~60k tris saved) -> `Body`
  (79,436 tris) and `Wheel_FL/FR/RL/RR` from `r35_wheel_01a_20x9/20x11` rims
  + `r35_tire_01b_20x9/20x11_26` tyres; DAE wheel/tyre meshes sit at the
  origin, so the script places them at the axles (y -1.39/+1.39, half-track
  0.80, centre z 0.36) and mirrors the right side. DDS textures are DXT1/DXT5
  and decoded to PNG in `gtr35.fbm/` using `MATERIAL_TEXTURES` (DAE material
  -> base colour DDS); `r35_paint` -> `Paint_White`, `r35_glass`/`r35_glass_int`/
  `r35_gaugeglass` -> `Glass_Window`, `r35_wheel_01a` -> `Wheel_Rim_Alloy`
  (keeps its rim texture), `r35_tire_01p` -> `Tyre_Tread`. Node `<matrix>`
  transforms (pedals, needles, steering column) are row-3 translation (no
  transpose). `TargetLengths` 4.71 m, `trackWiden` 1, price 125,000 cr.
  Convert with:
  `blender --background --factory-startup --python Tools/import_car_dae.py --
  --src Models/sources/nissan-skyline-gtr-r35.zip --id gtr35 --preset gtr35
  --length 4.71` (the script unpacks nested zips and `.rar` members with
  7-Zip itself).
- Mazda RX-7 FC3S (`rx7fc`, "White Comet" single-FBX pack + textures):
  converted with `Tools/import_car_rx7fc.py` (new importer for this pack
  layout) into `Resources/Models/rx7fc.fbx` + `rx7fc.fbm/` (4 PNGs:
  `frontlights_texture.png`, `lights_texture.png`, `list_RedSuns.png`,
  `whitecomet_plate.png`, referenced relative to the FBX). The pack has
  non-applied object scales (wheels x1.572, brake discs x1.797, lights and
  wipers non-uniform / negative) and only three wheel nodes: `wheel.FR`
  (right front), `wheel.FR.001` (left front) and `wheel.RR.001`, which holds
  BOTH rear wheels with its origin at the car origin. The script bakes every
  world transform into the mesh data, renames the fronts `Wheel_FL` /
  `Wheel_FR`, splits `wheel.RR.001` at x = 0 into `Wheel_RL` (+X = left) and
  `Wheel_RR`, sets each wheel origin at its wheel bbox centre (9,817 polys
  each), and joins the other 15 pieces (body, interior, lights, plates,
  RedSuns decal, exhaust, brake discs, ...) into `Body` (36,449 polys).
  Materials: `body` / `body.004` / `kit paint` / `mirror paint` / `spoiler
  paint` -> `Paint_*`; `chrome.004/.005/.006` -> `Wheel_Rim_Alloy`;
  `body glass` -> `Glass_Window` (dark tint; the lights mesh keeps an opaque
  `Lens_Clear` copy), `body glass.004` -> `Lens_Clear_Inner`, `body farme
  glass` -> `Rubber_Frame`, lamp `* glass*` -> `* lens*`; `tire*` stay tyres.
  Wheel profile Track 1, Width 0.90, Diam 0.96, Inset 0.03. `TargetLengths`
  4.3 m, price 68,000 cr. Convert with:
  `blender --background --factory-startup --python Tools/import_car_rx7fc.py
  -- --src Models/sources/mazda-rx7-fc3s-akagis-white-comet-remake.zip
  --id rx7fc --length 4.3`
- Mazda RX-7 FD (`rx7`, Sketchfab GLB `mazda_rx-7_fd.glb` by Lexyc16,
  CC-BY-4.0): analyzed from the GLB JSON chunk - 41 nodes / 29 meshes /
  37,112 tris, 16 materials, 6 embedded images (1 jpeg + 5 png, 3 of them
  normal maps), Y-up, front +Z (red tail-light mesh at -Z, pop-up headlight
  covers at +Z), no skin/animation. Converted with the new
  `Tools/import_car_glb.py` into `Resources/Models/rx7.fbx` + `rx7.fbm/`
  (3 textures: `rx7_lens.jpg` headlight lens, `rx7_interior.png` interior
  detail sheet, `rx7_tyre_rim.png` tyre+rim sheet; normal maps not
  exported). The 4 wheel nodes `Circle.008_5/009_6/010_7/011_8` (3 meshes
  each: tyre+rim, brake rotor, brake shield) are grouped by node ancestry
  and renamed `Wheel_FL / FR / RL / RR` with a wheel-bbox-centre origin
  (2,864 polys each); the other 17 pieces join into `Body` (25,656 polys).
  Generic `Material.00x` slots renamed for `CarVisualFactory`: `Material.007`
  orange -> `Paint_Orange` (garage paint), `Material.006` ->
  `Plastic_BlackTrim`, `Material.003` -> `Plastic_BlackGloss`, `Material.009`
  -> `Chrome_Trim`, `Material.002` -> `Lens_Clear` (headlight lens),
  `Material.008`/`.016` -> `Glass_Window`/`Glass_Window_Rear`,
  `Material.017` -> `Lens_TailRed`, `Material.018` -> `Lens_Amber`,
  `Material.019` -> `Interior_Detail`, `Material.011` -> `Wheel_Tyre`,
  `Material.014`/`.015` -> `Brake_Rotor`/`Brake_Shield`. Real length 4.30 m
  (1.86 x 1.27 m), wheel profile Track 1 / Width 0.90 / Diam 0.96 / Inset
  0.03 (raw centre 0.731, half width 0.151, radius 0.327, outer 0.882 vs
  body 0.901 in the wheel band). Catalogue id `rx7` (already in `cars.json`,
  Legendary, 155,000 cr). Convert with:
  `blender --background --factory-startup --python Tools/import_car_glb.py
  -- --src Models/sources/mazda_rx-7_fd.glb --id rx7 --length 4.3`. Also
  added to `ExhaustVerify.FindDef` FBX list and
  `KareraSceneSetup.VerifyModels`.
- Honda Civic Type R FK8 (`civic`, `Downloads/civic type r.obj` +
  `civic type r textures.zip`): analyzed first - Blender 3.1.2 OBJ export
  ('FK8.blend'), Y-up, front +Z, left +X (right-handed -> FL at Unity -X),
  33 `FK8.*` objects, 287,982 verts, 354,366 tris, no MTL in Downloads
  (rebuilt `FK8.mtl` next to the source in `Models/sources/civic/`). Four
  wheel objects `FK8.Wheel.*_CivicFK8_wheel_19x9*` (39,946 tris each: tyre
  34,164, black-gloss rim 3,712, brake disc 1,536) at +-0.764 m, r 0.335 m,
  half width 0.135 m, outer 0.899 m, and four caliper objects
  `FK8.WheelBrake.*` (245-279 tris, red gloss + 2 Brembo-logo tris on the
  fronts) that move to `Body` so they do not spin. Textures zip holds 9
  PNGs: badge (Honda/Type R/Civic logo sheet), brembo (white script on
  alpha), carbon (weave), engine (underhood labels), grill1a (64x32 mesh),
  interior (dash labels), interiorlights (cluster), vehiclelights and
  vehiclelights_on (lenses off / lit). Converted with the new
  `Tools/import_car_civic.py` into `Resources/Models/civic.fbx` +
  `civic.fbm/` (the 9 PNGs copied; carbon and grille are unused because
  FK8.Carbon and FK8.Grille carry no usable UVs, and the FBX references the
  7 used sheets: `civic_badge.png`, `civic_brembo.png`, `civic_engine.png`,
  `civic_interior.png`, `civic_interior_lights.png`, `civic_lights.png`,
  `civic_lights_on.png`). The script splits each wheel by material,
  decimates (tyre 34.2k -> 8k, rim 3.7k -> 2.6k, disc 1.5k -> 1.2k) and
  every body piece over 6k tris to 45% (min 3.5k), total 157,032 tris
  (Body 107,706; wheels 12,331-12,332 each), scales to 4.56 m (2.13 x
  1.48 m) and sets wheel origins at the wheel bbox centre. Because Unity
  renders FBX materials opaque, the script flattens `brembo.png` over the
  red caliper colour and `badge.png` over dark grey (so the transparent
  pixels never show as white boxes). Materials: `FK8.Paint` ->
  `Paint_White` (garage paint), `FK8.Windshield` -> `Glass_Window`,
  `FK8.Tire` -> `Wheel_Tyre`, `FK8.BlackGloss` -> `Plastic_BlackGloss`,
  `FK8.BlackMatt` -> `Plastic_BlackTrim`, `FK8.Chrome` -> `Chrome_Trim`,
  `FK8.Grille` -> `Plastic_Grille`, `FK8.Carbon` -> `Plastic_Carbon`,
  `FK8.Red` -> `Accent_Red`, `FK8.RedGloss` -> `Brake_Caliper`,
  `FK8.Brembo` -> `Brake_Caliper_Logo`, `FK8.BrakeDisc` -> `Brake_Rotor`,
  `FK8.Brown` -> `Interior_Brown`, `FK8.Gray` -> `Plastic_Gray`,
  `FK8.Badge` -> `Badge_Decal`, `FK8.Engine` -> `Engine_Decal`,
  `FK8.Interior` -> `Interior_Detail`, `FK8.Interiorlights` ->
  `Interior_Lights`, `FK8.HeadlightGlass` -> `Lens_Clear`
  (vehiclelights.png), `FK8.Headlight` -> `Lens_Headlight`, `FK8.HighBeam`
  -> `Lens_HighBeam`, `FK8.RunningLight` -> `Lens_Daylight`,
  `FK8.Signal.L/.R` -> `Lens_Amber_L/.R`, `FK8.ReverseLight` ->
  `Lens_Reverse` (vehiclelights.png), `FK8.Brakelight` -> `Lens_BrakeRed`,
  `FK8.Taillight` -> `Lens_TailRed` (vehiclelights_on.png). Wheel profile
  kept Track 1 / Width 0.88 / Diam 0.98 / Inset 0.03 (raw centre 0.796,
  half width 0.140, radius 0.349, outer 0.936 vs body 0.952 in the wheel
  band). Catalogue id `civic` already in `cars.json` (Rare, 42,000 cr) and
  already in `TargetLengths`, `ExhaustVerify.FindDef` FBX list and
  `KareraSceneSetup.VerifyModels`; no data or code change beyond the wheel
  profile comment. Convert with
  `blender --background --factory-startup --python Tools/import_car_civic.py
  -- --src Models/sources/civic/civic_type_r.obj --id civic --length 4.56`.
- Dodge Challenger SRT Hellcat (`challenger`, `Downloads/Challenger.obj` +
  `challenger_texture.rar`): analyzed first - Blender 2.93 OBJ export, Y-up,
  front +Z, left +X (right-handed, so FBX export lands FL at Unity -X), 62
  objects, 477,748 verts, 950,514 tris, no MTL in Downloads; the rar holds
  two textures only (`sidewall.png` 2000x2000 tyre sidewall, `brake disk-2.jpg`
  800x800 brushed rotor face). 16 `Volkswagen_Touareg_Hybrid_Wheel_OBJ.*`
  wheel objects: four corners, each with a 120k-tri rim object (rim 59.5k +
  60.3k caliper + valve in ONE mesh), 14.2k discs, 17k tyre, 4.5k lug nuts;
  wheel centres +-0.817 m, r 0.373 m, half width 0.140 m, outer 0.981 m.
  Converted with the new `Tools/import_car_challenger.py` into
  `Resources/Models/challenger.fbx` + `challenger.fbm/` (2 textures:
  `challenger_tyre_sidewall.png`, `challenger_brake_disk.jpg`). The script
  rebuilds 15 clean PBR materials (`greenbody` -> `Paint_White` garage paint,
  `windows` -> `Glass_Window`, `glass` -> `Lens_Clear`, `tire` ->
  `Wheel_Tyre`, `disk` -> `Brake_Rotor`, `wire_224198087` ->
  `Wheel_Rim_Alloy`, `wire_008061138` -> `Wheel_ValveStem`, `wire_148177027`
  -> `Brake_Caliper` red, `orange_glasses` -> `Stripe_Orange` full-length
  side stripe, `blackbody` -> `Plastic_BlackGloss`, `plastic` ->
  `Plastic_BlackTrim`, `chrome` -> `Chrome_Trim`, `headlights` ->
  `Lens_Headlight`, `daylights` -> `Lens_Daylight`, `taillights` ->
  `Lens_TailRed`), splits the rim object by material, moves calipers to
  `Body`, Collapse-decimates to 216,090 tris (Body 146,989; wheels 17,275
  each), scales to 5.03 m (2.20 x 1.48 m) and sets wheel origins at the
  wheel bbox centre. Wheel profile Track 1 / Width 0.90 / Diam 0.96 /
  Inset 0.03. Catalogue id `challenger` in `cars.json` (Dodge, Legendary,
  175,000 cr, muscle, RWD, 6-speed ratios); added to `TargetLengths`,
  `WheelProfiles`, `ExhaustVerify.FindDef` FBX list and
  `KareraSceneSetup.VerifyModels`. Sources archived in
  `Models/sources/challenger/` with a rebuilt `Challenger.mtl`. Convert with
  `blender --background --factory-startup --python Tools/import_car_challenger.py
  -- --src Models/sources/challenger/Challenger.obj --id challenger --length 5.03`.
- Mitsubishi Lancer Evolution X (`lancer`, `Downloads/Lancer+Evolution+model.obj`
  + `lancer evolution textures.rar`): analyzed first - Blender 2.78 OBJ
  export ('Lancer Evolution model.blend', Y-up, front +Z, left = +X, so
  FBX export lands FL at Unity -X), 53 objects, 182,530 verts, 357,519 tris,
  no MTL in Downloads (rebuilt `Lancer Evolution model.mtl` next to the copy
  in `Models/sources/lancer/`). Two studio objects ship in the OBJ and are
  removed: `Círculo_Círculo.001` (16.54-unit sky sphere, 2,304 tris) and
  `Plano.000_Plano.003` (backdrop card, 18 tris). Car only: 1.66 x 1.26 x
  3.68 units, wheels at z = +0.87 / -1.30, track half 0.62, tyre dia 0.55,
  width 0.25. The rar holds one file, `textures/Untitled-1S.png`
  (1734x1323 RGBA greyscale alpha overlay, RGB max 95, mean 54, 58%
  opaque): not a colour map, unused, so no `<id>.fbm/` folder. 35 materials
  identified with highlight renders (`_preview_lancer.py`): `Materiais.002`
  paint; `Material.000` painted wing + mirror caps + antenna;
  `Materiais.022` (42,864 tris) aero lip kit: front splitter, side skirts,
  rear diffuser fins and four 21k-tri mud flaps; `vidro.001` windows and
  headlight covers; `Material.021` side-window band; `Material.008` rear
  quarter glass; `vidro.002` tail lenses; `prata_1`/`prata_1.001` badges,
  grille chrome and exhaust tips; `cinza.001` hood vents + bumper inserts;
  `preto` window trim; `Material.010` 24.8k-tri grille housing + cowl;
  `Material.009`/`Materiais.001` grille meshes; `Materiais.005` rear
  diffuser + underbody. Wheels per corner (raw 17,648 tris): tyre one
  object per corner 3,584 tris, rim two axle-pair objects 4,688, brake
  disc axle-pair 5,088 (`Materiais.021`), hub parts 4,288; axle-pair
  objects are split at the centreline (x = -0.12) into per-corner halves;
  the two axle shafts (`aaaa.*`) stay on Body.
  Converted with the new `Tools/import_car_lancer.py` into
  `Resources/Models/lancer.fbx` (Body 124,307 tris + four wheels
  `Wheel_FL/FR/RL/RR` 10,083 tris each = 164,639 tris from 357,519 raw;
  Collapse: body pieces > 30k -> 40%, mud flaps 21.4k -> 3,000 each, disc
  5.1k -> 1,400, hubs 2.9k -> 800 / 716 -> 500 / 636 -> 400, rims
  2.6k -> 1,800 and 2.0k -> 1,600, tyres kept at 3,584). 14 PBR materials
  (`Paint_White`, `Glass_Window`, `Lens_Clear`, `Lens_TailRed`,
  `Lens_Reverse`, `Lens_Amber`, `Lens_BrakeRed`, `Chrome_Trim`,
  `Plastic_BlackTrim`, `Plastic_Grille`, `Plastic_Carbon` = lip kit + mud
  flaps, `Wheel_Tyre`, `Wheel_Rim_Alloy`, `Brake_Rotor`). Scaled to 4.50 m
  (2.02 x 1.53 m incl. mirrors; body 1.82 m), wheelbase 2.65 m, tyre
  0.67 m. Wheel profile Track 1 / Width 0.90 / Diam 0.98 / Inset 0.03
  (raw centre 0.735 front / 0.752 rear, half width 0.155, radius 0.339,
  outer 0.891/0.907 vs body 0.912 in band). `lancer.fbx.meta` has
  `isReadable: 1` (like civic/trueno) so `BodyHalfWidthBetween` reads body
  vertices in the player build. Catalogue id `lancer` in `cars.json`
  (Mitsubishi, Legendary, 120,000 cr, rally, AWD, 406 Nm, 5-speed
  3.538/2.045/1.387/1.026/0.757, final 4.529, 1,560 kg); added to
  `TargetLengths`, `WheelProfiles`, `ExhaustVerify.FindDef` FBX list and
  `KareraSceneSetup.VerifyModels`. VerifyModels log: `VERIFY lancer:
  radius=0.28 boundsSize=(1.74, 1.30, 3.83) wheels: FL(-0.63, 0.28, 1.13)
  FR(0.62, 0.28, 1.14) RL(-0.63, 0.28, -1.11) RR(0.63, 0.28, -1.11)`.
  Re-convert with
  `blender --background --factory-startup --python Tools/import_car_lancer.py
  -- --src Models/sources/lancer/Lancer_Evolution.obj --id lancer --length 4.50`.
  Preview helper (not needed for the game): `Tools/_preview_lancer.py`
  renders an OBJ/FBX car pack in Cycles CPU (clay / per-material / highlight
  modes) to classify parts before assigning materials. Blender Cycles
  previews of the converted FBX: white body, dark glass, black grille,
  dark diffuser/lip kit, red tail lenses, silver rims (log in
  `Temp/karera/lancer/convert.log`, `fbx_preview.log`). Player build
  `build1.log` -> `Build Finished, Result: Success.`; in-game on Intel UHD:
  `-car lancer -cell 12,8` 59 FPS and `-car lancer -tile C1` 60 FPS, car
  sits on the road with wing, lights, diffuser, mud flaps and exhausts
  visible; Player.log has no exceptions. Traps: `-car <id>` is applied AFTER
  `GoMenu()`, so the menu showcase still shows the saved car (the lancer
  appears in Free Drive / race); the log line `Not allowed to access
  vertices on mesh 'Body'` at boot comes from the saved menu car `rx7`
  (`isReadable: 0`), not from `lancer` - keep `lancer.fbx.meta`
  `isReadable: 1` and reimport it if the meta is edited by hand (Unity only
  reimports the FBX when the import settings change).
- **Map readability pass (Dec 2026)**: user asked to improve the in-game
  racing map so it is beautiful and the lines are clear and readable (web
  check: SuperTuxKart track fundamentals, mini-map UX notes - strong
  contrast between the route and its surroundings, low-saturation base map
  with high-saturation markers, clear line-weight hierarchy, legend).
  Changes: `FullMapMapStyle` palette darkened the base map (background
  9,13,18; park/water/building lower saturation) and raised the road class
  contrast (sand 202,194,174 / sky 126,196,255 / teal 42,228,198 / amber
  255,182,58), route pink 255,96,150 with near-black casing 28,6,16;
  `PaintFullMapOverview` dilates road classes 3/3/5/9 px (main road 4-lane
  heaviest), route casing/inner 3.6/2.1 px (local minimap 3.4/2.0 px) and
  larger start/finish discs; `Karera/RoadSkin` lane paint widened and
  brightened (edge 0.075 half-width inset 0.16 m, yellow centre 0.088,
  dashed white 0.075, dividers 0.072; white 0.96/0.96/0.93, yellow
  0.98/0.82/0.20); legend sub-line names the pink route.
- **Chase camera slope / terrain techniques** (fixed 2026-12-17; a flat
  yaw-only rig behind a downhill car left the camera at car-roof height while
  the uphill road rose behind it, so the car blocked the view / camera clipped
  the slope):
  1. *Slope-aligned rig pitch (pitch follow, no roll)*: build the camera
     position from the delayed yaw rotated by the car/road grade around the
     camera-right axis (`RigRotation`). Pitch = `atan2(-forward.y, horizontal)`
     from the car's rigidbody forward (which follows the road), smoothed
     exponentially (`PitchFollowRate` 6/s) and clamped ±35° so tumbles cannot
     flip the rig. On a descent the fixed-radius orbit swings up-behind the car
     along the uphill slope and the view tilts down the road; the car keeps the
     same screen framing. Roll/bank is deliberately ignored so the horizon
     stays level. On flat ground pitch=0 → identical to the flat orbit.
  2. *Ground / boom clearance (spring-arm terrain clamp)*: sample the ground
     with `Physics.RaycastNonAlloc` filtered to `SurfaceGrass`/`SurfaceDry`
     colliders only (buildings/water never lift the camera) at the desired
     camera XZ and at two points along the car→camera boom (s = 0.68, 0.38).
     Lift the camera vertically so the camera is ≥0.30 m above the ground and
     the sight-line clears every boom sample by ≥0.22 m: `reqY = lookY +
     (groundY + clearance - lookY) / s`. Only Y changes (fixed orbit XZ, no
     pull-in/zoom); lift snaps up immediately to never clip a crest and eases
     back down at 5/s.
  3. *Kept techniques*: exponential delayed yaw follow + drift travel-direction
     blend, constant horizontal orbit radius, speed-only FOV zoom, look target
     at the car beltline (0.25 m), trauma shake decay. CameraVerify covers
     `C.chase_delay_follow` (flat radius/yaw lag), `E.slope_follow` (18° grade
     eased pitch + framing) and `F.slope_ground_clearance` (hill block under
     camera lifts Y with XZ fixed).
- **Car physics follows the car size** (fixed 2026-12-17; a 0.2625x body with
  1:1 physics felt too fast and its 940 kg mass on 8.4 cm wheels with ~146 kN/m
  springs rode wobbly/bumpy): `VehicleController.worldScale` (= `CarScale`,
  set by `CarVisualFactory` before `ApplyDef`) is the single hook for
  dimensional scaling:
  1. *Speed* x L: `_topSpeedLimit`, nitro, powertrain gear spread
     (`ConfigureFrom(..., speedScale)`), drift-speed window, reverse window,
     stuck thresholds, chase-camera speed thresholds. Car-lengths/second now
     match a full-size car; a 220 km/h catalogue car tops out at ~57.6 km/h,
     which also matches Google-Maps driving times across the real-size map.
  2. *Mass* x L³ (volume): spring/damper/anti-roll/ESC/brake numbers all
     derive from `massKg`, so they become dimensionally sane automatically
     (940 kg -> ~17 kg). WheelCollider `mass` scales too (Unity's 20 kg
     default would outweigh the car).
  3. *Springs/anti-roll* x L² (N/m), with a compression floor so the ride
     frequency is ~3 Hz and `damperRatio` 1.40 (overdamped - no heave ring).
     `wheelDampingRate` x L⁵ (inertia-like Nm·s/rad).
  4. *Powertrain torque* x L⁴ so wheel force / mass (acceleration, traction
     cap margin, engine-brake decel) is scale-invariant.
  Map data is untouched: `fullmap.bytes` unchanged, OSM accuracy checks
  unaffected. Parked traffic uses the same visual scale.
- **Powertrain + dash techniques** (2026-12-17; the miniature's speedo read
  tiny world numbers and the gearbox was 6 derived ratios with a sine curve
  and instant shifts):
  1. *Real drivetrain data per car* in `cars.json` (mirrored by `CarDef`):
     `engineTorque` (peak Nm), `finalDrive`, `gearRatios` (1st..top, real
     gearbox), `peakTorqueRpm`, `peakPowerRpm`. `CarTuningVerify D.gearbox_data`
     gates the shape (ratios strictly decreasing, idle < peak torque < peak
     power < redline).
  2. *Engine model*: normalized torque curve smoothstepped through idle
     (~0.55), peak torque (1.0), peak power (T = Tpk*rpmT/rpmP by P = T*w) and
     redline (~0.9 of the peak-power value), fuel-cut limiter above redline.
     Wheel torque = T * gear * final * efficiency (0.88) - no magic fudge.
  3. *Timed shifts with torque cut*: upshift 0.22 s, downshift 0.35 s,
     0.55 s dwell; during the cut the rpm display follows the target gear
     (downshifts read as a blip). The auto shift map uses hysteresis
     (upshift rpm lerps 2200..redline-150 with throttle, downshift at 0.62x)
     plus kickdown (high throttle, low rpm, drops a gear).
  4. *Dash speed is scale speed*: `VehicleController.DisplaySpeedKmh` =
     world km/h / worldScale - the physics stays miniature (map-accurate)
     but the speedo reads the car's own-scale numbers (219 km/h instead of
     58) so the odo is precise to the car. The AE86 needle sweep maps
     0..`DisplayMaxSpeedKmh` (top speed + nitro, rounded to 20) instead of a
     hard 180, and the garage card lists torque@rpm, redline, gear count and
     final drive.
- Kit street furniture (benches/lights) around town plazas, cleared with
  `Free(...)` and merged into the same batch.

### Brainstorm - hills & player scale for per-tile agents
- Google-Maps-vs-DEM spot checks per tile: compare the hillshade ridge lines
  against Google Maps satellite (forested slopes vs cleared valley patches)
  and keep the forest/rock palette matched to that tile's land cover.
- Cliff/terrace detail: optional per-tile limestone/rock outcrop meshes on
  the steepest 35-50 deg faces, anchored to the same DEM band (no collision
  needed beyond simple slopes).
- Ridge-top tree lines: seed extra canopy clusters along the high-ground
  shoulder in highland/ridge tiles using `hillSteep` to scale density.
- Small-world scale guard: the 1:1 car data stays in `CarVisualFactory`
  (AE86 4.21 x 1.63 x 1.34 m, Civic FK8 4.56 x 1.88 x 1.43 m) but is drawn at
  0.2625x (0.375x reduced 30%); chase camera (0, 0.70, -2.25) m / look 0.25 / hFOV 100 (slope-follow
  + ground/boom clearance, see chase-camera section above). Road length
  stays OSM-accurate while widths draw at 0.36x and props at 0.20x;
  buildings stay 1:1 (the user explicitly asked not to touch them).
- Optional 140-260 m far-LOD hill skirt/proxy if the fog end is ever pushed
  past 4.2 km; budget one new draw call only.

## Scenic Vista pass - beautiful scenery research + implementation (Dec 2026)

User request: search the web for beautiful graphic essence and techniques,
focus on beautiful scenery, research and implement. The pass reuses the
existing runtime (no new packages, no new render features, no new per-frame
passes; only the procedural sky shader gained a low-sky branch) so the Intel
UHD 60 FPS budget holds.

### Web research summary (sources at the end)
- **Aerial / atmospheric perspective**: distant terrain fades toward the pale
  colour of the sky at the HORIZON (not the deep zenith), layer by layer:
  far = paler, bluer, lower contrast; near = darker, richer, more saturated.
  Fog colour must match the horizon haze. (runevision; 80 Level)
- **Gradient sky + horizon haze + tonemapping** carry the feeling of air in an
  outdoor scene even without volumetric fog. (Unity blog - atmospheric
  environments on a budget; Unity Learn - Creating Believable Visuals)
- **Value / hue grouping**: unimportant environment elements (foliage) should
  sit in the same contrast family as the terrain; neon accents pull the eye
  away from the car and road. Check a grayscale copy: if one bush or tree
  pops much brighter than everything else, lower its tint instead of adding
  detail. (Zesix - Illine; 80 Level - game backgrounds)
- **Stock URP linear distance fog** is a few instructions per pixel and is
  safe on weak GPUs; height / volumetric fog is a separate, costlier pass.
  Keep linear fog and put the layering into vertex colours and sky
  silhouettes. (DevForge - Unity fog in URP; Kronnect; Unity URP perf guide)
- **Terrain readability from value structure**: warm lit slopes vs cool
  shade, broad light/shade passages, darker forest floor, rock strata, field
  patchwork, contact AO - all baked into vertex colours at zero runtime
  cost. (LogRocket - Unity Terrain; 80 Level)

### What changed

1. **Palette + fog** - `Assets/KareraSpec/Resources/Data/tracks.json`
   (fullmap palette): `sky` 0.32/0.48/0.62 -> **0.15/0.37/0.68** (deeper
   azure zenith), `fog` 0.78/0.83/0.84 -> **0.63/0.77/0.89** (pale blue
   horizon haze). The palette also feeds `KareraLighting` (trilight ambient,
   warm sun) and the sky material. `GameManager.StartRace`: fog start 220 ->
   **280 m** (near valley sharp, far haze unchanged; end 4200 m), cloud
   coverage 0.60 -> **0.52**, cloud scale 0.95 -> **0.88**, `_CloudColor` =
   warm white (1, 0.98, 0.95). `LightingVerify` A/B still pass (sun r>=g>=b;
   ambient sky > equator > ground brightness bounds).

2. **Sky shader** - `Assets/KareraSpec/Shaders/KareraSkyClouds.shader`
   (no new properties, so `HorizonVerify.A.shader_props` is untouched):
   - Cloud form: dense cores stay warm-white, thin cloud edges take a cool
     sky-tinted grey, sun-facing cores get a warm rim (`sdAmt`), zero extra
     fbm samples.
   - **Two layered mountain silhouettes** on the horizon, evaluated only when
     `dir.y < 0.30`: 2-octave ridged value noise in azimuth space. Far layer
     `lerp(_Horizon, _Zenith, 0.30)` at 2-7 deg elevation; near layer
     `lerp(_Horizon, _Zenith, 0.52) * 0.90` at 1-5 deg; AA width 0.0035 in
     `dir.y`. The existing haze band runs afterwards so ridge bases melt
     into the horizon. The sky dome is camera-parented and world-aligned, so
     the ranges stay fixed in azimuth like distant relief.

3. **Far collar ranges** - `BuildFullMapFarTerrain` (`TrackBuilder.FullMap.cs`)
   - Before: outside the map bounds the collar lerped the edge DEM to the
     floor over 0.6-3.2 km (flat green up to the fog line).
   - Now: the edge DEM continues into domain-warped ridged fBm ranges:
     `farH = floor+40 + 60 + 1000*ridge`, `ridge = clamp01(0.68*r1 + 0.32*r2)`
     with `r1 = RidgedFbm(warped x*0.00075/m, 4 oct)` and
     `r2 = RidgedFbm(x*0.0016/m, 3 oct)`. Ramp is 0 at 100 m outside the
     border and full at 1600 m; the range settles back to the floor only at
     the outer rim (4.3-6 km out, past the 4.2 km fog end). Same mesh and
     draw call (140x171 verts, 47,260 tris); inside vertices stay sunk
     `SINK = 120 m`. Log: `TrackBuilder: fullmap far terrain 140x171 verts,
     47260 tris, collar 6000 m, ranges peak=1023 m (floor 66 m)`.
     Vertex colours come from the same `FmTerrainColor`.

4. **Terrain palette** - `FmTerrainColor` (`TrackBuilder.FullMap.cs`,
   linear values consumed by `Karera/Lite` -> ACES -> sRGB):
   - Natural greens: grass low (0.048, 0.112, 0.036) -> sunlit olive meadow
     (0.112, 0.190, 0.058); forest floor (0.013, 0.044, 0.022); highland
     (0.020, 0.056, 0.028)..(0.044, 0.092, 0.046); OSM forest tint
     (0.014, 0.048, 0.024).
   - **Warm meadow drifts**: `FmNoise(x*0.0019, z*0.0019)` gold-olive
     (0.150, 0.176, 0.060) at 42 % on open low/mid ground - a warm
     counterpoint to the cool shade.
   - Lowland field patchwork: rice / pasture / dry-field
     (0.198, 0.170, 0.066), patch threshold 0.46-0.64, 72 % blend.
   - Rock strata: (0.145, 0.134, 0.118)..(0.360, 0.328, 0.272).
   - **Aerial altitude cooling**: high ground / cliffs lerp 45 % / 25 %
     toward (r*0.88, g*0.97, b*1.12).
   - **Baked cloud dapple**: shade multiplier 0.86..1.08 from an ~1.1 km
     noise (`FmNoise(x*0.00085, z*0.00085)`): broad light/shade passages
     give the hills painterly volume.
   - All of this is vertex colour -> zero runtime cost.

5. **Foliage harmony**:
   - `KareraFoliage.shader` rgb lift x(1.18,1.30,1.12) -> **x(1.08,1.23,1.04)**.
   - `PlantsKitFactory.AtlasLeafMat` tint (0.92,0.99,0.86) ->
     **(0.68,0.82,0.62)**; `GrassZipMat` tint (0.92,0.98,0.86) ->
     **(0.72,0.85,0.60)**.
   - `GrassPackMat` blade lift `_mat.color` (1.25,1.35,1.10) ->
     **(1.12,1.25,1.04)**.
   - `NaturePackFactory` green material colours + proxy leaf palette cooled
     ~20 % (green_1 0.17/0.34/0.14 etc.).
   - **`Resources/Textures/PlantsKit/PlantsKitAtlas.png` retinted** by
     `Tools/retint_plants_atlas.ps1` (one-shot on the original 2048 px
     atlas): non-transparent pixels with HSL hue 50-100 deg, sat >= 0.28,
     light >= 0.32 (306,488 of 1,024,099 opaque pixels = 29.9 %, avg hue
     81.5 deg) are shifted 70 % toward hue 112 deg (green), sat x0.90,
     light x0.86; alpha and all other pixels untouched. This removes the
     neon-lime leaf tiles (the tint alone cannot add blue to yellow-green
     albedo). Do not rerun the script on the shipped atlas (it would retint
     a second time).

### Verification (this pass)
- Player builds: `build_scenery1.log`, `build_scenery2.log`,
  `build_scenery3.log` -> `Build Finished, Result: Success.` (no `error CS`,
  no `Shader error`).
- In-game captures (`-car civic -cell ...` / `-tile ...`, desktop 1536x960,
  HUD FPS at capture, Intel UHD, log in `Temp/karera/scenery/`):
  - cell 12,8 (E2 ridge road): baseline **57 FPS**, final **59 FPS**. Baseline
    crop: pale grey sky, neon-lime trees, uniform bright green hills. Final:
    blue sky with rim-lit clouds, deeper varied greens, olive meadow patches,
    foliage in one green family. Tree-region mean RGB (same 290x240 crop,
    full-res): baseline (135,163,85) -> final (85,140,101).
  - cell 18,5 (start straight): baseline **57 FPS**, final **58 FPS**. Final
    shows two layers of hazy blue ranges at the horizon, blue sky with soft
    warm-white clouds, green hills with lighter cloud-dapple patches.
  - tile C1 (highland): final **60 FPS**; open vista with layered blue
    ranges above green hills.
- `Player.log`: `TrackBuilder: fullmap far terrain 140x171 verts, 47260
  tris, collar 6000 m, ranges peak=1023 m (floor 66 m)`; no exceptions in the
  capture runs.
- `HorizonVerify.RunAll`: **PASS 4/4** (`A.shader_props`, `B.horizon_hills`,
  `C.far_collar_mesh`, `D.far_collar_setup`); log `verify_horizon.log`.
- `LightingVerify.RunAll`: **PASS 6/6** (`A.sun_warm`, `B.ambient_gradient`,
  `C.apply_ambient`, `D.sun_apply`, `E1.probes`, `E2.cell_vertex_colours`);
  log `verify_lighting.log`.
- Not viewed: the whole-map overview screen, the lobby/garage after the
  atlas retint, and night/rain states (rain toggle unchanged).

### Rules / traps for next agents
- Distant layers must step lighter + bluer + lower contrast with distance.
  Never make the far layer darker than the near layer.
- Fog colour = pale sky-horizon colour, not the zenith. After a palette
  change recheck `LightingVerify.B.ambient_gradient` (sky > ground > 0.04;
  equator between 0.8*ground and 1.25*sky brightness) and `A.sun_warm`.
- Do not add volumetric fog / SSAO / extra render passes for scenery on the
  Intel UHD budget. Bake depth cues into vertex colours (terrain shade,
  dapple, meadow drifts, altitude cooling) and reuse the sky dome + collar.
- Keep foliage in the terrain's contrast family. If a tree glows neon,
  lower its tint/retint its atlas tile; do not brighten the terrain to match.
- Sky silhouette cost: only the `dir.y < 0.30` branch (4 extra vnoise calls)
  plus the cloud recolour; recheck HUD FPS on Intel UHD after any sky edit.
- Far collar ranges live strictly outside the map bounds (inside vertices
  stay sunk 120 m, never poke through streamed cells); ramp starts 100 m
  outside the border; outer fall 4.3-6 km stays past the 4.2 km fog end.
- The `PlantsKitAtlas.png` retint is already applied; rerunning
  `Tools/retint_plants_atlas.ps1` on the shipped atlas compounds it.

Sources:
- https://blog.runevision.com/2025/06/notes-on-atmospheric-perspective-and.html
- https://unity.com/blog/how-to-create-atmospheric-environments-on-a-budget
- https://learn.unity.com/course/graphics/tutorial/creating-believable-visuals
- https://www.zesix.com/2021/11/02/creating-illine-a-stylized-environment-in-unity-urp
- https://80.lv/articles/creating-breathtaking-game-backgrounds
- https://devforgeunity.com/unity-fog-urp
- https://kronnect.com/company/blog/fog-in-unity-urp-complete-guide
- https://docs.unity.com/en-us/engine/6000.7/manual/render-pipelines/universal-render-pipeline/introduction/configure-for-better-performance
- https://blog.logrocket.com/easy-environment-design-unity-terrain-features

## Tone mapping (Dec 2026, user spec)

Rules: AgX if available, otherwise ACES; start exposure at 1.0 and tune only
between 0.8 and 1.3; apply tone mapping once, at the end of rendering; keep
the HUD out of tone mapping.

- `KareraPostFx.ResolveTonemapper()`: `TonemappingMode.AgX` when the enum has
  it (URP 17.3 / Unity 6.7 does, with `agxContrast` 1.193 and `agxMidGrey`
  0.18 set explicitly), else `TonemappingMode.ACES`. `ApplyGrade` puts the
  mode on the profile's single `Tonemapping` component (re-applying reuses
  it, never adds a second one).
- Exposure: `KareraPostFx.GradeParams.exposure` is a linear multiplier,
  clamped to `ExposureMin` 0.8 .. `ExposureMax` 1.3; `ExposureToEv` maps it
  to URP `ColorAdjustments.postExposure` stops with `log2` (1.0 = 0 EV,
  0.8 = -0.32 EV, 1.3 = +0.38 EV). `GameManager.PostExposure` (and the
  scene value) is now 1.3 = `ExposureDefault`, the tuned value.
- Once, at the end: only the main camera has `renderPostProcessing = true`;
  the loading preview camera is `renderPostProcessing = false`; no other
  Volume or renderer feature exists; URP's default volume profile has
  Tonemapping = None; URP runs tone mapping in its single colour-grading
  pass at the end of the camera's post-processing.
- HUD: `KareraCanvas` and `LoadingCanvas` are `RenderMode.ScreenSpaceOverlay`
  and `FpsCounter` uses `OnGUI` - all drawn after the camera's post pass, so
  no tone mapping touches the HUD.
- Tuning check (E2 corn view, `-perf -teleport -2725.5,-8399.6,0.94,0.33`,
  screenshot 0..1000 x 100..560 mean luma): old ACES 0.9 EV 147-148; AgX
  1.0 = 124.1 (a bit dull), AgX 1.3 = 138.2 (bright road, sky keeps cloud
  detail, green fields) -> chosen 1.3. Dev arg `-exposure <mult>` overrides
  `PostExposure` at boot (still clamped); log line `PostFx: AgX exposure=1.3
  (EV +0.38) contrast=14 sat=20 vignette=0.2 bloom=False (weakGpu=True)`.
- Verify harness `Assets/KareraSpec/Editor/PostFxVerify.cs` updated: AgX (or
  the resolver's choice), `postExposure == log2(clamped exposure)`, clamp
  at 0.8 / 1.3, exactly one Tonemapping component after a second
  `ApplyGrade`, and `GameManager.PostExposure == 1.3`.

## Farm fields and corn (Dec 2026)

Goal: put the real farm fields of the 24-tile FullMap into the game and fill
the corn fields with the corn plant from Downloads (user request, with a
Google Maps satellite screenshot of Cordon-Diffun-Saguday-Santiago).

**Dec 2026 corn field look (user reference photos)** - the user sent three
photos: (1) a ground-level wall of mature corn (green leaves, golden tassel
tops, a golden sea of corn behind), (2) an aerial hill cornfield in Bukidnon
(straight rows following the hill, golden-brown rows with dark gaps), (3) young
corn rows on reddish tilled soil. The old 3D plant scatter is RETIRED
(`FmCornPlants = false`, kept for reference); corn fields now use
`FmCornFieldCover` (step 3c, `TrackBuilder.FullMapDressing.cs`):
- **Ground row canopy** (LOD0 + LOD1): opaque quads (`FmCornGroundQuad` 4.5 m,
  budget `FmCornGroundTris` 90k tris/cell) draped at CellY + 0.075 m over
  every corn polygon (quad centre + 3 of 4 corners inside; centre AND all 4
  corners must pass `Free` with 3.0 m road clearance). UV = world coords in
  the field row frame (rows along the longest outer edge) / `FmCornTileM`
  13.8 m tile = 8 rows x 1.725 m. Texture
  `Textures/Corn/corn_field_ground.jpg` (512, seamless) from
  `node Tools/make_corn_ground_texture.js`: golden-tan tassel belt, green
  leaves, narrow dark shadowed furrows with reddish soil (periodic value
  noise; 2x2 tile check looks continuous). Material
  `CornFactory.GroundMat()` = `Karera/Lite` + texture, per-quad vertex tint
  0.86-1.06 with warm/cool drift.
- **Crossed-card corn plants** (LOD0 only): 3 crossed quads = 6 tris per
  plant, cutout sprite `Textures/Corn/corn_plant_sprite.png` (256x512, the
  full-res Downloads stalk rendered with a pure-albedo emission material,
  `blender --background --factory-startup --python Tools/render_corn_sprite.py`),
  `CornFactory.SpriteMat()` = `Karera/Foliage` (alpha cutout 0.30, double
  sided, no shadow pass, same as oaks). Row grid 1.725 m x 1.15 m, staggered
  rows, jitter, 1.69-2.10 m stalks, cards 1.3x wider than the sprite aspect,
  clearance `Free(3.5, 1.2, 1.2, 2.0, ny 0.80)` (hill slopes up to ~37 deg),
  budget `FmCornCoverTris` 300k tris/cell (50k plants). Cells with more row
  grid than the budget thin by an integer stride on both grid axes (rows stay
  rows): cell 11,10 stride 3 = 15.7k plants / 121k tris; cell 6,12 stride 2
  = 17.4k / 117k tris.
- Terrain colour corn is now the warm dry golden-olive (0.185, 0.145, 0.060)
  so LOD2+ fields (no textured overlay) match the near canopy.
- Log: `TrackBuilder: corn cover cell ci,cz lod=0 polys=.. groundQuads=..
  plants=.. stride=.. tris=..` (first 8 cells). Traps found live: (a) a road
  can cut straight through an OSM field polygon (D1 tile, field 17,541 m2) -
  the overlay at +0.075 m sat above the road skin (+0.045 m) and hid the road;
  fix = Free test on the quad centre AND all 4 corners at 3.0 m road
  clearance (cards 3.5 m); (b) a straight top-down render of the real stalk
  geometry shows bare soil (narrow leaf strips), so the canopy tile is
  painted procedurally, not rendered.
- Measured (Intel UHD, Dec 2026): tile E2 corn cell 11,10 (`-perf -teleport
  -2725.5,-8399.6,0.94,0.33`): 59.6-60.0 FPS, 3 corn LOD0 cells ~120k corn
  tris each; tile D1 hills (`-perf -teleport -5770,-7392,0.94,0.33`, 4 corn
  LOD0 cells): 59.4-59.8 FPS, one 54.6 window with a 366 ms cell rebuild.
  Screenshots `corn3_e2.png` / `corn4_d1.png` (temp karera folder): golden
  rows up the hillside, corn cards at the field edge, road clear after fix.
- Internets methods used: NVIDIA GPU Gems 2 ch.1 (batch all billboards into
  one vertex/index buffer per cell = one draw call), card-grass notes
  (jittered grid, one quad per clump, density from spacing), TriAevum grass
  card LOD doc / Nucleon landscape grass (card tiers, camera-facing only near,
  impostors far), Unity 'Rendering at scale' (merge meshes, impostors).
  Chosen mix: merged opaque ground canopy everywhere + merged cutout cards
  near, no per-plant GameObjects, no shadow pass.
- Per-tile corn coverage (corn fields / area / cells with corn): D1 242 /
  901 ha / 87; E2 88 / 894 ha / 84; E1 190 / 466 ha / 77; D2 60 / 436 ha /
  56; F2 21 / 424 ha / 47; F3 9 / 155 ha / 18; F1 32 / 99 ha / 25; E3 3 /
  39 ha / 8; D3 3 / 28 ha / 8; C2 3 / 13 ha / 6; B3 6 / 6 ha / 3; B2 2 /
  3 ha / 2; C1 3 / 3 ha / 3; B1, C3 1 each. Total 664 fields, 34.7 km2,
  301 cells; all covered by the same cell builder, no per-tile code.

**Earlier note (still true): the old 3D plant scatter is OFF.**
`FmCornPlants = false` in `TrackBuilder.FullMapDressing.cs` skips the old
260-tri `corn field cell` step (and the `CornFactory.GetVariant()` load in
boot); the editor palette entry `Corn/corn_plant` and the old code remain.

### Which areas are farm fields / corn fields
- Source of farm fields: OSM `landuse=farmland` (closed ways + multipolygon
  relations) in the cached XML extracts `%TEMP%/opencode/osm_A1..F4.xml`.
  `Tools/extract_fullmap_farmland.js` projects them with the same constants
  as `verify_fullmap_osm.js`, simplifies rings (2.5 m), drops fields
  < 400 m2, reads the tile DEM from `Resources/Data/fullmap.bytes` (KFM1:
  mean elevation / mean slope per ring sample) and the road triangle
  distance grid, and writes `Resources/Data/fullmap_farmland.json`
  (`kinds: ["corn","paddy","farmland"]`, per poly `k,e,s,a,o,h,hc`).
- Result (refined Dec 2026): **1,869 fields, 134.7 km2** - paddy 808 /
  83.3 km2, farmland 397 / 16.7 km2, corn 664 / 34.7 km2; about 301 cells
  (650 m) contain corn fields. Most fields are in the Cagayan valley floor
  (tiles C2-C4, D1-D3, E2-E3, B2-B3); tiles A4 and F4 have none.
- OSM has **no corn/maize crop tags** in this area (one `crop=rice` way
  only). The corn / paddy split is therefore a documented terrain rule:
  - `corn`: mean elevation >= 150 m AND mean slope <= 22 deg. This is rainfed
    upland corn: flat upland plains, rolling hills and hillside / mountain
    fields. It covers 135 fields of 10.2 km2 at 250 m or more (up to 550 m)
    in tiles B1, B2, C1, C2, D1, D2, E1, E2, E3, F1, F2, F3 (the D1, E2,
    E1, D2, F2 clusters are the big ones).
  - `paddy`: `crop=rice` OR (mean elevation < 150 m AND mean slope <= 4 deg)
    (flat irrigated valley floor).
  - `farmland`: every other farmland field: lowland fields outside the flat
    paddy band (valley floor 4-12 deg, 16.2 km2) and very steep plots
    > 22 deg (~0.5 km2). No corn there.
  - Evidence for the 150 m / 22 deg rule: NVSU Research Journal (2016)
    reports Quirino corn mostly on sloping land (province > 2/3 slopes over
    18 %); DA Yellow Corn Roadmap lists upland sloping and rolling-to-hilly
    corn agro-ecologies (hilly = 16-32 % slope, about 9-18 deg); PSA calls
    corn land "upland - elevated lands, between hills, hillsides". The old
    rule (elev >= 165 m, slope <= 12 deg) left those hillside corn fields as
    plain farmland and left upland fields 150-165 m unclassified.
  - Check picture: `node Tools/...` style raster (temp script
    `farmmap.js`) draws paddy mint, corn yellow, farmland lime over the DEM:
    paddy fills the flat valley floor, corn covers the south-west uplands and
    hill fields, farmland sits on the lowland margins.
  If real crop data ever arrives, replace the rule in the extractor (or add
  an override list) - do not scatter corn by hand.

### In game
- `FullMapFarmland.cs` (mirrors `FullMapForests.cs`): loads the JSON into
  per-tile lists; `KindAt(x,z)` (lowest kind index wins: corn > paddy >
  farmland), `CornAt`, `OverlapsRect`, `QueryRect(x0,z0,x1,z1,kind,list)`,
  `Inside(poly,x,z)` (outer minus holes). Logs `FullMapFarmland: 1869
  fields, 134.7 km2 across 24 tiles (...)`.
- Terrain colour: `FmTerrainColor` (`TrackBuilder.FullMap.cs`) lerps 66 %
  to the crop colour inside every field polygon (all LODs + far collar):
  paddy (0.068, 0.158, 0.052), corn (0.185, 0.145, 0.060) warm dry
  golden-olive, farmland (0.090, 0.132, 0.050). So field parcels read from
  the air and at LOD2+ where the textured canopy overlay is out of range.
  Inside a field
  `fieldMask` damps the rock overlay (x 0.28) and the cool altitude shift
  (x 0.35) applied after it, so corn fields on hill and mountain slopes keep
  their crop colour instead of turning grey rock.
- Corn plant asset: Downloads `corn_plant.rar` (Rar5) -> Open3DModel
  `10439_Corn_Field_v1_L3` (despite the name it is ONE 1.88 m stalk with
  42 loose leaf/cob/tassel strips, 52,096 tris, 1024^2 diffuse atlas,
  Z-up cm, staged in `Models/sources/corn/`). `Tools/import_corn.py`
  (Blender) converts cm -> m, puts the root at the origin, decimates
  (collapse) to 260 tris and exports `Resources/Models/Corn/corn_plant.fbx`
  (Y-up, base Y=0) + `Resources/Textures/Corn/corn_plant_diffuse.jpg`.
  Rerun: `blender --background --factory-startup --python Tools/import_corn.py`
  (`-- --tris 260` to retune; 170 tris starts to look like a stick).
  The FBX .meta is `isReadable: 1` (FmTexAddOak reads the mesh).
- `CornFactory` (`PackFactories.cs`): one `PineVariant`, material
  `CornPlantMat` = `Karera/Foliage` (double-sided, no shadow pass, opaque
  atlas so the clip never cuts), tint (0.74, 0.90, 0.46) pulls the dull
  olive atlas to fresh corn green, `_FillLight` 0.55.
- Placement: `AddFmDressing` step 3c (`TrackBuilder.FullMapDressing.cs`),
  LOD0 only. Per cell: `FullMapFarmland.QueryRect` corn polygons -> row grid
  in the field's own frame (row axis = longest outer edge), rows 1.70 m
  apart, plants 1.15 m apart in the row, alternating rows half a step
  offset, hash jitter, `Free(2.6, 1.2, 1.2, 2.0, slope ny 0.84)`, snap to the
  cell terrain grid `CellY - 0.02`; scale 0.92-1.12 (1.73-2.10 m stalks),
  yaw = row yaw +-12 deg, tint 212-255 jitter. A 6 m road-distance chamfer
  field (`_fmCornRd`, road nodes + 2 passes) prunes candidates before any
  polygon test and orders them nearest road first; fields with no road
  within 45 m fall back to a uniform `FmRng` scatter. Capped at **240k tris
  per cell** (923 plants) so the road frontage is filled in full rows. Log:
  `TrackBuilder: corn field cell ci,cz polys=.. candidates=.. plants=..
  tris=..` (first 8 corn cells); `-perf` line had a `corn=` sub-phase
  (removed with the OFF flag).
- Measured (Intel UHD, Dec 2026): standing in corn cell 11,10 (`-perf
  -teleport -2725.5,-8399.6,0.94,0.33`, 4 corn cells loaded): 59.8-60.0 fps,
  p99 16.7 ms. `-perf -tour 40` windows after boot: 56.4-59.8 fps (one corn
  cell rebuild window 56.4, max 116.7 ms). Corn sub-phase: 47-60 ms for a
  full corn cell (923 plants emitted into the FmTex batch; `texfin` grows to
  ~40-49 ms because the cell mesh now has ~240k more tris). First try with
  a 9 m `FmTriGrid` nearest-road query cost 138 ms (bucket lists grow with
  the pad) - do not use a padded triangle grid for per-plant distances.
- Visual check (screenshot at cell 11,10, tile E2, 06:13): corn rows of
  1.8-2 m stalks on the right of the road in front of the olive tilled field
  colour; HUD 60 FPS. Not viewed: paddy fields on the ground, and corn
  rows from the air at close range in the player (see map editor check).
- Map editor live check (Dec 22, `KareraSpec.exe -mapEditor`, tile E2 via
  the map overlay `M`, camera (-2712, -10044, h 240)): from the air the corn
  fields of cells 11,8 / 11,7 are the olive-brown terrain colour; the 1.8 m
  stalks at 180 m+ read as specks (no MSAA; the runtime rows appear only at
  LOD0 and close). Placing with tool 3 (`Corn/corn_plant` in the palette)
  works: 6 objects on cell 11,8 (e.g. (-2877, -9964)); the 2 nearest (~15 m)
  show upright textured stalks with tassels, but thin and pale: `FmEditMat`
  folder `Corn` matches the name `plant` and turns on `_ALPHATEST_ON`, so
  the leaf quads are cut away (runtime `CornFactory` rows keep full quads).
  Ctrl+Z x6 -> `Nothing to undo.`, `Map 0 objects`, Undo 0 / Redo 6; F5 ->
  `fullmap_edits.json` stays empty (assets copy and `Builds/KareraSpec/
  KareraSpec_Data/StreamingAssets/` copy both `[]`). Paddy from the air
  (tile C3, camera (2426, 109, h 147), 1492 ha paddy): fields show as plain
  green patches close to the grass colour - paddy vs. plain grass is hard
  to read from high above. Editor FPS is 60 after cells settle (~15 s at
  1 FPS while rebuilding); the HUD reads 0-2 FPS when the window is not in
  front (app pauses in background).
- Dev probe: `-teleport x,z[,fx,fz]` (GameManager) enters Free Drive and
  parks the car on the nearest FullMap road to (x,z) facing (fx,fz) - used
  with the screen capture script to look at a chosen corn field; logs
  `DevTeleport: x,z -> x,y,z fwd=fx,fz tile=..`.
- Map editor: `Corn/corn_plant` is in `fullmap_editor_models.txt` and
  `Textures/Corn/corn_plant_diffuse` in `fullmap_editor_textures.txt`;
  `FmEditMat` maps folder `Corn` to the corn atlas (Karera/Lite alpha-test,
  double-sided) so placed objects are textured; note the `plant` substring
  enables the alpha cutout, which makes placed corn thinner than runtime
  corn rows.
- Traps: keep the per-cell corn budget <= 240k tris (grass near tier already
  uses 640k in the vertex-colour cell mesh; Intel UHD must stay 60 FPS).
  Corn is LOD0 only - LOD1/2 fields are terrain colour only, so a corn
  field never pops to 3D plants past 520 m. `FmTexFinish` still uploads the
  FmTex mesh non-readable; corn uses the shared `FmTexAddOak` flat cache.

### Map editor terrain sculpt brush (Dec 2026)

Web research (map-editor / sandbox terrain brushes, checked Dec 2026):
- pascalorg/editor `terrain-brush.ts`: arc-length dab spacing (stroke
  strength depends on distance moved, not mouse speed or frame rate),
  cosine-bell falloff is C1 at centre and rim (no ridge at the brush edge),
  "hold still and nothing runs away; press again to go further", flatten is
  an absolute target height.
- Facepunch s&box terrain tools (`BaseBrushTool.cs`): RaiseLower / Flatten /
  Smooth / Hole / Noise sculpt modes, stroke dirty region expanded per
  frame, heightmap snapshot at stroke start for undo.
- s&box `ExtendedTerrainTool.cs`: Terrace brushes round heights to a step
  size; Noise brush adds fractal noise; Flatten / Smooth variants.
- Doriax Engine terrain editor docs: Raise (Ctrl lowers, Shift smooths),
  Lower, Smooth, Flatten, Sharpen (inverse of Smooth), Noise, Terrace,
  Stamp, Erode, Ramp.
- Cinevva 3D brush guide: falloff kernels (smooth Hermite, linear, sphere,
  sharp, constant); Smooth = weighted neighbour average; Flatten target
  sampled at stroke start and held for the stroke.
- Unity 6/7 terrain docs + `TerrainEditUtility.cs`: brush falloff curve /
  mask, smooth verticality/radius, region edits with falloff + blend
  distance; Unity workflow advice: big low-opacity brush + noise for
  natural mountains, then smooth.

Implementation (`FullMapEditorController.cs`, build36):
- Modes: Raise, Lower, Smooth, Flatten, Noise, Terrace, Sharpen. Noise is a
  3-octave value-noise fBm (Noise size 40-600 m, default 160 m); Terrace
  pulls each node toward the nearest N-metre level (Terrace step 4-80 m,
  default 20 m); Sharpen is the inverse of Smooth (pulls ridges out);
  Flatten levels to the height sampled at mouse down (shown in the panel).
- Edge falloff: Soft (cosine bell, default), Linear cone, Plateau (flat
  62% top then smooth fade). Brush preview: outer rim + inner falloff
  shoulder ring, colour keyed to the mode. Radius 10-800 m, strength
  2-100 m/s.
- Stroke: dabs are spaced max(4 m, 0.18 * radius) along the mouse path;
  each step applies stepDist / 80 m/s of strength (max 32 steps per frame);
  holding still adds dwell dabs every 0.12 s at half rate; the first press
  applies half a step. Holding Ctrl inverts Raise/Lower. A very quick click
  (press + release inside one frame gap) also applies one dab in
  `Tool.Terrain` Update, so a click never does nothing.
- Pending-aware heights: `SculptHeight(i,j)` = `FullMapHeightAt` + the
  unflushed `_pending` delta, so repeated dabs inside one stroke compound
  and Flatten/Smooth/Terrace no longer overshoot between 0.14 s flushes.
- Pointer and feedback (Dec 2026 fix after "map editor cant raise the ground
  or any edits" / "didnt see the pointer"): the OS mouse pointer is forced
  visible and unlocked every frame in `EnsureEditorCursor()` (Update,
  LateUpdate, `OnApplicationFocus`) except while right mouse is held to look,
  and `_typing` no longer skips the cursor restore. A world pointer marker
  (white ring + orange centre dot via `_pointerRing`/`_pointerDot`, radius and
  width scaled with camera distance) is drawn on the ground at the cursor in
  every tool; Terrain adds the outer brush rim + inner falloff-shoulder ring,
  colour keyed to the mode. Ring drawing drops vertices behind the camera or
  nearer than 14 m (`DrawBrushRing` minCamDist) so the ring never fills the
  screen with huge bands, and ring width scales with camera distance.
  `EndSculptStroke` reports the total tile samples of the whole stroke (was
  the final flush's 0), logs
  `FullMapEditor3D: sculpt mode=.. falloff=.. radius=.. strength=.. samples=.. at=(x,z)`,
  and lifts the editor camera to at least 8 m above sculpted ground so a
  hill cannot bury the view.
- Small brushes (Dec 2026 fix after "cant edit the ground at 10m brush"):
  the sculpt/save grid is 25 m and `FmEditorApplyDelta` rejects patches
  under 2x2. A 10 m brush hit no grid node (or one node -> 1x1 patch ->
  returned 0). `ApplySculptDab` now uses an effective radius
  `max(radius, GridStep)` so a 10-25 m brush always touches at least the
  nearest 25 m node (worst weight 0.25 at a cell centre), and
  `PadSculptBounds` pads every patch (flush, save `BuildPatches`, undo
  `ApplySnapshot`) to at least 2x2 plus a one-node zero ring (50 m box),
  so the ~30 m tile DEM lattice always receives the edit. Saved padded
  patches also load through `ApplyFmEditorHeights` / `ApplyPatchToDelta`.
  UI shows `(one 25 m ground cell)` when the brush is under 25 m. The
  ground mesh/DEM resolution is unchanged, so a small brush makes a
  ~25-50 m bump, not 10 m detail.
- Resolution stays DEM-limited (tile DEM ~30 m, LOD0 cell grid 24 = ~27 m,
  sculpt delta grid 25 m). This pass improves brush control and shape
  variety, not mesh resolution.
- Verification (builds 36-39 `Build Finished, Result: Success.`): headless
  `KareraSpec.exe -batchmode -nographics -mapEditor -editorTest` logged
  `brush noise=True terrace=True sharpenFinite=True noiseDelta=-11.87
  snapped=180.00 ok=True`, `terrain=True`, `FULLMAPEDITOR3D TEST DONE`
  and saved `heightPatches=1`; test file removed after the run. The
  windowed (D3D11) self-test run logged `d3d11: failed to create buffer`
  (0x8007000E, out of memory) after the scripted undo/redo cell rebuilds
  and stopped before the save step; the -nographics run completed.
  Live window check with the built player (`-mapEditor`, real SendInput
  mouse): Terrain button / Raise work, Terrain drag at the start area logged
  `sculpt mode=Raise falloff=Soft radius=150m strength=20 samples=156` and
  the terrain rose (camera auto-lifted 120 -> 129 m); a quick click logged
  `samples=84`; F5 saved a 12x12 patch (maxDelta 32.22 m) and the reloaded
  editor applied `79 height samples from 1 patches` (test JSON restored to
  the clean empty file afterwards). White pointer ring + orange dot visible
  on the ground in Select and Terrain. Build 39 live check (`editor_live6`):
  Terrain + Raise drag logged `samples=235 at=(1382,-11785)`, camera
  auto-lifted 120 -> 129 m, and the brush rings now draw as thin lines (the
  giant translucent orange bands from builds 36-37 are gone); editor closed
  without saving, build copies of `fullmap_edits.json` left empty.
  Build 40 small brush check: headless self-test logged
  `FULLMAPEDITOR3D TEST brush10 samples=4 before=189.13 after=195.42
  delta=6.28 ok=True` (10 m brush at a grid-cell centre); live editor with
  the Brush size slider dragged to 10 m logged
  `FullMapEditor3D: sculpt mode=Raise falloff=Soft radius=10m strength=20
  samples=20 at=(1384,-11782)` and the status showed `Terrain updated (20
  tile samples, mode Raise).`; the right field gained a small raised bump
  and the panel label read `Brush size 10 m (one 25 m ground cell)`.
- Object placement preview and window/UI (Dec 2026): `UpdatePlacePreview`
  spawns the selected manifest model with the normal model factory, places it
  at the ground cursor and turns it to the same 15-degree camera heading used
  for placement. A thin cyan ground ring marks its footprint. The preview is
  tinted translucent cyan, has no colliders, casts no shadows and is hidden
  outside Place mode / when the cursor has no ground; changing the selection
  swaps the preview model. The player window starts at 1920x1080 windowed;
  the IMGUI scale now starts growing above 820 px so larger displays get
  larger controls, the dim text has more contrast, and the left/right panels
  fit short windows without going past their edge. Build 42 compiled
  successfully. Live check opened the 1920x1080 editor, selected `Buildings/b10`
  and showed the cyan building preview following the cursor, with its footprint
  ring and ground still visible. Build 43 lowers the preview tint alpha to
  0.20 and skips the preview's mesh colliders at creation
  (`FmEditorSpawnObject(..., preview: true)`), in addition to stripping any
  remaining colliders. Build 43 compiled and launched at 1920x1080; the
  screenshot tool timed out during this final live check, so the lighter tint
  and final interface colors were not visually confirmed.
- Traps: keep `SculptHeight` pending-aware when adding modes, or converge
  brushes accumulate stale DEM heights between flushes. Dwell dabs are
  half-rate on purpose: a stroke must not depend on frame time. Keep
  `EnsureEditorCursor` called every frame (including map overlay / typing)
  or the mouse pointer can stay hidden after a right-drag look or focus
  loss. Huge translucent orange bands over the view were the 1 m brush ring
  passing close to the camera, not a terrain bug: keep ring width small and
  clip vertices near the camera. A fast 10-20 ms click may fall between two
  12 FPS frames in a background window; use a >= 300 ms press when testing
  the IMGUI buttons with SendInput.

## Rivers and wading (Dec 2026)

### Web research (Unity river/water techniques, checked Dec 2026)
- billthedev "Stylized water in Unity" and devforgeunity/vexury.dev URP water
  breakdowns: river water reads well with a smooth water plane, Fresnel sky
  colour, a tight sun glint, shore foam and moving normal/ripple detail.
- scenario-labs `AgentWater` / livistone river docs: bake depth and flow data
  into vertex channels when a depth/opaque texture is unavailable; let flow
  follow the channel gradient (downstream tangent); build foam/depth from the
  baked depth, not from a scene-depth fetch.
- GetTideWater flow maps and Staggart river mode: flow maps scroll normals
  and foam mask along the current; a flat, constant-colour sheet reads as
  plastic. Keep the current shader procedural (no textures) for weak GPUs.
- Unity URP performance docs (verified against our `URP_Weak` asset): weak
  GPUs have depth/opaque textures off, so any water relying on those fails
  or is expensive. Avoid reflection probes, refraction and shadow fetches;
  one transparent pass with a handful of analytic waves is enough.

### What was wrong before
- `fullmap.bytes` water layer: 41,850 verts / 39,178 tris, one flat polygon
  layer. `Tools/convert_fullmap.js` overwrites every water vertex Y with
  terrain + 0.12 m; there is no channel carve. `Karera/Lite` drew it as an
  opaque blue drape in the cell mesh, which gave bright flat blue sheets /
  bumpy planar patches on slopes and across roads.

### New pipeline
- **Data / field** (`Assets/KareraSpec/Scripts/Track/TrackBuilder.FullMapWater.cs`,
  partial `TrackBuilder`): before `rawWater` is nulled, collect source water
  outer boundary edges (weld vertices on a 0.5 m grid, keep undirected edges
  used by exactly 1 triangle) -> 40,687 shore segments. After terrain
  conform / border match, sample water polygons on a 15 m lattice plus every
  triangle centroid (75,693 samples) using `FmHeightAt`; Gaussian-average
  terrain heights (radius 90 m, sigma 45 m) into a smooth local water level.
  Samples sit in a 90 m spatial hash; `FmWaterSurfaceAt(x,z)` does weighted
  IDW for level + gradient; normalized downstream flow = `-gradient`,
  `slope = |gradient|`. Log: `TrackBuilder: fullmap water field
  samples=75693 shoreSegs=40687 passable=26300 deep=11466 dry=37927
  maxDepth=9.9m summarized in 239 ms`.
- **Render**: each cell gets a separate transparent `FmWater_{ci}_{cz}` GO
  (`cell.waterGo/waterMesh/waterRenderer`) using one shared `Karera/Water`
  material (`_fmWaterMat`, created in `BuildFullMapTrack`). Water was removed
  from the `AddFmOverlay(d.water, ...)` calls at both LOD meshes. Source
  triangles are recursively subdivided: ~8.5 m base, ~1.6 m near roads at
  LOD0/1 (LOD2: 26 m / 12 m), vertex cap 26k (LOD0/1) / 9k (LOD2). Each
  vertex bakes `TEXCOORD0 = (flowDirX, flowDirZ, depthMetres, flowSpeed01)`:
  depth = `ySurf - cell terrain grid Y`; shoreline vertices (within 4 m of a
  source boundary segment, 20 m segment hash) blend down to `bed + 0.02 m`;
  vertices inside road-top triangles tuck to `roadTopY - 0.30 m` (3x3
  neighbour `roadTop` scanned into a local 24 m grid), so bridges/decks stay
  clear and water never paints over the carriageway. Dry triangles
  (`depth <= 4 mm`) are skipped. `shadowCastingMode Off`, no probes.
- **Shader** (`Assets/KareraSpec/Shaders/KareraWater.shader`, GUID
  `b7c9e1a24d3f4a6e9c8b2f1d0a5e7c93`, added to `GraphicsSettings.asset`
  `m_AlwaysIncludedShaders`): transparent URP, ZWrite Off, no depth/opaque
  texture, reflection probe, refraction or shadow fetch. Vertex depth drives
  shallow->deep colour, alpha (0.36..0.90) and shore foam (`_FoamWidth` 0.40);
  flow direction scrolls three analytic wave trains plus a noise phase warp
  (breaks up parallel bands) and a small chop wave; Fresnel sky gradient
  reads globals `_KareraWaterHorizon` / `_KareraWaterZenith` (set from
  `pal.Fog()` / `pal.Sky()` in `GameManager` race start and menu setup, with
  material fallback tint), tight sun glint (`_GlintPower` 140) and linear
  distance fog. Material colours: shallow `(0.085,0.230,0.205)`, deep
  `(0.018,0.070,0.100)`, foam `(0.82,0.90,0.93)`; `_Reflection` 0.90.
- **Wading physics** (`VehicleController.cs`): at each physics tick start,
  `UpdateWading()` queries `TrackBuilder.ActiveFullMap.QueryFmWaterAt` at the
  previous tick's grounded wheel contact XZ points and takes
  `depth = levelY - contact.y` (bridges over water are dry because the
  contact is the deck). `WadingDepthM`, `WadingFlowX/Z`, `WadingSlope`,
  `WadingCurrentMs`, `WadingThrottleCut` exposed. Current speed visual/physics
  estimate `min(2.5, 18*sqrt(slope)*depth^0.33)`. Drag after the sim step
  (in `ApplyPreStepForces`):
  `F = 0.5 * 1000 * Cd * A * |rel| * rel`, `rel = waterVel - carVel` (XZ),
  `A = 1.75 * depth`, `Cd = 1 + 5*smoothstep(0.55,0.80,depth)`; acts in all
  directions (current pushes downstream, water brakes the car). Deep water
  (`FmWaterFordDepthM = 0.72 m`): forward throttle multiplied by
  `1 - smoothstep(0.62,0.78,depth)` (zero by 0.78 m); when already reversing
  throttle is halved; nitro is disabled above 0.62 m. Shallow water stays
  passable but much slower; deep water stalls. `R` still returns to the
  road. Rain aquaplaning (`cfg.waterDepthM`) is untouched.
- **Off-road safety** (`GameManager.UpdateRaceProgress`): runs in races only;
  Free Drive has no automatic off-road return. In races the FullMap off-road
  timer/warn/instant return is paused while `PlayerCtrl.WadingDepthM > 0.05`,
  so crossing/fording a river does not trigger "Returned to the road".
  Flipped/out-of-map/fallen-through checks still apply in both modes.

### Measured verification (Intel UHD, Dec 2026, build35)
- Build: `Build Finished, Result: Success.` (no `error CS` / shader errors).
- Perf at road/river crossing 696,-2014 (`-perf -teleport 696,-2014,1,0`):
  steady windows 59.4-60.0 FPS, p99 16.7 ms (one 33.3 ms frame in one
  window), no exceptions; HUD 60 FPS. Water field build 239 ms; total water
  render cost stays inside the existing 60 FPS budget.
- Screenshots viewed: `river_final.png` (696,-2014: river right of road,
  sky-reflecting ripples, water tucked at carriageway edge) and
  `river_final2.png` (-2811,3193, shallow road-near water: wide rippled
  surface, soft bank blend, foam edge, HUD 60 FPS). Not viewed: every river/
  lake in the map, deep-water look from inside the channel, or moving flow
  in motion (still frames only).
  - Wading probe (temporary `WadeTestProbe`, removed after the run; log ->
    `Builds/KareraSpec/Logs/wadetest-probe.log`):
  - Shallow 2640,-1546: depth ~0.23 m, current ~0.55 m/s; throttle 1 from
    rest gave 8.8 km/h at 0.27 s, 9.1 km/h at 1.5 s and 19.4 km/h at 4.77 s
    (slow acceleration, still passable; dry car reaches this much faster).
  - Road crossing 696,-2014: depth 0.45 -> 0.02 m as it crossed; speed
    5 -> 35.4 km/h over 5 s (passable, slower).
  - Deep basin -4554,-11555: depth 2.15 m, `WadingThrottleCut = 1.00`,
    current capped at 2.50 m/s; speed held ~8.5-8.7 km/h (car drifts with the
    current, forward drive cut). Holding S brakes but does not select reverse
    while the current keeps forward speed above 0.2; `R` returns to the road.
  - No "Returned to the road" respawn fired while wading in the probe.

### Traps / rules for next agents
- Keep water as the separate `FmWater_*` mesh + `Karera/Water`; do not add it
  back to `AddFmOverlay` (that drapes it over road/terrain).
- `Karera/Water` must stay in `GraphicsSettings.asset` always-included list,
  with the other four Karera shaders; `Shader.Find` fails in player builds
  otherwise.
- Water stays cheap: no depth texture, opaque texture, refraction, reflection
  probe or shadow fetch (URP_Weak has depth/opaque off).
- `CollectFmWaterBoundary` must run before `rawWater[ti] = null`; the field
  build preserves its boundary list across `ReleaseFmWaterField()`.
- Vertex depth comes from the final cell terrain grid (`FmGridHeight`), while
  the level field comes from `FmHeightAt`; conformed road benches can make a
  nominally deep DEM spot shallow at the actual wheel contact. Measure wading
  from the actual wheel contact, never from the DEM depth.
- Do not change `cfg.waterDepthM` (rain aquaplaning) for wading; keep the
  separate `WadingDepthM` path. FullMap off-road respawn must stay paused
  while wading or river crossings get snapped back.
- `fullmap_edits.json` stays empty/clean; temp probe scripts live only in
  `C:/Users/benedict/AppData/Local/Temp/karera/`.

## Audit commands and gates
- `RoadGroundAudit.RunTilesSmoke` (~10 s, audits neighbour cells only).
- `RoadGroundAudit.RunTiles` (24 tiles, 352 foci, 1,408 cells, ~1 min).
- Gates: ROADGAP, SKIRT, SEAM, OBJ grounding, CELLS; OBJGAP town streetlight
  spacing is WARN only.

## Per-tile agent protocol
1. Read this cookbook + the current `fullmap_tiles.json`.
2. Edit only the JSON block for your tile (A1..F4). Keep every knob in
   [0, 1.5] (houses/landmarks/roads 0..1; trees/grass/flowers/understory/
   palms/rocks 0..1.5).
3. Run `RoadGroundAudit.RunTilesSmoke` (check PASS/FAIL only for cells in
   your tile; the CELLS check fails by design on smoke).
4. For the full picture run `RoadGroundAudit.RunTiles`; all 24 tiles must
   PASS.
5. If a tile fails ROADGAP/SKIRT/OBGGROUND, adjust that tile's knobs and
   re-run; keep other tiles untouched.

## Recovery notes
- `RespawnPlayer` uses `TrackBuilder.TryNearestRoadPoint` on the FullMap
  (race and free drive). The nearest-road search walks road triangles
  ring-by-ring and nudges the recovered point toward the triangle centroid
  (lane interior), then orients the car along the best road edge, flipped
  toward the car's preferred forward.
- `UpdateRaceProgress` samples distance to the nearest road every 0.25 s.
  In races, it starts the off-road warn/timer past 20 m and returns after
  1.2 s, past 20 m (was 22 m), or when far below the road; the flipped-car
  return is races only. Free Drive has no automatic off-road return, so the
  player can drive anywhere; manual R/F and map-edge/fall-through and
  flipped-car safety returns are separate.

## Ground textures pass - continuous multi-layer ground, no tile grid, no square patches (Dec 23 2026)

What was wrong (user screenshots):
- The hillside showed a regular repeating grid: `FmGrassGroundAll` tiled the
  512 sq `grass_turf.jpg` every 6 m over every quads (soft blobs, obvious
  repeat on a whole hill face).
- Dark rectangular blocks on the hill: NOT the turf overlay skip - they were
  the hard OSM forest darkening in `FmTerrainColor` (up to 0.80 toward
  (0.014, 0.048, 0.024)) cut on the 27 m LOD0 / 41 m LOD1 terrain grid.
  Proven by sampling `fullmap_forests.json` over cell 18,5 (11 forest polys
  cover half the cell).

Fix:
- New shader `Karera/Ground` (`Assets/KareraSpec/Shaders/KareraGround.shader`,
  always-included GUID `3c7e9a1b5d2f4e8a9b6c1d0e2f3a4b5c`):
  - Three world-tiled layers from `Resources/Textures/Ground/` (1024 sq,
    aniso 4, sRGB + mips):
    `ground_grass.jpg` 7.5 m tile (grass_turf upscaled + periodic fine
    blade/speckle noise, seamless), `ground_forest.jpg` 13 m tile
    (Downloads `forest groundtextures.zip` -> `Forest_Ground_Albedo.png`),
    `ground_mud.jpg` 10 m tile (Downloads `muddy ground textures.zip` ->
    `AddWater_basecolor.png`).
  - Anti-tiling: grass and forest each sampled at two scales/rotations
    (grass x2.17 rot 30 deg, forest x2.31 rot 80 deg) blended by
    `KNoise(p * 0.047)` / `KNoise(p * 0.033)`, then macro brightness
    (0.84..1.16) + warm/cool hue drift from `KNoise(p * 0.019)` and
    `KNoise(p * 0.0047)`.
  - Every layer is divided by its linear mean (`BermudaFactory.GrassMeanLinear`
    0.2260/0.3456/0.1141, `ForestMeanLinear` 0.1005/0.0799/0.0185,
    `MudMeanLinear` 0.1698/0.1026/0.0325 - recalc if the JPGs change) so the
    vertex tone controls the final colour.
  - Vertex layout of the ground mesh: UV0 = world XZ (m), UV1.x = forest
    weight, UV1.y = mud weight, colour = sqrt(target linear tone) (better
    dark-range precision in 8-bit, squared in the shader).
  - Same lighting model as Karera/Lite (main light + shadow map + SH ambient
    + `_FillLight` 0.05 + distance fog).
- `BermudaFactory.GroundMat()` builds this material; fallback to old
  `Karera/Lite` + `grass_turf` logs a warning if the shader is missing.
- Ground mesh is a separate per-cell GO `FmGround_{ci}_{cz}`
  (`cell.groundGo` / `cell.groundMesh`, destroyed with the cell) built by
  `FmGrassGround` + `FmGrassGroundAll` into one `FmGroundBatch`
  (`FmFinishGround`). It is NOT in the FmTex batch (the grass/cover verts
  would pay an extra UV channel).
- Coverage: every land quad of the cell at LOD0 + LOD1 (no steep, farm or
  urban-hull skips). The old corridor turf mat (`FmGrassGround`, lush green
  band along the road) is RETIRED (Dec 23 2026): it was covering the mud /
  forest ground textures; only `FmGrassGroundAll(..., 0f, ...)` is emitted.
- Tint = terrain vertex colour x1.0 (terrain grid itself, per vertex), so
  the ground mesh matches LOD2 terrain and the far collar. Shader detail
  deviation is boosted x1.50 so texture reads instead of flat green.
- Surface weights `FmGroundWeights(x, z, ny)` (smooth per vertex):
  forest = `FullMapForests.WeightSoftAt` (new 5-tap weight: centre 0.40,
  diagonals +-22 m 0.15 each) -> `0.25 + 0.65 f`; mud = steep
  `1 - smoothstep(0.74, 0.95, ny)` x0.85, plus OSM farmland (corn 0.60,
  plain farmland 0.50, paddy 0.12); farmland scales forest weight x0.30.
- `FmTerrainColor` OSM forest darkening softened: `WeightSoftAt` and
  `Lerp` toward (0.028, 0.066, 0.032) with `0.10 + 0.42 * w` (was up to 0.80
  toward near-black), removing the dark blocks on grassy hills.

Measuring / verifying:
- Build (12:05) clean. `-cell 18,5 -perf` and `-cell 18,4 -perf` on Intel
  UHD: 58.0-59.8 FPS steady after load; log line
  `BermudaFactory: Karera/Ground material grass=True forest=True mud=True
  tiles=7.5/13/10 m`; whole-cell ground logs
  `whole-cell grass mat cell ci,cz quads=N`; corridor log
  `grass ground cell ... steep=0`.
- Screenshots (built window): hillside shows no tile grid and no dark
  blocks; forest/mud slopes blend brown/green through the trees.
- Traps: any change to the three JPGs needs new linear means in
  `BermudaFactory` + the shader defaults; `grass_turf.jpg` is only the seed
  for `ground_grass.jpg` now; keep the always-included shader GUID in
  `GraphicsSettings.asset` or `Shader.Find("Karera/Ground")` fails in builds
  and the material falls back to the old single-texture look.

## Grass vegetation pass - roadside tall-grass wall + very low quality hill cards (Dec 23 2026)

Request: remove the flat green covering the ground textures (image 1); make
the grass near the car look like dense tall grass (photo 2); fill hills and
mountains with the same grass at very low quality. Source: Downloads
`grass vegetation_a.rar` + `Grass vegetation_a.fbx`.

- **Source pack**: FBX is a 5.04 x 4.51 m, 0.91 m tall field patch of crossed
grass cards (248 tris, 323 verts, UVs on the centre cell of the 3072 sq
`vegetation_a.png` atlas). The atlas has 8 plants and NO alpha channel, so
  the centre grass cell (UV 0.285..0.619 x 0.423..0.688) was cropped to
  `Resources/Textures/GrassVegetation/grass_veg_tuft.png` (1024 RGBA):
  alpha = smoothstep of |luminance - 22 px box-blur background| (0.042..0.105),
  small 1 px grow x0.55, transparent pixels set dark green (BGR 24/40/16) to
  keep mip halos dark. Meta copied from `GrassZipAtlas.png.meta` (alpha is
  transparency, mipmaps preserve coverage). FBX converted with Blender 5.3
  (`wm.read_factory_settings`, transform_apply, UV remap to 0..1, XZ centre
  + base Z=0, export FBX -Z forward / Y up) to
  `Resources/Models/GrassVegetation/grass_vegetation_a.fbx`; meta copied from
  `gz_needle_01.fbx.meta` (isReadable: 1).
- **Factory** (`PlantsKitFactory`): `GrassVegMat()` (cutout 0.36, tint
  0.56/0.68/0.46, `_GrassFarDist` 220 m), `GrassVegCoverMat()` (cutoff 0.40,
  tint 0.56/0.70/0.46, fade 900 m), `GrassVegPatch()` (prefab variant, logs
  `native 5.04 x 0.91 x 4.51 m tris=248`), `GrassVegCard()` (runtime 6-tri
  star card: 3 quads at 0/60/120 deg, 1x1 m, UV 0..1, normals up),
  `GrassVegCardTris()` = 6.
- **Sideways grass fix (later Dec 23 2026)**: the first Blender export
  omitted `bake_space_transform=True`, so Unity imported the mesh data Z-up
  (log showed `5.04 x 4.51 x 0.91` = flat patch) and the near grass lay on
  the ground. `Tools/import_grass_veg.py` rebuilds the FBX with
  `bake_space_transform=True` + `apply_scale_options='FBX_SCALE_ALL'` (same
  export setup as `Tools/import_corn.py`); log now reads
  `5.04 x 0.91 x 4.51` and the patch stands upright.
- **Hills / mountains, cheap** (later Dec 23 2026): `FmEmitGrassCover` emits
  the 6-tri `GrassVegCard` at 4.6 m lattice step (accept mk x 0.85) with
  `GrassVegCoverMat`; card 0.95-1.65 m wide, 0.34-0.68 m tall, vertex tint
  118-182. `Karera/Foliage` grass path now sharpens alpha around `_Cutoff`
  (x1.7) after the mip sample (stops distant grey haze), adds two-sine
  world-space macro colour drift, and starts the dither fade at 70 % of
  `_GrassFarDist`. Near cell cover 9,821 pieces / 58,926 tris (was 4-tri
  card 4,192 / 16,768; the old 30-tri clumps were 110-160k).
- **Near-car tall grass** (`FmEmitBeltGrass` section 0, tier 2 cells only):
  world lattice step 1.45 m, rejects dd < clear+2.4 m, dd > band+55 m
  (band = max(grassFieldWidth, 26 m)), slope ny < 0.90 (steep hill keeps only
  low cards), corn fields (mask 0 + CornKind); paddy beside the road allowed
  (mask 0, not corn -> mk 0.85). Corridor list shuffled then emitted first up
  to 82 % of the patch budget (`vegLimit = 84 %` of the chunk tri budget,
  near tier 1.7M tris); then open-land list up to the full limit. Patch scale
  1.15-1.55 XZ (5.8-7.8 m wide), 1.12-1.62 Y (1.0-1.5 m tall), yaw random,
  vertex tint 150-206. Remaining budget (16 %) keeps the old corridor/open
  clumps.
- **Ground**: corridor mat call removed from `AddFmDressing` (whole-cell
  `FmGrassGroundAll(..., 0f, ...)` only), tint lift 1.06 -> 1.0, shader
  `det` contrast x1.35 -> x1.50.
- **Dev flag**: `-park x,z[,fx,fz]` (GameManager) parks the car at exact
  world x,z, off-road allowed (inspection of roadside grass).
- **Measured** (built player 13:10, Intel UHD): `-park 1688,-11670 -perf`:
  cell 18,5 tier 2 grass=27,730 short=797 tall=782 beyond=22,857 clumps=4,692
  tris=1,689,276 cover=9,821 coverTris=58,926; FPS 59.0-60.0 steady (first
  load window ~32-38 FPS). Ground textures visible, no flat green band; near
  grass stands upright and is denser; hills carry a green 3-plane grass coat
  with crisp cutouts and colour drift.

