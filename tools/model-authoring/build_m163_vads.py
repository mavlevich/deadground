"""Procedural M163 VADS (M741 / M113A1 carrier + M168 20 mm 6-barrel Vulcan Gatling) SPAAG.

Three explicit LODs with animated M113 5-wheel tracked running gear, iconic M741 side
flotation pods, 360-degree open-top Vulcan turret with right-mounted AN/VPS-2 range-only
radar radome, -5 to +80 degree gun elevation, and a rotating 6-barrel M168 cluster under
a dedicated BarrelSpin node.

Sources (URLs in SOURCES and in the manifest):
- M163 VADS / M741 tracked carrier (M113A1 family): hull length 4,860 mm, width 2,850 mm
  with flotation pods (base hull 2,680 mm), hull roof height 1,830 mm, combat height
  2,730 mm to turret top, ground clearance 410 mm, track gauge 2,160 mm, track width 380 mm,
  5 dual road wheels per side with front drive sprockets and no return rollers.
- M168 20 mm 6-barrel rotary cannon: 360-degree continuous electric traverse, -5 to +80
  degree elevation, 1.52 m barrel length, paired barrel clamps, and side-mounted AN/VPS-2
  range-only radar housing.

Coordinates: meters, +Y up, -Z forward, +X right, ground plane at Y = 0. Every node has unit
scale and no rotation in the rest pose. Rig nodes match Dead Ground vehicles: Hull, LeftTrack,
RightTrack, TurretYaw, GunPitch, BarrelSpin, and Muzzle.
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

DEFAULT_OUTPUT_DIR = _THIS_DIR.parents[1] / "src/Game.Godot/Assets/Vehicles/M163Vads"

SOURCES = [
    "https://en.wikipedia.org/wiki/M163_VADS",
    "https://en.wikipedia.org/wiki/M113_armored_personnel_carrier",
    "https://en.wikipedia.org/wiki/M61_Vulcan",
    "https://www.afvdatabase.com/usa/m163vulcan.html",
]

# ----------------------------------------------------------------------------
# Reference layout in meters (+Y up, -Z forward, +X right, ground at Y = 0)
# ----------------------------------------------------------------------------

REFERENCE_LENGTH = 4.86
REFERENCE_HULL_WIDTH = 2.68
REFERENCE_WIDTH = 2.85                      # width across M741 side flotation pods
REFERENCE_ROOF_HEIGHT = 1.83
REFERENCE_CLEARANCE = 0.41

HULL_FRONT_Z = -REFERENCE_LENGTH / 2.0      # -2.43 m
HULL_REAR_Z = REFERENCE_LENGTH / 2.0        # +2.43 m
HALF_HULL_WIDTH = REFERENCE_HULL_WIDTH / 2.0  # 1.34 m
FENDER_Y = 1.15

# M113 / M741 running gear: 5 dual road wheels per side, front sprocket, rear idler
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

# Open-top M163 Vulcan turret mounted on rear-central hull roof ring
TURRET_POS = (0.0, REFERENCE_ROOF_HEIGHT, 0.44)
TRUNNION_LOCAL = (0.0, 0.60, -0.10)         # world (0.0, 2.43, 0.34)
BARREL_CLUSTER_LOCAL = (0.0, 0.0, -0.24)    # child of GunPitch, spins around -Z
BARREL_LENGTH = 1.72
BARREL_RING_RADIUS = 0.080
BARREL_RADIUS = 0.022
MUZZLE_Z = BARREL_CLUSTER_LOCAL[2] - BARREL_LENGTH - 0.04  # -2.00 m in GunPitch local

ELEVATION_MIN_DEG = -5.0
ELEVATION_MAX_DEG = 80.0

LOD_BUDGETS = (18000, 5200, 1800)


def materials(m):
    return {
        "paint": m.material("Vads_Paint", "50543d", metal=0.08, rough=0.82),
        "paint_dark": m.material("Vads_PaintDark", "434733", metal=0.06, rough=0.85),
        "radome": m.material("Vads_Radome", "3b4034", metal=0.04, rough=0.72),
        "gunmetal": m.material("Vads_Gunmetal", "4d5350", metal=0.72, rough=0.38),
        "machined": m.material("Vads_MachinedSteel", "737a76", metal=0.78, rough=0.30),
        "rubber": m.material("Vads_Rubber", "2d2d29", rough=0.96),
        "track": m.material("Vads_TrackSteel", "42423b", metal=0.38, rough=0.78),
        "steel": m.material("Vads_DarkSteel", "353831", metal=0.34, rough=0.68),
        "brass": m.material("Vads_Brass", "8d7941", metal=0.52, rough=0.48),
        "glass": m.material("Vads_Optics", "1f323a", metal=0.18, rough=0.18),
        "cavity": m.material("Vads_Cavity", "161712", rough=1.0),
        "soot": m.material("Vads_Soot", "23221d", rough=1.0),
        "tail_red": m.material("Vads_TailRed", "8e261f", rough=0.30),
    }


def _hull_tub_section(wb, yb, wt, yt):
    return [
        (wb, yb),
        (wt, yt),
        (-wt, yt),
        (-wb, yb),
    ]


# ----------------------------------------------------------------------------
# Hull (M741 / M113A1 boxy aluminum hull + signature M163 side flotation pods)
# ----------------------------------------------------------------------------


def build_hull(m, hull, mats, lod):
    paint = mats["paint"]
    paint_dark = mats["paint_dark"]
    steel = mats["steel"]
    glass = mats["glass"]
    cavity = mats["cavity"]

    # 1. Lower M113 armored belly tub strictly between the tracks (|X| <= 0.86 < TRACK_X_INNER=0.89)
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

    # 2. Iconic M113 boxy upper armored superstructure with 45-degree front glacis slope
    loft_sections(
        m,
        "UpperHull",
        [
            (HULL_FRONT_Z, hex_section(1.28, 1.06, 1.24, 1.18, 0.03)),
            (-2.14, hex_section(1.33, 1.14, 1.28, 1.48, 0.03)),
            (-1.42, hex_section(1.33, 1.14, 1.28, REFERENCE_ROOF_HEIGHT, 0.04)),
            (HULL_REAR_Z, hex_section(1.33, 1.14, 1.28, REFERENCE_ROOF_HEIGHT, 0.04)),
        ],
        paint,
        hull,
        tint=0.96,
    )

    # 3. Signature M741 / M163 bolt-on aluminum amphibious flotation pods along both upper hull sides
    for sign in (-1, 1):
        # Upper track rubber skirts / fenders
        m.add_box("TrackShroud", (0.032, 0.20, 4.62), (sign * (HALF_HULL_WIDTH - 0.014), 1.05, -0.02), mats["rubber"], hull)
        # Rectangular tapered side buoyancy pod (extends overall width to 2.85 m)
        pod_x = sign * 1.368
        m.add_box("FlotationPod", (0.115, 0.46, 3.68), (pod_x, 1.46, 0.28), paint_dark, hull, tint=0.94)
        if lod < 2:
            # Beveled forward hydrodynamic nose cap on flotation pod
            m.add_box("FlotationPodNose", (0.095, 0.40, 0.24), (sign * 1.355, 1.46, -1.64), paint_dark, hull, tint=0.88)
            if lod == 0:
                for pz in (-1.15, -0.25, 0.65, 1.55):
                    m.add_box("PodRib", (0.128, 0.48, 0.038), (pod_x, 1.46, pz), paint, hull, tint=0.86)

        # Front and rear angled mudflaps
        for z0, z1, y1 in [(-2.30, -2.42, 0.84), (2.28, 2.42, 0.84)]:
            mid_z = (z0 + z1) / 2.0
            mid_y = (1.10 + y1) / 2.0
            seg_len = math.hypot(z1 - z0, y1 - 1.10)
            tangent = (0.0, (y1 - 1.10) / seg_len, (z1 - z0) / seg_len)
            normal = (0.0, -tangent[2], tangent[1])
            obox(m, "MudFlap", (sign * 1.09, mid_y, mid_z), ((1.0, 0.0, 0.0), normal, tangent), (0.20, 0.015, seg_len / 2.0), mats["rubber"], hull)

    # 4. Front M113 sloped glacis details: stowed trim vane, headlights, engine access panel, tow shackles
    # Glacis slope runs from (-2.14, 1.48) to (-1.42, 1.83)
    glacis_dz = -1.42 - (-2.14)
    glacis_dy = REFERENCE_ROOF_HEIGHT - 1.48
    glacis_len = math.hypot(glacis_dz, glacis_dy)
    g_along = (0.0, glacis_dy / glacis_len, glacis_dz / glacis_len)
    g_norm = (0.0, glacis_dz / glacis_len, -glacis_dy / glacis_len)

    # Stowed folding wave-deflector trim vane lying flat across lower glacis
    vane_z = -2.02
    vane_y = 1.54
    obox(
        m,
        "TrimVane",
        (0.0, vane_y + g_norm[1] * 0.032, vane_z + g_norm[2] * 0.032),
        ((1.0, 0.0, 0.0), g_norm, g_along),
        (1.02, 0.020, 0.24),
        paint_dark,
        hull,
        tint=0.90,
    )
    if lod == 0:
        for sx in (-0.86, 0.0, 0.86):
            obox(
                m,
                "TrimVaneHinge",
                (sx, vane_y + g_norm[1] * 0.048, vane_z + g_norm[2] * 0.048),
                ((1.0, 0.0, 0.0), g_norm, g_along),
                (0.05, 0.025, 0.16),
                steel,
                hull,
            )

    # Right-side engine access hatch & radiator exhaust grille on upper roof deck (classic M113 layout)
    m.add_box("EngineGrilleFrame", (0.78, 0.045, 0.96), (0.56, REFERENCE_ROOF_HEIGHT + 0.02, -0.84), steel, hull)
    if lod == 0:
        m.add_box("EngineGrilleCavity", (0.68, 0.02, 0.86), (0.56, REFERENCE_ROOF_HEIGHT + 0.036, -0.84), cavity, hull)
        for i in range(6):
            m.add_box("EngineLouver", (0.66, 0.022, 0.05), (0.56, REFERENCE_ROOF_HEIGHT + 0.044, -1.20 + i * 0.145), paint, hull, tint=0.84)
    # Right-side angled exhaust stack beside engine deck
    m.add_box("ExhaustBox", (0.20, 0.14, 0.56), (1.08, REFERENCE_ROOF_HEIGHT + 0.07, -0.78), steel, hull)
    if lod < 2:
        m.add_box("ExhaustSoot", (0.28, 0.008, 0.64), (1.06, REFERENCE_ROOF_HEIGHT + 0.006, -0.58), mats["soot"], hull)

    # Left-front driver's cupola, circular hatch, and 4 M17 periscope hoods
    drv_x, drv_z = -0.62, -0.96
    m.add_cylinder("DriverHatch", 0.29, 0.06, (drv_x, REFERENCE_ROOF_HEIGHT + 0.03, drv_z), paint_dark, "y", (16, 10, 6)[lod], parent=hull)
    if lod < 2:
        for px, pz in [(-0.22, -0.32), (0.0, -0.36), (0.22, -0.32), (-0.34, -0.06)]:
            m.add_box("DriverPeriscope", (0.10, 0.09, 0.08), (drv_x + px, REFERENCE_ROOF_HEIGHT + 0.045, drv_z + pz), steel, hull)
            if lod == 0:
                m.add_box("DriverGlass", (0.075, 0.045, 0.015), (drv_x + px, REFERENCE_ROOF_HEIGHT + 0.055, drv_z + pz - 0.042), glass, hull)

    # Headlights with brush cages + front tow hooks
    for sign in (-1, 1):
        m.add_box("FrontTowHook", (0.08, 0.10, 0.14), (sign * 0.68, 1.06, HULL_FRONT_Z - 0.05), steel, hull)
        if lod < 2:
            hl_x, hl_y, hl_z = sign * 1.02, 1.38, -2.28
            m.add_box("HeadlightHousing", (0.16, 0.14, 0.12), (hl_x, hl_y, hl_z), steel, hull)
            m.add_disc("HeadlightLens", 0.052, (hl_x, hl_y, hl_z - 0.063), glass, "z", 10, hull, -1.0)
            if lod == 0:
                rod(m, "HeadlightGuard", (hl_x - 0.09, hl_y - 0.08, hl_z + 0.04), (hl_x - 0.09, hl_y + 0.09, hl_z - 0.08), 0.008, steel, hull)
                rod(m, "HeadlightGuard", (hl_x + 0.09, hl_y - 0.08, hl_z + 0.04), (hl_x + 0.09, hl_y + 0.09, hl_z - 0.08), 0.008, steel, hull)
                rod(m, "HeadlightGuard", (hl_x - 0.09, hl_y + 0.09, hl_z - 0.08), (hl_x + 0.09, hl_y + 0.09, hl_z - 0.08), 0.008, steel, hull)

    # 5. Rear M113 hydraulic troop ramp with recessed personnel door, hinges, and taillights
    m.add_box("RearRamp", (1.68, 1.06, 0.06), (0.0, 1.24, HULL_REAR_Z + 0.025), paint_dark, hull, tint=0.92)
    if lod < 2:
        # Built-in personnel door on left half of ramp
        m.add_box("RearPersonnelDoor", (0.64, 0.92, 0.03), (-0.34, 1.25, HULL_REAR_Z + 0.055), paint, hull, tint=0.96)
        m.add_box("RearDoorHandle", (0.08, 0.04, 0.05), (-0.08, 1.26, HULL_REAR_Z + 0.08), steel, hull)
        for sign in (-1, 1):
            m.add_box("TailLightHousing", (0.14, 0.10, 0.08), (sign * 1.12, 1.66, HULL_REAR_Z + 0.02), steel, hull)
            m.add_box("TailLightLens", (0.08, 0.05, 0.02), (sign * 1.12, 1.66, HULL_REAR_Z + 0.064), mats["tail_red"], hull)
            m.add_box("RearTowPintle", (0.08, 0.10, 0.12), (sign * 0.92, 1.00, HULL_REAR_Z + 0.05), steel, hull)
        # Rear-right radio whip antenna
        m.add_cylinder("AntennaBase", 0.038, 0.12, (1.16, REFERENCE_ROOF_HEIGHT + 0.06, 2.22), steel, "y", 8, parent=hull)
        if lod == 0:
            m.add_cylinder("WhipAntenna", 0.007, 1.35, (1.16, REFERENCE_ROOF_HEIGHT + 0.78, 2.22), steel, "y", 6, parent=hull)


# ----------------------------------------------------------------------------
# Running Gear (M113 5 dual road wheels, front drive sprocket, rear idler)
# ----------------------------------------------------------------------------


def road_wheel(m, sign, z, sides, mats, parent, lod):
    x = sign * TRACK_X_CENTER
    y = ROAD_WHEEL_Y
    r = ROAD_WHEEL_R
    # Dual-tire M113 aluminum road wheel
    m.add_cylinder("RoadWheelTire", r, 0.34, (x, y, z), mats["rubber"], "x", sides, parent=parent, caps="none")
    face_x = x + sign * 0.172
    m.add_disc("RoadWheelWall", r, (face_x, y, z), mats["rubber"], "x", sides, parent, float(sign))
    m.add_disc("RoadWheelRim", r * 0.80, (face_x + sign * 0.004, y, z), mats["paint"], "x", sides, parent, float(sign))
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
# Open-Top M163 Vulcan Turret (TurretYaw), Cradle (GunPitch), 6-Barrel Cluster (BarrelSpin)
# ----------------------------------------------------------------------------


def build_turret(m, turret, mats, lod):
    paint = mats["paint"]
    paint_dark = mats["paint_dark"]
    steel = mats["steel"]
    radome = mats["radome"]
    glass = mats["glass"]
    cavity = mats["cavity"]

    # 1. Circular turret ring collar seated flush on the M741 roof
    m.add_cylinder("TurretRing", 0.72, 0.14, (0.0, 0.07, 0.0), paint_dark, "y", (24, 14, 8)[lod], parent=turret)
    m.add_cylinder("TurretGearLip", 0.76, 0.045, (0.0, 0.022, 0.0), steel, "y", (24, 14, 8)[lod], parent=turret)

    # 2. Faceted open-top M163 armored turret tub with recessed dark gunner cockpit well
    # Left and right armored side cheeks flanking the central gun trough
    for sign in (-1, 1):
        m.add_box("TurretSideCheek", (0.24, 0.62, 1.18), (sign * 0.44, 0.42, 0.04), paint, turret, tint=0.96)
        # Angled upper armor deflector coaming along top edge of turret tub
        m.add_box("TurretTopLip", (0.28, 0.10, 1.14), (sign * 0.46, 0.76, 0.06), paint_dark, turret, tint=0.92)
    # Rear armored curved bustle enclosing the 1,100-round linkless 20 mm ammunition drum
    loft_sections(
        m,
        "TurretRearBustle",
        [
            (0.32, hex_section(0.56, 0.14, 0.56, 0.76, 0.05)),
            (0.76, hex_section(0.52, 0.16, 0.50, 0.78, 0.05)),
            (0.96, hex_section(0.42, 0.24, 0.40, 0.70, 0.04)),
        ],
        paint,
        turret,
        tint=0.94,
    )
    # Dark shadowed open gunner cockpit interior cavity + gunner headrest/seat back
    m.add_box("CockpitWell", (0.62, 0.16, 0.72), (0.0, 0.20, 0.04), cavity, turret)
    m.add_box("FrontGlacisShield", (0.64, 0.34, 0.16), (0.0, 0.31, -0.46), paint_dark, turret, tint=0.92)
    if lod < 2:
        m.add_box("GunnerSeatBack", (0.34, 0.42, 0.08), (-0.12, 0.46, 0.28), mats["rubber"], turret)
        # Linkless ammo feed drum top inspection hatch on rear bustle
        m.add_cylinder("AmmoDrumCover", 0.30, 0.04, (0.0, 0.80, 0.60), paint_dark, "y", (14, 8, 6)[lod], parent=turret)

    # 3. Trunnion support towers rising on left/right cheeks to carry GunPitch at (0.0, 0.60, -0.10)
    for sign in (-1, 1):
        m.add_box("TrunnionPillar", (0.12, 0.26, 0.28), (sign * 0.28, 0.60, -0.10), steel, turret)
        m.add_cylinder("TrunnionBoss", 0.085, 0.14, (sign * 0.28, 0.60, -0.10), steel, "x", (12, 8, 6)[lod], parent=turret)

    # 4. Iconic right-mounted AN/VPS-2 Range-Only Radar cylindrical radome pod (signature M163 silhouette!)
    rx, ry, rz = 0.74, 0.66, -0.14
    m.add_box("RadarMountArm", (0.28, 0.14, 0.20), (0.58, 0.62, -0.10), steel, turret)
    m.add_cylinder("RadarPodBody", 0.19, 0.42, (rx, ry, rz), paint_dark, "z", (18, 12, 8)[lod], parent=turret)
    # Forward dark domed fiberglass radome nose cone
    m.add_cylinder("RadarRadomeBase", 0.188, 0.09, (rx, ry, rz - 0.245), radome, "z", (18, 12, 8)[lod], parent=turret)
    m.add_cylinder("RadarRadomeTip", 0.145, 0.08, (rx, ry, rz - 0.320), radome, "z", (16, 10, 6)[lod], parent=turret)
    if lod < 2:
        m.add_disc("RadarRadomeFace", 0.105, (rx, ry, rz - 0.362), radome, "z", (14, 8, 6)[lod], turret, -1.0)
        m.add_box("RadarElectronicsBox", (0.20, 0.24, 0.26), (rx, ry - 0.24, rz + 0.06), paint_dark, turret, tint=0.88)

    # 5. Left-side M61 lead-computing gyroscopic sight hood & reflector glass
    sx, sy, sz = -0.34, 0.90, -0.14
    m.add_box("SightMount", (0.10, 0.18, 0.12), (sx, sy - 0.12, sz + 0.02), steel, turret)
    m.add_box("SightHood", (0.18, 0.14, 0.22), (sx, sy, sz), steel, turret)
    if lod < 2:
        m.add_box("SightLens", (0.12, 0.09, 0.02), (sx, sy, sz - 0.112), glass, turret)

    # 6. Rear turret bustle stowage rack and grab rails
    if lod == 0:
        for sign in (-1, 1):
            rod(m, "TurretGrabRail", (sign * 0.58, 0.72, -0.42), (sign * 0.58, 0.72, 0.42), 0.011, steel, turret)
        m.add_box("TurretBustleRack", (0.64, 0.16, 0.14), (0.0, 0.56, 1.02), steel, turret)


def build_vulcan_cannon(m, pitch, barrel_spin, mats, lod):
    gunmetal = mats["gunmetal"]
    machined = mats["machined"]
    steel = mats["steel"]
    paint_dark = mats["paint_dark"]
    brass = mats["brass"]

    # 1. Non-spinning M168 gun cradle, receiver housing, electric drive motor, and linkless feed chute (under GunPitch)
    m.add_cylinder("ReceiverHousing", 0.165, 0.58, (0.0, 0.0, 0.04), steel, "z", (16, 10, 6)[lod], parent=pitch)
    m.add_box("GunCradleFrame", (0.36, 0.24, 0.46), (0.0, -0.04, 0.02), paint_dark, pitch, tint=0.90)
    if lod < 2:
        # Side electric drive motor + linkless ammunition feeder chute housing
        m.add_cylinder("DriveMotor", 0.078, 0.36, (-0.20, -0.06, 0.08), steel, "z", (12, 8, 6)[lod], parent=pitch)
        m.add_box("FeedChute", (0.14, 0.24, 0.22), (0.19, -0.10, 0.12), brass, pitch, tint=0.88)
        m.add_box("BreechCap", (0.26, 0.26, 0.10), (0.0, 0.0, 0.35), gunmetal, pitch)

    # 2. Rotating 6-barrel M168 Vulcan cluster (under BarrelSpin -> spins around local -Z!)
    barrel_sides = (10, 6, 4)[lod]
    barrel_mid_z = -BARREL_LENGTH / 2.0
    if lod < 2:
        # All 6 individual 20 mm barrels arranged in a crisp 60-degree rotary ring with clear daylight gaps
        for i in range(6):
            angle = i * math.tau / 6.0
            bx = math.cos(angle) * BARREL_RING_RADIUS
            by = math.sin(angle) * BARREL_RING_RADIUS
            # Slight alternating sheen on opposing barrels makes high-speed Gatling rotation unmistakable
            b_mat = machined if (i % 3 == 0) else gunmetal
            m.add_cylinder(
                f"VulcanBarrel_{i + 1}",
                BARREL_RADIUS,
                BARREL_LENGTH,
                (bx, by, barrel_mid_z),
                b_mat,
                "z",
                barrel_sides,
                parent=barrel_spin,
            )
            if lod == 0:
                # Individual muzzle flash-collar sleeve + dark bore opening at each barrel tip
                m.add_cylinder(
                    f"VulcanMuzzleTip_{i + 1}",
                    BARREL_RADIUS * 1.18,
                    0.075,
                    (bx, by, -BARREL_LENGTH + 0.035),
                    steel,
                    "z",
                    8,
                    parent=barrel_spin,
                )
                m.add_disc(
                    f"VulcanBore_{i + 1}",
                    BARREL_RADIUS * 0.65,
                    (bx, by, -BARREL_LENGTH - 0.002),
                    mats["cavity"],
                    "z",
                    6,
                    barrel_spin,
                    -1.0,
                )
    else:
        # LOD2 distant silhouette: crisp hexagonal rotary bundle cylinder + front muzzle ring
        m.add_cylinder("VulcanBundleLod2", BARREL_RING_RADIUS + BARREL_RADIUS, BARREL_LENGTH, (0.0, 0.0, barrel_mid_z), gunmetal, "z", 6, parent=barrel_spin)

    # 3. Signature circular slotted Vulcan barrel clamps (breech rotor, mid clamp, forward clamp, muzzle collar)
    clamp_r = BARREL_RING_RADIUS + BARREL_RADIUS + 0.016
    clamp_sides = (16, 10, 6)[lod]
    m.add_cylinder("RotorCollar", clamp_r + 0.028, 0.13, (0.0, 0.0, -0.06), steel, "z", clamp_sides, parent=barrel_spin)
    m.add_cylinder("MidBarrelClamp", clamp_r, 0.085, (0.0, 0.0, -0.68), machined, "z", clamp_sides, parent=barrel_spin)
    m.add_cylinder("FwdBarrelClamp", clamp_r, 0.085, (0.0, 0.0, -1.24), machined, "z", clamp_sides, parent=barrel_spin)
    m.add_cylinder("MuzzleClamp", clamp_r + 0.006, 0.095, (0.0, 0.0, -BARREL_LENGTH + 0.14), steel, "z", clamp_sides, parent=barrel_spin)
    if lod == 0:
        # Three radial clamp bolt lugs spaced 120 deg apart so cluster spin reads clearly in motion
        for i in range(3):
            angle = i * math.tau / 3.0
            lx = math.cos(angle) * (clamp_r + 0.014)
            ly = math.sin(angle) * (clamp_r + 0.014)
            m.add_box(f"ClampLug_{i + 1}", (0.032, 0.032, 0.11), (lx, ly, -BARREL_LENGTH + 0.14), steel, barrel_spin)


# ----------------------------------------------------------------------------
# US Army Tactical Markings (white star + ADA unit code on flat side pods)
# ----------------------------------------------------------------------------


def build_markings(m, hull):
    atlas = MarkingAtlas(512, 256)
    atlas.star((0.0, 0.0, 0.5, 1.0), fill=(236, 234, 222, 255))
    atlas.text((0.5, 0.18, 1.0, 0.82), "V23", fill=(236, 234, 222, 255))
    material = decal_material(m, atlas, "Vads_Markings")

    # Crisp flat vertical panels on both side flotation pods (|X| = 1.426, Y = 1.46)
    for sign in (-1, 1):
        normal = (float(sign), 0.0, 0.0)
        up = (0.0, 1.0, 0.0)
        x_side = sign * 1.430
        y_mid = 1.46
        add_decal(m, "MarkingStar", hull, (x_side, y_mid, -0.58), normal, up, (0.34, 0.34), (0.0, 0.0, 0.5, 1.0), material)
        add_decal(m, "MarkingCode", hull, (x_side, y_mid, 0.28), normal, up, (0.56, 0.30), (0.5, 0.0, 1.0, 1.0), material)


# ----------------------------------------------------------------------------
# Assembly, measurement, and manifest export
# ----------------------------------------------------------------------------


def build_vads_lod(lod=0, output_dir=None):
    m = GltfModel(f"M163Vads_LOD{lod}")
    m.data["asset"]["generator"] = "Dead Ground M163 VADS model authoring"
    mats = materials(m)

    hull = m.node("Hull")
    left = m.node("LeftTrack")
    right = m.node("RightTrack")
    turret = m.node("TurretYaw", TURRET_POS)
    pitch = m.node("GunPitch", TRUNNION_LOCAL, turret)
    barrel_spin = m.node("BarrelSpin", BARREL_CLUSTER_LOCAL, pitch)
    m.node("Muzzle", (0.0, 0.0, MUZZLE_Z), pitch)

    build_hull(m, hull, mats, lod)
    build_running_gear(m, left, -1, mats, lod)
    build_running_gear(m, right, 1, mats, lod)
    build_turret(m, turret, mats, lod)
    build_vulcan_cannon(m, pitch, barrel_spin, mats, lod)

    bake_vertex_shading(m, gear_nodes=("LeftTrack", "RightTrack"), max_edge=(0.42, 0.85, None)[lod])
    emit_motion_parts(m)
    if lod < 2:
        build_markings(m, hull)

    out_dir = Path(output_dir) if output_dir else DEFAULT_OUTPUT_DIR
    out_dir.mkdir(parents=True, exist_ok=True)
    name = "m163_vads.glb" if lod == 0 else f"m163_vads_lod{lod}.glb"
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
    lods = [build_vads_lod(lod, out_dir) for lod in range(3)]
    bounds = measure_glb(out_dir / "m163_vads.glb")
    lo, hi = bounds["min"], bounds["max"]
    trunnion_world = [round(TURRET_POS[i] + TRUNNION_LOCAL[i], 4) for i in range(3)]

    manifest = {
        "asset": "M163 VADS (M741 carrier with M168 20 mm 6-barrel Vulcan cannon and AN/VPS-2 radar)",
        "configuration": "Combat-ready self-propelled anti-aircraft gun with M741 flotation pods, open-top Vulcan turret, right-mounted AN/VPS-2 range radar, and rotating 6-barrel 20 mm cluster",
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
            "hull_width_meters": REFERENCE_HULL_WIDTH,
            "overall_width_meters": REFERENCE_WIDTH,
            "hull_roof_height_meters": REFERENCE_ROOF_HEIGHT,
            "ground_clearance_meters": REFERENCE_CLEARANCE,
            "track_gauge_meters": TRACK_GAUGE,
            "track_width_meters": TRACK_WIDTH,
            "road_wheels_per_side": len(ROAD_WHEEL_Z),
            "barrel_length_meters": BARREL_LENGTH,
            "barrel_count": 6,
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
                "role": "M163 open-top Vulcan turret ring",
                "position": list(TURRET_POS),
                "axis": "+Y",
                "rotation_y_range_degrees": [-180.0, 180.0],
                "continuous_traverse": True,
                "note": "positive rotation about +Y turns the turret to the left",
            },
            "GunPitch": {
                "role": "M168 Vulcan cannon elevation cradle",
                "parent": "TurretYaw",
                "local_position": list(TRUNNION_LOCAL),
                "rest_world_position": trunnion_world,
                "axis": "+X",
                "rotation_x_range_degrees": [ELEVATION_MIN_DEG, ELEVATION_MAX_DEG],
                "note": "positive rotation about +X raises the 6-barrel cluster skyward",
            },
            "BarrelSpin": {
                "role": "M168 6-barrel rotary cluster + barrel clamps",
                "parent": "GunPitch",
                "local_position": list(BARREL_CLUSTER_LOCAL),
                "axis": "-Z",
                "continuous_rotation": True,
                "note": "spins rapidly about local Z while firing bursts and coasts down with inertia",
            },
            "Muzzle": {
                "parent": "GunPitch",
                "role": "muzzle flash, smoke, and 20 mm tracer origin",
                "local_position": [0.0, 0.0, round(MUZZLE_Z, 4)],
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
