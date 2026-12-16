# Agents Cookbook - FullMap Per-Tile Workflow

This cookbook describes how the FullMap (Quirino terrain world) is dressed
with the object packs and how per-tile agents are supposed to work.

## Architecture (short)
- FullMap is a 650 m cell grid (32 x 44 = 1,408 cells) over
  x in [-10400, 12000], z in [-15234.96, 13000].
- LODs: LOD0 < 400 m (grid 20), LOD1 < 900 m (grid 10), LOD2 < 2800 m
  (grid 8), LOD3 > 2800 m (grid 4).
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
`rocks`, `roadWorks`.
Themes: `highland`, `ridge`, `valley`, `forest`, `town`, `farmland`.

Example:
```json
{ "tile": "A1", "theme": "highland", "houses": 0.22, "landmarks": 0.35,
  "trees": 1.20, "grass": 0.75, "flowers": 0.35, "understory": 0.90,
  "palms": 0.15, "rocks": 0.85, "roadWorks": 0.12 }
```

Current per-tile settings (tile | theme | houses | landmarks | trees | grass |
flowers | understory | palms | rocks | roadWorks):

| Tile | Theme | Houses | Landmarks | Trees | Grass | Flowers | Understory | Palms | Rocks | RoadWorks |
|---|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|
| A1 | highland | 0.22 | 0.35 | 1.20 | 0.75 | 0.35 | 0.90 | 0.15 | 0.85 | 0.12 |
| A2 | forest | 0.25 | 0.35 | 1.35 | 0.90 | 0.45 | 1.10 | 0.30 | 0.55 | 0.12 |
| A3 | town | 0.72 | 0.85 | 0.75 | 1.05 | 0.80 | 0.85 | 0.85 | 0.25 | 0.22 |
| A4 | farmland | 0.50 | 0.45 | 0.70 | 1.35 | 0.70 | 0.95 | 0.80 | 0.45 | 0.18 |
| B1 | ridge | 0.18 | 0.30 | 1.05 | 0.70 | 0.30 | 0.80 | 0.15 | 0.90 | 0.10 |
| B2 | forest | 0.25 | 0.35 | 1.30 | 0.90 | 0.45 | 1.10 | 0.30 | 0.60 | 0.12 |
| B3 | valley | 0.45 | 0.55 | 0.95 | 1.10 | 0.65 | 1.05 | 0.70 | 0.40 | 0.16 |
| B4 | farmland | 0.52 | 0.45 | 0.70 | 1.35 | 0.70 | 0.95 | 0.80 | 0.45 | 0.18 |
| C1 | highland | 0.20 | 0.32 | 1.18 | 0.72 | 0.32 | 0.85 | 0.15 | 0.90 | 0.10 |
| C2 | forest | 0.28 | 0.38 | 1.30 | 0.92 | 0.48 | 1.10 | 0.35 | 0.60 | 0.12 |
| C3 | town | 0.75 | 0.90 | 0.72 | 1.05 | 0.85 | 0.85 | 0.88 | 0.25 | 0.24 |
| C4 | farmland | 0.52 | 0.48 | 0.70 | 1.35 | 0.72 | 0.95 | 0.82 | 0.45 | 0.18 |
| D1 | highland | 0.22 | 0.35 | 1.15 | 0.78 | 0.35 | 0.90 | 0.18 | 0.85 | 0.12 |
| D2 | valley | 0.42 | 0.50 | 1.00 | 1.10 | 0.62 | 1.05 | 0.68 | 0.45 | 0.16 |
| D3 | valley | 0.48 | 0.58 | 0.95 | 1.15 | 0.68 | 1.05 | 0.75 | 0.40 | 0.17 |
| D4 | farmland | 0.55 | 0.50 | 0.70 | 1.38 | 0.75 | 0.95 | 0.85 | 0.45 | 0.18 |
| E1 | highland | 0.18 | 0.30 | 1.12 | 0.70 | 0.30 | 0.82 | 0.15 | 0.92 | 0.10 |
| E2 | ridge | 0.20 | 0.32 | 1.08 | 0.75 | 0.32 | 0.85 | 0.18 | 0.88 | 0.11 |
| E3 | forest | 0.32 | 0.42 | 1.25 | 0.95 | 0.50 | 1.10 | 0.42 | 0.55 | 0.13 |
| E4 | valley | 0.48 | 0.55 | 0.95 | 1.15 | 0.68 | 1.05 | 0.78 | 0.40 | 0.17 |
| F1 | highland | 0.16 | 0.28 | 1.05 | 0.65 | 0.28 | 0.78 | 0.12 | 0.95 | 0.08 |
| F2 | ridge | 0.18 | 0.28 | 1.02 | 0.68 | 0.28 | 0.80 | 0.15 | 0.90 | 0.09 |
| F3 | forest | 0.28 | 0.38 | 1.20 | 0.88 | 0.45 | 1.05 | 0.35 | 0.60 | 0.10 |
| F4 | valley | 0.45 | 0.52 | 0.95 | 1.10 | 0.65 | 1.00 | 0.72 | 0.42 | 0.16 |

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

## City-builder kit (modular road tiles + pavement plazas)
- Source: attached `modular-kit-city-builder-starter-kit.zip` (Blender FBX with
  321 meshes / ~198k tris; road/pavement/arch-bridge showcase; atlas
  `modularkit.png` 4096² downscaled to 1024² `Textures/citykit_pavement.jpg`).
- Extracted pieces in `Resources/Models/CityKit/`: `citykit_plaza_0/1` (5.7 m
  square paving slabs) and `citykit_plaza_2` (8 × 17 m plaza patch), loaded by
  `CityKitFactory`.
- **Road skin on all roads (all 24 quadrants, LOD0)**: `FmEmitCityKitRoads`
  (`TrackBuilder.FullMapDressing.cs`) emits kit road-surface tiles into the
  cell `FmTex_*` batch using `CityKitFactory.RoadMat()` (same atlas,
  double-sided URP Lit, slightly cooler asphalt tint). Runtime road triangles
  are classified with `FullMapMapStyle.TriangleWidth` and mapped to kit tiles:
  - `Lane1` (< 4.5 m): kit67 plain asphalt
  - `TwoLane` (4.5–6.0 m): kit04 solid white edge lines
  - `TwoLaneBike` (6.0–9.0 m): kit05 yellow centre + white edge lines
  - `FourLane` (≥ 9.0 m): kit03 white dashed centre + white edge lines
- Every runtime triangle is first lifted/subdivided with the same rules as
  `AddFmOverlay`/`EmitRoad`, then projected into lateral/longitudinal road
  space and clipped into 5.7 m kit panels (repeating laterally on excursions),
  offset +4.5–15 mm above the drawn road. Collision, `roadTop`, route spine
  dashes and the checkered start strips are untouched; all 24 quadrants get
  the skin.
- **Plazas**: a deterministic 2×2 cluster of kit slabs is placed in LOD0 cells
  across all quadrants, weighted by `houses` + town/farmland themes, terrain-
  conformed and rejected unless clear of roads/water/trails/buildings.
- Perf: everything merges into the existing `FmTex_*` cell mesh (one extra
  submesh/draw call on road cells, shared atlas); LOD1+ keeps the cheap
  vertex-coloured roads. `RoadGroundAudit.RunTiles` logs
  `TILEAUDIT CITYKIT cells=... quadrants=.../24 | roadCells=... roadQuadrants=.../24 roadOverlayTris=...`.

### Brainstorm — next kit ideas for per-tile agents
- Junction decals: kit63 zebra crosswalk strips and kit07 STOP bars from
  `FmChainPt`/anchors at town junctions (keep below the +0.19 m route dashes
  and start strips).
- Sidewalk / kerb trims: kit10/kit45/kit260 road+kerb showcase pieces as
  footpath strips around the paved plazas in town tiles.
- Arch-bridge landmark: kit181/183/185–187 (≈5.9 m high bridge/truss spans) as
  a rural landmark set-piece on a flat highland/valley tile, off the OSM road
  network and clear of audit foci.
- True full-width lane mapping: recover source-triangle lateral frames before
  the Loop 1→4 subdivision so each kit panel spans the full carriageway instead
  of repeating per half-width runtime triangle (would reduce the dense lane
  line count on wide roads).
- Optional LOD1 skin for 400–900 m road continuity (watch the Intel UHD draw
  call budget; keep it in `FmTex_*` not new GameObjects).
- Kit street furniture (benches/lights) around town plazas, cleared with
  `Free(...)` and merged into the same batch.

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
