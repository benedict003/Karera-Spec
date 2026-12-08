"""
The four clay cars. Chunky, slightly asymmetric, and under 8k triangles each.

Builds one object per car (body and wheels joined, wheels kept as a separate
object so the game can spin them) and exports a GLB per car.

    blender --background --python blender/cars.py
"""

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


# tag, base colour, body (w, l, h), cabin (w, l, h), cabin offset, wheel radius,
# wheel width, track, wheelbase, wheelbase offset
CARS = [
    ("speedster", (0.72, 0.10, 0.06), (1.90, 4.30, 0.54), (1.46, 1.66, 0.48), -0.30, 0.42, 0.30, 0.84, 1.42),
    ("coupe", (0.84, 0.82, 0.76), (1.82, 3.94, 0.64), (1.50, 1.86, 0.58), -0.16, 0.40, 0.28, 0.82, 1.34),
    ("turbo", (0.34, 0.11, 0.55), (1.96, 4.42, 0.50), (1.40, 1.58, 0.44), -0.34, 0.44, 0.32, 0.86, 1.42),
    ("eco", (0.10, 0.52, 0.49), (1.86, 3.86, 0.72), (1.52, 1.96, 0.62), -0.08, 0.38, 0.26, 0.82, 1.30),
]


def build_car(tag, body_rgb, body_size, cabin_size, cabin_off, wheel_r, wheel_w, track, wheelbase):
    mat = clay_material(f"clay_{tag}", body_rgb)
    accent = clay_material(
        f"clay_{tag}_accent", tuple(min(1.0, c * 1.9 + 0.12) for c in body_rgb), 0.86
    )
    dark = clay_material(f"clay_{tag}_trim", (0.07, 0.06, 0.06), 0.95)

    parts = []

    # transform_apply zeroes object.location, so capture the ride height first.
    # Reading it back afterwards silently buries every upper part in the body.
    deck_z = body_size[2] * 0.5 + wheel_r * 0.55
    body = rounded_box(f"{tag}_body", body_size, radius=min(body_size) * 0.48, segments=3)
    body.location = (0, 0, deck_z)
    bpy.ops.object.transform_apply(location=True)
    thumb_it(body, amount=0.016, seed=hash(tag) % 97, scale=2.1)
    assign_material(body, mat)
    parts.append(body)

    cabin = rounded_box(f"{tag}_cabin", cabin_size, radius=min(cabin_size) * 0.46, segments=3)
    cabin.location = (0, cabin_off, deck_z + body_size[2] * 0.5 + cabin_size[2] * 0.34)
    bpy.ops.object.transform_apply(location=True)
    thumb_it(cabin, amount=0.012, seed=(hash(tag) % 89) + 3, scale=2.4)
    assign_material(cabin, mat)
    parts.append(cabin)

    # Nose lip, so the front reads as a soft wedge and not a brick.
    nose = rounded_box(f"{tag}_nose", (body_size[0] * 0.84, 0.62, 0.18), radius=0.07, segments=2)
    nose.location = (0, body_size[1] * 0.47, deck_z - body_size[2] * 0.38)
    bpy.ops.object.transform_apply(location=True)
    assign_material(nose, accent)
    parts.append(nose)

    # Rear wing on two uprights.
    wing_z = deck_z + body_size[2] * 0.5 + 0.30
    wing = rounded_box(f"{tag}_wing", (body_size[0] * 0.9, 0.34, 0.09), radius=0.04, segments=2)
    wing.location = (0, -body_size[1] * 0.45, wing_z)
    bpy.ops.object.transform_apply(location=True)
    assign_material(wing, dark)
    parts.append(wing)
    for sx in (-1, 1):
        post = rounded_box(f"{tag}_post", (0.08, 0.11, 0.28), radius=0.03, segments=2)
        post.location = (sx * body_size[0] * 0.34, -body_size[1] * 0.45, wing_z - 0.15)
        bpy.ops.object.transform_apply(location=True)
        assign_material(post, dark)
        parts.append(post)

    # Headlights.
    for sx in (-1, 1):
        light = rounded_box(f"{tag}_light", (0.30, 0.09, 0.15), radius=0.05, segments=2)
        light.location = (sx * body_size[0] * 0.29, body_size[1] * 0.48, deck_z + 0.06)
        bpy.ops.object.transform_apply(location=True)
        assign_material(light, accent)
        parts.append(light)

    body_obj = join(parts, f"car_{tag}")

    wheels = []
    for sx in (-1, 1):
        for sy in (-1, 1):
            w = clay_cylinder(
                f"{tag}_wheel_{sx}_{sy}",
                wheel_r,
                wheel_w,
                segments=14,
                location=(sx * track, sy * wheelbase, wheel_r),
            )
            assign_material(w, dark)
            wheels.append(w)
    wheel_obj = join(wheels, f"wheels_{tag}")

    print(f"  {tag}: body {tri_count(body_obj)} tris, wheels {tri_count(wheel_obj)} tris")
    return body_obj, wheel_obj


def main():
    ensure_dirs()
    reset_scene()
    total = 0
    for spec in CARS:
        body, wheels = build_car(*spec)
        size = export_glb(os.path.join(MODELS, f"car_{spec[0]}.glb"), [body, wheels])
        total += size
    print(f"cars: {len(CARS)} exported, {total / 1024:.1f} MB total")


if __name__ == "__main__":
    main()
