"""Convert the web game's GLB cars to Unity-native FBX (separate wheel nodes kept).

Run: blender --background --python unity/tools/export-fbx.py
Converts client/public/models/{trueno,civic}.glb into
unity/KareraSpec/Assets/KareraSpec/Resources/Models/{trueno,civic}.fbx,
baking each object's rotation/scale into its mesh so Unity wheel pivots
spin cleanly around the car-local X axis.
"""
import bpy
import os
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
OUT_DIR = ROOT / "unity" / "KareraSpec" / "Assets" / "KareraSpec" / "Resources" / "Models"
CARS = {"trueno": "trueno.glb", "civic": "civic.glb"}


def convert(car_id, glb_name):
    bpy.ops.object.select_all(action="SELECT")
    bpy.ops.object.delete(use_global=False)
    src = ROOT / "client" / "public" / "models" / glb_name
    bpy.ops.import_scene.gltf(filepath=str(src))
    for ob in bpy.context.scene.objects:
        print(f"{car_id} object: {ob.name} type={ob.type} loc={tuple(round(v, 2) for v in ob.location)} rot={tuple(round(v, 2) for v in ob.rotation_euler)}")
    # Bake rotation/scale into mesh data (keep translations: wheel positions).
    for ob in list(bpy.context.scene.objects):
        if ob.type != "MESH":
            continue
        bpy.ops.object.select_all(action="DESELECT")
        ob.select_set(True)
        bpy.context.view_layer.objects.active = ob
        bpy.ops.object.transform_apply(location=False, rotation=True, scale=True)
    OUT_DIR.mkdir(parents=True, exist_ok=True)
    dst = OUT_DIR / f"{car_id}.fbx"
    kwargs = dict(
        filepath=str(dst),
        use_selection=False,
        apply_unit_scale=True,
        axis_forward="-Z",
        axis_up="Y",
        object_types={"MESH"},
        mesh_smooth_type="OFF",
        bake_anim=False,
    )
    try:
        bpy.ops.export_scene.fbx(bake_space_transform=True, **kwargs)
    except TypeError:
        bpy.ops.export_scene.fbx(**kwargs)
    print(f"EXPORTED {dst} ({dst.stat().st_size} bytes)")


for car_id, glb_name in CARS.items():
    convert(car_id, glb_name)
