"""Blender 5.2+ high-detail PBR generator for the US Army M151A2 MUTT 4x4 recon jeep.

Builds three authored LOD GLB files (close, rts, distant) with packed procedural PBR
texture maps (Albedo, Tangent-Space Normal, ORM Occlusion/Roughness/Metallic), crisp
US Army stencil markings, bevel/subdivision-surface geometry, visible 4x4 coil-spring
suspension, 7.62mm M60 GPMG on an M4 pedestal, sculpted US Army driver and gunner crew,
and spinning wheel-motion meshes compatible with Dead Ground's UnitView shader.

Run via Blender headless:
  blender --background --python tools/model-authoring/build_m151a2.py
"""

from __future__ import annotations

import json
import math
import os
import sys
from pathlib import Path

import bmesh
import bpy
import numpy as np
from mathutils import Euler, Matrix, Vector

REPO_ROOT = Path(__file__).resolve().parents[2]
OUT_DIR = REPO_ROOT / "src" / "Game.Godot" / "Assets" / "Vehicles" / "M151A2"

# ---------------------------------------------------------------------------
# Authentic M151A2 MUTT Dimensions (meters)
# Blender axes: +X right, +Y forward, +Z up.
# glTF export_yup=True maps to Dead Ground: +X right, +Y up, -Z forward.
# ---------------------------------------------------------------------------
WHEEL_R = 0.375  # 7.00-16 NDCC tire radius (30 in diameter, bottom rests at Z = 0.0)
TIRE_W = 0.215
X_WHEEL = 0.690  # Wide 4x4 stance flush with fenders (track gauge = 1.38 m)
Y_FRONT = 1.060  # Front axle (dead-center inside 0.440 m front wheel arch)
Y_REAR = -1.045  # Rear axle (wheelbase = 2.105 m, dead-center inside 0.440 m rear wheel arch)

BODY_W = 1.620  # Half-width = 0.810 m
BODY_HW = BODY_W * 0.5
SILL_Z = 0.440  # Lower tub sill height
FLOOR_Z = 0.465
BELT_Z = 0.980  # Upper side tub rail height
HOOD_Z = 1.065  # Hood crown height
COWL_Y = 0.380  # Rear edge of hood / windshield base
NOSE_Y = 1.540  # Front grille plane
TAIL_Y = -1.535  # Rear body panel (leaves clean 5 cm rear corner skirt aft of centered rear arch)

TURRET_POS = Vector((0.0, -0.34, 1.40))  # Authentic TM 9-2320-218-10 M4 pedestal height (barrel Z=1.65 clears 1.57 m windshield)
GUN_PITCH_OFFSET = Vector((0.0, 0.0, 0.22))  # M142 cradle trunnion above TurretYaw
BARREL_RECOIL_OFFSET = Vector((0.0, 0.04, 0.03))
MUZZLE_OFFSET = Vector((0.0, 0.78, 0.0))

# Wrap period for UnitView track/wheel motion shader (exact integer multiples of circumference)
WHEEL_CIRCUMFERENCE = 2.0 * math.pi * WHEEL_R
TRACK_WRAP = round(1000.0 / WHEEL_CIRCUMFERENCE) * WHEEL_CIRCUMFERENCE


# ---------------------------------------------------------------------------
# Deterministic NumPy Noise & Procedural PBR Texture Generators
# ---------------------------------------------------------------------------


def _hash2(ix: np.ndarray, iy: np.ndarray, seed: int) -> np.ndarray:
    n = (ix * 374761393 + iy * 668265263 + seed * 1442695041) & 0xFFFFFFFF
    n = (n ^ (n >> 13)) * 1274126177 & 0xFFFFFFFF
    n = n ^ (n >> 16)
    return (n.astype(np.float32)) / 4294967295.0


def tileable_value_noise(size: int, period: int, seed: int) -> np.ndarray:
    """Smooth tileable 2D value noise in [0, 1] of shape (size, size)."""
    coords = np.linspace(0.0, period, size, endpoint=False, dtype=np.float32)
    gx, gy = np.meshgrid(coords, coords)
    ix = np.floor(gx).astype(np.int64)
    iy = np.floor(gy).astype(np.int64)
    fx = gx - ix
    fy = gy - iy
    ux = fx * fx * (3.0 - 2.0 * fx)
    uy = fy * fy * (3.0 - 2.0 * fy)

    ix0 = ix % period
    iy0 = iy % period
    ix1 = (ix0 + 1) % period
    iy1 = (iy0 + 1) % period

    n00 = _hash2(ix0, iy0, seed)
    n10 = _hash2(ix1, iy0, seed)
    n01 = _hash2(ix0, iy1, seed)
    n11 = _hash2(ix1, iy1, seed)

    nx0 = n00 * (1.0 - ux) + n10 * ux
    nx1 = n01 * (1.0 - ux) + n11 * ux
    return nx0 * (1.0 - uy) + nx1 * uy


def tileable_fbm(size: int, base_period: int, octaves: int, seed: int) -> np.ndarray:
    total = np.zeros((size, size), dtype=np.float32)
    amp = 0.5
    norm = 0.0
    period = base_period
    for i in range(octaves):
        total += amp * tileable_value_noise(size, period, seed + i * 97)
        norm += amp
        amp *= 0.5
        period *= 2
    return total / max(norm, 1e-6)


def smoothstep(edge0: float, edge1: float, x: np.ndarray) -> np.ndarray:
    t = np.clip((x - edge0) / max(edge1 - edge0, 1e-6), 0.0, 1.0)
    return t * t * (3.0 - 2.0 * t)


def height_to_normal(height: np.ndarray, strength: float = 2.5) -> np.ndarray:
    """Convert tileable scalar heightfield [0,1] into tangent-space OpenGL normal map RGB [0,1]."""
    dx = (np.roll(height, -1, axis=1) - np.roll(height, 1, axis=1)) * 0.5 * strength
    dy = (np.roll(height, -1, axis=0) - np.roll(height, 1, axis=0)) * 0.5 * strength
    nx = -dx
    ny = -dy
    nz = np.ones_like(height)
    inv_len = 1.0 / np.sqrt(nx * nx + ny * ny + nz * nz + 1e-8)
    rgb = np.stack(
        [
            nx * inv_len * 0.5 + 0.5,
            ny * inv_len * 0.5 + 0.5,
            nz * inv_len * 0.5 + 0.5,
        ],
        axis=-1,
    )
    return np.clip(rgb, 0.0, 1.0)


def make_packed_image(name: str, rgba: np.ndarray, colorspace: str = "sRGB") -> bpy.types.Image:
    """Create and pack a Blender image from a float32 (H, W, 4) array in [0, 1]."""
    h, w, _ = rgba.shape
    img = bpy.data.images.new(name=name, width=w, height=h, alpha=True, float_buffer=False)
    img.colorspace_settings.name = colorspace
    # Flip vertically so row 0 is top-left in conventional image coordinates
    flipped = np.ascontiguousarray(np.flipud(np.clip(rgba, 0.0, 1.0)), dtype=np.float32)
    img.pixels.foreach_set(flipped.ravel())
    img.pack()
    return img


def make_pbr_material(
    name: str,
    albedo_rgb: np.ndarray,
    normal_rgb: np.ndarray,
    orm_rgb: np.ndarray,
    normal_strength: float = 0.85,
    use_vcol: bool = True,
) -> bpy.types.Material:
    """Build a full glTF-exportable Principled BSDF PBR material with packed Albedo, Normal, and ORM maps."""
    mat = bpy.data.materials.new(name=name)
    mat.use_nodes = True
    nt = mat.node_tree
    nt.nodes.clear()

    out_node = nt.nodes.new("ShaderNodeOutputMaterial")
    out_node.location = (650, 0)

    bsdf = nt.nodes.new("ShaderNodeBsdfPrincipled")
    bsdf.location = (320, 0)
    nt.links.new(bsdf.outputs["BSDF"], out_node.inputs["Surface"])

    h, w, _ = albedo_rgb.shape
    albedo_rgba = np.concatenate([albedo_rgb, np.ones((h, w, 1), dtype=np.float32)], axis=-1)
    normal_rgba = np.concatenate([normal_rgb, np.ones((h, w, 1), dtype=np.float32)], axis=-1)
    orm_rgba = np.concatenate([orm_rgb, np.ones((h, w, 1), dtype=np.float32)], axis=-1)

    img_albedo = make_packed_image(f"{name}_Albedo", albedo_rgba, "sRGB")
    img_normal = make_packed_image(f"{name}_Normal", normal_rgba, "Non-Color")
    img_orm = make_packed_image(f"{name}_ORM", orm_rgba, "Non-Color")

    tex_albedo = nt.nodes.new("ShaderNodeTexImage")
    tex_albedo.image = img_albedo
    tex_albedo.location = (-360, 260)

    if use_vcol:
        vcol = nt.nodes.new("ShaderNodeVertexColor")
        vcol.layer_name = "Col"
        vcol.location = (-360, 520)

        mix_ao = nt.nodes.new("ShaderNodeMix")
        mix_ao.data_type = "RGBA"
        mix_ao.blend_type = "MULTIPLY"
        mix_ao.inputs["Factor"].default_value = 1.0
        mix_ao.location = (0, 320)
        nt.links.new(tex_albedo.outputs["Color"], mix_ao.inputs[6])
        nt.links.new(vcol.outputs["Color"], mix_ao.inputs[7])
        nt.links.new(mix_ao.outputs[2], bsdf.inputs["Base Color"])
    else:
        nt.links.new(tex_albedo.outputs["Color"], bsdf.inputs["Base Color"])

    tex_orm = nt.nodes.new("ShaderNodeTexImage")
    tex_orm.image = img_orm
    tex_orm.location = (-360, -40)

    sep = nt.nodes.new("ShaderNodeSeparateColor")
    sep.location = (-40, -40)
    nt.links.new(tex_orm.outputs["Color"], sep.inputs["Color"])
    # Standard glTF MetallicRoughness layout: G = Roughness, B = Metallic (R = AO)
    nt.links.new(sep.outputs["Green"], bsdf.inputs["Roughness"])
    nt.links.new(sep.outputs["Blue"], bsdf.inputs["Metallic"])

    tex_normal = nt.nodes.new("ShaderNodeTexImage")
    tex_normal.image = img_normal
    tex_normal.location = (-360, -340)

    norm_map = nt.nodes.new("ShaderNodeNormalMap")
    norm_map.inputs["Strength"].default_value = normal_strength
    norm_map.location = (0, -340)
    nt.links.new(tex_normal.outputs["Color"], norm_map.inputs["Color"])
    nt.links.new(norm_map.outputs["Normal"], bsdf.inputs["Normal"])

    return mat


def generate_armor_pbr_maps(size: int = 1024) -> tuple[np.ndarray, np.ndarray, np.ndarray]:
    """Generate Cold War US Army MERDC Winter Verdant 4-color CARC paint Albedo + Normal + ORM."""
    # 4-color MERDC Winter Verdant palette (Forest Green, Field Drab, Sand, Black)
    c_green = np.array([0.235, 0.278, 0.192], dtype=np.float32)
    c_drab = np.array([0.355, 0.298, 0.205], dtype=np.float32)
    c_sand = np.array([0.555, 0.482, 0.355], dtype=np.float32)
    c_black = np.array([0.095, 0.100, 0.092], dtype=np.float32)
    c_steel = np.array([0.460, 0.475, 0.485], dtype=np.float32)
    c_mud = np.array([0.270, 0.230, 0.165], dtype=np.float32)

    n1 = tileable_fbm(size, 3, 5, seed=101)
    n2 = tileable_fbm(size, 4, 5, seed=202)
    n3 = tileable_fbm(size, 5, 4, seed=303)
    mottle = tileable_fbm(size, 12, 4, seed=404)
    grain = tileable_fbm(size, 48, 3, seed=505)

    # Spray-painted MERDC masks
    m_drab = smoothstep(0.47, 0.505, n1)
    m_sand = smoothstep(0.65, 0.685, n2) * (1.0 - m_drab * 0.7)
    m_black = smoothstep(0.66, 0.695, n3) * (1.0 - m_sand)

    albedo = np.broadcast_to(c_green, (size, size, 3)).copy()
    albedo = albedo * (1.0 - m_drab[..., None]) + c_drab * m_drab[..., None]
    albedo = albedo * (1.0 - m_sand[..., None]) + c_sand * m_sand[..., None]
    albedo = albedo * (1.0 - m_black[..., None]) + c_black * m_black[..., None]

    # Paint mottle, sun fade variation, and subtle vertical rain streaks
    streak_h = tileable_fbm(size, 32, 3, seed=606)
    streak_v = tileable_value_noise(size, 4, seed=607)
    streaks = smoothstep(0.48, 0.76, streak_h * 0.7 + streak_v * 0.3) * 0.14
    albedo *= 0.90 + 0.20 * mottle[..., None] + (grain[..., None] - 0.5) * 0.06
    albedo *= 1.0 - streaks[..., None]

    # Stamped sheet-metal panel seams and spot-weld dimples
    u = np.linspace(0.0, 1.0, size, endpoint=False, dtype=np.float32)
    uu, vv = np.meshgrid(u, u)
    seam_u = np.minimum(np.abs(uu - 0.5), np.minimum(uu, 1.0 - uu))
    seam_v = np.minimum(np.abs(vv - 0.5), np.minimum(vv, 1.0 - vv))
    seam = np.maximum(
        1.0 - smoothstep(0.0015, 0.0045, seam_u),
        1.0 - smoothstep(0.0015, 0.0045, seam_v),
    )

    # Subtle spot-weld rivets flanking seams
    rivet_grid_u = np.abs(((uu * 32.0) % 1.0) - 0.5)
    rivet_grid_v = np.abs(((vv * 32.0) % 1.0) - 0.5)
    near_u = 1.0 - smoothstep(0.014, 0.020, np.abs(seam_u - 0.018))
    near_v = 1.0 - smoothstep(0.014, 0.020, np.abs(seam_v - 0.018))
    rivet_d = np.sqrt(rivet_grid_u**2 + rivet_grid_v**2)
    rivets = (1.0 - smoothstep(0.10, 0.18, rivet_d)) * np.maximum(near_u, near_v)

    # Chipped bare-steel edge wear right along seams and sparse scratches
    scratch_n = tileable_fbm(size, 24, 4, seed=707)
    chips = np.clip(
        seam * smoothstep(0.56, 0.72, scratch_n) * 0.85
        + smoothstep(0.84, 0.90, grain * 0.65 + scratch_n * 0.35) * 0.30,
        0.0,
        1.0,
    )

    # Subtle dry European road dust speckles
    dust = smoothstep(0.58, 0.82, tileable_fbm(size, 10, 4, seed=808)) * 0.24

    albedo *= 1.0 - seam[..., None] * 0.36
    albedo = albedo * (1.0 - dust[..., None]) + c_mud * dust[..., None]
    albedo = albedo * (1.0 - chips[..., None]) + c_steel * chips[..., None]

    # Heightfield -> Normal Map (sheet-metal subtle oil-canning + recessed seams + raised rivets + CARC grain)
    oil_can = tileable_fbm(size, 4, 3, seed=909) * 0.28
    height = (
        0.55
        + oil_can
        + grain * 0.18
        - seam * 0.42
        + rivets * 0.22
        - chips * 0.12
    )
    normal = height_to_normal(height, strength=3.4)

    # ORM (R=AO, G=Roughness, B=Metallic)
    ao = np.clip(1.0 - seam * 0.45 - streaks * 0.25, 0.35, 1.0)
    rough = np.clip(0.75 + (mottle - 0.5) * 0.14 + dust * 0.16 - chips * 0.38, 0.34, 0.95)
    metal = np.clip(chips * 0.82, 0.0, 0.85)
    orm = np.stack([ao, rough, metal], axis=-1)
    return np.clip(albedo, 0.0, 1.0), normal, orm


def generate_trim_pbr_maps(size: int = 512) -> tuple[np.ndarray, np.ndarray, np.ndarray]:
    """Generate weathered olive-drab hardware paint for ROPS, bumpers, frame, jerrycan, radio."""
    base = np.array([0.195, 0.228, 0.162], dtype=np.float32)
    steel = np.array([0.48, 0.49, 0.50], dtype=np.float32)
    mottle = tileable_fbm(size, 8, 4, seed=1101)
    grain = tileable_fbm(size, 32, 3, seed=1102)
    wear = smoothstep(0.76, 0.86, tileable_fbm(size, 14, 4, seed=1103))

    albedo = base * (0.86 + 0.28 * mottle[..., None])
    albedo = albedo * (1.0 - wear[..., None] * 0.55) + steel * (wear[..., None] * 0.55)
    normal = height_to_normal(0.5 + grain * 0.28 + mottle * 0.14 - wear * 0.16, strength=2.6)
    ao = np.clip(0.88 + 0.12 * mottle, 0.7, 1.0)
    rough = np.clip(0.68 + (grain - 0.5) * 0.14 - wear * 0.28, 0.34, 0.90)
    metal = np.clip(wear * 0.65, 0.0, 0.72)
    return np.clip(albedo, 0.0, 1.0), normal, np.stack([ao, rough, metal], axis=-1)


def generate_canvas_pbr_maps(size: int = 512) -> tuple[np.ndarray, np.ndarray, np.ndarray]:
    """Generate heavy military olive-khaki duck canvas with crisp basket-weave normal map."""
    base = np.array([0.395, 0.380, 0.275], dtype=np.float32)
    u = np.linspace(0.0, 1.0, size, endpoint=False, dtype=np.float32)
    uu, vv = np.meshgrid(u, u)
    # Cross-hatched heavy duck cloth weave
    warp = np.sin(uu * math.tau * 96.0)
    weft = np.sin(vv * math.tau * 96.0)
    weave = 0.5 + 0.25 * warp + 0.25 * weft
    wrinkle = tileable_fbm(size, 5, 4, seed=1201)
    dust = tileable_fbm(size, 10, 3, seed=1202)

    albedo = base * (0.82 + 0.26 * wrinkle[..., None] + (weave[..., None] - 0.5) * 0.10)
    albedo = albedo * 0.92 + np.array([0.46, 0.43, 0.34], dtype=np.float32) * (dust[..., None] * 0.12)
    normal = height_to_normal(0.5 + weave * 0.26 + wrinkle * 0.42, strength=3.8)
    ao = np.clip(0.80 + 0.20 * wrinkle, 0.65, 1.0)
    rough = np.clip(0.91 + (dust - 0.5) * 0.08, 0.85, 0.98)
    metal = np.zeros((size, size), dtype=np.float32)
    return np.clip(albedo, 0.0, 1.0), normal, np.stack([ao, rough, metal], axis=-1)


def generate_gunmetal_pbr_maps(size: int = 512) -> tuple[np.ndarray, np.ndarray, np.ndarray]:
    """Generate parkerized dark steel with machined grain and bright worn edges for M60 & suspension."""
    base = np.array([0.145, 0.155, 0.165], dtype=np.float32)
    bright = np.array([0.46, 0.48, 0.50], dtype=np.float32)
    brush = tileable_fbm(size, 16, 4, seed=1301)
    # Directional brushed steel grain along U
    u = np.linspace(0.0, 1.0, size, endpoint=False, dtype=np.float32)
    _, vv = np.meshgrid(u, u)
    machined = tileable_value_noise(size, 64, seed=1302) * 0.5 + np.sin(vv * math.tau * 80.0) * 0.15
    wear = smoothstep(0.68, 0.82, brush)

    albedo = base * (0.88 + 0.24 * brush[..., None])
    albedo = albedo * (1.0 - wear[..., None] * 0.45) + bright * (wear[..., None] * 0.45)
    normal = height_to_normal(0.5 + machined * 0.22 + brush * 0.14, strength=2.2)
    ao = np.clip(0.88 + 0.12 * brush, 0.72, 1.0)
    rough = np.clip(0.42 + (brush - 0.5) * 0.16 - wear * 0.12, 0.24, 0.58)
    metal = np.clip(0.82 + wear * 0.12, 0.74, 0.96)
    return np.clip(albedo, 0.0, 1.0), normal, np.stack([ao, rough, metal], axis=-1)


def generate_brass_pbr_maps(size: int = 256) -> tuple[np.ndarray, np.ndarray, np.ndarray]:
    """Generate warm satin cartridge brass for the M60 7.62mm NATO ammo belt."""
    base = np.array([0.78, 0.62, 0.24], dtype=np.float32)
    n = tileable_fbm(size, 8, 3, seed=1401)
    albedo = base * (0.90 + 0.18 * n[..., None])
    normal = height_to_normal(0.5 + n * 0.12, strength=1.2)
    ao = np.ones((size, size), dtype=np.float32)
    rough = np.clip(0.28 + (n - 0.5) * 0.10, 0.18, 0.42)
    metal = np.full((size, size), 0.92, dtype=np.float32)
    return np.clip(albedo, 0.0, 1.0), normal, np.stack([ao, rough, metal], axis=-1)


def generate_uniform_pbr_maps(size: int = 512) -> tuple[np.ndarray, np.ndarray, np.ndarray]:
    """Generate Cold War US Army ERDL/Woodland BDU twill fabric with cloth folds."""
    c_green = np.array([0.23, 0.28, 0.18], dtype=np.float32)
    c_brown = np.array([0.33, 0.26, 0.17], dtype=np.float32)
    c_tan = np.array([0.48, 0.42, 0.30], dtype=np.float32)
    c_dark = np.array([0.11, 0.12, 0.10], dtype=np.float32)

    n1 = tileable_fbm(size, 5, 4, seed=1501)
    n2 = tileable_fbm(size, 6, 4, seed=1502)
    n3 = tileable_fbm(size, 7, 4, seed=1503)
    fold = tileable_fbm(size, 4, 4, seed=1504)

    u = np.linspace(0.0, 1.0, size, endpoint=False, dtype=np.float32)
    uu, vv = np.meshgrid(u, u)
    twill = 0.5 + 0.25 * np.sin((uu + vv) * math.tau * 88.0)

    m_brown = smoothstep(0.46, 0.50, n1)
    m_tan = smoothstep(0.62, 0.66, n2) * (1.0 - m_brown * 0.6)
    m_dark = smoothstep(0.66, 0.70, n3)

    albedo = np.broadcast_to(c_green, (size, size, 3)).copy()
    albedo = albedo * (1.0 - m_brown[..., None]) + c_brown * m_brown[..., None]
    albedo = albedo * (1.0 - m_tan[..., None]) + c_tan * m_tan[..., None]
    albedo = albedo * (1.0 - m_dark[..., None]) + c_dark * m_dark[..., None]
    albedo *= 0.85 + 0.28 * fold[..., None]

    normal = height_to_normal(0.5 + fold * 0.45 + twill * 0.18, strength=3.4)
    ao = np.clip(0.80 + 0.20 * fold, 0.65, 1.0)
    rough = np.full((size, size), 0.91, dtype=np.float32)
    metal = np.zeros((size, size), dtype=np.float32)
    return np.clip(albedo, 0.0, 1.0), normal, np.stack([ao, rough, metal], axis=-1)


def generate_skin_pbr_maps(size: int = 256) -> tuple[np.ndarray, np.ndarray, np.ndarray]:
    """Generate realistic sun-tanned matte human skin."""
    base = np.array([0.62, 0.43, 0.32], dtype=np.float32)
    mottle = tileable_fbm(size, 6, 4, seed=1601)
    pores = tileable_fbm(size, 32, 3, seed=1602)
    albedo = base * (0.93 + 0.14 * mottle[..., None])
    normal = height_to_normal(0.5 + pores * 0.14 + mottle * 0.10, strength=1.4)
    ao = np.ones((size, size), dtype=np.float32)
    rough = np.clip(0.76 + (pores - 0.5) * 0.08, 0.68, 0.84)
    metal = np.zeros((size, size), dtype=np.float32)
    return np.clip(albedo, 0.0, 1.0), normal, np.stack([ao, rough, metal], axis=-1)


def generate_wood_pbr_maps(size: int = 256) -> tuple[np.ndarray, np.ndarray, np.ndarray]:
    """Generate weathered olive-stained military crate wood and oiled tool-handle grain."""
    c_light = np.array([0.33, 0.27, 0.18], dtype=np.float32)
    c_dark = np.array([0.22, 0.18, 0.12], dtype=np.float32)
    u = np.linspace(0.0, 1.0, size, endpoint=False, dtype=np.float32)
    uu, vv = np.meshgrid(u, u)
    warp = tileable_fbm(size, 6, 3, seed=1701)
    fine = tileable_fbm(size, 24, 3, seed=1702)
    rings = 0.5 + 0.5 * np.sin((vv * 10.0 + warp * 1.4) * math.tau)
    grain = rings * 0.45 + fine * 0.55
    albedo = c_dark * (1.0 - grain[..., None]) + c_light * grain[..., None]
    normal = height_to_normal(0.5 + grain * 0.22, strength=1.8)
    ao = np.clip(0.86 + 0.14 * grain, 0.72, 1.0)
    rough = np.clip(0.82 + (1.0 - grain) * 0.10, 0.72, 0.94)
    metal = np.zeros((size, size), dtype=np.float32)
    return np.clip(albedo, 0.0, 1.0), normal, np.stack([ao, rough, metal], axis=-1)


def generate_rubber_pbr_maps(size: int = 512) -> tuple[np.ndarray, np.ndarray, np.ndarray]:
    """Generate weathered vulcanized rubber with dust for spare tire, pads, boots, mudflaps."""
    c_rub = np.array([0.085, 0.088, 0.090], dtype=np.float32)
    c_dust = np.array([0.32, 0.28, 0.21], dtype=np.float32)
    n = tileable_fbm(size, 10, 4, seed=1801)
    grain = tileable_fbm(size, 36, 3, seed=1802)
    dust = smoothstep(0.52, 0.78, n) * 0.36
    albedo = c_rub * (1.0 - dust[..., None]) + c_dust * dust[..., None]
    normal = height_to_normal(0.5 + grain * 0.24 + n * 0.18, strength=2.8)
    ao = np.clip(0.82 + 0.18 * n, 0.65, 1.0)
    rough = np.clip(0.86 + dust * 0.10, 0.78, 0.96)
    metal = np.zeros((size, size), dtype=np.float32)
    return np.clip(albedo, 0.0, 1.0), normal, np.stack([ao, rough, metal], axis=-1)


def _draw_five_point_star(
    rgba: np.ndarray, cx: float, cy: float, r_outer: float, color: tuple[float, float, float, float]
) -> None:
    """Rasterize a crisp anti-aliased 5-point US Army star onto an RGBA float canvas."""
    h, w, _ = rgba.shape
    r_inner = r_outer * 0.381966
    pts = []
    for i in range(10):
        ang = -math.pi * 0.5 + i * math.pi / 5.0
        r = r_outer if i % 2 == 0 else r_inner
        pts.append((cx + r * math.cos(ang), cy + r * math.sin(ang)))

    x0 = max(0, int(cx - r_outer - 3))
    x1 = min(w, int(cx + r_outer + 4))
    y0 = max(0, int(cy - r_outer - 3))
    y1 = min(h, int(cy + r_outer + 4))
    yy, xx = np.mgrid[y0:y1, x0:x1].astype(np.float32)

    inside = np.zeros_like(xx, dtype=bool)
    n = len(pts)
    for i in range(n):
        px1, py1 = pts[i]
        px2, py2 = pts[(i + 1) % n]
        cond = ((py1 > yy) != (py2 > yy)) & (
            xx < (px2 - px1) * (yy - py1) / (py2 - py1 + 1e-9) + px1
        )
        inside ^= cond

    for c in range(4):
        rgba[y0:y1, x0:x1, c] = np.where(inside, color[c], rgba[y0:y1, x0:x1, c])


def _draw_disc(
    rgba: np.ndarray, cx: float, cy: float, radius: float, color: tuple[float, float, float, float]
) -> None:
    h, w, _ = rgba.shape
    x0 = max(0, int(cx - radius - 2))
    x1 = min(w, int(cx + radius + 3))
    y0 = max(0, int(cy - radius - 2))
    y1 = min(h, int(cy + radius + 3))
    yy, xx = np.mgrid[y0:y1, x0:x1].astype(np.float32)
    dist = np.sqrt((xx - cx) ** 2 + (yy - cy) ** 2)
    alpha = np.clip(radius - dist + 0.5, 0.0, 1.0) * color[3]
    for c in range(3):
        rgba[y0:y1, x0:x1, c] = rgba[y0:y1, x0:x1, c] * (1.0 - alpha) + color[c] * alpha
    rgba[y0:y1, x0:x1, 3] = np.maximum(rgba[y0:y1, x0:x1, 3], alpha)


# Compact 5x7 military stencil bitmap font for crisp bumper/hood markings
_FONT_5X7: dict[str, tuple[str, ...]] = {
    "A": ("01110", "10001", "10001", "11111", "10001", "10001", "10001"),
    "B": ("11110", "10001", "10001", "11110", "10001", "10001", "11110"),
    "C": ("01110", "10001", "10000", "10000", "10000", "10001", "01110"),
    "D": ("11110", "10001", "10001", "10001", "10001", "10001", "11110"),
    "I": ("11111", "00100", "00100", "00100", "00100", "00100", "11111"),
    "M": ("10001", "11011", "10101", "10001", "10001", "10001", "10001"),
    "R": ("11110", "10001", "10001", "11110", "10100", "10010", "10001"),
    "S": ("01111", "10000", "10000", "01110", "00001", "00001", "11110"),
    "U": ("10001", "10001", "10001", "10001", "10001", "10001", "01110"),
    "V": ("10001", "10001", "10001", "10001", "10001", "01010", "00100"),
    "Y": ("10001", "10001", "01010", "00100", "00100", "00100", "00100"),
    "0": ("01110", "10001", "10011", "10101", "11001", "10001", "01110"),
    "1": ("00100", "01100", "00100", "00100", "00100", "00100", "01110"),
    "2": ("01110", "10001", "00001", "00110", "01000", "10000", "11111"),
    "3": ("11110", "00001", "00001", "01110", "00001", "00001", "11110"),
    "4": ("00010", "00110", "01010", "10010", "11111", "00010", "00010"),
    "-": ("00000", "00000", "00000", "11111", "00000", "00000", "00000"),
    " ": ("00000", "00000", "00000", "00000", "00000", "00000", "00000"),
}


def _draw_stencil_text(
    rgba: np.ndarray,
    text: str,
    x0: int,
    y0: int,
    scale: int,
    color: tuple[float, float, float, float],
) -> None:
    cx = x0
    for ch in text:
        glyph = _FONT_5X7.get(ch, _FONT_5X7[" "])
        for ry, row in enumerate(glyph):
            for rx, bit in enumerate(row):
                if bit == "1":
                    px = cx + rx * scale
                    py = y0 + ry * scale
                    rgba[py : py + scale, px : px + scale, :] = color
        cx += 6 * scale


def make_markings_material() -> bpy.types.Material:
    """Create 1024x1024 weathered US Army stencil + NATO MLC 2 + dashboard gauge atlas."""
    size = 1024
    rgba = np.zeros((size, size, 4), dtype=np.float32)

    off_white = (0.78, 0.75, 0.66, 0.88)
    mlc_yellow = (0.82, 0.65, 0.14, 0.96)
    mlc_black = (0.07, 0.07, 0.07, 0.98)

    # Quadrant TL (u 0..0.5, v 0.5..1.0 in Blender -> rows 0..512, cols 0..512): US Army Star
    _draw_five_point_star(rgba, 256.0, 256.0, 210.0, off_white)

    # Quadrant TR (cols 512..1024, rows 0..512): Yellow NATO Bridge Class "2" Disc
    _draw_disc(rgba, 768.0, 256.0, 200.0, mlc_black)
    _draw_disc(rgba, 768.0, 256.0, 182.0, mlc_yellow)
    _draw_stencil_text(rgba, "2", 710, 162, 24, mlc_black)

    # Quadrant BL (cols 0..512, rows 512..768): "US ARMY" + "02B 4412"
    _draw_stencil_text(rgba, "US ARMY", 44, 548, 10, off_white)
    _draw_stencil_text(rgba, "02B 4412", 44, 650, 9, off_white)

    # Quadrant BL lower (cols 0..512, rows 768..1024): "3ID-CAV  A-12"
    _draw_stencil_text(rgba, "3ID-CAV", 36, 800, 10, off_white)
    _draw_stencil_text(rgba, "A-12", 140, 902, 10, off_white)

    # Quadrant BR (cols 512..1024, rows 512..1024): Dashboard gauge cluster (3 recessed dials)
    dial_centers = [(620, 768, 84), (795, 768, 62), (935, 768, 62)]
    for dx, dy, rad in dial_centers:
        _draw_disc(rgba, dx, dy, rad, (0.14, 0.15, 0.14, 1.0))
        _draw_disc(rgba, dx, dy, rad - 8, (0.04, 0.05, 0.04, 1.0))
        # Tick marks around upper arc
        for t in range(9):
            ang = math.radians(-210 + t * 30)
            tx = dx + (rad - 20) * math.cos(ang)
            ty = dy + (rad - 20) * math.sin(ang)
            _draw_disc(rgba, tx, ty, 3.8, (0.86, 0.85, 0.78, 1.0))
        # Gauge needle
        n_ang = math.radians(-130 if rad > 70 else -65)
        for step in range(4, rad - 22, 2):
            nx = dx + step * math.cos(n_ang)
            ny = dy + step * math.sin(n_ang)
            _draw_disc(rgba, nx, ny, 2.5, (0.92, 0.32, 0.18, 1.0))
        _draw_disc(rgba, dx, dy, 8.0, (0.28, 0.28, 0.28, 1.0))

    # Realistic stencil chipping/wear (preserve dashboard dials cleanly)
    chip_noise = tileable_fbm(size, 24, 4, seed=2025)
    chip_mask = smoothstep(0.66, 0.78, chip_noise)
    mask_region = np.ones((size, size), dtype=np.float32)
    mask_region[512:, 512:] = 0.0  # keep dashboard gauges intact
    rgba[:, :, 3] *= 1.0 - chip_mask * 0.45 * mask_region

    img = make_packed_image("M151_Markings_Atlas", rgba, "sRGB")

    mat = bpy.data.materials.new(name="M151_Markings")
    mat.use_nodes = True
    mat.blend_method = "BLEND"
    nt = mat.node_tree
    nt.nodes.clear()

    out = nt.nodes.new("ShaderNodeOutputMaterial")
    bsdf = nt.nodes.new("ShaderNodeBsdfPrincipled")
    bsdf.inputs["Roughness"].default_value = 0.82
    bsdf.inputs["Metallic"].default_value = 0.0

    tex = nt.nodes.new("ShaderNodeTexImage")
    tex.image = img
    nt.links.new(tex.outputs["Color"], bsdf.inputs["Base Color"])
    nt.links.new(tex.outputs["Alpha"], bsdf.inputs["Alpha"])
    nt.links.new(bsdf.outputs["BSDF"], out.inputs["Surface"])
    return mat


def make_windshield_glass_material(size: int = 512) -> bpy.types.Material:
    """Create laminated windshield glass with clean fan-shaped wiper sweep arcs and dusty road-film corners."""
    u = np.linspace(0.0, 1.0, size, endpoint=False, dtype=np.float32)
    v = np.linspace(0.0, 1.0, size, endpoint=False, dtype=np.float32)
    uu, vv = np.meshgrid(u, v)  # v=0 top, v=1 bottom in image array

    # Wiper pivot sits near top center (u=0.50, v=0.06) sweeping a clean lower fan across the glass
    du = uu - 0.50
    dv = vv - 0.06
    dist = np.sqrt(du * du + dv * dv)
    ang = np.degrees(np.arctan2(dv, du))  # 90 deg straight down

    in_radius = smoothstep(0.14, 0.17, dist) * (1.0 - smoothstep(0.74, 0.78, dist))
    in_angle = smoothstep(32.0, 38.0, ang) * (1.0 - smoothstep(142.0, 148.0, ang))
    wiper_clean = in_radius * in_angle

    dust_noise = tileable_fbm(size, 6, 4, seed=2101)
    edge_dirt = np.maximum(
        np.maximum(1.0 - smoothstep(0.0, 0.14, uu), 1.0 - smoothstep(0.0, 0.14, 1.0 - uu)),
        np.maximum(1.0 - smoothstep(0.0, 0.12, vv), 1.0 - smoothstep(0.0, 0.16, 1.0 - vv)),
    )
    dust_mask = np.clip((1.0 - wiper_clean) * (0.45 + 0.55 * dust_noise) + edge_dirt * 0.45, 0.0, 1.0)
    # Crisp wiper arc ridge line where dust piles up at outer sweep radius
    arc_line = (1.0 - smoothstep(0.0, 0.018, np.abs(dist - 0.76))) * in_angle * 0.55
    dust_mask = np.clip(dust_mask + arc_line, 0.0, 1.0)

    c_glass = np.array([0.42, 0.56, 0.54], dtype=np.float32)
    c_dust = np.array([0.52, 0.49, 0.41], dtype=np.float32)
    rgb = c_glass * (1.0 - dust_mask[..., None]) + c_dust * dust_mask[..., None]
    alpha = np.clip(0.16 + dust_mask * 0.28, 0.14, 0.52)

    rgba = np.concatenate([rgb, alpha[..., None]], axis=-1)
    img = make_packed_image("M151_WindshieldGlass_Atlas", rgba, "sRGB")

    mat = bpy.data.materials.new(name="M151_Glass_Optics")
    mat.use_nodes = True
    mat.blend_method = "BLEND"
    nt = mat.node_tree
    nt.nodes.clear()
    out = nt.nodes.new("ShaderNodeOutputMaterial")
    bsdf = nt.nodes.new("ShaderNodeBsdfPrincipled")
    bsdf.inputs["Roughness"].default_value = 0.09
    bsdf.inputs["Metallic"].default_value = 0.16
    tex = nt.nodes.new("ShaderNodeTexImage")
    tex.image = img
    nt.links.new(tex.outputs["Color"], bsdf.inputs["Base Color"])
    nt.links.new(tex.outputs["Alpha"], bsdf.inputs["Alpha"])
    nt.links.new(bsdf.outputs["BSDF"], out.inputs["Surface"])
    return mat


def make_optics_material(
    name: str,
    color: tuple[float, float, float],
    roughness: float = 0.10,
    metallic: float = 0.15,
    alpha: float = 1.0,
    emission: tuple[float, float, float] | None = None,
    emission_strength: float = 0.0,
) -> bpy.types.Material:
    mat = bpy.data.materials.new(name=name)
    mat.use_nodes = True
    if alpha < 0.99:
        mat.blend_method = "BLEND"
    nt = mat.node_tree
    nt.nodes.clear()
    out = nt.nodes.new("ShaderNodeOutputMaterial")
    bsdf = nt.nodes.new("ShaderNodeBsdfPrincipled")
    bsdf.inputs["Base Color"].default_value = (*color, 1.0)
    bsdf.inputs["Roughness"].default_value = roughness
    bsdf.inputs["Metallic"].default_value = metallic
    bsdf.inputs["Alpha"].default_value = alpha
    if emission is not None and emission_strength > 0.0:
        bsdf.inputs["Emission Color"].default_value = (*emission, 1.0)
        bsdf.inputs["Emission Strength"].default_value = emission_strength
    nt.links.new(bsdf.outputs["BSDF"], out.inputs["Surface"])
    return mat


def make_motion_material(name: str, hex_rgb: str, roughness: float, metallic: float = 0.0) -> bpy.types.Material:
    """Create a StandardMaterial3D-compatible material for *_Motion_* wheel meshes (converted by vehicle_import.gd)."""
    r = int(hex_rgb[0:2], 16) / 255.0
    g = int(hex_rgb[2:4], 16) / 255.0
    b = int(hex_rgb[4:6], 16) / 255.0
    # Convert sRGB hex to linear for Blender Principled BSDF
    lin = tuple(((c + 0.055) / 1.055) ** 2.4 if c > 0.04045 else c / 12.92 for c in (r, g, b))
    mat = bpy.data.materials.new(name=name)
    mat.use_nodes = True
    nt = mat.node_tree
    nt.nodes.clear()
    out = nt.nodes.new("ShaderNodeOutputMaterial")
    bsdf = nt.nodes.new("ShaderNodeBsdfPrincipled")
    bsdf.inputs["Base Color"].default_value = (*lin, 1.0)
    bsdf.inputs["Roughness"].default_value = roughness
    bsdf.inputs["Metallic"].default_value = metallic
    nt.links.new(bsdf.outputs["BSDF"], out.inputs["Surface"])
    return mat


# ---------------------------------------------------------------------------
# BMesh Geometry & UV / Modifier Helpers
# ---------------------------------------------------------------------------


def clear_scene() -> None:
    bpy.ops.wm.read_factory_settings(use_empty=True)


def create_empty(name: str, location=(0.0, 0.0, 0.0), parent=None) -> bpy.types.Object:
    obj = bpy.data.objects.new(name, None)
    obj.empty_display_type = "PLAIN_AXES"
    obj.location = Vector(location)
    bpy.context.scene.collection.objects.link(obj)
    if parent is not None:
        obj.parent = parent
    return obj


def apply_box_uvs(bm: bmesh.types.BMesh, scale: float = 0.85, cylindrical_z: bool = False) -> None:
    """Apply clean world-scale triplanar box (or seamless cylindrical for clothing) UVs onto a BMesh."""
    uv_layer = bm.loops.layers.uv.verify()
    if cylindrical_z:
        # Compute centroid so cylindrical wrap has zero sharp box-seam down center of torso/back
        if len(bm.verts) == 0:
            return
        cx = sum(v.co.x for v in bm.verts) / len(bm.verts)
        cy = sum(v.co.y for v in bm.verts) / len(bm.verts)
        for face in bm.faces:
            for loop in face.loops:
                co = loop.vert.co
                ang = math.atan2(co.y - cy, co.x - cx)
                u = (ang / math.tau + 0.5) * 1.45
                v = co.z * scale
                loop[uv_layer].uv = (u, v)
        return

    for face in bm.faces:
        n = face.normal
        ax, ay, az = abs(n.x), abs(n.y), abs(n.z)
        for loop in face.loops:
            co = loop.vert.co
            if az >= ax and az >= ay:
                u, v = co.x * scale, co.y * scale
            elif ax >= ay:
                u, v = co.y * scale, co.z * scale
            else:
                u, v = co.x * scale, co.z * scale
            loop[uv_layer].uv = (u, v)


def finalize_mesh(
    name: str,
    bm: bmesh.types.BMesh,
    mat: bpy.types.Material,
    parent: bpy.types.Object,
    bevel_width: float = 0.0,
    bevel_segments: int = 2,
    subsurf_levels: int = 0,
    smooth: bool = True,
    uv_scale: float = 0.85,
    auto_uv: bool = True,
    cylindrical_uv: bool = False,
    bake_vcol: bool = True,
    vcol_tint: tuple[float, float, float] = (1.0, 1.0, 1.0),
) -> bpy.types.Object:
    """Convert BMesh to Object with optional Bevel, SubSurf, Smooth normals, UVs, and Vertex AO."""
    bmesh.ops.recalc_face_normals(bm, faces=bm.faces)
    mesh = bpy.data.meshes.new(name)
    bm.to_mesh(mesh)
    bm.free()

    obj = bpy.data.objects.new(name, mesh)
    bpy.context.scene.collection.objects.link(obj)
    obj.parent = parent
    obj.data.materials.append(mat)

    if bevel_width > 0.0:
        mod = obj.modifiers.new("Bevel", "BEVEL")
        mod.width = bevel_width
        mod.segments = bevel_segments
        mod.limit_method = "ANGLE"
        mod.angle_limit = math.radians(32.0)
        mod.harden_normals = False

    if subsurf_levels > 0:
        mod = obj.modifiers.new("Subsurf", "SUBSURF")
        mod.levels = subsurf_levels
        mod.render_levels = subsurf_levels

    # Apply modifiers into concrete mesh geometry so UVs and Vertex AO bake cleanly
    if obj.modifiers:
        depsgraph = bpy.context.evaluated_depsgraph_get()
        eval_obj = obj.evaluated_get(depsgraph)
        new_mesh = bpy.data.meshes.new_from_object(eval_obj)
        new_mesh.materials.clear()
        new_mesh.materials.append(mat)
        obj.modifiers.clear()
        old_mesh = obj.data
        obj.data = new_mesh
        bpy.data.meshes.remove(old_mesh)

    # Re-generate clean UVs and triangulate after modifiers so MikkTSpace tangents export cleanly
    bm_post = bmesh.new()
    bm_post.from_mesh(obj.data)
    bmesh.ops.recalc_face_normals(bm_post, faces=bm_post.faces)
    if auto_uv:
        apply_box_uvs(bm_post, scale=uv_scale, cylindrical_z=cylindrical_uv)
    bmesh.ops.triangulate(bm_post, faces=bm_post.faces)
    bm_post.to_mesh(obj.data)
    bm_post.free()

    # Smooth shading with sharp-angle weighting
    if smooth:
        obj.data.polygons.foreach_set("use_smooth", [True] * len(obj.data.polygons))
    else:
        obj.data.polygons.foreach_set("use_smooth", [False] * len(obj.data.polygons))
    obj.data.update()

    if bake_vcol:
        bake_ao_and_dirt(obj, tint=vcol_tint)

    return obj


def bake_ao_and_dirt(
    obj: bpy.types.Object,
    tint: tuple[float, float, float] = (1.0, 1.0, 1.0),
    is_wheel: bool = False,
    wheel_center: Vector | None = None,
) -> None:
    """Vectorized NumPy bake of ambient occlusion (RGB) and lower-body mud/dirt mask (Alpha)."""
    mesh = obj.data
    n_verts = len(mesh.vertices)
    n_loops = len(mesh.loops)
    if n_verts == 0 or n_loops == 0:
        return
    if "Col" in mesh.color_attributes:
        col_attr = mesh.color_attributes["Col"]
    else:
        col_attr = mesh.color_attributes.new(name="Col", type="BYTE_COLOR", domain="CORNER")

    co = np.empty(n_verts * 3, dtype=np.float32)
    no = np.empty(n_verts * 3, dtype=np.float32)
    mesh.vertices.foreach_get("co", co)
    mesh.vertices.foreach_get("normal", no)
    co = co.reshape((n_verts, 3))
    no = no.reshape((n_verts, 3))

    mw = np.array(obj.matrix_world, dtype=np.float32)
    nm = np.array(obj.matrix_world.to_3x3().inverted_safe().transposed(), dtype=np.float32)
    wp = co @ mw[:3, :3].T + mw[:3, 3]
    wn = no @ nm.T
    wn_len = np.linalg.norm(wn, axis=1, keepdims=True)
    wn = wn / np.maximum(wn_len, 1e-6)

    wx, wy, wz = wp[:, 0], wp[:, 1], wp[:, 2]
    wnz = wn[:, 2]

    ground_ao = np.clip(0.36 + (wz / 0.85) * 0.64, 0.32, 1.0)
    sky_ao = 0.72 + 0.28 * np.maximum(-0.2, wnz)
    cavity = np.ones(n_verts, dtype=np.float32)

    in_cab = (np.abs(wx) < 0.62) & (wy > -1.35) & (wy < 0.40) & (wz > 0.45) & (wz < 0.96)
    cavity = np.where(in_cab, 0.68 + 0.32 * np.clip((wz - 0.45) / 0.50, 0.0, 1.0), cavity)

    for axle_y in (Y_FRONT, Y_REAR):
        in_well = (np.abs(wx) > 0.42) & (((wy - axle_y) ** 2 + (wz - WHEEL_R) ** 2) < 0.26) & (wnz < 0.35)
        cavity = np.where(in_well, np.minimum(cavity, 0.55), cavity)

    ao = np.clip(ground_ao * sky_ao * cavity, 0.34, 1.0)
    dirt = np.clip((0.76 - wz) / 0.55, 0.0, 1.0) * np.where(wnz < 0.5, 0.72, 0.35)

    v_rgba = np.empty((n_verts, 4), dtype=np.float32)
    v_rgba[:, 0] = np.clip(ao * tint[0], 0.0, 1.0)
    v_rgba[:, 1] = np.clip(ao * tint[1], 0.0, 1.0)
    v_rgba[:, 2] = np.clip(ao * tint[2], 0.0, 1.0)
    v_rgba[:, 3] = dirt

    loop_vi = np.empty(n_loops, dtype=np.int32)
    mesh.loops.foreach_get("vertex_index", loop_vi)
    col_attr.data.foreach_set("color", v_rgba[loop_vi].ravel())


def bm_add_box(bm: bmesh.types.BMesh, center, size, rot_euler=(0.0, 0.0, 0.0)) -> list[bmesh.types.BMVert]:
    """Add an oriented box into bm and return its newly created vertices."""
    before = set(bm.verts)
    res = bmesh.ops.create_cube(bm, size=1.0)
    verts = res["verts"]
    sx, sy, sz = size
    mat = (
        Matrix.Translation(Vector(center))
        @ Euler(rot_euler, "XYZ").to_matrix().to_4x4()
        @ Matrix.Diagonal((sx, sy, sz, 1.0))
    )
    bmesh.ops.transform(bm, matrix=mat, verts=verts)
    return [v for v in bm.verts if v not in before]


def bm_add_cyl(
    bm: bmesh.types.BMesh,
    p0,
    p1,
    r0: float,
    r1: float | None = None,
    segments: int = 16,
    cap_ends: bool = True,
) -> list[bmesh.types.BMVert]:
    """Add a cylinder or tapered cone connecting 3D points p0 -> p1."""
    v0 = Vector(p0)
    v1 = Vector(p1)
    axis = v1 - v0
    length = axis.length
    if length < 1e-6:
        return []
    if r1 is None:
        r1 = r0
    res = bmesh.ops.create_cone(
        bm,
        cap_ends=cap_ends,
        cap_tris=False,
        segments=segments,
        radius1=r0,
        radius2=r1,
        depth=length,
    )
    verts = res["verts"]
    quat = Vector((0.0, 0.0, 1.0)).rotation_difference(axis.normalized())
    mid = (v0 + v1) * 0.5
    mat = Matrix.Translation(mid) @ quat.to_matrix().to_4x4()
    bmesh.ops.transform(bm, matrix=mat, verts=verts)
    return verts


def bm_add_tube_path(
    bm: bmesh.types.BMesh,
    points: list[Vector],
    radius: float,
    segments: int = 12,
    closed: bool = False,
    cap_ends: bool = True,
) -> None:
    """Sweep a smooth continuous circular tube along a 3D polyline (rounded elbows, zero gaps)."""
    pts = [Vector(p) for p in points]
    n_pts = len(pts)
    if n_pts < 2:
        return

    rings: list[list[bmesh.types.BMVert]] = []
    prev_n = None
    for i, p in enumerate(pts):
        if closed:
            t_prev = (p - pts[(i - 1) % n_pts]).normalized()
            t_next = (pts[(i + 1) % n_pts]).normalized()
            tangent = (t_prev + t_next).normalized()
        elif i == 0:
            tangent = (pts[1] - pts[0]).normalized()
        elif i == n_pts - 1:
            tangent = (pts[-1] - pts[-2]).normalized()
        else:
            t_prev = (p - pts[i - 1]).normalized()
            t_next = (pts[i + 1] - p).normalized()
            tangent = (t_prev + t_next).normalized()
            if tangent.length < 1e-5:
                tangent = t_next

        if prev_n is None:
            ref = Vector((0.0, 0.0, 1.0)) if abs(tangent.z) < 0.92 else Vector((1.0, 0.0, 0.0))
            n_vec = tangent.cross(ref).normalized()
        else:
            # Parallel transport frame to prevent twist
            n_vec = prev_n - tangent * prev_n.dot(tangent)
            if n_vec.length < 1e-5:
                ref = Vector((0.0, 0.0, 1.0)) if abs(tangent.z) < 0.92 else Vector((1.0, 0.0, 0.0))
                n_vec = tangent.cross(ref).normalized()
            else:
                n_vec.normalize()
        b_vec = tangent.cross(n_vec).normalized()
        prev_n = n_vec

        ring = []
        for s in range(segments):
            ang = math.tau * s / segments
            offset = (n_vec * math.cos(ang) + b_vec * math.sin(ang)) * radius
            ring.append(bm.verts.new(p + offset))
        rings.append(ring)

    ring_count = len(rings)
    last_i = ring_count if closed else ring_count - 1
    for i in range(last_i):
        r0 = rings[i]
        r1 = rings[(i + 1) % ring_count]
        for s in range(segments):
            s_next = (s + 1) % segments
            bm.faces.new((r0[s], r0[s_next], r1[s_next], r1[s]))

    if not closed and cap_ends:
        bm.faces.new(list(reversed(rings[0])))
        bm.faces.new(rings[-1])


def bm_add_sphere(bm: bmesh.types.BMesh, center, scale_xyz, u_segs: int = 14, v_segs: int = 10) -> None:
    res = bmesh.ops.create_uvsphere(bm, u_segments=u_segs, v_segments=v_segs, radius=1.0)
    verts = res["verts"]
    sx, sy, sz = scale_xyz
    mat = Matrix.Translation(Vector(center)) @ Matrix.Diagonal((sx, sy, sz, 1.0))
    bmesh.ops.transform(bm, matrix=mat, verts=verts)


def bm_add_capsule(
    bm: bmesh.types.BMesh,
    p0,
    p1,
    r0: float,
    r1: float | None = None,
    segments: int = 12,
    rings: int = 4,
) -> None:
    """Add an organic tapered limb/capsule between p0 and p1 for smooth SubD crew modeling."""
    v0 = Vector(p0)
    v1 = Vector(p1)
    if r1 is None:
        r1 = r0
    axis = v1 - v0
    length = axis.length
    if length < 1e-5:
        return
    t = axis.normalized()
    ref = Vector((0.0, 0.0, 1.0)) if abs(t.z) < 0.9 else Vector((1.0, 0.0, 0.0))
    n = t.cross(ref).normalized()
    b = t.cross(n).normalized()

    # Build rings from hemispherical start cap -> mid body -> hemispherical end cap
    profile: list[tuple[float, float]] = []
    for k in range(1, rings):
        ang = math.pi * 0.5 * (k / rings)
        profile.append((-r0 * math.cos(ang), r0 * math.sin(ang)))
    profile.append((0.0, r0))
    profile.append((length * 0.5, (r0 + r1) * 0.52))
    profile.append((length, r1))
    for k in range(1, rings):
        ang = math.pi * 0.5 * (k / rings)
        profile.append((length + r1 * math.sin(ang), r1 * math.cos(ang)))

    v_start = bm.verts.new(v0 - t * r0)
    v_end = bm.verts.new(v1 + t * r1)
    v_rings = []
    for dist, rad in profile:
        center = v0 + t * dist
        ring = []
        for s in range(segments):
            ang = math.tau * s / segments
            ring.append(bm.verts.new(center + (n * math.cos(ang) + b * math.sin(ang)) * rad))
        v_rings.append(ring)

    for s in range(segments):
        s_next = (s + 1) % segments
        bm.faces.new((v_start, v_rings[0][s_next], v_rings[0][s]))
    for i in range(len(v_rings) - 1):
        r_a = v_rings[i]
        r_b = v_rings[i + 1]
        for s in range(segments):
            s_next = (s + 1) % segments
            bm.faces.new((r_a[s], r_a[s_next], r_b[s_next], r_b[s]))
    for s in range(segments):
        s_next = (s + 1) % segments
        bm.faces.new((v_rings[-1][s], v_rings[-1][s_next], v_end))


def bm_add_extruded_profile_x(
    bm: bmesh.types.BMesh,
    yz_loop: list[tuple[float, float]],
    x0: float,
    x1: float,
) -> None:
    """Extrude a 2D (y, z) polygon profile along X from x0 to x1."""
    if x1 < x0:
        x0, x1 = x1, x0
    ring0 = [bm.verts.new((x0, y, z)) for (y, z) in yz_loop]
    ring1 = [bm.verts.new((x1, y, z)) for (y, z) in yz_loop]
    n = len(yz_loop)
    bm.faces.new(list(reversed(ring0)))
    bm.faces.new(ring1)
    for i in range(n):
        j = (i + 1) % n
        bm.faces.new((ring0[i], ring0[j], ring1[j], ring1[i]))


def bm_add_helical_spring(
    bm: bmesh.types.BMesh,
    center_xy: tuple[float, float],
    z0: float,
    z1: float,
    coil_radius: float,
    wire_radius: float,
    turns: float = 5.5,
    steps_per_turn: int = 12,
    tube_segs: int = 6,
) -> None:
    """Build a genuine 3D helical suspension coil spring."""
    cx, cy = center_xy
    total_steps = max(8, int(turns * steps_per_turn))
    pts = []
    for i in range(total_steps + 1):
        t = i / total_steps
        ang = t * turns * math.tau
        pts.append(
            Vector(
                (
                    cx + coil_radius * math.cos(ang),
                    cy + coil_radius * math.sin(ang),
                    z0 + (z1 - z0) * t,
                )
            )
        )
    bm_add_tube_path(bm, pts, wire_radius, segments=tube_segs, closed=False, cap_ends=True)


def bm_add_decal_quad(
    bm: bmesh.types.BMesh,
    corners: tuple[Vector, Vector, Vector, Vector],
    uv_rect: tuple[float, float, float, float],
) -> None:
    """Add a single UV-mapped stencil decal quad (u0, v0, u1, v1 in Blender bottom-left UV space)."""
    uv_layer = bm.loops.layers.uv.verify()
    verts = [bm.verts.new(c) for c in corners]
    face = bm.faces.new(verts)
    u0, v0, u1, v1 = uv_rect
    uvs = [(u0, v0), (u1, v0), (u1, v1), (u0, v1)]
    for loop, uv in zip(face.loops, uvs):
        loop[uv_layer].uv = uv


# ---------------------------------------------------------------------------
# High-Detail Sub-Assemblies
# ---------------------------------------------------------------------------


def build_body_tub_and_hood(hull_parent: bpy.types.Object, mats: dict, lod: int) -> None:
    """Build the sculpted open M151A2 tub, scalloped side doorways, crowned hood, fenders, and 5-slat grille."""
    bev = 0.014 if lod == 0 else 0.0
    bseg = 2 if lod == 0 else 1

    # 1. Main Armor Body Tub (open-top with scalloped side walls and wheel arch cutouts)
    bm_armor = bmesh.new()

    # Lower floorpan split cleanly into main cabin floor (between axles) + narrow rear cargo bed (100% clear of rear tires!)
    bm_add_box(bm_armor, (0.0, -0.10, FLOOR_Z - 0.025), (BODY_W - 0.08, 1.00, 0.055))
    bm_add_box(bm_armor, (0.0, -1.06, FLOOR_Z - 0.025), (0.98, 0.94, 0.055))
    # Ribbed floorboard strips (LOD 0/1)
    if lod <= 1:
        for rx in (-0.52, -0.34, 0.34, 0.52):
            bm_add_box(bm_armor, (rx, -0.22, FLOOR_Z + 0.008), (0.032, 1.35, 0.014))
    # Central transmission tunnel hump
    bm_add_box(bm_armor, (0.0, 0.05, FLOOR_Z + 0.09), (0.28, 0.92, 0.17))

    # Firewall bulkhead separating engine bay from open cab
    bm_add_box(bm_armor, (0.0, COWL_Y + 0.03, 0.77), (BODY_W - 0.04, 0.08, 0.62))
    # Cowl top deck (sloping slightly toward windshield)
    bm_add_box(bm_armor, (0.0, COWL_Y - 0.03, 1.045), (BODY_W - 0.02, 0.18, 0.06))
    # Cowl vent hatch in center
    if lod <= 1:
        bm_add_box(bm_armor, (0.0, COWL_Y + 0.01, 1.080), (0.34, 0.11, 0.018))

    # Double-walled sculpted side panels built strictly from convex quads/blocks (zero concave arch bridging!)
    wall_t = 0.065
    for side in (-1.0, 1.0):
        x_in = side * (BODY_HW - wall_t)
        x_out = side * BODY_HW

        # 1) Forward cowl cheek pillar (y: +0.42 down to +0.20)
        bm_add_extruded_profile_x(
            bm_armor,
            [(0.42, 0.44), (0.42, 1.04), (0.28, 1.03), (0.16, 0.74), (0.16, 0.44)],
            x_in,
            x_out,
        )
        # 2) Lower scalloped doorway sill (y: +0.16 to -0.34, concave curve built as convex trapezoidal strips)
        door_sill_pts = [
            (0.16, 0.74),
            (0.08, 0.69),
            (-0.04, 0.665),
            (-0.20, 0.665),
            (-0.30, 0.71),
            (-0.38, 0.82),
            (-0.46, 0.95),
            (-0.52, 0.99),
        ]
        for k in range(len(door_sill_pts) - 1):
            y0, z0 = door_sill_pts[k]
            y1, z1 = door_sill_pts[k + 1]
            bm_add_extruded_profile_x(bm_armor, [(y0, 0.44), (y0, z0), (y1, z1), (y1, 0.44)], x_in, x_out)

        # 3) Rear quarter forward of rear wheel arch (y: -0.52 to -0.605, exact front tangent of centered rear arch)
        arch_r = 0.440
        arch_cz = WHEEL_R + 0.045
        arch_y_front = Y_REAR + arch_r  # -0.605
        arch_y_rear = Y_REAR - arch_r  # -1.485 (5 cm clean skirt before TAIL_Y = -1.535!)
        bm_add_extruded_profile_x(
            bm_armor,
            [(-0.52, 0.44), (-0.52, 0.99), (arch_y_front, 0.99), (arch_y_front, 0.44)],
            x_in,
            x_out,
        )
        # 4) Symmetrical rear wheel arch dead-centered on (Y_REAR, WHEEL_R + 0.045) with zero clamping!
        arch_steps = 14 if lod == 0 else 8
        arch_inner = []
        for k in range(arch_steps + 1):
            ang = math.radians(k * (180.0 / arch_steps))
            ay = Y_REAR + arch_r * math.cos(ang)
            az = max(0.44, arch_cz + arch_r * math.sin(ang))
            arch_inner.append((ay, az))
        for k in range(arch_steps):
            y0, z0 = arch_inner[k]
            y1, z1 = arch_inner[k + 1]
            bm_add_extruded_profile_x(
                bm_armor,
                [(y0, z0), (y0, 0.99), (y1, 0.99), (y1, z1)],
                x_in,
                x_out,
            )
        # 5) Rearmost tail skirt aft of centered rear wheel arch (arch_y_rear -1.485 to TAIL_Y -1.535)
        bm_add_extruded_profile_x(
            bm_armor,
            [(arch_y_rear, 0.44), (arch_y_rear, 0.99), (TAIL_Y, 0.99), (TAIL_Y, 0.44)],
            x_in,
            x_out,
        )

        # Rolled outer wheel-arch flare lip around rear tire cutout
        if lod <= 1:
            arch_pts = [Vector((side * (BODY_HW + 0.015), ay, az)) for (ay, az) in arch_inner]
            bm_add_tube_path(bm_armor, arch_pts, 0.018, segments=8 if lod == 0 else 6, closed=False)

        # Rolled doorway sill molding along scalloped opening
        if lod == 0:
            door_lip = [Vector((side * (BODY_HW - 0.032), y, z)) for (y, z) in [(0.28, 1.03)] + door_sill_pts]
            bm_add_tube_path(bm_armor, door_lip, 0.018, segments=8, closed=False)

        # True hollow inner rear wheelhouse tub: strictly INSIDE (X<=0.50) and ABOVE (Z>=0.875) the centered rear tire!
        bm_add_box(bm_armor, (side * 0.50, Y_REAR, 0.66), (0.045, 0.92, 0.44))  # Inner vertical wall
        bm_add_box(bm_armor, (side * 0.64, Y_REAR, 0.88), (0.30, 0.92, 0.045))  # Top flat shelf above wheel well
        bm_add_box(bm_armor, (side * 0.64, arch_y_front + 0.015, 0.66), (0.30, 0.045, 0.44))  # Front splash bulkhead

        # Horizontal stamped body swage crease rib along lower flank (stops cleanly before rear wheel arch!)
        if lod <= 1:
            bm_add_box(bm_armor, (side * (BODY_HW + 0.008), -0.09, 0.54), (0.016, 0.96, 0.024))

    # Rear tailgate bulkhead panel (with subtle recessed stamp)
    bm_add_box(bm_armor, (0.0, TAIL_Y + 0.03, 0.715), (BODY_W - 0.02, 0.065, 0.55))

    # Engine compartment side aprons (narrower than fenders, connecting cowl to grille)
    engine_hw = 0.44
    for side in (-1.0, 1.0):
        bm_add_box(bm_armor, (side * (engine_hw - 0.02), 0.96, 0.78), (0.045, 1.14, 0.48))
        # Iconic M151A2 side hood louver vents (recessed angled slats positioned cleanly below hood stencil)
        if lod <= 1:
            n_slats = 7 if lod == 0 else 4
            for k in range(n_slats):
                sy = 0.62 + k * (0.48 / max(1, n_slats - 1))
                bm_add_box(
                    bm_armor,
                    (side * (engine_hw + 0.008), sy, 0.805),
                    (0.020, 0.024, 0.105),
                    rot_euler=(0.0, side * 0.12, 0.25 * side),
                )

    # Sculpted Front Fenders: symmetrical 0.440 m wheel arch DEAD-CENTERED on Y_FRONT = +1.060!
    f_steps = 10 if lod == 0 else 6
    f_arch_r = 0.440
    f_arch_cz = WHEEL_R + 0.045
    fender_arch = []
    fender_top = []
    for k in range(f_steps + 1):
        # Go from rear of front arch (165 deg -> y=0.635, z=0.53) over top to front of arch (20 deg -> y=1.473, z=0.57)
        ang = math.radians(165.0 - k * (145.0 / f_steps))
        ay = Y_FRONT + f_arch_r * math.cos(ang)
        az = max(0.54, f_arch_cz + f_arch_r * math.sin(ang))
        fender_arch.append((ay, az))
        t = k / f_steps
        ty = 0.62 + (1.53 - 0.62) * t
        # Classic flat-top M151A2 fender curving down cleanly at front corner
        tz = 0.935 if t < 0.72 else (0.935 - (t - 0.72) / 0.28 * 0.165)
        fender_top.append((ty, tz))
    for side in (-1.0, 1.0):
        x0, x1 = side * 0.42, side * (BODY_HW + 0.01)
        # Rear vertical fender apron connecting cowl (+0.42) to rear edge of centered front wheel arch
        bm_add_extruded_profile_x(
            bm_armor,
            [(0.42, 0.44), (0.42, 0.935), (fender_top[0][0], fender_top[0][1]), (fender_arch[0][0], fender_arch[0][1])],
            x0,
            x1,
        )
        # Symmetrical convex upper arch segments around front wheel
        for k in range(f_steps):
            ay0, az0 = fender_arch[k]
            ay1, az1 = fender_arch[k + 1]
            ty0, tz0 = fender_top[k]
            ty1, tz1 = fender_top[k + 1]
            bm_add_extruded_profile_x(bm_armor, [(ay0, az0), (ty0, tz0), (ty1, tz1), (ay1, az1)], x0, x1)
        # Clean vertical front nose valance ahead of front wheel
        bm_add_extruded_profile_x(
            bm_armor,
            [(fender_arch[-1][0], fender_arch[-1][1]), (fender_top[-1][0], fender_top[-1][1]), (1.54, 0.65)],
            x0,
            x1,
        )
        # Rolled front fender edge lip
        if lod == 0:
            fl_pts = [Vector((side * (BODY_HW + 0.012), y, z)) for (y, z) in fender_arch]
            bm_add_tube_path(bm_armor, fl_pts, 0.016, segments=8, closed=False)

    # Iconic Crowned M151A2 Hood as its own clean beveled mesh (razor-crisp front nose edge, zero bevel wave!)
    bm_hood = bmesh.new()
    hood_y0, hood_y1 = COWL_Y + 0.01, NOSE_Y + 0.02
    hood_segs_y = 6 if lod == 0 else 3
    hood_rings = []
    for iy in range(hood_segs_y + 1):
        t = iy / hood_segs_y
        y = hood_y0 + (hood_y1 - hood_y0) * t
        hw = 0.465 - 0.038 * t
        z_side = 1.028 - 0.042 * t
        z_mid = 1.062 - 0.046 * t
        z_crown = 1.076 - 0.048 * t
        ring = [
            bm_hood.verts.new((-hw, y, z_side - 0.064)),
            bm_hood.verts.new((-hw, y, z_side)),
            bm_hood.verts.new((-hw * 0.48, y, z_mid)),
            bm_hood.verts.new((0.0, y, z_crown)),
            bm_hood.verts.new((hw * 0.48, y, z_mid)),
            bm_hood.verts.new((hw, y, z_side)),
            bm_hood.verts.new((hw, y, z_side - 0.064)),
        ]
        hood_rings.append(ring)
    for iy in range(hood_segs_y):
        r0 = hood_rings[iy]
        r1 = hood_rings[iy + 1]
        for k in range(len(r0)):
            kn = (k + 1) % len(r0)
            bm_hood.faces.new((r0[k], r0[kn], r1[kn], r1[k]))
    bm_hood.faces.new(list(reversed(hood_rings[0])))
    bm_hood.faces.new(hood_rings[-1])
    finalize_mesh(
        "Hull_Hood",
        bm_hood,
        mats["armor"],
        hull_parent,
        bevel_width=0.008 if lod == 0 else 0.0,
        bevel_segments=2,
        smooth=True,
        uv_scale=0.68,
    )

    # Iconic M151A2 Horizontal 5-Slat Front Grille Surround (the defining M151 visual difference vs Jeep CJ!)
    # Upper and lower grille headers + left/right headlight bezels
    bm_add_box(bm_armor, (0.0, NOSE_Y - 0.02, 0.995), (0.86, 0.075, 0.065))
    bm_add_box(bm_armor, (0.0, NOSE_Y - 0.02, 0.565), (0.86, 0.075, 0.075))
    for side in (-1.0, 1.0):
        bm_add_box(bm_armor, (side * 0.365, NOSE_Y - 0.02, 0.78), (0.145, 0.075, 0.40))
    # 5 horizontal steel grille slats across the recessed radiator opening!
    for k in range(5):
        sz = 0.635 + k * 0.072
        bm_add_box(bm_armor, (0.0, NOSE_Y - 0.006, sz), (0.59, 0.032, 0.022))

    # Spring-loaded hood latches on left/right hood aprons
    if lod <= 1:
        for side in (-1.0, 1.0):
            bm_add_box(bm_armor, (side * 0.46, 1.32, 0.955), (0.026, 0.040, 0.075))

    # Merge shared vertices between adjacent convex side/fender strips so Bevel only rounds outer silhouettes
    bmesh.ops.remove_doubles(bm_armor, verts=bm_armor.verts, dist=0.0015)

    finalize_mesh(
        "Hull_BodyArmor",
        bm_armor,
        mats["armor"],
        hull_parent,
        bevel_width=bev,
        bevel_segments=bseg,
        smooth=True,
        uv_scale=0.68,
    )

    # 2. Recessed Dark Radiator Core behind the 5 horizontal grille slats
    bm_rad = bmesh.new()
    bm_add_box(bm_rad, (0.0, NOSE_Y - 0.055, 0.78), (0.62, 0.04, 0.38))
    finalize_mesh("Hull_RadiatorCore", bm_rad, mats["gunmetal"], hull_parent, smooth=False, uv_scale=2.2)

    # 3. Headlights, Turn Signals, Blackout Driving Light, and Military Taillights
    bm_trim_lights = bmesh.new()
    bm_head_glass = bmesh.new()
    bm_amber_glass = bmesh.new()
    bm_red_glass = bmesh.new()

    for side in (-1.0, 1.0):
        # Recessed headlight outer bezel ring (torus-like collar so dark parabolic glass sits inside!)
        hl_segs = 20 if lod == 0 else 12
        bm_add_cyl(
            bm_trim_lights,
            (side * 0.345, NOSE_Y - 0.03, 0.855),
            (side * 0.345, NOSE_Y + 0.025, 0.855),
            0.094,
            0.096,
            segments=hl_segs,
        )
        # Bezel trim ring around perimeter
        ring_pts = [
            Vector((side * 0.345 + 0.088 * math.cos(math.tau * k / hl_segs), NOSE_Y + 0.028, 0.855 + 0.088 * math.sin(math.tau * k / hl_segs)))
            for k in range(hl_segs)
        ]
        bm_add_tube_path(bm_trim_lights, ring_pts, 0.012, segments=6, closed=True)
        # Subtle smoked metallic parabolic headlight lens recessed cleanly inside bezel ring
        bm_add_cyl(
            bm_head_glass,
            (side * 0.345, NOSE_Y + 0.012, 0.855),
            (side * 0.345, NOSE_Y + 0.030, 0.855),
            0.078,
            0.074,
            segments=hl_segs,
        )
        # M151A2 signature recessed corner amber turn-signal pod on front fender nose
        bm_add_box(bm_trim_lights, (side * 0.635, 1.495, 0.775), (0.145, 0.075, 0.095))
        bm_add_cyl(
            bm_amber_glass,
            (side * 0.635, 1.525, 0.775),
            (side * 0.635, 1.545, 0.775),
            0.036,
            0.034,
            segments=12 if lod == 0 else 8,
        )
        # Blackout marker light below headlight
        bm_add_box(bm_trim_lights, (side * 0.345, NOSE_Y + 0.022, 0.705), (0.055, 0.032, 0.032))
        # Military recessed rear blackout taillights
        bm_add_box(bm_trim_lights, (side * 0.67, TAIL_Y - 0.015, 0.66), (0.11, 0.045, 0.095))
        bm_add_box(bm_red_glass, (side * 0.67, TAIL_Y - 0.038, 0.66), (0.075, 0.016, 0.055))

    # Hooded blackout driving light on left front fender (-X)
    bm_add_box(bm_trim_lights, (-0.58, 1.24, 0.94), (0.05, 0.06, 0.05))
    bm_add_cyl(bm_trim_lights, (-0.58, 1.20, 1.005), (-0.58, 1.31, 1.005), 0.062, 0.068, segments=14 if lod == 0 else 8)
    # Protective blackout visor hood
    bm_add_box(bm_trim_lights, (-0.58, 1.31, 1.035), (0.12, 0.07, 0.04))

    finalize_mesh("Hull_LightHousings", bm_trim_lights, mats["trim"], hull_parent, bevel_width=0.005 if lod == 0 else 0.0, smooth=True)
    finalize_mesh("Hull_HeadlightLenses", bm_head_glass, mats["headlight"], hull_parent, smooth=True)
    finalize_mesh("Hull_TurnSignals", bm_amber_glass, mats["amber"], hull_parent, smooth=True)
    finalize_mesh("Hull_Taillights", bm_red_glass, mats["tailred"], hull_parent, smooth=True)


def build_undercarriage_and_suspension(hull_parent: bpy.types.Object, mats: dict, lod: int) -> None:
    """Build visible M151A2 4x4 independent coil-spring suspension, differentials, shocks, and exhaust."""
    bm_steel = bmesh.new()

    # Longitudinal box-section unibody frame rails
    for side in (-1.0, 1.0):
        bm_add_box(bm_steel, (side * 0.36, -0.02, 0.395), (0.085, 3.04, 0.095))
    # Crossmembers & central transfer case skid plate
    bm_add_box(bm_steel, (0.0, -0.06, 0.335), (0.64, 0.56, 0.075))
    bm_add_box(bm_steel, (0.0, Y_FRONT, 0.385), (0.76, 0.14, 0.09))
    bm_add_box(bm_steel, (0.0, Y_REAR, 0.385), (0.76, 0.14, 0.09))

    # Front & rear cast differential pumpkins + driveshafts
    for ay in (Y_FRONT, Y_REAR):
        bm_add_sphere(bm_steel, (0.0, ay, WHEEL_R), (0.14, 0.14, 0.13), u_segs=12 if lod == 0 else 8, v_segs=8)
        bm_add_cyl(bm_steel, (0.0, 0.0, 0.35), (0.0, ay, WHEEL_R), 0.036, 0.036, segments=10 if lod == 0 else 6)
        # Independent swinging half-axles + lower A-arms + shock absorbers
        for side in (-1.0, 1.0):
            bm_add_cyl(
                bm_steel,
                (side * 0.10, ay, WHEEL_R),
                (side * (X_WHEEL - 0.10), ay, WHEEL_R),
                0.032,
                0.032,
                segments=10 if lod == 0 else 6,
            )
            if lod <= 1:
                # Diagonal A-arm wishbone struts
                bm_add_cyl(
                    bm_steel,
                    (side * 0.24, ay + 0.14, 0.35),
                    (side * (X_WHEEL - 0.14), ay, WHEEL_R - 0.04),
                    0.020,
                    0.020,
                    segments=8,
                )
                bm_add_cyl(
                    bm_steel,
                    (side * 0.24, ay - 0.14, 0.35),
                    (side * (X_WHEEL - 0.14), ay, WHEEL_R - 0.04),
                    0.020,
                    0.020,
                    segments=8,
                )
                # Telescoping shock absorber
                bm_add_cyl(
                    bm_steel,
                    (side * 0.48, ay - 0.07, 0.36),
                    (side * 0.42, ay - 0.04, 0.70),
                    0.022,
                    0.024,
                    segments=8,
                )
            # True 3D helical coil springs on LOD 0!
            if lod == 0:
                bm_add_helical_spring(
                    bm_steel,
                    center_xy=(side * 0.48, ay + 0.03),
                    z0=0.38,
                    z1=0.68,
                    coil_radius=0.056,
                    wire_radius=0.011,
                    turns=5.5,
                    steps_per_turn=10,
                    tube_segs=6,
                )
            elif lod == 1:
                bm_add_cyl(bm_steel, (side * 0.48, ay + 0.03, 0.38), (side * 0.48, ay + 0.03, 0.68), 0.052, 0.052, segments=8)

    # Rear exhaust muffler & tailpipe exiting rear-right
    if lod <= 1:
        bm_add_cyl(bm_steel, (0.34, -0.58, 0.34), (0.34, -1.16, 0.34), 0.068, 0.068, segments=12 if lod == 0 else 8)
        bm_add_tube_path(
            bm_steel,
            [Vector((0.34, -1.14, 0.34)), Vector((0.46, -1.36, 0.35)), Vector((0.52, -1.56, 0.36))],
            0.024,
            segments=8,
        )

    finalize_mesh("Hull_SuspensionUndercarriage", bm_steel, mats["gunmetal"], hull_parent, smooth=True, uv_scale=1.6)


def build_exterior_kit_and_rops(hull_parent: bpy.types.Object, mats: dict, lod: int) -> None:
    """Build bumpers, shackles, tow cable, windshield, wipers, mirrors, ROPS cage, jerrycan, spare tire, radio, canvas."""
    bev = 0.008 if lod == 0 else 0.0

    bm_trim = bmesh.new()
    bm_steel = bmesh.new()
    bm_glass = bmesh.new()
    bm_canvas = bmesh.new()
    bm_rubber = bmesh.new()
    bm_wood = bmesh.new()

    # --- 1. Front C-Channel Bumper, Tow Shackles, & Coiled Steel Tow Cable ---
    bm_add_box(bm_trim, (0.0, 1.635, 0.525), (1.52, 0.105, 0.115))
    for side in (-1.0, 1.0):
        # Bumper frame mounting brackets
        bm_add_box(bm_trim, (side * 0.38, 1.56, 0.51), (0.09, 0.12, 0.09))
        # Forged U-shaped tow shackle on clevis
        bm_add_box(bm_steel, (side * 0.44, 1.69, 0.525), (0.045, 0.055, 0.075))
        if lod <= 1:
            shackle_pts = [
                Vector((side * 0.42, 1.69, 0.50)),
                Vector((side * 0.42, 1.755, 0.515)),
                Vector((side * 0.44, 1.775, 0.525)),
                Vector((side * 0.46, 1.755, 0.535)),
                Vector((side * 0.46, 1.69, 0.55)),
            ]
            bm_add_tube_path(bm_steel, shackle_pts, 0.012, segments=8 if lod == 0 else 6)
    # Braided steel tow cable draped across front bumper
    if lod <= 1:
        cable_pts = [
            Vector((-0.44, 1.70, 0.56)),
            Vector((-0.26, 1.66, 0.59)),
            Vector((0.0, 1.64, 0.585)),
            Vector((0.26, 1.66, 0.59)),
            Vector((0.44, 1.70, 0.56)),
        ]
        bm_add_tube_path(bm_steel, cable_pts, 0.014, segments=8 if lod == 0 else 6)

    # --- 2. Rear Split Bumperettes, Pintle Hook, & Rubber Mudflaps ---
    for side in (-1.0, 1.0):
        bm_add_box(bm_trim, (side * 0.56, -1.585, 0.505), (0.36, 0.085, 0.115))
        # Rubber rear mudflaps
        bm_add_box(bm_rubber, (side * 0.65, -1.50, 0.36), (0.24, 0.018, 0.23), rot_euler=(-0.10, 0.0, 0.0))
    # Heavy forged pintle hitch hook at rear center
    bm_add_box(bm_steel, (0.0, -1.565, 0.505), (0.11, 0.08, 0.11))
    if lod <= 1:
        bm_add_tube_path(
            bm_steel,
            [Vector((0.0, -1.58, 0.48)), Vector((0.0, -1.66, 0.47)), Vector((0.0, -1.67, 0.53)), Vector((0.0, -1.60, 0.55))],
            0.018,
            segments=8,
        )

    # --- 3. Split Two-Pane Windshield Frame (authentic 1.57 m TM 9-2320-218-10 height), Glass, Wipers, Mirrors ---
    ws_bot_y, ws_bot_z = COWL_Y - 0.01, 1.075
    ws_top_y, ws_top_z = COWL_Y - 0.15, 1.545
    ws_hw = 0.725
    # Tubular perimeter frame with smooth rounded upper corners
    ws_pts = [
        Vector((-ws_hw, ws_bot_y, ws_bot_z)),
        Vector((-ws_hw, ws_top_y + 0.02, ws_top_z - 0.05)),
        Vector((-ws_hw + 0.05, ws_top_y, ws_top_z)),
        Vector((ws_hw - 0.05, ws_top_y, ws_top_z)),
        Vector((ws_hw, ws_top_y + 0.02, ws_top_z - 0.05)),
        Vector((ws_hw, ws_bot_y, ws_bot_z)),
        Vector((-ws_hw, ws_bot_y, ws_bot_z)),
    ]
    bm_add_tube_path(bm_trim, ws_pts, 0.024, segments=10 if lod == 0 else 6, closed=False)
    # Lower windshield metal apron + center mullion bar (positive +rake tilts top backward toward -Y!)
    rake = math.atan2(ws_bot_y - ws_top_y, ws_top_z - ws_bot_z)
    bm_add_box(bm_trim, (0.0, ws_bot_y - 0.015, ws_bot_z + 0.045), (ws_hw * 2.0, 0.045, 0.095), rot_euler=(rake, 0.0, 0.0))
    bm_add_cyl(
        bm_trim,
        (0.0, ws_bot_y - 0.01, ws_bot_z + 0.07),
        (0.0, ws_top_y, ws_top_z),
        0.016,
        0.016,
        segments=8,
    )
    # Twin translucent laminated windshield glass panes with explicit [0..1] UVs for wiper sweep dust arcs!
    glass_cy = (ws_bot_y + ws_top_y) * 0.5 - 0.008
    glass_cz = (ws_bot_z + ws_top_z) * 0.5 + 0.028
    glass_h = math.hypot(ws_top_y - ws_bot_y, ws_top_z - ws_bot_z) - 0.115
    g_uv = bm_glass.loops.layers.uv.verify()
    rot_m = Euler((rake, 0.0, 0.0), "XYZ").to_matrix()
    for side in (-1.0, 1.0):
        cx = side * 0.355
        hw_p, hh_p = 0.33, glass_h * 0.5
        c_pos = Vector((cx, glass_cy, glass_cz))
        for y_face, flip in ((0.005, False), (-0.005, True)):
            pts = [
                c_pos + rot_m @ Vector((-hw_p, y_face, -hh_p)),
                c_pos + rot_m @ Vector((hw_p, y_face, -hh_p)),
                c_pos + rot_m @ Vector((hw_p, y_face, hh_p)),
                c_pos + rot_m @ Vector((-hw_p, y_face, hh_p)),
            ]
            uvs = [(0.0, 0.0), (1.0, 0.0), (1.0, 1.0), (0.0, 1.0)]
            if flip:
                pts = list(reversed(pts))
                uvs = list(reversed(uvs))
            f = bm_glass.faces.new([bm_glass.verts.new(p) for p in pts])
            for lp, uv in zip(f.loops, uvs):
                lp[g_uv].uv = uv
        # Windshield cowl hinges & side clamp brackets
        bm_add_box(bm_steel, (side * 0.74, ws_bot_y, ws_bot_z + 0.01), (0.04, 0.06, 0.06))
        # Wiper motors (top inside) + curved wiper arms resting on glass
        if lod <= 1:
            wx = side * 0.34
            bm_add_box(bm_steel, (wx, ws_top_y - 0.02, ws_top_z - 0.035), (0.06, 0.05, 0.05))
            bm_add_cyl(
                bm_steel,
                (wx, ws_top_y + 0.022, ws_top_z - 0.04),
                (wx + 0.16, ws_top_y + 0.088, ws_top_z - 0.27),
                0.006,
                0.006,
                segments=6,
            )
            bm_add_cyl(
                bm_rubber,
                (wx + 0.10, ws_top_y + 0.072, ws_top_z - 0.20),
                (wx + 0.22, ws_top_y + 0.105, ws_top_z - 0.33),
                0.009,
                0.009,
                segments=6,
            )
        # Side-view round mirrors on bent tubular stalks
        if lod <= 1:
            m_stalk = [
                Vector((side * 0.77, COWL_Y - 0.04, 1.06)),
                Vector((side * 0.90, COWL_Y - 0.02, 1.12)),
                Vector((side * 0.92, COWL_Y - 0.05, 1.24)),
            ]
            bm_add_tube_path(bm_steel, m_stalk, 0.009, segments=8 if lod == 0 else 6)
            bm_add_cyl(
                bm_trim,
                (side * 0.92, COWL_Y - 0.04, 1.25),
                (side * 0.92, COWL_Y - 0.065, 1.25),
                0.068,
                0.065,
                segments=14 if lod == 0 else 8,
            )

    # --- 4. Combat Recon Open-Top Configuration: Stowed Canvas Top Bows & Grab Handles (Zero Overhead Obstruction!) ---
    # Authentic 1979-1982 Cold War US Army recon M151A2s mounted the M4 pedestal with the top bows folded
    # flat along the rear tub rails so the M60 gunner had 100% unobstructed 360-degree traverse and elevation!
    bow_r = 0.017
    bow_segs = 10 if lod == 0 else 6
    for side in (-1.0, 1.0):
        # Folded steel soft-top bows resting cleanly along the rear quarter rails
        stowed_bow = [
            Vector((side * 0.78, -0.58, 1.015)),
            Vector((side * 0.78, -1.04, 1.022)),
            Vector((side * 0.78, -1.46, 1.022)),
        ]
        bm_add_tube_path(bm_trim, stowed_bow, bow_r, segments=bow_segs)
        # Pivot bracket & canvas tie-down footman loops along rear rail
        bm_add_box(bm_steel, (side * 0.78, -1.44, 1.015), (0.045, 0.065, 0.045))
        # Side safety strap / grab handle behind front seat for gunner/passenger
        if lod <= 1:
            grab_pts = [
                Vector((side * 0.76, -0.56, 0.99)),
                Vector((side * 0.76, -0.60, 1.10)),
                Vector((side * 0.76, -0.82, 1.10)),
                Vector((side * 0.76, -0.86, 0.99)),
            ]
            bm_add_tube_path(bm_trim, grab_pts, 0.014, segments=8 if lod == 0 else 6)

    # --- 5. Rear-Mounted Full-Size 3D NDCC Spare Tire on Swing Carrier (right rear) ---
    spare_c = Vector((0.36, -1.66, 0.84))
    bm_add_box(bm_trim, (0.36, -1.55, 0.84), (0.20, 0.08, 0.22))
    # Revolved spare tire carcass + rim + 18 chevron tread lugs (static on Hull)
    build_single_wheel_into_bm(
        bm_rubber,
        bm_trim,
        bm_steel,
        center=spare_c,
        radius=WHEEL_R * 0.96,
        width=TIRE_W * 0.94,
        axis="Y",
        lod=lod,
    )

    # --- 6. USGI 5-Gallon Jerrycan with 3D Stamped X-Recess & Triple Handle (left rear) ---
    jc = Vector((-0.44, -1.64, 0.78))
    bm_add_box(bm_trim, jc, (0.33, 0.165, 0.44))
    # Jerrycan bracket tray & retaining strap
    bm_add_box(bm_trim, (jc.x, jc.y, jc.z - 0.225), (0.36, 0.19, 0.032))
    bm_add_box(bm_canvas, (jc.x, jc.y - 0.088, jc.z + 0.02), (0.35, 0.016, 0.045))
    # 3D X-stamped reinforcement ribs on outer face
    if lod <= 1:
        bm_add_box(bm_trim, (jc.x, jc.y - 0.085, jc.z), (0.24, 0.016, 0.026), rot_euler=(0.0, 0.75, 0.0))
        bm_add_box(bm_trim, (jc.x, jc.y - 0.085, jc.z), (0.24, 0.016, 0.026), rot_euler=(0.0, -0.75, 0.0))
    # Triple carry handles & cam-lock spout cap on top
    for ox in (-0.09, 0.0, 0.09):
        bm_add_box(bm_trim, (jc.x + ox, jc.y, jc.z + 0.255), (0.022, 0.135, 0.055))
    bm_add_cyl(bm_steel, (jc.x + 0.09, jc.y - 0.03, jc.z + 0.22), (jc.x + 0.09, jc.y - 0.03, jc.z + 0.285), 0.032, 0.032, segments=10)

    # --- 7. Rolled Canvas Soft-Top Bundle (SubD sculpted with strap cinches!) ---
    bm_softtop = bmesh.new()
    roll_segs = 18 if lod == 0 else 10
    ring_segs = 14 if lod == 0 else 8
    strap_xs = (-0.42, 0.0, 0.42)
    rings = []
    for ix in range(roll_segs + 1):
        t = ix / roll_segs
        x = -0.66 + 1.32 * t
        # Cinched indent where each hold-down strap pulls tight!
        cinch = 1.0
        for sx in strap_xs:
            d = abs(x - sx)
            if d < 0.08:
                cinch -= 0.14 * (1.0 - d / 0.08) ** 2
        # Soft tapered end folds
        end_taper = 1.0 - 0.24 * max(0.0, abs(t - 0.5) * 2.0 - 0.78) / 0.22
        rx_y = 0.115 * cinch * end_taper
        rx_z = 0.098 * cinch * end_taper
        ring = []
        for s in range(ring_segs):
            ang = math.tau * s / ring_segs
            # Slight organic crease asymmetry
            bump = 1.0 + 0.06 * math.sin(ang * 3.0 + t * 9.0)
            y = -1.42 + rx_y * bump * math.cos(ang)
            z = 1.07 + rx_z * bump * math.sin(ang)
            ring.append(bm_softtop.verts.new((x, y, z)))
        rings.append(ring)
    for i in range(roll_segs):
        for s in range(ring_segs):
            sn = (s + 1) % ring_segs
            bm_softtop.faces.new((rings[i][s], rings[i][sn], rings[i + 1][sn], rings[i + 1][s]))
    bm_softtop.faces.new(list(reversed(rings[0])))
    bm_softtop.faces.new(rings[-1])
    finalize_mesh(
        "Hull_RolledSoftTop",
        bm_softtop,
        mats["canvas"],
        hull_parent,
        subsurf_levels=1 if lod == 0 else 0,
        smooth=True,
        uv_scale=1.6,
    )
    # 3 leather/webbing cinch straps with steel buckles around soft-top
    if lod <= 1:
        for sx in strap_xs:
            strap_pts = [
                Vector((sx, -1.42 + 0.105 * math.cos(math.tau * k / 12), 1.07 + 0.090 * math.sin(math.tau * k / 12)))
                for k in range(12)
            ]
            bm_add_tube_path(bm_rubber, strap_pts, 0.011, segments=6, closed=True)
            bm_add_box(bm_steel, (sx, -1.525, 1.08), (0.032, 0.018, 0.032))

    # --- 8. AN/VRC-46 Tactical FM Radio + Curved MX-6707 Whip Antenna (rear-left wheelhouse) ---
    rad_c = Vector((-0.55, -0.98, 0.99))
    bm_add_box(bm_trim, rad_c, (0.31, 0.36, 0.24))
    if lod <= 1:
        # Faceplate bezel, tuning knobs, protective bumper handles, handset
        bm_add_box(bm_steel, (rad_c.x + 0.158, rad_c.y, rad_c.z), (0.018, 0.30, 0.19))
        for ky in (-0.09, 0.0, 0.09):
            bm_add_cyl(bm_steel, (rad_c.x + 0.165, rad_c.y + ky, rad_c.z + 0.03), (rad_c.x + 0.192, rad_c.y + ky, rad_c.z + 0.03), 0.018, 0.016, segments=8)
        bm_add_cyl(bm_rubber, (rad_c.x + 0.17, rad_c.y - 0.12, rad_c.z - 0.05), (rad_c.x + 0.17, rad_c.y + 0.04, rad_c.z - 0.05), 0.018, 0.018, segments=8)
    # Spring antenna base on rear-left corner + tall gracefully swept whip antenna
    bm_add_cyl(bm_steel, (-0.75, -1.44, 0.99), (-0.75, -1.44, 1.15), 0.034, 0.024, segments=10 if lod == 0 else 6)
    whip_pts = [
        Vector((-0.75, -1.44, 1.14)),
        Vector((-0.76, -1.47, 1.62)),
        Vector((-0.78, -1.56, 2.15)),
        Vector((-0.80, -1.72, 2.66)),
    ]
    bm_add_tube_path(bm_steel, whip_pts, 0.0085, segments=6)

    # --- 9. Pioneer Shovel & Axe on Side Sill + Stowed Ammo Crate & ALICE Pack in Rear Bed ---
    if lod <= 1:
        # Shovel strapped along upper rear quarter aft of the flank star (zero overlap with star!)
        bm_add_cyl(bm_wood, (BODY_HW + 0.030, -0.84, 0.90), (BODY_HW + 0.030, -1.32, 0.90), 0.015, 0.015, segments=8)
        bm_add_box(bm_steel, (BODY_HW + 0.030, -1.40, 0.90), (0.012, 0.18, 0.13))
        bm_add_box(bm_steel, (BODY_HW + 0.030, -0.80, 0.90), (0.020, 0.07, 0.075))
        # Axe on left-front lower sill (below door opening)
        bm_add_cyl(bm_wood, (-BODY_HW - 0.030, 0.24, 0.56), (-BODY_HW - 0.030, -0.26, 0.56), 0.015, 0.015, segments=8)
        bm_add_box(bm_steel, (-BODY_HW - 0.030, 0.28, 0.56), (0.022, 0.10, 0.11))
        # Rear cargo bed: olive-stained wooden 7.62mm ammo crate with steel latches + canvas ALICE pack
        bm_add_box(bm_wood, (0.48, -1.10, 0.94), (0.34, 0.44, 0.19))
        bm_add_box(bm_steel, (0.48, -0.88, 0.94), (0.35, 0.02, 0.04))
        bm_add_box(bm_steel, (0.48, -1.32, 0.94), (0.35, 0.02, 0.04))
        bm_add_box(bm_canvas, (0.0, -1.16, 0.62), (0.44, 0.34, 0.28))

    finalize_mesh("Hull_HardwareTrim", bm_trim, mats["trim"], hull_parent, bevel_width=bev, bevel_segments=2, smooth=True, uv_scale=1.1)
    finalize_mesh("Hull_SteelFittings", bm_steel, mats["gunmetal"], hull_parent, bevel_width=0.004 if lod == 0 else 0.0, smooth=True, uv_scale=1.8)
    finalize_mesh("Hull_WindshieldGlass", bm_glass, mats["glass"], hull_parent, smooth=False, auto_uv=False, bake_vcol=False)
    finalize_mesh("Hull_StowageCanvas", bm_canvas, mats["canvas"], hull_parent, bevel_width=0.012 if lod == 0 else 0.0, smooth=True, uv_scale=1.6)
    finalize_mesh("Hull_RubberTrim", bm_rubber, mats["rubber"], hull_parent, smooth=True, uv_scale=1.6)
    if len(bm_wood.verts) > 0:
        finalize_mesh("Hull_WoodTools", bm_wood, mats["wood"], hull_parent, bevel_width=0.004 if lod == 0 else 0.0, smooth=True, uv_scale=2.0)
    else:
        bm_wood.free()


def build_interior_cockpit(hull_parent: bpy.types.Object, mats: dict, lod: int) -> None:
    """Build detailed dashboard, steering wheel, levers, pedals, and SubD canvas bucket seats."""
    bm_dash = bmesh.new()
    bm_ctrl = bmesh.new()
    bm_seat_frame = bmesh.new()
    bm_seat_cush = bmesh.new()

    # Dashboard shelf & instrument cluster hood
    bm_add_box(bm_dash, (0.0, 0.30, 0.94), (1.46, 0.16, 0.18))
    bm_add_box(bm_dash, (-0.36, 0.24, 0.95), (0.34, 0.07, 0.13))
    # Passenger steel grab bar
    if lod <= 1:
        bm_add_tube_path(
            bm_ctrl,
            [Vector((0.20, 0.24, 0.96)), Vector((0.20, 0.16, 0.96)), Vector((0.60, 0.16, 0.96)), Vector((0.60, 0.24, 0.96))],
            0.012,
            segments=8,
        )

    # Steering column + hollow 3-spoke steering wheel on driver left side (-X = -0.37)
    sw_base = Vector((-0.37, 0.34, 0.72))
    sw_hub = Vector((-0.37, 0.02, 0.98))
    bm_add_cyl(bm_ctrl, sw_base, sw_hub, 0.022, 0.020, segments=10 if lod == 0 else 6)
    bm_add_cyl(bm_ctrl, sw_hub, sw_hub + Vector((0.0, -0.025, 0.02)), 0.048, 0.040, segments=12 if lod == 0 else 8)
    # Steering wheel rim ring (tilted cleanly toward driver)
    sw_axis = (sw_hub - sw_base).normalized()
    sw_right = Vector((1.0, 0.0, 0.0))
    sw_up = sw_right.cross(sw_axis).normalized()
    sw_r = 0.185
    sw_segs = 20 if lod == 0 else 12
    rim_pts = [
        sw_hub + (sw_right * math.cos(math.tau * k / sw_segs) + sw_up * math.sin(math.tau * k / sw_segs)) * sw_r
        for k in range(sw_segs)
    ]
    bm_add_tube_path(bm_ctrl, rim_pts, 0.015, segments=8 if lod == 0 else 6, closed=True)
    # 3 spokes
    for ang_deg in (-90, 30, 150):
        ang = math.radians(ang_deg)
        tip = sw_hub + (sw_right * math.cos(ang) + sw_up * math.sin(ang)) * (sw_r - 0.01)
        bm_add_cyl(bm_ctrl, sw_hub, tip, 0.010, 0.010, segments=6)

    # Gearshift & 4WD transfer-case levers + 3 foot pedals
    if lod <= 1:
        bm_add_cyl(bm_ctrl, (0.0, 0.06, 0.62), (-0.04, -0.06, 0.90), 0.010, 0.009, segments=6)
        bm_add_sphere(bm_ctrl, (-0.04, -0.06, 0.91), (0.022, 0.022, 0.022), u_segs=8, v_segs=6)
        bm_add_cyl(bm_ctrl, (0.09, 0.10, 0.62), (0.11, 0.04, 0.80), 0.009, 0.008, segments=6)
        bm_add_sphere(bm_ctrl, (0.11, 0.04, 0.81), (0.018, 0.018, 0.018), u_segs=8, v_segs=6)
        for px in (-0.48, -0.37, -0.26):
            bm_add_box(bm_ctrl, (px, 0.25, 0.56), (0.055, 0.02, 0.08), rot_euler=(-0.35, 0.0, 0.0))

    # Twin Military Tubular-Frame Bucket Seats with SubD Canvas Cushions
    for sx in (-0.37, 0.37):
        # Tubular steel frame
        frame_pts = [
            Vector((sx - 0.21, -0.08, 0.50)),
            Vector((sx - 0.21, -0.44, 0.50)),
            Vector((sx - 0.21, -0.52, 0.96)),
            Vector((sx + 0.21, -0.52, 0.96)),
            Vector((sx + 0.21, -0.44, 0.50)),
            Vector((sx + 0.21, -0.08, 0.50)),
        ]
        bm_add_tube_path(bm_seat_frame, frame_pts, 0.015, segments=8 if lod == 0 else 6)
        # Seat cushion + angled backrest cushion (SubD rounded pillows)
        bm_add_box(bm_seat_cush, (sx, -0.24, 0.61), (0.43, 0.42, 0.11))
        bm_add_box(bm_seat_cush, (sx, -0.47, 0.86), (0.42, 0.10, 0.42), rot_euler=(-0.18, 0.0, 0.0))

    finalize_mesh("Hull_Dashboard", bm_dash, mats["trim"], hull_parent, bevel_width=0.008 if lod == 0 else 0.0, smooth=True)
    finalize_mesh("Hull_Controls", bm_ctrl, mats["gunmetal"], hull_parent, smooth=True)
    finalize_mesh("Hull_SeatFrames", bm_seat_frame, mats["trim"], hull_parent, smooth=True)
    finalize_mesh(
        "Hull_SeatCushions",
        bm_seat_cush,
        mats["canvas"],
        hull_parent,
        subsurf_levels=2 if lod == 0 else (1 if lod == 1 else 0),
        smooth=True,
        uv_scale=1.8,
    )


def build_single_wheel_into_bm(
    bm_tire: bmesh.types.BMesh,
    bm_rim: bmesh.types.BMesh,
    bm_hub: bmesh.types.BMesh,
    center: Vector,
    radius: float,
    width: float,
    axis: str = "X",
    lod: int = 0,
) -> None:
    """Build a revolved 7.00-16 NDCC military tire with staggered 3D chevron lugs, stamped dish rim, and 5 lug bolts."""
    hw = width * 0.5
    segs = 32 if lod == 0 else (18 if lod == 1 else 10)
    r_rim = radius * 0.545
    r_shld = radius * 0.915
    r_crown = radius * 0.968

    # Revolved tire cross-section profile (axial offset, radial distance)
    if lod == 0:
        profile = [
            (-hw * 0.72, r_rim),
            (-hw * 0.92, r_rim + 0.025),
            (-hw * 1.00, (r_rim + r_shld) * 0.50),
            (-hw * 0.98, r_shld),
            (-hw * 0.80, r_crown),
            (0.0, r_crown + 0.008),
            (hw * 0.80, r_crown),
            (hw * 0.98, r_shld),
            (hw * 1.00, (r_rim + r_shld) * 0.50),
            (hw * 0.92, r_rim + 0.025),
            (hw * 0.72, r_rim),
        ]
    else:
        profile = [
            (-hw * 0.75, r_rim),
            (-hw * 1.00, (r_rim + r_shld) * 0.52),
            (-hw * 0.85, r_crown),
            (hw * 0.85, r_crown),
            (hw * 1.00, (r_rim + r_shld) * 0.52),
            (hw * 0.75, r_rim),
        ]

    def pt_at(ax_off: float, rad: float, ang: float) -> Vector:
        c, s = math.cos(ang), math.sin(ang)
        if axis == "X":
            return center + Vector((ax_off, rad * c, rad * s))
        return center + Vector((rad * c, ax_off, rad * s))

    rings = []
    for k in range(segs):
        ang = math.tau * k / segs
        rings.append([bm_tire.verts.new(pt_at(ax_o, r, ang)) for (ax_o, r) in profile])
    np_len = len(profile)
    for k in range(segs):
        kn = (k + 1) % segs
        for p in range(np_len - 1):
            bm_tire.faces.new((rings[k][p], rings[kn][p], rings[kn][p + 1], rings[k][p + 1]))

    # Authentic staggered NDCC (Non-Directional Cross-Country) 3D chevron tread lugs!
    if lod <= 1:
        n_lugs = 20 if lod == 0 else 12
        lug_h = radius - r_crown + 0.002
        lug_arc = (math.tau * r_crown / n_lugs) * 0.44
        lug_w = hw * 0.84
        for i in range(n_lugs):
            for half_side in (-1.0, 1.0):
                # Stagger alternating halves by half a lug pitch (true NDCC pattern!)
                ang = math.tau * (i + (0.5 if half_side > 0 else 0.0)) / n_lugs
                r_mid = r_crown + lug_h * 0.42
                ax_mid = half_side * (hw * 0.42)
                p_lug = pt_at(ax_mid, r_mid, ang)
                if axis == "X":
                    # Tangent rotation around X axis + slight chevron sweep
                    rot = (ang, 0.0, half_side * 0.14)
                    bm_add_box(bm_tire, p_lug, (lug_w, lug_h, lug_arc), rot_euler=rot)
                else:
                    rot = (0.0, -ang, half_side * 0.14)
                    bm_add_box(bm_tire, p_lug, (lug_h, lug_w, lug_arc), rot_euler=rot)

    # Stamped Steel Dish Wheel Rim (recessed deep dish with lip & brake drum)
    out_sign = 1.0 if (axis == "X" and center.x >= 0.0) else (-1.0 if axis == "X" else -1.0)
    rim_profile = [
        (-hw * 0.72, r_rim + 0.006),
        (out_sign * hw * 0.66, r_rim + 0.006),
        (out_sign * hw * 0.56, r_rim * 0.88),
        (out_sign * hw * 0.22, r_rim * 0.76),
        (out_sign * hw * 0.36, r_rim * 0.42),
        (out_sign * hw * 0.36, 0.004),
    ]
    rim_segs = 24 if lod == 0 else (14 if lod == 1 else 10)
    r_rings = []
    for k in range(rim_segs):
        ang = math.tau * k / rim_segs
        r_rings.append([bm_rim.verts.new(pt_at(ax_o, r, ang)) for (ax_o, r) in rim_profile])
    for k in range(rim_segs):
        kn = (k + 1) % rim_segs
        for p in range(len(rim_profile) - 1):
            bm_rim.faces.new((r_rings[k][p], r_rings[kn][p], r_rings[kn][p + 1], r_rings[k][p + 1]))
    # Inner brake drum back cap
    bm_rim.faces.new([r_rings[k][0] for k in range(rim_segs - 1, -1, -1)])

    # Central locking hub cap + 5 hex lug bolts (LOD 0/1)
    hub_p0 = pt_at(out_sign * hw * 0.32, 0.0, 0.0)
    hub_p1 = pt_at(out_sign * hw * 0.74, 0.0, 0.0)
    bm_add_cyl(bm_hub, hub_p0, hub_p1, r_rim * 0.28, r_rim * 0.23, segments=10 if lod == 0 else 6)
    if lod == 0:
        bolt_r = r_rim * 0.52
        for b in range(5):
            ang = math.tau * b / 5.0
            bp0 = pt_at(out_sign * hw * 0.28, bolt_r, ang)
            bp1 = pt_at(out_sign * hw * 0.46, bolt_r, ang)
            bm_add_cyl(bm_hub, bp0, bp1, 0.014, 0.013, segments=6)


def build_spinning_wheels(left_parent: bpy.types.Object, right_parent: bpy.types.Object, mats: dict, lod: int) -> None:
    """Build all 4 spinning wheels as *_Motion_* meshes with UV/UV2 encoding for vehicle_weathering_motion.gdshader."""
    for side_name, parent, side_x in (("LeftTrack", left_parent, -X_WHEEL), ("RightTrack", right_parent, X_WHEEL)):
        for mat_key, mat_suffix in (("motion_rubber", "M151_Rubber"), ("motion_rim", "M151_PaintDark"), ("motion_hub", "M151_DarkSteel")):
            bm_combined = bmesh.new()
            axle_tags: list[tuple[int, int, float]] = []

            for wy in (Y_FRONT, Y_REAR):
                v_start = len(bm_combined.verts)
                bm_t = bmesh.new()
                bm_r = bmesh.new()
                bm_h = bmesh.new()
                build_single_wheel_into_bm(
                    bm_t,
                    bm_r,
                    bm_h,
                    center=Vector((side_x, wy, WHEEL_R)),
                    radius=WHEEL_R,
                    width=TIRE_W,
                    axis="X",
                    lod=lod,
                )
                chosen = bm_t if mat_key == "motion_rubber" else (bm_r if mat_key == "motion_rim" else bm_h)
                bmesh.ops.recalc_face_normals(chosen, faces=chosen.faces)

                # Copy chosen bmesh into combined side mesh
                tmp_mesh = bpy.data.meshes.new("_tmp_w")
                chosen.to_mesh(tmp_mesh)
                bm_t.free()
                bm_r.free()
                bm_h.free()
                bm_combined.from_mesh(tmp_mesh)
                bpy.data.meshes.remove(tmp_mesh)

                bm_combined.verts.ensure_lookup_table()
                v_end = len(bm_combined.verts)
                axle_tags.append((v_start, v_end, wy))

            # Assign exact UV0 and UV1 encoding for Dead Ground's vehicle_weathering_motion.gdshader:
            # Godot reads UV = (axle_y_godot, axle_z_godot) and UV2 = (rolling_radius, 0.0).
            # Blender glTF exporter flips V: v_gltf = 1.0 - v_blender.
            # And Godot Z = -Blender Y, Godot Y = Blender Z.
            uv0 = bm_combined.loops.layers.uv.new("UVMap")
            uv1 = bm_combined.loops.layers.uv.new("UVMap_Motion")
            bm_combined.verts.ensure_lookup_table()

            vert_wy = {}
            for vs, ve, wy in axle_tags:
                for vi in range(vs, ve):
                    vert_wy[vi] = wy

            for face in bm_combined.faces:
                for loop in face.loops:
                    wy = vert_wy[loop.vert.index]
                    axle_y_godot = WHEEL_R
                    axle_z_godot = -wy
                    loop[uv0].uv = (axle_y_godot, 1.0 - axle_z_godot)
                    loop[uv1].uv = (WHEEL_R, 1.0 - 0.0)

            bmesh.ops.triangulate(bm_combined, faces=bm_combined.faces)
            mesh_name = f"{side_name}_Motion_{mat_suffix}"
            mesh = bpy.data.meshes.new(mesh_name)
            bm_combined.to_mesh(mesh)
            bm_combined.free()

            obj = bpy.data.objects.new(mesh_name, mesh)
            bpy.context.scene.collection.objects.link(obj)
            obj.parent = parent
            obj.data.materials.append(mats[mat_key])
            obj.data.polygons.foreach_set("use_smooth", [True] * len(obj.data.polygons))
            obj.data.update()

            # Bake wheel-specific AO (tread groove darkening + mud in grooves)
            # Use nearest axle center per vertex
            col_attr = obj.data.color_attributes.new(name="Col", type="BYTE_COLOR", domain="CORNER")
            for loop in obj.data.loops:
                v = obj.data.vertices[loop.vertex_index]
                wy = Y_FRONT if v.co.y >= 0.0 else Y_REAR
                rel = v.co - Vector((side_x, wy, WHEEL_R))
                rad = math.hypot(rel.y, rel.z)
                if mat_key == "motion_rubber":
                    # Deep groove shadows vs raised chevron lug tops
                    groove_ao = 0.44 + 0.56 * min(1.0, max(0.0, (rad - (WHEEL_R - 0.032)) / 0.032))
                    if rad < WHEEL_R - 0.04:
                        groove_ao = 0.78
                    dirt = 0.88 if rad > WHEEL_R - 0.038 else 0.42
                else:
                    # Deep stamped steel dish shadow
                    dish = abs(rel.x) / (TIRE_W * 0.5)
                    groove_ao = 0.46 + 0.54 * min(1.0, dish)
                    dirt = 0.36
                ao = min(1.0, max(0.32, groove_ao * (0.76 + 0.24 * max(0.0, v.normal.z))))
                col_attr.data[loop.index].color = (ao, ao, ao, dirt)


def build_m4_pedestal_and_m60(
    hull_parent: bpy.types.Object,
    turret_yaw: bpy.types.Object,
    gun_pitch: bpy.types.Object,
    barrel_recoil: bpy.types.Object,
    mats: dict,
    lod: int,
) -> None:
    """Build the welded M4 floor pedestal + high-detail 7.62mm M60 GPMG with linked brass ammo belt."""
    # Static M4 pedestal bolted to rear center floor (under Hull) with heavy tripod braces & travel lock ring
    bm_ped = bmesh.new()
    bm_add_cyl(bm_ped, (0.0, TURRET_POS.y, FLOOR_Z), (0.0, TURRET_POS.y, TURRET_POS.z - 0.02), 0.054, 0.044, segments=16 if lod == 0 else 8)
    # Bolted circular base flange + upper locking collar
    bm_add_cyl(bm_ped, (0.0, TURRET_POS.y, FLOOR_Z), (0.0, TURRET_POS.y, FLOOR_Z + 0.028), 0.15, 0.145, segments=14)
    bm_add_cyl(bm_ped, (0.0, TURRET_POS.y, TURRET_POS.z - 0.09), (0.0, TURRET_POS.y, TURRET_POS.z - 0.02), 0.062, 0.062, segments=14)
    for ang_deg in (-42, 42, 180):
        ang = math.radians(ang_deg)
        foot = Vector((0.32 * math.sin(ang), TURRET_POS.y + 0.32 * math.cos(ang), FLOOR_Z + 0.02))
        top = Vector((0.0, TURRET_POS.y, FLOOR_Z + 0.56))
        bm_add_cyl(bm_ped, foot, top, 0.020, 0.020, segments=8 if lod == 0 else 6)
    finalize_mesh("Hull_M4Pedestal", bm_ped, mats["trim"], hull_parent, smooth=True)

    # Rotating M142 pintle yoke & elevation cradle (under TurretYaw)
    bm_yoke = bmesh.new()
    bm_add_cyl(bm_yoke, (0.0, 0.0, -0.04), (0.0, 0.0, 0.10), 0.042, 0.038, segments=14 if lod == 0 else 8)
    # Curved pintle fork supporting the M142 cradle & ammo tray bracket
    for side in (-1.0, 1.0):
        bm_add_box(bm_yoke, (side * 0.068, 0.0, 0.165), (0.024, 0.075, 0.15))
    bm_add_box(bm_yoke, (0.0, 0.0, 0.095), (0.165, 0.080, 0.030))
    # Elevation lock wing-handle on right side
    bm_add_cyl(bm_yoke, (0.075, 0.0, 0.21), (0.13, 0.0, 0.21), 0.012, 0.010, segments=8)
    finalize_mesh("Turret_PintleYoke", bm_yoke, mats["gunmetal"], turret_yaw, bevel_width=0.004 if lod == 0 else 0.0, smooth=True)

    # Elevating Historical 7.62mm M60 GPMG Receiver, Buttstock, Pistol Grip, M142 Ammo Can, & Linked Brass Belt
    bm_m60 = bmesh.new()
    bm_ammo_box = bmesh.new()
    bm_brass = bmesh.new()

    # Main slab-sided M60 receiver + top hinged feed-tray cover + right-side charging handle
    # Balanced cleanly on the M142 cradle (shifted -12 cm aft so buttstock seats squarely in gunner's shoulder pocket!)
    bm_add_box(bm_m60, (0.0, -0.11, 0.02), (0.076, 0.44, 0.092))
    bm_add_box(bm_m60, (0.0, -0.09, 0.074), (0.068, 0.30, 0.026))
    bm_add_cyl(bm_m60, (0.038, -0.02, 0.028), (0.082, -0.02, 0.028), 0.010, 0.012, segments=8)
    # Contoured M60 buttstock extending back to Y=-0.56 right into gunner's right shoulder pocket + hinged shoulder rest
    bm_add_box(bm_m60, (0.0, -0.43, 0.005), (0.056, 0.26, 0.105), rot_euler=(0.05, 0.0, 0.0))
    bm_add_box(bm_m60, (0.0, -0.55, 0.062), (0.058, 0.09, 0.016))
    # Ribbed pistol grip at Y=-0.21 + trigger guard loop
    bm_add_box(bm_m60, (0.0, -0.21, -0.072), (0.038, 0.050, 0.125), rot_euler=(-0.32, 0.0, 0.0))
    bm_add_box(bm_m60, (0.0, -0.15, -0.060), (0.024, 0.09, 0.014))
    # Folding leaf rear sight + iconic M60 top carrying handle
    if lod <= 1:
        bm_add_box(bm_m60, (0.0, -0.27, 0.108), (0.030, 0.022, 0.058))
        bm_add_tube_path(
            bm_m60,
            [Vector((0.025, 0.02, 0.058)), Vector((0.065, 0.02, 0.135)), Vector((0.065, 0.13, 0.135)), Vector((0.025, 0.13, 0.058))],
            0.0085,
            segments=6,
        )

    # M142 side-mounted OD steel 200-round 7.62mm ammo box & feed tray chute (left side)
    bm_add_box(bm_ammo_box, (-0.145, -0.08, -0.055), (0.115, 0.22, 0.175))
    bm_add_box(bm_m60, (-0.080, -0.08, 0.025), (0.048, 0.12, 0.034))
    bm_add_box(bm_m60, (-0.145, -0.08, -0.150), (0.130, 0.23, 0.018))  # M142 cradle tray shelf

    # Curved linked belt of individual brass 7.62mm NATO cartridges feeding into receiver
    if lod <= 1:
        n_rounds = 12 if lod == 0 else 6
        for k in range(n_rounds):
            t = k / max(1, n_rounds - 1)
            bx = -0.135 + 0.100 * t
            bz = 0.018 + 0.048 * math.sin(t * math.pi * 0.65)
            by = -0.075
            bm_add_cyl(bm_brass, (bx, by - 0.034, bz), (bx, by + 0.034, bz), 0.0065, 0.0045, segments=6)

    finalize_mesh("Gun_M60Receiver", bm_m60, mats["gunmetal"], gun_pitch, bevel_width=0.005 if lod == 0 else 0.0, smooth=True)
    finalize_mesh("Gun_AmmoBox", bm_ammo_box, mats["trim"], gun_pitch, bevel_width=0.005 if lod == 0 else 0.0, smooth=True)
    if len(bm_brass.verts) > 0:
        finalize_mesh("Gun_BrassBelt", bm_brass, mats["brass"], gun_pitch, smooth=True)
    else:
        bm_brass.free()

    # Recoiling Barrel Assembly (under BarrelRecoil: ribbed M60 forend, twin barrel/gas tube, folded bipod, birdcage flash hider)
    bm_bbl = bmesh.new()
    # Iconic M60 cylindrical-ribbed perforated barrel shroud / handguard
    bm_add_box(bm_bbl, (0.0, 0.20, -0.004), (0.064, 0.29, 0.066))
    if lod == 0:
        for ry in (0.08, 0.13, 0.18, 0.23, 0.28, 0.32):
            bm_add_box(bm_bbl, (0.0, ry, -0.004), (0.072, 0.014, 0.072))
    # Heavy 7.62mm quick-change barrel + prominent under-barrel gas cylinder & gas block
    bm_add_cyl(bm_bbl, (0.0, 0.33, 0.012), (0.0, 0.70, 0.012), 0.0155, 0.0135, segments=12 if lod == 0 else 8)
    bm_add_cyl(bm_bbl, (0.0, 0.24, -0.022), (0.0, 0.56, -0.022), 0.0135, 0.0135, segments=10 if lod == 0 else 6)
    bm_add_box(bm_bbl, (0.0, 0.55, -0.005), (0.026, 0.045, 0.048))  # Gas block collar
    # Iconic M60 birdcage flash hider + tall hooded vertical front blade sight
    bm_add_cyl(bm_bbl, (0.0, 0.69, 0.012), (0.0, 0.80, 0.012), 0.019, 0.018, segments=10 if lod == 0 else 6)
    bm_add_box(bm_bbl, (0.0, 0.65, 0.056), (0.016, 0.026, 0.076))
    # Folded bipod legs resting cleanly along sides of forend
    if lod <= 1:
        for side in (-1.0, 1.0):
            bm_add_cyl(bm_bbl, (side * 0.024, 0.62, -0.028), (side * 0.048, 0.26, -0.046), 0.010, 0.010, segments=8 if lod == 0 else 6)
            bm_add_box(bm_bbl, (side * 0.050, 0.24, -0.048), (0.022, 0.036, 0.022))
    finalize_mesh("Gun_M60Barrel", bm_bbl, mats["gunmetal"], barrel_recoil, smooth=True)


def _pose_mpfb_bone_helpers(rig: bpy.types.Object):
    """Return IK and aiming helpers for an MPFB game_engine armature."""
    pb = rig.pose.bones
    rest = {b.name: (b.matrix_local.copy(), b.head_local.copy(), b.tail_local.copy()) for b in rig.data.bones}

    def update():
        bpy.context.view_layer.update()

    def bhead(n: str) -> Vector:
        return pb[n].head.copy()

    def btail(n: str) -> Vector:
        return pb[n].tail.copy()

    def blen(n: str) -> float:
        return (rest[n][2] - rest[n][1]).length

    def rotate_about(n: str, rot: Matrix, pivot: Vector) -> None:
        m = pb[n].matrix.copy()
        pb[n].matrix = Matrix.Translation(pivot) @ rot.to_4x4() @ Matrix.Translation(-pivot) @ m
        update()

    def aim(n: str, target: Vector) -> None:
        h, t = bhead(n), btail(n)
        d_cur = t - h
        d_tgt = Vector(target) - h
        if d_cur.length < 1e-6 or d_tgt.length < 1e-6:
            return
        rotate_about(n, d_cur.rotation_difference(d_tgt).to_matrix(), h)

    def roll_to(n: str, rest_dir: tuple[float, float, float], want: Vector) -> None:
        local = rest[n][0].to_3x3().inverted() @ Vector(rest_dir)
        cur = pb[n].matrix.to_3x3() @ local
        ax = (btail(n) - bhead(n)).normalized()
        a = cur - ax * cur.dot(ax)
        b = Vector(want) - ax * Vector(want).dot(ax)
        if a.length < 1e-5 or b.length < 1e-5:
            return
        a.normalize()
        b.normalize()
        ang = math.atan2(ax.dot(a.cross(b)), a.dot(b))
        rotate_about(n, Matrix.Rotation(ang, 3, ax), bhead(n))

    def solve_ik_joint(a: Vector, b: Vector, l1: float, l2: float, pole: Vector) -> Vector:
        d = b - a
        dist = max(1e-4, min(d.length, l1 + l2 - 0.004))
        ax = d.normalized()
        x = (l1 * l1 - l2 * l2 + dist * dist) / (2.0 * dist)
        h = math.sqrt(max(l1 * l1 - x * x, 0.0))
        p = pole - ax * pole.dot(ax)
        if p.length < 1e-5:
            p = Vector((0.0, 0.0, 1.0)).cross(ax)
        p.normalize()
        return a + ax * x + p * h

    def curl_fingers(side: str, angle_deg: float = 56.0) -> None:
        for finger in ("index", "middle", "ring", "pinky"):
            for seg in ("01", "02", "03"):
                bname = f"{finger}_{seg}_{side}"
                if bname in pb:
                    pb[bname].rotation_mode = "XYZ"
                    pb[bname].rotation_euler = Euler((math.radians(angle_deg), 0.0, 0.0), "XYZ")
        for seg, ang in (("01", 24.0), ("02", 38.0), ("03", 30.0)):
            bname = f"thumb_{seg}_{side}"
            if bname in pb:
                pb[bname].rotation_mode = "XYZ"
                pb[bname].rotation_euler = Euler((0.0, 0.0, math.radians(ang if side == "l" else -ang)), "XYZ")
        update()

    return pb, rest, bhead, btail, blen, rotate_about, aim, roll_to, solve_ik_joint, curl_fingers


def build_crew_soldier(
    parent: bpy.types.Object,
    name_prefix: str,
    mats: dict,
    lod: int,
    pose: str,
) -> None:
    """Build an anatomical US Army soldier (MakeHuman MPFB) with full long-sleeve BDU, gloves, ALICE gear, & proper skeletal kinematics."""
    from bl_ext.blender_org.mpfb.services.humanservice import HumanService
    from bl_ext.blender_org.mpfb.services.locationservice import LocationService

    data_dir = LocationService.get_user_data()
    macro = {
        "gender": 1.0,
        "age": 0.50 if pose == "driver" else 0.58,
        "muscle": 0.82,
        "weight": 0.60,
        "proportions": 0.58,
        "height": 0.46 if pose == "driver" else 0.48,
        "cupsize": 0.5,
        "firmness": 0.5,
        "race": {"asian": 0.0, "caucasian": 1.0, "african": 0.0},
    }
    human = HumanService.create_human(macro_detail_dict=macro)
    rig = HumanService.add_builtin_rig(human, "game_engine")

    eyes_obj = HumanService.add_mhclo_asset(
        os.path.join(data_dir, "eyes/low-poly/low-poly.mhclo"), human, asset_type="Eyes", subdiv_levels=0
    )
    brows_obj = HumanService.add_mhclo_asset(
        os.path.join(data_dir, "eyebrows/eyebrow001/eyebrow001.mhclo"), human, asset_type="Eyebrows", subdiv_levels=0
    )
    # Full long-sleeve collared military BDU field jacket & trousers (zero bare jelly forearms!)
    suit_obj = HumanService.add_mhclo_asset(
        os.path.join(data_dir, "clothes/male_casualsuit01/male_casualsuit01.mhclo"),
        human,
        asset_type="Clothes",
        subdiv_levels=0,
    )
    boots_obj = HumanService.add_mhclo_asset(
        os.path.join(data_dir, "clothes/shoes03/shoes03.mhclo"), human, asset_type="Shoes", subdiv_levels=0
    )

    pb, rest, bhead, btail, blen, rotate_about, aim, roll_to, solve_ik_joint, curl_fingers = _pose_mpfb_bone_helpers(rig)

    # Transform mapping MPFB space (-Y forward, +X left, Z up) -> parent local space (+Y forward, -X left, Z up)
    if pose == "driver":
        offset = Vector((-0.37, -0.31, -0.10))
        yaw_offset = 0.0
        goggles_on_eyes = False
    else:
        # Standing cleanly in rear passenger well (seat backs end at TurretYaw Y=-0.22; knees stay behind Y=-0.40!)
        offset = Vector((-0.05, -0.70, -0.96))
        yaw_offset = math.radians(-12.0)
        goggles_on_eyes = False

    xform = Matrix.Translation(offset) @ Matrix.Rotation(math.pi + yaw_offset, 4, "Z")
    xform_inv = xform.inverted()

    def to_mpfb(pt_local: Vector) -> Vector:
        return xform_inv @ Vector(pt_local)

    # --- Pose Skeleton with Proper Clavicle, Spine, Dropped-Elbow Pole, & Wrist/Hand Kinematics ---
    if pose == "driver":
        # Natural upright seated posture resting against backrest (zero slouch, zero chicken-wing elbows!)
        rotate_about("spine_01", Matrix.Rotation(math.radians(6.0), 3, "X"), bhead("spine_01"))
        rotate_about("spine_02", Matrix.Rotation(math.radians(3.0), 3, "X"), bhead("spine_02"))
        rotate_about("neck_01", Matrix.Rotation(math.radians(-5.0), 3, "X"), bhead("neck_01"))
        rotate_about("head", Matrix.Rotation(math.radians(-4.0), 3, "X"), bhead("head"))

        # Roll clavicles gently forward so shoulder sockets follow the arms naturally
        rotate_about("clavicle_l", Matrix.Rotation(math.radians(-10.0), 3, "Z"), bhead("clavicle_l"))
        rotate_about("clavicle_r", Matrix.Rotation(math.radians(10.0), 3, "Z"), bhead("clavicle_r"))

        # Seated legs reaching cleanly to pedals
        for side, ankle_local in (("l", Vector((-0.47, 0.21, 0.56))), ("r", Vector((-0.27, 0.21, 0.56)))):
            ankle = to_mpfb(ankle_local)
            hip_pt = bhead("thigh_" + side)
            knee_pt = solve_ik_joint(hip_pt, ankle, blen("thigh_" + side), blen("calf_" + side), Vector((0.0, -0.7, 0.7)))
            aim("thigh_" + side, knee_pt)
            aim("calf_" + side, ankle)
            aim("foot_" + side, ankle + Vector((0.0, -0.14, 0.04)))

        # Hands gripping steering wheel rim at 9-and-3 with elbows dropped naturally DOWN along ribs!
        for side, hand_local, pole, palm_dir in (
            ("l", Vector((-0.55, 0.01, 0.99)), Vector((0.18, 0.28, -0.94)), Vector((-1.0, 0.0, 0.0))),
            ("r", Vector((-0.19, 0.01, 0.99)), Vector((-0.18, 0.28, -0.94)), Vector((1.0, 0.0, 0.0))),
        ):
            tgt = to_mpfb(hand_local)
            sh_pt = bhead("upperarm_" + side)
            el_pt = solve_ik_joint(sh_pt, tgt, blen("upperarm_" + side), blen("lowerarm_" + side), pole)
            aim("upperarm_" + side, el_pt)
            aim("lowerarm_" + side, tgt)
            roll_to("lowerarm_" + side, (0.0, -1.0, 0.0), palm_dir)
            aim("hand_" + side, tgt + Vector((0.0, -0.08, 0.06)))
            curl_fingers(side, 64.0)
    else:
        # Athletic FM 23-67 combat crouch: drop pelvis straight DOWN in armature Z (-0.16 m), lean FORWARD (+X in MPFB)!
        pb["pelvis"].matrix = Matrix.Translation(Vector((0.0, 0.0, -0.16))) @ pb["pelvis"].matrix
        bpy.context.view_layer.update()

        rotate_about("spine_01", Matrix.Rotation(math.radians(9.0), 3, "X"), bhead("spine_01"))
        rotate_about("spine_02", Matrix.Rotation(math.radians(7.0), 3, "X"), bhead("spine_02"))
        rotate_about("spine_03", Matrix.Rotation(math.radians(4.0), 3, "X"), bhead("spine_03"))
        # Counter-pitch neck & head UP (-X in MPFB) and turn right (+Z) to sight straight down the M60 barrel!
        rotate_about("neck_01", Matrix.Rotation(math.radians(-10.0), 3, "X") @ Matrix.Rotation(math.radians(6.0), 3, "Z"), bhead("neck_01"))
        rotate_about("head", Matrix.Rotation(math.radians(-8.0), 3, "X") @ Matrix.Rotation(math.radians(6.0), 3, "Z"), bhead("head"))

        # Natural shoulder clavicle engagement (left forward toward stock, right braced into buttplate)
        rotate_about("clavicle_l", Matrix.Rotation(math.radians(-12.0), 3, "Z"), bhead("clavicle_l"))
        rotate_about("clavicle_r", Matrix.Rotation(math.radians(10.0), 3, "Z"), bhead("clavicle_r"))

        # Balanced wide fighting stance planted on rear cargo floor strictly aft of front seats (zero knee-seat clipping!)
        for side, ankle_local in (("l", Vector((-0.18, -0.58, -0.90))), ("r", Vector((0.14, -0.80, -0.90)))):
            ankle = to_mpfb(ankle_local)
            hip_pt = bhead("thigh_" + side)
            knee_pt = solve_ik_joint(hip_pt, ankle, blen("thigh_" + side), blen("calf_" + side), Vector((0.0, -0.70, 0.20)))
            aim("thigh_" + side, knee_pt)
            aim("calf_" + side, ankle)
            aim("foot_" + side, ankle + Vector((0.0, -0.15, -0.02)))

        # Textbook ~92-deg bent-elbow M60 firing grip (FM 23-67):
        # Right shoulder (+0.17, -0.59, +0.24) -> dropped bent elbow (+0.14, -0.47, +0.02) -> gloved right hand wrapped on M60 pistol grip (Y=-0.21)!
        # Left shoulder (-0.20, -0.50, +0.24) -> dropped bent elbow (-0.22, -0.44, 0.00) -> gloved left hand cradling M60 buttstock/receiver!
        for side, wrist_local, hand_tip_local, pole, thumb_up_dir, curl_ang in (
            ("l", Vector((-0.068, -0.320, 0.168)), Vector((-0.010, -0.265, 0.212)), Vector((0.30, 0.15, -0.94)), Vector((0.0, 0.0, 1.0)), 68.0),
            ("r", Vector((0.032, -0.268, 0.140)), Vector((-0.002, -0.198, 0.148)), Vector((-0.26, 0.18, -0.95)), Vector((0.0, 0.0, 1.0)), 82.0),
        ):
            tgt = to_mpfb(wrist_local)
            tip = to_mpfb(hand_tip_local)
            sh_pt = bhead("upperarm_" + side)
            el_pt = solve_ik_joint(sh_pt, tgt, blen("upperarm_" + side), blen("lowerarm_" + side), pole)
            aim("upperarm_" + side, el_pt)
            aim("lowerarm_" + side, tgt)
            aim("hand_" + side, tip)
            # Align hand_r / hand_l rest thumb-up axis (+Z in MPFB) with vertical up so palms face inward onto grip/stock!
            roll_to("hand_" + side, (0.0, 0.0, 1.0), thumb_up_dir)
            curl_fingers(side, curl_ang)

    bpy.context.view_layer.update()

    # Capture posed head bone position AND FULL 3D orientation (yaw + pitch + roll) so helmet & goggles align 100% symmetrically!
    head_base_local = xform @ bhead("head")
    head_tip_local = xform @ btail("head")
    head_up = (head_tip_local - head_base_local).normalized()
    # Compute full orthonormal basis from posed head bone's right (+X) and up (+Z) axes
    rest_head_r = rest["head"][0].to_3x3().inverted() @ Vector((-1.0, 0.0, 0.0))  # MPFB -X = soldier's right
    head_right_mpfb = (pb["head"].matrix.to_3x3() @ rest_head_r).normalized()
    head_right = (xform.to_3x3() @ head_right_mpfb).normalized()
    head_fwd = head_up.cross(head_right).normalized()
    head_right = head_fwd.cross(head_up).normalized()
    head_rot = Matrix((head_right, head_fwd, head_up)).transposed().to_4x4()
    head_c = head_base_local.lerp(head_tip_local, 0.56)
    head_xf = Matrix.Translation(head_c) @ head_rot
    pelvis_local = xform @ bhead("pelvis")
    chest_local = xform @ bhead("spine_03")
    neck_base_local = xform @ bhead("neck_01")
    neck_tip_local = xform @ btail("neck_01")
    rest_s3_r = rest["spine_03"][0].to_3x3().inverted() @ Vector((-1.0, 0.0, 0.0))
    torso_right = (xform.to_3x3() @ (pb["spine_03"].matrix.to_3x3() @ rest_s3_r)).normalized()
    torso_up = ((xform @ btail("spine_03")) - chest_local).normalized()
    torso_fwd = torso_up.cross(torso_right).normalized()
    torso_right = torso_fwd.cross(torso_up).normalized()
    l_hand_pos = xform @ bhead("hand_l")
    r_hand_pos = xform @ bhead("hand_r")

    # Bake posed MPFB meshes into clean static objects under `parent`
    depsgraph = bpy.context.evaluated_depsgraph_get()
    skin_decimate = 0.55 if lod == 0 else (0.14 if lod == 1 else 0.02)
    suit_decimate = 0.85 if lod == 0 else (0.18 if lod == 1 else 0.025)

    def bake_mpfb_part(
        src_obj: bpy.types.Object,
        out_name: str,
        mat: bpy.types.Material,
        keep_uv: bool = True,
        uv_scale: float = 2.0,
        part_decimate: float = 1.0,
        bake_vcol: bool = True,
        split_gloves: bool = False,
    ) -> list[bpy.types.Object]:
        eval_obj = src_obj.evaluated_get(depsgraph)
        mesh = bpy.data.meshes.new_from_object(eval_obj)
        mesh.materials.clear()
        mesh.materials.append(mat)
        if split_gloves:
            mesh.materials.append(mats["rubber"])
        obj = bpy.data.objects.new(out_name, mesh)
        bpy.context.scene.collection.objects.link(obj)
        obj.parent = parent

        # Transform vertices from MPFB world coords into parent local coords
        bm = bmesh.new()
        bm.from_mesh(obj.data)
        bmesh.ops.transform(bm, matrix=xform, verts=bm.verts)
        bmesh.ops.recalc_face_normals(bm, faces=bm.faces)
        if split_gloves:
            # Assign dark tactical leather/Nomex glove material to all hand & finger faces!
            for f in bm.faces:
                fc = f.calc_center_median()
                if (fc - l_hand_pos).length < 0.145 or (fc - r_hand_pos).length < 0.145:
                    f.material_index = 1
        if not keep_uv or len(bm.loops.layers.uv) == 0:
            apply_box_uvs(bm, scale=uv_scale)
        bm.to_mesh(obj.data)
        bm.free()

        if part_decimate < 0.99 and len(obj.data.polygons) > 120:
            mod = obj.modifiers.new("Decimate", "DECIMATE")
            mod.ratio = part_decimate
            dg2 = bpy.context.evaluated_depsgraph_get()
            new_m = bpy.data.meshes.new_from_object(obj.evaluated_get(dg2))
            obj.modifiers.clear()
            old_m = obj.data
            obj.data = new_m
            bpy.data.meshes.remove(old_m)

        # Triangulate for crisp MikkTSpace tangents
        bm_tri = bmesh.new()
        bm_tri.from_mesh(obj.data)
        bmesh.ops.triangulate(bm_tri, faces=bm_tri.faces)
        bm_tri.to_mesh(obj.data)
        bm_tri.free()

        obj.data.polygons.foreach_set("use_smooth", [True] * len(obj.data.polygons))
        obj.data.update()
        if bake_vcol:
            bake_ao_and_dirt(obj)
        return [obj]

    # Full long-sleeve BDU uniform, shaded anatomical face + gloved tactical hands, eyes, eyebrows, & boots!
    bake_mpfb_part(human, f"{name_prefix}_Skin", mats["skin"], keep_uv=True, part_decimate=skin_decimate, split_gloves=True)
    bake_mpfb_part(suit_obj, f"{name_prefix}_Uniform", mats["uniform"], keep_uv=False, uv_scale=1.75, part_decimate=suit_decimate)
    if lod <= 1:
        bake_mpfb_part(boots_obj, f"{name_prefix}_Boots", mats["rubber"], keep_uv=True, part_decimate=0.40 if lod == 0 else 0.14)
        bake_mpfb_part(eyes_obj, f"{name_prefix}_Eyes", mats["goggles"], keep_uv=True, bake_vcol=False)
        bake_mpfb_part(brows_obj, f"{name_prefix}_Eyebrows", mats["rubber"], keep_uv=True, bake_vcol=False)

    # Remove temporary MPFB rig and source objects cleanly so only our baked crew meshes remain
    for tmp in (eyes_obj, brows_obj, suit_obj, boots_obj, human, rig):
        if tmp.name in bpy.data.objects:
            bpy.data.objects.remove(tmp, do_unlink=True)

    # --- High-Detail Tactical Kit Fitted Dynamically to the Posed MPFB Head & Torso ---
    bm_helmet = bmesh.new()
    bm_goggle_frame = bmesh.new()
    bm_goggle_lens = bmesh.new()
    bm_gear = bmesh.new()

    # Deep, low-slung Cold War US Army M1 Steel Helmet aligned with the posed head bone
    h_segs = 24 if lod == 0 else 12
    h_rings_spec = [
        (-0.052, 0.106, 0.128, -0.014),
        (-0.014, 0.105, 0.124, -0.006),
        (0.028, 0.102, 0.118, 0.000),
        (0.072, 0.086, 0.098, 0.000),
        (0.104, 0.052, 0.058, 0.000),
        (0.118, 0.005, 0.005, 0.000),
    ]
    h_rings = []
    for dz, rx, ry, y_off in h_rings_spec:
        ring = []
        for s in range(h_segs):
            ang = math.tau * s / h_segs
            vis_z = 0.018 * max(0.0, math.sin(ang)) - 0.016 * max(0.0, -math.sin(ang)) if dz < 0.0 else 0.0
            local_pt = Vector((rx * math.cos(ang), y_off + ry * math.sin(ang), dz + vis_z))
            ring.append(bm_helmet.verts.new(head_xf @ local_pt))
        h_rings.append(ring)
    for i in range(len(h_rings) - 1):
        for s in range(h_segs):
            sn = (s + 1) % h_segs
            bm_helmet.faces.new((h_rings[i][s], h_rings[i][sn], h_rings[i + 1][sn], h_rings[i + 1][s]))
    bm_helmet.faces.new(h_rings[-1])

    if lod <= 1:
        # Helmet chinstrap + elastic camo band + curved 3D SWDG Goggles (down over eyes on gunner!)
        chin_pts = [
            head_xf @ Vector((-0.086, -0.006, -0.030)),
            head_xf @ Vector((-0.066, 0.024, -0.076)),
            head_xf @ Vector((0.0, 0.048, -0.102)),
            head_xf @ Vector((0.066, 0.024, -0.076)),
            head_xf @ Vector((0.086, -0.006, -0.030)),
        ]
        bm_add_tube_path(bm_goggle_frame, chin_pts, 0.006, segments=8 if lod == 0 else 6)

        band_pts = [
            head_xf @ Vector((0.106 * math.cos(math.tau * k / 20), -0.004 + 0.123 * math.sin(math.tau * k / 20), 0.014))
            for k in range(20)
        ]
        bm_add_tube_path(bm_goggle_frame, band_pts, 0.0085, segments=6, closed=True)

        gz = 0.022 if not goggles_on_eyes else -0.018
        gy = 0.118 if not goggles_on_eyes else 0.098
        for side in (-1.0, 1.0):
            bm_add_sphere(bm_goggle_frame, head_xf @ Vector((side * 0.032, gy, gz)), (0.030, 0.016, 0.022), u_segs=10, v_segs=8)
            bm_add_sphere(bm_goggle_lens, head_xf @ Vector((side * 0.032, gy + 0.010, gz)), (0.024, 0.008, 0.016), u_segs=10, v_segs=8)

        # Olive neck cravat scarf aligned along the posed neck bone
        bm_add_cyl(bm_gear, neck_base_local, neck_tip_local + head_up * 0.015, 0.068, 0.062, segments=12 if lod == 0 else 8)

        # ALICE Pistol Belt, Y-Suspenders aligned to posed torso basis, Ammo Pouches, Canteen, & Buttpack
        bm_add_cyl(
            bm_gear,
            pelvis_local + Vector((0.0, 0.0, 0.02)),
            pelvis_local + Vector((0.0, 0.0, 0.075)),
            0.168,
            0.168,
            segments=16 if lod == 0 else 8,
        )
        for sx in (-0.11, 0.11):
            bm_add_box(bm_gear, pelvis_local + torso_right * sx + torso_fwd * 0.118 + Vector((0.0, 0.0, 0.045)), (0.076, 0.056, 0.105))
            # ALICE webbing suspender straps hugging the posed torso cleanly
            bm_add_tube_path(
                bm_gear,
                [
                    pelvis_local + torso_right * (sx * 0.90) + torso_fwd * 0.115 + Vector((0.0, 0.0, 0.06)),
                    chest_local + torso_right * (sx * 0.95) + torso_fwd * 0.125 + torso_up * 0.02,
                    chest_local + torso_right * (sx * 0.92) + torso_fwd * 0.01 + torso_up * 0.15,
                    chest_local + torso_right * (sx * 0.72) - torso_fwd * 0.125 + torso_up * 0.02,
                    pelvis_local + torso_right * (sx * 0.65) - torso_fwd * 0.125 + Vector((0.0, 0.0, 0.06)),
                ],
                0.015,
                segments=6,
            )
        if pose == "gunner":
            bm_add_box(bm_gear, pelvis_local - torso_fwd * 0.145 + Vector((0.0, 0.0, 0.045)), (0.19, 0.095, 0.135))
            bm_add_cyl(
                bm_gear,
                pelvis_local - torso_right * 0.14 - torso_fwd * 0.10 + Vector((0.0, 0.0, -0.01)),
                pelvis_local - torso_right * 0.14 - torso_fwd * 0.10 + Vector((0.0, 0.0, 0.10)),
                0.044,
                0.040,
                segments=10 if lod == 0 else 6,
            )

    finalize_mesh(f"{name_prefix}_Helmet", bm_helmet, mats["uniform"], parent, subsurf_levels=1 if lod == 0 else 0, smooth=True, uv_scale=2.2)
    if len(bm_gear.verts) > 0:
        finalize_mesh(f"{name_prefix}_Gear", bm_gear, mats["canvas"], parent, bevel_width=0.008 if lod == 0 else 0.0, smooth=True, uv_scale=2.4)
    else:
        bm_gear.free()
    if len(bm_goggle_frame.verts) > 0:
        finalize_mesh(f"{name_prefix}_GogglesFrame", bm_goggle_frame, mats["rubber"], parent, smooth=True)
        finalize_mesh(f"{name_prefix}_GogglesLens", bm_goggle_lens, mats["goggles"], parent, smooth=True, bake_vcol=False)
    else:
        bm_goggle_frame.free()
        bm_goggle_lens.free()


def build_stencil_markings(hull_parent: bpy.types.Object, mats: dict, lod: int) -> None:
    """Place crisp slightly-offset US Army hood star, flank stars, bumper codes, MLC 2 disc, and dashboard gauges."""
    bm = bmesh.new()
    eps = 0.0045

    # UV rects in Blender bottom-left UV coords (note image was flipped vertically on pack):
    # Top-left quadrant (Star): u 0.0..0.5, v 0.5..1.0
    uv_star = (0.02, 0.52, 0.48, 0.98)
    # Top-right quadrant (Yellow NATO MLC 2 disc): u 0.5..1.0, v 0.5..1.0
    uv_mlc = (0.54, 0.54, 0.96, 0.96)
    # Bottom-left upper ("US ARMY / 02B 4412"): u 0.0..0.5, v 0.25..0.50
    uv_usarmy = (0.01, 0.26, 0.49, 0.49)
    # Bottom-left lower ("3ID-CAV / A-12"): u 0.0..0.5, v 0.0..0.25
    uv_bumper = (0.01, 0.01, 0.49, 0.24)
    # Bottom-right (Dashboard gauge dials): u 0.5..1.0, v 0.0..0.5
    uv_gauges = (0.52, 0.14, 0.98, 0.36)

    # 1. Hood 5-point US Army Star conformed vertex-by-vertex onto the exact crowned/sloped hood surface!
    # Zero floating corners: follows exact piecewise-linear hood crown (x=0 -> z_crown, |x|=0.48*hw -> z_mid, |x|=hw -> z_side)
    hood_y0, hood_y1 = COWL_Y + 0.01, NOSE_Y + 0.02

    def hood_surface_z(px: float, py: float) -> float:
        ty = max(0.0, min(1.0, (py - hood_y0) / (hood_y1 - hood_y0)))
        hw = 0.465 - 0.038 * ty
        z_side = 1.028 - 0.042 * ty
        z_mid = 1.062 - 0.046 * ty
        z_crown = 1.076 - 0.048 * ty
        ax = abs(px)
        mid_x = hw * 0.48
        if ax <= mid_x:
            u_x = ax / max(mid_x, 1e-6)
            return z_crown * (1.0 - u_x) + z_mid * u_x
        u_x = min(1.0, (ax - mid_x) / max(hw - mid_x, 1e-6))
        return z_mid * (1.0 - u_x) + z_side * u_x

    uv_layer = bm.loops.layers.uv.verify()
    star_nx, star_ny = 6, 6
    x_min, x_max = -0.22, 0.22
    y_min, y_max = 0.72, 1.16
    u0, v0, u1, v1 = uv_star
    grid_verts = []
    for iy in range(star_ny + 1):
        row = []
        fy = iy / star_ny
        py = y_min + (y_max - y_min) * fy
        for ix in range(star_nx + 1):
            fx = ix / star_nx
            px = x_min + (x_max - x_min) * fx
            pz = hood_surface_z(px, py) + 0.0028
            row.append(bm.verts.new((px, py, pz)))
        grid_verts.append(row)
    for iy in range(star_ny):
        for ix in range(star_nx):
            f = bm.faces.new(
                (grid_verts[iy][ix], grid_verts[iy][ix + 1], grid_verts[iy + 1][ix + 1], grid_verts[iy + 1][ix])
            )
            uvs = [
                (u0 + (u1 - u0) * (ix / star_nx), v0 + (v1 - v0) * (iy / star_ny)),
                (u0 + (u1 - u0) * ((ix + 1) / star_nx), v0 + (v1 - v0) * (iy / star_ny)),
                (u0 + (u1 - u0) * ((ix + 1) / star_nx), v0 + (v1 - v0) * ((iy + 1) / star_ny)),
                (u0 + (u1 - u0) * (ix / star_nx), v0 + (v1 - v0) * ((iy + 1) / star_ny)),
            ]
            for loop, uv in zip(f.loops, uvs):
                loop[uv_layer].uv = uv

    # 2. Left & Right Rear Quarter Flank Stars
    for side in (-1.0, 1.0):
        x = side * (BODY_HW + eps)
        if side > 0:
            corners = (
                Vector((x, -0.78, 0.64)),
                Vector((x, -0.52, 0.64)),
                Vector((x, -0.52, 0.90)),
                Vector((x, -0.78, 0.90)),
            )
        else:
            corners = (
                Vector((x, -0.52, 0.64)),
                Vector((x, -0.78, 0.64)),
                Vector((x, -0.78, 0.90)),
                Vector((x, -0.52, 0.90)),
            )
        bm_add_decal_quad(bm, corners, uv_star)

        # Hood side "US ARMY / 02B 4412" stencil strictly on flat vertical hood skirt (clear of top/bottom bevels & fender!)
        hy0, hy1 = 0.64, 1.06
        ty0 = (hy0 - hood_y0) / (hood_y1 - hood_y0)
        ty1 = (hy1 - hood_y0) / (hood_y1 - hood_y0)
        hx0 = side * (0.465 - 0.038 * ty0 + 0.0085)
        hx1 = side * (0.465 - 0.038 * ty1 + 0.0085)
        hz0_top = 1.028 - 0.042 * ty0 - 0.011
        hz1_top = 1.028 - 0.042 * ty1 - 0.011
        hz0_bot = 1.028 - 0.042 * ty0 - 0.057
        hz1_bot = 1.028 - 0.042 * ty1 - 0.057
        if side > 0:
            hc = (
                Vector((hx0, hy0, hz0_bot)),
                Vector((hx1, hy1, hz1_bot)),
                Vector((hx1, hy1, hz1_top)),
                Vector((hx0, hy0, hz0_top)),
            )
        else:
            hc = (
                Vector((hx1, hy1, hz1_bot)),
                Vector((hx0, hy0, hz0_bot)),
                Vector((hx0, hy0, hz0_top)),
                Vector((hx1, hy1, hz1_top)),
            )
        bm_add_decal_quad(bm, hc, uv_usarmy)

    # 3. Yellow NATO Bridge Class "2" Disc on front-right grille corner
    by = NOSE_Y + 0.025
    bm_add_decal_quad(
        bm,
        (
            Vector((0.26, by, 0.56)),
            Vector((0.12, by, 0.56)),
            Vector((0.12, by, 0.70)),
            Vector((0.26, by, 0.70)),
        ),
        uv_mlc,
    )

    # 4. Front Bumper Stencil ("3ID-CAV / A-12") centered cleanly clear of tow cable
    fb_y = 1.692
    bm_add_decal_quad(
        bm,
        (
            Vector((-0.08, fb_y, 0.475)),
            Vector((-0.34, fb_y, 0.475)),
            Vector((-0.34, fb_y, 0.562)),
            Vector((-0.08, fb_y, 0.562)),
        ),
        uv_bumper,
    )

    # 5. Dashboard Instrument Gauge Cluster (facing driver -Y)
    if lod <= 1:
        dy = 0.200
        bm_add_decal_quad(
            bm,
            (
                Vector((-0.51, dy, 0.90)),
                Vector((-0.21, dy, 0.90)),
                Vector((-0.21, dy, 1.00)),
                Vector((-0.51, dy, 1.00)),
            ),
            uv_gauges,
        )

    finalize_mesh("Hull_USArmyMarkings", bm, mats["markings"], hull_parent, smooth=False, auto_uv=False, bake_vcol=False)


# ---------------------------------------------------------------------------
# Full Vehicle Assembly & GLB Export Pipeline
# ---------------------------------------------------------------------------


def generate_vest_pbr_maps(size: int = 512) -> tuple[np.ndarray, np.ndarray, np.ndarray]:
    """Generate strictly matte olive-drab ballistic nylon cloth for US Army M69 flak vests."""
    base = np.array([0.215, 0.252, 0.172], dtype=np.float32)
    u = np.linspace(0.0, 1.0, size, endpoint=False, dtype=np.float32)
    uu, vv = np.meshgrid(u, u)
    weave = 0.5 + 0.25 * np.sin(uu * math.tau * 84.0) + 0.25 * np.sin(vv * math.tau * 84.0)
    wrinkle = tileable_fbm(size, 6, 4, seed=1901)
    albedo = base * (0.85 + 0.26 * wrinkle[..., None] + (weave[..., None] - 0.5) * 0.08)
    normal = height_to_normal(0.5 + weave * 0.24 + wrinkle * 0.34, strength=3.4)
    ao = np.clip(0.82 + 0.18 * wrinkle, 0.68, 1.0)
    rough = np.full((size, size), 0.93, dtype=np.float32)
    metal = np.zeros((size, size), dtype=np.float32)
    return np.clip(albedo, 0.0, 1.0), normal, np.stack([ao, rough, metal], axis=-1)


def build_materials(lod: int) -> dict[str, bpy.types.Material]:
    """Generate and pack all PBR materials once per scene (higher res on LOD 0/1)."""
    tex_scale = 1 if lod == 0 else (2 if lod == 1 else 4)
    armor_maps = generate_armor_pbr_maps(1024 // tex_scale)
    trim_maps = generate_trim_pbr_maps(512 // tex_scale)
    canvas_maps = generate_canvas_pbr_maps(512 // tex_scale)
    vest_maps = generate_vest_pbr_maps(512 // tex_scale)
    steel_maps = generate_gunmetal_pbr_maps(512 // tex_scale)
    brass_maps = generate_brass_pbr_maps(max(128, 256 // tex_scale))
    uniform_maps = generate_uniform_pbr_maps(512 // tex_scale)
    skin_maps = generate_skin_pbr_maps(max(128, 256 // tex_scale))
    wood_maps = generate_wood_pbr_maps(max(128, 256 // tex_scale))
    rubber_maps = generate_rubber_pbr_maps(512 // tex_scale)

    mats = {
        "armor": make_pbr_material("M151_ArmorPBR", *armor_maps, normal_strength=0.92, use_vcol=True),
        "trim": make_pbr_material("M151_TrimPBR", *trim_maps, normal_strength=0.75, use_vcol=True),
        "canvas": make_pbr_material("M151_CanvasPBR", *canvas_maps, normal_strength=1.05, use_vcol=True),
        "vest": make_pbr_material("M151_VestPBR", *vest_maps, normal_strength=0.95, use_vcol=True),
        "gunmetal": make_pbr_material("M151_GunmetalPBR", *steel_maps, normal_strength=0.68, use_vcol=True),
        "brass": make_pbr_material("M151_BrassPBR", *brass_maps, normal_strength=0.35, use_vcol=False),
        "uniform": make_pbr_material("M151_UniformPBR", *uniform_maps, normal_strength=0.95, use_vcol=True),
        "skin": make_pbr_material("M151_SkinPBR", *skin_maps, normal_strength=0.40, use_vcol=True),
        "wood": make_pbr_material("M151_WoodPBR", *wood_maps, normal_strength=0.70, use_vcol=True),
        "rubber": make_pbr_material("M151_RubberPBR", *rubber_maps, normal_strength=0.80, use_vcol=True),
        "glass": make_windshield_glass_material(512 // tex_scale),
        "headlight": make_optics_material("M151_Headlight_Optics", (0.52, 0.56, 0.54), roughness=0.08, metallic=0.82, alpha=1.0),
        "amber": make_optics_material("M151_Amber_Optics", (0.78, 0.42, 0.05), roughness=0.14, metallic=0.18, alpha=1.0),
        "tailred": make_optics_material("M151_TailRed_Optics", (0.58, 0.06, 0.05), roughness=0.16, metallic=0.10, alpha=1.0),
        "goggles": make_optics_material("M151_Goggles_Optics", (0.08, 0.11, 0.13), roughness=0.05, metallic=0.45, alpha=1.0),
        "markings": make_markings_material(),
        # Running-gear motion materials (converted to vehicle_weathering_motion.gdshader by vehicle_import.gd)
        "motion_rubber": make_motion_material("M151_Rubber", "1d1e1e", roughness=0.92, metallic=0.0),
        "motion_rim": make_motion_material("M151_PaintDark", "434c38", roughness=0.74, metallic=0.0),
        "motion_hub": make_motion_material("M151_DarkSteel", "303539", roughness=0.38, metallic=0.80),
    }
    for mat in mats.values():
        mat.use_fake_user = True
    return mats


def _setup_cycles_bake_engine(samples: int = 16) -> None:
    scene = bpy.context.scene
    scene.render.engine = "CYCLES"
    scene.cycles.device = "CPU"
    scene.cycles.samples = samples
    scene.cycles.use_denoising = False
    scene.cycles.bake_type = "EMIT"


def bake_hull_cycles_pbr(mats: dict, lod: int) -> None:
    """Unwrap unified armor hull + hood and bake Cycles raytraced Albedo, ORM, and Bevel+MicroGrain Normal maps.

    Replaces repeating tile seams with true seamless 3D World-Space MERDC Winter Verdant camo,
    raytraced Cycles Ambient Occlusion from the entire assembled vehicle, curvature edge wear
    strictly on real corners, lower-hull European mud/wheel-arch splash, and top-surface dust.
    """
    body_obj = bpy.data.objects.get("Hull_BodyArmor")
    hood_obj = bpy.data.objects.get("Hull_Hood")
    if body_obj is None:
        return

    # Join Hull_Hood into Hull_BodyArmor so all body armor shares one coherent non-overlapping UV atlas
    bpy.ops.object.select_all(action="DESELECT")
    body_obj.select_set(True)
    if hood_obj is not None:
        hood_obj.select_set(True)
    bpy.context.view_layer.objects.active = body_obj
    if hood_obj is not None:
        bpy.ops.object.join()

    # Smart UV Project cleanly in Edit mode (zero overlapping islands, zero wallpaper stretching!)
    bpy.ops.object.mode_set(mode="EDIT")
    bpy.ops.mesh.select_all(action="SELECT")
    bpy.ops.uv.smart_project(angle_limit=math.radians(66.0), island_margin=0.008)
    bpy.ops.object.mode_set(mode="OBJECT")

    bake_size = 1024 if lod == 0 else (768 if lod == 1 else 512)
    _setup_cycles_bake_engine(samples=16 if lod == 0 else 8)

    # Build temporary Cycles World-Space Weathering node graph
    bake_mat = bpy.data.materials.new(name="_M151_CyclesBakeMat")
    bake_mat.use_nodes = True
    nt = bake_mat.node_tree
    nt.nodes.clear()

    out_node = nt.nodes.new("ShaderNodeOutputMaterial")
    emit_node = nt.nodes.new("ShaderNodeEmission")
    bsdf_norm = nt.nodes.new("ShaderNodeBsdfPrincipled")

    geom = nt.nodes.new("ShaderNodeNewGeometry")
    sep_pos = nt.nodes.new("ShaderNodeSeparateXYZ")
    sep_nrm = nt.nodes.new("ShaderNodeSeparateXYZ")
    nt.links.new(geom.outputs["Position"], sep_pos.inputs["Vector"])
    nt.links.new(geom.outputs["Normal"], sep_nrm.inputs["Vector"])

    # 1) Seamless 3D World-Space 4-color MERDC Winter Verdant camo (NO UV seams anywhere!)
    def make_noise(scale: float, detail: float, roughness: float, offset: tuple[float, float, float]):
        vec_add = nt.nodes.new("ShaderNodeVectorMath")
        vec_add.operation = "ADD"
        vec_add.inputs[1].default_value = offset
        nt.links.new(geom.outputs["Position"], vec_add.inputs[0])
        n = nt.nodes.new("ShaderNodeTexNoise")
        n.inputs["Scale"].default_value = scale
        n.inputs["Detail"].default_value = detail
        n.inputs["Roughness"].default_value = roughness
        nt.links.new(vec_add.outputs["Vector"], n.inputs["Vector"])
        return n

    n_drab = make_noise(1.15, 5.0, 0.52, (1.7, 3.1, 0.4))
    n_sand = make_noise(1.45, 5.0, 0.54, (8.3, 1.9, 5.2))
    n_black = make_noise(1.85, 4.0, 0.50, (4.2, 9.7, 2.6))
    n_mottle = make_noise(5.5, 6.0, 0.62, (0.3, 2.4, 7.1))
    n_fine = make_noise(38.0, 4.0, 0.65, (6.1, 5.3, 1.2))
    n_mud = make_noise(4.2, 6.0, 0.66, (2.2, 8.8, 3.4))

    def ramp_step(src_out, e0: float, e1: float):
        r = nt.nodes.new("ShaderNodeMapRange")
        r.clamp = True
        r.inputs["From Min"].default_value = e0
        r.inputs["From Max"].default_value = e1
        nt.links.new(src_out, r.inputs["Value"])
        return r.outputs["Result"]

    m_drab = ramp_step(n_drab.outputs["Fac"], 0.47, 0.52)
    m_sand = ramp_step(n_sand.outputs["Fac"], 0.59, 0.635)
    m_black = ramp_step(n_black.outputs["Fac"], 0.63, 0.67)

    def mix_col(fac, c_a, c_b):
        m = nt.nodes.new("ShaderNodeMix")
        m.data_type = "RGBA"
        m.blend_type = "MIX"
        if isinstance(fac, float):
            m.inputs["Factor"].default_value = fac
        else:
            nt.links.new(fac, m.inputs["Factor"])
        if isinstance(c_a, tuple):
            m.inputs[6].default_value = c_a
        else:
            nt.links.new(c_a, m.inputs[6])
        if isinstance(c_b, tuple):
            m.inputs[7].default_value = c_b
        else:
            nt.links.new(c_b, m.inputs[7])
        return m.outputs[2]

    # Authentic linear-space MERDC Winter Verdant CARC tones
    c_green = (0.055, 0.078, 0.036, 1.0)
    c_drab = (0.118, 0.088, 0.044, 1.0)
    c_sand = (0.285, 0.215, 0.115, 1.0)
    c_black = (0.015, 0.016, 0.014, 1.0)
    c_mud = (0.078, 0.058, 0.034, 1.0)
    c_dust = (0.220, 0.185, 0.125, 1.0)
    c_steel = (0.220, 0.230, 0.240, 1.0)

    camo = mix_col(m_drab, c_green, c_drab)
    camo = mix_col(m_sand, camo, c_sand)
    camo = mix_col(m_black, camo, c_black)

    # Subtle paint mottle variation
    mottle_dark = nt.nodes.new("ShaderNodeMix")
    mottle_dark.data_type = "RGBA"
    mottle_dark.blend_type = "MULTIPLY"
    mottle_dark.inputs["Factor"].default_value = 0.28
    nt.links.new(camo, mottle_dark.inputs[6])
    nt.links.new(n_mottle.outputs["Color"], mottle_dark.inputs[7])
    paint_col = mottle_dark.outputs[2]

    # 2) World-Z Dried European Mud & Wheel-Well Splash (strictly lower sills Z < 0.72 + noise!)
    z_mud_base = ramp_step(sep_pos.outputs["Z"], 0.74, 0.38)
    mud_mul = nt.nodes.new("ShaderNodeMath")
    mud_mul.operation = "MULTIPLY"
    nt.links.new(z_mud_base, mud_mul.inputs[0])
    nt.links.new(ramp_step(n_mud.outputs["Fac"], 0.32, 0.72), mud_mul.inputs[1])
    mud_mask = mud_mul.outputs["Value"]
    paint_col = mix_col(mud_mask, paint_col, c_mud)

    # 3) Subtle Horizontal Top-Surface Sun Dust (Normal.Z > 0.65)
    up_mask = ramp_step(sep_nrm.outputs["Z"], 0.65, 0.95)
    dust_mul = nt.nodes.new("ShaderNodeMath")
    dust_mul.operation = "MULTIPLY"
    nt.links.new(up_mask, dust_mul.inputs[0])
    dust_scale = nt.nodes.new("ShaderNodeMath")
    dust_scale.operation = "MULTIPLY"
    dust_scale.inputs[1].default_value = 0.22
    nt.links.new(n_mottle.outputs["Fac"], dust_scale.inputs[0])
    nt.links.new(dust_scale.outputs["Value"], dust_mul.inputs[1])
    paint_col = mix_col(dust_mul.outputs["Value"], paint_col, c_dust)

    # 4) REAL Curvature Edge Wear strictly on physical geometric edges (Pointiness * noise)!
    edge_raw = ramp_step(geom.outputs["Pointiness"], 0.514, 0.565)
    edge_mul = nt.nodes.new("ShaderNodeMath")
    edge_mul.operation = "MULTIPLY"
    nt.links.new(edge_raw, edge_mul.inputs[0])
    nt.links.new(ramp_step(n_mottle.outputs["Fac"], 0.40, 0.76), edge_mul.inputs[1])
    edge_mask = edge_mul.outputs["Value"]
    paint_col = mix_col(edge_mask, paint_col, c_steel)

    # 5) REAL Raytraced Cycles Ambient Occlusion from the entire assembled vehicle (tires, seats, grille, stowage, crew!)
    ao_node = nt.nodes.new("ShaderNodeAmbientOcclusion")
    ao_node.samples = 12 if lod == 0 else 6
    ao_node.only_local = False
    ao_node.inputs["Distance"].default_value = 0.55

    ao_gamma = nt.nodes.new("ShaderNodeMath")
    ao_gamma.operation = "POWER"
    ao_gamma.inputs[1].default_value = 1.35
    nt.links.new(ao_node.outputs["AO"], ao_gamma.inputs[0])

    ao_remap = nt.nodes.new("ShaderNodeMapRange")
    ao_remap.clamp = True
    ao_remap.inputs["From Min"].default_value = 0.0
    ao_remap.inputs["From Max"].default_value = 1.0
    ao_remap.inputs["To Min"].default_value = 0.24
    ao_remap.inputs["To Max"].default_value = 1.0
    nt.links.new(ao_gamma.outputs["Value"], ao_remap.inputs["Value"])

    ao_mul = nt.nodes.new("ShaderNodeMix")
    ao_mul.data_type = "RGBA"
    ao_mul.blend_type = "MULTIPLY"
    ao_mul.inputs["Factor"].default_value = 1.0
    nt.links.new(paint_col, ao_mul.inputs[6])
    nt.links.new(ao_remap.outputs["Result"], ao_mul.inputs[7])
    final_albedo = ao_mul.outputs[2]

    # 6) ORM Combine (R = Raytraced AO, G = Roughness, B = Metallic)
    # Matte CARC = 0.80, Mud = 0.94, Bare steel edges = 0.34
    rough_base = nt.nodes.new("ShaderNodeMapRange")
    rough_base.clamp = True
    rough_base.inputs["From Min"].default_value = 0.0
    rough_base.inputs["From Max"].default_value = 1.0
    rough_base.inputs["To Min"].default_value = 0.78
    rough_base.inputs["To Max"].default_value = 0.94
    nt.links.new(mud_mask, rough_base.inputs["Value"])

    rough_edge = nt.nodes.new("ShaderNodeMix")
    rough_edge.data_type = "FLOAT"
    nt.links.new(edge_mask, rough_edge.inputs["Factor"])
    nt.links.new(rough_base.outputs["Result"], rough_edge.inputs[2])
    rough_edge.inputs[3].default_value = 0.34

    metal_edge = nt.nodes.new("ShaderNodeMath")
    metal_edge.operation = "MULTIPLY"
    metal_edge.inputs[1].default_value = 0.82
    nt.links.new(edge_mask, metal_edge.inputs[0])

    orm_comb = nt.nodes.new("ShaderNodeCombineColor")
    nt.links.new(ao_remap.outputs["Result"], orm_comb.inputs["Red"])
    nt.links.new(rough_edge.outputs[0], orm_comb.inputs["Green"])
    nt.links.new(metal_edge.outputs["Value"], orm_comb.inputs["Blue"])

    # 7) Bevel + Micro-Grain Normal Map source (subtle real CARC texture + soft beveled edges, ZERO random tile seams!)
    bevel_node = nt.nodes.new("ShaderNodeBevel")
    bevel_node.samples = 4
    bevel_node.inputs["Radius"].default_value = 0.008
    bump_node = nt.nodes.new("ShaderNodeBump")
    bump_node.inputs["Strength"].default_value = 0.14
    bump_node.inputs["Distance"].default_value = 0.003
    nt.links.new(n_fine.outputs["Fac"], bump_node.inputs["Height"])
    nt.links.new(bevel_node.outputs["Normal"], bump_node.inputs["Normal"])
    nt.links.new(bump_node.outputs["Normal"], bsdf_norm.inputs["Normal"])

    # Active bake target image node
    tex_target = nt.nodes.new("ShaderNodeTexImage")
    nt.nodes.active = tex_target

    # Hide alpha decal quads & transparent glass during Cycles AO bake so they never cast dark rectangular shadows!
    hidden_for_bake = []
    for obj in bpy.data.objects:
        if obj.name in ("Hull_USArmyMarkings", "Hull_WindshieldGlass"):
            hidden_for_bake.append(obj)
            obj.hide_render = True

    orig_mat = body_obj.data.materials[0]
    body_obj.data.materials[0] = bake_mat

    bpy.ops.object.select_all(action="DESELECT")
    body_obj.select_set(True)
    bpy.context.view_layer.objects.active = body_obj

    # Bake 1: Albedo (sRGB)
    img_alb = bpy.data.images.new(f"M151_ArmorBaked_Albedo_L{lod}", bake_size, bake_size, alpha=False)
    img_alb.colorspace_settings.name = "sRGB"
    tex_target.image = img_alb
    nt.links.new(final_albedo, emit_node.inputs["Color"])
    nt.links.new(emit_node.outputs["Emission"], out_node.inputs["Surface"])
    bpy.ops.object.bake(type="EMIT", margin=8)
    img_alb.pack()

    # Bake 2: ORM (Non-Color)
    img_orm = bpy.data.images.new(f"M151_ArmorBaked_ORM_L{lod}", bake_size, bake_size, alpha=False)
    img_orm.colorspace_settings.name = "Non-Color"
    tex_target.image = img_orm
    nt.links.new(orm_comb.outputs["Color"], emit_node.inputs["Color"])
    bpy.ops.object.bake(type="EMIT", margin=8)
    img_orm.pack()

    # Bake 3: Tangent-Space Normal Map (Bevel + fine CARC micro-grain, Non-Color)
    img_nrm = bpy.data.images.new(f"M151_ArmorBaked_Normal_L{lod}", bake_size, bake_size, alpha=False)
    img_nrm.colorspace_settings.name = "Non-Color"
    tex_target.image = img_nrm
    nt.links.new(bsdf_norm.outputs["BSDF"], out_node.inputs["Surface"])
    bpy.ops.object.bake(type="NORMAL", margin=8)
    img_nrm.pack()

    for obj in hidden_for_bake:
        obj.hide_render = False

    # Rewire M151_ArmorPBR cleanly to the 3 Cycles-baked images (without double-multiplying vertex AO!)
    mat_nt = orig_mat.node_tree
    mat_nt.nodes.clear()
    m_out = mat_nt.nodes.new("ShaderNodeOutputMaterial")
    m_bsdf = mat_nt.nodes.new("ShaderNodeBsdfPrincipled")
    mat_nt.links.new(m_bsdf.outputs["BSDF"], m_out.inputs["Surface"])

    t_alb = mat_nt.nodes.new("ShaderNodeTexImage")
    t_alb.image = img_alb
    mat_nt.links.new(t_alb.outputs["Color"], m_bsdf.inputs["Base Color"])

    t_orm = mat_nt.nodes.new("ShaderNodeTexImage")
    t_orm.image = img_orm
    s_orm = mat_nt.nodes.new("ShaderNodeSeparateColor")
    mat_nt.links.new(t_orm.outputs["Color"], s_orm.inputs["Color"])
    mat_nt.links.new(s_orm.outputs["Green"], m_bsdf.inputs["Roughness"])
    mat_nt.links.new(s_orm.outputs["Blue"], m_bsdf.inputs["Metallic"])

    t_nrm = mat_nt.nodes.new("ShaderNodeTexImage")
    t_nrm.image = img_nrm
    n_map = mat_nt.nodes.new("ShaderNodeNormalMap")
    n_map.inputs["Strength"].default_value = 0.85
    mat_nt.links.new(t_nrm.outputs["Color"], n_map.inputs["Color"])
    mat_nt.links.new(n_map.outputs["Normal"], m_bsdf.inputs["Normal"])

    body_obj.data.materials[0] = orig_mat
    bpy.data.materials.remove(bake_mat)

    # Re-triangulate so MikkTSpace tangents match the new Smart UV atlas cleanly!
    bm_tri = bmesh.new()
    bm_tri.from_mesh(body_obj.data)
    bmesh.ops.triangulate(bm_tri, faces=bm_tri.faces)
    bm_tri.to_mesh(body_obj.data)
    bm_tri.free()
    body_obj.data.polygons.foreach_set("use_smooth", [True] * len(body_obj.data.polygons))
    body_obj.data.update()


def bake_crew_cycles_vertex_ao(lod: int) -> None:
    """Bake real Cycles raytraced Ambient Occlusion into crew uniform & face vertex colors (kills flat jelly shading!)."""
    if lod == 2:
        return
    targets = [
        obj
        for obj in bpy.data.objects
        if obj.type == "MESH" and (obj.name.startswith("CrewDriver_") or obj.name.startswith("CrewGunner_"))
        and (obj.name.endswith("_Uniform") or obj.name.endswith("_Skin") or obj.name.endswith("_Gear"))
    ]
    if not targets:
        return

    _setup_cycles_bake_engine(samples=12 if lod == 0 else 6)
    ao_mat = bpy.data.materials.new(name="_M151_CrewAOBake")
    ao_mat.use_nodes = True
    nt = ao_mat.node_tree
    nt.nodes.clear()
    out_n = nt.nodes.new("ShaderNodeOutputMaterial")
    em_n = nt.nodes.new("ShaderNodeEmission")
    ao_n = nt.nodes.new("ShaderNodeAmbientOcclusion")
    ao_n.samples = 12 if lod == 0 else 6
    ao_n.only_local = False
    ao_n.inputs["Distance"].default_value = 0.28
    remap = nt.nodes.new("ShaderNodeMapRange")
    remap.clamp = True
    remap.inputs["To Min"].default_value = 0.28
    remap.inputs["To Max"].default_value = 1.0
    nt.links.new(ao_n.outputs["AO"], remap.inputs["Value"])
    nt.links.new(remap.outputs["Result"], em_n.inputs["Color"])
    nt.links.new(em_n.outputs["Emission"], out_n.inputs["Surface"])

    for obj in targets:
        if "Col" not in obj.data.color_attributes:
            obj.data.color_attributes.new(name="Col", type="BYTE_COLOR", domain="CORNER")
        obj.data.color_attributes.active_color = obj.data.color_attributes["Col"]
        saved_mats = list(obj.data.materials)
        for i in range(len(obj.data.materials)):
            obj.data.materials[i] = ao_mat
        bpy.ops.object.select_all(action="DESELECT")
        obj.select_set(True)
        bpy.context.view_layer.objects.active = obj
        bpy.ops.object.bake(type="EMIT", target="VERTEX_COLORS")
        for i, m in enumerate(saved_mats):
            obj.data.materials[i] = m

    bpy.data.materials.remove(ao_mat)


def build_m151a2(lod: int) -> dict[str, bpy.types.Object]:
    """Assemble the complete M151A2 MUTT scene hierarchy for the requested LOD (0, 1, or 2)."""
    clear_scene()
    mats = build_materials(lod)

    root = create_empty("M151A2_Root")
    hull = create_empty("Hull", parent=root)
    left_track = create_empty("LeftTrack", parent=hull)
    right_track = create_empty("RightTrack", parent=hull)
    crew_driver = create_empty("CrewDriver", parent=hull)

    turret_yaw = create_empty("TurretYaw", location=TURRET_POS, parent=hull)
    crew_gunner = create_empty("CrewGunner", parent=turret_yaw)
    gun_pitch = create_empty("GunPitch", location=GUN_PITCH_OFFSET, parent=turret_yaw)
    barrel_recoil = create_empty("BarrelRecoil", location=BARREL_RECOIL_OFFSET, parent=gun_pitch)
    muzzle = create_empty("Muzzle", location=MUZZLE_OFFSET, parent=barrel_recoil)

    build_body_tub_and_hood(hull, mats, lod)
    build_undercarriage_and_suspension(hull, mats, lod)
    build_exterior_kit_and_rops(hull, mats, lod)
    build_interior_cockpit(hull, mats, lod)
    build_stencil_markings(hull, mats, lod)
    build_spinning_wheels(left_track, right_track, mats, lod)
    build_m4_pedestal_and_m60(hull, turret_yaw, gun_pitch, barrel_recoil, mats, lod)

    # Anatomical MakeHuman (MPFB) US Army Recon Crew with full BDU sleeves, gloves, & proper skeletal kinematics
    build_crew_soldier(crew_driver, "CrewDriver", mats, lod, pose="driver")
    build_crew_soldier(crew_gunner, "CrewGunner", mats, lod, pose="gunner")

    bpy.context.view_layer.update()

    # Cycles Raytraced PBR Baking (seamless 3D MERDC + real raytraced AO + real edge wear + mud/dust + crew AO!)
    bake_hull_cycles_pbr(mats, lod)
    bake_crew_cycles_vertex_ao(lod)

    bpy.context.view_layer.update()
    return {
        "root": root,
        "Hull": hull,
        "LeftTrack": left_track,
        "RightTrack": right_track,
        "TurretYaw": turret_yaw,
        "GunPitch": gun_pitch,
        "BarrelRecoil": barrel_recoil,
        "Muzzle": muzzle,
        "CrewDriver": crew_driver,
        "CrewGunner": crew_gunner,
    }


def collect_mesh_stats() -> dict:
    depsgraph = bpy.context.evaluated_depsgraph_get()
    total_tris = total_verts = mesh_count = 0
    materials = set()
    for obj in bpy.data.objects:
        if obj.type != "MESH":
            continue
        mesh_count += 1
        eval_obj = obj.evaluated_get(depsgraph)
        mesh = eval_obj.to_mesh()
        mesh.calc_loop_triangles()
        total_tris += len(mesh.loop_triangles)
        total_verts += len(mesh.vertices)
        for mat in obj.data.materials:
            if mat:
                materials.add(mat.name)
        eval_obj.to_mesh_clear()
    return {
        "triangles": total_tris,
        "vertices": total_verts,
        "mesh_parts": mesh_count,
        "materials": len(materials),
    }


def export_all_lods(out_dir: Path) -> dict:
    out_dir.mkdir(parents=True, exist_ok=True)
    lod_entries = []
    roles = ("close", "rts", "distant")

    for lod in (2, 1, 0):
        build_m151a2(lod)
        fname = "m151a2.glb" if lod == 0 else f"m151a2_lod{lod}.glb"
        glb_path = out_dir / fname
        bpy.ops.export_scene.gltf(
            filepath=str(glb_path),
            export_format="GLB",
            export_yup=True,
            export_apply=True,
            export_materials="EXPORT",
            export_image_format="AUTO",
            export_texcoords=True,
            export_normals=True,
            export_tangents=True,
            export_vertex_color="ACTIVE",
        )
        stats = collect_mesh_stats()
        lod_entries.append(
            {
                "file": fname,
                "triangles": stats["triangles"],
                "vertices": stats["vertices"],
                "mesh_parts": stats["mesh_parts"],
                "materials": stats["materials"],
                "bytes": glb_path.stat().st_size,
                "lod": lod,
                "role": roles[lod],
            }
        )
        print(
            f"[m151a2] LOD{lod} ({roles[lod]}): {stats['triangles']:,} tris, "
            f"{stats['mesh_parts']} parts, {glb_path.stat().st_size / 1024:.1f} KB -> {glb_path.name}"
        )

    lod_entries.sort(key=lambda e: e["lod"])
    manifest = {
        "asset": "US Army M151A2 MUTT 4x4 Tactical Recon Jeep (High-Detail Blender PBR)",
        "configuration": (
            "Cold War 1979-1982 US Army M151A2 MUTT with MERDC Winter Verdant 4-color PBR armor maps "
            "(albedo, tangent-space normal, ORM), sculpted open tub with scalloped doorways, horizontal 5-slat "
            "grille, visible 4x4 helical coil-spring suspension, 7.00-16 NDCC spinning wheels, folded soft-top "
            "bows, rolled rear canvas, 5-gal jerrycan, AN/VRC-46 radio, unobstructed 360-deg M4 pedestal with "
            "7.62mm M60 GPMG and linked brass ammo belt, and sculpted US Army crew in M69 flak vests"
        ),
        "units": "meters",
        "up": "+Y",
        "forward": "-Z",
        "authoring_tool": f"Blender {bpy.app.version_string}",
        "track_gauge": round(X_WHEEL * 2.0, 3),
        "track_wrap": TRACK_WRAP,
        "articulated_nodes": [
            "Hull",
            "LeftTrack",
            "RightTrack",
            "TurretYaw",
            "GunPitch",
            "BarrelRecoil",
            "Muzzle",
            "CrewDriver",
            "CrewGunner",
        ],
        "reference_anchors": {
            "body_length_meters": round(1.685 - (-1.68), 3),
            "body_width_meters": BODY_W,
            "wheelbase_meters": round(Y_FRONT - Y_REAR, 3),
            "track_gauge_meters": round(X_WHEEL * 2.0, 3),
            "tire_radius_meters": WHEEL_R,
            "rops_height_meters": 1.827,
        },
        "lods": lod_entries,
    }
    (out_dir / "manifest.json").write_text(json.dumps(manifest, indent=2) + "\n", encoding="utf-8")
    return manifest


if __name__ == "__main__":
    export_all_lods(OUT_DIR)
