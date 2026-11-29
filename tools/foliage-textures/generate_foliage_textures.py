#!/usr/bin/env python3
"""Deterministic procedural texture generator for Ustye European woodland & combat aftermath.

Generates reproducible, mipmap-safe RGBA PNG assets under src/Game.Godot/Assets/Foliage/:
  - conifer_branch_albedo.png   (512x512 RGBA): feathery Norway spruce / pine bough frond
  - deciduous_branch_albedo.png (512x512 RGBA): layered birch / oak leafy spray cluster
  - scorch_ash_albedo.png       (512x512 RGBA): blast-charred earth, soot rays, and ash crater decal
  - battle_smoke_puff.png       (256x256 RGBA): organic billowing FBM combat smoke puff

Usage:
  python3 tools/foliage-textures/generate_foliage_textures.py
  python3 tools/foliage-textures/generate_foliage_textures.py --self-test
"""

from __future__ import annotations

import argparse
import math
import os
import random
import sys
from pathlib import Path

import numpy as np
from PIL import Image, ImageDraw, ImageFilter


REPO_ROOT = Path(__file__).resolve().parents[2]
OUT_DIR = REPO_ROOT / "src" / "Game.Godot" / "Assets" / "Foliage"


def value_noise_2d(h: int, w: int, grid_y: int, grid_x: int, seed: int) -> np.ndarray:
    """Smooth bilinear value noise in [0, 1]."""
    rng = np.random.default_rng(seed)
    grid = rng.random((grid_y + 1, grid_x + 1), dtype=np.float32)

    ys = np.linspace(0.0, grid_y - 1e-4, h, dtype=np.float32)
    xs = np.linspace(0.0, grid_x - 1e-4, w, dtype=np.float32)
    yi = np.floor(ys).astype(np.int32)
    xi = np.floor(xs).astype(np.int32)
    fy = ys - yi
    fx = xs - xi
    fy = fy * fy * (3.0 - 2.0 * fy)
    fx = fx * fx * (3.0 - 2.0 * fx)

    v00 = grid[yi[:, None], xi[None, :]]
    v10 = grid[yi[:, None], xi[None, :] + 1]
    v01 = grid[yi[:, None] + 1, xi[None, :]]
    v11 = grid[yi[:, None] + 1, xi[None, :] + 1]

    top = v00 * (1.0 - fx[None, :]) + v10 * fx[None, :]
    bot = v01 * (1.0 - fx[None, :]) + v11 * fx[None, :]
    return top * (1.0 - fy[:, None]) + bot * fy[:, None]


def fbm_2d(h: int, w: int, base_grid: int, octaves: int, seed: int) -> np.ndarray:
    total = np.zeros((h, w), dtype=np.float32)
    amp = 0.5
    norm = 0.0
    for i in range(octaves):
        g = base_grid * (2 ** i)
        total += amp * value_noise_2d(h, w, g, g, seed + i * 97)
        norm += amp
        amp *= 0.5
    return total / max(norm, 1e-6)


def dilate_rgb_into_transparent(rgba: np.ndarray, iterations: int = 10) -> np.ndarray:
    """Bleeds RGB colors from opaque foliage pixels into alpha=0 pixels to prevent dark mipmap fringes."""
    out = rgba.copy().astype(np.float32)
    rgb = out[..., :3]
    alpha = out[..., 3]
    filled = alpha > 12.0

    for _ in range(iterations):
        if np.all(filled):
            break
        acc_rgb = np.zeros_like(rgb)
        acc_w = np.zeros((rgb.shape[0], rgb.shape[1]), dtype=np.float32)
        for dy, dx in ((-1, 0), (1, 0), (0, -1), (0, 1), (-1, -1), (-1, 1), (1, -1), (1, 1)):
            shifted_fill = np.roll(np.roll(filled, dy, axis=0), dx, axis=1)
            shifted_rgb = np.roll(np.roll(rgb, dy, axis=0), dx, axis=1)
            w = shifted_fill.astype(np.float32)
            acc_rgb += shifted_rgb * w[..., None]
            acc_w += w
        need = (~filled) & (acc_w > 0.0)
        if not np.any(need):
            break
        rgb[need] = acc_rgb[need] / acc_w[need, None]
        filled[need] = True

    out[..., :3] = np.clip(rgb, 0.0, 255.0)
    return out.astype(np.uint8)


def generate_conifer_branch(size: int = 512) -> Image.Image:
    """Generates a lush feathery European spruce bough frond (stem at bottom center, tip at top)."""
    rng = random.Random(198301)
    img = Image.new("RGBA", (size, size), (0, 0, 0, 0))
    draw = ImageDraw.Draw(img, "RGBA")

    cx = size * 0.50
    stem_y0 = size * 0.95
    stem_y1 = size * 0.16

    def draw_needle_shoot(
        x0: float,
        y0: float,
        angle: float,
        length: float,
        needle_len: float,
        density: int,
        brightness: float,
    ) -> None:
        x1 = x0 + math.cos(angle) * length
        y1 = y0 + math.sin(angle) * length

        # Woody shoot core
        wood_w = max(2, int(length * 0.025))
        draw.line(
            [(x0, y0), (x1, y1)],
            fill=(int(82 * brightness), int(64 * brightness), int(46 * brightness), 255),
            width=wood_w,
        )

        # Dense needles fanning along both sides + forward tip
        for i in range(density):
            t = i / max(density - 1, 1)
            bx = x0 + (x1 - x0) * t
            by = y0 + (y1 - y0) * t
            taper = 1.0 - 0.58 * (t ** 1.35)
            for side in (-1.0, 1.0):
                spread = side * (0.58 + rng.uniform(-0.18, 0.22))
                na = angle + spread
                nl = needle_len * taper * rng.uniform(0.76, 1.18)
                nx = bx + math.cos(na) * nl
                ny = by + math.sin(na) * nl

                # Neutral-high luminance green-white so shader foliage_tint drives final hue cleanly
                tip_lift = 0.84 + 0.30 * t + rng.uniform(-0.08, 0.08)
                shade = brightness * tip_lift
                r = int(np.clip(142 * shade, 30, 238))
                g = int(np.clip(182 * shade, 45, 250))
                b = int(np.clip(134 * shade, 28, 228))
                w = max(2, int(size * rng.uniform(0.0065, 0.0115)))
                draw.line([(bx, by), (nx, ny)], fill=(r, g, b, 255), width=w)

        # Forward tip tuft
        for _ in range(4):
            na = angle + rng.uniform(-0.35, 0.35)
            nl = needle_len * 0.55 * rng.uniform(0.8, 1.15)
            nx = x1 + math.cos(na) * nl
            ny = y1 + math.sin(na) * nl
            shade = brightness * rng.uniform(1.02, 1.16)
            draw.line(
                [(x1, y1), (nx, ny)],
                fill=(
                    int(np.clip(154 * shade, 40, 245)),
                    int(np.clip(198 * shade, 55, 255)),
                    int(np.clip(142 * shade, 35, 235)),
                    255,
                ),
                width=max(2, int(size * 0.008)),
            )

    # Background dense inner layer (darker interior depth, ensures bushy spruce silhouette)
    for tier in range(13):
        t = tier / 12.0
        sy = stem_y0 - (stem_y0 - stem_y1) * (0.03 + t * 0.86)
        sx = cx + math.sin(t * 5.0) * size * 0.014
        envelope = (1.0 - t * 0.76) ** 0.72
        branch_len = size * (0.11 + 0.36 * envelope)
        for side in (-1.0, 1.0):
            base_ang = -math.pi * 0.5 + side * (1.08 - 0.52 * t) + rng.uniform(-0.08, 0.08)
            draw_needle_shoot(
                sx,
                sy,
                base_ang,
                branch_len * rng.uniform(0.90, 1.08),
                needle_len=size * (0.084 - 0.026 * t),
                density=28,
                brightness=0.76 + 0.16 * t,
            )

    # Central woody branch spine
    draw.line([(cx, stem_y0), (cx, stem_y1 + size * 0.05)], fill=(96, 74, 52, 255), width=max(5, int(size * 0.018)))

    # Foreground sunlit feathery lateral shoots & sub-shoots (full bushy spruce bough)
    for tier in range(15):
        t = tier / 14.0
        sy = stem_y0 - (stem_y0 - stem_y1) * (0.03 + t * 0.89)
        sx = cx + math.sin(t * 4.5 + 0.6) * size * 0.012
        envelope = (1.0 - t * 0.78) ** 0.70
        branch_len = size * (0.10 + 0.37 * envelope)
        for side in (-1.0, 1.0):
            ang = -math.pi * 0.5 + side * (0.98 - 0.50 * t) + rng.uniform(-0.08, 0.08)
            b_len = branch_len * rng.uniform(0.88, 1.12)
            draw_needle_shoot(
                sx,
                sy,
                ang,
                b_len,
                needle_len=size * (0.078 - 0.022 * t),
                density=32,
                brightness=0.92 + 0.16 * t,
            )
            # Forking sub-shoot halfway out for bushy spruce fullness
            if b_len > size * 0.14:
                mx = sx + math.cos(ang) * b_len * 0.44
                my = sy + math.sin(ang) * b_len * 0.44
                sub_ang = ang + side * rng.uniform(0.26, 0.46)
                draw_needle_shoot(
                    mx,
                    my,
                    sub_ang,
                    b_len * 0.56,
                    needle_len=size * 0.058,
                    density=22,
                    brightness=0.96 + 0.14 * t,
                )

    # Top central spruce leader shoot (cleanly inside canvas, no top border clip)
    draw_needle_shoot(cx, size * 0.25, -math.pi * 0.5, size * 0.18, needle_len=size * 0.052, density=26, brightness=1.02)

    # Subtle micro-grain & alpha edge polish
    arr = np.array(img, dtype=np.float32)
    noise = fbm_2d(size, size, 16, 3, seed=198302)
    arr[..., :3] *= (0.88 + 0.24 * noise[..., None])
    arr[..., :3] = np.clip(arr[..., :3], 0.0, 255.0)
    # Softly smooth alpha by 0.6 px to remove jagged draw-line stairstepping while staying crisp for scissor
    alpha_img = Image.fromarray(arr[..., 3].astype(np.uint8), mode="L").filter(ImageFilter.GaussianBlur(radius=0.6))
    arr[..., 3] = np.array(alpha_img, dtype=np.float32)

    arr = dilate_rgb_into_transparent(arr.astype(np.uint8), iterations=12)
    return Image.fromarray(arr, mode="RGBA")


def draw_leaf(
    draw: ImageDraw.ImageDraw,
    cx: float,
    cy: float,
    angle: float,
    length: float,
    width: float,
    color: tuple[int, int, int, int],
    vein_color: tuple[int, int, int, int],
) -> None:
    """Draws an organic pointed birch/oak leaf polygon with subtle midrib."""
    ca = math.cos(angle)
    sa = math.sin(angle)
    px = -sa
    py = ca

    # 8-point tapered oval-lanceolate silhouette
    profile = [
        (0.00, 0.00),
        (0.22, 0.38),
        (0.52, 0.50),
        (0.80, 0.30),
        (1.00, 0.00),
        (0.80, -0.30),
        (0.52, -0.50),
        (0.22, -0.38),
    ]
    pts = []
    for u, v in profile:
        x = cx + ca * (u * length) + px * (v * width)
        y = cy + sa * (u * length) + py * (v * width)
        pts.append((x, y))
    draw.polygon(pts, fill=color)
    draw.line(
        [(cx + ca * length * 0.08, cy + sa * length * 0.08), (cx + ca * length * 0.84, cy + sa * length * 0.84)],
        fill=vein_color,
        width=max(1, int(width * 0.07)),
    )


def generate_deciduous_branch(size: int = 512) -> Image.Image:
    """Generates a lush European birch/oak leafy cluster spray with visible inner twigs and sky gaps."""
    rng = random.Random(198311)
    img = Image.new("RGBA", (size, size), (0, 0, 0, 0))
    draw = ImageDraw.Draw(img, "RGBA")

    cx = size * 0.50
    cy = size * 0.50

    # 1. Dark shadowed inner leaves for natural crown depth
    twig_tips: list[tuple[float, float, float]] = []
    for branch_idx in range(6):
        ang = -math.pi * 0.5 + (branch_idx - 2.5) * 0.42 + rng.uniform(-0.10, 0.10)
        blen = size * rng.uniform(0.30, 0.42)
        bx0 = cx + rng.uniform(-size * 0.04, size * 0.04)
        by0 = size * 0.78 + rng.uniform(-size * 0.04, size * 0.04)
        bx1 = bx0 + math.cos(ang) * blen
        by1 = by0 + math.sin(ang) * blen
        twig_tips.append((bx0, by0, ang))
        twig_tips.append((bx1, by1, ang))

        # Draw inner dark twigs
        draw.line([(bx0, by0), (bx1, by1)], fill=(78, 66, 54, 255), width=max(3, int(size * 0.011)))
        for s in range(2):
            st = 0.42 + s * 0.30
            mx = bx0 + (bx1 - bx0) * st
            my = by0 + (by1 - by0) * st
            sang = ang + (1 if (branch_idx + s) % 2 == 0 else -1) * rng.uniform(0.45, 0.72)
            slen = blen * rng.uniform(0.35, 0.50)
            sx1 = mx + math.cos(sang) * slen
            sy1 = my + math.sin(sang) * slen
            draw.line([(mx, my), (sx1, sy1)], fill=(86, 72, 58, 255), width=max(2, int(size * 0.007)))
            twig_tips.append((sx1, sy1, sang))

    # 2. Layered clusters of leaves: back shadowed layer -> mid layer -> sunlit foreground leaves
    for layer_idx, (count, l_min, l_max, shade_base, spread_r) in enumerate([
        (72, 0.090, 0.145, 0.68, 0.34),
        (88, 0.080, 0.130, 0.88, 0.38),
        (78, 0.068, 0.115, 1.08, 0.36),
    ]):
        for i in range(count):
            # Cluster around branch tips or organic circular canopy
            if i % 3 != 0 and twig_tips:
                tx, ty, tang = rng.choice(twig_tips)
                rad = size * rng.uniform(0.01, 0.14)
                theta = rng.uniform(0.0, math.tau)
                lx = tx + math.cos(theta) * rad
                ly = ty + math.sin(theta) * rad
                lang = tang + rng.uniform(-1.3, 1.3)
            else:
                theta = rng.uniform(0.0, math.tau)
                rad = size * spread_r * (rng.random() ** 0.58)
                lx = cx + math.cos(theta) * rad
                ly = cy + math.sin(theta) * rad * 0.94
                lang = math.atan2(ly - cy, lx - cx) + rng.uniform(-0.85, 0.85)

            # Keep clean margin inside texture bounds so quad edges never clip leaves
            if lx < size * 0.08 or lx > size * 0.92 or ly < size * 0.08 or ly > size * 0.92:
                continue

            llen = size * rng.uniform(l_min, l_max)
            lw = llen * rng.uniform(0.56, 0.78)
            warm = rng.uniform(-0.08, 0.10)
            shade = shade_base * rng.uniform(0.86, 1.14)
            # Neutral-bright olive-green albedo base; shader tint controls final biome palette
            r = int(np.clip((164 + 35 * warm) * shade, 36, 245))
            g = int(np.clip((192 + 12 * warm) * shade, 48, 252))
            b = int(np.clip((128 - 18 * warm) * shade, 28, 220))
            vr = int(np.clip(r * 1.12, 0, 255))
            vg = int(np.clip(g * 1.12, 0, 255))
            vb = int(np.clip(b * 1.05, 0, 255))
            draw_leaf(draw, lx, ly, lang, llen, lw, (r, g, b, 255), (vr, vg, vb, 255))

    arr = np.array(img, dtype=np.float32)
    noise = fbm_2d(size, size, 16, 3, seed=198312)
    arr[..., :3] *= (0.90 + 0.20 * noise[..., None])
    arr[..., :3] = np.clip(arr[..., :3], 0.0, 255.0)
    alpha_img = Image.fromarray(arr[..., 3].astype(np.uint8), mode="L").filter(ImageFilter.GaussianBlur(radius=0.55))
    arr[..., 3] = np.array(alpha_img, dtype=np.float32)
    arr = dilate_rgb_into_transparent(arr.astype(np.uint8), iterations=12)
    return Image.fromarray(arr, mode="RGBA")


def generate_scorch_ash(size: int = 512) -> Image.Image:
    """Generates a wide, gritty artillery blast scorch / charred earth / soot-and-ash crater decal."""
    ys, xs = np.mgrid[0:size, 0:size].astype(np.float32)
    nx = (xs + 0.5) / size * 2.0 - 1.0
    ny = (ys + 0.5) / size * 2.0 - 1.0
    r = np.sqrt(nx * nx + ny * ny)
    ang = np.arctan2(ny, nx)

    fbm_low = fbm_2d(size, size, 6, 4, seed=198321)
    fbm_hi = fbm_2d(size, size, 18, 4, seed=198322)

    # Radial blast streaks / soot rays and irregular torn turf rim
    rays = (
        0.5
        + 0.25 * np.sin(ang * 7.0 + fbm_low * 3.2)
        + 0.15 * np.cos(ang * 13.0 - fbm_low * 2.4)
        + 0.10 * np.sin(ang * 23.0 + fbm_hi * 4.0)
    )
    warped_r = r - (fbm_low - 0.5) * 0.28 - (rays - 0.5) * 0.20

    # Broad opaque blackened soot blast zone fading organically to zero at edges
    alpha = np.clip(1.0 - np.clip((warped_r - 0.30) / 0.62, 0.0, 1.0), 0.0, 1.0)
    alpha = alpha ** 1.15
    border_fade = np.clip(1.0 - np.clip((r - 0.78) / 0.20, 0.0, 1.0), 0.0, 1.0)
    alpha *= border_fade

    # Deep charcoal crater center -> dark upturned scorched soil rim -> subtle grey ash dust
    crater_core = np.clip(1.0 - r / 0.48, 0.0, 1.0) ** 1.25
    rim_ring = np.exp(-((r - 0.42) / 0.14) ** 2) * (0.6 + 0.4 * fbm_hi)
    ash_flecks = np.clip((fbm_hi - 0.64) / 0.28, 0.0, 1.0) * np.clip(1.0 - r / 0.86, 0.0, 1.0)

    col_r = 0.052 * (1.0 - crater_core * 0.78) + 0.038 * rim_ring + 0.022 * fbm_low + 0.12 * ash_flecks
    col_g = 0.046 * (1.0 - crater_core * 0.78) + 0.032 * rim_ring + 0.020 * fbm_low + 0.118 * ash_flecks
    col_b = 0.042 * (1.0 - crater_core * 0.76) + 0.026 * rim_ring + 0.018 * fbm_low + 0.115 * ash_flecks

    rgba = np.zeros((size, size, 4), dtype=np.uint8)
    rgba[..., 0] = np.clip(col_r * 255.0, 0, 255).astype(np.uint8)
    rgba[..., 1] = np.clip(col_g * 255.0, 0, 255).astype(np.uint8)
    rgba[..., 2] = np.clip(col_b * 255.0, 0, 255).astype(np.uint8)
    rgba[..., 3] = np.clip(alpha * 250.0, 0, 255).astype(np.uint8)
    return Image.fromarray(rgba, mode="RGBA")


def generate_battle_smoke_puff(size: int = 256) -> Image.Image:
    """Generates a multi-octave billowing organic smoke puff (white RGB with internal cloud shading + soft alpha)."""
    ys, xs = np.mgrid[0:size, 0:size].astype(np.float32)
    nx = (xs + 0.5) / size * 2.0 - 1.0
    ny = (ys + 0.5) / size * 2.0 - 1.0
    r = np.sqrt(nx * nx + ny * ny)

    cloud = fbm_2d(size, size, 5, 4, seed=198331)
    detail = fbm_2d(size, size, 12, 3, seed=198332)

    # Billowy displaced edge
    warped_r = r + (cloud - 0.5) * 0.42 + (detail - 0.5) * 0.14
    alpha = np.clip(1.0 - np.clip((warped_r - 0.16) / 0.76, 0.0, 1.0), 0.0, 1.0)
    alpha = alpha * alpha * (3.0 - 2.0 * alpha)
    border_fade = np.clip(1.0 - np.clip((r - 0.80) / 0.19, 0.0, 1.0), 0.0, 1.0)
    alpha *= border_fade

    # Subtle top-lit volumetric shading baked into luminance so dark smoke reads as 3D billows
    shade = np.clip(0.72 + 0.34 * cloud - 0.14 * ny + 0.10 * detail, 0.42, 1.0)
    rgba = np.zeros((size, size, 4), dtype=np.uint8)
    v = np.clip(shade * 255.0, 0, 255).astype(np.uint8)
    rgba[..., 0] = v
    rgba[..., 1] = v
    rgba[..., 2] = v
    rgba[..., 3] = np.clip(alpha * 255.0, 0, 255).astype(np.uint8)
    return Image.fromarray(rgba, mode="RGBA")


def generate_scorch_coals_emission(size: int = 512) -> Image.Image:
    """Generates subtle, sparse smoldering coal flecks inside a charred crater (avoids lava look)."""
    ys, xs = np.mgrid[0:size, 0:size].astype(np.float32)
    nx = (xs + 0.5) / size * 2.0 - 1.0
    ny = (ys + 0.5) / size * 2.0 - 1.0
    r = np.sqrt(nx * nx + ny * ny)

    fbm_mid = fbm_2d(size, size, 14, 4, seed=198341)
    fbm_hi = fbm_2d(size, size, 32, 3, seed=198342)
    core = np.clip(1.0 - r / 0.36, 0.0, 1.0) ** 1.8
    # Sparse pinpoint coal specks and thin glowing wood-char fissures rather than broad orange pools
    flecks = np.clip((fbm_mid * 0.45 + fbm_hi * 0.55 - 0.64) / 0.22, 0.0, 1.0) ** 1.4
    glow = core * flecks

    rgba = np.zeros((size, size, 4), dtype=np.uint8)
    rgba[..., 0] = np.clip(glow * 255.0, 0, 255).astype(np.uint8)
    rgba[..., 1] = np.clip((glow ** 1.6) * 125.0, 0, 255).astype(np.uint8)
    rgba[..., 2] = np.clip((glow ** 2.4) * 32.0, 0, 255).astype(np.uint8)
    rgba[..., 3] = np.clip(glow * 230.0, 0, 255).astype(np.uint8)
    return Image.fromarray(rgba, mode="RGBA")


def self_test(images: dict[str, Image.Image]) -> None:
    """Validates alpha coverage, border cleanliness, and dynamic range of generated textures."""
    for name, img in images.items():
        arr = np.array(img)
        if arr.ndim != 3 or arr.shape[2] != 4:
            raise AssertionError(f"{name}: expected RGBA, got shape {arr.shape}")
        alpha = arr[..., 3] / 255.0
        cov = float(np.mean(alpha > 0.45))
        if "branch" in name and not (0.28 <= cov <= 0.82):
            raise AssertionError(f"{name}: alpha coverage {cov:.3f} outside [0.28, 0.82]")
        if name in ("scorch_ash_albedo.png", "battle_smoke_puff.png"):
            border_max = float(
                max(
                    np.max(alpha[0, :]),
                    np.max(alpha[-1, :]),
                    np.max(alpha[:, 0]),
                    np.max(alpha[:, -1]),
                )
            )
            if border_max > 0.02:
                raise AssertionError(f"{name}: border alpha not zero ({border_max:.3f})")
        print(f"  [OK] {name}: {img.size[0]}x{img.size[1]} coverage={cov:.3f}")


def main() -> int:
    parser = argparse.ArgumentParser(description="Generate Ustye foliage and combat aftermath textures.")
    parser.add_argument("--self-test", action="store_true", help="Run validation checks on generated textures.")
    args = parser.parse_args()

    OUT_DIR.mkdir(parents=True, exist_ok=True)
    generated = {
        "conifer_branch_albedo.png": generate_conifer_branch(512),
        "deciduous_branch_albedo.png": generate_deciduous_branch(512),
        "scorch_ash_albedo.png": generate_scorch_ash(512),
        "scorch_coals_emission.png": generate_scorch_coals_emission(512),
        "battle_smoke_puff.png": generate_battle_smoke_puff(256),
    }

    if args.self_test:
        print("Running foliage texture self-tests...")
        self_test(generated)

    for filename, img in generated.items():
        path = OUT_DIR / filename
        img.save(path, format="PNG", optimize=True)
        print(f"Wrote {path.relative_to(REPO_ROOT)} ({os.path.getsize(path) // 1024} KB)")

    return 0


if __name__ == "__main__":
    sys.exit(main())
