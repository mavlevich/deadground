"""Procedural US Army M577 Command Post Carrier (Cold War 1979-1982, 3 authored LODs).

Three explicit LODs with animated 5-road-wheel M113 tracked running gear, signature raised
command superstructure (+0.66 m tall roof behind the driver and engine deck), external
4.2 kW auxiliary power unit (APU) generator in steel cage on the front-right roof step,
front-left driver cupola with 4 M17 periscopes, stowed amphibious front trim vane, spare
track links, headlights with brush guards, circular command roof observation hatch, NBC
ventilation box, signature rolled olive-khaki canvas command tent extension strapped across
the rear roof edge, aluminum tent pole bundle, external jerrycans and radio stowage boxes,
multiple Cold War VHF/HF whip antennas, hydraulic rear ramp (RearRamp) with recessed door,
4-color MERDC camouflage via vehicle_import.gd, and crisp MarkingAtlas PNG stencil decals.

Sources (URLs in SOURCES and in the manifest):
- M577 / M577A1 Command Post Carrier: hull length 4,863 mm, width 2,686 mm, raised command
  roof height ~2,500-2,680 mm, ground clearance 410 mm, track gauge 2,160 mm, track width
  380 mm, 5 dual rubber-rimmed road wheels per side, unarmed mobile tactical operations
  center with external roof-mounted generator and rear tent extension.

Coordinates: meters, +Y up, -Z forward, +X right, ground plane at Y = 0. Every node has unit
scale and no rotation in the rest pose. Rig nodes match Dead Ground vehicles: Hull, LeftTrack,
RightTrack, and RearRamp.
"""

import argparse
import json
import math
from pathlib import Path
import sys

import numpy as np

_THIS_DIR = Path(__file__).resolve().parent
if str(_THIS_DIR) not in sys.path:
    sys.path.insert(0, str(_THIS_DIR))

from vehicle_kit import (  # noqa: E402
    GltfModel,
    MarkingAtlas,
    add_decal,
    bake_vertex_shading,
    decal_material,
    emit_motion_parts,
    hex_section,
    loft_sections,
    obox,
    rod,
    tag_wheel,
    track_belt,
    track_links,
    track_path,
    track_wrap_period,
)

DEFAULT_OUTPUT_DIR = _THIS_DIR.parents[1] / "src/Game.Godot/Assets/Vehicles/M577"

SOURCES = [
    "https://en.wikipedia.org/wiki/M577_command_post_carrier",
    "https://www.afvdatabase.com/usa/m577a1.html",
    "https://man.fas.org/dod-101/sys/land/m577.htm",
]

# ----------------------------------------------------------------------------
# Reference layout in meters (+Y up, -Z forward, +X right, ground at Y = 0)
# ----------------------------------------------------------------------------

REFERENCE_LENGTH = 4.86
REFERENCE_WIDTH = 2.68
LOWER_ROOF_HEIGHT = 1.83
UPPER_ROOF_HEIGHT = 2.49
REFERENCE_CLEARANCE = 0.41

HULL_FRONT_Z = -REFERENCE_LENGTH / 2.0      # -2.43 m
HULL_REAR_Z = REFERENCE_LENGTH / 2.0        # +2.43 m
HALF_HULL_WIDTH = REFERENCE_WIDTH / 2.0     # 1.34 m
FENDER_Y = 1.15

# M113/M577 running gear: 5 dual road wheels per side, front sprocket, rear idler
TRACK_GAUGE = 2.16
TRACK_WIDTH = 0.38
TRACK_X_CENTER = TRACK_GAUGE / 2.0          # 1.080 m
TRACK_X_INNER = TRACK_X_CENTER - TRACK_WIDTH / 2.0   # 0.890 m
TRACK_X_OUTER = TRACK_X_CENTER + TRACK_WIDTH / 2.0   # 1.270 m
TRACK_THICKNESS = 0.055
TRACK_PAD_HEIGHT = 0.022

ROAD_WHEEL_Z = [-1.40, -0.73, -0.06, 0.61, 1.28]
ROAD_WHEEL_R = 0.305
ROAD_WHEEL_Y = ROAD_WHEEL_R + TRACK_THICKNESS + TRACK_PAD_HEIGHT  # 0.382 m -> flush on Y = 0.0
SPROCKET = (-2.06, 0.72, 0.255)
IDLER = (1.96, 0.66, 0.235)

LOD_BUDGETS = (16500, 4800, 1400)


def materials(m):
    return {
        "paint": m.material("M577_Paint", "50543d", metal=0.08, rough=0.82),
        "paint_dark": m.material("M577_PaintDark", "434733", metal=0.06, rough=0.85),
        "canvas": m.material("M577_Canvas", "635e45", metal=0.02, rough=0.95),
        "rubber": m.material("M577_Rubber", "292a26", metal=0.02, rough=0.94),
        "track": m.material("M577_TrackSteel", "42423b", metal=0.38, rough=0.78),
        "steel": m.material("M577_DarkSteel", "383b34", metal=0.46, rough=0.54),
        "aluminum": m.material("M577_AlumDarkSteel", "6f736a", metal=0.62, rough=0.46),
        "wood": m.material("M577_Wood", "6e553b", metal=0.02, rough=0.90),
        "glass": m.material("M577_Optics", "1f323a", metal=0.18, rough=0.16),
        "cavity": m.material("M577_Cavity", "141512", metal=0.04, rough=0.98),
        "soot": m.material("M577_Soot", "21201b", metal=0.02, rough=0.98),
        "tail_red": m.material("M577_TailRed", "8e261f", metal=0.08, rough=0.32),
        "lamp": m.material("M577_Lamp", "d2ceb8", metal=0.16, rough=0.22),
        "amber": m.material("M577_Amber", "cc8922", metal=0.10, rough=0.32),
    }


def _hull_tub_section(wb, yb, wt, yt):
    return [(wb, yb), (wt, yt), (-wt, yt), (-wb, yb)]


# ----------------------------------------------------------------------------
# M577 Raised Command Hull, External APU Generator, Tent Roll, and Antennas
# ----------------------------------------------------------------------------


def build_hull(m, hull, mats, lod):
    paint = mats["paint"]
    paint_dark = mats["paint_dark"]
    canvas = mats["canvas"]
    steel = mats["steel"]
    aluminum = mats["aluminum"]
    rubber = mats["rubber"]
    glass = mats["glass"]
    cavity = mats["cavity"]
    wood = mats["wood"]

    # 1. Lower armored belly tub strictly between tracks (|X| <= 0.86 < TRACK_X_INNER=0.89)
    loft_sections(
        m,
        "LowerTub",
        [
            (HULL_FRONT_Z + 0.08, _hull_tub_section(0.84, 0.90, 0.86, FENDER_Y)),
            (-1.98, _hull_tub_section(0.84, REFERENCE_CLEARANCE, 0.86, FENDER_Y)),
            (2.12, _hull_tub_section(0.84, REFERENCE_CLEARANCE, 0.86, FENDER_Y)),
            (HULL_REAR_Z - 0.05, _hull_tub_section(0.84, 0.62, 0.86, FENDER_Y)),
        ],
        paint,
        hull,
        tint=0.78,
    )

    # 2. Main M113-base lower hull superstructure (up to LOWER_ROOF_HEIGHT = 1.83 m)
    loft_sections(
        m,
        "UpperHullBase",
        [
            (HULL_FRONT_Z, hex_section(1.29, 1.04, 1.26, 1.20, 0.015)),
            (-2.14, hex_section(HALF_HULL_WIDTH, 1.14, 1.29, 1.48, 0.03)),
            (-1.42, hex_section(HALF_HULL_WIDTH, 1.14, 1.29, LOWER_ROOF_HEIGHT, 0.04)),
            (HULL_REAR_Z, hex_section(HALF_HULL_WIDTH, 1.14, 1.29, LOWER_ROOF_HEIGHT, 0.04)),
        ],
        paint,
        hull,
        tint=0.96,
    )

    # 3. Signature M577 raised command superstructure (+0.66 m tall boxy roof behind driver/engine)
    loft_sections(
        m,
        "CommandSuperstructure",
        [
            (-0.34, hex_section(1.285, LOWER_ROOF_HEIGHT - 0.02, 1.27, LOWER_ROOF_HEIGHT + 0.04, 0.02)),
            (-0.04, hex_section(1.285, LOWER_ROOF_HEIGHT - 0.02, 1.22, UPPER_ROOF_HEIGHT, 0.045)),
            (HULL_REAR_Z, hex_section(1.285, LOWER_ROOF_HEIGHT - 0.02, 1.22, UPPER_ROOF_HEIGHT, 0.045)),
        ],
        paint,
        hull,
        tint=0.97,
    )

    # 4. Side rubber track skirts tucked under sponson rail, trim cleats, and mudflaps
    for sign in (-1, 1):
        m.add_box("TrackShroud", (0.032, 0.16, 4.56), (sign * (HALF_HULL_WIDTH - 0.026), 1.06, -0.02), rubber, hull)
        if lod < 2:
            m.add_box("SideTrimRail", (0.036, 0.042, 4.54), (sign * (HALF_HULL_WIDTH - 0.004), 1.15, -0.02), paint_dark, hull, tint=0.90)
            # Horizontal roof drip rail along top edge of raised command cabin
            m.add_box("CabinDripRail", (0.032, 0.036, 2.42), (sign * 1.235, UPPER_ROOF_HEIGHT - 0.05, 1.20), paint_dark, hull, tint=0.88)
            if lod == 0:
                for sz in (-1.85, -1.10, -0.35, 0.40, 1.15, 1.90):
                    m.add_box("ShroudClamp", (0.024, 0.15, 0.028), (sign * (HALF_HULL_WIDTH - 0.016), 1.06, sz), steel, hull)
                for lz in (-1.52, 0.20, 2.02):
                    m.add_box("HullLiftingEye", (0.036, 0.065, 0.065), (sign * (HALF_HULL_WIDTH + 0.008), 1.23, lz), steel, hull)

        for z0, z1, y1 in [(-2.30, -2.42, 0.84), (2.28, 2.42, 0.84)]:
            mid_z = (z0 + z1) / 2.0
            mid_y = (1.10 + y1) / 2.0
            seg_len = math.hypot(z1 - z0, y1 - 1.10)
            tangent = (0.0, (y1 - 1.10) / seg_len, (z1 - z0) / seg_len)
            normal = (0.0, -tangent[2], tangent[1])
            obox(m, "MudFlap", (sign * 1.09, mid_y, mid_z), ((1.0, 0.0, 0.0), normal, tangent), (0.20, 0.015, seg_len / 2.0), rubber, hull)

    # 5. Front glacis: folding amphibious trim vane, front engine access plate, spare tracks, headlights
    glacis_dz = -1.42 - (-2.14)
    glacis_dy = LOWER_ROOF_HEIGHT - 1.48
    glacis_len = math.hypot(glacis_dz, glacis_dy)
    g_along = (0.0, glacis_dy / glacis_len, glacis_dz / glacis_len)
    g_norm = (0.0, glacis_dz / glacis_len, -glacis_dy / glacis_len)

    vane_t = 0.16
    vane_z = -2.14 + glacis_dz * vane_t
    vane_y = 1.48 + glacis_dy * vane_t
    obox(
        m,
        "TrimVane",
        (0.0, vane_y + g_norm[1] * 0.028, vane_z + g_norm[2] * 0.028),
        ((1.0, 0.0, 0.0), g_norm, g_along),
        (1.04, 0.020, 0.19),
        paint_dark,
        hull,
        tint=0.90,
    )
    if lod == 0:
        for sx in (-0.86, 0.0, 0.86):
            obox(
                m,
                "TrimVaneHinge",
                (sx, vane_y + g_norm[1] * 0.044, vane_z + g_norm[2] * 0.044),
                ((1.0, 0.0, 0.0), g_norm, g_along),
                (0.046, 0.024, 0.13),
                steel,
                hull,
            )
        acc_t = 0.68
        acc_z = -2.14 + glacis_dz * acc_t
        acc_y = 1.48 + glacis_dy * acc_t
        obox(
            m,
            "FrontAccessPlate",
            (0.24, acc_y + g_norm[1] * 0.014, acc_z + g_norm[2] * 0.014),
            ((1.0, 0.0, 0.0), g_norm, g_along),
            (0.38, 0.012, 0.17),
            paint,
            hull,
            tint=0.92,
        )
        for tx in (-0.58, -0.40):
            obox(
                m,
                "SpareTrackLink",
                (tx, acc_y + g_norm[1] * 0.026, acc_z + g_norm[2] * 0.026),
                ((1.0, 0.0, 0.0), g_norm, g_along),
                (0.075, 0.022, 0.14),
                mats["track"],
                hull,
            )

    for sign in (-1, 1):
        m.add_box("FrontTowHook", (0.08, 0.10, 0.15), (sign * 0.68, 1.06, HULL_FRONT_Z - 0.05), steel, hull)
        if lod < 2:
            hl_x, hl_y, hl_z = sign * 1.02, 1.38, -2.28
            m.add_box("HeadlightHousing", (0.16, 0.14, 0.12), (hl_x, hl_y, hl_z), steel, hull)
            m.add_disc("HeadlightLens", 0.052, (hl_x, hl_y, hl_z - 0.063), mats["lamp"], "z", 10, hull, -1.0)
            if lod == 0:
                m.add_box("BlackoutLamp", (0.05, 0.04, 0.04), (hl_x + sign * 0.09, hl_y + 0.03, hl_z - 0.04), mats["amber"], hull)
                rod(m, "HeadlightGuardL", (hl_x - 0.09, hl_y - 0.08, hl_z + 0.04), (hl_x - 0.09, hl_y + 0.09, hl_z - 0.08), 0.008, steel, hull)
                rod(m, "HeadlightGuardR", (hl_x + 0.09, hl_y - 0.08, hl_z + 0.04), (hl_x + 0.09, hl_y + 0.09, hl_z - 0.08), 0.008, steel, hull)
                rod(m, "HeadlightGuardTop", (hl_x - 0.09, hl_y + 0.09, hl_z - 0.08), (hl_x + 0.09, hl_y + 0.09, hl_z - 0.08), 0.008, steel, hull)

    # 6. Front lower deck: driver cupola (front-left), engine louvers (front-right), and signature external APU generator
    m.add_box("EngineGrilleFrame", (0.68, 0.042, 0.56), (0.48, LOWER_ROOF_HEIGHT + 0.02, -1.08), steel, hull)
    if lod == 0:
        m.add_box("EngineGrilleCavity", (0.60, 0.02, 0.48), (0.48, LOWER_ROOF_HEIGHT + 0.036, -1.08), cavity, hull)
        for i in range(4):
            m.add_box("EngineLouver", (0.58, 0.020, 0.045), (0.48, LOWER_ROOF_HEIGHT + 0.042, -1.25 + i * 0.115), paint, hull, tint=0.84)
    # Right-side diesel exhaust muffler + soot streak
    m.add_box("ExhaustBox", (0.18, 0.13, 0.54), (1.06, LOWER_ROOF_HEIGHT + 0.065, -0.96), steel, hull)
    if lod < 2:
        m.add_box("ExhaustSoot", (0.24, 0.008, 0.58), (1.06, LOWER_ROOF_HEIGHT + 0.006, -0.78), mats["soot"], hull)

    # Signature M577 front-right external 4.2 kW APU generator mounted on the front deck step
    apu_x, apu_y, apu_z = 0.62, LOWER_ROOF_HEIGHT + 0.25, -0.52
    m.add_box("ApuGeneratorHousing", (0.72, 0.46, 0.48), (apu_x, apu_y, apu_z), paint_dark, hull, tint=0.88)
    m.add_box("ApuTopCap", (0.76, 0.045, 0.52), (apu_x, apu_y + 0.24, apu_z), paint, hull, tint=0.94)
    if lod < 2:
        # Dark recessed cooling grille on front of generator + protective steel frame bars
        m.add_box("ApuFrontGrille", (0.46, 0.28, 0.024), (apu_x - 0.06, apu_y - 0.02, apu_z - 0.244), cavity, hull)
        m.add_box("ApuControlPanel", (0.16, 0.22, 0.024), (apu_x + 0.24, apu_y, apu_z - 0.244), steel, hull)
        m.add_cylinder("ApuExhaustPipe", 0.026, 0.22, (apu_x + 0.30, apu_y + 0.34, apu_z + 0.12), steel, "y", 8, parent=hull)
        if lod == 0:
            for i in range(4):
                m.add_box("ApuGrilleBar", (0.44, 0.018, 0.028), (apu_x - 0.06, apu_y - 0.11 + i * 0.065, apu_z - 0.252), steel, hull)
            # Protective tubular crash frame around generator
            for sx in (-0.39, 0.39):
                rod(m, "ApuCagePostF", (apu_x + sx, LOWER_ROOF_HEIGHT + 0.02, apu_z - 0.27), (apu_x + sx, apu_y + 0.26, apu_z - 0.27), 0.014, steel, hull)
                rod(m, "ApuCageTopSide", (apu_x + sx, apu_y + 0.26, apu_z - 0.27), (apu_x + sx, apu_y + 0.26, apu_z + 0.24), 0.014, steel, hull)
            rod(m, "ApuCageTopFront", (apu_x - 0.39, apu_y + 0.26, apu_z - 0.27), (apu_x + 0.39, apu_y + 0.26, apu_z - 0.27), 0.014, steel, hull)

    # Front-left driver circular cupola and 4 M17 periscopes
    drv_x, drv_z = -0.62, -0.96
    m.add_cylinder("DriverHatch", 0.29, 0.06, (drv_x, LOWER_ROOF_HEIGHT + 0.03, drv_z), paint_dark, "y", (16, 10, 6)[lod], parent=hull)
    if lod < 2:
        for px, pz in [(-0.22, -0.32), (0.0, -0.36), (0.22, -0.32), (-0.34, -0.06)]:
            m.add_box("DriverPeriscope", (0.10, 0.09, 0.08), (drv_x + px, LOWER_ROOF_HEIGHT + 0.045, drv_z + pz), steel, hull)
            if lod == 0:
                m.add_box("DriverGlass", (0.075, 0.045, 0.015), (drv_x + px, LOWER_ROOF_HEIGHT + 0.055, drv_z + pz - 0.042), glass, hull)

    # 7. Raised Command Superstructure Roof (Y = 2.49 m): observation hatch, NBC box, rolled command tent, pole bundle, antennas
    hatch_sides = (20, 12, 8)[lod]
    m.add_cylinder("CommandHatchRing", 0.44, 0.09, (0.0, UPPER_ROOF_HEIGHT + 0.045, 0.62), paint_dark, "y", hatch_sides, parent=hull)
    m.add_cylinder("CommandHatchLid", 0.39, 0.05, (0.0, UPPER_ROOF_HEIGHT + 0.105, 0.62), paint, "y", hatch_sides, parent=hull)
    if lod < 2:
        # Roof ventilation dome, NBC air filter box, and roof grab rails
        m.add_box("NbcVentHousing", (0.44, 0.16, 0.42), (0.64, UPPER_ROOF_HEIGHT + 0.08, 0.56), paint_dark, hull, tint=0.90)
        m.add_cylinder("CommandVentDome", 0.16, 0.08, (-0.66, UPPER_ROOF_HEIGHT + 0.04, 0.52), paint_dark, "y", 10, parent=hull)
        if lod == 0:
            m.add_box("CommandHatchHandle", (0.16, 0.035, 0.04), (0.0, UPPER_ROOF_HEIGHT + 0.14, 0.86), steel, hull)
            m.add_box("CommandHatchHinge", (0.14, 0.05, 0.09), (0.0, UPPER_ROOF_HEIGHT + 0.10, 0.20), steel, hull)
            # Two forward observation periscopes flanking the command roof hatch
            for px in (-0.34, 0.34):
                m.add_box("CommandRoofPeriscope", (0.09, 0.085, 0.085), (px, UPPER_ROOF_HEIGHT + 0.055, 0.24), steel, hull)
                m.add_box("CommandRoofGlass", (0.06, 0.04, 0.015), (px, UPPER_ROOF_HEIGHT + 0.065, 0.195), glass, hull)

    # Iconic rolled olive-khaki canvas Command Post Tent Extension strapped across rear roof edge!
    tent_y = UPPER_ROOF_HEIGHT + 0.20
    tent_z = 2.08
    m.add_cylinder("CommandTentRoll", 0.205, 2.08, (0.0, tent_y, tent_z), canvas, "x", (16, 10, 6)[lod], parent=hull)
    if lod < 2:
        # Four heavy retention straps + rear tent frame cradle brackets
        for sx in (-0.78, -0.26, 0.26, 0.78):
            m.add_cylinder("TentStrap", 0.214, 0.034, (sx, tent_y, tent_z), steel, "x", 14 if lod == 0 else 8, parent=hull, caps="none")
            if lod == 0:
                m.add_box("TentCradleBracket", (0.05, 0.10, 0.36), (sx, UPPER_ROOF_HEIGHT + 0.05, tent_z), steel, hull)

    # External Cold War command stowage along high roof flanks: aluminum tent pole bundle, jerrycans, radio crates, shovel
    if lod < 2:
        # Right roof edge: bundled aluminum tent poles + twin US 5-gallon jerrycans
        for py_off, px_off in [(0.06, 1.02), (0.06, 1.09), (0.12, 1.055)]:
            m.add_cylinder("TentPole", 0.024, 1.48, (px_off, UPPER_ROOF_HEIGHT + py_off, 1.02), aluminum, "z", 8 if lod == 0 else 6, parent=hull)
        for jz in (1.16, 1.42):
            m.add_box("RoofJerryCan", (0.20, 0.36, 0.22), (0.76, UPPER_ROOF_HEIGHT + 0.18, jz), paint_dark, hull, tint=0.86)
        # Left roof edge: tactical radio spares crate + crew canvas bedroll
        m.add_box("RadioSparesCrate", (0.34, 0.24, 0.62), (-0.92, UPPER_ROOF_HEIGHT + 0.12, 1.24), paint_dark, hull, tint=0.88)
        m.add_cylinder("CrewCanvasRoll", 0.125, 0.66, (-0.94, UPPER_ROOF_HEIGHT + 0.11, 0.48), canvas, "z", 12 if lod == 0 else 8, parent=hull)
        if lod == 0:
            for sz in (0.28, 0.66):
                m.add_cylinder("CrewRollStrap", 0.132, 0.024, (-0.94, UPPER_ROOF_HEIGHT + 0.11, sz), steel, "z", 10, parent=hull, caps="none")
            # Roof stowage guard rails on both edges of raised cabin
            for sign in (-1, 1):
                rod(m, "UpperRoofRail", (sign * 1.18, UPPER_ROOF_HEIGHT + 0.14, 0.10), (sign * 1.18, UPPER_ROOF_HEIGHT + 0.14, 1.80), 0.012, steel, hull)
            # Pioneer shovel on right rear hull lower flank
            rod(m, "PioneerShovelShaft", (HALF_HULL_WIDTH + 0.025, 1.56, 1.10), (HALF_HULL_WIDTH + 0.025, 1.56, 1.98), 0.016, wood, hull)
            m.add_box("PioneerShovelBlade", (0.024, 0.16, 0.22), (HALF_HULL_WIDTH + 0.025, 1.56, 2.08), steel, hull)

    # Multi-antenna Command Post communications array (3 tall VHF/HF whips + stub comms mast)
    antenna_mounts = [
        (1.12, UPPER_ROOF_HEIGHT, 2.28, 1.32),   # rear-right main VHF whip
        (-1.12, UPPER_ROOF_HEIGHT, 2.28, 1.18),  # rear-left VHF whip
        (-1.08, UPPER_ROOF_HEIGHT, 0.10, 1.05),  # front-left cabin whip
    ]
    for idx, (ax, ay, az, length) in enumerate(antenna_mounts):
        m.add_cylinder(f"AntennaBase{idx}", 0.040, 0.14, (ax, ay + 0.07, az), steel, "y", 8, parent=hull)
        if lod < 2:
            m.add_cylinder(f"WhipAntenna{idx}", 0.008 if lod == 0 else 0.011, length, (ax, ay + 0.14 + length / 2.0, az), steel, "y", 6, parent=hull)
    if lod < 2:
        # Compact folding radio mast / dipole mount on front-right cabin corner
        m.add_cylinder("CommsMastBase", 0.045, 0.22, (1.08, UPPER_ROOF_HEIGHT + 0.11, 0.12), steel, "y", 8, parent=hull)
        if lod == 0:
            m.add_cylinder("CommsMastPole", 0.018, 0.62, (1.08, UPPER_ROOF_HEIGHT + 0.50, 0.12), aluminum, "y", 8, parent=hull)
            m.add_box("CommsMastCrossbar", (0.28, 0.022, 0.022), (1.08, UPPER_ROOF_HEIGHT + 0.78, 0.12), steel, hull)

    # 8. Rear hydraulic assault ramp (named RearRamp so WreckView drops it open 26 deg on wrecks!)
    ramp_node = m.node("RearRamp", (0.0, 0.72, HULL_REAR_Z + 0.025), hull)
    m.add_box("RearRampPlate", (1.68, 1.06, 0.065), (0.0, 0.52, 0.0), paint_dark, ramp_node, tint=0.92)
    if lod < 2:
        m.add_box("RearPersonnelDoorFrame", (0.68, 0.94, 0.024), (-0.34, 0.53, 0.026), steel, ramp_node)
        m.add_box("RearPersonnelDoor", (0.62, 0.88, 0.032), (-0.34, 0.53, 0.036), paint, ramp_node, tint=0.97)
        m.add_box("RearDoorHandle", (0.09, 0.035, 0.055), (-0.09, 0.56, 0.062), steel, ramp_node)
        if lod == 0:
            for dy in (0.28, 0.76):
                m.add_box("RearDoorHinge", (0.055, 0.065, 0.045), (-0.65, dy, 0.052), steel, ramp_node)
            m.add_box("RearDoorStep", (0.26, 0.032, 0.085), (-0.34, 0.06, 0.065), steel, ramp_node)
            m.add_box("RampLatchBar", (0.04, 0.28, 0.035), (-0.08, 0.56, 0.055), steel, ramp_node)
            for rx in (-0.64, 0.0, 0.64):
                m.add_box("RampHinge", (0.10, 0.08, 0.08), (rx, 0.02, 0.035), steel, ramp_node)
            for sign in (-1, 1):
                m.add_box("RearBumperPad", (0.09, 0.12, 0.08), (sign * 0.96, 0.72, 0.04), rubber, ramp_node)

    if lod < 2:
        # Rear taillights, tow pintles, and upper rear cabin tent-attachment header rail
        m.add_box("RearTentHeaderRail", (2.16, 0.05, 0.06), (0.0, UPPER_ROOF_HEIGHT - 0.06, HULL_REAR_Z + 0.02), steel, hull)
        for sign in (-1, 1):
            m.add_box("TailLightHousing", (0.14, 0.10, 0.08), (sign * 1.12, 1.66, HULL_REAR_Z + 0.02), steel, hull)
            m.add_box("TailLightLens", (0.08, 0.05, 0.02), (sign * 1.12, 1.66, HULL_REAR_Z + 0.064), mats["tail_red"], hull)
            m.add_box("RearTowPintle", (0.08, 0.10, 0.12), (sign * 0.92, 1.00, HULL_REAR_Z + 0.05), steel, hull)
            if lod == 0:
                # Upper cabin rear blackout vents / cable pass-through boxes
                m.add_box("RearCabinVent", (0.20, 0.14, 0.05), (sign * 0.86, 2.18, HULL_REAR_Z + 0.02), paint_dark, hull, tint=0.88)


# ----------------------------------------------------------------------------
# Running Gear (M113/M577 5 dual road wheels, front drive sprocket, rear idler)
# ----------------------------------------------------------------------------


def road_wheel(m, sign, z, sides, mats, parent, lod):
    x = sign * TRACK_X_CENTER
    y = ROAD_WHEEL_Y
    r = ROAD_WHEEL_R
    m.add_cylinder("RoadWheelTire", r, 0.34, (x, y, z), mats["rubber"], "x", sides, parent=parent, caps="none")
    face_x = x + sign * 0.172
    m.add_disc("RoadWheelWall", r, (face_x, y, z), mats["rubber"], "x", sides, parent, float(sign))
    m.add_disc("RoadWheelRim", r * 0.80, (face_x + sign * 0.004, y, z), mats["paint"], "x", sides, parent, float(sign))
    if lod < 2:
        m.add_cylinder(
            "RoadWheelHub", r * 0.32, 0.06, (face_x + sign * 0.026, y, z),
            mats["paint_dark"], "x", 10 if lod == 0 else 6, parent=parent, caps="pos" if sign > 0 else "neg",
        )
    if lod == 0:
        for i in range(6):
            a = i * math.tau / 6
            m.add_disc(
                "RoadWheelBolt", 0.014,
                (face_x + sign * 0.014, y + r * 0.48 * math.sin(a), z + r * 0.48 * math.cos(a)),
                mats["steel"], "x", 6, parent, float(sign),
            )
        m.add_disc("RoadWheelHubCap", r * 0.16, (face_x + sign * 0.058, y, z), mats["steel"], "x", 8, parent, float(sign))


def front_sprocket(m, sign, parent, mats, sides, lod):
    z, y, r = SPROCKET
    x = sign * TRACK_X_CENTER
    m.add_cylinder("SprocketHub", r * 0.56, 0.36, (x, y, z), mats["steel"], "x", sides, parent=parent)
    for offset in (-0.12, 0.12) if lod < 2 else ():
        m.add_cylinder("SprocketRing", r * 0.90, 0.048, (x + offset, y, z), mats["steel"], "x", sides, parent=parent)
        if lod == 0:
            teeth = 10
            for i in range(teeth):
                a = i * math.tau / teeth
                radial = (0.0, math.sin(a), math.cos(a))
                tangential = (0.0, math.cos(a), -math.sin(a))
                center = (x + offset, y + radial[1] * r * 0.97, z + radial[2] * r * 0.97)
                obox(m, "SprocketTooth", center, ((1.0, 0.0, 0.0), radial, tangential), (0.022, 0.042, 0.024), mats["steel"], parent)
    m.add_disc("SprocketCap", r * 0.56, (x + sign * 0.184, y, z), mats["paint"], "x", sides, parent, float(sign))


def rear_idler(m, sign, parent, mats, sides, lod):
    z, y, r = IDLER
    x = sign * TRACK_X_CENTER
    m.add_cylinder("IdlerTire", r, 0.30, (x, y, z), mats["rubber"], "x", sides, parent=parent, caps="none")
    m.add_disc("IdlerWall", r, (x + sign * 0.152, y, z), mats["rubber"], "x", sides, parent, float(sign))
    m.add_disc("IdlerFace", r * 0.78, (x + sign * 0.156, y, z), mats["paint"], "x", sides, parent, float(sign))
    if lod < 2:
        m.add_cylinder(
            "IdlerHub", r * 0.30, 0.06, (x + sign * 0.175, y, z),
            mats["steel"], "x", 10, parent=parent, caps="pos" if sign > 0 else "neg",
        )


def build_running_gear(m, side, sign, mats, lod):
    sides = (16, 10, 6)[lod]
    wheels = [(z, ROAD_WHEEL_Y, ROAD_WHEEL_R) for z in ROAD_WHEEL_Z]
    path = track_path(wheels, wheels, SPROCKET, IDLER, (10, 6, 4)[lod], sag=0.020 if lod < 2 else 0.0)
    if lod == 0:
        track_links(
            m,
            sign,
            side,
            path,
            TRACK_X_INNER,
            TRACK_X_OUTER,
            TRACK_THICKNESS,
            0.132,
            mats["track"],
            pad_mat=mats["rubber"],
            pin_mat=mats["steel"],
            pad=(TRACK_PAD_HEIGHT, 0.52),
            horn=(0.072, 0.050),
        )
    else:
        track_belt(m, sign, side, mats["track"], path, TRACK_X_INNER, TRACK_X_OUTER, TRACK_THICKNESS + TRACK_PAD_HEIGHT)

    for z in ROAD_WHEEL_Z:
        first = len(m.parts)
        road_wheel(m, sign, z, sides, mats, side, lod)
        tag_wheel(m, first, (ROAD_WHEEL_Y, z), ROAD_WHEEL_R)

    first = len(m.parts)
    front_sprocket(m, sign, side, mats, sides, lod)
    tag_wheel(m, first, (SPROCKET[1], SPROCKET[0]), SPROCKET[2])

    first = len(m.parts)
    rear_idler(m, sign, side, mats, sides, lod)
    tag_wheel(m, first, (IDLER[1], IDLER[0]), IDLER[2])


# ----------------------------------------------------------------------------
# US Army Cold War Command Post Stencil Markings (MarkingAtlas)
# ----------------------------------------------------------------------------


def build_markings(m, hull, ramp_node):
    """Crisp Cold War US Army HQ stencil markings: flank stars, US ARMY, HQ-1, 3ID-HQ, TOC-1, yellow MLC 13."""
    atlas = MarkingAtlas(512, 512)
    stencil = (228, 224, 210, 255)
    # 1. White 5-pointed US Army star
    atlas.star((0.0, 0.0, 0.45, 0.45), fill=stencil)
    # 2. Stencil lettering
    atlas.text((0.46, 0.02, 0.98, 0.22), "US ARMY", fill=stencil)
    atlas.text((0.46, 0.24, 0.98, 0.46), "HQ-1", fill=stencil)
    # 3. Front bumper tactical HQ codes
    atlas.text((0.02, 0.50, 0.48, 0.68), "3ID-HQ", fill=stencil)
    atlas.text((0.52, 0.50, 0.98, 0.68), "TOC-1", fill=stencil)
    # 4. NATO yellow circular MLC 13 bridge weight classification plate
    x0, y0, x1, y1 = atlas._box((0.02, 0.70, 0.34, 0.98))
    pad = (x1 - x0) * 0.04
    atlas.draw.ellipse(
        (x0 + pad, y0 + pad, x1 - pad, y1 - pad),
        fill=(214, 170, 48, 255),
        outline=(24, 24, 22, 255),
        width=max(4, int((x1 - x0) * 0.05)),
    )
    atlas.text((0.06, 0.74, 0.30, 0.94), "13", fill=(22, 22, 20, 255))

    material = decal_material(m, atlas, "M577_Markings")

    # Lower hull side wall slope: X goes from 1.34 at Y=1.14 to 1.29 at Y=1.83
    slope_lower = 0.05 / (LOWER_ROOF_HEIGHT - 1.14)

    def lower_side_x(y):
        t = (y - 1.14) / (LOWER_ROOF_HEIGHT - 1.14)
        return HALF_HULL_WIDTH - 0.05 * t

    # Raised cabin side wall slope: X goes from 1.285 at Y=1.81 to 1.22 at Y=2.49
    slope_upper = (1.285 - 1.22) / (UPPER_ROOF_HEIGHT - (LOWER_ROOF_HEIGHT - 0.02))

    def upper_side_x(y):
        t = (y - (LOWER_ROOF_HEIGHT - 0.02)) / (UPPER_ROOF_HEIGHT - (LOWER_ROOF_HEIGHT - 0.02))
        return 1.285 - (1.285 - 1.22) * t

    for sign in (-1, 1):
        n_low = (float(sign), slope_lower, 0.0)
        n_high = (float(sign), slope_upper, 0.0)
        # White US Army star on mid-front lower hull flank
        add_decal(
            m, "FlankStarDecal", hull,
            (sign * (lower_side_x(1.48) + 0.010), 1.48, -0.34),
            n_low, (0.0, 1.0, 0.0), (0.38, 0.38), (0.0, 0.0, 0.45, 0.45), material,
        )
        # "US ARMY" stencil forward of star
        add_decal(
            m, "FlankArmyDecal", hull,
            (sign * (lower_side_x(1.48) + 0.010), 1.48, -1.14),
            n_low, (0.0, 1.0, 0.0), (0.56, 0.15), (0.46, 0.02, 0.98, 0.22), material,
        )
        # High-visibility "HQ-1" command post stencil on the raised cabin side wall
        add_decal(
            m, "CabinHqDecal", hull,
            (sign * (upper_side_x(2.14) + 0.012), 2.14, 0.98),
            n_high, (0.0, 1.0, 0.0), (0.62, 0.28), (0.46, 0.24, 0.98, 0.46), material,
        )

    # Rear upper command cabin "HQ-1" stencil (centered above the ramp)
    add_decal(
        m, "RearCabinHqDecal", hull,
        (0.0, 2.16, HULL_REAR_Z + 0.014),
        (0.0, 0.0, 1.0), (0.0, 1.0, 0.0), (0.56, 0.24), (0.46, 0.24, 0.98, 0.46), material,
    )

    # Front nose tactical bumper codes centered on flat vertical nose strip (y=1.055..1.185)
    add_decal(
        m, "FrontLeftCodeDecal", hull,
        (-0.88, 1.12, HULL_FRONT_Z - 0.012),
        (0.0, 0.0, -1.0), (0.0, 1.0, 0.0), (0.32, 0.075), (0.02, 0.50, 0.48, 0.68), material,
    )
    add_decal(
        m, "FrontRightCodeDecal", hull,
        (0.88, 1.12, HULL_FRONT_Z - 0.012),
        (0.0, 0.0, -1.0), (0.0, 1.0, 0.0), (0.28, 0.075), (0.52, 0.50, 0.98, 0.68), material,
    )

    # Yellow NATO MLC 13 bridge weight disc flush on front-right upper glacis, above TrimVane
    glacis_dz = -1.42 - (-2.14)
    glacis_dy = LOWER_ROOF_HEIGHT - 1.48
    glacis_len = math.hypot(glacis_dz, glacis_dy)
    g_norm = (0.0, glacis_dz / glacis_len, -glacis_dy / glacis_len)
    mlc_t = 0.72
    mlc_z = -2.14 + glacis_dz * mlc_t
    mlc_y = 1.48 + glacis_dy * mlc_t
    add_decal(
        m, "NatoMlc13Decal", hull,
        (0.92, mlc_y + g_norm[1] * 0.018, mlc_z + g_norm[2] * 0.018),
        g_norm, (0.0, 1.0, 0.0), (0.21, 0.21), (0.02, 0.70, 0.34, 0.98), material,
    )


# ----------------------------------------------------------------------------
# Assembly, measurement, and export
# ----------------------------------------------------------------------------


def build_m577_lod(lod=0, output_dir=None):
    m = GltfModel(f"M577_LOD{lod}")
    m.data["asset"]["generator"] = "Dead Ground M577 Command Post Carrier model authoring"
    mats = materials(m)

    hull = m.node("Hull")
    left = m.node("LeftTrack")
    right = m.node("RightTrack")

    build_hull(m, hull, mats, lod)
    build_running_gear(m, left, -1, mats, lod)
    build_running_gear(m, right, 1, mats, lod)

    bake_vertex_shading(m, gear_nodes=("LeftTrack", "RightTrack"), max_edge=(0.48, None, None)[lod])
    emit_motion_parts(m)
    if lod < 2:
        ramp_idx = next(i for i, n in enumerate(m.data["nodes"]) if n["name"] == "RearRamp")
        build_markings(m, hull, ramp_idx)

    out_dir = Path(output_dir) if output_dir else DEFAULT_OUTPUT_DIR
    out_dir.mkdir(parents=True, exist_ok=True)
    name = "m577.glb" if lod == 0 else f"m577_lod{lod}.glb"
    stats = m.save(out_dir / name)
    stats["lod"] = lod
    stats["role"] = ("close", "rts", "distant")[lod]
    stats["triangle_budget"] = LOD_BUDGETS[lod]
    if getattr(m, "track_pattern_cycle", None):
        stats["track_pattern_cycle"] = m.track_pattern_cycle
    return stats


def read_glb(path):
    blob = Path(path).read_bytes()
    json_len = int.from_bytes(blob[12:16], "little")
    data = json.loads(blob[20 : 20 + json_len])
    offset = 20 + json_len
    bin_len = int.from_bytes(blob[offset : offset + 4], "little")
    return data, blob[offset + 8 : offset + 8 + bin_len]


def accessor_array(data, binary, index):
    accessor = data["accessors"][index]
    view = data["bufferViews"][accessor["bufferView"]]
    width = {"SCALAR": 1, "VEC2": 2, "VEC3": 3, "VEC4": 4}[accessor["type"]]
    dtype = "<f4" if accessor["componentType"] == 5126 else "<u4"
    raw = np.frombuffer(binary[view["byteOffset"] : view["byteOffset"] + view["byteLength"]], dtype=dtype)
    return raw.reshape(-1, width) if width > 1 else raw


def node_world_positions(data):
    nodes = data["nodes"]
    parent = {}
    for i, node in enumerate(nodes):
        for child in node.get("children", []):
            parent[child] = i
    world = {}
    for i in range(len(nodes)):
        pos = np.zeros(3)
        cursor = i
        while cursor is not None:
            pos += np.asarray(nodes[cursor].get("translation", [0.0, 0.0, 0.0]))
            cursor = parent.get(cursor)
        world[i] = pos
    return world, parent


def measure_glb(path):
    data, binary = read_glb(path)
    world, _ = node_world_positions(data)
    mins, maxs = [], []
    for i, node in enumerate(data["nodes"]):
        if "mesh" not in node:
            continue
        for primitive in data["meshes"][node["mesh"]]["primitives"]:
            pts = accessor_array(data, binary, primitive["attributes"]["POSITION"]) + world[i]
            mins.append(pts.min(axis=0))
            maxs.append(pts.max(axis=0))
    lo, hi = np.min(mins, axis=0), np.max(maxs, axis=0)
    return {"min": [round(float(v), 4) for v in lo], "max": [round(float(v), 4) for v in hi]}


def generate_all(output_dir=None):
    out_dir = Path(output_dir) if output_dir else DEFAULT_OUTPUT_DIR
    out_dir.mkdir(parents=True, exist_ok=True)
    lods = [build_m577_lod(lod, out_dir) for lod in range(3)]
    bounds = measure_glb(out_dir / "m577.glb")
    lo, hi = bounds["min"], bounds["max"]

    manifest = {
        "asset": "US Army M577 Command Post Carrier",
        "configuration": "Cold War US Army unarmed tracked command post carrier in 4-color MERDC camouflage with raised command cabin, external 4.2 kW APU generator, rolled rear canvas command tent extension, tent pole bundle, multi-antenna communications array, and hydraulic rear ramp",
        "units": "meters",
        "up": "+Y",
        "forward": "-Z",
        "right": "+X",
        "ground_y": 0.0,
        "node_scale": "1 on every node; no node rotation in the rest pose",
        "color_authoring": "sRGB hex converted to linear glTF factors",
        "vertex_colors": "rgb: tint x baked ambient occlusion, a: dirt mask",
        "sources": SOURCES,
        "reference_anchors": {
            "overall_length_meters": REFERENCE_LENGTH,
            "overall_width_meters": REFERENCE_WIDTH,
            "lower_roof_height_meters": LOWER_ROOF_HEIGHT,
            "raised_roof_height_meters": UPPER_ROOF_HEIGHT,
            "ground_clearance_meters": REFERENCE_CLEARANCE,
            "track_gauge_meters": TRACK_GAUGE,
            "track_width_meters": TRACK_WIDTH,
            "road_wheels_per_side": len(ROAD_WHEEL_Z),
        },
        "measured": {
            "bounds_min": lo,
            "bounds_max": hi,
            "overall_length_meters": round(hi[2] - lo[2], 4),
            "overall_width_meters": round(hi[0] - lo[0], 4),
            "overall_height_meters": round(hi[1], 4),
            "lowest_point_meters": round(lo[1], 4),
        },
        "rig": {
            "RearRamp": {"role": "rear hydraulic command access ramp (drops open on wrecks)", "parent": "Hull"},
            "tracks": {"left_parent": "LeftTrack", "right_parent": "RightTrack", "motion_mesh_pattern": "*_Motion_*"},
        },
        "lods": lods,
        "track_gauge_meters": TRACK_GAUGE,
        "track_wrap_meters": track_wrap_period(
            lods[0]["track_pattern_cycle"],
            ROAD_WHEEL_R,
        ),
    }
    (out_dir / "manifest.json").write_text(json.dumps(manifest, indent=2) + "\n")
    return manifest


def main():
    parser = argparse.ArgumentParser(description="Build procedural US Army M577 Command Post Carrier 3-LOD GLB models.")
    parser.add_argument("--output-dir", default=str(DEFAULT_OUTPUT_DIR), help="Output directory for GLBs and manifest.")
    args = parser.parse_args()
    manifest = generate_all(args.output_dir)
    for lod in manifest["lods"]:
        print(f"{lod['file']}: {lod['triangles']} triangles (budget {lod['triangle_budget']}), {lod['mesh_parts']} parts, {lod['bytes']} bytes")
    print("measured:", json.dumps(manifest["measured"]))
    print("track_wrap_meters:", manifest["track_wrap_meters"])


if __name__ == "__main__":
    main()
