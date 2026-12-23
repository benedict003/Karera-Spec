"""Convert the "White Comet" Mazda RX-7 FC3S FBX pack into a Unity-ready FBX.

Run (Blender 5.x):
  blender --background --factory-startup --python Tools/import_car_rx7fc.py -- \
      --src "Models/sources/mazda-rx-7-fc3s-akagis-white-comet-remake.zip" --id rx7fc --length 4.3

The pack ships one FBX (source/rx7 white comet.fbx) + textures/ and differs
from the Forza packs handled by Tools/import_car_fbx.py:
- meshes carry non-applied object scales (wheels x1.572, brakes x1.797, the
  lights x(0.892, 2.159, 0.782), the wipers x(-1,-1,-1)), so every world
  transform is baked into the mesh data first;
- there are only three wheel nodes: wheel.FR (right front, origin at the
  wheel centre), wheel.FR.001 (left front, origin at the wheel centre) and
  wheel.RR.001, one mesh holding BOTH rear wheels with its origin at the car
  origin. That mesh is split at x = 0 into Wheel_RL (+X, left) and Wheel_RR
  (-X, right), the front pair is renamed Wheel_FL / Wheel_FR, and every wheel
  origin is set to its wheel bbox centre (CarVisualFactory clusters wheels by
  node position).
- rotating brake discs (brake.disk.FR/.FR.001/.back) and the rest join into
  Body like the other packs.
Materials renamed for CarVisualFactory:
- body / body.004 / kit paint / mirror paint / spoiler paint -> Paint_* (body
  paint, garage custom colour);
- chrome.004/.005/.006 (rims) -> Wheel_Rim_Alloy; tire* keep their names
  (tyre tuning);
- body glass -> Glass_Window (dark tinted window glass); the lights mesh gets
  its own opaque lens copy (Lens_Clear), body glass.004 -> Lens_Clear_Inner,
  body farme glass -> Rubber_Frame, lamp glass materials -> *lens*;
- all Principled base colours are copied to the viewport colour (FBX colour).
Textures are saved as PNGs in <id>.fbm/ with clean names and referenced
relative to the FBX. The model is scaled to --length, grounded at Z=0 and
centred on X/Y (Blender Z-up, front -Y -> Unity Y-up, front +Z).
"""
import argparse
import os
import shutil
import sys
import tempfile
import zipfile

import bmesh
import bpy
from mathutils import Matrix, Vector

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
OUT_DIR = os.path.join(ROOT, "Assets", "KareraSpec", "Resources", "Models")


def parse_args():
    argv = sys.argv[sys.argv.index("--") + 1:] if "--" in sys.argv else []
    p = argparse.ArgumentParser()
    p.add_argument("--src", required=True)
    p.add_argument("--id", required=True)
    p.add_argument("--length", type=float, default=4.3)
    p.add_argument("--out", default=None)
    return p.parse_args(argv)


def stage_src(src):
    src = os.path.abspath(src)
    if os.path.isdir(src):
        return src, None
    tmp = tempfile.mkdtemp(prefix="carpackrx7_")
    with zipfile.ZipFile(src) as z:
        z.extractall(tmp)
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
        pts += [ob.matrix_world @ v.co for v in ob.data.vertices]
    mn = Vector((min(p.x for p in pts), min(p.y for p in pts), min(p.z for p in pts)))
    mx = Vector((max(p.x for p in pts), max(p.y for p in pts), max(p.z for p in pts)))
    return mn, mx


def warp(objs, m):
    for ob in objs:
        if ob.parent is None:
            ob.matrix_world = m @ ob.matrix_world
    bpy.context.view_layer.update()


def clean_name(base):
    base = base.replace(" ", "_")
    return "".join(ch if (ch.isalnum() or ch in "._-") else "_" for ch in base)


def split_wheel(src, name, keep_sign):
    new = src.copy()
    new.data = src.data.copy()
    new.name = name
    new.data.name = name
    bpy.context.scene.collection.objects.link(new)
    bm = bmesh.new()
    bm.from_mesh(new.data)
    drop = [f for f in bm.faces if f.calc_center_median().x * keep_sign <= 0.0]
    bmesh.ops.delete(bm, geom=drop, context="FACES")
    loose = [v for v in bm.verts if not v.link_faces]
    if loose:
        bmesh.ops.delete(bm, geom=loose, context="VERTS")
    bm.to_mesh(new.data)
    bm.free()
    return new


def main():
    args = parse_args()
    folder, tmp = stage_src(args.src)
    fbx_path = pick_fbx(folder)
    bpy.ops.object.select_all(action="SELECT")
    bpy.ops.object.delete(use_global=False)
    bpy.ops.import_scene.fbx(filepath=fbx_path)
    print(f"IMPORTED {fbx_path}")

    meshes = [o for o in bpy.data.objects if o.type == "MESH" and len(o.data.vertices) > 0]
    # Textures: save the pack's source images as clean PNGs in <id>.fbm/.
    os.makedirs(OUT_DIR, exist_ok=True)
    fbm_dir = os.path.join(OUT_DIR, f"{args.id}.fbm")
    if os.path.isdir(fbm_dir):
        shutil.rmtree(fbm_dir)
    os.makedirs(fbm_dir, exist_ok=True)
    # Index every source image in the pack by a normalised file name.
    src_index = {}
    for dirpath, _dirnames, filenames in os.walk(folder):
        for fn in filenames:
            if fn.lower().endswith((".png", ".jpg", ".jpeg", ".tga", ".bmp")):
                key = fn.lower().replace(" ", "_")
                src_index.setdefault(key, os.path.join(dirpath, fn))
    for img in list(bpy.data.images):
        if img.source != "FILE":
            continue
        raw = os.path.basename((img.filepath or img.name).replace("\\", "/"))
        key = raw.lower().replace(" ", "_")
        found = src_index.get(key)
        dst_path = os.path.join(fbm_dir, clean_name(raw))
        try:
            if found is not None:
                if found.lower().endswith(".png"):
                    # Copy the pack PNG as-is (the FBX-imported image datablock
                    # has no pixel data until it is reloaded from disk).
                    shutil.copyfile(found, dst_path)
                else:
                    img.filepath = found
                    img.reload()
                    img.filepath_raw = dst_path
                    img.file_format = "PNG"
                    img.save()
            elif os.path.isfile(img.filepath):
                img.filepath_raw = dst_path
                img.file_format = "PNG"
                img.save()
            else:
                print(f"TEXTURE MISSING: {raw}")
                continue
            img.filepath = dst_path
            img.reload()
            img.name = os.path.splitext(os.path.basename(dst_path))[0]
            img.source = "FILE"
            print(f"TEXTURE {raw} -> {dst_path} ({img.size[0]}x{img.size[1]})")
        except RuntimeError as e:
            print(f"IMG save failed for {raw}: {e}")

    # Bake every object's world transform (incl. non-uniform / negative scales)
    # into its mesh data so the exported nodes sit at identity.
    for o in meshes:
        mw = o.matrix_world.copy()
        o.data.transform(mw)
        if mw.determinant() < 0.0:
            o.data.flip_normals()
        o.matrix_world = Matrix.Identity(4)
    bpy.context.view_layer.update()
    mn, mx = world_bounds(meshes)
    print(f"DIMS (source, baked): X {mx.x - mn.x:.4f}  Y {mx.y - mn.y:.4f}  Z {mx.z - mn.z:.4f}")

    # Wheels. Front: wheel.FR (-X, right) / wheel.FR.001 (+X, left); rear:
    # wheel.RR.001 holds both rear wheels and is split at x = 0.
    by_name = {o.name: o for o in meshes}
    w_rf = by_name["wheel.FR"]
    w_lf = by_name["wheel.FR.001"]
    w_rear = next(o for n, o in by_name.items() if n.lower().startswith("wheel.rr"))
    w_rf.name = "Wheel_FR"
    w_rf.data.name = "Wheel_FR"
    w_lf.name = "Wheel_FL"
    w_lf.data.name = "Wheel_FL"
    w_rl = split_wheel(w_rear, "Wheel_RL", +1.0)
    w_rr = split_wheel(w_rear, "Wheel_RR", -1.0)
    bpy.data.objects.remove(w_rear, do_unlink=True)
    # Wheel origin = wheel bbox centre (spin axis = car-local X).
    for w in (w_lf, w_rf, w_rl, w_rr):
        wmn, wmx = world_bounds([w])
        wc = (wmn + wmx) * 0.5
        w.data.transform(Matrix.Translation(-wc))
        w.location = wc
        print(f"  {w.name}: verts={len(w.data.vertices)} polys={len(w.data.polygons)} "
              f"centre=({wc.x:.4f},{wc.y:.4f},{wc.z:.4f}) halfW={(wmx.x - wmn.x) * 0.5:.4f} "
              f"r={(wmx.z - wmn.z) * 0.5:.4f}")

    # Lights mesh gets its own opaque lens copy of "body glass" before the
    # shared window material is renamed to Glass_Window.
    lights = by_name.get("lights")
    if lights is not None:
        for slot in lights.material_slots:
            if slot.material and slot.material.name == "body glass":
                copy = slot.material.copy()
                copy.name = "Lens_Clear"
                slot.material = copy
                print("LENS MATERIAL body glass (lights mesh) -> Lens_Clear")

    # Material renames for CarVisualFactory.
    for old, new in (("body", "Paint_White"), ("body.004", "Paint_White.004"),
                     ("kit paint", "Paint_White_Kit"), ("mirror paint", "Paint_White_Mirror"),
                     ("spoiler paint", "Paint_White_Spoiler"),
                     ("chrome.004", "Wheel_Rim_Alloy"), ("chrome.005", "Wheel_Rim_Alloy.005"),
                     ("chrome.006", "Wheel_Rim_Alloy.006"),
                     ("body glass.004", "Lens_Clear_Inner"),
                     ("body farme glass", "Rubber_Frame")):
        m = bpy.data.materials.get(old)
        if m is not None:
            m.name = new
            print(f"MATERIAL {old} -> {new}")
    win = bpy.data.materials.get("body glass")
    if win is not None:
        win.name = "Glass_Window"
        print("MATERIAL body glass -> Glass_Window")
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
            print(f"LAMP LENS MATERIAL -> {m.name}")
    # FBX material colour comes from the viewport diffuse colour, not the
    # shader node: copy every Principled base colour into it.
    for m in bpy.data.materials:
        if m.use_nodes and m.node_tree:
            bs = m.node_tree.nodes.get("Principled BSDF")
            if bs is not None:
                bc = bs.inputs["Base Color"].default_value
                m.diffuse_color = (bc[0], bc[1], bc[2], bc[3])
                m.metallic = bs.inputs["Metallic"].default_value
                m.roughness = bs.inputs["Roughness"].default_value

    # Join the remaining meshes into Body.
    wheel_names = {"Wheel_FL", "Wheel_FR", "Wheel_RL", "Wheel_RR"}
    body_parts = [o for o in bpy.data.objects if o.type == "MESH" and o.name not in wheel_names]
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

    # Scale to real length, ground (min Z -> 0), centre on X/Y.
    meshes = [o for o in bpy.data.objects if o.type == "MESH"]
    mn, mx = world_bounds(meshes)
    s = args.length / (mx.y - mn.y)
    warp(meshes, Matrix.Scale(s, 4))
    print(f"SCALED x{s:.4f} to length {args.length} m")
    mn, mx = world_bounds(meshes)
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
