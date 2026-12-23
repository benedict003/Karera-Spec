# FullMap Grass Corridor — brainstorm + implementation plan (Dec 2026)

Status: **PLAN, not implemented yet.** Cookbook companion to
`Docs/AgentsCookbook.md` "Roadside grass fields" / "Grass MAX pass".

Request: replace the scattered square grass patches with grass concentrated
along roadsides **and** the terrain beyond the roadsides, using proven
performance techniques researched online.

---

## 1. What the current build actually draws (diagnosis)

Evidence: in-game free-drive screenshot (1276x733, 58 FPS HUD, Trueno) and the
code paths in `TrackBuilder.FullMapDressing.cs` / `TrackBuilder.FullMap.cs`.

| What you see | Where it comes from |
|---|---|
| Isolated dark-green 6–13 m **rectangles** on otherwise bare terrain beside the road (one long 2-quad strip on the left, one 6.4 m square with tufts on the right) | `FmEmitBeltGrass` step 1 "turf ground patches" (lines ~1090–1165): 6.4 m (`hs = 3.2`) axis-aligned XZ quads, placed by picking a **random road triangle** + random side + random distance `3.2 + hs + pow(r,1.35)*(fieldW-6.4)`. Target = `bandArea * 1.25 / 41 m²`, clamped **64..4000** (× chunk share). Sparse-road cells get 55–163 quads over a ~15–20k m² band, so the quads cannot form a mat: every quad reads as a floating square of `bermuda_ground.jpg` (tinted very dark). They are also axis-aligned, not road-aligned. |
| Grass only as a thin line of tall tufts at the road lip; the field beyond 10–15 m is empty except inside the dark squares | The lattice fills the whole band evenly, but the **60 % short / 40 % tall triangle budget split** puts most pieces into 15–30 cm Bermuda clumps (`pieceY` near = 1.30 → 0.20–0.38 m tall, 0.62–1.05 m footprint) that are sub-5-pixel beyond ~15 m. Tall cards (avg ~42 tris) are ~5.9k pieces per near cell spread over the full band, so visible tufts thin out fast with distance from the road. |
| Grass stops at a hard distance from the road | Candidate filter is a **binary** `roadGrid.Near(x, z, bandW)` with `bandW = fieldW = 24 m × clamp(theme.grass, 0.6, 1.4)` (×0.75 urban) → 18 m highland, 21.6 forest, 25.2 town, 32.4 farmland, 18.9 urban. Nothing is emitted beyond it. |
| Corridors can clip at 650 m cell borders | `d.roadTop` only stores road triangles whose **centroid** falls in that cell; grass uses `d.roadTop` only, unlike the drape layers which merge the 3×3 neighbour cells (`TrackBuilder.FullMap.cs` ~3556–3577). A cell next to a road that lives in the neighbour gets no grass within `fieldW` of that border. |
| Ground under the blade band looks bare/flat | No ground detail layer except the random quads; terrain colour is per-vertex on the 24×24 LOD0 grid (≈27 m spacing), far too coarse to hug a 3–30 m corridor. |

Conclusion: the square patches are the **turf ground quads**, and the "only
roadside" look is the **hard band + budget split**. Both are replaced below.

---

## 2. Goal / acceptance criteria

1. **No square / rectangular patches** anywhere on the ground. The grass ground
   cover is one continuous mat that starts at the shoulder edge and follows the
   road on both sides.
2. Ground cover is **road-concentrated**: full width beside the road, thickness
   scaled by tile theme; its outer boundary is a rounded contour that dissolves
   into the terrain colour (no visible edge, no hard band).
3. Blades are **densest at the verge** and continue **beyond the corridor** into
   the surrounding terrain with a smooth density falloff, gated by land cover
   (not in crops/water/buildings/steep rock).
4. No visible cell-border seams or clipping; road crossing a cell border or
   sitting in the neighbour cell still gets its corridor on both sides.
5. Performance: hold the current Intel UHD numbers (60 FPS at the measured
   cells, 640k/110k/18k tri caps, time-sliced chunk rebuilds, no per-blade
   GameObjects, no alpha-test overdraw for the ground layer). Ground layer
   triangle cost ≤ today's turf quads and **overdraw ≈ 1.0×** (the 6.4 m quads
   overlap 1.25× and z-fight; a ribbon does not).

---

## 3. Research notes (fetched online + existing cookbook research)

Sources read for this plan:

- **GPU Gems 2, ch. 1 — "Toward Photorealism in Virtual Botany" (Whatley)**
  `developer.nvidia.com/gpugems/gpugems2/part-i-geometric-complexity/chapter-1-toward-photorealism-virtual-botany`
  - One vertex/index buffer per plant layer per world grid cell → one draw call
    per cell layer; deterministic planting from the camera grid; queue planting
    work so only a fixed CPU slice is spent per frame (the same model as our
    `FmGrassJob` chunk loop).
  - Ground-polygon material decides which layer is planted (exactly the
    "corridor by road distance + land cover" mask), not random scatter.
  - Distance fade via alpha-test dissolve (order-independent) instead of
    blending — our `Karera/Lite` grass path already does an even cheaper
    distance fold + discard.
  - Per-clump RGB tint + ground normal carried in the vertex for lighting, wind
    weight = 1 at tip / 0 at root. Already in our grass path (vertex alpha +
    vertex colour tint).
- **GPU Gems 1, ch. 7 — "Rendering Countless Blades of Waving Grass" (Pelzer)**
  `developer.nvidia.com/gpugems/gpugems/part-i-natural-effects/chapter-7-rendering-countless-blades-waving-grass`
  - 3 crossed quads per clump avoids the thin profile of a single card; few
    draw calls for a whole meadow; per-object wind phase from the clump centre.
  - Our tall kit/grass.zip variants are already crossed cards; the beyond-road
    clumps can reuse them.
- **Unity 6 Manual — Terrain Settings (Grass and other details)**
  `docs.unity3d.com/6000.0/Documentation/Manual/terrain-OtherSettings.html`
  - Detail Distance / Detail Density Scale, **Detail Scatter Mode = Coverage
    vs Instance Count**, Detail Resolution Per Patch (patch culling; higher
    patch size = fewer draw calls, coarser culling). Same trade-off as our
    chunk size (12×12 near = 144 small frustum-culled chunks vs 4×4).
  - "Draw Instanced" is only about draw submission; it does not remove
    fragment cost.
- **Unity 6 Manual — Introduction to optimizing draw calls**
  `docs.unity3d.com/6000.0/Documentation/Manual/optimizing-draw-calls.html`
  - Three tools: GPU instancing (many copies), SRP Batcher (large buffers, URP
    default), merging meshes. The project already merges into chunk meshes and
    is SRP-Batcher friendly → **no new instancing path**; keep merged meshes.
- **Existing cookbook findings (Dec 2026, measured on Intel UHD)**
  - Overdraw is the integrated-GPU fill killer: 1.6 m turf quads at 3× overlap
    (2,218 patches) = 31 FPS; 5.2 m at 1.45× = 47 FPS; 6.4 m at 1.25× = 60 FPS.
  - Grass pixels skip the shadow-map fetch; tips fold from 121 m, discard past
    220 m; `shadowCastingMode = Off` for `FmGrass_*`; height-weighted vertex
    alpha for wind/car push; car push is a vertex capsule (no colliders).
  - Jittered lattice (Poisson-like) beats clusters/blobs for even cover.

**Distilled rules used below**
1. Keep the merged, shadowless, chunked blade meshes; spend effort on the
   **placement mask**, not on instancing.
2. Ground cover must be **opaque, 1× coverage, world-tiled, conformed** — no
   stacked alpha cards, no random overlapping quads.
3. Density must **vary continuously** (distance to road × land cover) instead of
   a binary band, and the triangle budget must be spent **nearest the road
   first**.
4. Far/beyond grass is **clumped cards** (cheap triangles, few pixels at
   distance), not a denser lattice.

---

## 4. Technique: two layers driven by one road-distance field

```
                       road edge
  |<2.6>|<- apron ->|                                               |
  |     |           |  verge core   |  roadside field  |  beyond  |  terrain
  |     |           |  2.85–8 m     |  8–corridorW     |  corridorW–Rmax
  |     |  (concrete)  rho = 1.00      rho 1.00→0.65      0.65→0.00
  +-----+-----------+---------------+------------------+----------+---------
  Layer A (ground):  [======= continuous corridor mat, contour-feathered to terrain palette =======]
  Layer B (blades):     ██████████ tall+short  ███████ tall/short  ▓▓ clumps ▓  ░ sparse clumps
```

### 4.1 Road-distance field (the one new shared primitive)

- For each cell build a **road distance field** `d(x,z)` = XZ distance to the
  nearest road-top triangle, from the **3×3 neighbour merged `roadTop`** (same
  pattern as the drape code at `TrackBuilder.FullMap.cs` ~3556–3577; road
  triangles are bucketed by centroid so border-crossing roads live in the
  neighbour). This fixes the cell-border clipping in one place, for both layers
  and for the chunk shares.
- Resolution **4 m** (163×163 nodes for a 650 m cell). Build it like the corn
  scatter field (`TrackBuilder.FullMapDressing.cs` ~3768–3835): splat each
  merged road triangle onto nodes within 4–6 m (mark 0), then two chamfer passes
  (forward/backward, weights `4`, `4*sqrt2`) → approximate distance, accurate
  near the road, good enough for the outer falloff. Store / cache:
  - Option 1 (recommended): build lazily once when a cell first reaches LOD0,
    store `byte[]` (distance in 2 m steps, clamped 255 → 510 m) on `FmCellData`.
    163² = 26.6 KB per LOD0-cached cell; worst case 1,408 cells = 37 MB if all
    are ever visited, typical streaming keeps only the visited subset.
  - Option 2: build transiently in `FmQueueGrassRebuild` (like `_fmCornRd`),
    held by the `FmGrassJob`, released on finish (~48 KB transient with a 6 m
    grid). Pick this if memory matters more than per-cell rebuild cost.
- `d` is also what `FmGrassChunkShares` uses: chunk share = clamp(∫ρ(d)·mask
  over chunk, …) instead of road-triangle count, so the beyond-ring chunks next
  to the road get budget and road-less neighbour cells inside `Rmax` get grass.

### 4.2 Layer A — continuous corridor ground mat (replaces the turf quads)

**Recommended: A1 boundary-chain ribbon.** The road boundary chains already
exist: `ChainRoadBoundary` (`TrackBuilder.FullMapProps.cs` ~33–207, called from
`BucketRoadSkirts`) builds `_fmChains`: ordered `FmChainPt` = `(x, y, z)` on the
road edge, outward normal `(nx, nz)`, cumulative `s`, `bendOut`. They are
cleared after anchors are built (`TrackBuilder.FullMapProps.cs` ~584). Persist
a lean copy (points array per chain) before clearing; reset on reload.

Emission (new `FmGrassGround` step in `AddFmDressing`, LOD0):
- For each chain segment `p0 → p1` (world space, both sides already separate
  chains) and radial lanes at offsets
  `R = [2.6, 4.5, 7.0, 10.5, 14.5, 19.5, corridorW, corridorW + 4]` m
  (`corridorW` = `grassFieldWidth`, theme-scaled as today), emit one quad per
  lane band plus the feather ring:
  `p0+n0*r_k, p1+n1*r_k, p1+n1*r_{k+1}, p0+n0*r_{k+1}`.
- Every vertex is conformed to the terrain: `y = CellY(x,z) + lift`
  (`lift = 0.050 + (chainId & 3) * 0.008` — staggered so junction overlaps never
  z-fight; same trick as the corn cover). Normal = up (or terrain normal).
- UV = world XZ × 0.45 (same `bermuda_ground.jpg` tiling as today, 2.2 m per
  tile) so the texture is continuous across every quad/chain/cell.
- Vertex colour: **corridor turf palette** at the inner lanes, smoothly
  interpolated to the **terrain palette value at that vertex** on the feather
  ring. Sample the same palette math as `FmTerrainColor` (or blend toward the
  terrain colour already stored at the nearest grid node) so the outer edge
  disappears into the terrain instead of drawing a contour line. Add a low
  frequency hash/Perlin tone variation along `s` (mottling, ±6 %).
- Retint: today the mat reads almost black next to the paler terrain; shift the
  tint to match the terrain green family (value ~ +25–35 %, slightly warmer) and
  keep the texture at partial strength. No new shader: `BermudaFactory.GroundMat()`
  (Karera/Lite + texture) stays, only the vertex tint changes. (Optionally lower
  the texture's contrast by a generated lighter variant in
  `Resources/Textures/Bermuda/`.)

Handling / masks:
- **Cell attribution**: each quad goes to the `FmTex_*` batch of the cell that
  contains its centroid. `CellY` comes from that cell's `gh` grid. A quad whose
  centroid is in another cell is emitted by that cell's build; chains are global
  so nothing is lost at borders. Both cells emitting a border quad with
  identical world UV/tint and the same chain-id lift → coplanar identical draw,
  no visible seam.
- **Water**: skip a lane quad when its vertices are inside the water mesh/level
  (water grid `Near(..., 1.0)` at the chain sample; cheaper than per-vertex
  polygons).
- **Farmland / corn / paddy polygons**: skip the mat where `FullMapFarmland`
  says corn/paddy (they already have their own ground cover / terrain colour);
  plain `farmland` keeps a narrower corridor. Query the polygons once per chain
  sample (same API as `FmCornFieldCover`).
- **Slope**: skip outer-lane quads whose corner height spread exceeds ~35°
  (cliffs keep terrain/rock colour).
- **Buildings / urban**: no need to cut footprints (the mat lies on the ground
  under the buildings); in urban road cells (`roadTop` and `buildings >=
  FmUrbanMinHulls`) either skip the mat (concrete kerbs/sidewalks own the
  verge) or keep the existing ×0.75 width with an earth-dirt tint. Decision for
  you: **recommend skip in urban cores, keep in towns**.
- **Junctions**: overlapping strips from crossing roads are harmless (opaque,
  same material/world UV, lift jitter). The feather ring is what you see beyond
  the junction.
- **LODs**: LOD0 full ribbon. LOD1 a coarse 2-lane ribbon (2.6 m → 12 m) or
  none (decide after measuring; LOD1 already has inline tufts). LOD2/3 rely on
  a soft terrain-colour corridor tint (see 4.4).

Cost: worst-case long roads per cell ≈ 1–2 km of chain × 8 lanes / ~6 m quad
pitch ≈ 1.3–2.7k quads = **2.6–5.4k tris/cell**, typical 1–2k tris; opaque,
0 alpha-test, coverage ×1.0 (no overlap except junctions) → cheaper fill than
today's 326–452 tris of 1.25×-overlapping quads that also z-fight.

**Alternatives (keep as fallback / compare)**
- **A2 distance-field grid cover** (like `FmCornFieldCover`): 4 m world lattice,
  emit quad when centre `d ∈ [2.6, corridorW]` and `Free()` passes; vertex
  colour feathered to terrain at the contour. Simpler (no chain persistence) and
  reuses the corn pattern, but 4 m stair-steps at the contour and leaves a
  ragged 1–4 m gap after the shoulder. Use if persisting chains turns out messy.
- **A3 terrain vertex tint only**: zero geometry but the LOD0 grid is ~27 m —
  a 20–32 m corridor becomes a row of large soft squares. Use only as the
  **far-LOD supplement** (blend the corridor green into the terrain palette for
  LOD1+ with a smooth falloff over 2–3 grid nodes).

### 4.3 Layer B — blade layer with distance-to-road density (replaces the hard band)

Keep everything that made the MAX pass fast (merged chunk meshes, `FmGrassJob`
time slicing 3 ms/frame, 12×12 near / 4×4 far chunks, jittered lattice,
`FmGrassSpec` caps 640k / 110k / 18k, 60/40 short/tall budget split mechanism,
wind/car push/far fold/discard/shadow skip). Change **where** candidates come
from and **how many** get emitted:

1. **Density curve** `ρ(d)` (0..1), multiplied by land mask `M(x,z)`:
   ```
   d < 2.85 m            : 0                  (road clearance + apron)
   2.85 .. 8 m (verge)   : 1.00               (lush, visible at eye level)
   8 .. corridorW        : 1.00 → 0.65 smooth (roadside field)
   corridorW .. Rmax     : 0.65 → 0.00 smooth (beyond the roadside, meadow)
   ```
   `corridorW = grassFieldWidth` (18–32 m today, theme-scaled).
   `Rmax` (distance where grass reaches zero): near tier `corridorW + 70 m`
   (~95–105 m), mid tier `corridorW + 45 m`, thin tier `corridorW + 25 m`.
   Land mask: existing road/water(1.0)/trail(1.3)/building(2.0)/slope(ny≥0.62)
   rejections + crop polygons (`FullMapFarmland.Inside` for corn/paddy → 0;
   plain farmland → 0.35) + forest weight (`0.55 + 0.45·WeightAt` — forest edge
   gets the densest beyond-grass) + existing urban ×0.45 / forest density
   factors. Result: grass is thickest at roads and feathers out across meadow
   and forest edge, and never grows inside crops/water/buildings/cliffs.

2. **Two-scale candidate lattices** (bounded CPU):
   - **Corridor** (`d ≤ corridorW`): the existing fine jittered lattice
     (0.46 m near / 1.25 mid / 3.0 thin), **world-anchored**
     (`gx = floor(worldX / step)` instead of cell origin so adjacent chunks and
     cells share one seamless grid). A candidate is accepted when
     `hash01 < ρ(d)·M` — this replaces the binary `roadGrid.Near(..., bandW)`
     cutoff: the lattice now thins smoothly to the edge instead of stopping.
   - **Beyond** (`corridorW < d ≤ Rmax`): a **coarse clump lattice**, step
     2.0 m near / 3.0 mid / 4.5 thin. One accepted seed emits **one clump of
     3–5 tall tufts** within ~1.2 m (existing tall variants: ~42 tris each →
     130–210 tris/clump). Acceptance = `ρ(d)·M`. Candidate count per cell is
     tiny (≈650 m × 2 sides × 60 m / 4 m² ≈ 19.5k seeds worst case; per chunk
     ≈ 135 seeds) — no CPU spike. Clumped cards are deliberate here: at 30–100 m
     a 3-tri tall card is a few pixels; a clump reads as a grass tussock, and
     unlike the old 8..18-piece blobs it sits outside the uniform corridor
     lattice, so no bare "patchy" gaps appear beside the road.
   - Scan bounds: corridor lattice up to `localRoadBbox + corridorW` (as today);
     coarse lattice up to `localRoadBbox + Rmax` (only the coarse step, cheap).

3. **Budget priority + split** (keeps the exact tri cap):
   - Emit **corridor candidates first**, beyond clumps only from the leftover
     budget. Within each region keep the deterministic shuffle so the budget
     spreads evenly along the road instead of filling one end.
   - Rebalance the short/tall split **by ring** (keep 60/40 overall only if
     measured piece counts stay similar):
     - verge 2.85–8 m: 35 % short / **65 % tall** → the road lip is visibly
       framed by tall grass even from the car.
     - roadside 8–corridorW: 55 % short / 45 % tall.
     - beyond: 100 % tall/normal clumps (short clumps are invisible there).
   - Because beyond clumps consume budget after the corridor, the beyond layer
     shrinks automatically when the corridor fills the 640k cap; if the corridor
     alone exhausts the budget (as in the measured dense cells) the beyond layer
     only appears where corridor candidates run out or with leftover tris. To
     guarantee visible beyond-grass in dense cells, reserve a slice:
     **≤15 % of the near tri budget for beyond clumps** (e.g. 96k tris ≈ 500–700
     clumps), corridor gets the remaining 85 %. Tune after measuring.
   - Target counts (`FmGrassSpec` piece targets) are a soft cap; triangle cap
     stays the hard cap. Raise `FmGrassSpec` near target only if pieces run out
     before the tri cap (currently lattice candidates run out first, 615k /
     640k measured).

4. **Chunk shares**: compute per-chunk share as the summed `ρ(d)` weight of a
   coarse sample grid over the chunk (16×16 samples, O(256) per chunk, uses the
   cached distance field) × road-presence within `Rmax`; chunks with zero
   weight get zero; clamp [0.25, 5]× equal share, normalise to sum 1 (unchanged
   rule). This replaces the road-triangle count so chunks that only contain the
   beyond ring or belong to a road-less neighbour cell still get budget.

5. **Shader**: no change. `Karera/Lite` grass path already folds tips from
   121 m and discards past 220 m, skips shadow fetch, bakes wind weight in alpha
   and accepts `_KareraGrassCar` push. Beyond grass beyond ~120 m folds into the
   corridor mat/terrain tint, which layer A now covers.

### 4.4 LOD1+/far supplement (optional, cheap)

- `FmTerrainColor` (LOD grid vertex colours) gets a soft corridor green blend
  from the distance field: `tint = lerp(tint, corridorGreen, smoothstep(
  corridorW, corridorW*0.35, d) * 0.5)` evaluated per vertex. At 27 m / 41 m /
  54 m node spacing this cannot hug the road, but it removes the bare-edge look
  at LOD1/2 where there is no ribbon. No geometry cost. Only if the LOD1
  screenshot still shows a hard transition; do not do it at LOD0 (the ribbon
  already covers it).

---

## 5. Performance budget (before → after)

| Item | Today | Plan |
|---|---|---|
| Ground cover geometry | random 6.4 m quads, 55–226/cell, 110–452 tris, **1.25× overlap**, z-fight lift stagger, hard square edges | continuous ribbon, ~1–2.7k quads → **2.6–5.4k tris/cell**, **1.0× coverage** except junctions, opaque, world UV, no alpha-test |
| Ground overdraw | 1.25× plus z-fight draw | ~1.0× (better than today) |
| Near blade tris | 640k cap (measured 590–640k) | same 640k cap; ≤15 % moved to beyond clumps |
| Mid / thin tris | 110k / 18k | same |
| Blade candidate CPU | fine lattice over band, per job grids once, 3 ms/frame chunk slicing | fine lattice (same) + coarse lattice beyond (≈0.25 seeds/m²) + O(1) distance-field lookup; distance field built once per cell build (~12–27k nodes chamfer ≈ 1–2 ms) |
| Chunk sharing | road-triangle count | ρ(d) weight sample grid (O(256)/chunk) |
| Draw calls | 1 per grass chunk (+1 FmTex batch) | unchanged |
| Far LOD | LOD1 inline tufts | unchanged; optional terrain-tint corridor |

Net: ground layer triangles rise by a few thousand per near cell (irrelevant
vs 640k) but overdraw drops and square artifacts disappear; blade GPU cost is
unchanged (same tri caps, same pixel work); CPU placement stays bounded by the
existing 3 ms time-sliced chunk loop.

---

## 6. Implementation steps (files / functions)

1. **Persist boundary chains** — `TrackBuilder.FullMapProps.cs`: copy `_fmChains`
   to a lean `List<FmGrassChain>` (float arrays: x,z, nx,nz, s) before the
   `_fmChains.Clear()` at the end of anchor building (~line 584); clear on
   `ClearFullMap` reload (same place `_fmChainSeq = 0` at `FullMap.cs` ~563).
2. **Road distance field** — `TrackBuilder.FullMapDressing.cs`: new
   `FmBuildRoadDistField(d)` that merges 3×3 neighbour `roadTop`, splats road
   triangles, runs two chamfer passes (4 m grid), writes `byte[]` (2 m steps)
   into `FmCellData` (`new byte[(n+1)*(n+1)]`). Call once per cell when it
   reaches LOD0 (in `AddFmDressing`/before the grass job). Expose
   `byte FmRoadDistAt(d, x, z)` (bilinear or nearest) and
   `float FmRoadDistMeters(d, x, z)`.
3. **Corridor mat** — new `FmGrassGround(batch, d, ...)` called from
   `AddFmDressing` (near `FmCornFieldCover`, LOD0 only at first): path the
   persisted chains, emit ribbon quads into the `BermudaFactory.GroundMat()`
   slot, conform with `CellY`, feather vertex colour to terrain palette, skip
   water/farmland/steep/urban-core, lift `0.050 + (chainId&3)*0.008`. Log
   `TrackBuilder: grass ground cell ci,cz chains=.. segs=.. quads=.. tris=..`.
4. **Remove turf quads** — delete the `if (bermuda != null …)` turf-patch block
   in `FmEmitBeltGrass` (~1090–1165). Keep `BermudaFactory.GroundMat()` for the
   ribbon.
5. **Density-driven candidates** — `FmEmitBeltGrass`:
   - replace `roadGrid.Near(x,z,bandW)` + `FreeGrass(2.85)` filter with
     `ρ(dist)·M(x,z)` acceptance on world-anchored lattice coordinates;
   - add the coarse beyond-clump pass (own hash stream, same deterministic
     per-cell/chunk seeding), emitted after the corridor pass with a reserved
     ≤15 % near tri budget;
   - ring-dependent tall/short split and resume logic (`shortClosed`/
     `tallClosed` per ring);
   - update `FmQueueGrassRebuild` grid pads: `roadGrid` no longer needs pad
     `fieldW+1`; the distance field replaces the per-candidate road query.
     Water/trail/building grids stay (still used by `FreeGrass`).
6. **Chunk shares** — `FmGrassChunkShares(d, distField, fieldW, rmax, axis)`:
   weight per chunk from the ρ(d)·M sample grid; keep zero / clamp / normalise.
7. **Tier rebuild plumbing** — store `cell.grassRMax` (derived from tier in
   `FmGrassSpec`), so `FmGrassJob` knows the beyond radius per tier; rebuilds
   already re-run `FmEmitBeltGrass` chunk-by-chunk.
8. **Logs / audit** — add `beyond=` and `clumps=` counts to the existing
   `roadside grass cell …` and `grass field cell …` log lines; `GrassVerify`
   should additionally assert the turf-patch block is gone (no `turf=`-only
   cells) if useful.
9. **Docs** — merge this plan's final decisions + measured numbers into
   `Docs/AgentsCookbook.md` "Roadside grass fields" / "Grass MAX pass" and
   update the bullets in `AGENTS.md` (grass corridor).

---

## 7. Verification plan

- **Editor compile + console**: no `Shader error`, no red console; `GrassVerify`
  passes (`A.wind_optin`, `B.grass_tint_weights`).
- **Visual (same free-drive cell as the reported screenshot)**:
  - near the car: continuous green mat from the shoulder edge out past the
    corridor on both sides, no dark square/rect edges, tall tufts dense at the
    lip;
  - 20–80 m out: tufts/meadow continuing beyond the corridor and thinning into
    the terrain, no hard band line;
  - junction, road crossing a cell border, road beside water/corn: no clipping
    or mat over crops/water;
  - LOD1/2 mid-distance: no sudden bare ring at LOD0→LOD1 switch.
- **Perf (`-perf`, `-tour 60`, Intel UHD)**: 60 s windows avg FPS ≥ 59, no new
  slow frames vs the recorded baseline (avg 57.9, >33 ms 16, >50 ms 9, >100 ms
  3, worst 167 ms); `PERF ev` grass cell lines show tris ≤ 640k / 110k / 18k and
  `gen` ms per chunk bounded; log `grass ground` tris per cell.
- **Player build**: `KareraSpec.Editor.KareraSceneSetup.BuildWindowsPlayer` +
  `VerifyAll.RunRelevant`; check no shader-strip regressions (no new shader).
- **Regressions**: oak/tree grounding unchanged; `RoadGroundAudit.RunTiles`
  unchanged (no road geometry touched); water mesh unaffected (mat skips water).

---

## 8. Open decisions before coding

1. **Corridor mat width per theme** — keep `24 × clamp(theme.grass, 0.6, 1.4)`
   (18 highland / 21.6 forest / 25.2 town / 32.4 farmland, urban ×0.75) or set
   explicit per-theme widths (suggested: highland 20, forest 26, town 30,
   farmland 38, urban ×0.75)?
2. **Urban cores** — skip the corridor mat in urban road cells (concrete
   kerbs/pavement own the verge) and keep it in towns? (recommended: skip urban
   cores, keep towns).
3. **Beyond radius `Rmax`** — recommended `corridorW + 70 m` near, `+45 m` mid,
   `+25 m` thin; beyond clump budget ≤15 % of the near 640k (≈96k tris).
4. **Farmland polygons** — skip mat only on corn/paddy polygons (recommended)
   or on all farmland?
5. **LOD1** — coarse 2-lane ribbon or none (terrain-tint supplement only)?

Next action once agreed: implement steps 1–8 in that order, starting with the
distance field + ribbon (visible fix for the squares), then the candidate
density curve, then measure.
