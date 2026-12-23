"""Quick visual preview of an OBJ car pack (Blender 5.x, Cycles CPU).

  blender --background --factory-startup --python Tools/_preview_lancer.py -- \
      --src Models/sources/lancer/Lancer_Evolution.obj --out C:/.../preview \
      [--mode clay|mat] [--hide prefix1,prefix2] [--tex path]
"""
import argparse
import colorsys
import math
import os
import sys

import bpy
from mathutils import Vector

argv = sys.argv[sys.argv.index("--") + 1:] if "--" in sys.argv else []
p = argparse.ArgumentParser()
p.add_argument("--src", required=True)
p.add_argument("--out", required=True)
p.add_argument("--mode", default="clay")
p.add_argument("--hide", default="")
p.add_argument("--tex", default="")
p.add_argument("--only", default="")
p.add_argument("--samples", type=int, default=24)
p.add_argument("--focus", default="")
p.add_argument("--dir", default="")
p.add_argument("--dist", type=float, default=0.0)
p.add_argument("--name", default="zoom")
p.add_argument("--res", default="760x460")
p.add_argument("--highlight", default="")
p.add_argument("--views", default="")
a = p.parse_args(argv)

bpy.ops.wm.read_factory_settings(use_empty=True)
if a.src.lower().endswith(".fbx"):
    bpy.ops.import_scene.fbx(filepath=os.path.abspath(a.src))
    bpy.ops.object.select_all(action="SELECT")
    bpy.ops.object.transform_apply(location=False, rotation=True, scale=True)
else:
    bpy.ops.wm.obj_import(filepath=os.path.abspath(a.src), forward_axis="NEGATIVE_Z", up_axis="Y",
                          use_split_objects=True, use_split_groups=False)
meshes = [o for o in bpy.data.objects if o.type == "MESH"]
hide = [h for h in a.hide.split(",") if h]
only = [h for h in a.only.split(",") if h]
for o in list(meshes):
    if any(o.name.startswith(h) or h in o.name for h in hide):
        bpy.data.objects.remove(o)
    elif only and not any(k in o.name for k in only):
        bpy.data.objects.remove(o)
meshes = [o for o in bpy.data.objects if o.type == "MESH"]
for o in meshes:
    mw = o.matrix_world.copy()
    o.data.transform(mw)
    o.matrix_world.identity()

# materials: clay = neutral grey, mat = distinct hue per source material
if a.highlight:
    pass
elif a.mode == "clay":
    clay = bpy.data.materials.new("Clay")
    clay.use_nodes = True
    bs = clay.node_tree.nodes.get("Principled BSDF")
    bs.inputs["Base Color"].default_value = (0.55, 0.56, 0.58, 1)
    bs.inputs["Roughness"].default_value = 0.45
    for o in meshes:
        for s in o.material_slots:
            s.material = clay
if a.highlight:
    hl = a.highlight.split(",")
    hcols = [(0.9, 0.05, 0.05), (0.05, 0.85, 0.1), (0.1, 0.15, 0.95), (0.95, 0.6, 0.0)]
    grey = bpy.data.materials.new("Grey")
    grey.use_nodes = True
    gb = grey.node_tree.nodes.get("Principled BSDF")
    gb.inputs["Base Color"].default_value = (0.62, 0.63, 0.65, 1)
    gb.inputs["Roughness"].default_value = 0.6
    names = sorted({s.material.name for o in meshes for s in o.material_slots if s.material})
    for n in names:
        if n not in hl:
            for o in meshes:
                for s in o.material_slots:
                    if s.material and s.material.name == n:
                        s.material = grey
    for i, n in enumerate(hl):
        m = bpy.data.materials.get(n)
        if m is None:
            print("HL MISSING", n)
            continue
        m.use_nodes = True
        bs = m.node_tree.nodes.get("Principled BSDF")
        col = hcols[i % len(hcols)]
        bs.inputs["Base Color"].default_value = (col[0], col[1], col[2], 1)
        bs.inputs["Roughness"].default_value = 0.7
        bs.inputs["Metallic"].default_value = 0.0
        print("HL", n, "->", col)
elif a.mode != "keep":
    names = sorted({s.material.name for o in meshes for s in o.material_slots if s.material})
    cols = {}
    for i, n in enumerate(names):
        m = bpy.data.materials[n]
        m.use_nodes = True
        bs = m.node_tree.nodes.get("Principled BSDF")
        h = (i * 0.61803398875) % 1.0
        r, g, b = colorsys.hsv_to_rgb(h, 0.75, 0.95)
        bs.inputs["Base Color"].default_value = (r, g, b, 1)
        bs.inputs["Roughness"].default_value = 0.4
        cols[n] = "#%02x%02x%02x" % (int(r * 255), int(g * 255), int(b * 255))
    print("COLORS:")
    for n in names:
        tris = 0
        for o in meshes:
            for sl in o.material_slots:
                if sl.material and sl.material.name == n:
                    pass
        print("  %s %s" % (cols[n], n))

# bounds
mn = Vector((1e9, 1e9, 1e9))
mx = Vector((-1e9, -1e9, -1e9))
for o in meshes:
    for v in o.data.vertices:
        for k in range(3):
            mn[k] = min(mn[k], v.co[k])
            mx[k] = max(mx[k], v.co[k])
ctr = (mn + mx) * 0.5
size = mx - mn
print("PREVIEW DIMS X %.2f Y %.2f Z %.2f" % (size.x, size.y, size.z))

world = bpy.data.worlds.new("W")
bpy.context.scene.world = world
world.use_nodes = True
bg = world.node_tree.nodes.get("Background")
bg.inputs[0].default_value = (0.55, 0.62, 0.72, 1)
bg.inputs[1].default_value = 0.9

sun = bpy.data.lights.new("Sun", "SUN")
sun.energy = 3.5
so = bpy.data.objects.new("Sun", sun)
bpy.context.scene.collection.objects.link(so)
so.rotation_euler = (math.radians(50), 0, math.radians(-35))

cam = bpy.data.cameras.new("Cam")
co = bpy.data.objects.new("Cam", cam)
bpy.context.scene.collection.objects.link(co)
bpy.context.scene.camera = co

sc = bpy.context.scene
sc.render.engine = "CYCLES"
sc.cycles.device = "CPU"
sc.cycles.samples = a.samples
sc.cycles.use_denoising = True
sc.render.resolution_x = int(a.res.split("x")[0])
sc.render.resolution_y = int(a.res.split("x")[1])
sc.render.film_transparent = False
sc.view_settings.view_transform = "Standard"

rad = max(size.x, size.y, size.z) * 0.5
views = {
    "frontL": Vector((-1.0, -1.25, 0.55)),
    "rearR": Vector((1.0, 1.25, 0.55)),
    "side": Vector((1.8, 0.0, 0.28)),
    "top": Vector((0.01, -0.02, 2.0)),
}
if a.views:
    views = {k: v for k, v in views.items() if k in a.views.split(",")}
if a.focus:
    fx, fy, fz = [float(t) for t in a.focus.split(",")]
    dx, dy, dz = [float(t) for t in a.dir.split(",")]
    ctr = Vector((fx, fy, fz))
    dv = Vector((dx, dy, dz)).normalized()
    co.location = ctr + dv * a.dist
    look = ctr - co.location
    co.rotation_euler = look.to_track_quat("-Z", "Y").to_euler()
    cam.lens = 42
    sc.render.filepath = a.out + "_" + a.name + ".png"
    bpy.ops.render.render(write_still=True)
    print("RENDERED", sc.render.filepath)
    views = {}
for vn, d in views.items():
    co.location = ctr + d * rad * 2.15
    look = ctr - co.location
    co.rotation_euler = look.to_track_quat("-Z", "Y").to_euler()
    cam.lens = 42
    sc.render.filepath = a.out + "_" + vn + ".png"
    bpy.ops.render.render(write_still=True)
    print("RENDERED", sc.render.filepath)
