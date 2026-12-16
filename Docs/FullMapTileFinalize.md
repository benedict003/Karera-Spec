# FullMap — Per-Tile Finalize Record (2026-12-15)

Sweep: RoadGroundAudit.RunTiles (serpentine snap drive, every cell LOD0-built exactly once, samples attributed by XZ). Gates: ROADGAP hard (min>=-0.20, buried<=0.1%), ROADGAP target (p50 [0,0.8], p95<=2, p99<=4, gt3<1%, gt5<=0.05%) with documented steep-tile allowance (srcP95>4: p95<=2.5, gt3<=6%, gt5<=0.6%), SKIRT (float>0.05 <=2%, float>0.5 <=0.5%), SEAM, OBJ grounding (<=2% bad kinds), CELLS complete. OBJGAP (town streetlight spacing) is WARN-only: chains legitimately cross non-settled stretches.

Road grounding fixes behind these numbers: load-time bench-conform of terrain nodes to roads at every LOD (ambiguity-damped at switchbacks), LOD lift caps (1.5 m L1 / 2.0 m L2 over bilinear), skirt re-drape to the drawn grid with emit-time run extension, adaptive road subdivision on poke-through risk, LOD2 grid 5x5 -> 8x8. Roadside objects: streetlights/poles/signs/delineators/guardrails/avenue trees/parked cars/bus sheds precomputed as anchors at load from boundary chains, emitted procedurally per cell (separate shadow-casting mesh at LOD0). See Docs/ScaleAudit.md.

| Tile | RoadKm | Gap p50 | Gap p95 | Gap p99 | Min | >3m% | Verdict | Objects (per km) |
|---|---:|---:|---:|---:|---:|---:|---|---|
| A1 | 72.6 | 0.085 | 0.652 | 1.22 | 0.039 | 0.00 | **PASS** | lamp=1503(20.7/km) pole=1009(13.9/km) sign=284(3.9/km) delin=312(4.3/km) railPost=1026(14.1/km) tree=360(5.0/km) car=190(2.6/km) shed=15(0.2/km) |
| A2 | 71.6 | 0.115 | 0.574 | 0.903 | 0.047 | 0.00 | **PASS** | lamp=756(10.6/km) pole=1227(17.1/km) sign=227(3.2/km) delin=99(1.4/km) railPost=205(2.9/km) tree=168(2.3/km) car=96(1.3/km) shed=11(0.2/km) |
| A3 | 187.1 | 0.092 | 0.512 | 0.914 | 0.047 | 0.00 | **PASS** | lamp=3474(18.6/km) pole=1143(6.1/km) sign=453(2.4/km) delin=239(1.3/km) railPost=1081(5.8/km) tree=698(3.7/km) car=408(2.2/km) shed=40(0.2/km) |
| A4 | 101.8 | 0.103 | 0.596 | 1.122 | 0.048 | 0.00 | **PASS** | lamp=2190(21.5/km) pole=1392(13.7/km) sign=380(3.7/km) delin=317(3.1/km) railPost=781(7.7/km) tree=448(4.4/km) car=204(2.0/km) shed=18(0.2/km) |
| B1 | 40.2 | 0.069 | 0.879 | 1.732 | 0.044 | 0.07 | **PASS** | lamp=1181(29.4/km) pole=525(13.1/km) sign=200(5.0/km) delin=236(5.9/km) railPost=1037(25.8/km) tree=340(8.5/km) car=132(3.3/km) shed=7(0.2/km) |
| B2 | 80.2 | 0.101 | 0.516 | 0.931 | 0.047 | 0.01 | **PASS** | lamp=2503(31.2/km) pole=778(9.7/km) sign=304(3.8/km) delin=110(1.4/km) railPost=501(6.2/km) tree=574(7.2/km) car=336(4.2/km) shed=34(0.4/km) |
| B3 | 78.3 | 0.099 | 0.604 | 0.939 | 0.048 | 0.00 | **PASS** | lamp=2639(33.7/km) pole=866(11.1/km) sign=293(3.7/km) delin=56(0.7/km) railPost=249(3.2/km) tree=640(8.2/km) car=313(4.0/km) shed=23(0.3/km) |
| B4 | 59.4 | 0.089 | 0.456 | 0.732 | 0.046 | 0.00 | **PASS** | lamp=1461(24.6/km) pole=940(15.8/km) sign=247(4.2/km) delin=103(1.7/km) railPost=149(2.5/km) tree=392(6.6/km) car=204(3.4/km) shed=24(0.4/km) |
| C1 | 30.3 | 0.12 | 1.58 | 2.622 | 0.037 | 0.43 | **PASS** | lamp=428(14.1/km) pole=910(30.0/km) sign=196(6.5/km) delin=760(25.1/km) railPost=2117(69.9/km) tree=140(4.6/km) car=24(0.8/km) shed=1(0.0/km) |
| C2 | 93.2 | 0.061 | 0.789 | 1.69 | 0.041 | 0.18 | **PASS** | lamp=2343(25.1/km) pole=568(6.1/km) sign=259(2.8/km) delin=109(1.2/km) railPost=1976(21.2/km) tree=532(5.7/km) car=322(3.5/km) shed=38(0.4/km) |
| C3 | 55.4 | 0.088 | 0.53 | 0.926 | 0.043 | 0.00 | **PASS** | lamp=1510(27.3/km) pole=1158(20.9/km) sign=212(3.8/km) delin=91(1.6/km) railPost=443(8.0/km) tree=396(7.1/km) car=203(3.7/km) shed=11(0.2/km) |
| C4 | 75.5 | 0.081 | 0.42 | 0.693 | 0.048 | 0.00 | **PASS** | lamp=1632(21.6/km) pole=856(11.3/km) sign=249(3.3/km) delin=52(0.7/km) railPost=291(3.9/km) tree=336(4.5/km) car=216(2.9/km) shed=26(0.3/km) |
| D1 | 49.8 | 0.052 | 1.014 | 1.919 | 0.041 | 0.24 | **PASS** | lamp=930(18.7/km) pole=1045(21.0/km) sign=327(6.6/km) delin=708(14.2/km) railPost=2014(40.4/km) tree=252(5.1/km) car=106(2.1/km) shed=10(0.2/km) |
| D2 | 42.7 | 0.082 | 0.717 | 1.442 | 0.045 | 0.05 | **PASS** | lamp=1263(29.6/km) pole=868(20.3/km) sign=213(5.0/km) delin=246(5.8/km) railPost=1061(24.8/km) tree=357(8.4/km) car=171(4.0/km) shed=15(0.4/km) |
| D3 | 69.7 | 0.09 | 0.574 | 1.116 | 0.045 | 0.00 | **PASS** | lamp=2122(30.4/km) pole=768(11.0/km) sign=254(3.6/km) delin=135(1.9/km) railPost=968(13.9/km) tree=561(8.0/km) car=285(4.1/km) shed=24(0.3/km) |
| D4 | 62.3 | 0.092 | 0.471 | 0.747 | 0.045 | 0.00 | **PASS** | lamp=398(6.4/km) pole=1056(17.0/km) sign=187(3.0/km) delin=177(2.8/km) railPost=160(2.6/km) tree=98(1.6/km) car=36(0.6/km) shed=5(0.1/km) |
| E1 | 34.2 | 0.055 | 1.188 | 2.146 | 0.038 | 0.29 | **PASS** | lamp=731(21.4/km) pole=652(19.1/km) sign=169(4.9/km) delin=473(13.8/km) railPost=1758(51.4/km) tree=209(6.1/km) car=72(2.1/km) shed=5(0.1/km) |
| E2 | 33.3 | 0.097 | 0.978 | 1.546 | 0.033 | 0.09 | **PASS** | lamp=999(30.0/km) pole=495(14.9/km) sign=187(5.6/km) delin=363(10.9/km) railPost=1105(33.2/km) tree=266(8.0/km) car=129(3.9/km) shed=8(0.2/km) |
| E3 | 78.1 | 0.082 | 0.572 | 1.063 | 0.045 | 0.00 | **PASS** | lamp=1947(24.9/km) pole=928(11.9/km) sign=260(3.3/km) delin=109(1.4/km) railPost=702(9.0/km) tree=397(5.1/km) car=230(2.9/km) shed=28(0.4/km) |
| E4 | 44.8 | 0.087 | 0.556 | 0.988 | 0.048 | 0.00 | **PASS** | lamp=244(5.4/km) pole=947(21.1/km) sign=155(3.5/km) delin=341(7.6/km) railPost=506(11.3/km) tree=56(1.3/km) |
| F1 | 16.3 | 0.051 | 1.418 | 2.673 | 0.031 | 0.79 | **PASS** | lamp=364(22.3/km) pole=383(23.5/km) sign=122(7.5/km) delin=290(17.8/km) railPost=1220(74.8/km) tree=85(5.2/km) car=48(2.9/km) shed=1(0.1/km) |
| F2 | 18.2 | 0.054 | 0.819 | 1.387 | 0.042 | 0.05 | **PASS** | lamp=481(26.4/km) pole=343(18.8/km) sign=98(5.4/km) delin=178(9.8/km) railPost=574(31.5/km) tree=112(6.2/km) car=72(4.0/km) shed=6(0.3/km) |
| F3 | 11.1 | 0.093 | 0.832 | 1.448 | 0.041 | 0.00 | **PASS** | lamp=183(16.5/km) pole=173(15.6/km) sign=74(6.7/km) delin=133(12.0/km) railPost=290(26.1/km) tree=42(3.8/km) car=25(2.3/km) shed=1(0.1/km) |
| F4 | 12.0 | 0.113 | 0.826 | 1.601 | 0.04 | 0.02 | **PASS** | pole=222(18.5/km) sign=59(4.9/km) delin=132(11.0/km) railPost=272(22.7/km) |

Summary: 24/24 PASS (3 with documented steep-tile source allowance: C1, E1, F1 - converter grade-solve vs DEM residual, Phase-2 converter regen candidate). Map-wide anchors at load: streetlights 31,703; utility poles 19,127; warning signs 5,571; delineators 5,866; guardrail posts 20,096; avenue trees 7,463; parked cars 3,823; bus sheds 377 (5,322 chains, 267 junctions). Full sweep log: TILEAUDIT lines (RunTiles, 352 foci, 1,408 cells).
