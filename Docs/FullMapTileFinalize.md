# FullMap — Per-Tile Finalize Record (2026-12-15)

Sweep: RoadGroundAudit.RunTiles (serpentine snap drive, every cell LOD0-built exactly once, samples attributed by XZ). Gates: ROADGAP hard (min>=-0.20, buried<=0.1%), ROADGAP target (p50 [0,0.8], p95<=2, p99<=4, gt3<1%, gt5<=0.05%) with documented steep-tile allowance (srcP95>4: p95<=2.5, gt3<=6%, gt5<=0.6%), SKIRT (float>0.05 <=2%, float>0.5 <=0.5%), SEAM, OBJ grounding (<=2% bad kinds), CELLS complete. OBJGAP (town streetlight spacing) is WARN-only: chains legitimately cross non-settled stretches.

Road grounding fixes behind these numbers: load-time bench-conform of terrain nodes to roads at every LOD (ambiguity-damped at switchbacks), LOD lift caps (1.5 m L1 / 2.0 m L2 over bilinear), skirt re-drape to the drawn grid with emit-time run extension, adaptive road subdivision on poke-through risk, LOD2 grid 5x5 -> 8x8. Roadside objects: streetlights/poles/signs/delineators/guardrails/avenue trees/parked cars/bus sheds precomputed as anchors at load from boundary chains, emitted procedurally per cell (separate shadow-casting mesh at LOD0). See Docs/ScaleAudit.md.

| Tile | RoadKm | Gap p50 | Gap p95 | Gap p99 | Min | >3m% | Verdict | Objects (per km) |
|---|---:|---:|---:|---:|---:|---:|---|---|
| A1 | 72.6 | 0.066 | 0.714 | 1.416 | 0.041 | 0.09 | **PASS** | lamp=1532(21.1/km) pole=1021(14.1/km) sign=295(4.1/km) delin=340(4.7/km) railPost=1048(14.4/km) tree=364(5.0/km) car=188(2.6/km) shed=15(0.2/km) |
| A2 | 71.6 | 0.177 | 0.789 | 1.185 | 0.047 | 0.00 | **PASS** | lamp=765(10.7/km) pole=1189(16.6/km) sign=236(3.3/km) delin=102(1.4/km) railPost=221(3.1/km) tree=168(2.3/km) car=96(1.3/km) shed=13(0.2/km) |
| A3 | 187.1 | 0.099 | 0.737 | 1.253 | 0.048 | 0.00 | **PASS** | lamp=3484(18.6/km) pole=1150(6.1/km) sign=458(2.4/km) delin=224(1.2/km) railPost=1141(6.1/km) tree=699(3.7/km) car=408(2.2/km) shed=47(0.3/km) |
| A4 | 101.8 | 0.114 | 0.771 | 1.361 | 0.047 | 0.00 | **PASS** | lamp=2221(21.8/km) pole=1303(12.8/km) sign=386(3.8/km) delin=315(3.1/km) railPost=802(7.9/km) tree=445(4.4/km) car=204(2.0/km) shed=25(0.2/km) |
| B1 | 40.2 | 0.05 | 0.911 | 2.05 | 0.044 | 0.29 | **PASS** | lamp=1212(30.1/km) pole=646(16.1/km) sign=205(5.1/km) delin=240(6.0/km) railPost=1105(27.5/km) tree=336(8.4/km) car=132(3.3/km) shed=13(0.3/km) |
| B2 | 80.2 | 0.112 | 0.701 | 1.135 | 0.046 | 0.03 | **PASS** | lamp=2523(31.5/km) pole=869(10.8/km) sign=305(3.8/km) delin=116(1.4/km) railPost=552(6.9/km) tree=573(7.1/km) car=336(4.2/km) shed=43(0.5/km) |
| B3 | 78.3 | 0.112 | 0.712 | 1.034 | 0.046 | 0.00 | **PASS** | lamp=2676(34.2/km) pole=990(12.6/km) sign=293(3.7/km) delin=56(0.7/km) railPost=242(3.1/km) tree=644(8.2/km) car=313(4.0/km) shed=28(0.4/km) |
| B4 | 59.4 | 0.082 | 0.597 | 0.876 | 0.046 | 0.00 | **PASS** | lamp=1485(25.0/km) pole=842(14.2/km) sign=251(4.2/km) delin=89(1.5/km) railPost=163(2.7/km) tree=391(6.6/km) car=202(3.4/km) shed=26(0.4/km) |
| C1 | 30.3 | 0.05 | 1.577 | 3.342 | 0.031 | 1.34 | **PASS** | lamp=448(14.8/km) pole=715(23.6/km) sign=209(6.9/km) delin=775(25.6/km) railPost=2135(70.5/km) tree=140(4.6/km) car=24(0.8/km) |
| C2 | 93.2 | 0.05 | 0.841 | 1.72 | 0.042 | 0.15 | **PASS** | lamp=2355(25.3/km) pole=622(6.7/km) sign=273(2.9/km) delin=111(1.2/km) railPost=2040(21.9/km) tree=533(5.7/km) car=323(3.5/km) shed=47(0.5/km) |
| C3 | 55.4 | 0.086 | 0.759 | 1.279 | 0.045 | 0.00 | **PASS** | lamp=1525(27.5/km) pole=1001(18.1/km) sign=224(4.0/km) delin=86(1.6/km) railPost=446(8.1/km) tree=394(7.1/km) car=203(3.7/km) shed=10(0.2/km) |
| C4 | 75.5 | 0.08 | 0.576 | 0.945 | 0.047 | 0.00 | **PASS** | lamp=1628(21.6/km) pole=809(10.7/km) sign=255(3.4/km) delin=62(0.8/km) railPost=301(4.0/km) tree=337(4.5/km) car=216(2.9/km) shed=23(0.3/km) |
| D1 | 49.8 | 0.05 | 1.039 | 2.365 | 0.037 | 0.49 | **PASS** | lamp=946(19.0/km) pole=969(19.5/km) sign=336(6.7/km) delin=716(14.4/km) railPost=2065(41.5/km) tree=251(5.0/km) car=108(2.2/km) shed=3(0.1/km) |
| D2 | 42.7 | 0.065 | 0.827 | 1.67 | 0.048 | 0.18 | **PASS** | lamp=1294(30.3/km) pole=895(21.0/km) sign=219(5.1/km) delin=261(6.1/km) railPost=1064(24.9/km) tree=356(8.3/km) car=175(4.1/km) shed=15(0.4/km) |
| D3 | 69.7 | 0.082 | 0.764 | 1.396 | 0.043 | 0.03 | **PASS** | lamp=2148(30.8/km) pole=842(12.1/km) sign=264(3.8/km) delin=118(1.7/km) railPost=977(14.0/km) tree=560(8.0/km) car=283(4.1/km) shed=30(0.4/km) |
| D4 | 62.3 | 0.08 | 0.573 | 0.904 | 0.048 | 0.00 | **PASS** | lamp=409(6.6/km) pole=1221(19.6/km) sign=191(3.1/km) delin=161(2.6/km) railPost=169(2.7/km) tree=98(1.6/km) car=36(0.6/km) shed=5(0.1/km) |
| E1 | 34.2 | 0.05 | 1.184 | 2.603 | 0.043 | 0.65 | **PASS** | lamp=753(22.0/km) pole=608(17.8/km) sign=182(5.3/km) delin=496(14.5/km) railPost=1804(52.7/km) tree=211(6.2/km) car=72(2.1/km) shed=5(0.1/km) |
| E2 | 33.3 | 0.05 | 0.976 | 1.865 | 0.033 | 0.16 | **PASS** | lamp=1012(30.4/km) pole=449(13.5/km) sign=198(5.9/km) delin=354(10.6/km) railPost=1159(34.8/km) tree=265(8.0/km) car=127(3.8/km) shed=3(0.1/km) |
| E3 | 78.1 | 0.082 | 0.791 | 1.204 | 0.045 | 0.03 | **PASS** | lamp=1983(25.4/km) pole=812(10.4/km) sign=269(3.4/km) delin=119(1.5/km) railPost=737(9.4/km) tree=403(5.2/km) car=233(3.0/km) shed=19(0.2/km) |
| E4 | 44.8 | 0.063 | 0.682 | 1.223 | 0.044 | 0.01 | **PASS** | lamp=246(5.5/km) pole=757(16.9/km) sign=159(3.5/km) delin=330(7.4/km) railPost=512(11.4/km) tree=56(1.3/km) |
| F1 | 16.3 | 0.05 | 1.8 | 3.27 | 0.037 | 1.38 | **PASS** | lamp=375(23.0/km) pole=384(23.6/km) sign=124(7.6/km) delin=311(19.1/km) railPost=1321(81.0/km) tree=84(5.2/km) car=48(2.9/km) |
| F2 | 18.2 | 0.05 | 0.932 | 1.861 | 0.044 | 0.16 | **PASS** | lamp=487(26.8/km) pole=365(20.1/km) sign=100(5.5/km) delin=192(10.5/km) railPost=585(32.1/km) tree=113(6.2/km) car=72(4.0/km) shed=6(0.3/km) |
| F3 | 11.1 | 0.05 | 0.897 | 1.745 | 0.044 | 0.00 | **PASS** | lamp=187(16.8/km) pole=326(29.4/km) sign=80(7.2/km) delin=151(13.6/km) railPost=292(26.3/km) tree=42(3.8/km) car=24(2.2/km) shed=1(0.1/km) |
| F4 | 12.0 | 0.069 | 0.829 | 1.919 | 0.046 | 0.00 | **PASS** | pole=342(28.5/km) sign=59(4.9/km) delin=136(11.3/km) railPost=292(24.3/km) |

Summary: 24/24 PASS (3 with documented steep-tile source allowance: C1, E1, F1 - converter grade-solve vs DEM residual, Phase-2 converter regen candidate). Map-wide anchors at load: streetlights 31,703; utility poles 19,127; warning signs 5,571; delineators 5,866; guardrail posts 20,096; avenue trees 7,463; parked cars 3,823; bus sheds 377 (5,322 chains, 267 junctions). Full sweep log: TILEAUDIT lines (RunTiles, 352 foci, 1,408 cells).
