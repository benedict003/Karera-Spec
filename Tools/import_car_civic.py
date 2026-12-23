"""Convert the Honda Civic Type R (FK8) OBJ pack into a Unity-ready FBX.

Run (Blender 5.x):
  blender --background --factory-startup --python Tools/import_car_civic.py -- \
      --src Models/sources/civic/civic_type_r.obj --id civic --length 4.56

Pack facts (analyzed from Downloads "civic type r.obj" +
"civic type r textures.zip"):
- Blender 3.1.2 OBJ export of 'FK8.blend' (Y-up, front +Z, left = +X,
  right-handed -> FBX export lands FL at Unity -X), 33 objects named FK8.*,
  287,982 verts, 354,366 tris, no MTL in Downloads (FK8.mtl rebuilt next to
  the OBJ in Models/sources/civic/).
- 4 wheel objects "FK8.Wheel.*_CivicFK8_wheel_19x9*" (39,946 tris each:
  tyre 34,164, black-gloss rim 3,712, brake disc 1,536, chrome/red/brown/
  badge trim) at +-0.764 m, r 0.335 m, half width 0.135 m, outer 0.899 m.
- 4 caliper objects "FK8.WheelBrake.*_CivicFK8_brake_F/R*" (245-279 tris,
  red gloss with 2 Brembo-logo tris on the fronts) -> moved to Body so they
  do not spin with the wheel.
- Textures (civic_type_r_textures.zip): badge.png (Honda/Type R/Civic logo
  sheet, RGBA), brembo.png (white script on alpha -> flattened over the red
  caliper colour), carbon.png (weave, unused: FK8.Carbon has no UVs),
  engine.png (underhood decals/labels), grill1a.png (64x32 mesh, unused:
  FK8.Grille has no UVs), interior.png (dash/console labels), interiorlights.png
  (gauge cluster/icons), vehiclelights.png (lenses off), vehiclelights_on.png
  (lenses lit).
- The mesh is reduced with Collapse decimation to ~150k tris for 60 FPS on
  Intel UHD: wheel split by material then tyre 34.2k -> 8k, rim 3.7k -> 2.6k,
  disc 1.5k -> 1.2k; calipers stay; every body piece over 6k tris -> 45%
  (min 3.5k).
- Materials renamed for CarVisualFactory / clean PBR:
    FK8.Paint          -> Paint_White (garage custom paint)
    FK8.Windshield     -> Glass_Window (dark tint; factory glass tuning)
    FK8.Tire           -> Wheel_Tyre (factory tyre tuning)
    FK8.BlackGloss     -> Plastic_BlackGloss (also the black gloss rim)
    FK8.BlackMatt      -> Plastic_BlackTrim
    FK8.Chrome         -> Chrome_Trim
    FK8.Grille         -> Plastic_Grille
    FK8.Carbon         -> Plastic_Carbon
    FK8.Red            -> Accent_Red
    FK8.RedGloss       -> Brake_Caliper
    FK8.Brembo         -> Brake_Caliper_Logo (brembo texture on red)
    FK8.BrakeDisc      -> Brake_Rotor
    FK8.Brown          -> Interior_Brown
    FK8.Gray           -> Plastic_Gray
    FK8.Badge          -> Badge_Decal (badge sheet, flattened over dark)
    FK8.Engine         -> Engine_Decal (engine sheet)
    FK8.Interior       -> Interior_Detail (interior sheet)
    FK8.Interiorlights -> Interior_Lights (cluster sheet)
    FK8.HeadlightGlass -> Lens_Clear (vehiclelights.png)
    FK8.Headlight      -> Lens_Headlight (vehiclelights_on.png)
    FK8.HighBeam       -> Lens_HighBeam (vehiclelights_on.png)
    FK8.RunningLight   -> Lens_Daylight (vehiclelights_on.png)
    FK8.Signal.L/.R    -> Lens_Amber_L / Lens_Amber_R (vehiclelights_on.png)
    FK8.ReverseLight   -> Lens_Reverse (vehiclelights.png)
    FK8.Brakelight     -> Lens_BrakeRed (vehiclelights_on.png)
    FK8.Taillight      -> Lens_TailRed (vehiclelights_on.png)
  Textures are copied as PNGs into <id>.fbm/ next to the FBX and referenced
  relative to it. The model is scaled to --length, grounded at Z=0 and
  centred on X/Y (Blender Z-up, front -Y -> Unity Y-up, front +Z).
"""
import argparse
import os
import shutil
import sys

import bpy
from mathutils import Matrix, Vector

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
OUT_DIR = os.path.join(ROOT, "Assets", "KareraSpec", "Resources", "Models")


def parse_args():
    argv = sys.argv[sys.argv.index("--") + 1:] if "--" in sys.argv else []
    p = argparse.ArgumentParser()
    p.add_argument("--src", required=True, help="civic_type_r.obj or its folder")
    p.add_argument("--id", required=True)
    p.add_argument("--length", type=float, default=4.56)
    p.add_argument("--out", default=None)
    p.add_argument("--no-decimate", action="store_true")
    return p.parse_args(argv)


def world_bounds(objs):
    bpy.context.view_layer.update()
    pts = []
    for ob in objs:
        pts += [ob.matrix_world @ v.co for v in ob.data.vertices]
    mn = Vector((min(p.x for p in pts), min(p.y for p in pts), min(p.z for p in pts)))
    mx = Vector((max(p.x for p in pts), max(p.y for p in pts), max(p.z for p in pts)))
    return mn, mx


def tri_count(ob):
    return sum(len(p.vertices) - 2 for p in ob.data.polygons)


def ob_materials(ob):
    return [s.material.name for s in ob.material_slots if s.material]


def tune_mat(mat, name, base, metallic, roughness, img=None):
    mat.name = name
    mat.use_nodes = True
    nt = mat.node_tree
    for n in list(nt.nodes):
        nt.nodes.remove(n)
    out = nt.nodes.new("ShaderNodeOutputMaterial")
    bs = nt.nodes.new("ShaderNodeBsdfPrincipled")
    nt.links.new(bs.outputs[0], out.inputs[0])
    bs.inputs["Base Color"].default_value = (base[0], base[1], base[2], 1.0)
    bs.inputs["Metallic"].default_value = metallic
    bs.inputs["Roughness"].default_value = roughness
    if img is not None:
        tex = nt.nodes.new("ShaderNodeTexImage")
        tex.image = img
        nt.links.new(tex.outputs["Color"], bs.inputs["Base Color"])
    mat.diffuse_color = (base[0], base[1], base[2], 1.0)
    mat.metallic = metallic
    mat.roughness = roughness


def decimate(ob, target_tris):
    tris = tri_count(ob)
    if tris <= target_tris:
        return tris
    ratio = max(0.002, target_tris / float(tris))
    bpy.ops.object.select_all(action="DESELECT")
    ob.select_set(True)
    bpy.context.view_layer.objects.active = ob
    mod = ob.modifiers.new("dec", "DECIMATE")
    mod.decimate_type = "COLLAPSE"
    mod.ratio = ratio
    mod.use_collapse_triangulate = True
    bpy.ops.object.modifier_apply(modifier=mod.name)
    return tri_count(ob)


def join_objects(objs, name):
    bpy.ops.object.select_all(action="DESELECT")
    for ob in objs:
        ob.select_set(True)
    bpy.context.view_layer.objects.active = objs[0]
    if len(objs) > 1:
        bpy.ops.object.join()
    joined = bpy.context.view_layer.objects.active
    joined.name = name
    joined.data.name = name
    return joined


def flatten_alpha(src, dst, bg):
    """Flatten an RGBA PNG over a solid colour (Unity renders FBX materials
    opaque, so alpha would otherwise show the hidden RGB)."""
    img = bpy.data.images.load(src, check_existing=False)
    px = list(img.pixels[:])
    for i in range(0, len(px), 4):
        a = px[i + 3]
        px[i] = px[i] * a + bg[0] * (1.0 - a)
        px[i + 1] = px[i + 1] * a + bg[1] * (1.0 - a)
        px[i + 2] = px[i + 2] * a + bg[2] * (1.0 - a)
        px[i + 3] = 1.0
    img.pixels[:] = px
    img.filepath_raw = dst
    img.file_format = "PNG"
    img.save()
    bpy.data.images.remove(img)


def main():
    args = parse_args()
    src = os.path.abspath(args.src)
    if os.path.isdir(src):
        found = []
        for dp, _dn, fns in os.walk(src):
            for fn in fns:
                if fn.lower().endswith(".obj"):
                    found.append(os.path.join(dp, fn))
        src = max(found, key=os.path.getsize)
    src_dir = os.path.dirname(src)
    tex_dir = os.path.join(src_dir, "textures")

    bpy.ops.wm.read_factory_settings(use_empty=True)
    bpy.ops.wm.obj_import(filepath=src, forward_axis="NEGATIVE_Z", up_axis="Y",
                          use_split_objects=True, use_split_groups=False)
    print(f"IMPORTED {src}")
    meshes = [o for o in bpy.data.objects if o.type == "MESH" and len(o.data.vertices) > 0]
    raw_tris = sum(tri_count(o) for o in meshes)
    print(f"MESHES {len(meshes)} raw tris={raw_tris}")

    for o in meshes:
        mw = o.matrix_world.copy()
        o.data.transform(mw)
        o.matrix_world = Matrix.Identity(4)
    bpy.context.view_layer.update()
    mn, mx = world_bounds(meshes)
    print(f"DIMS (source, baked Blender Z-up): X {mx.x - mn.x:.4f}  Y {mx.y - mn.y:.4f}  Z {mx.z - mn.z:.4f}")

    # ---- textures -> <id>.fbm ----
    os.makedirs(OUT_DIR, exist_ok=True)
    fbm_dir = os.path.join(OUT_DIR, f"{args.id}.fbm")
    if os.path.isdir(fbm_dir):
        shutil.rmtree(fbm_dir)
    os.makedirs(fbm_dir, exist_ok=True)
    tex_files = [
        ("badge.png", "badge.png"),
        ("brembo.png", "brembo.png"),
        ("carbon.png", "carbon.png"),
        ("engine.png", "engine.png"),
        ("grill1a.png", "grille.png"),
        ("interior.png", "interior.png"),
        ("interiorlights.png", "interior_lights.png"),
        ("vehiclelights.png", "lights.png"),
        ("vehiclelights_on.png", "lights_on.png"),
    ]
    for fn, _clean in tex_files:
        s = os.path.join(tex_dir, fn)
        if not os.path.isfile(s):
            raise SystemExit(f"texture missing: {s}")
        shutil.copyfile(s, os.path.join(fbm_dir, f"{args.id}_{fn.replace('vehiclelights', 'lights').replace('interiorlights', 'interior_lights').replace('grill1a', 'grille')}"))
    # flatten the two RGBA sheets whose transparent pixels are white:
    # brembo logo -> red caliper face, badge sheet -> dark neutral backing
    flatten_alpha(os.path.join(tex_dir, "brembo.png"),
                  os.path.join(fbm_dir, f"{args.id}_brembo.png"), (0.55, 0.03, 0.03))
    flatten_alpha(os.path.join(tex_dir, "badge.png"),
                  os.path.join(fbm_dir, f"{args.id}_badge.png"), (0.06, 0.06, 0.065))
    for fn in sorted(os.listdir(fbm_dir)):
        print(f"TEXTURE {fn} ({os.path.getsize(os.path.join(fbm_dir, fn))} bytes)")

    def load_tex(fn):
        im = bpy.data.images.load(os.path.join(fbm_dir, f"{args.id}_{fn}"), check_existing=False)
        im.name = f"{args.id}_{fn}"
        return im

    t_badge = load_tex("badge.png")
    t_brembo = load_tex("brembo.png")
    t_engine = load_tex("engine.png")
    t_interior = load_tex("interior.png")
    t_intlight = load_tex("interior_lights.png")
    t_lights = load_tex("lights.png")
    t_lights_on = load_tex("lights_on.png")

    roles = [
        ("FK8.Paint", "Paint_White", (1.0, 1.0, 1.0), 0.30, 0.25, None),
        ("FK8.Windshield", "Glass_Window", (0.04, 0.06, 0.09), 0.10, 0.08, None),
        ("FK8.Tire", "Wheel_Tyre", (0.035, 0.035, 0.038), 0.0, 0.75, None),
        ("FK8.BlackGloss", "Plastic_BlackGloss", (0.015, 0.015, 0.02), 0.15, 0.10, None),
        ("FK8.BlackMatt", "Plastic_BlackTrim", (0.03, 0.03, 0.035), 0.0, 0.55, None),
        ("FK8.Chrome", "Chrome_Trim", (0.72, 0.74, 0.77), 0.9, 0.20, None),
        ("FK8.Grille", "Plastic_Grille", (0.012, 0.012, 0.014), 0.0, 0.50, None),
        ("FK8.Carbon", "Plastic_Carbon", (0.025, 0.025, 0.028), 0.2, 0.25, None),
        ("FK8.Red", "Accent_Red", (0.72, 0.03, 0.04), 0.2, 0.30, None),
        ("FK8.RedGloss", "Brake_Caliper", (0.72, 0.03, 0.04), 0.40, 0.20, None),
        ("FK8.Brembo", "Brake_Caliper_Logo", (1.0, 1.0, 1.0), 0.20, 0.25, t_brembo),
        ("FK8.BrakeDisc", "Brake_Rotor", (0.55, 0.56, 0.58), 0.80, 0.35, None),
        ("FK8.Brown", "Interior_Brown", (0.20, 0.12, 0.07), 0.0, 0.60, None),
        ("FK8.Gray", "Plastic_Gray", (0.28, 0.29, 0.31), 0.2, 0.50, None),
        ("FK8.Badge", "Badge_Decal", (1.0, 1.0, 1.0), 0.30, 0.30, t_badge),
        ("FK8.Engine", "Engine_Decal", (1.0, 1.0, 1.0), 0.10, 0.50, t_engine),
        ("FK8.Interior", "Interior_Detail", (1.0, 1.0, 1.0), 0.0, 0.60, t_interior),
        ("FK8.Interiorlights", "Interior_Lights", (1.0, 1.0, 1.0), 0.0, 0.40, t_intlight),
        ("FK8.HeadlightGlass", "Lens_Clear", (1.0, 1.0, 1.0), 0.10, 0.10, t_lights),
        ("FK8.Headlight", "Lens_Headlight", (1.0, 1.0, 1.0), 0.10, 0.20, t_lights_on),
        ("FK8.HighBeam", "Lens_HighBeam", (1.0, 1.0, 1.0), 0.10, 0.20, t_lights_on),
        ("FK8.RunningLight", "Lens_Daylight", (1.0, 1.0, 1.0), 0.0, 0.20, t_lights_on),
        ("FK8.Signal.L", "Lens_Amber_L", (1.0, 1.0, 1.0), 0.0, 0.20, t_lights_on),
        ("FK8.Signal.R", "Lens_Amber_R", (1.0, 1.0, 1.0), 0.0, 0.20, t_lights_on),
        ("FK8.ReverseLight", "Lens_Reverse", (1.0, 1.0, 1.0), 0.0, 0.20, t_lights),
        ("FK8.Brakelight", "Lens_BrakeRed", (1.0, 1.0, 1.0), 0.0, 0.20, t_lights_on),
        ("FK8.Taillight", "Lens_TailRed", (1.0, 1.0, 1.0), 0.0, 0.20, t_lights_on),
    ]
    for old, new, base, met, rough, img in roles:
        m = bpy.data.materials.get(old)
        if m is None:
            print(f"MATERIAL MISSING {old}")
            continue
        tune_mat(m, new, base, met, rough, img)
        print(f"MAT {old} -> {new}")

    # ---- wheels: 4 "FK8.Wheel.*" objects, calipers "FK8.WheelBrake.*" -> Body ----
    meshes = [o for o in bpy.data.objects if o.type == "MESH" and len(o.data.vertices) > 0]
    wheel_objs = [o for o in meshes if o.name.startswith("FK8.Wheel.")]
    brake_objs = [o for o in meshes if o.name.startswith("FK8.WheelBrake.")]
    body_objs = [o for o in meshes if o not in wheel_objs and o not in brake_objs]
    print(f"WHEEL OBJECTS {len(wheel_objs)} BRAKE OBJECTS {len(brake_objs)} BODY OBJECTS {len(body_objs)}")
    amn, amx = world_bounds(meshes)
    cx = (amn.x + amx.x) * 0.5
    cy = (amn.y + amx.y) * 0.5

    wheels = []
    for o in wheel_objs:
        bmn, bmx = world_bounds([o])
        c = (bmn + bmx) * 0.5
        key = ("F" if c.y < cy else "R") + ("L" if c.x > cx else "R")
        # split the wheel by material so each role gets its own budget
        before = set(bpy.data.objects)
        if len(o.material_slots) > 1:
            bpy.ops.object.select_all(action="DESELECT")
            o.select_set(True)
            bpy.context.view_layer.objects.active = o
            bpy.ops.object.mode_set(mode="EDIT")
            bpy.ops.mesh.select_all(action="SELECT")
            bpy.ops.mesh.separate(type="MATERIAL")
            bpy.ops.object.mode_set(mode="OBJECT")
        # collect the parts of this wheel (the source object + newly split pieces);
        # robust against Blender's numeric name suffixes
        parts = [o] + [p for p in bpy.data.objects if p.type == "MESH" and p not in before]
        print(f"  corner {key}: parts={len(parts)} " + ",".join(sorted(set(" ".join(ob_materials(p)) for p in parts))))
        if not args.no_decimate:
            for p in parts:
                mats = " ".join(ob_materials(p))
                if "Wheel_Tyre" in mats:
                    decimate(p, 8000)
                elif "Plastic_BlackGloss" in mats:
                    decimate(p, 2600)
                elif "Brake_Rotor" in mats:
                    decimate(p, 1200)
        wmn, wmx = world_bounds(parts)
        wc = (wmn + wmx) * 0.5
        w = join_objects(parts, f"Wheel_{key}")
        w.data.transform(Matrix.Translation(-wc))
        w.matrix_world = Matrix.Translation(wc)
        wheels.append(w)
        hl = abs(wmx.x - wc.x)
        print(f"  Wheel_{key}: tris={tri_count(w)} centre=({wc.x:.4f},{wc.y:.4f},{wc.z:.4f}) "
              f"halfW={hl:.4f} r={(wmx.z - wmn.z) * 0.5:.4f} outer={abs(wc.x) + hl:.4f}")

    # ---- body (with calipers) ----
    body_parts = body_objs + brake_objs
    if not args.no_decimate:
        for o in body_parts:
            t = tri_count(o)
            if t > 6000:
                decimate(o, max(3500, int(round(t * 0.45))))
    body_parts.sort(key=lambda o: -tri_count(o))
    body = join_objects(body_parts, "Body")
    print(f"BODY joined: {len(body_parts)} pieces, tris={tri_count(body)}")

    # ---- scale to real length (Blender Y), ground (min Z -> 0), centre X/Y ----
    meshes = [body] + wheels
    mn, mx = world_bounds(meshes)
    s = args.length / (mx.y - mn.y)
    for ob in meshes:
        ob.matrix_world = Matrix.Scale(s, 4) @ ob.matrix_world
    bpy.context.view_layer.update()
    mn, mx = world_bounds(meshes)
    shift = Vector((-(mn.x + mx.x) * 0.5, -(mn.y + mx.y) * 0.5, -mn.z))
    for ob in meshes:
        ob.matrix_world = Matrix.Translation(shift) @ ob.matrix_world
    bpy.context.view_layer.update()
    for ob in meshes:
        bpy.ops.object.select_all(action="DESELECT")
        ob.select_set(True)
        bpy.context.view_layer.objects.active = ob
        bpy.ops.object.transform_apply(location=False, rotation=True, scale=True)

    print(f"SCALED x{s:.4f} to length {args.length} m")
    mn, mx = world_bounds(meshes)
    print(f"FINAL DIMS (m): X {mx.x - mn.x:.2f}  Y {mx.y - mn.y:.2f}  Z {mx.z - mn.z:.2f}")
    total = 0
    for ob in meshes:
        omn, omx = world_bounds([ob])
        org = ob.matrix_world.translation
        tr = tri_count(ob)
        total += tr
        print(f"  NODE {ob.name}: tris={tr} min=({omn.x:.2f},{omn.y:.2f},{omn.z:.2f}) "
              f"max=({omx.x:.2f},{omx.y:.2f},{omx.z:.2f}) origin=({org.x:.2f},{org.y:.2f},{org.z:.2f})")
    print(f"TOTAL TRIS {total}")
    print("WHEEL PROFILE INPUTS (factory scales by 0.85):")
    for ob in sorted(wheels, key=lambda o: o.name):
        omn, omx = world_bounds([ob])
        c = (omn + omx) * 0.5
        print(f"  {ob.name}: centreX={c.x:.3f} halfW={(omx.x - omn.x) * 0.5:.3f} "
              f"radius={(omx.z - omn.z) * 0.5:.3f} outer={abs(c.x) + (omx.x - omn.x) * 0.5:.3f} y={c.z:.3f}")
    wmn, wmx = world_bounds(wheels)
    band = 0.0
    ctrx = (mn.x + mx.x) * 0.5
    for v in body.data.vertices:
        p = body.matrix_world @ v.co
        if wmn.z <= p.z <= wmx.z:
            band = max(band, abs(p.x - ctrx))
    print(f"BODY MAX |x| IN WHEEL BAND (from centre): {band:.3f}")
    # drop images that belong to the raw source (materials point at -fbm copies)
    for img in list(bpy.data.images):
        fp = os.path.abspath(bpy.path.abspath(img.filepath)) if img.filepath else ""
        if not fp.startswith(os.path.abspath(fbm_dir)):
            bpy.data.images.remove(img)
    print("MATERIALS:", sorted(m.name for m in bpy.data.materials if m.users > 0))
    print("IMAGES:", sorted(i.name for i in bpy.data.images if i.source == "FILE"))

    dst = os.path.abspath(args.out if args.out else os.path.join(OUT_DIR, f"{args.id}.fbx"))
    bpy.ops.export_scene.fbx(
        filepath=dst,
        use_selection=False,
        apply_unit_scale=True,
        axis_forward="-Z",
        axis_up="Y",
        object_types={"MESH"},
        mesh_smooth_type="OFF",
        bake_anim=False,
        path_mode="RELATIVE",
        embed_textures=False,
        bake_space_transform=True,
    )
    print(f"EXPORTED {dst} ({os.path.getsize(dst)} bytes)")


main()
