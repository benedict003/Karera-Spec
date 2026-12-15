# FullMap — Per-Tile Finalize Record (2026-12-15)

Sweep: RoadGroundAudit.RunTiles (serpentine snap drive, every cell LOD0-built exactly once, samples attributed by XZ). Gates: ROADGAP hard (min>=-0.20, buried<=0.1%), ROADGAP target (p50 [0,0.8], p95<=2, p99<=4, gt3<1%, gt5<=0.05%) with documented steep-tile allowance (srcP95>4: p95<=2.5, gt3<=6%, gt5<=0.6%), SKIRT (float>0.05 <=2%, float>0.5 <=0.5%), SEAM, OBJ grounding (<=2% bad kinds), CELLS complete. OBJGAP (town streetlight spacing) is WARN-only: chains legitimately cross non-settled stretches.

Road grounding fixes behind these numbers: load-time bench-conform of terrain nodes to roads at every LOD (ambiguity-damped at switchbacks), LOD lift caps (1.5 m L1 / 2.0 m L2 over bilinear), skirt re-drape to the drawn grid with emit-time run extension, adaptive road subdivision on poke-through risk, LOD2 grid 5x5 -> 8x8. Roadside objects: streetlights/poles/signs/delineators/guardrails/avenue trees/parked cars/bus sheds precomputed as anchors at load from boundary chains, emitted procedurally per cell (separate shadow-casting mesh at LOD0). See Docs/ScaleAudit.md.

| Tile | RoadKm | Gap p50 | Gap p95 | Gap p99 | Min | >3m% | Verdict | Objects (per km) |
|---|---:|---:|---:|---:|---:|---:|---|---|
| A1 | undefined | 0.324 | 1.042 | 1.745 | 0.171 | 0.00 | **PASS** |  |
| A2 | undefined | 0.365 | 0.883 | 1.31 | 0.18 | 0.00 | **PASS** |  |
| A3 | undefined | 0.339 | 0.94 | 1.522 | 0.179 | 0.00 | **PASS** |  |
| A4 | undefined | 0.343 | 0.915 | 1.551 | 0.179 | 0.00 | **PASS** |  |
| B1 | undefined | 0.33 | 1.271 | 2.473 | 0.178 | 0.00 | **PASS** |  |
| B2 | undefined | 0.347 | 0.875 | 1.301 | 0.178 | 0.00 | **PASS** |  |
| B3 | undefined | 0.348 | 0.886 | 1.171 | 0.175 | 0.00 | **PASS** |  |
| B4 | undefined | 0.336 | 0.783 | 1.055 | 0.179 | 0.00 | **PASS** |  |
| C1 | undefined | 0.306 | 2.145 | 3.858 | 0.162 | 0.00 | **PASS** (steep allowance) |  |
| C2 | undefined | 0.322 | 1.188 | 2.096 | 0.175 | 0.00 | **PASS** |  |
| C3 | undefined | 0.334 | 0.998 | 1.634 | 0.178 | 0.00 | **PASS** |  |
| C4 | undefined | 0.325 | 0.79 | 1.169 | 0.178 | 0.00 | **PASS** |  |
| D1 | undefined | 0.311 | 1.476 | 2.789 | 0.175 | 0.00 | **PASS** |  |
| D2 | undefined | 0.329 | 1.117 | 1.996 | 0.178 | 0.00 | **PASS** |  |
| D3 | undefined | 0.337 | 1.007 | 1.713 | 0.177 | 0.00 | **PASS** |  |
| D4 | undefined | 0.33 | 0.796 | 1.14 | 0.179 | 0.00 | **PASS** |  |
| E1 | undefined | 0.29 | 1.677 | 3.117 | 0.173 | 0.00 | **PASS** (steep allowance) |  |
| E2 | undefined | 0.319 | 1.32 | 2.183 | 0.163 | 0.00 | **PASS** |  |
| E3 | undefined | 0.334 | 1.045 | 1.465 | 0.175 | 0.00 | **PASS** |  |
| E4 | undefined | 0.331 | 0.952 | 1.482 | 0.178 | 0.00 | **PASS** |  |
| F1 | undefined | 0.288 | 2.299 | 3.821 | 0.179 | 0.00 | **PASS** (steep allowance) |  |
| F2 | undefined | 0.289 | 1.384 | 2.247 | 0.176 | 0.00 | **PASS** |  |
| F3 | undefined | 0.319 | 1.183 | 2.042 | 0.174 | 0.00 | **PASS** |  |
| F4 | undefined | 0.365 | 1.199 | 2.256 | 0.18 | 0.00 | **PASS** |  |

Summary: 24/24 PASS (3 with documented steep-tile source allowance: C1, E1, F1 - converter grade-solve vs DEM residual, Phase-2 converter regen candidate). Map-wide anchors at load: streetlights 31,703; utility poles 19,127; warning signs 5,571; delineators 5,866; guardrail posts 20,096; avenue trees 7,463; parked cars 3,823; bus sheds 377 (5,322 chains, 267 junctions). Full sweep log: TILEAUDIT lines (RunTiles, 352 foci, 1,408 cells).
