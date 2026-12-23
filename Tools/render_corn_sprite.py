"""Render the corn plant as a cutout billboard sprite for the FullMap corn fields.

Source: the full-resolution Downloads corn stalk (staged in Models/sources/corn,
see Tools/import_corn.py), lit with a pure albedo (emission) material so the
in-game Karera/Foliage shader does the lighting.  Writes a transparent RGBA
PNG used by crossed-card corn plants (CornFactory.SpriteMat):

  Assets/KareraSpec/Resources/Textures/Corn/corn_plant_sprite.png  (256x512)

The plant is ~1.88 m tall and ~0.74 m wide; the camera is orthographic, so the
card is 2.0 m tall x 1.0 m wide in world metres (the game sizes the quad to
the sprite aspect).

Run:
  blender --background --factory-startup --python Tools/render_corn_sprite.py
"""
import math
import os

import bpy
from mathutils import Matrix

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
SRC_OBJ = os.path.join(ROOT, "Models", "sources", "corn", "10439_Corn_Field_v1_max2010_it2.obj")
SRC_TEX = os.path.join(ROOT, "Models", "sources", "corn", "10439_Corn_Field_v1_Diffuse.jpg")
OUT_PNG = os.path.join(ROOT, "Assets", "KareraSpec", "Resources", "Textures", "Corn", "corn_plant_sprite.png")
RES_X, RES_Y = 256, 512
SPAN_M = 2.04  # vertical metres covered by the render (plant 1.88 m + margin)


def main():
    bpy.ops.wm.read_factory_settings(use_empty=True)
    bpy.ops.wm.obj_import(filepath=SRC_OBJ)
    meshes = [o for o in bpy.data.objects if o.type == "MESH"]
    assert len(meshes) == 1, f"expected 1 mesh object, got {len(meshes)}"
    ob = meshes[0]
    bpy.context.view_layer.objects.active = ob
    for o in bpy.data.objects:
        o.select_set(o is ob)
    bpy.ops.object.transform_apply(location=True, rotation=True, scale=True)

    # Same conversion as Tools/import_corn.py (Z-up cm -> Z-up m, root at origin).
    me = ob.data
    me.transform(Matrix.Rotation(-math.pi * 0.5, 4, "X"))
    me.update()
    xs = [v.co.x for v in me.vertices]
    ys = [v.co.y for v in me.vertices]
    zs = [v.co.z for v in me.vertices]
    cx = (max(xs) + min(xs)) * 0.5
    cy = (max(ys) + min(ys)) * 0.5
    z0 = min(zs)
    for v in me.vertices:
        v.co = ((v.co.x - cx) * 0.01, (v.co.y - cy) * 0.01, (v.co.z - z0) * 0.01)
    me.update()
    h = max(v.co.z for v in me.vertices)
    w = max(v.co.x for v in me.vertices) - min(v.co.x for v in me.vertices)

    # Pure albedo material (no lighting baked into the sprite).
    for m in list(me.materials):
        me.materials.pop()
    mat = bpy.data.materials.new("corn_albedo")
    mat.use_nodes = True
    nt = mat.node_tree
    nt.nodes.clear()
    out = nt.nodes.new("ShaderNodeOutputMaterial")
    emi = nt.nodes.new("ShaderNodeEmission")
    tex = nt.nodes.new("ShaderNodeTexImage")
    tex.image = bpy.data.images.load(SRC_TEX)
    nt.links.new(tex.outputs["Color"], emi.inputs["Color"])
    nt.links.new(emi.outputs["Emission"], out.inputs["Surface"])
    me.materials.append(mat)

    sc = bpy.context.scene
    sc.render.engine = "CYCLES"
    sc.cycles.device = "CPU"
    sc.cycles.samples = 8
    sc.cycles.use_denoising = False
    sc.render.film_transparent = True
    sc.render.resolution_x = RES_X
    sc.render.resolution_y = RES_Y
    sc.render.resolution_percentage = 100
    sc.render.image_settings.file_format = "PNG"
    sc.render.image_settings.color_mode = "RGBA"
    sc.render.image_settings.color_depth = "8"
    sc.view_settings.view_transform = "Standard"
    sc.view_settings.look = "None"
    sc.render.filepath = OUT_PNG

    cam_data = bpy.data.cameras.new("corn_cam")
    cam_data.type = "ORTHO"
    cam_data.ortho_scale = SPAN_M
    cam = bpy.data.objects.new("corn_cam", cam_data)
    sc.collection.objects.link(cam)
    cam.location = (0.0, -6.0, h * 0.5)
    cam.rotation_euler = (math.radians(90.0), 0.0, 0.0)
    sc.camera = cam

    os.makedirs(os.path.dirname(OUT_PNG), exist_ok=True)
    bpy.ops.render.render(write_still=True)
    print(f"CORN SPRITE plant {w:.2f} x {h:.2f} m -> {OUT_PNG} ({RES_X}x{RES_Y}, spans {SPAN_M:.2f} m wide {SPAN_M * RES_X / RES_Y:.2f} m)")


if __name__ == "__main__":
    main()
