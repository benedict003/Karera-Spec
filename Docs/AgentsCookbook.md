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
- **Shader line drawing**: `FmEmitCityKitRoads` writes UV = (lf, lon metres)
  and vertex colour r = width/8, g = kind*64+32, b = 255. `Karera/RoadSkin`
  samples `cement_road` in world XZ (`_TileM` = 9 m, repeat) and paints thin
  lines in metres from the encoded width using `smoothstep` + `fwidth`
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
  Drape layers (water/parks/trails) are subdivided to ≤1.4 m edges near roads;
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

## Oak trees (Blender oak pack) + per-tile placement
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
- Chase camera (follows the small-world scale): `ChaseCamera.offset =
  (0, 0.70, -2.25)` with look height 0.25 m, hFOV 100 and the delayed yaw
  follow (drift travel-direction logic unchanged); `KareraSpec.unity`
  serialized offset + `CameraVerify` bounds (horizontal 1.6-4.0, y 0.35-1.6)
  synced. When the world scale changes, lower the chase rig with it - a camera
  sized for the 1:1 car reads "too high" over the 0.2625x car (0.375x reduced 30%). Roads draw at
  0.36x width (centreline exact), cars at 0.2625x (0.375x reduced 30%), roadside props at 0.20x
  (`FullMapMapStyle.PropScale`) - buildings untouched.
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
- `UpdateRaceProgress` samples distance to the nearest road every ~0.3 s:
warn past 70 m, return after 2.5 s or when past 90 m.
