"""Convert the low-poly rocks FBX into game-ready rock variants.

Run: blender --background --python Tools/convert_rocks.py

Source: Downloads/Fbx.zip + Downloads/Textures (1).zip (extracted to the
temp rocks2 folder): 8 rocks, 43-65 tris each, ~1 m, each with its own
Rock_N material/texture (2048px). Textures are downscaled to 512px,
each rock is flattened to a base pivot at natural size, and exported to
Assets/KareraSpec/Resources/Models/rock.fbx (variants spaced 3 m apart
in the FBX for Blender inspection; runtime uses the shared meshes).
Textures are copied to Resources/Models/rock_{1..8}.png for Unity-side
binding by material/mesh name.
"""
import bpy
import os
import shutil
import numpy as np

SRC = r"C:\Users\benedict\AppData\Local\Temp\opencode\rocks2\Fbx\Rocks.fbx"
TEX_DIR_SRC = r"C:\Users\benedict\AppData\Local\Temp\opencode\rocks2\Textures"
ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
FBX_OUT = os.path.join(ROOT, "Assets", "KareraSpec", "Resources", "Models", "rock.fbx")
RES_DIR = os.path.join(ROOT, "Assets", "KareraSpec", "Resources", "Models")
SRC_ROOT_TEX = os.path.join(ROOT, "Models", "rock_textures")
TEX_OUT_SIZE = 512


def tri_count(ob):
    return sum(max(0, len(p.vertices) - 2) for p in ob.data.polygons)


os.makedirs(RES_DIR, exist_ok=True)
os.makedirs(SRC_ROOT_TEX, exist_ok=True)

bpy.ops.wm.read_factory_settings(use_empty=True)
bpy.ops.import_scene.fbx(filepath=SRC)

# Per-rock materials with downscaled textures (Rock_1 .. Rock_8).
mats = {}
for i in range(1, 9):
    src_tex = os.path.join(TEX_DIR_SRC, f"Rock_{i}.png")
    img = bpy.data.images.load(src_tex)
    if img.size[0] != TEX_OUT_SIZE:
        img.scale(TEX_OUT_SIZE, TEX_OUT_SIZE)
    out_png = os.path.join(RES_DIR, f"rock_{i}.png")
    img.filepath_raw = out_png
    img.file_format = 'PNG'
    img.save()
    shutil.copyfile(out_png, os.path.join(SRC_ROOT_TEX, f"rock_{i}.png"))
    mat = bpy.data.materials.new(f"Rock_{i}")
    mat.use_nodes = True
    tex_node = mat.node_tree.nodes.new("ShaderNodeTexImage")
    tex_node.image = img
    mat.node_tree.links.new(tex_node.outputs["Color"], mat.node_tree.nodes["Principled BSDF"].inputs["Base Color"])
    mat.node_tree.nodes["Principled BSDF"].inputs["Roughness"].default_value = 0.95
    mats[f"Rock_{i}"] = mat
    print(f"TEX rock_{i}: {img.size[0]}x{img.size[1]} -> {out_png}")

trees = [o for o in bpy.data.objects if o.type == "MESH"]
print(f"FOUND rocks: {[t.name for t in trees]}")
out_objs = []
for idx, ob in enumerate(trees, 1):
    me = ob.data
    mat = mats.get(ob.name)
    if mat is None:
        print(f"SKIP {ob.name} (no material)")
        continue
    co = np.empty((len(me.vertices), 3), dtype=np.float32)
    me.vertices.foreach_get("co", co.ravel())
    m = np.array(ob.matrix_world)
    world = co @ m[:3, :3].T + m[:3, 3]
    mn, mx = world.min(axis=0), world.max(axis=0)
    cx, cy = (mn[0] + mx[0]) / 2, (mn[1] + mx[1]) / 2
    local = np.stack([world[:, 0] - cx, world[:, 1] - cy, world[:, 2] - mn[2]], axis=1)
    new_mesh = bpy.data.meshes.new(f"Rock{idx}Mesh")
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
    new_ob = bpy.data.objects.new(f"Rock{idx}", new_mesh)
    new_ob.location.x = (idx - 1) * 3.0
    bpy.context.scene.collection.objects.link(new_ob)
    out_objs.append(new_ob)
    print(f"ROCK {new_ob.name} (src {ob.name}): tris={tri_count(new_ob)} size=({mx[0]-mn[0]:.2f},{mx[1]-mn[1]:.2f},{mx[2]-mn[2]:.2f})")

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
