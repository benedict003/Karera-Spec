"""Convert selected pine variants from the Low-Poly Tree Collection FBX.

Run: blender --background --python Tools/convert_lowpoly_pines.py

Source: Downloads/LowPoly_Tree_Collection_01_fbx.FBX (200 low-poly trees,
one shared palette material 'tree_color') + Downloads/textures.rar
(extracted to the temp lowpoly_trees/textures folder). The 15 selected
variants are the conical/tiered pines (chosen by shape metrics + visual
inspection of renders; bare trunks, boxy blobs and flat-top umbrellas from
the collection are excluded).

Each selected tree is flattened (pivot at base centre), normalised to 7 m,
and exported to Assets/KareraSpec/Resources/Models/pine.fbx (replacing the
Scots pine asset; runtime code unchanged). The palette texture
(color_1024x1024.jpg) is copied alongside for Unity-side binding by
material name, since FBX texture references are absolute paths.
"""
import bpy
import os
import shutil
import numpy as np
from mathutils import Matrix, Vector

SRC = r"C:\Users\benedict\AppData\Local\Temp\opencode\lowpoly_src\LowPoly_Tree_Collection_01_fbx.FBX"
TEX_SRC = r"C:\Users\benedict\AppData\Local\Temp\opencode\lowpoly_trees\textures\color_1024x1024.jpg"
ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
FBX_OUT = os.path.join(ROOT, "Assets", "KareraSpec", "Resources", "Models", "pine.fbx")
RES_DIR = os.path.join(ROOT, "Assets", "KareraSpec", "Resources", "Models")
TARGET_HEIGHT = 7.0
SELECTED = ["170", "161", "165", "164", "33", "34", "151", "92",
            "23", "21", "31", "103", "166", "158", "42"]


def tri_count(ob):
    return sum(max(0, len(p.vertices) - 2) for p in ob.data.polygons)


os.makedirs(RES_DIR, exist_ok=True)
shutil.copyfile(TEX_SRC, os.path.join(RES_DIR, "color_1024x1024.jpg"))
shutil.copyfile(TEX_SRC, os.path.join(ROOT, "Models", "pine_textures", "tree_color.jpg")) \
    if os.path.isdir(os.path.join(ROOT, "Models", "pine_textures")) else None

bpy.ops.wm.read_factory_settings(use_empty=True)
bpy.ops.import_scene.fbx(filepath=SRC)

# Palette texture + material (name kept as in source for Unity binding).
tex_img = bpy.data.images.load(os.path.join(RES_DIR, "color_1024x1024.jpg"))
mat = bpy.data.materials.new("tree_color")
mat.use_nodes = True
tex_node = mat.node_tree.nodes.new("ShaderNodeTexImage")
tex_node.image = tex_img
mat.node_tree.links.new(tex_node.outputs["Color"], mat.node_tree.nodes["Principled BSDF"].inputs["Base Color"])
mat.node_tree.nodes["Principled BSDF"].inputs["Roughness"].default_value = 0.9

out_objs = []
for idx, name in enumerate(SELECTED, 1):
    src = bpy.data.objects.get(name)
    if src is None:
        print(f"MISSING {name}")
        continue
    me = src.data
    co = np.empty((len(me.vertices), 3), dtype=np.float32)
    me.vertices.foreach_get("co", co.ravel())
    m = np.array(src.matrix_world)
    world = co @ m[:3, :3].T + m[:3, 3]
    mn, mx = world.min(axis=0), world.max(axis=0)
    H = max(mx[2] - mn[2], 0.01)
    s = TARGET_HEIGHT / H
    cx, cy = (mn[0] + mx[0]) / 2, (mn[1] + mx[1]) / 2
    local = np.stack([(world[:, 0] - cx) * s,
                      (world[:, 1] - cy) * s,
                      (world[:, 2] - mn[2]) * s], axis=1)
    new_mesh = bpy.data.meshes.new(f"Pine{idx}Mesh")
    new_mesh.from_pydata(local.tolist(), [], [tuple(p.vertices) for p in me.polygons])
    new_mesh.materials.append(mat)
    for poly in new_mesh.polygons:
        poly.use_smooth = False
    if me.uv_layers:
        src_uv = me.uv_layers.active.data
        dst_uv = new_mesh.uv_layers.new(name="UVMap")
        for poly in new_mesh.polygons:
            for li in poly.loop_indices:
                dst_uv.data[li].uv = src_uv[li].uv
    new_mesh.update()
    ob = bpy.data.objects.new(f"Pine{idx}", new_mesh)
    ob.location.x = (idx - 1) * 6.0  # spaced for Blender inspection (node-level)
    bpy.context.scene.collection.objects.link(ob)
    out_objs.append(ob)
    print(f"VARIANT {ob.name} (src {name}): tris={tri_count(ob)} verts={len(new_mesh.vertices)}")

for ob in list(bpy.data.objects):
    if ob.type == "MESH" and ob not in out_objs:
        bpy.data.objects.remove(ob, do_unlink=True)

fbx_kwargs = dict(
    filepath=FBX_OUT,
    use_selection=False,
    apply_unit_scale=True,
    axis_forward="-Z",
    axis_up="Y",
    object_types={"MESH"},
    mesh_smooth_type="FACE",
    bake_anim=False,
    bake_space_transform=True,
)
try:
    bpy.ops.export_scene.fbx(embed_textures=True, **fbx_kwargs)
except TypeError:
    bpy.ops.export_scene.fbx(**fbx_kwargs)
print(f"EXPORTED_FBX {FBX_OUT} ({os.path.getsize(FBX_OUT)} bytes)")
print("DONE")
