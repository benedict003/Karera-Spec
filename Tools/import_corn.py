"""Convert the Downloads corn plant (corn_plant.rar) into the FullMap corn
field plant variant.

Source: C:/Users/benedict/Downloads/corn_plant.rar (Rar5) -> one Open3DModel
"10439_Corn_Field_v1_L3" OBJ (staged copy in Models/sources/corn/, outside
Resources so Unity never ships the 4 MB source OBJ).  Despite
the product name it is ONE corn plant (maize stalk): 1.88 m tall, 0.74 m
leaf span, 42 loose leaf/cob/tassel strips, 26,048 quads = 52,096 tris,
single material with a 1024^2 diffuse atlas (leaves, cob, tassel).  The OBJ
is Z-up in centimetres (3ds Max export).

The full mesh is ~200x too heavy to plant by the thousand, so this script
decimates it (collapse) to about 260 tris - the preview renders keep the
stalk, the cob and the sway of the leaves - converts it to metres, Y-up,
base at Y=0 in the centre of the root, and writes:

  Assets/KareraSpec/Resources/Models/Corn/corn_plant.fbx
  Assets/KareraSpec/Resources/Textures/Corn/corn_plant_diffuse.jpg

The game draws it with CornFactory (Karera/Foliage, double-sided, no alpha
cutout, no shadow pass) from TrackBuilder.FullMapDressing.AddFmDressing.
The map editor lists it as "Corn/corn_plant" (fullmap_editor_models.txt).

Run:
  blender --background --factory-startup --python Tools/import_corn.py
Optional: -- --tris 260
"""
import argparse
import os
import shutil
import sys

import bmesh
import bpy
from mathutils import Matrix

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
SRC_DIR = os.path.join(ROOT, "Models", "sources", "corn")
SRC_OBJ = os.path.join(SRC_DIR, "10439_Corn_Field_v1_max2010_it2.obj")
SRC_TEX = os.path.join(SRC_DIR, "10439_Corn_Field_v1_Diffuse.jpg")
OUT_FBX = os.path.join(ROOT, "Assets", "KareraSpec", "Resources", "Models", "Corn", "corn_plant.fbx")
OUT_TEX = os.path.join(ROOT, "Assets", "KareraSpec", "Resources", "Textures", "Corn", "corn_plant_diffuse.jpg")


def parse_args():
    argv = sys.argv[sys.argv.index("--") + 1:] if "--" in sys.argv else []
    ap = argparse.ArgumentParser()
    ap.add_argument("--tris", type=int, default=260)
    return ap.parse_args(argv)


def main():
    args = parse_args()
    bpy.ops.wm.read_factory_settings(use_empty=True)
    bpy.ops.wm.obj_import(filepath=SRC_OBJ)
    meshes = [o for o in bpy.data.objects if o.type == "MESH"]
    assert len(meshes) == 1, f"expected 1 mesh object, got {len(meshes)}"
    ob = meshes[0]
    bpy.context.view_layer.objects.active = ob
    for o in bpy.data.objects:
        o.select_set(o is ob)
    bpy.ops.object.transform_apply(location=True, rotation=True, scale=True)

    # OBJ is Z-up cm; the importer's default axis conversion puts the stalk
    # along -Y.  Undo that with a -90 deg X rotation (Y-up -> Z-up), then
    # scale cm -> m and put the root at the origin.
    me = ob.data
    me.transform(Matrix.Rotation(-1.5707963267948966, 4, "X"))
    me.update()
    xs = [v.co.x for v in me.vertices]
    ys = [v.co.y for v in me.vertices]
    zs = [v.co.z for v in me.vertices]
    hx = max(xs) - min(xs)
    hy = max(ys) - min(ys)
    hz = max(zs) - min(zs)
    assert hz > hx and hz > hy, f"height axis is not Z (extents {hx:.1f},{hy:.1f},{hz:.1f})"
    cx = (max(xs) + min(xs)) * 0.5
    cy = (max(ys) + min(ys)) * 0.5
    z0 = min(zs)
    for v in me.vertices:
        v.co = ((v.co.x - cx) * 0.01, (v.co.y - cy) * 0.01, (v.co.z - z0) * 0.01)
    me.update()

    src_tris = sum(len(p.vertices) - 2 for p in me.polygons)
    ratio = min(1.0, args.tris / max(src_tris, 1))
    mod = ob.modifiers.new("corn_lod", "DECIMATE")
    mod.decimate_type = "COLLAPSE"
    mod.ratio = ratio
    bpy.ops.object.modifier_apply(modifier=mod.name)
    me = ob.data

    # Weld the collapse seams and drop stray verts; keep the diffuse UVs.
    bm = bmesh.new()
    bm.from_mesh(me)
    bmesh.ops.remove_doubles(bm, verts=bm.verts, dist=0.0006)
    loose = [v for v in bm.verts if not v.link_faces]
    if loose:
        bmesh.ops.delete(bm, geom=loose, context="VERTS")
    for f in bm.faces:
        f.smooth = True
    bm.to_mesh(me)
    bm.free()
    me.update()

    ob.name = "corn_plant"
    me.name = "corn_plant"

    # One material, named after the texture the game loads through
    # CornFactory.  The FBX only carries the name and UVs.
    for m in list(me.materials):
        me.materials.pop()
    mat = bpy.data.materials.new("corn_plant_diffuse")
    mat.use_nodes = True
    img = bpy.data.images.load(SRC_TEX)
    bsdf = mat.node_tree.nodes.get("Principled BSDF")
    if bsdf is not None:
        tex = mat.node_tree.nodes.new("ShaderNodeTexImage")
        tex.image = img
        mat.node_tree.links.new(tex.outputs["Color"], bsdf.inputs["Base Color"])
    me.materials.append(mat)

    tris = sum(len(p.vertices) - 2 for p in me.polygons)
    xs = [v.co.x for v in me.vertices]
    ys = [v.co.y for v in me.vertices]
    zs = [v.co.z for v in me.vertices]
    print(f"CORN src_tris={src_tris} tris={tris} verts={len(me.vertices)} "
          f"bbox x[{min(xs):.3f},{max(xs):.3f}] y[{min(ys):.3f},{max(ys):.3f}] z[{min(zs):.3f},{max(zs):.3f}]")

    os.makedirs(os.path.dirname(OUT_FBX), exist_ok=True)
    os.makedirs(os.path.dirname(OUT_TEX), exist_ok=True)
    shutil.copyfile(SRC_TEX, OUT_TEX)
    bpy.ops.export_scene.fbx(
        filepath=OUT_FBX,
        use_selection=True,
        apply_unit_scale=True,
        axis_forward="-Z",
        axis_up="Y",
        object_types={"MESH"},
        mesh_smooth_type="FACE",
        bake_anim=False,
        path_mode="AUTO",
        embed_textures=False,
        bake_space_transform=True,
    )
    print(f"CORN wrote {OUT_FBX} and {OUT_TEX}")


if __name__ == "__main__":
    main()
