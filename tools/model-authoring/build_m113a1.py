"""Procedural US Army M113A1 Armored Personnel Carrier (Cold War 1979-1982, 3 authored LODs).

Three explicit LODs with animated 5-road-wheel tracked running gear, classic slab-sided
aluminum amphibious hull with stowed front wave-deflector trim vane, front-left driver
cupola with 4 M17 periscopes, front-right engine louver deck and angled exhaust muffler,
large rear rectangular troop roof hatch, hydraulic rear assault ramp with recessed personnel
door, external pioneer tools / spare tracks / crew canvas rolls / jerrycans, 360-degree
commander cupola with ACAV gun shield and M2HB .50 cal heavy machine gun, 4-color MERDC
camouflage via vehicle_import.gd, and crisp MarkingAtlas PNG stencil decals.

Sources (URLs in SOURCES and in the manifest):
- M113A1 Armored Personnel Carrier: hull length 4,863 mm, width 2,686 mm, hull roof height
  1,830 mm, combat height ~2,500 mm to commander M2HB, ground clearance 410 mm, track gauge
  2,160 mm, track width 380 mm, 5 dual rubber-rimmed road wheels per side with front drive
  sprockets and rear idlers, amphibious trim vane and rear hydraulic troop ramp.

Coordinates: meters, +Y up, -Z forward, +X right, ground plane at Y = 0. Every node has unit
scale and no rotation in the rest pose. Rig nodes match Dead Ground vehicles: Hull, LeftTrack,
RightTrack, TurretYaw, GunPitch, BarrelRecoil, and Muzzle.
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

DEFAULT_OUTPUT_DIR = _THIS_DIR.parents[1] / "src/Game.Godot/Assets/Vehicles/M113A1"

SOURCES = [
    "https://en.wikipedia.org/wiki/M113_armored_personnel_carrier",
    "https://www.afvdatabase.com/usa/m113a1.html",
    "https://man.fas.org/dod-101/sys/land/m113.htm",
]

# ----------------------------------------------------------------------------
# Reference layout in meters (+Y up, -Z forward, +X right, ground at Y = 0)
# ----------------------------------------------------------------------------

REFERENCE_LENGTH = 4.86
REFERENCE_WIDTH = 2.68
REFERENCE_ROOF_HEIGHT = 1.83
REFERENCE_COMBAT_HEIGHT = 2.52
REFERENCE_CLEARANCE = 0.41

HULL_FRONT_Z = -REFERENCE_LENGTH / 2.0      # -2.43 m
HULL_REAR_Z = REFERENCE_LENGTH / 2.0        # +2.43 m
HALF_HULL_WIDTH = REFERENCE_WIDTH / 2.0     # 1.34 m
FENDER_Y = 1.15

# M113A1 running gear: 5 dual road wheels per side, front sprocket, rear idler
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

# Commander cupola (TurretYaw) centered slightly forward of mid-roof; M2HB .50 cal pintle (GunPitch)
TURRET_POS = (0.0, REFERENCE_ROOF_HEIGHT, -0.18)
TRUNNION_LOCAL = (0.0, 0.49, -0.32)         # world (0.0, 2.32, -0.50)
MUZZLE_LOCAL_Z = -1.26                      # world Z = -1.76

ELEVATION_MIN_DEG = -15.0
ELEVATION_MAX_DEG = 55.0

LOD_BUDGETS = (16500, 4800, 1400)


def materials(m):
    return {
        "paint": m.material("M113_Paint", "50543d", metal=0.08, rough=0.82),
        "paint_dark": m.material("M113_PaintDark", "434733", metal=0.06, rough=0.85),
        "canvas": m.material("M113_Canvas", "635e45", metal=0.02, rough=0.95),
        "gunmetal": m.material("M113_GunDarkSteel", "2c302c", metal=0.62, rough=0.44),
        "rubber": m.material("M113_Rubber", "292a26", metal=0.02, rough=0.94),
        "track": m.material("M113_TrackSteel", "42423b", metal=0.38, rough=0.78),
        "steel": m.material("M113_DarkSteel", "3a3d36", metal=0.46, rough=0.56),
        "wood": m.material("M113_Wood", "6e553b", metal=0.02, rough=0.90),
        "brass": m.material("M113_Brass", "8d7941", metal=0.52, rough=0.48),
        "glass": m.material("M113_Optics", "1f323a", metal=0.18, rough=0.16),
        "cavity": m.material("M113_Cavity", "141512", metal=0.04, rough=0.98),
        "soot": m.material("M113_Soot", "21201b", metal=0.02, rough=0.98),
        "tail_red": m.material("M113_TailRed", "8e261f", metal=0.08, rough=0.32),
        "lamp": m.material("M113_Lamp", "d2ceb8", metal=0.16, rough=0.22),
        "amber": m.material("M113_Amber", "cc8922", metal=0.10, rough=0.32),
    }


def _hull_tub_section(wb, yb, wt, yt):
    return [(wb, yb), (wt, yt), (-wt, yt), (-wb, yb)]


# ----------------------------------------------------------------------------
# M113A1 Boxy Sloped Aluminum Hull, Rear Ramp, Roof Hatches, and Stowage
# ----------------------------------------------------------------------------


def build_hull(m, hull, mats, lod):
    paint = mats["paint"]
    paint_dark = mats["paint_dark"]
    canvas = mats["canvas"]
    steel = mats["steel"]
    rubber = mats["rubber"]
    glass = mats["glass"]
    cavity = mats["cavity"]
    wood = mats["wood"]

    # 1. Lower armored belly tub strictly between the tracks (|X| <= 0.86 < TRACK_X_INNER=0.89)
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

    # 2. Classic M113A1 boxy upper aluminum superstructure with 45-degree front glacis
    loft_sections(
        m,
        "UpperHull",
        [
            (HULL_FRONT_Z, hex_section(1.29, 1.04, 1.26, 1.20, 0.015)),
            (-2.14, hex_section(HALF_HULL_WIDTH, 1.14, 1.29, 1.48, 0.03)),
            (-1.42, hex_section(HALF_HULL_WIDTH, 1.14, 1.29, REFERENCE_ROOF_HEIGHT, 0.04)),
            (HULL_REAR_Z, hex_section(HALF_HULL_WIDTH, 1.14, 1.29, REFERENCE_ROOF_HEIGHT, 0.04)),
        ],
        paint,
        hull,
        tint=0.96,
    )

    # 3. Side rubber track skirts tucked under sponson rail, trim cleats, and front/rear mudflaps
    for sign in (-1, 1):
        m.add_box("TrackShroud", (0.032, 0.16, 4.56), (sign * (HALF_HULL_WIDTH - 0.026), 1.06, -0.02), rubber, hull)
        if lod < 2:
            # Bolted metal track shroud retaining rail along the sponson bottom edge
            m.add_box("SideTrimRail", (0.036, 0.042, 4.54), (sign * (HALF_HULL_WIDTH - 0.004), 1.15, -0.02), paint_dark, hull, tint=0.90)
            if lod == 0:
                # Segmented track shroud retainer straps + vertical lifting-eye tie-down cleats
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

    # 4. Front glacis: folding amphibious trim vane, engine access door, spare track links, headlights
    glacis_dz = -1.42 - (-2.14)
    glacis_dy = REFERENCE_ROOF_HEIGHT - 1.48
    glacis_len = math.hypot(glacis_dz, glacis_dy)
    g_along = (0.0, glacis_dy / glacis_len, glacis_dz / glacis_len)
    g_norm = (0.0, glacis_dz / glacis_len, -glacis_dy / glacis_len)

    # Stowed folding wave-deflector trim vane lying across lower glacis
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
        # Forward engine access hatch plate + spare track links bolted on left upper glacis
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

    # Headlights with brush cages, blackout markers, and front tow hooks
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

    # 5. Roof deck layout: front-right engine louvers + exhaust, front-left driver hatch, large rear troop hatch
    m.add_box("EngineGrilleFrame", (0.78, 0.045, 0.96), (0.56, REFERENCE_ROOF_HEIGHT + 0.02, -0.86), steel, hull)
    if lod == 0:
        m.add_box("EngineGrilleCavity", (0.68, 0.02, 0.86), (0.56, REFERENCE_ROOF_HEIGHT + 0.036, -0.86), cavity, hull)
        for i in range(6):
            m.add_box("EngineLouver", (0.66, 0.022, 0.05), (0.56, REFERENCE_ROOF_HEIGHT + 0.044, -1.22 + i * 0.145), paint, hull, tint=0.84)
    # Right-side diesel exhaust muffler with soot streak
    m.add_box("ExhaustBox", (0.20, 0.14, 0.58), (1.08, REFERENCE_ROOF_HEIGHT + 0.07, -0.78), steel, hull)
    if lod < 2:
        m.add_box("ExhaustSoot", (0.28, 0.008, 0.68), (1.06, REFERENCE_ROOF_HEIGHT + 0.006, -0.56), mats["soot"], hull)

    # Front-left driver circular cupola and 4 M17 periscopes
    drv_x, drv_z = -0.62, -0.96
    m.add_cylinder("DriverHatch", 0.29, 0.06, (drv_x, REFERENCE_ROOF_HEIGHT + 0.03, drv_z), paint_dark, "y", (16, 10, 6)[lod], parent=hull)
    if lod < 2:
        for px, pz in [(-0.22, -0.32), (0.0, -0.36), (0.22, -0.32), (-0.34, -0.06)]:
            m.add_box("DriverPeriscope", (0.10, 0.09, 0.08), (drv_x + px, REFERENCE_ROOF_HEIGHT + 0.045, drv_z + pz), steel, hull)
            if lod == 0:
                m.add_box("DriverGlass", (0.075, 0.045, 0.015), (drv_x + px, REFERENCE_ROOF_HEIGHT + 0.055, drv_z + pz - 0.042), glass, hull)

    # Signature large rectangular rear troop compartment cargo hatch (key RTS silhouette identifier)
    m.add_box("TroopCargoHatchRim", (1.28, 0.045, 1.04), (0.0, REFERENCE_ROOF_HEIGHT + 0.022, 1.38), paint_dark, hull, tint=0.90)
    m.add_box("TroopCargoHatchLid", (1.16, 0.040, 0.92), (0.0, REFERENCE_ROOF_HEIGHT + 0.052, 1.38), paint, hull, tint=0.96)
    if lod == 0:
        for hx in (-0.42, 0.42):
            m.add_box("CargoHatchHinge", (0.07, 0.05, 0.14), (hx, REFERENCE_ROOF_HEIGHT + 0.055, 0.88), steel, hull)
        m.add_box("CargoHatchHandle", (0.18, 0.035, 0.045), (0.0, REFERENCE_ROOF_HEIGHT + 0.082, 1.76), steel, hull)
        # Roof ventilation dome & fuel filler cap beside troop hatch
        m.add_cylinder("VentDome", 0.14, 0.07, (0.94, REFERENCE_ROOF_HEIGHT + 0.035, 1.62), paint_dark, "y", 10, parent=hull)
        m.add_cylinder("FuelFillerCap", 0.085, 0.045, (-0.96, REFERENCE_ROOF_HEIGHT + 0.022, 1.88), steel, "y", 8, parent=hull)

    # 6. Authentic Cold War US Army external stowage: rolled olive-khaki canvas bedrolls, jerrycans, pioneer tools
    if lod < 2:
        # Left upper side stowage: twin rolled canvas tarps / crew bedrolls strapped along roof edge
        m.add_cylinder("CanvasRollLeftA", 0.135, 0.72, (-1.14, REFERENCE_ROOF_HEIGHT + 0.11, 0.94), canvas, "z", (12, 8)[lod], parent=hull)
        m.add_cylinder("CanvasRollLeftB", 0.125, 0.62, (-1.14, REFERENCE_ROOF_HEIGHT + 0.10, 1.68), canvas, "z", (12, 8)[lod], parent=hull)
        # Right rear roof rack: 2 classic US 5-gallon steel jerrycans + strapped ammo/tool crate
        for jz in (0.72, 0.98):
            m.add_box("JerryCan", (0.34, 0.42, 0.18), (1.06, REFERENCE_ROOF_HEIGHT + 0.21, jz), paint_dark, hull, tint=0.86)
        m.add_box("StowageCrate", (0.32, 0.24, 0.56), (1.06, REFERENCE_ROOF_HEIGHT + 0.12, 0.18), paint_dark, hull, tint=0.90)
        if lod == 0:
            for sz in (0.74, 1.14, 1.52, 1.84):
                m.add_cylinder("CanvasStrap", 0.142, 0.026, (-1.14, REFERENCE_ROOF_HEIGHT + 0.11, sz), steel, "z", 12, parent=hull, caps="none")
            # Pioneer shovel & axe mounted on right rear hull flank
            rod(m, "PioneerShovelShaft", (HALF_HULL_WIDTH + 0.025, 1.56, 1.10), (HALF_HULL_WIDTH + 0.025, 1.56, 1.98), 0.016, wood, hull)
            m.add_box("PioneerShovelBlade", (0.024, 0.16, 0.22), (HALF_HULL_WIDTH + 0.025, 1.56, 2.08), steel, hull)
            # Rear roof rail guards
            for sign in (-1, 1):
                rod(m, "RoofStowageRail", (sign * 1.24, REFERENCE_ROOF_HEIGHT + 0.14, 0.50), (sign * 1.24, REFERENCE_ROOF_HEIGHT + 0.14, 2.10), 0.012, steel, hull)

    # 7. Rear hydraulic assault ramp (named RearRamp so WreckView drops it open 26 deg on wrecks!)
    ramp_node = m.node("RearRamp", (0.0, 0.72, HULL_REAR_Z + 0.025), hull)
    m.add_box("RearRampPlate", (1.68, 1.06, 0.065), (0.0, 0.52, 0.0), paint_dark, ramp_node, tint=0.92)
    if lod < 2:
        # Built-in personnel access door on left half of ramp with framing, hinges, and lock bar
        m.add_box("RearPersonnelDoorFrame", (0.68, 0.94, 0.024), (-0.34, 0.53, 0.026), steel, ramp_node)
        m.add_box("RearPersonnelDoor", (0.62, 0.88, 0.032), (-0.34, 0.53, 0.036), paint, ramp_node, tint=0.97)
        m.add_box("RearDoorHandle", (0.09, 0.035, 0.055), (-0.09, 0.56, 0.062), steel, ramp_node)
        if lod == 0:
            for dy in (0.28, 0.76):
                m.add_box("RearDoorHinge", (0.055, 0.065, 0.045), (-0.65, dy, 0.052), steel, ramp_node)
            # Ramp reinforcement ribs + bottom hinges + footstep stirrup
            m.add_box("RearDoorStep", (0.26, 0.032, 0.085), (-0.34, 0.06, 0.065), steel, ramp_node)
            m.add_box("RampLatchBar", (0.04, 0.28, 0.035), (-0.08, 0.56, 0.055), steel, ramp_node)
            for rx in (-0.64, 0.0, 0.64):
                m.add_box("RampHinge", (0.10, 0.08, 0.08), (rx, 0.02, 0.035), steel, ramp_node)
            # Rubber shock bumpers flanking the ramp
            for sign in (-1, 1):
                m.add_box("RearBumperPad", (0.09, 0.12, 0.08), (sign * 0.96, 0.72, 0.04), rubber, ramp_node)

    if lod < 2:
        for sign in (-1, 1):
            m.add_box("TailLightHousing", (0.14, 0.10, 0.08), (sign * 1.12, 1.66, HULL_REAR_Z + 0.02), steel, hull)
            m.add_box("TailLightLens", (0.08, 0.05, 0.02), (sign * 1.12, 1.66, HULL_REAR_Z + 0.064), mats["tail_red"], hull)
            m.add_box("RearTowPintle", (0.08, 0.10, 0.12), (sign * 0.92, 1.00, HULL_REAR_Z + 0.05), steel, hull)
        # Dual rear radio whip antennas (rear-left and rear-right mounts)
        m.add_cylinder("AntennaBaseR", 0.036, 0.12, (1.16, REFERENCE_ROOF_HEIGHT + 0.06, 2.22), steel, "y", 8, parent=hull)
        m.add_cylinder("AntennaBaseL", 0.036, 0.12, (-1.16, REFERENCE_ROOF_HEIGHT + 0.06, 2.22), steel, "y", 8, parent=hull)
        if lod == 0:
            m.add_cylinder("WhipAntennaR", 0.007, 1.12, (1.16, REFERENCE_ROOF_HEIGHT + 0.66, 2.22), steel, "y", 6, parent=hull)
            m.add_cylinder("WhipAntennaL", 0.007, 0.92, (-1.16, REFERENCE_ROOF_HEIGHT + 0.56, 2.22), steel, "y", 6, parent=hull)


# ----------------------------------------------------------------------------
# Running Gear (M113 5 dual road wheels, front drive sprocket, rear idler)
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
# Commander Cupola + ACAV Armored Gun Shield (TurretYaw) & M2HB .50 Cal (GunPitch)
# ----------------------------------------------------------------------------


def _tilted_disc_x(m, name, radius, thickness, center, tilt_deg, mat, parent, sides=16, tint=1.0):
    """Solid circular hatch disc tilted about the +X axis (positive tilts top edge toward +Z)."""
    ang = math.radians(tilt_deg)
    ca, sa = math.cos(ang), math.sin(ang)
    cx, cy, cz = center
    half_t = thickness / 2.0
    n_top = (0.0, ca, -sa)
    n_bot = (0.0, -ca, sa)

    def xform(lx, ly, lz):
        return (cx + lx, cy + ly * ca - lz * sa, cz + ly * sa + lz * ca)

    points, normals, indices = [], [], []
    # Top cap
    top_c = len(points)
    points.append(xform(0.0, half_t, 0.0))
    normals.append(n_top)
    for i in range(sides):
        a = i * math.tau / sides
        points.append(xform(radius * math.cos(a), half_t, radius * math.sin(a)))
        normals.append(n_top)
    for i in range(sides):
        indices.extend([top_c, top_c + 1 + ((i + 1) % sides), top_c + 1 + i])
    # Bottom cap
    bot_c = len(points)
    points.append(xform(0.0, -half_t, 0.0))
    normals.append(n_bot)
    for i in range(sides):
        a = i * math.tau / sides
        points.append(xform(radius * math.cos(a), -half_t, radius * math.sin(a)))
        normals.append(n_bot)
    for i in range(sides):
        indices.extend([bot_c, bot_c + 1 + i, bot_c + 1 + ((i + 1) % sides)])
    # Rim
    rim_s = len(points)
    for i in range(sides):
        a = i * math.tau / sides
        nx, nz = math.cos(a), math.sin(a)
        rn = (nx, -nz * sa, nz * ca)
        points.append(xform(radius * nx, half_t, radius * nz))
        normals.append(rn)
        points.append(xform(radius * nx, -half_t, radius * nz))
        normals.append(rn)
    for i in range(sides):
        j = (i + 1) % sides
        a0, a1 = rim_s + 2 * i, rim_s + 2 * i + 1
        b0, b1 = rim_s + 2 * j, rim_s + 2 * j + 1
        indices.extend([a0, b0, b1, a0, b1, a1])
    m.add_mesh_direct(name, points, normals, indices, mat, parent, tint=tint)


def build_cupola_and_m2hb(m, turret, pitch, recoil, mats, lod):
    paint = mats["paint"]
    paint_dark = mats["paint_dark"]
    steel = mats["steel"]
    gunmetal = mats["gunmetal"]
    glass = mats["glass"]
    brass = mats["brass"]

    # 1. Rotating commander cupola ring seated flush on the M113A1 roof
    sides = (20, 12, 8)[lod]
    m.add_cylinder("CupolaBase", 0.44, 0.16, (0.0, 0.08, 0.0), paint_dark, "y", sides, parent=turret)
    m.add_cylinder("CupolaRim", 0.46, 0.05, (0.0, 0.17, 0.0), steel, "y", sides, parent=turret)
    # Dark interior well + open circular commander hatch folded upright behind the cupola ring
    m.add_cylinder("CupolaWell", 0.35, 0.02, (0.0, 0.19, 0.0), mats["cavity"], "y", sides, parent=turret)
    if lod < 2:
        # Propped-open circular commander hatch lid resting back behind the cupola ring
        _tilted_disc_x(m, "CupolaOpenHatch", 0.31, 0.042, (0.0, 0.38, 0.48), 52.0, paint, turret, sides=sides, tint=0.92)
        if lod == 0:
            m.add_box("CupolaHatchHinge", (0.14, 0.06, 0.08), (0.0, 0.21, 0.42), steel, turret)

        # 5 M17 commander periscope housings arranged around cupola ring
        for ang_deg in (-65, -25, 25, 65, 180):
            rad = math.radians(ang_deg)
            px = math.sin(rad) * 0.39
            pz = -math.cos(rad) * 0.39
            m.add_box("CupolaPeriscope", (0.085, 0.085, 0.085), (px, 0.14, pz), steel, turret)
            if lod == 0:
                m.add_box("CupolaPeriscopeGlass", (0.055, 0.040, 0.015), (px, 0.15, pz - math.cos(rad) * 0.042), glass, turret)

    # 2. Iconic Cold War US Army sloped 3-plate ACAV armored gun shield around commander M2HB pintle
    # Front plate angled 12 deg backward with central gun slot + flared 38 deg cheek wings
    tilt = math.radians(12.0)
    f_up = (0.0, math.cos(tilt), math.sin(tilt))
    f_norm = (0.0, -math.sin(tilt), math.cos(tilt))
    obox(m, "AcavShieldLeftFront", (-0.19, 0.41, -0.43), ((1.0, 0.0, 0.0), f_up, f_norm), (0.115, 0.19, 0.014), paint, turret, tint=0.96)
    obox(m, "AcavShieldRightFront", (0.19, 0.41, -0.43), ((1.0, 0.0, 0.0), f_up, f_norm), (0.115, 0.19, 0.014), paint, turret, tint=0.96)
    obox(m, "AcavShieldLowerBridge", (0.0, 0.29, -0.455), ((1.0, 0.0, 0.0), f_up, f_norm), (0.11, 0.075, 0.014), paint_dark, turret, tint=0.92)
    for sign in (-1, 1):
        # Flared wrap-around cheek plates with subtle inward cant
        cx = sign * 0.375
        cz = -0.26
        yaw = sign * math.radians(38.0)
        axis_x = (math.cos(yaw), 0.0, -math.sin(yaw))
        axis_z = (math.sin(yaw), 0.0, math.cos(yaw))
        obox(m, "AcavShieldWing", (cx, 0.40, cz), (axis_x, (0.0, 1.0, 0.0), axis_z), (0.014, 0.185, 0.21), paint, turret, tint=0.92)
        if lod == 0:
            # Corner armor joint reinforcement brace
            m.add_box("AcavCornerBrace", (0.035, 0.34, 0.035), (sign * 0.30, 0.40, -0.42), steel, turret)

    # Pintle mount yoke pedestal supporting GunPitch at TRUNNION_LOCAL = (0.0, 0.49, -0.32)
    m.add_cylinder("PintlePost", 0.036, 0.28, (0.0, 0.35, -0.32), steel, "y", (10, 6, 6)[lod], parent=turret)
    m.add_box("PintleCradle", (0.14, 0.10, 0.18), (0.0, 0.47, -0.32), steel, turret)

    # 3. M2HB .50 cal heavy machine gun (receiver + ammo box under GunPitch, heavy barrel under BarrelRecoil)
    m.add_box("M2Receiver", (0.11, 0.15, 0.46), (0.0, 0.03, 0.0), gunmetal, pitch)
    m.add_box("M2TopCover", (0.098, 0.034, 0.40), (0.0, 0.118, 0.02), steel, pitch)
    if lod < 2:
        # Left-mounted olive-drab 100-round .50 cal steel ammo box + brass feed belt strip
        m.add_box("M2AmmoBox", (0.16, 0.22, 0.28), (-0.158, -0.02, -0.02), paint_dark, pitch, tint=0.88)
        m.add_box("M2AmmoBelt", (0.075, 0.045, 0.14), (-0.072, 0.055, -0.04), brass, pitch)
        # Rear spade grips & buffer backplate
        m.add_box("M2Backplate", (0.12, 0.13, 0.045), (0.0, 0.03, 0.25), steel, pitch)
        if lod == 0:
            for sign in (-1, 1):
                m.add_cylinder("M2SpadeGrip", 0.015, 0.13, (sign * 0.068, 0.03, 0.30), steel, "y", 6, parent=pitch)
            # Flip-up rear anti-aircraft sight post + barrel carry handle
            m.add_box("M2RearSight", (0.044, 0.075, 0.022), (0.0, 0.155, 0.16), steel, pitch)
            rod(m, "M2CarryHandle", (0.0, 0.09, -0.46), (0.055, 0.13, -0.58), 0.010, steel, pitch)

    # Perforated cooling jacket & heavy .50 cal barrel under BarrelRecoil (extends cleanly to MUZZLE_LOCAL_Z = -1.26)
    b_sides = (12, 8, 6)[lod]
    m.add_cylinder("M2BarrelJacket", 0.044, 0.30, (0.0, 0.04, -0.35), steel, "z", b_sides, parent=recoil)
    m.add_cylinder("M2Barrel", 0.024, 0.78, (0.0, 0.04, -0.85), gunmetal, "z", b_sides, parent=recoil)
    if lod == 0:
        m.add_cylinder("M2JacketCollar", 0.049, 0.035, (0.0, 0.04, -0.49), gunmetal, "z", 10, parent=recoil)
        m.add_cylinder("M2MuzzleCollar", 0.030, 0.052, (0.0, 0.04, -1.23), gunmetal, "z", 10, parent=recoil)


# ----------------------------------------------------------------------------
# US Army Cold War PNG Stencil Markings (MarkingAtlas)
# ----------------------------------------------------------------------------


def build_markings(m, hull, ramp_node):
    """Crisp Cold War US Army stencil markings: flank stars, US ARMY, B-24, 3ID-1-15, and yellow MLC 12 plate."""
    atlas = MarkingAtlas(512, 512)
    stencil = (228, 224, 210, 255)
    # 1. White 5-pointed US Army star (hull sides)
    atlas.star((0.0, 0.0, 0.45, 0.45), fill=stencil)
    # 2. Stencil lettering
    atlas.text((0.46, 0.02, 0.98, 0.22), "US ARMY", fill=stencil)
    atlas.text((0.46, 0.24, 0.98, 0.46), "B-24", fill=stencil)
    # 3. Front glacis tactical bumper codes
    atlas.text((0.02, 0.50, 0.48, 0.68), "3ID-1-15", fill=stencil)
    atlas.text((0.52, 0.50, 0.98, 0.68), "HQ-24", fill=stencil)
    # 4. NATO yellow circular MLC 12 bridge weight classification plate
    x0, y0, x1, y1 = atlas._box((0.02, 0.70, 0.34, 0.98))
    pad = (x1 - x0) * 0.04
    atlas.draw.ellipse(
        (x0 + pad, y0 + pad, x1 - pad, y1 - pad),
        fill=(214, 170, 48, 255),
        outline=(24, 24, 22, 255),
        width=max(4, int((x1 - x0) * 0.05)),
    )
    atlas.text((0.06, 0.74, 0.30, 0.94), "12", fill=(22, 22, 20, 255))

    material = decal_material(m, atlas, "M113_Markings")

    # Side wall slope: X goes from 1.34 at Y=1.14 to 1.29 at Y=1.83 -> outward normal tilts slightly +Y
    slope_y = 0.05 / (REFERENCE_ROOF_HEIGHT - 1.14)

    def side_x(y):
        t = (y - 1.14) / (REFERENCE_ROOF_HEIGHT - 1.14)
        return HALF_HULL_WIDTH - 0.05 * t

    for sign in (-1, 1):
        n_side = (float(sign), slope_y, 0.0)
        y_mid = 1.48
        # White US Army star on mid-front hull flank
        add_decal(
            m, "FlankStarDecal", hull,
            (sign * (side_x(y_mid) + 0.010), y_mid, -0.42),
            n_side, (0.0, 1.0, 0.0), (0.38, 0.38), (0.0, 0.0, 0.45, 0.45), material,
        )
        # Tactical company/vehicle code "B-24" on rear-mid hull flank
        add_decal(
            m, "FlankCodeDecal", hull,
            (sign * (side_x(1.50) + 0.010), 1.50, 0.76),
            n_side, (0.0, 1.0, 0.0), (0.54, 0.24), (0.46, 0.24, 0.98, 0.46), material,
        )
        # "US ARMY" stencil forward of star
        add_decal(
            m, "FlankArmyDecal", hull,
            (sign * (side_x(1.48) + 0.010), 1.48, -1.18),
            n_side, (0.0, 1.0, 0.0), (0.56, 0.15), (0.46, 0.02, 0.98, 0.22), material,
        )

    # Rear ramp "B-24" stencil on right half of ramp
    add_decal(
        m, "RearRampCodeDecal", ramp_node,
        (0.42, 0.56, 0.038),
        (0.0, 0.0, 1.0), (0.0, 1.0, 0.0), (0.44, 0.20), (0.46, 0.24, 0.98, 0.46), material,
    )

    # Front nose tactical bumper codes centered on the flat vertical front bumper bar (y=1.055..1.185)
    add_decal(
        m, "FrontLeftCodeDecal", hull,
        (-0.88, 1.12, HULL_FRONT_Z - 0.012),
        (0.0, 0.0, -1.0), (0.0, 1.0, 0.0), (0.34, 0.075), (0.02, 0.50, 0.48, 0.68), material,
    )
    add_decal(
        m, "FrontRightCodeDecal", hull,
        (0.88, 1.12, HULL_FRONT_Z - 0.012),
        (0.0, 0.0, -1.0), (0.0, 1.0, 0.0), (0.28, 0.075), (0.52, 0.50, 0.98, 0.68), material,
    )
    # Yellow NATO MLC 12 bridge weight disc flush on front-right upper glacis, completely above TrimVane
    glacis_dz = -1.42 - (-2.14)
    glacis_dy = REFERENCE_ROOF_HEIGHT - 1.48
    glacis_len = math.hypot(glacis_dz, glacis_dy)
    g_norm = (0.0, glacis_dz / glacis_len, -glacis_dy / glacis_len)
    mlc_t = 0.72
    mlc_z = -2.14 + glacis_dz * mlc_t
    mlc_y = 1.48 + glacis_dy * mlc_t
    add_decal(
        m, "NatoMlc12Decal", hull,
        (0.92, mlc_y + g_norm[1] * 0.018, mlc_z + g_norm[2] * 0.018),
        g_norm, (0.0, 1.0, 0.0), (0.21, 0.21), (0.02, 0.70, 0.34, 0.98), material,
    )


# ----------------------------------------------------------------------------
# Assembly, measurement, and export
# ----------------------------------------------------------------------------


def build_m113a1_lod(lod=0, output_dir=None):
    m = GltfModel(f"M113A1_LOD{lod}")
    m.data["asset"]["generator"] = "Dead Ground M113A1 APC model authoring"
    mats = materials(m)

    hull = m.node("Hull")
    left = m.node("LeftTrack")
    right = m.node("RightTrack")
    turret = m.node("TurretYaw", TURRET_POS)
    pitch = m.node("GunPitch", TRUNNION_LOCAL, turret)
    recoil = m.node("BarrelRecoil", parent=pitch)
    m.node("Muzzle", (0.0, 0.04, MUZZLE_LOCAL_Z), recoil)

    build_hull(m, hull, mats, lod)
    build_running_gear(m, left, -1, mats, lod)
    build_running_gear(m, right, 1, mats, lod)
    build_cupola_and_m2hb(m, turret, pitch, recoil, mats, lod)

    bake_vertex_shading(m, gear_nodes=("LeftTrack", "RightTrack"), max_edge=(0.48, None, None)[lod])
    emit_motion_parts(m)
    if lod < 2:
        ramp_idx = next(i for i, n in enumerate(m.data["nodes"]) if n["name"] == "RearRamp")
        build_markings(m, hull, ramp_idx)

    out_dir = Path(output_dir) if output_dir else DEFAULT_OUTPUT_DIR
    out_dir.mkdir(parents=True, exist_ok=True)
    name = "m113a1.glb" if lod == 0 else f"m113a1_lod{lod}.glb"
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
    lods = [build_m113a1_lod(lod, out_dir) for lod in range(3)]
    bounds = measure_glb(out_dir / "m113a1.glb")
    lo, hi = bounds["min"], bounds["max"]
    trunnion_world = [round(TURRET_POS[i] + TRUNNION_LOCAL[i], 4) for i in range(3)]

    manifest = {
        "asset": "US Army M113A1 Armored Personnel Carrier (with ACAV gun shield and M2HB .50 cal HMG)",
        "configuration": "Cold War US Army amphibious tracked APC in 4-color MERDC camouflage with 5 dual road wheels per side, stowed front trim vane, driver cupola, rear rectangular troop hatch, rear hydraulic ramp with personnel door, external stowage, rotating commander cupola with ACAV shield, and pintle-mounted M2HB .50 cal HMG",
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
            "hull_roof_height_meters": REFERENCE_ROOF_HEIGHT,
            "combat_height_meters": REFERENCE_COMBAT_HEIGHT,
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
            "TurretYaw": {"role": "commander cupola and ACAV shield 360 deg yaw", "parent": "root", "local_position": list(TURRET_POS), "axis": "+Y"},
            "GunPitch": {"role": "M2HB .50 cal elevation", "parent": "TurretYaw", "local_position": list(TRUNNION_LOCAL), "world_position": trunnion_world, "axis": "+X", "limits_deg": [ELEVATION_MIN_DEG, ELEVATION_MAX_DEG]},
            "BarrelRecoil": {"role": "M2HB barrel recoil translation", "parent": "GunPitch", "local_position": [0.0, 0.0, 0.0], "axis": "+Z"},
            "Muzzle": {"role": "M2HB muzzle flash and shot origin", "parent": "BarrelRecoil", "local_position": [0.0, 0.04, MUZZLE_LOCAL_Z]},
            "RearRamp": {"role": "rear hydraulic troop ramp (drops open on wrecks)", "parent": "Hull"},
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
    parser = argparse.ArgumentParser(description="Build procedural US Army M113A1 APC 3-LOD GLB models.")
    parser.add_argument("--output-dir", default=str(DEFAULT_OUTPUT_DIR), help="Output directory for GLBs and manifest.")
    args = parser.parse_args()
    manifest = generate_all(args.output_dir)
    for lod in manifest["lods"]:
        print(f"{lod['file']}: {lod['triangles']} triangles (budget {lod['triangle_budget']}), {lod['mesh_parts']} parts, {lod['bytes']} bytes")
    print("measured:", json.dumps(manifest["measured"]))
    print("track_wrap_meters:", manifest["track_wrap_meters"])


if __name__ == "__main__":
    main()
