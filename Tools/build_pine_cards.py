"""Rebuild the Scots pine foliage as structured crossed frond cards.

Run: blender --background --python Tools/build_pine_cards.py

The source foliage is ~149k disconnected needle cards/clusters. Randomly
deleting components (previous approach) leaves orphan fronds floating off
the branch skeleton — a mess up close. Instead: keep the real trunk/branch
geometry (bark+cap components) untouched, delete all needle faces, and place
crossed texture cards only at the original multi-face branchlet cluster
positions/orientations (PCA of each cluster). Result: clean pine silhouette
anchored to the real branches, ~13k tris/tree.

Outputs are the same as convert_scots_pine.py (pine.fbx + textures), except
variant nodes are spaced 6 m apart in the FBX for inspection in Blender
(baked into verts; PineTreeFactory recentres each mesh at load).
"""
import bpy
import math
import os
import shutil
import numpy as np
from collections import defaultdict
from mathutils import Matrix, Vector

SRC_DIR = r"C:\Users\benedict\AppData\Local\Temp\opencode\scots_pine"
SRC = r"C:\Users\benedict\AppData\Local\Temp\opencode\scots_pine_obj\Christmas_Scots Pine.obj"
MAP_DIR = os.path.join(SRC_DIR, "Map")
ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
FBX_OUT = os.path.join(ROOT, "Assets", "KareraSpec", "Resources", "Models", "pine.fbx")
RES_DIR = os.path.join(ROOT, "Assets", "KareraSpec", "Resources", "Models")
TEX_DIR = os.path.join(ROOT, "Models", "pine_textures")
TARGET_HEIGHT = 7.0
BRANCHLET_KEEP_P = 0.34      # fraction of branchlet clusters that get a card pair
CARD_INFLATE = 1.15          # card size vs source cluster extent


def load_rgba(path):
    img = bpy.data.images.load(path)
    w, h = img.size[0], img.size[1]
    return np.array(img.pixels[:], dtype=np.float32).reshape((h, w, 4)), w, h


def feather_alpha(alpha, radius=2, passes=3):
    """Soften hard alpha edges: separable box-blur the alpha channel (3 passes
    approximates a Gaussian), then remap so needle cores stay opaque while
    silhouettes melt instead of cutting like paper."""
    a = alpha.astype(np.float32)
    win = 2 * radius + 1
    for _ in range(passes):
        for axis in (1, 0):
            pad_width = [(radius, radius), (0, 0)] if axis == 0 else [(0, 0), (radius, radius)]
            padded = np.pad(a, pad_width, mode='edge')
            if axis == 1:
                cs = np.concatenate([np.zeros((padded.shape[0], 1), dtype=np.float64),
                                     np.cumsum(padded, axis=1, dtype=np.float64)], axis=1)
                a = ((cs[:, win:] - cs[:, :-win]) / win).astype(np.float32)
            else:
                cs = np.concatenate([np.zeros((1, padded.shape[1]), dtype=np.float64),
                                     np.cumsum(padded, axis=0, dtype=np.float64)], axis=0)
                a = ((cs[win:, :] - cs[:-win, :]) / win).astype(np.float32)
    return np.clip((a - 0.05) / 0.90, 0.0, 1.0)


def composite(diffuse_name, opacity_name, out_name):
    diff, w, h = load_rgba(os.path.join(MAP_DIR, diffuse_name))
    alpha = np.ones((h, w), dtype=np.float32)
    op_path = os.path.join(MAP_DIR, opacity_name) if opacity_name else None
    if op_path and os.path.exists(op_path):
        op, ow, oh = load_rgba(op_path)
        if (ow, oh) == (w, h):
            alpha = feather_alpha(op[..., :3].mean(axis=2))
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


def vertex_world_positions(ob):
    co = np.empty((len(ob.data.vertices), 3), dtype=np.float32)
    ob.data.vertices.foreach_get("co", co.ravel())
    m = np.array(ob.matrix_world)
    return co @ m[:3, :3].T + m[:3, 3]


def tri_count(ob):
    return sum(max(0, len(p.vertices) - 2) for p in ob.data.polygons)


os.makedirs(TEX_DIR, exist_ok=True)
os.makedirs(RES_DIR, exist_ok=True)

bpy.ops.wm.read_factory_settings(use_empty=True)
bpy.ops.wm.obj_import(filepath=SRC)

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
    me = ob.data
    src_names = [m.name if m else "" for m in me.materials]
    slot_mats = [mat_by_src.get(n, fallback_mat) for n in src_names]

    # Flatten: base pivot at origin, XZ centred, TARGET_HEIGHT tall.
    world = vertex_world_positions(ob)
    mn, mx = world.min(axis=0), world.max(axis=0)
    height = max(mx[2] - mn[2], 0.01)
    s = TARGET_HEIGHT / height
    centre = np.array([(mn[0] + mx[0]) / 2, (mn[1] + mx[1]) / 2, mn[2]], dtype=np.float32)
    m = Matrix.Diagonal((s, s, s, 1.0)) @ Matrix.Translation(-Vector(centre.tolist())) @ ob.matrix_world
    me.transform(m)
    ob.matrix_world = Matrix.Identity(4)

    uv_layer = me.uv_layers.active
    vert_pos = np.empty((len(me.vertices), 3), dtype=np.float32)
    me.vertices.foreach_get("co", vert_pos.ravel())

    # Components (faces sharing an edge).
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

    comps = defaultdict(list)
    for poly in me.polygons:
        comps[find(poly.index)].append(poly.index)

    rng = np.random.default_rng(2000 + idx)
    new_verts = []
    vert_remap = {}
    new_faces = []
    new_face_mats = []
    new_face_uvs = []

    def remap_vert(vi):
        if vi not in vert_remap:
            vert_remap[vi] = len(new_verts)
            new_verts.append(tuple(vert_pos[vi]))
        return vert_remap[vi]

    def add_uvs(poly):
        if uv_layer:
            return [tuple(uv_layer.data[li].uv) for li in poly.loop_indices]
        return [(0.0, 0.0)] * len(poly.vertices)

    card_count = 0
    keep_count = 0
    for root, face_idxs in comps.items():
        mat_set = {src_names[me.polygons[i].material_index] for i in face_idxs}
        protected = any("Bark" in n or "Cap" in n for n in mat_set)
        if protected:
            # Drop small bark twig components (hidden under cards anyway);
            # keep trunk/main branches and all cap pieces.
            is_cap = any("Cap" in n for n in mat_set)
            if not is_cap and len(face_idxs) < 40:
                continue
            keep_count += 1
            for fi in face_idxs:
                poly = me.polygons[fi]
                new_faces.append(tuple(remap_vert(v) for v in poly.vertices))
                new_face_mats.append(poly.material_index)
                new_face_uvs.append(add_uvs(poly))
            continue
        # Needle component: branchlets (>=3 faces) become crossed cards.
        if len(face_idxs) < 3:
            continue
        if rng.random() >= BRANCHLET_KEEP_P:
            continue
        # Majority needle material for this cluster.
        from collections import Counter
        maj = Counter(me.polygons[i].material_index for i in face_idxs).most_common(1)[0][0]
        vset = sorted({v for i in face_idxs for v in me.polygons[i].vertices})
        pts = vert_pos[np.array(vset, dtype=int)]
        cen = pts.mean(axis=0)
        cov = np.cov((pts - cen).T) if len(pts) >= 4 else np.eye(3)
        vals, vecs = np.linalg.eigh(cov)
        order = np.argsort(vals)[::-1]
        axes = [vecs[:, order[0]], vecs[:, order[1]], vecs[:, order[2]]]
        # Orient frond length (axis0) radially outward from the trunk line.
        radial = np.array([cen[0], 0.0, cen[2]], dtype=np.float64)
        if np.linalg.norm(radial) > 1e-4 and float(np.dot(axes[0], radial)) < 0:
            axes[0] = -axes[0]
        proj = [(pts - cen) @ axes[k] for k in range(3)]
        ext = [float(p.max() - p.min()) for p in proj]
        length = max(ext[0] * CARD_INFLATE, 0.18)
        width = max(ext[1] * CARD_INFLATE, 0.12)
        width2 = max(ext[2] * CARD_INFLATE, 0.12)
        a0, a1, a2 = axes
        corners_a = [cen - a0 * length / 2 - a1 * width / 2,
                     cen - a0 * length / 2 + a1 * width / 2,
                     cen + a0 * length / 2 + a1 * width / 2,
                     cen + a0 * length / 2 - a1 * width / 2]
        corners_b = [cen - a0 * length / 2 - a2 * width2 / 2,
                     cen - a0 * length / 2 + a2 * width2 / 2,
                     cen + a0 * length / 2 + a2 * width2 / 2,
                     cen + a0 * length / 2 - a2 * width2 / 2]
        for corners in (corners_a, corners_b):
            base = len(new_verts)
            new_verts.extend(tuple(float(x) for x in c) for c in corners)
            new_faces.append((base, base + 1, base + 2, base + 3))
            new_face_mats.append(maj)
            # Single-sided geometry; Unity materials are set double-sided.
            new_face_uvs.append([(0.0, 0.0), (1.0, 0.0), (1.0, 1.0), (0.0, 1.0)])
            card_count += 1

    new_mesh = bpy.data.meshes.new(f"Pine{idx}Mesh")
    new_mesh.from_pydata(new_verts, [], new_faces)
    for m in slot_mats:
        new_mesh.materials.append(m)
    for i, poly in enumerate(new_mesh.polygons):
        poly.material_index = new_face_mats[i]
        poly.use_smooth = False
    uv_new = new_mesh.uv_layers.new(name="UVMap")
    for poly, uvs in zip(new_mesh.polygons, new_face_uvs):
        for li, uv in zip(poly.loop_indices, uvs):
            uv_new.data[li].uv = uv
    new_mesh.update()

    old_mesh = ob.data
    ob.data = new_mesh
    ob.name = f"Pine{idx}"
    # Base-align (thinning may have removed lowest tips) + space variants apart
    # for inspection in Blender (node offset only; runtime uses shared mesh).
    co2 = np.empty((len(new_mesh.vertices), 3), dtype=np.float32)
    new_mesh.vertices.foreach_get("co", co2.ravel())
    minz = float(co2[:, 2].min()) if len(co2) else 0.0
    if abs(minz) > 1e-5:
        co2[:, 2] -= minz
        new_mesh.vertices.foreach_set("co", co2.ravel())
    ob.location.x = (idx - 1) * 6.0
    print(f"VARIANT {ob.name}: tris={tri_count(ob)} verts={len(new_mesh.vertices)} keptComps={keep_count} cards={card_count}")
    bpy.data.meshes.remove(old_mesh)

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
    # Baked so unit scale lands in the geometry (bake=False left a 0.01 node
    # scale that runtime mesh extraction discards -> microscopic trees).
    # The spaced node offsets bake into verts too; PineTreeFactory recentres
    # each mesh (bounds centre XZ -> 0, minY -> 0) at load.
    bake_space_transform=True,
)
try:
    bpy.ops.export_scene.fbx(embed_textures=True, **fbx_kwargs)
except TypeError:
    bpy.ops.export_scene.fbx(**fbx_kwargs)
print(f"EXPORTED_FBX {FBX_OUT} ({os.path.getsize(FBX_OUT)} bytes)")
print("DONE")
