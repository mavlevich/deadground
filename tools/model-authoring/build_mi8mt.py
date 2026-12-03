"""Procedural Mil Mi-8MT (Hip-H) Soviet Army combat-transport helicopter for Dead Ground (3 LODs).

Calibrated against official Mil Mi-8MT / Mi-17 technical dimensions:
- Fuselage length (no rotors): 18.42 m  (nose tip +6.10 m to tail fin trailing edge -12.32 m)
- Cabin width:                  2.50 m  (3.60 m over external side fuel tanks, 4.50 m main gear track)
- Overall height to hub top:    4.75 m  (belly clearance 0.88 m, tail fin tip 4.62 m)
- Main rotor diameter:         21.29 m  (5 blades, 0.52 m chord, 4.5 deg forward shaft tilt)
- Tail rotor diameter:          3.91 m  (3 blades, PORT / -X side  -  signature Mi-8MT/Mi-17 feature!)
- Landing gear:                 4.27 m wheelbase, 4.50 m main track, dual castering nose wheel

Key Authentic Mi-8MT Features:
1. Smooth bulbous glazed greenhouse nose with wrap-around 6-pane windshield, blistered pilot side
   windows, lower chin glazing, twin pitot booms, and flexible 7.62 mm PKT nose pintle machine gun
2. Signature twin TV3-117MT engine cowling with prominent mushroom PZU dust-separator intakes,
   VR-14 main gearbox doghouse, oil cooler intake, and angled twin oval turbine exhausts + APU nozzle
3. Asymmetric external cylindrical side fuel tanks (starboard tank longer; port tank aft of the
   sliding troop door with external rail and boarding step) + 5 blistered circular portholes per side
4. Real hollow openable rear cargo cabin with ribbed floor, folding Soviet troop benches, and twin
   hinged curved clamshell cargo doors (RearDoorLeft / RearDoorRight)
5. Iconic Soviet BD3-57KrVM tubular weapon outrigger trusses with twin UB-32-57 57 mm rocket pods
   and ASO-2V infrared flare dispenser cassettes on rear fuselage flanks
6. Tapered circular tail boom with dorsal driveshaft tunnel, DISS-15 Doppler box, horizontal
   stabilizers, tail bumper skid, swept airfoil tail pylon, and port-side 3-blade tail rotor
7. Game-ready RTS flight kit: translucent radial motion-blur discs for both 5-blade main rotor
   (MainRotorBlur) and 3-blade port tail rotor (TailRotorBlur)
8. Authentic 1980s Soviet Army Aviation (VVS SSSR) 2-tone olive/khaki camo over blue-grey underside,
   baked vertex AO + turbine exhaust soot plumes (COLOR_0), Red Star insignia, and tactical bort "42"

Articulated Godot Node Hierarchy (MI8MT):
    MI8MT
    ├── Fuselage       (airframe, hollow rear cabin, PZU intakes, fuel tanks, outriggers, UB-32, gear)
    ├── MainRotor      (5-blade rotor head & blades, pivot (0, 4.75, -1.00) in glTF, tilt 4.5 deg fwd)
    ├── MainRotorBlur  (translucent 5-blade blur disc, same pivot & tilt as MainRotor)
    ├── TailRotor      (3-blade port tail rotor, pivot (-0.42, 4.18, +11.72) in glTF, spins local X)
    ├── TailRotorBlur  (translucent 3-blade port tail blur disc, same pivot as TailRotor)
    ├── RearDoorLeft   (port clamshell cargo door, hinge (-1.02, 1.85, +2.22); rotate -105 deg local Y)
    └── RearDoorRight  (starboard clamshell door, hinge (+1.02, 1.85, +2.22); rotate +105 deg local Y)

Run with:
    blender --background --python build_mi8mt.py -- --render-dir <optional_dir> --compare-lineup
"""

import argparse
import json
import math
import sys
from pathlib import Path

import bmesh
import bpy
import numpy as np
from mathutils import Euler, Matrix, Vector

# ---------------------------------------------------------------------------
# Official Mil Mi-8MT (Hip-H) Reference Dimensions (meters)
# Blender space: +X starboard, +Y forward (nose), +Z up.
# Exported glTF (+Y up): (X, Y, Z) -> (X, Z, -Y) => Dead Ground +Y up, -Z forward.
# ---------------------------------------------------------------------------

NOSE_Y = 6.10
TAIL_TIP_Y = -12.32
FUSELAGE_LENGTH = round(NOSE_Y - TAIL_TIP_Y, 2)  # 18.42 m

CABIN_WIDTH = 2.50             # Half-width 1.25 m
BELLY_Z = 0.88
CABIN_ROOF_Z = 3.04

MAIN_ROTOR_RADIUS = 10.645     # 21.29 m diameter (5 blades)
MAIN_BLADE_CHORD = 0.52
MAIN_BLADE_THICK = 0.062
MAIN_HUB = Vector((0.0, 1.00, 4.75))
MAIN_MAST_TILT_DEG = 4.5       # Authentic Mil forward shaft tilt

TAIL_ROTOR_RADIUS = 1.955      # 3.91 m diameter (3 blades, PORT / -X side on Mi-8MT!)
TAIL_BLADE_CHORD = 0.25
TAIL_BLADE_THICK = 0.032
TAIL_HUB = Vector((-0.42, -11.72, 4.18))

NOSE_GEAR_Y = 4.15             # Wheelbase = 4.27 m (official 4.26 - 4.28 m)
MAIN_GEAR_Y = -0.12
MAIN_GEAR_X = 2.25             # Track = 4.50 m (official 4.50 m)
NOSE_TIRE_R = 0.295
MAIN_TIRE_R = 0.430

BAY_HALF_W = 1.02              # Interior rear cargo portal width = 2.04 m
BAY_FLOOR_Z = 0.96
BAY_CEIL_Z = 2.66
CLAMSHELL_HINGE_Y = -2.22
CLAMSHELL_HINGE_Z = 1.82
CLAMSHELL_OPEN_DEG = 105.0     # Rotate local +Z (glTF +Y): Left -105 deg, Right +105 deg

DEFAULT_OUT_DIR = Path(__file__).resolve().parents[2] / "src/Game.Godot/Assets/Vehicles/MI8MT"
DEFAULT_BTR70_GLB = Path(__file__).resolve().parents[2] / "src/Game.Godot/Assets/Vehicles/BTR70/btr70.glb"
DEFAULT_CH47_GLB = Path(__file__).resolve().parents[2] / "src/Game.Godot/Assets/Vehicles/CH47/ch47.glb"
DEFAULT_STRELA10_GLB = Path(__file__).resolve().parents[2] / "src/Game.Godot/Assets/Vehicles/Strela10/strela10.glb"


# ---------------------------------------------------------------------------
# Procedural Textures (Soviet 2-Tone Camo Skin, VVS Markings Atlas, Rotor Blurs)
# ---------------------------------------------------------------------------


def srgb_hex_to_linear(hex_str: str) -> tuple[float, float, float, float]:
    h = hex_str.lstrip("#")
    vals = [int(h[i : i + 2], 16) / 255.0 for i in (0, 2, 4)]
    lin = [c / 12.92 if c <= 0.04045 else ((c + 0.055) / 1.055) ** 2.4 for c in vals]
    return (lin[0], lin[1], lin[2], 1.0)


def _value_noise_2d(h: int, w: int, grid_y: int, grid_x: int, seed: int) -> np.ndarray:
    rng = np.random.default_rng(seed)
    g = rng.random((grid_y, grid_x), dtype=np.float32)
    yy = np.linspace(0.0, grid_y, h, endpoint=False, dtype=np.float32)
    xx = np.linspace(0.0, grid_x, w, endpoint=False, dtype=np.float32)
    y0 = np.floor(yy).astype(np.int32) % grid_y
    x0 = np.floor(xx).astype(np.int32) % grid_x
    y1 = (y0 + 1) % grid_y
    x1 = (x0 + 1) % grid_x
    ty = yy - np.floor(yy)
    tx = xx - np.floor(xx)
    ty = ty * ty * (3.0 - 2.0 * ty)
    tx = tx * tx * (3.0 - 2.0 * tx)
    v00 = g[y0[:, None], x0[None, :]]
    v10 = g[y0[:, None], x1[None, :]]
    v01 = g[y1[:, None], x0[None, :]]
    v11 = g[y1[:, None], x1[None, :]]
    top = v00 * (1.0 - tx[None, :]) + v10 * tx[None, :]
    bot = v01 * (1.0 - tx[None, :]) + v11 * tx[None, :]
    return top * (1.0 - ty[:, None]) + bot * ty[:, None]


def generate_soviet_camo_images(size: int = 512) -> tuple[bpy.types.Image, bpy.types.Image]:
    """Generate authentic desaturated 1980s Soviet Army Aviation camo PBR maps matching Dead Ground's CH-47D & BTR-70."""
    n_camo_a = _value_noise_2d(size, size, 4, 5, seed=8031)
    n_camo_b = _value_noise_2d(size, size, 8, 9, seed=8032)
    camo_field = 0.72 * n_camo_a + 0.28 * n_camo_b
    # Subtle low-contrast Cold War disruptive camo: ~68% dusty Soviet olive, ~32% dry steppe khaki/dark pine
    thresh = float(np.quantile(camo_field, 0.68))
    camo_mask = np.clip((camo_field - thresh) / 0.095, 0.0, 1.0).astype(np.float32)

    n_dark = _value_noise_2d(size, size, 5, 6, seed=8035)
    dark_thresh = float(np.quantile(n_dark, 0.76))
    dark_mask = np.clip((n_dark - dark_thresh) / 0.11, 0.0, 1.0).astype(np.float32) * (1.0 - camo_mask)

    n_coarse = _value_noise_2d(size, size, 6, 6, seed=8021)
    n_mid = _value_noise_2d(size, size, 18, 18, seed=8022)
    n_fine = _value_noise_2d(size, size, 80, 80, seed=8023)
    n_streak = _value_noise_2d(size, size, 4, 48, seed=8024)

    mottle = 0.54 * n_coarse + 0.30 * n_mid + 0.16 * n_fine
    streaks = (n_streak - 0.5) * 0.048

    # Crisp aerospace sheet-metal frame & stringer seams
    yy, xx = np.mgrid[0:size, 0:size]
    frame_step = size // 4
    stringer_step = size // 4
    dx = np.minimum(xx % frame_step, frame_step - (xx % frame_step))
    dy = np.minimum(yy % stringer_step, stringer_step - (yy % stringer_step))
    seam_dist = np.minimum(dx, dy)
    seam_dark = np.where(seam_dist == 0, 0.895, np.where(seam_dist == 1, 0.955, 1.0)).astype(np.float32)

    rng = np.random.default_rng(8029)
    panel_tint = rng.uniform(0.978, 1.022, size=(4, 4)).astype(np.float32)
    p_shade = panel_tint[(yy // stringer_step) % 4, (xx // frame_step) % 4]

    # Desaturated gritty Cold War palette harmonized directly with CH-47D (#50543e) & BTR-70/Strela-10 (#626342)
    col_olive = np.array([0x58 / 255.0, 0x5D / 255.0, 0x43 / 255.0], dtype=np.float32)
    col_deep = np.array([0x47 / 255.0, 0x4C / 255.0, 0x37 / 255.0], dtype=np.float32)
    col_khaki = np.array([0x66 / 255.0, 0x60 / 255.0, 0x49 / 255.0], dtype=np.float32)
    base_srgb = (
        col_olive[None, None, :] * (1.0 - camo_mask[:, :, None] - dark_mask[:, :, None])
        + col_khaki[None, None, :] * camo_mask[:, :, None]
        + col_deep[None, None, :] * dark_mask[:, :, None]
    )

    factor = np.clip((0.92 + 0.15 * mottle + streaks) * p_shade * seam_dark, 0.74, 1.09)
    rgb = np.clip(base_srgb * factor[:, :, None], 0.0, 1.0)

    # Subtle chalky field dust across matte military paint
    dust = np.clip((mottle - 0.60) * 0.12, 0.0, 0.042)
    rgb[:, :, 0] = np.clip(rgb[:, :, 0] + dust * 0.72, 0.0, 1.0)
    rgb[:, :, 1] = np.clip(rgb[:, :, 1] + dust * 0.68, 0.0, 1.0)
    rgb[:, :, 2] = np.clip(rgb[:, :, 2] + dust * 0.44, 0.0, 1.0)

    rgba = np.ones((size, size, 4), dtype=np.float32)
    rgba[:, :, :3] = rgb

    albedo_img = bpy.data.images.new("MI8MT_Camo_Albedo", width=size, height=size, alpha=False)
    albedo_img.colorspace_settings.name = "sRGB"
    albedo_img.pixels.foreach_set(rgba.ravel())
    albedo_img.pack()

    rough = np.clip(0.80 + 0.12 * (1.0 - mottle) + (1.0 - seam_dark) * 0.40, 0.70, 0.96)
    r_rgba = np.ones((size, size, 4), dtype=np.float32)
    r_rgba[:, :, 0] = rough
    r_rgba[:, :, 1] = rough
    r_rgba[:, :, 2] = rough
    rough_img = bpy.data.images.new("MI8MT_Camo_Roughness", width=size, height=size, alpha=False)
    rough_img.colorspace_settings.name = "Non-Color"
    rough_img.pixels.foreach_set(r_rgba.ravel())
    rough_img.pack()
    return albedo_img, rough_img


def generate_rotor_blur_image(
    name: str,
    blade_count: int = 5,
    tip_rgb: tuple[float, float, float] = (0.28, 0.30, 0.26),
    tip_center: float = 0.94,
    size: int = 512,
) -> bpy.types.Image:
    """Create realistic low-visibility radial translucent motion-blur disc texture (no bright neon rings)."""
    yy, xx = np.mgrid[0:size, 0:size]
    cx = (xx + 0.5) / size * 2.0 - 1.0
    cy = (yy + 0.5) / size * 2.0 - 1.0
    r = np.hypot(cx, cy)
    theta = np.arctan2(cy, cx)

    wave = 0.56 + 0.44 * np.cos(float(blade_count) * theta + r * 0.80) ** 2
    inner_mask = np.clip((r - 0.10) / 0.05, 0.0, 1.0)
    outer_mask = np.clip((1.0 - r) / 0.035, 0.0, 1.0)
    radial = inner_mask * outer_mask

    # Very subtle dark-metallic outer edge ring (matches Dead Ground low-vis combat rotors)
    tip_ring = np.exp(-((r - tip_center) ** 2) / (0.025 ** 2))
    mid_sheen = np.exp(-((r - 0.58) ** 2) / (0.28 ** 2)) * 0.04

    col_dark = np.array([0.11, 0.12, 0.10], dtype=np.float32)
    col_tip = np.array(tip_rgb, dtype=np.float32)

    mix_t = np.clip(tip_ring * 0.55, 0.0, 1.0)
    rgb = col_dark[None, None, :] * (1.0 - mix_t[:, :, None]) + col_tip[None, None, :] * mix_t[:, :, None]
    rgb = np.clip(rgb + mid_sheen[:, :, None], 0.0, 1.0)

    alpha = radial * (0.20 * wave + 0.14 * (1.0 - r * 0.35) + 0.12 * tip_ring)
    alpha = np.clip(alpha, 0.0, 0.52)

    buf = np.zeros((size, size, 4), dtype=np.float32)
    buf[:, :, :3] = rgb
    buf[:, :, 3] = alpha

    img = bpy.data.images.new(name, width=size, height=size, alpha=True)
    img.colorspace_settings.name = "sRGB"
    img.pixels.foreach_set(buf.ravel())
    img.pack()
    return img


_FONT_5X7 = {
    "0": ["01110", "10011", "10101", "10101", "11001", "10001", "01110"],
    "2": ["01110", "10001", "00001", "00110", "01000", "10000", "11111"],
    "4": ["00010", "00110", "01010", "10010", "11111", "00010", "00010"],
    "7": ["11111", "00001", "00010", "00100", "01000", "01000", "01000"],
    "A": ["01110", "10001", "10001", "11111", "10001", "10001", "10001"],
    "O": ["01110", "10001", "10001", "10001", "10001", "10001", "01110"],
    "P": ["11110", "10001", "10001", "11110", "10000", "10000", "10000"],
    "H": ["10001", "10001", "10001", "11111", "10001", "10001", "10001"],
    "C": ["01110", "10001", "10000", "10000", "10000", "10001", "01110"],
    "П": ["11111", "10001", "10001", "10001", "10001", "10001", "10001"],
    "О": ["01110", "10001", "10001", "10001", "10001", "10001", "01110"],
    "А": ["01110", "10001", "10001", "11111", "10001", "10001", "10001"],
    "С": ["01110", "10001", "10000", "10000", "10000", "10001", "01110"],
    "Н": ["10001", "10001", "10001", "11111", "10001", "10001", "10001"],
    " ": ["00000", "00000", "00000", "00000", "00000", "00000", "00000"],
}


def _draw_pixel_text(buf: np.ndarray, text: str, x0: int, y0: int, scale: int, color_rgba, spacing: int = 1):
    h, w, _ = buf.shape
    cx = x0
    for ch in text:
        glyph = _FONT_5X7.get(ch, _FONT_5X7[" "])
        for row_idx, row in enumerate(glyph):
            for col_idx, bit in enumerate(row):
                if bit == "1":
                    px = cx + col_idx * scale
                    py = y0 + (6 - row_idx) * scale
                    buf[max(0, py) : min(h, py + scale), max(0, px) : min(w, px + scale)] = color_rgba
        cx += (5 + spacing) * scale


def _point_in_star(px: np.ndarray, py: np.ndarray, cx: float, cy: float, r_outer: float, r_inner: float) -> np.ndarray:
    """Vectorized 5-pointed Soviet Red Star mask (top point straight up +Y)."""
    dx = px - cx
    dy = py - cy
    ang = np.arctan2(dy, dx)
    # Shift so top vertex is at angle = 0
    a = (math.pi * 0.5 - ang) % (2.0 * math.pi / 5.0)
    half_sector = math.pi / 5.0
    a = np.where(a > half_sector, 2.0 * half_sector - a, a)
    # Linear boundary from (r_outer, 0) to (r_inner, half_sector)
    x0, y0 = r_outer, 0.0
    x1, y1 = r_inner * math.cos(half_sector), r_inner * math.sin(half_sector)
    # Ray distance to segment
    r = np.hypot(dx, dy)
    rx = r * np.cos(a)
    ry = r * np.sin(a)
    # Cross product test: inside if on origin side of segment (x0,y0)->(x1,y1)
    cross = (x1 - x0) * (ry - y0) - (y1 - y0) * (rx - x0)
    return cross >= 0.0


def generate_soviet_decal_atlas() -> bpy.types.Image:
    """Generate transparent Soviet VVS markings atlas:
    - Left half   (u=0.00..0.46, v=0.04..0.96): Red Star with white-red-white outline
    - Top-right   (u=0.48..0.98, v=0.48..0.96): Yellow tactical bort number '42' with dark outline
    - Bot-right   (u=0.48..0.98, v=0.04..0.44): Red-yellow tail-rotor 'ОПАСНО' warning stripe
    """
    w, h = 512, 256
    buf = np.zeros((h, w, 4), dtype=np.float32)
    yy, xx = np.mgrid[0:h, 0:w]

    # 1. Soviet Red Star (weathered crimson + off-white border for realistic Cold War matte finish)
    scx, scy = 118.0, 124.0
    red_outer = (0.66, 0.16, 0.14, 0.92)
    white_ring = (0.85, 0.84, 0.79, 0.92)
    red_core = (0.68, 0.16, 0.14, 0.94)

    m_outer = _point_in_star(xx, yy, scx, scy, 102.0, 39.0)
    m_white = _point_in_star(xx, yy, scx, scy, 96.0, 36.8)
    m_core = _point_in_star(xx, yy, scx, scy, 82.0, 31.4)
    buf[m_outer] = red_outer
    buf[m_white] = white_ring
    buf[m_core] = red_core

    # 2. Tactical Bort Number "42" in weathered Soviet Army yellow with crisp dark shadow outline
    dark_out = (0.12, 0.13, 0.11, 0.90)
    bort_yel = (0.82, 0.70, 0.24, 0.92)
    for ox, oy in ((-4, 0), (4, 0), (0, -4), (0, 4), (-3, -3), (3, 3), (-3, 3), (3, -3)):
        _draw_pixel_text(buf, "42", 296 + ox, 134 + oy, scale=14, color_rgba=dark_out, spacing=2)
    _draw_pixel_text(buf, "42", 296, 134, scale=14, color_rgba=bort_yel, spacing=2)

    # 3. Aft tail-boom "ОПАСНО" red warning bar with directional arrow
    warn_red = (0.80, 0.16, 0.12, 0.92)
    warn_yel = (0.90, 0.78, 0.22, 0.92)
    buf[22:32, 260:496] = warn_red
    buf[88:98, 260:496] = warn_red
    # Warning text
    _draw_pixel_text(buf, "ОПАСНО", 272, 42, scale=6, color_rgba=warn_red, spacing=1)
    # Small yellow chevron bars
    buf[34:40, 260:496] = warn_yel
    buf[80:86, 260:496] = warn_yel

    img = bpy.data.images.new("MI8MT_Markings", width=w, height=h, alpha=True)
    img.colorspace_settings.name = "sRGB"
    img.pixels.foreach_set(buf.ravel())
    img.pack()
    return img


# ---------------------------------------------------------------------------
# Material Factory
# ---------------------------------------------------------------------------


def make_solid_material(
    name: str,
    hex_color: str,
    metallic: float = 0.08,
    roughness: float = 0.80,
    use_vcol: bool = True,
    emission_hex: str | None = None,
    emission_strength: float = 0.0,
) -> bpy.types.Material:
    mat = bpy.data.materials.new(name=name)
    if not mat.node_tree:
        mat.use_nodes = True
    nt = mat.node_tree
    bsdf = nt.nodes.get("Principled BSDF")
    lin = srgb_hex_to_linear(hex_color)
    bsdf.inputs["Base Color"].default_value = lin
    bsdf.inputs["Metallic"].default_value = metallic
    bsdf.inputs["Roughness"].default_value = roughness
    if emission_hex and "Emission Color" in bsdf.inputs:
        bsdf.inputs["Emission Color"].default_value = srgb_hex_to_linear(emission_hex)
        bsdf.inputs["Emission Strength"].default_value = emission_strength
    if use_vcol:
        vcol = nt.nodes.new("ShaderNodeVertexColor")
        vcol.layer_name = "Col"
        mix = nt.nodes.new("ShaderNodeMix")
        mix.data_type = "RGBA"
        mix.blend_type = "MULTIPLY"
        mix.inputs["Factor"].default_value = 1.0
        mix.inputs["A"].default_value = lin
        nt.links.new(vcol.outputs["Color"], mix.inputs["B"])
        nt.links.new(mix.outputs["Result"], bsdf.inputs["Base Color"])
    return mat


def make_camo_material(
    name: str,
    albedo_img: bpy.types.Image,
    rough_img: bpy.types.Image,
    tint_mult: tuple[float, float, float] = (1.0, 1.0, 1.0),
    metallic: float = 0.08,
) -> bpy.types.Material:
    mat = bpy.data.materials.new(name=name)
    if not mat.node_tree:
        mat.use_nodes = True
    nt = mat.node_tree
    bsdf = nt.nodes.get("Principled BSDF")
    bsdf.inputs["Metallic"].default_value = metallic

    tex_col = nt.nodes.new("ShaderNodeTexImage")
    tex_col.image = albedo_img
    tex_rough = nt.nodes.new("ShaderNodeTexImage")
    tex_rough.image = rough_img

    vcol = nt.nodes.new("ShaderNodeVertexColor")
    vcol.layer_name = "Col"

    mix_ao = nt.nodes.new("ShaderNodeMix")
    mix_ao.data_type = "RGBA"
    mix_ao.blend_type = "MULTIPLY"
    mix_ao.inputs["Factor"].default_value = 1.0
    nt.links.new(tex_col.outputs["Color"], mix_ao.inputs["A"])
    nt.links.new(vcol.outputs["Color"], mix_ao.inputs["B"])

    if tint_mult != (1.0, 1.0, 1.0):
        mix_tint = nt.nodes.new("ShaderNodeMix")
        mix_tint.data_type = "RGBA"
        mix_tint.blend_type = "MULTIPLY"
        mix_tint.inputs["Factor"].default_value = 1.0
        mix_tint.inputs["B"].default_value = (*tint_mult, 1.0)
        nt.links.new(mix_ao.outputs["Result"], mix_tint.inputs["A"])
        nt.links.new(mix_tint.outputs["Result"], bsdf.inputs["Base Color"])
    else:
        nt.links.new(mix_ao.outputs["Result"], bsdf.inputs["Base Color"])

    nt.links.new(tex_rough.outputs["Color"], bsdf.inputs["Roughness"])
    return mat


def make_alpha_texture_material(
    name: str, img: bpy.types.Image, roughness: float = 0.84, metallic: float = 0.04, double_sided: bool = False
) -> bpy.types.Material:
    mat = bpy.data.materials.new(name=name)
    if not mat.node_tree:
        mat.use_nodes = True
    mat.use_backface_culling = not double_sided
    nt = mat.node_tree
    bsdf = nt.nodes.get("Principled BSDF")
    bsdf.inputs["Metallic"].default_value = metallic
    bsdf.inputs["Roughness"].default_value = roughness
    tex = nt.nodes.new("ShaderNodeTexImage")
    tex.image = img
    nt.links.new(tex.outputs["Color"], bsdf.inputs["Base Color"])
    nt.links.new(tex.outputs["Alpha"], bsdf.inputs["Alpha"])
    return mat


def create_materials() -> dict[str, bpy.types.Material]:
    albedo_img, rough_img = generate_soviet_camo_images(512)
    decal_img = generate_soviet_decal_atlas()
    main_blur_img = generate_rotor_blur_image("MI8MT_MainRotorBlur", blade_count=5, tip_rgb=(0.24, 0.26, 0.23))
    tail_blur_img = generate_rotor_blur_image("MI8MT_TailRotorBlur", blade_count=3, tip_rgb=(0.26, 0.26, 0.24), tip_center=0.92)
    return {
        "camo": make_camo_material("MI8MT_Camo", albedo_img, rough_img, (1.0, 1.0, 1.0), 0.06),
        "camo_dark": make_camo_material("MI8MT_CamoDark", albedo_img, rough_img, (0.76, 0.76, 0.74), 0.09),
        "olive": make_solid_material("MI8MT_SovietOlive", "565b41", metallic=0.07, roughness=0.84),
        # Unified slightly shaded weathered olive underside (zero uneven blue paint seam!)
        "underside": make_camo_material("MI8MT_Underside", albedo_img, rough_img, (0.86, 0.87, 0.84), 0.06),
        "radome": make_solid_material("MI8MT_DielectricGrey", "3c403a", metallic=0.05, roughness=0.72),
        "interior": make_solid_material("MI8MT_InteriorGrey", "3d4442", metallic=0.14, roughness=0.88),
        "interior_floor": make_solid_material("MI8MT_CargoFloor", "313533", metallic=0.38, roughness=0.74),
        "bench_olive": make_solid_material("MI8MT_BenchCanvas", "4b5039", metallic=0.02, roughness=0.92),
        "steel": make_solid_material("MI8MT_DarkSteel", "303431", metallic=0.56, roughness=0.46),
        "gunmetal": make_solid_material("MI8MT_Gunmetal", "202321", metallic=0.74, roughness=0.36),
        "aluminum": make_solid_material("MI8MT_BareAluminum", "6c716d", metallic=0.68, roughness=0.40),
        "hub_grey": make_solid_material("MI8MT_RotorHubGrey", "484f4c", metallic=0.46, roughness=0.52),
        "rotor": make_solid_material("MI8MT_RotorBlade", "232621", metallic=0.15, roughness=0.68),
        "rotor_tip": make_solid_material("MI8MT_RotorTipLowVis", "353932", metallic=0.22, roughness=0.62),
        "rubber": make_solid_material("MI8MT_Rubber", "1c1d1b", metallic=0.02, roughness=0.94),
        "wheel_hub": make_solid_material("MI8MT_WheelGreen", "384533", metallic=0.16, roughness=0.72),
        "glass": make_solid_material("MI8MT_Glass", "132734", metallic=0.40, roughness=0.07, use_vcol=False),
        "cavity": make_solid_material("MI8MT_Cavity", "0c0d0b", metallic=0.05, roughness=0.98, use_vcol=False),
        "exhaust": make_solid_material("MI8MT_Exhaust", "383029", metallic=0.68, roughness=0.48),
        "nav_red": make_solid_material(
            "MI8MT_NavRed", "b8241c", metallic=0.10, roughness=0.30, use_vcol=False, emission_hex="e0281e", emission_strength=0.65
        ),
        "nav_green": make_solid_material(
            "MI8MT_NavGreen", "229a3c", metallic=0.10, roughness=0.30, use_vcol=False, emission_hex="28be48", emission_strength=0.65
        ),
        "lamp_warm": make_solid_material(
            "MI8MT_LandingLamp", "eae2c6", metallic=0.15, roughness=0.18, use_vcol=False, emission_hex="f2e8c4", emission_strength=0.35
        ),
        "decal": make_alpha_texture_material("MI8MT_MarkingsMat", decal_img, roughness=0.82, metallic=0.04, double_sided=False),
        "main_blur": make_alpha_texture_material("MI8MT_MainBlurMat", main_blur_img, roughness=0.60, metallic=0.08, double_sided=True),
        "tail_blur": make_alpha_texture_material("MI8MT_TailBlurMat", tail_blur_img, roughness=0.60, metallic=0.08, double_sided=True),
    }


# ---------------------------------------------------------------------------
# Geometry Primitives
# ---------------------------------------------------------------------------


def clear_scene():
    bpy.ops.wm.read_factory_settings(use_empty=True)


def link_object(obj: bpy.types.Object, parent: bpy.types.Object | None = None):
    bpy.context.scene.collection.objects.link(obj)
    if parent is not None:
        obj.parent = parent
    return obj


def assign_frame_uvs(bm: bmesh.types.BMesh, scale_y: float = 0.14, scale_xz: float = 0.17):
    uv_layer = bm.loops.layers.uv.verify()
    for face in bm.faces:
        n = face.normal
        if abs(n.y) > 0.78:
            for loop in face.loops:
                co = loop.vert.co
                loop[uv_layer].uv = (co.x * scale_xz * 0.6 + 0.5, co.z * scale_xz * 0.6 + 0.5)
        else:
            for loop in face.loops:
                co = loop.vert.co
                v_coord = (co.z if abs(n.x) >= abs(n.z) else co.x) * scale_xz
                loop[uv_layer].uv = (co.y * scale_y, v_coord)


def make_mesh_obj(
    name: str,
    bm: bmesh.types.BMesh,
    mat: bpy.types.Material | list[bpy.types.Material],
    parent: bpy.types.Object | None = None,
    smooth: bool = True,
    split_angle: float | None = 36.0,
    auto_uv: bool = True,
    recalc_normals: bool = True,
) -> bpy.types.Object:
    if recalc_normals:
        bmesh.ops.recalc_face_normals(bm, faces=bm.faces)
    if auto_uv:
        assign_frame_uvs(bm)
    mesh = bpy.data.meshes.new(name)
    bm.to_mesh(mesh)
    bm.free()
    mats_list = mat if isinstance(mat, list) else [mat]
    for m in mats_list:
        mesh.materials.append(m)
    obj = bpy.data.objects.new(name, mesh)
    link_object(obj, parent)
    mesh.polygons.foreach_set("use_smooth", [smooth] * len(mesh.polygons))
    mesh.update()
    if smooth and split_angle is not None:
        mod = obj.modifiers.new(name="EdgeSplit", type="EDGE_SPLIT")
        mod.use_edge_angle = True
        mod.split_angle = math.radians(split_angle)
    return obj


def cabin_ring(
    half_w: float,
    z_bot: float,
    z_top: float,
    chamfer_top: float,
    chamfer_bot: float,
    crown: float = 0.08,
    tumblehome: float = 0.06,
) -> list[tuple[float, float]]:
    """16-point smooth Mi-8 rounded-egg cabin cross-section in (x, z), CCW."""
    ct = min(chamfer_top, half_w * 0.80, (z_top - z_bot) * 0.45)
    cb = min(chamfer_bot, half_w * 0.80, (z_top - z_bot) * 0.45)
    z_mid = (z_bot + z_top) * 0.50
    right = [
        (half_w - cb, z_bot),
        (half_w - cb * 0.22, z_bot + cb * 0.34),
        (half_w, z_bot + cb),
        (half_w, z_mid),
        (half_w - tumblehome, z_top - ct),
        (half_w - ct * 0.42 - tumblehome, z_top - ct * 0.20),
        (half_w - ct, z_top),
    ]
    left = [(-x, z) for (x, z) in reversed(right)]
    return right + [(0.0, z_top + crown)] + left + [(0.0, z_bot - crown * 0.30)]


def circle_ring(cx: float, cz: float, rx: float, rz: float, n: int = 16) -> list[tuple[float, float]]:
    """Elliptical ring in (x, z) starting from bottom-right CCW."""
    pts = []
    for i in range(n):
        ang = -math.pi * 0.5 + (2.0 * math.pi * i) / n
        pts.append((cx + rx * math.cos(ang), cz + rz * math.sin(ang)))
    return pts


def build_loft_along_y(
    name: str,
    stations: list[tuple[float, list[tuple[float, float]]]],
    mat: bpy.types.Material | list[bpy.types.Material],
    parent: bpy.types.Object,
    cap_start: bool = True,
    cap_end: bool = True,
    split_angle: float = 38.0,
    underside_z: float | None = None,
    underside_mat_idx: int = 1,
    underside_ring_indices: set[int] | None = None,
) -> bpy.types.Object:
    bm = bmesh.new()
    rings = [[bm.verts.new((x, y, z)) for (x, z) in pts] for (y, pts) in stations]
    n = len(rings[0])
    for i in range(len(rings) - 1):
        r0, r1 = rings[i], rings[i + 1]
        for j in range(n):
            jn = (j + 1) % n
            f = bm.faces.new((r0[j], r0[jn], r1[jn], r1[j]))
            if underside_ring_indices is not None:
                f.material_index = underside_mat_idx if j in underside_ring_indices else 0
            elif underside_z is not None:
                avg_z = 0.25 * (r0[j].co.z + r0[jn].co.z + r1[jn].co.z + r1[j].co.z)
                f.material_index = underside_mat_idx if avg_z < underside_z else 0
            else:
                f.material_index = 0
    if cap_start:
        f = bm.faces.new(list(reversed(rings[0])))
        f.material_index = 0
    if cap_end:
        f = bm.faces.new(rings[-1])
        f.material_index = 0
    return make_mesh_obj(name, bm, mat, parent, smooth=True, split_angle=split_angle)


def build_loft_along_z(
    name: str,
    stations: list[tuple[float, list[tuple[float, float]]]],
    mat: bpy.types.Material,
    parent: bpy.types.Object,
    cap_bottom: bool = True,
    cap_top: bool = True,
    split_angle: float = 42.0,
) -> bpy.types.Object:
    bm = bmesh.new()
    rings = [[bm.verts.new((x, y, z)) for (x, y) in pts] for (z, pts) in stations]
    n = len(rings[0])
    for i in range(len(rings) - 1):
        r0, r1 = rings[i], rings[i + 1]
        for j in range(n):
            jn = (j + 1) % n
            bm.faces.new((r0[j], r0[jn], r1[jn], r1[j]))
    if cap_bottom:
        bm.faces.new(list(reversed(rings[0])))
    if cap_top:
        bm.faces.new(rings[-1])
    return make_mesh_obj(name, bm, mat, parent, smooth=True, split_angle=split_angle)


def add_conformal_panel(
    name: str,
    quad_pts: list[Vector],
    out_offset: float,
    thickness: float,
    mat: bpy.types.Material,
    parent: bpy.types.Object,
    outward_hint: Vector,
) -> bpy.types.Object:
    p0, p1, p2, p3 = quad_pts
    n = (p1 - p0).cross(p3 - p0)
    n = outward_hint.normalized() if n.length < 1e-6 else n.normalized()
    if n.dot(outward_hint) < 0.0:
        n = -n
        p0, p1, p2, p3 = p0, p3, p2, p1
    outer = [p + n * out_offset for p in (p0, p1, p2, p3)]
    inner = [p + n * (out_offset - thickness) for p in (p0, p1, p2, p3)]
    bm = bmesh.new()
    vo = [bm.verts.new(p) for p in outer]
    vi = [bm.verts.new(p) for p in inner]
    bm.faces.new(vo)
    bm.faces.new(list(reversed(vi)))
    for i in range(4):
        ni = (i + 1) % 4
        bm.faces.new((vi[i], vi[ni], vo[ni], vo[i]))
    return make_mesh_obj(name, bm, mat, parent, smooth=False, split_angle=None)


def add_decal_quad(
    name: str,
    quad_pts: list[Vector],
    uv_rect: tuple[float, float, float, float],
    out_offset: float,
    mat: bpy.types.Material,
    parent: bpy.types.Object,
    outward_hint: Vector,
) -> bpy.types.Object:
    p0, p1, p2, p3 = quad_pts
    n = (p1 - p0).cross(p3 - p0)
    n = outward_hint.normalized() if n.length < 1e-6 else n.normalized()
    if n.dot(outward_hint) < 0.0:
        n = -n
    pts = [p + n * out_offset for p in (p0, p1, p2, p3)]
    u0, v0, u1, v1 = uv_rect
    uvs = [(u0, v0), (u1, v0), (u1, v1), (u0, v1)]
    if (pts[1] - pts[0]).cross(pts[3] - pts[0]).dot(outward_hint) < 0.0:
        pts = list(reversed(pts))
        uvs = list(reversed(uvs))
    bm = bmesh.new()
    verts = [bm.verts.new(p) for p in pts]
    face = bm.faces.new(verts)
    uv_layer = bm.loops.layers.uv.verify()
    for loop, uv in zip(face.loops, uvs):
        loop[uv_layer].uv = uv
    return make_mesh_obj(name, bm, mat, parent, smooth=False, split_angle=None, auto_uv=False, recalc_normals=False)


def add_box(
    name: str,
    center: tuple[float, float, float],
    size: tuple[float, float, float],
    mat: bpy.types.Material,
    parent: bpy.types.Object,
    rot_deg: tuple[float, float, float] = (0.0, 0.0, 0.0),
    bevel: float = 0.0,
    smooth: bool = False,
) -> bpy.types.Object:
    bm = bmesh.new()
    bmesh.ops.create_cube(bm, size=1.0)
    bmesh.ops.scale(bm, vec=size, verts=bm.verts)
    if bevel > 0.0:
        bmesh.ops.bevel(bm, geom=list(bm.edges), offset=bevel, segments=1, affect="EDGES", clamp_overlap=True)
    rot_m = Euler(tuple(math.radians(a) for a in rot_deg), "XYZ").to_matrix().to_4x4()
    bmesh.ops.transform(bm, matrix=Matrix.Translation(center) @ rot_m, verts=bm.verts)
    return make_mesh_obj(name, bm, mat, parent, smooth=smooth, split_angle=34.0 if smooth else None)


def add_cylinder(
    name: str,
    center: tuple[float, float, float],
    radius1: float,
    radius2: float,
    depth: float,
    mat: bpy.types.Material,
    parent: bpy.types.Object,
    axis: str = "Z",
    segments: int = 16,
    rot_deg: tuple[float, float, float] = (0.0, 0.0, 0.0),
    cap_ends: bool = True,
) -> bpy.types.Object:
    bm = bmesh.new()
    bmesh.ops.create_cone(
        bm, cap_ends=cap_ends, cap_tris=False, segments=segments, radius1=radius1, radius2=radius2, depth=depth
    )
    if axis == "Y":
        base_rot = Euler((math.radians(90.0), 0.0, 0.0), "XYZ").to_matrix().to_4x4()
    elif axis == "X":
        base_rot = Euler((0.0, math.radians(90.0), 0.0), "XYZ").to_matrix().to_4x4()
    else:
        base_rot = Matrix.Identity(4)
    extra_rot = Euler(tuple(math.radians(a) for a in rot_deg), "XYZ").to_matrix().to_4x4()
    bmesh.ops.transform(bm, matrix=Matrix.Translation(center) @ extra_rot @ base_rot, verts=bm.verts)
    return make_mesh_obj(name, bm, mat, parent, smooth=True, split_angle=48.0)


def add_strut(
    name: str,
    p0: tuple[float, float, float],
    p1: tuple[float, float, float],
    radius: float,
    mat: bpy.types.Material,
    parent: bpy.types.Object,
    segments: int = 10,
) -> bpy.types.Object:
    v0, v1 = Vector(p0), Vector(p1)
    diff = v1 - v0
    if diff.length < 1e-5:
        return None
    mid = (v0 + v1) * 0.5
    bm = bmesh.new()
    bmesh.ops.create_cone(
        bm, cap_ends=True, cap_tris=False, segments=segments, radius1=radius, radius2=radius, depth=diff.length
    )
    quat = Vector((0.0, 0.0, 1.0)).rotation_difference(diff.normalized())
    bmesh.ops.transform(bm, matrix=Matrix.Translation(mid) @ quat.to_matrix().to_4x4(), verts=bm.verts)
    return make_mesh_obj(name, bm, mat, parent, smooth=True, split_angle=50.0)


def _bilerp(p00: Vector, p10: Vector, p11: Vector, p01: Vector, u: float, v: float) -> Vector:
    return p00.lerp(p10, u).lerp(p01.lerp(p11, u), v)


# ---------------------------------------------------------------------------
# Mi-8MT Component Builders
# ---------------------------------------------------------------------------

# Forward silky-smooth egg-shaped Mi-8MT nose & main cabin stations (Y = +6.10 back to Y = -2.22 clamshell portal!)
# Extra dome rounding station (6.02) eliminates any beakiness and matches official Mil Mi-8MT 3-view curvature.
FWD_CABIN_STATIONS = [
    (6.10, cabin_ring(0.18, 1.48, 1.72, 0.08, 0.08, crown=0.02, tumblehome=0.02)),  # 0: Smooth hemispherical nose apex
    (6.02, cabin_ring(0.46, 1.32, 1.90, 0.18, 0.16, crown=0.03, tumblehome=0.02)),  # 1: Smooth egg-dome rounding ring
    (5.84, cabin_ring(0.76, 1.14, 2.08, 0.26, 0.22, crown=0.05, tumblehome=0.03)),  # 2: Forward nose cheek
    (5.46, cabin_ring(1.02, 0.98, 2.22, 0.30, 0.24, crown=0.06, tumblehome=0.04)),  # 3: Lower nose observation sill
    (4.92, cabin_ring(1.16, 0.90, 2.34, 0.32, 0.24, crown=0.06, tumblehome=0.05)),  # 4: Upper windshield lower brow
    (3.95, cabin_ring(1.25, BELLY_Z, CABIN_ROOF_Z, 0.38, 0.24, crown=0.08, tumblehome=0.06)),  # 5: Windshield top / cabin start
    (2.50, cabin_ring(1.25, BELLY_Z, CABIN_ROOF_Z, 0.38, 0.24, crown=0.08, tumblehome=0.06)),  # 6: Forward cabin
    (0.50, cabin_ring(1.25, BELLY_Z, CABIN_ROOF_Z, 0.38, 0.24, crown=0.08, tumblehome=0.06)),  # 7: Mid cabin under rotor mast
    (-1.10, cabin_ring(1.24, BELLY_Z, CABIN_ROOF_Z, 0.38, 0.24, crown=0.08, tumblehome=0.06)),  # 8: Aft cabin
    (CLAMSHELL_HINGE_Y, cabin_ring(1.22, BELLY_Z + 0.04, CABIN_ROOF_Z - 0.02, 0.38, 0.24, crown=0.08, tumblehome=0.06)),  # 9: Rear portal
]

# Ring indices strictly below the horizontal lower chine waterline in 16-pt cabin_ring -> razor-sharp factory blue belly!
CABIN_BELLY_RING_INDICES = {0, 1, 13, 14, 15}


def _st_pt(station_idx: int, ring_idx: int) -> Vector:
    y, pts = FWD_CABIN_STATIONS[station_idx]
    x, z = pts[ring_idx]
    return Vector((x, y, z))


def build_fuselage_and_cargo_bay(parent: bpy.types.Object, mats: dict[str, bpy.types.Material], lod: int):
    """Sculpted Mi-8MT nose, 2.50 m main cabin (razor-sharp blue-grey underside) & hollow cargo bay."""
    # 1. Forward nose + main cabin shell (open at Y = -2.22 where split clamshell doors close it!)
    build_loft_along_y(
        "FuselageForwardCabin",
        FWD_CABIN_STATIONS,
        [mats["camo"], mats["underside"]],
        parent,
        cap_start=True,
        cap_end=False,
        split_angle=44.0,
        underside_ring_indices=CABIN_BELLY_RING_INDICES,
        underside_mat_idx=1,
    )

    # 2. Rear Cargo Portal Framing (flush cheek ribs + smooth upper roof taper into circular tail boom!)
    for sign, side in ((1.0, "Right"), (-1.0, "Left")):
        def cheek_ring(x_in: float, x_out: float, z_bot: float, z_top: float):
            pts = [
                (sign * x_in, z_bot + 0.04),
                (sign * (x_out - 0.14), z_bot),
                (sign * x_out, z_bot + 0.14),
                (sign * x_out, z_top - 0.28),
                (sign * (x_out - 0.22), z_top),
                (sign * x_in, z_top),
            ]
            return pts if sign > 0 else list(reversed(pts))

        cheek_stations = [
            (CLAMSHELL_HINGE_Y, cheek_ring(BAY_HALF_W, 1.22, BELLY_Z + 0.04, CABIN_ROOF_Z - 0.02)),
            (CLAMSHELL_HINGE_Y - 0.16, cheek_ring(BAY_HALF_W, 1.18, BELLY_Z + 0.08, CABIN_ROOF_Z - 0.02)),
        ]
        build_loft_along_y(f"PortalFrame_{side}", cheek_stations, mats["camo"], parent, split_angle=34.0)

    # Smooth teardrop aft upper transition from cabin roof into circular tail boom root (zero abrupt step!)
    aft_upper_stations = [
        (CLAMSHELL_HINGE_Y, cabin_ring(1.20, BAY_CEIL_Z - 0.02, CABIN_ROOF_Z - 0.02, 0.36, 0.04, crown=0.08, tumblehome=0.06)),
        (-2.78, cabin_ring(0.96, 2.50, 3.04, 0.32, 0.10, crown=0.06, tumblehome=0.05)),
        (-3.38, cabin_ring(0.68, 2.28, 3.03, 0.26, 0.18, crown=0.05, tumblehome=0.04)),
        (-3.86, circle_ring(0.0, 2.66, 0.51, 0.46, 16)),
    ]
    build_loft_along_y(
        "AftBoomTransition",
        aft_upper_stations,
        [mats["camo"], mats["underside"]],
        parent,
        split_angle=44.0,
        underside_ring_indices={0, 14, 15},
        underside_mat_idx=1,
    )

    # 3. Real Hollow Cargo Bay Interior (exposed when RearDoorLeft / RearDoorRight swing open!)
    if lod < 2:
        bay_len = 2.74
        bay_mid_y = -0.85
        add_box("CargoFloor", (0.0, bay_mid_y, BAY_FLOOR_Z - 0.04), (BAY_HALF_W * 2.02, bay_len, 0.09), mats["interior_floor"], parent)
        add_box(
            "CargoBulkheadFwd",
            (0.0, 0.52, (BAY_FLOOR_Z + BAY_CEIL_Z) * 0.5),
            (BAY_HALF_W * 2.02, 0.10, BAY_CEIL_Z - BAY_FLOOR_Z),
            mats["interior"],
            parent,
        )
        for sign, side in ((1.0, "Right"), (-1.0, "Left")):
            add_box(
                f"CargoWall_{side}",
                (sign * (BAY_HALF_W + 0.04), bay_mid_y, (BAY_FLOOR_Z + BAY_CEIL_Z) * 0.5),
                (0.08, bay_len, BAY_CEIL_Z - BAY_FLOOR_Z),
                mats["interior"],
                parent,
            )
        add_box("CargoCeiling", (0.0, bay_mid_y, BAY_CEIL_Z + 0.03), (BAY_HALF_W * 2.02, bay_len, 0.08), mats["interior"], parent)
        # Cargo floor tie-down tracks
        for sx in (-0.54, 0.54):
            add_box(f"CargoTrack_{sx:+.2f}", (sx, bay_mid_y - 0.04, BAY_FLOOR_Z + 0.012), (0.28, bay_len - 0.14, 0.02), mats["steel"], parent)
        # Folding Soviet troop benches along both interior walls
        for sign, side in ((1.0, "Right"), (-1.0, "Left")):
            add_box(f"TroopBenchSeat_{side}", (sign * 0.80, -0.90, 1.38), (0.34, 2.35, 0.05), mats["bench_olive"], parent)
            add_box(f"TroopBenchBack_{side}", (sign * 0.96, -0.90, 1.70), (0.05, 2.35, 0.42), mats["bench_olive"], parent)
        # External cargo sling hook well beneath main rotor CG
        add_box("SlingHookWell", (0.0, MAIN_HUB.y, BELLY_Z - 0.01), (0.36, 0.42, 0.05), mats["cavity"], parent)
        add_box("SlingHookRim", (0.0, MAIN_HUB.y, BELLY_Z - 0.004), (0.44, 0.50, 0.035), mats["steel"], parent)
    else:
        # Lightweight rear bulkhead cap for distant LOD2
        add_box(
            "CargoBulkheadLod2",
            (0.0, CLAMSHELL_HINGE_Y + 0.05, (BAY_FLOOR_Z + BAY_CEIL_Z) * 0.5),
            (BAY_HALF_W * 2.0, 0.08, BAY_CEIL_Z - BAY_FLOOR_Z),
            mats["interior"],
            parent,
        )


def build_clamshell_door(side: str, sign: float, root: bpy.types.Object, mats: dict[str, bpy.types.Material], lod: int) -> bpy.types.Object:
    """Build one hinged curved clamshell cargo door (RearDoorLeft or RearDoorRight)."""
    hinge = Vector((sign * BAY_HALF_W, CLAMSHELL_HINGE_Y, CLAMSHELL_HINGE_Z))
    door_grp = bpy.data.objects.new(f"RearDoor{side}", None)
    door_grp.location = hinge
    link_object(door_grp, root)

    # Local coordinates relative to hinge (0, 0, 0) at (sign * 1.02, -2.22, 1.82).
    # Door curves smoothly from x_local = 0 at y_local = 0 inward to centerline x_local = -sign * 1.02 at y_local = -1.42,
    # while belly sweeps upward from z_local = -0.90 (Z=0.92) to z_local = +0.26 (Z=2.08)!
    n_u = 6 if lod == 0 else (4 if lod == 1 else 3)
    n_v = 5 if lod == 0 else 3
    wall_t = 0.065

    def door_surface(u: float, v: float) -> Vector:
        # u: 0 at hinge edge -> 1 at rear centerline seam
        # v: 0 at bottom edge -> 1 at top edge (under aft boom)
        ang = u * (math.pi * 0.5)
        y_loc = -1.40 * math.sin(ang)
        x_world = sign * BAY_HALF_W * math.cos(ang)
        x_loc = x_world - hinge.x

        # Smooth upward egg-shaped belly sweep into tail boom; top fits flush beneath AftBoomTransition
        z_bot = (BELLY_Z + 0.04) + 1.32 * (u ** 1.48)
        z_top = (BAY_CEIL_Z + 0.02) - 0.14 * (u ** 1.15)
        z_world = z_bot + (z_top - z_bot) * v
        z_loc = z_world - hinge.z
        # Smooth continuous cabin-to-egg bulge (zero step at hinge!)
        bulge = 0.12 * math.sin(math.pi * v) * (1.0 - 0.45 * u) * math.sin(math.pi * min(1.0, u * 1.15 + 0.12))
        x_loc += sign * bulge * math.cos(ang)
        y_loc -= bulge * math.sin(ang)
        return Vector((x_loc, y_loc, z_loc))

    bm = bmesh.new()
    outer_grid = []
    inner_grid = []
    for iu in range(n_u + 1):
        u = iu / n_u
        ang = u * (math.pi * 0.5)
        out_n = Vector((sign * math.cos(ang), -math.sin(ang), -0.18 * u)).normalized()
        o_row, i_row = [], []
        for iv in range(n_v + 1):
            v = iv / n_v
            p = door_surface(u, v)
            o_row.append(bm.verts.new(p))
            i_row.append(bm.verts.new(p - out_n * wall_t))
        outer_grid.append(o_row)
        inner_grid.append(i_row)

    # Outer & inner skins (material 0 = camo, 1 = underside blue-grey, 2 = interior)
    # Clean single bottom row (iv == 0) matches cabin waterline smoothly without stair-stepping!
    for iu in range(n_u):
        for iv in range(n_v):
            o_quad = (outer_grid[iu][iv], outer_grid[iu + 1][iv], outer_grid[iu + 1][iv + 1], outer_grid[iu][iv + 1])
            i_quad = (inner_grid[iu][iv], inner_grid[iu][iv + 1], inner_grid[iu + 1][iv + 1], inner_grid[iu + 1][iv])
            if sign < 0:
                o_quad = tuple(reversed(o_quad))
                i_quad = tuple(reversed(i_quad))
            fo = bm.faces.new(o_quad)
            fo.material_index = 1 if iv == 0 else 0
            fi = bm.faces.new(i_quad)
            fi.material_index = 2

    # Perimeter rim edges
    for iu in range(n_u):
        for iv_edge, flip in ((0, True), (n_v, False)):
            quad = (outer_grid[iu][iv_edge], inner_grid[iu][iv_edge], inner_grid[iu + 1][iv_edge], outer_grid[iu + 1][iv_edge])
            if (sign < 0) ^ flip:
                quad = tuple(reversed(quad))
            f = bm.faces.new(quad)
            f.material_index = 2
    for iv in range(n_v):
        for iu_edge, flip in ((0, False), (n_u, True)):
            quad = (outer_grid[iu_edge][iv], outer_grid[iu_edge][iv + 1], inner_grid[iu_edge][iv + 1], inner_grid[iu_edge][iv])
            if (sign < 0) ^ flip:
                quad = tuple(reversed(quad))
            f = bm.faces.new(quad)
            f.material_index = 2

    make_mesh_obj(
        f"ClamshellSkin_{side}",
        bm,
        [mats["camo"], mats["underside"], mats["interior"]],
        door_grp,
        smooth=True,
        split_angle=40.0,
    )

    # Small rear clamshell porthole window & heavy exterior hinge knuckles
    if lod < 2:
        p_win = door_surface(0.54, 0.62)
        ang_w = 0.54 * math.pi * 0.5
        out_w = Vector((sign * math.cos(ang_w), -math.sin(ang_w), 0.0)).normalized()
        rot_z_deg = math.degrees(math.atan2(out_w.y, out_w.x)) - 90.0
        add_cylinder(
            f"ClamshellPortholeRim_{side}",
            tuple(p_win + out_w * 0.012),
            0.16,
            0.15,
            0.035,
            mats["steel"],
            door_grp,
            axis="Y",
            segments=12,
            rot_deg=(0.0, 0.0, rot_z_deg),
        )
        add_cylinder(
            f"ClamshellPortholeGlass_{side}",
            tuple(p_win + out_w * 0.022),
            0.13,
            0.13,
            0.025,
            mats["glass"],
            door_grp,
            axis="Y",
            segments=12,
            rot_deg=(0.0, 0.0, rot_z_deg),
        )
        for hz in (-0.42, 0.36):
            add_box(f"DoorHinge_{side}_{hz:+.2f}", (sign * 0.03, 0.02, hz), (0.10, 0.12, 0.12), mats["steel"], door_grp)

    return door_grp


def build_engine_cowling_and_pzu(parent: bpy.types.Object, mats: dict[str, bpy.types.Material], lod: int):
    """Iconic Mi-8MT twin TV3-117MT engine doghouse, bulbous PZU dust-separator intakes, oil cooler & exhausts."""
    # Main upper engine/transmission doghouse sitting atop cabin roof (Y = +3.35 back to Y = -2.40)
    doghouse_stations = [
        (3.45, cabin_ring(0.68, 2.94, 3.60, 0.24, 0.06, crown=0.04, tumblehome=0.04)),
        (2.80, cabin_ring(0.76, 2.94, 3.74, 0.26, 0.06, crown=0.05, tumblehome=0.05)),
        (1.60, cabin_ring(0.79, 2.94, 3.88, 0.28, 0.06, crown=0.06, tumblehome=0.06)),
        (MAIN_HUB.y, cabin_ring(0.80, 2.94, 3.92, 0.28, 0.06, crown=0.07, tumblehome=0.06)),
        (-0.20, cabin_ring(0.75, 2.94, 3.80, 0.26, 0.06, crown=0.05, tumblehome=0.06)),
        (-1.40, cabin_ring(0.64, 2.94, 3.58, 0.22, 0.06, crown=0.04, tumblehome=0.05)),
        (-2.38, cabin_ring(0.46, 2.94, 3.36, 0.18, 0.06, crown=0.03, tumblehome=0.04)),
    ]
    build_loft_along_y("EngineDoghouse", doghouse_stations, mats["camo"], parent, split_angle=38.0)

    # Signature Mi-8MT Twin PZU (Dust-Separator) Mushroom Intake Cowlings protruding forward over the cockpit!
    pzu_segs = 16 if lod == 0 else (10 if lod == 1 else 6)
    for sign, side in ((1.0, "Right"), (-1.0, "Left")):
        px = sign * 0.40
        pz = 3.35
        # Smooth bulbous PZU outer cowl ring (iconic round mushroom-head profile)
        pzu_stations = [
            (3.92, circle_ring(px, pz, 0.22, 0.22, pzu_segs)),
            (3.84, circle_ring(px, pz, 0.285, 0.285, pzu_segs)),
            (3.66, circle_ring(px, pz, 0.305, 0.305, pzu_segs)),
            (3.38, circle_ring(px, pz, 0.280, 0.280, pzu_segs)),
            (3.05, circle_ring(px, pz, 0.265, 0.265, pzu_segs)),
        ]
        build_loft_along_y(f"PZU_Cowl_{side}", pzu_stations, mats["camo_dark"], parent, cap_start=True, cap_end=True, split_angle=44.0)
        # Crisp metallic intake lip ring, recessed dark throat & vortex center spinner cone
        if lod < 2:
            add_cylinder(
                f"PZU_LipRing_{side}",
                (px, 3.91, pz),
                0.235,
                0.225,
                0.045,
                mats["steel"],
                parent,
                axis="Y",
                segments=pzu_segs,
            )
        add_cylinder(
            f"PZU_Throat_{side}",
            (px, 3.932, pz),
            0.205,
            0.205,
            0.025,
            mats["cavity"],
            parent,
            axis="Y",
            segments=pzu_segs,
        )
        add_cylinder(
            f"PZU_Spinner_{side}",
            (px, 3.99, pz),
            0.125,
            0.025,
            0.135,
            mats["olive"],
            parent,
            axis="Y",
            segments=max(8, pzu_segs - 4),
        )
        # Small top swirl-dust ejector scoop on PZU cowl
        if lod < 2:
            add_box(f"PZU_Ejector_{side}", (px + sign * 0.16, 3.55, pz + 0.22), (0.09, 0.24, 0.10), mats["steel"], parent)

    # Dorsal oil-cooler square intake scoop behind the main rotor mast + recessed slats
    add_box("OilCoolerScoop", (0.0, -0.35, 3.84), (0.48, 0.56, 0.24), mats["camo_dark"], parent, rot_deg=(-8.0, 0.0, 0.0), bevel=0.03)
    add_box("OilCoolerFace", (0.0, -0.07, 3.85), (0.38, 0.03, 0.16), mats["cavity"], parent, rot_deg=(-8.0, 0.0, 0.0))
    if lod == 0:
        for sz in (3.80, 3.85, 3.90):
            add_box(f"OilCoolerSlat_{sz:.2f}", (0.0, -0.06, sz), (0.37, 0.02, 0.015), mats["steel"], parent, rot_deg=(-8.0, 0.0, 0.0))

    # Sleek swept TV3-117MT oval exhaust ducts curving cleanly aft out of the upper engine cowling
    ex_segs = 14 if lod == 0 else (10 if lod == 1 else 8)
    for sign, side in ((1.0, "Right"), (-1.0, "Left")):
        # 3-station swept elliptical nozzle loft (flush at cowling -> angled outward -> flared oval outlet)
        ex_stations = [
            (0.42, circle_ring(sign * 0.62, 3.44, 0.16, 0.14, ex_segs)),
            (0.14, circle_ring(sign * 0.86, 3.43, 0.17, 0.15, ex_segs)),
            (-0.22, circle_ring(sign * 1.03, 3.40, 0.19, 0.16, ex_segs)),
        ]
        build_loft_along_y(f"ExhaustDuct_{side}", ex_stations, mats["exhaust"], parent, cap_start=True, cap_end=False, split_angle=44.0)
        # Recessed dark jet bore cap just inside the flared outlet
        add_cylinder(
            f"ExhaustBore_{side}",
            (sign * 0.99, -0.17, 3.40),
            0.155,
            0.155,
            0.05,
            mats["cavity"],
            parent,
            axis="Y",
            segments=ex_segs,
            rot_deg=(0.0, 0.0, sign * 24.0),
        )
        # Thin brushed-steel deflector collar tucked cleanly beneath the exhaust root
        if lod < 2:
            add_box(
                f"ExhaustFairing_{side}",
                (sign * 0.77, 0.18, 3.30),
                (0.08, 0.56, 0.14),
                mats["camo_dark"],
                parent,
                rot_deg=(0.0, 0.0, sign * 12.0),
                bevel=0.02,
            )

    # AI-9V Auxiliary Power Unit (APU) exhaust pipe at aft end of engine cowling
    add_cylinder("APU_Exhaust", (0.0, -2.44, 3.24), 0.095, 0.085, 0.26, mats["exhaust"], parent, axis="Y", segments=10)
    add_cylinder("APU_Bore", (0.0, -2.56, 3.24), 0.075, 0.075, 0.04, mats["cavity"], parent, axis="Y", segments=10)

    # Main rotor mast fairing collar & engine maintenance hatches
    add_cylinder(
        "MastCollar",
        (0.0, MAIN_HUB.y, 3.98),
        0.34,
        0.24,
        0.36,
        mats["camo_dark"],
        parent,
        axis="Z",
        segments=14 if lod < 2 else 8,
        rot_deg=(-MAIN_MAST_TILT_DEG, 0.0, 0.0),
    )
    if lod < 2:
        for sign, side in ((1.0, "Right"), (-1.0, "Left")):
            # Subtle realistic engine maintenance door & louvered cooling vents (dark steel backing, never pitch-black holes!)
            add_box(f"EngineDoorFrame_{side}", (sign * 0.785, 2.02, 3.44), (0.022, 1.56, 0.54), mats["camo_dark"], parent)
            add_box(f"EngineLouverBack_{side}", (sign * 0.796, 2.22, 3.46), (0.014, 0.54, 0.24), mats["steel"], parent)
            add_box(f"GearboxLouverBack_{side}", (sign * 0.782, 1.02, 3.54), (0.014, 0.42, 0.22), mats["steel"], parent)
            if lod == 0:
                for li in range(5):
                    ly = 1.99 + li * 0.115
                    add_box(f"EngineLouverSlat_{side}_{li}", (sign * 0.805, ly, 3.46), (0.016, 0.055, 0.22), mats["camo_dark"], parent, rot_deg=(0.0, 0.0, sign * 22.0))
                for li in range(4):
                    ly = 0.85 + li * 0.11
                    add_box(f"GearboxLouverSlat_{side}_{li}", (sign * 0.791, ly, 3.54), (0.016, 0.055, 0.20), mats["camo_dark"], parent, rot_deg=(0.0, 0.0, sign * 22.0))
            # Aft tail-shaft inspection panel
            add_box(f"AftCowlingPanel_{side}", (sign * 0.675, -1.18, 3.38), (0.018, 0.46, 0.20), mats["camo_dark"], parent, rot_deg=(0.0, 0.0, sign * -7.0))


def build_external_fuel_tanks(parent: bpy.types.Object, mats: dict[str, bpy.types.Material], lod: int):
    """Blueprint-accurate Mi-8MT external side fuel tanks (Frames 7-10, cleanly AHEAD of main gear) + starboard KO-50 heater."""
    segs = 16 if lod == 0 else (10 if lod == 1 else 6)
    # Both external fuel tanks sit cleanly between the forward cabin/door and Frame 10 (rear cone ends at Y=+0.16,
    # leaving ~19 cm clear gap ahead of the Frame 10/11/13 main landing gear pyramid at Y=-0.12!).
    for sign, side, y_front, y_back in (
        (1.0, "Right", 2.40, 0.42),   # Starboard 680 L tank (ahead of main gear, aft of KO-50 cabin heater)
        (-1.0, "Left", 2.36, 0.42),   # Port 745 L tank (cleanly aft of sliding door & cleanly ahead of main gear)
    ):
        tx = sign * 1.46
        tz = 1.24
        r_main = 0.355
        stations = [
            (y_front + 0.28, circle_ring(tx, tz, 0.06, 0.06, segs)),
            (y_front + 0.18, circle_ring(tx, tz, r_main * 0.68, r_main * 0.66, segs)),
            (y_front, circle_ring(tx, tz, r_main, r_main * 0.96, segs)),
            (y_back, circle_ring(tx, tz, r_main, r_main * 0.96, segs)),
            (y_back - 0.16, circle_ring(tx, tz, r_main * 0.68, r_main * 0.66, segs)),
            (y_back - 0.26, circle_ring(tx, tz, 0.06, 0.06, segs)),
        ]
        tank_bot_idx = {j for j in range(segs) if j < segs // 5 or j >= segs - segs // 5}
        build_loft_along_y(
            f"FuelTank_{side}",
            stations,
            [mats["camo"], mats["underside"]],
            parent,
            split_angle=44.0,
            underside_ring_indices=tank_bot_idx,
            underside_mat_idx=1,
        )
        # Heavy metal mounting straps & filler cap
        if lod < 2:
            strap_ys = (y_front - 0.28, (y_front + y_back) * 0.5, y_back + 0.28)
            for idx, sy in enumerate(strap_ys):
                add_cylinder(
                    f"TankStrap_{side}_{idx}",
                    (tx, sy, tz),
                    r_main + 0.015,
                    r_main + 0.015,
                    0.060,
                    mats["steel"],
                    parent,
                    axis="Y",
                    segments=segs,
                )
            add_cylinder(
                f"TankFiller_{side}",
                (tx, (y_front + y_back) * 0.5 + 0.25, tz + r_main + 0.01),
                0.072,
                0.072,
                0.04,
                mats["steel"],
                parent,
                axis="Z",
                segments=10,
            )

    # Sleek, flush-integrated starboard KO-50 heater blister fairing blended smoothly ahead of right tank (no protruding pipe!)
    h_segs = 10 if lod < 2 else 6
    ko_stations = [
        (3.32, circle_ring(1.26, 1.24, 0.05, 0.06, h_segs)),
        (3.16, circle_ring(1.30, 1.24, 0.14, 0.16, h_segs)),
        (2.86, circle_ring(1.32, 1.24, 0.16, 0.18, h_segs)),
        (2.60, circle_ring(1.30, 1.24, 0.12, 0.14, h_segs)),
    ]
    build_loft_along_y("KO50_HeaterFairing", ko_stations, mats["camo_dark"], parent, split_angle=44.0)


def build_outriggers_and_rockets(parent: bpy.types.Object, mats: dict[str, bpy.types.Material], lod: int):
    """Iconic Soviet Mi-8MT BD3-57KrVM tubular weapon outriggers + twin UB-32-57 57 mm rocket pods."""
    pod_segs = 14 if lod == 0 else (8 if lod == 1 else 6)
    for sign, side in ((1.0, "Right"), (-1.0, "Left")):
        # Main horizontal outrigger boom beam (angled slightly downward from cabin shoulder)
        y_boom = 1.15
        p_in = (sign * 1.22, y_boom, 1.72)
        p_mid = (sign * 1.94, y_boom, 1.62)
        p_out = (sign * 2.50, y_boom, 1.54)
        add_strut(f"OutriggerMain_{side}", p_in, p_out, 0.048, mats["olive"], parent, segments=8)
        # Upper diagonal tension strut & forward/aft brace struts into fuselage frame
        add_strut(f"OutriggerTopBrace_{side}", (sign * 1.24, y_boom, 2.38), p_mid, 0.032, mats["olive"], parent, segments=8)
        if lod < 2:
            add_strut(f"OutriggerFwdBrace_{side}", (sign * 1.25, y_boom + 0.62, 1.68), p_mid, 0.026, mats["steel"], parent, segments=6)
            add_strut(f"OutriggerAftBrace_{side}", (sign * 1.25, y_boom - 0.62, 1.68), p_mid, 0.026, mats["steel"], parent, segments=6)
            add_strut(f"OutriggerTipBrace_{side}", (sign * 1.24, y_boom, 2.36), p_out, 0.024, mats["olive"], parent, segments=6)

        # Two BD3-57 weapon pylons per outrigger (inner + outer)
        for p_idx, (px, pz) in enumerate(((sign * 1.92, 1.50), (sign * 2.42, 1.43))):
            add_box(f"WeaponPylon_{side}_{p_idx}", (px, y_boom + 0.04, pz), (0.09, 0.68, 0.22), mats["camo_dark"], parent, bevel=0.01)

        # Classic Soviet UB-32-57 32-tube 57 mm rocket pod on inner pylon (bare aluminum cylinder + honeycomb nose cone!)
        rx = sign * 1.92
        rz = 1.18
        add_cylinder(f"UB32_Body_{side}", (rx, y_boom + 0.05, rz), 0.235, 0.235, 1.38, mats["aluminum"], parent, axis="Y", segments=pod_segs)
        add_cylinder(f"UB32_NoseCone_{side}", (rx, y_boom + 0.89, rz), 0.145, 0.235, 0.30, mats["aluminum"], parent, axis="Y", segments=pod_segs)
        add_cylinder(f"UB32_FrontFace_{side}", (rx, y_boom + 1.035, rz), 0.135, 0.135, 0.02, mats["steel"], parent, axis="Y", segments=pod_segs)
        add_cylinder(f"UB32_RearCone_{side}", (rx, y_boom - 0.78, rz), 0.235, 0.155, 0.28, mats["steel"], parent, axis="Y", segments=pod_segs)
        if lod == 0:
            # Dark clamp bands & recessed 57 mm rocket-tube cluster on front face
            for by in (y_boom - 0.24, y_boom + 0.34):
                add_cylinder(f"UB32_Band_{side}_{by:+.2f}", (rx, by, rz), 0.242, 0.242, 0.045, mats["steel"], parent, axis="Y", segments=pod_segs)
            add_cylinder(f"UB32_TubeC_{side}", (rx, y_boom + 1.046, rz), 0.024, 0.024, 0.014, mats["cavity"], parent, axis="Y", segments=6)
            for k in range(6):
                ka = k * math.pi / 3.0
                add_cylinder(
                    f"UB32_Tube_{side}_{k}",
                    (rx + 0.072 * math.cos(ka), y_boom + 1.046, rz + 0.072 * math.sin(ka)),
                    0.024,
                    0.024,
                    0.014,
                    mats["cavity"],
                    parent,
                    axis="Y",
                    segments=6,
                )


def build_cockpit_and_windows(parent: bpy.types.Object, mats: dict[str, bpy.types.Material], lod: int):
    """Wrap-around Mi-8MT glazed nose, blistered sliding cockpit side windows, port sliding door & 5 portholes."""
    glass = mats["glass"]
    frame = mats["steel"]

    # 1. Main wrap-around 6-pane upper windshield across station 4 (Y=4.92) -> station 5 (Y=3.95)
    windshield_spans = (
        ("WindshieldRightCenter", 6, 7, Vector((0.35, 0.82, 0.45))),
        ("WindshieldLeftCenter", 7, 8, Vector((-0.35, 0.82, 0.45))),
        ("WindshieldRightOuter", 5, 6, Vector((0.76, 0.56, 0.32))),
        ("WindshieldLeftOuter", 8, 9, Vector((-0.76, 0.56, 0.32))),
        ("WindshieldRightCorner", 4, 5, Vector((0.92, 0.34, 0.16))),
        ("WindshieldLeftCorner", 9, 10, Vector((-0.92, 0.34, 0.16))),
    )
    for wname, i0, i1, hint in windshield_spans:
        p00, p10 = _st_pt(4, i0), _st_pt(4, i1)
        p11, p01 = _st_pt(5, i1), _st_pt(5, i0)
        fq = [
            _bilerp(p00, p10, p11, p01, 0.02, 0.02),
            _bilerp(p00, p10, p11, p01, 0.98, 0.02),
            _bilerp(p00, p10, p11, p01, 0.98, 0.97),
            _bilerp(p00, p10, p11, p01, 0.02, 0.97),
        ]
        gq = [
            _bilerp(p00, p10, p11, p01, 0.055, 0.06),
            _bilerp(p00, p10, p11, p01, 0.945, 0.06),
            _bilerp(p00, p10, p11, p01, 0.945, 0.93),
            _bilerp(p00, p10, p11, p01, 0.055, 0.93),
        ]
        add_conformal_panel(f"{wname}_Frame", fq, 0.009, 0.012, frame, parent, hint)
        add_conformal_panel(f"{wname}_Glass", gq, 0.014, 0.008, glass, parent, hint)

    # 2. Authentic Mi-8MT lower-chin & cheek observation windows (station 2->3 and 3->4; solid top nose bonnet!)
    lower_nose_spans = (
        ("NoseLowerRightFwd", 2, 3, 4, 5, Vector((0.88, 0.48, 0.04))),
        ("NoseLowerLeftFwd", 2, 3, 9, 10, Vector((-0.88, 0.48, 0.04))),
        ("NoseChinSideRight", 2, 3, 3, 4, Vector((0.94, 0.34, -0.04))),
        ("NoseChinSideLeft", 2, 3, 10, 11, Vector((-0.94, 0.34, -0.04))),
        ("NoseCheekRight", 3, 4, 4, 5, Vector((0.88, 0.46, 0.08))),
        ("NoseCheekLeft", 3, 4, 9, 10, Vector((-0.88, 0.46, 0.08))),
        ("NoseLowerRightAft", 3, 4, 3, 4, Vector((0.95, 0.30, -0.02))),
        ("NoseLowerLeftAft", 3, 4, 10, 11, Vector((-0.95, 0.30, -0.02))),
    )
    for wname, s0, s1, i0, i1, hint in lower_nose_spans:
        p00, p10 = _st_pt(s0, i0), _st_pt(s0, i1)
        p11, p01 = _st_pt(s1, i1), _st_pt(s1, i0)
        fq = [
            _bilerp(p00, p10, p11, p01, 0.02, 0.02),
            _bilerp(p00, p10, p11, p01, 0.98, 0.02),
            _bilerp(p00, p10, p11, p01, 0.98, 0.98),
            _bilerp(p00, p10, p11, p01, 0.02, 0.98),
        ]
        gq = [
            _bilerp(p00, p10, p11, p01, 0.06, 0.06),
            _bilerp(p00, p10, p11, p01, 0.94, 0.06),
            _bilerp(p00, p10, p11, p01, 0.94, 0.94),
            _bilerp(p00, p10, p11, p01, 0.06, 0.94),
        ]
        add_conformal_panel(f"{wname}_Frame", fq, 0.008, 0.011, frame, parent, hint)
        add_conformal_panel(f"{wname}_Glass", gq, 0.013, 0.007, glass, parent, hint)

    # Subtle nose avionics access hatch on top of the solid metal nose bonnet
    if lod < 2:
        add_box("NoseBonnetHatch", (0.0, 5.42, 2.22), (0.64, 0.44, 0.02), mats["camo_dark"], parent, rot_deg=(-20.0, 0.0, 0.0))

    # 3. Sleek sculpted convex domed blistered sliding cockpit side windows (integrated into cockpit cheek)
    for sign, side in ((1.0, "Right"), (-1.0, "Left")):
        bm_blister = bmesh.new()
        blister_rings = [
            (sign * 1.22, 0.48, 0.33, 0),
            (sign * 1.255, 0.45, 0.30, 0),
            (sign * 1.295, 0.38, 0.24, 1),
            (sign * 1.320, 0.22, 0.14, 1),
        ]
        n_b = 12 if lod < 2 else 8
        yc, zc = 4.30, 2.24
        rings_b = []
        for bx, ry, rz, _ in blister_rings:
            ring = []
            for k in range(n_b):
                a = (2.0 * math.pi * k) / n_b
                # Rounded-rectangle superellipse profile (power 0.65) for authentic Mi-8 blister window!
                ca, sa = math.cos(a), math.sin(a)
                sy = math.copysign(abs(ca) ** 0.62, ca) * ry
                sz = math.copysign(abs(sa) ** 0.62, sa) * rz
                # Slight forward inward taper matching nose contour
                bx_taper = bx - sign * 0.045 * max(0.0, sy / ry)
                ring.append(bm_blister.verts.new((bx_taper, yc + sy, zc + sz)))
            rings_b.append(ring)
        for ri in range(len(rings_b) - 1):
            r0, r1 = rings_b[ri], rings_b[ri + 1]
            m_idx = 0 if ri == 0 else 1
            for k in range(n_b):
                kn = (k + 1) % n_b
                quad = (r0[k], r0[kn], r1[kn], r1[k]) if sign < 0 else (r0[k], r1[k], r1[kn], r0[kn])
                f = bm_blister.faces.new(quad)
                f.material_index = m_idx
        cap_verts = rings_b[-1] if sign < 0 else list(reversed(rings_b[-1]))
        bm_blister.faces.new(cap_verts).material_index = 1
        make_mesh_obj(f"CockpitSideBlister_{side}", bm_blister, [frame, glass], parent, smooth=True, split_angle=44.0)

    # 4. Port-side sliding troop entry door (X = -1.25, Y = +3.60..+2.72) with flush painted rail & step!
    add_box("PortSlidingDoor", (-1.268, 3.16, 1.88), (0.036, 0.90, 1.56), mats["camo_dark"], parent, bevel=0.010)
    add_box("PortDoorRail", (-1.272, 2.52, 2.69), (0.032, 1.66, 0.042), mats["camo_dark"], parent)
    add_box("PortDoorStep", (-1.31, 3.16, 0.94), (0.16, 0.60, 0.038), frame, parent)
    # Porthole inside sliding door (aligned with cabin porthole belt at Z = 2.22 m)
    porthole_segs = 14 if lod == 0 else (8 if lod == 1 else 6)
    add_cylinder("PortDoorPortholeRim", (-1.295, 3.16, 2.22), 0.205, 0.195, 0.035, frame, parent, axis="X", segments=porthole_segs)
    add_cylinder("PortDoorPortholeGlass", (-1.305, 3.16, 2.22), 0.170, 0.170, 0.025, glass, parent, axis="X", segments=porthole_segs)

    # 5. Authentic Mi-8MT Cabin Portholes: 5 per side along upper cabin belt Z = 2.22 m (35+ cm above gear mount!)
    # Port: 1 in sliding door (+3.16) + 4 along cabin (+1.78, +0.78, -0.22, -1.22) = 5 total
    # Starboard: 5 evenly spaced along cabin (+2.78, +1.78, +0.78, -0.22, -1.22) = 5 total
    starboard_ys = (2.78, 1.78, 0.78, -0.22, -1.22)
    port_ys = (1.78, 0.78, -0.22, -1.22)
    for sign, side, ys in ((1.0, "Right", starboard_ys), (-1.0, "Left", port_ys)):
        for idx, wy in enumerate(ys):
            wx = sign * 1.252
            wz = 2.22
            if lod < 2:
                add_cylinder(
                    f"PortholeRim_{side}_{idx}",
                    (wx, wy, wz),
                    0.215,
                    0.205,
                    0.040,
                    frame,
                    parent,
                    axis="X",
                    segments=porthole_segs,
                )
            add_cylinder(
                f"PortholeGlass_{side}_{idx}",
                (wx + sign * 0.015, wy, wz),
                0.185 if lod == 2 else 0.178,
                0.185 if lod == 2 else 0.178,
                0.030,
                glass,
                parent,
                axis="X",
                segments=porthole_segs,
            )

    # 6. Compact authentic cheek pitot probes, windshield wipers & chin landing lamp (clean transport nose  -  no whiskers!)
    if lod < 2:
        # Short 24 cm L-mounted pitot airspeed probes tucked cleanly on upper nose cheeks
        for sign, side in ((1.0, "Right"), (-1.0, "Left")):
            add_strut(f"PitotMount_{side}", (sign * 0.96, 5.22, 2.18), (sign * 1.08, 5.22, 2.18), 0.010, mats["steel"], parent, segments=6)
            add_strut(f"PitotProbe_{side}", (sign * 1.08, 5.18, 2.18), (sign * 1.08, 5.44, 2.18), 0.009, mats["steel"], parent, segments=6)
        # Windshield wiper arms resting cleanly on the 4.92 -> 3.95 windshield
        for sign, side in ((1.0, "Right"), (-1.0, "Left")):
            add_strut(f"Wiper_{side}", (sign * 0.14, 4.92, 2.38), (sign * 0.46, 4.56, 2.74), 0.010, mats["gunmetal"], parent, segments=6)
        # Nose chin landing spotlight tucked flush under lower nose
        add_cylinder("NoseLampHousing", (-0.34, 5.38, 0.98), 0.085, 0.075, 0.10, frame, parent, axis="Y", segments=10, rot_deg=(-14.0, 0.0, 0.0))
        add_cylinder("NoseLampLens", (-0.34, 5.43, 0.97), 0.068, 0.068, 0.02, mats["lamp_warm"], parent, axis="Y", segments=10, rot_deg=(-14.0, 0.0, 0.0))


def build_tail_boom_and_fin(parent: bpy.types.Object, mats: dict[str, bpy.types.Material], lod: int):
    """Long slender circular Mi-8MT tail boom, dorsal shaft fairing, stabilizers, tail skid, ASO-2V flares & swept tail fin."""
    boom_segs = 16 if lod == 0 else (10 if lod == 1 else 8)
    # 1. Tapered circular tail boom (Y = -3.72 seamlessly meeting AftBoomTransition back to Y = -10.95)
    boom_stations = [
        (-3.72, circle_ring(0.0, 2.66, 0.52, 0.47, boom_segs)),
        (-5.20, circle_ring(0.0, 2.69, 0.44, 0.41, boom_segs)),
        (-7.60, circle_ring(0.0, 2.72, 0.35, 0.34, boom_segs)),
        (-10.10, circle_ring(0.0, 2.75, 0.27, 0.27, boom_segs)),
        (-10.95, circle_ring(0.0, 2.77, 0.24, 0.24, boom_segs)),
    ]
    # Razor-sharp straight underside blue stripe along the lower third of the tapered tail boom
    boom_bot_idx = {j for j in range(boom_segs) if j < boom_segs // 5 or j >= boom_segs - boom_segs // 5}
    build_loft_along_y(
        "TailBoom",
        boom_stations,
        [mats["camo"], mats["underside"]],
        parent,
        split_angle=44.0,
        underside_ring_indices=boom_bot_idx,
        underside_mat_idx=1,
    )

    # 2. Dorsal tail-rotor driveshaft fairing along top of boom
    shaft_stations = [
        (-2.35, cabin_ring(0.18, 3.00, 3.30, 0.07, 0.03, crown=0.02, tumblehome=0.02)),
        (-5.20, cabin_ring(0.14, 3.02, 3.24, 0.05, 0.02, crown=0.02, tumblehome=0.01)),
        (-8.60, cabin_ring(0.12, 2.98, 3.16, 0.04, 0.02, crown=0.015, tumblehome=0.01)),
        (-10.85, cabin_ring(0.11, 2.94, 3.10, 0.04, 0.02, crown=0.015, tumblehome=0.01)),
    ]
    build_loft_along_y("TailShaftTunnel", shaft_stations, mats["camo_dark"], parent, split_angle=36.0)

    # 3. Swept airfoil vertical tail fin / tail rotor pylon (Y = -10.55 to -12.32, rising up to Z = 4.62)
    def fin_ring(y_le: float, y_te: float, half_t: float) -> list[tuple[float, float]]:
        chord = y_le - y_te
        return [
            (0.0, y_le),
            (half_t * 0.72, y_le - chord * 0.14),
            (half_t, y_le - chord * 0.34),
            (half_t * 0.82, y_le - chord * 0.66),
            (half_t * 0.38, y_le - chord * 0.88),
            (0.0, y_te),
            (-half_t * 0.38, y_le - chord * 0.88),
            (-half_t * 0.82, y_le - chord * 0.66),
            (-half_t, y_le - chord * 0.34),
            (-half_t * 0.72, y_le - chord * 0.14),
        ]

    fin_stations = [
        (2.50, fin_ring(-10.22, -11.30, 0.23)),
        (2.96, fin_ring(-10.58, -11.66, 0.21)),
        (3.56, fin_ring(-10.98, -12.02, 0.19)),
        (4.16, fin_ring(-11.34, -12.28, 0.17)),
        (4.56, fin_ring(-11.54, TAIL_TIP_Y, 0.13)),
        (4.64, fin_ring(-11.64, TAIL_TIP_Y + 0.08, 0.06)),
    ]
    build_loft_along_z("TailFinPylon", fin_stations, mats["camo"], parent, split_angle=44.0)

    # Tail rotor gearbox fairing pod & port-side stub shaft housing
    add_cylinder(
        "TailGearboxPod",
        (-0.14, TAIL_HUB.y, TAIL_HUB.z),
        0.18,
        0.15,
        0.46,
        mats["camo_dark"],
        parent,
        axis="X",
        segments=12 if lod < 2 else 8,
    )
    # Red anti-collision beacon atop tail pylon
    add_cylinder("TailBeacon", (0.0, -11.92, 4.68), 0.055, 0.045, 0.10, mats["nav_red"], parent, axis="Z", segments=10)

    # 4. Horizontal stabilizer fins (span = 2.70 m -> X = +/-1.35)
    for sign, side in ((1.0, "Right"), (-1.0, "Left")):
        add_box(
            f"HorizStab_{side}",
            (sign * 0.76, -9.55, 2.74),
            (1.18, 0.56, 0.075),
            mats["camo"],
            parent,
            rot_deg=(4.0, 0.0, sign * -5.0),
            bevel=0.02,
            smooth=True,
        )
        # Small tip fairing plate
        add_box(f"HorizStabTip_{side}", (sign * 1.34, -9.60, 2.74), (0.035, 0.44, 0.13), mats["camo_dark"], parent)

    # 5. Iconic Mi-8 angled tubular tail bumper skid below aft tail boom
    skid_tip = (0.0, -10.50, 1.66)
    add_strut("TailSkidMain", (0.0, -9.98, 2.52), skid_tip, 0.028, mats["steel"], parent, segments=8)
    add_strut("TailSkidAft", (0.0, -10.76, 2.52), skid_tip, 0.024, mats["steel"], parent, segments=8)
    add_box("TailSkidShoe", (0.0, -10.52, 1.64), (0.14, 0.24, 0.05), mats["steel"], parent, rot_deg=(12.0, 0.0, 0.0))

    # 6. ASO-2V Infrared Flare Dispenser Cassettes mounted cleanly along forward tail boom flanks (zero notch at clamshell!)
    for sign, side in ((1.0, "Right"), (-1.0, "Left")):
        add_box(
            f"ASO2V_FlarePod_{side}",
            (sign * 0.50, -4.35, 2.48),
            (0.11, 0.64, 0.17),
            mats["camo_dark"],
            parent,
            rot_deg=(0.0, sign * -18.0, sign * 3.0),
            bevel=0.015,
        )

    # 7. DISS-15 Doppler radar flat box under forward boom & VHF/towel-bar antennas
    add_box("DISS15_DopplerBox", (0.0, -4.75, 2.22), (0.48, 0.72, 0.16), mats["radome"], parent, bevel=0.02)
    if lod < 2:
        # Dorsal & ventral blade antennas + iconic towel-bar HF antenna on starboard boom
        add_box("TailBladeAntTop", (0.0, -6.55, 3.38), (0.03, 0.24, 0.34), mats["radome"], parent, rot_deg=(-18.0, 0.0, 0.0))
        add_box("TailBladeAntBot", (0.0, -7.85, 2.22), (0.03, 0.20, 0.28), mats["radome"], parent, rot_deg=(18.0, 0.0, 0.0))
        add_strut("HF_TowelBar_Rail", (0.50, -5.20, 2.74), (0.42, -8.30, 2.78), 0.012, mats["steel"], parent, segments=6)
        add_strut("HF_TowelBar_Fwd", (0.38, -5.20, 2.74), (0.50, -5.20, 2.74), 0.012, mats["steel"], parent, segments=6)
        add_strut("HF_TowelBar_Aft", (0.30, -8.30, 2.78), (0.42, -8.30, 2.78), 0.012, mats["steel"], parent, segments=6)


def build_landing_gear(parent: bpy.types.Object, mats: dict[str, bpy.types.Material], lod: int):
    """Non-retractable Mi-8MT tri-cycle landing gear: dual nose wheel + wide 4.50 m main gear (tires at Z=0)."""
    wheel_segs = 18 if lod == 0 else (10 if lod == 1 else 8)

    def add_wheel(name: str, cx: float, cy: float, cz: float, radius: float, width: float):
        # Chunky aviation balloon tire with proud Soviet green rim & hubcap
        if lod == 0:
            add_cylinder(f"{name}_Tire", (cx, cy, cz), radius, radius, width * 0.72, mats["rubber"], parent, axis="X", segments=wheel_segs)
            for s_off in (-1.0, 1.0):
                add_cylinder(
                    f"{name}_Sidewall_{s_off:+.0f}",
                    (cx + s_off * width * 0.41, cy, cz),
                    radius * 0.88,
                    radius,
                    width * 0.12,
                    mats["rubber"],
                    parent,
                    axis="X",
                    segments=wheel_segs,
                    rot_deg=(0.0, 0.0, 180.0 if s_off > 0 else 0.0),
                )
        else:
            add_cylinder(f"{name}_Tire", (cx, cy, cz), radius, radius, width * 0.90, mats["rubber"], parent, axis="X", segments=wheel_segs)
        # Proud iconic Soviet green aircraft wheel hub clearly readable from side/3-4 angles
        add_cylinder(f"{name}_Hub", (cx, cy, cz), radius * 0.54, radius * 0.54, width * 1.02, mats["wheel_hub"], parent, axis="X", segments=max(8, wheel_segs - 4))
        add_cylinder(f"{name}_AxleCap", (cx, cy, cz), radius * 0.22, radius * 0.22, width * 1.12, mats["steel"], parent, axis="X", segments=8)

    # 1. Dual Castering Nose Gear (Y = +4.15, axle Z = NOSE_TIRE_R = 0.295 -> rests flush on Z = 0.000)
    nz = NOSE_TIRE_R
    for sx in (-0.145, 0.145):
        add_wheel(f"NoseWheel_{sx:+.2f}", sx, NOSE_GEAR_Y, nz, NOSE_TIRE_R, 0.13)
    add_cylinder("NoseAxle", (0.0, NOSE_GEAR_Y, nz), 0.042, 0.042, 0.34, mats["steel"], parent, axis="X", segments=8)
    # Forward-angled oleo strut from chin belly down to nose axle
    add_strut("NoseOleoUpper", (0.0, NOSE_GEAR_Y + 0.24, 1.04), (0.0, NOSE_GEAR_Y + 0.06, 0.54), 0.065, mats["olive"], parent, segments=10)
    add_strut("NoseOleoLower", (0.0, NOSE_GEAR_Y + 0.06, 0.54), (0.0, NOSE_GEAR_Y, nz), 0.045, mats["aluminum"], parent, segments=10)
    add_strut("NoseDragBrace", (0.0, NOSE_GEAR_Y - 0.38, 0.94), (0.0, NOSE_GEAR_Y + 0.06, 0.54), 0.032, mats["steel"], parent, segments=8)

    # 2. Blueprint-Accurate Wide-Track Main Landing Gear (Frames 10 / 11 / 13 pyramid  -  100% clear of tanks & windows!)
    # - Shock strut (амортизатор): Frame 10 bracket (Y=-0.06, Z=1.66, strictly below portholes & behind fuel tank!)
    # - Half-axle (полуось): Frame 11 lower fuselage keel (Y=-0.12, Z=0.96) -> wheel knuckle
    # - Rear drag brace (задний подкос): Frame 13 lower fuselage keel (Y=-1.10, Z=0.96) -> wheel knuckle
    mz = MAIN_TIRE_R
    for sign, side in ((1.0, "Right"), (-1.0, "Left")):
        add_wheel(f"MainWheel_{side}", sign * MAIN_GEAR_X, MAIN_GEAR_Y, mz, MAIN_TIRE_R, 0.34)
        knuckle = (sign * 1.96, MAIN_GEAR_Y, mz)
        add_strut(f"MainAxle_{side}", knuckle, (sign * (MAIN_GEAR_X + 0.06), MAIN_GEAR_Y, mz), 0.056, mats["steel"], parent, segments=8)
        # Frame 10 upper two-chamber shock-absorber oleo strut (cleanly behind fuel tank Y=+0.16, well below windows Z=2.22!)
        top_anchor = (sign * 1.24, -0.06, 1.66)
        mid_oleo = (sign * 1.62, -0.09, 1.06)
        add_strut(f"MainOleoUpper_{side}", top_anchor, mid_oleo, 0.068, mats["olive"], parent, segments=10)
        add_strut(f"MainOleoPiston_{side}", mid_oleo, knuckle, 0.046, mats["aluminum"], parent, segments=10)
        # Frame 11 transverse half-axle (полуось) + Frame 13 rear diagonal drag brace (задний подкос)
        add_strut(f"MainHalfAxle_{side}", (sign * 1.06, MAIN_GEAR_Y, 0.96), knuckle, 0.045, mats["olive"], parent, segments=8)
        add_strut(f"MainRearBrace_{side}", (sign * 1.06, MAIN_GEAR_Y - 0.98, 0.96), knuckle, 0.042, mats["olive"], parent, segments=8)
        if lod < 2:
            # Heavy streamlined Frame 10 external trunnion fairing bracket on lower-mid cabin side
            add_box(f"MainGearMount_{side}", (sign * 1.28, -0.06, 1.66), (0.16, 0.30, 0.24), mats["camo_dark"], parent, bevel=0.025)
        if lod == 0:
            add_strut(f"MainTorqueLinkUpper_{side}", (sign * 1.70, -0.10, 0.92), (sign * 1.86, -0.26, 0.72), 0.018, mats["steel"], parent, segments=6)
            add_strut(f"MainTorqueLinkLower_{side}", (sign * 1.86, -0.26, 0.72), (sign * 1.90, -0.12, 0.54), 0.018, mats["steel"], parent, segments=6)


def build_details_and_markings(parent: bpy.types.Object, mats: dict[str, bpy.types.Material], lod: int):
    """Nav lights, hoist boom, grab rails, and authentic Soviet VVS Red Stars, Bort '42' & ОПАСНО decals."""
    decal_mat = mats["decal"]

    # Streamlined navigation lights mounted cleanly on forward fuel tank shoulders (aligned with new tank span!)
    add_box("NavLightPod_Right", (1.81, 2.02, 1.36), (0.08, 0.20, 0.09), mats["camo_dark"], parent, bevel=0.02)
    add_box("NavLightPod_Left", (-1.81, 2.00, 1.36), (0.08, 0.20, 0.09), mats["camo_dark"], parent, bevel=0.02)
    add_box("NavLight_Right", (1.85, 2.08, 1.36), (0.04, 0.10, 0.06), mats["nav_green"], parent, bevel=0.012)
    add_box("NavLight_Left", (-1.85, 2.06, 1.36), (0.04, 0.10, 0.06), mats["nav_red"], parent, bevel=0.012)

    # Compact tucked rescue winch housing & grab rail flush along port sliding door (no protruding stick!)
    if lod < 2:
        add_box("RescueHoistHousing", (-1.29, 3.16, 2.79), (0.14, 0.34, 0.14), mats["camo_dark"], parent, bevel=0.025)
        add_strut("DoorGrabRail", (-1.275, 2.68, 1.48), (-1.275, 2.68, 2.12), 0.012, mats["steel"], parent, segments=6)

    # Authentic Soviet VVS Markings (Red Stars on tail boom + Bort "42" on forward cabin flanks + ОПАСНО)
    for sign, side in ((1.0, "Right"), (-1.0, "Left")):
        hint = Vector((sign, 0.0, 0.0))

        # 1. Iconic Soviet Red Star on both sides of the mid tail boom (Y = -6.95..-6.05)
        st_l, st_r = (-6.02, -6.92) if sign > 0 else (-6.92, -6.02)
        # Boom radius around Y=-6.5 is ~0.39 m centered at Z=2.70
        x_boom_mid = sign * 0.405
        add_decal_quad(
            f"Decal_RedStar_Boom_{side}",
            [
                Vector((x_boom_mid, st_l, 2.46)),
                Vector((x_boom_mid, st_r, 2.46)),
                Vector((x_boom_mid, st_r, 2.96)),
                Vector((x_boom_mid, st_l, 2.96)),
            ],
            (0.02, 0.04, 0.45, 0.96),
            0.014,
            decal_mat,
            parent,
            hint,
        )

        # 2. Tactical Bort Number "42" (viewed from outside: starboard +X reads aft->fwd, port -X reads fwd->aft!)
        if sign > 0:
            bn_l, bn_r = 3.04, 3.88
        else:
            bn_l, bn_r = 2.56, 1.72
        add_decal_quad(
            f"Decal_Bort42_{side}",
            [
                Vector((sign * 1.255, bn_l, 1.62)),
                Vector((sign * 1.255, bn_r, 1.62)),
                Vector((sign * 1.255, bn_r, 2.02)),
                Vector((sign * 1.255, bn_l, 2.02)),
            ],
            (0.50, 0.48, 0.97, 0.95),
            0.014,
            decal_mat,
            parent,
            hint,
        )

        # 3. Red "ОПАСНО" tail rotor warning stripe near aft boom (Y = -8.78..-7.88)
        if lod < 2:
            op_l, op_r = (-8.78, -7.88) if sign > 0 else (-7.88, -8.78)
            x_boom_aft = sign * 0.325
            add_decal_quad(
                f"Decal_Opasno_{side}",
                [
                    Vector((x_boom_aft, op_l, 2.58)),
                    Vector((x_boom_aft, op_r, 2.58)),
                    Vector((x_boom_aft, op_r, 2.86)),
                    Vector((x_boom_aft, op_l, 2.86)),
                ],
                (0.49, 0.05, 0.98, 0.42),
                0.014,
                decal_mat,
                parent,
                hint,
            )


def build_main_rotor(root: bpy.types.Object, mats: dict[str, bpy.types.Material], lod: int) -> bpy.types.Object:
    """5-blade Mil Mi-8MT main rotor (21.29 m diameter, 4.5 deg forward tilt, detailed articulated hub)."""
    rotor_grp = bpy.data.objects.new("MainRotor", None)
    rotor_grp.location = MAIN_HUB
    rotor_grp.rotation_euler = Euler((math.radians(-MAIN_MAST_TILT_DEG), 0.0, 0.0), "XYZ")
    link_object(rotor_grp, root)

    hub_segs = 16 if lod == 0 else (10 if lod == 1 else 8)
    # Main drive shaft & swashplate assembly below hub
    add_cylinder("MainMast", (0.0, 0.0, -0.44), 0.145, 0.135, 0.88, mats["hub_grey"], rotor_grp, axis="Z", segments=hub_segs)
    add_cylinder("Swashplate", (0.0, 0.0, -0.34), 0.36, 0.34, 0.09, mats["steel"], rotor_grp, axis="Z", segments=hub_segs)
    # Central 5-arm Mil spider hub + authentic low-profile Mil saucer dome cap
    add_cylinder("MainHubBase", (0.0, 0.0, -0.04), 0.42, 0.38, 0.24, mats["hub_grey"], rotor_grp, axis="Z", segments=hub_segs)
    add_cylinder("MainHubCap", (0.0, 0.0, 0.13), 0.34, 0.22, 0.10, mats["olive"], rotor_grp, axis="Z", segments=hub_segs)

    # 5 main rotor blades spaced 72 deg apart (authentic 5-blade Mi-8 star!)
    span_stations = (
        (0.62, 1.60, 4.20, 7.60, 9.75, 10.22, MAIN_ROTOR_RADIUS)
        if lod == 0
        else ((0.62, 4.80, 9.75, 10.22, MAIN_ROTOR_RADIUS) if lod == 1 else (0.62, 9.75, MAIN_ROTOR_RADIUS))
    )
    grip_segs = 8 if lod == 0 else 6
    for b_idx in range(5):
        ang_deg = 14.0 + b_idx * 72.0
        ang = math.radians(ang_deg)
        ca, sa = math.cos(ang), math.sin(ang)

        # Articulated blade root grip, flapping hinge, hydraulic damper & pitch link
        p_hub = (ca * 0.36, sa * 0.36, 0.0)
        p_grip = (ca * 0.96, sa * 0.96, -0.01)
        add_strut(f"BladeGrip_{b_idx}", p_hub, p_grip, 0.075, mats["hub_grey"], rotor_grp, segments=grip_segs)
        if lod == 0:
            # Pitch link rod connecting swashplate up to blade pitch horn
            ang_horn = ang + 0.18
            add_strut(
                f"PitchLink_{b_idx}",
                (math.cos(ang_horn) * 0.32, math.sin(ang_horn) * 0.32, -0.32),
                (math.cos(ang_horn) * 0.56, math.sin(ang_horn) * 0.56, -0.02),
                0.016,
                mats["steel"],
                rotor_grp,
                segments=6,
            )
            # Inter-blade hydraulic damper cylinder
            ang_damper = ang + 0.34
            add_strut(
                f"DragDamper_{b_idx}",
                (math.cos(ang_damper) * 0.48, math.sin(ang_damper) * 0.48, -0.04),
                (ca * 0.88, sa * 0.88, -0.02),
                0.032,
                mats["steel"],
                rotor_grp,
                segments=6,
            )

        # Airfoil blade loft along radial axis with gentle static droop & 7 deg aerodynamic pitch
        bm = bmesh.new()
        pitch = math.radians(7.0)
        cp, sp = math.cos(pitch), math.sin(pitch)
        rings = []
        for r in span_stations:
            t = (r - 0.62) / (MAIN_ROTOR_RADIUS - 0.62)
            # Realistic heavy blade static droop (~-0.26 m at tip)
            droop = -0.26 * (t ** 1.85)
            chord = MAIN_BLADE_CHORD * (0.72 if r < 1.1 else 1.0)
            thick = MAIN_BLADE_THICK * (1.15 - 0.25 * t)
            # 6-point streamlined NACA airfoil profile in (chord_dir, z_dir)
            prof = [
                (0.45 * chord, 0.0),
                (0.18 * chord, 0.55 * thick),
                (-0.22 * chord, 0.42 * thick),
                (-0.55 * chord, 0.0),
                (-0.22 * chord, -0.35 * thick),
                (0.18 * chord, -0.45 * thick),
            ]
            ring = []
            for cx_p, cz_p in prof:
                # Apply collective pitch twist
                rc = cx_p * cp - cz_p * sp
                rz = cx_p * sp + cz_p * cp + droop
                # Local blade coords -> rotor coords: radial along (ca, sa), chord perpendicular (-sa, ca)
                vx = ca * r - sa * rc
                vy = sa * r + ca * rc
                ring.append(bm.verts.new((vx, vy, rz)))
            rings.append(ring)

        n_p = len(rings[0])
        for i in range(len(rings) - 1):
            r0, r1 = rings[i], rings[i + 1]
            # Unified matte tactical dark charcoal blades + narrow titanium leading-edge erosion strip (no white glint!)
            for j in range(n_p):
                jn = (j + 1) % n_p
                f = bm.faces.new((r0[j], r1[j], r1[jn], r0[jn]))
                f.material_index = 1 if j == 0 else 0
        bm.faces.new(list(reversed(rings[0]))).material_index = 0
        bm.faces.new(rings[-1]).material_index = 0
        make_mesh_obj(
            f"MainBlade_{b_idx}",
            bm,
            [mats["rotor"], mats["aluminum"]],
            rotor_grp,
            smooth=True,
            split_angle=44.0,
        )

    return rotor_grp


def build_main_rotor_blur(root: bpy.types.Object, mats: dict[str, bpy.types.Material], lod: int) -> bpy.types.Object:
    """Translucent radial motion-blur disc for airborne 5-blade main rotor (21.29 m diameter)."""
    blur_grp = bpy.data.objects.new("MainRotorBlur", None)
    blur_grp.location = MAIN_HUB
    blur_grp.rotation_euler = Euler((math.radians(-MAIN_MAST_TILT_DEG), 0.0, 0.0), "XYZ")
    link_object(blur_grp, root)

    segs = 32 if lod == 0 else (24 if lod == 1 else 18)
    r_in = 0.52
    r_out = MAIN_ROTOR_RADIUS
    bm = bmesh.new()
    uv_layer = bm.loops.layers.uv.verify()
    v_in = []
    v_out = []
    for i in range(segs):
        a = (2.0 * math.pi * i) / segs
        ca, sa = math.cos(a), math.sin(a)
        v_in.append(bm.verts.new((ca * r_in, sa * r_in, 0.02)))
        v_out.append(bm.verts.new((ca * r_out, sa * r_out, 0.14)))  # Slight upward flight coning!
    for i in range(segs):
        ni = (i + 1) % segs
        f = bm.faces.new((v_in[i], v_out[i], v_out[ni], v_in[ni]))
        for loop in f.loops:
            co = loop.vert.co
            loop[uv_layer].uv = (co.x / (2.0 * r_out) + 0.5, co.y / (2.0 * r_out) + 0.5)
    make_mesh_obj("MainRotorBlurDisc", bm, mats["main_blur"], blur_grp, smooth=True, split_angle=None, auto_uv=False, recalc_normals=False)
    # Keep central hub + drive mast shaft solidly connected down into the gearbox collar during flight!
    hub_b_segs = 12 if lod < 2 else 8
    add_cylinder("MainBlurMast", (0.0, 0.0, -0.44), 0.145, 0.135, 0.88, mats["hub_grey"], blur_grp, axis="Z", segments=hub_b_segs)
    add_cylinder("MainBlurHub", (0.0, 0.0, 0.04), 0.40, 0.20, 0.26, mats["hub_grey"], blur_grp, axis="Z", segments=hub_b_segs)
    add_cylinder("MainBlurCap", (0.0, 0.0, 0.16), 0.30, 0.13, 0.14, mats["olive"], blur_grp, axis="Z", segments=hub_b_segs)
    return blur_grp


def build_tail_rotor(root: bpy.types.Object, mats: dict[str, bpy.types.Material], lod: int) -> bpy.types.Object:
    """Authentic Mi-8MT PORT-SIDE (-X) 3-blade tail rotor (3.91 m diameter, rotates around local X)."""
    tail_grp = bpy.data.objects.new("TailRotor", None)
    tail_grp.location = TAIL_HUB
    link_object(tail_grp, root)

    hub_segs = 12 if lod < 2 else 8
    # Tail rotor hub & outboard pitch-control spider on port side (-X)
    add_cylinder("TailHubShaft", (0.08, 0.0, 0.0), 0.10, 0.10, 0.28, mats["hub_grey"], tail_grp, axis="X", segments=hub_segs)
    add_cylinder("TailHubBoss", (-0.06, 0.0, 0.0), 0.16, 0.12, 0.16, mats["hub_grey"], tail_grp, axis="X", segments=hub_segs)
    add_cylinder("TailPitchSpider", (-0.18, 0.0, 0.0), 0.055, 0.035, 0.14, mats["aluminum"], tail_grp, axis="X", segments=8)

    # 3 tail blades spaced 120 deg in the Y-Z plane
    span_stations = (0.20, 1.48, 1.66, 1.82, TAIL_ROTOR_RADIUS) if lod < 2 else (0.20, 1.66, TAIL_ROTOR_RADIUS)
    for b_idx in range(3):
        ang = math.radians(25.0 + b_idx * 120.0)
        ca, sa = math.cos(ang), math.sin(ang)  # Radial vector in (Y, Z)

        bm = bmesh.new()
        rings = []
        for r in span_stations:
            chord = TAIL_BLADE_CHORD
            thick = TAIL_BLADE_THICK
            prof = [
                (0.45 * chord, 0.0),
                (0.05 * chord, 0.55 * thick),
                (-0.55 * chord, 0.0),
                (0.05 * chord, -0.50 * thick),
            ]
            ring = []
            for cy_p, cx_p in prof:
                # Radial along (0, ca, sa), chord along (0, -sa, ca), thickness along X
                vy = ca * r - sa * cy_p
                vz = sa * r + ca * cy_p
                vx = -0.05 + cx_p
                ring.append(bm.verts.new((vx, vy, vz)))
            rings.append(ring)

        n_p = len(rings[0])
        for i in range(len(rings) - 1):
            r0, r1 = rings[i], rings[i + 1]
            for j in range(n_p):
                jn = (j + 1) % n_p
                f = bm.faces.new((r0[j], r1[j], r1[jn], r0[jn]))
                f.material_index = 0
        bm.faces.new(list(reversed(rings[0]))).material_index = 0
        bm.faces.new(rings[-1]).material_index = 0
        make_mesh_obj(
            f"TailBlade_{b_idx}",
            bm,
            mats["rotor"],
            tail_grp,
            smooth=True,
            split_angle=44.0,
        )

    return tail_grp


def build_tail_rotor_blur(root: bpy.types.Object, mats: dict[str, bpy.types.Material], lod: int) -> bpy.types.Object:
    """Translucent 3-blade motion-blur disc for port-side tail rotor (3.91 m diameter, lies in Y-Z plane)."""
    blur_grp = bpy.data.objects.new("TailRotorBlur", None)
    blur_grp.location = TAIL_HUB
    link_object(blur_grp, root)

    segs = 24 if lod == 0 else (18 if lod == 1 else 14)
    r_in = 0.16
    r_out = TAIL_ROTOR_RADIUS
    bm = bmesh.new()
    uv_layer = bm.loops.layers.uv.verify()
    v_in = []
    v_out = []
    for i in range(segs):
        a = (2.0 * math.pi * i) / segs
        ca, sa = math.cos(a), math.sin(a)
        v_in.append(bm.verts.new((-0.05, ca * r_in, sa * r_in)))
        v_out.append(bm.verts.new((-0.05, ca * r_out, sa * r_out)))
    for i in range(segs):
        ni = (i + 1) % segs
        f = bm.faces.new((v_in[i], v_out[i], v_out[ni], v_in[ni]))
        for loop in f.loops:
            co = loop.vert.co
            loop[uv_layer].uv = (co.y / (2.0 * r_out) + 0.5, co.z / (2.0 * r_out) + 0.5)
    make_mesh_obj("TailRotorBlurDisc", bm, mats["tail_blur"], blur_grp, smooth=True, split_angle=None, auto_uv=False, recalc_normals=False)
    add_cylinder("TailBlurHub", (-0.04, 0.0, 0.0), 0.15, 0.10, 0.18, mats["hub_grey"], blur_grp, axis="X", segments=10)
    return blur_grp


# ---------------------------------------------------------------------------
# Baked Vertex Shading (AO + TV3-117MT Exhaust Soot + Oil Streaks + Belly Grime)
# ---------------------------------------------------------------------------


def bake_deadground_vertex_colors(obj: bpy.types.Object, is_rotor: bool = False):
    mesh = obj.data
    color_attr = mesh.color_attributes.get("Col") or mesh.color_attributes.new(name="Col", type="BYTE_COLOR", domain="CORNER")
    mesh.color_attributes.active_color = color_attr

    world_m = obj.matrix_world
    norm_m = world_m.to_3x3()
    verts = mesh.vertices
    v_cols = np.ones((len(verts), 4), dtype=np.float32)

    for i, v in enumerate(verts):
        wp = world_m @ v.co
        wn = (norm_m @ v.normal).normalized()

        if is_rotor:
            r_local = math.sqrt(v.co.x * v.co.x + v.co.y * v.co.y + v.co.z * v.co.z)
            r_ref = MAIN_ROTOR_RADIUS if r_local > 2.2 else TAIL_ROTOR_RADIUS
            shade = min(1.06, max(0.78, 0.82 + 0.22 * min(1.0, r_local / r_ref) + 0.06 * max(0.0, wn.z)))
            v_cols[i] = (shade, shade, shade, 1.0)
            continue

        # Recessed cargo bay interior AO so opening the clamshell doors reveals rich depth
        in_bay = (-2.20 < wp.y < 0.52) and (abs(wp.x) < BAY_HALF_W + 0.01) and (BAY_FLOOR_Z - 0.05 < wp.z < BAY_CEIL_Z + 0.03)
        if in_bay:
            depth_t = max(0.0, min(1.0, (0.52 - wp.y) / 2.75))
            bay_ao = 0.50 + 0.36 * depth_t + 0.10 * max(0.0, wn.z)
            v_cols[i] = (bay_ao, bay_ao, bay_ao, 1.0)
            continue

        # Hemisphere ambient occlusion
        ao = 0.80 + 0.22 * (0.5 * wn.z + 0.5)

        # Crease AO under external cylindrical fuel tanks
        if -1.10 < wp.y < 3.40:
            tank_crease = math.exp(-((wp.z - 1.56) ** 2) / (0.18 ** 2)) * math.exp(-((abs(wp.x) - 1.25) ** 2) / (0.18 ** 2))
            ao *= 1.0 - 0.22 * tank_crease
            under_tank = math.exp(-((wp.z - 0.92) ** 2) / (0.20 ** 2)) * math.exp(-((abs(wp.x) - 1.38) ** 2) / (0.28 ** 2))
            ao *= 1.0 - 0.20 * under_tank

        # Crease AO along engine cowling / cabin roof junction
        if -2.50 < wp.y < 3.70:
            dog_seam = math.exp(-((wp.z - 3.04) ** 2) / (0.16 ** 2)) * math.exp(-((abs(wp.x) - 0.78) ** 2) / (0.18 ** 2))
            ao *= 1.0 - 0.22 * dog_seam

        # Transmission oil darkening around main gearbox & mast collar
        oil_mast = math.exp(-((wp.y - MAIN_HUB.y) ** 2) / (0.75 ** 2)) * math.exp(-((wp.z - 3.60) ** 2) / (0.65 ** 2)) * 0.14
        ao *= 1.0 - oil_mast

        # Authentic iconic Mi-8MT TV3-117MT exhaust soot plumes streaming aft along rear fuselage & forward tail boom!
        soot = 0.0
        if -5.80 < wp.y < 0.35:
            dy = 0.15 - wp.y
            if dy > -0.20:
                # Soot trails slightly downward and inward from the exhaust nozzle toward the boom flanks
                z_plume = 3.40 - 0.12 * max(0.0, dy)
                x_plume = max(0.38, 0.88 - 0.08 * max(0.0, dy))
                plume = (
                    math.exp(-((wp.z - z_plume) ** 2) / (0.58 ** 2))
                    * math.exp(-((abs(wp.x) - x_plume) ** 2) / (0.52 ** 2))
                    * math.exp(-(max(0.0, dy) ** 2) / (2.60 ** 2))
                )
                soot = 0.50 * plume

        # Sun-bleached upper surfaces & subtle field dust on lower belly/gear
        up_bleach = 1.0 + 0.06 * max(0.0, wn.z) * min(1.0, max(0.0, (wp.z - 2.0) / 2.2))
        belly_grime = max(0.0, min(1.0, (1.20 - wp.z) / 0.90)) * 0.10
        micro = 1.0 + 0.018 * math.sin(wp.x * 5.3 + wp.y * 3.7 + wp.z * 7.1)

        shade = max(0.28, min(1.10, ao * up_bleach * micro * (1.0 - soot)))
        r = max(0.22, min(1.10, shade * (1.0 + belly_grime * 0.38 - soot * 0.08)))
        g = max(0.22, min(1.10, shade * (1.0 + belly_grime * 0.32 - soot * 0.08)))
        b = max(0.22, min(1.10, shade * (1.0 + belly_grime * 0.12 - soot * 0.04)))
        v_cols[i] = (r, g, b, 1.0)

    loop_vids = np.empty(len(mesh.loops), dtype=np.int32)
    mesh.loops.foreach_get("vertex_index", loop_vids)
    color_attr.data.foreach_set("color", v_cols[loop_vids].ravel())


# ---------------------------------------------------------------------------
# Articulated Mesh Merge, 3-LOD Export & Studio Showcase Renderer
# ---------------------------------------------------------------------------


def merge_children_into_articulated_mesh(group_empty: bpy.types.Object) -> bpy.types.Object:
    bpy.context.view_layer.update()
    children = [obj for obj in list(group_empty.children) if obj.type == "MESH"]
    if not children:
        return group_empty

    depsgraph = bpy.context.evaluated_depsgraph_get()
    inv_group = group_empty.matrix_world.inverted()

    combined_bm = bmesh.new()
    uv_dst = combined_bm.loops.layers.uv.verify()
    mat_list: list[bpy.types.Material] = []
    mat_index_map: dict[str, int] = {}

    for child in children:
        eval_obj = child.evaluated_get(depsgraph)
        eval_mesh = eval_obj.to_mesh()
        local_xform = inv_group @ child.matrix_world

        slot_remap = []
        for mat in child.data.materials:
            if mat is None:
                slot_remap.append(0)
                continue
            orig_mat = bpy.data.materials[mat.name]
            if orig_mat.name not in mat_index_map:
                mat_index_map[orig_mat.name] = len(mat_list)
                mat_list.append(orig_mat)
            slot_remap.append(mat_index_map[orig_mat.name])

        vert_map = [combined_bm.verts.new(local_xform @ v.co) for v in eval_mesh.vertices]
        uv_src = eval_mesh.uv_layers.active.data if eval_mesh.uv_layers.active else None

        for poly in eval_mesh.polygons:
            verts = [vert_map[vi] for vi in poly.vertices]
            try:
                f = combined_bm.faces.new(verts)
                f.smooth = poly.use_smooth
                f.material_index = slot_remap[poly.material_index] if slot_remap else 0
                if uv_src is not None:
                    for loop, src_li in zip(f.loops, poly.loop_indices):
                        loop[uv_dst].uv = uv_src[src_li].uv
            except ValueError:
                pass
        eval_obj.to_mesh_clear()

    name, parent = group_empty.name, group_empty.parent
    loc, rot = group_empty.location.copy(), group_empty.rotation_euler.copy()

    for child in children:
        mesh_data = child.data
        bpy.data.objects.remove(child, do_unlink=True)
        if mesh_data.users == 0:
            bpy.data.meshes.remove(mesh_data)
    bpy.data.objects.remove(group_empty, do_unlink=True)

    new_mesh = bpy.data.meshes.new(name)
    combined_bm.to_mesh(new_mesh)
    combined_bm.free()
    for mat in mat_list:
        new_mesh.materials.append(mat)

    new_obj = bpy.data.objects.new(name, new_mesh)
    new_obj.location = loc
    new_obj.rotation_euler = rot
    link_object(new_obj, parent)
    return new_obj


def build_mi8mt(lod: int = 0) -> dict[str, bpy.types.Object]:
    clear_scene()
    mats = create_materials()

    root = bpy.data.objects.new("MI8MT", None)
    link_object(root)

    fuselage = bpy.data.objects.new("Fuselage", None)
    link_object(fuselage, root)

    build_fuselage_and_cargo_bay(fuselage, mats, lod)
    build_engine_cowling_and_pzu(fuselage, mats, lod)
    build_external_fuel_tanks(fuselage, mats, lod)
    build_cockpit_and_windows(fuselage, mats, lod)
    build_tail_boom_and_fin(fuselage, mats, lod)
    build_landing_gear(fuselage, mats, lod)
    build_details_and_markings(fuselage, mats, lod)

    main_rotor = build_main_rotor(root, mats, lod)
    main_blur = build_main_rotor_blur(root, mats, lod)
    tail_rotor = build_tail_rotor(root, mats, lod)
    tail_blur = build_tail_rotor_blur(root, mats, lod)
    door_left = build_clamshell_door("Left", -1.0, root, mats, lod)
    door_right = build_clamshell_door("Right", 1.0, root, mats, lod)

    fuse_obj = merge_children_into_articulated_mesh(fuselage)
    mr_obj = merge_children_into_articulated_mesh(main_rotor)
    mrb_obj = merge_children_into_articulated_mesh(main_blur)
    tr_obj = merge_children_into_articulated_mesh(tail_rotor)
    trb_obj = merge_children_into_articulated_mesh(tail_blur)
    dl_obj = merge_children_into_articulated_mesh(door_left)
    dr_obj = merge_children_into_articulated_mesh(door_right)

    bpy.context.view_layer.update()
    bake_deadground_vertex_colors(fuse_obj, is_rotor=False)
    bake_deadground_vertex_colors(mr_obj, is_rotor=True)
    bake_deadground_vertex_colors(mrb_obj, is_rotor=True)
    bake_deadground_vertex_colors(tr_obj, is_rotor=True)
    bake_deadground_vertex_colors(trb_obj, is_rotor=True)
    bake_deadground_vertex_colors(dl_obj, is_rotor=False)
    bake_deadground_vertex_colors(dr_obj, is_rotor=False)
    bpy.context.view_layer.update()

    return {
        "root": root,
        "Fuselage": fuse_obj,
        "MainRotor": mr_obj,
        "MainRotorBlur": mrb_obj,
        "TailRotor": tr_obj,
        "TailRotorBlur": trb_obj,
        "RearDoorLeft": dl_obj,
        "RearDoorRight": dr_obj,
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


def export_all_lods(out_dir: Path) -> tuple[dict, dict[str, bpy.types.Object]]:
    out_dir.mkdir(parents=True, exist_ok=True)
    lod_entries = []
    roles = ("close", "rts", "distant")
    parts_lod0 = {}

    for lod in (2, 1, 0):
        parts = build_mi8mt(lod)
        if lod == 0:
            parts_lod0 = parts
        fname = "mi8mt.glb" if lod == 0 else f"mi8mt_lod{lod}.glb"
        glb_path = out_dir / fname
        bpy.ops.export_scene.gltf(
            filepath=str(glb_path),
            export_format="GLB",
            export_yup=True,
            export_apply=True,
            export_materials="EXPORT",
            export_image_format="AUTO",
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

    lod_entries.sort(key=lambda e: e["lod"])
    manifest = {
        "asset": "Mil Mi-8MT (Hip-H) Soviet Army combat-transport helicopter (Dead Ground production study)",
        "configuration": "Official Mil Mi-8MT / Mi-17 clean transport proportions with glazed nose chin & PKT pintle gun, twin TV3-117MT cowling with PZU dust separators and louvered cooling grilles, asymmetric external fuel tanks, ASO-2V flare pods, hollow rear cargo bay & split clamshell doors, low-vis dark 5-blade main rotor, port-side 3-blade tail rotor, subtle translucent RTS blur discs, unified weathered Soviet olive camo, baked vertex AO/soot, and VVS Red Star + Bort 42 decals",
        "units": "meters",
        "up": "+Y",
        "forward": "-Z",
        "authoring_tool": f"Blender {bpy.app.version_string}",
        "vertex_colors": "rgb: baked ambient occlusion x TV3-117MT exhaust soot plumes x gearbox oil x belly grime",
        "articulated_nodes": [
            "Fuselage",
            "MainRotor",
            "MainRotorBlur",
            "TailRotor",
            "TailRotorBlur",
            "RearDoorLeft",
            "RearDoorRight",
        ],
        "animation_hints": {
            "MainRotor": "spin around local +Y (clockwise from above on Mil helicopters); fade out during fast cruise",
            "MainRotorBlur": "show and spin around local +Y during flight",
            "TailRotor": "spin around local +X (mounted on port / -X side of tail fin); fade out during fast cruise",
            "TailRotorBlur": "show and spin around local +X during flight",
            "RearDoorLeft": "rotate around local +Y from 0 deg (closed) to -105 deg (open outward)",
            "RearDoorRight": "rotate around local +Y from 0 deg (closed) to +105 deg (open outward)",
        },
        "reference_anchors": {
            "fuselage_length_meters": FUSELAGE_LENGTH,
            "cabin_width_meters": CABIN_WIDTH,
            "belly_clearance_meters": BELLY_Z,
            "height_to_main_rotor_hub_meters": round(MAIN_HUB.z, 3),
            "main_rotor_diameter_meters": round(MAIN_ROTOR_RADIUS * 2.0, 3),
            "main_rotor_blades": 5,
            "main_mast_tilt_deg": MAIN_MAST_TILT_DEG,
            "tail_rotor_diameter_meters": round(TAIL_ROTOR_RADIUS * 2.0, 3),
            "tail_rotor_blades": 3,
            "tail_rotor_side": "port (-X)",
            "wheelbase_meters": round(NOSE_GEAR_Y - MAIN_GEAR_Y, 3),
            "main_gear_track_meters": round(MAIN_GEAR_X * 2.0, 3),
        },
        "lods": lod_entries,
    }
    (out_dir / "manifest.json").write_text(json.dumps(manifest, indent=2) + "\n", encoding="utf-8")
    return manifest, parts_lod0


def setup_studio_and_render(render_dir: Path, parts: dict[str, bpy.types.Object], compare_lineup: bool = True):
    """Render landed hero/side/front/port-tail, open clamshell cargo bay, airborne blur flight, and CH-47/BTR-70 lineup."""
    render_dir.mkdir(parents=True, exist_ok=True)
    scene = bpy.context.scene
    scene.render.engine = "BLENDER_EEVEE"
    scene.render.resolution_x = 1280
    scene.render.resolution_y = 720
    scene.render.image_settings.file_format = "PNG"
    scene.view_settings.view_transform = "AgX"

    world = bpy.data.worlds.new("StudioWorld")
    scene.world = world
    if not world.node_tree:
        world.use_nodes = True
    bg = world.node_tree.nodes.get("Background")
    if bg:
        bg.inputs["Color"].default_value = (0.64, 0.69, 0.75, 1.0)
        bg.inputs["Strength"].default_value = 0.90

    bm = bmesh.new()
    bmesh.ops.create_grid(bm, x_segments=1, y_segments=1, size=60.0)
    ground_mat = make_solid_material("StudioGround", "9ea3a6", metallic=0.0, roughness=0.95, use_vcol=False)
    make_mesh_obj("StudioGround", bm, ground_mat, None, smooth=False, split_angle=None)

    def add_sun(name: str, rot_deg, energy: float, color=(1.0, 0.97, 0.92)):
        ldata = bpy.data.lights.new(name=name, type="SUN")
        ldata.energy = energy
        ldata.color = color
        lobj = bpy.data.objects.new(name=name, object_data=ldata)
        lobj.rotation_euler = Euler(tuple(math.radians(a) for a in rot_deg), "XYZ")
        link_object(lobj)

    add_sun("KeySun", (48.0, 14.0, -38.0), 3.6, (1.0, 0.96, 0.90))
    add_sun("FillSun", (40.0, -12.0, 140.0), 1.35, (0.80, 0.88, 1.0))
    add_sun("RimSun", (28.0, 0.0, 62.0), 0.95, (0.95, 0.97, 1.0))

    cam_data = bpy.data.cameras.new("StudioCam")
    cam_obj = bpy.data.objects.new("StudioCam", cam_data)
    link_object(cam_obj)
    scene.camera = cam_obj

    def look_at(pos, target, ortho_scale=None, lens=46.0):
        cam_obj.location = Vector(pos)
        direction = Vector(target) - Vector(pos)
        cam_obj.rotation_euler = direction.to_track_quat("-Z", "Y").to_euler()
        if ortho_scale is not None:
            cam_data.type = "ORTHO"
            cam_data.ortho_scale = ortho_scale
        else:
            cam_data.type = "PERSP"
            cam_data.lens = lens

    def set_flight_mode(blur_on: bool, doors_open_deg: float = 0.0, hover_z: float = 0.0):
        parts["MainRotorBlur"].hide_render = not blur_on
        parts["TailRotorBlur"].hide_render = not blur_on
        parts["MainRotor"].hide_render = blur_on
        parts["TailRotor"].hide_render = blur_on
        parts["RearDoorLeft"].rotation_euler = Euler((0.0, 0.0, math.radians(-doors_open_deg)), "XYZ")
        parts["RearDoorRight"].rotation_euler = Euler((0.0, 0.0, math.radians(doors_open_deg)), "XYZ")
        parts["root"].location = Vector((0.0, 0.0, hover_z))
        parts["root"].rotation_euler = Euler((math.radians(-5.0 if hover_z > 0 else 0.0), 0.0, 0.0), "XYZ")
        bpy.context.view_layer.update()

    # 1. Landed views: port-front hero (shows sliding door, PZU, PKT, port tail rotor!), ortho side, ortho front
    set_flight_mode(blur_on=False, doors_open_deg=0.0, hover_z=0.0)
    for fname, pos, target, ortho, lens in (
        ("mi8mt_hero_port.png", (-15.5, 13.5, 6.2), (-0.5, -1.8, 2.3), None, 44.0),
        ("mi8mt_hero_stbd.png", (15.5, 13.5, 6.2), (0.0, -1.8, 2.3), None, 44.0),
        ("mi8mt_side.png", (-30.0, -2.5, 2.8), (0.0, -2.5, 2.8), 26.0, 50.0),
        ("mi8mt_front.png", (0.0, 26.0, 2.5), (0.0, 0.0, 2.5), 24.0, 50.0),
    ):
        look_at(pos, target, ortho, lens)
        scene.render.filepath = str(render_dir / fname)
        bpy.ops.render.render(write_still=True)

    # 2. Rear 3/4 showcase with split clamshell doors OPEN exposing hollow cargo bay & troop benches!
    set_flight_mode(blur_on=False, doors_open_deg=CLAMSHELL_OPEN_DEG, hover_z=0.0)
    look_at((-9.5, -13.5, 4.0), (0.0, -2.2, 2.0), None, 46.0)
    scene.render.filepath = str(render_dir / "mi8mt_rear_open.png")
    bpy.ops.render.render(write_still=True)

    # 3. Airborne RTS flight showcase (5-blade + 3-blade blur discs active, pitched forward in cruise!)
    set_flight_mode(blur_on=True, doors_open_deg=0.0, hover_z=4.0)
    look_at((-18.5, -15.5, 23.0), (0.0, -1.5, 4.2), None, 44.0)
    scene.render.filepath = str(render_dir / "mi8mt_flight_rts.png")
    bpy.ops.render.render(write_still=True)

    # 4. 1:1 Scale & Style Lineup alongside Dead Ground's CH-47D, BTR-70 & Strela-10!
    set_flight_mode(blur_on=False, doors_open_deg=0.0, hover_z=0.0)
    if compare_lineup:
        imported_any = False
        for path, offset in (
            (DEFAULT_CH47_GLB, Vector((14.5, -1.0, 0.0))),
            (DEFAULT_BTR70_GLB, Vector((-8.0, 2.0, 0.0))),
            (DEFAULT_STRELA10_GLB, Vector((-13.5, 1.5, 0.0))),
        ):
            if not path.exists():
                continue
            before = set(bpy.data.objects)
            bpy.ops.import_scene.gltf(filepath=str(path))
            added = [o for o in bpy.data.objects if o not in before]
            for o in added:
                if o.parent is None:
                    o.location += offset
                if "Blur" in o.name:
                    o.hide_render = True
            imported_any = True

        if imported_any:
            bpy.context.view_layer.update()
            look_at((-14.0, 24.0, 12.5), (2.0, -1.5, 2.2), None, 38.0)
            scene.render.filepath = str(render_dir / "mi8mt_lineup.png")
            bpy.ops.render.render(write_still=True)


def parse_args():
    argv = sys.argv[sys.argv.index("--") + 1 :] if "--" in sys.argv else []
    parser = argparse.ArgumentParser(description="Generate Dead Ground Mil Mi-8MT GLB (3 LODs)")
    parser.add_argument("--out-dir", type=Path, default=DEFAULT_OUT_DIR)
    parser.add_argument("--render-dir", type=Path, default=None)
    parser.add_argument("--compare-lineup", action="store_true")
    return parser.parse_args(argv)


def main():
    args = parse_args()
    manifest, parts_lod0 = export_all_lods(args.out_dir)
    print(json.dumps(manifest, indent=2))
    if args.render_dir is not None:
        setup_studio_and_render(args.render_dir, parts_lod0, compare_lineup=args.compare_lineup)


if __name__ == "__main__":
    main()
