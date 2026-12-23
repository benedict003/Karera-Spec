"""Convert the Downloads grass vegetation field patch into the FullMap
near-car grass model (Dec 23 2026).

Source: C:/Users/benedict/Downloads/Grass vegetation_a.fbx (5.0 x 4.5 m,
0.91 m tall field patch of crossed grass cards, 248 tris, UVs on the centre
cell of the 3072 sq vegetation_a.png atlas).

Run:
  blender --background --factory-startup --python Tools/import_grass_veg.py

Outputs:
  Assets/KareraSpec/Resources/Models/GrassVegetation/grass_vegetation_a.fbx

Export uses bake_space_transform=True (same as Tools/import_corn.py): without
it Unity keeps the Blender Z-up mesh data unlifted, and the patch imports
lying flat on the ground (grass "sideways" bug, Dec 23 2026).
"""
import os
import bpy

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
SRC = r"C:/Users/benedict/Downloads/Grass vegetation_a.fbx"
OUT_FBX = os.path.join(ROOT, "Assets", "KareraSpec", "Resources", "Models",
                       "GrassVegetation", "grass_vegetation_a.fbx")

# Source atlas cell of the centre grass plant (UV space of vegetation_a.png).
U0, U1 = 0.28499, 0.61928
V0, V1 = 0.42284, 0.68840


def main():
    bpy.ops.wm.read_factory_settings(use_empty=True)
    bpy.ops.import_scene.fbx(filepath=SRC)
    meshes = [o for o in bpy.context.scene.objects if o.type == "MESH"]
    if not meshes:
        raise RuntimeError("no mesh in " + SRC)
    bpy.ops.object.select_all(action="DESELECT")
    for o in meshes:
        o.select_set(True)
    bpy.context.view_layer.objects.active = meshes[0]
    bpy.ops.object.transform_apply(location=True, rotation=True, scale=True)

    for o in meshes:
        me = o.data
        uvs = me.uv_layers.active.data
        for l in uvs:
            l.uv.x = (l.uv.x - U0) / (U1 - U0)
            l.uv.y = (l.uv.y - V0) / (V1 - V0)
        xs = [v.co.x for v in me.vertices]
        ys = [v.co.y for v in me.vertices]
        zs = [v.co.z for v in me.vertices]
        cx = (min(xs) + max(xs)) * 0.5
        cy = (min(ys) + max(ys)) * 0.5
        mz = min(zs)
        for v in me.vertices:
            v.co.x -= cx
            v.co.y -= cy
            v.co.z -= mz
        me.update()
        print("GRASSVEG", o.name, "bounds",
              round(max(xs) - min(xs), 3), round(max(ys) - min(ys), 3),
              round(max(zs) - min(zs), 3), "tris", sum(len(p.vertices) - 2 for p in me.polygons))

    os.makedirs(os.path.dirname(OUT_FBX), exist_ok=True)
    bpy.ops.export_scene.fbx(
        filepath=OUT_FBX,
        use_selection=True,
        apply_unit_scale=True,
        apply_scale_options="FBX_SCALE_ALL",
        axis_forward="-Z",
        axis_up="Y",
        object_types={"MESH"},
        mesh_smooth_type="FACE",
        bake_anim=False,
        path_mode="AUTO",
        embed_textures=False,
        bake_space_transform=True,
    )
    print("GRASSVEG wrote", OUT_FBX)


if __name__ == "__main__":
    main()
