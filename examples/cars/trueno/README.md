# Cars

Every 3D car asset lives here, out of `examples/` where it sat beside one-off
files. One car is one set of prefixed files, so adding a car adds a handful of
files and nothing else has to move.

```
cars/
  trueno/                     this car: model, renders, references, build notes
    trueno.glb                the asset, exported from Blender without Draco
    trueno_front.png          studio renders, 1400 x 900
    trueno_rear.png
    trueno_side.png
    trueno_nose.png
    trueno_tail.png
    trueno_wheel.png          arch and alloy detail
    trueno_sheet.png          front, rear, side and wheel in a 2 x 2 sheet (half size)
    trueno_reference.jpg      the photo sheet the model was built against
    new_trueno.jpg            close-up used to get the glass framing right
    meshy_views/              reference view photos from mesh experiments
  civic/                      Honda Civic Type R (FL5), same layout
  <other cars>/               procedural clay cars: README pointer per folder
```

The game does not read from here. `client/public/models/<name>.glb` is the copy
it fetches, and `blender/<name>_*.py` writes both.

## Trueno

Built by `blender/trueno_ae86.py`:

```
blender --background --python blender/trueno_ae86.py
```

The script builds the car, writes `examples/cars/trueno/trueno.glb` and
`client/public/models/trueno.glb`, then renders the studio views next to it and
stacks four of them into `trueno_sheet.png`. In a live Blender session, one
render per call keeps under the MCP timeout:

```python
import sys, importlib
sys.path.insert(0, "blender")
import trueno_ae86 as T
importlib.reload(T)
T.build()
T.render("front34", "examples/cars/trueno/trueno_front.png", samples=96)
T.export()
```

`blender/trueno_v1.py` is the earlier block-out. It writes the same paths, so do
not run it unless you mean to replace the shipped asset.

### How it is put together

The body is one loft through the station table `STATIONS`: each row is a
cross-section with half widths and heights for the sill, the shoulder, the belt
line and the roof rail, plus the crown of the top surface. Between rows every
value comes from a monotone cubic, which cannot overshoot into a bulge the table
did not ask for. Proportions are edited as numbers, not by moving vertices.

Two details fall out of that one decision:

- **Material boundaries are ring indices, not textures.** `Z_LEVELS` samples the
  flank at fixed heights, so the black cladding, the white gap and the black
  pinstripe land on the same ring at every station. That is what keeps the
  two-tone line straight; and because a face only exists where the arch leaves
  it, the livery wraps the wheel arches for free.
- **Wheel arches are a superellipse on the bottom edge.** Round over the tyre,
  steep at the ends, anchored on the sill — an arch edge, not a circle. The
  opening is sampled at equal arc length (`arch_edge`), about 35 mm apart, and the
  body's stations, the arch lip and the wheel house all take their points from
  that one curve. Spacing it by `y` or by height instead puts the samples where
  the curve is flat and leaves 5 cm jumps where it is vertical, which shows up as
  a staircase in the cladding right at the arch.

One consequence worth knowing: the cladding's top edge is a ring level
(`Z_CLAD`), and the arch rises to `ARCH_TOP`, a little above it. Where the two
meet, the black wraps up over the tyre and that boundary is only as smooth as the
ring, so a close-up of the arch still shows a short step. Moving the seam up to
the arch's height would fix it and would also raise the panda split 25 mm along
the whole car, so it stays where it is.

Glass, bumpers, lamps, badges and shut lines are separate parts joined into the
same objects, so the export stays at six meshes. The window frames are not trim
pieces: the greenhouse is painted body white like the rest of the shell, and the
black around each pane is a thin rubber seal laid on top of it. Only the B-pillar
is meant to read black.

The shell has no floor, so each arch gets a dark tub (`WELL_X`) that runs inboard
past the tyre and shuts with a wall — otherwise you see through an arch to the
far wheel. The tubs and the arch lip are sampled along the opening by arch height,
the same way the body's stations are, so all three follow one curve instead of
stepping around it.

Each wheel is one mesh: tyre, barrel, polished lip, eight flat spokes that flare
from hub to rim, centre cap, nuts and a brake disc set where it shows between the
spokes. The spoke faces are deliberately only part metallic — a fully metallic
face just mirrors its surroundings, so under a dark arch the top of the wheel
disappears.

Node names the client relies on, see `client/src/game/CarModels.ts`:

| Node | Note |
|---|---|
| `Trueno_Body` | shell, trim, lamps, badges — 12 material slots |
| `Trueno_Glass` | windscreen, door and quarter glass, hatch |
| `Trueno_Wheel_FL/FR/RL/RR` | matched by `/wheel/i`, origin on the axle so the game can spin it |

`trueno-check.mjs` loads the GLB the way the client does and checks those names,
the wheel origins and the stance:

```
node trueno-check.mjs examples/cars/trueno/trueno.glb
```

Current output: four wheels at `y = 0.300` with `r = 0.602`, bounds
1.84 x 1.34 x 4.40 m (the width includes the mirrors), 35k triangles, 1.1 MB.
