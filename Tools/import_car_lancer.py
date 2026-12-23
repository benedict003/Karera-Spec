"""Convert the Mitsubishi Lancer Evolution X OBJ pack into a Unity-ready FBX.

Run (Blender 5.x):
  blender --background --factory-startup --python Tools/import_car_lancer.py -- \
      --src Models/sources/lancer/Lancer_Evolution.obj --id lancer --length 4.50

Pack facts (analyzed from Downloads "Lancer+Evolution+model.obj" +
"lancer evolution textures.rar"):
- Blender 2.78 OBJ export of 'Lancer Evolution model.blend' (Y-up, front +Z,
  left = +X, right-handed -> FBX export lands FL at Unity -X), 53 objects,
  182,530 verts, 357,519 tris, no MTL in Downloads (a rebuilt
  "Lancer Evolution model.mtl" sits next to the copy in Models/sources/lancer/).
- Two studio objects ship with the car and are removed: "Círculo_Círculo.001"
  (16.54-unit sky sphere / backdrop, 2,304 tris, material None) and
  "Plano.000_Plano.003" (backdrop card, 18 tris, material Materiais).
- Car body: 1.66 x 1.26 x 3.68 units (x, y up, z front), wheels at
  z = +0.87 (front) and z = -1.30 (rear), track half 0.62 around the body
  centre x = -0.12; tyre diameter 0.55, width 0.25 (touches y = -0.01).
  Scaled to --length 4.50 m gives wheelbase 2.65 m, track 1.52 m, tyre
  0.67 m (Evo X: 4.50 m, 2.65 m wheelbase, 1.54 m track, 235/45R18 = 0.67 m).
- Wheels (4 corners, 17,648 tris each raw):
    tyre      one object per corner ("Círculo.005/009/010/012...") 3,584 tris,
              materials Materiais.006 (sidewall) + Materiais.009 (tread/UV)
    rim       two axle-pair objects per axle: "Círculo.002/006" + "Plano.022/025"
              (Materiais.007 alloy + Materiais.008 spokes), 4,688 tris/wheel
    brake disc "Cilindro.002/003_Cilindro.004" (Materiais.021), dia 0.29,
              5,088 tris/wheel
    hub       "Círculo.003/004/007/008" (Materiais.010, .011) +
              "Plano.024/162" (Materiais.013, .014, .020), 4,288 tris/wheel
    axle      "aaaa.000/002_Cilindro.*" (Materiais.012) -> kept on Body
  Axle-pair objects hold left + right pieces; the script splits them at the
  body centreline (x = -0.12) into per-corner halves.
- The 3.68 m body shell uses "Materiais.002" (paint); "Material.000" is the
  painted rear wing + mirror caps + antenna. "Materiais.022" (42,864 tris!)
  is the aero lip kit: front splitter, side skirts, rear diffuser fins and
  four 21k-tri mud flaps.
- Textures in the rar: one file, textures/Untitled-1S.png (1734x1323 RGBA,
  greyscale alpha overlay: RGB channels equal, max 95, mean 54, 58% opaque).
  It is not a colour/livery map and no material visibly needs it, so the car
  uses plain PBR materials (same approach as the Civic / Challenger packs).
- Decimation (Collapse) for 60 FPS on Intel UHD (~160k tris total):
    body pieces > 30k tris -> 40% (Plano 60.9k, Plano.015 60.0k,
    Plano.016 49.8k, Plano.019 34.9k), mud flaps 21.4k -> 3,000 each
    (simple curved plates), brake disc 5.1k -> 1,400/wheel, hubs
    2.9k -> 800, 716 -> 500, 636 -> 400, rims 2.6k -> 1,800 and
    2.0k -> 1,600, tyres kept at 3,584.
- Materials renamed for CarVisualFactory / clean PBR:
    Materiais.002, Material.000 -> Paint_White (garage custom paint)
    vidro.001 (windows), Material.021, Material.008 -> Glass_Window
    vidro.001 on headlight covers (Plano.003/004)  -> Lens_Clear
    vidro.002, carpaint1                           -> Lens_TailRed
    branco                                         -> Lens_Reverse
    laranja                                        -> Lens_Amber
    Material.011                                   -> Lens_BrakeRed
    prata_1, prata_1.001, Materiais.014, azul      -> Chrome_Trim
    preto, cinza.001, Materiais.005 (diffuser/floor), Materiais.016,
    Materiais.012 (axles), Material.012, None (floor), Material (lamp
    housing)                                       -> Plastic_BlackTrim
    Material.010 (grille housing + cowl), Material.009, Materiais.001
                                                    -> Plastic_Grille
    Materiais.022 (lip kit + mud flaps)            -> Plastic_Carbon
    Materiais.006, Materiais.009                   -> Wheel_Tyre
    Materiais.007, Materiais.008 (rims), Materiais.010, .011, .013, .020
                                                    -> Wheel_Rim_Alloy
    Materiais.021                                  -> Brake_Rotor
  The model is scaled to --length, grounded at Z=0 and centred on X/Y
  (Blender Z-up, front -Y -> Unity Y-up, front +Z).
"""
import argparse
import os
import shutil
import sys

import bmesh
import bpy
from mathutils import Matrix, Vector

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
OUT_DIR = os.path.join(ROOT, "Assets", "KareraSpec", "Resources", "Models")

STUDIO_OBJECTS = {"Círculo_Círculo.001", "Plano.000_Plano.003"}
# one object per corner
TYRE_OBJECTS = {
    "Círculo.005_Círculo.010", "Círculo.009_Círculo.016",
    "Círculo.010_Círculo.017", "Círculo.012_Círculo.011",
}
# axle-pair objects split at the car centreline into per-corner halves
PAIR_OBJECTS = {
    "Círculo.002_Círculo.003": ("rim", 1600),
    "Círculo.006_Círculo.012": ("rim", 1600),
    "Plano.022_Plano.027": ("rim", 1800),
    "Plano.025_Plano.030": ("rim", 1800),
    "Círculo.003_Círculo.004": ("hub", 500),
    "Círculo.007_Círculo.013": ("hub", 500),
    "Círculo.004_Círculo.009": ("hub", 400),
    "Círculo.008_Círculo.014": ("hub", 400),
    "Plano.024_Plano.029": ("hub", 800),
    "Plano.162_Plano.175": ("hub", 800),
    "Cilindro.002_Cilindro.005": ("disc", 1400),
    "Cilindro.003_Cilindro.004": ("disc", 1400),
}
# objects that stay with the body even though they sit at wheel height
STAY_BODY = {"aaaa.000_Cilindro.006", "aaaa.002_Cilindro.003"}


def parse_args():
    argv = sys.argv[sys.argv.index("--") + 1:] if "--" in sys.argv else []
    p = argparse.ArgumentParser()
    p.add_argument("--src", required=True, help="Lancer_Evolution.obj or its folder")
    p.add_argument("--id", required=True)
    p.add_argument("--length", type=float, default=4.50)
    p.add_argument("--out", default=None)
    p.add_argument("--no-decimate", action="store_true")
    return p.parse_args(argv)


def world_bounds(objs):
    bpy.context.view_layer.update()
    pts = []
    for ob in objs:
        pts += [ob.matrix_world @ v.co for v in ob.data.vertices]
    mn = Vector((min(p.x for p in pts), min(p.y for p in pts), min(p.z for p in pts)))
    mx = Vector((max(p.x for p in pts), max(p.y for p in pts), max(p.z for p in pts)))
    return mn, mx


def tri_count(ob):
    return sum(len(p.vertices) - 2 for p in ob.data.polygons)


def ob_materials(ob):
    return [s.material.name for s in ob.material_slots if s.material]


def tune_mat(mat, name, base, metallic, roughness, img=None):
    mat.name = name
    mat.use_nodes = True
    nt = mat.node_tree
    for n in list(nt.nodes):
        nt.nodes.remove(n)
    out = nt.nodes.new("ShaderNodeOutputMaterial")
    bs = nt.nodes.new("ShaderNodeBsdfPrincipled")
    nt.links.new(bs.outputs[0], out.inputs[0])
    bs.inputs["Base Color"].default_value = (base[0], base[1], base[2], 1.0)
    bs.inputs["Metallic"].default_value = metallic
    bs.inputs["Roughness"].default_value = roughness
    if img is not None:
        tex = nt.nodes.new("ShaderNodeTexImage")
        tex.image = img
        nt.links.new(tex.outputs["Color"], bs.inputs["Base Color"])
    mat.diffuse_color = (base[0], base[1], base[2], 1.0)
    mat.metallic = metallic
    mat.roughness = roughness


def decimate(ob, target_tris):
    tris = tri_count(ob)
    if tris <= target_tris:
        return tris
    ratio = max(0.002, target_tris / float(tris))
    bpy.ops.object.select_all(action="DESELECT")
    ob.select_set(True)
    bpy.context.view_layer.objects.active = ob
    mod = ob.modifiers.new("dec", "DECIMATE")
    mod.decimate_type = "COLLAPSE"
    mod.ratio = ratio
    mod.use_collapse_triangulate = True
    bpy.ops.object.modifier_apply(modifier=mod.name)
    return tri_count(ob)


def join_objects(objs, name):
    bpy.ops.object.select_all(action="DESELECT")
    for ob in objs:
        ob.select_set(True)
    bpy.context.view_layer.objects.active = objs[0]
    if len(objs) > 1:
        bpy.ops.object.join()
    joined = bpy.context.view_layer.objects.active
    joined.name = name
    joined.data.name = name
    return joined


def split_by_x(ob, cx):
    """Split an axle-pair mesh into its left (x < cx) and right (x > cx) halves."""
    other = ob.copy()
    other.data = ob.data.copy()
    bpy.context.collection.objects.link(other)
    out = []
    for target, keep_left in ((ob, True), (other, False)):
        bm = bmesh.new()
        bm.from_mesh(target.data)
        drop = [f for f in bm.faces if ((f.calc_center_median().x < cx) != keep_left)]
        bmesh.ops.delete(bm, geom=drop, context="FACES")
        loose = [v for v in bm.verts if not v.link_faces]
        if loose:
            bmesh.ops.delete(bm, geom=loose, context="VERTS")
        bm.to_mesh(target.data)
        bm.free()
        target.data.update()
        out.append(target)
    return out


def main():
    args = parse_args()
    src = os.path.abspath(args.src)
    if os.path.isdir(src):
        found = []
        for dp, _dn, fns in os.walk(src):
            for fn in fns:
                if fn.lower().endswith(".obj"):
                    found.append(os.path.join(dp, fn))
        src = max(found, key=os.path.getsize)

    bpy.ops.wm.read_factory_settings(use_empty=True)
    bpy.ops.wm.obj_import(filepath=src, forward_axis="NEGATIVE_Z", up_axis="Y",
                          use_split_objects=True, use_split_groups=False)
    print(f"IMPORTED {src}")
    meshes = [o for o in bpy.data.objects if o.type == "MESH" and len(o.data.vertices) > 0]
    raw_tris = sum(tri_count(o) for o in meshes)
    smooth = sum(1 for o in meshes for p in o.data.polygons if p.use_smooth)
    print(f"MESHES {len(meshes)} raw tris={raw_tris} smooth polys={smooth}")

    for o in meshes:
        mw = o.matrix_world.copy()
        o.data.transform(mw)
        o.matrix_world = Matrix.Identity(4)
    bpy.context.view_layer.update()
    all_mn, all_mx = world_bounds(meshes)
    print(f"DIMS (source incl. studio, baked Blender Z-up): X {all_mx.x - all_mn.x:.4f}  "
          f"Y {all_mx.y - all_mn.y:.4f}  Z {all_mx.z - all_mn.z:.4f}")

    # ---- remove the studio backdrop objects ----
    for o in list(meshes):
        if o.name in STUDIO_OBJECTS:
            print(f"STUDIO removed {o.name} tris={tri_count(o)}")
            bpy.data.objects.remove(o)
    # drop the orphaned studio mesh datablocks (they would keep the backdrop
    # material and textures alive through export)
    for me in list(bpy.data.meshes):
        if me.users == 0:
            bpy.data.meshes.remove(me)
    meshes = [o for o in bpy.data.objects if o.type == "MESH" and len(o.data.vertices) > 0]

    # ---- materials ----
    roles = [
        ("Materiais.002", "Paint_White", (1.0, 1.0, 1.0), 0.30, 0.25),
        ("Material.000", "Paint_White", (1.0, 1.0, 1.0), 0.30, 0.25),
        ("vidro.001", "Glass_Window", (0.04, 0.06, 0.09), 0.10, 0.08),
        ("Material.021", "Glass_Window", (0.04, 0.06, 0.09), 0.10, 0.08),
        ("Material.008", "Glass_Window", (0.04, 0.06, 0.09), 0.10, 0.08),
        ("vidro.002", "Lens_TailRed", (0.60, 0.03, 0.03), 0.10, 0.18),
        ("carpaint1", "Lens_TailRed", (0.45, 0.02, 0.02), 0.10, 0.22),
        ("branco", "Lens_Reverse", (0.88, 0.88, 0.86), 0.0, 0.18),
        ("laranja", "Lens_Amber", (0.85, 0.40, 0.03), 0.0, 0.20),
        ("Material.011", "Lens_BrakeRed", (0.60, 0.03, 0.03), 0.0, 0.25),
        ("prata_1", "Chrome_Trim", (0.72, 0.74, 0.77), 0.90, 0.20),
        ("prata_1.001", "Chrome_Trim", (0.72, 0.74, 0.77), 0.90, 0.20),
        ("Materiais.014", "Chrome_Trim", (0.72, 0.74, 0.77), 0.90, 0.20),
        ("azul", "Chrome_Trim", (0.72, 0.74, 0.77), 0.90, 0.20),
        ("preto", "Plastic_BlackTrim", (0.03, 0.03, 0.035), 0.0, 0.55),
        ("cinza.001", "Plastic_BlackTrim", (0.035, 0.035, 0.04), 0.0, 0.50),
        ("Materiais.005", "Plastic_BlackTrim", (0.025, 0.025, 0.03), 0.0, 0.55),
        ("Materiais.016", "Plastic_BlackTrim", (0.03, 0.03, 0.035), 0.0, 0.50),
        ("Materiais.012", "Plastic_BlackTrim", (0.02, 0.02, 0.025), 0.0, 0.50),
        ("Material.012", "Plastic_BlackTrim", (0.03, 0.03, 0.035), 0.0, 0.50),
        ("None", "Plastic_BlackTrim", (0.02, 0.02, 0.025), 0.0, 0.60),
        ("Material", "Plastic_BlackTrim", (0.025, 0.025, 0.03), 0.0, 0.50),
        ("Material.010", "Plastic_Grille", (0.012, 0.012, 0.014), 0.0, 0.50),
        ("Material.009", "Plastic_Grille", (0.012, 0.012, 0.014), 0.0, 0.45),
        ("Materiais.001", "Plastic_Grille", (0.012, 0.012, 0.014), 0.0, 0.45),
        ("Materiais.022", "Plastic_Carbon", (0.025, 0.025, 0.028), 0.2, 0.25),
        ("Materiais.006", "Wheel_Tyre", (0.035, 0.035, 0.038), 0.0, 0.75),
        ("Materiais.009", "Wheel_Tyre", (0.035, 0.035, 0.038), 0.0, 0.75),
        ("Materiais.007", "Wheel_Rim_Alloy", (0.62, 0.64, 0.67), 0.88, 0.25),
        ("Materiais.008", "Wheel_Rim_Alloy", (0.62, 0.64, 0.67), 0.88, 0.25),
        ("Materiais.010", "Wheel_Rim_Alloy", (0.55, 0.57, 0.60), 0.85, 0.30),
        ("Materiais.011", "Wheel_Rim_Alloy", (0.45, 0.47, 0.50), 0.85, 0.30),
        ("Materiais.013", "Wheel_Rim_Alloy", (0.55, 0.57, 0.60), 0.85, 0.30),
        ("Materiais.020", "Wheel_Rim_Alloy", (0.50, 0.52, 0.55), 0.85, 0.30),
        ("Materiais.021", "Brake_Rotor", (0.55, 0.56, 0.58), 0.80, 0.35),
    ]
    # Several source materials share one role (e.g. four Chrome_Trim
    # sources): the first one tuned for a role becomes the canonical material
    # for that role, later ones are re-pointed to it so the FBX has exactly
    # one material per role name.
    role_canon = {}
    for old, new, base, met, rough in roles:
        m = bpy.data.materials.get(old)
        if m is None:
            print(f"MATERIAL MISSING {old}")
            continue
        if new in role_canon:
            canon = role_canon[new]
            for o in bpy.data.objects:
                if o.type != "MESH":
                    continue
                for s in o.material_slots:
                    if s.material == m:
                        s.material = canon
            print(f"MAT {old} -> {new} (shared)")
        else:
            tune_mat(m, new, base, met, rough)
            role_canon[new] = m
            print(f"MAT {old} -> {new}")

    # Headlight covers use vidro.001 too: reassign those two objects to Lens_Clear.
    clear = bpy.data.materials.new("Lens_Clear")
    tune_mat(clear, "Lens_Clear", (0.82, 0.86, 0.90), 0.0, 0.06)
    for oname in ("Plano.003_Plano.004", "Plano.004_Plano.023"):
        ob = bpy.data.objects.get(oname)
        if ob is None:
            print(f"HEADLIGHT OBJECT MISSING {oname}")
            continue
        for s in ob.material_slots:
            if s.material is not None and s.material.name == "Glass_Window":
                s.material = clear
                print(f"HEADLIGHT cover {oname} -> Lens_Clear")

    # ---- wheels ----
    meshes = [o for o in bpy.data.objects if o.type == "MESH" and len(o.data.vertices) > 0]
    amn, amx = world_bounds(meshes)
    cx = (amn.x + amx.x) * 0.5
    cy = (amn.y + amx.y) * 0.5
    print(f"BODY CENTRE x={cx:.4f} y={cy:.4f}")

    corners = {"FL": [], "FR": [], "RL": [], "RR": []}

    def corner_key(c):
        return ("F" if c.y < cy else "R") + ("L" if c.x > cx else "R")

    wheel_objs = []
    for o in list(meshes):
        if o.name in TYRE_OBJECTS:
            bmn, bmx = world_bounds([o])
            key = corner_key((bmn + bmx) * 0.5)
            corners[key].append(o)
            wheel_objs.append(o)
            print(f"  tyre {o.name} -> {key} tris={tri_count(o)}")
        elif o.name in PAIR_OBJECTS:
            kind, target = PAIR_OBJECTS[o.name]
            bmn, bmx = world_bounds([o])
            axle = "F" if (bmn.y + bmx.y) * 0.5 < cy else "R"
            halves = split_by_x(o, cx)
            for h in halves:
                hmn, hmx = world_bounds([h])
                hc = (hmn + hmx) * 0.5
                key = axle + ("L" if hc.x > cx else "R")
                if not args.no_decimate:
                    before = tri_count(h)
                    decimate(h, target)
                    print(f"  {kind} {o.name} -> {key} ({hc.x:.2f},{hc.y:.2f}) tris {before} -> {tri_count(h)}")
                corners[key].append(h)
                wheel_objs.append(h)
            # remove the original name from one half so it does not clash
            halves[0].name = "wpart"
        elif o.name in STAY_BODY:
            continue
    missing = [k for k, v in corners.items() if not v]
    if missing:
        raise SystemExit(f"corners without parts: {missing}")

    wheels = []
    for key in ("FL", "FR", "RL", "RR"):
        parts = corners[key]
        wmn, wmx = world_bounds(parts)
        wc = (wmn + wmx) * 0.5
        w = join_objects(parts, f"Wheel_{key}")
        w.data.transform(Matrix.Translation(-wc))
        w.matrix_world = Matrix.Translation(wc)
        wheels.append(w)
        hl = abs(wmx.x - wc.x)
        print(f"  Wheel_{key}: tris={tri_count(w)} centre=({wc.x:.4f},{wc.y:.4f},{wc.z:.4f}) "
              f"halfW={hl:.4f} r={(wmx.z - wmn.z) * 0.5:.4f} outer={abs(wc.x) + hl:.4f}")

    # ---- body ----
    body_parts = [o for o in bpy.data.objects
                  if o.type == "MESH" and len(o.data.vertices) > 0 and o not in wheels]
    print(f"BODY objects={len(body_parts)}")
    if not args.no_decimate:
        for o in body_parts:
            t = tri_count(o)
            if o.name in ("Plano.023_Plano.028", "Plano.161_Plano.174"):
                decimate(o, 3000)           # mud flaps: thin plates, 21k tris each
            elif t > 30000:
                decimate(o, int(round(t * 0.40)))
    body_parts.sort(key=lambda o: -tri_count(o))
    body = join_objects(body_parts, "Body")
    print(f"BODY joined: {len(body_parts)} pieces, tris={tri_count(body)}")

    # smooth shading: keep whatever the OBJ importer set; enable if none
    any_smooth = any(p.use_smooth for o in [body] + wheels for p in o.data.polygons)
    if not any_smooth:
        for o in [body] + wheels:
            for p in o.data.polygons:
                p.use_smooth = True
        print("SHADING: enabled smooth on all polygons")
    else:
        print("SHADING: kept imported smooth flags")

    # ---- scale to real length (Blender Y), ground (min Z -> 0), centre X/Y ----
    meshes = [body] + wheels
    mn, mx = world_bounds(meshes)
    s = args.length / (mx.y - mn.y)
    for ob in meshes:
        ob.matrix_world = Matrix.Scale(s, 4) @ ob.matrix_world
    bpy.context.view_layer.update()
    mn, mx = world_bounds(meshes)
    shift = Vector((-(mn.x + mx.x) * 0.5, -(mn.y + mx.y) * 0.5, -mn.z))
    for ob in meshes:
        ob.matrix_world = Matrix.Translation(shift) @ ob.matrix_world
    bpy.context.view_layer.update()
    for ob in meshes:
        bpy.ops.object.select_all(action="DESELECT")
        ob.select_set(True)
        bpy.context.view_layer.objects.active = ob
        bpy.ops.object.transform_apply(location=False, rotation=True, scale=True)

    print(f"SCALED x{s:.4f} to length {args.length} m")
    mn, mx = world_bounds(meshes)
    print(f"FINAL DIMS (m): X {mx.x - mn.x:.2f}  Y {mx.y - mn.y:.2f}  Z {mx.z - mn.z:.2f}")
    total = 0
    for ob in meshes:
        omn, omx = world_bounds([ob])
        org = ob.matrix_world.translation
        tr = tri_count(ob)
        total += tr
        print(f"  NODE {ob.name}: tris={tr} min=({omn.x:.2f},{omn.y:.2f},{omn.z:.2f}) "
              f"max=({omx.x:.2f},{omx.y:.2f},{omx.z:.2f}) origin=({org.x:.2f},{org.y:.2f},{org.z:.2f})")
    print(f"TOTAL TRIS {total}")
    print("WHEEL PROFILE INPUTS (factory scales by 0.85):")
    for ob in sorted(wheels, key=lambda o: o.name):
        omn, omx = world_bounds([ob])
        c = (omn + omx) * 0.5
        print(f"  {ob.name}: centreX={c.x:.3f} halfW={(omx.x - omn.x) * 0.5:.3f} "
              f"radius={(omx.z - omn.z) * 0.5:.3f} outer={abs(c.x) + (omx.x - omn.x) * 0.5:.3f} y={c.z:.3f}")
    wmn, wmx = world_bounds(wheels)
    band = 0.0
    ctrx = (mn.x + mx.x) * 0.5
    for v in body.data.vertices:
        p = body.matrix_world @ v.co
        if wmn.z <= p.z <= wmx.z:
            band = max(band, abs(p.x - ctrx))
    print(f"BODY MAX |x| IN WHEEL BAND (from centre): {band:.3f}")
    for m in list(bpy.data.materials):
        if m.users == 0:
            bpy.data.materials.remove(m)
    for img in list(bpy.data.images):
        if img.users == 0:
            bpy.data.images.remove(img)
    print("MATERIALS:", sorted(m.name for m in bpy.data.materials if m.users > 0))
    print("IMAGES:", sorted(i.name for i in bpy.data.images if i.source == "FILE"))

    dst = os.path.abspath(args.out if args.out else os.path.join(OUT_DIR, f"{args.id}.fbx"))
    bpy.ops.export_scene.fbx(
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
        bake_space_transform=True,
    )
    print(f"EXPORTED {dst} ({os.path.getsize(dst)} bytes)")


main()
