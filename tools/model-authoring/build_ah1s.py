"""Blender 5.2+ rigging, LOD, TOW pod, and Cold War PBR grading pipeline for Bell AH-1S Cobra.

Source 3D asset (CC-BY-4.0):
  Title:   Bell AH-1 SuperCobra
  Author:  drcrazzie (https://sketchfab.com/drcrazzie)
  Source:  https://sketchfab.com/3d-models/bell-ah-1-supercobra-6ee99382b2764fa6a3d761c3d4caec43
  License: CC-BY-4.0 (https://creativecommons.org/licenses/by/4.0/)

Pipeline operations:
  1. Imports the source GLB (default search: tools/model-authoring/sources/bell_ah-1_supercobra.glb,
     then ~/Downloads/bell_ah-1_supercobra.glb, or explicit --source <path>).
  2. Normalizes coordinates to Dead Ground 1:1 metric scale (13.41 m main rotor diameter,
     Blender +Y forward -> glTF -Z forward, starboard +X tail rotor, skids seated flush at Z = 0.0 m).
  3. Upgrades both 4K source PBR atlases (Body and Details/Ordnance) for Dead Ground Cold War realism:
     - Converts metallic mirror canopy glass (metal=1.0) into deep smoked dielectric armored glass
     - Converts metallic rotor blades (metal=1.0) into matte dark composite blades with low-vis tips
     - Replaces bright red engine exhaust caps with weathered heat-stained gunmetal iron
     - Grades light USMC grey paint into authentic 1980 US Army CARC Olive Drab while preserving
       rivets, panel seams, grime, oil streaks, olive Hydra 70 rocket pods, and US star-and-bar insignia
     - Calibrates dielectric matte roughness (0.72-0.88) and lifts crushed AO crevices for Metal 3.2
  4. Adds authentic Cold War M65 quad BGM-71 TOW launcher pods (4 tubes per side) on the outer stub-wing
     pylons so both inboard Hydra 70 rocket pods and outboard TOW ATGM pods are visually present.
  5. Partitions all 39 source sub-meshes into Dead Ground's articulated helicopter rig:
     Fuselage, MainRotor, MainRotorBlur, TailRotor, TailRotorBlur, TurretYaw -> GunPitch ->
     BarrelRecoil -> Muzzle, RocketPodLeft/Right, AtgmLeft/Right, and FlareDispenser.
  6. Exports 3 monotonic LOD GLBs (LOD0 @ 2048px, LOD1 @ 1024px, LOD2 @ 512px) with packed
     JPEG92 PBR textures and writes manifest.json with CC-BY-4.0 attribution.

Run via Blender headless:
  blender --background --python-exit-code 1 --python tools/model-authoring/build_ah1s.py
"""

from __future__ import annotations

import json
import math
import sys
from pathlib import Path

import bmesh
import bpy
import numpy as np
from mathutils import Matrix, Vector

REPO_ROOT = Path(__file__).resolve().parents[2]
OUT_DIR = REPO_ROOT / "src" / "Game.Godot" / "Assets" / "Vehicles" / "AH1S"
DEFAULT_SOURCES = [
    REPO_ROOT / "tools" / "model-authoring" / "sources" / "bell_ah-1_supercobra.glb",
    Path.home() / "Downloads" / "bell_ah-1_supercobra.glb",
]

TARGET_ROTOR_DIAMETER_M = 13.41  # Historical Bell AH-1S Cobra 2-blade main rotor diameter (44 ft)

# Parent node prefixes in source GLB for Dead Ground's articulated rig
MAIN_ROTOR_PARENTS = (
    "CobraRotorMainBlade_Low",
    "CobraRotorMainBladeRod_Low",
    "CobraRotorMainBladeMount_Low",
    "CobraRotorMainRod_Low",
    "CobraRotorMainParts_Low",
)

TAIL_ROTOR_PARENTS = (
    "CobraRotorTailBlade_Low",
    "CobraRotorTailBladeParts_Low",
    "CobraRotorTailBladeRod_Low",
    "CobraRotorTailBladeMount_Low",
    "CobraRotorTailRod_Low",
)

TURRET_YAW_PARENTS = ("CobraTurretmount_Low",)
GUN_PITCH_PARENTS = ("CobraTurretPartsA_Low", "CobraTurretPartsD_Low")
BARREL_RECOIL_PARENTS = ("CobraTurretPartsB_Low", "CobraTurretPartsC_Low")

# Fine cables/pipes dropped at distant LOD2 to keep triangle budget <= 8,000
LOD2_DROP_PARENTS = (
    "CobraRotorTailPartsACablesA_Low",
    "CobraRotorTailPartsACablesB_Low",
    "CobraRotorTailPartsAPipes_Low",
    "CobraRotorTailPartsB_Low",
    "CobraFootings_Low",
)


def resolve_source_glb() -> Path:
    argv = sys.argv
    if "--" in argv:
        extra = argv[argv.index("--") + 1 :]
        for i, arg in enumerate(extra):
            if arg == "--source" and i + 1 < len(extra):
                p = Path(extra[i + 1]).expanduser().resolve()
                if p.is_file():
                    return p
                raise FileNotFoundError(f"Explicit --source file not found: {p}")
    for cand in DEFAULT_SOURCES:
        if cand.is_file():
            return cand
    raise FileNotFoundError(
        "Source GLB 'bell_ah-1_supercobra.glb' (CC-BY-4.0 by drcrazzie) not found. "
        "Download from https://sketchfab.com/3d-models/bell-ah-1-supercobra-6ee99382b2764fa6a3d761c3d4caec43 "
        "and place at tools/model-authoring/sources/bell_ah-1_supercobra.glb or pass -- --source <path>."
    )


def clear_scene() -> None:
    bpy.ops.wm.read_factory_settings(use_empty=True)


def img_to_numpy(img: bpy.types.Image) -> np.ndarray:
    """Return H x W x 4 float32 array in top-down (row 0 = top) order."""
    w, h = img.size[0], img.size[1]
    arr = np.empty(w * h * 4, dtype=np.float32)
    img.pixels.foreach_get(arr)
    arr = arr.reshape((h, w, 4))
    return np.flipud(arr).copy()


def numpy_to_packed_image(name: str, rgba_topdown: np.ndarray, colorspace: str) -> bpy.types.Image:
    h, w, _ = rgba_topdown.shape
    flipped = np.flipud(rgba_topdown).astype(np.float32, copy=False)
    img = bpy.data.images.new(name=name, width=w, height=h, alpha=False, float_buffer=False)
    img.colorspace_settings.name = colorspace
    img.pixels.foreach_set(flipped.ravel())
    img.pack()
    return img


def downsample_box(arr: np.ndarray, target_size: int) -> np.ndarray:
    h, w, c = arr.shape
    if h == target_size and w == target_size:
        return arr
    if h % target_size == 0 and w % target_size == 0:
        fy = h // target_size
        fx = w // target_size
        return arr.reshape(target_size, fy, target_size, fx, c).mean(axis=(1, 3))
    ys = np.linspace(0.0, h - 1.0, target_size, dtype=np.float32)
    xs = np.linspace(0.0, w - 1.0, target_size, dtype=np.float32)
    y0 = np.floor(ys).astype(np.int32)
    x0 = np.floor(xs).astype(np.int32)
    y1 = np.minimum(y0 + 1, h - 1)
    x1 = np.minimum(x0 + 1, w - 1)
    wy = (ys - y0)[:, None, None]
    wx = (xs - x0)[None, :, None]
    top = arr[y0[:, None], x0[None, :]] * (1.0 - wx) + arr[y0[:, None], x1[None, :]] * wx
    bot = arr[y1[:, None], x0[None, :]] * (1.0 - wx) + arr[y1[:, None], x1[None, :]] * wx
    return top * (1.0 - wy) + bot * wy


def _box_blur_3x3(img_rgb: np.ndarray) -> np.ndarray:
    pad = np.pad(img_rgb, ((1, 1), (1, 1), (0, 0)), mode="edge")
    return (
        pad[:-2, :-2]
        + pad[:-2, 1:-1]
        + pad[:-2, 2:]
        + pad[1:-1, :-2]
        + pad[1:-1, 1:-1]
        + pad[1:-1, 2:]
        + pad[2:, :-2]
        + pad[2:, 1:-1]
        + pad[2:, 2:]
    ) / 9.0


def grade_body_pbr(
    alb_rgba: np.ndarray,
    orm_rgba: np.ndarray,
    nrm_rgba: np.ndarray,
) -> tuple[np.ndarray, np.ndarray, np.ndarray]:
    """Cold War 1980 US Army CARC Olive Drab grade for the Body 4K atlas.

    - Converts mirror-metallic canopy glass (metal > 0.55, rough < 0.35) into dark smoked dielectric
      armored glass with crisp sky specular reflections.
    - Preserves crisp US star-and-bar insignia while gently weathering its bright white.
    - Shifts neutral USMC gull-grey fuselage paint into authentic matte US Army CARC Olive Drab
      while preserving artist panel lines, rivets, soot, and weathering streaks.
    - Lifts crushed AO crevices so undersides stay readable under Metal 3.2 lighting.
    """
    alb = alb_rgba[..., :3].copy()
    ao = orm_rgba[..., 0].copy()
    rough = orm_rgba[..., 1].copy()
    metal = orm_rgba[..., 2].copy()
    nrm = nrm_rgba[..., :3].copy()

    h, w, _ = alb.shape
    yy, xx = np.mgrid[0:h, 0:w].astype(np.float32)
    yn = yy / float(h)
    xn = xx / float(w)

    r, g, b = alb[..., 0], alb[..., 1], alb[..., 2]
    max_c = np.maximum(np.maximum(r, g), b)
    min_c = np.minimum(np.minimum(r, g), b)
    sat = max_c - min_c
    luma = 0.299 * r + 0.587 * g + 0.114 * b

    # 1. Canopy glazing mask (source authored glass as metal=1.0, rough=0.176; widen inside canopy UV boxes
    # so weathered grime specks on the windshield do not bleed olive paint onto the smoked glass)
    in_canopy_box = (
        ((xn <= 0.345) & (yn >= 0.145) & (yn <= 0.295))
        | ((xn >= 0.875) & (yn >= 0.060) & (yn <= 0.395))
    )
    glass_w = np.clip((metal - 0.50) / 0.30, 0.0, 1.0) * np.clip((0.36 - rough) / 0.14, 0.0, 1.0)
    canopy_box_glass = np.where(
        in_canopy_box,
        np.clip((metal - 0.22) / 0.25, 0.0, 1.0) * np.clip((0.62 - rough) / 0.22, 0.0, 1.0),
        0.0,
    ).astype(np.float32)
    glass_w = np.maximum(glass_w, canopy_box_glass)

    # 2. Protect US Star-and-Bar national insignia boxes on both fuselage sides
    insignia_box = (
        ((xn >= 0.330) & (xn <= 0.435) & (yn >= 0.125) & (yn <= 0.195))
        | ((xn >= 0.455) & (xn <= 0.560) & (yn >= 0.425) & (yn <= 0.495))
    )
    insignia_w = np.where(insignia_box & ((sat > 0.04) | (luma > 0.45)), 1.0, 0.0).astype(np.float32)

    # 3. Neutral grey fuselage paint -> authentic Cold War US Army FS 34031 CARC Helo Drab
    # (dark matte charcoal-olive aircraft green used on AH-1S/F Cobra, AH-64 Apache, UH-60 Black Hawk)
    paint_w = (1.0 - glass_w) * (1.0 - insignia_w)
    olive_tint = np.stack(
        [
            np.clip(r * 0.33 + luma * 0.03 + 0.015, 0.0, 1.0),
            np.clip(g * 0.36 + luma * 0.04 + 0.018, 0.0, 1.0),
            np.clip(b * 0.30 + luma * 0.02 + 0.012, 0.0, 1.0),
        ],
        axis=-1,
    )
    # Subtle micro-sharpen on painted rivets & panel lines so dark Helo Drab stays crisp
    blur = _box_blur_3x3(olive_tint)
    olive_sharp = np.clip(olive_tint + (olive_tint - blur) * 0.50, 0.0, 1.0)
    alb = alb * (1.0 - paint_w[..., None]) + olive_sharp * paint_w[..., None]

    # Weather US star-and-bar insignia to tactical low-vis combat brightness
    alb = alb * (1.0 - insignia_w[..., None] * 0.38) + (alb * 0.62) * (insignia_w[..., None] * 0.38)

    # 4. Smoked dielectric armored canopy glass (slightly cooler glossy contrast against matte Helo Drab)
    glass_col = np.stack(
        [
            np.clip(0.022 + luma * 0.030, 0.018, 0.060),
            np.clip(0.030 + luma * 0.036, 0.024, 0.072),
            np.clip(0.034 + luma * 0.038, 0.028, 0.078),
        ],
        axis=-1,
    )
    alb = alb * (1.0 - glass_w[..., None]) + glass_col * glass_w[..., None]

    # 5. Calibrate AO, Roughness, and Metallic for Metal 3.2 Forward+ (keep AO lifted so dark paint stays readable)
    ao_out = np.clip(0.56 + ao * 0.44, 0.50, 1.0)
    ao_out = ao_out * (1.0 - glass_w) + 0.96 * glass_w

    rough_paint = np.clip(0.74 + (rough - 0.50) * 0.38, 0.72, 0.92)
    rough_out = rough_paint * (1.0 - glass_w) + 0.10 * glass_w

    metal_out = np.clip(metal * 0.22, 0.0, 0.20) * (1.0 - glass_w) + 0.05 * glass_w

    # Flatten minor bump noise on glass so specular highlights glide smoothly
    flat_nrm = np.array([0.5, 0.5, 1.0], dtype=np.float32)
    nrm_out = nrm * (1.0 - glass_w[..., None] * 0.85) + flat_nrm * (glass_w[..., None] * 0.85)

    alb_out = np.concatenate([np.clip(alb, 0.0, 1.0), np.ones((h, w, 1), dtype=np.float32)], axis=-1)
    orm_out = np.stack([ao_out, rough_out, metal_out, np.ones((h, w), dtype=np.float32)], axis=-1)
    nrm_final = np.concatenate([np.clip(nrm_out, 0.0, 1.0), np.ones((h, w, 1), dtype=np.float32)], axis=-1)
    return alb_out, orm_out, nrm_final


def grade_details_pbr(
    alb_rgba: np.ndarray,
    orm_rgba: np.ndarray,
    nrm_rgba: np.ndarray,
) -> tuple[np.ndarray, np.ndarray, np.ndarray]:
    """Cold War 1980 US Army PBR grade for the Details/Rotors/Weapons 4K atlas.

    - Converts bright crimson engine exhaust caps into weathered dark heat-stained titanium/gunmetal.
    - Converts mirror-metallic painted rotor blades (metal=1.0) into matte dark composite blades.
    - Mutes bright yellow rotor tips into faded operational ochre warning tips.
    - Preserves rich matte olive Hydra 70 rocket pods & metallic M197 20mm Vulcan gun barrels.
    - Grades light grey cowling/wings/skids into matching US Army CARC Olive Drab.
    """
    alb = alb_rgba[..., :3].copy()
    ao = orm_rgba[..., 0].copy()
    rough = orm_rgba[..., 1].copy()
    metal = orm_rgba[..., 2].copy()
    nrm = nrm_rgba[..., :3].copy()

    h, w, _ = alb.shape
    yy, xx = np.mgrid[0:h, 0:w].astype(np.float32)
    yn = yy / float(h)
    xn = xx / float(w)

    r, g, b = alb[..., 0], alb[..., 1], alb[..., 2]
    luma = 0.299 * r + 0.587 * g + 0.114 * b

    # 1. Bright neon red exhaust cap strip on far left (xn < 0.08, yn 0.42..0.70)
    red_exhaust_w = np.clip((r - np.maximum(g, b) - 0.12) / 0.18, 0.0, 1.0) * np.where(xn < 0.10, 1.0, 0.0)

    # 2. Rotor blades UV region (central twin strips xn 0.42..0.69, yn 0.0..0.86)
    in_blades = (xn >= 0.42) & (xn <= 0.69) & (yn <= 0.87)
    yellow_tip_w = np.where(
        in_blades,
        np.clip((r - b - 0.14) / 0.20, 0.0, 1.0) * np.clip((g - b - 0.10) / 0.20, 0.0, 1.0),
        0.0,
    ).astype(np.float32)
    blade_dark_w = np.where(in_blades, 1.0 - yellow_tip_w, 0.0).astype(np.float32)

    # 3. Existing green Hydra 70 rocket pods (g > r + 0.04 and g > b + 0.04)
    green_pod_w = np.clip((g - np.maximum(r, b) - 0.03) / 0.10, 0.0, 1.0)

    # 4. Neutral grey painted airframe parts (engine cowling, stub wings, skids, tail mast)
    neutral_w = (1.0 - red_exhaust_w) * (1.0 - blade_dark_w) * (1.0 - yellow_tip_w) * (1.0 - green_pod_w)
    # Keep dark gunmetal barrels/hubs dark metallic rather than turning olive
    paint_olive_w = neutral_w * np.clip((luma - 0.14) / 0.18, 0.0, 1.0)

    olive_tint = np.stack(
        [
            np.clip(r * 0.33 + luma * 0.03 + 0.015, 0.0, 1.0),
            np.clip(g * 0.36 + luma * 0.04 + 0.018, 0.0, 1.0),
            np.clip(b * 0.30 + luma * 0.02 + 0.012, 0.0, 1.0),
        ],
        axis=-1,
    )
    blur = _box_blur_3x3(olive_tint)
    olive_sharp = np.clip(olive_tint + (olive_tint - blur) * 0.45, 0.0, 1.0)
    alb = alb * (1.0 - paint_olive_w[..., None]) + olive_sharp * paint_olive_w[..., None]

    # Deepen bright green Hydra pods into dark weathered CARC Helo Drab / olive charcoal
    pod_olive = np.stack(
        [
            np.clip(r * 0.48 + 0.03, 0.0, 1.0),
            np.clip(g * 0.44 + 0.03, 0.0, 1.0),
            np.clip(b * 0.42 + 0.02, 0.0, 1.0),
        ],
        axis=-1,
    )
    alb = alb * (1.0 - green_pod_w[..., None]) + pod_olive * green_pod_w[..., None]

    # Replace neon red exhaust cap with weathered dark heat-stained gunmetal iron
    exhaust_col = np.stack(
        [
            np.full((h, w), 0.13, dtype=np.float32),
            np.full((h, w), 0.115, dtype=np.float32),
            np.full((h, w), 0.105, dtype=np.float32),
        ],
        axis=-1,
    )
    alb = alb * (1.0 - red_exhaust_w[..., None]) + exhaust_col * red_exhaust_w[..., None]

    # Mute bright yellow rotor tips into faded low-vis ochre
    muted_tip = np.stack(
        [
            np.clip(r * 0.54, 0.0, 1.0),
            np.clip(g * 0.50, 0.0, 1.0),
            np.clip(b * 0.44 + 0.04, 0.0, 1.0),
        ],
        axis=-1,
    )
    alb = alb * (1.0 - yellow_tip_w[..., None]) + muted_tip * yellow_tip_w[..., None]

    # Darken & matte-calibrate composite rotor blades (source had metal=1.0!)
    blade_col = np.stack(
        [
            np.clip(r * 0.58, 0.04, 0.16),
            np.clip(g * 0.60, 0.04, 0.17),
            np.clip(b * 0.58, 0.04, 0.16),
        ],
        axis=-1,
    )
    alb = alb * (1.0 - blade_dark_w[..., None]) + blade_col * blade_dark_w[..., None]

    # Calibrate AO, Roughness, Metallic
    ao_out = np.clip(0.56 + ao * 0.44, 0.50, 1.0)
    rough_out = np.clip(0.68 + (rough - 0.50) * 0.45, 0.52, 0.90)
    rough_out = rough_out * (1.0 - blade_dark_w) + 0.78 * blade_dark_w
    rough_out = rough_out * (1.0 - red_exhaust_w) + 0.50 * red_exhaust_w

    # Keep metallic sheen ONLY on bare dark gunmetal hardware (gun barrels, rotor hub, exhaust)
    # and strip metal=1.0 off painted blades, cowlings, and rocket pods!
    metal_base = np.where(luma < 0.22, np.clip(metal * 0.68, 0.0, 0.65), np.clip(metal * 0.12, 0.0, 0.12))
    metal_out = metal_base * (1.0 - blade_dark_w) + 0.08 * blade_dark_w
    metal_out = metal_out * (1.0 - yellow_tip_w) + 0.05 * yellow_tip_w
    metal_out = metal_out * (1.0 - green_pod_w) + 0.05 * green_pod_w
    metal_out = metal_out * (1.0 - red_exhaust_w) + 0.62 * red_exhaust_w

    alb_out = np.concatenate([np.clip(alb, 0.0, 1.0), np.ones((h, w, 1), dtype=np.float32)], axis=-1)
    orm_out = np.stack([ao_out, rough_out, metal_out, np.ones((h, w), dtype=np.float32)], axis=-1)
    nrm_final = np.concatenate([np.clip(nrm, 0.0, 1.0), np.ones((h, w, 1), dtype=np.float32)], axis=-1)
    return alb_out, orm_out, nrm_final


def make_pbr_material(
    prefix: str,
    alb: np.ndarray,
    orm: np.ndarray,
    nrm: np.ndarray,
    lod: int,
) -> bpy.types.Material:
    tex_size = 2048 if lod == 0 else (1024 if lod == 1 else 512)
    alb_s = downsample_box(alb, tex_size)
    orm_s = downsample_box(orm, tex_size)
    nrm_s = downsample_box(nrm, tex_size)

    img_alb = numpy_to_packed_image(f"{prefix}_Albedo_L{lod}", alb_s, "sRGB")
    img_orm = numpy_to_packed_image(f"{prefix}_ORM_L{lod}", orm_s, "Non-Color")
    img_nrm = numpy_to_packed_image(f"{prefix}_Normal_L{lod}", nrm_s, "Non-Color")

    mat = bpy.data.materials.new(name=f"{prefix}_AirframePBR")
    mat.use_nodes = True
    nt = mat.node_tree
    nt.nodes.clear()

    out = nt.nodes.new("ShaderNodeOutputMaterial")
    bsdf = nt.nodes.new("ShaderNodeBsdfPrincipled")
    nt.links.new(bsdf.outputs["BSDF"], out.inputs["Surface"])

    tex_alb = nt.nodes.new("ShaderNodeTexImage")
    tex_alb.image = img_alb
    nt.links.new(tex_alb.outputs["Color"], bsdf.inputs["Base Color"])

    tex_orm = nt.nodes.new("ShaderNodeTexImage")
    tex_orm.image = img_orm
    sep = nt.nodes.new("ShaderNodeSeparateColor")
    nt.links.new(tex_orm.outputs["Color"], sep.inputs["Color"])
    nt.links.new(sep.outputs["Green"], bsdf.inputs["Roughness"])
    nt.links.new(sep.outputs["Blue"], bsdf.inputs["Metallic"])

    # Hook AO via glTF Settings node so glTF exporter writes occlusionTexture cleanly
    gltf_group = bpy.data.node_groups.get("glTF Material Output")
    if gltf_group is None:
        gltf_group = bpy.data.node_groups.new("glTF Material Output", "ShaderNodeTree")
        gltf_group.interface.new_socket(name="Occlusion", in_out="INPUT", socket_type="NodeSocketFloat")
    gltf_node = nt.nodes.new("ShaderNodeGroup")
    gltf_node.node_tree = gltf_group
    nt.links.new(sep.outputs["Red"], gltf_node.inputs["Occlusion"])

    tex_nrm = nt.nodes.new("ShaderNodeTexImage")
    tex_nrm.image = img_nrm
    nrm_map = nt.nodes.new("ShaderNodeNormalMap")
    nrm_map.inputs["Strength"].default_value = 0.90
    nt.links.new(tex_nrm.outputs["Color"], nrm_map.inputs["Color"])
    nt.links.new(nrm_map.outputs["Normal"], bsdf.inputs["Normal"])

    return mat


def make_tow_pod_material() -> bpy.types.Material:
    """Matte US Army FS 34031 Helo Drab PBR material for the M65 quad BGM-71 TOW launcher pods."""
    mat = bpy.data.materials.new(name="AH1S_TowPodPBR")
    mat.use_nodes = True
    bsdf = mat.node_tree.nodes.get("Principled BSDF")
    bsdf.inputs["Base Color"].default_value = (0.044, 0.050, 0.039, 1.0)
    bsdf.inputs["Roughness"].default_value = 0.82
    bsdf.inputs["Metallic"].default_value = 0.08
    return mat


def make_tow_bore_material() -> bpy.types.Material:
    """Dark matte recessed muzzle bore material for M65 TOW launch tubes."""
    mat = bpy.data.materials.new(name="AH1S_TowBore")
    mat.use_nodes = True
    bsdf = mat.node_tree.nodes.get("Principled BSDF")
    bsdf.inputs["Base Color"].default_value = (0.018, 0.020, 0.018, 1.0)
    bsdf.inputs["Roughness"].default_value = 0.90
    bsdf.inputs["Metallic"].default_value = 0.05
    return mat


def make_rotor_blur_material() -> bpy.types.Material:
    """Translucent swept rotor motion-blur disc material (matches CH-47D/Mi-8MT/Mi-24D)."""
    mat = bpy.data.materials.new(name="AH1S_RotorBlur")
    mat.use_nodes = True
    mat.blend_method = "BLEND"
    bsdf = mat.node_tree.nodes.get("Principled BSDF")
    bsdf.inputs["Base Color"].default_value = (0.11, 0.12, 0.10, 1.0)
    bsdf.inputs["Roughness"].default_value = 0.55
    bsdf.inputs["Metallic"].default_value = 0.0
    bsdf.inputs["Alpha"].default_value = 0.22
    return mat


def _world_bounds(objs: list[bpy.types.Object]) -> tuple[Vector, Vector]:
    mn = Vector((1e9, 1e9, 1e9))
    mx = Vector((-1e9, -1e9, -1e9))
    for o in objs:
        for corner in o.bound_box:
            w = o.matrix_world @ Vector(corner)
            mn.x = min(mn.x, w.x)
            mn.y = min(mn.y, w.y)
            mn.z = min(mn.z, w.z)
            mx.x = max(mx.x, w.x)
            mx.y = max(mx.y, w.y)
            mx.z = max(mx.z, w.z)
    return mn, mx


def _join_meshes_in_local_space(
    name: str,
    objs: list[bpy.types.Object],
    pivot_world: Vector,
    mat_body: bpy.types.Material,
    mat_details: bpy.types.Material,
    parent: bpy.types.Object,
    decimate_ratio: float = 1.0,
) -> bpy.types.Object:
    """Merge objects into a single clean triangulated mesh preserving Body vs Details material slots."""
    bm_out = bmesh.new()
    uv_out = bm_out.loops.layers.uv.verify()
    inv_pivot = Matrix.Translation(-pivot_world)

    for src in objs:
        src_mat_name = src.data.materials[0].name if src.data.materials and src.data.materials[0] else ""
        mat_idx = 0 if src_mat_name == "Body" else 1

        bm_tmp = bmesh.new()
        bm_tmp.from_mesh(src.data)
        xform = inv_pivot @ src.matrix_world
        bmesh.ops.transform(bm_tmp, matrix=xform, verts=bm_tmp.verts)
        bmesh.ops.triangulate(bm_tmp, faces=bm_tmp.faces)
        uv_src = bm_tmp.loops.layers.uv.active

        vert_map: dict[int, bmesh.types.BMVert] = {}
        bm_tmp.verts.ensure_lookup_table()
        for v in bm_tmp.verts:
            vert_map[v.index] = bm_out.verts.new(v.co)

        for f in bm_tmp.faces:
            try:
                nf = bm_out.faces.new([vert_map[v.index] for v in f.verts])
                nf.material_index = mat_idx
                nf.smooth = True
                if uv_src is not None:
                    for lp_s, lp_d in zip(f.loops, nf.loops):
                        lp_d[uv_out].uv = lp_s[uv_src].uv
            except ValueError:
                continue
        bm_tmp.free()

    mesh = bpy.data.meshes.new(name)
    bm_out.to_mesh(mesh)
    bm_out.free()
    mesh.materials.append(mat_body)
    mesh.materials.append(mat_details)

    obj = bpy.data.objects.new(name, mesh)
    bpy.context.scene.collection.objects.link(obj)
    obj.parent = parent

    if decimate_ratio < 0.999 and len(mesh.polygons) > 64:
        mod = obj.modifiers.new(name="LODDecimate", type="DECIMATE")
        mod.decimate_type = "COLLAPSE"
        mod.ratio = decimate_ratio
        mod.use_collapse_triangulate = True
        dg = bpy.context.evaluated_depsgraph_get()
        eval_m = bpy.data.meshes.new_from_object(obj.evaluated_get(dg))
        obj.modifiers.clear()
        old_m = obj.data
        obj.data = eval_m
        bpy.data.meshes.remove(old_m)

    bm_tri = bmesh.new()
    bm_tri.from_mesh(obj.data)
    bmesh.ops.triangulate(bm_tri, faces=bm_tri.faces)
    bm_tri.to_mesh(obj.data)
    bm_tri.free()
    obj.data.polygons.foreach_set("use_smooth", [True] * len(obj.data.polygons))
    obj.data.update()
    return obj


def _create_quad_tow_pod(
    name: str,
    side_sign: float,
    mount_x: float,
    mount_y: float,
    mount_z: float,
    mat: bpy.types.Material,
    mat_bore: bpy.types.Material,
    parent: bpy.types.Object,
    lod: int,
) -> tuple[bpy.types.Object, Vector]:
    """Create an authentic Cold War M65 quad BGM-71 TOW launcher pod (4 launch tubes + pylon cradle)."""
    bm = bmesh.new()
    segs = 14 if lod == 0 else (10 if lod == 1 else 8)
    tube_len = 1.48
    tube_r = 0.088
    dx = 0.105
    dz = 0.102

    # Pylon sway-brace beam connecting wingtip station down to the 2x2 TOW rack
    res_brace = bmesh.ops.create_cube(bm, size=1.0)
    bmesh.ops.scale(bm, vec=(0.075, 0.72, 0.24), verts=res_brace["verts"])
    bmesh.ops.translate(bm, vec=(0.0, 0.0, 0.14), verts=res_brace["verts"])

    # Central horizontal crossbar holding the 2x2 quad launcher tubes
    res_bar = bmesh.ops.create_cube(bm, size=1.0)
    bmesh.ops.scale(bm, vec=(0.24, 0.42, 0.18), verts=res_bar["verts"])

    # Four cylindrical BGM-71 TOW fiberglass tubes (2x2 cluster aligned along +Y forward)
    for sx in (-1.0, 1.0):
        for sz in (-1.0, 1.0):
            res_t = bmesh.ops.create_cone(
                bm,
                cap_ends=True,
                cap_tris=False,
                segments=segs,
                radius1=tube_r,
                radius2=tube_r,
                depth=tube_len,
            )
            bmesh.ops.rotate(bm, cent=(0.0, 0.0, 0.0), matrix=Matrix.Rotation(math.pi * 0.5, 3, "X"), verts=res_t["verts"])
            bmesh.ops.translate(bm, vec=(sx * dx, 0.0, sz * dz), verts=res_t["verts"])

            # Forward flared muzzle collar ring + dark bore opening disc at LOD0/LOD1
            if lod < 2:
                res_c = bmesh.ops.create_cone(
                    bm,
                    cap_ends=True,
                    cap_tris=False,
                    segments=segs,
                    radius1=tube_r * 1.12,
                    radius2=tube_r * 1.08,
                    depth=0.07,
                )
                bmesh.ops.rotate(bm, cent=(0.0, 0.0, 0.0), matrix=Matrix.Rotation(math.pi * 0.5, 3, "X"), verts=res_c["verts"])
                bmesh.ops.translate(bm, vec=(sx * dx, tube_len * 0.5 - 0.04, sz * dz), verts=res_c["verts"])

                pre_faces = set(bm.faces)
                res_b = bmesh.ops.create_cone(
                    bm,
                    cap_ends=True,
                    cap_tris=False,
                    segments=segs,
                    radius1=tube_r * 0.78,
                    radius2=tube_r * 0.78,
                    depth=0.02,
                )
                bmesh.ops.rotate(bm, cent=(0.0, 0.0, 0.0), matrix=Matrix.Rotation(math.pi * 0.5, 3, "X"), verts=res_b["verts"])
                bmesh.ops.translate(bm, vec=(sx * dx, tube_len * 0.5 + 0.005, sz * dz), verts=res_b["verts"])
                for nf in set(bm.faces) - pre_faces:
                    nf.material_index = 1

    bmesh.ops.triangulate(bm, faces=bm.faces)
    mesh = bpy.data.meshes.new(name)
    bm.to_mesh(mesh)
    bm.free()
    mesh.polygons.foreach_set("use_smooth", [True] * len(mesh.polygons))
    mesh.materials.append(mat)
    mesh.materials.append(mat_bore)

    obj = bpy.data.objects.new(name, mesh)
    bpy.context.scene.collection.objects.link(obj)
    obj.parent = parent
    pod_center = Vector((side_sign * mount_x, mount_y, mount_z))
    obj.location = pod_center

    muzzle_world = Vector((side_sign * mount_x, mount_y + tube_len * 0.5 + 0.04, mount_z))
    return obj, muzzle_world


def _create_blur_disc(
    name: str,
    radius: float,
    thickness: float,
    axis: str,
    mat: bpy.types.Material,
    parent: bpy.types.Object,
    segments: int = 32,
) -> bpy.types.Object:
    bm = bmesh.new()
    res = bmesh.ops.create_cone(
        bm,
        cap_ends=True,
        cap_tris=False,
        segments=segments,
        radius1=radius,
        radius2=radius,
        depth=thickness,
    )
    if axis == "X":
        bmesh.ops.rotate(bm, cent=(0.0, 0.0, 0.0), matrix=Matrix.Rotation(math.pi * 0.5, 3, "Y"), verts=res["verts"])
    uv = bm.loops.layers.uv.verify()
    for f in bm.faces:
        for lp in f.loops:
            if axis == "Z":
                lp[uv].uv = (lp.vert.co.x / (2.0 * radius) + 0.5, lp.vert.co.y / (2.0 * radius) + 0.5)
            else:
                lp[uv].uv = (lp.vert.co.y / (2.0 * radius) + 0.5, lp.vert.co.z / (2.0 * radius) + 0.5)
    bmesh.ops.triangulate(bm, faces=bm.faces)
    mesh = bpy.data.meshes.new(name)
    bm.to_mesh(mesh)
    bm.free()
    obj = bpy.data.objects.new(name, mesh)
    bpy.context.scene.collection.objects.link(obj)
    obj.parent = parent
    obj.data.materials.append(mat)
    return obj


def _make_empty(name: str, location: Vector, parent: bpy.types.Object | None = None) -> bpy.types.Object:
    obj = bpy.data.objects.new(name, None)
    bpy.context.scene.collection.objects.link(obj)
    obj.location = location
    if parent is not None:
        obj.parent = parent
    return obj


def build_lod(
    source_glb: Path,
    body_pbr: tuple[np.ndarray, np.ndarray, np.ndarray],
    details_pbr: tuple[np.ndarray, np.ndarray, np.ndarray],
    lod: int,
) -> dict:
    clear_scene()
    bpy.ops.import_scene.gltf(filepath=str(source_glb))

    src_meshes = [o for o in bpy.data.objects if o.type == "MESH"]
    if not src_meshes:
        raise RuntimeError(f"No meshes imported from {source_glb}")

    # Record parent names before detaching hierarchy
    parent_name_map = {o: (o.parent.name if o.parent else "") for o in src_meshes}

    # Measure source main rotor diameter & skid floor height in raw world space
    rotor_blades = [o for o in src_meshes if parent_name_map[o].startswith("CobraRotorMainBlade_Low")]
    rmn, rmx = _world_bounds(rotor_blades)
    raw_rotor_diam = max(rmx.x - rmn.x, rmx.y - rmn.y)
    scale = TARGET_ROTOR_DIAMETER_M / max(raw_rotor_diam, 1e-4)

    gmn, _ = _world_bounds(src_meshes)
    z_floor_shift = -gmn.z * scale

    # Center main rotor shaft near X=0, Y=+1.10 m (nose forward along +Y in Blender -> -Z in Godot)
    shaft_objs = [o for o in src_meshes if parent_name_map[o].startswith("CobraRotorMainRod_Low")]
    smn, smx = _world_bounds(shaft_objs)
    shaft_raw = (smn + smx) * 0.5
    x_shift = -(-shaft_raw.x * scale)
    y_shift = 1.10 - (-shaft_raw.y * scale)

    norm_mat = (
        Matrix.Translation(Vector((x_shift, y_shift, z_floor_shift)))
        @ Matrix.Rotation(math.pi, 4, "Z")
        @ Matrix.Scale(scale, 4)
    )

    bpy.context.view_layer.update()
    for o in src_meshes:
        mw = o.matrix_world.copy()
        o.parent = None
        o.matrix_world = norm_mat @ mw
    bpy.context.view_layer.update()

    # Partition meshes into Dead Ground's articulated helicopter rig groups
    grp_main_rotor: list[bpy.types.Object] = []
    grp_tail_rotor: list[bpy.types.Object] = []
    grp_turret_yaw: list[bpy.types.Object] = []
    grp_gun_pitch: list[bpy.types.Object] = []
    grp_barrel_recoil: list[bpy.types.Object] = []
    grp_fuselage: list[bpy.types.Object] = []

    for o in src_meshes:
        pn = parent_name_map[o]
        if lod == 2 and any(pn.startswith(p) for p in LOD2_DROP_PARENTS):
            continue
        if any(pn.startswith(p) for p in MAIN_ROTOR_PARENTS):
            grp_main_rotor.append(o)
        elif any(pn.startswith(p) for p in TAIL_ROTOR_PARENTS):
            grp_tail_rotor.append(o)
        elif any(pn.startswith(p) for p in TURRET_YAW_PARENTS):
            grp_turret_yaw.append(o)
        elif any(pn.startswith(p) for p in GUN_PITCH_PARENTS):
            grp_gun_pitch.append(o)
        elif any(pn.startswith(p) for p in BARREL_RECOIL_PARENTS):
            grp_barrel_recoil.append(o)
        else:
            grp_fuselage.append(o)

    # Exact articulated pivot centers from normalized geometry
    mr_mn, mr_mx = _world_bounds([o for o in grp_main_rotor if parent_name_map[o].startswith("CobraRotorMainRod_Low")])
    mr_blade_mn, mr_blade_mx = _world_bounds([o for o in grp_main_rotor if parent_name_map[o].startswith("CobraRotorMainBlade_Low")])
    main_rotor_pivot = Vector(((mr_mn.x + mr_mx.x) * 0.5, (mr_mn.y + mr_mx.y) * 0.5, (mr_blade_mn.z + mr_blade_mx.z) * 0.5))
    main_rotor_radius = max(mr_blade_mx.x - mr_blade_mn.x, mr_blade_mx.y - mr_blade_mn.y) * 0.5

    tr_mn, tr_mx = _world_bounds([o for o in grp_tail_rotor if parent_name_map[o].startswith("CobraRotorTailBladeMount_Low")])
    tr_blade_mn, tr_blade_mx = _world_bounds([o for o in grp_tail_rotor if parent_name_map[o].startswith("CobraRotorTailBlade_Low")])
    tail_rotor_pivot = (tr_mn + tr_mx) * 0.5
    tail_rotor_radius = max(tr_blade_mx.z - tr_blade_mn.z, tr_blade_mx.y - tr_blade_mn.y) * 0.5

    tur_mn, tur_mx = _world_bounds(grp_turret_yaw)
    turret_pivot = (tur_mn + tur_mx) * 0.5

    pitch_mn, pitch_mx = _world_bounds(grp_gun_pitch)
    gun_pitch_pivot = Vector((turret_pivot.x, (pitch_mn.y + pitch_mx.y) * 0.5, (pitch_mn.z + pitch_mx.z) * 0.5))

    bbl_mn, bbl_mx = _world_bounds(grp_barrel_recoil)
    barrel_pivot = Vector((gun_pitch_pivot.x, bbl_mn.y, (bbl_mn.z + bbl_mx.z) * 0.5))
    muzzle_world = Vector((gun_pitch_pivot.x, bbl_mx.y + 0.03, (bbl_mn.z + bbl_mx.z) * 0.5))

    # Measure inboard Hydra 70 rocket pods and outboard stub-wing pylons for exact TOW pod mounting
    rpod_objs = [o for o in src_meshes if parent_name_map[o].startswith("CobraRocket_Low")]
    rp_mn, rp_mx = _world_bounds(rpod_objs)
    rpod_x = max(abs(rp_mn.x), abs(rp_mx.x)) * 0.85
    rpod_y = rp_mx.y
    rpod_z = (rp_mn.z + rp_mx.z) * 0.5

    wingtip_objs = [o for o in src_meshes if parent_name_map[o].startswith("CobraFuselageWingTip_Low")]
    wt_mn, wt_mx = _world_bounds(wingtip_objs)
    tow_mount_x = max(abs(wt_mn.x), abs(wt_mx.x)) * 0.94
    tow_mount_y = (wt_mn.y + wt_mx.y) * 0.5 + 0.08
    tow_mount_z = wt_mn.z - 0.14

    # AN/ALE-39 flare dispenser anchor aft of engine deck on upper tail boom
    fuse_mn, fuse_mx = _world_bounds(grp_fuselage)
    flare_pos = Vector((0.0, main_rotor_pivot.y - 2.65, main_rotor_pivot.z - 1.35))

    # Build graded PBR materials for this LOD
    mat_body = make_pbr_material("AH1S_Body", body_pbr[0], body_pbr[1], body_pbr[2], lod)
    mat_details = make_pbr_material("AH1S_Details", details_pbr[0], details_pbr[1], details_pbr[2], lod)
    mat_tow = make_tow_pod_material()
    mat_tow_bore = make_tow_bore_material()
    mat_blur = make_rotor_blur_material()

    # Create clean Dead Ground rig hierarchy
    fuselage = _make_empty("Fuselage", Vector((0.0, 0.0, 0.0)))
    main_rotor = _make_empty("MainRotor", main_rotor_pivot, fuselage)
    main_rotor_blur = _make_empty("MainRotorBlur", main_rotor_pivot, fuselage)
    tail_rotor = _make_empty("TailRotor", tail_rotor_pivot, fuselage)
    tail_rotor_blur = _make_empty("TailRotorBlur", tail_rotor_pivot, fuselage)

    turret_yaw = _make_empty("TurretYaw", turret_pivot, fuselage)
    gun_pitch = _make_empty("GunPitch", gun_pitch_pivot - turret_pivot, turret_yaw)
    barrel_recoil = _make_empty("BarrelRecoil", barrel_pivot - gun_pitch_pivot, gun_pitch)
    _make_empty("Muzzle", muzzle_world - barrel_pivot, barrel_recoil)

    _make_empty("RocketPodLeft", Vector((-rpod_x, rpod_y, rpod_z)), fuselage)
    _make_empty("RocketPodRight", Vector((rpod_x, rpod_y, rpod_z)), fuselage)

    tow_left_obj, atgm_left_muzzle = _create_quad_tow_pod(
        "TowPod_Left", -1.0, tow_mount_x, tow_mount_y, tow_mount_z, mat_tow, mat_tow_bore, fuselage, lod
    )
    tow_right_obj, atgm_right_muzzle = _create_quad_tow_pod(
        "TowPod_Right", 1.0, tow_mount_x, tow_mount_y, tow_mount_z, mat_tow, mat_tow_bore, fuselage, lod
    )
    _make_empty("AtgmLeft", atgm_left_muzzle, fuselage)
    _make_empty("AtgmRight", atgm_right_muzzle, fuselage)
    _make_empty("FlareDispenser", flare_pos, fuselage)

    dec_fuse = 1.0 if lod == 0 else (0.48 if lod == 1 else 0.24)
    dec_rotor = 1.0 if lod == 0 else (0.50 if lod == 1 else 0.28)
    dec_gun = 1.0 if lod == 0 else (0.55 if lod == 1 else 0.34)

    created_meshes = [
        _join_meshes_in_local_space("Fuselage_Airframe", grp_fuselage, Vector((0.0, 0.0, 0.0)), mat_body, mat_details, fuselage, dec_fuse),
        _join_meshes_in_local_space("MainRotor_Assembly", grp_main_rotor, main_rotor_pivot, mat_body, mat_details, main_rotor, dec_rotor),
        _join_meshes_in_local_space("TailRotor_Assembly", grp_tail_rotor, tail_rotor_pivot, mat_body, mat_details, tail_rotor, dec_rotor),
        _join_meshes_in_local_space("Turret_M97Mount", grp_turret_yaw, turret_pivot, mat_body, mat_details, turret_yaw, dec_gun),
        _join_meshes_in_local_space("Gun_M197Cradle", grp_gun_pitch, gun_pitch_pivot, mat_body, mat_details, gun_pitch, dec_gun),
        _join_meshes_in_local_space("Gun_M197Barrels", grp_barrel_recoil, barrel_pivot, mat_body, mat_details, barrel_recoil, dec_gun),
        tow_left_obj,
        tow_right_obj,
        _create_blur_disc("MainRotorBlur_Disc", main_rotor_radius, 0.022, "Z", mat_blur, main_rotor_blur, 32 if lod == 0 else 20),
        _create_blur_disc("TailRotorBlur_Disc", tail_rotor_radius, 0.018, "X", mat_blur, tail_rotor_blur, 24 if lod == 0 else 16),
    ]

    keep_objs = {fuselage, main_rotor, main_rotor_blur, tail_rotor, tail_rotor_blur, turret_yaw, gun_pitch, barrel_recoil}
    keep_objs.update(created_meshes)
    for child in list(fuselage.children) + list(barrel_recoil.children):
        keep_objs.add(child)

    for o in list(bpy.data.objects):
        if o not in keep_objs:
            bpy.data.objects.remove(o, do_unlink=True)

    for m in list(bpy.data.materials):
        if m not in (mat_body, mat_details, mat_tow, mat_tow_bore, mat_blur):
            bpy.data.materials.remove(m, do_unlink=True)

    for img in list(bpy.data.images):
        if not img.name.startswith("AH1S_"):
            bpy.data.images.remove(img, do_unlink=True)

    bpy.context.view_layer.update()
    total_tris = sum(len(o.data.polygons) for o in created_meshes)

    OUT_DIR.mkdir(parents=True, exist_ok=True)
    fname = "ah1s.glb" if lod == 0 else f"ah1s_lod{lod}.glb"
    out_path = OUT_DIR / fname

    bpy.ops.export_scene.gltf(
        filepath=str(out_path),
        export_format="GLB",
        export_yup=True,
        export_apply=False,
        export_texcoords=True,
        export_normals=True,
        export_tangents=True,
        export_materials="EXPORT",
        export_image_format="JPEG",
        export_image_quality=92 if lod == 0 else (90 if lod == 1 else 86),
        export_vertex_color="NONE",
        export_animations=False,
    )

    f_mn, f_mx = _world_bounds(created_meshes)
    print(
        f"[AH1S] LOD{lod} exported {out_path.name}: {total_tris} tris, "
        f"{out_path.stat().st_size / (1024 * 1024):.2f} MB, "
        f"bounds X=[{f_mn.x:.2f},{f_mx.x:.2f}] Y=[{f_mn.y:.2f},{f_mx.y:.2f}] Z=[{f_mn.z:.2f},{f_mx.z:.2f}]"
    )
    return {
        "lod": lod,
        "file": fname,
        "triangles": total_tris,
        "size_bytes": out_path.stat().st_size,
        "bounds_m": {
            "width_x": round(f_mx.x - f_mn.x, 3),
            "length_y": round(f_mx.y - f_mn.y, 3),
            "height_z": round(f_mx.z - f_mn.z, 3),
            "min_z": round(f_mn.z, 4),
        },
    }


def main() -> None:
    source_glb = resolve_source_glb()
    print(f"[AH1S] Loading source CC-BY-4.0 GLB: {source_glb}")

    clear_scene()
    bpy.ops.import_scene.gltf(filepath=str(source_glb))

    img_det_alb = bpy.data.images.get("Image_0")
    img_det_orm = bpy.data.images.get("Image_1")
    img_det_nrm = bpy.data.images.get("Image_2")
    img_body_alb = bpy.data.images.get("Image_3")
    img_body_orm = bpy.data.images.get("Image_4")
    img_body_nrm = bpy.data.images.get("Image_5")
    if not all([img_det_alb, img_det_orm, img_det_nrm, img_body_alb, img_body_orm, img_body_nrm]):
        raise RuntimeError(f"Expected 6 packed PBR textures (Image_0..Image_5) in {source_glb}")

    print("[AH1S] Grading 4K Body and Details PBR atlases for Cold War Metal 3.2...")
    body_pbr = grade_body_pbr(img_to_numpy(img_body_alb), img_to_numpy(img_body_orm), img_to_numpy(img_body_nrm))
    details_pbr = grade_details_pbr(img_to_numpy(img_det_alb), img_to_numpy(img_det_orm), img_to_numpy(img_det_nrm))

    lod_entries = []
    for lod in (0, 1, 2):
        lod_entries.append(build_lod(source_glb, body_pbr, details_pbr, lod))

    manifest = {
        "unit_id": "ah1s",
        "display_name": "Bell AH-1S Cobra",
        "faction": "us",
        "category": "attack_helicopter",
        "source": {
            "title": "Bell AH-1 SuperCobra",
            "author": "drcrazzie",
            "author_url": "https://sketchfab.com/drcrazzie",
            "url": "https://sketchfab.com/3d-models/bell-ah-1-supercobra-6ee99382b2764fa6a3d761c3d4caec43",
            "license": "CC-BY-4.0",
            "license_url": "https://creativecommons.org/licenses/by/4.0/",
            "modifications": "Normalized to 1:1 metric scale (13.41 m main rotor), Cold War US Army CARC Olive Drab PBR grading, dielectric smoked canopy glass, added M65 quad TOW launcher pods, articulated Dead Ground rotor/turret/ordnance rigging, and 3-LOD decimation.",
        },
        "lods": lod_entries,
    }
    manifest_path = OUT_DIR / "manifest.json"
    manifest_path.write_text(json.dumps(manifest, indent=2) + "\n", encoding="utf-8")
    print(f"[AH1S] Wrote {manifest_path}")


if __name__ == "__main__":
    main()
