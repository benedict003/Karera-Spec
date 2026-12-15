# Full Map — Per-Tile Accuracy Audit (all 24 quadrants)

Generated from the 24 TerraPrinter 3MF tiles (A1–F4, 20.8 × 28.2 km) compared against fresh OpenStreetMap extracts for every tile bounding box. Metrics are horizontal centreline distances in metres (route frame 1:1 real scale).

## Overall result

- **Alignment accuracy (OSM public highways → tile roads):** median **0.09–0.45 m** per tile; p90 **0.46–1.21 m** per tile; **95.2–99.8%** of OSM sample points within 10 m (all public classes, excluding service/private; private gated roads and clipped tile-edge slivers account for the tail).
- **Coverage (tile roads → OSM):** median **0.08–0.47 m**; p95 **≤5.8 m**; **99.7–100%** of tile road vertices within 15 m of an OSM way (the few outliers are tiny unnamed/service stubs).
- **Geometry/seams:** rows A–E/F matched exactly (0.00 m); north–south column seams differed up to **9.45 m** (B1/B2) and are now averaged/welded in the converter; buried-road grid cells carved; roads sit on terrain with sloped embankments.
- **Widths:** TerraPrinter print widths are exaggerated (raw median 13 m). Previously all roads were scaled ×0.5 (still 20–45% too wide vs real OSM road widths). Now every road component is resized around its exact OSM centreline to the real width from its matched OSM highway class/lanes/width tags (3,786 components OSM-matched; remaining tiny/unmatched components use a calibrated fallback).

## Global width correction by OSM road class

| OSM class | Components | Raw tile width (m) | Old ×0.5 width (m) | Corrected real width (m) | Change vs old |
|---|---:|---:|---:|---:|---:|
| residential | 2132 | 13.0 | 6.5 | 4.90 | -25% |
| unclassified | 650 | 13.0 | 6.5 | 5.60 | -14% |
| tertiary | 379 | 15.6 | 7.8 | 6.20 | -21% |
| secondary | 141 | 18.2 | 9.1 | 6.80 | -25% |
| primary | 90 | 20.8 | 10.4 | 7.15 | -31% |
| trunk | 40 | 23.4 | 11.7 | 10.40 | -11% |
| service | 349 | 11.0 | 5.5 | 3.80 | -31% |
| trunk_link | 2 | 15.7 | 7.9 | 5.94 | -25% |
| secondary_link | 1 | 13.2 | 6.6 | 6.20 | -6% |
| tertiary_link | 1 | 13.1 | 6.6 | 5.90 | -10% |

Class width model: `width` tag if present; else `lanes × 3.05 m + 0.6 m`; else class defaults (trunk 7.6, primary 7.2, secondary 6.8, tertiary 6.2, unclassified 5.6, residential 4.9, living_street 4.2, service 3.8 m), clamped 3.5–16 m. Wide junction/plaza components (>25 m raw) keep a broader 10–16 m carriageway.

## Per-tile table

| Tile | Terrain (m) | Road km | Comps | OSM→tile med / p90 / ≤10m | Tile→OSM med / p95 | Buildings | Raw→new width med (m) | New widths by class (m) |
|---|---:|---:|---:|---|---|---:|---|---|
| A1 | 98–470 | 72.6 | 207 | 0.12 / 0.56 / 99.0% | 0.11 / 5.0 | 2713 | 13.0 → 5.0 | resi 4.9, uncl 5.6, serv 3.8, trun 12.8, tert 6.2 |
| A2 | 74–116 | 71.6 | 174 | 0.14 / 0.71 / 96.3% | 0.13 / 5.3 | 2737 | 13.0 → 4.9 | resi 4.9, uncl 5.6, seco 6.8, tert 6.3, serv 4.5 |
| A3 | 65–105 | 187.1 | 782 | 0.18 / 1.21 / 95.2% | 0.19 / 5.8 | 7101 | 13.0 → 5.1 | resi 4.9, tert 6.2, serv 3.8, seco 6.8, prim 8.3 |
| A4 | 63–108 | 101.8 | 335 | 0.22 / 0.89 / 96.3% | 0.22 / 5.7 | 2911 | 13.0 → 4.9 | resi 4.9, serv 3.8, uncl 5.6, tert 6.2, prim 6.7 |
| B1 | 100–709 | 40.2 | 83 | 0.09 / 0.54 / 99.6% | 0.08 / 2.8 | 1809 | 13.0 → 5.6 | resi 4.9, uncl 5.6, trun 10.4, serv 3.8, tert 6.0 |
| B2 | 85–519 | 80.2 | 181 | 0.13 / 0.70 / 98.0% | 0.12 / 5.6 | 5332 | 13.0 → 5.0 | resi 4.9, uncl 5.6, prim 7.2, serv 3.8, seco 6.6 |
| B3 | 75–173 | 78.3 | 184 | 0.17 / 0.72 / 97.0% | 0.16 / 4.0 | 4087 | 13.0 → 4.9 | resi 4.9, uncl 5.6, tert 6.2, serv 3.8, seco 7.3 |
| B4 | 68–108 | 59.4 | 161 | 0.19 / 0.68 / 97.3% | 0.18 / 5.5 | 2513 | 13.0 → 4.9 | resi 4.9, uncl 5.6, tert 6.2, serv 3.9, seco 6.7 |
| C1 | 148–822 | 30.3 | 36 | 0.18 / 0.57 / 99.8% | 0.15 / 0.4 | 582 | 13.2 → 5.6 | uncl 5.6, tert 6.2, resi 5.0 |
| C2 | 101–522 | 93.2 | 256 | 0.19 / 0.70 / 98.9% | 0.19 / 5.6 | 7281 | 13.0 → 4.9 | resi 4.9, serv 3.8, uncl 5.6, tert 6.1, seco 6.4 |
| C3 | 82–175 | 55.4 | 84 | 0.22 / 0.65 / 99.0% | 0.22 / 5.4 | 2201 | 13.0 → 5.1 | resi 4.9, uncl 5.6, seco 6.8, tert 6.2, serv 3.8 |
| C4 | 72–114 | 75.5 | 164 | 0.24 / 0.69 / 99.0% | 0.25 / 5.5 | 3521 | 13.0 → 5.0 | resi 4.9, uncl 5.6, serv 3.8, seco 6.2, tert 6.0 |
| D1 | 133–457 | 49.8 | 117 | 0.26 / 0.46 / 99.3% | 0.26 / 2.5 | 1256 | 13.2 → 5.6 | uncl 5.6, resi 5.0, seco 6.6, tert 6.2, serv 3.8 |
| D2 | 110–344 | 42.7 | 99 | 0.29 / 0.63 / 98.9% | 0.29 / 3.6 | 1970 | 13.1 → 5.2 | resi 4.9, uncl 5.6, tert 6.2, serv 4.0, seco 6.8 |
| D3 | 88–173 | 69.7 | 160 | 0.31 / 0.84 / 96.8% | 0.29 / 4.8 | 3998 | 13.0 → 5.2 | resi 4.9, uncl 5.6, tert 6.1, serv 4.1, seco 6.7 |
| D4 | 84–129 | 62.3 | 124 | 0.30 / 0.68 / 99.2% | 0.33 / 4.7 | 598 | 13.0 → 5.1 | resi 4.9, uncl 5.6, tert 6.2, serv 4.2, seco 6.8 |
| E1 | 139–545 | 34.2 | 73 | 0.34 / 0.56 / 99.7% | 0.35 / 2.8 | 1012 | 13.1 → 5.6 | uncl 5.6, resi 4.9, tert 6.2, serv 3.8 |
| E2 | 117–529 | 33.3 | 74 | 0.39 / 0.64 / 99.5% | 0.39 / 0.9 | 1262 | 13.1 → 5.6 | resi 4.9, uncl 5.6, tert 6.2, serv 3.8, seco 6.8 |
| E3 | 94–342 | 78.1 | 234 | 0.38 / 0.76 / 98.3% | 0.40 / 5.4 | 3422 | 13.0 → 5.3 | resi 4.9, tert 6.4, uncl 5.7, serv 3.8, prim 6.7 |
| E4 | 94–216 | 44.8 | 107 | 0.40 / 0.78 / 98.2% | 0.46 / 5.3 | 117 | 13.0 → 4.9 | resi 4.9, uncl 5.6, serv 4.2, prim 6.7, tert 6.2 |
| F1 | 192–580 | 16.3 | 58 | 0.40 / 0.65 / 99.4% | 0.38 / 1.8 | 564 | 13.2 → 5.6 | uncl 5.6, resi 4.9, tert 6.2, serv 3.8 |
| F2 | 119–550 | 18.2 | 45 | 0.43 / 0.63 / 99.4% | 0.46 / 4.4 | 875 | 13.1 → 4.9 | resi 4.9, seco 6.8, uncl 5.6, tert 6.2, serv 3.8 |
| F3 | 117–469 | 11.1 | 21 | 0.32 / 0.68 / 99.7% | 0.34 / 0.7 | 184 | 13.1 → 5.6 | resi 4.9, uncl 5.6, tert 6.2, serv 3.8 |
| F4 | 89–293 | 12 | 27 | 0.45 / 0.69 / 99.3% | 0.47 / 2.0 | 7 | 13.0 → 4.9 | resi 4.9, uncl 5.6, tert 5.6, prim 6.7 |

## Notes / exceptions by area

- **All 24 tiles:** public primary/secondary/tertiary/unclassified/residential roads align with OSM to sub-metre median accuracy; no tile has a systematic offset, rotation or scale error.
- **A3:** lowest raw OSM match (95.2% within 10 m) because the gated **Camella subdivision (Camella Road 1 Main, Road 2/3/4, `access=private`)** is excluded by TerraPrinter — intentional; public roads median 0.18 m / p90 1.21 m.
- **All tiles:** `highway=service` parking aisles/driveways are largely filtered by TerraPrinter; where present they are corrected to 3.8–4.8 m. OSM tracks/footways live in the map's separate Trails layer.
- **A1, A2, F4, F2, C2, E2, E4, B4, C3, D3:** the worst OSM→tile outliers are clipped boundary slivers (a road way crosses a tile edge and only a short stub falls inside the tile), plus unnamed private driveways. Their p90 remains ≤1.21 m.
- **D3:** one irregular 276 m junction/road component (87 vertices, non-standard ribbon grouping) keeps its source mesh; it is the only component not matched by the standard station-width normaliser.
- **F4 / D4 / E4 / F1 / F3:** sparse tile networks; all public road alignments are ≤0.45 m median; F4's off-route tertiary way is clipped at the west tile edge and continues in F3.
