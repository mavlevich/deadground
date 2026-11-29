#!/usr/bin/env python3
"""Deterministic seamless PBR texture generator for Soviet Series 1-464 panel buildings.

Generates reproducible 512x512 seamless albedo and tangent-space normal maps under
src/Game.Godot/Assets/Buildings/Panelka1464/Textures/:
  - concrete_panel_albedo.png  : weathered precast concrete aggregate, formwork grain, and rain wash
  - concrete_panel_normal.png  : tangent-space normal map for aggregate pores and concrete micro-relief
  - roof_tar_albedo.png        : Soviet ruberoid bitumen roofing felt with overlapping roll seams
  - roof_tar_normal.png        : tangent-space normal map for tar lap seams and mineral grit

Usage:
  python3 tools/building-textures/generate_panelka_textures.py
  python3 tools/building-textures/generate_panelka_textures.py --self-test
"""

from __future__ import annotations

import argparse
import os
import sys
from pathlib import Path

import numpy as np
from PIL import Image


REPO_ROOT = Path(__file__).resolve().parents[2]
OUT_DIR = REPO_ROOT / "src" / "Game.Godot" / "Assets" / "Buildings" / "Panelka1464" / "Textures"


def periodic_value_noise(size: int, grid_y: int, grid_x: int, seed: int) -> np.ndarray:
    """Strictly periodic 2D smooth value noise in [0, 1] with exact wraparound continuity."""
    rng = np.random.default_rng(seed)
    grid = rng.random((grid_y, grid_x), dtype=np.float32)

    ys = np.arange(size, dtype=np.float32) * (grid_y / float(size))
    xs = np.arange(size, dtype=np.float32) * (grid_x / float(size))
    yi = np.floor(ys).astype(np.int32)
    xi = np.floor(xs).astype(np.int32)
    y0 = yi % grid_y
    y1 = (yi + 1) % grid_y
    x0 = xi % grid_x
    x1 = (xi + 1) % grid_x

    fy = ys - yi
    fx = xs - xi
    fy = fy * fy * (3.0 - 2.0 * fy)
    fx = fx * fx * (3.0 - 2.0 * fx)

    v00 = grid[y0[:, None], x0[None, :]]
    v10 = grid[y0[:, None], x1[None, :]]
    v01 = grid[y1[:, None], x0[None, :]]
    v11 = grid[y1[:, None], x1[None, :]]

    top = v00 * (1.0 - fx[None, :]) + v10 * fx[None, :]
    bot = v01 * (1.0 - fx[None, :]) + v11 * fx[None, :]
    return top * (1.0 - fy[:, None]) + bot * fy[:, None]


def periodic_fbm(size: int, base_y: int, base_x: int, octaves: int, seed: int) -> np.ndarray:
    total = np.zeros((size, size), dtype=np.float32)
    amp = 0.5
    norm = 0.0
    for i in range(octaves):
        gy = base_y * (2 ** i)
        gx = base_x * (2 ** i)
        total += amp * periodic_value_noise(size, gy, gx, seed + i * 131)
        norm += amp
        amp *= 0.5
    return total / max(norm, 1e-6)


def height_to_normal(height: np.ndarray, strength: float) -> Image.Image:
    """Computes a seamless OpenGL tangent-space normal map from a periodic heightfield."""
    dx = (np.roll(height, -1, axis=1) - np.roll(height, 1, axis=1)) * 0.5 * strength
    dy = (np.roll(height, -1, axis=0) - np.roll(height, 1, axis=0)) * 0.5 * strength
    nx = -dx
    ny = -dy
    nz = np.ones_like(height, dtype=np.float32)
    inv_len = 1.0 / np.sqrt(nx * nx + ny * ny + nz * nz + 1e-12)
    nx *= inv_len
    ny *= inv_len
    nz *= inv_len

    rgb = np.zeros((height.shape[0], height.shape[1], 3), dtype=np.uint8)
    rgb[..., 0] = np.clip((nx * 0.5 + 0.5) * 255.0, 0, 255).astype(np.uint8)
    rgb[..., 1] = np.clip((ny * 0.5 + 0.5) * 255.0, 0, 255).astype(np.uint8)
    rgb[..., 2] = np.clip((nz * 0.5 + 0.5) * 255.0, 0, 255).astype(np.uint8)
    return Image.fromarray(rgb, mode="RGB")


def generate_concrete_panel(size: int = 512) -> tuple[Image.Image, Image.Image]:
    """Generates neutral-bright weathered Soviet precast concrete albedo and normal maps."""
    macro = periodic_fbm(size, 4, 4, octaves=4, seed=146401)
    medium = periodic_fbm(size, 16, 16, octaves=4, seed=146402)
    fine = periodic_fbm(size, 64, 64, octaves=3, seed=146403)
    # Anisotropic vertical rain-wash streaks typical of Soviet precast panels
    streaks = periodic_fbm(size, 4, 24, octaves=3, seed=146404)
    # Subtle horizontal formwork trowel bands
    formwork = periodic_fbm(size, 24, 6, octaves=2, seed=146405)
    # Sparse tiny precast air-bubble pits
    pits_raw = periodic_value_noise(size, 96, 96, seed=146406)
    pits = np.clip((pits_raw - 0.84) / 0.16, 0.0, 1.0) ** 1.8

    # Neutral high-key concrete luminance (~0.78-0.96) so vertex COLOR.rgb controls material hue cleanly
    lum = (
        0.84
        + (macro - 0.5) * 0.16
        + (medium - 0.5) * 0.12
        + (fine - 0.5) * 0.08
        - (streaks - 0.5) * 0.09
        + (formwork - 0.5) * 0.04
        - pits * 0.16
    )

    # Very subtle warm/cool mineral aggregate tinting
    warmth = (macro - 0.5) * 0.035 + (medium - 0.5) * 0.025
    r = np.clip(lum + warmth, 0.35, 0.98)
    g = np.clip(lum + warmth * 0.45, 0.35, 0.98)
    b = np.clip(lum - warmth * 0.85, 0.35, 0.98)

    albedo_arr = np.stack([r, g, b], axis=-1)
    albedo = Image.fromarray(np.clip(albedo_arr * 255.0, 0, 255).astype(np.uint8), mode="RGB")

    # Heightfield emphasizes aggregate grit, formwork ripple, and precast air pits
    height = (
        0.22 * macro
        + 0.32 * medium
        + 0.30 * fine
        + 0.10 * formwork
        - 0.28 * pits
    )
    normal = height_to_normal(height, strength=4.2)
    return albedo, normal


def generate_roof_tar(size: int = 512) -> tuple[Image.Image, Image.Image]:
    """Generates weathered Soviet ruberoid bitumen roofing felt with overlapping roll seams."""
    ys = np.arange(size, dtype=np.float32) / float(size)
    xs = np.arange(size, dtype=np.float32) / float(size)
    u, v = np.meshgrid(xs, ys)

    macro = periodic_fbm(size, 4, 4, octaves=4, seed=146411)
    grit = periodic_fbm(size, 48, 48, octaves=3, seed=146412)
    patches = periodic_fbm(size, 8, 8, octaves=3, seed=146413)

    # 4 overlapping ruberoid felt strips across tile with periodic lap ridge (exact wrap continuity)
    strip_phase = (u * 4.0) % 1.0
    lap_d = np.minimum(np.abs(strip_phase - 0.5), 1.0 - np.abs(strip_phase - 0.5))
    lap_ridge = np.exp(-((lap_d) / 0.016) ** 2)
    lap_tar = np.exp(-((lap_d) / 0.034) ** 2)
    # Transverse roll butt-joints staggered per strip and terminating cleanly on the vertical lap seams
    strip_id = np.floor(((u * 4.0) + 0.5) % 4.0)
    cross_phase = (v * 2.0 + strip_id * 0.37) % 1.0
    cross_d = np.minimum(np.abs(cross_phase - 0.5), 1.0 - np.abs(cross_phase - 0.5))
    cross_seam = np.exp(-((cross_d) / 0.014) ** 2)

    lum = (
        0.74
        + (macro - 0.5) * 0.22
        + (grit - 0.5) * 0.14
        - lap_tar * 0.18
        - cross_seam * 0.12
        + (patches - 0.5) * 0.10
    )
    r = np.clip(lum * 1.02, 0.28, 0.96)
    g = np.clip(lum * 1.00, 0.28, 0.96)
    b = np.clip(lum * 1.03, 0.28, 0.96)

    albedo_arr = np.stack([r, g, b], axis=-1)
    albedo = Image.fromarray(np.clip(albedo_arr * 255.0, 0, 255).astype(np.uint8), mode="RGB")

    height = 0.25 * macro + 0.40 * grit + 0.22 * lap_ridge + 0.10 * cross_seam
    normal = height_to_normal(height, strength=5.0)
    return albedo, normal


def self_test(images: dict[str, Image.Image]) -> None:
    """Checks wrap-edge continuity, normal map Z-positivity, and absence of degenerate pixels."""
    for name, img in images.items():
        arr = np.array(img, dtype=np.float32) / 255.0
        if arr.ndim != 3 or arr.shape[2] != 3:
            raise AssertionError(f"{name}: expected RGB image, got shape {arr.shape}")
        # Check periodic wrap continuity (opposite borders must match smoothly)
        edge_x = float(np.mean(np.abs(arr[:, 0, :] - arr[:, -1, :])))
        edge_y = float(np.mean(np.abs(arr[0, :, :] - arr[-1, :, :])))
        if edge_x > 0.04 or edge_y > 0.04:
            raise AssertionError(f"{name}: visible seam on wrap edge (dx={edge_x:.4f}, dy={edge_y:.4f})")
        if "normal" in name:
            min_z = float(np.min(arr[..., 2]))
            std_xy = float(np.std(arr[..., :2]))
            if min_z < 0.50:
                raise AssertionError(f"{name}: invalid tangent normal Z ({min_z:.3f})")
            if std_xy < 0.015:
                raise AssertionError(f"{name}: flat normal map (std={std_xy:.4f})")
        else:
            mean_v = float(np.mean(arr))
            min_v = float(np.min(arr))
            if not (0.55 <= mean_v <= 0.92) or min_v < 0.15:
                raise AssertionError(f"{name}: unexpected albedo range (mean={mean_v:.3f}, min={min_v:.3f})")
        print(f"  [OK] {name}: {img.size[0]}x{img.size[1]} seam_dx={edge_x:.4f} seam_dy={edge_y:.4f}")


def main() -> int:
    parser = argparse.ArgumentParser(description="Generate seamless PBR textures for Series 1-464 panelkas.")
    parser.add_argument("--self-test", action="store_true", help="Run seamlessness and quality checks.")
    args = parser.parse_args()

    OUT_DIR.mkdir(parents=True, exist_ok=True)
    conc_alb, conc_nrm = generate_concrete_panel(512)
    roof_alb, roof_nrm = generate_roof_tar(512)

    generated = {
        "concrete_panel_albedo.png": conc_alb,
        "concrete_panel_normal.png": conc_nrm,
        "roof_tar_albedo.png": roof_alb,
        "roof_tar_normal.png": roof_nrm,
    }

    if args.self_test:
        print("Running panelka PBR texture self-tests...")
        self_test(generated)

    for filename, img in generated.items():
        path = OUT_DIR / filename
        img.save(path, format="PNG", optimize=True)
        print(f"Wrote {path.relative_to(REPO_ROOT)} ({os.path.getsize(path) // 1024} KB)")

    return 0


if __name__ == "__main__":
    sys.exit(main())
