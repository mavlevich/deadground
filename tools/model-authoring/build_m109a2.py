"""Procedural M109A2 155 mm self-propelled howitzer (US Army Cold War artillery).

Three explicit LODs with animated 7-road-wheel tracked running gear, forward right
engine louver deck and forward left driver cupola, folded front barrel travel lock,
twin rear hydraulic recoil spades, iconic rear-shifted tall faceted aluminum turret
with extended M109A2 bustle rack and commander M2HB .50 cal pintle machine gun, -3 to
+75 degree gun elevation cradle with twin external hydraulic recoil cylinders, and long
155 mm M185 L/39 barrel with bore evacuator and sculpted double-baffle muzzle brake
mounted under BarrelRecoil.

Sources (URLs in SOURCES and in the manifest):
- M109A2 155 mm self-propelled howitzer: hull length 6,120 mm, overall length with gun
  forward 9,120 mm, width 3,150 mm, combat height 3,280 mm to commander MG (turret roof
  ~3,040 mm), ground clearance 450 mm, 7 dual road wheels per side with front drive
  sprockets and no return rollers, twin rear recoil spades, M185 155 mm L/39 cannon
  with fume extractor and heavy double-baffle muzzle brake.

Coordinates: meters, +Y up, -Z forward, +X right, ground plane at Y = 0. Every node has
unit scale and no rotation in the rest pose. Rig nodes match Dead Ground vehicles:
Hull, LeftTrack, RightTrack, TurretYaw, GunPitch, BarrelRecoil, and Muzzle.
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
    tube,
)

DEFAULT_OUTPUT_DIR = _THIS_DIR.parents[1] / "src/Game.Godot/Assets/Vehicles/M109A2"

SOURCES = [
    "https://en.wikipedia.org/wiki/M109_howitzer",
    "https://www.afvdatabase.com/usa/m109a2.html",
    "https://man.fas.org/dod-101/sys/land/m109a2.htm",
]

# ----------------------------------------------------------------------------
# Reference layout in meters (+Y up, -Z forward, +X right, ground at Y = 0)
# ----------------------------------------------------------------------------

REFERENCE_HULL_LENGTH = 6.12
REFERENCE_OVERALL_LENGTH = 9.12             # including long 155 mm M185 L/39 barrel
REFERENCE_WIDTH = 3.15
REFERENCE_HULL_ROOF_HEIGHT = 2.04
REFERENCE_TURRET_ROOF_HEIGHT = 3.02
REFERENCE_CLEARANCE = 0.45

HULL_FRONT_Z = -REFERENCE_HULL_LENGTH / 2.0     # -3.06 m
HULL_REAR_Z = REFERENCE_HULL_LENGTH / 2.0       # +3.06 m
HALF_WIDTH = REFERENCE_WIDTH / 2.0              # 1.575 m
FENDER_Y = 1.24

# M109 running gear: 7 dual road wheels per side, front sprocket, rear idler, no return rollers
TRACK_GAUGE = 2.66
TRACK_WIDTH = 0.38
TRACK_X_CENTER = TRACK_GAUGE / 2.0              # 1.330 m
TRACK_X_INNER = TRACK_X_CENTER - TRACK_WIDTH / 2.0   # 1.140 m
TRACK_X_OUTER = TRACK_X_CENTER + TRACK_WIDTH / 2.0   # 1.520 m
TRACK_THICKNESS = 0.055
TRACK_PAD_HEIGHT = 0.022

ROAD_WHEEL_Z = [-1.98, -1.33, -0.68, -0.03, 0.62, 1.27, 1.92]
ROAD_WHEEL_R = 0.305
ROAD_WHEEL_Y = ROAD_WHEEL_R + TRACK_THICKNESS + TRACK_PAD_HEIGHT  # 0.382 m -> flush on Y = 0.0
SPROCKET = (-2.68, 0.78, 0.275)
IDLER = (2.56, 0.72, 0.250)

# Iconic rear-shifted M109A2 tall aluminum turret & 155 mm M185 L/39 gun
TURRET_POS = (0.0, REFERENCE_HULL_ROOF_HEIGHT, 0.88)
TRUNNION_LOCAL = (0.0, 0.48, -1.16)             # world (0.0, 2.52, -0.28)
BARREL_LENGTH = 5.42                            # breech cradle to muzzle brake tip
MUZZLE_LOCAL_Z = -5.54                          # world Z = -5.82 (~2.76 m past front glacis)

ELEVATION_MIN_DEG = -3.0
ELEVATION_MAX_DEG = 75.0

LOD_BUDGETS = (18500, 5400, 1900)


def materials(m):
    return {
        "paint": m.material("M109_Paint", "50543d", metal=0.08, rough=0.82),
        "paint_dark": m.material("M109_PaintDark", "434733", metal=0.06, rough=0.85),
        "canvas": m.material("M109_Canvas", "4c4e38", metal=0.02, rough=0.94),
        "gunmetal": m.material("M109_Gunmetal", "2c302c", metal=0.58, rough=0.46),
        "rubber": m.material("M109_Rubber", "2d2d29", rough=0.96),
        "track": m.material("M109_TrackSteel", "42423b", metal=0.38, rough=0.78),
        "steel": m.material("M109_DarkSteel", "353831", metal=0.34, rough=0.68),
        "brass": m.material("M109_Brass", "8d7941", metal=0.52, rough=0.48),
        "glass": m.material("M109_Optics", "1f323a", metal=0.18, rough=0.18),
        "cavity": m.material("M109_Cavity", "161712", rough=1.0),
        "soot": m.material("M109_Soot", "23221d", rough=1.0),
        "tail_red": m.material("M109_TailRed", "8e261f", rough=0.30),
        "headlight": m.material("M109_Headlight", "d8d4c2", metal=0.10, rough=0.22),
    }


def _hull_tub_section(wb, yb, wt, yt):
    return [
        (wb, yb),
        (wt, yt),
        (-wt, yt),
        (-wb, yb),
    ]


# ----------------------------------------------------------------------------
# Hull (M109A2 long 7-wheel tracked hull, front engine deck, rear recoil spades)
# ----------------------------------------------------------------------------


def build_hull(m, hull, mats, lod):
    paint = mats["paint"]
    paint_dark = mats["paint_dark"]
    steel = mats["steel"]
    glass = mats["glass"]
    cavity = mats["cavity"]

    # 1. Lower armored hull tub strictly between the tracks (|X| <= 1.08 < TRACK_X_INNER = 1.14)
    loft_sections(
        m,
        "LowerTub",
        [
            (HULL_FRONT_Z + 0.08, _hull_tub_section(1.02, 0.94, 1.06, FENDER_Y)),
            (-2.52, _hull_tub_section(1.04, REFERENCE_CLEARANCE, 1.08, FENDER_Y)),
            (2.58, _hull_tub_section(1.04, REFERENCE_CLEARANCE, 1.08, FENDER_Y)),
            (HULL_REAR_Z - 0.04, _hull_tub_section(1.02, 0.64, 1.06, FENDER_Y)),
        ],
        paint,
        hull,
        tint=0.78,
    )

    # 2. Upper hull superstructure: sloped front glacis, low forward engine/driver deck, elevated rear turret deck
    loft_sections(
        m,
        "UpperHull",
        [
            (HULL_FRONT_Z, hex_section(1.42, 1.22, 1.38, 1.56, 0.04)),
            (-2.18, hex_section(1.52, 1.22, 1.44, 1.94, 0.05)),
            (-0.72, hex_section(1.54, 1.22, 1.46, REFERENCE_HULL_ROOF_HEIGHT, 0.05)),
            (2.98, hex_section(1.54, 1.22, 1.46, REFERENCE_HULL_ROOF_HEIGHT, 0.05)),
            (HULL_REAR_Z, hex_section(1.48, 1.24, 1.42, 1.98, 0.04)),
        ],
        paint,
        hull,
        tint=0.96,
    )

    # 3. Full-length track fenders, side skirts, front/rear mudflaps, and forward hull stowage bins
    for sign in (-1, 1):
        fx = sign * TRACK_X_CENTER
        m.add_box("TrackFender", (0.44, 0.055, 6.02), (fx, FENDER_Y + 0.02, 0.0), paint, hull, tint=0.94)
        m.add_box("TrackSkirt", (0.045, 0.21, 5.76), (sign * (HALF_WIDTH - 0.025), 1.12, 0.02), paint_dark, hull, tint=0.90)
        if lod < 2:
            m.add_box("HullStowageBin", (0.20, 0.28, 1.45), (sign * 1.45, 1.46, -0.78), paint_dark, hull, tint=0.92)
            for z0, z1, y1 in [(-2.96, -3.08, 0.94), (2.94, 3.08, 0.92)]:
                mid_z = (z0 + z1) / 2.0
                mid_y = (1.18 + y1) / 2.0
                seg_len = math.hypot(z1 - z0, y1 - 1.18)
                tangent = (0.0, (y1 - 1.18) / seg_len, (z1 - z0) / seg_len)
                normal = (0.0, -tangent[2], tangent[1])
                obox(
                    m,
                    "MudFlap",
                    (fx, mid_y, mid_z),
                    ((1.0, 0.0, 0.0), normal, tangent),
                    (0.21, 0.016, seg_len / 2.0),
                    mats["rubber"],
                    hull,
                )

    # 4. Forward-right engine compartment louver deck + side exhaust muffler (classic M109 powerpack layout)
    m.add_box("EngineGrilleFrame", (0.98, 0.05, 1.18), (0.52, 1.98, -1.56), steel, hull)
    if lod == 0:
        m.add_box("EngineGrilleCavity", (0.88, 0.025, 1.08), (0.52, 2.00, -1.56), cavity, hull)
        for i in range(7):
            m.add_box("EngineLouver", (0.86, 0.024, 0.055), (0.52, 2.012, -2.00 + i * 0.148), paint_dark, hull, tint=0.86)
        m.add_box("ExhaustShroud", (0.20, 0.18, 0.92), (1.42, 1.72, -1.68), steel, hull)
        m.add_box("ExhaustSoot", (0.24, 0.01, 0.72), (1.36, 1.82, -1.48), mats["soot"], hull)

    # 5. Forward-left driver's station: armored hatch + 3 periscopes
    drv_x, drv_z = -0.68, -1.58
    m.add_box("DriverPad", (0.80, 0.08, 0.80), (drv_x, 1.99, drv_z), paint, hull, tint=0.94)
    m.add_cylinder("DriverHatch", 0.29, 0.06, (drv_x, 2.05, drv_z), paint_dark, "y", (16, 10, 6)[lod], parent=hull)
    if lod < 2:
        for px, pz in [(-0.20, -0.34), (0.0, -0.38), (0.20, -0.34)]:
            m.add_box("DriverPeriscope", (0.11, 0.09, 0.09), (drv_x + px, 2.07, drv_z + pz), steel, hull)
            if lod == 0:
                m.add_box("DriverGlass", (0.08, 0.045, 0.016), (drv_x + px, 2.08, drv_z + pz - 0.046), glass, hull)

    # 6. Folded A-frame 155 mm barrel travel lock on front glacis
    if lod < 2:
        for sign in (-1, 1):
            rod(m, "TravelLockStrut", (sign * 0.34, 1.62, -2.66), (sign * 0.10, 1.96, -2.14), 0.032, steel, hull)
        m.add_box("TravelLockClamp", (0.30, 0.11, 0.14), (0.0, 1.97, -2.12), steel, hull)

    # 7. Headlights with brush cages + front tow shackles
    for sign in (-1, 1):
        m.add_box("FrontTowShackle", (0.09, 0.11, 0.14), (sign * 0.72, 1.14, HULL_FRONT_Z - 0.05), steel, hull)
        if lod < 2:
            hl_x, hl_y, hl_z = sign * 1.14, 1.48, -2.92
            m.add_box("HeadlightHousing", (0.18, 0.15, 0.14), (hl_x, hl_y, hl_z), steel, hull)
            m.add_disc("HeadlightLens", 0.058, (hl_x, hl_y, hl_z - 0.073), mats["headlight"], "z", 10, hull, -1.0)
            if lod == 0:
                rod(m, "HeadlightGuard", (hl_x - 0.10, hl_y - 0.09, hl_z + 0.05), (hl_x - 0.10, hl_y + 0.10, hl_z - 0.09), 0.008, steel, hull)
                rod(m, "HeadlightGuard", (hl_x + 0.10, hl_y - 0.09, hl_z + 0.05), (hl_x + 0.10, hl_y + 0.10, hl_z - 0.09), 0.008, steel, hull)
                rod(m, "HeadlightGuard", (hl_x - 0.10, hl_y + 0.10, hl_z - 0.09), (hl_x + 0.10, hl_y + 0.10, hl_z - 0.09), 0.008, steel, hull)

    # 8. Rear hull double ammunition-loading doors + taillights + twin iconic hydraulic recoil spades
    m.add_box("RearAmmoDoors", (1.36, 0.84, 0.06), (0.0, 1.54, HULL_REAR_Z + 0.025), paint_dark, hull, tint=0.92)
    if lod == 0:
        m.add_box("RearDoorSeam", (0.028, 0.82, 0.025), (0.0, 1.54, HULL_REAR_Z + 0.06), cavity, hull)
        for sign in (-1, 1):
            m.add_box("TailLightHousing", (0.14, 0.10, 0.08), (sign * 1.32, 1.72, HULL_REAR_Z + 0.02), steel, hull)
            m.add_box("TailLightLens", (0.09, 0.05, 0.02), (sign * 1.32, 1.72, HULL_REAR_Z + 0.062), mats["tail_red"], hull)

    # Twin rear hydraulic recoil spades (signature M109 rear silhouette)
    for sign in (-1, 1):
        sx = sign * 1.08
        m.add_box("RecoilSpadeBody", (0.54, 0.68, 0.16), (sx, 1.08, HULL_REAR_Z + 0.16), steel, hull, tint=0.92)
        m.add_box("RecoilSpadeBlade", (0.58, 0.22, 0.22), (sx, 0.68, HULL_REAR_Z + 0.22), mats["track"], hull)
        if lod < 2:
            rod(m, "RecoilSpadeStrut", (sx, 1.48, HULL_REAR_Z + 0.02), (sx, 1.12, HULL_REAR_Z + 0.18), 0.044, mats["gunmetal"], hull)


# ----------------------------------------------------------------------------
# Running Gear (M109 7 dual road wheels per side, front sprocket, rear idler)
# ----------------------------------------------------------------------------


def road_wheel(m, sign, z, sides, mats, parent, lod):
    x = sign * TRACK_X_CENTER
    y = ROAD_WHEEL_Y
    r = ROAD_WHEEL_R
    m.add_cylinder("RoadWheelTire", r, 0.34, (x, y, z), mats["rubber"], "x", sides, parent=parent, caps="none")
    face_x = x + sign * 0.172
    m.add_disc("RoadWheelWall", r, (face_x, y, z), mats["rubber"], "x", sides, parent, float(sign))
    m.add_disc("RoadWheelRim", r * 0.78, (face_x + sign * 0.004, y, z), mats["paint"], "x", sides, parent, float(sign))
    if lod < 2:
        m.add_cylinder("RoadWheelHub", r * 0.32, 0.06, (face_x + sign * 0.026, y, z), mats["paint_dark"], "x", 10 if lod == 0 else 6, parent=parent, caps="pos" if sign > 0 else "neg")
    if lod == 0:
        for i in range(6):
            a = i * math.tau / 6
            m.add_disc(
                "RoadWheelBolt",
                0.014,
                (face_x + sign * 0.014, y + r * 0.48 * math.sin(a), z + r * 0.48 * math.cos(a)),
                mats["steel"],
                "x",
                6,
                parent,
                float(sign),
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
        m.add_cylinder("IdlerHub", r * 0.30, 0.06, (x + sign * 0.175, y, z), mats["steel"], "x", 10, parent=parent, caps="pos" if sign > 0 else "neg")


def build_running_gear(m, side, sign, mats, lod):
    sides = (14, 10, 6)[lod]
    wheels = [(z, ROAD_WHEEL_Y, ROAD_WHEEL_R) for z in ROAD_WHEEL_Z]
    path = track_path(wheels, wheels, SPROCKET, IDLER, (10, 6, 4)[lod], sag=0.022 if lod < 2 else 0.0)
    if lod == 0:
        track_links(
            m,
            sign,
            side,
            path,
            TRACK_X_INNER,
            TRACK_X_OUTER,
            TRACK_THICKNESS,
            0.148,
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
# Iconic Rear-Shifted Tall Boxy M109A2 Aluminum Turret (TurretYaw)
# ----------------------------------------------------------------------------


def build_turret(m, turret, mats, lod):
    paint = mats["paint"]
    paint_dark = mats["paint_dark"]
    steel = mats["steel"]
    gunmetal = mats["gunmetal"]
    glass = mats["glass"]

    # 1. Turret ring collar
    m.add_cylinder("TurretRing", 1.18, 0.08, (0.0, 0.02, 0.0), paint_dark, "y", (22, 12, 8)[lod], parent=turret)

    # 2. Iconic tall, wide, faceted M109A2 fighting compartment + extended rear bustle ammunition rack
    loft_sections(
        m,
        "TurretBody",
        [
            (-1.18, hex_section(0.96, 0.04, 0.86, 0.94, 0.08)),
            (-0.60, hex_section(1.44, 0.03, 1.32, 0.98, 0.08)),
            (1.22, hex_section(1.44, 0.03, 1.32, 0.98, 0.08)),
            (1.50, hex_section(1.36, 0.22, 1.24, 0.98, 0.08)),
            (2.14, hex_section(1.26, 0.28, 1.16, 0.94, 0.06)),
        ],
        paint,
        turret,
        tint=0.96,
    )

    # 3. Side crew access doors, bustle stowage baskets, rear rack, and rolled canvas tarp
    if lod < 2:
        for sign in (-1, 1):
            m.add_box("TurretSideDoor", (0.05, 0.64, 0.72), (sign * 1.44, 0.48, 0.24), paint_dark, turret, tint=0.92)
            m.add_box("BustleBasket", (0.18, 0.34, 0.82), (sign * 1.38, 0.62, 1.62), paint_dark, turret, tint=0.88)
            if lod == 0:
                rod(m, "TurretGrabRail", (sign * 1.44, 0.84, -0.45), (sign * 1.44, 0.84, 1.05), 0.014, steel, turret)

        # Rear bustle external rack + rolled olive drab canvas tarp
        m.add_box("RearBustleRack", (2.14, 0.30, 0.24), (0.0, 0.56, 2.24), paint_dark, turret, tint=0.90)
        m.add_cylinder("CanvasTarpRoll", 0.145, 1.84, (0.0, 0.82, 2.20), mats["canvas"], "x", (12, 8, 6)[lod], parent=turret)

    # 4. Gunner's panoramic sight hood (front-left roof)
    m.add_box("PanoramicSight", (0.32, 0.24, 0.32), (-0.74, 1.08, -0.56), paint_dark, turret, tint=0.92)
    if lod < 2:
        m.add_box("PanoramicSightLens", (0.18, 0.10, 0.03), (-0.74, 1.13, -0.73), glass, turret)

    # 5. Commander's circular cupola (right roof) + pintle-mounted M2HB .50 cal HMG
    cup_x, cup_y, cup_z = 0.66, 0.98, -0.08
    m.add_cylinder("CommanderCupola", 0.42, 0.22, (cup_x, cup_y + 0.11, cup_z), paint_dark, "y", (16, 10, 6)[lod], parent=turret)
    m.add_cylinder("CommanderHatch", 0.35, 0.05, (cup_x, cup_y + 0.24, cup_z), paint, "y", (14, 8, 6)[lod], parent=turret)
    if lod < 2:
        mg_x, mg_y, mg_z = cup_x + 0.06, cup_y + 0.44, cup_z - 0.24
        rod(m, "M2PintlePost", (mg_x, cup_y + 0.22, mg_z), (mg_x, mg_y, mg_z), 0.030, steel, turret)
        m.add_box("M2Receiver", (0.10, 0.13, 0.46), (mg_x, mg_y, mg_z - 0.10), gunmetal, turret)
        m.add_cylinder("M2Barrel", 0.023, 0.82, (mg_x, mg_y + 0.01, mg_z - 0.72), gunmetal, "z", (8, 6, 4)[lod], parent=turret)
        m.add_box("M2AmmoBox", (0.14, 0.18, 0.24), (mg_x - 0.14, mg_y - 0.03, mg_z - 0.08), paint_dark, turret, tint=0.90)

    # 6. Twin rear whip radio antennas
    if lod < 2:
        for sign in (-1, 1):
            ax, az = sign * 1.10, 1.72
            m.add_cylinder("AntennaBase", 0.042, 0.16, (ax, 1.04, az), mats["rubber"], "y", 8, parent=turret)
            if lod == 0:
                rod(m, "AntennaWhip", (ax, 1.12, az), (ax + sign * 0.05, 2.38, az + 0.14), 0.009, steel, turret)


# ----------------------------------------------------------------------------
# 155 mm M185 L/39 Howitzer (GunPitch -> BarrelRecoil -> Muzzle)
# ----------------------------------------------------------------------------


def build_howitzer_cannon(m, pitch, recoil, mats, lod):
    paint = mats["paint"]
    paint_dark = mats["paint_dark"]
    steel = mats["steel"]
    gunmetal = mats["gunmetal"]
    cavity = mats["cavity"]
    sides = (16, 10, 6)[lod]

    # 1. Non-recoiling elevation cradle, armored mantlet, and iconic M109 twin upper recoil/recuperator cylinders
    m.add_box("GunMantlet", (0.98, 0.62, 0.68), (0.0, 0.0, -0.20), paint, pitch, tint=0.94)
    m.add_box("GunCradleSleigh", (0.56, 0.28, 1.32), (0.0, -0.14, -0.78), paint_dark, pitch, tint=0.90)

    for sign in (-1, 1):
        # Twin upper hydraulic recoil / recuperator cylinders (unmistakable M109 signature!)
        m.add_cylinder("RecoilCylinder", 0.110, 1.66, (sign * 0.25, 0.27, -0.84), paint_dark, "z", sides, parent=pitch)
        m.add_cylinder("RecoilCylinderCap", 0.122, 0.14, (sign * 0.25, 0.27, -1.72), steel, "z", sides, parent=pitch)
        if lod == 0:
            m.add_cylinder("Equilibrator", 0.070, 0.96, (sign * 0.42, -0.02, -0.44), steel, "z", 10, parent=pitch)

    # 2. Recoiling 155 mm M185 L/39 barrel assembly (under BarrelRecoil -> kicks +Z on firing!)
    # Smooth stepped lathe profile from heavy breech sleeve -> mid tube -> bore evacuator -> forward chase
    barrel_rings = [
        (0.08, 0.168),
        (-1.74, 0.148),
        (-1.78, 0.140),
        (-3.08, 0.126),
        (-3.24, 0.174),   # bore evacuator rear cone
        (-3.96, 0.174),   # bore evacuator body
        (-4.10, 0.118),   # bore evacuator front cone
        (-4.96, 0.106),   # forward chase to muzzle brake collar
    ]
    tube(m, "HowitzerBarrel", barrel_rings, sides, paint, recoil, tint=0.95)
    # Dark machined collar bands framing the bore evacuator
    m.add_cylinder("EvacuatorRearBand", 0.176, 0.055, (0.0, 0.0, -3.27), paint_dark, "z", sides, parent=recoil)
    m.add_cylinder("EvacuatorFrontBand", 0.176, 0.055, (0.0, 0.0, -3.93), paint_dark, "z", sides, parent=recoil)

    # 3. Massive sculpted twin-baffle double-chamber 155 mm muzzle brake!
    m.add_cylinder("MuzzleBrakeCollar", 0.138, 0.14, (0.0, 0.0, -5.00), steel, "z", sides, parent=recoil)
    # Top and bottom heavy armored baffle plates
    m.add_box("MuzzleBrakeTop", (0.46, 0.055, 0.50), (0.0, 0.135, -5.30), gunmetal, recoil)
    m.add_box("MuzzleBrakeBottom", (0.46, 0.055, 0.50), (0.0, -0.135, -5.30), gunmetal, recoil)
    # Three vertical baffle webs (rear, center divider, front face) framing twin open lateral blast ports!
    m.add_box("MuzzleBrakeRearWeb", (0.44, 0.25, 0.075), (0.0, 0.0, -5.08), gunmetal, recoil)
    m.add_box("MuzzleBrakeMidWeb", (0.46, 0.25, 0.075), (0.0, 0.0, -5.30), gunmetal, recoil)
    m.add_box("MuzzleBrakeFrontWeb", (0.46, 0.25, 0.075), (0.0, 0.0, -5.51), gunmetal, recoil)
    # Deep recessed inner bore blast chamber & dark soot muzzle opening
    m.add_box("MuzzleBrakeCavity", (0.28, 0.19, 0.42), (0.0, 0.0, -5.30), cavity, recoil)
    m.add_disc("MuzzleBore", 0.082, (0.0, 0.0, MUZZLE_LOCAL_Z - 0.010), mats["soot"], "z", sides, recoil, -1.0)


# ----------------------------------------------------------------------------
# US Army Tactical Markings (white star + battery code "B12" on turret sides)
# ----------------------------------------------------------------------------


def build_markings(m, turret):
    atlas = MarkingAtlas(512, 256)
    atlas.star((0.0, 0.0, 0.5, 1.0), fill=(236, 234, 222, 255))
    atlas.text((0.5, 0.18, 1.0, 0.82), "B12", fill=(236, 234, 222, 255))
    material = decal_material(m, atlas, "M109_Markings")

    # Crisp flat vertical side cheeks on the tall M109A2 aluminum turret
    for sign in (-1, 1):
        normal = (float(sign), 0.0, 0.0)
        up = (0.0, 1.0, 0.0)
        x_side = sign * 1.448
        y_mid = 0.52
        add_decal(m, "MarkingStar", turret, (x_side, y_mid, -0.32), normal, up, (0.44, 0.44), (0.0, 0.0, 0.5, 1.0), material)
        add_decal(m, "MarkingCode", turret, (x_side, y_mid, 0.88), normal, up, (0.64, 0.34), (0.5, 0.0, 1.0, 1.0), material)


# ----------------------------------------------------------------------------
# Assembly, measurement, and manifest export
# ----------------------------------------------------------------------------


def build_m109a2_lod(lod=0, output_dir=None):
    m = GltfModel(f"M109A2_LOD{lod}")
    m.data["asset"]["generator"] = "Dead Ground M109A2 model authoring"
    mats = materials(m)

    hull = m.node("Hull")
    left = m.node("LeftTrack")
    right = m.node("RightTrack")
    turret = m.node("TurretYaw", TURRET_POS)
    pitch = m.node("GunPitch", TRUNNION_LOCAL, turret)
    recoil = m.node("BarrelRecoil", parent=pitch)
    m.node("Muzzle", (0.0, 0.0, MUZZLE_LOCAL_Z), recoil)

    build_hull(m, hull, mats, lod)
    build_running_gear(m, left, -1, mats, lod)
    build_running_gear(m, right, 1, mats, lod)
    build_turret(m, turret, mats, lod)
    build_howitzer_cannon(m, pitch, recoil, mats, lod)

    bake_vertex_shading(m, gear_nodes=("LeftTrack", "RightTrack"), max_edge=(0.45, 0.88, None)[lod])
    emit_motion_parts(m)
    if lod < 2:
        build_markings(m, turret)

    out_dir = Path(output_dir) if output_dir else DEFAULT_OUTPUT_DIR
    out_dir.mkdir(parents=True, exist_ok=True)
    name = "m109a2.glb" if lod == 0 else f"m109a2_lod{lod}.glb"
    stats = m.save(out_dir / name)
    stats["lod"] = lod
    stats["triangle_budget"] = LOD_BUDGETS[lod]
    if getattr(m, "track_pattern_cycle", None):
        stats["track_pattern_cycle"] = m.track_pattern_cycle
    stats["role"] = ("close", "rts", "distant")[lod]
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
    lods = [build_m109a2_lod(lod, out_dir) for lod in range(3)]
    bounds = measure_glb(out_dir / "m109a2.glb")
    lo, hi = bounds["min"], bounds["max"]
    trunnion_world = [round(TURRET_POS[i] + TRUNNION_LOCAL[i], 4) for i in range(3)]

    manifest = {
        "asset": "M109A2 155 mm Self-Propelled Howitzer (M185 L/39 gun with double-baffle muzzle brake)",
        "configuration": "Combat-ready Cold War US Army 155 mm self-propelled howitzer with 7-road-wheel tracked chassis, twin rear recoil spades, rear-shifted aluminum turret with extended bustle rack, commander M2HB .50 cal pintle MG, and M185 155 mm howitzer",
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
            "hull_length_meters": REFERENCE_HULL_LENGTH,
            "overall_length_meters": REFERENCE_OVERALL_LENGTH,
            "overall_width_meters": REFERENCE_WIDTH,
            "hull_roof_height_meters": REFERENCE_HULL_ROOF_HEIGHT,
            "turret_roof_height_meters": REFERENCE_TURRET_ROOF_HEIGHT,
            "ground_clearance_meters": REFERENCE_CLEARANCE,
            "track_gauge_meters": TRACK_GAUGE,
            "track_width_meters": TRACK_WIDTH,
            "road_wheels_per_side": len(ROAD_WHEEL_Z),
            "barrel_length_meters": BARREL_LENGTH,
        },
        "measured": {
            "bounds_min": lo,
            "bounds_max": hi,
            "overall_length_meters": round(hi[2] - lo[2], 4),
            "overall_width_meters": round(hi[0] - lo[0], 4),
            "combat_rest_height_meters": round(hi[1], 4),
            "lowest_point_meters": round(lo[1], 4),
        },
        "rig": {
            "TurretYaw": {
                "role": "M109A2 rear-shifted aluminum howitzer turret",
                "position": list(TURRET_POS),
                "axis": "+Y",
                "rotation_y_range_degrees": [-180.0, 180.0],
                "continuous_traverse": True,
                "note": "positive rotation about +Y turns the turret to the left",
            },
            "GunPitch": {
                "role": "155 mm M185 howitzer elevation cradle and external recoil cylinders",
                "parent": "TurretYaw",
                "local_position": list(TRUNNION_LOCAL),
                "rest_world_position": trunnion_world,
                "axis": "+X",
                "rotation_x_range_degrees": [ELEVATION_MIN_DEG, ELEVATION_MAX_DEG],
                "note": "positive rotation about +X elevates the 155 mm howitzer skyward",
            },
            "BarrelRecoil": {
                "role": "155 mm M185 L/39 barrel, bore evacuator, and double-baffle muzzle brake",
                "parent": "GunPitch",
                "local_position": [0.0, 0.0, 0.0],
                "axis": "+Z",
                "note": "translates +Z along the elevated bore axis during heavy 155 mm recoil",
            },
            "Muzzle": {
                "parent": "BarrelRecoil",
                "role": "155 mm muzzle flash, lateral muzzle-brake jets, and ballistic shell origin",
                "local_position": [0.0, 0.0, round(MUZZLE_LOCAL_Z, 4)],
            },
            "tracks": {
                "left_parent": "LeftTrack",
                "right_parent": "RightTrack",
                "motion_mesh_pattern": "*_Motion_*",
            },
        },
        "lods": lods,
        "track_gauge_meters": TRACK_GAUGE,
        "track_wrap_meters": track_wrap_period(lods[0]["track_pattern_cycle"], ROAD_WHEEL_R),
    }
    (out_dir / "manifest.json").write_text(json.dumps(manifest, indent=2) + "\n")
    return manifest


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--output-dir", type=Path, default=None)
    args = parser.parse_args()
    result = generate_all(args.output_dir)
    for item in result["lods"]:
        print(
            f"{item['file']}: {item['triangles']} triangles (budget {item['triangle_budget']}), "
            f"{item['mesh_parts']} parts, {item['bytes']} bytes"
        )
    print("measured:", json.dumps(result["measured"]))
