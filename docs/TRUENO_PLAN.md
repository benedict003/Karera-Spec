# Trueno improvement plan

Goal: make the Trueno read as a GT-Apex AE86 at a glance, and keep the menu and
race copies in sync with the new asset.

## Steps

1. **Baseline**: print the current bounding box, face counts and wheel size.
   Check: numbers recorded here.
2. **Front and rear detail**: grille with badge, recessed pop-ups, tail-light
   panel, rear wiper and plate. Check: front and rear renders show them.
3. **Side detail**: arch lips, door handles, fuel cap, wipers. Check: side render.
4. **Wheels**: eight-spoke deep-dish alloys with a chrome lip and tyre sidewall.
   Check: wheel close-up render.
5. **Presentation**: clearcoat paint, satin trim, darker glass, eye-level hero
   camera and two renders (front and rear three-quarter).
   Check: `examples/cars/trueno_front.png` and `trueno_rear.png` at 1400 x 900.
6. **Ship**: export GLB without Draco, copy to `client/public/models`, verify the
   hub and the race load it, run tests/typecheck/build, update PROGRESS/LEDGER.
   Check: browser screenshots plus green commands.

## Critique pass

- Missing: a check that the GLB still has four named wheel nodes after the new
  parts are joined. Add it to step 6.
- Assumption: widening or narrowing the body would force every trim coordinate
  to change. Not worth it; keep the current 1.78 m and improve stance with arch
  lips and wheels instead.
- Simpler path: one detail pass, not three. Merge front/rear/side into step 2.
- Risk: text badges add geometry; keep them tiny and convert to mesh.

Revised: 1 baseline, 2 detail pass (front, rear, sides), 3 wheels, 4 materials
and two renders, 5 ship.

## Done

1. Baseline measured: body 1.780 x 4.430 x 1.401 m, wheels 0.244 x 0.600,
   2,554 body faces, 926 per wheel.
2. Detail pass: grille badge, front lip, rear panel badges, rear wiper, rear
   valance, arch lips, door handles, fuel cap, windscreen wipers. Front and rear
   renders show them; the front badge first came out mirrored and was fixed with
   an explicit basis matrix.
3. Wheels: eight spokes, chrome lip, tyre sidewall ring. The left pair is turned
   180 degrees so its spokes face outward; before that they were blank from the
   left side.
4. Presentation: clearcoat paint, matte glass, lower hero camera, 1400 x 900.
   Three shots: `examples/cars/trueno_front.png`, `trueno_rear.png`, `trueno_side.png`.
5. Ship: GLB without Draco (768 KB), copied to `client/public/models`. The race
   rig still finds `Trueno_Wheel_FL/FR/RL/RR`; hub loads with no console errors.
   Tests 57 passed, typecheck clean, client build 186.8 KB gzip.
