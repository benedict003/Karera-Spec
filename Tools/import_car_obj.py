"""Convert any OBJ+MTL car pack into a Unity-ready FBX (reusable pipeline).

Run (Blender 4.2+ / 5.x):
  blender --background --python Tools/import_car_obj.py -- \
      --src "Models/sources/AE86Trueno.zip" --id trueno --length 4.21

The produced file Assets/KareraSpec/Resources/Models/<id>.fbx is picked up by
CarVisualFactory automatically (it loads Resources/Models/<def.id> for every
catalogue car and falls back to the procedural clay car when the file is
missing) — no script changes needed for a new car.

What it does:
- Unzips --src (zip or folder; nested zips too) to a temp dir and imports the
  OBJ with its MTL + textures.
- Fixes the up-axis: auto-detect treats the smallest bounding-box extent as
  the car height (override with --up y|z). Z-up packs are rotated -90 deg X.
- Finds the FRONT axle: mesh objects using light materials whose names end in
  __FL_ / __FR_ (ZModeler packs) sit at the front; override with --front.
  The car is yawed so the front points +Z (factory convention), keeping Y up.
- Left/right is anchored by FL-vs-FR light material X positions; without
  light materials pass --left +x|-x (default: -x).
- Detects wheel meshes: by object name, else by material name containing
  wheel/tyre/tire/rim/brake. Clusters them into the four corners and renames
  them Wheel_FL / Wheel_FR / Wheel_RL / Wheel_RR (+ _2.. when a corner has
  several meshes) so the factory gets steer/spin pivots.
- Packs that ship tyre + brake meshes but no rim geometry (the AE86 pack) get
  a generated alloy rim (barrel, dished face, hub, 8 spokes) merged into each
  wheel mesh with material "Wheel_Rim_Alloy". Corners that already carry rim
  geometry keep it untouched.
- Copies every referenced texture to Resources/Models/<id>.fbm/<clean>.png
  and exports the FBX with relative, NON-embedded texture paths
  (<id>.fbm/<clean>.png): Unity does not extract Blender FBX-embedded copies
  (textured parts imported white), so the PNGs must exist as project assets
  next to the FBX (same layout as import_car_fbx.py).
- Optionally rescales uniformly to the real overall length (--length, metres).
- Grounds the car (lowest point at Y=0) and centres it on X/Z.
- Bakes rotation/scale into every mesh (wheel spin stays on car-local X;
  translations are kept so wheel positions survive).
- Exports FBX with embedded textures (Unity extracts them to <id>.fbm/).

Verify after import: drive the car in-game once — front wheels must steer and
all four must spin in the driving direction; if steering is mirrored the
left/right anchor was wrong for that pack (re-run with --left +x).
"""
import argparse
import os
import shutil
import sys
import tempfile
import zipfile

import bmesh
import bpy
from math import cos, pi, sin
from mathutils import Matrix, Vector

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
OUT_DIR = os.path.join(ROOT, "Assets", "KareraSpec", "Resources", "Models")
WHEEL_WORDS = ("wheel", "tyre", "tire", "rim", "brake")


def parse_args():
    argv = sys.argv[sys.argv.index("--") + 1:] if "--" in sys.argv else []
    p = argparse.ArgumentParser()
    p.add_argument("--src", required=True, help="zip or folder containing the OBJ pack")
    p.add_argument("--id", required=True, help="car id: writes Models/<id>.fbx")
    p.add_argument("--mesh", default=None, help="OBJ file name inside the pack (default: largest)")
    p.add_argument("--length", type=float, default=None, help="real overall length in metres")
    p.add_argument("--up", choices=("auto", "y", "z"), default="auto")
    p.add_argument("--front", choices=("auto", "+z", "-z"), default="auto",
                   help="which source axis points at the car front before correction")
    p.add_argument("--left", choices=("+x", "-x"), default=None,
                   help="which source X side is the car left (default: auto via FL/FR lights, else -x)")
    p.add_argument("--out", default=None,
                   help="override output FBX path (default: Resources/Models/<id>.fbx; for tests)")
    p.add_argument("--paint-mat", default=None,
                   help="comma-separated source material name(s) that are the body paint; renamed to Paint_White so the garage custom paint applies (e.g. remap)")
    p.add_argument("--glass-mat", default=None,
                   help="comma-separated source material name(s) that are the car glass; renamed to Glass_* so the factory's glass tuning applies (e.g. tint)")
    p.add_argument("--no-rims", action="store_true",
                   help="do not generate alloy rims; use when the pack already carries rim geometry under material names that do not contain 'rim' (e.g. Fujiwara's Hachiroku)")
    return p.parse_args(argv)


def stage_src(src):
    """Return a folder containing the OBJ (unzipping it and nested zips)."""
    src = os.path.abspath(src)
    if os.path.isdir(src):
        return src, None
    tmp = tempfile.mkdtemp(prefix="carpack_")
    with zipfile.ZipFile(src) as z:
        z.extractall(tmp)
    for dirpath, _dirnames, filenames in os.walk(tmp):
        for fn in filenames:
            if fn.lower().endswith(".zip"):
                inner = os.path.join(dirpath, fn)
                with zipfile.ZipFile(inner) as z:
                    z.extractall(os.path.join(dirpath, "_inner"))
    return tmp, tmp


def pick_obj(folder, wanted):
    objs = []
    for dirpath, _dirnames, filenames in os.walk(folder):
        for fn in filenames:
            if fn.lower().endswith(".obj"):
                objs.append(os.path.join(dirpath, fn))
    if not objs:
        raise SystemExit(f"no .obj found under {folder}")
    if wanted:
        for o in objs:
            if os.path.basename(o).lower() == wanted.lower():
                return o
        raise SystemExit(f"--mesh {wanted} not found; have {[os.path.basename(o) for o in objs]}")
    return max(objs, key=os.path.getsize)


def import_obj(path):
    before = set(bpy.data.objects)
    if hasattr(bpy.ops.wm, "obj_import"):
        # Split by material group so per-part objects exist (wheels, lights);
        # ZModeler packs ship one object with usemtl groups only.
        try:
            bpy.ops.wm.obj_import(filepath=path, use_split_objects=True,
                                  use_split_groups=True)
        except TypeError:
            bpy.ops.wm.obj_import(filepath=path)
    else:  # legacy importer (Blender <= 3.x)
        bpy.ops.import_scene.obj(filepath=path)
    meshes = [o for o in bpy.data.objects if o not in before and o.type == "MESH"]
    # ZModeler-style packs ship ONE object with many usemtl groups and no
    # o/g records: split by material so wheels/lights become separate nodes
    # (CarVisualFactory needs per-part wheel nodes).
    split_any = False
    for ob in meshes:
        if len(ob.material_slots) > 1 and ob.data.users == 1:
            bpy.context.view_layer.objects.active = ob
            bpy.ops.object.select_all(action="DESELECT")
            ob.select_set(True)
            bpy.ops.object.mode_set(mode="EDIT")
            bpy.ops.mesh.select_all(action="SELECT")
            bpy.ops.mesh.separate(type="MATERIAL")
            bpy.ops.object.mode_set(mode="OBJECT")
            split_any = True
    if split_any:
        meshes = [o for o in bpy.data.objects if o not in before and o.type == "MESH"]
        print(f"SPLIT into {len(meshes)} objects by material")
    return meshes


def bbox_centre(ob):
    pts = [ob.matrix_world @ Vector(c) for c in ob.bound_box]
    return Vector((sum(p.x for p in pts), sum(p.y for p in pts),
                   sum(p.z for p in pts))) / len(pts)


def warp(objs, m):
    """Apply one world-space matrix to every root object (keeps children)."""
    for ob in objs:
        if ob.parent is None or ob.parent not in objs:
            ob.matrix_world = m @ ob.matrix_world
    bpy.context.view_layer.update()


def world_bounds(objs):
    bpy.context.view_layer.update()
    pts = []
    for ob in objs:
        pts += [ob.matrix_world @ Vector(c) for c in ob.bound_box]
    if not pts:
        raise SystemExit("no meshes imported")
    mn = Vector((min(p.x for p in pts), min(p.y for p in pts), min(p.z for p in pts)))
    mx = Vector((max(p.x for p in pts), max(p.y for p in pts), max(p.z for p in pts)))
    return mn, mx


def mat_light_meshes(objs, suffix):
    out = []
    for ob in objs:
        for slot in ob.material_slots:
            if slot.material and slot.material.name.endswith(suffix):
                out.append(ob)
                break
    return out


def fix_up(objs, mode):
    mn, mx = world_bounds(objs)
    dims = [mx.x - mn.x, mx.y - mn.y, mx.z - mn.z]
    if mode == "auto":
        mode = "y" if min(range(3), key=lambda i: dims[i]) == 1 else "z"
    if mode == "z":  # Z-up pack -> Y-up (game convention)
        warp(objs, Matrix.Rotation(-pi / 2.0, 4, "X"))
        print("UP: rotated -90 deg X (pack was Z-up)")
    else:
        print("UP: kept as-is (height already on Y)")


def yaw_to_front(objs, front_arg):
    """Yaw 180 deg when the front sits at -Z, so the front points +Z."""
    lights = mat_light_meshes(objs, "__FL_") + mat_light_meshes(objs, "__FR_")
    if front_arg == "auto":
        if not lights:
            print("FRONT: unchanged (no __FL_/__FR_ anchor; pass --front if needed)")
            return
        sign = 1 if sum(bbox_centre(o).z for o in lights) >= 0 else -1
    else:
        sign = 1 if front_arg == "+z" else -1
    if sign < 0:
        mn, mx = world_bounds(objs)
        c = Vector(((mn.x + mx.x) / 2.0, 0.0, (mn.z + mx.z) / 2.0))
        warp(objs, Matrix.Translation(c) @ Matrix.Rotation(pi, 4, "Y") @ Matrix.Translation(-c))
        print("FRONT: yawed 180 deg (front was at -Z)")
    else:
        print("FRONT: already at +Z")


def name_wheels(objs, left_sign):
    def wheel_words(ob):
        words = ob.name.lower()
        for slot in ob.material_slots:
            if slot.material:
                words += " " + slot.material.name.lower()
        return words

    def is_caliper(ob):
        # Brake calipers sit beside the disc and must NOT spin with the wheel:
        # keep them on the body (the disc itself stays in the wheel mesh).
        words = ob.name.lower()
        for slot in ob.material_slots:
            if slot.material:
                words += " " + slot.material.name.lower()
        return "caliper" in words or "calliper" in words

    # Packs often carry all four tyres under ONE material (AE86: wheels_tyre
    # spans both axles): island-split wheel meshes so each corner exists.
    for ob in [o for o in objs if any(w in wheel_words(o) for w in WHEEL_WORDS) and not is_caliper(o)]:
        if ob.data.users != 1:
            continue
        bpy.context.view_layer.objects.active = ob
        bpy.ops.object.select_all(action="DESELECT")
        ob.select_set(True)
        bpy.ops.object.mode_set(mode="EDIT")
        bpy.ops.mesh.select_all(action="SELECT")
        bpy.ops.mesh.separate(type="LOOSE")
        bpy.ops.object.mode_set(mode="OBJECT")

    mn, mx = world_bounds(objs)
    car_dims = mx - mn
    wheel_max = 0.55 * min(car_dims.x, car_dims.y, car_dims.z) if min(car_dims.x, car_dims.y, car_dims.z) > 0 else 1e9
    wheels = []
    for o in bpy.data.objects:
        if o.type != "MESH" or not any(w in wheel_words(o) for w in WHEEL_WORDS):
            continue
        if is_caliper(o):
            continue
        # A wheel-sized loose island only: a body trim mesh that happens to
        # use a rim/brake material spans much more than one wheel and stays
        # on the body.
        wmn, wmx = world_bounds([o])
        if max(wmx.x - wmn.x, wmx.y - wmn.y, wmx.z - wmn.z) > wheel_max:
            continue
        wheels.append(o)
    if not wheels:
        print("WHEELS: none detected — factory falls back to fixed pivots")
        return
    cx = (mn.x + mx.x) / 2.0
    cz = (mn.z + mx.z) / 2.0
    groups = {"FL": [], "FR": [], "RL": [], "RR": []}
    for ob in wheels:
        p = bbox_centre(ob)
        rear = p.z < cz
        left = (p.x < cx) == (left_sign < 0)
        groups[("R" if rear else "F") + ("L" if left else "R")].append(ob)
    # Per-corner refinement: the wheel centre comes from the tyre pieces;
    # only loose islands within ~0.3 wheel radii of that centre belong to the
    # wheel. Trim/bumper pieces that merely share a rim/brake material stay
    # with the body.
    for key in list(groups.keys()):
        obs = groups[key]
        if not obs:
            continue
        def strong(o):
            # Wheel/tyre parts always spin; a chunk can sit off-centre
            # (tread segments), so never drop these by distance.
            names = [s.material.name.lower() for s in o.material_slots if s.material]
            return any(k in n for n in names for k in ('wheel', 'tyre', 'tire'))
        tyres = [o for o in obs if any(s.material and ('tyre' in s.material.name.lower() or 'tire' in s.material.name.lower()) for s in o.material_slots)]
        ref = tyres if tyres else obs
        pts = [o.matrix_world @ Vector(c) for o in ref for c in o.bound_box]
        wc = sum(pts, Vector()) / len(pts)
        wsize = max(max(p[i] for p in pts) - min(p[i] for p in pts) for i in range(3))
        kept = []
        for o in obs:
            if strong(o):
                kept.append(o)
                continue
            p2 = [o.matrix_world @ Vector(c) for c in o.bound_box]
            oc = sum(p2, Vector()) / len(p2)
            if (oc - wc).length <= 0.25 * wsize + 0.02:
                kept.append(o)
        groups[key] = kept
    for key, obs in groups.items():
        if not obs:
            print(f"WHEELS: corner {key} has no meshes!")
            continue
        # Join every loose island of the corner (tyre, rim, brake, ...) into
        # ONE wheel mesh per corner so CarVisualFactory gets exactly four
        # Wheel_* nodes; then move the mesh data so the object origin is the
        # wheel centre (clean spin pivot around the car-local X axle).
        bpy.ops.object.select_all(action="DESELECT")
        obs_sorted = sorted(obs, key=lambda o: -max(o.dimensions))
        for ob in obs_sorted:
            ob.select_set(True)
        bpy.context.view_layer.objects.active = obs_sorted[0]
        if len(obs_sorted) > 1:
            bpy.ops.object.join()
        ob = bpy.context.view_layer.objects.active
        ob.name = f"Wheel_{key}"
        me = ob.data
        if len(me.vertices) > 0:
            mw = ob.matrix_world.copy()
            pts = [mw @ Vector(c) for c in ob.bound_box]
            wc = Vector((sum(p.x for p in pts), sum(p.y for p in pts), sum(p.z for p in pts))) / len(pts)
            lc = mw.inverted() @ wc
            me.transform(Matrix.Translation(-lc))
            ob.matrix_world.translation = wc
    print("WHEELS:", {k: len(v) for k, v in groups.items()},
          f"(left = {'+X' if left_sign > 0 else '-X'})")

    # Join every remaining (non-wheel) mesh piece into ONE Body object so
    # CarVisualFactory animates 4 wheels + 1 body instead of dozens of parts.
    body_parts = [o for o in bpy.data.objects if o.type == "MESH" and not o.name.startswith("Wheel_")]
    if len(body_parts) > 1:
        bpy.ops.object.select_all(action="DESELECT")
        parts_sorted = sorted(body_parts, key=lambda o: -len(o.data.polygons))
        for ob in parts_sorted:
            ob.select_set(True)
        bpy.context.view_layer.objects.active = parts_sorted[0]
        bpy.ops.object.join()
    if body_parts:
        bpy.context.view_layer.objects.active.name = "Body"
    print(f"BODY joined: {len(body_parts)} pieces -> 1 mesh")


def _rim_materials():
    def mk(name, color, metallic, rough):
        m = bpy.data.materials.get(name)
        if m is not None:
            return m
        m = bpy.data.materials.new(name)
        m.use_nodes = True
        bsdf = m.node_tree.nodes.get("Principled BSDF")
        if bsdf is not None:
            bsdf.inputs["Base Color"].default_value = (color[0], color[1], color[2], 1.0)
            bsdf.inputs["Metallic"].default_value = metallic
            bsdf.inputs["Roughness"].default_value = rough
        else:
            m.diffuse_color = (color[0], color[1], color[2], 1.0)
            m.metallic = metallic
            m.roughness = rough
        return m
    return (mk("Wheel_Rim_Alloy", (0.62, 0.65, 0.68), 0.9, 0.30),
            mk("Wheel_Rim_Dark", (0.045, 0.050, 0.055), 0.55, 0.45))


def add_rims(objs, cx):
    """Generate an alloy rim for every wheel mesh that ships none.

    Some packs (the AE86 Trueno zip) contain only the tyre shell + brake
    discs, so the wheels read as hollow tori from outside. For each Wheel_*
    mesh without a rim material, build a lathe-turned alloy (barrel, lip,
    dished dark backing, hub, centre cap, 5 lug nuts, 8 tapered spokes)
    sized from the tyre's own outer radius / bead radius / tread width and
    merge it into the wheel mesh so it steers and spins with the tyre.
    """
    alloy, dark = _rim_materials()
    bpy.context.view_layer.update()
    done = 0
    for ob in [o for o in objs if o.type == "MESH" and o.name.startswith("Wheel_")]:
        names = [s.material.name.lower() for s in ob.material_slots if s.material]
        if any("rim" in n for n in names):
            continue  # pack already carries rim geometry for this wheel
        wc = ob.matrix_world.translation.copy()
        pts = [ob.matrix_world @ v.co for v in ob.data.vertices]
        if not pts:
            continue
        rad = [(p.y - wc.y) ** 2 + (p.z - wc.z) ** 2 for p in pts]
        rad = [r ** 0.5 for r in rad]
        R = max(rad)
        if R < 0.05:
            continue
        inner = [r for r in rad if r >= 0.5 * R]
        R_bead = min(inner) if inner else 0.68 * R
        if R_bead > 0.95 * R:
            continue  # solid wheel (no hollow tyre well) -> nothing to fill
        xmin = min(p.x for p in pts)
        xmax = max(p.x for p in pts)
        halfw = 0.5 * (xmax - xmin)
        s = 1.0 if wc.x >= cx else -1.0  # outboard side of the car
        gap = R - R_bead
        Rb = R_bead + 0.02 * gap          # barrel outer radius (seals the bead)
        Rl = Rb - 0.16 * gap              # lip inner radius
        Rdish = Rl - 0.02 * gap           # dished face outer radius
        Rh = 0.30 * Rb                    # hub radius
        Rcap = 0.50 * Rh                  # centre cap radius
        t_lip = halfw - 0.07 * R
        t_face = t_lip - 0.16 * R
        t_back = t_face - 0.42 * R

        verts, faces, fmats = [], [], []

        # Offsets from the wheel centre (the rim object is placed at wc).
        def P(r, t, ang):
            return (s * t, r * cos(ang), r * sin(ang))

        def quad(a, b, c, d, mi):
            faces.append((a, b, c, d))
            fmats.append(mi)

        N = 24
        angs = [2.0 * pi * k / N for k in range(N)]
        # 1) lathe-turned shell: barrel -> lip face -> dish wall -> dark
        #    backing -> hub bore -> closed back. (radius, outboard offset, mat)
        prof = [
            (Rb, t_back, 0), (Rb, t_lip, 0), (Rl, t_lip, 0),
            (Rdish, t_face, 0), (Rh, t_face, 1), (Rh, t_back, 1),
        ]
        seg_mat = [0, 0, 0, 1, 1, 1]
        base = len(verts)
        for (r, t, _m) in prof:
            for a in angs:
                verts.append(P(r, t, a))
        for si in range(len(prof)):
            s2 = (si + 1) % len(prof)
            for k in range(N):
                k2 = (k + 1) % N
                quad(base + si * N + k, base + si * N + k2,
                     base + s2 * N + k2, base + s2 * N + k, seg_mat[si])

        def cyl(radius, t0, t1, mi, n=20, off_y=0.0, off_z=0.0):
            b = len(verts)
            for t in (t0, t1):
                for k in range(n):
                    a = 2.0 * pi * k / n
                    verts.append((s * t, off_y + radius * cos(a),
                                  off_z + radius * sin(a)))
            for k in range(n):
                k2 = (k + 1) % n
                quad(b + k, b + k2, b + n + k2, b + n + k, mi)
            faces.append(tuple(b + n + k for k in range(n)))
            fmats.append(mi)
            faces.append(tuple(b + k for k in reversed(range(n))))
            fmats.append(mi)

        # 2) hub solid filling the bore + raised centre cap
        t_hub = t_face + 0.075 * R
        cyl(Rh + 0.0005, t_face - 0.06 * R, t_hub, 0, n=24)
        cyl(Rcap, t_hub - 0.01 * R, t_hub + 0.05 * R, 0, n=20)
        # 3) five lug nuts around the hub (dark)
        nut_r = 0.13 * Rh
        nut_ring = 0.68 * Rh
        for k in range(5):
            a = 2.0 * pi * k / 5.0
            cyl(nut_r, t_hub - 0.002, t_hub + 0.055 * R, 1, n=8,
                off_y=nut_ring * cos(a), off_z=nut_ring * sin(a))
        # 4) eight tapered spokes from hub to dish wall (alloy)
        r0 = 0.80 * Rh
        r1 = Rdish - 0.02 * gap
        w0 = 0.50 * Rh
        w1 = 0.72 * Rh
        t_in = t_face + 0.01 * R
        t_out0 = t_hub - 0.002 * R
        t_out1 = t_face + 0.035 * R
        for k in range(8):
            a = 2.0 * pi * k / 8.0 + 0.20
            ca, sa = cos(a), sin(a)
            b = len(verts)
            for (rr, ww, to) in ((r0, w0, t_out0), (r1, w1, t_out1)):
                for side in (-0.5, 0.5):
                    yy = rr * ca - side * ww * sa
                    zz = rr * sa + side * ww * ca
                    for tt in (t_in, to):
                        verts.append((s * tt, yy, zz))
            quad(b + 0, b + 1, b + 3, b + 2, 0)   # hub end
            quad(b + 4, b + 6, b + 7, b + 5, 0)   # rim end
            quad(b + 0, b + 2, b + 6, b + 4, 0)   # inner face
            quad(b + 1, b + 5, b + 7, b + 3, 0)   # outer face
            quad(b + 2, b + 3, b + 7, b + 6, 0)   # +side
            quad(b + 0, b + 4, b + 5, b + 1, 0)   # -side

        me = bpy.data.meshes.new(ob.name + "_rim")
        me.from_pydata(verts, [], faces)
        me.materials.append(alloy)
        me.materials.append(dark)
        for poly, mi in zip(me.polygons, fmats):
            poly.material_index = mi
        me.update()
        bm = bmesh.new()
        bm.from_mesh(me)
        bmesh.ops.recalc_face_normals(bm, faces=bm.faces)
        bm.to_mesh(me)
        bm.free()
        rim_ob = bpy.data.objects.new(ob.name + "_rim", me)
        rim_ob.matrix_world = Matrix.Translation(wc)
        bpy.context.scene.collection.objects.link(rim_ob)
        bpy.ops.object.select_all(action="DESELECT")
        rim_ob.select_set(True)
        ob.select_set(True)
        bpy.context.view_layer.objects.active = ob
        bpy.ops.object.join()
        done += 1
    if done:
        print(f"RIMS: generated alloy rims for {done} wheel(s)")
    return done


def main():
    args = parse_args()
    folder, tmp = stage_src(args.src)
    obj_path = pick_obj(folder, args.mesh)
    bpy.ops.object.select_all(action="SELECT")
    bpy.ops.object.delete(use_global=False)
    objs = import_obj(obj_path)
    print(f"IMPORTED {len(objs)} meshes from {obj_path}")

    fix_up(objs, args.up)
    yaw_to_front(objs, args.front)

    left_sign = None
    if args.left:
        left_sign = 1 if args.left == "+x" else -1
    else:
        fl = mat_light_meshes(objs, "__FL_")
        fr = mat_light_meshes(objs, "__FR_")
        if fl and fr:
            fx = (sum(bbox_centre(o).x for o in fl) / len(fl)
                  - sum(bbox_centre(o).x for o in fr) / len(fr))
            left_sign = 1 if fx > 0 else -1
        else:
            left_sign = -1
    name_wheels(objs, left_sign)
    # Rename pack-specific paint / glass material names so CarVisualFactory
    # picks them up (Paint_* = garage custom paint slots, Glass_* = glass
    # tuning). Duplicate MTL/newmtl names are merged by Blender's importer,
    # so matching on the material name covers every slot that uses them.
    if args.paint_mat:
        for nm in [s.strip() for s in args.paint_mat.split(",") if s.strip()]:
            for mat in bpy.data.materials:
                if mat.name == nm:
                    mat.name = "Paint_White"
                    print(f"PAINT MATERIAL {nm} -> Paint_White")
    if args.glass_mat:
        for nm in [s.strip() for s in args.glass_mat.split(",") if s.strip()]:
            for mat in bpy.data.materials:
                if mat.name == nm:
                    mat.name = "Glass_Tint"
                    print(f"GLASS MATERIAL {nm} -> Glass_Tint")
    # Island-splitting in name_wheels creates new objects: refresh so the
    # scale/ground/bake stages below cover them too.
    objs = [o for o in bpy.data.objects if o.type == "MESH"]
    _bmn, _bmx = world_bounds(objs)
    if args.no_rims:
        print("RIMS: skipped (--no-rims, pack carries its own wheels)")
    else:
        add_rims(objs, (_bmn.x + _bmx.x) / 2.0)

    mn, mx = world_bounds(objs)
    dims = Vector((mx.x - mn.x, mx.y - mn.y, mx.z - mn.z))
    print(f"DIMS (source, m): X {dims.x:.2f}  Y {dims.y:.2f}  Z {dims.z:.2f}")

    if args.length:
        s = args.length / max(dims.x, dims.z)
        warp(objs, Matrix.Scale(s, 4))
        print(f"SCALED x{s:.4f} to length {args.length} m")

    # Ground + centre: lowest point at Y=0, centred on X/Z at the origin.
    mn, mx = world_bounds(objs)
    off = Vector((-(mn.x + mx.x) / 2.0, -mn.y, -(mn.z + mx.z) / 2.0))
    warp(objs, Matrix.Translation(off))

    # Bake rotation/scale into mesh data (keep translations: wheel positions).
    for ob in list(bpy.data.objects):
        if ob.type != "MESH":
            continue
        bpy.ops.object.select_all(action="DESELECT")
        ob.select_set(True)
        bpy.context.view_layer.objects.active = ob
        bpy.ops.object.transform_apply(location=False, rotation=True, scale=True)

    # Internal coords above are Y-up/+Z-front. Rotate to upright Blender coords
    # (Z up, -Y front) before the standard FBX export (axis_up=Y, forward=-Z):
    # the written FBX is then true Unity axes (X width, Y up, Z front) like
    # civic.fbx, and re-imports upright in Blender.
    for ob in list(bpy.data.objects):
        if ob.type != "MESH":
            continue
        bpy.ops.object.select_all(action="DESELECT")
        ob.select_set(True)
        bpy.context.view_layer.objects.active = ob
        ob.matrix_world = Matrix.Rotation(pi / 2.0, 4, "X") @ ob.matrix_world
    bpy.context.view_layer.update()
    meshes = [o for o in bpy.data.objects if o.type == "MESH"]
    mn, mx = world_bounds(meshes)
    off = Vector((-(mn.x + mx.x) / 2.0, -(mn.y + mx.y) / 2.0, -mn.z))
    for ob in meshes:
        ob.matrix_world = Matrix.Translation(off) @ ob.matrix_world
    bpy.context.view_layer.update()
    for ob in meshes:
        bpy.ops.object.select_all(action="DESELECT")
        ob.select_set(True)
        bpy.context.view_layer.objects.active = ob
        bpy.ops.object.transform_apply(location=False, rotation=True, scale=True)

    mn, mx = world_bounds([o for o in bpy.data.objects if o.type == "MESH"])
    print(f"FINAL DIMS (m): X {mx.x - mn.x:.2f}  Y {mx.y - mn.y:.2f}  Z {mx.z - mn.z:.2f}")
    print("WHEEL NODES:", sorted(o.name for o in bpy.data.objects
                                 if o.type == "MESH" and "Wheel_" in o.name))

    os.makedirs(OUT_DIR, exist_ok=True)
    dst = args.out if args.out else os.path.join(OUT_DIR, f"{args.id}.fbx")
    dst = os.path.abspath(dst)
    # Textures as plain project files in Resources/Models/<id>.fbm/ with clean
    # names; the FBX references them relative to itself. Unity does not extract
    # Blender FBX-embedded copies, so without these files textured parts
    # import white.
    fbm_dir = os.path.join(os.path.dirname(dst), f"{os.path.splitext(os.path.basename(dst))[0]}.fbm")
    os.makedirs(fbm_dir, exist_ok=True)
    wrote = 0
    for img in list(bpy.data.images):
        if img.source != "FILE" or not img.filepath:
            continue
        src_path = bpy.path.abspath(img.filepath) if img.filepath else ""
        base = os.path.basename(src_path.replace("\\", "/"))
        if not base:
            base = img.name + ".png"
        base = "".join(ch if (ch.isalnum() or ch in "._-") else "_" for ch in base)
        tex_dst = os.path.join(fbm_dir, base)
        try:
            if os.path.isfile(src_path) and src_path.lower().endswith(".png"):
                # OBJ packs point straight at PNG files: copy them (Blender's
                # OBJ importer leaves image pixels lazy, so img.save() fails).
                shutil.copyfile(src_path, tex_dst)
            else:
                img.filepath_raw = tex_dst
                img.file_format = "PNG"
                img.save()
            img.filepath_raw = tex_dst
            img.name = os.path.splitext(base)[0]
            wrote += 1
        except RuntimeError as e:
            print(f"IMG save failed for {base}: {e}")
    print(f"TEXTURES: wrote {wrote} file(s) to {fbm_dir}")
    kwargs = dict(
        filepath=dst,
        use_selection=False,
        apply_unit_scale=True,
        axis_forward="-Z",
        axis_up="Y",
        object_types={"MESH"},
        mesh_smooth_type="OFF",
        bake_anim=False,
        path_mode="RELATIVE",
        embed_textures=False,
    )
    try:
        bpy.ops.export_scene.fbx(bake_space_transform=True, **kwargs)
    except TypeError:
        kwargs.pop("path_mode", None)
        kwargs.pop("embed_textures", None)
        bpy.ops.export_scene.fbx(**kwargs)
    print(f"EXPORTED {dst} ({os.path.getsize(dst)} bytes)")
    if tmp:
        shutil.rmtree(tmp, ignore_errors=True)


main()
