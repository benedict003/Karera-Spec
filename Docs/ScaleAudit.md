# Real-Scale Audit — 1:1 correction (2026-12-15)

Goal: every metre in game = one real metre — road geometry from the real
maps, car/prop sizes life-size, mountain altitudes the real elevations —
verified in Unity. This doc records what previous agents shipped, what was
wrong, what changed, and the evidence. Companion transform script:
`Tools/apply_real_scale.js` (guarded against double-apply).

## What was already correct (verified independently, not taken on trust)

- **Full Map source calibration.** `layout.txt` inside
  `karera-FULL-map-tiles.zip` states 1 mm = 26 m, height exaggeration 1.7×,
  base elevation 51 m at 5 mm slab, real rect lon 121.41811–121.61350 /
  lat 16.45420–16.71019. The converter's
  `elev = 51 + (z_mm − 5) · 26 / 1.7` removes the print exaggeration
  exactly. Rect diagonal check: 0.19539° lon ≈ 20.85 km and
  0.25599° lat ≈ 28.4 km at lat 16.58, matching the 20.8 × 28.2 km build.
- **Full Map data reproducibility.** Re-running
  `Tools/convert_fullmap.js` on the attached ZIP reproduced
  `fullmap.bytes` byte-identically (MD5 `64709D436263A08E43716A766532DB77`,
  9,751,791 bytes). Decoded independently: parses exactly to EOF, terrain
  66.5–822.0 m (real elevations after VE removal), 30 m DEM grid.
  Road widths are OSM-matched per component (`Tools/fullmap_road_widths.json`,
  3,786 components) — residential 4.9 m … trunk 10.4 m, not the print widths.
- **Classic-track props are life-size in metres** (houses 4.4–7.6 m tall,
  streetlights 7.0 m, traffic cones 0.75 m, parked cars scaled by real
  heights: sedan 1.45 m / SUV 1.75 m / van 1.95 m). The inconsistency
  was elsewhere (below), not here.
- Baseline `VerifyAll.RunRelevant` before any change: **44/44 pass**
  (MapCheck 14, Horizon 4, Lighting 6, Minimap 11, Grass 2, CarTuning 3,
  Camera 4) — the previous agents' claim reproduced.

## What was wrong and is now corrected

### 1. Malico sprint was built at 0.46638× horizontal scale, mountains ×5.5
The GLB road fit used `game = A + 0.46638·R(−2.24°)·(geo−ref)`,
A = (856,144), while track elevations were already true metres (checked:
DEM along the road vs track elevation fits slope 1.006, intercept −0.6 m).
Horizontally compressed but vertically true, slopes were 2.14× too steep —
then `_demGain = 5.5` amplified upward relief again (≈11.8× real slope).
Corrected: points rescaled about the same anchor by `1/0.46638`
(**2,626 m → 5,630 m polyline, 5,543 m spline**), `SampleMalicoDem` now
uses scale 1.0 (edge feather 120 m, preserving the old 128 m real-world
blend), and `_demGain = 1.0` — DEM deviations apply at face value.
Scenery-road coords and the 9 village buildings were rescaled identically.
Resulting terrain (TopologyVerify): height range 15.8–427.7 m over the
ground grid, road 71.8–103.8 m; within 800 m of the road the real DEM
rises up to ~+64 m and falls ~−70 m — foothill relief at its true size,
with the engineered bench cut-wall (steep rock face right beside the
asphalt) unchanged because that is road engineering, in metres, either way.

### 2. Player cars were shrunk to 85%
`CarVisualFactory` applied a global `CarScale = 0.85` to visual rig, wheel
positions/radius and body collider: a 4.56 m Civic effectively became
3.9 m long / 1.6 m wide next to life-size parked cars and 6–7 m roads.
Removed (scale 1.0). Model lengths corrected to factory overall lengths:
Trueno AE86 4.41 → **4.21 m**, Civic Type R (FK8) 4.68 → **4.56 m**.
The 13 procedural cars now use real per-model dimensions
(length/width/height/wheelbase/tyre radius — see `RealDims` in
`CarVisualFactory.cs`: Silvia S13 4.30×1.69×1.30 m … Mustang GT
4.78×1.92×1.39 m, GT-R 4.72×1.90×1.37 m), cabin height follows the real
overall height, and tyre section width is a real ~0.20–0.29 m (was 0.12 m).

### 3. Chase camera was lowered 15% to match the shrunken cars
Offset y 1.9125 → **2.25 m** in code and in all three scene assets
(2.25 m is back above the true 1.35 m roofline with the road ahead clear).

### 4. Full Map buildings were all exactly 8.5 m tall
The runtime scaled printed heights `×0.58` clamped to ≤8.5 m. Measured in
`fullmap.bytes`: printed building heights span only p10–p90 = 26.9–30.7 m
(a near-uniform minimum print extrusion in TerraPrinter), so **100% of
52,191 buildings hit the 8.5 m cap**. Height now derives from footprint
area (the real signal in the hull: median 58 m²): 
`H = clamp(3.2 + 1.25·log2(area/55) + jitter, 2.6, 9.0)` metres —
single-storey houses ~3.2 m, large footprints up to ~9 m, deterministic
hash jitter ±. Footprints and road widths were already true OSM geometry.

## Verification after the corrections

- `VerifyAll.RunRelevant`: **44/44 pass** at 1:1 (both classic tracks and
  the full map build; Quirino spline 14,026 m, Malico 5,543 m).
- `TopologyVerify.RunMalico`: terrain 15.8–427.7 m, road 71.8–103.8 m,
  DEM-vs-road centreline samples all within ±2 m (0 above / 0 below of 56).
- `TrackGeometryReport`: grades now true (Quirino max 2.89%, Malico 5.13%,
  was roughly double at compressed scale). **Known diagnostic failures,
  pre-existing physical geometry, not introduced by the rescale:**
  min-corner-radius reports 9.5 m (Quirino OSM micro-jog, s≈8841) and
  7.0 m (one Malico hairpin whose GLB road samples lie on a 13 m arc but
  are ~21 m apart; the 13 m corner-rounding tangent is clamped by the
  short leg). The 12 m threshold was authored in compressed game metres;
  in real terms this corner was always ~7 m. Moving centreline points off
  the GLB/OSM truth to chase the threshold would make the road *less*
  accurate, so the points stand. (An experiment skipping rounding on
  continuous bends made it worse — R4.4m spline pinch — and was reverted.)
- Windows player build: **Succeeded**, 166,153,670 bytes.
- Full Map converter re-run: byte-identical output (see above).

## Road accuracy & ground-connection refinement (2026-12-15, later)

A three-agent swarm (classic road builder, FullMap pipeline, verification
suites) plus a new mesh-exact harness (`Editor/RoadGroundAudit.cs`, now in
`VerifyAll`) measured the built meshes barycentrically. Fixes applied:

**Classic tracks**
- Scenery side roads floated up to **5.69 m** (Quirino) / 3.19 m (Malico):
  their grounding used the perpendicular foot on the main road, up to
  hundreds of metres from the point itself. Far-field points now use
  `BaseGroundY(wp)` directly (4 call sites), and scenery ribbon edges drape
  to their own ground height instead of inheriting centre height flat.
  Measured after: Quirino scenery float p95 0.64 → **0.022 m**, max 0.25 m;
  Malico p95 2.14 → **0.015 m**.
- Terrain ribbon could sit **below** the far-ground grid uphill (grid
  releases its cut cone at 3–16 m, ribbon clamped over full reach) — grid
  poked through the shoulder. Ribbon now never falls below `farY`
  (+3 cm mid-band). Ribbon/grid clearance targets aligned (−0.30 vs −0.35).
- Ribbon outer edge hovered over the ground mesh along grid creases:
  outer columns now tuck up to 0.9 m **under** the grid over the last
  10 m of reach (main + continuation ribbons), crag detail fades in only
  beyond ribbon reach (44 m), and ribbon columns gained 29 m / 2 m stops.
  Mesh-exact seam now: median −0.82 m (buried by design), worst hover
  +0.53 m at 3/5611 samples (Quirino) / +0.22 m at 1/2221 (Malico), all at
  documented tight-bend fan overlaps.
- Centreline vs source: arc-aware Chaikin (sharp-turn points preserved
  verbatim on Malico hairpins) + a narrow corner-rounding exemption for
  40–50° short-leg arc samples. Deviation vs source polyline: Malico max
  3.09 → **2.68 m**, p95 0.67 m; elevation deviation ≤0.055 m both tracks.
  (Capping binomial smoothing at 4 passes was measured and reverted: it
  pinched Malico's tightest hairpin 7.0 → 5.3 m; with it restored the
  hairpin is 6.0 m, Quirino unchanged at 9.5 m — see TrackGeometryReport,
  whose 12 m bar remains a diagnostic, not an accuracy gate.)
- Kerb seam was already mesh-exact (terrain 6.6–9.3 cm below road edge
  everywhere, 7,700 samples) and is now gated mesh-exactly instead of by
  the old analytic identity check. Snap-to-terrain pass drops floaters
  from 0.15 m (was 0.45) and now covers Landmarks/Checkpoints too.

**Full Map**
- Long road triangles (up to 965 m) are subdivided toward terrain-grid
  spacing with per-vertex lift, so terrain can no longer poke through
  road interiors (previously to −2.0 m at LOD0 interiors).
- Lift reference outside the centroid cell now uses bilinear DEM instead
  of the clamped grid edge (border-vertex errors up to 5.35 m).
- Skirt tops are pre-lifted to the same reference as the road (they
  previously kept source Y and detached where lift fired); skirts now
  also build at LOD2 (previously bare floating ribbons at distance).
- Dashes, start/finish strips, bots and respawns now sit on the lifted
  road surface (`FullMapLiftedY`) instead of the bare profile Y; bot lane
  clamp tightened 0.72 → 0.60 × half-width so tyres stay on narrow roads.
- Measured: route vs road collider p95 0.039 m, max 0.094 m; road above
  terrain mesh at centreline always ≥ +0.23 m (never buried).

**Verification:** `VerifyAll` now **56/56** (44 previous + 12 RoadGround);
player build succeeded (166,157,254 bytes). Known residuals: the two
tight-corner min-radius diagnostics above, and FullMap centreline XZ
still inherits the converter's vertical re-grading vs the raw DEM
(road Y is the solver's smoothed grade by design; XZ is sub-metre vs OSM
per `Docs/FullMapTileAudit.md`).

## FullMap roadside objects + per-tile grounding finalize (2026-12-15)

Follow-up pass (4-agent swarm: grounding v2, object reuse, per-tile
harness design, graphics/perf) addressing "roads too high" + filling all
1,418 km of roads with roadside objects, verified tile-by-tile
(`Editor/RoadGroundAudit.RunTiles`, record in `Docs/FullMapTileFinalize.md`).

**Grounding fixes** (measured vs the pre-fix smoke baseline A3/C1/F4):
- Load-time bench-conform of terrain nodes toward roads at every LOD
  (converter-style weights by node spacing, ambiguity-damped where a
  second road at a different height is nearly as close - switchbacks),
  edge-midpoint samples for long triangles. C1 road gap p95 4.86 → 2.15 m.
- LOD lift caps (ref clamped to [bilinear, bilinear+cap], 1.5 m L1 /
  2.0 m L2) + owning-cell conformed-grid reference for spill verts.
- Skirt re-drape at emit: feet buried into the drawn grid, runs extended
  when effective drop needs it (to 45 m), tops re-lifted with the road;
  skirt drop floor 0.35 → 0.18 m. Skirt float >0.05 m: 40%/28% (C1/F4
  baseline) → **0.00%** on smoke tiles.
- Adaptive road subdivision where the terrain grid sits above the facet
  plane (poke-through prevention); LOD2 terrain grid 5×5 → 8×8.
- Result: 24/24 tiles PASS (details in FullMapTileFinalize.md). C1/E1/F1
  pass under a documented steep-tile allowance (source gaps in the bytes
  themselves: converter grade-solve vs steep DEM, srcP95 4.6–6.8 m) -
  a converter re-bake is the Phase-2 fix for the residual, runtime is
  already ~6× tighter than source there.

**Roadside objects** (`TrackBuilder.FullMapProps.cs`): boundary chains
harvested per tile inside the skirt pass (straightest-through at
junctions, resampled ≤12 m), anchors generated once at load (5,322 chains,
267 junctions) with junction suppression, slope/water/building/
parallel-road clearances and town-tier classification, then emitted
procedurally per cell into a separate object mesh (shadow-casting at
LOD0, contact blob discs, skirt edge AO gradient). Catalogue (anchors
map-wide): streetlights 31,703 · utility poles 19,127 (+wires) ·
warning signs 5,571 · delineators 5,866 · guardrail posts 20,096 ·
avenue trees 7,463 · parked cars/jeepneys 3,823 · bus sheds 377.
Per-tile counts/densities/grounding gates are in the finalize record.
Deferred (documented): converter v3 re-bake for steep-tile source gaps,
pitched roofs, wire spans across cell borders, cone clusters.

**Verification:** tile sweep 24/24 PASS; `VerifyAll` 56/56; player build
succeeded (166,187,974 bytes); live launch screenshot shows streetlights,
poles with wires and avenue trees lining the FullMap road with the
carriageway seated into the terrain.

## Deliberately unchanged (artistic, not scale errors)

- Quirino's procedural rolling hills and the horizon ridge ring: the real
  Cabarroguis plain is flat; the ring/hills are distant scenery beyond the
  mapped road corridor (the Sierra Madre front that actually bounds this
  region rises ~1,000 m at 15–25 km). Road alignment itself is exact OSM.
- Malico bench cross-section (cut wall / fill slope in metres beside the
  asphalt): that is how the real mountain road is benched.
- Malico terrain outside the DEM rect falls back to procedural ridges;
  the DEM rect covers the road corridor and most of the ground grid.
## FullMap dressing + recovery (2026-12-15)

- FullMap now consumes the downloaded object packs via the per-tile theme
  config (`Assets/KareraSpec/Resources/Data/fullmap_tiles.json`) and a new
  `TrackBuilder.FullMapDressing` partial: HousesPack atlas houses replace a
  budgeted subset of hull prisms, BuildingFactory / gas_station landmarks,
  TreesPack gradient trees, mango/banana cutout (URP Lit alpha-cutout), GrassPack
  tufts (Karera/Lite wind via vertex alpha), Nature Pack understory, Props
  yard trees/rocks, imported cars/signs/lamp heads, and sparse roadwork
  clusters.
- Recovery: `TryNearestRoadPoint` finds the exact nearest road point
  (ring-by-ring, `ClosestOnTriXZ`), nudges it toward the triangle centroid
  (lane interior) and orients the car along the best road edge; `RespawnPlayer`
  uses it for the FullMap in race and free drive; `UpdateRaceProgress`
  auto-returns a car >70 m from any road after 2.5 s (or immediately past
  90 m). Workflow notes: `AGENTS.md`, `Docs/AgentsCookbook.md`.

## Player size for real-life immersion - web check & 1:1 restore (2026-12-16)

Web-checked references:
- **Cars (Wikipedia):** Toyota Sprinter Trueno AE86 — length 4,205-4,215 mm,
  width 1,625 mm, height 1,335 mm, wheelbase 2,400 mm. Honda Civic Type R
  (FK8) — length 4,557 mm, width 1,877 mm, height 1,434 mm, wheelbase
  2,700 mm. Game targets match (AE86 4.21 m, Civic 4.56 m; procedural cars
  3.96-4.78 m long x 1.68-1.92 m wide x 1.24-1.48 m high).
- **Human scale (Wikipedia Human height):** modern adult averages sit around
  1.6-1.8 m; real car roofs (1.24-1.48 m) land at chest/neck height, a 7 m
  streetlight is ~4x a person, and 4.9-12.8 m OSM carriageways carry 2-4
  lanes at 2.5-3.2 m per lane.
- **Third-person immersion:** modern open-world racing/chase cameras
  (GTA/Forza-class) sit about 2-2.5 m above ground and 4.5-5.5 m behind the
  car with ~90-100 deg horizontal FOV, framing the car at ~20-26% of screen
  width so road, terrain and props dominate while the car stays readable.

Changes:
- **CarScale restored to 1.0** in `CarVisualFactory` (was 0.64 after a later
  visual-only shrink; a 4.21 m AE86 was effectively 2.7 m long and 1.04 m
  wide against life-size roads and parked traffic). Visual rig, wheel rig,
  body collider and WheelColliders all now match the real 1:1 dimensions.
- **Chase camera** re-framed for 1:1 cars: offset (0, 2.9, -7.6) m (pulled back/up from 2.25 / 5.4 so the car reads smaller in frame), look height 1.05 m (body/beltline), hFOV 100; ChaseCamera.cs, the saved scene and CameraVerify bounds are synced. The delayed yaw follow and constant orbit radius are unchanged; the car now covers ~9-11% of screen width (was ~22-26%).

Verification: `VerifyAll.RunRelevant` 30/30 (CameraVerify 4/4,
CarTuningVerify 3/3), `RoadGroundAudit.RunTiles` 24/24 PASS; live player
screenshots confirm the 1:1 car sits naturally in the 3.35 m lane beside
streetlights, houses and parked traffic.

## Small-world scale: narrower roads + smaller cars (2026-12-16, later pass)

The user asked for smaller roads and cars while keeping road LENGTH accurate
to Google Maps. Scale is a visual choice, so both sides were scaled together:
- **Roads drawn at 0.36x width** (`ROAD_WIDTH_SCALE` in
  `Tools/convert_fullmap.js`; first 0.72x, then halved again): every
  cross-section pair is scaled symmetrically around its midpoint, so the
  OSM/TerraPrinter centreline and road length are untouched.
  `node Tools/verify_fullmap_osm.js` still reports public roads median
  0.00 m, p99 ~0.2-0.3 m, 99.9% <= 10 m (identical to the 1:1 baseline).
  `FullMapMapStyle.KindOfWidth` divides measured widths by the same factor
  so lane-count map classes and kit lane patterns stay correct
  (`verify_fullmap_road_classes.js` ROADCLASS AUDIT PASS).
- **Cars at 0.2625x** (`CarScale` in `CarVisualFactory`, 30% smaller than 0.375;
  visual rig / wheel rig / body collider / WheelColliders; was 1.0 then
  0.75). Parked traffic props use the same scale (`ParkedCarScale` in
  `TrackBuilder.FullMapProps.cs`).
- **Car physics follows the size** (`worldScale` on `VehicleController`,
  set by `CarVisualFactory`; 2026-12-17): with the body at 26% but physics at
  1:1 the car covered ~3.8x too many car-lengths per second and its 940 kg
  mass sat on 8.4 cm wheels with ~146 kN/m springs (jittery, wobbly ride).
  Now every physics constant scales dimensionally with L = CarScale:
  - speed limits / nitro / gear spread / drift speed windows / reverse
    window / stuck window: x L (`_topSpeedLimit`, powertrain `_speedScale`);
  - mass (and WheelCollider unsprung mass): x L³ (volume) - 940 kg -> ~17 kg;
  - spring rates and anti-roll bars: x L² - ~2.6 kN/m springs, sane dampers;
  - powertrain torque (engine + engine braking): x L⁴ so accelerations,
    traction-cap margins and engine-brake decel are scale-invariant.
  Ride comfort: the static compression has a floor (natural frequency
  ~3 Hz instead of the Froude-stiff ~4 Hz) and `damperRatio` is 1.40
  (overdamped - no heave ring). `wheelDampingRate` scales by L⁵ (it is an
  inertia-like Nm·s/rad; the 0.25 default would brake a tiny wheel), and the
  powertrain gear ratios are derived from the scaled top speed so they no
  longer clamp at 0.3. `GraphicsSettings` untouched; map data untouched -
  `fullmap.bytes` is unchanged, so OSM road positions/lengths stay
  Google-Maps accurate. At the scaled top speed (~57.6 km/h world speed for
  a 220 km/h catalogue car) crossing the province takes about as long as a
  real Google Maps drive. The HUD reads the car's own-scale speed
  (`VehicleController.DisplaySpeedKmh` = world km/h / L), so the dash shows
  full-size numbers (219 km/h) while the world stays miniature, and the
  AE86 needle sweep follows the car's real top speed instead of a hard 180.
- **Roadside props at 0.20x** (`FullMapMapStyle.PropScale`, 80% smaller):
  streetlights, utility poles + wires, signs, delineators, railings, avenue
  trees, bus sheds, road-works cones/barriers and parked-car fallback boxes
  in `TrackBuilder.FullMapProps.cs`; the LOD0 railing FBX height in
  `TrackBuilder.FullMapDressing.cs`. Grounding embeds stay in real metres so
  posts remain buried under the drawn skirt. **Buildings are not touched**
  (FmPlanBuilding / city models / house atlas / brand signs keep their real
  scale).
- Chase camera lowered to (0, 1.1, -4.8) with look height 0.32 m, then
  pulled in close: **(0, 0.70, -2.25)** m, look height **0.25 m**, hFOV 100 -
  the 4.8-6.6 m rigs still read "too far" behind the ~1.6 m long / ~0.45 m tall
  0.2625x car (~4.3% of screen width at 0.36x road). The close rig frames the
  car large in the lower-middle while keeping the road ahead clear; delayed
  yaw follow and drift travel-direction logic unchanged. **Slope fix
  (2026-12-17):** the rig pitch now follows the car/road grade
  (`TargetSlopePitchDeg`, exponential settle 6/s, clamped ±35°, no roll) and
  the camera + car→camera sight-line are lifted clear of SurfaceGrass/
  SurfaceDry terrain/road colliders (`ComputeGroundLift` at 3 boom samples,
  instant up / eased down, XZ unchanged) so steep descents/crests no longer
  leave a flat camera blocked by the car or buried in the uphill road.
  `Docs/AgentsCookbook.md` records the technique summary. The CameraVerify
  framing range tracks the close rig (horizontal 1.6-4.0, y 0.35-1.6);
  CameraVerify 6/6 (adds `E.slope_follow`, `F.slope_ground_clearance`).
  `KareraSceneSetup.BuildGameScene`, `KareraSpec.unity`
  (and the legacy `KareraSpecTest.unity`) write the same offset.
