---
name: blender-car-modeling
description: Build game-ready cars in Blender for Karera Spec. Use when modeling or improving a car GLB (Trueno, Civic FL5, or a new car): station-table loft bodies, blueprint-accurate proportions, named wheel nodes, studio renders, and export/verification.
---

# Blender car modeling (Karera Spec pipeline)

Reproducible Python builds in `blender/<car>.py` — never hand-move vertices
in a `.blend` as the only copy. Existing exemplars: `blender/trueno_ae86.py`,
`blender/civic_fl5.py`. Assets land in `examples/cars/<car-id>/`, the script
also copies the GLB to `client/public/models/`, and Blender cars are
registered in `MODEL_FILES` in `client/src/game/CarModels.ts`.

## Why not image-to-3D (Meshy/Tripo/"pixel3d")?

AI image-to-3D returns one unseparated blob mesh with baked textures: no
spinning/steering wheel nodes, no paint swap, needs retopology + manual
wheel separation + UV work, and is a paid external service. For a named-node
game contract the station loft is faster to iterate and fully reproducible.
Use image-to-3D only for concept silhouettes, never as the shipping mesh.

## Workflow

1. **Research the real car first.** Published dims: length/width/height,
   wheelbase, axle-to-nose, track, tyre size (radius = tyre OD/2), weight
   split. Save the reference sheet into `examples/cars/<id>/`.
2. **Station table.** One row per cross-section: `y, xb, zb, xw, zw, xbelt,
   zbelt, xtop, ztop, crown`. Nose at +Y, ground Z=0. Loft rings are sampled
   at fixed Z levels + glass/top bands; the arch cuts the bottom edge via a
   superellipse (`z_bottom`). Proportions are numbers — edit the table.
   - Keep the nose tall/flat: real hoods stay near belt height then drop
     sharply in the last ~10 cm. A long wedge slope buries the headlights.
   - Pin `zbelt` just under `ztop` outside the greenhouse so the glass band
     collapses and the fender runs unbroken to the hood crease.
3. **Glass as patches** on the loft surface (`top_patch`/`side_patch` with a
   black SEAL ring slightly under the glass). The white frame around panes
   is the shell itself — do not paint pillars black except the B-pillar.
4. **Details as separate parts** (`GEO-*`): bumpers are plan-view ring lofts
   stacked in Z; lamps/grilles/intakes are rounded boxes *seated on the
   measured surface* (check the surface Y at that X/Z — flat panels float
   or bury easily near curved noses/tails). Badges are small rounded boxes
   or `text_obj` extrusions; `facing="+Y"` for front badges.
5. **Wheels**: lathe tyre/barrel/lip/disc, twin-spoke face, red caliper.
   Join per wheel, name nodes `<Car>_Wheel_FL/FR/RL/RR`, origin on the axle
   centre at hub height = tyre radius. The client finds `/wheel/i` nodes,
   steers `/_F[LR]_/`, and measures radius from the mesh — do not fake it.
6. **Arch realism**: sample the arch edge at equal arc length (160 steps),
   drape a two-tone lip band onto the flank (`side_x` at the band's own
   height + a few mm proud; black inner bands, body-colour outer flare).
   The loft's clamped ring levels release along the arch and step visibly
   in close-up unless the lip covers ~10 cm up the flank.
7. **Materials**: Principled BSDF only (exports cleanly to glTF). Paint =
   clearcoat; glass opaque dark blue-grey (closed shell, no transparency);
   chrome needs an environment to read — in dark studios it goes blue-grey.
8. **Studio renders**: blue sweep, Eevee raytracing + shadows + GTAO,
   128 samples at 1920×1080, AgX Medium High Contrast. Views: front34,
   rear34, side, front, rear, wheel close-up → 2×2 contact sheet.
9. **Export + verify**: no Draco. Then
   `node trueno-check.mjs examples/cars/<id>/<id>.glb` — bounds vs real
   dims, wheel origins on axles, min Y ≈ 0, sane triangle count (game
   budget: keep GLBs well under ~70k tris), file copied to
   `client/public/models/`. Rebuild command:
   `"C:\Program Files\Blender Foundation\Blender 5.3\blender.exe" --background --python blender\<car>.py`
   Exit code 1 with "BlenderMCP unregistered / shadow buffer full" noise is
   normal — trust the exported timestamp + renders.

## Render-review checklist (compare against the reference sheet)

- Headlights/grille sit ON the fascia, not floating pills or buried.
- Wing pylons land on the hatch glass and meet the blade underside;
  blade at hatch height, not above the roof.
- Tail lamps/badge/plate on the tail cap plane — check straight rear view.
- Exhaust tips near-flush in the diffuser, dark mouths, not chrome balls.
- Arch close-up: smooth lip, no staircase teeth, tyre fills the opening.
- Side profile: glasshouse ends where the real car's does; no sedan deck.
- Twin-spoke wheels with caliper visible; mirrors/glass read at 3/4.
