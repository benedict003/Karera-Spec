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

### 1. Cabarroguis Loop was built at 0.5× real scale
Commit `b5fe182` ("Half-size Quirino (7.03km)") regenerated the loop at
exactly half size about origin (0,0) = lon 121.520 / lat 16.487.
Inverse applied: every point `x,z ×2` (elevations were already real metres,
unchanged). Spline length **6,999 m → 14,026 m** (the original 14.03 km OSM
loop). Matching updates: `scenery_roads.json` coords ×2, gas-station OSM
positions ×2, landmark anchors (church/school/town circle) ×2, convenience
store arc position 1074 → 2148 m.

### 2. Malico sprint was built at 0.46638× horizontal scale, mountains ×5.5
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

### 3. Player cars were shrunk to 85%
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

### 4. Chase camera was lowered 15% to match the shrunken cars
Offset y 1.9125 → **2.25 m** in code and in all three scene assets
(2.25 m is back above the true 1.35 m roofline with the road ahead clear).

### 5. Full Map buildings were all exactly 8.5 m tall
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

## Deliberately unchanged (artistic, not scale errors)

- Quirino's procedural rolling hills and the horizon ridge ring: the real
  Cabarroguis plain is flat; the ring/hills are distant scenery beyond the
  mapped road corridor (the Sierra Madre front that actually bounds this
  region rises ~1,000 m at 15–25 km). Road alignment itself is exact OSM.
- Malico bench cross-section (cut wall / fill slope in metres beside the
  asphalt): that is how the real mountain road is benched.
- Malico terrain outside the DEM rect falls back to procedural ridges;
  the DEM rect covers the road corridor and most of the ground grid.
