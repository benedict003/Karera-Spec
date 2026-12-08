"""
Shared helpers for the Clay Circuit asset scripts.

Everything here is plain bpy, so the same code runs inside the Blender MCP
session and headless:

    blender --background --python blender/build_all.py

Nothing in this file depends on the UI being open, which is what keeps the
pipeline reproducible in CI.
"""

import math
import os
import random

import bpy
from mathutils import Vector, noise

ASSETS = os.path.abspath(os.path.join(os.path.dirname(__file__), "..", "assets"))
MODELS = os.path.join(ASSETS, "models")

# The baked maps are served from the client's public folder. assets/tex is the
# canonical copy once it exists, so look there first.
_TEX_CANDIDATES = [
    os.path.join(ASSETS, "tex"),
    os.path.abspath(os.path.join(ASSETS, "..", "client", "public", "tex")),
]
TEX = next((d for d in _TEX_CANDIDATES if os.path.exists(os.path.join(d, "clay_normal.png"))), _TEX_CANDIDATES[0])

CLAY_NORMAL = os.path.join(TEX, "clay_normal.png")
CLAY_ROUGH = os.path.join(TEX, "clay_rough.png")


def reset_scene():
    """Empty the file without touching user preferences."""
    bpy.ops.object.select_all(action="SELECT")
    bpy.ops.object.delete(use_global=False)
    for block in (bpy.data.meshes, bpy.data.materials, bpy.data.images):
        for item in list(block):
            if item.users == 0:
                block.remove(item)


def ensure_dirs():
    os.makedirs(TEX, exist_ok=True)
    os.makedirs(MODELS, exist_ok=True)


def load_image(path):
    img = bpy.data.images.get(os.path.basename(path))
    if img is None:
        img = bpy.data.images.load(path, check_existing=True)
    img.colorspace_settings.name = "Non-Color"
    return img


def clay_material(name, color, roughness=0.92):
    """Principled clay: matte, no metal, the shared fingerprint maps on top."""
    mat = bpy.data.materials.new(name)
    mat.use_nodes = True
    nt = mat.node_tree
    bsdf = next(n for n in nt.nodes if n.type == "BSDF_PRINCIPLED")
    bsdf.inputs["Base Color"].default_value = (*color, 1.0)
    bsdf.inputs["Roughness"].default_value = roughness
    bsdf.inputs["Metallic"].default_value = 0.0
    if "Specular IOR Level" in bsdf.inputs:
        bsdf.inputs["Specular IOR Level"].default_value = 0.28

    # The maps are optional so the scripts still run before the bake exists.
    if os.path.exists(CLAY_NORMAL):
        tex = nt.nodes.new("ShaderNodeTexImage")
        tex.image = load_image(CLAY_NORMAL)
        tex.location = (-600, -200)
        nmap = nt.nodes.new("ShaderNodeNormalMap")
        nmap.location = (-320, -200)
        nmap.inputs["Strength"].default_value = 0.9
        nt.links.new(tex.outputs["Color"], nmap.inputs["Color"])
        nt.links.new(nmap.outputs["Normal"], bsdf.inputs["Normal"])
    if os.path.exists(CLAY_ROUGH):
        tex = nt.nodes.new("ShaderNodeTexImage")
        tex.image = load_image(CLAY_ROUGH)
        tex.location = (-600, 140)
        nt.links.new(tex.outputs["Color"], bsdf.inputs["Roughness"])
    return mat


def rounded_box(name, size, radius=0.2, segments=3, location=(0, 0, 0)):
    """A cube with every edge bevelled. No razor edges anywhere in the world."""
    bpy.ops.mesh.primitive_cube_add(size=2.0, location=location)
    obj = bpy.context.active_object
    obj.name = name
    obj.scale = (size[0] / 2, size[1] / 2, size[2] / 2)
    bpy.ops.object.transform_apply(location=False, rotation=False, scale=True)

    bevel = obj.modifiers.new("Bevel", "BEVEL")
    bevel.width = min(radius, min(size) * 0.49)
    bevel.segments = segments
    bevel.limit_method = "ANGLE"
    bpy.context.view_layer.objects.active = obj
    bpy.ops.object.modifier_apply(modifier=bevel.name)

    for poly in obj.data.polygons:
        poly.use_smooth = True
    return obj


def clay_cylinder(name, radius, depth, segments=14, location=(0, 0, 0), axis="X"):
    bpy.ops.mesh.primitive_cylinder_add(
        vertices=segments, radius=radius, depth=depth, location=location
    )
    obj = bpy.context.active_object
    obj.name = name
    if axis == "X":
        obj.rotation_euler = (0, math.radians(90), 0)
    elif axis == "Y":
        obj.rotation_euler = (math.radians(90), 0, 0)
    bpy.ops.object.transform_apply(location=False, rotation=True, scale=False)

    bevel = obj.modifiers.new("Bevel", "BEVEL")
    bevel.width = min(radius, depth) * 0.18
    bevel.segments = 2
    bpy.context.view_layer.objects.active = obj
    bpy.ops.object.modifier_apply(modifier=bevel.name)
    for poly in obj.data.polygons:
        poly.use_smooth = True
    return obj


def thumb_it(obj, amount=0.012, scale=2.4, seed=1.0):
    """
    Push vertices around with smooth noise. Hand-shaped clay is never
    symmetrical, and this is cheaper than modelling it that way.
    """
    rnd = random.Random(int(seed * 1000))
    offset = Vector((rnd.random() * 100, rnd.random() * 100, rnd.random() * 100))
    for v in obj.data.vertices:
        p = v.co * scale + offset
        n = Vector((noise.noise(p), noise.noise(p + Vector((13, 7, 3))), noise.noise(p + Vector((5, 19, 11)))))
        v.co += n * amount
    obj.data.update()


def join(objects, name):
    bpy.ops.object.select_all(action="DESELECT")
    for o in objects:
        o.select_set(True)
    bpy.context.view_layer.objects.active = objects[0]
    bpy.ops.object.join()
    obj = bpy.context.active_object
    obj.name = name
    return obj


def assign_material(obj, mat):
    obj.data.materials.clear()
    obj.data.materials.append(mat)


def tri_count(obj):
    mesh = obj.data
    mesh.calc_loop_triangles()
    return len(mesh.loop_triangles)


def export_glb(path, objects, draco=True):
    """
    Export only what is asked for, applying modifiers. Blender's exporter
    renames and drops keyword arguments between releases, so unsupported ones
    are filtered out instead of raising.
    """
    bpy.ops.object.select_all(action="DESELECT")
    for o in objects:
        o.select_set(True)
    bpy.context.view_layer.objects.active = objects[0]

    wanted = {
        "filepath": path,
        "export_format": "GLB",
        "use_selection": True,
        "export_apply": True,
        "export_yup": True,
        "export_normals": True,
        "export_texcoords": True,
        "export_materials": "EXPORT",
        # The game owns the clay maps and applies them to the exported geometry.
        # Embedding a copy in every GLB duplicated 570 KB of identical texture
        # across six files for nothing.
        "export_image_format": "NONE",
        "export_cameras": False,
        "export_lights": False,
        "export_animations": False,
        "export_draco_mesh_compression_enable": bool(draco),
        "export_draco_mesh_compression_level": 6,
        "export_draco_position_quantization": 14,
        "export_draco_normal_quantization": 10,
        "export_draco_texcoord_quantization": 12,
    }
    props = bpy.ops.export_scene.gltf.get_rna_type().properties.keys()
    kwargs = {k: v for k, v in wanted.items() if k in props}
    dropped = sorted(set(wanted) - set(kwargs))
    if dropped:
        print(f"  exporter ignored: {', '.join(dropped)}")

    os.makedirs(os.path.dirname(path), exist_ok=True)
    bpy.ops.export_scene.gltf(**kwargs)
    size = os.path.getsize(path) / 1024
    print(f"  wrote {os.path.basename(path)} ({size:.0f} KB)")
    return size


def setup_preview(light_energy=900, camera_at=(7.5, -8.5, 5.0), look_at=(0, 0, 0.8)):
    """A three-quarter view so renders show what the asset actually looks like."""
    scene = bpy.context.scene
    scene.render.engine = "BLENDER_EEVEE"
    scene.render.resolution_x = 1024
    scene.render.resolution_y = 768
    scene.render.film_transparent = False

    world = bpy.data.worlds.get("ClayWorld") or bpy.data.worlds.new("ClayWorld")
    scene.world = world
    world.use_nodes = True
    bg = world.node_tree.nodes.get("Background")
    if bg:
        bg.inputs[0].default_value = (0.42, 0.36, 0.32, 1)
        bg.inputs[1].default_value = 1.2

    sun_data = bpy.data.lights.new("Sun", "SUN")
    sun_data.energy = 4.0
    sun_data.angle = math.radians(12)
    sun = bpy.data.objects.new("Sun", sun_data)
    sun.rotation_euler = (math.radians(52), math.radians(8), math.radians(38))
    scene.collection.objects.link(sun)

    cam_data = bpy.data.cameras.new("PreviewCam")
    cam_data.lens = 62
    cam = bpy.data.objects.new("PreviewCam", cam_data)
    cam.location = camera_at
    direction = Vector(look_at) - Vector(camera_at)
    cam.rotation_euler = direction.to_track_quat("-Z", "Y").to_euler()
    scene.collection.objects.link(cam)
    scene.camera = cam
    return cam
