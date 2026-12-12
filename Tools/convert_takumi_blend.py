"""Convert the downloaded Takumi AE86 .blend (Sketchfab scene) into the game.

Run: blender --background --python Tools/convert_takumi_blend.py

What it does:
- Opens Downloads/takumi+AE86+tureno.blend (Blender 4.2 Sketchfab import)
- Deletes the giant ground plane (world extent > 25 m)
- Names the four wheel groups Wheel_FL/FR/RL/RR (by world position; car front is -Y
  in the source scene) and their child meshes Wheel_XX_n, so the Unity factory's
  wheel detection/orientation works unchanged
- Renames the main white body material to Paint_White (garage custom-paint slots)
- Exports Models/takumi_ae86.glb (source) and overwrites the in-game
  Assets/KareraSpec/Resources/Models/trueno.fbx (hierarchy preserved, textures embedded)
"""
import bpy
import os
import math
import numpy as np
from mathutils import Vector

BLEND = r"C:\Users\benedict\Downloads\takumi+AE86+tureno.blend"
ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
GLB_OUT = os.path.join(ROOT, "Models", "takumi_ae86.glb")
FBX_OUT = os.path.join(ROOT, "Assets", "KareraSpec", "Resources", "Models", "trueno.fbx")


def world_bounds(ob):
    pts = [ob.matrix_world @ Vector(c) for c in ob.bound_box]
    mn = Vector((min(p.x for p in pts), min(p.y for p in pts), min(p.z for p in pts)))
    mx = Vector((max(p.x for p in pts), max(p.y for p in pts), max(p.z for p in pts)))
    return mn, mx


bpy.ops.wm.open_mainfile(filepath=BLEND)

# 1) Delete giant ground/backdrop meshes (world extent > 25 m in any axis).
removed = []
for ob in list(bpy.data.objects):
    if ob.type != "MESH":
        continue
    mn, mx = world_bounds(ob)
    if max(mx.x - mn.x, mx.y - mn.y, mx.z - mn.z) > 25.0:
        removed.append(ob.name)
        bpy.data.objects.remove(ob, do_unlink=True)
print("REMOVED_GROUND:", removed)

# 2) Rename wheel groups by world position. Car front is -Y in this scene.
wheel_groups = []
for ob in bpy.data.objects:
    if ob.type != "EMPTY":
        continue
    mesh_children = [c for c in ob.children if c.type == "MESH"]
    if len(mesh_children) < 2:
        continue
    wp = ob.matrix_world.translation
    if abs(wp.x) < 1.0 and abs(wp.y) < 1.0:
        continue  # body group at origin
    wheel_groups.append(ob)
wheel_groups.sort(key=lambda o: o.matrix_world.translation.y)
front_pair = wheel_groups[:2]
rear_pair = wheel_groups[2:]
def assign(pair, fl_name, fr_name, label):
    # Facing -Y: left side of the car is +X.
    pair_sorted = sorted(pair, key=lambda o: o.matrix_world.translation.x)
    fr, fl = pair_sorted[0], pair_sorted[1]
    for ob, nm in ((fl, fl_name), (fr, fr_name)):
        ob.name = nm
        for idx, child in enumerate([c for c in ob.children if c.type == "MESH"], 1):
            child.name = f"{nm}_{idx}"
        print(f"WHEEL {label}: {nm} at {tuple(round(v,2) for v in ob.matrix_world.translation)}")
assign(front_pair, "Wheel_FL", "Wheel_FR", "front")
assign(rear_pair, "Wheel_RL", "Wheel_RR", "rear")

# 3) Name the main white body material Paint_White (largest mesh by surface area).
def mesh_area(ob):
    return sum(p.area for p in ob.data.polygons)
body_ob = max((o for o in bpy.data.objects if o.type == "MESH"), key=mesh_area)
for slot in body_ob.material_slots:
    if slot.material:
        slot.material.name = "Paint_White"
        print(f"PAINT material renamed on {body_ob.name}: Paint_White")

os.makedirs(os.path.dirname(GLB_OUT), exist_ok=True)
os.makedirs(os.path.dirname(FBX_OUT), exist_ok=True)

# 4) GLB source export (whole remaining scene).
try:
    bpy.ops.export_scene.gltf(filepath=GLB_OUT, export_format="GLB", use_selection=False)
    print(f"EXPORTED_GLb {GLB_OUT} ({os.path.getsize(GLB_OUT)} bytes)")
except Exception as e:
    print(f"GLB export failed (non-fatal): {e}")

# 4b) Flatten: bake world transforms into unique mesh data (the Sketchfab
# hierarchy's node scales corrupt FBX unit conversion otherwise). Wheel mesh
# origins move to their wheel centres; all objects become scene-root level.
from mathutils import Matrix
for ob in list(bpy.data.objects):
    if ob.type != "MESH":
        continue
    mw = ob.matrix_world.copy()
    centre = Vector((0.0, 0.0, 0.0))
    p = ob.parent
    while p is not None:
        if p.name.startswith("Wheel_"):
            centre = p.matrix_world.translation.copy()
            break
        p = p.parent
    me = ob.data.copy()
    me.transform(Matrix.Translation(-centre) @ mw)
    ob.data = me
    ob.parent = None
    ob.matrix_world = Matrix.Translation(centre)
print("FLATTENED meshes at world scale")

# 4c) Un-steer the wheels: the source model poses the FRONT wheels turned
# (~33 deg in the ground XY plane), which baked into the spin pivots made
# front tyres sit angled and spin crooked in-game. Align each wheel's axle
# (smallest PCA axis, projected to XY) to X by rotating verts about Z
# through the wheel centre (origin in flattened local space). Rears are
# already aligned (no-op).
for ob in bpy.data.objects:
    if ob.type != "MESH" or not ob.name.startswith("Wheel_"):
        continue
    me = ob.data
    pts = np.empty((len(me.vertices), 3), dtype=np.float32)
    me.vertices.foreach_get("co", pts.ravel())
    if len(pts) < 10:
        continue
    cov = np.cov((pts - pts.mean(axis=0)).T)
    vals, vecs = np.linalg.eigh(cov)
    axle = vecs[:, int(np.argmin(vals))]
    # Blender ground plane is XY (Z up): steer yaw lives there.
    ax_xy = np.array([axle[0], axle[1]], dtype=np.float64)
    n = np.linalg.norm(ax_xy)
    if n < 0.2:
        continue
    ax_xy /= n
    yaw = math.atan2(ax_xy[1], ax_xy[0])
    if abs(math.degrees(yaw)) < 1.5 or abs(abs(math.degrees(yaw)) - 180.0) < 1.5:
        continue
    me.transform(Matrix.Rotation(-yaw, 4, 'Z'))
    print(f"UNSTEER {ob.name}: yaw {math.degrees(yaw):.1f} deg -> axle aligned to X")

# 5) FBX for Unity (flat objects, wheel origins at centres, textures embedded).
fbx_kwargs = dict(
    filepath=FBX_OUT,
    use_selection=False,
    apply_unit_scale=True,
    axis_forward="-Z",
    axis_up="Y",
    object_types={"MESH"},
    mesh_smooth_type="OFF",
    bake_anim=False,
    bake_space_transform=True,
)
try:
    bpy.ops.export_scene.fbx(embed_textures=True, **fbx_kwargs)
except TypeError:
    bpy.ops.export_scene.fbx(**fbx_kwargs)
print(f"EXPORTED_FBX {FBX_OUT} ({os.path.getsize(FBX_OUT)} bytes)")
print("DONE")
