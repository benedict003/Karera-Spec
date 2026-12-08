"""
Bake the two maps that make everything read as one lump of clay.

  clay_normal.png  tangent-space normal, thumb-smudges plus fine ridge lines
  clay_rough.png   roughness, matte with a faint sheen inside the smudges

Both are seamless: every noise octave wraps on the tile, and the smudges are
placed with wrap-around distance so a repeated UV still tiles.

Run inside Blender (MCP, Scripting tab, or headless):

    blender --background --python blender/clay_maps.py -- --size 1024 --out client/public/tex

Nothing here touches the scene, so it is safe to run against a live file.
"""

import math
import os
import sys

import numpy as np

import bpy

DEFAULTS = {"size": 1024, "out": "client/public/tex", "seed": 7, "debug": "0"}


def parse_args():
    argv = sys.argv
    argv = argv[argv.index("--") + 1:] if "--" in argv else []
    opts = dict(DEFAULTS)
    for i, token in enumerate(argv):
        if token.startswith("--") and i + 1 < len(argv):
            opts[token[2:]] = argv[i + 1]
    return int(opts["size"]), str(opts["out"]), int(opts["seed"]), str(opts["debug"]) == "1"


def tileable_noise(size, cells, seed, octaves=4, persistence=0.5):
    """Value noise on a wrapping lattice, summed over octaves."""
    rng = np.random.default_rng(seed)
    field = np.zeros((size, size), dtype=np.float32)
    amp = 1.0
    total = 0.0
    for o in range(octaves):
        c = max(2, cells << o)
        lattice = rng.random((c, c)).astype(np.float32)
        # Bilinear sample of the lattice, wrapping, with a smoothstep ease.
        u = (np.arange(size, dtype=np.float32) + 0.5) * (c / size)
        i0 = np.floor(u).astype(np.int32) % c
        i1 = (i0 + 1) % c
        t = u - np.floor(u)
        t = t * t * (3.0 - 2.0 * t)
        a = lattice[np.ix_(i0, i0)]
        b = lattice[np.ix_(i0, i1)]
        d = lattice[np.ix_(i1, i0)]
        e = lattice[np.ix_(i1, i1)]
        tx = t[None, :]
        ty = t[:, None]
        top = a + (b - a) * tx
        bot = d + (e - d) * tx
        field += (top + (bot - top) * ty) * amp
        total += amp
        amp *= persistence
    return field / total


def wrap_delta(a, b, size):
    """Signed shortest offset on a wrapping axis."""
    d = a - b
    d = np.where(d > size * 0.5, d - size, d)
    d = np.where(d < -size * 0.5, d + size, d)
    return d


def smudge_layer(size, seed, count=16, warp=None):
    """Bowed parallel ridges, the part that reads as a thumb pressed in clay.

    A real print is a family of near-parallel lines that bend around the pad, so
    the phase advances across the oval and the bow term curves it. A smooth warp
    field is added to both axes so the lines never look machine drawn.
    """
    rng = np.random.default_rng(seed)
    h = np.zeros((size, size), dtype=np.float32)
    ax = np.arange(size, dtype=np.float32)[None, :]
    ay = np.arange(size, dtype=np.float32)[:, None]
    if warp is None:
        warp = tileable_noise(size, 5, seed + 11, octaves=3, persistence=0.6)
    warp = (warp - 0.5) * 2.0

    for _ in range(count):
        cx = rng.random() * size
        cy = rng.random() * size
        # Elongated pads. A thumb drag is long and thin, a press is rounder.
        sx = (0.04 + rng.random() * 0.075) * size
        sy = sx * (1.1 + rng.random() * 1.4)
        rot = rng.random() * math.pi
        ridge_freq = 8.0 + rng.random() * 8.0
        bow = (rng.random() - 0.5) * 0.8
        # A smooth twist, never atan2: its branch cut leaves a visible seam.
        swirl = (rng.random() - 0.5) * 0.9
        strength = 0.5 + rng.random() * 0.5

        dx = wrap_delta(ax, cx, size)
        dy = wrap_delta(ay, cy, size)
        ca, sa = math.cos(rot), math.sin(rot)
        u = (dx * ca + dy * sa) / sx
        v = (-dx * sa + dy * ca) / sy
        r = np.sqrt(u * u + v * v)

        # Soft-edged pad, strongest in the middle, gone by the rim.
        mask = np.clip(1.0 - r * r, 0.0, 1.0) ** 1.15
        # The ridge crest wanders along the pad instead of sitting parallel.
        phase = ridge_freq * (v + bow * u * u) + swirl * u * v
        phase = phase + 1.1 * warp
        # tanh sharpens the crest, which is what catches light on a real print.
        ridge = np.tanh(np.sin(phase * math.pi) * 2.2)
        # Prints sit in shallow bowls, so lift the ridges a touch.
        h += (ridge * 0.42 + 0.1) * mask * strength

    return h


def height_field(size, seed):
    base = tileable_noise(size, 3, seed, octaves=5, persistence=0.55)
    # Broad lumps: the clay was never rolled perfectly flat.
    lumps = tileable_noise(size, 2, seed + 101, octaves=3, persistence=0.45)
    fine = tileable_noise(size, 24, seed + 202, octaves=2, persistence=0.5)
    smudges = smudge_layer(size, seed + 303, count=16, warp=base)

    h = (base - 0.5) * 0.5 + (lumps - 0.5) * 0.55 + (fine - 0.5) * 0.3 + smudges * 0.55
    h -= h.min()
    peak = h.max()
    if peak > 1e-6:
        h /= peak
    return h.astype(np.float32)


def height_to_normal(h, strength=3.2):
    """Sobel on the height, wrapping at the edges so the tile stays seamless."""
    dx = (np.roll(h, -1, axis=1) - np.roll(h, 1, axis=1)) * 0.5
    dy = (np.roll(h, -1, axis=0) - np.roll(h, 1, axis=0)) * 0.5
    nx = -dx * strength
    ny = -dy * strength
    nz = np.ones_like(h)
    length = np.sqrt(nx * nx + ny * ny + nz * nz)
    nx /= length
    ny /= length
    nz /= length
    return nx, ny, nz


def save_rgba(name, rgb, path):
    """Write a float (h, w, 3) array to an 8-bit PNG through a Blender image."""
    h, w, _ = rgb.shape
    img = bpy.data.images.get(name)
    if img is None:
        img = bpy.data.images.new(name, width=w, height=h, alpha=False, float_buffer=False)
    img.colorspace_settings.name = "Non-Color"
    rgba = np.ones((h, w, 4), dtype=np.float32)
    # Blender's pixel buffer starts at the bottom row.
    rgba[:, :, 0:3] = rgb[::-1, :, :]
    img.pixels.foreach_set(rgba.ravel())
    img.filepath_raw = path
    img.file_format = "PNG"
    img.save()
    print(f"  wrote {path} ({os.path.getsize(path) / 1024:.0f} KB)")


def main():
    size, out, seed, debug = parse_args()
    out = os.path.abspath(out)
    os.makedirs(out, exist_ok=True)
    print(f"clay maps: size={size} seed={seed} out={out}")

    h = height_field(size, seed)
    print(f"  height range {h.min():.3f}..{h.max():.3f}")

    nx, ny, nz = height_to_normal(h, strength=3.2)
    normal = np.stack([nx * 0.5 + 0.5, ny * 0.5 + 0.5, nz * 0.5 + 0.5], axis=-1)
    save_rgba("clay_normal", normal.astype(np.float32), os.path.join(out, "clay_normal.png"))

    # Smudge interiors catch a little more light, so they read as pressed-in
    # rather than scratched-on. Base clay stays matte at 0.9.
    rough = 0.9 + (h - 0.5) * 0.12
    np.clip(rough, 0.72, 0.97, out=rough)
    save_rgba(
        "clay_rough",
        np.repeat(rough[:, :, None], 3, axis=2).astype(np.float32),
        os.path.join(out, "clay_rough.png"),
    )

    # The height field is a debugging aid, not a shipped asset, so it stays out
    # of the build unless it is asked for.
    if debug:
        save_rgba(
            "clay_height",
            np.repeat(h[:, :, None], 3, axis=2).astype(np.float32),
            os.path.join(out, "clay_height.png"),
        )
    print("clay maps: done")


if __name__ == "__main__":
    main()
