"""Slice the sprite sheet into animations and write animated Windows cursors.

Usage: python src/make_cursors.py
Output: cursors/<id>_<tip|plain>_<size>.ani, cursors/<id>.png (preview strip),
        cursors/animations.txt (id|label|frame count|milliseconds per frame)
"""
import glob
import io
import math
import os
import struct
import sys
import zipfile
from collections import defaultdict, deque

import numpy as np
from PIL import Image, ImageDraw

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
OUT = os.path.join(ROOT, "cursors")
CELL = 80
SIZES = (48, 64, 96)
PREVIEW = 72


def write(name, data):
    """Write only when changed: a running app keeps its preview images open."""
    path = os.path.join(OUT, name)
    if os.path.exists(path):
        with open(path, "rb") as fh:
            if fh.read() == data:
                return
    with open(path, "wb") as fh:
        fh.write(data)


def png_bytes(img):
    buf = io.BytesIO()
    img.save(buf, "PNG")
    return buf.getvalue()


def cells(row, *cols):
    return [(row, c) for c in cols]


# id, label, cells, ticks per frame (1 tick = 1/60 s), motion for still sprites
ANIMATIONS = [
    ("walk", "Walk", cells(0, *range(0, 9)), 6, None),
    ("idle", "Idle", cells(5, *range(6, 12)), 9, None),
    ("stroll", "Stroll", cells(6, *range(6, 12)), 6, None),
    ("crawl", "Crawl", cells(1, 5, 6, 7, 8, 9, 10, 11), 7, None),
    ("duck", "Duck", cells(1, 0, 1, 2, 3, 4), 8, None),
    ("jump", "Jump", cells(9, 0, 1, 2, 3, 4), 6, None),
    ("glide", "Glide", cells(9, 5, 6, 7, 9, 10, 11), 5, None),
    ("slash", "Slash", cells(4, 0, 1, 2, 3, 4, 5), 6, None),
    ("tumble", "Tumble", cells(2, 0, 1, 2, 3), 7, None),
    ("climb", "Climb", cells(2, 7, 8, 9, 10), 8, None),
    ("away", "Facing away", cells(5, 0, 1, 2, 3, 4, 5), 9, None),
    ("shadow", "Shadow walk", cells(10, 0, 1, 2, 3, 4, 5, 6), 6, None),
    ("shadowleap", "Shadow leap", cells(10, 7, 8, 9), 9, None),
    ("mask", "Mask", cells(11, 0), 4, "bob"),
    ("greymask", "Grey mask", cells(11, 5), 4, "bob"),
    ("moon", "Moon", ["moon"], 4, "bob"),
    ("bag", "Bag", cells(11, 4), 4, "sway"),
]

# Dynamic mode. state, cells, clockwise tilt in degrees, anchor.
# Every frame faces right; the app mirrors them for leftward movement.
DYNAMIC = [
    ("idle", cells(5, *range(6, 12)), 0, "feet"),
    ("walk", cells(0, *range(0, 9)), 0, "feet"),
    ("run", [(0, 3), (0, 5), (0, 6), (0, 4), (6, 10), (6, 11)], 14, "feet"),
    ("climb", cells(2, 7, 8, 9, 10), 0, "feet"),
    ("glide", cells(9, 5, 6, 7, 9, 10, 11), 0, "feet"),
    ("dive", [(2, 2), (2, 3)], 60, "middle"),
    # Attacks are always: wind-up, strike, recover, recover.
    ("attack1", cells(4, 1, 2, 3, 0), 0, "feet"),
    ("attack2", cells(4, 5, 2, 4, 0), 0, "feet"),
]
DYN_CELL, DYN_FEET, DYN_BODY = 104, 88, 74  # source pixels


def components(alpha):
    """8-connected blobs of visible pixels, as lists of (y, x)."""
    todo = alpha > 0
    h, w = todo.shape
    for y0, x0 in np.argwhere(todo):
        if not todo[y0, x0]:
            continue
        todo[y0, x0] = False
        queue, pixels = deque([(y0, x0)]), []
        while queue:
            y, x = queue.popleft()
            pixels.append((y, x))
            for ny in range(max(0, y - 1), min(h, y + 2)):
                for nx in range(max(0, x - 1), min(w, x + 2)):
                    if todo[ny, nx]:
                        todo[ny, nx] = False
                        queue.append((ny, nx))
        yield np.array(pixels)


def slice_sheet():
    found = sorted(glob.glob(os.path.join(ROOT, "*.webp")) + glob.glob(os.path.join(ROOT, "*.png")))
    if not found:
        sys.exit("No sprite sheet found. Put a .webp or .png sheet in the project folder (see README).")
    sheet = np.array(Image.open(found[0]).convert("RGBA"))
    sheet[sheet[..., 3] < 40] = 0  # drop faint compression haze
    blobs = defaultdict(list)
    for px in components(sheet[..., 3]):
        if len(px) < 60:  # specks between the sprites
            continue
        cy, cx = (px.min(0) + px.max(0)) / 2
        key = "moon" if cx > 820 and cy > 810 else (int(cy // CELL), int(cx // CELL))
        blobs[key].append(px)
    sprites = {}
    for key, parts in blobs.items():
        px = np.concatenate(parts)
        (y0, x0), (y1, x1) = px.min(0), px.max(0) + 1
        img = np.zeros((y1 - y0, x1 - x0, 4), np.uint8)
        img[px[:, 0] - y0, px[:, 1] - x0] = sheet[px[:, 0], px[:, 1]]
        sprites[key] = Image.fromarray(img)
    return sprites


def make_frames(images, motion):
    """Put every frame on one shared square canvas, feet on the same line."""
    if motion:
        base, images = images[0], []
        n = 16
        side = int(max(base.size) * 1.16)
        for i in range(n):
            wave = math.sin(2 * math.pi * i / n)
            img = base
            canvas = Image.new("RGBA", (side, side))
            if motion == "sway":
                pad = Image.new("RGBA", (side, side))
                pad.paste(base, ((side - base.width) // 2, side - base.height))
                canvas = pad.rotate(7 * wave, Image.BICUBIC, center=(side / 2, side))
            else:
                y = (side - img.height) / 2 * (1 + wave)
                canvas.paste(img, ((side - img.width) // 2, round(y)))
            images.append(canvas)
        return images
    side = max(max(i.size) for i in images) + 2
    out = []
    for img in images:
        canvas = Image.new("RGBA", (side, side))
        canvas.paste(img, ((side - img.width) // 2, side - 1 - img.height))
        out.append(canvas)
    return out


def resize(img, size):
    # Premultiplied alpha avoids dark or light fringes at the edges.
    return img.convert("RGBa").resize((size, size), Image.LANCZOS).convert("RGBA")


def arrow_tip(size):
    """A plain pointer in the top-left corner so the click point is obvious."""
    ss = 8
    big = Image.new("RGBA", (size * ss, size * ss))
    k = size * ss * 0.36
    pts = [(0, 0), (0, 1), (0.27, 0.76), (0.72, 0.72)]
    pts = [(x * k + ss, y * k + ss) for x, y in pts]
    ImageDraw.Draw(big).polygon(pts, fill=(255, 255, 255, 255))
    ImageDraw.Draw(big).line(pts + pts[:2], fill=(20, 22, 34, 255),
                             width=int(ss * max(1.4, size / 34)), joint="curve")
    return resize(big, size)


def cursor_image(frame, size, tip):
    if not tip:
        return resize(frame, size), (size // 2, size // 2)
    canvas = Image.new("RGBA", (size, size))
    s = round(size * 0.80)
    canvas.alpha_composite(resize(frame, s), (size - s, size - s))
    canvas.alpha_composite(arrow_tip(size))
    return canvas, (1, 1)


def cur_bytes(img, hotspot):
    w, h = img.size
    a = np.array(img)[::-1]
    xor = a[..., [2, 1, 0, 3]].tobytes()
    bits = np.packbits(a[..., 3] == 0, axis=1)
    stride = (w + 31) // 32 * 4
    mask = np.zeros((h, stride), np.uint8)
    mask[:, :bits.shape[1]] = bits
    dib = struct.pack("<IiiHHIIiiII", 40, w, h * 2, 1, 32, 0, 0, 0, 0, 0, 0) + xor + mask.tobytes()
    return (struct.pack("<HHH", 0, 2, 1)
            + struct.pack("<BBBBHHII", w, h, 0, 0, *hotspot, len(dib), 22) + dib)


def chunk(tag, data):
    return tag + struct.pack("<I", len(data)) + data + b"\0" * (len(data) % 2)


def ani_bytes(curs, ticks):
    n = len(curs)
    header = struct.pack("<9I", 36, n, n, 0, 0, 0, 0, ticks, 1)
    frames = b"fram" + b"".join(chunk(b"icon", c) for c in curs)
    return chunk(b"RIFF", b"ACON" + chunk(b"anih", header) + chunk(b"LIST", frames))


def make_dynamic(sprites):
    """One sheet per size: a row per state, all at the same scale."""
    cols = max(len(keys) for _, keys, _, _ in DYNAMIC)
    for size in SIZES:
        scale = 0.8 * size / DYN_BODY
        cell = round(DYN_CELL * scale)
        sheet = Image.new("RGBA", (cell * cols, cell * len(DYNAMIC)))
        for row, (_, keys, tilt, anchor) in enumerate(DYNAMIC):
            for col, key in enumerate(keys):
                img = sprites[key]
                if tilt:
                    img = img.convert("RGBa").rotate(-tilt, Image.BICUBIC, expand=True).convert("RGBA")
                    img = img.crop(img.getbbox())
                canvas = Image.new("RGBA", (DYN_CELL, DYN_CELL))
                bottom = DYN_FEET if anchor == "feet" else DYN_FEET - DYN_BODY // 2 + img.height // 2
                canvas.paste(img, ((DYN_CELL - img.width) // 2, bottom - img.height))
                sheet.paste(resize(canvas, cell), (col * cell, row * cell))
        write(f"dynamic_{size}.png", png_bytes(sheet))
        write(f"pointer_{size}.ani", ani_bytes([cur_bytes(arrow_tip(size), (1, 1))], 60))
    lines = [f"{name}|{len(keys)}" for name, keys, _, _ in DYNAMIC]
    write("dynamic.txt", ("\n".join(lines) + "\n").encode())


def main():
    os.makedirs(OUT, exist_ok=True)
    sprites = slice_sheet()
    manifest = []
    for name, label, keys, ticks, motion in ANIMATIONS:
        frames = make_frames([sprites[k] for k in keys], motion)
        for size in SIZES:
            for tip in (True, False):
                curs = [cur_bytes(*cursor_image(f, size, tip)) for f in frames]
                path = f"{name}_{'tip' if tip else 'plain'}_{size}.ani"
                write(path, ani_bytes(curs, ticks))
        strip = Image.new("RGBA", (PREVIEW * len(frames), PREVIEW))
        for i, f in enumerate(frames):
            strip.paste(resize(f, PREVIEW), (i * PREVIEW, 0))
        write(name + ".png", png_bytes(strip))
        manifest.append(f"{name}|{label}|{len(frames)}|{round(ticks * 1000 / 60)}")
    write("animations.txt", ("\n".join(manifest) + "\n").encode())
    make_dynamic(sprites)

    # Everything the app needs, packed for embedding. Fixed dates keep it reproducible.
    with zipfile.ZipFile(os.path.join(ROOT, "src", "cursors.zip"), "w", zipfile.ZIP_DEFLATED) as zf:
        for name in sorted(os.listdir(OUT)):
            info = zipfile.ZipInfo(name, (2020, 1, 1, 0, 0, 0))
            info.compress_type = zipfile.ZIP_DEFLATED
            with open(os.path.join(OUT, name), "rb") as fh:
                zf.writestr(info, fh.read())

    # App icon: the mask sprite on a tile, matching the app's gallery.
    icon = Image.new("RGBA", (256, 256))
    ImageDraw.Draw(icon).rounded_rectangle((4, 4, 251, 251), 48, fill=(62, 70, 94, 255))
    mask = sprites[(11, 0)]
    scale = 216 / max(mask.size)
    mask = mask.convert("RGBa").resize([round(v * scale) for v in mask.size], Image.LANCZOS).convert("RGBA")
    icon.alpha_composite(mask, ((256 - mask.width) // 2, (256 - mask.height) // 2))
    icon.save(os.path.join(ROOT, "src", "app.ico"),
              sizes=[(n, n) for n in (16, 20, 24, 32, 48, 64, 128, 256)])
    print(f"{len(manifest)} animations, {len(manifest) * len(SIZES) * 2} cursor files")


if __name__ == "__main__":
    main()
