"""
Superseded by trueno_ae86.py; kept as the previous build for reference.

This script still writes examples/cars/trueno.glb, so running it replaces the
shipped asset with the older block-out. Build the current car with
trueno_ae86.py instead.
"""

"""
The Trueno: a GT-Apex AE86 liftback, modelled from the four-view reference in
examples/cars/trueno_reference.jpg.

Three kinds of part, because the game treats them differently:

  body    the shell, the panda livery, the bumpers, the lights and the trim
  glass   the windscreen, the door and quarter windows and the hatch glass
  wheels  four of them, each with its origin on its own axle

Body and glass sit at the world origin. Every wheel keeps its origin at its
axle, so the game's `wheel.rotation.x = angle` spins the wheel instead of
swinging it around the car's centre line.

    blender --background --python blender/trueno.py

Writes examples/cars/trueno.glb and three studio renders beside it.
"""

import math
import os
import sys

import bmesh
import bpy
from mathutils import Matrix, Vector

sys.path.append(os.path.dirname(os.path.abspath(__file__)))

from clay_common import clay_cylinder, rounded_box  # noqa: E402

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
CARS = os.path.join(ROOT, "examples", "cars")
GLB = os.path.join(CARS, "trueno.glb")
PNG_FRONT = os.path.join(CARS, "trueno_front.png")
PNG_REAR = os.path.join(CARS, "trueno_rear.png")
PNG_SIDE = os.path.join(CARS, "trueno_side.png")

COLLECTION = "Trueno"
STUDIO = "TruenoStudio"

# Axles. The AE86 runs a 2.40 m wheelbase on a 4.20 m body, so the rear wheel
# sits a full metre ahead of the tail; that long tail is most of the silhouette.
FRONT_AXLE_Y = 1.33
REAR_AXLE_Y = -1.07
AXLE_X = 0.72
WHEEL_Z = 0.30
TYRE_R = 0.30
ARCH_R = 0.307


# ---------------------------------------------------------------- scene helpers


def collection(name=COLLECTION) -> bpy.types.Collection:
    coll = bpy.data.collections.get(name)
    if coll is None:
        coll = bpy.data.collections.new(name)
        bpy.context.scene.collection.children.link(coll)
    return coll


def clear(name=COLLECTION) -> None:
    """Re-running the script replaces the car instead of stacking a second one."""
    coll = bpy.data.collections.get(name)
    if coll is None:
        return
    for obj in list(coll.objects):
        mesh = obj.data if obj.type == "MESH" else None
        bpy.data.objects.remove(obj, do_unlink=True)
        if mesh is not None and mesh.users == 0:
            bpy.data.meshes.remove(mesh)


def link(obj) -> None:
    collection().objects.link(obj)
    obj.select_set(False)


def rehome(obj) -> None:
    for coll in list(obj.users_collection):
        coll.objects.unlink(obj)
    link(obj)


def material(name, colour, rough=0.45, metal=0.0, emit=None, glow=0.0, coat=0.0, spec=None):
    mat = bpy.data.materials.get(name)
    if mat is None:
        mat = bpy.data.materials.new(name)
    mat.use_nodes = True
    bsdf = next((n for n in mat.node_tree.nodes if n.type == "BSDF_PRINCIPLED"), None)
    if bsdf is None:
        return mat
    bsdf.inputs["Base Color"].default_value = (*colour, 1.0)
    bsdf.inputs["Roughness"].default_value = rough
    bsdf.inputs["Metallic"].default_value = metal
    if "Coat Weight" in bsdf.inputs:
        bsdf.inputs["Coat Weight"].default_value = coat
    if spec is not None and "Specular IOR Level" in bsdf.inputs:
        bsdf.inputs["Specular IOR Level"].default_value = spec
    if emit is not None:
        socket = bsdf.inputs.get("Emission Color") or bsdf.inputs.get("Emission")
        if socket is not None:
            socket.default_value = (*emit, 1.0)
        strength = bsdf.inputs.get("Emission Strength")
        if strength is not None:
            strength.default_value = glow
    return mat


def paint(obj, mat) -> None:
    obj.data.materials.clear()
    obj.data.materials.append(mat)


def recalc(obj) -> None:
    bm = bmesh.new()
    bm.from_mesh(obj.data)
    bmesh.ops.recalc_face_normals(bm, faces=bm.faces)
    bm.to_mesh(obj.data)
    bm.free()


def smooth(obj, angle=34.0) -> None:
    """
    Smooth shading with sharp edges split by angle. Splitting is done here rather
    than with an Auto Smooth modifier so the same mesh exports and renders the
    same in every Blender version.
    """
    for poly in obj.data.polygons:
        poly.use_smooth = True
    bm = bmesh.new()
    bm.from_mesh(obj.data)
    limit = math.radians(angle)
    sharp = [e for e in bm.edges if len(e.link_faces) == 2 and e.calc_face_angle(0.0) > limit]
    if sharp:
        bmesh.ops.split_edges(bm, edges=sharp)
    bm.to_mesh(obj.data)
    bm.free()


def apply_mod(obj, mod) -> None:
    bpy.context.view_layer.objects.active = obj
    obj.select_set(True)
    bpy.ops.object.modifier_apply(modifier=mod.name)
    obj.select_set(False)


def new_mesh(name, verts, faces, mat=None):
    mesh = bpy.data.meshes.new(name)
    mesh.from_pydata(verts, [], faces)
    mesh.validate(verbose=False)
    obj = bpy.data.objects.new(name, mesh)
    link(obj)
    if mat is not None:
        paint(obj, mat)
    recalc(obj)
    return obj


def join(objects, name):
    bpy.ops.object.select_all(action="DESELECT")
    for obj in objects:
        obj.select_set(True)
    bpy.context.view_layer.objects.active = objects[0]
    bpy.ops.object.join()
    joined = bpy.context.active_object
    joined.name = name
    joined.select_set(False)
    return joined


# --------------------------------------------------------------- mesh builders


def catmull(points, per_seg=5):
    """Smooth a control polygon. Endpoints are repeated so the ends are exact."""
    pts = [points[0]] + list(points) + [points[-1]]
    out = []
    for i in range(len(pts) - 3):
        p0, p1, p2, p3 = pts[i], pts[i + 1], pts[i + 2], pts[i + 3]
        for s in range(per_seg):
            t = s / per_seg
            t2, t3 = t * t, t * t * t
            out.append(
                (
                    0.5 * (2 * p1[0] + (-p0[0] + p2[0]) * t + (2 * p0[0] - 5 * p1[0] + 4 * p2[0] - p3[0]) * t2 + (-p0[0] + 3 * p1[0] - 3 * p2[0] + p3[0]) * t3),
                    0.5 * (2 * p1[1] + (-p0[1] + p2[1]) * t + (2 * p0[1] - 5 * p1[1] + 4 * p2[1] - p3[1]) * t2 + (-p0[1] + 3 * p1[1] - 3 * p2[1] + p3[1]) * t3),
                )
            )
    out.append(points[-1])
    return out


def loft(name, rings, mat, cap_start=True, cap_end=True):
    """Skin a list of equal-length closed rings. Caps are fanned, not n-gons, so a
    face filter (the bumpers, the trim) can cut them cleanly by height."""
    width = len(rings[0])
    verts = [point for ring in rings for point in ring]
    faces = []
    for i in range(len(rings) - 1):
        a = i * width
        b = (i + 1) * width
        for k in range(width):
            k2 = (k + 1) % width
            faces.append((a + k, a + k2, b + k2, b + k))
    if cap_start:
        ring = rings[0]
        centre = len(verts)
        verts.append(tuple(sum(p[i] for p in ring) / width for i in range(3)))
        for k in range(width):
            faces.append((centre, (k + 1) % width, k))
    if cap_end:
        ring = rings[-1]
        centre = len(verts)
        verts.append(tuple(sum(p[i] for p in ring) / width for i in range(3)))
        last = (len(rings) - 1) * width
        for k in range(width):
            faces.append((centre, last + k, last + (k + 1) % width))
    return new_mesh(name, verts, faces, mat)


def lathe(name, profile, segments, mat, closed=False):
    """Revolve a list of (radius, x) points around the X axis."""
    verts = []
    for i in range(segments):
        a = math.tau * i / segments
        c, s = math.cos(a), math.sin(a)
        for r, x in profile:
            verts.append((x, r * s, r * c))
    count = len(profile)
    faces = []
    for i in range(segments):
        a = i * count
        b = ((i + 1) % segments) * count
        for k in range(count - 1):
            faces.append((a + k, a + k + 1, b + k + 1, b + k))
    return new_mesh(name, verts, faces, mat)


def patch(name, grid, mat, thickness=0.0):
    """Skin a rectangular grid of points, optionally with a little thickness."""
    rows, cols = len(grid), len(grid[0])
    verts = [point for row in grid for point in row]
    faces = []
    for r in range(rows - 1):
        for c in range(cols - 1):
            a = r * cols + c
            faces.append((a, a + 1, a + cols + 1, a + cols))
    obj = new_mesh(name, verts, faces, mat)
    if thickness:
        mod = obj.modifiers.new("Solidify", "SOLIDIFY")
        mod.thickness = thickness
        mod.offset = 0.0
        apply_mod(obj, mod)
    return obj


def box(name, size, at, mat, radius=0.02, segments=2, rot=(0, 0, 0)):
    obj = rounded_box(name, size, radius=radius, segments=segments, location=at)
    rehome(obj)
    paint(obj, mat)
    if rot != (0, 0, 0):
        obj.rotation_euler = rot
        bpy.context.view_layer.objects.active = obj
        obj.select_set(True)
        bpy.ops.object.transform_apply(location=False, rotation=True, scale=False)
        obj.select_set(False)
    return obj


def cyl(name, radius, depth, at, mat, axis="X", segments=24):
    obj = clay_cylinder(name, radius, depth, segments=segments, location=at, axis=axis)
    rehome(obj)
    paint(obj, mat)
    return obj


def strut(name, p0, p1, width, height, mat, radius=0.01):
    """A rounded bar between two points, used for pillars, trim and wipers."""
    a, b = Vector(p0), Vector(p1)
    length = (b - a).length
    obj = rounded_box(name, (width, height, length), radius=radius, segments=2, location=(a + b) / 2)
    rehome(obj)
    paint(obj, mat)
    obj.rotation_mode = "QUATERNION"
    obj.rotation_quaternion = (b - a).normalized().to_track_quat("Z", "Y")
    bpy.context.view_layer.objects.active = obj
    obj.select_set(True)
    bpy.ops.object.transform_apply(location=False, rotation=True, scale=False)
    obj.select_set(False)
    return obj


def cut_planes(obj, zs=(), ys=()):
    """Add edge loops where trim will be sliced, so its edge is a line and
    not a staircase through whatever faces happen to be there."""
    bm = bmesh.new()
    bm.from_mesh(obj.data)
    for z in zs:
        bmesh.ops.bisect_plane(
            bm, geom=bm.verts[:] + bm.edges[:] + bm.faces[:], plane_co=(0, 0, z), plane_no=(0, 0, 1)
        )
    for y in ys:
        bmesh.ops.bisect_plane(
            bm, geom=bm.verts[:] + bm.edges[:] + bm.faces[:], plane_co=(0, y, 0), plane_no=(0, 1, 0)
        )
    bm.to_mesh(obj.data)
    bm.free()
    obj.data.update()


def shell_part(name, shell, keep, mat, thickness, offset=1.0):
    """Copy the shell and keep the faces a filter accepts, so trim hugs the body."""
    part = shell.copy()
    part.data = shell.data.copy()
    collection().objects.link(part)
    part.name = name
    bm = bmesh.new()
    bm.from_mesh(part.data)
    dead = [face for face in bm.faces if not keep(face.calc_center_median())]
    if dead:
        bmesh.ops.delete(bm, geom=dead, context="FACES")
    bm.to_mesh(part.data)
    bm.free()
    paint(part, mat)
    if thickness:
        mod = part.modifiers.new("Solidify", "SOLIDIFY")
        mod.thickness = thickness
        mod.offset = offset
        apply_mod(part, mod)
    part.select_set(False)
    return part


def text_mesh(name, body, size, at, facing, mat):
    """A converted-to-mesh badge, so the GLB carries no font dependency."""
    curve = bpy.data.curves.new(name, "FONT")
    curve.body = body
    curve.size = size
    curve.extrude = 0.002
    curve.resolution_u = 2
    curve.align_x = "CENTER"
    curve.align_y = "CENTER"
    font = bpy.data.fonts.get("TruenoFont")
    if font is None:
        try:
            font = bpy.data.fonts.load("C:/Windows/Fonts/arialbd.ttf")
            font.name = "TruenoFont"
        except Exception:
            font = None
    if font is not None:
        curve.font = font
    obj = bpy.data.objects.new(name, curve)
    link(obj)
    obj.location = at
    # Text is authored in XY facing +Z. These bases put it upright and readable
    # from the grille (+Y) or the tailgate (-Y).
    if facing == "front":
        basis = ((-1, 0, 0), (0, 0, 1), (0, 1, 0))
    else:
        basis = ((1, 0, 0), (0, 0, -1), (0, 1, 0))
    obj.rotation_mode = "QUATERNION"
    obj.rotation_quaternion = Matrix(basis).to_quaternion()
    bpy.context.view_layer.objects.active = obj
    obj.select_set(True)
    bpy.ops.object.convert(target="MESH")
    obj.select_set(False)
    paint(obj, mat)
    return obj


# ------------------------------------------------------------------------ body

# y, half width at the sill, at the shoulder, at the belt; sill, shoulder and
# belt heights. The hood line runs almost level to the nose and then drops in a
# short front face, which is what stops the car reading as a wedge.
BODY = [
    (2.10, 0.655, 0.750, 0.700, 0.345, 0.610, 0.795),
    (2.05, 0.700, 0.790, 0.735, 0.320, 0.600, 0.808),
    (1.95, 0.730, 0.802, 0.755, 0.300, 0.596, 0.820),
    (1.75, 0.748, 0.810, 0.772, 0.280, 0.590, 0.834),
    (1.50, 0.752, 0.814, 0.780, 0.265, 0.586, 0.846),
    (1.33, 0.753, 0.816, 0.783, 0.260, 0.585, 0.854),
    (1.05, 0.754, 0.816, 0.786, 0.255, 0.585, 0.864),
    (0.70, 0.754, 0.814, 0.788, 0.252, 0.585, 0.876),
    (0.30, 0.754, 0.810, 0.789, 0.250, 0.585, 0.886),
    (-0.20, 0.754, 0.808, 0.789, 0.250, 0.585, 0.892),
    (-0.70, 0.754, 0.808, 0.788, 0.252, 0.585, 0.892),
    (-1.07, 0.752, 0.810, 0.785, 0.256, 0.585, 0.890),
    (-1.45, 0.748, 0.808, 0.778, 0.262, 0.588, 0.884),
    (-1.75, 0.738, 0.802, 0.762, 0.272, 0.592, 0.880),
    (-1.95, 0.718, 0.792, 0.738, 0.288, 0.598, 0.876),
    (-2.05, 0.686, 0.778, 0.706, 0.308, 0.602, 0.872),
    (-2.10, 0.640, 0.760, 0.672, 0.330, 0.606, 0.868),
]


def body_ring(y, wb, ws, wt, zb, zs, zt, per_seg=5):
    """One cross-section: flat floor, soft shoulder, near-vertical belt."""
    ctrl = [
        (0.0, zb),
        (wb * 0.55, zb),
        (wb, zb + 0.048),
        (ws * 0.995, zb + (zs - zb) * 0.55),
        (ws, zs),
        (wt + (ws - wt) * 0.5, zt - (zt - zs) * 0.45),
        (wt, zt),
        (wt * 0.52, zt - 0.014),
        (0.0, zt - 0.020),
    ]
    half = catmull(ctrl, per_seg)
    ring = [(x, y, z) for x, z in half]
    ring += [(-x, y, z) for x, z in reversed(half[1:-1])]
    return ring


def cut_arch(obj, x, y, radius=ARCH_R):
    bpy.ops.mesh.primitive_cylinder_add(
        vertices=48,
        radius=radius,
        depth=0.9,
        location=(x, y, WHEEL_Z),
        rotation=(0, math.radians(90), 0),
    )
    cutter = bpy.context.active_object
    cutter.name = "arch_cutter"
    mod = obj.modifiers.new("Arch", "BOOLEAN")
    mod.operation = "DIFFERENCE"
    mod.object = cutter
    mod.solver = "EXACT"
    apply_mod(obj, mod)
    mesh = cutter.data
    bpy.data.objects.remove(cutter, do_unlink=True)
    if mesh.users == 0:
        bpy.data.meshes.remove(mesh)


def wheel_well(sx, y, mat):
    """A dark cup so the arch opening does not show the inside of the shell."""
    x_out = sx * 0.80
    x_in = sx * 0.44
    profile = [(ARCH_R + 0.014, x_out), (ARCH_R + 0.014, x_in), (0.0, x_in)]
    obj = lathe(f"Trueno_Well{sx}{y:+.2f}", profile, 28, mat)
    obj.location = (0, y, WHEEL_Z + 0.032)
    return obj



def station_at(y):
    """Interpolate the body table, for trim that needs a finer y sampling."""
    for a, b in zip(BODY, BODY[1:]):
        if b[0] <= y <= a[0]:
            t = (a[0] - y) / (a[0] - b[0])
            return tuple(a[i] + (b[i] - a[i]) * t for i in range(7))
    return BODY[0] if y > BODY[0][0] else BODY[-1]


def section_x(station, z):
    """Half width of the body section at height z, on the right-hand side."""
    ring = body_ring(*station)
    half = ring[: len(ring) // 2 + 1]
    # The section can cross a height twice (tucked-under sill, then flank):
    # the flank is the outer one, so take the widest crossing.
    best = 0.0
    for a, b in zip(half, half[1:]):
        if (a[2] - z) * (b[2] - z) <= 0 and abs(a[2] - b[2]) > 1e-9:
            t = (z - a[2]) / (b[2] - a[2])
            best = max(best, a[0] + (b[0] - a[0]) * t)
    return best


def body_band(name, z0, z1, mat, out=0.008, thickness=0.012, steps=48):
    """A strip that follows the body surface between two heights, on both sides.

    Lofting the band from the same sections as the shell keeps the panda livery
    and the pinstripe following the body exactly, instead of slicing them out of
    shell faces, which lands on face boundaries and comes out dashed. Pass
    z0_offset to start the band just above each section's own floor, so the
    rocker follows the body down at the nose and the tail.
    """
    ys = [BODY[0][0] + (BODY[-1][0] - BODY[0][0]) * i / steps for i in range(steps + 1)]
    parts = []
    for sx in (-1, 1):
        rows = []
        for y in ys:
            station = station_at(y)
            bottom = z0(station) if callable(z0) else z0
            # Several rows, so the strip hugs the tucked sill and the bulge
            # of the flank instead of cutting a straight chord through them.
            column = []
            for k in range(7):
                z = bottom + (z1 - bottom) * k / 6
                column.append((sx * (section_x(station, z) + out), y, z))
            rows.append(column)
        parts.append(patch(f"{name}{'L' if sx < 0 else 'R'}", rows, mat, thickness=thickness))
    return parts


def build_body(mats):
    white, black, chrome, lamp, amber, red, plate = (
        mats["white"],
        mats["black"],
        mats["chrome"],
        mats["lamp"],
        mats["amber"],
        mats["red"],
        mats["plate"],
    )
    shell = loft("Trueno_Shell", [body_ring(*station) for station in BODY], white)
    # Cut the shell where the bumpers end, so their edges are lines.
    cut_planes(shell, zs=(0.600,), ys=(-1.95, 1.95))
    parts = [shell]

    # Panda livery and bumpers are slices of the shell itself, so they wrap the
    # body instead of floating outside it like a straight box would.
    parts += body_band("Trueno_Lower", lambda st: st[4] + 0.006, 0.600, black, out=0.012, thickness=0.010)
    parts += body_band("Trueno_Stripe", 0.692, 0.710, black, out=0.013, thickness=0.010)
    parts.append(
        shell_part("Trueno_BumperF", shell, lambda c: c.y > 1.95 and c.z < 0.600, black, 0.030)
    )
    parts.append(
        shell_part("Trueno_BumperR", shell, lambda c: c.y < -1.95 and c.z < 0.600, black, 0.030)
    )

    for sx in (-1, 1):
        for y in (FRONT_AXLE_Y, REAR_AXLE_Y):
            cut_arch(shell, sx * AXLE_X, y)
            for band in [p for p in parts if p.name.startswith(("Trueno_Lower", "Trueno_Stripe"))]:
                cut_arch(band, sx * AXLE_X, y)
            parts.append(wheel_well(sx, y, black))

    # Nose and tail furniture.
    parts.append(box("Trueno_Grille", (1.06, 0.05, 0.126), (0, 2.088, 0.655), black, radius=0.014))
    parts.append(text_mesh("Trueno_BadgeFront", "TRUENO", 0.058, (0, 2.112, 0.655), "front", chrome))
    parts.append(box("Trueno_PlateF", (0.34, 0.03, 0.115), (0, 2.148, 0.508), plate, radius=0.008))
    for sx in (-1, 1):
        parts.append(box(f"Trueno_Fog{sx}", (0.155, 0.035, 0.085), (sx * 0.40, 2.144, 0.455), mats["foglamp"], radius=0.012))
        parts.append(box(f"Trueno_Indicator{sx}", (0.17, 0.05, 0.095), (sx * 0.655, 2.085, 0.652), amber, radius=0.014))
    parts.append(box("Trueno_LipF", (1.44, 0.10, 0.055), (0, 2.10, 0.352), black, radius=0.02))

    # Pop-up lamps, closed: a flush cover standing a few millimetres proud of
    # the hood inside a black seam, which is how the car looks lights down.
    tilt = math.radians(-4.5)
    for sx in (-1, 1):
        parts.append(
            box(f"Trueno_PodSeam{sx}", (0.354, 0.224, 0.014), (sx * 0.520, 1.995, 0.8085), black, radius=0.007, rot=(tilt, 0, 0))
        )
        parts.append(
            box(f"Trueno_Pod{sx}", (0.332, 0.204, 0.016), (sx * 0.520, 1.995, 0.8135), white, radius=0.009, rot=(tilt, 0, 0))
        )

    # Tail panel and lights.
    parts.append(box("Trueno_RearPanel", (1.40, 0.05, 0.195), (0, -2.105, 0.745), black, radius=0.016))
    for sx in (-1, 1):
        parts.append(box(f"Trueno_Tail{sx}", (0.44, 0.04, 0.115), (sx * 0.435, -2.125, 0.742), red, radius=0.012))
        parts.append(box(f"Trueno_TailAmber{sx}", (0.10, 0.045, 0.115), (sx * 0.175, -2.125, 0.742), amber, radius=0.01))
        parts.append(box(f"Trueno_Reverse{sx}", (0.075, 0.045, 0.095), (sx * 0.075, -2.125, 0.742), plate, radius=0.008))
    parts.append(text_mesh("Trueno_BadgeGt", "GT-APEX", 0.042, (-0.50, -2.128, 0.852), "rear", chrome))
    parts.append(text_mesh("Trueno_BadgeToyota", "TOYOTA", 0.040, (0.50, -2.128, 0.858), "rear", chrome))
    parts.append(text_mesh("Trueno_BadgeName", "TRUENO", 0.050, (0.50, -2.128, 0.772), "rear", chrome))
    parts.append(box("Trueno_PlateR", (0.32, 0.028, 0.105), (0, -2.142, 0.545), plate, radius=0.008))
    parts.append(box("Trueno_WiperR", (0.46, 0.022, 0.022), (0, -1.70, 0.872), black, radius=0.006))
    parts.append(box("Trueno_Valance", (1.34, 0.09, 0.07), (0, -2.075, 0.360), black, radius=0.02))

    # Hatch lip spoiler, sitting on the tailgate rather than floating above it.
    parts.append(box("Trueno_Spoiler", (1.16, 0.13, 0.038), (0, -1.898, 0.893), black, radius=0.014, rot=(math.radians(-9), 0, 0)))

    # Exhaust and fuel cap.
    parts.append(cyl("Trueno_Exhaust", 0.042, 0.16, (0.43, -2.145, 0.285), chrome, axis="Y", segments=16))
    parts.append(cyl("Trueno_FuelCap", 0.043, 0.018, (-0.787, -1.18, 0.742), chrome, axis="X", segments=18))

    # Door furniture.
    for sx in (-1, 1):
        parts.append(box(f"Trueno_Handle{sx}", (0.022, 0.135, 0.036), (sx * 0.792, -0.10, 0.745), black, radius=0.008))
        parts.append(
            strut(f"Trueno_MirrorArm{sx}", (sx * 0.775, 0.585, 0.912), (sx * 0.845, 0.555, 0.938), 0.035, 0.028, black, 0.008)
        )
        parts.append(box(f"Trueno_Mirror{sx}", (0.075, 0.105, 0.075), (sx * 0.868, 0.545, 0.946), black, radius=0.018))

    # Wipers on the cowl.
    parts.append(box("Trueno_WiperL", (0.46, 0.02, 0.02), (-0.16, 0.895, 0.902), black, radius=0.006, rot=(math.radians(6), 0, math.radians(-14))))
    parts.append(box("Trueno_WiperR2", (0.40, 0.02, 0.02), (0.20, 0.898, 0.900), black, radius=0.006, rot=(math.radians(6), 0, math.radians(-14))))

    return parts


# ---------------------------------------------------------------- greenhouse

# y, half width at the belt, half width at the roof edge, roof height. The glass
# is one lofted shell; the roof, pillars and gutters are laid on top of it, so
# every pane is recessed behind real trim instead of being a sticker on the side.
GH = [
    (0.940, 0.710, 0.664, 0.878),
    (0.900, 0.708, 0.650, 0.920),
    (0.730, 0.704, 0.624, 1.100),
    (0.560, 0.700, 0.592, 1.277),
    (0.500, 0.699, 0.589, 1.284),
    (-0.100, 0.696, 0.580, 1.285),
    (-0.450, 0.695, 0.574, 1.287),
    (-0.520, 0.696, 0.576, 1.284),
    (-1.100, 0.700, 0.606, 1.150),
    (-1.550, 0.700, 0.640, 1.010),
    (-1.880, 0.662, 0.640, 0.906),
    (-2.020, 0.640, 0.620, 0.872),
]

GH_ZB = 0.825
GH_BELT = 0.898


def gh_ring(y, wb, wt, zt):
    ctrl = [
        (0.0, GH_ZB),
        (wb * 0.94, GH_ZB),
        (wb, GH_ZB + 0.045),
        (wb, GH_BELT),
        (wt + 0.002, zt - 0.004),
        (wt * 0.93, zt),
        (0.0, zt + 0.002),
    ]
    half = catmull(ctrl, 5)
    ring = [(x, y, z) for x, z in half]
    ring += [(-x, y, z) for x, z in reversed(half[1:-1])]
    return ring


def gh_at(y):
    """Interpolate the greenhouse profile, for trim that has to follow the glass."""
    if y >= GH[0][0]:
        return GH[0][1:]
    for a, b in zip(GH, GH[1:]):
        if b[0] <= y <= a[0]:
            t = (a[0] - y) / (a[0] - b[0])
            return tuple(a[i] + (b[i] - a[i]) * t for i in (1, 2, 3))
    return GH[-1][1:]


GH_PER_SEG = 5
GH_BELT_I = 3 * GH_PER_SEG
GH_ROOF_I = 4 * GH_PER_SEG


def gh_station_at(y):
    """Interpolate the greenhouse table, for trim that follows the glass."""
    for a, b in zip(GH, GH[1:]):
        if b[0] <= y <= a[0]:
            t = (a[0] - y) / (a[0] - b[0])
            return tuple(a[i] + (b[i] - a[i]) * t for i in range(4))
    return GH[0] if y > GH[0][0] else GH[-1]


def gh_side(y, sx, out=0.010):
    """The side glass of one station, taken from the loft ring itself.

    A linear guess between belt and roof sits inside the loft's curved side, so
    the C-pillar came out buried in the glass. Reading the ring keeps the trim
    exactly on the surface.
    """
    ring = gh_ring(*gh_station_at(y))
    count = len(ring)
    points = []
    for i in (GH_BELT_I, GH_BELT_I + 2, GH_ROOF_I - 1):
        x, _, z = ring[i] if sx > 0 else ring[count - i]
        points.append((x + sx * out, y, z))
    return points


def gh_surface(y, t, sx, out=0.010):
    """A point on the side glass: t=0 at the belt line, t=1 at the roof edge."""
    ring = gh_ring(*gh_station_at(y))
    count = len(ring)
    pos = GH_BELT_I + (GH_ROOF_I - GH_BELT_I) * t
    lo = int(pos)
    frac = pos - lo
    a = ring[lo] if sx > 0 else ring[count - lo]
    b = ring[lo + 1] if sx > 0 else ring[count - lo - 1]
    return (
        a[0] + (b[0] - a[0]) * frac + sx * out,
        y,
        a[2] + (b[2] - a[2]) * frac,
    )


def glass_point(y, t, out=0.0):
    """A point on the side glass, t=0 at the belt, t=1 at the roof edge."""
    wb, wt, zt = gh_at(y)
    x = wb + (wt - wb) * t
    z = GH_BELT + (zt - GH_BELT) * t
    return (x + out, y, z)


def build_greenhouse(mats):
    glass = mats["glass"]
    white, black = mats["white"], mats["black"]

    shell = loft("Trueno_Glass", [gh_ring(*station) for station in GH], glass)
    parts = []

    # Roof skin, crowned, sitting just above the glass.
    rows = []
    for i in range(9):
        y = 0.572 + (-0.462 - 0.572) * i / 8
        wb, wt, zt = gh_at(y)
        row = []
        for k in range(9):
            t = k / 8
            x = (-1 + 2 * t) * (wt + 0.012)
            crown = 0.010 * (1.0 - (x / (wt + 0.012)) ** 2)
            row.append((x, y, zt + 0.026 + crown))
        rows.append(row)
    parts.append(patch("Trueno_Roof", rows, white, thickness=0.026))

    for sx in (-1, 1):
        # A-pillar along the windscreen edge, B-pillar splitting the door glass
        # from the quarter light, and a gutter along the roof edge.
        a0 = (sx * 0.706, 0.906, 0.956)
        a1 = (sx * 0.592, 0.566, 1.297)
        parts.append(strut(f"Trueno_Apillar{sx}", a0, a1, 0.090, 0.058, white, 0.012))
        parts.append(strut(f"Trueno_Bpillar{sx}", (sx * 0.700, -0.380, 0.908), (sx * 0.588, -0.400, 1.310), 0.096, 0.046, black, 0.008))
        parts.append(strut(f"Trueno_Gutter{sx}", (sx * 0.594, 0.560, 1.300), (sx * 0.588, -0.452, 1.310), 0.050, 0.044, white, 0.010))

        # C-pillar: a sail panel following the glass surface back to the hatch.
        # The sail leans forward as it rises, so the quarter light is a wedge
        # and the pillar widens at the belt, the way the real hatch does.
        rows = []
        for t in (0.0, 0.34, 0.68, 1.0):
            start = -1.28 - 0.14 * t
            rows.append([gh_surface(start + (-1.86 - start) * k / 8, t, sx) for k in range(9)])
        parts.append(patch(f"Trueno_Cpillar{sx}", rows, white, thickness=0.022))

        # Belt trim along the base of the glass.
        parts.append(strut(f"Trueno_Belt{sx}", (sx * 0.716, 0.900, 0.914), (sx * 0.718, -1.606, 0.918), 0.052, 0.052, white, 0.010))

    # Header trim over the windscreen and the hatch glass.
    parts.append(strut("Trueno_HeaderF", (-0.592, 0.576, 1.295), (0.592, 0.576, 1.295), 0.054, 0.052, white, 0.010))
    parts.append(strut("Trueno_HeaderR", (-0.592, -0.462, 1.305), (0.592, -0.462, 1.305), 0.054, 0.050, white, 0.010))
    parts.append(strut("Trueno_HatchSeal", (-0.646, -1.900, 0.900), (0.646, -1.900, 0.900), 0.074, 0.058, white, 0.012))

    return shell, parts


# ---------------------------------------------------------------------- wheels

TYRE = [
    (0.190, -0.094),
    (0.238, -0.099),
    (0.270, -0.097),
    (0.288, -0.086),
    (0.297, -0.062),
    (0.300, 0.0),
    (0.297, 0.062),
    (0.288, 0.086),
    (0.270, 0.097),
    (0.238, 0.099),
    (0.190, 0.094),
]


def build_wheel(name, at, mats, mirror=False):
    """Built around the origin, which stays the axle so the game can spin it."""
    rubber, rim, spoke_m, chrome, disc = (
        mats["tyre"],
        mats["rim"],
        mats["spoke"],
        mats["chrome"],
        mats["disc"],
    )
    parts = [lathe(f"{name}_tyre", TYRE, 32, rubber)]

    # Barrel and its face, then eight spokes standing proud of the face. The face
    # sits close to the tyre's outer sidewall, the way a real alloy does.
    parts.append(cyl(f"{name}_barrel", 0.190, 0.170, (0.002, 0, 0), rim, axis="X", segments=32))
    parts.append(cyl(f"{name}_face", 0.175, 0.012, (0.070, 0, 0), rim, axis="X", segments=32))
    for i in range(8):
        angle = math.tau * i / 8
        spoke = rounded_box(
            f"{name}_spoke{i}",
            (0.058, 0.150, 0.026),
            radius=0.010,
            segments=2,
            location=(0.083, math.sin(angle) * 0.112, math.cos(angle) * 0.112),
        )
        spoke.rotation_euler = (angle, 0, 0)
        bpy.context.view_layer.objects.active = spoke
        spoke.select_set(True)
        bpy.ops.object.transform_apply(location=False, rotation=True, scale=False)
        spoke.select_set(False)
        rehome(spoke)
        paint(spoke, spoke_m)
        parts.append(spoke)
    bpy.ops.mesh.primitive_torus_add(
        major_radius=0.181, minor_radius=0.010, major_segments=32, minor_segments=6, location=(0.079, 0, 0)
    )
    lip = bpy.context.active_object
    lip.rotation_euler = (0, math.radians(90), 0)
    lip.name = f"{name}_lip"
    bpy.ops.object.transform_apply(location=False, rotation=True, scale=False)
    rehome(lip)
    paint(lip, chrome)
    parts.append(lip)
    parts.append(cyl(f"{name}_hub", 0.055, 0.030, (0.086, 0, 0), chrome, axis="X", segments=20))
    for i in range(4):
        angle = math.tau * i / 4 + math.pi / 4
        parts.append(
            cyl(
                f"{name}_lug{i}",
                0.012,
                0.018,
                (0.088, math.sin(angle) * 0.088, math.cos(angle) * 0.088),
                chrome,
                axis="X",
                segments=8,
            )
        )
    parts.append(cyl(f"{name}_disc", 0.150, 0.016, (0.030, 0, 0), disc, axis="X", segments=28))

    wheel = join(parts, name)
    if mirror:
        # Left wheels turn 180 degrees so the spokes face the kerb, not the diff.
        wheel.rotation_euler = (0, 0, math.pi)
        bpy.context.view_layer.objects.active = wheel
        wheel.select_set(True)
        bpy.ops.object.transform_apply(location=False, rotation=True, scale=False)
        wheel.select_set(False)
    wheel.location = at
    return wheel


# ----------------------------------------------------------------------- build


def build():
    clear(COLLECTION)
    white = material("trueno_white", (0.800, 0.796, 0.778), rough=0.40, coat=0.18)
    black = material("trueno_black", (0.017, 0.017, 0.019), rough=0.44, coat=0.2)
    rubber = material("trueno_tyre", (0.014, 0.014, 0.015), rough=0.90)
    rim = material("trueno_rim", (0.115, 0.120, 0.130), rough=0.34, metal=0.75)
    spoke = material("trueno_rim_spoke", (0.30, 0.31, 0.325), rough=0.28, metal=0.85)
    chrome = material("trueno_chrome", (0.55, 0.56, 0.58), rough=0.22, metal=1.0)
    disc = material("trueno_disc", (0.22, 0.22, 0.23), rough=0.55, metal=0.7)
    glass = material("trueno_glass", (0.012, 0.016, 0.024), rough=0.07, coat=1.0, spec=0.6)
    red = material("trueno_red", (0.46, 0.014, 0.016), rough=0.24, emit=(0.55, 0.02, 0.02), glow=0.55)
    amber = material("trueno_amber", (0.55, 0.20, 0.015), rough=0.26, emit=(0.75, 0.28, 0.02), glow=0.45)
    lamp = material("trueno_lamp", (0.62, 0.65, 0.66), rough=0.06, metal=0.45, coat=0.8)
    foglamp = material("trueno_foglamp", (0.85, 0.72, 0.22), rough=0.16, emit=(0.55, 0.42, 0.05), glow=0.3)
    plate = material("trueno_plate", (0.88, 0.87, 0.82), rough=0.55)

    mats = {
        "white": white,
        "black": black,
        "tyre": rubber,
        "rim": rim,
        "spoke": spoke,
        "chrome": chrome,
        "disc": disc,
        "glass": glass,
        "red": red,
        "amber": amber,
        "lamp": lamp,
        "foglamp": foglamp,
        "plate": plate,
    }

    body_parts = build_body(mats)
    glass, trim = build_greenhouse(mats)
    body = join(body_parts + trim, "Trueno_Body")

    for obj in (body, glass):
        obj.data.transform(obj.matrix_world)
        obj.matrix_world.identity()

    wheels = [
        build_wheel("Trueno_Wheel_FL", (-AXLE_X, FRONT_AXLE_Y, WHEEL_Z), mats, mirror=True),
        build_wheel("Trueno_Wheel_FR", (AXLE_X, FRONT_AXLE_Y, WHEEL_Z), mats),
        build_wheel("Trueno_Wheel_RL", (-AXLE_X, REAR_AXLE_Y, WHEEL_Z), mats, mirror=True),
        build_wheel("Trueno_Wheel_RR", (AXLE_X, REAR_AXLE_Y, WHEEL_Z), mats),
    ]

    for obj in [body, glass, *wheels]:
        smooth(obj, 33)

    print(
        f"  body {len(body.data.polygons)} faces, glass {len(glass.data.polygons)}, "
        f"wheel {len(wheels[0].data.polygons)}"
    )
    return [body, glass, *wheels]


# ---------------------------------------------------------------------- studio


def studio_material():
    mat = bpy.data.materials.get("trueno_studio")
    if mat is None:
        mat = bpy.data.materials.new("trueno_studio")
    mat.use_nodes = True
    bsdf = next((n for n in mat.node_tree.nodes if n.type == "BSDF_PRINCIPLED"), None)
    if bsdf is not None:
        bsdf.inputs["Base Color"].default_value = (0.26, 0.255, 0.25, 1.0)
        bsdf.inputs["Roughness"].default_value = 0.62
    return mat


def backdrop(name, size, at, rot, mat):
    bpy.ops.mesh.primitive_plane_add(size=size, location=at, rotation=rot)
    plane = bpy.context.active_object
    plane.name = name
    paint(plane, mat)
    for coll in list(plane.users_collection):
        coll.objects.unlink(plane)
    collection(STUDIO).objects.link(plane)
    return plane


def area(name, at, look, energy, size, colour=(1, 1, 1)):
    data = bpy.data.lights.new(name, "AREA")
    data.energy = energy
    data.size = size
    data.color = colour
    obj = bpy.data.objects.new(name, data)
    obj.location = at
    direction = Vector(look) - Vector(at)
    obj.rotation_euler = direction.to_track_quat("-Z", "Y").to_euler()
    collection(STUDIO).objects.link(obj)
    return obj


def camera(name, at, look, lens=85.0):
    data = bpy.data.cameras.new(name)
    data.lens = lens
    obj = bpy.data.objects.new(name, data)
    obj.location = at
    direction = Vector(look) - Vector(at)
    obj.rotation_euler = direction.to_track_quat("-Z", "Y").to_euler()
    collection(STUDIO).objects.link(obj)
    return obj


def setup_studio():
    clear(STUDIO)
    mat = studio_material()
    backdrop("Trueno_Floor", 30.0, (0, 0, 0), (0, 0, 0), mat)
    backdrop("Trueno_WallF", 30.0, (0, 6.2, 0), (math.radians(90), 0, 0), mat)
    backdrop("Trueno_WallR", 30.0, (0, -6.2, 0), (math.radians(90), 0, 0), mat)
    backdrop("Trueno_WallL", 30.0, (-7.5, 0, 0), (math.radians(90), 0, math.radians(90)), mat)
    backdrop("Trueno_WallS", 30.0, (7.5, 0, 0), (math.radians(90), 0, math.radians(90)), mat)

    area("Trueno_Key", (4.4, 5.4, 4.6), (0, 0, 0.55), 1050, 3.2)
    area("Trueno_Fill", (-5.2, 3.4, 2.2), (0, 0, 0.60), 520, 4.0, (0.88, 0.92, 1.0))
    area("Trueno_Rim", (-2.4, -5.6, 3.6), (0, -0.4, 0.70), 900, 2.4, (1.0, 0.95, 0.9))
    area("Trueno_RimF", (3.2, -4.6, 2.6), (0, 0, 0.60), 520, 2.0)
    area("Trueno_Top", (0.0, 0.4, 6.4), (0, 0, 0.8), 420, 5.0)
    area("Trueno_RearKey", (-4.6, -5.0, 3.8), (0, 0, 0.70), 1100, 3.0)

    return [
        camera("TruenoCamFront", (3.95, 6.05, 1.62), (0.0, 0.10, 0.66), 50.0),
        camera("TruenoCamRear", (-4.05, -5.85, 1.70), (0.0, -0.10, 0.68), 50.0),
        camera("TruenoCamSide", (6.95, 0.02, 0.88), (0.0, 0.02, 0.66), 42.0),
    ]


def render(objects, which=("front", "rear", "side")):
    scene = bpy.context.scene
    try:
        scene.render.engine = "BLENDER_EEVEE"
    except TypeError:
        scene.render.engine = "BLENDER_EEVEE_NEXT"
    scene.render.resolution_x = 1400
    scene.render.resolution_y = 900
    scene.render.resolution_percentage = 100
    scene.render.film_transparent = False
    try:
        scene.eevee.taa_render_samples = 64
    except AttributeError:
        pass
    scene.view_settings.view_transform = "AgX"
    scene.view_settings.look = "AgX - Medium High Contrast"

    for obj in scene.objects:
        if obj.name in bpy.data.collections[COLLECTION].objects:
            obj.hide_render = False
        elif obj.type == "MESH":
            obj.hide_render = True

    cameras = setup_studio()
    shots = {"front": (cameras[0], PNG_FRONT), "rear": (cameras[1], PNG_REAR), "side": (cameras[2], PNG_SIDE)}
    for key in which:
        cam, path = shots[key]
        scene.camera = cam
        scene.render.filepath = path
        bpy.ops.render.render(write_still=True)
        print(f"  render {os.path.basename(path)}")


# ----------------------------------------------------------------------- entry


def main():
    os.makedirs(CARS, exist_ok=True)
    objects = build()

    export(objects)
    render(objects)


def export(objects):
    """Uncompressed: the client loads this with a bare GLTFLoader, no Draco decoder."""
    from clay_common import export_glb

    return export_glb(GLB, objects, draco=False)


if __name__ == "__main__":
    main()
