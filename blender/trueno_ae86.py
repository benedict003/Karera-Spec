#!/usr/bin/env python3
"""AE86 Sprinter Trueno GT-Apex, built from a station table.

The whole car is driven by numbers in one table, ``STATIONS``. Each row is one
cross-section of the body: y position, then half width and height pairs for the
sill, the shoulder, the belt line and the roof rail, and the crown of the top
surface. Between the rows every value is interpolated with a monotone cubic, so
the surface never overshoots into a bulge the table did not ask for.

The body is a single closed loft through those sections. Material boundaries
(the black cladding, the pinstripe, the glass band) are baked into the ring
sampling at exact heights, so the two-tone lines are crisp geometry edges rather
than textures, and they follow the wheel arches for free: a face only exists
where the arch leaves it.

Axes: +Y is the car's nose, +X is its right-hand side, +Z is up, ground at Z=0.
"""

import math
import os

import bmesh
import bpy
from mathutils import Matrix, Vector

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
CARS = os.path.join(ROOT, "examples", "cars", "trueno")
CLIENT = os.path.join(ROOT, "client", "public", "models")

# --------------------------------------------------------------------------- #
# Dimensions, in metres, from the real car
# --------------------------------------------------------------------------- #
LENGTH = 4.200
Y_FRONT = 2.100
Y_REAR = -2.100
WHEELBASE = 2.400
AXLE_F = 1.372                      # front axle, measured back from the nose
AXLE_R = AXLE_F - WHEELBASE         # -1.028, so 1.07 m of rear overhang
HUB_X = 0.702                       # half track, tyres nearly flush with the flanks
WHEEL_R = 0.300                     # 195/55 R15: what the reference car runs
TYRE_W = 0.196
ARCH_W = 0.334                      # half width of the wheel opening
ARCH_TOP = 0.640                    # how high the arch reaches
ARCH_P, ARCH_Q = 2.2, 1.9           # superellipse: round over the wheel (2/2 is a true ellipse)
Z_ROOF = 1.335

# Colours baked into the body as face materials. Heights follow the reference
# car: the panda black paint covers only the lower third of the flank (its top
# edge sits just above the wheel-arch centres, well below the door handles),
# with a light stripe and a dark stripe stacked above it. The previous build
# carried the black up to 0.585 m, which made the car read as black-bodied
# rather than white with a black lower half.
Z_CLAD = (0.000, 0.470)             # panda black paint along the flanks
Z_STRIPE = (0.548, 0.572)           # thin dark stripe above the light one
Z_STRIPE_LIGHT = (0.500, 0.524)     # thin light stripe above the black paint
Z_UNDER = 0.180                     # below this the shell is underbody

PARTS = {}                          # name -> object, filled as parts are built
MATS = {}


# --------------------------------------------------------------------------- #
# Small maths helpers
# --------------------------------------------------------------------------- #
def pchip(xs, ys):
    """Monotone cubic interpolant through (xs, ys). No overshoot, C1 smooth."""
    n = len(xs)
    if n == 1:
        return lambda x: ys[0]
    h = [xs[i + 1] - xs[i] for i in range(n - 1)]
    d = [(ys[i + 1] - ys[i]) / h[i] for i in range(n - 1)]
    m = [0.0] * n
    m[0], m[-1] = d[0], d[-1]
    for i in range(1, n - 1):
        if d[i - 1] * d[i] <= 0.0:
            m[i] = 0.0
        else:
            w1, w2 = 2 * h[i] + h[i - 1], h[i] + 2 * h[i - 1]
            m[i] = (w1 + w2) / (w1 / d[i - 1] + w2 / d[i])

    def f(x):
        if x <= xs[0]:
            return ys[0]
        if x >= xs[-1]:
            return ys[-1]
        lo, hi = 0, n - 1
        while hi - lo > 1:
            mid = (lo + hi) // 2
            if xs[mid] <= x:
                lo = mid
            else:
                hi = mid
        t = (x - xs[lo]) / h[lo]
        t2, t3 = t * t, t * t * t
        return (
            (2 * t3 - 3 * t2 + 1) * ys[lo]
            + (t3 - 2 * t2 + t) * h[lo] * m[lo]
            + (-2 * t3 + 3 * t2) * ys[lo + 1]
            + (t3 - t2) * h[lo] * m[lo + 1]
        )

    return f


def clamp(v, lo, hi):
    return lo if v < lo else (hi if v > hi else v)


def lerp(a, b, t):
    return a + (b - a) * t


def smoothstep(a, b, x):
    t = clamp((x - a) / (b - a), 0.0, 1.0)
    return t * t * (3 - 2 * t)


# --------------------------------------------------------------------------- #
# Scene plumbing
# --------------------------------------------------------------------------- #
def collection(name="Trueno"):
    col = bpy.data.collections.get(name)
    if col is None:
        col = bpy.data.collections.new(name)
        bpy.context.scene.collection.children.link(col)
    return col


COL = None


def wipe():
    """Remove the previous Trueno build and its studio, keep everything else.

    The factory-startup Cube/Camera/Light go too: the cube sits at the origin
    inside the car, is not exported (export is selection-based) but renders as
    a giant slab through the bodywork in every studio shot.
    """
    global COL
    for name in ("Cube", "Camera", "Light"):
        ob = bpy.data.objects.get(name)
        if ob is not None:
            bpy.data.objects.remove(ob, do_unlink=True)
    for name in ("Trueno", "TruenoStudio"):
        col = bpy.data.collections.get(name)
        if col is None:
            continue
        for ob in list(col.objects):
            bpy.data.objects.remove(ob, do_unlink=True)
        bpy.data.collections.remove(col)
    for ob in list(bpy.data.objects):
        if ob.name.lower().startswith("trueno"):
            bpy.data.objects.remove(ob, do_unlink=True)
    # Orphaned meshes keep their names and push ".001" suffixes onto the next
    # build, which would leak into the exported node names.
    for mesh in list(bpy.data.meshes):
        if mesh.users == 0:
            bpy.data.meshes.remove(mesh)
    COL = collection("Trueno")
    PARTS.clear()
    return COL


def force_name(ob, name):
    """Pin an object and its mesh to an exact name: the GLB node name comes
    from the object, and the client finds the wheels by that name."""
    if ob.name != name:
        ob.name = name
    if getattr(ob, "data", None) is not None and ob.data.name != name:
        ob.data.name = name
    return ob


def link(ob, col=None):
    (col or COL).objects.link(ob)
    return ob


# --------------------------------------------------------------------------- #
# Materials
# --------------------------------------------------------------------------- #
def _set(node, name, value):
    sock = node.inputs.get(name)
    if sock is not None:
        sock.default_value = value


def material(name, base, rough=0.45, metal=0.0, coat=0.0, coat_rough=0.06,
             emit=None, emit_strength=0.0, alpha=1.0, ior=1.45, spec=None):
    mat = bpy.data.materials.get(name)
    if mat is None:
        mat = bpy.data.materials.new(name)
    mat.use_nodes = True
    nt = mat.node_tree
    bsdf = next((n for n in nt.nodes if n.type == "BSDF_PRINCIPLED"), None)
    if bsdf is None:
        bsdf = nt.nodes.new("ShaderNodeBsdfPrincipled")
        nt.links.new(bsdf.outputs[0], nt.nodes["Material Output"].inputs["Surface"])
    _set(bsdf, "Base Color", (*base, 1.0))
    _set(bsdf, "Roughness", rough)
    _set(bsdf, "Metallic", metal)
    _set(bsdf, "IOR", ior)
    _set(bsdf, "Coat Weight", coat)
    _set(bsdf, "Coat Roughness", coat_rough)
    _set(bsdf, "Alpha", alpha)
    if spec is not None:
        _set(bsdf, "Specular IOR Level", spec)
        _set(bsdf, "Specular", spec)
    if emit is not None:
        _set(bsdf, "Emission Color", (*emit, 1.0))
        _set(bsdf, "Emission Strength", emit_strength)
    mat.diffuse_color = (*base, alpha)
    mat.roughness = rough
    mat.metallic = metal
    MATS[name] = mat
    return mat


def build_materials():
    material("Paint_White", (0.870, 0.878, 0.885), rough=0.26, coat=1.0, coat_rough=0.03)
    # Panda lower paint: deep blue-black gloss, distinct from the matte plastic
    # cladding the bumpers are moulded from.
    material("Paint_Black", (0.014, 0.019, 0.031), rough=0.30, coat=0.7, coat_rough=0.08)
    material("Stripe_Light", (0.580, 0.620, 0.660), rough=0.35, coat=0.5, coat_rough=0.1)
    material("Trim_Black", (0.030, 0.031, 0.034), rough=0.42)
    material("Clad_Black", (0.026, 0.027, 0.030), rough=0.52)
    material("Rubber", (0.028, 0.028, 0.030), rough=0.72)
    material("Underbody", (0.018, 0.018, 0.020), rough=0.80)
    # Opaque (the shell is a closed loft, so real transparency would show the
    # white shell beneath), but lifted from near-black to a blue-grey so the
    # glass reads as glass in the game instead of a black hole.
    material("Glass_Dark", (0.020, 0.028, 0.040), rough=0.12, coat=0.0, ior=1.5,
             spec=0.26)
    material("Glass_Clear", (0.520, 0.560, 0.580), rough=0.05, coat=1.0)
    material("Chrome", (0.870, 0.880, 0.900), rough=0.09, metal=1.0)
    # Brake disc: bright steel so it reads through the dark spokes, as in the
    # reference wheel close-up.
    material("Steel_Dark", (0.420, 0.430, 0.450), rough=0.35, metal=1.0)
    material("Lamp_Amber", (0.760, 0.240, 0.020), rough=0.16,
             emit=(0.90, 0.32, 0.02), emit_strength=0.35)
    material("Lamp_Red", (0.420, 0.020, 0.020), rough=0.16,
             emit=(0.70, 0.02, 0.01), emit_strength=0.30)
    material("Lamp_Fog", (0.900, 0.720, 0.120), rough=0.20,
             emit=(1.00, 0.82, 0.20), emit_strength=0.55)
    material("Lamp_Head", (0.880, 0.890, 0.900), rough=0.07, metal=0.55,
             emit=(0.85, 0.80, 0.65), emit_strength=0.22)
    material("Lamp_Reflector", (0.640, 0.660, 0.680), rough=0.14, metal=0.85)
    material("Badge_White", (0.900, 0.900, 0.890), rough=0.32)
    material("Plate_White", (0.900, 0.902, 0.895), rough=0.45)
    material("Interior", (0.075, 0.075, 0.078), rough=0.70)
    material("Wheel_Dark", (0.080, 0.075, 0.070), rough=0.40, metal=0.80)
    material("Wheel_Polish", (0.620, 0.600, 0.570), rough=0.18, metal=1.0)
    # Face of the six spokes: dark bronze-grey alloy, as the reference car runs.
    # The old bright-silver eight-spoke read as a modern aftermarket wheel and
    # drew the eye under every arch.
    material("Wheel_Alloy", (0.200, 0.165, 0.130), rough=0.34, metal=0.90)
    # Inside of the barrel: dark, but not a black hole behind the spokes.
    material("Wheel_Inner", (0.045, 0.045, 0.048), rough=0.50, metal=0.40)


# --------------------------------------------------------------------------- #
# Mesh helpers
# --------------------------------------------------------------------------- #
def new_obj(name, verts, faces, smooth=False):
    me = bpy.data.meshes.new(name)
    me.from_pydata([tuple(v) for v in verts], [], [tuple(f) for f in faces])
    me.validate(verbose=False)
    me.update()
    ob = bpy.data.objects.new(name, me)
    link(ob)
    if smooth:
        for poly in me.polygons:
            poly.use_smooth = True
    recalc(ob)
    PARTS[name] = ob
    return ob


def recalc(ob):
    bm = bmesh.new()
    bm.from_mesh(ob.data)
    bmesh.ops.remove_doubles(bm, verts=bm.verts, dist=2e-5)
    bmesh.ops.dissolve_degenerate(bm, dist=2e-4, edges=bm.edges)
    bmesh.ops.recalc_face_normals(bm, faces=bm.faces)
    bm.to_mesh(ob.data)
    bm.free()
    ob.data.update()


def smooth_by_angle(ob, degrees=36.0):
    bpy.context.view_layer.objects.active = ob
    for o in bpy.context.selected_objects:
        o.select_set(False)
    ob.select_set(True)
    try:
        bpy.ops.object.shade_smooth_by_angle(angle=math.radians(degrees))
    except Exception:
        try:
            bpy.ops.object.shade_auto_smooth(angle=math.radians(degrees))
        except Exception:
            bpy.ops.object.shade_smooth()
    ob.select_set(False)


def loft(rings, cap_start=True, cap_end=True, name="GEO-loft"):
    """Bridge a list of equal-length closed rings into a tube."""
    n = len(rings[0])
    verts = [p for ring in rings for p in ring]
    faces = []
    for i in range(len(rings) - 1):
        a, b = i * n, (i + 1) * n
        for j in range(n):
            k = (j + 1) % n
            faces.append((a + j, a + k, b + k, b + j))
    # Fan caps, not n-gons: a single big face would take one material for the
    # whole nose, and the paint above the bumper needs to stay white.
    if cap_start:
        c = _centroid(rings[0])
        verts.append(c)
        ci = len(verts) - 1
        for j in range(n):
            faces.append((ci, (j + 1) % n, j))
    if cap_end:
        base = (len(rings) - 1) * n
        c = _centroid(rings[-1])
        verts.append(c)
        ci = len(verts) - 1
        for j in range(n):
            faces.append((ci, base + j, base + (j + 1) % n))
    return new_obj(name, verts, faces)


def _centroid(points):
    n = len(points)
    return (
        sum(p[0] for p in points) / n,
        sum(p[1] for p in points) / n,
        sum(p[2] for p in points) / n,
    )


def lathe(name, profile, segments, axis="X", center=(0.0, 0.0, 0.0)):
    """Revolve a (radius, offset-along-axis) profile around an axis."""
    verts, faces = [], []
    cx, cy, cz = center
    for i in range(segments):
        a = 2 * math.pi * i / segments
        ca, sa = math.cos(a), math.sin(a)
        for r, t in profile:
            if axis == "X":
                verts.append((cx + t, cy + r * ca, cz + r * sa))
            else:
                verts.append((cx + r * ca, cy + r * sa, cz + t))
    m = len(profile)
    for i in range(segments):
        i2 = (i + 1) % segments
        for j in range(m - 1):
            faces.append((i * m + j, i2 * m + j, i2 * m + j + 1, i * m + j + 1))
    return new_obj(name, verts, faces, smooth=True)


def rbox(name, center, size, radius=0.02, segments=3, smooth=True):
    """A rounded box: the workhorse for bumpers, pods and trim."""
    bpy.ops.mesh.primitive_cube_add(size=1.0, location=center)
    ob = bpy.context.active_object
    ob.name = name
    ob.scale = (size[0] * 0.5, size[1] * 0.5, size[2] * 0.5)
    bpy.ops.object.transform_apply(location=False, rotation=False, scale=True)
    if radius > 0:
        mod = ob.modifiers.new("Bevel", "BEVEL")
        mod.width = radius
        mod.segments = segments
        mod.limit_method = "ANGLE"
        mod.angle_limit = math.radians(30)
        mod.harden_normals = False
        bpy.context.view_layer.objects.active = ob
        bpy.ops.object.modifier_apply(modifier=mod.name)
    if smooth:
        smooth_by_angle(ob, 40.0)
    for c in list(ob.users_collection):
        c.objects.unlink(ob)
    link(ob)
    PARTS[name] = ob
    return ob


def assign(ob, mat, faces=None):
    if mat.name not in [m.name for m in ob.data.materials if m]:
        ob.data.materials.append(mat)
    idx = [m.name if m else None for m in ob.data.materials].index(mat.name)
    polys = faces if faces is not None else ob.data.polygons
    for poly in polys:
        poly.material_index = idx


def assign_by(ob, materials, picker):
    """Give every face a material from a (name -> material) map via a picker.

    The picker also gets the face's highest vertex: near an arch a face spans a
    whole ring step, and keying off the centre there turns the cladding line
    into a staircase.
    """
    slots = {}
    verts = ob.data.vertices
    for poly in ob.data.polygons:
        zmax = max(verts[i].co.z for i in poly.vertices)
        key = picker(poly.center, poly.normal, zmax)
        if key not in slots:
            mat = materials[key]
            if mat.name not in [m.name for m in ob.data.materials if m]:
                ob.data.materials.append(mat)
            slots[key] = [m.name if m else None for m in ob.data.materials].index(mat.name)
        poly.material_index = slots[key]


# ==== PART 2 ====

# --------------------------------------------------------------------------- #
# The station table: one row per cross-section, nose to tail
#
#   y      nose at +2.10
#   xb zb  half width and height of the bottom edge (sill, or valance at the ends)
#   xw zw  half width and height of the widest point of the flank
#   xbelt  half width at the belt line      zbelt  its height
#   xtop   half width at the roof rail / hood edge   ztop  its height
#   crown  how much the centre of the top surface stands above ztop
#
# Outside the greenhouse the belt is pinned just under the top edge, which
# collapses the side glass band to nothing and lets the fender run unbroken up
# to the hood crease. That single trick is why the nose and tail need no special
# casing in the loft.
# --------------------------------------------------------------------------- #
STATIONS = [
    # y      xb     zb     xw     zw     xbelt  zbelt  xtop   ztop   crown
    # Overhauled nose: lower, thinner wedge (hood leading edge ~30 mm lower,
    # valance tucked up) so the front reads as the reference car's low nose
    # rather than a tall slab.
    (2.100, 0.630, 0.290, 0.690, 0.455, 0.645, 0.600, 0.615, 0.612, 0.012),
    (2.060, 0.676, 0.262, 0.728, 0.458, 0.695, 0.640, 0.650, 0.650, 0.016),
    (2.020, 0.706, 0.240, 0.758, 0.460, 0.720, 0.668, 0.668, 0.682, 0.020),
    (1.980, 0.724, 0.224, 0.778, 0.462, 0.738, 0.692, 0.685, 0.702, 0.023),
    (1.940, 0.736, 0.210, 0.788, 0.462, 0.748, 0.710, 0.698, 0.724, 0.025),
    (1.870, 0.752, 0.196, 0.806, 0.458, 0.762, 0.736, 0.708, 0.744, 0.028),
    (1.790, 0.757, 0.180, 0.813, 0.455, 0.766, 0.752, 0.712, 0.756, 0.030),
    (1.680, 0.755, 0.172, 0.820, 0.452, 0.773, 0.760, 0.716, 0.764, 0.030),
    (1.560, 0.750, 0.168, 0.824, 0.450, 0.780, 0.782, 0.706, 0.784, 0.030),
    (1.420, 0.746, 0.166, 0.826, 0.450, 0.786, 0.804, 0.700, 0.804, 0.029),
    (1.280, 0.743, 0.165, 0.826, 0.450, 0.790, 0.826, 0.696, 0.822, 0.027),
    (1.140, 0.740, 0.165, 0.819, 0.450, 0.793, 0.846, 0.694, 0.838, 0.025),
    (0.980, 0.738, 0.165, 0.819, 0.450, 0.795, 0.864, 0.692, 0.852, 0.023),
    (0.820, 0.736, 0.165, 0.819, 0.450, 0.796, 0.878, 0.690, 0.864, 0.021),
    (0.680, 0.734, 0.165, 0.819, 0.450, 0.797, 0.886, 0.686, 0.878, 0.019),
    (0.560, 0.733, 0.165, 0.819, 0.450, 0.798, 0.878, 0.680, 0.884, 0.018),
    # windscreen: the top surface climbs to the roof, the rail narrows to the roof width
    (0.480, 0.733, 0.165, 0.819, 0.450, 0.797, 0.888, 0.662, 0.950, 0.016),
    (0.380, 0.732, 0.165, 0.819, 0.450, 0.797, 0.893, 0.657, 1.030, 0.014),
    (0.280, 0.732, 0.165, 0.819, 0.450, 0.798, 0.896, 0.650, 1.110, 0.012),
    (0.180, 0.731, 0.165, 0.819, 0.450, 0.798, 0.899, 0.644, 1.190, 0.010),
    (0.100, 0.731, 0.165, 0.819, 0.450, 0.799, 0.900, 0.640, 1.252, 0.009),
    (0.045, 0.730, 0.165, 0.819, 0.450, 0.799, 0.901, 0.638, 1.300, 0.008),
    # roof: narrower rails than the widest flank (tumblehome), as every
    # reference angle shows; the old table carried the rail almost flush
    # with the doorway, which is why the cabin read as a van.
    (-0.020, 0.730, 0.165, 0.819, 0.450, 0.799, 0.902, 0.638, 1.324, 0.007),
    (-0.100, 0.730, 0.165, 0.819, 0.450, 0.800, 0.903, 0.640, 1.330, 0.007),
    (-0.300, 0.730, 0.165, 0.819, 0.450, 0.800, 0.906, 0.640, 1.332, 0.007),
    (-0.500, 0.730, 0.165, 0.819, 0.450, 0.800, 0.909, 0.638, 1.330, 0.007),
    (-0.700, 0.729, 0.165, 0.818, 0.450, 0.799, 0.912, 0.635, 1.320, 0.008),
    # backlight: long and shallow, running back to the tail. This is the
    # liftback's whole character, so it gets most of the rear's length.
    # Rear haunches flare wider than the doors (xw up to 0.838 around the rear
    # arch), and the hatch falls a little flatter toward the ducktail, both
    # as the reference rear three-quarter shows.
    (-0.780, 0.728, 0.155, 0.826, 0.450, 0.798, 0.914, 0.636, 1.298, 0.009),
    (-0.900, 0.727, 0.157, 0.830, 0.450, 0.797, 0.916, 0.632, 1.258, 0.011),
    (-1.020, 0.726, 0.160, 0.834, 0.450, 0.796, 0.918, 0.626, 1.214, 0.013),
    (-1.160, 0.724, 0.164, 0.838, 0.450, 0.794, 0.920, 0.618, 1.164, 0.014),
    (-1.300, 0.721, 0.168, 0.836, 0.450, 0.790, 0.922, 0.608, 1.116, 0.016),
    (-1.440, 0.717, 0.173, 0.832, 0.450, 0.786, 0.924, 0.598, 1.066, 0.017),
    (-1.580, 0.712, 0.180, 0.826, 0.450, 0.781, 0.925, 0.604, 1.008, 0.018),
    (-1.700, 0.707, 0.188, 0.818, 0.450, 0.776, 0.926, 0.632, 0.954, 0.019),
    # short deck, tall tail panel
    (-1.820, 0.701, 0.200, 0.808, 0.450, 0.770, 0.928, 0.690, 0.912, 0.018),
    (-1.920, 0.695, 0.214, 0.800, 0.450, 0.764, 0.930, 0.716, 0.890, 0.016),
    (-2.000, 0.686, 0.230, 0.792, 0.452, 0.756, 0.932, 0.726, 0.878, 0.014),
    (-2.060, 0.664, 0.250, 0.772, 0.455, 0.736, 0.918, 0.704, 0.868, 0.012),
    (-2.100, 0.610, 0.268, 0.716, 0.460, 0.680, 0.884, 0.648, 0.852, 0.010),
]

FIELDS = ("xb", "zb", "xw", "zw", "xbelt", "zbelt", "xtop", "ztop", "crown")
_ROWS = sorted(STATIONS, key=lambda s: s[0])
_YS = [r[0] for r in _ROWS]
_CURVES = {k: pchip(_YS, [r[1 + i] for r in _ROWS]) for i, k in enumerate(FIELDS)}

# Ring sampling budget, fixed so every ring has the same vertex count and every
# colour seam lands on the same index at every station. Levels the arch or the
# belt clamp onto collapse to a point and get dissolved after the loft.
Z_LEVELS = (0.155, 0.225, 0.300, 0.370, 0.440, 0.470, 0.500, 0.524, 0.548, 0.572,
            0.638, 0.660, 0.730, 0.800, 0.860, 0.900)
N_GLASS = 3                       # belt -> roof rail
N_TOP = 5                         # roof rail -> centreline


# --------------------------------------------------------------------------- #
# Section evaluation
# --------------------------------------------------------------------------- #
def z_bottom(y, zb):
    """The bottom edge, lifted where a wheel arch cuts through it.

    The opening is a superellipse anchored on the sill: round over the tyre,
    dropping almost vertically at each end, which is what an arch edge does.
    """
    z = zb
    for ay in (AXLE_F, AXLE_R):
        t = abs(y - ay) / ARCH_W
        if t < 1.0:
            profile = (1.0 - t ** ARCH_P) ** (1.0 / ARCH_Q)
            z = max(z, lerp(zb, ARCH_TOP, profile))
    return z


def arch_edge(ay, n=30, scale=1.0):
    """Points along one wheel arch, front end to rear end, about evenly spaced.

    The superellipse turns vertical at its ends, so stepping it by y - or by
    height - puts 5 cm jumps right where the edge is steepest, and every arch
    boundary built from those samples shows a staircase. Instead walk a dense
    polyline and resample it at equal arc length.
    """
    dense = []
    steps = 240
    for i in range(steps + 1):
        t = -1.0 + 2.0 * i / steps
        y = ay + t * ARCH_W * scale
        dense.append((y, sec(y)["zb"]))
    cum = [0.0]
    for i in range(1, len(dense)):
        cum.append(cum[-1] + math.hypot(dense[i][0] - dense[i - 1][0],
                                        dense[i][1] - dense[i - 1][1]))
    total = cum[-1]
    out = []
    j = 0
    for k in range(n + 1):
        target = total * k / n
        while j < len(cum) - 2 and cum[j] < target:
            j += 1
        out.append(dense[j])
    out[0], out[-1] = dense[0], dense[-1]
    return out


def _dedupe(pairs, gap=0.012):
    """Sort (z, x) handles and keep them at least `gap` apart in z."""
    out = []
    for z, x in sorted(pairs, key=lambda p: p[0]):
        if out and z - out[-1][0] < gap:
            z = out[-1][0] + gap
        out.append((z, x))
    return out


def _make_section(y):
    raw = {k: f(y) for k, f in _CURVES.items()}
    ztop = raw["ztop"]
    zbelt = min(raw["zbelt"], ztop - 0.004)
    zbot = z_bottom(y, raw["zb"])
    xb = raw["xb"]
    xbelt = raw["xbelt"]
    xtop = min(raw["xtop"], xbelt + 0.02)
    crown = max(0.004, raw["crown"])
    mid = lerp(xbelt, xtop, 0.5) + (0.004 if ztop - zbelt > 0.05 else 0.0)
    handles = _dedupe(
        [(ztop, xtop), ((zbelt + ztop) / 2, mid), (zbelt, xbelt)],
        gap=0.006,
    )
    handles = _dedupe(handles + [(zbot, xb), (clamp(raw["zw"], zbot, zbelt), raw["xw"])], gap=0.012)
    if len(handles) < 2:
        handles = [(zbot, xb), (ztop, xtop)]
    side = pchip([p[0] for p in handles], [p[1] for p in handles])
    return {
        "y": y, "xb": xb, "zb": zbot, "zbelt": zbelt, "ztop": ztop,
        "xbelt": xbelt, "xtop": xtop, "crown": crown, "side": side,
        "band": ztop - zbelt,
    }


_SEC = {}


def sec(y):
    key = round(y, 5)
    hit = _SEC.get(key)
    if hit is None:
        hit = _SEC[key] = _make_section(key)
    return hit


def side_x(s, z):
    return max(0.0, s["side"](z))


def band_zs(z0, z1, count, snaps=()):
    """`count` evenly spaced heights, with the material seams snapped onto them."""
    if count < 2:
        return [z0]
    if z1 - z0 < 1e-5:
        return [z0] * count
    zs = [z0 + (z1 - z0) * i / (count - 1) for i in range(count)]
    for snap in snaps:
        if not (z0 + 0.012 < snap < z1 - 0.012):
            continue
        i = min(range(1, count - 1), key=lambda k: abs(zs[k] - snap))
        zs[i] = snap
    return zs


def half_ring(y):
    """Right half of one cross-section, from the bottom edge over the roof centre."""
    s = sec(y)
    zb, zbelt, ztop = s["zb"], s["zbelt"], s["ztop"]
    pts = []
    for level in Z_LEVELS:
        z = clamp(level, zb, zbelt)
        pts.append((side_x(s, z), z))
    for z in band_zs(zbelt, ztop, N_GLASS)[1:]:
        pts.append((side_x(s, z), z))
    xtop, crown = s["xtop"], s["crown"]
    for i in range(N_TOP - 1):
        u = (i + 1) / (N_TOP - 1)          # rail already placed at u = 0
        x = xtop * (1.0 - u)
        pts.append((x, ztop + crown * (1.0 - (x / xtop) ** 2 if xtop > 1e-6 else 0.0)))
    return [(x, y, z) for x, z in pts]


def full_ring(y):
    half = half_ring(y)
    left = [(-x, yy, z) for (x, yy, z) in reversed(half[:-1])]
    return half + left


def station_ys():
    ys = []
    y = Y_REAR
    while y < Y_FRONT - 1e-6:
        ys.append(y)
        y += 0.032
    ys.append(Y_FRONT)
    ys.extend(r[0] for r in STATIONS)
    ys.extend((0.560, 0.045, -0.780, -1.600, -1.700))     # glass boundaries
    for ay in (AXLE_F, AXLE_R):
        # One sample per few centimetres along the opening, so the cladding's edge
        # where it wraps the arch is as smooth as the arch itself.
        ys.extend(y for y, _ in arch_edge(ay, 30))
        for d in (-ARCH_W, -ARCH_W + 0.014, 0.0, ARCH_W - 0.014):
            ys.append(ay + d)
    return sorted({round(v, 4) for v in ys if Y_REAR - 1e-6 <= v <= Y_FRONT + 1e-6})


# --------------------------------------------------------------------------- #
# Body
# --------------------------------------------------------------------------- #
def body_picker(center, normal, zmax):
    y, z = center.y, center.z
    s = sec(y)
    if z < Z_UNDER:
        return "Underbody"
    # The greenhouse stays body colour: the white frames the user sees around the
    # glass are the shell itself, with only a thin rubber seal on top of it.
    if zmax <= Z_CLAD[1]:
        return "Paint_Black"
    if Z_STRIPE_LIGHT[0] <= z <= Z_STRIPE_LIGHT[1]:
        return "Stripe_Light"
    if Z_STRIPE[0] <= z <= Z_STRIPE[1]:
        return "Trim_Black"
    return "Paint_White"


def build_body():
    ys = station_ys()
    rings = [full_ring(y) for y in ys]
    ob = loft(rings, cap_start=True, cap_end=True, name="Trueno_Body")
    assign_by(ob, MATS, body_picker)
    smooth_by_angle(ob, 34.0)
    print(f"body: {len(ys)} stations, {len(ob.data.vertices)} verts, {len(ob.data.polygons)} faces")
    return ob


# --------------------------------------------------------------------------- #
# Glass
# --------------------------------------------------------------------------- #
def top_z(s, x):
    x = min(abs(x), s["xtop"])
    return s["ztop"] + s["crown"] * (1.0 - (x / s["xtop"]) ** 2)


def top_patch(name, y0, y1, x_inset, n_y=10, n_x=12, lift=0.004, end_inset=0.012):
    verts, faces = [], []
    for i in range(n_y + 1):
        t = i / n_y
        y = lerp(y0, y1, t)
        s = sec(y)
        shrink = min(x_inset + (end_inset if i in (0, n_y) else 0.0), s["xtop"] * 0.4)
        for j in range(n_x + 1):
            x = (-1.0 + 2.0 * j / n_x) * (s["xtop"] - shrink)
            verts.append((x, y, top_z(s, x) + lift))
    for i in range(n_y):
        for j in range(n_x):
            a = i * (n_x + 1) + j
            b = a + n_x + 1
            faces.append((a, a + 1, b + 1, b))
    return new_obj(name, verts, faces, smooth=True)


def side_pt(y, u, out=0.004):
    s = sec(y)
    z = lerp(s["zbelt"], s["ztop"], clamp(u, 0.0, 1.0))
    return side_x(s, z) + out, z


def side_patch(name, yb0, yb1, yt0, yt1, u0, u1, n_s=10, n_v=4, side=1, out=0.004):
    """A pane on the flank. The bottom edge runs yb0->yb1 at u0, the top edge
    runs yt0->yt1 at u1, which is how the A- and C-pillar rake is set."""
    verts, faces = [], []
    for i in range(n_s + 1):
        t = i / n_s
        yb, yt = lerp(yb0, yb1, t), lerp(yt0, yt1, t)
        for j in range(n_v + 1):
            v = j / n_v
            y = lerp(yb, yt, v)
            x, z = side_pt(y, lerp(u0, u1, v), out=out)
            verts.append((side * x, y, z))
    for i in range(n_s):
        for j in range(n_v):
            a = i * (n_v + 1) + j
            b = a + n_v + 1
            faces.append((a, a + 1, b + 1, b))
    return new_obj(name, verts, faces, smooth=True)


def build_glass():
    """Glass fills each opening; a thin black rubber ring sits just proud of it.

    The frame around every pane is the shell itself, painted body white — only
    the seal is black, the way the real car's is. The B-pillar between the door
    and quarter glass is the one place the surround is black all the way.
    """
    panes = []
    for tag, y0, y1, inset in (("wind", 0.545, 0.092, 0.066),
                               ("hatch", -0.795, -1.874, 0.054)):
        panes.append(top_patch("SEAL_" + tag, y0 + 0.013, y1 - 0.013,
                               max(0.010, inset - 0.012), lift=0.0030, end_inset=0.006))
        panes.append(top_patch("GLASS_" + tag, y0, y1, inset, lift=0.0046))
    for side, tag in ((1, "L"), (-1, "R")):
        for name, yb0, yb1, yt0, yt1, seal in (
                ("door", 0.486, -0.255, 0.058, -0.230, 0.013),
                ("quarter", -0.335, -0.900, -0.305, -0.688, 0.019)):
            panes.append(side_patch("SEAL_" + name + "_" + tag, yb0 + seal, yb1 - seal,
                                    yt0 + seal, yt1 - seal, 0.030, 0.985,
                                    n_s=12, n_v=3, side=side, out=0.0026))
            panes.append(side_patch("GLASS_" + name + "_" + tag, yb0, yb1, yt0, yt1,
                                    0.055, 0.945, side=side, out=0.0046))
        panes.append(side_patch("SEAL_bpillar_" + tag, -0.255, -0.335, -0.230, -0.305,
                                0.030, 0.985, n_v=3, side=side, out=0.0036))
    for p in panes:
        assign(p, MATS["Trim_Black"] if p.name.startswith("SEAL") else MATS["Glass_Dark"])
        smooth_by_angle(p, 50.0)
    ob = join(panes, "Trueno_Glass")
    print(f"glass: {len(ob.data.vertices)} verts")
    return ob


def join(objects, name):
    objects = [o for o in objects if o is not None]
    bpy.ops.object.select_all(action="DESELECT")
    for ob in objects:
        ob.select_set(True)
    bpy.context.view_layer.objects.active = objects[0]
    bpy.ops.object.join()
    ob = bpy.context.active_object
    ob.name = name
    ob.data.name = name
    ob.select_set(False)
    PARTS.pop(name, None)
    PARTS[name] = ob
    return ob


# ==== PART 3 ====

# --------------------------------------------------------------------------- #
# Studio: the plain white sweep the reference sheet was shot in
# --------------------------------------------------------------------------- #
def studio():
    col = collection("TruenoStudio")
    for ob in list(col.objects):
        bpy.data.objects.remove(ob, do_unlink=True)

    # Blue-grey sweep like the reference photography, so the white/black panda
    # paint separates from the backdrop instead of washing into it.
    floor_mat = material("Studio_Floor", (0.120, 0.180, 0.280), rough=0.42)
    wall_mat = material("Studio_Wall", (0.100, 0.155, 0.255), rough=0.65)

    bpy.ops.mesh.primitive_plane_add(size=60, location=(0, 0, 0))
    floor = bpy.context.active_object
    floor.name = "STU-floor"
    assign(floor, floor_mat)
    for c in list(floor.users_collection):
        c.objects.unlink(floor)
    col.objects.link(floor)

    for name, loc, rot in (
        ("STU-wall_far", (0, 16, 9), (math.radians(90), 0, 0)),
        ("STU-wall_back", (0, -16, 9), (math.radians(90), 0, 0)),
        ("STU-wall_left", (-18, 0, 9), (math.radians(90), 0, math.radians(90))),
        ("STU-wall_right", (18, 0, 9), (math.radians(90), 0, math.radians(90))),
    ):
        bpy.ops.mesh.primitive_plane_add(size=60, location=loc, rotation=rot)
        wall = bpy.context.active_object
        wall.name = name
        assign(wall, wall_mat)
        for c in list(wall.users_collection):
            c.objects.unlink(wall)
        col.objects.link(wall)

    def area(name, loc, rot, size, energy, colour=(1, 1, 1)):
        data = bpy.data.lights.new(name, type="AREA")
        data.energy = energy
        data.size = size
        data.shape = "SQUARE"
        data.color = colour
        ob = bpy.data.objects.new(name, data)
        ob.location = loc
        ob.rotation_euler = rot
        col.objects.link(ob)
        return ob

    r = math.radians
    area("STU-key", (2.2, 1.6, 7.6), (0, r(14), r(-28)), 6.0, 1050, (1.0, 0.985, 0.96))
    area("STU-top", (0.0, -1.0, 8.4), (0, 0, 0), 9.0, 420, (1.0, 1.0, 1.0))
    area("STU-fill_l", (-7.5, 3.4, 3.4), (r(66), 0, r(-64)), 7.0, 300, (0.93, 0.96, 1.0))
    area("STU-fill_r", (7.5, 3.4, 3.4), (r(66), 0, r(64)), 7.0, 300, (0.93, 0.96, 1.0))
    area("STU-rim", (0.0, -9.0, 4.4), (r(74), 0, 0), 8.0, 520, (1.0, 1.0, 1.0))

    world = bpy.data.worlds.get("TruenoWorld") or bpy.data.worlds.new("TruenoWorld")
    world.use_nodes = True
    bg = next((n for n in world.node_tree.nodes if n.type == "BACKGROUND"), None)
    if bg:
        bg.inputs[0].default_value = (0.08, 0.13, 0.24, 1.0)
        bg.inputs[1].default_value = 0.75
    bpy.context.scene.world = world

    print("studio:ready")
    return col


VIEWS = {
    "front34": ((-4.30, 6.95, 1.42), (0.0, 0.10, 0.66), 62),
    "rear34": ((-4.85, -6.70, 1.48), (0.0, -0.10, 0.68), 62),
    "front": ((0.0, 13.20, 0.62), (0.0, 0.0, 0.70), 110),
    "rear": ((0.0, -13.20, 0.64), (0.0, 0.0, 0.72), 110),
    "side": ((15.60, 0.0, 0.72), (0.0, 0.0, 0.68), 110),
    # The far side of the car faces the key light, so shoot the left wheel.
    "wheel": ((2.95, 3.05, 0.86), (0.70, 1.372, 0.44), 62),
    "nose": ((-1.60, 3.30, 1.15), (0.0, 1.85, 0.70), 70),
    # Checking views, not deliverables.
    "cabin": ((-2.30, 3.10, 2.05), (0.0, -0.05, 1.12), 62),
    "cabin2": ((0.0, 3.60, 1.55), (0.0, -0.10, 1.12), 78),
}

SHOTS = (
    ("front", "front34"),
    ("rear", "rear34"),
    ("side", "side"),
    ("nose", "front"),
    ("tail", "rear"),
    ("wheel", "wheel"),
)

# The contact sheet keeps the reference photo's four-panel layout.
SHEET_SHOTS = ("front", "rear", "side", "wheel")


def camera(name="TruenoCam", view="front34"):
    loc, target, lens = VIEWS[view]
    cam = bpy.data.objects.get(name)
    if cam is None:
        data = bpy.data.cameras.new(name)
        cam = bpy.data.objects.new(name, data)
        collection("TruenoStudio").objects.link(cam)
    cam.data.lens = lens
    cam.location = loc
    direction = Vector(target) - Vector(loc)
    cam.rotation_euler = direction.to_track_quat("-Z", "Y").to_euler()
    bpy.context.scene.camera = cam
    return cam


def setup_render(samples=64, res=(1400, 900)):
    scene = bpy.context.scene
    try:
        scene.render.engine = "BLENDER_EEVEE"
    except TypeError:
        pass
    scene.render.resolution_x, scene.render.resolution_y = res
    scene.render.resolution_percentage = 100
    scene.render.film_transparent = False
    scene.render.image_settings.file_format = "PNG"
    ee = scene.eevee
    for attr, value in (("taa_render_samples", samples), ("use_raytracing", True),
                        ("use_shadows", True), ("use_gtao", True)):
        if hasattr(ee, attr):
            try:
                setattr(ee, attr, value)
            except Exception:
                pass
    scene.view_settings.view_transform = "AgX"
    try:
        scene.view_settings.look = "AgX - Medium High Contrast"
    except TypeError:
        pass
    scene.view_settings.exposure = -0.05


def render(view="front34", path=None, samples=48, res=(1400, 900)):
    setup_render(samples, res)
    camera(view=view)
    if path is None:
        path = os.path.join(CARS, f"trueno_{view}.png")
    bpy.context.scene.render.filepath = path
    bpy.ops.render.render(write_still=True)
    print("rendered:" + path)
    return path


# ==== PART 4 ====

# --------------------------------------------------------------------------- #
# Wheels: dark six-spoke alloys on 185/60 R14, as the reference car runs
# --------------------------------------------------------------------------- #
def wheel_parts():
    """One wheel in local space: axis X, hub at the origin, dish facing +X."""
    parts = []

    tyre = [
        (0.202, -0.084), (0.242, -0.100), (0.280, -0.096), (0.296, -0.073),
        (0.301, -0.030), (0.301, 0.030), (0.296, 0.073), (0.280, 0.096),
        (0.242, 0.100), (0.202, 0.084),
    ]
    parts.append((lathe("GEO-tyre", tyre, 44, axis="X"), "Rubber"))

    barrel = [
        (0.198, -0.085), (0.205, -0.068), (0.207, 0.058), (0.203, 0.074),
        (0.190, 0.074), (0.186, 0.046),
    ]
    parts.append((lathe("GEO-barrel", barrel, 44, axis="X"), "Wheel_Inner"))

    lip = [(0.186, 0.046), (0.198, 0.048), (0.204, 0.070), (0.194, 0.080)]
    parts.append((lathe("GEO-lip", lip, 44, axis="X"), "Wheel_Polish"))

    back = [(0.0, -0.070), (0.150, -0.072), (0.150, -0.062), (0.0, -0.060)]
    parts.append((lathe("GEO-back", back, 32, axis="X"), "Underbody"))

    # Brake disc, set where it shows between the spokes.
    disc = [(0.030, 0.012), (0.152, 0.014), (0.152, 0.034), (0.030, 0.032)]
    parts.append((lathe("GEO-disc", disc, 36, axis="X"), "Steel_Dark"))
    # Four wheel nuts around the centre cap.
    for i in range(4):
        a = math.pi / 4 + i * math.pi / 2
        parts.append((rbox("GEO-nut", (0.070, 0.048 * math.cos(a), 0.048 * math.sin(a)),
                           (0.012, 0.017, 0.017), radius=0.004, segments=1), "Wheel_Polish"))

    # Six flat spokes, narrow at the hub and flaring out to meet the lip, as on
    # the reference car's dark alloys. Their faces stop level with the lip so
    # the wheel reads as one face, not a dark bowl.
    spoke_v, spoke_f = [], []
    for i in range(6):
        a = 2 * math.pi * i / 6
        ca, sa = math.cos(a), math.sin(a)
        base = len(spoke_v)
        for r, half_w, x in ((0.046, 0.025, 0.040), (0.202, 0.040, 0.056)):
            for v in (-half_w, half_w):
                for xo in (x, x + 0.022):
                    spoke_v.append((xo, r * ca - v * sa, r * sa + v * ca))
        for f in ((0, 1, 3, 2), (4, 6, 7, 5), (0, 4, 5, 1), (2, 3, 7, 6),
                  (0, 2, 6, 4), (1, 5, 7, 3)):
            spoke_f.append(tuple(base + k for k in f))
    parts.append((new_obj("GEO-spokes", spoke_v, spoke_f, smooth=False), "Wheel_Alloy"))

    cap = [(0.0, 0.062), (0.034, 0.062), (0.040, 0.054), (0.030, 0.046), (0.0, 0.046)]
    parts.append((lathe("GEO-cap", cap, 24, axis="X"), "Wheel_Polish"))

    for ob, mat in parts:
        assign(ob, MATS[mat])
        smooth_by_angle(ob, 40.0)
    return [ob for ob, _ in parts]


def build_wheels():
    wheels = []
    for tag, side, ay in (("FL", 1, AXLE_F), ("FR", -1, AXLE_F),
                          ("RL", 1, AXLE_R), ("RR", -1, AXLE_R)):
        parts = wheel_parts()
        ob = join(parts, f"Trueno_Wheel_{tag}")
        if side < 0:
            for v in ob.data.vertices:
                v.co.x = -v.co.x
            recalc(ob)
        ob.location = (side * HUB_X, ay, WHEEL_R)
        force_name(ob, f"Trueno_Wheel_{tag}")
        wheels.append(ob)
    print(f"wheels: {len(wheels)} @ r={WHEEL_R}")
    return wheels


# ==== PART 5 ====

# --------------------------------------------------------------------------- #
# Bumpers: plan-view outlines stacked up in Z, so the corners radius properly
# --------------------------------------------------------------------------- #
def plan_ring(half_w, y_out, y_in, r, n_arc=8, flip=False):
    """A rounded rectangle in plan, closed, symmetric about X."""
    def pt(x, y):
        return (-x, -y) if flip else (x, y)

    r = min(r, half_w * 0.8, abs(y_out - y_in) * 0.8)
    cx, cy = half_w - r, y_out - (r if y_out > y_in else -r)
    half = [pt(0.0, y_out)]
    for i in range(n_arc + 1):
        a = math.pi / 2 * (1.0 - i / n_arc)
        half.append(pt(cx + r * math.cos(a), cy + (r if y_out > y_in else -r) * math.sin(a)))
    half.append(pt(half_w, y_in))
    half.append(pt(0.0, y_in))
    return half + [(-x, y) for (x, y) in reversed(half[1:-1])]


def bumper(name, levels, y_in, flip=False):
    # y_in is given in car coordinates. A flipped (rear) ring mirrors every point
    # through the origin, so its inner edge has to be mirrored too - otherwise the
    # ring's closing point lands at the other end of the car and the loft sweeps a
    # sheet right across both flanks, plating over the wheel arches.
    if flip:
        y_in = -y_in
    rings = []
    for z, half_w, y_out, r in levels:
        ring = plan_ring(half_w, y_out, y_in, r, flip=flip)
        rings.append([(x, y, z) for (x, y) in ring])
    ob = loft(rings, cap_start=True, cap_end=True, name=name)
    # Two-tone like the reference car: a body-colour strip across the top of the
    # bumper, black moulding below. All-black bumpers read as one tall slab and
    # swallow the grille and indicators.
    # The bottom cap faces the floor and lit up as a silver tray under the
    # bumper; keep the lowest band in dark underbody like a chin spoiler shadow.
    assign_by(
        ob,
        MATS,
        lambda c, n, zmax: "Paint_White" if c.z >= 0.490 else ("Underbody" if c.z < 0.300 else "Clad_Black"),
    )
    smooth_by_angle(ob, 38.0)
    return ob


FRONT_BUMPER = [
    (0.274, 0.676, 2.086, 0.062),
    (0.306, 0.760, 2.128, 0.074),
    (0.372, 0.790, 2.150, 0.088),
    (0.505, 0.792, 2.148, 0.092),
    (0.560, 0.794, 2.152, 0.094),
    (0.620, 0.789, 2.145, 0.090),
    (0.654, 0.774, 2.124, 0.084),
]


def panel(name, mat, size, at, radius=0.006, rot=(0.0, 0.0, 0.0)):
    ob = rbox(name, at, size, radius=radius, segments=2)
    if any(rot):
        ob.rotation_euler = rot
    assign(ob, MATS[mat] if isinstance(mat, str) else mat)
    return ob


def text_obj(name, body, size, at, facing="-Y", mat="Badge_White", extrude=0.0025):
    cu = bpy.data.curves.new(name, type="FONT")
    cu.body = body
    cu.size = size
    cu.extrude = extrude
    cu.align_x = "CENTER"
    cu.align_y = "CENTER"
    cu.resolution_u = 3
    ob = bpy.data.objects.new(name, cu)
    link(ob)
    ob.location = at
    ob.rotation_euler = (math.radians(90), 0.0, 0.0 if facing == "-Y" else math.radians(180))
    bpy.ops.object.select_all(action="DESELECT")
    ob.select_set(True)
    bpy.context.view_layer.objects.active = ob
    bpy.ops.object.convert(target="MESH")
    ob = bpy.context.active_object
    ob.name = name
    assign(ob, MATS[mat])
    PARTS[name] = ob
    return ob


def build_front():
    out = [bumper("GEO-bumper_f", FRONT_BUMPER, 1.790)]

    # Black slot across the bumper, the TRUENO script sitting in it.
    out.append(panel("GEO-grille", "Trim_Black", (1.150, 0.030, 0.090), (0.0, 2.150, 0.598), 0.010))
    out.append(panel("GEO-grille_trim", "Chrome", (1.120, 0.020, 0.011), (0.0, 2.154, 0.647), 0.004))
    out.append(text_obj("GEO-badge_trueno", "TRUENO", 0.064, (0.0, 2.166, 0.596), facing="+Y"))
    for sx in (1, -1):
        # Indicator cluster in the bumper's white strip, outboard of the grille:
        # clear segment inboard, amber at the corner, as on the reference car.
        out.append(panel("GEO-ind_f", "Lamp_Amber", (0.170, 0.030, 0.105), (sx * 0.655, 2.162, 0.600), 0.008))
        out.append(panel("GEO-ind_clear", "Glass_Clear", (0.130, 0.030, 0.105), (sx * 0.520, 2.162, 0.600), 0.008))
        out.append(flank_panel("GEO-ind_wrap", 1.980, 2.060, 0.550, 0.650, "Lamp_Amber", 0.004, sx, n_y=2, n_z=1))
        out.append(panel("GEO-fog_f", "Lamp_Fog", (0.115, 0.026, 0.062), (sx * 0.352, 2.150, 0.408), 0.008))
    out.append(panel("GEO-plate_f", "Plate_White", (0.330, 0.014, 0.110), (0.0, 2.152, 0.418), 0.004))
    # Lower intake, so the bumper reads as a mouth and not a slab.
    out.append(panel("GEO-intake_f", "Trim_Black", (1.02, 0.022, 0.062), (0.0, 2.140, 0.352), 0.008))
    # Chin spoiler under the bumper, then a deeper air dam behind it.
    out.append(panel("GEO-lip_f", "Trim_Black", (1.30, 0.100, 0.026), (0.0, 2.098, 0.286), 0.010))
    out.append(panel("GEO-airdam_f", "Trim_Black", (1.16, 0.150, 0.034), (0.0, 2.070, 0.256), 0.014))

    # Pop-up headlamps, raised: tall black buckets standing on the hood with a
    # square lens set into the leading face, as on the reference car. The old
    # low white wedge read as a hood vent with a slit in it.
    for sx in (1, -1):
        pod = rbox("GEO-popup", (sx * 0.500, 1.862, 0.832), (0.360, 0.260, 0.210), radius=0.012, segments=2)
        # Top raked back so the lens faces up-forward: readable from the
        # elevated game camera as well as head-on, unlike a vertical bucket.
        pod.rotation_euler = (math.radians(10.0), 0.0, 0.0)
        assign(pod, MATS["Trim_Black"])
        out.append(pod)
        out.append(panel("GEO-lens", "Lamp_Head", (0.260, 0.022, 0.175), (sx * 0.500, 2.002, 0.857), 0.008,
                         rot=(math.radians(10.0), 0.0, 0.0)))
        out.append(panel("GEO-reflector", "Lamp_Reflector", (0.180, 0.016, 0.110), (sx * 0.500, 2.014, 0.859), 0.006,
                         rot=(math.radians(10.0), 0.0, 0.0)))
    # The gap the lid pivots in, and the seam it sits on when down.
    for sx in (1, -1):
        out.append(panel("GEO-popup_seam", "Trim_Black", (0.400, 0.260, 0.022), (sx * 0.500, 1.875, 0.738), 0.003))

    # Wipers parked at the base of the screen, lying on the glass slope.
    slope = math.radians(-38.5)
    for x0 in (-0.235, 0.235):
        arm = rbox("GEO-wiper", (x0, 0.556, 0.966), (0.430, 0.020, 0.012), radius=0.004, segments=2)
        arm.rotation_euler = (slope, 0.0, 0.0)
        assign(arm, MATS["Trim_Black"])
        out.append(arm)
        blade = rbox("GEO-wiper_blade", (x0, 0.542, 0.976), (0.380, 0.012, 0.008), radius=0.003, segments=2)
        blade.rotation_euler = (slope, 0.0, 0.0)
        assign(blade, MATS["Trim_Black"])
        out.append(blade)
    return out


def build_rear():
    out = [bumper("GEO-bumper_r", FRONT_BUMPER, -1.790, flip=True)]

    # Full-width lamp cluster on the flat tail panel, topped by the thin red
    # strip that runs corner to corner on the reference car.
    out.append(panel("GEO-lamp_house", "Trim_Black", (1.42, 0.030, 0.206), (0.0, -2.096, 0.706), 0.010))
    out.append(panel("GEO-lamp_strip", "Lamp_Red", (1.40, 0.026, 0.040), (0.0, -2.108, 0.800), 0.008))
    for sx in (1, -1):
        out.append(panel("GEO-lamp_red", "Lamp_Red", (0.250, 0.024, 0.155), (sx * 0.585, -2.112, 0.722), 0.008))
        # Reverse segment inboard of the red lens, at cluster height.
        out.append(panel("GEO-lamp_white", "Glass_Clear", (0.050, 0.026, 0.155), (sx * 0.430, -2.114, 0.722), 0.006))
        out.append(panel("GEO-lamp_amb", "Lamp_Amber", (0.065, 0.024, 0.155), (sx * 0.360, -2.112, 0.722), 0.006))
    out.append(panel("GEO-lamp_centre", "Trim_Black", (0.560, 0.026, 0.190), (0.0, -2.104, 0.706), 0.006))
    # Dividers across each red lens, as the real cluster has.
    for sx in (1, -1):
        for dx in (0.505, 0.640):
            out.append(panel("GEO-lamp_divid", "Trim_Black", (0.014, 0.028, 0.155), (sx * dx, -2.116, 0.722), 0.004))
    out.append(panel("GEO-plate_r", "Plate_White", (0.330, 0.014, 0.108), (0.0, -2.120, 0.702), 0.004))
    # Number plate lamps, either side of the plate.
    for sx in (1, -1):
        out.append(panel("GEO-plate_lamp", "Plate_White", (0.070, 0.018, 0.024), (sx * 0.222, -2.116, 0.762), 0.005))
    # Badges are black script on the white tail panel (white text on white paint
    # was invisible), sized up and stood proud of the panel so they read.
    out.append(text_obj("GEO-badge_gt", "GT-APEX", 0.058, (-0.420, -2.118, 0.845), mat="Trim_Black"))
    out.append(text_obj("GEO-badge_toyota", "TOYOTA TRUENO", 0.050, (0.360, -2.118, 0.845), mat="Trim_Black"))

    # Hatch spoiler on the trailing edge of the backlight.
    spoiler = rbox("GEO-spoiler", (0.0, -1.945, 0.920), (1.300, 0.220, 0.050), radius=0.016, segments=2)
    spoiler.rotation_euler = (math.radians(13.0), 0.0, 0.0)
    assign(spoiler, MATS["Paint_Black"])
    out.append(spoiler)
    for sx in (1, -1):
        stanchion = rbox("GEO-spoiler_foot", (sx * 0.560, -1.900, 0.890), (0.075, 0.150, 0.040), radius=0.010, segments=2)
        assign(stanchion, MATS["Trim_Black"])
        out.append(stanchion)

    # Rear wiper, parked vertically on the hatch glass, kept below the
    # ducktail so it does not spike above the trailing edge from behind.
    arm = rbox("GEO-wiper_r", (0.02, -1.795, 0.925), (0.020, 0.230, 0.016), radius=0.006, segments=2)
    arm.rotation_euler = (math.radians(18.5), 0.0, 0.0)
    assign(arm, MATS["Trim_Black"])
    out.append(arm)

    # Exhaust tip and valance.
    pipe = cyl("GEO-exhaust", 0.042, 0.160, (-0.436, -2.160, 0.258), mat="Chrome", axis="Y")
    out.append(pipe)
    out.append(panel("GEO-valance_r", "Trim_Black", (1.30, 0.170, 0.028), (0.0, -2.090, 0.286), 0.010))
    # Roof deflector along the top of the backlight.
    out.append(panel("GEO-roof_lip", "Trim_Black", (1.230, 0.062, 0.028), (0.0, -0.792, 1.312), 0.010))
    # Mudflaps behind the rear wheels, as the reference car wears.
    for sx in (1, -1):
        out.append(panel("GEO-mudflap", "Trim_Black", (0.210, 0.018, 0.240),
                         (sx * HUB_X, AXLE_R - 0.345, 0.170), 0.006))
    return out


def cyl(name, radius, depth, at, mat="Chrome", axis="Y", segments=20):
    bpy.ops.mesh.primitive_cylinder_add(radius=radius, depth=depth, vertices=segments, location=at)
    ob = bpy.context.active_object
    ob.name = name
    if axis == "Y":
        ob.rotation_euler = (math.radians(90), 0, 0)
    elif axis == "X":
        ob.rotation_euler = (0, math.radians(90), 0)
    bpy.ops.object.transform_apply(location=False, rotation=True, scale=False)
    for c in list(ob.users_collection):
        c.objects.unlink(ob)
    link(ob)
    smooth_by_angle(ob, 45.0)
    assign(ob, MATS[mat])
    PARTS[name] = ob
    return ob


def flank_panel(name, y0, y1, z0, z1, mat, out=0.004, side=1, n_y=5, n_z=3):
    """A small panel laid on the flank, following the body's curvature."""
    verts, faces = [], []
    for i in range(n_y + 1):
        y = lerp(y0, y1, i / n_y)
        s = sec(y)
        for j in range(n_z + 1):
            z = lerp(z0, z1, j / n_z)
            verts.append((side * (side_x(s, z) + out), y, z))
    for i in range(n_y):
        for j in range(n_z):
            a = i * (n_z + 1) + j
            b = a + n_z + 1
            faces.append((a, a + 1, b + 1, b))
    ob = new_obj(name, verts, faces, smooth=False)
    assign(ob, MATS[mat])
    return ob


def top_cross(name, y, x0, x1, width=0.006, n=18, sx=1):
    """A shut line running across the top surface at one y."""
    s = sec(y)
    verts, faces = [], []
    for i in range(n + 1):
        x = lerp(x0, x1, i / n) * sx
        z = top_z(s, x) + 0.0016
        verts.append((x, y - width / 2, z))
        verts.append((x, y + width / 2, z))
    for i in range(n):
        a = i * 2
        faces.append((a, a + 1, a + 3, a + 2))
    ob = new_obj(name, verts, faces, smooth=False)
    assign(ob, MATS["Trim_Black"])
    return ob


def build_sides():
    out = []
    # Door mirrors on short stalks, black like the reference.
    for sx in (1, -1):
        stalk = rbox("GEO-mirror_stalk", (sx * 0.820, 0.598, 0.916), (0.110, 0.070, 0.062), radius=0.012, segments=2)
        assign(stalk, MATS["Trim_Black"])
        out.append(stalk)
        head = rbox("GEO-mirror", (sx * 0.868, 0.588, 0.964), (0.100, 0.190, 0.120), radius=0.010, segments=1)
        assign(head, MATS["Trim_Black"])
        out.append(head)
        # Mirror glass, set into the back face.
        out.append(panel("GEO-mirror_glass", "Glass_Dark", (0.014, 0.138, 0.076), (sx * 0.916, 0.588, 0.964), 0.012))

        # Handle: a black flap with a chrome button, as the real car has.
        out.append(panel("GEO-handle", "Trim_Black", (0.118, 0.036, 0.030), (sx * 0.806, 0.086, 0.742), 0.008))
        out.append(panel("GEO-handle_btn", "Chrome", (0.026, 0.020, 0.012), (sx * 0.812, 0.036, 0.742), 0.004))
        out.append(panel("GEO-lock", "Trim_Black", (0.040, 0.016, 0.052), (sx * 0.804, -0.300, 0.752), 0.006))

        # Tail lamp wraps around the corner onto the quarter panel.
        out.append(flank_panel("GEO-lamp_wrap", -2.010, -2.086, 0.646, 0.786, "Lamp_Red", 0.004, sx))
        # Amber side repeater on the front wing, behind the arch.
        out.append(flank_panel("GEO-repeater", 0.985, 1.045, 0.560, 0.606, "Lamp_Amber", 0.005, sx, n_y=2, n_z=1))

    # Fuel filler flap on the left rear quarter: a body-colour rectangle with a
    # dark gap around it, not the old black disc.
    out.append(panel("GEO-filler_gap", "Trim_Black", (0.014, 0.185, 0.155), (-0.806, -1.250, 0.822), 0.006))
    out.append(panel("GEO-filler", "Paint_White", (0.014, 0.165, 0.135), (-0.810, -1.250, 0.822), 0.006))
    # Radio aerial on the left rear quarter, where the AE86 keeps it.
    out.append(cyl("GEO-aerial", 0.0045, 0.210, (-0.706, -1.470, 1.008), mat="Trim_Black", axis="Z", segments=8))
    out.append(panel("GEO-aerial_base", "Trim_Black", (0.026, 0.026, 0.022), (-0.700, -1.470, 0.902), 0.007))
    return out


def tube_along(name, points, radius, mat, segments=6):
    """A thin tube swept through a polyline, for arch mouldings."""
    verts, faces = [], []
    frames = []
    for i, p in enumerate(points):
        p = Vector(p)
        a = Vector(points[max(0, i - 1)])
        b = Vector(points[min(len(points) - 1, i + 1)])
        tangent = (b - a)
        if tangent.length < 1e-8:
            tangent = Vector((0, 1, 0))
        tangent.normalize()
        ref = Vector((1, 0, 0)) if abs(tangent.x) < 0.9 else Vector((0, 0, 1))
        n1 = tangent.cross(ref).normalized()
        n2 = tangent.cross(n1).normalized()
        frames.append((p, n1, n2))
    for p, n1, n2 in frames:
        for s in range(segments):
            a = 2 * math.pi * s / segments
            verts.append(p + (n1 * math.cos(a) + n2 * math.sin(a)) * radius)
    for i in range(len(frames) - 1):
        for s in range(segments):
            s2 = (s + 1) % segments
            a = i * segments + s
            b = i * segments + s2
            c = (i + 1) * segments + s2
            d = (i + 1) * segments + s
            faces.append((a, b, c, d))
    ob = new_obj(name, verts, faces, smooth=True)
    assign(ob, MATS[mat])
    return ob


WELL_X = 0.545                      # inboard wall of a wheel house


def build_wells():
    """Dark tubs behind the arches.

    The shell is open at the bottom, so without these you see straight through an
    arch to the far wheel. Each tub follows the arch's own edge, runs inboard past
    the tyre, and shuts with a flat wall.
    """
    out = []
    for ay in (AXLE_F, AXLE_R):
        for sx in (1, -1):
            edge = []
            for y, z in arch_edge(ay, 30, scale=0.999):
                s = sec(y)
                # 3 mm proud of the shell: the skin has no thickness, so a tub that
                # stops short of its edge leaves a sliver of backface showing.
                edge.append((sx * (side_x(s, z) + 0.003), y, z))
            verts = list(edge) + [(sx * WELL_X, y, z) for _, y, z in edge]
            faces = []
            m = len(edge)
            for i in range(m - 1):
                faces.append((i, i + 1, m + i + 1, m + i))
            # Close the far end with a fan so the tub is watertight.
            cy = sum(p[1] for p in edge) / m
            cz = sum(p[2] for p in edge) / m
            verts.append((sx * WELL_X, cy, cz))
            ci = len(verts) - 1
            for i in range(m - 1):
                faces.append((ci, m + i, m + i + 1))
            ob = new_obj("GEO-well", verts, faces, smooth=True)
            assign(ob, MATS["Underbody"])
            out.append(ob)
    return out


def build_arches():
    """Arch lip: a black plastic moulding, built as a thin band that sits in the
    crease between the flank and the wheel well roof."""
    out = []
    for ay in (AXLE_F, AXLE_R):
        for sx in (1, -1):
            steps = 34
            rings = []
            for y, z in arch_edge(ay, steps, scale=0.995):
                s = sec(y)
                x0 = side_x(s, z)
                # inner edge tucked under the arch, outer edge a lip proud of it
                ring = [
                    (sx * (x0 - 0.028), y, z - 0.001),
                    (sx * (x0 - 0.004), y, z + 0.002),
                    (sx * (x0 + 0.018), y, z + 0.012),
                    (sx * (x0 + 0.006), y, z + 0.045),
                ]
                rings.append(ring)
            verts, faces = [], []
            n = len(rings[0])
            for ring in rings:
                verts.extend(ring)
            for i in range(len(rings) - 1):
                for j in range(n - 1):
                    a = i * n + j
                    b = (i + 1) * n + j
                    faces.append((a, a + 1, b + 1, b))
            ob = new_obj("GEO-arch_lip", verts, faces, smooth=True)
            assign(ob, MATS["Trim_Black"])
            out.append(ob)
    return out


def side_gap(name, y, z0, z1, width=0.006, n=12, sx=1):
    """A shut line scribed on the flank at one y, following the body surface."""
    s = sec(y)
    verts, faces = [], []
    for i in range(n + 1):
        z = lerp(z0, z1, i / n)
        x = (side_x(s, z) + 0.0018) * sx
        verts.append((x, y - width / 2, z))
        verts.append((x, y + width / 2, z))
    for i in range(n):
        a = i * 2
        faces.append((a, a + 1, a + 3, a + 2))
    ob = new_obj(name, verts, faces, smooth=False)
    assign(ob, MATS["Trim_Black"])
    return ob


def top_gap(name, x, y0, y1, width=0.006, n=12, sx=1):
    """A shut line across the top surface (hood and hatch edges)."""
    verts, faces = [], []
    for i in range(n + 1):
        y = lerp(y0, y1, i / n)
        s = sec(y)
        xa = min(x, s["xtop"] - 0.01) * sx
        verts.append((xa - width / 2 * sx, y, top_z(s, xa) + 0.0016))
        verts.append((xa + width / 2 * sx, y, top_z(s, xa) + 0.0016))
    for i in range(n):
        a = i * 2
        faces.append((a, a + 1, a + 3, a + 2))
    ob = new_obj(name, verts, faces, smooth=False)
    assign(ob, MATS["Trim_Black"])
    return ob


def build_shutlines():
    out = []
    for sx in (1, -1):
        out.append(side_gap("GEO-gap_door_f", 0.605, 0.175, 0.892, sx=sx))
        out.append(side_gap("GEO-gap_door_r", -0.352, 0.175, 0.898, sx=sx))
        out.append(top_gap("GEO-gap_hood", 0.640, 2.020, 0.640, sx=sx))
        out.append(side_gap("GEO-gap_quarter", -1.410, 0.300, 0.912, width=0.005, sx=sx))
    # Across the nose, where the hood ends and the front panel begins.
    out.append(top_gap("GEO-gap_nose", 0.640, 1.958, 1.958, width=0.006))
    # Across the bonnet's leading edge, and the tailgate's trailing edge.
    out.append(top_cross("GEO-gap_hood_front", 1.983, -0.596, 0.596))
    out.append(top_cross("GEO-gap_hood_rear", 0.596, -0.612, 0.612))
    out.append(top_cross("GEO-gap_tailgate", -1.952, -0.560, 0.560))
    return out


def build_details():
    parts = build_front() + build_rear() + build_sides() + build_arches() + build_shutlines() + build_wells()
    print(f"details: {len(parts)} parts")
    return parts


# ==== PART 6 ====

# --------------------------------------------------------------------------- #
# Assembly, export, render
# --------------------------------------------------------------------------- #
def build():
    wipe()
    build_materials()
    body = build_body()
    build_details()
    # Take everything in the collection: duplicate part names overwrite each
    # other in PARTS, so the collection is the source of truth here.
    spare = [ob for ob in COL.objects if ob.type == "MESH" and ob is not body]
    body = join([body] + spare, "Trueno_Body")
    force_name(body, "Trueno_Body")
    glass = force_name(build_glass(), "Trueno_Glass")
    build_wheels()
    studio()
    bpy.context.view_layer.update()
    total = sum(len(o.data.polygons) for o in COL.objects if o.type == "MESH")
    print(f"built: {len([o for o in COL.objects if o.type == 'MESH'])} meshes, {total} faces")
    return body, glass


def export():
    col = COL if COL is not None else collection("Trueno")
    for ob in bpy.data.objects:
        try:
            ob.select_set(False)
        except RuntimeError:
            pass
    targets = [o for o in col.objects if o.type == "MESH" and o.name.startswith("Trueno")]
    for ob in targets:
        ob.select_set(True)
    bpy.context.view_layer.objects.active = targets[0]
    glb = os.path.join(CARS, "trueno.glb")
    bpy.ops.export_scene.gltf(
        filepath=glb,
        export_format="GLB",
        use_selection=True,
        export_apply=True,
        export_yup=True,
        export_draco_mesh_compression_enable=False,
        export_materials="EXPORT",
    )
    os.makedirs(CLIENT, exist_ok=True)
    client = os.path.join(CLIENT, "trueno.glb")
    with open(glb, "rb") as src, open(client, "wb") as dst:
        dst.write(src.read())
    print(f"exported: {glb} ({os.path.getsize(glb) / 1024:.0f} KB) -> {client}")
    return glb


def save_blend():
    path = os.path.join(ROOT, "examples", "cars", "trueno.blend")
    bpy.ops.wm.save_as_mainfile(filepath=path)
    print("saved:" + path)


def sheet(paths, out, cols=2, pad=8, down=1):
    """Stack finished renders into one contact sheet, like the reference photo.

    ``down`` box-filters by an integer factor so the sheet stays a sane size.
    """
    import numpy as np

    tiles = []
    for path in paths:
        img = bpy.data.images.load(path, check_existing=False)
        w, h = img.size
        a = np.array(img.pixels[:], dtype=np.float32).reshape(h, w, 4)
        bpy.data.images.remove(img)
        if down > 1:
            a = a.reshape(h // down, down, w // down, down, 4).mean(axis=(1, 3))
        tiles.append(a)
    h, w = tiles[0].shape[0], tiles[0].shape[1]
    rows = (len(tiles) + cols - 1) // cols
    W, H = cols * w + pad * (cols + 1), rows * h + pad * (rows + 1)
    canvas = np.ones((H, W, 4), dtype=np.float32)
    canvas[:, :, :3] = 0.09
    for i, tile in enumerate(tiles):
        r, c = divmod(i, cols)
        y0 = pad + (rows - 1 - r) * (h + pad)
        x0 = pad + c * (w + pad)
        canvas[y0:y0 + h, x0:x0 + w] = tile
    img = bpy.data.images.new("sheet", W, H, alpha=True)
    img.pixels = canvas.ravel()
    img.filepath_raw = out
    img.file_format = "PNG"
    img.save()
    print("sheet:" + out)
    return out


if __name__ == "__main__":
    build()
    files = {}
    for name, view in SHOTS:
        files[name] = render(view, os.path.join(CARS, f"trueno_{name}.png"))
    sheet([files[n] for n in SHEET_SHOTS], os.path.join(CARS, "trueno_sheet.png"), cols=2, down=2)
    export()

