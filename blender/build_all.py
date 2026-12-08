"""
One command for the whole asset pipeline.

    blender --background --python blender/build_all.py

Runs the texture bake, the cars, the props and the pit crew, then prints a
budget report. Each step is idempotent: rerunning overwrites its own output and
touches nothing else.
"""

import os
import runpy
import sys

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.append(HERE)

from clay_common import MODELS, TEX, tri_count  # noqa: E402

import bpy  # noqa: E402


def run(script, argv=None):
    print(f"\n=== {script} ===")
    saved = sys.argv
    sys.argv = ["blender", "--"] + (argv or [])
    try:
        runpy.run_path(os.path.join(HERE, script), run_name="__main__")
    finally:
        sys.argv = saved


def report():
    print("\n=== budget ===")
    total = 0
    for name in sorted(os.listdir(MODELS)):
        if not name.endswith(".glb"):
            continue
        path = os.path.join(MODELS, name)
        size = os.path.getsize(path)
        total += size
        print(f"  {name:<22} {size / 1024:7.1f} KB")
    print(f"  {'models total':<22} {total / 1024:7.1f} KB")
    if os.path.isdir(TEX):
        tex = sum(
            os.path.getsize(os.path.join(TEX, f)) for f in os.listdir(TEX) if f.endswith(".png")
        )
        print(f"  {'textures total':<22} {tex / 1024:7.1f} KB")


def main():
    run("clay_maps.py", ["--size", "1024", "--out", "client/public/tex", "--seed", "7"])
    run("cars.py")
    run("props.py")

    # Re-open the scene files are not kept, so the tri report comes from a fresh
    # import of what was just written.
    print("\n=== triangle counts ===")
    from clay_common import reset_scene

    reset_scene()
    for name in sorted(os.listdir(MODELS)):
        if not name.endswith(".glb"):
            continue
        bpy.ops.import_scene.gltf(filepath=os.path.join(MODELS, name))
    for obj in sorted([o for o in bpy.data.objects if o.type == "MESH"], key=lambda o: o.name):
        print(f"  {obj.name:<24} {tri_count(obj):5d} tris")

    report()


if __name__ == "__main__":
    main()
