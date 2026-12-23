"""Convert the Downloads street-light FBX (+ texture rar) into a FullMap prop.

Run (Blender 5.x):
  blender --background --factory-startup --python Tools/import_prop_streetlight.py -- \
      --src "Models/sources/street-light/street+light.fbx" \
      --tex "Models/sources/street-light/STREET+LIGHT+TEXTURE.rar" --id street-light

What the source contains (analyzed):
- Blender Z-up FBX, 2 complete street lights side by side (x ~1.8..6.1 and
  x ~9.5..13.6), each ~10.8 m tall: pole, fuse box, arm and lamp head.
  It also ships a 62 x 62 m ground plane, a camera and three lights.
- Materials: Material.003 -> TexturesCom_MetalBare0174_1_S.jpg (galvanised
  bare metal), Material.006 -> TexturesCom_FuseBox0051_S.jpg (fuse box),
  Material.007 -> TexturesCom_FuseBox0062_S.jpg (lamp head); Material.001 /
  Material.002 are flat dark plastic/metal.
- The rar "STREET+LIGHT+TEXTURE.rar" holds those 4 JPGs; the FBX points at
  the author's C:\\Users\\dell\\Downloads\\ paths, so every image is rebound
  here to the extracted texture folder.

This script keeps ONE street light (the left one), drops lamp B, the ground
plane, camera and lights, joins the parts into one mesh with 5 materials,
puts the pole base on the origin (ground Z = 0), turns the arm to Blender -X
(= Unity +X, so FullMap can yaw it toward the road), scales the pole to
--height (default 10.8 m) and exports a Y-up FBX for
Assets/KareraSpec/Resources/Models/Props/<id>.fbx. The 3 metal/box textures
are also copied to Resources/Textures/StreetLight/ for StreetLightFactory.
"""
import argparse
import os
import shutil
import subprocess
import sys
import tempfile

import bpy
from mathutils import Matrix, Vector

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
MODELS = os.path.join(ROOT, "Assets", "KareraSpec", "Resources", "Models")
TEXOUT = os.path.join(ROOT, "Assets", "KareraSpec", "Resources", "Textures", "StreetLight")
SEVENZIP = r"C:\Program Files\7-Zip\7z.exe"


def parse_args():
    argv = sys.argv[sys.argv.index("--") + 1:] if "--" in sys.argv else []
    p = argparse.ArgumentParser()
    p.add_argument("--src", required=True)
    p.add_argument("--tex", required=True)
    p.add_argument("--id", default="street-light")
    p.add_argument("--height", type=float, default=10.8)
    return p.parse_args(argv)


def extract_archive(src, dst):
    os.makedirs(dst, exist_ok=True)
    if os.path.isdir(src):
        for dp, _dn, fns in os.walk(src):
            for fn in fns:
                shutil.copyfile(os.path.join(dp, fn), os.path.join(dst, fn))
        return
    if src.lower().endswith(".rar") or src.lower().endswith(".zip"):
        subprocess.run([SEVENZIP, "x", "-y", f"-o{dst}", src], check=True,
                       stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
    else:
        shutil.copyfile(src, os.path.join(dst, os.path.basename(src)))


def find_file(folder, name):
    for dp, _dn, fns in os.walk(folder):
        for fn in fns:
            if fn.lower() == name.lower():
                return os.path.join(dp, fn)
    return None


def world_bounds(objs):
    bpy.context.view_layer.update()
    pts = []
    for ob in objs:
        pts += [ob.matrix_world @ v.co for v in ob.data.vertices]
    mn = Vector((min(p.x for p in pts), min(p.y for p in pts), min(p.z for p in pts)))
    mx = Vector((max(p.x for p in pts), max(p.y for p in pts), max(p.z for p in pts)))
    return mn, mx


def main():
    args = parse_args()
    tmp = tempfile.mkdtemp(prefix="streetlight_")
    try:
        extract_archive(os.path.abspath(args.tex), tmp)
        bpy.ops.wm.read_factory_settings(use_empty=True)
        bpy.ops.import_scene.fbx(filepath=os.path.abspath(args.src))

        # Keep lamp A (the left one, x < 7 in source units); drop the ground
        # plane, camera, lights and lamp B.
        drop_b = []
        for o in list(bpy.data.objects):
            if o.type != "MESH" or len(o.data.vertices) == 0:
                if o.type in {"CAMERA", "LIGHT"}:
                    bpy.data.objects.remove(o, do_unlink=True)
                continue
            mn, mx = world_bounds([o])
            if o.name.lower().startswith("plane"):
                drop_b.append(o)
                continue
            if (mn.x + mx.x) * 0.5 > 7.0:
                drop_b.append(o)
        # Pole of lamp A is Cylinder.004; remember its base centre before deleting.
        pole = bpy.data.objects.get("Cylinder.004")
        pmn, pmx = world_bounds([pole]) if pole else world_bounds(
            [o for o in bpy.data.objects if o.type == "MESH" and o not in drop_b])
        pole_base = Vector(((pmn.x + pmx.x) * 0.5, (pmn.y + pmx.y) * 0.5, pmn.z))
        for o in drop_b:
            bpy.data.objects.remove(o, do_unlink=True)

        # Textures: copy the three used JPGs to Resources/Textures/StreetLight
        # with clean names and rebind the materials (names keyed by
        # StreetLightFactory: "MetalBare", "FuseBox0051", "FuseBox0062").
        os.makedirs(TEXOUT, exist_ok=True)
        bindings = (
            ("Material.003", "StreetLight_MetalBare", "TexturesCom_MetalBare0174_1_S.jpg", "streetlight_metal_bare.jpg", (0.72, 0.74, 0.78), 0.65, 0.42),
            ("Material.006", "StreetLight_FuseBox0051", "TexturesCom_FuseBox0051_S.jpg", "streetlight_fusebox_051.jpg", (0.78, 0.78, 0.76), 0.25, 0.55),
            ("Material.007", "StreetLight_FuseBox0062", "TexturesCom_FuseBox0062_S.jpg", "streetlight_fusebox_062.jpg", (0.80, 0.80, 0.78), 0.35, 0.45),
        )
        for old, new, raw_name, clean_name, _base, _met, _rough in bindings:
            m = bpy.data.materials.get(old)
            found = find_file(tmp, raw_name)
            if found is None:
                print(f"TEXTURE MISSING {raw_name}")
                continue
            dst = os.path.join(TEXOUT, clean_name)
            if raw_name.lower().endswith(".jpg"):
                shutil.copyfile(found, dst)
            else:
                im = bpy.data.images.load(found)
                im.filepath_raw = dst
                im.file_format = "JPEG"
                im.save()
            if m is not None:
                m.name = new
                if m.use_nodes and m.node_tree:
                    bs = m.node_tree.nodes.get("Principled BSDF")
                    if bs is not None:
                        for n in list(m.node_tree.nodes):
                            if n.type == "TEX_IMAGE":
                                m.node_tree.nodes.remove(n)
                        node = m.node_tree.nodes.new("ShaderNodeTexImage")
                        img = bpy.data.images.load(dst, check_existing=True)
                        img.name = os.path.splitext(clean_name)[0]
                        node.image = img
                        m.node_tree.links.new(node.outputs["Color"], bs.inputs["Base Color"])
            print(f"TEXTURE {raw_name} -> {dst}")
        for old, new, base in (("Material.001", "StreetLight_DarkPlastic", (0.08, 0.085, 0.09)),
                               ("Material.002", "StreetLight_DarkMetal", (0.22, 0.23, 0.25))):
            m = bpy.data.materials.get(old)
            if m is not None:
                m.name = new
                if m.use_nodes and m.node_tree:
                    bs = m.node_tree.nodes.get("Principled BSDF")
                    if bs is not None:
                        bs.inputs["Base Color"].default_value = (base[0], base[1], base[2], 1.0)
        for m in bpy.data.materials:
            if m.use_nodes and m.node_tree:
                bs = m.node_tree.nodes.get("Principled BSDF")
                if bs is not None:
                    bc = bs.inputs["Base Color"].default_value
                    m.diffuse_color = (bc[0], bc[1], bc[2], bc[3])
            print(f"MAT {m.name}")

        # Bake transforms, unparent, join into one mesh.
        meshes = [o for o in bpy.data.objects if o.type == "MESH" and len(o.data.vertices) > 0]
        for o in meshes:
            mw = o.matrix_world.copy()
            o.data.transform(mw)
            if mw.determinant() < 0.0:
                o.data.flip_normals()
            o.parent = None
            o.matrix_world = Matrix.Identity(4)
        bpy.context.view_layer.update()
        bpy.ops.object.select_all(action="DESELECT")
        for o in meshes:
            o.select_set(True)
        bpy.context.view_layer.objects.active = meshes[0]
        if len(meshes) > 1:
            bpy.ops.object.join()
        lamp = bpy.context.view_layer.objects.active
        lamp.name = "StreetLight"
        lamp.data.name = "StreetLight"

        # Pole base at origin, arm to Blender -X (= Unity +X), ground Z = 0,
        # scale to --height.
        mn, mx = world_bounds([lamp])
        h = mx.z - mn.z
        s = args.height / max(h, 0.01)
        m = (Matrix.Scale(s, 4)
             @ Matrix.Rotation(3.141592653589793, 4, "Z")
             @ Matrix.Translation(Vector((-(pmn.x + pmx.x) * 0.5, -(pmn.y + pmx.y) * 0.5, 0.0)))
             @ Matrix.Translation(Vector((0.0, 0.0, -mn.z))))
        lamp.matrix_world = m @ lamp.matrix_world
        bpy.context.view_layer.update()
        bpy.ops.object.select_all(action="DESELECT")
        lamp.select_set(True)
        bpy.context.view_layer.objects.active = lamp
        bpy.ops.object.transform_apply(location=True, rotation=True, scale=True)
        mn, mx = world_bounds([lamp])
        # Unity axes: ux = -x, uy = z, uz = -y.
        print(f"FINAL Blender dims: X {mn.x:.2f}..{mx.x:.2f}  Y {mn.y:.2f}..{mx.y:.2f}  Z {mn.z:.2f}..{mx.z:.2f}")
        print(f"FINAL Unity dims: X {(-mx.x):.2f}..{(-mn.x):.2f} (arm +X reach {(-mn.x):.2f} m)  "
              f"Y {mn.z:.2f}..{mx.z:.2f}  Z {(-mx.y):.2f}..{(-mn.y):.2f}")
        print(f"TRIS {sum(len(p.vertices) - 2 for p in lamp.data.polygons)} "
              f"MATS {sorted(sl.material.name for sl in lamp.material_slots if sl.material)}")

        dst = os.path.join(MODELS, "Props", f"{args.id}.fbx")
        bpy.ops.export_scene.fbx(
            filepath=dst,
            use_selection=True,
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
    finally:
        shutil.rmtree(tmp, ignore_errors=True)


main()
