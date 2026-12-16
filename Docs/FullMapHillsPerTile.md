# FullMap Hills Per Tile (A1..F4) - 2026-12-16

Goal: make the real Quirino hills read **more vertical** (steeper real
hillsides/cliffs) and **wider** (broader high-ground massifs) while preserving
real-DEM accuracy and the OSM road network, tuned per tile against Google Maps.

## Method (real DEM anchored)

- Source: 30 m DEM in `Resources/Data/fullmap.bytes` (elevation 66.5-822.0 m,
  vertical exaggeration already removed at 1:1). No synthetic hills are added;
  the existing hills are given a per-tile monotone contrast + high-ground
  widening curve: `f'(t) = 1 + hillSteep*cos(2*pi*(t-c)) + hillWide*pi*cos(pi*t)`,
  where `c` is each tile's slope-weighted elevation fraction (the real
  hillside band), `f(0)=0`, `f(1)=1`. The per-tile warp deviation from the
  raw DEM is capped at **8% of the tile relief** (max |dh| 53.9 m on C1) and a
  140 m border feather keeps tile seams watertight.
- Runtime terrain LOD grids refined from 20/10/8/4 to **24/16/12/8** so shaped
  ridges render with their real steepness instead of coarse-grid rounding.
- Colour/vegetation: steep faces get a forest-matched dark-green belt plus
  per-tile `hillRock` exposed rock/cliff strata (rock starts ~20 deg, full
  cliff ~40 deg); rugged tiles get 1.0-1.38x tree density (slopes up to
  40 deg); parks/water/trails tuck under cliffs instead of hanging as sheets.
- Google Maps checks (browser, Google Maps terrain/satellite):
  - Terrain view ~16.58 N, 121.52 E (Diffun/Cabarroguis/Santiago): broad flat
    Cagayan Valley -> low-steepness knobs on A2-A4/B3-B4/C3-C4/D3-D4/E3-E4.
  - Satellite view ~16.50 N, 121.48 E and ~16.47 N, 121.47 E: dark forested
    Cordillera/Caraballo ridges west/south-west around Tukod/Darubba/Aglipay ->
    high `hillSteep` 0.42-0.48, `hillRock` 0.70-0.95 and denser forest on
    A1/B1/C1/C2/D1/E1/E2/F1-F3.
  - Road alignment is untouched; `node Tools/verify_fullmap_road_classes.js`
    and the OSM audit tool remain the road-accuracy gates.

## Per-tile audit (`node Tools/verify_fullmap_hills.js`)

All 24 quadrants PASS. `relief` = raw DEM min-max and shaped min-max (m);
`max|dh|` = largest vertical change; `slope` = mean terrain slope; `>30deg%`
= share of terrain samples steeper than 30 degrees; `highArea%` = share of
tile above 62% of its relief threshold (width proxy). Runtime shaping is faded
out within **120 m** of any road and reaches full strength beyond **360 m**
(road-corridor mask), so road bench/conform/prop audits stay identical near
every carriageway.

| Tile | Theme | Steep | Wide | Rock | center c | Relief raw->shaped | max\|dh\| | mean slope | >30deg% | highArea% | Verdict |
|---|---|---:|---:|---:|---:|---|---:|---|---|---:|---:|---|
| A1 | highland | 0.42 | 0.020 | 0.70 | 0.33 | 98-470 -> 98-470 | 29.8 | 8.7->9.2 | 1.4->3.3 | 4.6->7.4 | PASS |
| A2 | forest | 0.24 | 0.006 | 0.35 | 0.36 | 81-118 -> 81-118 | 2.6 | 1.4->1.4 | 0.0->0.0 | 5.9->6.0 | PASS |
| A3 | town | 0.26 | 0.007 | 0.35 | 0.41 | 71-105 -> 71-105 | 1.2 | 2.3->2.3 | 0.0->0.0 | 9.8->9.8 | PASS |
| A4 | farmland | 0.20 | 0.005 | 0.30 | 0.32 | 66-108 -> 66-108 | 2.7 | 2.1->2.1 | 0.0->0.0 | 3.8->4.4 | PASS |
| B1 | ridge | 0.46 | 0.022 | 0.90 | 0.36 | 101-709 -> 101-709 | 48.7 | 12.2->13.2 | 2.3->5.6 | 10.8->15.9 | PASS |
| B2 | forest | 0.44 | 0.018 | 0.70 | 0.26 | 85-519 -> 85-519 | 34.7 | 4.2->4.3 | 0.4->0.8 | 3.0->3.8 | PASS |
| B3 | valley | 0.32 | 0.010 | 0.45 | 0.32 | 78-174 -> 78-174 | 7.7 | 3.0->3.0 | 0.0->0.0 | 4.0->4.6 | PASS |
| B4 | farmland | 0.20 | 0.005 | 0.30 | 0.41 | 70-109 -> 70-109 | 2.2 | 2.4->2.4 | 0.0->0.0 | 7.2->8.9 | PASS |
| C1 | highland | 0.48 | 0.024 | 0.95 | 0.43 | 148-822 -> 148-822 | 53.9 | 18.4->19.5 | 4.8->11.5 | 21.4->24.6 | PASS |
| C2 | forest | 0.46 | 0.020 | 0.80 | 0.23 | 101-522 -> 101-522 | 34.2 | 9.3->10.0 | 2.4->4.0 | 1.5->2.4 | PASS |
| C3 | town | 0.30 | 0.010 | 0.45 | 0.37 | 82-175 -> 82-175 | 7.5 | 4.3->4.5 | 0.0->0.0 | 4.2->5.1 | PASS |
| C4 | farmland | 0.20 | 0.005 | 0.30 | 0.41 | 77-115 -> 77-115 | 2.0 | 2.6->2.6 | 0.0->0.0 | 9.8->10.6 | PASS |
| D1 | highland | 0.44 | 0.020 | 0.80 | 0.32 | 133-457 -> 133-457 | 25.9 | 12.4->13.5 | 1.3->3.1 | 4.3->6.9 | PASS |
| D2 | valley | 0.42 | 0.018 | 0.65 | 0.27 | 110-344 -> 110-344 | 23.4 | 7.6->8.2 | 0.4->0.5 | 2.8->4.2 | PASS |
| D3 | valley | 0.34 | 0.012 | 0.50 | 0.31 | 90-178 -> 90-178 | 7.0 | 3.4->3.6 | 0.0->0.0 | 2.8->3.2 | PASS |
| D4 | farmland | 0.20 | 0.005 | 0.30 | 0.35 | 84-129 -> 84-129 | 2.8 | 2.5->2.6 | 0.0->0.0 | 5.8->6.7 | PASS |
| E1 | highland | 0.46 | 0.022 | 0.85 | 0.37 | 139-545 -> 139-545 | 32.5 | 15.0->16.2 | 1.6->3.5 | 10.6->14.9 | PASS |
| E2 | ridge | 0.46 | 0.022 | 0.85 | 0.33 | 117-529 -> 117-529 | 33.0 | 13.6->14.7 | 1.6->4.7 | 9.2->13.1 | PASS |
| E3 | forest | 0.42 | 0.018 | 0.65 | 0.20 | 96-342 -> 96-342 | 19.6 | 5.5->5.9 | 0.1->0.1 | 1.1->1.6 | PASS |
| E4 | valley | 0.40 | 0.016 | 0.60 | 0.42 | 94-216 -> 94-216 | 13.5 | 5.6->5.9 | 0.0->0.0 | 11.5->16.6 | PASS |
| F1 | highland | 0.46 | 0.022 | 0.85 | 0.41 | 192-577 -> 192-577 | 30.8 | 16.5->17.6 | 4.1->9.5 | 18.1->23.8 | PASS |
| F2 | ridge | 0.46 | 0.022 | 0.80 | 0.42 | 119-550 -> 119-550 | 34.5 | 13.5->14.4 | 1.2->2.8 | 19.5->25.3 | PASS |
| F3 | forest | 0.44 | 0.020 | 0.80 | 0.35 | 117-469 -> 117-469 | 28.2 | 12.0->12.8 | 1.5->2.7 | 10.8->14.6 | PASS |
| F4 | valley | 0.42 | 0.018 | 0.75 | 0.32 | 89-293 -> 89-293 | 16.4 | 10.7->11.4 | 2.5->3.4 | 5.9->9.9 | PASS |

Global: world elevation range **66.5..822.0 m -> 66.5..822.0 m** (unchanged),
max |dh| 53.9 m, mean slope **7.88 -> 8.39 deg (+6.5%)**; all hill tiles
gain steep-face area and high-ground footprint while flat valley/farm tiles
shift by only ~1-3 m.

## Verification notes
- `node Tools/verify_fullmap_hills.js`: **HILLS AUDIT: PASS (24/24)**.
- `node Tools/verify_fullmap_road_classes.js`: **PASS** (OSM road widths
  unchanged, 24/24 quadrants).
- `RoadGroundAudit.RunTiles` and `VerifyAll.RunRelevant`: see
  `Docs/FullMapReport.md` for the latest run numbers.
