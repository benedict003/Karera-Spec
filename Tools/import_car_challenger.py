"""Convert the Dodge Challenger OBJ pack into a Unity-ready FBX.

Run (Blender 5.x):
  blender --background --factory-startup --python Tools/import_car_challenger.py -- \
      --src Models/sources/challenger/Challenger.obj --id challenger --length 5.03

Pack facts (analyzed from Downloads Challenger.obj + challenger_texture.rar):
- Blender 2.93 OBJ export (Y-up, front +Z, left = +X, right-handed), 62
  objects, 477,748 verts, 950,514 tris, no MTL in Downloads (a rebuilt
  Challenger.mtl sits next to the OBJ in Models/sources/challenger/).
- Challenger body with steering-wheel-on-left layout: headlights at +Z,
  taillights at -Z; mirrors and both flanks symmetric around x = -0.141.
- 16 wheel objects named "Volkswagen_Touareg_Hybrid_Wheel_OBJ.*": four
  corners, each made of four heavy objects:
    rim (wire_224198087 + wire_008061138)   60,084 tris  -> decimated
    caliper bracket (wire_148177027)       60,336 tris  -> moves to Body
    brake discs (disk)                     14,202 tris  -> decimated
    tyre (tire)                            17,000 tris  -> decimated
    lug nuts / hub (blackbody)              4,540 tris  -> decimated
  Wheel centres: FL (+X front) - FR (-X front) - RL - RR, r = 0.373 m,
  half width 0.140 m, outer face 0.981 m from the car centreline.
- Textures in challenger_texture.rar: textures/sidewall.png (2000x2000 tyre
  sidewall "PROXES T1 Sport / TOYO") -> tire material, and
  textures/brake disk-2.jpg (800x800 brushed rotor face) -> disk material.
  Rim/caliper/body use plain PBR colours.
- The raw 950k-tri mesh is far too heavy for 60 FPS on Intel UHD, so the
  script decimates with Blender's Collapse decimator (same budget idea as
  the other car packs: ~200k tris total): rim 60k -> 8.5k, tyre 17k ->
  4.8k, discs 14.2k -> 2.4k, hub 4.5k -> 0.6k per corner; every body piece
  over 6k tris -> 25% (min 2.5k).
- Materials renamed for CarVisualFactory / cleaned to plain PBR materials:
    greenbody          -> Paint_White (garage custom paint)
    blackbody          -> Plastic_BlackGloss
    plastic            -> Plastic_BlackTrim
    chrome             -> Chrome_Trim
    glass              -> Lens_Clear (headlight cover)
    windows            -> Glass_Window (dark tinted glass)
    headlights         -> Lens_Headlight
    daylights          -> Lens_Daylight
    taillights         -> Lens_TailRed
    orange_glasses     -> Stripe_Orange (full-length side stripe)
    tire               -> Wheel_Tyre (sidewall texture)
    disk               -> Brake_Rotor (rotor texture)
    wire_224198087.001 -> Wheel_Rim_Alloy
    wire_008061138.001 -> Wheel_ValveStem
    wire_148177027.001 -> Brake_Caliper (red calipers, on Body)
  The two textures are copied to <id>.fbm/ next to the FBX and referenced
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
WHEEL_PREFIX = "Volkswagen_Touareg_Hybrid_Wheel_OBJ"
TEX_TYRE = "sidewall.png"
TEX_DISK = "brake disk-2.jpg"


def parse_args():
    argv = sys.argv[sys.argv.index("--") + 1:] if "--" in sys.argv else []
    p = argparse.ArgumentParser()
    p.add_argument("--src", required=True, help="Challenger.obj or its folder")
    p.add_argument("--id", required=True)
    p.add_argument("--length", type=float, default=5.03)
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


def main():
    args = parse_args()
    src = os.path.abspath(args.src)
    if os.path.isdir(src):
        objs_found = []
        for dp, _dn, fns in os.walk(src):
            for fn in fns:
                if fn.lower().endswith(".obj"):
                    objs_found.append(os.path.join(dp, fn))
        src = max(objs_found, key=os.path.getsize)
    src_dir = os.path.dirname(src)

    bpy.ops.wm.read_factory_settings(use_empty=True)
    bpy.ops.wm.obj_import(filepath=src, forward_axis="NEGATIVE_Z", up_axis="Y",
                          use_split_objects=True, use_split_groups=False)
    print(f"IMPORTED {src}")
    meshes = [o for o in bpy.data.objects if o.type == "MESH" and len(o.data.vertices) > 0]
    raw_tris = sum(tri_count(o) for o in meshes)
    smooth = sum(1 for o in meshes for p in o.data.polygons if p.use_smooth)
    print(f"MESHES {len(meshes)} raw tris={raw_tris} smooth polys={smooth}")

    # Bake world transforms (axis conversion lives on the object matrices).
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
    tex_dir = os.path.join(src_dir, "textures")

    def stage_tex(fn, dst_name):
        s = os.path.join(tex_dir, fn)
        if not os.path.isfile(s):
            raise SystemExit(f"texture missing: {s}")
        d = os.path.join(fbm_dir, dst_name)
        # copy the pack texture as-is (PNG stays PNG, JPG stays JPG) like rx7.fbm
        shutil.copyfile(s, d)
        img = bpy.data.images.load(d, check_existing=False)
        img.name = dst_name
        print(f"TEXTURE {fn} -> {d} ({os.path.getsize(d)} bytes)")
        return img

    tyre_img = stage_tex(TEX_TYRE, f"{args.id}_tyre_sidewall.png")
    disk_img = stage_tex(TEX_DISK, f"{args.id}_brake_disk.jpg")

    # ---- materials ----
    roles = [
        ("headlights", "Lens_Headlight", (0.85, 0.87, 0.90), 0.15, 0.15, None),
        ("glass", "Lens_Clear", (0.82, 0.86, 0.90), 0.0, 0.06, None),
        ("plastic", "Plastic_BlackTrim", (0.035, 0.035, 0.04), 0.0, 0.45, None),
        ("daylights", "Lens_Daylight", (0.95, 0.95, 0.92), 0.0, 0.15, None),
        ("chrome", "Chrome_Trim", (0.72, 0.74, 0.77), 0.9, 0.20, None),
        ("blackbody", "Plastic_BlackGloss", (0.02, 0.02, 0.025), 0.0, 0.10, None),
        ("greenbody", "Paint_White", (1.0, 0.35, 0.08), 0.35, 0.28, None),
        ("taillights", "Lens_TailRed", (0.75, 0.04, 0.03), 0.0, 0.25, None),
        ("windows", "Glass_Window", (0.04, 0.06, 0.09), 0.10, 0.08, None),
        ("orange_glasses", "Stripe_Orange", (0.92, 0.38, 0.04), 0.25, 0.30, None),
        ("wire_224198087.001", "Wheel_Rim_Alloy", (0.62, 0.64, 0.67), 0.88, 0.25, None),
        ("wire_008061138.001", "Wheel_ValveStem", (0.05, 0.05, 0.055), 0.30, 0.50, None),
        ("wire_148177027.001", "Brake_Caliper", (0.55, 0.04, 0.04), 0.40, 0.30, None),
        ("disk", "Brake_Rotor", (0.72, 0.73, 0.75), 0.70, 0.35, disk_img),
        ("tire", "Wheel_Tyre", (0.80, 0.80, 0.80), 0.0, 0.50, tyre_img),
    ]
    for old, new, base, met, rough, img in roles:
        m = bpy.data.materials.get(old)
        if m is None:
            print(f"MATERIAL MISSING {old}")
            continue
        tune_mat(m, new, base, met, rough, img)
        print(f"MAT {old} -> {new}")

    # ---- wheel corners ----
    meshes = [o for o in bpy.data.objects if o.type == "MESH" and len(o.data.vertices) > 0]
    # Each corner's rim, valve stem and brake caliper share ONE OBJ object
    # (three materials); split by material so each role gets its own budget
    # and the caliper can move to the Body.
    for o in [o for o in meshes if o.name.startswith(WHEEL_PREFIX) and len(o.material_slots) > 1]:
        bpy.ops.object.select_all(action="DESELECT")
        o.select_set(True)
        bpy.context.view_layer.objects.active = o
        bpy.ops.object.mode_set(mode="EDIT")
        bpy.ops.mesh.select_all(action="SELECT")
        bpy.ops.mesh.separate(type="MATERIAL")
        bpy.ops.object.mode_set(mode="OBJECT")
    meshes = [o for o in bpy.data.objects if o.type == "MESH" and len(o.data.vertices) > 0]
    wheel_objs = [o for o in meshes if o.name.startswith(WHEEL_PREFIX)]
    body_objs = [o for o in meshes if not o.name.startswith(WHEEL_PREFIX)]
    print(f"WHEEL OBJECTS {len(wheel_objs)} BODY OBJECTS {len(body_objs)}")
    amn, amx = world_bounds(meshes)
    cx = (amn.x + amx.x) * 0.5
    cy = (amn.y + amx.y) * 0.5

    corners = {"FL": [], "FR": [], "RL": [], "RR": []}
    for o in wheel_objs:
        bmn, bmx = world_bounds([o])
        c = (bmn + bmx) * 0.5
        key = ("F" if c.y < cy else "R") + ("L" if c.x > cx else "R")
        corners[key].append(o)
    # +X = car left in Blender Z-up front -Y (same as trueno/rx7fc), front = -Y.
    calipers = []
    wheel_targets = [
        ("rim", 8500), ("tire", 4800), ("disk", 2400), ("hub", 600), ("caliper", 1400),
    ]
    wheels = []
    for key in ("FL", "FR", "RL", "RR"):
        parts = corners[key]
        if not parts:
            raise SystemExit(f"corner {key} has no objects")
        rim, tire, disk, hub, cal = [], [], [], [], []
        for o in parts:
            # classify on the TUNED material names (materials were renamed above)
            mats = " ".join(ob_materials(o))
            if "Brake_Caliper" in mats:
                cal.append(o)
            elif "Wheel_Tyre" in mats:
                tire.append(o)
            elif "Brake_Rotor" in mats:
                disk.append(o)
            elif "Wheel_Rim_Alloy" in mats or "Wheel_ValveStem" in mats:
                rim.append(o)
            else:
                hub.append(o)
        print(f"  corner {key}: rim={len(rim)} tire={len(tire)} disk={len(disk)} hub={len(hub)} caliper={len(cal)}")
        if not args.no_decimate:
            for grp, tgt in ((rim, 8500), (tire, 4800), (disk, 2400), (hub, 600), (cal, 1400)):
                if len(grp) == 1:
                    decimate(grp[0], tgt)
                elif grp:
                    # decimate the big piece of the group; keep tiny bits
                    grp.sort(key=lambda o: -tri_count(o))
                    decimate(grp[0], max(200, tgt - (len(grp) - 1) * 200))
        # calipers stay with the body (they must not spin with the wheel)
        calipers.extend(cal)
        wparts = rim + tire + disk + hub
        wmn, wmx = world_bounds(wparts)
        wc = (wmn + wmx) * 0.5
        w = join_objects(wparts, f"Wheel_{key}")
        w.data.transform(Matrix.Translation(-wc))
        w.matrix_world = Matrix.Translation(wc)
        wheels.append(w)
        hl = abs(wmx.x - wc.x)
        print(f"  Wheel_{key}: tris={tri_count(w)} centre=({wc.x:.4f},{wc.y:.4f},{wc.z:.4f}) "
              f"halfW={hl:.4f} r={(wmx.z - wmn.z) * 0.5:.4f} outer={abs(wc.x) + hl:.4f}")

    # ---- body (with calipers) ----
    body_parts = body_objs + calipers
    if not args.no_decimate:
        for o in body_parts:
            t = tri_count(o)
            if t > 6000:
                decimate(o, max(2500, int(round(t * 0.25))))
    body_parts.sort(key=lambda o: -tri_count(o))
    body = join_objects(body_parts, "Body")
    print(f"BODY joined: {len(body_parts)} pieces, tris={tri_count(body)}")

    # smooth shading: keep whatever the OBJ importer set; enable if none
    any_smooth = any(p.use_smooth for o in [body] + wheels for p in o.data.polygons)
    if not any_smooth:
        for o in [body] + wheels:
            for p in o.data.polygons:
                p.use_smooth = True
        print("SHADING: enabled smooth on all polygons")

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
    # body max |x| inside the wheel height band (CarVisualFactory.BodyHalfWidthBetween)
    wmn, wmx = world_bounds(wheels)
    band = 0.0
    for v in body.data.vertices:
        p = body.matrix_world @ v.co
        if wmn.z <= p.z <= wmx.z:
            # distance from body centreline
            band = max(band, abs(p.x - ((mn.x + mx.x) * 0.5)))
    print(f"BODY MAX |x| IN WHEEL BAND (from centre): {band:.3f}")
    print("MATERIALS:", sorted(m.name for m in bpy.data.materials if m.users > 0))
    print("IMAGES:", sorted(i.name for i in bpy.data.images if i.source == "FILE"))

    # drop the raw MTL images (materials now point at the clean -fbm copies)
    for img in list(bpy.data.images):
        fp = os.path.abspath(bpy.path.abspath(img.filepath)) if img.filepath else ""
        if not fp.startswith(os.path.abspath(fbm_dir)):
            bpy.data.images.remove(img)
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
