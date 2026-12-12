"""Convert the downloaded Christmas Scots Pine FBX into a game-ready pine.

Run: blender --background --python Tools/convert_scots_pine.py

Source: 5 tree variants (~400k tris each, cm units) originally from
Downloads/Christmas_Scots+Pine-vray-FBX.rar, now replaced by the OBJ export
(Downloads/Christmas_Scots+Pine-obj.rar — verified identical geometry:
same verts/polys/tris per variant), with real textures from the accompanying
Downloads/Map.rar (extracted to the temp scots_pine/Map folder).
Each variant is flattened (pivot at base, ~7 m tall) and
reduced by deleting whole needle cards/clusters at random (KEEP_FRACTION):
the foliage is ~149k disconnected card components, and collapse-decimation
merges neighbouring cards into paper-like shards, while deleting whole
components keeps the survivors' original needle geometry intact. Trunk/cap
components are always kept. The 5 original material slots are kept (3 needle
alpha-cutout materials, bark, cap), with diffuse+opacity composited into
single RGBA textures.

Outputs:
- Assets/KareraSpec/Resources/Models/pine.fbx (5 variant meshes)
- Assets/KareraSpec/Resources/Models/{needle,needle2,needle3,cap,bark}.png
  (Unity binds these by material name at load; the FBX texture references
  are absolute paths Unity cannot resolve)
- Models/pine_textures/*.png (same textures, sources)
"""
import bpy
import bmesh
import math
import os
import shutil
import time
import numpy as np
from mathutils import Matrix, Vector

SRC_DIR = r"C:\Users\benedict\AppData\Local\Temp\opencode\scots_pine"
SRC = r"C:\Users\benedict\AppData\Local\Temp\opencode\scots_pine_obj\Christmas_Scots Pine.obj"
MAP_DIR = os.path.join(SRC_DIR, "Map")
ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
FBX_OUT = os.path.join(ROOT, "Assets", "KareraSpec", "Resources", "Models", "pine.fbx")
RES_DIR = os.path.join(ROOT, "Assets", "KareraSpec", "Resources", "Models")
TEX_DIR = os.path.join(ROOT, "Models", "pine_textures")
TARGET_HEIGHT = 7.0
KEEP_FRACTION = 0.14  # fraction of needle card components kept whole
COMPONENT_SCALE = 1.25  # scale kept needle components about their centre (restores coverage without oversizing fronds)


def load_rgba(path):
    img = bpy.data.images.load(path)
    w, h = img.size[0], img.size[1]
    arr = np.array(img.pixels[:], dtype=np.float32).reshape((h, w, 4))
    return arr, w, h


def composite(diffuse_name, opacity_name, out_name):
    """Diffuse RGB + opacity luminance as alpha -> saved RGBA PNG image."""
    diff, w, h = load_rgba(os.path.join(MAP_DIR, diffuse_name))
    alpha = np.ones((h, w), dtype=np.float32)
    op_path = os.path.join(MAP_DIR, opacity_name) if opacity_name else None
    if op_path and os.path.exists(op_path):
        op, ow, oh = load_rgba(op_path)
        if (ow, oh) == (w, h):
            alpha = op[..., :3].mean(axis=2)
    rgba = np.zeros((h, w, 4), dtype=np.float32)
    rgba[..., :3] = diff[..., :3]
    rgba[..., 3] = alpha
    img = bpy.data.images.new(out_name, w, h, alpha=True)
    img.pixels.foreach_set(rgba.ravel().tolist())
    img.update()
    return img


def save_image(img, path):
    img.filepath_raw = path
    img.file_format = 'PNG'
    img.alpha_mode = 'STRAIGHT'
    img.save()
    img.source = 'FILE'
    img.filepath_raw = path
    img.reload()
    print(f"TEX {path} ({img.size[0]}x{img.size[1]})")


def make_material(name, image, alpha_clip):
    mat = bpy.data.materials.new(name)
    mat.use_nodes = True
    nodes = mat.node_tree.nodes
    links = mat.node_tree.links
    bsdf = nodes["Principled BSDF"]
    tex = nodes.new("ShaderNodeTexImage")
    tex.image = image
    links.new(tex.outputs["Color"], bsdf.inputs["Base Color"])
    if alpha_clip:
        links.new(tex.outputs["Alpha"], bsdf.inputs["Alpha"])
        for attr, val in (("blend_method", 'CLIP'), ("shadow_method", 'CLIP'), ("alpha_threshold", 0.35)):
            try:
                setattr(mat, attr, val)
            except Exception:
                pass
        bsdf.inputs["Roughness"].default_value = 0.9
    else:
        bsdf.inputs["Roughness"].default_value = 0.95
    return mat


def world_bounds(ob):
    # True vertex bounds (bound_box corners inflate under the OBJ importer's
    # axis-conversion rotation, which skewed height/centre on the OBJ source).
    import numpy as _np
    co = _np.empty((len(ob.data.vertices), 3), dtype=_np.float32)
    ob.data.vertices.foreach_get("co", co.ravel())
    m = _np.array(ob.matrix_world)
    world = co @ m[:3, :3].T + m[:3, 3]
    mn = Vector(world.min(axis=0).tolist())
    mx = Vector(world.max(axis=0).tolist())
    return mn, mx


def tri_count(ob):
    return sum(max(0, len(p.vertices) - 2) for p in ob.data.polygons)


os.makedirs(TEX_DIR, exist_ok=True)
os.makedirs(RES_DIR, exist_ok=True)

bpy.ops.wm.read_factory_settings(use_empty=True)
bpy.ops.wm.obj_import(filepath=SRC)

# Real textures from Map.rar: diffuse + opacity composited to RGBA.
tex_specs = {
    "needle":  ("ChristmasScotsPineNeedle.jpg", "ChristmasScotsPineNeedle_Opacity.jpg"),
    "needle2": ("ChristmasScotchPineNeedle2.jpg", "ChristmasScotchPineNeedle2_Opacity.jpg"),
    "needle3": ("ChristmasScotchPineNeedle3.jpg", "ChristmasScotchPineNeedle3_Opacity.jpg"),
    "cap":     ("Cap_01.jpg", "Cap_01_Opacity.jpg"),
    "bark":    ("ChristmasScotsPineBark.jpg", None),
}
images = {}
for key, (diff, op) in tex_specs.items():
    img = composite(diff, op, f"PineTex_{key}")
    images[key] = img
    save_image(img, os.path.join(TEX_DIR, f"{key}.png"))
    shutil.copyfile(os.path.join(TEX_DIR, f"{key}.png"), os.path.join(RES_DIR, f"{key}.png"))

# Materials keep the original slot names so Unity-side name binding works.
mat_by_src = {
    "ChristmasScotsPineNeedle_Mat": make_material("ChristmasScotsPineNeedle_Mat", images["needle"], True),
    "ChristmasScotchPineNeedle2_Mat": make_material("ChristmasScotchPineNeedle2_Mat", images["needle2"], True),
    "ChristmasScotchPineNeedle3_Mat": make_material("ChristmasScotchPineNeedle3_Mat", images["needle3"], True),
    "Cap_01_Mat": make_material("Cap_01_Mat", images["cap"], True),
    "ChristmasScotsPineBark_Mat": make_material("ChristmasScotsPineBark_Mat", images["bark"], False),
}
fallback_mat = mat_by_src["ChristmasScotsPineBark_Mat"]

trees = [o for o in bpy.data.objects if o.type == "MESH"]
print(f"FOUND trees: {[t.name for t in trees]}")
for idx, ob in enumerate(trees, 1):
    t0 = time.time()
    me = ob.data
    src_names = [m.name if m else "" for m in me.materials]
    # Reassign slots (same order) to our textured materials by original name.
    me.materials.clear()
    for name in src_names:
        me.materials.append(mat_by_src.get(name, fallback_mat))

    mn, mx = world_bounds(ob)
    height = max(mx.z - mn.z, 0.01)
    s = TARGET_HEIGHT / height
    centre = Vector(((mn.x + mx.x) / 2, (mn.y + mx.y) / 2, mn.z))
    m = Matrix.Diagonal((s, s, s, 1.0)) @ Matrix.Translation(-centre) @ ob.matrix_world
    me.transform(m)
    ob.matrix_world = Matrix.Identity(4)

    # Reduce by deleting whole needle card components (connected face groups):
    # survivors keep their original needle geometry/texture mapping intact,
    # unlike collapse-decimation which merges cards into paper-like shards.
    parent = list(range(len(me.polygons)))

    def find(x):
        while parent[x] != x:
            parent[x] = parent[parent[x]]
            x = parent[x]
        return x

    edge_first = {}
    for poly in me.polygons:
        verts = poly.vertices
        for i in range(len(verts)):
            a, b = verts[i], verts[(i + 1) % len(verts)]
            key = (a, b) if a < b else (b, a)
            if key in edge_first:
                ra, rb = find(poly.index), find(edge_first[key])
                if ra != rb:
                    parent[ra] = rb
            else:
                edge_first[key] = poly.index

    from collections import defaultdict
    comp_mats = defaultdict(set)
    for poly in me.polygons:
        comp_mats[find(poly.index)].add(src_names[poly.material_index] if poly.material_index < len(src_names) else "")
    rng = np.random.default_rng(1000 + idx)
    keep_comp = {}
    protected_comp = {}
    for root, names in comp_mats.items():
        protected = any("Bark" in n or "Cap" in n for n in names)
        protected_comp[root] = protected
        keep_comp[root] = protected or (rng.random() < KEEP_FRACTION)
    delete_idx = {p.index for p in me.polygons if not keep_comp[find(p.index)]}
    print(f"  components={len(comp_mats)} deleting faces={len(delete_idx)}/{len(me.polygons)}")

    # Centroid per kept needle component (for coverage-restoring scale-up).
    from collections import defaultdict as _dd
    comp_verts = _dd(set)
    for p in me.polygons:
        r = find(p.index)
        if keep_comp[r] and not protected_comp[r]:
            comp_verts[r].update(p.vertices)
    vert_pos = np.empty((len(me.vertices), 3), dtype=np.float32)
    me.vertices.foreach_get("co", vert_pos.ravel())
    new_pos = vert_pos.copy()
    for r, vset in comp_verts.items():
        idxs = np.fromiter(vset, dtype=int)
        c = vert_pos[idxs].mean(axis=0)
        new_pos[idxs] = c + (vert_pos[idxs] - c) * COMPONENT_SCALE
    me.vertices.foreach_set("co", new_pos.ravel())

    bm = bmesh.new()
    bm.from_mesh(me)
    bm.faces.ensure_lookup_table()
    if delete_idx:
        bmesh.ops.delete(bm, geom=[bm.faces[i] for i in delete_idx], context='FACES_ONLY')
    loose = [v for v in bm.verts if not v.link_faces]
    if loose:
        bmesh.ops.delete(bm, geom=loose, context='VERTS')
    bm.to_mesh(me)
    bm.free()

    # Random thinning may delete the lowest skirt tips; re-align the base to
    # the pivot so trees sit on the ground.
    _co = np.empty((len(me.vertices), 3), dtype=np.float32)
    me.vertices.foreach_get("co", _co.ravel())
    _minz = float(_co[:, 2].min()) if len(_co) else 0.0
    if abs(_minz) > 1e-5:
        _co[:, 2] -= _minz
        me.vertices.foreach_set("co", _co.ravel())
        print(f"  base-align: shifted z by {-_minz:.3f} m")

    ob.name = f"Pine{idx}"
    ob.data.name = f"Pine{idx}Mesh"
    print(f"VARIANT {ob.name}: tris={tri_count(ob)} verts={len(me.vertices)} time={time.time()-t0:.1f}s")

for ob in list(bpy.data.objects):
    if ob.type != "MESH":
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
