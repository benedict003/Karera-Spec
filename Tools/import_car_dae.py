"""Convert a BeamNG-style car pack (DAE + DDS textures) into a Unity-ready FBX.

Run (Blender 5.x, no Collada add-on needed - the DAE is parsed here):
  blender --background --factory-startup --python Tools/import_car_dae.py -- \
      --src "Models/sources/nissan-skyline-gtr-r35.zip" --id gtr35 --preset gtr35 --length 4.71

Packs like this ship one huge Collada file that holds EVERY variant part of the
car (stock, 2012, 2017, Nismo, race, drag, ...), all meshes already in car
space (metres, Z up, front -Y, left +X) except wheels/tyres which sit at the
origin. Blender 5.x has no Collada importer, so this script reads the DAE
directly:
- Extracts --src (nested zips, and .rar members via 7z) and finds the largest
  .dae plus its texture folder.
- Keeps only the node names in --parts (one coherent stock part set; a preset
  supplies the list for the GT-R R35) and joins them into Body.
- Builds Wheel_FL/FR/RL/RR from --wheel-front/--wheel-rear (rim) and
  --tire-front/--tire-rear (tyre) meshes placed at the axle centres
  (--axle-y, --track, --axle-z); right side wheels are mirrored copies.
- Maps DAE materials to textures with MATERIAL_TEXTURES (source DDS -> PNG in
  <id>.fbm/), renames paint -> Paint_White, window glass -> Glass_Window,
  rim -> Wheel_Rim_Alloy and tyre -> Tyre_Tread for CarVisualFactory.
- Rescales to --length (default: keep car size), grounds the tyres and centres.
- Exports FBX with relative textures in <id>.fbm/ (same layout as the other
  model cars).
"""
import argparse
import os
import re
import shutil
import subprocess
import sys
import tempfile
import zipfile

import math

import bpy
import bmesh
import numpy as np
from mathutils import Matrix, Vector


class BrokenGeom(Exception):
    pass


def decode_dds(path):
    """Decode a DXT1/DXT5 .dds to an RGBA float32 array (h,w,4), bottom-up."""
    data = open(path, "rb").read()
    if data[:4] != b"DDS ":
        raise ValueError("not a DDS file")
    height = int.from_bytes(data[12:16], "little")
    width = int.from_bytes(data[16:20], "little")
    fourcc = data[84:88].decode("ascii", "replace")
    if fourcc not in ("DXT1", "DXT5"):
        raise ValueError(f"unsupported DDS format {fourcc}")
    bw, bh = max(1, (width + 3) // 4), max(1, (height + 3) // 4)
    stride = 8 if fourcc == "DXT1" else 16
    p = np.frombuffer(data, dtype=np.uint8, offset=128)
    blk = p[: bw * bh * stride].reshape(bh, bw, stride)
    if fourcc == "DXT5":
        a0 = blk[:, :, 0].astype(np.int32)
        a1 = blk[:, :, 1].astype(np.int32)
        abits = np.zeros((bh, bw), dtype=np.uint64)
        for i in range(6):
            abits |= blk[:, :, 2 + i].astype(np.uint64) << np.uint64(8 * i)
        pal = np.zeros((bh, bw, 8), dtype=np.float32)
        pal[:, :, 0] = a0 / 255.0
        pal[:, :, 1] = a1 / 255.0
        gt = a0 > a1
        for j in range(6):
            v_gt = ((6 - j) * a0 + (1 + j) * a1) / 7.0
            v_le = ((5 - j) * a0 + j * a1) / 5.0
            pal[:, :, 2 + j] = np.where(gt, v_gt, v_le) / 255.0
        aidx = np.zeros((bh, bw, 4, 4), dtype=np.int32)
        for y in range(4):
            for x in range(4):
                aidx[:, :, y, x] = ((abits >> np.uint64(3 * (4 * y + x))) & np.uint64(7)).astype(np.int32)
        palf = np.broadcast_to(pal[:, :, None, None, :], (bh, bw, 4, 4, 8))
        alpha_blk = np.take_along_axis(palf, aidx[:, :, :, :, None], axis=4)[:, :, :, :, 0]
        cblk = blk[:, :, 8:16]
    else:
        alpha_blk = None
        cblk = blk[:, :, 0:8]
    c0 = cblk[:, :, 0].astype(np.int32) | (cblk[:, :, 1].astype(np.int32) << 8)
    c1 = cblk[:, :, 2].astype(np.int32) | (cblk[:, :, 3].astype(np.int32) << 8)

    def rgb565(c):
        r = (c >> 11) & 0x1F
        g = (c >> 5) & 0x3F
        b = c & 0x1F
        r = (r << 3) | (r >> 2)
        g = (g << 2) | (g >> 4)
        b = (b << 3) | (b >> 2)
        return np.stack([r, g, b], axis=-1).astype(np.float32) / 255.0

    e0, e1 = rgb565(c0), rgb565(c1)
    cpal = np.zeros((bh, bw, 4, 3), dtype=np.float32)
    cpal[:, :, 0] = e0
    cpal[:, :, 1] = e1
    gt = c0 > c1
    g3 = gt[:, :, None]
    cpal[:, :, 2] = np.where(g3, (2 * e0 + e1) / 3.0, (e0 + e1) / 2.0)
    cpal[:, :, 3] = np.where(g3, (e0 + 2 * e1) / 3.0, 0.0)
    cbits = (cblk[:, :, 4].astype(np.uint32) | (cblk[:, :, 5].astype(np.uint32) << 8) |
             (cblk[:, :, 6].astype(np.uint32) << 16) | (cblk[:, :, 7].astype(np.uint32) << 24))
    cidx = np.zeros((bh, bw, 4, 4), dtype=np.int32)
    for y in range(4):
        for x in range(4):
            cidx[:, :, y, x] = ((cbits >> np.uint32(2 * (4 * y + x))) & np.uint32(3)).astype(np.int32)
    cpf = np.broadcast_to(cpal[:, :, None, :, :], (bh, bw, 4, 4, 3))
    cidxf = np.broadcast_to(cidx[:, :, :, :, None], (bh, bw, 4, 4, 3))
    rgb_blk = np.take_along_axis(cpf, cidxf, axis=3)
    rgb = rgb_blk.transpose(0, 2, 1, 3, 4).reshape(bh * 4, bw * 4, 3)
    if alpha_blk is not None:
        alpha = alpha_blk.transpose(0, 2, 1, 3).reshape(bh * 4, bw * 4)
    elif fourcc == "DXT1":
        a_blk = np.where((~gt)[:, :, None, None] & (cidx == 3), 0.0, 1.0).astype(np.float32)
        alpha = a_blk.transpose(0, 2, 1, 3).reshape(bh * 4, bw * 4)
    else:
        alpha = np.ones((bh * 4, bw * 4), dtype=np.float32)
    out = np.ones((bh * 4, bw * 4, 4), dtype=np.float32)
    out[:, :, :3] = rgb
    out[:, :, 3] = alpha
    out = out[:height, :width]
    return out[::-1].copy()


def save_png(rgba, name, dst):
    h, w = rgba.shape[:2]
    img = bpy.data.images.new(name, w, h, alpha=True)
    img.pixels.foreach_set(rgba.astype(np.float32).ravel())
    img.filepath_raw = dst
    img.file_format = "PNG"
    img.save()
    img.source = "FILE"
    img.filepath = dst
    img.reload()
    return img

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
OUT_DIR = os.path.join(ROOT, "Assets", "KareraSpec", "Resources", "Models")

# DAE material base name (symbol minus "-material") -> base colour DDS in the
# pack folder. Anything not listed falls back to <base>_d.dds when present.
MATERIAL_TEXTURES = {
    "r35_plastic": "r35_plastic_d.dds",
    "r35_plastic_grey": "r35_plastic_grey_d.dds",
    "r35_misc": "r35_misc_d.dds",
    "r35_chassis": "r35_chassis_d.dds",
    "r35_leather": "r35_leather_d.dds",
    "r35_leather_perf": "r35_leather_perf_d.dds",
    "r35_leather_stitching": "r35_leather_stitching_d.dds",
    "r35_carpet": "r35_carpet_d.dds",
    "r35_cloth": "r35_cloth_d.dds",
    "r35_cf": "r35_cf_d.dds",
    "r35_interior": "r35_cockpit_d.dds",
    "gtr_interior": "r35_cockpit_d.dds",
    "r35_steeringwheel": "r35_steeringwheel_d.dds",
    "r35_gauges": "r35_gauges_d_2017.dds",
    "r35_badges": "r35_badges_d.dds",
    "r35_symbols_2017": "r35_symbols_2017_d.dds",
    "r35_lights_2017": "r35_lights_2017_d.dds",
    "r35_headlight_2017": "r35_lights_2017_d.dds",
    "r35_taillight_2017": "r35_lights_2017_d.dds",
    "r35_lights": "r35_lights_d.dds",
    "r35_headlight": "r35_lights_d.dds",
    "r35_runninglight": "r35_lights_d.dds",
    "r35_signal_L": "r35_lights_d.dds",
    "r35_signal_R": "r35_lights_d.dds",
    "r35_highbeam": "r35_lights_d.dds",
    "r35_disc": "r35_disc_d.dds",
    "r35_wheel_01a": "r35_wheel_01a_d.dds",
    "r35_display": "r35_display_d.dds",
    "r35_screen": "r35_display_d.dds",
    "grille": "r35_mesh_d.dds",
    "r35_mesh": "r35_mesh_d.dds",
    "r35_engine": "r35_misc_d.dds",
}

# Flat colour fallback (RGB, metallic, roughness) for untextured materials.
MATERIAL_COLOURS = {
    "r35_tire_01p": ((0.025, 0.025, 0.025), 0.0, 0.85),
    "mirror": ((0.72, 0.76, 0.80), 1.0, 0.05),
    "grille": ((0.03, 0.03, 0.03), 0.0, 0.6),
    "r35_mesh": ((0.03, 0.03, 0.03), 0.0, 0.6),
    "r35_reverselight_2017": ((0.85, 0.85, 0.85), 0.0, 0.2),
    "r35_signal_L_2017": ((0.85, 0.70, 0.40), 0.0, 0.2),
    "r35_signal_R_2017": ((0.85, 0.70, 0.40), 0.0, 0.2),
    "r35_signal_L": ((0.85, 0.70, 0.40), 0.0, 0.2),
    "r35_signal_R": ((0.85, 0.70, 0.40), 0.0, 0.2),
    "r35_foglight": ((0.80, 0.80, 0.78), 0.0, 0.2),
    "r35_odometer": ((0.02, 0.02, 0.02), 0.0, 0.4),
    "r35_gauges_screen": ((0.02, 0.02, 0.03), 0.0, 0.3),
    "r35_speedunit": ((0.7, 0.7, 0.7), 0.0, 0.4),
    "r35_display_segment_bottom": ((0.03, 0.03, 0.03), 0.0, 0.4),
    "r35_display_segment_upperright": ((0.03, 0.03, 0.03), 0.0, 0.4),
    "r35_display_segment_center": ((0.03, 0.03, 0.03), 0.0, 0.4),
    "r35_display_segment_lowerleft": ((0.03, 0.03, 0.03), 0.0, 0.4),
    "r35_display_segment_lowerright": ((0.03, 0.03, 0.03), 0.0, 0.4),
    "r35_display_segment_top": ((0.03, 0.03, 0.03), 0.0, 0.4),
    "r35_display_segment_upperleft": ((0.03, 0.03, 0.03), 0.0, 0.4),
}

# One coherent stock "2017 facelift" GT-R: exterior shell, 2017 bumpers/lights,
# wings/glass/interior, stock brakes behind the wheels. No engine bay/underbody
# (hidden by the closed hood, ~60k tris saved) and only one variant per slot.
GTR35_PRESET = {
    "parts": [
        "r35_body", "r35_fender_L", "r35_fender_R", "r35_door_L", "r35_door_R",
        "r35_roof", "r35_tubs", "r35_sideskirts", "r35_mirror_L", "r35_mirror_R",
        "r35_intmirror", "r35_hood", "r35_trunk", "r35_bumper_F_2017",
        "r35_bumper_R_2017", "r35_headlight_L_2017", "r35_headlight_R_2017",
        "r35_taillight_L_2017", "r35_taillight_R_2017", "r35_exhaust_2017",
        "r35_logo_R", "r35_lettering_gtr", "r35_chmsl",
        "r35_windshield", "r35_windshield_int", "r35_backlight", "r35_backlight_int",
        "r35_sideglass_L", "r35_sideglass_R", "r35_sideglass_L_int", "r35_sideglass_R_int",
        "r35_doorglass_L", "r35_doorglass_R", "r35_doorglass_L_int", "r35_doorglass_R_int",
        "r35_dash_2017", "r35_gauges", "r35_gaugeglass", "r35_gauges_screen",
        "r35_odometer", "r35_speedunit", "r35_decals_gauges", "r35_steer_2017",
        "r35_seat_FL_2017", "r35_seat_FR_2017", "r35_seats_R_2017",
        "r35_doorpanel_L", "r35_doorpanel_R", "r35_gaspedal", "r35_brakepedal",
        "r35_needle_fuel", "r35_needle_temp", "r35_needle_tacho", "r35_needle_speedo",
        "r35_brakedisc_FL_HC", "r35_brakedisc_FR_HC", "r35_brakedisc_RL_HC",
        "r35_brakedisc_RR_HC", "r35_caliper_F_HC", "r35_caliper_R_HC",
    ],
    "wheel_front": "r35_wheel_01a_20x9",
    "wheel_rear": "r35_wheel_01a_20x11",
    "tire_front": "r35_tire_01b_20x9_26",
    "tire_rear": "r35_tire_01b_20x11_26",
    "axle_front": -1.39,
    "axle_rear": 1.39,
    "track_front": 0.80,
    "track_rear": 0.80,
    "axle_z": 0.36,
    "rim_mat": "r35_wheel_01a-material",
    "paint_mat": "r35_paint-material",
}
PRESETS = {"gtr35": GTR35_PRESET}


def parse_args():
    argv = sys.argv[sys.argv.index("--") + 1:] if "--" in sys.argv else []
    p = argparse.ArgumentParser()
    p.add_argument("--src", required=True)
    p.add_argument("--id", required=True)
    p.add_argument("--preset", default="", help="preset name that fills the defaults below")
    p.add_argument("--length", type=float, default=None)
    p.add_argument("--dae", default="", help="DAE file name to use (default: largest .dae)")
    p.add_argument("--parts", default=None, help="comma-separated node names joined into Body")
    p.add_argument("--wheel-front", default=None)
    p.add_argument("--wheel-rear", default=None)
    p.add_argument("--tire-front", default=None)
    p.add_argument("--tire-rear", default=None)
    p.add_argument("--axle-front", type=float, default=None)
    p.add_argument("--axle-rear", type=float, default=None)
    p.add_argument("--track-front", type=float, default=None)
    p.add_argument("--track-rear", type=float, default=None)
    p.add_argument("--axle-z", type=float, default=None)
    p.add_argument("--paint-mat", default=None)
    p.add_argument("--rim-mat", default=None)
    p.add_argument("--out", default=None)
    a = p.parse_args(argv)
    preset = PRESETS.get(a.preset, {})
    for key, val in preset.items():
        attr = key
        if getattr(a, attr) is None:
            setattr(a, attr, val)
    if a.parts is None:
        raise SystemExit("--parts is required (or pass a --preset)")
    if isinstance(a.parts, str):
        a.parts = [s.strip() for s in a.parts.split(",") if s.strip()]
    return a


def find_7z():
    for cand in (shutil.which("7z"), r"C:\Program Files\7-Zip\7z.exe",
                 r"C:\Program Files (x86)\7-Zip\7z.exe"):
        if cand and os.path.isfile(cand):
            return cand
    raise SystemExit("7z.exe not found (needed for .rar members)")


def stage_src(src):
    src = os.path.abspath(src)
    if os.path.isdir(src):
        return src, None
    tmp = tempfile.mkdtemp(prefix="carpackdae_")
    with zipfile.ZipFile(src) as z:
        z.extractall(tmp)
    # Nested zips one level down (packs wrap source/<name>.zip + textures/).
    for dirpath, _dirnames, filenames in os.walk(tmp):
        for fn in filenames:
            if fn.lower().endswith(".zip"):
                inner = os.path.join(dirpath, fn)
                try:
                    with zipfile.ZipFile(inner) as z:
                        z.extractall(os.path.join(dirpath, "_inner_" + os.path.splitext(fn)[0]))
                except zipfile.BadZipFile:
                    pass
    # RAR members (BeamNG packs: source/gtr.rar with the DAE, textures beside it).
    seven = None
    for dirpath, _dirnames, filenames in os.walk(tmp):
        for fn in filenames:
            if fn.lower().endswith(".rar"):
                seven = seven or find_7z()
                out = os.path.join(dirpath, "_rar_" + os.path.splitext(fn)[0])
                subprocess.run([seven, "x", "-y", "-o" + out, os.path.join(dirpath, fn)],
                               check=True, stdout=subprocess.DEVNULL)
    return tmp, tmp


def pick_dae(folder, name):
    found = []
    for dirpath, _dirnames, filenames in os.walk(folder):
        for fn in filenames:
            if fn.lower().endswith(".dae"):
                found.append(os.path.join(dirpath, fn))
    if not found:
        raise SystemExit(f"no .dae found under {folder}")
    if name:
        named = [f for f in found if os.path.basename(f).lower() == name.lower()]
        if not named:
            raise SystemExit(f".dae {name} not found under {folder}")
        return named[0]
    return max(found, key=os.path.getsize)


class Dae:
    def __init__(self, path):
        self.text = open(path, "r", encoding="utf-8", errors="ignore").read()
        vs = self.text[self.text.find("<library_visual_scenes>"):self.text.find("</library_visual_scenes>")]
        self.nodes = {}
        for m in re.finditer(r'<node id="([^"]+)"[^>]*>(.*?)</node>', vs, re.S):
            body = m.group(2)
            ig = re.search(r'<instance_geometry url="#([^"]+)"', body)
            if not ig:
                continue
            mm = re.search(r'<matrix sid="transform">([^<]*)</matrix>', body)
            mat = None
            if mm:
                v = [float(x) for x in mm.group(1).split()]
                if v != [1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1]:
                    # Collada and mathutils both store translation in row 3.
                    mat = Matrix([v[0:4], v[4:8], v[8:12], v[12:16]])
            self.nodes[m.group(1)] = (ig.group(1), mat)
        self._geom = {}
        self._src = {}

    def geometry(self, gid):
        if gid in self._geom:
            return self._geom[gid]
        m = re.search(r'<geometry id="%s"[^>]*>\s*<mesh>(.*?)</mesh>\s*</geometry>' % re.escape(gid), self.text, re.S)
        if not m:
            raise SystemExit(f"geometry {gid} not found")
        body = m.group(1)
        if "<polylist" in body:
            print(f"WARNING: geometry {gid} has <polylist>; only <triangles> are read")
        verts = {}
        for vm in re.finditer(r'<vertices id="([^"]+)"[^>]*>(.*?)</vertices>', body, re.S):
            pm = re.search(r'semantic="POSITION" source="#([^"]+)"', vm.group(2))
            if pm:
                verts[vm.group(1)] = pm.group(1)
        pos = None
        blocks = []
        for tm in re.finditer(r'<triangles\b([^>]*)>(.*?)</triangles>', body, re.S):
            attrs, inner = tm.group(1), tm.group(2)
            mat = re.search(r'material="([^"]*)"', attrs)
            mat = mat.group(1) if mat else ""
            offs, srcs, all_offs = {}, {}, []
            for inp in re.findall(r'<input\b[^>]*/>', inner):
                sem = re.search(r'semantic="([^"]*)"', inp).group(1)
                off = int(re.search(r'offset="(\d+)"', inp).group(1))
                src = re.search(r'source="#([^"]*)"', inp).group(1)
                all_offs.append(off)
                sm = re.search(r'\bset="(\d+)"', inp)
                s = int(sm.group(1)) if sm else 0
                if sem == "VERTEX":
                    key = "V"
                elif sem == "NORMAL":
                    key = "N"
                elif sem == "TEXCOORD" and s == 0:
                    key = "T"
                else:
                    continue
                offs[key], srcs[key] = off, src
            pm = re.search(r'<p>([^<]*)</p>', inner)
            if not pm or "V" not in offs:
                continue
            v_src = verts.get(srcs["V"], srcs["V"])
            if pos is None:
                pos = self.source(v_src, 3)
            idx = np.fromstring(pm.group(1), sep=" ", dtype=np.int64)
            # Stride covers every interleaved input (COLOR shares an offset).
            stride = max(all_offs) + 1
            ntri = len(idx) // (3 * stride)
            idx = idx[:ntri * 3 * stride].reshape(ntri, 3, stride)
            vv = idx[:, :, offs["V"]].reshape(-1)
            if len(vv) and int(vv.max()) >= len(pos):
                print(f"WARNING: geometry {gid} ({mat}) index {int(vv.max())} >= {len(pos)} verts; block skipped")
                blocks.append({"mat": mat, "bad": True, "ntri": ntri})
                continue
            nrm = None
            if "N" in offs:
                nsrc = self.source(srcs["N"], 3)
                ni = idx[:, :, offs["N"]].reshape(-1)
                if len(ni) == 0 or int(ni.max()) < len(nsrc):
                    nrm = nsrc[ni]
            uv = None
            if "T" in offs:
                tsrc = self.source(srcs["T"], 2)
                ti = idx[:, :, offs["T"]].reshape(-1)
                if len(ti) == 0 or int(ti.max()) < len(tsrc):
                    uv = tsrc[ti]
            blocks.append({"mat": mat, "v": vv, "n": nrm, "t": uv, "ntri": ntri})
        self._geom[gid] = (pos, blocks)
        return self._geom[gid]

    def source(self, sid, stride):
        key = (sid, stride)
        if key in self._src:
            return self._src[key]
        m = re.search(r'<source id="%s"[^>]*>\s*<float_array id="[^"]*"[^>]*>([^<]*)<' % re.escape(sid), self.text)
        if not m:
            raise SystemExit(f"source {sid} not found")
        arr = np.fromstring(m.group(1), sep=" ", dtype=np.float64)
        n = len(arr) // stride
        arr = arr[:n * stride].reshape(n, stride)
        self._src[key] = arr
        return arr


class Builder:
    def __init__(self, pack_dir, fbm_dir):
        self.pack_dir = pack_dir
        self.files = {}
        for dirpath, _dirnames, filenames in os.walk(pack_dir):
            for fn in filenames:
                self.files.setdefault(fn.lower(), os.path.join(dirpath, fn))
        self.fbm_dir = fbm_dir
        os.makedirs(fbm_dir, exist_ok=True)
        self.mats = {}
        self.texs = {}
        self.mat_for_sym = {}

    def texture(self, dds_name):
        key = dds_name.lower()
        if key in self.texs:
            return self.texs[key]
        src = self.files.get(key)
        if not src:
            return None
        base = "".join(ch if (ch.isalnum() or ch in "._-") else "_" for ch in os.path.splitext(os.path.basename(key))[0])
        dst = os.path.join(self.fbm_dir, base + ".png")
        try:
            if key.endswith(".dds"):
                img = save_png(decode_dds(src), base, dst)
            else:
                img = bpy.data.images.load(src)
                img.filepath_raw = dst
                img.file_format = "PNG"
                img.save()
                img.filepath = dst
                img.name = base
                img.reload()
        except Exception as e:  # noqa: BLE001 - keep going without that texture
            print(f"TEXTURE: failed to convert {dds_name}: {e}")
            self.texs[key] = None
            return None
        self.texs[key] = img
        print(f"TEXTURE: {dds_name} -> {os.path.basename(dst)} ({img.size[0]}x{img.size[1]})")
        return img

    def material(self, sym, paint_mat, rim_mat):
        if sym in self.mat_for_sym:
            return self.mat_for_sym[sym]
        base = sym[:-len("-material")] if sym.endswith("-material") else sym
        lb = base.lower()
        override = None
        img = None
        metallic, rough = 0.0, 0.6
        col = (0.35, 0.35, 0.36)
        if paint_mat and sym == paint_mat:
            override, col, metallic, rough = "Paint_White", (1, 1, 1), 0.2, 0.3
        elif lb in ("r35_glass", "r35_glass_int", "r35_gaugeglass"):
            override, col, metallic, rough = "Glass_Window", (0.04, 0.06, 0.09), 0.0, 0.08
        elif rim_mat and sym == rim_mat:
            override, col, metallic, rough = "Wheel_Rim_Alloy", (0.55, 0.56, 0.58), 0.85, 0.35
            img = self.texture("r35_wheel_01a_d.dds")
        elif "tire" in lb or "tyre" in lb:
            override, col, metallic, rough = "Tyre_Tread", (0.025, 0.025, 0.025), 0.0, 0.85
        else:
            t = MATERIAL_TEXTURES.get(base) or (base + "_d.dds" if (base + "_d.dds").lower() in self.files else None)
            if t:
                img = self.texture(t)
            if base in MATERIAL_COLOURS:
                col, metallic, rough = MATERIAL_COLOURS[base]
            elif "light" in lb:
                col, rough = (0.75, 0.75, 0.75), 0.2
        name = override or "".join(ch if (ch.isalnum() or ch in "_-") else "_" for ch in base)
        mat = bpy.data.materials.get(name)
        if mat is None:
            mat = bpy.data.materials.new(name)
            mat.use_nodes = True
            bs = mat.node_tree.nodes.get("Principled BSDF")
            bs.inputs["Base Color"].default_value = (col[0], col[1], col[2], 1.0)
            bs.inputs["Metallic"].default_value = metallic
            bs.inputs["Roughness"].default_value = rough
            if name == "Glass_Window":
                bs.inputs["Alpha"].default_value = 0.45
            if img is not None:
                tex = mat.node_tree.nodes.new("ShaderNodeTexImage")
                tex.image = img
                tex.location = (-350, 200)
                mat.node_tree.links.new(tex.outputs["Color"], bs.inputs["Base Color"])
            mat.diffuse_color = (col[0], col[1], col[2], 1.0)
            mat.metallic = metallic
            mat.roughness = rough
        self.mats[name] = mat
        self.mat_for_sym[sym] = mat
        return mat

    def build_mesh(self, name, parts, paint_mat, rim_mat, mirror=False, matrix=None):
        """parts: list of (geometry id, mirror). Returns a mesh object."""
        verts_all, faces_all, uv_all, nrm_all, mat_all = [], [], [], [], []
        mats = []
        voff = 0
        for gid in parts:
            pos, blocks = parts_dae.geometry(gid)
            for b in blocks:
                if b.get("bad"):
                    continue
                mat = self.material(b["mat"], paint_mat, rim_mat)
                if mat not in mats:
                    mats.append(mat)
                mi = mats.index(mat)
                ntri = b["ntri"]
                if ntri == 0:
                    continue
                fv = b["v"].reshape(ntri, 3)
                fn = b["n"].reshape(ntri, 3, 3) if b["n"] is not None else None
                ft = b["t"].reshape(ntri, 3, 2) if b["t"] is not None else None
                p = pos.reshape(-1, 3)
                # Split to per-loop arrays (Collada shares vertices between faces).
                tri_pos = p[fv]  # (ntri,3,3)
                if mirror:
                    tri_pos = tri_pos * np.array([-1.0, 1.0, 1.0])
                    fv = fv[:, ::-1]
                    if fn is not None:
                        fn = fn[:, ::-1] * np.array([-1.0, 1.0, 1.0])
                    if ft is not None:
                        ft = ft[:, ::-1]
                if fn is None:
                    fn = np.zeros((ntri, 3, 3))
                    fn[:, :, :] = (0, 0, 1)
                if ft is None:
                    ft = np.zeros((ntri, 3, 2))
                # Each triangle gets its own 3 vertices (simple, no sharing issues).
                base = voff + np.arange(ntri * 3).reshape(ntri, 3)
                verts_all.append(tri_pos.reshape(-1, 3))
                faces_all.append(base)
                nrm_all.append(fn.reshape(-1, 3))
                uv_all.append(ft.reshape(-1, 2))
                mat_all.append(np.full(ntri, mi, dtype=np.int32))
                voff += ntri * 3
        if not verts_all:
            raise BrokenGeom(gid)
        v = np.concatenate(verts_all)
        f = np.concatenate(faces_all)
        n = np.concatenate(nrm_all)
        uv = np.concatenate(uv_all)
        mi = np.concatenate(mat_all)
        me = bpy.data.meshes.new(name)
        me.from_pydata(v.tolist(), [], f.tolist())
        for m in mats:
            me.materials.append(m)
        me.polygons.foreach_set("material_index", mi.tolist())
        me.polygons.foreach_set("use_smooth", [True] * len(me.polygons))
        uvl = me.uv_layers.new(name="UVMap")
        uvl.data.foreach_set("uv", uv.astype(np.float32).ravel().tolist())
        me.update()
        try:
            me.normals_split_custom_set(n.tolist())
        except Exception as e:  # noqa: BLE001 - keep going with auto normals
            print(f"NORMALS: custom normals failed for {name}: {e}")
        ob = bpy.data.objects.new(name, me)
        bpy.context.collection.objects.link(ob)
        if matrix is not None:
            me.transform(matrix)
        print(f"  MESH {name}: tris={len(me.polygons)} verts={len(me.vertices)} mats={len(mats)}")
        return ob

    def tyre_object(self, name, pos, matrix, mirror, rim_r, paint_mat, rim_mat):
        """Simple black tyre built from the (broken) DAE tyre mesh bounds:
        radius = max distance from the X axis, width = X extent."""
        m3 = np.array(matrix.to_3x3()) if matrix is not None else np.eye(3)
        tr = np.array(matrix.translation) if matrix is not None else np.zeros(3)
        p = pos.reshape(-1, 3) @ m3.T + tr
        r = float(np.sqrt(p[:, 1] ** 2 + p[:, 2] ** 2).max())
        hw = float(p[:, 0].max() - p[:, 0].min()) * 0.5
        prof = [(-hw * 0.82, rim_r), (-hw, rim_r + 0.40 * (r - rim_r)),
                (-hw * 0.94, r - 0.08 * (r - rim_r)), (-hw * 0.70, r),
                (hw * 0.70, r), (hw * 0.94, r - 0.08 * (r - rim_r)),
                (hw, rim_r + 0.40 * (r - rim_r)), (hw * 0.82, rim_r)]
        seg = 32
        npf = len(prof)
        sx = -1.0 if mirror else 1.0
        verts = []
        for s in range(seg):
            a = 2.0 * math.pi * s / seg
            ca, sa = math.cos(a), math.sin(a)
            for (x, rr) in prof:
                verts.append((sx * x, rr * ca, rr * sa))
        faces, uvs = [], []
        for s in range(seg):
            s2 = (s + 1) % seg
            for i in range(npf - 1):
                faces.append((s * npf + i, s2 * npf + i, s2 * npf + i + 1, s * npf + i + 1))
                u0, u1 = s / seg, (s + 1) / seg
                v0, v1 = i / (npf - 1), (i + 1) / (npf - 1)
                uvs += [(u0, v0), (u1, v0), (u1, v1), (u0, v1)]
        me = bpy.data.meshes.new(name)
        me.from_pydata(verts, [], faces)
        me.materials.append(self.material("r35_tire_01p-material", paint_mat, rim_mat))
        me.polygons.foreach_set("use_smooth", [True] * len(me.polygons))
        uvl = me.uv_layers.new(name="UVMap")
        uvl.data.foreach_set("uv", np.array(uvs, dtype=np.float32).ravel().tolist())
        bm = bmesh.new()
        bm.from_mesh(me)
        bmesh.ops.recalc_face_normals(bm, faces=bm.faces)
        bm.to_mesh(me)
        bm.free()
        me.update()
        ob = bpy.data.objects.new(name, me)
        bpy.context.collection.objects.link(ob)
        print(f"  MESH {name}: procedural tyre r={r:.3f} width={2 * hw:.3f} rim_r={rim_r:.3f} tris={len(me.polygons)}")
        return ob


parts_dae = None


def world_bounds(objs):
    bpy.context.view_layer.update()
    pts = []
    for ob in objs:
        pts += [ob.matrix_world @ v.co for v in ob.data.vertices]
    mn = Vector((min(p.x for p in pts), min(p.y for p in pts), min(p.z for p in pts)))
    mx = Vector((max(p.x for p in pts), max(p.y for p in pts), max(p.z for p in pts)))
    return mn, mx


def warp(objs, m):
    for ob in objs:
        ob.matrix_world = m @ ob.matrix_world
    bpy.context.view_layer.update()


def main():
    global parts_dae
    args = parse_args()
    folder, tmp = stage_src(args.src)
    dae_path = pick_dae(folder, args.dae)
    pack_dir = os.path.dirname(dae_path)
    print(f"DAE: {dae_path} ({os.path.getsize(dae_path)} bytes)")
    parts_dae = Dae(dae_path)

    for name in ([args.wheel_front, args.wheel_rear, args.tire_front, args.tire_rear] + args.parts):
        if name not in parts_dae.nodes:
            raise SystemExit(f"node {name} not found in DAE")

    bpy.ops.object.select_all(action="SELECT")
    bpy.ops.object.delete(use_global=False)
    fbm_dir = os.path.join(OUT_DIR, f"{args.id}.fbm")
    if os.path.isdir(fbm_dir):
        shutil.rmtree(fbm_dir)
    bld = Builder(pack_dir, fbm_dir)

    # Wheels: rim + tyre geometry built once (left side), mirrored for the right.
    rim_f_gid, rim_f_m = parts_dae.nodes[args.wheel_front]
    rim_r_gid, rim_r_m = parts_dae.nodes[args.wheel_rear]
    tire_f_gid, tire_f_m = parts_dae.nodes[args.tire_front]
    tire_r_gid, tire_r_m = parts_dae.nodes[args.tire_rear]
    corners = {
        "FL": (rim_f_gid, rim_f_m, tire_f_gid, tire_f_m, args.track_front, args.axle_front, False),
        "FR": (rim_f_gid, rim_f_m, tire_f_gid, tire_f_m, -args.track_front, args.axle_front, True),
        "RL": (rim_r_gid, rim_r_m, tire_r_gid, tire_r_m, args.track_rear, args.axle_rear, False),
        "RR": (rim_r_gid, rim_r_m, tire_r_gid, tire_r_m, -args.track_rear, args.axle_rear, True),
    }
    rim_pos = parts_dae.geometry(rim_f_gid)[0].reshape(-1, 3)
    rim_r = float(np.sqrt(rim_pos[:, 1] ** 2 + rim_pos[:, 2] ** 2).max())
    print(f"RIM: radius {rim_r:.3f} m")
    wheels = []
    for key in ("FL", "FR", "RL", "RR"):
        rg, rm, tg, tm, wx, wy, mirror = corners[key]
        centre = Vector((wx, wy, args.axle_z))
        rim = bld.build_mesh(f"tmp_rim_{key}", [rg], args.paint_mat, args.rim_mat, mirror=mirror, matrix=rm)
        try:
            tire = bld.build_mesh(f"tmp_tire_{key}", [tg], args.paint_mat, args.rim_mat, mirror=mirror, matrix=tm)
        except BrokenGeom:
            print(f"TYRE: {tg} has broken indices in the DAE; building a procedural tyre")
            tire = bld.tyre_object(f"tmp_tire_{key}", parts_dae.geometry(tg)[0], tm, mirror, rim_r, args.paint_mat, args.rim_mat)
        bpy.ops.object.select_all(action="DESELECT")
        rim.select_set(True)
        tire.select_set(True)
        bpy.context.view_layer.objects.active = rim
        bpy.ops.object.join()
        ob = bpy.context.view_layer.objects.active
        ob.name = f"Wheel_{key}"
        ob.data.name = f"Wheel_{key}"
        # Rim/tyre geometry is already centred on its own origin (wheel
        # centre); put the object at the axle position.
        ob.matrix_world = Matrix.Translation(centre)
        ob["centre"] = list(centre)
        wheels.append(ob)
        print(f"  Wheel_{key}: centre=({centre.x:.3f},{centre.y:.3f},{centre.z:.3f})")

    # Body: one object per part, then join.
    body_obs = []
    for name in args.parts:
        gid, mat = parts_dae.nodes[name]
        body_obs.append(bld.build_mesh(name, [gid], args.paint_mat, args.rim_mat, matrix=mat))
    body_parts = [o for o in bpy.data.objects if o.name not in ("Body",) and not o.name.startswith("Wheel_")]
    bpy.ops.object.select_all(action="DESELECT")
    body_sorted = sorted(body_parts, key=lambda o: -len(o.data.polygons))
    for ob in body_sorted:
        ob.select_set(True)
    bpy.context.view_layer.objects.active = body_sorted[0]
    if len(body_sorted) > 1:
        bpy.ops.object.join()
    body = bpy.context.view_layer.objects.active
    body.name = "Body"
    body.data.name = "Body"
    print(f"BODY joined: {len(body_sorted)} pieces, tris={len(body.data.polygons)}")

    meshes = [body] + wheels
    mn, mx = world_bounds(meshes)
    print(f"SOURCE DIMS (m): X {mx.x - mn.x:.3f}  Y {mx.y - mn.y:.3f}  Z {mx.z - mn.z:.3f}")
    s = 1.0
    if args.length:
        s = args.length / (mx.y - mn.y)
        print(f"SCALED x{s:.4f} to length {args.length} m")
    # Warp M = translate(-centre x/y, -min z) after uniform scale about the
    # source bbox centre (front bumper x centre).
    cx, cy = (mn.x + mx.x) * 0.5, (mn.y + mx.y) * 0.5
    M = Matrix.Translation(Vector((-cx * s, -cy * s, -mn.z * s))) @ Matrix.Scale(s, 4)
    body.data.transform(M)
    body.matrix_world = Matrix.Identity(4)
    for ob in wheels:
        c = Vector(ob["centre"])
        ob.data.transform(Matrix.Scale(s, 4))
        ob.matrix_world = Matrix.Translation(M @ c)
        print(f"  {ob.name}: origin=({(M @ c).x:.3f},{(M @ c).y:.3f},{(M @ c).z:.3f})")
    bpy.context.view_layer.update()

    mn, mx = world_bounds(meshes)
    print(f"FINAL DIMS (m): X {mx.x - mn.x:.3f}  Y {mx.y - mn.y:.3f}  Z {mx.z - mn.z:.3f}")
    print("MATERIALS:", sorted(m.name for m in bpy.data.materials if m.users > 0))
    print(f"TEXTURES: {len(os.listdir(fbm_dir))} file(s) in {fbm_dir}")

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
    if tmp:
        shutil.rmtree(tmp, ignore_errors=True)


main()
