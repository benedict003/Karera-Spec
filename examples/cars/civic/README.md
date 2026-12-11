# Honda Civic Type R (FL5)

```
civic/
  civic.glb          the asset, exported from Blender without Draco
  civic_front.png    studio renders, 1920 x 1080 (Eevee, 128 samples)
  civic_rear.png
  civic_side.png
  civic_nose.png
  civic_tail.png
  civic_wheel.png    arch, alloy and caliper detail
  civic_sheet.png    front, rear, side and wheel in a 2 x 2 sheet (half size)
```

Built by `blender/civic_fl5.py` (same loft pipeline as the Trueno):

```
blender --background --python blender/civic_fl5.py
```

The script builds the car, writes `examples/cars/civic/civic.glb` and
`client/public/models/civic.glb`, then renders the studio views next to it and
stacks four of them into `civic_sheet.png`.

## Real-car dimensions used (FL5)

| | |
|---|---|
| Length / width / height | 4595 / 1890 / 1405 mm |
| Wheelbase | 2735 mm (front axle 950 mm behind the nose) |
| Track | 1626 mm front / 1613 mm rear |
| Tyres | 265/30 ZR19 (radius 0.321 m) |
| Weight distribution | 62/38 front/rear |

## Model notes

- Body is one loft through the `STATIONS` table in the script (same system as
  the Trueno: sill/shoulder/belt/roof-rail half widths + crown per row,
  monotone-cubic interpolation). Proportions are edited as numbers.
- Championship White monochrome body: no two-tone face bands (black trim is
  separate parts — lower intake, corner blades, sill skirts, diffuser).
- FL5 identity details: slim LED headlights, upper grille with red Honda
  badge, hood vent, big lower intake + splitter, gloss-black mirrors,
  shark-fin aerial, full-width tail light bar with corner clusters, red
  Honda badge + TYPE R script, finned diffuser with centre triple exhaust,
  and the signature gloss-black hatch wing on swan-neck pylons.
- Wheels: matte-black twin-5-spoke 19" with polished lip, bright brake disc and a
  red caliper showing behind the spokes. Wheel nodes are named
  `Civic_Wheel_FL/FR/RL/RR` with origins on the axles, which is what
  `client/src/game/CarModels.ts` matches (`/wheel/i`, `/_F[LR]_/`) to spin
  and steer them. Wheel radius is measured from the mesh, so spin rates
  match the 265/30 ZR19 rubber.
- Studio renders use the blue sweep (like the reference photos): Eevee,
  raytracing on, SSAO on, 128 samples at 1920x1080, AgX Medium High Contrast.

Verify the export the way the client loads it:

```
node trueno-check.mjs examples/cars/civic/civic.glb
```
