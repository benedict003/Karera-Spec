"""Convert a Forza-style car FBX pack (zip/folder) into a Unity-ready FBX.

Run (Blender 4.2+ / 5.x):
  blender --background --factory-startup --python Tools/import_car_fbx.py -- \
      --src "Models/sources/1998-subaru-impreza-22b-sti.zip" --id impreza22b --length 4.39

Sibling of Tools/import_car_obj.py for packs that already ship an FBX with
per-part nodes (Forza exports: LOD_A_TYRE_*, LOD_A_WHEEL_*, LOD_A_ROTOR_*,
LOD_A_BRAKE_CALIPER_*, body panels, glass, interior, all in one FBX):
- Unzips --src (nested zips too) and imports the largest .fbx.
- Detects the height axis (smallest extent) and the front (the FRONTBUMPER
  node vs the REARBUMPER node); rotates so the front is Blender -Y (Unity +Z).
- Wheel parts (name or material: tyre/tire, wheel (not STEERING_WHEEL), rim,
  rotor, excluding INT_ interior) are grouped per corner by bbox centre and
  joined into Wheel_FL / Wheel_FR / Wheel_RL / Wheel_RR with the origin at the
  wheel centre (spin axis = car-local X after export). Brake calipers and the
  rest join into one Body mesh.
- Renames pack materials so CarVisualFactory picks them up: --paint-mat (body
  colour, default ext) -> Paint_White, --rim-mat (default wheel) ->
  Wheel_Rim_Alloy; glass (windows/glass_*) and tyre (tyre/tire) names already
  match the factory's glass/tyre tuning.
- Rescales uniformly to the real length (--length, metres), grounds the tyres
  at Y=0 and centres the car on X/Z; bakes rotation/scale into the meshes.
- Exports FBX with embedded textures (Unity extracts to <id>.fbm/).
"""
import argparse
import os
import shutil
import sys
import tempfile
import zipfile

import bpy
from mathutils import Matrix, Vector

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
OUT_DIR = os.path.join(ROOT, "Assets", "KareraSpec", "Resources", "Models")
WHEEL_WORDS = ("wheel", "tyre", "tire", "rim", "rotor")


def parse_args():
    argv = sys.argv[sys.argv.index("--") + 1:] if "--" in sys.argv else []
    p = argparse.ArgumentParser()
    p.add_argument("--src", required=True)
    p.add_argument("--id", required=True)
    p.add_argument("--length", type=float, default=None)
    p.add_argument("--paint-mat", default="ext",
                   help="comma-separated source material name(s) for body paint ('' to skip)")
    p.add_argument("--rim-mat", default="wheel",
                   help="comma-separated source material name(s) for the wheel rim ('' to skip)")
    p.add_argument("--glass-mat", default="",
                   help="comma-separated source material name(s) for the window glass (renamed Glass_Window, dark tinted)")
    p.add_argument("--out", default=None)
    return p.parse_args(argv)


def stage_src(src):
    src = os.path.abspath(src)
    if os.path.isdir(src):
        return src, None
    tmp = tempfile.mkdtemp(prefix="carpackfbx_")
    with zipfile.ZipFile(src) as z:
        z.extractall(tmp)
    # Nested zips one level down (packs wrap source/<name>.zip + textures/).
    for dirpath, _dirnames, filenames in os.walk(tmp):
        for fn in filenames:
            if fn.lower().endswith(".zip"):
                inner = os.path.join(dirpath, fn)
                try:
                    with zipfile.ZipFile(inner) as z:
                        z.extractall(os.path.join(dirpath, "_inner_" + os.path.splitext(fn)[0]))
                except zipfile.BadZipFile:
                    pass
    return tmp, tmp


def pick_fbx(folder):
    found = []
    for dirpath, _dirnames, filenames in os.walk(folder):
        for fn in filenames:
            if fn.lower().endswith(".fbx"):
                found.append(os.path.join(dirpath, fn))
    if not found:
        raise SystemExit(f"no .fbx found under {folder}")
    return max(found, key=os.path.getsize)


def world_bounds(objs):
    bpy.context.view_layer.update()
    pts = []
    for ob in objs:
        if ob.type != "MESH":
            continue
        pts += [ob.matrix_world @ v.co for v in ob.data.vertices]
    if not pts:
        raise SystemExit("no mesh vertices")
    mn = Vector((min(p.x for p in pts), min(p.y for p in pts), min(p.z for p in pts)))
    mx = Vector((max(p.x for p in pts), max(p.y for p in pts), max(p.z for p in pts)))
    return mn, mx


def warp(objs, m):
    for ob in objs:
        if ob.parent is None:
            ob.matrix_world = m @ ob.matrix_world
    bpy.context.view_layer.update()


def is_wheel_part(ob):
    n = ob.name.lower()
    if "steering_wheel" in n or "_int_" in n or n.startswith("int_"):
        return False
    words = n
    for slot in ob.material_slots:
        if slot.material:
            words += " " + slot.material.name.lower()
    return any(w in words for w in WHEEL_WORDS)


def main():
    args = parse_args()
    folder, tmp = stage_src(args.src)
    fbx_path = pick_fbx(folder)
    bpy.ops.object.select_all(action="SELECT")
    bpy.ops.object.delete(use_global=False)
    bpy.ops.import_scene.fbx(filepath=fbx_path)
    # Textures as plain project files in Assets/.../Models/<id>.fbm/ with clean
    # single-extension names: the pack textures are "*.etc.png" and Unity did
    # not extract the FBX's embedded copies (no <id>.fbm folder -> textured
    # parts imported white). The FBX now references <id>.fbm/<clean>.png
    # relative to itself (same layout as the Trueno's trueno.fbm), so Unity
    # imports the PNGs as texture assets and links them to the materials.
    os.makedirs(OUT_DIR, exist_ok=True)
    fbm_dir = os.path.join(OUT_DIR, f"{args.id}.fbm")
    os.makedirs(fbm_dir, exist_ok=True)
    for img in list(bpy.data.images):
        if img.source != "FILE":
            continue
        src_path = bpy.path.abspath(img.filepath) if img.filepath else ""
        base = os.path.basename(src_path.replace("\\", "/"))
        if not base:
            base = img.name + ".png"
        if base.lower().endswith(".etc.png"):
            base = base[:-8] + ".png"
        base = "".join(ch if (ch.isalnum() or ch in "._-") else "_" for ch in base)
        dst_path = os.path.join(fbm_dir, base)
        try:
            img.filepath_raw = dst_path
            img.file_format = "PNG"
            img.save()
            img.name = os.path.splitext(base)[0]
        except RuntimeError as e:
            print(f"IMG save failed for {base}: {e}")
    print(f"TEXTURES: wrote {len(os.listdir(fbm_dir))} file(s) to {fbm_dir}")
    bpy.context.view_layer.update()
    meshes = [o for o in bpy.data.objects if o.type == "MESH" and len(o.data.vertices) > 0]
    print(f"IMPORTED {len(meshes)} meshes from {fbx_path}")

    mn, mx = world_bounds(meshes)
    dims = mx - mn
    # Height = smallest extent; length = the larger of the two other axes.
    axes = [0, 1, 2]
    up = min(axes, key=lambda i: dims[i])
    horiz = [i for i in axes if i != up]
    length_axis = max(horiz, key=lambda i: dims[i])
    if up != 2:
        raise SystemExit(f"unexpected height axis {up} (dims {dims}); add handling for this pack")
    if length_axis != 1:
        raise SystemExit(f"unexpected length axis {length_axis} (dims {dims}); add handling for this pack")
    print(f"DIMS (source): X {dims.x:.4f}  Y {dims.y:.4f}  Z {dims.z:.4f}")

    # Front = side where the FRONTBUMPER node sits vs the REARBUMPER node;
    # rigged packs (Armature + bone-named empties like "Tire Front L") have no
    # bumper nodes, so fall back to the FRONT/REAR wheel nodes.
    def centre_of_name(part):
        obs = [o for o in meshes if part in o.name.lower()]
        if not obs:
            return None
        bmn, bmx = world_bounds(obs)
        return (bmn + bmx) * 0.5
    c_front = centre_of_name("frontbumper") or centre_of_name("front_bumper")
    c_rear = centre_of_name("rearbumper") or centre_of_name("rear_bumper")

    def name_chain(o):
        s = o.name.lower()
        p = o.parent
        while p is not None:
            s += " " + p.name.lower()
            p = p.parent
        return s
    if c_front is None or c_rear is None:
        axis_words = ("tire", "tyre", "wheel", "axle", "rim")
        front_obs = [o for o in meshes if "front" in name_chain(o) and any(w in name_chain(o) for w in axis_words)]
        rear_obs = [o for o in meshes if "rear" in name_chain(o) and any(w in name_chain(o) for w in axis_words)]
        if front_obs and rear_obs:
            fbmn, fbmx = world_bounds(front_obs)
            rbmn, rbmx = world_bounds(rear_obs)
            cf = (fbmn + fbmx) * 0.5
            cr = (rbmn + rbmx) * 0.5
            c_front, c_rear = cf, cr
            print("FRONT: from FRONT/REAR wheel nodes")
    if c_front is not None and c_rear is not None:
        front_sign = 1 if c_front.y > c_rear.y else -1
    else:
        front_sign = -1
        print("FRONT: no bumper anchors; assuming front at -Y")

    # Rigged packs: drop the Armature / bone empties / zero-vertex helper meshes
    # and keep every real mesh at its rest world transform.
    removed = 0
    for o in list(bpy.data.objects):
        if o in meshes:
            continue
        if o.name.lower() in ("armature",):
            pass
        bpy.data.objects.remove(o, do_unlink=True)
        removed += 1
    for o in meshes:
        mw = o.matrix_world.copy()
        o.parent = None
        o.matrix_world = mw
        o.modifiers.clear()
    bpy.context.view_layer.update()
    if removed:
        print(f"RIG: removed {removed} non-body helper objects (armature/empties/0-vert meshes)")
    if front_sign > 0:
        c = Vector(((mn.x + mx.x) * 0.5, (mn.y + mx.y) * 0.5, 0.0))
        warp(meshes, Matrix.Translation(c) @ Matrix.Rotation(3.141592653589793, 4, "Z") @ Matrix.Translation(-c))
        print("FRONT: rotated 180 deg around Z (front was at +Y)")
    else:
        print("FRONT: already at -Y (Unity +Z)")

    mn, mx = world_bounds(meshes)
    cx, cy = (mn.x + mx.x) * 0.5, (mn.y + mx.y) * 0.5

    # Group wheel parts per corner: front = -Y, left = +X in Blender (left
    # becomes Unity -X after export, matching the factory's FL = -X).
    groups = {"FL": [], "FR": [], "RL": [], "RR": []}
    for o in meshes:
        if not is_wheel_part(o):
            continue
        omn, omx = world_bounds([o])
        p = (omn + omx) * 0.5
        key = ("R" if p.y > cy else "F") + ("L" if p.x > cx else "R")
        groups[key].append(o)
    # A wheel part must be wheel-sized, not a trim panel that shares a material.
    car_len = mx.y - mn.y
    for key in groups:
        keep = []
        for o in groups[key]:
            omn, omx = world_bounds([o])
            if max(omx.x - omn.x, omx.y - omn.y, omx.z - omn.z) <= 0.40 * car_len:
                keep.append(o)
        groups[key] = keep
    print("WHEELS:", {k: [o.name for o in v] for k, v in groups.items()})

    for key in ("FL", "FR", "RL", "RR"):
        obs = groups[key]
        if not obs:
            raise SystemExit(f"corner {key} has no wheel parts")
        bpy.ops.object.select_all(action="DESELECT")
        obs_sorted = sorted(obs, key=lambda o: -len(o.data.polygons))
        for ob in obs_sorted:
            ob.select_set(True)
        bpy.context.view_layer.objects.active = obs_sorted[0]
        if len(obs_sorted) > 1:
            bpy.ops.object.join()
        ob = bpy.context.view_layer.objects.active
        # Origin at the wheel (tyre) centre: union bbox of the corner parts.
        wmn, wmx = world_bounds([ob])
        wc = (wmn + wmx) * 0.5
        mw = ob.matrix_world.copy()
        lc = mw.inverted() @ wc
        ob.data.transform(Matrix.Translation(-lc))
        ob.matrix_world.translation = wc
        ob.name = f"Wheel_{key}"
        ob.data.name = f"Wheel_{key}"
        print(f"  {ob.name}: verts={len(ob.data.vertices)} centre=({wc.x:.4f},{wc.y:.4f},{wc.z:.4f})")

    body_parts = [o for o in bpy.data.objects if o.type == "MESH" and not o.name.startswith("Wheel_")]
    bpy.ops.object.select_all(action="DESELECT")
    parts_sorted = sorted(body_parts, key=lambda o: -len(o.data.polygons))
    for ob in parts_sorted:
        ob.select_set(True)
    bpy.context.view_layer.objects.active = parts_sorted[0]
    if len(parts_sorted) > 1:
        bpy.ops.object.join()
    body = bpy.context.view_layer.objects.active
    body.name = "Body"
    body.data.name = "Body"
    print(f"BODY joined: {len(parts_sorted)} pieces, verts={len(body.data.vertices)}")

    # Material renames for CarVisualFactory (paint + rim tuning).
    if args.paint_mat:
        for nm in [s.strip() for s in args.paint_mat.split(",") if s.strip()]:
            for mat in bpy.data.materials:
                if mat.name == nm:
                    mat.name = "Paint_White"
                    print(f"PAINT MATERIAL {nm} -> Paint_White")
    if args.rim_mat:
        for nm in [s.strip() for s in args.rim_mat.split(",") if s.strip()]:
            for mat in bpy.data.materials:
                if mat.name == nm:
                    mat.name = "Wheel_Rim_Alloy"
                    print(f"RIM MATERIAL {nm} -> Wheel_Rim_Alloy")
    # Window glass: the factory turns materials whose name contains
    # "glass"/"window" into dark mirror glass, so the windows must be named
    # Glass_Window / Glass_* while lamp lenses must NOT: lens materials keep
    # their own tinted colours and get their "glass" word renamed to "lens".
    glass_names = [s.strip() for s in args.glass_mat.split(",") if s.strip()]
    if not glass_names and bpy.data.materials.get("windiws") is not None:
        glass_names = ["windiws"]
    win = None
    for nm in glass_names:
        m = bpy.data.materials.get(nm)
        if m is not None:
            m.name = "Glass_Window"
            win = m
            print(f"GLASS MATERIAL {nm} -> Glass_Window")
    if win is not None:
        # Dark tinted semi-transparent glass (the factory adds the mirror look).
        bs = win.node_tree.nodes.get("Principled BSDF") if win.use_nodes and win.node_tree else None
        if bs is not None:
            bs.inputs["Base Color"].default_value = (0.04, 0.06, 0.09, 1.0)
            bs.inputs["Alpha"].default_value = 0.45
            bs.inputs["Roughness"].default_value = 0.08
        win.diffuse_color = (0.04, 0.06, 0.09, 0.45)
    for m in bpy.data.materials:
        ln = m.name.lower()
        if "glass" in ln and m is not win and "window" not in ln:
            m.name = m.name.replace("glass", "lens").replace("Glass", "Lens")
            print(f"LENS MATERIAL -> {m.name}")
    # FBX material colour comes from the viewport diffuse colour, not the
    # shader node: copy every Principled base colour into it so untextured
    # parts (glass, black trim) do not import as white in Unity.
    for m in bpy.data.materials:
        if m.use_nodes and m.node_tree:
            bs = m.node_tree.nodes.get("Principled BSDF")
            if bs is not None:
                bc = bs.inputs["Base Color"].default_value
                m.diffuse_color = (bc[0], bc[1], bc[2], bc[3])
                m.metallic = bs.inputs["Metallic"].default_value
                m.roughness = bs.inputs["Roughness"].default_value

    # Apply transforms (rotation/scale) so world coords == mesh data + origin.
    for ob in [o for o in bpy.data.objects if o.type == "MESH"]:
        bpy.ops.object.select_all(action="DESELECT")
        ob.select_set(True)
        bpy.context.view_layer.objects.active = ob
        bpy.ops.object.transform_apply(location=False, rotation=True, scale=True)

    meshes = [o for o in bpy.data.objects if o.type == "MESH"]
    mn, mx = world_bounds(meshes)
    if args.length:
        s = args.length / (mx.y - mn.y)
        warp(meshes, Matrix.Scale(s, 4))
        print(f"SCALED x{s:.4f} to length {args.length} m")
    mn, mx = world_bounds(meshes)
    # Ground (min Z -> 0) and centre on X/Y (Blender Z-up, front -Y).
    warp(meshes, Matrix.Translation(Vector((-(mn.x + mx.x) * 0.5, -(mn.y + mx.y) * 0.5, -mn.z))))
    for ob in meshes:
        bpy.ops.object.select_all(action="DESELECT")
        ob.select_set(True)
        bpy.context.view_layer.objects.active = ob
        bpy.ops.object.transform_apply(location=False, rotation=True, scale=True)

    mn, mx = world_bounds(meshes)
    print(f"FINAL DIMS (m): X {mx.x - mn.x:.2f}  Y {mx.y - mn.y:.2f}  Z {mx.z - mn.z:.2f}")
    for ob in sorted(meshes, key=lambda o: o.name):
        omn, omx = world_bounds([ob])
        print(f"  NODE {ob.name}: polys={len(ob.data.polygons)} "
              f"min=({omn.x:.2f},{omn.y:.2f},{omn.z:.2f}) max=({omx.x:.2f},{omx.y:.2f},{omx.z:.2f}) "
              f"origin=({ob.matrix_world.translation.x:.2f},{ob.matrix_world.translation.y:.2f},{ob.matrix_world.translation.z:.2f})")
    print("MATERIALS:", sorted(m.name for m in bpy.data.materials if m.users > 0))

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
    if tmp:
        shutil.rmtree(tmp, ignore_errors=True)


main()
