"""
Six props and the pit crew, all under 2k triangles each.

Each prop is its own object in one GLB, so the client can instance any of them
without a second file. The crew ships as separate figures so the game can pose
them on the stepped clock.

    blender --background --python blender/props.py
"""

import math
import os
import sys

import bpy

sys.path.append(os.path.dirname(os.path.abspath(__file__)))

from clay_common import (  # noqa: E402
    MODELS,
    assign_material,
    clay_cylinder,
    clay_material,
    ensure_dirs,
    export_glb,
    join,
    reset_scene,
    rounded_box,
    thumb_it,
    tri_count,
)


def palm_tree():
    bark = clay_material("clay_bark", (0.26, 0.17, 0.11), 0.95)
    leaf = clay_material("clay_leaf", (0.16, 0.36, 0.12), 0.9)

    trunk = clay_cylinder("palm_trunk", 0.24, 3.4, segments=9, location=(0, 0, 1.7), axis="Z")
    assign_material(trunk, bark)
    thumb_it(trunk, amount=0.05, scale=1.4, seed=3)

    fronds = []
    for i in range(7):
        ang = (i / 7) * math.tau
        frond = rounded_box(f"frond_{i}", (0.5, 2.4, 0.12), radius=0.06, segments=2)
        frond.location = (math.cos(ang) * 1.0, math.sin(ang) * 1.0, 3.5)
        frond.rotation_euler = (math.radians(-18), 0, ang)
        bpy.ops.object.transform_apply(location=True, rotation=True)
        assign_material(frond, leaf)
        fronds.append(frond)
    canopy = join(fronds, "palm_canopy")
    tree = join([trunk, canopy], "prop_palm")
    return tree


def rock():
    mat = clay_material("clay_stone", (0.34, 0.27, 0.22), 0.97)
    bpy.ops.mesh.primitive_ico_sphere_add(subdivisions=2, radius=1.0)
    obj = bpy.context.active_object
    obj.name = "prop_rock"
    obj.scale = (1.3, 1.0, 0.72)
    bpy.ops.object.transform_apply(scale=True)
    thumb_it(obj, amount=0.22, scale=1.1, seed=11)
    for poly in obj.data.polygons:
        poly.use_smooth = True
    assign_material(obj, mat)
    return obj


def barrier():
    paint = clay_material("clay_barrier", (0.78, 0.30, 0.14), 0.9)
    rail = rounded_box("prop_barrier", (2.4, 0.26, 0.62), radius=0.14, segments=3)
    rail.location = (0, 0, 0.44)
    bpy.ops.object.transform_apply(location=True)
    thumb_it(rail, amount=0.02, scale=2.0, seed=5)
    assign_material(rail, paint)
    return rail


def sign():
    post_mat = clay_material("clay_post", (0.22, 0.20, 0.19), 0.95)
    face_mat = clay_material("clay_sign", (0.88, 0.80, 0.55), 0.88)
    post = clay_cylinder("sign_post", 0.09, 1.8, segments=8, location=(0, 0, 0.9), axis="Z")
    assign_material(post, post_mat)
    board = rounded_box("sign_board", (1.5, 0.12, 0.95), radius=0.09, segments=2)
    board.location = (0, 0, 1.75)
    bpy.ops.object.transform_apply(location=True)
    thumb_it(board, amount=0.012, scale=2.6, seed=17)
    assign_material(board, face_mat)
    # A chunky arrow pressed into the face, so the sign reads without a texture.
    arrow_mat = clay_material("clay_arrow", (0.62, 0.14, 0.08), 0.9)
    arrow = rounded_box("sign_arrow", (0.72, 0.06, 0.16), radius=0.05, segments=2)
    arrow.location = (0.06, -0.09, 1.75)
    bpy.ops.object.transform_apply(location=True)
    assign_material(arrow, arrow_mat)
    return join([post, board, arrow], "prop_sign")


def tyres():
    rubber = clay_material("clay_rubber", (0.09, 0.09, 0.10), 0.98)
    stack = []
    for i in range(3):
        t = clay_cylinder(
            f"tyre_{i}", 0.52, 0.34, segments=14, location=(0, 0, 0.18 + i * 0.36), axis="Z"
        )
        assign_material(t, rubber)
        stack.append(t)
    return join(stack, "prop_tyres")


def fuel_pump():
    body_mat = clay_material("clay_pump", (0.70, 0.56, 0.16), 0.9)
    dark_mat = clay_material("clay_pump_dark", (0.16, 0.15, 0.15), 0.94)
    base = rounded_box("pump_body", (0.62, 0.42, 1.25), radius=0.12, segments=3)
    base.location = (0, 0, 0.63)
    bpy.ops.object.transform_apply(location=True)
    thumb_it(base, amount=0.01, scale=3.0, seed=23)
    assign_material(base, body_mat)
    head = rounded_box("pump_head", (0.5, 0.34, 0.3), radius=0.08, segments=2)
    head.location = (0, -0.04, 1.34)
    bpy.ops.object.transform_apply(location=True)
    assign_material(head, dark_mat)
    return join([base, head], "prop_pump")


def crew_member(name, colour, pose_lean=0.0):
    """A stubby figure with the arms and lean baked in, so no rig is needed."""
    suit = clay_material(f"clay_{name}", colour, 0.92)
    skin = clay_material("clay_skin", (0.62, 0.42, 0.30), 0.9)

    torso = rounded_box(f"{name}_torso", (0.46, 0.30, 0.62), radius=0.16, segments=3)
    torso.location = (0, 0, 0.92)
    bpy.ops.object.transform_apply(location=True)
    thumb_it(torso, amount=0.012, scale=3.0, seed=31)
    assign_material(torso, suit)

    head = rounded_box(f"{name}_head", (0.34, 0.32, 0.32), radius=0.14, segments=3)
    head.location = (0, 0, 1.36)
    bpy.ops.object.transform_apply(location=True)
    assign_material(head, skin)

    helmet = rounded_box(f"{name}_helmet", (0.40, 0.38, 0.22), radius=0.11, segments=3)
    helmet.location = (0, 0, 1.47)
    bpy.ops.object.transform_apply(location=True)
    assign_material(helmet, suit)

    parts = [torso, head, helmet]
    for sx in (-1, 1):
        arm = rounded_box(f"{name}_arm_{sx}", (0.14, 0.14, 0.52), radius=0.06, segments=2)
        arm.location = (sx * 0.28, -0.04, 0.92)
        arm.rotation_euler = (math.radians(pose_lean * 30), 0, math.radians(sx * 12))
        bpy.ops.object.transform_apply(location=True, rotation=True)
        assign_material(arm, suit)
        parts.append(arm)
        leg = rounded_box(f"{name}_leg_{sx}", (0.17, 0.17, 0.58), radius=0.07, segments=2)
        leg.location = (sx * 0.13, 0, 0.29)
        bpy.ops.object.transform_apply(location=True)
        assign_material(leg, suit)
        parts.append(leg)

    return join(parts, name)


def main():
    ensure_dirs()
    reset_scene()

    props = {
        "palm": palm_tree(),
        "rock": rock(),
        "barrier": barrier(),
        "sign": sign(),
        "tyres": tyres(),
        "pump": fuel_pump(),
    }
    for name, obj in props.items():
        print(f"  prop {name}: {tri_count(obj)} tris")

    # Sit them in a row so the file is inspectable by eye.
    for i, obj in enumerate(props.values()):
        obj.location = (i * 2.6 - 6.5, 0, 0)

    export_glb(os.path.join(MODELS, "props.glb"), list(props.values()))

    crew = [
        crew_member("crew_idle", (0.20, 0.32, 0.62), 0.0),
        crew_member("crew_flag", (0.74, 0.18, 0.10), 0.9),
        crew_member("crew_fuel", (0.16, 0.44, 0.36), -0.6),
    ]
    for i, obj in enumerate(crew):
        obj.location = (i * 1.1 - 1.1, 0, 0)
        print(f"  crew {obj.name}: {tri_count(obj)} tris")
    export_glb(os.path.join(MODELS, "pit_crew.glb"), crew)
    print("props: done")


if __name__ == "__main__":
    main()
