"""Procedural US Army M812 Ribbon Bridge Transporter (5-ton M809 6x6 chassis), 3 authored LODs.

Coordinates: meters, +Y up, -Z forward, +X right, ground plane at Y = 0. Every node has unit scale
and no rotation in the rest pose.

Node hierarchy:
- Hull: extended M809 6x6 5-ton frame, axles, angled US front bumper with front winch, tapered
  M809 hood with vertical brush-guard radiator grille, flat-slanted front fenders with recessed
  headlights, US canvas-roof cab with West Coast mirrors, passenger-side air cleaner barrel and
  heat-shielded vertical exhaust stack, fuel tank + battery box steps, behind-cab winch and spare.
- LeftTrack / RightTrack: 6x6 14.00-20 military off-road tires emitted as *_Motion_* meshes for
  the shared vehicle_weathering_motion shader.
- LaunchCradle (child of Hull, pivoted at rear tilt hinge): M812 twin-boom hydraulic tilt cradle,
  lift cylinders, and rear launch rollers.
- PontoonCargo (child of LaunchCradle): folded 4-pontoon US Ribbon Bridge interior bay in NATO
  olive drab with brushed-aluminum roadway trim, discrete hinge knuckles, top hatches, and NATO
  yellow/black rear hazard panels so runtime visuals animate launch/stow identically to PMP.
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
    tag_wheel,
)

DEFAULT_OUTPUT_DIR = _THIS_DIR.parents[1] / "src/Game.Godot/Assets/Vehicles/M812Ribbon"

# ----------------------------------------------------------------------------
# Reference layout in meters (+Y up, -Z forward, +X right, ground at Y = 0)
# Published US Army M812 (M809-series 5-ton 6x6 extended bridge transporter):
#   Overall length: ~9.44 m, chassis width: 2.48 m, folded bay width: ~2.92 m,
#   travel height: ~3.36 m, cab height: 2.84 m, ground clearance: 0.36 m,
#   wheelbase: 4.92 + 1.38 m, track: 2.04 m, 14.00-20 military tires.
# ----------------------------------------------------------------------------

REFERENCE_LENGTH = 9.44
REFERENCE_CHASSIS_WIDTH = 2.48
REFERENCE_TRAVEL_WIDTH = 2.92
REFERENCE_TRAVEL_HEIGHT = 3.36
REFERENCE_CAB_HEIGHT = 2.84
REFERENCE_CLEARANCE = 0.36

FRONT_Z = -4.72
NOSE_Z = -4.40
REAR_Z = 4.72
HALF_WIDTH = REFERENCE_CHASSIS_WIDTH / 2.0  # 1.24 m

WHEEL_R = 0.61                              # US 14.00-20 off-road military tires
TIRE_WIDTH = 0.39
TRACK = 2.04                                # center-to-center wheel track (outer face at +/-1.215 m)
WHEEL_X = TRACK / 2.0
WHEEL_Y = WHEEL_R
AXLE_Z = (-3.28, 1.64, 3.02)                # 4.92 m front-to-mid, 1.38 m rear bogie tandem
AXLE_DROP = WHEEL_Y - REFERENCE_CLEARANCE

FRAME_Y = (0.90, 1.18)
BUMPER_Y = (0.84, 1.14)

HOOD_HALF_WIDTH = 0.56                      # tapered M809 5-ton military hood
HOOD_FRONT_TOP_Y = 1.94
HOOD_REAR_TOP_Y = 2.08
WING_TOP_Y = 1.60                           # sleek flat-topped US 5-ton fenders
ARCH_TOP_Y = WHEEL_Y + WHEEL_R + 0.14       # 1.36 m
GRILLE_Y = (1.18, 1.88)

CAB_FRONT_Z = -2.42
CAB_REAR_Z = -1.24
CAB_BOTTOM_Y = 1.02
CAB_BELT_Y = 2.08
CAB_ROOF_Y = REFERENCE_CAB_HEIGHT
CAB_HALF_WIDTH = 1.00
CAB_RAKE = 0.14
MIRROR_X = 1.30

WINCH_Z = (-1.16, -0.50)
SPARE_CENTER = (-0.60, FRAME_Y[1] + 0.04 + WHEEL_R * 0.88, -0.82)

# Rear tilt cradle pivot (world coordinates)
CRADLE_PIVOT = (0.0, 1.30, 3.74)
CRADLE_Z_WORLD = (-0.42, 4.54)
CRADLE_TOP_Y = 1.48

# Folded US Ribbon Bridge interior bay (world coordinates, built in LaunchCradle / PontoonCargo space)
BAY_FRONT_Z = -0.32
BAY_REAR_Z = 4.64
BAY_LOWER_Y = (1.50, 2.40)
BAY_UPPER_Y = (2.43, 3.33)
BAY_HALF_WIDTH = 1.38                       # hinge knuckles reach ~1.46 m -> 2.92 m overall

LOD_BUDGETS = (14500, 4200, 900)


def materials(m):
    return {
        "paint": m.material("M812_Paint", "50543d", metal=0.08, rough=0.82),
        "canvas": m.material("M812_Canvas", "625d45", metal=0.02, rough=0.95),
        "pontoon": m.material("M812_Pontoon", "454a36", metal=0.20, rough=0.68),
        "aluminum": m.material("M812_AluminumDeck", "757d73", metal=0.48, rough=0.50),
        "rubber": m.material("M812_Rubber", "292a26", metal=0.02, rough=0.94),
        "steel": m.material("M812_DarkSteel", "32362f", metal=0.46, rough=0.56),
        "chrome": m.material("M812_HydraulicRod", "969c95", metal=0.72, rough=0.28),
        "glass": m.material("M812_Optics", "1e2d34", metal=0.22, rough=0.15),
        "cavity": m.material("M812_Cavity", "141512", metal=0.04, rough=0.98),
        "tail_red": m.material("M812_TailRed", "92251d", metal=0.10, rough=0.40),
        "hazard_yellow": m.material("M812_HazardYellow", "c99b2a", metal=0.06, rough=0.58),
        "hazard_black": m.material("M812_HazardBlack", "1e201d", metal=0.08, rough=0.78),
        "lamp": m.material("M812_Lamp", "d2ceb8", metal=0.24, rough=0.22),
        "amber": m.material("M812_Amber", "cc8922", metal=0.14, rough=0.32),
    }


# ----------------------------------------------------------------------------
# Geometry helpers
# ----------------------------------------------------------------------------


def box(m, name, x0, x1, y0, y1, z0, z1, mat, parent, tint=1.0):
    m.add_box(
        name,
        (x1 - x0, y1 - y0, z1 - z0),
        ((x0 + x1) / 2.0, (y0 + y1) / 2.0, (z0 + z1) / 2.0),
        mat,
        parent,
        tint=tint,
    )


def prism_x(m, name, profile_zy, x0, x1, mat, parent, tint=1.0):
    left = [(x0, y, z) for z, y in profile_zy]
    right = [(x1, y, z) for z, y in profile_zy]
    count = len(profile_zy)
    faces = [tuple(range(count)), tuple(range(count, 2 * count))]
    for i in range(count):
        j = (i + 1) % count
        faces.append((i, j, count + j, count + i))
    m.add_flat_mesh(name, left + right, faces, mat, parent, auto_orient=True, tint=tint)


def prism_z(m, name, profile_xy, z0, z1, mat, parent, tint=1.0):
    front = [(x, y, z0) for x, y in profile_xy]
    back = [(x, y, z1) for x, y in profile_xy]
    count = len(profile_xy)
    faces = [tuple(range(count)), tuple(range(count, 2 * count))]
    for i in range(count):
        j = (i + 1) % count
        faces.append((i, j, count + j, count + i))
    m.add_flat_mesh(name, front + back, faces, mat, parent, auto_orient=True, tint=tint)


def prism_y(m, name, profile_xz, y0, y1, mat, parent, tint=1.0):
    bot = [(x, y0, z) for x, z in profile_xz]
    top = [(x, y1, z) for x, z in profile_xz]
    count = len(profile_xz)
    faces = [tuple(range(count)), tuple(range(count, 2 * count))]
    for i in range(count):
        j = (i + 1) % count
        faces.append((i, j, count + j, count + i))
    m.add_flat_mesh(name, bot + top, faces, mat, parent, auto_orient=True, tint=tint)


def tube_x(m, name, radius, x0, x1, center_yz, mat, parent, sides, caps="both"):
    m.add_cylinder(
        name, radius, abs(x1 - x0), ((x0 + x1) / 2.0, center_yz[0], center_yz[1]),
        mat, "x", sides, parent=parent, caps=caps,
    )


def tube_y(m, name, radius, y0, y1, center_xz, mat, parent, sides, caps="both"):
    m.add_cylinder(
        name, radius, abs(y1 - y0), (center_xz[0], (y0 + y1) / 2.0, center_xz[1]),
        mat, "y", sides, parent=parent, caps=caps,
    )


def tube_z(m, name, radius, z0, z1, center_xy, mat, parent, sides, caps="both"):
    m.add_cylinder(
        name, radius, abs(z1 - z0), (center_xy[0], center_xy[1], (z0 + z1) / 2.0),
        mat, "z", sides, parent=parent, caps=caps,
    )


def tire_band(m, name, x, y, z, axis, sign, profile, sides, mat, parent, tint=1.0):
    points, normals, indices = [], [], []
    count = len(profile)
    for k, (ax, rad) in enumerate(profile):
        prev, nxt = profile[max(0, k - 1)], profile[min(count - 1, k + 1)]
        dax, drad = nxt[0] - prev[0], nxt[1] - prev[1]
        length = math.hypot(dax, drad) or 1.0
        na, nr = -drad / length, dax / length
        for i in range(sides):
            a = -math.pi / 2.0 + i * math.tau / sides
            sa, ca = math.sin(a), math.cos(a)
            if axis == "x":
                points.append((x + sign * ax, y + rad * sa, z + rad * ca))
                normals.append((sign * na, nr * sa, nr * ca))
            else:
                points.append((x + rad * ca, y + rad * sa, z + sign * ax))
                normals.append((nr * ca, nr * sa, sign * na))
    for k in range(count - 1):
        for i in range(sides):
            j = (i + 1) % sides
            a, b, c, d = k * sides + i, k * sides + j, (k + 1) * sides + j, (k + 1) * sides + i
            indices += [a, b, c, a, c, d]
    m.add_mesh_direct(name, points, normals, indices, mat, parent, tint=tint)


def tire_profile(lod, hw, r, rim_r):
    tread = 0.978 if lod == 0 else 1.0
    return [
        (-hw * 0.78, rim_r),
        (-hw, r * 0.78),
        (-hw * 0.88, r * tread),
        (hw * 0.88, r * tread),
        (hw, r * 0.78),
        (hw * 0.78, rim_r),
    ]


# ----------------------------------------------------------------------------
# Extended M809 5-ton 6x6 chassis, front nose, canvas-top cab, and winch rack
# ----------------------------------------------------------------------------


def build_chassis(m, hull, mats, lod):
    paint, steel, red, rubber = mats["paint"], mats["steel"], mats["tail_red"], mats["rubber"]
    for sign in (-1, 1):
        box(m, "FrameRail", sign * 0.44 - 0.065, sign * 0.44 + 0.065, FRAME_Y[0], FRAME_Y[1], NOSE_Z - 0.14, 4.38, steel, hull)
    if lod < 2:
        for z in (-4.28, -2.42, -0.72, 0.60, 2.30, 3.74, 4.30):
            box(m, "FrameCross", -0.375, 0.375, FRAME_Y[0] + 0.04, FRAME_Y[1] - 0.04, z - 0.06, z + 0.06, steel, hull)
        for z in AXLE_Z:
            tube_x(m, "Axle", 0.085, -WHEEL_X + 0.20, WHEEL_X - 0.20, (WHEEL_Y, z), steel, hull, (10, 6)[lod])
            box(m, "AxleDiff", -0.22, 0.22, WHEEL_Y - AXLE_DROP, WHEEL_Y + 0.18, z - 0.18, z + 0.18, steel, hull)
        for sign in (-1, 1):
            box(m, "BogieSpring", sign * 0.62 - 0.06, sign * 0.62 + 0.06, 0.76, 0.90, AXLE_Z[1] - 0.58, AXLE_Z[2] + 0.58, steel, hull)
            box(m, "FrontSpring", sign * 0.48 - 0.05, sign * 0.48 + 0.05, 0.78, 0.91, AXLE_Z[0] - 0.66, AXLE_Z[0] + 0.66, steel, hull)

    # Classic US 5-ton M809 angled channel front bumper with protruding front winch drum
    bumper_xz = [
        (-HALF_WIDTH + 0.02, FRONT_Z + 0.24),
        (-HALF_WIDTH + 0.28, FRONT_Z + 0.08),
        (HALF_WIDTH - 0.28, FRONT_Z + 0.08),
        (HALF_WIDTH - 0.02, FRONT_Z + 0.24),
        (HALF_WIDTH - 0.02, FRONT_Z + 0.34),
        (-HALF_WIDTH + 0.02, FRONT_Z + 0.34),
    ]
    prism_y(m, "FrontBumper", bumper_xz, BUMPER_Y[0], BUMPER_Y[1], paint, hull, tint=0.90)
    if lod < 2:
        # Signature US M809 front recovery winch spool protruding ahead of grille
        tube_x(m, "FrontWinchDrum", 0.15, -0.34, 0.34, (BUMPER_Y[1] + 0.05, FRONT_Z + 0.16), steel, hull, (10, 6)[lod])
        box(m, "WinchBumperGuard", -0.40, 0.40, BUMPER_Y[0], BUMPER_Y[1] + 0.06, FRONT_Z, FRONT_Z + 0.10, steel, hull)
        skid_profile = [
            (FRONT_Z + 0.22, BUMPER_Y[0] + 0.01),
            (FRONT_Z + 0.66, 0.64),
            (FRONT_Z + 0.66, 0.72),
            (FRONT_Z + 0.30, BUMPER_Y[0] + 0.01),
        ]
        prism_x(m, "SkidPlate", skid_profile, -0.54, 0.54, steel, hull)
    if lod == 0:
        for sign in (-1, 1):
            box(m, "TowClevis", sign * 0.54 - 0.045, sign * 0.54 + 0.045, BUMPER_Y[0] + 0.04, BUMPER_Y[1] - 0.02, FRONT_Z + 0.01, FRONT_Z + 0.09, steel, hull)
        # Mounting plate backing the NATO circular yellow MLC bridge weight decal on right grille flank
        m.add_disc("NatoMlcPlateBack", 0.098, (0.50, BUMPER_Y[1] + 0.14, NOSE_Z - 0.048), steel, "z", 14, hull, -1.0)

    # Left side: US 78-gallon cylindrical fuel tank with perforated step grate; Right side: battery box + toolbox + step
    if lod < 2:
        tank_z0, tank_z1 = CAB_FRONT_Z + 0.22, CAB_REAR_Z + 0.42
        tube_z(m, "FuelTank", 0.23, tank_z0, tank_z1, (-0.84, 0.74), paint, hull, (12, 8)[lod])
        box(m, "BatteryBox", 0.58, 1.06, 0.56, 0.98, CAB_FRONT_Z + 0.18, CAB_REAR_Z + 0.28, paint, hull, tint=0.90)
        for sign in (-1, 1):
            ux0, ux1 = sorted((sign * 0.86, sign * 1.16))
            box(m, "CabEntryStep", ux0, ux1, 0.98, 1.02, CAB_FRONT_Z + 0.18, CAB_REAR_Z - 0.08, steel, hull)
            lx0, lx1 = sorted((sign * 0.98, sign * 1.17))
            box(m, "CabLowerStep", lx0, lx1, 0.52, 0.56, CAB_FRONT_Z + 0.30, CAB_REAR_Z - 0.22, steel, hull)
            if lod == 0:
                hx0, hx1 = sorted((sign * 1.08, sign * 1.12))
                for hz in (CAB_FRONT_Z + 0.34, CAB_REAR_Z - 0.26):
                    box(m, "CabStepHanger", hx0, hx1, 0.54, 1.00, hz - 0.018, hz + 0.018, steel, hull)
        if lod == 0:
            for sz in (tank_z0 + 0.26, tank_z1 - 0.26):
                tube_z(m, "FuelTankStrap", 0.242, sz - 0.022, sz + 0.022, (-0.84, 0.74), steel, hull, 12, caps="none")

    # Under-frame stowage lockers and rear tandem mudguards
    for sign in (-1, 1):
        x0, x1 = sorted((sign * 0.56, sign * 1.08))
        box(m, "HydraulicReservoir", x0, x1, 0.64, FRAME_Y[1], -0.48, AXLE_Z[1] - WHEEL_R - 0.24, paint, hull, tint=0.90)
        mx0, mx1 = sorted((sign * 0.72, sign * (HALF_WIDTH - 0.01)))
        box(m, "RearMudguard", mx0, mx1, ARCH_TOP_Y - 0.04, ARCH_TOP_Y + 0.02, AXLE_Z[1] - WHEEL_R - 0.14, AXLE_Z[2] + WHEEL_R + 0.14, paint, hull, tint=0.93)
        if lod < 2:
            box(m, "RearMudFlap", mx0, mx1, 0.48, ARCH_TOP_Y - 0.04, AXLE_Z[2] + WHEEL_R + 0.12, AXLE_Z[2] + WHEEL_R + 0.16, rubber, hull)
            box(m, "TailLight", sign * 0.78 - 0.07, sign * 0.78 + 0.07, 0.92, 1.06, 4.32, 4.38, red, hull)
    box(m, "RearCrossBeam", -1.10, 1.10, 0.88, FRAME_Y[1], 4.26, 4.40, steel, hull)


def build_front(m, hull, mats, lod):
    """Distinctive US M809 5-ton hood, vertical brush-guard grille, flat slanted fenders with recessed headlights."""
    paint, steel, cavity, lamp, amber = mats["paint"], mats["steel"], mats["cavity"], mats["lamp"], mats["amber"]
    chamfer = (0.16, 0.12, 0.0)[lod]
    w = HOOD_HALF_WIDTH
    front_sec = hex_section(w - 0.04, 1.12, w - 0.08, HOOD_FRONT_TOP_Y, chamfer)
    rear_sec = hex_section(w + 0.04, 1.12, w + 0.01, HOOD_REAR_TOP_Y, chamfer)
    loft_sections(m, "Hood", [(NOSE_Z, front_sec), (CAB_FRONT_Z, rear_sec)], paint, hull)

    # Classic US 5-ton recessed radiator grille with vertical brush-guard bars
    box(m, "GrilleCavity", -0.44, 0.44, GRILLE_Y[0], GRILLE_Y[1], NOSE_Z - 0.022, NOSE_Z + 0.01, cavity, hull)
    if lod == 0:
        for i in range(11):
            gx = -0.40 + i * 0.08
            box(m, "GrilleVBar", gx - 0.011, gx + 0.011, GRILLE_Y[0] + 0.02, GRILLE_Y[1] - 0.02, NOSE_Z - 0.036, NOSE_Z - 0.012, steel, hull)
        # Signature US M809 hooded brush-guard top/bottom trim bars
        box(m, "BrushGuardTop", -0.46, 0.46, GRILLE_Y[1] - 0.03, GRILLE_Y[1] + 0.01, NOSE_Z - 0.05, NOSE_Z - 0.01, steel, hull)
        box(m, "BrushGuardBot", -0.46, 0.46, GRILLE_Y[0] - 0.01, GRILLE_Y[0] + 0.03, NOSE_Z - 0.05, NOSE_Z - 0.01, steel, hull)
        # Sloped center hood ridge
        spine = [
            (NOSE_Z + 0.05, HOOD_FRONT_TOP_Y - 0.01),
            (CAB_FRONT_Z - 0.03, HOOD_REAR_TOP_Y - 0.01),
            (CAB_FRONT_Z - 0.03, HOOD_REAR_TOP_Y + 0.015),
            (NOSE_Z + 0.05, HOOD_FRONT_TOP_Y + 0.015),
        ]
        prism_x(m, "HoodCenterSpine", spine, -0.020, 0.020, paint, hull, tint=0.92)
        for sign in (-1, 1):
            lx = sign * (w + 0.01)
            for k in range(5):
                lz = NOSE_Z + 0.48 + k * 0.24
                box(m, "HoodSideVent", lx - 0.012, lx + 0.012, 1.48, 1.76, lz, lz + 0.045, cavity, hull)
            # Classic M809 rubber/steel T-handle hood side hold-down latches
            for hz in (NOSE_Z + 0.34, CAB_FRONT_Z - 0.30):
                box(m, "HoodLatch", lx - 0.022, lx + 0.022, 1.60, 1.70, hz - 0.016, hz + 0.016, steel, hull)

    # Signature US M809 wide slanted front fenders (3 strictly convex segments forming a clean trapezoidal arch)
    # with RECESSED headlights inside the fender front face (classic US military 5-ton silhouette!)
    for sign in (-1, 1):
        x_in, x_out = sorted((sign * (HOOD_HALF_WIDTH - 0.04), sign * HALF_WIDTH))
        fender_front = [
            (NOSE_Z - 0.02, 1.14),
            (NOSE_Z - 0.02, 1.48),
            (NOSE_Z + 0.34, WING_TOP_Y),
            (AXLE_Z[0] - 0.50, WING_TOP_Y),
            (AXLE_Z[0] - 0.50, 1.44),
            (AXLE_Z[0] - 0.78, 1.14),
        ]
        prism_x(m, "FrontFenderFront", fender_front, x_in, x_out, paint, hull, tint=0.96)
        box(m, "FrontFenderBridge", x_in, x_out, 1.44, WING_TOP_Y, AXLE_Z[0] - 0.50, AXLE_Z[0] + 0.50, paint, hull, tint=0.96)
        fender_rear = [
            (AXLE_Z[0] + 0.50, 1.44),
            (AXLE_Z[0] + 0.50, WING_TOP_Y),
            (CAB_FRONT_Z + 0.04, WING_TOP_Y),
            (CAB_FRONT_Z + 0.04, 1.10),
            (CAB_FRONT_Z - 0.02, 1.10),
        ]
        prism_x(m, "FrontFenderRear", fender_rear, x_in, x_out, paint, hull, tint=0.95)
        if lod < 2:
            mx0, mx1 = sorted((sign * (HOOD_HALF_WIDTH + 0.04), sign * (HALF_WIDTH - 0.02)))
            box(m, "FrontMudFlap", mx0, mx1, 0.54, 1.12, CAB_FRONT_Z - 0.03, CAB_FRONT_Z + 0.01, mats["rubber"], hull)
        ax0, ax1 = sorted((sign * (HOOD_HALF_WIDTH - 0.06), sign * (HOOD_HALF_WIDTH + 0.12)))
        box(m, "FenderApron", ax0, ax1, 1.14, WING_TOP_Y - 0.02, NOSE_Z + 0.04, CAB_FRONT_Z, paint, hull, tint=0.90)

        # Recessed US military dual-headlight bezel integrated into the front of the fender (NOT perched on top!)
        hx0, hx1 = sorted((sign * 0.72, sign * 1.10))
        box(m, "HeadlightBezel", hx0, hx1, 1.22, 1.44, NOSE_Z - 0.035, NOSE_Z + 0.02, steel, hull)
        sides = (10, 8, 6)[lod]
        m.add_disc("HeadlightLens", 0.082, (sign * 0.86, 1.33, NOSE_Z - 0.038), lamp, "z", sides, hull, -1.0)
        if lod < 2:
            # Small US blackout/turn marker lamp outboard of main headlight inside the bezel
            box(m, "BlackoutMarker", sign * 1.03 - 0.04, sign * 1.03 + 0.04, 1.30, 1.38, NOSE_Z - 0.044, NOSE_Z - 0.02, amber, hull)
        if lod == 0:
            # Classic US steel brush guard hoop protecting recessed headlight
            box(m, "HeadlightGuardBar", hx0 - 0.01, hx1 + 0.01, 1.42, 1.45, NOSE_Z - 0.06, NOSE_Z - 0.02, steel, hull)
            box(m, "HeadlightGuardBot", hx0 - 0.01, hx1 + 0.01, 1.21, 1.24, NOSE_Z - 0.06, NOSE_Z - 0.02, steel, hull)

    # Signature US M809 large right-side Donaldson cylindrical air cleaner on fender + vertical perforated exhaust stack
    if lod < 2:
        tube_y(m, "AirCleanerDrum", 0.16, WING_TOP_Y, WING_TOP_Y + 0.56, (0.86, CAB_FRONT_Z - 0.34), steel, hull, (12, 8)[lod])
        tube_y(m, "AirCleanerSnorkel", 0.055, WING_TOP_Y + 0.56, CAB_ROOF_Y - 0.08, (0.86, CAB_FRONT_Z - 0.34), steel, hull, (8, 6)[lod])
    tube_y(m, "ExhaustStack", 0.065, FRAME_Y[1], CAB_ROOF_Y + 0.24, (1.06, CAB_REAR_Z + 0.12), steel, hull, (10, 6, 6)[lod], caps="neg")
    if lod == 0:
        # Perforated heat shield sleeve around the US vertical exhaust muffler
        tube_y(m, "ExhaustHeatShield", 0.105, 1.48, 2.38, (1.06, CAB_REAR_Z + 0.12), steel, hull, 10, caps="none")


def cab_section(top_y, lod):
    chamfer = (0.10, 0.08, 0.0)[lod]
    return hex_section(CAB_HALF_WIDTH, CAB_BOTTOM_Y, CAB_HALF_WIDTH - 0.05, top_y, chamfer)


def build_cab(m, hull, mats, lod):
    """US M809 5-ton cab with crowned olive-khaki canvas soft-top, split windshield, and West Coast mirrors."""
    paint, canvas, glass, steel, cavity, amber = (
        mats["paint"], mats["canvas"], mats["glass"], mats["steel"], mats["cavity"], mats["amber"],
    )
    w = CAB_HALF_WIDTH - 0.05
    chamfer = (0.10, 0.08, 0.0)[lod]
    stations = [
        (CAB_FRONT_Z, cab_section(CAB_BELT_Y, lod)),
        (CAB_FRONT_Z + CAB_RAKE, cab_section(CAB_ROOF_Y - 0.10, lod)),
        (CAB_REAR_Z, cab_section(CAB_ROOF_Y - 0.10, lod)),
    ]
    loft_sections(m, "CabBody", stations, paint, hull)

    # Classic US 5-ton arched/crowned olive-khaki canvas soft-top with overhanging drip lip
    rw = w - chamfer + 0.05
    roof_profile = [
        (-rw, CAB_ROOF_Y - 0.13),
        (rw, CAB_ROOF_Y - 0.13),
        (rw - 0.03, CAB_ROOF_Y - 0.04),
        (rw * 0.55, CAB_ROOF_Y + 0.025),
        (0.0, CAB_ROOF_Y + 0.055),
        (-rw * 0.55, CAB_ROOF_Y + 0.025),
        (-(rw - 0.03), CAB_ROOF_Y - 0.04),
    ]
    prism_z(m, "CabCanvasRoof", roof_profile, CAB_FRONT_Z + CAB_RAKE - 0.05, CAB_REAR_Z + 0.04, canvas, hull)
    if lod < 2:
        # Transverse internal bow ribs printing subtly through the stretched canvas roof
        for bz in (CAB_FRONT_Z + CAB_RAKE + 0.22, (CAB_FRONT_Z + CAB_RAKE + CAB_REAR_Z) * 0.5, CAB_REAR_Z - 0.22):
            box(m, "CanvasBowRib", -(rw * 0.62), rw * 0.62, CAB_ROOF_Y + 0.022, CAB_ROOF_Y + 0.062, bz - 0.022, bz + 0.022, canvas, hull, tint=0.90)
        # Side canvas tie-down drip rail along upper door frame
        for sign in (-1, 1):
            rx0, rx1 = sorted((sign * (rw - 0.02), sign * (rw + 0.015)))
            box(m, "CanvasDripRail", rx0, rx1, CAB_ROOF_Y - 0.145, CAB_ROOF_Y - 0.115, CAB_FRONT_Z + CAB_RAKE - 0.03, CAB_REAR_Z + 0.03, steel, hull)

    # Split two-pane US military windshield (outward CCW facing -Z)
    y0, y1 = CAB_BELT_Y + 0.05, CAB_ROOF_Y - chamfer - 0.12
    z0 = CAB_FRONT_Z + (y0 - CAB_BELT_Y) / (CAB_ROOF_Y - 0.10 - CAB_BELT_Y) * CAB_RAKE - 0.016
    z1 = CAB_FRONT_Z + (y1 - CAB_BELT_Y) / (CAB_ROOF_Y - 0.10 - CAB_BELT_Y) * CAB_RAKE - 0.016
    panes = [(-(w - chamfer - 0.04), w - chamfer - 0.04)] if lod == 2 else [(-(w - chamfer - 0.04), -0.042), (0.042, w - chamfer - 0.04)]
    for x0, x1 in panes:
        if lod < 2:
            m.add_flat_mesh(
                "WindscreenSeal",
                [(x0 - 0.02, y0 - 0.02, z0 + 0.004), (x0 - 0.02, y1 + 0.02, z1 + 0.004),
                 (x1 + 0.02, y1 + 0.02, z1 + 0.004), (x1 + 0.02, y0 - 0.02, z0 + 0.004)],
                [(0, 1, 2, 3)],
                cavity,
                hull,
            )
        m.add_flat_mesh(
            "Windscreen",
            [(x0, y0, z0), (x0, y1, z1), (x1, y1, z1), (x1, y0, z0)],
            [(0, 1, 2, 3)],
            glass,
            hull,
        )

    # Amber convoy/engineering beacon mounted on low steel pedestal on crowned canvas roof
    tube_y(m, "RoofBeaconBase", 0.090, CAB_ROOF_Y + 0.03, CAB_ROOF_Y + 0.07, (0.0, CAB_FRONT_Z + 0.48), steel, hull, (10, 6, 6)[lod])
    tube_y(m, "RoofBeacon", 0.072, CAB_ROOF_Y + 0.07, CAB_ROOF_Y + 0.19, (0.0, CAB_FRONT_Z + 0.48), amber, hull, (10, 6, 6)[lod])
    if lod == 2:
        return

    def side_x(y):
        yb, yt = CAB_BOTTOM_Y, CAB_ROOF_Y - 0.10 - chamfer
        return CAB_HALF_WIDTH + (w - CAB_HALF_WIDTH) * (y - yb) / (yt - yb) + 0.012

    wy0, wy1 = CAB_BELT_Y + 0.06, CAB_ROOF_Y - chamfer - 0.13
    for sign in (-1, 1):
        xa, xb = sign * side_x(wy0), sign * side_x(wy1)
        wz0, wz1 = CAB_FRONT_Z + CAB_RAKE + 0.08, CAB_REAR_Z - 0.18
        if sign > 0:
            quad = [(xa, wy0, wz1), (xa, wy0, wz0), (xb, wy1, wz0), (xb, wy1, wz1)]
        else:
            quad = [(xa, wy0, wz0), (xa, wy0, wz1), (xb, wy1, wz1), (xb, wy1, wz0)]
        m.add_flat_mesh("DoorWindow", quad, [(0, 1, 2, 3)], glass, hull)

        # Classic tall US West Coast rectangular truck mirrors on twin tubular arms
        mx = sign * MIRROR_X
        for my in (CAB_BELT_Y - 0.04, CAB_BELT_Y + 0.34):
            box(m, "MirrorArm", min(sign * CAB_HALF_WIDTH, mx), max(sign * CAB_HALF_WIDTH, mx), my, my + 0.028, CAB_FRONT_Z + 0.10, CAB_FRONT_Z + 0.13, steel, hull)
        box(m, "MirrorHead", mx - 0.025, mx + 0.025, CAB_BELT_Y - 0.06, CAB_BELT_Y + 0.40, CAB_FRONT_Z + 0.06, CAB_FRONT_Z + 0.16, steel, hull)

    # Rear cab window (+Z outward normal)
    m.add_flat_mesh(
        "RearWindow",
        [(-0.44, CAB_BELT_Y + 0.08, CAB_REAR_Z + 0.012), (0.44, CAB_BELT_Y + 0.08, CAB_REAR_Z + 0.012),
         (0.44, CAB_ROOF_Y - 0.26, CAB_REAR_Z + 0.012), (-0.44, CAB_ROOF_Y - 0.26, CAB_REAR_Z + 0.012)],
        [(0, 1, 2, 3)],
        glass,
        hull,
    )
    if lod == 0:
        pillar_profile = [
            (z0 - 0.012, y0 - 0.01),
            (z1 - 0.012, y1 + 0.01),
            (z1 + 0.012, y1 + 0.01),
            (z0 + 0.012, y0 - 0.01),
        ]
        prism_x(m, "WindscreenPillar", pillar_profile, -0.040, 0.040, paint, hull)
        for wx in (-0.38, 0.34):
            box(m, "WiperBlade", wx - 0.010, wx + 0.010, y0 + 0.03, y0 + 0.32, z0 - 0.015, z0 + 0.012, steel, hull)
        # Five US DOT amber roof clearance lamps across cab brow
        for mx in (-0.64, -0.20, 0.0, 0.20, 0.64):
            box(m, "ClearanceLamp", mx - 0.032, mx + 0.032, CAB_ROOF_Y - 0.06, CAB_ROOF_Y - 0.005, CAB_FRONT_Z + CAB_RAKE - 0.055, CAB_FRONT_Z + CAB_RAKE + 0.005, amber, hull)
        for sign in (-1, 1):
            seam_x = sign * (CAB_HALF_WIDTH + 0.005)
            box(m, "DoorHandle", seam_x - 0.014, seam_x + 0.014, CAB_BELT_Y - 0.16, CAB_BELT_Y - 0.11, CAB_REAR_Z - 0.42, CAB_REAR_Z - 0.28, steel, hull)
            box(m, "DoorSeam", seam_x - 0.005, seam_x + 0.005, CAB_BOTTOM_Y + 0.05, CAB_BELT_Y - 0.02, CAB_REAR_Z - 0.14, CAB_REAR_Z - 0.12, cavity, hull)
            # Forward door hinges + rear cab boarding grab handle
            for hy in (CAB_BOTTOM_Y + 0.28, CAB_BELT_Y - 0.22):
                box(m, "DoorHinge", seam_x - 0.016, seam_x + 0.016, hy - 0.035, hy + 0.035, CAB_FRONT_Z + 0.08, CAB_FRONT_Z + 0.15, steel, hull)
            gx = sign * (CAB_HALF_WIDTH + 0.055)
            tube_y(m, "CabGrabHandle", 0.014, 1.46, 2.02, (gx, CAB_REAR_Z - 0.05), steel, hull, 6)
            for gy in (1.48, 2.00):
                box(m, "GrabHandleBracket", min(sign * CAB_HALF_WIDTH, gx), max(sign * CAB_HALF_WIDTH, gx), gy - 0.014, gy + 0.014, CAB_REAR_Z - 0.065, CAB_REAR_Z - 0.035, steel, hull)


def build_winch_and_spare(m, hull, mats, lod):
    """Behind-cab hydraulic retrieval winch, control console, and upright 14.00-20 spare wheel."""
    paint, steel, rubber = mats["paint"], mats["steel"], mats["rubber"]
    z0, z1 = WINCH_Z
    for sign in (-1, 1):
        box(m, "GantryPost", sign * 0.98 - 0.045, sign * 0.98 + 0.045, FRAME_Y[1], 2.48, z0, z0 + 0.10, steel, hull)
    box(m, "GantryTop", -1.025, 1.025, 2.40, 2.49, z0, z0 + 0.10, steel, hull)
    if lod < 2:
        box(m, "GantryMid", -0.98, 0.98, 1.80, 1.88, z0, z0 + 0.08, steel, hull)
        tube_x(m, "RetrievalWinchDrum", 0.21, 0.02, 0.72, (FRAME_Y[1] + 0.26, (z0 + z1) / 2.0), steel, hull, (12, 8)[lod])
        box(m, "HydraulicControlBox", 0.72, 1.02, FRAME_Y[1], FRAME_Y[1] + 0.56, z0 + 0.05, z1 - 0.04, paint, hull, tint=0.88)

    sx, sy, sz = SPARE_CENTER
    r = WHEEL_R * 0.88
    hw = TIRE_WIDTH * 0.48
    sides = (14, 10, 8)[lod]
    if lod == 2:
        m.add_cylinder("SpareTire", r, hw * 2.0, (sx, sy, sz), rubber, "z", sides, parent=hull)
    else:
        rim_r = r * 0.54
        tire_band(m, "SpareTire", sx, sy, sz, "z", 1, tire_profile(1, hw, r, rim_r), sides, rubber, hull, tint=0.90)
        m.add_disc("SpareRimF", rim_r * 1.02, (sx, sy, sz - hw * 0.58), paint, "z", sides, hull, -1.0)
        m.add_disc("SpareRimB", rim_r * 1.02, (sx, sy, sz + hw * 0.58), paint, "z", sides, hull, 1.0)


# ----------------------------------------------------------------------------
# M812 twin-boom hydraulic launch cradle and folded US Ribbon Bridge bay
# ----------------------------------------------------------------------------


def box_cradle(m, name, x0, x1, y0, y1, z0, z1, mat, parent, tint=1.0):
    px, py, pz = CRADLE_PIVOT
    box(m, name, x0 - px, x1 - px, y0 - py, y1 - py, z0 - pz, z1 - pz, mat, parent, tint=tint)


def build_launch_cradle(m, cradle, mats, lod):
    """M812 twin-boom hydraulic tilting bridge transporter cradle with chrome actuator rams."""
    paint, steel, chrome, yellow, black = (
        mats["paint"], mats["steel"], mats["chrome"], mats["hazard_yellow"], mats["hazard_black"],
    )
    cz0, cz1 = CRADLE_Z_WORLD
    px, py, pz = CRADLE_PIVOT

    # Twin longitudinal hydraulic launch rails + signature M812 side boom beams
    for sign in (-1, 1):
        box_cradle(m, "CradleRail", sign * 0.66 - 0.085, sign * 0.66 + 0.085, 1.22, CRADLE_TOP_Y, cz0, cz1, steel, cradle)
        box_cradle(m, "BoomSideRail", sign * 1.16 - 0.06, sign * 1.16 + 0.06, 1.28, CRADLE_TOP_Y + 0.04, cz0 + 0.08, cz1 - 0.08, paint, cradle, tint=0.90)

    tube_x(m, "LaunchHinge", 0.085, -1.22, 1.22, (1.30 - py, 3.74 - pz), steel, cradle, (12, 8, 6)[lod])
    tube_x(m, "RearSwivelRoller", 0.11, -1.10, 1.10, (1.40 - py, cz1 - 0.03 - pz), steel, cradle, (12, 8, 6)[lod])

    if lod < 2:
        for z in (-0.25, 0.72, 1.72, 2.74, 3.66):
            box_cradle(m, "CradleCross", -1.14, 1.14, 1.28, 1.44, z - 0.06, z + 0.06, steel, cradle)
        for sign in (-1, 1):
            for z in (0.15, 1.30, 2.48, 3.60):
                tube_x(
                    m, "GuideRoller", 0.068,
                    sign * 0.66 - 0.13, sign * 0.66 + 0.13,
                    (1.46 - py, z - pz), steel, cradle, (8, 6)[lod],
                )
            # Signature twin M812 telescoping hydraulic boom cylinders with bright steel piston rods
            tube_y(m, "LiftCylinderBody", 0.075, 0.98 - py, 1.32 - py, (sign * 0.36, 1.85 - pz), paint, cradle, (8, 6)[lod])
            tube_y(m, "LiftCylinderRod", 0.045, 1.26 - py, 1.46 - py, (sign * 0.36, 1.85 - pz), chrome, cradle, (8, 6)[lod])
        # Rear corner NATO yellow/black bumper markers
        for sign in (-1, 1):
            bx0, bx1 = sorted((sign * 0.90, sign * 1.20))
            box_cradle(m, "RearPadYellow", bx0, bx1, 1.26, 1.44, cz1 - 0.03, cz1 + 0.03, yellow, cradle)
            if lod == 0:
                box_cradle(m, "RearPadBlack", bx0 + 0.08, bx1 - 0.08, 1.28, 1.42, cz1 + 0.02, cz1 + 0.04, black, cradle)


def build_pontoon_cargo(m, cargo, mats, lod):
    """Folded 4-pontoon US Ribbon Bridge interior bay (aluminum-alloy roadway + NATO olive pontoons).

    Features sleek beveled aluminum-alloy boat hulls, visible light brushed-aluminum roadway inner
    deck edge, clean recessed fold seam, discrete hinge knuckles, top hatches, mooring cleats,
    and NATO yellow/black rear oversized-cargo chevrons.
    """
    pontoon, aluminum, steel, yellow, black = (
        mats["pontoon"], mats["aluminum"], mats["steel"], mats["hazard_yellow"], mats["hazard_black"],
    )
    px, py, pz = CRADLE_PIVOT
    z0, z1 = BAY_FRONT_Z - pz, BAY_REAR_Z - pz
    ly0, ly1 = BAY_LOWER_Y[0] - py, BAY_LOWER_Y[1] - py
    uy0, uy1 = BAY_UPPER_Y[0] - py, BAY_UPPER_Y[1] - py
    hw = BAY_HALF_WIDTH

    if lod == 2:
        lower_sec = [
            (-hw * 0.88, ly0), (hw * 0.88, ly0),
            (hw, ly0 + 0.24), (hw, ly1), (-hw, ly1), (-hw, ly0 + 0.24),
        ]
        prism_z(m, "RibbonLowerBlock", lower_sec, z0, z1, pontoon, cargo)
        for sign in (-1, 1):
            x_in, x_out = sorted((sign * 0.14, sign * hw))
            upper_sec = [
                (x_in, uy0), (x_out, uy0),
                (x_out, uy1 - 0.24), (sign * 0.76, uy1), (x_in, uy0 + 0.28),
            ]
            prism_z(m, "RibbonUpperHalf", upper_sec, z0 + 0.06, z1 - 0.06, pontoon, cargo, tint=0.95)
        box_cradle(m, "RearHazardStrip", -1.16, 1.16, BAY_LOWER_Y[0] + 0.22, BAY_LOWER_Y[0] + 0.38, BAY_REAR_Z, BAY_REAR_Z + 0.03, yellow, cargo)
        return

    # 1. Lower inner aluminum roadway pontoons with exposed brushed-aluminum deck plates
    for sign in (-1, 1):
        if sign > 0:
            sec = [
                (0.06, ly0), (hw - 0.18, ly0),
                (hw, ly0 + 0.26), (hw, ly1), (0.06, ly1),
            ]
            bow_sec = [
                (0.09, ly0 + 0.24), (hw - 0.26, ly0 + 0.24),
                (hw - 0.07, ly0 + 0.44), (hw - 0.07, ly1 - 0.04), (0.09, ly1 - 0.04),
            ]
        else:
            sec = [
                (-hw, ly0 + 0.26), (-hw + 0.18, ly0),
                (-0.06, ly0), (-0.06, ly1), (-hw, ly1),
            ]
            bow_sec = [
                (-hw + 0.07, ly0 + 0.44), (-hw + 0.26, ly0 + 0.24),
                (-0.09, ly0 + 0.24), (-0.09, ly1 - 0.04), (-hw + 0.07, ly1 - 0.04),
            ]
        loft_sections(
            m, "LowerPontoonHull",
            [(z0, bow_sec), (z0 + 0.44, sec), (z1 - 0.44, sec), (z1, bow_sec)],
            pontoon, cargo, tint=0.96,
        )
        # Signature lighter brushed-aluminum US Ribbon Bridge roadway edge visible along the fold seam
        dx0, dx1 = sorted((sign * 0.08, sign * (hw - 0.04)))
        box_cradle(m, "AluminumDeckTrim", dx0, dx1, BAY_LOWER_Y[1] - 0.045, BAY_LOWER_Y[1] + 0.012, BAY_FRONT_Z + 0.34, BAY_REAR_Z - 0.34, aluminum, cargo)

    # 2. Upper folded outer bow pontoons (sleeker angled US Ribbon Bridge aluminum profile)
    for sign in (-1, 1):
        if sign > 0:
            u_sec = [
                (0.12, uy0), (hw, uy0),
                (hw, uy1 - 0.32), (0.88, uy1), (0.56, uy1), (0.12, uy0 + 0.22),
            ]
            u_bow = [
                (0.16, uy0 + 0.06), (hw - 0.08, uy0 + 0.06),
                (hw - 0.08, uy1 - 0.46), (0.84, uy1 - 0.18), (0.60, uy1 - 0.18), (0.16, uy0 + 0.18),
            ]
        else:
            u_sec = [
                (-hw, uy0), (-0.12, uy0),
                (-0.12, uy0 + 0.22), (-0.56, uy1), (-0.88, uy1), (-hw, uy1 - 0.32),
            ]
            u_bow = [
                (-hw + 0.08, uy0 + 0.06), (-0.16, uy0 + 0.06),
                (-0.16, uy0 + 0.18), (-0.60, uy1 - 0.18), (-0.84, uy1 - 0.18), (-hw + 0.08, uy1 - 0.46),
            ]
        loft_sections(
            m, "UpperPontoonHull",
            [(z0 + 0.04, u_bow), (z0 + 0.58, u_sec), (z1 - 0.58, u_sec), (z1 - 0.04, u_bow)],
            pontoon, cargo, tint=1.02,
        )
        # Twin brushed-aluminum keel wear runners along the top flat of each folded outer pontoon
        for rx_in, rx_out in ((0.58, 0.63), (0.81, 0.86)):
            kx0, kx1 = sorted((sign * rx_in, sign * rx_out))
            box_cradle(m, "RibbonWearRunner", kx0, kx1, BAY_UPPER_Y[1] - 0.01, BAY_UPPER_Y[1] + 0.022, BAY_FRONT_Z + 0.58, BAY_REAR_Z - 0.58, aluminum, cargo)
        if lod == 0:
            # Circular aluminum ballast/inspection hatches between top keel runners
            for hz in (0.82, 2.16, 3.50):
                hx_c = sign * 0.72
                tube_y(m, "RibbonHatchRim", 0.095, BAY_UPPER_Y[1] - py, BAY_UPPER_Y[1] + 0.026 - py, (hx_c, hz - pz), aluminum, cargo, 10)
                box_cradle(m, "RibbonHatchLock", hx_c - 0.068, hx_c + 0.068, BAY_UPPER_Y[1] + 0.024, BAY_UPPER_Y[1] + 0.038, hz - 0.013, hz + 0.013, steel, cargo)
            # Fore and aft mooring cleats / lifting eyes
            for cz in (0.38, 3.96):
                cx0, cx1 = sorted((sign * 0.67, sign * 0.77))
                box_cradle(m, "MooringCleatBase", cx0, cx1, BAY_UPPER_Y[1] - 0.005, BAY_UPPER_Y[1] + 0.030, cz - 0.055, cz + 0.055, steel, cargo)
                box_cradle(m, "MooringCleatHorn", cx0 + 0.014, cx1 - 0.014, BAY_UPPER_Y[1] + 0.028, BAY_UPPER_Y[1] + 0.048, cz - 0.10, cz + 0.10, steel, cargo)

    # 3. Clean recessed fold shadow seam, olive-painted discrete hinge knuckles, and corrugated hull ribs
    hinge_z_list = (0.12, 0.94, 1.76, 2.58, 3.40, 4.18) if lod == 0 else (0.32, 2.16, 4.00)
    for sign in (-1, 1):
        sx0, sx1 = sorted((sign * (hw - 0.04), sign * (hw - 0.004)))
        box_cradle(m, "FoldSeamRecess", sx0, sx1, BAY_LOWER_Y[1] - 0.01, BAY_UPPER_Y[0] + 0.01, BAY_FRONT_Z + 0.44, BAY_REAR_Z - 0.44, mats["cavity"], cargo)
        for hz in hinge_z_list:
            tube_z(m, "SideHingeKnuckle", 0.044, hz - 0.12 - pz, hz + 0.12 - pz, (sign * (hw + 0.036), BAY_LOWER_Y[1] + 0.015 - py), pontoon, cargo, (8, 6)[lod])
            if lod == 0:
                px0, px1 = sorted((sign * (hw - 0.005), sign * (hw + 0.032)))
                box_cradle(m, "HingeBracketLower", px0, px1, BAY_LOWER_Y[1] - 0.10, BAY_LOWER_Y[1] - 0.01, hz - 0.08, hz + 0.08, aluminum, cargo)
                box_cradle(m, "HingeBracketUpper", px0, px1, BAY_UPPER_Y[0] + 0.01, BAY_UPPER_Y[0] + 0.10, hz - 0.08, hz + 0.08, aluminum, cargo)
                rx0, rx1 = sorted((sign * hw, sign * (hw + 0.024)))
                box_cradle(m, "LowerHullRib", rx0, rx1, BAY_LOWER_Y[0] + 0.28, BAY_LOWER_Y[1] - 0.11, hz - 0.024, hz + 0.024, pontoon, cargo, tint=0.88)
                box_cradle(m, "UpperHullRib", rx0, rx1, BAY_UPPER_Y[0] + 0.11, BAY_UPPER_Y[1] - 0.34, hz - 0.024, hz + 0.024, pontoon, cargo, tint=0.90)

    # 4. Central spine deck latches, end coupling locks, and lower cradle turnbuckle clamps
    for z in (BAY_FRONT_Z + 0.72, BAY_FRONT_Z + 2.48, BAY_REAR_Z - 0.72):
        box_cradle(m, "TopLockLatch", -0.22, 0.22, BAY_UPPER_Y[0] + 0.16, BAY_UPPER_Y[0] + 0.28, z - 0.075, z + 0.075, aluminum, cargo)
    if lod == 0:
        for end_z in (BAY_FRONT_Z + 0.02, BAY_REAR_Z - 0.04):
            for sign in (-1, 1):
                cx0, cx1 = sorted((sign * 0.44, sign * 0.64))
                box_cradle(m, "CouplingLock", cx0, cx1, BAY_LOWER_Y[1] - 0.15, BAY_LOWER_Y[1] + 0.05, end_z - 0.045, end_z + 0.045, aluminum, cargo)
        for sign in (-1, 1):
            bx0, bx1 = sorted((sign * (hw - 0.16), sign * (hw - 0.02)))
            for z in (0.34, 2.16, 3.92):
                box_cradle(m, "CradleClampBracket", bx0, bx1, 1.40, 1.60, z - 0.045, z + 0.045, steel, cargo)
                tube_y(m, "CradleTurnbuckle", 0.020, 1.44 - py, 1.80 - py, (sign * (hw - 0.04), z - pz), steel, cargo, 6)

    # 5. Side hull rigging tie-down loops & rear NATO yellow/black hazard panels
    if lod == 0:
        for sign in (-1, 1):
            for gz in (0.48, 3.84):
                gx0, gx1 = sorted((sign * (hw - 0.01), sign * (hw + 0.035)))
                box_cradle(m, "HullTieDownLoop", gx0, gx1, BAY_LOWER_Y[0] + 0.34, BAY_LOWER_Y[0] + 0.40, gz - 0.10, gz + 0.10, steel, cargo)
    for sign in (-1, 1):
        hx0, hx1 = sorted((sign * 0.56, sign * 1.18))
        box_cradle(m, "HazardPlateYellow", hx0, hx1, BAY_LOWER_Y[0] + 0.30, BAY_LOWER_Y[0] + 0.54, BAY_REAR_Z - 0.01, BAY_REAR_Z + 0.02, yellow, cargo)
        if lod == 0:
            for k in range(3):
                sx = min(hx0, hx1) + 0.06 + k * 0.20
                box_cradle(m, "HazardStripeBlack", sx, sx + 0.09, BAY_LOWER_Y[0] + 0.32, BAY_LOWER_Y[0] + 0.52, BAY_REAR_Z + 0.015, BAY_REAR_Z + 0.03, black, cargo)


# ----------------------------------------------------------------------------
# Running gear (US Army 14.00-20 6x6 military off-road tires)
# ----------------------------------------------------------------------------


def road_wheel(m, sign, z, mats, parent, lod):
    x = sign * WHEEL_X
    y, r = WHEEL_Y, WHEEL_R
    hw = TIRE_WIDTH / 2.0
    sides = (18, 10, 8)[lod]
    rim_r = r * 0.52
    if lod == 2:
        tire_band(m, "Tire", x, y, z, "x", sign, [(-hw, r), (hw, r)], sides, mats["rubber"], parent)
        m.add_disc("TireWall", r * 0.95, (x + sign * hw, y, z), mats["rubber"], "x", sides, parent, float(sign))
        return
    tire_band(m, "TireCarcass", x, y, z, "x", sign, tire_profile(lod, hw, r, rim_r), sides, mats["rubber"], parent, tint=0.92)
    rim_x = x + sign * hw * 0.56
    m.add_disc("RimShadow", rim_r * 1.02, (rim_x, y, z), mats["cavity"], "x", sides, parent, float(sign))
    m.add_disc("RimDish", rim_r * 0.90, (rim_x + sign * 0.012, y, z), mats["paint"], "x", sides, parent, float(sign))
    # US 5-ton Rockwell planetary axle hub cap
    m.add_cylinder(
        "AxleHub", r * 0.24, 0.10, (rim_x + sign * 0.050, y, z),
        mats["steel"], "x", max(6, sides // 2), parent=parent, caps="pos" if sign > 0 else "neg",
    )
    if lod == 0:
        lugs = 18
        for i in range(lugs):
            a = -math.pi / 2.0 + i * math.tau / lugs
            radial = (0.0, math.sin(a), math.cos(a))
            tangent = (0.0, math.cos(a), -math.sin(a))
            center = (x, y + radial[1] * (r - 0.016), z + radial[2] * (r - 0.016))
            obox(m, "TireLug", center, ((1.0, 0.0, 0.0), radial, tangent), (TIRE_WIDTH * 0.44, 0.016, 0.048), mats["rubber"], parent, tint=0.82)
        for i in range(10):
            a = i * math.tau / 10
            m.add_disc(
                "RimBolt", 0.015,
                (rim_x + sign * 0.020, y + rim_r * 0.68 * math.sin(a), z + rim_r * 0.68 * math.cos(a)),
                mats["steel"], "x", 4, parent, float(sign),
            )


def build_running_gear(m, side, sign, mats, lod):
    for z in AXLE_Z:
        first = len(m.parts)
        road_wheel(m, sign, z, mats, side, lod)
        tag_wheel(m, first, (WHEEL_Y, z), WHEEL_R)


# ----------------------------------------------------------------------------
# Weathering, assembly, measurement, and export
# ----------------------------------------------------------------------------


def bake_wear_and_grime(m, glass=None):
    motion = getattr(m, "motion", {})
    for index, (node_id, parent, mat, points, normals, indices, colors) in enumerate(m.parts):
        pts = np.asarray(points, dtype=float)
        info = motion.get(node_id)
        if mat == glass:
            colors = [(0.9, 0.9, 0.9, 0.0)] * len(points)
        elif info is not None and info[0] == "wheel":
            _, (cy, cz), r = info
            rad = np.hypot(pts[:, 1] - cy, pts[:, 2] - cz) / max(r, 1e-6)
            ao = np.clip(0.70 + 0.26 * rad, 0.65, 0.96)
            dirt = np.clip(0.30 + 0.36 * rad**1.5, 0.24, 0.70)
            colors = [(float(a), float(a), float(a), float(d)) for a, d in zip(ao, dirt)]
        else:
            cols = np.asarray(colors, dtype=float)
            nrms = np.asarray(normals, dtype=float)
            hx = np.sin(pts[:, 0] * 6.3 + pts[:, 2] * 4.7 + pts[:, 1] * 8.1)
            hy = np.cos(pts[:, 0] * 13.7 - pts[:, 2] * 11.3 + pts[:, 1] * 5.9)
            micro = 1.0 + 0.040 * hx + 0.018 * hy
            upward = np.clip(nrms[:, 1], 0.0, 1.0)
            rgb = np.clip(cols[:, :3] * (micro * (1.0 + 0.05 * upward))[:, None], 0.18, 1.15)
            splash = np.clip((1.45 - pts[:, 1]) / 1.10, 0.0, 1.0) * (0.18 + 0.14 * np.abs(hx))
            alpha = np.clip(cols[:, 3] + splash, 0.0, 1.0)
            colors = [(float(c[0]), float(c[1]), float(c[2]), float(a)) for c, a in zip(rgb, alpha)]
        m.parts[index] = (node_id, parent, mat, points, normals, indices, colors)


def build_markings(m, hull, cargo):
    """Authentic US Army Cold War PNG stencil decals via MarkingAtlas (stars, US ARMY, 562 ENGR, MLC 30, bumper codes)."""
    atlas = MarkingAtlas(512, 512)
    stencil = (228, 224, 210, 255)
    # 1. White 5-pointed US Army star (cab doors)
    atlas.star((0.0, 0.0, 0.45, 0.45), fill=stencil)
    # 2. Stencil lettering for hood & folded Ribbon Bridge flanks
    atlas.text((0.46, 0.02, 0.98, 0.22), "US ARMY", fill=stencil)
    atlas.text((0.46, 0.24, 0.98, 0.46), "562 ENGR", fill=stencil)
    # 3. Tactical front bumper codes
    atlas.text((0.02, 0.50, 0.48, 0.68), "7A-562E", fill=stencil)
    atlas.text((0.52, 0.50, 0.98, 0.68), "HQ-14", fill=stencil)
    # 4. Bridge bay stencil (rear/side of folded Ribbon Bridge)
    atlas.text((0.38, 0.74, 0.98, 0.96), "BAY 4  B-14", fill=stencil)
    # 5. NATO yellow circular MLC 30 bridge weight classification plate
    x0, y0, x1, y1 = atlas._box((0.02, 0.70, 0.34, 0.98))
    pad = (x1 - x0) * 0.04
    atlas.draw.ellipse((x0 + pad, y0 + pad, x1 - pad, y1 - pad), fill=(214, 170, 48, 255), outline=(24, 24, 22, 255), width=max(4, int((x1 - x0) * 0.05)))
    atlas.text((0.06, 0.74, 0.30, 0.94), "30", fill=(22, 22, 20, 255))

    material = decal_material(m, atlas, "M812_Markings")

    px, py, pz = CRADLE_PIVOT
    w = CAB_HALF_WIDTH - 0.05
    chamfer = 0.10

    def door_x(y):
        yb, yt = CAB_BOTTOM_Y, CAB_ROOF_Y - 0.10 - chamfer
        return CAB_HALF_WIDTH + (w - CAB_HALF_WIDTH) * (y - yb) / (yt - yb)

    # Door white star + hood US ARMY stencil (left & right)
    door_z = (CAB_FRONT_Z + CAB_REAR_Z) * 0.5 + 0.04
    door_y = 1.66
    # Door wall tilts inward by 0.05 m over 1.52 m height -> outward normal has tiny +Y component
    slope_y = 0.05 / 1.52
    for sign in (-1, 1):
        n_door = (float(sign), slope_y, 0.0)
        add_decal(
            m, "DoorStarDecal", hull,
            (sign * (door_x(door_y) + 0.012), door_y, door_z),
            n_door, (0.0, 1.0, 0.0), (0.30, 0.30), (0.0, 0.0, 0.45, 0.45), material,
        )
        # Hood side "US ARMY" stencil above louvers
        add_decal(
            m, "HoodStencilDecal", hull,
            (sign * (HOOD_HALF_WIDTH + 0.012), 1.84, (NOSE_Z + CAB_FRONT_Z) * 0.5 + 0.06),
            (float(sign), 0.0, 0.0), (0.0, 1.0, 0.0), (0.58, 0.13), (0.46, 0.02, 0.98, 0.22), material,
        )
        # Folded Ribbon Bridge upper flank stencils ("562 ENGR" & "BAY 4  B-14") cleanly inside rib panels
        bay_x = sign * (BAY_HALF_WIDTH + 0.014)
        add_decal(
            m, "BayUnitDecal", cargo,
            (bay_x, BAY_UPPER_Y[0] + 0.28 - py, 1.35 - pz),
            (float(sign), 0.0, 0.0), (0.0, 1.0, 0.0), (0.72, 0.17), (0.46, 0.24, 0.98, 0.46), material,
        )
        add_decal(
            m, "BayIdDecal", cargo,
            (bay_x, BAY_UPPER_Y[0] + 0.28 - py, 2.99 - pz),
            (float(sign), 0.0, 0.0), (0.0, 1.0, 0.0), (0.70, 0.16), (0.38, 0.74, 0.98, 0.96), material,
        )

    # Front bumper tactical codes ("7A-562E" left, "HQ-14" right) + yellow NATO "30" MLC disc
    bumper_y_mid = (BUMPER_Y[0] + BUMPER_Y[1]) * 0.5
    add_decal(
        m, "BumperLeftCode", hull,
        (-0.78, bumper_y_mid, FRONT_Z + 0.072),
        (0.0, 0.0, -1.0), (0.0, 1.0, 0.0), (0.32, 0.10), (0.02, 0.50, 0.48, 0.68), material,
    )
    add_decal(
        m, "BumperRightCode", hull,
        (0.78, bumper_y_mid, FRONT_Z + 0.072),
        (0.0, 0.0, -1.0), (0.0, 1.0, 0.0), (0.28, 0.10), (0.52, 0.50, 0.98, 0.68), material,
    )
    add_decal(
        m, "NatoMlc30Decal", hull,
        (0.50, BUMPER_Y[1] + 0.14, NOSE_Z - 0.056),
        (0.0, 0.0, -1.0), (0.0, 1.0, 0.0), (0.20, 0.20), (0.02, 0.70, 0.34, 0.98), material,
    )


def build_m812_ribbon_lod(lod=0, output_dir=None):
    m = GltfModel(f"M812Ribbon_LOD{lod}")
    m.data["asset"]["generator"] = "Dead Ground M812 Ribbon Bridge model authoring"
    mats = materials(m)

    hull = m.node("Hull")
    left = m.node("LeftTrack")
    right = m.node("RightTrack")
    cradle = m.node("LaunchCradle", CRADLE_PIVOT, hull)
    cargo = m.node("PontoonCargo", (0.0, 0.0, 0.0), cradle)

    build_chassis(m, hull, mats, lod)
    build_front(m, hull, mats, lod)
    build_cab(m, hull, mats, lod)
    build_winch_and_spare(m, hull, mats, lod)
    build_launch_cradle(m, cradle, mats, lod)
    build_pontoon_cargo(m, cargo, mats, lod)
    build_running_gear(m, left, -1, mats, lod)
    build_running_gear(m, right, 1, mats, lod)

    bake_vertex_shading(m, gear_nodes=("LeftTrack", "RightTrack"), max_edge=(0.52, None, None)[lod])
    bake_wear_and_grime(m, glass=mats["glass"])
    emit_motion_parts(m)
    if lod < 2:
        build_markings(m, hull, cargo)

    name = "m812_ribbon.glb" if lod == 0 else f"m812_ribbon_lod{lod}.glb"
    out_dir = Path(output_dir) if output_dir else DEFAULT_OUTPUT_DIR
    out_dir.mkdir(parents=True, exist_ok=True)
    stats = m.save(out_dir / name)
    stats["lod"] = lod
    stats["role"] = ("close", "rts", "distant")[lod]
    stats["triangle_budget"] = LOD_BUDGETS[lod]
    return stats


def wheel_wrap_period(wheel_radius, target=1000.0):
    circumference = math.tau * wheel_radius
    return max(1, round(target / circumference)) * circumference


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
    lods = [build_m812_ribbon_lod(lod, out_dir) for lod in range(3)]
    bounds = measure_glb(out_dir / "m812_ribbon.glb")
    lo, hi = bounds["min"], bounds["max"]
    manifest = {
        "asset": "US Army M812 Ribbon Bridge Transporter on extended M809 5-ton 6x6 chassis",
        "configuration": "Extended M809 6x6 bridge transporter with 14.00-20 military tires, front recovery winch, slanted front fenders with recessed headlights, canvas-top US cab with West Coast mirrors, passenger-side air cleaner and heat-shielded vertical exhaust, twin-boom hydraulic launch cradle, and folded 4-pontoon US Ribbon Bridge aluminum bay",
        "units": "meters",
        "up": "+Y",
        "forward": "-Z",
        "right": "+X",
        "ground_y": 0.0,
        "node_scale": "1 on every node; no node rotation in the rest pose",
        "color_authoring": "sRGB hex converted to linear glTF factors",
        "vertex_colors": "rgb: tint x baked ambient occlusion x panel variation, a: dirt mask",
        "reference_anchors": {
            "overall_length_meters": REFERENCE_LENGTH,
            "chassis_width_meters": REFERENCE_CHASSIS_WIDTH,
            "travel_width_meters": REFERENCE_TRAVEL_WIDTH,
            "travel_height_meters": REFERENCE_TRAVEL_HEIGHT,
            "cab_height_meters": REFERENCE_CAB_HEIGHT,
            "ground_clearance_meters": REFERENCE_CLEARANCE,
            "wheelbase_front_to_mid_meters": round(AXLE_Z[1] - AXLE_Z[0], 4),
            "rear_axle_spacing_meters": round(AXLE_Z[2] - AXLE_Z[1], 4),
            "wheel_track_meters": TRACK,
            "wheel_radius_meters": WHEEL_R,
            "tire_width_meters": TIRE_WIDTH,
        },
        "measured": {
            "bounds_min": lo,
            "bounds_max": hi,
            "overall_length_meters": round(hi[2] - lo[2], 4),
            "overall_width_meters": round(hi[0] - lo[0], 4),
            "travel_height_meters": round(hi[1], 4),
            "lowest_point_meters": round(lo[1], 4),
            "cab_roof_meters": CAB_ROOF_Y,
        },
        "rig": {
            "LaunchCradle": {
                "role": "rear twin-boom hydraulic tilt launching cradle",
                "parent": "Hull",
                "local_position": list(CRADLE_PIVOT),
                "axis": "+X",
            },
            "PontoonCargo": {
                "role": "folded 4-pontoon US Ribbon Bridge interior bay (toggle visibility when bridge is deployed)",
                "parent": "LaunchCradle",
                "local_position": [0.0, 0.0, 0.0],
            },
            "wheels": {
                "left_parent": "LeftTrack",
                "right_parent": "RightTrack",
                "axle_z": list(AXLE_Z),
                "motion_mesh_pattern": "*_Motion_*",
            },
        },
        "lods": lods,
        "track_gauge_meters": TRACK,
        "track_wrap_meters": wheel_wrap_period(WHEEL_R),
    }
    (out_dir / "manifest.json").write_text(json.dumps(manifest, indent=2) + "\n")
    return manifest


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--output-dir", type=Path, default=None)
    args = parser.parse_args()
    result = generate_all(args.output_dir)
    for item in result["lods"]:
        print(f"{item['file']}: {item['triangles']} triangles (budget {item['triangle_budget']}), {item['mesh_parts']} parts, {item['bytes']} bytes")
    print("measured:", json.dumps(result["measured"]))
