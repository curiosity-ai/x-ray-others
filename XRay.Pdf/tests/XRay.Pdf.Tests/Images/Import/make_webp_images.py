#!/usr/bin/env python3
"""Generates the WebP files, their decoded references and the animated GIF next to this script (issue #751).

Run with ``python3 -I make_webp_images.py`` from any directory. It needs libwebp's ``cwebp``, ``dwebp``, ``img2webp`` and
``gif2webp`` on the ``PATH`` (1.6.0 was used). The source images are written by this script as PAM files from the pixel patterns of
``make_import_images.py`` (loaded from beside this script); libwebp encodes them, an encoder independent of Broadside's decoder, and
``dwebp`` decodes the lossy files into the ``.pam`` references the tests compare against. The animated GIF is written by this
script (standard library only) and ``gif2webp`` turns it into an animated WebP.
"""

from __future__ import annotations

import importlib.util
import os
import struct
import subprocess
import sys
import tempfile

HERE = os.path.dirname(os.path.abspath(__file__))
_spec = importlib.util.spec_from_file_location("make_import_images", os.path.join(HERE, "make_import_images.py"))
patterns = importlib.util.module_from_spec(_spec)
_spec.loader.exec_module(patterns)


def p(name: str) -> str:
    return os.path.join(HERE, name)


def pam(path: str, width: int, height: int, pixel) -> None:
    """A PAM file of RGB_ALPHA tuples from ``pixel(x, y) -> (r, g, b, a)``."""
    header = f"P7\nWIDTH {width}\nHEIGHT {height}\nDEPTH 4\nMAXVAL 255\nTUPLTYPE RGB_ALPHA\nENDHDR\n".encode("ascii")
    body = bytes(c for y in range(height) for x in range(width) for c in pixel(x, y))
    with open(path, "wb") as f:
        f.write(header + body)


def run(*arguments: str) -> None:
    subprocess.run(list(arguments), check=True, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)


def opaque(color):
    return lambda x, y: (*color(x, y), 255)


def palette16(x: int, y: int):
    return (*patterns.palette_rgb(patterns.index(x, y, 16) * 17), 255)


def two(x: int, y: int):
    return (0, 0, 0, 255) if patterns.black(x, y) else (255, 255, 255, 255)


def rgba(x: int, y: int):
    return (*patterns.rgb8(x, y), patterns.alpha8(x, y))


def square(frame: int):
    """Frame ``frame`` of the animation: a gray background with a colored square that moves and changes color."""
    def pixel(x: int, y: int):
        left, top = 4 + frame * 9, 3 + frame * 5
        if left <= x < left + 12 and top <= y < top + 10:
            return (200, 40 * frame, 255 - 50 * frame, 255)
        return (90, 90, 90, 255) if (x + y) % 7 else (60, 60, 60, 255)
    return pixel


def write_webps(work: str) -> None:
    def source(name: str, width: int, height: int, pixel) -> str:
        path = os.path.join(work, name)
        pam(path, width, height, pixel)
        return path

    rgb = source("rgb.pam", 61, 37, opaque(patterns.rgb8))
    smooth = source("smooth.pam", 61, 37, opaque(patterns.smooth))
    large = source("large.pam", 160, 120, opaque(patterns.rgb8))
    alpha = source("rgba.pam", 61, 37, rgba)

    # Lossless (VP8L): each one exercises other transforms and codes; the tests expect the source pixels exactly.
    run("cwebp", "-quiet", "-lossless", "-exact", rgb, "-o", p("webp-lossless-rgb.webp"))
    run("cwebp", "-quiet", "-lossless", "-exact", alpha, "-o", p("webp-lossless-rgba.webp"))
    run("cwebp", "-quiet", "-lossless", source("palette16.pam", 45, 21, palette16), "-o", p("webp-lossless-palette16.webp"))
    run("cwebp", "-quiet", "-lossless", source("two.pam", 45, 21, two), "-o", p("webp-lossless-2.webp"))
    run("cwebp", "-quiet", "-lossless", "-z", "9", large, "-o", p("webp-lossless-z9.webp"))
    run("cwebp", "-quiet", "-lossless", "-m", "0", "-q", "0", large, "-o", p("webp-lossless-m0.webp"))

    # Lossy (VP8): the tests expect dwebp's output (fancy upsampling) exactly, kept as .pam references.
    lossy = [
        ("webp-lossy.webp", ["-q", "75"], smooth),
        ("webp-lossy-rgb8.webp", ["-q", "90", "-m", "6", "-segments", "4", "-sharpness", "3", "-f", "60", "-strong"], rgb),
        ("webp-lossy-simple-filter.webp", ["-q", "50", "-nostrong", "-f", "40", "-segments", "1"], large),
        ("webp-lossy-q5.webp", ["-q", "5", "-sns", "100"], large),
        ("webp-lossy-alpha.webp", ["-q", "80", "-alpha_method", "1", "-alpha_filter", "best", "-exact"], alpha),
        ("webp-lossy-alpha-raw.webp", ["-q", "80", "-alpha_method", "0", "-exact"], alpha),
    ]
    for name, options, path in lossy:
        run("cwebp", "-quiet", *options, path, "-o", p(name))
        run("dwebp", "-quiet", p(name), "-pam", "-o", p(name[:-5] + ".pam"))

    # An animation of four lossless frames; img2webp stores sub-rectangles with blending and disposal of its choosing.
    frames = [source(f"frame{i}.pam", 64, 40, square(i)) for i in range(4)]
    run("img2webp", "-loop", "0", "-lossless", "-d", "80", *frames, "-o", p("webp-animated.webp"))


def gif_frames(path: str) -> None:
    """An animated GIF89a: a 32 x 24 screen, a global table of 16 entries, and frames that use each disposal method."""
    width, height = 32, 24
    table = b"".join(bytes(patterns.palette_rgb(i * 17)) for i in range(16))
    out = bytearray(b"GIF89a" + struct.pack("<HH", width, height) + bytes([0x80 | (3 << 4) | 3, 0, 0]) + table)
    out += b"\x21\xFF\x0BNETSCAPE2.0\x03\x01\x00\x00\x00"
    # (left, top, width, height, disposal, transparent index or None, index(x, y))
    frames = [
        (0, 0, 32, 24, 1, None, lambda x, y: patterns.index(x, y, 16)),
        (4, 3, 10, 8, 1, 5, lambda x, y: 5 if (x + y) % 3 == 0 else 9),
        (16, 8, 12, 10, 2, None, lambda x, y: 12),
        (2, 12, 8, 8, 3, 0, lambda x, y: 0 if x == y else 3),
        (20, 2, 9, 9, 0, 1, lambda x, y: 1 if x < 3 else 14),
    ]
    for left, top, w, h, disposal, transparent, value in frames:
        flags = (disposal << 2) | (1 if transparent is not None else 0)
        out += bytes([0x21, 0xF9, 4, flags, 10, 0, transparent or 0, 0])
        out += b"\x2C" + struct.pack("<HHHH", left, top, w, h) + b"\x00"
        data = patterns.lzw_gif(bytes(value(x, y) for y in range(h) for x in range(w)), 4)
        out.append(4)
        for i in range(0, len(data), 255):
            chunk = data[i:i + 255]
            out += bytes([len(chunk)]) + chunk
        out += b"\x00"
    out += b"\x3B"
    with open(path, "wb") as f:
        f.write(out)


def main() -> int:
    with tempfile.TemporaryDirectory() as work:
        write_webps(work)
    gif_frames(p("gif-animated.gif"))
    run("gif2webp", "-quiet", p("gif-animated.gif"), "-o", p("webp-from-gif.webp"))
    return 0


if __name__ == "__main__":
    sys.exit(main())
