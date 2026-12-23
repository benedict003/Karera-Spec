# Car model sources (outside Assets — Unity does not import this folder)

Original, unmodified model packs the in-game car FBXs were converted from.
Kept here so every conversion is reproducible and the sources are never lost
in Downloads.

## AE86 Sprinter Trueno — Fujiwara's Hachiroku (CURRENT in-game `trueno`)

- `FujiwaraHachiroku/Fujiwara_Hachiroku.obj` — copy of Downloads
  `Fujiwara's+Hachiroku.obj` (Blender 3.1.2 export, 201,599 verts, 245,260
  faces = 278,036 tris, 92 named parts, Y-up, front +Z, left = +X). The pack
  has no MTL: `Fujiwara_Hachiroku.mtl` was written from the material names and
  the textures; the OBJ copy has two `usemtl` renames (`AE86.Window` ->
  `tint`, `AE86.HeadlightGlass` -> `Lens_Clear`).
- `FujiwaraHachiroku/textures/` — unzipped `AE86Textures.zip` (10 DDS + 3 PNG).
- `FujiwaraHachiroku/tex/` — the DDS decoded to PNG (Blender 5.3 cannot load
  these DDS files) + the 3 original PNGs, referenced by the MTL.
- Converted into `Assets/KareraSpec/Resources/Models/trueno.fbx` +
  `trueno.fbm/` (11 PNGs referenced relatively — Unity does not extract
  Blender FBX-embedded textures): `Body` (122,976 polys) + `Wheel_FL/FR/RL/RR`
  (30,571 polys each). `AE86.Paint` -> `Paint_White` (garage paint),
  `tint` -> see-through glass, `AE86.Taillight`/`AE86.Brakelight` ->
  `TailLightRed` in `CarVisualFactory`. Wheel profile `trueno` = Width 1.00 /
  Diam 1.00 / Inset 0.02 (wheels are authored flush in the flared arches).

Re-convert:

```
blender --background --factory-startup --python Tools/import_car_obj.py -- ^
    --src Models/sources/FujiwaraHachiroku --id trueno --length 4.21 --left +x --paint-mat "AE86.Paint" --no-rims
```

## AE86 Sprinter Trueno GT-Apex (stock JDM) — superseded earlier build

- `AE86Trueno.zip` — the actual source: `AE86Trueno.obj` (ZModeler 2.2.6
  export, 10.5 MB, one mesh group per material, 125 materials) +
  `AE86Trueno.mtl` + all PNG textures (body `LEVIN_CARBODY2.png`, glass
  `tint.png`, lights, interior, suspension, wheels).
- `64520f40-7823-45ce-a1ad-24f690c827a7-toyota-gt-apex-trueno-ae86-stock-jdm.zip`
  — the original web download (contains `AE86Trueno.zip` under `source/` plus
  a duplicate `textures/` folder).

Converted into the game as `Assets/KareraSpec/Resources/Models/trueno.fbx`
(embedded textures — Unity extracts them to `trueno.fbm/`): one `Body` mesh
(77,841 polys, 42 materials) plus the four wheel meshes `Wheel_FL / Wheel_FR /
Wheel_RL / Wheel_RR` (2,168 polys each, origin at the wheel centre on the
car-local X axle) so `CarVisualFactory` picks them up as steer/spin pivots.
The `remap` material is renamed `Paint_White` so the garage custom paint
replaces the white body shell. `tint` keeps its name (the factory turns it
into see-through URP glass). Real overall length 4.21 m is enforced in
`CarVisualFactory.TargetLengths` and baked in at 4.21 m.

To re-convert (or convert any other OBJ car pack the same way; add
`--paint-mat` to name the body-colour material):

```
blender --background --python Tools/import_car_obj.py -- ^
    --src Models/sources/AE86Trueno.zip --id trueno --length 4.21 --paint-mat remap
```

See `Tools/import_car_obj.py` for up-axis / front detection and options.

## Subaru Impreza 22B STi (1998, Forza-style FBX pack)

- `1998-subaru-impreza-22b-sti.zip` — the original web download:
  `source/FINAL_MODEL_22b.zip` (`FINAL_MODEL_22b.fbx` with one node per part:
  `LOD_A_TYRE_*`, `LOD_A_WHEEL_*`, `LOD_A_ROTOR_*`, `LOD_A_BRAKE_CALIPER_*`,
  body panels, glass, interior) + `textures/*.etc.png`.

Converted into the game as `Assets/KareraSpec/Resources/Models/impreza22b.fbx`
with its textures in `impreza22b.fbm/` (referenced relative to the FBX): one
`Body` mesh (67,286 polys) plus the four wheel meshes `Wheel_FL / Wheel_FR /
Wheel_RL / Wheel_RR` (tyre + rim + brake disc joined, origin at the wheel
centre on the car-local X axle). Materials renamed for `CarVisualFactory`:
`ext` -> `Paint_White` (garage custom paint), `wheel` -> `Wheel_Rim_Alloy`
(rim tuning), `windiws` -> `Glass_Window` (dark glass; headlight/taillight
lens meshes get their own `Lens_Clear` material). Real overall length 4.39 m
is enforced in `CarVisualFactory.TargetLengths`. Catalogue entry `impreza22b`
in `Resources/Data/cars.json` (Garage -> Browse to it, BUY for 85,000 cr).

To re-convert:

```
blender --background --factory-startup --python Tools/import_car_fbx.py -- ^
    --src Models/sources/1998-subaru-impreza-22b-sti.zip --id impreza22b --length 4.39
```

## Subaru WRX STI 2018 (rigged Forza-style FBX pack)

- `2018-subaru-wrx-sti.zip` — the original web download:
  `source/FINAL_MODEL_18_sti.zip` (`FINAL_MODEL_18_sti.fbx`, armature-rigged:
  Armature + bone-named nodes `Tire/Rim/BrakeDisc/Calliper Front L` ... with
  `polySurfaceN` mesh children, plus body kit meshes `Kit0_*`, `Hood0a_*`,
  `Wing0a_*`, interior, glass) + `textures/*.png`.

Converted as `Assets/KareraSpec/Resources/Models/wrxsti.fbx` + `wrxsti.fbm/`:
Body (188,639 polys; body kit + glass + interior + callipers) and four wheels
`Wheel_FL / Wheel_FR / Wheel_RL / Wheel_RR` (tyre + rim + brake disc joined,
origin at the wheel centre). Materials: `...PaintTNR_Material1` ->
`Paint_White`, `_TNRRims_89A18NaTNR_Rim89A_Material` -> `Wheel_Rim_Alloy`,
`...Window_Material1` -> `Glass_Window`, lamp glass materials renamed
`red_lens` / `orange_lens` / `lens_light` / `lens_surr`. Real overall length
4.675 m in `CarVisualFactory.TargetLengths`; catalogue id `wrxsti` in
`Resources/Data/cars.json` (price 110,000 cr).

To re-convert:

```
blender --background --factory-startup --python Tools/import_car_fbx.py -- ^
    --src Models/sources/2018-subaru-wrx-sti.zip --id wrxsti --length 4.675 ^
    --paint-mat "sub:Subaru_WRXSTITNR0_2018PaintTNR_Material1" ^
    --rim-mat "_TNRRims_89A18NaTNR_Rim89A_Material" ^
    --glass-mat "sub:Subaru_WRXSTITNR0_2018Window_Material1"
```

## Nissan Skyline GT-R R35 (BeamNG-style DAE + DDS pack)

- `nissan-skyline-gtr-r35.zip` — the original web download:
  `source/gtr.rar` (BeamNG pack: `gtr.dae` with all variant parts, `.dds`
  textures, `exterior.materials.json`, jbeam files, plus older mixed
  `r35.fbx/.glb/.obj/.blend` exports not used) + `textures/*`.

Converted as `Assets/KareraSpec/Resources/Models/gtr35.fbx` + `gtr35.fbm/`
(22 PNGs): `Body` (79,436 tris; stock 2017 facelift exterior, lights, glass,
interior, brakes; no hidden engine bay/underbody) and four wheels
`Wheel_FL / Wheel_FR / Wheel_RL / Wheel_RR` (20x9 front / 20x11 rear rim +
tyre, origin at the wheel centre). Materials: `r35_paint` -> `Paint_White`,
`r35_glass` / `r35_glass_int` / `r35_gaugeglass` -> `Glass_Window`,
`r35_wheel_01a` -> `Wheel_Rim_Alloy`, `r35_tire_01p` -> `Tyre_Tread`; the
other materials keep their pack names and base colour textures. Real overall
length 4.71 m in `CarVisualFactory.TargetLengths`; catalogue id `gtr35` in
`Resources/Data/cars.json` (price 125,000 cr).

To re-convert:

```
blender --background --factory-startup --python Tools/import_car_dae.py -- ^
    --src Models/sources/nissan-skyline-gtr-r35.zip --id gtr35 --preset gtr35 --length 4.71
```

## Mazda RX-7 FC3S (White Comet remake, single FBX pack)

- `mazda-rx-7-fc3s-akagis-white-comet-remake.zip` — the original web download:
  `source/rx7 white comet.fbx` (one FBX, 4.33 m long, white FC3S with RedSuns
  door decal, interior, pop-up light panel; non-applied object scales and only
  three wheel nodes — `wheel.FR`, `wheel.FR.001` and `wheel.RR.001` holding
  both rear wheels) + `textures/` (`frontlights_texture.png`,
  `lights_texture.png`, `list RedSuns.png`, `whitecomet_plate.png`,
  `internal_ground_ao_texture.jpeg`).

Converted as `Assets/KareraSpec/Resources/Models/rx7fc.fbx` + `rx7fc.fbm/`
(4 PNGs): `Body` (36,449 polys) and four wheels `Wheel_FL / Wheel_FR /
Wheel_RL / Wheel_RR` (9,817 polys each, origin at the wheel centre; the rear
pair split out of `wheel.RR.001`). Materials: `body` / `body.004` /
`kit paint` / `mirror paint` / `spoiler paint` -> `Paint_*`; `chrome.004/.005/.006`
-> `Wheel_Rim_Alloy`; `body glass` -> `Glass_Window` (lights mesh keeps an
opaque `Lens_Clear` copy); lamp `* glass*` -> `* lens*`. Real overall length
4.3 m in `CarVisualFactory.TargetLengths`; wheel profile Track 1, Width 0.90,
Diam 0.96, Inset 0.03; catalogue id `rx7fc` in `Resources/Data/cars.json`
(price 68,000 cr).

To re-convert:

```
blender --background --factory-startup --python Tools/import_car_rx7fc.py -- ^
    --src Models/sources/mazda-rx-7-fc3s-akagis-white-comet-remake.zip --id rx7fc --length 4.3
```

## Mazda RX-7 FD (Sketchfab GLB)

- `mazda_rx-7_fd.glb` (copied from Downloads) — Sketchfab "Mazda RX-7 FD" by
  Lexyc16, CC-BY-4.0, https://sketchfab.com/3d-models/mazda-rx-7-fd-d35ff630df614771b82e7b2f59035b1e :
  37,112 tris, 16 materials, 6 embedded images, 4 `Circle.*` wheel nodes.
- The earlier `1995 mazda rx7 fd turbo texture.zip` held only 4 texture
  images and no model, so the FD stayed procedural until this GLB.

Converted as `Assets/KareraSpec/Resources/Models/rx7.fbx` + `rx7.fbm/`
(3 textures: `rx7_lens.jpg`, `rx7_interior.png`, `rx7_tyre_rim.png`): `Body`
(25,656 polys) and `Wheel_FL / Wheel_FR / Wheel_RL / Wheel_RR` (2,864 polys
each). Real overall length 4.3 m in `CarVisualFactory.TargetLengths`; wheel
profile Track 1, Width 0.90, Diam 0.96, Inset 0.03; catalogue id `rx7` in
`Resources/Data/cars.json` (already present, Legendary, 155,000 cr).

To re-convert:

```
blender --background --factory-startup --python Tools/import_car_glb.py -- ^
    --src Models/sources/mazda_rx-7_fd.glb --id rx7 --length 4.3
```

## Honda Civic Type R FK8 (`civic/`)

- `civic/civic_type_r.obj` (copy of Downloads `civic type r.obj`, 41.9 MB,
  Blender 3.1.2 export of 'FK8.blend': Y-up, front +Z, left +X, 33 objects,
  287,982 verts, 354,366 tris) + `civic/civic_type_r_textures.zip` (copy of
  Downloads, 9 PNGs: badge, brembo, carbon, engine, grill1a, interior,
  interiorlights, vehiclelights, vehiclelights_on) + `civic/textures/`
  (unzipped). The pack shipped no MTL: `FK8.mtl` is a rebuilt material
  library (27 `usemtl` names). Four wheel objects `FK8.Wheel.*` (tyre +
  black-gloss rim + disc, 39,946 tris each) and four calipers
  `FK8.WheelBrake.*` (red gloss + 2 Brembo-logo tris on the fronts).
- Converted into `Assets/KareraSpec/Resources/Models/civic.fbx` +
  `civic.fbm/` (9 PNGs copied; `civic_badge.png` and `civic_brembo.png` are
  flattened over dark grey / red because Unity renders FBX materials opaque;
  carbon and grille are unused, FK8.Carbon and FK8.Grille carry no usable
  UVs): `Body` (107,706 tris; includes the calipers) and four wheels
  `Wheel_FL / FR / RL / RR` (12,331-12,332 tris each, origin at the wheel
  centre). Decimated from 354,366 tris by `Tools/import_car_civic.py`.
  Materials: `FK8.Paint` -> `Paint_White`, `FK8.Windshield` ->
  `Glass_Window`, `FK8.Tire` -> `Wheel_Tyre`, `FK8.BlackGloss` ->
  `Plastic_BlackGloss`, `FK8.BlackMatt` -> `Plastic_BlackTrim`,
  `FK8.Chrome` -> `Chrome_Trim`, `FK8.Grille` -> `Plastic_Grille`,
  `FK8.Carbon` -> `Plastic_Carbon`, `FK8.Red` -> `Accent_Red`,
  `FK8.RedGloss` -> `Brake_Caliper`, `FK8.Brembo` -> `Brake_Caliper_Logo`,
  `FK8.BrakeDisc` -> `Brake_Rotor`, `FK8.Brown` -> `Interior_Brown`,
  `FK8.Gray` -> `Plastic_Gray`, `FK8.Badge` -> `Badge_Decal`, `FK8.Engine`
  -> `Engine_Decal`, `FK8.Interior` -> `Interior_Detail`,
  `FK8.Interiorlights` -> `Interior_Lights`, `FK8.HeadlightGlass` ->
  `Lens_Clear` (vehiclelights.png), `FK8.Headlight` -> `Lens_Headlight`,
  `FK8.HighBeam` -> `Lens_HighBeam`, `FK8.RunningLight` -> `Lens_Daylight`,
  `FK8.Signal.L/.R` -> `Lens_Amber_L/.R`, `FK8.ReverseLight` ->
  `Lens_Reverse` (vehiclelights.png), `FK8.Brakelight` -> `Lens_BrakeRed`,
  `FK8.Taillight` -> `Lens_TailRed` (vehiclelights_on.png). Real overall
  length 4.56 m (2.13 x 1.48 m) in `CarVisualFactory.TargetLengths`; wheel
  profile Track 1, Width 0.88, Diam 0.98, Inset 0.03; catalogue id `civic`
  in `Resources/Data/cars.json` (Honda, Rare, 42,000 cr).

To re-convert:

```
blender --background --factory-startup --python Tools/import_car_civic.py -- ^
    --src Models/sources/civic/civic_type_r.obj --id civic --length 4.56
```

## Dodge Challenger SRT Hellcat (`challenger/`)

- `challenger/Challenger.obj` (copy of Downloads `Challenger.obj`, 75.9 MB,
  Blender 2.93 OBJ export: Y-up, front +Z, left +X, 62 objects, 477,748
  verts, 950,514 tris) + `challenger/challenger_texture.rar` (copy of
  Downloads, Rar5: `sidewall.png` 2000x2000 tyre sidewall, `brake disk-2.jpg`
  800x800 brushed rotor face) + `challenger/textures/` (unzipped rar).
  The pack shipped no MTL: `Challenger.mtl` is a rebuilt material library
  (15 `usemtl` names from the OBJ). 16 `Volkswagen_Touareg_Hybrid_Wheel_OBJ.*`
  wheel objects (rim + valve + 120k-tri brake caliper share one object per
  corner; discs, tyre, lug nuts separate).
- Converted into `Assets/KareraSpec/Resources/Models/challenger.fbx` +
  `challenger.fbm/` (`challenger_tyre_sidewall.png`, `challenger_brake_disk.jpg`):
  `Body` (146,989 tris) and four wheels `Wheel_FL / FR / RL / RR` (17,275
  tris each, origin at the wheel centre; calipers moved to Body). Decimated
  from 950,514 tris by `Tools/import_car_challenger.py`. Materials:
  `greenbody` -> `Paint_White`, `windows` -> `Glass_Window`, `glass` ->
  `Lens_Clear`, `tire` -> `Wheel_Tyre`, `disk` -> `Brake_Rotor`,
  `wire_224198087.001` -> `Wheel_Rim_Alloy`, `wire_008061138.001` ->
  `Wheel_ValveStem`, `wire_148177027.001` -> `Brake_Caliper`,
  `orange_glasses` -> `Stripe_Orange`, `blackbody` -> `Plastic_BlackGloss`,
  `plastic` -> `Plastic_BlackTrim`, `chrome` -> `Chrome_Trim`,
  `headlights` -> `Lens_Headlight`, `daylights` -> `Lens_Daylight`,
  `taillights` -> `Lens_TailRed`. Real overall length 5.03 m (2.20 x 1.48 m)
  in `CarVisualFactory.TargetLengths`; wheel profile Track 1, Width 0.90,
  Diam 0.96, Inset 0.03; catalogue id `challenger` in
  `Resources/Data/cars.json` (Dodge, Legendary, 175,000 cr).

To re-convert:

```
blender --background --factory-startup --python Tools/import_car_challenger.py -- ^
    --src Models/sources/challenger/Challenger.obj --id challenger --length 5.03
```

## Mitsubishi Lancer Evolution X (`lancer/`)

- `lancer/Lancer_Evolution.obj` (copy of Downloads `Lancer+Evolution+model.obj`,
  21.0 MB; Blender 2.78 OBJ export of `Lancer Evolution model.blend`, Y-up,
  front +Z, left = +X; 53 objects, 182,530 verts, 357,519 tris) +
  `lancer/lancer evolution textures.rar` (copy of the Downloads rar) +
  `lancer/textures/Untitled-1S.png` (unzipped rar: 1734x1323 RGBA greyscale
  alpha overlay, RGB channels equal, max 95, mean 54, 58% opaque; not a
  colour map, not used by the car) + rebuilt `lancer/Lancer Evolution model.mtl`
  (the OBJ header references it but the pack shipped no MTL; names + Kd
  colours matching the importer roles).
- Two studio objects ship in the OBJ and are removed: `Círculo_Círculo.001`
  (16.54-unit sky sphere, 2,304 tris, material `None`) and
  `Plano.000_Plano.003` (backdrop card, 18 tris, material `Materiais`).
- Car only: 1.66 x 1.26 x 3.68 units (x, up, front), body centre x = -0.12,
  wheels at z = +0.87 (front) / -1.30 (rear), track half 0.62, tyre dia 0.55,
  width 0.25. Scaled to 4.50 m -> wheelbase 2.65 m, track 1.52 m, tyre
  0.67 m (matches Evo X: 4.50 m, 2.65 m, 1.54 m, 235/45R18).
- Wheels (raw 17,648 tris per corner): one tyre object per corner 3,584 tris
  (`Materiais.006` sidewall + `Materiais.009` tread); two rim axle-pair
  objects per axle (`Círculo.002/006`, `Plano.022/025`, 4,688/wheel); brake
  disc axle-pair (`Cilindro.002/003`, 5,088/wheel); hub parts
  (`Círculo.003/004/007/008`, `Plano.024/162`, 4,288/wheel). Axle-pair
  objects are split at the centreline x = -0.12.
- Converted into `Assets/KareraSpec/Resources/Models/lancer.fbx` (Body
  124,307 tris + four wheels `Wheel_FL / FR / RL / RR` 10,083 tris each,
  164,639 tris total, from 357,519 raw) with `Tools/import_car_lancer.py`;
  no `<id>.fbm/` folder (no textures used; `lancer.fbx.meta` has
  `isReadable: 1` like civic/trueno so the wheel-fit pass reads the body
  vertices in builds). Materials (14): `Materiais.002` + `Material.000` ->
  `Paint_White`, `vidro.001` / `Material.021` / `Material.008` ->
  `Glass_Window`, `vidro.001` on the two headlight covers -> `Lens_Clear`,
  `vidro.002` + `carpaint1` -> `Lens_TailRed`, `branco` -> `Lens_Reverse`,
  `laranja` -> `Lens_Amber`, `Material.011` -> `Lens_BrakeRed`,
  `prata_1` / `prata_1.001` / `Materiais.014` / `azul` -> `Chrome_Trim`,
  `preto` / `cinza.001` / `Materiais.005` / `Materiais.016` /
  `Materiais.012` / `Material.012` / `None` / `Material` ->
  `Plastic_BlackTrim`, `Material.010` / `Material.009` /
  `Materiais.001` -> `Plastic_Grille`, `Materiais.022` (lip kit + four mud
  flaps) -> `Plastic_Carbon`, `Materiais.006` + `Materiais.009` ->
  `Wheel_Tyre`, `Materiais.007` / `008` / `010` / `011` / `013` / `020` ->
  `Wheel_Rim_Alloy`, `Materiais.021` -> `Brake_Rotor`.
- Real length 4.50 m in `CarVisualFactory.TargetLengths`; wheel profile
  Track 1, Width 0.90, Diam 0.98, Inset 0.03 (raw centre 0.735 front /
  0.752 rear, half width 0.155, radius 0.339, outer 0.891/0.907 vs body
  0.912 in the wheel band); catalogue id `lancer` in
  `Resources/Data/cars.json` (Mitsubishi, Legendary, 120,000 cr, rally, AWD,
  2.0 turbo: 406 Nm, 5-speed 3.538/2.045/1.387/1.026/0.757, final 4.529).

To re-convert:

```
blender --background --factory-startup --python Tools/import_car_lancer.py -- ^
    --src Models/sources/lancer/Lancer_Evolution.obj --id lancer --length 4.50
```

## Street light pack (`street-light/`)

- `street-light/street+light.fbx` + `street-light/STREET+LIGHT+TEXTURE.rar`
  (copied from Downloads): 2 complete ~10.8 m street lights + ground plane,
  camera and 3 lights; 3 used JPG textures.

Converted with `Tools/import_prop_streetlight.py` into
`Assets/KareraSpec/Resources/Models/Props/street-light.fbx` (one lamp, pole
base at origin, arm along Unity +X, 2,796 tris) and the 3 textures into
`Assets/KareraSpec/Resources/Textures/StreetLight/`.

```
blender --background --factory-startup --python Tools/import_prop_streetlight.py -- ^
    --src Models/sources/street-light/street+light.fbx ^
    --tex Models/sources/street-light/STREET+LIGHT+TEXTURE.rar --id street-light
```
