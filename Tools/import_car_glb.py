"""Convert the Sketchfab "Mazda RX-7 FD" GLB pack into a Unity-ready FBX.

Run (Blender 5.x):
  blender --background --factory-startup --python Tools/import_car_glb.py -- \
      --src "Models/sources/mazda-rx-7-fd.glb" --id rx7 --length 4.3

Pack facts (analyzed from the GLB JSON chunk):
- Sketchfab export by Lexyc16, CC-BY-4.0, 41 nodes / 29 meshes / 37,112 tris.
- glTF is Y-up, front = +Z (red tail-light mesh at -Z, headlight covers at +Z).
  Blender's glTF importer converts it to Z-up with the front at -Y, which is
  the same frame as Tools/import_car_rx7fc.py, so the FBX export
  (axis_forward -Z, axis_up Y) lands in Unity Y-up with the front at +Z.
- 4 wheel nodes named Circle.008_5 (FR), Circle.009_6 (FL), Circle.010_7 (RR),
  Circle.011_8 (RL), each holding 3 meshes: tyre+rim (textured), brake rotor
  and brake shield. They are grouped here by node ancestry, renamed
  Wheel_FL/FR/RL/RR and given a wheel-bbox-centre origin (spin axis = car X).
- 16 generic "Material.00x" materials are renamed to the names
  CarVisualFactory keys on:
    Material.007 orange clearcoat        -> Paint_Orange (garage paint)
    Material.006 black trim              -> Plastic_BlackTrim
    Material.009 light chrome            -> Chrome_Trim
    Material.002 headlight lens + image0 -> Lens_Clear (clear headlight lens)
    Material.003 gloss black             -> Plastic_BlackGloss
    Material.008 window glass            -> Glass_Window
    Material.016 dark rear glass         -> Glass_Window_Rear
    Material.017 red emissive            -> Lens_TailRed
    Material.018 amber emissive          -> Lens_Amber
    Material.019 texture sheet image2    -> Interior_Detail
    Material / Material.001 / .005       -> Plastic_Black / Plastic_Interior / Plastic_Trim
    Material.011 tyre+rim + image4       -> Wheel_Tyre (textured)
    Material.014 brake rotor             -> Brake_Rotor
    Material.015 brake shield            -> Brake_Shield
- Embedded textures are decoded straight from the GLB binary chunk into
  <id>.fbm/ with clean names (image0 lens jpg, image2 interior png, image4
  tyre/rim png); the normal maps (image1/3/5) are not exported.
- The model is scaled to --length (default 4.3 m), grounded at Z=0 and
  centred on X/Y. Prints wheel/body numbers for CarVisualFactory.WheelProfiles.
"""
import argparse
import json
import os
import shutil
import struct
import sys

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


def read_glb_images(path):
    """Return [(bytes, ext)] for every image in the GLB, in images[] order."""
    with open(path, "rb") as f:
        data = f.read()
    magic, ver, total = struct.unpack_from("<4sII", data, 0)
    if magic != b"glTF":
        raise SystemExit(f"{path} is not a GLB file")
    jlen, jtype = struct.unpack_from("<II", data, 12)
    js = json.loads(data[20:20 + jlen].decode("utf-8"))
    boff = 20 + jlen
    blen, btype = struct.unpack_from("<II", data, boff)
    bin_start = boff + 8
    out = []
    for im in js.get("images", []):
        bv = js["bufferViews"][im["bufferView"]]
        o = bin_start + bv.get("byteOffset", 0)
        raw = data[o:o + bv["byteLength"]]
        ext = "jpg" if im.get("mimeType") == "image/jpeg" else "png"
        out.append((raw, ext))
    return js, out


def load_clean_image(path, name):
    for im in list(bpy.data.images):
        if im.get("karera_clean") == name:
            return im
    im = bpy.data.images.load(path, check_existing=False)
    im.name = name
    im["karera_clean"] = name
    return im


def set_base_texture(mat, img):
    nt = mat.node_tree
    if nt is None:
        mat.use_nodes = True
        nt = mat.node_tree
    bs = nt.nodes.get("Principled BSDF")
    for n in list(nt.nodes):
        if n.type == "TEX_IMAGE":
            nt.nodes.remove(n)
    if bs is None or img is None:
        return
    node = nt.nodes.new("ShaderNodeTexImage")
    node.image = img
    nt.links.new(node.outputs["Color"], bs.inputs["Base Color"])


def set_pbr(mat, base=None, metallic=None, roughness=None):
    if mat.use_nodes and mat.node_tree:
        bs = mat.node_tree.nodes.get("Principled BSDF")
        if bs is not None:
            if base is not None:
                bs.inputs["Base Color"].default_value = (base[0], base[1], base[2], 1.0)
            if metallic is not None:
                bs.inputs["Metallic"].default_value = metallic
            if roughness is not None:
                bs.inputs["Roughness"].default_value = roughness


def world_bounds(objs):
    bpy.context.view_layer.update()
    pts = []
    for ob in objs:
        pts += [ob.matrix_world @ v.co for v in ob.data.vertices]
    mn = Vector((min(p.x for p in pts), min(p.y for p in pts), min(p.z for p in pts)))
    mx = Vector((max(p.x for p in pts), max(p.y for p in pts), max(p.z for p in pts)))
    return mn, mx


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
    _js, images = read_glb_images(src)

    os.makedirs(OUT_DIR, exist_ok=True)
    fbm_dir = os.path.join(OUT_DIR, f"{args.id}.fbm")
    if os.path.isdir(fbm_dir):
        shutil.rmtree(fbm_dir)
    os.makedirs(fbm_dir, exist_ok=True)

    saved = {}
    for src_idx, clean in ((0, "rx7_lens.jpg"), (2, "rx7_interior.png"), (4, "rx7_tyre_rim.png")):
        raw, ext = images[src_idx]
        dst = os.path.join(fbm_dir, clean)
        with open(dst, "wb") as f:
            f.write(raw)
        saved[src_idx] = dst
        print(f"TEXTURE image{src_idx} -> {dst} ({len(raw)} bytes)")

    bpy.ops.wm.read_factory_settings(use_empty=True)
    bpy.ops.import_scene.gltf(filepath=src)
    print(f"IMPORTED {src}")

    meshes = [o for o in bpy.data.objects if o.type == "MESH" and len(o.data.vertices) > 0]
    # Textured materials: rebind to the clean PNG/JPG files in <id>.fbm/.
    lens_img = load_clean_image(saved[0], "rx7_lens")
    interior_img = load_clean_image(saved[2], "rx7_interior")
    tyre_img = load_clean_image(saved[4], "rx7_tyre_rim")
    mat_map = {
        "Material.007": "Paint_Orange",
        "Material.006": "Plastic_BlackTrim",
        "Material.009": "Chrome_Trim",
        "Material.002": "Lens_Clear",
        "Material.003": "Plastic_BlackGloss",
        "Material.008": "Glass_Window",
        "Material.016": "Glass_Window_Rear",
        "Material.017": "Lens_TailRed",
        "Material.018": "Lens_Amber",
        "Material.019": "Interior_Detail",
        "Material": "Plastic_Black",
        "Material.001": "Plastic_Interior",
        "Material.005": "Plastic_Trim",
        "Material.011": "Wheel_Tyre",
        "Material.014": "Brake_Rotor",
        "Material.015": "Brake_Shield",
    }
    # Textured materials first (while their generic names still exist).
    for old, new, img in (("Material.002", "Lens_Clear", lens_img),
                          ("Material.019", "Interior_Detail", interior_img),
                          ("Material.011", "Wheel_Tyre", tyre_img)):
        m = bpy.data.materials.get(old)
        if m is None:
            print(f"MATERIAL MISSING {old}")
            continue
        set_base_texture(m, img)
    for old, new in mat_map.items():
        m = bpy.data.materials.get(old)
        if m is not None:
            m.name = new
    # PBR tuning per role.
    set_pbr(bpy.data.materials.get("Paint_Orange"), (1.0, 0.55, 0.0), 0.35, 0.30)
    set_pbr(bpy.data.materials.get("Chrome_Trim"), (0.70, 0.72, 0.75), 0.85, 0.25)
    set_pbr(bpy.data.materials.get("Lens_Clear"), (0.85, 0.88, 0.90), 0.0, 0.06)
    set_pbr(bpy.data.materials.get("Plastic_BlackGloss"), (0.02, 0.02, 0.025), 0.0, 0.06)
    set_pbr(bpy.data.materials.get("Glass_Window"), (0.04, 0.06, 0.09), 0.1, 0.08)
    set_pbr(bpy.data.materials.get("Glass_Window_Rear"), (0.03, 0.04, 0.06), 0.1, 0.08)
    set_pbr(bpy.data.materials.get("Lens_TailRed"), (0.75, 0.04, 0.03), 0.0, 0.25)
    set_pbr(bpy.data.materials.get("Lens_Amber"), (0.85, 0.42, 0.05), 0.0, 0.25)
    set_pbr(bpy.data.materials.get("Wheel_Tyre"), (1.0, 1.0, 1.0), 0.0, 0.35)
    set_pbr(bpy.data.materials.get("Brake_Rotor"), (0.55, 0.56, 0.58), 0.7, 0.35)
    set_pbr(bpy.data.materials.get("Brake_Shield"), (0.05, 0.05, 0.055), 0.2, 0.5)
    # The FBX material colour comes from the viewport diffuse colour.
    for m in bpy.data.materials:
        if m.use_nodes and m.node_tree:
            bs = m.node_tree.nodes.get("Principled BSDF")
            if bs is not None:
                bc = bs.inputs["Base Color"].default_value
                m.diffuse_color = (bc[0], bc[1], bc[2], bc[3])
                m.metallic = bs.inputs["Metallic"].default_value
                m.roughness = bs.inputs["Roughness"].default_value
                print(f"MAT {m.name} base=({bc[0]:.2f},{bc[1]:.2f},{bc[2]:.2f}) "
                      f"met={m.metallic:.2f} rough={m.roughness:.2f}")

    # ---- wheels: group by the "Circle.*" ancestor node (before unparenting) ----
    def wheel_key(o):
        p = o
        while p is not None:
            if p.name.startswith("Circle."):
                return p.name
            p = p.parent
        return None

    groups = {}
    for o in list(meshes):
        k = wheel_key(o)
        if k is not None:
            groups.setdefault(k, []).append(o)
    if not groups:
        raise SystemExit("no Circle.* wheel nodes found")

    # Bake every object's world transform into its mesh data.
    for o in meshes:
        mw = o.matrix_world.copy()
        o.data.transform(mw)
        if mw.determinant() < 0.0:
            o.data.flip_normals()
        o.parent = None
        o.matrix_world = Matrix.Identity(4)
    bpy.context.view_layer.update()
    mn, mx = world_bounds(meshes)
    print(f"DIMS (source, baked): X {mx.x - mn.x:.4f}  Y {mx.y - mn.y:.4f}  Z {mx.z - mn.z:.4f}")
    info = []
    for k, objs in groups.items():
        bmn, bmx = world_bounds(objs)
        c = (bmn + bmx) * 0.5
        info.append((c, k, objs, bmn, bmx))
    info.sort(key=lambda t: t[0].y)          # front = -Y (Blender)
    front, rear = info[:2], info[2:]
    front.sort(key=lambda t: -t[0].x)        # +X = car left (-> Unity -X = FL)
    rear.sort(key=lambda t: -t[0].x)
    names = ["Wheel_FL", "Wheel_FR", "Wheel_RL", "Wheel_RR"]
    wheels = []
    for nm, (c, k, objs, bmn, bmx) in zip(names, front + rear):
        w = join_objects(objs, nm)
        bmn, bmx = world_bounds([w])
        wc = (bmn + bmx) * 0.5
        w.data.transform(Matrix.Translation(-wc))
        w.matrix_world = Matrix.Translation(wc)
        wheels.append(w)
        print(f"  {nm} ({k}): polys={len(w.data.polygons)} "
              f"centre=({wc.x:.4f},{wc.y:.4f},{wc.z:.4f}) halfW={(bmx.x - bmn.x) * 0.5:.4f} "
              f"r={(bmx.z - bmn.z) * 0.5:.4f} outer={abs(wc.x) + (bmx.x - bmn.x) * 0.5:.4f}")

    # ---- body: join everything else ----
    wheel_names = set(names)
    body_parts = [o for o in bpy.data.objects if o.type == "MESH" and o.name not in wheel_names and len(o.data.vertices) > 0]
    body_parts.sort(key=lambda o: -len(o.data.polygons))
    body = join_objects(body_parts, "Body")
    print(f"BODY joined: {len(body_parts)} pieces, polys={len(body.data.polygons)}")

    # Remove leftover empties / cameras / lights.
    for o in list(bpy.data.objects):
        if o.type != "MESH":
            bpy.data.objects.remove(o, do_unlink=True)

    # Scale to real length (Blender Y), ground (min Z -> 0), centre X/Y.
    meshes = [o for o in bpy.data.objects if o.type == "MESH"]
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

    mn, mx = world_bounds(meshes)
    print(f"FINAL DIMS (m): X {mx.x - mn.x:.2f}  Y {mx.y - mn.y:.2f}  Z {mx.z - mn.z:.2f}")
    for ob in sorted(meshes, key=lambda o: o.name):
        omn, omx = world_bounds([ob])
        org = ob.matrix_world.translation
        print(f"  NODE {ob.name}: polys={len(ob.data.polygons)} "
              f"min=({omn.x:.2f},{omn.y:.2f},{omn.z:.2f}) max=({omx.x:.2f},{omx.y:.2f},{omx.z:.2f}) "
              f"origin=({org.x:.2f},{org.y:.2f},{org.z:.2f})")
    # Wheel profile numbers: lateral centre, half width, radius incl. tiny gap.
    print("WHEEL PROFILE INPUTS (factory scales by 0.85):")
    for ob in sorted([o for o in meshes if o.name != "Body"], key=lambda o: o.name):
        omn, omx = world_bounds([ob])
        c = (omn + omx) * 0.5
        print(f"  {ob.name}: centreX={c.x:.3f} halfW={(omx.x - omn.x) * 0.5:.3f} "
              f"radius={(omx.z - omn.z) * 0.5:.3f} outer={abs(c.x) + (omx.x - omn.x) * 0.5:.3f} "
              f"y={c.z:.3f}")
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


main()
