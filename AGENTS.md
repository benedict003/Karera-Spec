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
  CityBuildings, CityLowRise) plus the player car FBXs (`trueno.fbx` +
  `trueno.fbm/`, `civic.fbx` + `civic.fbm/`, `impreza22b.fbx` + `impreza22b.fbm/`,
  `wrxsti.fbx` + `wrxsti.fbm/`, `gtr35.fbx` + `gtr35.fbm/`, `rx7fc.fbx` +
  `rx7fc.fbm/`, `rx7.fbx` + `rx7.fbm/`, `challenger.fbx` +
  `challenger.fbm/`, `civic.fbx` + `civic.fbm/`, `lancer.fbx` (no `.fbm/`,
  14 PBR materials, no textures)). `trueno.fbx` is the Fujiwara's Hachiroku OBJ pack
  (full-interior AE86 with flared arches, black hood/rims, Fujiwara Tofu Shop
  door decal) + `AE86Textures.zip`; catalogue id stays `trueno`.
- `Models/` — car model pipeline staging (outside Assets, not imported):
  `Models/sources/` keeps the original car packs (Fujiwara's Hachiroku pack
  under `FujiwaraHachiroku/`, older AE86Trueno zip) + provenance README;
  convert any OBJ car pack into
  `Assets/KareraSpec/Resources/Models/<id>.fbx` with
  `blender --background --python Tools/import_car_obj.py -- --src <zip> --id
  <id> --length <real m>` (auto wheel FL/FR/RL/RR naming, ground+centre,
  embedded textures; `CarVisualFactory` picks it up with no code changes).
  Forza-style packs that already ship an FBX (`FINAL_MODEL_*.fbx` with
  TYRE/WHEEL/ROTOR per-corner nodes) use `Tools/import_car_fbx.py` instead
  (same `--src --id --length` args plus `--paint-mat --rim-mat --glass-mat`;
  writes textures to `<id>.fbm/` next to the FBX and points the FBX at them,
  because Unity did not extract the FBX-embedded copies; also handles
  armature-rigged packs). `impreza22b` and `wrxsti` were converted that way;
  BeamNG-style packs (a single multi-variant `.dae` + `.dds` textures in a
  `.rar`) use `Tools/import_car_dae.py` (`--src --id --length --preset gtr35`;
  reads the DAE directly because Blender 5.x has no Collada importer, decodes
  DXT1/DXT5 DDS to PNG in `<id>.fbm/`). `gtr35` was converted that way.
  The single-FBX "White Comet" RX-7 FC3S pack (non-applied scales, one mesh
  holding both rear wheels) uses `Tools/import_car_rx7fc.py` (`--src --id
  --length 4.3`), which bakes the transforms and splits the rear wheels;
  `rx7fc` was converted that way. The Sketchfab "Mazda RX-7 FD" GLB
  (`Downloads/mazda_rx-7_fd.glb`, Lexyc16, CC-BY-4.0, 37,112 tris, 6 embedded
  images) uses `Tools/import_car_glb.py` (`--src --id rx7 --length 4.3`):
  4 `Circle.*` wheel nodes become `Wheel_FL/FR/RL/RR`, generic `Material.00x`
  slots are renamed for `CarVisualFactory` (`Paint_Orange`, `Wheel_Tyre`,
  `Glass_Window`, `Lens_Clear`, `Lens_TailRed`, ...), 3 base textures are
  decoded to `rx7.fbm/` (`rx7_lens.jpg`, `rx7_interior.png`,
  `rx7_tyre_rim.png`); `rx7` was converted that way (Body 25,656 polys + 4
  wheels 2,864 polys each, 4.30 m). The Dodge Challenger pack
  (`Downloads/Challenger.obj` + `challenger_texture.rar`, Blender 2.93 OBJ,
  Y-up, front +Z, left +X, 62 objects, 950,514 raw tris, no MTL in Downloads
  -> rebuilt `Challenger.mtl`) uses `Tools/import_car_challenger.py` (`--src
  Models/sources/challenger/Challenger.obj --id challenger --length 5.03`):
  16 `Volkswagen_Touareg_Hybrid_Wheel_OBJ.*` wheel objects (rim+valve+caliper
  share one object, split by material; calipers go to `Body` so they do not
  spin), Collapse decimation to 216k tris total (Body 146,989 + 4 wheels
  17,275-17,276 each: rim 8.3k, tyre 4.8k, discs 2.4k, hub 0.6k + valve),
  textures `challenger_tyre_sidewall.png` + `challenger_brake_disk.jpg` in
  `challenger.fbm/`, materials `Paint_White`, `Plastic_BlackGloss`,
  `Plastic_BlackTrim`, `Chrome_Trim`, `Lens_Clear`, `Lens_Headlight`,
  `Lens_Daylight`, `Lens_TailRed`, `Glass_Window`, `Stripe_Orange`,
  `Wheel_Tyre`, `Brake_Rotor`, `Wheel_Rim_Alloy`, `Wheel_ValveStem`,
  `Brake_Caliper`; 5.03 m, catalogue id `challenger` (Dodge, Legendary,
  175,000 cr). The Honda Civic Type R FK8 pack (`Downloads/civic type r.obj`
  + `civic type r textures.zip`, Blender 3.1.2 'FK8.blend' OBJ, 33 `FK8.*`
  objects, 354,366 raw tris, no MTL -> rebuilt `FK8.mtl`) uses
  `Tools/import_car_civic.py` (`--src Models/sources/civic/civic_type_r.obj
  --id civic --length 4.56`): 4 `FK8.Wheel.*` objects split by material and
  Collapse-decimated (tyre 34.2k -> 8k, rim 3.7k -> 2.6k, disc -> 1.2k),
  calipers `FK8.WheelBrake.*` moved to `Body`, body pieces >6k -> 45%,
  total 157,032 tris (Body 107,706 + 4 wheels 12,331-12,332), 9 PNG textures
  copied to `civic.fbm/` (7 referenced; brembo/badge flattened over solid
  colours because Unity renders FBX materials opaque), materials
  `Paint_White`, `Glass_Window`, `Wheel_Tyre`, `Plastic_BlackGloss`,
  `Plastic_BlackTrim`, `Plastic_Carbon`, `Chrome_Trim`, `Plastic_Grille`,
  `Accent_Red`, `Brake_Caliper`, `Brake_Caliper_Logo`, `Brake_Rotor`,
  `Interior_Brown`, `Interior_Detail`, `Interior_Lights`, `Engine_Decal`,
  `Badge_Decal`, `Lens_Clear`, `Lens_Headlight`, `Lens_HighBeam`,
  `Lens_Daylight`, `Lens_TailRed`, `Lens_BrakeRed`, `Lens_Amber_L/.R`,
  `Lens_Reverse`; 4.56 m, catalogue id `civic` (already present, Rare,
  42,000 cr). The Mitsubishi Lancer Evolution X pack (`Downloads/
  Lancer+Evolution+model.obj` + `lancer evolution textures.rar`, Blender 2.78
  OBJ, 53 objects, 182,530 verts, 357,519 tris incl. two studio objects,
  no MTL -> rebuilt `Lancer Evolution model.mtl`) uses `Tools/import_car_lancer.py`
  (`--src Models/sources/lancer/Lancer_Evolution.obj --id lancer --length
  4.50`): removes the studio sphere + backdrop card, splits the axle-pair
  wheel objects (tyre/rim/disc/hub) at the centreline into per-corner halves,
  Collapse-decimates to 164,639 tris (Body 124,307 + 4 wheels 10,083 each),
  14 PBR materials (`Paint_White`, `Glass_Window`, `Lens_Clear`,
  `Lens_TailRed`, `Lens_Reverse`, `Lens_Amber`, `Lens_BrakeRed`,
  `Chrome_Trim`, `Plastic_BlackTrim`, `Plastic_Grille`, `Plastic_Carbon`
  for the aero lip kit + mud flaps, `Wheel_Tyre`, `Wheel_Rim_Alloy`,
  `Brake_Rotor`); no `<id>.fbm/` (the rar's only texture is a greyscale
  alpha overlay, unused). 4.50 m, wheel profile Track 1 / Width 0.90 /
  Diam 0.98 / Inset 0.03, catalogue id `lancer` (Mitsubishi, Legendary,
  120,000 cr, rally, AWD). `lancer.fbx.meta` keeps `isReadable: 1`.
  Their catalogue rows live in `cars.json`
  (all rows are browsable/buyable in the Garage).
- `Assets/KareraSpec/Resources/Textures/` — pack textures, including
  `grey.png` + `Barrier_Yellow_Left/Right.png` for the railing barriers,
  `citykit_pavement.jpg` for the modular city-kit plazas, and
  `CityBuildings/city_buildings_atlas.jpg` (shared 2048² atlas for the 15
  `CityBuildings/city_*.fbx`) and
  `CityLowRise/city_lowrise_atlas.jpg` (shared 2048² atlas for the 33
  `CityLowRise/lowrise_*.fbx` zip building kit).
- 3D FullMap editor (`FullMapEditor.cmd` in the project root or
  `Builds/KareraSpec/FullMapEditor3D.cmd`): runs the built player with
  `-mapEditor` — the real FullMap world in 3D with a free-fly camera
  (`FullMapEditorController`). The editor opens at 1920x1080, and its UI scales
  for readability on large displays. WASD/QE fly, hold right mouse to look,
  wheel = speed. Tools: Place (trees/buildings/props from the pack FBX models,
  manifest `StreamingAssets/fullmap_editor_models.txt`; translucent cyan live
  model preview and footprint ring follow the ground cursor), Select (click/drag
  move, R/T rotate, F/G scale, Delete),   Terrain sculpt (Raise / Lower / Smooth / Flatten / Noise / Terrace /
  Sharpen brush, 10-800 m radius, edge falloff Soft / Linear / Plateau;
  arc-length stroke dabs at virtual 80 m/s so a drag gives the same hill at
  any mouse speed, hold still for a slower dwell, Ctrl inverts Raise/Lower,
  quick click still applies one dab; small brushes (<25 m) use a minimum
  one-cell influence radius and patches are padded to 2x2 + a zero ring so
  10-25 m brushes still edit the nearest 25 m ground cell; visible world
  pointer ring + orange dot
  on the ground, OS cursor forced visible every frame except right-drag look,
  stroke sample count in the status + `FullMapEditor3D: sculpt` log, camera
  auto-lifted 8 m above sculpted ground; live via
  `TrackBuilder.FmEditorApplyDelta`: tile DEM add + per-cell road
  re-conform `FmEditorConformCell` + cell rebuild), Road (click points, Enter/Finish ->
  drivable ribbon with MeshCollider; texture ground patches), Delete.
  F5 saves `StreamingAssets/fullmap_edits.json`; the normal game applies it
  on the next FullMap load (`ApplyFmEditorHeights` before hill shaping/road
  conform, `FmSpawnEditorCell` spawns objects/roads/patches on LOD0/LOD1
  cells). `-mapEditor -editorTest` is a headless self test. The older 2D
  browser overview tool stays in `Tools/FullMapEditor/` (run its own
  `FullMapEditor.cmd`), same JSON file, mirrors saves into the build.
- `Docs/` — audit and design records.
- `AGENTS.md` (this file) and `Docs/AgentsCookbook.md` (workflow).

## Commands
Unity batchmode (Windows):
- Smoke: `KareraSpec.Editor.RoadGroundAudit.RunTilesSmoke`
- Full tile sweep: `KareraSpec.Editor.RoadGroundAudit.RunTiles`
- Verify suite: `KareraSpec.Editor.VerifyAll.RunRelevant` (FullMap-only;
  MapCheckVerify and classic RoadGround tests log SKIP as retired)
- Player build: `KareraSpec.Editor.KareraSceneSetup.BuildWindowsPlayer`
- Vehicle simulator: `VehicleSim.Editor.VehicleSimVerify.RunAll` (Milestones
  1–7, 24 checks; `RunMilestone1`..`RunMilestone7` individually)

## Vehicle simulator (quick map)
- `Assets/VehicleSim/Scripts/`: one script per subsystem — Config, Input,
  Body (Section 1 tick order), Suspension (raycast, bump stops, ARB), Tires
  (Pacejka combined slip + relaxation + friction circle + low-speed blend),
  Drivetrain (engine/clutch/gearbox/diffs), Brakes, Aero, Steering, Assists
  (ABS/TCS/ESC), Surface, Rewind, RaceLine (AI), PerformanceIndex.
- No WheelCollider. `VehicleController` is the game-facing facade over
  `VehicleSimBody`; `VehicleSimCarAdapter` maps catalogue cars/tuning to the
  full-size SI config and calls `ScaleForWorld(L)` (L = 0.2625).
- Game scale: torque, engine/wheel/clutch inertia ×L⁴ (keeps launch and slip
  dynamics stable at the fixed 240 Hz tick), brake torque ×L⁵ (braking
  distance ×L), handbrake torque ×L⁴ (must exceed rear tire reaction to lock),
  mass ×L³, spring/ARB ×L², lengths/speeds ×L. Auto-shift uses raw driver
  throttle (`VehicleInputCommand.driverThrottle`) so TCS cuts do not trigger
  gear hunting.
- Spawn/respawn snaps to the ground collider via `GameManager.ResolveGroundY`.
- Authoritative physics reference: `Docs/VehicleSimSpec.md` (sections 0-14;
  constants in `VehicleSimConfig` match it 1:1 — audited 2026-12-18). The
  legacy forgiving `VehicleSurface` table is retired to spec section 10 values
  and is display/compat only; the sim resolves per-wheel surfaces itself and
  the telemetry HUD prints those names. In-game (spec systems wired into
  gameplay): hold `Z` = rewind scrub through the 15 s / 0.1 s snapshot history
  (~2x speed), `G` = rain toggle (game-wide wetness ramps ~2 s; mu x(1 -
  wetness*0.3), aquaplaning engages per water depth above 22 m/s).
- Acceptance: `VehicleSim.Editor.VehicleSimVerify.RunAll` (Section 13 targets,
  assists, rewind, surfaces, AI, PI, framerate independence, catalogue/factory
  integration and game-facade drive/steer/brake/reverse). Built-player check:
  `Builds/KareraSpec/KareraSpec.exe -driveTest`.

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
  and legend. Readability pass (Dec 2026): darker low-saturation base map,
  brighter class hues, thicker pink route line with near-black casing (local
  minimap and overview), 9 px main-road weight on the overview, and slightly
  wider/brighter lane paint in `Karera/RoadSkin`. Audit:
  `node Tools/verify_fullmap_road_classes.js`.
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
  unaffected). At LOD0 `FmEmitConcreteAprons` overdraws the flat apron with
  the same concrete material as the road (`Karera/RoadSkin` kind 0, UV 0,
  colour (0,32,0), +0.045 m lift) so roads and roadsides are one concrete
  surface; log `concrete aprons in cell ci,cz (tris=N)`.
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
  samples `concrete_road.jpg` (grey brushed-concrete slab, 740×493, from the
  user's chat attachment; `_TileM` 4.6 m, square pixels via `_TexAspect`,
  `cement_road` is the fallback) in world XZ and draws concrete slab joints
  (transverse every 4.6 m, longitudinal centre/lane joints), per-slab tone,
  hairline cracks (kind >= 1 only; coverage-based `fwidth` edges so thin
  joints never break into dashes), and draws thin
  anti-aliased lane lines from `lf`/`lon`/width/kind (edges 0.024 m half-width
  inset 0.12 m, yellow centre 0.028, dashed white centre 0.024, dividers
  0.022). **Asphalt roads** (user: the Gundaway→Diffun→Cordon corridor and the
  Mangandingay→Santiago City roads are asphalt): `Resources/Data/fullmap_asphalt.json`
  (baked by `node Tools/extract_fullmap_asphalt.js` from the OSM extract +
  the race route; 98 lines, 141 km: race route, OSM `surface=asphalt` ways,
  Gundaway-Burgos Road, Santo Domingo St, B. Aquino Blvd, Cordon-Aurora
  Boundary Road, Cordon-Diffun-Maddela-Aurora Rd, Cordon-Raniag Rd, Saguday -
  Santiago City Rd, Magsaysay St, connector way ids 48115045/297468112 etc.)
  is loaded by `LoadFmAsphaltRoads`; road triangles whose centroid is within
  8 m of a line set vertex colour blue = 255 (0 = concrete) and the shader
  samples `asphalt_road.jpg` (256×256 crop of the user's grey asphalt photo
  `1f89c7e3…png`, left of the yellow line; `_AsphaltTileM` 3.6 m,
  `_AsphaltColor` 0.86/0.87/0.90, low-frequency tone patches) instead of
  concrete and skips the slab joints/cracks; lane lines stay. Log
  `TrackBuilder: asphalt road corridors loaded (lines=.. segs=..)` and
  `TrackBuilder: asphalt road skin in cell ci,cz`. The concrete roadside
  apron stays concrete beside asphalt roads (colour blue 0).
  `BuildFmRoadSkinSource` keeps a geometric fallback if the sidecar is
  missing/out of sync. Skin triangles get a single constant +0.045 m lift
  (never per-triangle random lifts: even 1 cm steps opened camera-facing
  slivers along shared triangle edges that exposed the dark cell road layer as
  seams); `FmRefY` always uses the owning cell's conformed grid so
  road/skin/shoulder vertices shared by two cells lift identically (no
  cell-border step), and at LOD0 returns the bench-conformed grid directly (no
  raw-DEM floor floating roads above the drawn terrain). The old route-spine
  cream dash mesh (`FullMapRoadLines`) is removed — the shader draws all lane
  markings. Drape layers (parks/trails; water used to be a drape layer and is
  now a separate transparent `FmWater_*` mesh, see "Rivers and wading" below)
  are subdivided to <=1.4 m edges near roads and each leaf triangle
  overlapping a road-top triangle (3x3 neighbour cells' roadTop merged so
  spill-over carriageway counts) above the converter road-top elevation is
  tucked whole to min(gridY-0.40, rawRoadY-0.30), so overlapping trail/park
  polygons never cover the carriageway at any LOD (bridges above the drape
  stay clear). The road shader GUID is listed in `GraphicsSettings.asset`
  `m_AlwaysIncludedShaders` (keep that line when reverting Unity's
  project-settings churn), together with `Karera/Foliage` (GUID
  `0df2a0f3d7a3d8e4a84f362fa58712d0`, loaded only by `Shader.Find` from
  `PlantsKitFactory`/`OakFactory`; without it the player build renders leaf
  cards as opaque black quads), and `Karera/Water` (GUID
  `b7c9e1a24d3f4a6e9c8b2f1d0a5e7c93`; `FullMap` river surface, found with
  `Shader.Find` at FullMap build; missing = no river mesh, warning logged).
  Trees/bushes/grass use the shapespark plants
  kit + grass.zip atlases (`PlantsKitFactory`, see `Docs/AgentsCookbook.md`).
  `PlantsKitAtlas.png` is a 3 x 3 grid of ~683 px cells (not 4 x 4 / 512);
  the far-card canopy (`PlantsKitFactory.Far`) samples cell 5 (col 2, middle
  row, bright shrub) - the old 4x4 tile-8 UV showed grass blade tips + gap +
  half a shrub, i.e. grass sprigs floating over trees (fixed Dec 2026). Runtime URP Lit alpha-clip materials (mango leaves, banana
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
  `FullMapForests` masks cells (base target x2.2 + 5, max 32 trees/cell,
  acceptance `0.55 + 0.45*weight` inside polygons, light scatter outside)
  so forests fill where Google Maps shows forest. The nature-pack trees in
  `AddFmVegetation` use the same `FullMapForests.WeightAt` test and a x1.9
  forest-cell target, and `FmTerrainColor` darkens the terrain inside real
  forest polygons (so far forest reads as forest). Tree count is x10
  (`OakDensityScale`): full-detail oaks stay capped by the per-cell
  triangle budget and the overflow (plus far LOD1) emits a 10-tri
  crossed-quad canopy card (`OakFactory.Far`), so **TILEAUDIT OAKS
  trees=164,241** costs little. Far LOD2 cells (900 m–2.8 km) emit every
  tree as a 2D crossed card: nature-pack trees in `AddFmVegetation` and
  oaks in `AddFmFarOaks`; oak placement lives in one shared stream
  (`FmCollectOaks`) that feeds both near 3D oaks (`AddFmDressing`) and far
  LOD2 cards, so far trees can never drift from near ones (forest cells get
  denser card targets). Leaf textures use
  preserve-coverage mips; `FmTexFinish` calls `UploadMeshData(true)`.
  Audit: `TILEAUDIT <tile> OAK ...`, `TILEAUDIT OAKS ...` (all 24
  quadrants), `node Tools/verify_fullmap_oaks.js`, table
  `Docs/FullMapOaksPerTile.md`. In-game on Intel UHD: ~55 FPS average.
- Farm fields + corn (Dec 2026): `Tools/extract_fullmap_farmland.js` reads
  the cached OSM XML extracts (`landuse=farmland` closed ways and
  multipolygon relations), simplifies (2.5 m), drops fields < 400 m², and
  classifies each field with the tile DEM (`fullmap.bytes`) and road
  triangle distance into `Resources/Data/fullmap_farmland.json`: **1,869
  fields, 134.7 km²** - `corn` 664 fields / 34.7 km² (refined Dec 2026:
  mean elev ≥ 150 m and mean slope ≤ 22° - upland plains, rolling hills and
  hillside/mountain fields up to ~550 m, 135 fields / 10.2 km² at ≥ 250 m;
  NVSU 2016: Quirino corn is mostly on sloping upland), `paddy` 808 /
  83.3 km² (OSM `crop=rice` or elev < 150 m and slope ≤ 4°), `farmland`
  397 / 16.7 km² (lowland fields 4-12° outside the paddy band + plots
  > 22°). OSM has no corn/maize tags here, so the corn/paddy split is a
  terrain rule (rice on the flat valley floor, corn on uplands and hills);
  see the cookbook. Runtime `FullMapFarmland.KindAt/CornAt/QueryRect`;
  `FmTerrainColor` paints every field polygon its crop colour (all LODs +
  far collar) and damps the rock/cool overlay inside fields so hillside
  corn keeps its colour; corn plants are
  the Downloads `corn_plant.rar` stalk (`Tools/import_corn.py` →
  `Resources/Models/Corn/corn_plant.fbx`, 260 tris, 1.88 m, texture
  `Resources/Textures/Corn/corn_plant_diffuse.jpg`, `CornFactory` +
  `Karera/Foliage`) scattered in rows inside corn polygons in
  `AddFmDressing` LOD0 only (240k tris/cell budget, rows 1.70 m × 1.15 m
  along the field's longest edge, road clearance 2.6 m, nearest-road rows
  filled first). The map editor lists it as `Corn/corn_plant`. **Dec 2026
  corn field look (user reference photos)**: the old 260-tri scatter is
  retired (`FmCornPlants = false`); `FmCornFieldCover` (step 3c,
  `TrackBuilder.FullMapDressing.cs`) now draws every corn polygon with
  1) an opaque row-canopy ground overlay (tiled texture
  `Textures/Corn/corn_field_ground.jpg` from `Tools/make_corn_ground_texture.js`,
  4.5 m quads, `CornFactory.GroundMat()`, LOD0+LOD1) and 2) crossed-card
  corn plants (3 quads = 6 tris, cutout sprite
  `Textures/Corn/corn_plant_sprite.png` from
  `Tools/render_corn_sprite.py`, `CornFactory.SpriteMat()` = Karera/Foliage,
  rows 1.725 m x 1.15 m across the whole field, 300k tris/cell budget,
  LOD0). Terrain corn colour is now (0.185, 0.145, 0.060). Corn overlay is
  kept 3.0 m off roads (centre + 4 corners) because a road can cut through
  a field polygon. Intel UHD: 59.4-60 FPS at E2 and D1 corn spots.
- Rivers and wading (Dec 2026): water is no longer an opaque blue `Karera/Lite`
  drape in the cell mesh. `TrackBuilder.FullMapWater.cs` builds a smooth
  water-level field from source water triangles (15 m lattice + centroids,
  Gaussian radius 90 m / sigma 45 m, 75,693 samples; 40,687 welded shoreline
  segments) and a separate transparent per-cell `FmWater_{ci}_{cz}` mesh
  (LOD0/1/2, ~8.5 m base / ~1.6 m near roads, 4 m bank blend, road-top tuck,
  vertex `TEXCOORD0 = (flowX, flowZ, depthM, speed01)`). `Karera/Water`
  shader (always-included, GUID `b7c9e1a24d3f4a6e9c8b2f1d0a5e7c93`, no
  depth/opaque texture, probe, refraction or shadow fetch) shades depth,
  Fresnel sky gradient (`_KareraWaterHorizon/_KareraWaterZenith` globals
  from `pal.Fog()/pal.Sky()`), flow-scrolled analytic ripples, sun glint and
  shore foam. `VehicleController.UpdateWading` queries the field at grounded
  wheel contacts (bridges stay dry) and applies quadratic drag
  `0.5*1000*Cd*A*|rel|*rel` (`A = 1.75*depth`, `Cd = 1 + 5*smoothstep(0.55,
  0.80, depth)`) plus current `min(2.5, 18*sqrt(slope)*depth^0.33)`. Shallow
  fords are passable but slow; deep water (> 0.72 m) cuts forward throttle
  (smoothstep 0.62..0.78, cut=1 at 0.78) and disables nitro; R returns to
  road. In races, `GameManager` pauses FullMap off-road respawn while
  `WadingDepthM > 0.05`; Free Drive has no off-road auto-return. Measured build35 Intel UHD: 59.4-60.0 FPS at 696,-2014; field build
  239 ms; probe: 0.23 m shallow ford accelerates 8.8 -> 19.4 km/h over 4.8 s,
  2.15 m deep basin has cut=1.00 and drifts ~8.6 km/h with 2.5 m/s current.
  Details and caveats: `Docs/AgentsCookbook.md` "Rivers and wading".
- Tone mapping (Dec 2026): `KareraPostFx` (runtime global Volume, built in
  `GameManager.SetupPostFx`) uses **AgX** when `TonemappingMode.AgX` exists
  (URP 17.3 has it), else ACES (`ResolveTonemapper()`). Exposure
  (`GameManager.PostExposure`) is a linear multiplier: start 1.0, clamp
  0.8..1.3, tuned to 1.3; `KareraPostFx.ExposureToEv` turns it into URP
  `postExposure` stops (log2). Tone mapping runs once, in the main camera's
  post pass at the end of rendering (profile keeps one Tonemapping; the
  default profile's is None). The HUD (`KareraCanvas`, `LoadingCanvas` =
  Screen Space Overlay; `FpsCounter` OnGUI) draws after that pass and is
  never tone mapped. Dev arg `-exposure <mult>` overrides at boot. Check:
  `KareraSpec.Editor.PostFxVerify.RunAll`.
- Streaming LOD-change smoothing: view-bias flips need `FM_VIEW_DWELL`
  (1.5 s) hold (stops LOD2<->LOD3 thrash when the heading swings), a cell
  cannot re-target within `FM_CELL_REBUILD_MIN` (3 s) of its last rebuild,
  and `ProcessFullMapQueue` runs at most ONE existing-cell LOD rebuild per
  frame with a `FM_REBUILD_GAP` (0.30 s) recovery gap after any heavy build
  (new streamed cells still fill the 3-cell / 2 ms frame budget). LOD
  hysteresis bands are 400/520 m (LOD0), 900/1040 m (LOD1), 2800/3040 m
  (LOD2). LOD0 collider MeshColliders are created by `CreateFmCellColliders`
  one cell per frame (`ProcessFmColliderQueue`), so a LOD1->LOD0 rebuild
  does not cook physics colliders in the same frame as the visual mesh;
  `FullMapNearPendingCells` includes the collider queue (loading waits).
- Perf probes + stutter pass (Dec 2026): `-perf` adds `PerfProbe` (5 s
  `PERF win` / `PERF slow` lines) and `KareraPerf.Add` `PERF ev` event lines;
  `-tour [sec]` adds `TourProbe` (drives along `CurrentProfile` at 24 m/s
  after Racing and near queue settled, then quits). Both live in
  `Assets/KareraSpec/Scripts/Game/KareraPerf.cs`, zero cost without the flag.
  LOD0 grass is chunked and time-sliced (`FmGrassJob`, 12x12 chunks for tier
  2, 4x4 for tiers 0/1, one chunk per step within `FmGrassFrameBudgetMs` 3,
  road-weighted `FmGrassChunkShares`, `FmTriGrid`/`FmBldGrid` grids built once
  per job; `FmGrassFinish` is gone, chunks live in `cell.grassChunkGos` /
  `grassChunkMeshes`). Weak GPUs run `Resources/Settings/URP_Weak.asset`
  (MSAA 1, scale 0.85, 1024 shadow map, 2 cascades / 70 m, 4 lights per
  object) via `QualitySettings.renderPipeline` in `ConfigureSun` (URP ignores
  `QualitySettings.shadow*`). `KareraUI.RefreshHud` caches info/assists/gear/
  speed strings. Measured (Intel UHD, 60 s tour): avg FPS 54.8 -> 57.9,
  frames >33 ms 41 -> 16, >50 ms 37 -> 9, >100 ms 15 -> 3, worst frame
  783 -> 167 ms; tier-2 grass 15.3k pieces in that pass (was 18.3k; per-chunk
  budget cap; current lattice pass is measured below).
  Still synchronous: LOD0/LOD1 cell rebuilds in `ProcessFullMapQueue` (50-130
  ms frames) and the boot `StartRace` (~34 s). Details: `Docs/AgentsCookbook.md`
  "Performance pass".
- Loading screen on entering the FullMap (`GameManager.StartRaceWithLoading`
  -> `LoadingScreen`): full-screen overlay with lore slides and a live 3D
  model preview (RenderTexture from a private layer-31 camera); the lore
  text and 3D model swipe to the next slide every 30 s. Shown while the
  track builds and the near-cell stream queue drains; dev flags
  (`-driveTest`/`-tile`/`-cell`) still use the synchronous `StartRace`.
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
  fallbacks) - **buildings are never scaled**. Cars are 0.85x (15% smaller
  than factory size, user request; `CarVisualFactory` `CarScale`, AE86
  4.21 m / Civic FK8 4.56 m at 1:1) and the car PHYSICS follows that size
  (`VehicleController.worldScale`): speed limits x L, mass x L³, spring
  rates / anti-roll x L², powertrain torque x L⁴, with an overdamped 1.40
  ride. The HUD shows the car's own-scale speed (`DisplaySpeedKmh`), so the
  dash reads the full-size numbers. Map data is untouched
  (`fullmap.bytes` unchanged). Each car has real drivetrain stats in
  `cars.json` (`engineTorque`, `finalDrive`, `gearRatios`, `peakTorqueRpm`,
  `peakPowerRpm`) driving a torque-curve engine model with timed shifts
  (`VehiclePowertrain`). Chase camera `(0, 1.80, -3.85)` m (closer to the
  0.85x car, above the roof, looks down so the road ahead shows over the
  car), look 0.70 m, hFOV 100, delayed follow unchanged; the saved scene
  offset and `CameraVerify` bounds are synced (`Docs/ScaleAudit.md`). Model-car
  wheels (`CarVisualFactory.WheelProfiles`, one profile per model car
  `{ Track, Width, Diam, Inset }`; table in `Docs/AgentsCookbook.md` under
  "Wheel layout profiles"): Track 1 for all (authored flush track), each
  wheel shrinks about its spin centre (Width across the tyre, Diam for
  diameter: Trueno 1.00/1.00 inset 0.02 (pack's wheels already fit its
  flared arches), 22B/WRX STI 0.80/0.88 inset 0.06, Civic 0.88/0.98 inset
  0.03, GT-R R35 and RX-7 FC3S 0.90/0.96 inset 0.03) and moves inboard only until its
  outer face is `Inset` inside the body max |x| at wheel height, with
  `WheelRadius` following Diam. Runtime wheel placement goes through the
  `visualRoot` frame (`VehicleController.LateUpdate`), because the pivot is
  a child of the 0.85-scaled visualRoot (placing it through the car root put
  every wheel at 1/0.85 = 17.6 % wider track, outside the fenders). Wheels
  keep their authored asymmetric X/Z (no forcing onto the sim's symmetric
  mounts) and all four spin/steer through SpinPivot/SteerPivot.
  Garage tuning is Forza-style: final drive (x0.60..x1.50 of stock,
  displayed as the absolute ratio) and each gear ratio separately
  (x0.50..x1.60 of stock, 0.01 steps), with a RESET button; saved per car
  (`Tuning.gears`).
  Slope-aware rig: camera pitch follows the car/road grade (smoothed, clamped
  ±35°, no roll) so descents lift the camera up-behind the car instead of
  leaving a flat rig blocked by the car; camera and car→camera sight-line are
  lifted clear of `SurfaceGrass`/`SurfaceDry` terrain/road colliders (fixed
  orbit XZ, never pulls in, snaps up/eases down). CameraVerify bounds and
  saved scene synced (6/6 including slope-follow and ground-clearance tests).
- Railings: `RailingBarrierFactory` loads the attached 11-FBX barrier pack;
  FullMap places contiguous spans only on high/dangerous edges (steep drops,
  sharp bend-outs, water edges) every 2.4 m. Each anchor is one barrier piece
  spanning the exact chord between its two station points (road edge + 0.72 m,
  both ends lifted with the road, piece pitched with the grade, stored in
  `FmAnchor.railP0*/railP1*`), so neighbouring pieces share their joint point
  exactly: one continuous rail line on bends and slopes. LOD0 FBX models merge
  into `FmTex_*`, LOD1 uses procedural beams, and LOD0 `FmRailCol_*` +
  `GuardRail` stay the collision walls.   Audit gate: `OBJGROUND railPost float <= 2%`.
- Street lights: `StreetLightFactory` loads the Downloads `street+light.fbx`
  pack (`STREET+LIGHT+TEXTURE.rar`, converted by `Tools/import_prop_streetlight.py`
  into `Resources/Models/Props/street-light.fbx`: one 10.8 m lamp, pole base
  at origin, arm along local +X, 2,796 tris, materials `StreetLight_MetalBare`
  / `_FuseBox0051` / `_FuseBox0062` / `_DarkMetal`) with textures in
  `Resources/Textures/StreetLight/` (`streetlight_metal_bare.jpg`,
  `streetlight_fusebox_051.jpg`, `streetlight_fusebox_062.jpg`). LOD0 emits
  one textured lamp per kind-0 anchor into `FmTex_*` (`AddFmDressing` step 4c,
  scaled to 7.6 m tall, yaw = anchor yaw - 90 deg so the arm reaches over the
  road); `AddFmRoadsideProps` skips the procedural pole at LOD0 when the
  factory is ready. LOD1 keeps the procedural pole + Kenney lamp head, LOD2
  the far crossed card.
- Landscape/driving: terrain vertex-tint field/forest/highland patches;
  denser trees/flowers/rocks. Grass (Dec 23 2026 final pass) has four
  layers, all permanent per-cell meshes (no grass follows the car; the
  count only changes inside the 220 m far fade, so no tuft spawns in view):
  - **Ground cover mesh** (`FmGround_{ci}_{cz}`, LOD0 + LOD1, material
    `Karera/Ground` via `BermudaFactory.GroundMat()`, Dec 23 2026): one
    continuous mesh per cell built by `FmGrassGroundAll` (whole cell; every
    land quad except water - no steep / farm / urban skips, so no square
    patches). UV0 = world XZ metres, UV1 = (forest, mud) weights, vertex
    colour = sqrt(target linear tone) from the terrain vertex colour (x1.0,
    exact), so it matches LOD2 / far collar. The old lush-green corridor turf
    band (`FmGrassGround`) is RETIRED (Dec 23 2026): its flat green paint was
    covering the mud / forest textures along the road. The shader boosts the
    texture detail deviation x1.50 (`det = 1 + (det-1)*1.5`) so the ground
    textures read instead of a flat green tone.
    Shader `Assets/KareraSpec/Shaders/KareraGround.shader` (always-included
    GUID `3c7e9a1b5d2f4e8a9b6c1d0e2f3a4b5c`) samples three 1024 sq textures in
    `Resources/Textures/Ground/` (linear means in `BermudaFactory`):
    `ground_grass.jpg` 7.5 m (grass_turf + procedural fine blade grain),
    `ground_forest.jpg` 13 m (Downloads `forest groundtextures.zip` albedo),
    `ground_mud.jpg` 10 m (Downloads `muddy ground textures.zip` basecolor).
    Grass and forest are anti-tiled (two scales/rotations blended by ~21-30 m
    noise), each layer divided by its own mean, then macro brightness/hue
    drift over ~50 m and ~210 m hides the tile repeat. Forest weight =
    `FullMapForests.WeightSoftAt` (5-tap ~44 m blur, `0.25 + 0.65 w`); mud
    weight from grid slope (`1 - smoothstep(0.74, 0.95, ny)`) and OSM
    farmland (corn 0.60, plain 0.50, paddy 0.12, forest x0.30). The old
    6 m single-texture turf tile read as a repeating checker on hills; the
    dark square patches were the OSM forest colour darkening cut on the
    27 m grid, now softened (`FmTerrainColor` uses `WeightSoftAt`, max ~0.5
    toward a lighter forest green (0.028, 0.066, 0.032)); the Downloads
    `grass Eurypterus+Texture.rar` holds sea-scorpion skin textures only (not
    a grass texture) and is not used. `grass_turf.jpg` stays only as the seed
    image for `ground_grass.jpg` (still used by nothing else).
    Ground mesh casts no shadows; texture aniso 4; FPS unchanged
    (58-60 FPS on Intel UHD, `-cell 18,4` / `18,5 -perf`).
  - **Cover grass / hills + mountains** (`FmEmitGrassCover`, every LOD0 cell
    + LOD1 inline copy; Dec 23 2026): cheap hill grass - one 6-tri star card
    (`PlantsKitFactory.GrassVegCard`: 3 crossed quads at 0/60/120 deg, whole
    cutout texture, material `GrassVegCoverMat`, `_GrassFarDist` 900 m,
    cutoff 0.40) per accepted 4.6 m lattice node (accept mk x 0.85) over ALL
    land of the cell (corn/paddy skipped; slope < 0.62, water/trail/building
    rejected), deterministic from cell id + node, so the same cards appear in
    every LOD0 chunk, every tier rebuild and LOD1. Card 0.95-1.65 m wide,
    0.34-0.68 m tall, vertex tint 118-182, material tint 0.56/0.70/0.46:
    ~9.8k pieces / 59k tris per cell (was 4-tri card 16.8k tris).
    `Karera/Foliage` grass path (`_GrassFarDist > 0`): alpha is sharpened
    around `_Cutoff` (x1.7) after the mip sample so distant cards stay crisp
    instead of grey haze, world-space macro colour drift (two sines) breaks
    the flat green, dither fade starts at 70 % of `_GrassFarDist`. Tier 0/1
    cells and hills carry only this layer out to the 900 m fade.
  - **Near grass vegetation fill - car surroundings** (tier 2 LOD0 only,
    Dec 23 2026, `FmEmitBeltGrass` section 0): the Downloads
    `Grass vegetation_a.fbx` + `grass vegetation_a.rar` pack. The FBX is a
    5.04 x 4.51 m, 0.91 m tall field patch of crossed grass cards (248 tris,
    pivot at base centre, UVs remapped to 0..1) stored as
    `Resources/Models/GrassVegetation/grass_vegetation_a.fbx` (`isReadable:
    1`), rebuilt by `Tools/import_grass_veg.py` (Blender export MUST keep
    `bake_space_transform=True`: without it Unity imported the patch lying
    flat - the grass "sideways" bug of Dec 23 2026). Its atlas cell (UV
    0.285..0.619 x 0.423..0.688 of vegetation_a.png) was cropped to
    `Resources/Textures/GrassVegetation/grass_veg_tuft.png` (1024 RGBA): the
    source PNG has NO alpha, so alpha is built from local luminance contrast
    against a 22 px box-blur background (thin blades kept, transparent pixels
    set dark green to stop mip halos). Materials
    `PlantsKitFactory.GrassVegMat()` / `GrassVegCoverMat()` (`Karera/Foliage`
    cutout, 220 m / 900 m far fade). Placement: world lattice step 1.45 m,
    patch centre at dd >= clear + 2.4 m, band dd <= max(grassFieldWidth, 26 m)
    both verges + nearby fields up to +55 m; slope ny >= 0.90 only (steep
    hills keep only the low cover cards); corn skipped, paddy beside the
    road allowed (no tall crop cover there). Patches 5.8-7.8 m wide, 1.0-1.5 m
    tall, tint 150-206; 84 % of the near cell tri budget (82 % corridor
    share, rest open land). Gives a thick tall-grass wall along the road and
    around a parked car.
  - **Near corridor / open-land clumps** (tier 2 LOD0 `FmGrass_{ci}_{cz}`,
    shadowless): the remaining 24 % of the near tri budget keeps the old
    jittered lattice clumps - corridor band from road clearance to
    `grassFieldWidth` = 24 m x theme `grass` (step 0.46 m, 60 % short Bermuda
    clumps + 40 % tall grass.zip/kit tufts) and open-land lattice step 1.15 m
    over the whole cell (55 % of the clump budget). Near tier target
    `Lerp(40000,72000,density)` / 1.7M tris total. Far tiers have no near
    layer, so a cell at >240 m is cover only.
  **Trap:** `FmRoadDistAt` is a 30 m grid; use `FmGrassDistM` (2.5 m) for
  road clearance or tufts land on the asphalt.
  Far fade pass (Dec 23 2026): both grass shaders lower tips from 58 % of
  `_GrassFarDist` (220 m) and dissolve by dithered fade (interleaved
  gradient noise) to 100 %, so far grass fades instead of popping or
  rendering full size to the horizon (`Karera/Foliage` had no far code
  before; kit grass got `GrassKitMat`, trees/bushes keep 0). Grass tier
  constants sit around the fade: near enter 200 m / keep 170 m, mid clear
  240 m. The moving car ring and its `_GrassRing` fade were removed (Dec 23
  2026) because the ring rebuild made new tufts fade in ahead of the car.
  Measured Dec 23 2026 (built player 13:10, Intel UHD, `-park 1688,-11670
  -perf`): near cell 18,5 = 27,730 pieces (incl. ~5.4k grass-vegetation
  patches) / 1,689,276 tris + 9,821 cover pieces / 58,926 tris; 59-60 FPS
  steady after load (first load window ~32-38 FPS). Dev flag
  `-park x,z[,fx,fz]` parks the car at exact world x,z (off-road allowed) for
  grass checks. Karera/Lite grass path (`_WindStrength > 0`): `_GrassFarDist`
  220 m on GrassPackMat (near layer) and 900 m on `GrassCoverMat` (cover
  layer): tips fold down and pixels dither out from 70 % to 100 % of that
  distance; grass pixels skip the shadow-map fetch. Car collision: `GameManager.Update` sets globals
  `_KareraGrassCar` (xyz + 2.4 m radius) and `_KareraGrassCarFwd`; blades in
  the car capsule fold down/away (vertex alpha = blade height weight baked by
  `FmTexAddOak(..., grassWind: true)`).
  Keep the budget, the 60/40 short/tall split, the lattice step and the turf
  overlap <= 1.25x: 3x turf overlap dropped Intel UHD from 60 to 31 FPS.
  Unity guidance checked Dec 2026: URP SRP Batcher over per-material GPU
  instancing, overdraw is the main integrated-GPU fill cost, and GPU Gems 2 /
  jittered-grid notes give even scatter (merged chunk meshes kept, no extra
  instancing path). Details: `Docs/AgentsCookbook.md` "Roadside grass fields"
  / "Bermuda turf" / "Turf ground patches"; easier-driving grip/steer/TCS/ESC/brakes
  and forgiving surfaces (`CarTuningVerify` mirrors the rear-grip formulas).
- Scenic Vista pass (Dec 2026, scenery): fullmap palette deepened (sky
  0.15/0.37/0.68, fog 0.63/0.77/0.89 pale-blue horizon haze; fog start
  280 m, cloud coverage 0.52, warm-white clouds); `Karera/SkyClouds` draws
  rim-lit clouds + two layered hazy mountain silhouettes (`dir.y < 0.30`);
  `BuildFullMapFarTerrain` continues the edge DEM into procedural
  ridged-fBm ranges outside the map bounds (peak 1023 m, same 47k-tri
  collar mesh, outer rim falls past the 4.2 km fog end); `FmTerrainColor`
  uses natural greens, olive meadow drifts, field patchwork, rock strata,
  altitude cooling and ~1.1 km baked cloud dapple; foliage harmonised
  (`Karera/Foliage` lift x1.08/1.23/1.04, kit/grass tints, lime tiles of
  `PlantsKitAtlas.png` retinted by `Tools/retint_plants_atlas.ps1`).
  In-game Intel UHD: 58-60 FPS at cells 12,8 / 18,5 and tile C1. Details,
  research sources and traps: `Docs/AgentsCookbook.md` "Scenic Vista pass".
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
- `UpdateRaceProgress` samples the nearest road every 0.25 s. Races start
  the off-road warn/timer past 20 m and return after 1.2 s, past 20 m (was
  22 m), or when far below the road; the flipped-car return is races only.
  Free Drive has no automatic off-road return, so the player
  can drive anywhere; manual R/F and map-edge/fall-through and flipped-car
  safety returns are separate.
