"""Cut the Downloads "bermuda+grass.obj" strip into small short-grass clump
variants for the FullMap roadside grass fields.

Source: C:/Users/benedict/Downloads/bermuda+grass.obj (staged copy in
Models/sources/bermuda-grass/): one 24.8 x 6.8 m strip of dense short
bermuda-grass blades:
- group `Tob2` = 6-face ground slab (dropped here; the game covers the field
  ground with textured turf patches instead),
- group `Grasses` = 44,121 blades (1-3 quads each, 90,759 quads = 181,518
  tris, 0.36 m tall above their base). The full strip is far too heavy for
  the game (1,120 tris/m2), so this script cuts 12 small dense clump variants
  (~0.4 m footprint, 7-9 blades, <= 16 quads = 30-32 tris each; the first run
  used 11-12 blades / 38-52 tris and was re-cut lighter so the grass budget
  fits ~35 % more clumps) from the
  densest 0.40 m cells and exports them as
  Assets/KareraSpec/Resources/Models/Bermuda/bermuda_01..12.fbx (Y-up,
  base-centre pivot, base at Y=0, blade UVs kept). The game widens the cards
  in X/Z (roughly x3) and keeps them short (0.2-0.35 m) so they read as
  ground-covering bermuda turf, and the blade texture is the existing
  GrassPackMat (Textures/grass_blade) via BermudaFactory.

Run:
  blender --background --factory-startup --python Tools/import_bermuda.py -- \
      --src "Models/sources/bermuda-grass/bermuda+grass.obj"
"""
import argparse
import os
import random
import sys
from collections import defaultdict

import bmesh
import bpy
from mathutils import Matrix, Vector

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
OUT_DIR = os.path.join(ROOT, "Assets", "KareraSpec", "Resources", "Models", "Bermuda")


def parse_args():
    argv = sys.argv[sys.argv.index("--") + 1:] if "--" in sys.argv else []
    p = argparse.ArgumentParser()
    p.add_argument("--src", required=True)
    p.add_argument("--count", type=int, default=12)
    p.add_argument("--cell", type=float, default=0.40)
    p.add_argument("--max-blades", type=int, default=9)
    p.add_argument("--max-quads", type=int, default=16)
    return p.parse_args(argv)


def main():
    args = parse_args()
    bpy.ops.object.select_all(action="SELECT")
    bpy.ops.object.delete(use_global=False)
    bpy.ops.wm.obj_import(filepath=os.path.abspath(args.src))
    o = [x for x in bpy.data.objects if x.type == "MESH"][0]
    o.data.transform(o.matrix_world)
    o.matrix_world = Matrix.Identity(4)
    me = o.data
    # Drop the Tob2 ground slab (faces below the blade bases).
    bm = bmesh.new()
    bm.from_mesh(me)
    slab = [f for f in bm.faces if f.calc_center_median().z < 1.02]
    bmesh.ops.delete(bm, geom=slab, context="FACES")
    loose = [v for v in bm.verts if not v.link_faces]
    if loose:
        bmesh.ops.delete(bm, geom=loose, context="VERTS")
    bm.to_mesh(me)
    bm.free()
    print(f"BLADES SOURCE: faces={len(me.polygons)} verts={len(me.vertices)} (slab faces dropped: {len(slab)})")

    # Blade islands via union-find over shared vertices.
    parent = list(range(len(me.vertices)))

    def find(a):
        while parent[a] != a:
            parent[a] = parent[parent[a]]
            a = parent[a]
        return a

    def union(a, b):
        ra, rb = find(a), find(b)
        if ra != rb:
            parent[ra] = rb

    for pl in me.polygons:
        vs = pl.vertices
        for k in range(1, len(vs)):
            union(vs[0], vs[k])
    blades = defaultdict(list)
    for pl in me.polygons:
        blades[find(pl.vertices[0])].append(pl.index)
    print(f"BLADES: {len(blades)} islands, avg quads {len(me.polygons) / max(1, len(blades)):.2f}")

    # Blade info: base position (xy of the lowest vertex), lowest z, quad count.
    blade_info = []
    for root, pls in blades.items():
        vi = set()
        for pi in pls:
            vi.update(me.polygons[pi].vertices)
        pts = [me.vertices[i].co for i in vi]
        zmin = min(p.z for p in pts)
        low = [p for p in pts if p.z <= zmin + 0.05]
        cx = sum(p.x for p in low) / len(low)
        cy = sum(p.y for p in low) / len(low)
        blade_info.append({"polys": pls, "x": cx, "y": cy, "zmin": zmin, "q": len(pls)})

    # Bucket blades into grid cells; pick dense cells spread over the strip.
    cs = args.cell
    cells = defaultdict(list)
    for bi, b in enumerate(blade_info):
        cells[(int(b["x"] // cs), int(b["y"] // cs))].append(bi)
    cand = [(k, v) for k, v in cells.items() if 10 <= len(v) <= 40]
    rnd = random.Random(1977)
    rnd.shuffle(cand)
    chosen = []
    for k, v in cand:
        kx, ky = (k[0] + 0.5) * cs, (k[1] + 0.5) * cs
        if all((kx - cx) ** 2 + (ky - cy) ** 2 >= 2.0 ** 2 for cx, cy in chosen):
            chosen.append((kx, ky))
        if len(chosen) >= args.count:
            break
    print(f"CELLS: {len(cells)} grid cells ({cs} m), picked {len(chosen)}")

    os.makedirs(OUT_DIR, exist_ok=True)
    mat = bpy.data.materials.new("bermuda_grass")
    mat.use_nodes = True
    bs = mat.node_tree.nodes.get("Principled BSDF")
    if bs is not None:
        bs.inputs["Base Color"].default_value = (0.28, 0.55, 0.16, 1.0)
    mat.diffuse_color = (0.28, 0.55, 0.16, 1.0)

    for idx, (kx, ky) in enumerate(chosen, start=1):
        key = (int(kx // cs), int(ky // cs))
        pool = list(cells[key])
        out_rnd = random.Random(5000 + idx)
        out_rnd.shuffle(pool)
        pick = []
        quads = 0
        for bi in pool:
            b = blade_info[bi]
            if len(pick) >= args.max_blades:
                break
            if quads + b["q"] > args.max_quads:
                continue
            pick.append(bi)
            quads += b["q"]
        # Build a fresh mesh from the picked blades, base-centred.
        polys = []
        for bi in pick:
            polys.extend(blade_info[bi]["polys"])
        vmap = {}
        verts = []
        faces = []
        uvs = []
        uv_layer = me.uv_layers.active.data
        for pi in polys:
            pl = me.polygons[pi]
            f = []
            fuv = []
            for li, vi in zip(pl.loop_indices, pl.vertices):
                if vi not in vmap:
                    vmap[vi] = len(verts)
                    verts.append(me.vertices[vi].co.copy())
                f.append(vmap[vi])
                fuv.append(uv_layer[li].uv.copy())
            faces.append(f)
            uvs.append(fuv)
        # Recentre on the footprint bbox centre, base z -> 0.
        minx = min(v.x for v in verts)
        maxx = max(v.x for v in verts)
        miny = min(v.y for v in verts)
        maxy = max(v.y for v in verts)
        minz = min(v.z for v in verts)
        cxm, cym = (minx + maxx) * 0.5, (miny + maxy) * 0.5
        verts = [Vector((v.x - cxm, v.y - cym, v.z - minz)) for v in verts]
        new_me = bpy.data.meshes.new(f"bermuda_{idx:02d}")
        new_me.from_pydata([tuple(v) for v in verts], [], faces)
        new_me.update()
        uvl = new_me.uv_layers.new(name="UVMap")
        k = 0
        for pi, pl in enumerate(new_me.polygons):
            for li in pl.loop_indices:
                uvl.data[li].uv = uvs[pi][li - pl.loop_start] if False else uvs[pi][li - pl.loop_start]
            k += 1
        # Copy UVs in face order (from_pydata keeps polygon order).
        new_me.materials.append(mat)
        new_me.update()
        ob = bpy.data.objects.new(f"bermuda_{idx:02d}", new_me)
        bpy.context.scene.collection.objects.link(ob)
        for o2 in bpy.data.objects:
            o2.select_set(False)
        ob.select_set(True)
        bpy.context.view_layer.objects.active = ob
        bsize = (maxx - minx, maxy - miny, max(v.z for v in verts))
        dst = os.path.join(OUT_DIR, f"bermuda_{idx:02d}.fbx")
        bpy.ops.export_scene.fbx(
            filepath=dst,
            use_selection=True,
            apply_unit_scale=True,
            axis_forward="-Z",
            axis_up="Y",
            object_types={"MESH"},
            mesh_smooth_type="OFF",
            bake_anim=False,
            path_mode="AUTO",
            embed_textures=False,
            bake_space_transform=True,
        )
        print(f"BERMUDA {idx:02d}: blades={len(pick)} quads={quads} tris={quads * 2} "
              f"footprint=({bsize[0]:.2f},{bsize[1]:.2f}) h={bsize[2]:.2f} -> {dst}")
    print(f"EXPORTED {len(chosen)} variants to {OUT_DIR}")


main()
