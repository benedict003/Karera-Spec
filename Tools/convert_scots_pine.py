"""Convert the downloaded Christmas Scots Pine FBX into a game-ready pine.

Run: blender --background --python Tools/convert_scots_pine.py

The source pack (5 tree variants, ~400k tris each, cm units) references an
external Map/ texture folder that was not in the .rar, so the diffuse+alpha
textures are synthesized procedurally here (dense needle tufts, streaky bark)
and embedded into the export. Each variant is flattened (pivot at base,
~7 m tall), decimated to ~8k tris, loose verts cleaned, and its 5 material
slots merged to 2 (foliage alpha-cutout + bark) for draw-count efficiency.

Outputs:
- Assets/KareraSpec/Resources/Models/pine.fbx (5 variant meshes, textures embedded)
- Models/pine_textures/{needle,bark}.png (generated sources, for re-exports)
"""
import bpy
import bmesh
import math
import os
import time
import numpy as np
from mathutils import Matrix, Vector

SRC = r"C:\Users\benedict\AppData\Local\Temp\opencode\scots_pine\Christmas_Scots Pine-vray.FBX"
ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
FBX_OUT = os.path.join(ROOT, "Assets", "KareraSpec", "Resources", "Models", "pine.fbx")
TEX_DIR = os.path.join(ROOT, "Models", "pine_textures")
TARGET_HEIGHT = 7.0
DECIMATE_RATIO = 0.02


def make_needle_image():
    S = 512
    rng = np.random.default_rng(1234)
    col = np.zeros((S, S, 3), dtype=np.float32)
    cov = np.zeros((S, S), dtype=np.float32)
    dark = np.array([0.13, 0.27, 0.10], dtype=np.float32)
    tip = np.array([0.50, 0.70, 0.32], dtype=np.float32)

    def plot(x, y, c):
        xi, yi = int(x), int(y)
        for dx in (0, 1):
            for dy in (0, 1):
                xx, yy = xi + dx, yi + dy
                if 0 <= xx < S and 0 <= yy < S:
                    cov[yy, xx] = 1.0
                    col[yy, xx] = c

    def needle(x0, y0, ang, length, bright):
        steps = max(6, int(length / 2))
        base = dark * bright
        for i in range(steps):
            t = i / max(1, steps - 1)
            x = x0 + math.cos(ang) * length * t
            y = y0 + math.sin(ang) * length * t
            c = base + (tip - dark) * (t * bright)
            plot(x, y, c)
            if t < 0.55:
                plot(x + 1, y, c * 0.9)

    # Tuft clusters: radiating needle fans.
    for _ in range(240):
        cx, cy = rng.uniform(20, S - 20), rng.uniform(20, S - 20)
        fan = rng.uniform(0, 2 * math.pi)
        n = int(rng.integers(12, 24))
        bright = rng.uniform(0.75, 1.35)
        for _ in range(n):
            ang = fan + rng.uniform(-1.1, 1.1)
            needle(cx, cy, ang, rng.uniform(35, 95), bright)
    # Sparse filler needles everywhere for density in any UV subregion.
    for _ in range(900):
        needle(rng.uniform(0, S), rng.uniform(0, S), rng.uniform(0, 2 * math.pi),
               rng.uniform(25, 70), rng.uniform(0.6, 1.2))

    img = bpy.data.images.new("PineNeedleTex", S, S, alpha=True)
    rgba = np.zeros((S, S, 4), dtype=np.float32)
    rgba[..., :3] = col
    rgba[..., 3] = cov
    img.pixels.foreach_set(rgba.ravel().tolist())
    img.update()
    return img


def make_bark_image():
    S = 512
    rng = np.random.default_rng(99)
    xs = np.arange(S, dtype=np.float32)
    shade = np.full(S, 0.5, dtype=np.float32)
    for k, amp in ((1, 0.16), (3, 0.12), (7, 0.09), (13, 0.06), (29, 0.035)):
        shade += amp * np.sin(2 * np.pi * k * xs / S + rng.uniform(0, 6.28))
    shade = (shade - shade.min()) / (shade.max() - shade.min() + 1e-6)
    yy = np.arange(S, dtype=np.float32)[:, None]
    xx = np.tile(xs, (S, 1))
    v = shade[None, :] * (0.9 + 0.1 * np.sin(yy * 0.13 + xx * 0.02))
    v += rng.normal(0, 0.035, (S, S)).astype(np.float32)
    # Dark vertical cracks (drawn on the shade field, x wraps).
    for _ in range(220):
        x0 = int(rng.uniform(0, S)); y0 = int(rng.uniform(0, S)); ln = int(rng.integers(15, 80))
        for j in range(ln):
            v[(y0 + j) % S, (x0 + int(math.sin(j * 0.3) * 1.5)) % S] -= 0.35
    v = np.clip(v, 0, 1)
    dark = np.array([0.23, 0.15, 0.09], dtype=np.float32)
    light = np.array([0.62, 0.47, 0.33], dtype=np.float32)
    rgb = dark[None, None, :] + (light - dark)[None, None, :] * v[..., None]
    rgba = np.zeros((S, S, 4), dtype=np.float32)
    rgba[..., :3] = rgb
    rgba[..., 3] = 1.0
    img = bpy.data.images.new("PineBarkTex", S, S, alpha=True)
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
    pts = [ob.matrix_world @ Vector(c) for c in ob.bound_box]
    mn = Vector((min(p.x for p in pts), min(p.y for p in pts), min(p.z for p in pts)))
    mx = Vector((max(p.x for p in pts), max(p.y for p in pts), max(p.z for p in pts)))
    return mn, mx


def tri_count(ob):
    return sum(max(0, len(p.vertices) - 2) for p in ob.data.polygons)


os.makedirs(TEX_DIR, exist_ok=True)
os.makedirs(os.path.dirname(FBX_OUT), exist_ok=True)

bpy.ops.wm.read_factory_settings(use_empty=True)
bpy.ops.import_scene.fbx(filepath=SRC)

# Textures/materials after the factory reset (it would wipe them otherwise).
needle_img = make_needle_image()
bark_img = make_bark_image()
save_image(needle_img, os.path.join(TEX_DIR, "needle.png"))
save_image(bark_img, os.path.join(TEX_DIR, "bark.png"))

fol_mat = make_material("PineFoliage", needle_img, alpha_clip=True)
bark_mat = make_material("PineBark", bark_img, alpha_clip=False)

trees = [o for o in bpy.data.objects if o.type == "MESH"]
print(f"FOUND trees: {[t.name for t in trees]}")
for idx, ob in enumerate(trees, 1):
    t0 = time.time()
    me = ob.data
    src_names = [m.name if m else "" for m in me.materials]
    # Remap slots -> 0 foliage (needle*), 1 bark (bark/cap/other).
    for poly in me.polygons:
        src = src_names[poly.material_index] if poly.material_index < len(src_names) else ""
        poly.material_index = 1 if ("Bark" in src or "Cap" in src) else 0
    me.materials.clear()
    me.materials.append(fol_mat)
    me.materials.append(bark_mat)

    mn, mx = world_bounds(ob)
    height = max(mx.z - mn.z, 0.01)
    s = TARGET_HEIGHT / height
    centre = Vector(((mn.x + mx.x) / 2, (mn.y + mx.y) / 2, mn.z))
    m = Matrix.Diagonal((s, s, s, 1.0)) @ Matrix.Translation(-centre) @ ob.matrix_world
    me.transform(m)
    ob.matrix_world = Matrix.Identity(4)

    bpy.context.view_layer.objects.active = ob
    ob.select_set(True)
    mod = ob.modifiers.new("Decimate", 'DECIMATE')
    mod.decimate_type = 'COLLAPSE'
    mod.ratio = DECIMATE_RATIO
    mod.use_collapse_triangulate = True
    bpy.ops.object.modifier_apply(modifier=mod.name)

    bm = bmesh.new()
    bm.from_mesh(me)
    loose = [v for v in bm.verts if not v.link_faces]
    if loose:
        bmesh.ops.delete(bm, geom=loose, context='VERTS')
    bm.to_mesh(me)
    bm.free()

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
