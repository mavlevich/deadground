"""Procedural Soviet KrAZ-255B PMP pontoon bridge park (river bay carrier), 3 authored LODs.

Coordinates: meters, +Y up, -Z forward, +X right, ground plane at Y = 0. Every node has unit scale
and no rotation in the rest pose.

Node hierarchy:
- Hull: chassis rails, axles, bumper, crocodile hood, front wings with fender-top headlight pods,
  angular KrAZ-255B cab, twin fuel tanks, behind-cab hydraulic winch and spare wheel rack.
- LeftTrack / RightTrack: 6x6 wide-profile 1300x530-533 balloon wheels emitted as *_Motion_*
  meshes for the shared vehicle_weathering_motion shader.
- LaunchCradle (child of Hull, pivoted at rear tilt hinge): longitudinal roller launch bed and
  rear guide rollers.
- PontoonCargo (child of LaunchCradle): folded 4-pontoon PMP river bay (two lower inner pontoons
  and two upper folded outer pontoons with beveled keels, side hinge knuckles, deck ribs, and rear
  hazard plates) so runtime visuals can hide or launch the cargo when the bridge is deployed.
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
    bake_vertex_shading,
    emit_motion_parts,
    hex_section,
    loft_sections,
    obox,
    tag_wheel,
)

DEFAULT_OUTPUT_DIR = _THIS_DIR.parents[1] / "src/Game.Godot/Assets/Vehicles/PmpKraz255"

# ----------------------------------------------------------------------------
# Reference layout in meters (+Y up, -Z forward, +X right, ground at Y = 0)
# Published KrAZ-255B PMP river-bay carrier dimensions:
#   Overall length: 9.29 m, chassis width: 2.75 m, folded bay width: ~2.92 m,
#   travel height: ~3.42 m, cab height: 2.94 m, ground clearance: 0.36 m,
#   wheelbase: 4.60 + 1.40 m, track: 2.16 m, 1300x530-533 balloon tires.
# ----------------------------------------------------------------------------

REFERENCE_LENGTH = 9.29
REFERENCE_CHASSIS_WIDTH = 2.75
REFERENCE_TRAVEL_WIDTH = 2.92
REFERENCE_TRAVEL_HEIGHT = 3.42
REFERENCE_CAB_HEIGHT = 2.94
REFERENCE_CLEARANCE = 0.36

FRONT_Z = -4.645
NOSE_Z = -4.36
REAR_Z = 4.645
HALF_WIDTH = REFERENCE_CHASSIS_WIDTH / 2.0  # 1.375 m

WHEEL_R = 0.65                              # VI-3 1300x530-533 wide off-road balloon tires
TIRE_WIDTH = 0.53
TRACK = 2.16                                # center-to-center wheel track (outer face at +/-1.345 m)
WHEEL_X = TRACK / 2.0
WHEEL_Y = WHEEL_R
AXLE_Z = (-3.15, 1.45, 2.85)               # 4.60 m front-to-mid, 1.40 m rear bogie tandem
AXLE_DROP = WHEEL_Y - REFERENCE_CLEARANCE

FRAME_Y = (0.94, 1.22)
BUMPER_Y = (0.88, 1.18)

HOOD_HALF_WIDTH = 0.58                      # long squared KrAZ-255B crocodile hood
HOOD_FRONT_TOP_Y = 2.04
HOOD_REAR_TOP_Y = 2.16
WING_TOP_Y = 1.72                           # flat-topped angular front wings
ARCH_TOP_Y = WHEEL_Y + WHEEL_R + 0.14       # 1.44 m
GRILLE_Y = (1.24, 1.98)

CAB_FRONT_Z = -2.34
CAB_REAR_Z = -1.14
CAB_BOTTOM_Y = 1.06
CAB_BELT_Y = 2.18
CAB_ROOF_Y = REFERENCE_CAB_HEIGHT
CAB_HALF_WIDTH = 1.06
CAB_RAKE = 0.12
MIRROR_X = 1.38

WINCH_Z = (-1.08, -0.44)
SPARE_CENTER = (-0.64, FRAME_Y[1] + 0.04 + WHEEL_R * 0.88, -0.76)

# Rear tilt cradle pivot (world coordinates)
CRADLE_PIVOT = (0.0, 1.32, 3.65)
CRADLE_Z_WORLD = (-0.36, 4.44)
CRADLE_TOP_Y = 1.50

# Folded PMP river bay (world coordinates, built in LaunchCradle / PontoonCargo space)
BAY_FRONT_Z = -0.26
BAY_REAR_Z = 4.56
BAY_LOWER_Y = (1.52, 2.46)
BAY_UPPER_Y = (2.49, 3.40)
BAY_HALF_WIDTH = 1.36                       # hinge knuckles reach ~1.46 m -> 2.92 m overall

LOD_BUDGETS = (14500, 4200, 900)


def materials(m):
    return {
        "paint": m.material("PmpKraz_Paint", "565c3b", metal=0.14, rough=0.74),
        "pontoon": m.material("PmpKraz_Pontoon", "4c5639", metal=0.22, rough=0.66),
        "deck_steel": m.material("PmpKraz_DeckSteel", "3b4037", metal=0.42, rough=0.60),
        "rubber": m.material("PmpKraz_Rubber", "232421", metal=0.02, rough=0.92),
        "steel": m.material("PmpKraz_DarkSteel", "30342d", metal=0.50, rough=0.50),
        "glass": m.material("PmpKraz_Optics", "1d2a30", metal=0.25, rough=0.14),
        "cavity": m.material("PmpKraz_Cavity", "121310", metal=0.05, rough=0.98),
        "marker_red": m.material("PmpKraz_TailRed", "9b261c", metal=0.10, rough=0.42),
        "hazard_white": m.material("PmpKraz_HazardWhite", "c7c2ae", metal=0.04, rough=0.68),
        "lamp": m.material("PmpKraz_Lamp", "c4bfa2", metal=0.30, rough=0.22),
        "amber": m.material("PmpKraz_Amber", "c88420", metal=0.15, rough=0.32),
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
    tread = 0.975 if lod == 0 else 1.0
    return [
        (-hw * 0.78, rim_r),
        (-hw, r * 0.76),
        (-hw * 0.88, r * tread),
        (hw * 0.88, r * tread),
        (hw, r * 0.76),
        (hw * 0.78, rim_r),
    ]


# ----------------------------------------------------------------------------
# Chassis, front nose, cab, and behind-cab winch rack
# ----------------------------------------------------------------------------


def build_chassis(m, hull, mats, lod):
    paint, steel, red, rubber = mats["paint"], mats["steel"], mats["marker_red"], mats["rubber"]
    for sign in (-1, 1):
        box(m, "FrameRail", sign * 0.46 - 0.07, sign * 0.46 + 0.07, FRAME_Y[0], FRAME_Y[1], NOSE_Z - 0.08, 4.25, steel, hull)
    if lod < 2:
        for z in (-4.20, -2.35, -0.65, 0.55, 2.15, 3.65, 4.18):
            box(m, "FrameCross", -0.39, 0.39, FRAME_Y[0] + 0.04, FRAME_Y[1] - 0.04, z - 0.06, z + 0.06, steel, hull)
        for z in AXLE_Z:
            tube_x(m, "Axle", 0.09, -WHEEL_X + 0.22, WHEEL_X - 0.22, (WHEEL_Y, z), steel, hull, (10, 6)[lod])
            box(m, "AxleDiff", -0.25, 0.25, WHEEL_Y - AXLE_DROP, WHEEL_Y + 0.20, z - 0.20, z + 0.20, steel, hull)
        for sign in (-1, 1):
            box(m, "BogieSpring", sign * 0.66 - 0.07, sign * 0.66 + 0.07, 0.80, 0.94, AXLE_Z[1] - 0.62, AXLE_Z[2] + 0.62, steel, hull)
            box(m, "FrontSpring", sign * 0.50 - 0.05, sign * 0.50 + 0.05, 0.82, 0.95, AXLE_Z[0] - 0.70, AXLE_Z[0] + 0.70, steel, hull)

    # Heavy KrAZ front channel bumper with swept-back beveled outer tips and winch fairlead
    bumper_xz = [
        (-HALF_WIDTH + 0.02, FRONT_Z + 0.14),
        (-HALF_WIDTH + 0.28, FRONT_Z),
        (HALF_WIDTH - 0.28, FRONT_Z),
        (HALF_WIDTH - 0.02, FRONT_Z + 0.14),
        (HALF_WIDTH - 0.02, FRONT_Z + 0.26),
        (-HALF_WIDTH + 0.02, FRONT_Z + 0.26),
    ]
    prism_y(m, "FrontBumper", bumper_xz, BUMPER_Y[0], BUMPER_Y[1], paint, hull, tint=0.90)
    if lod < 2:
        box(m, "SkidPlate", -0.78, 0.78, 0.56, BUMPER_Y[0], FRONT_Z + 0.14, FRONT_Z + 0.24, steel, hull)
        box(m, "BumperFairlead", -0.24, 0.24, BUMPER_Y[0] + 0.05, BUMPER_Y[1] - 0.05, FRONT_Z - 0.04, FRONT_Z + 0.02, steel, hull)
    if lod == 0:
        for sign in (-1, 1):
            box(m, "TowShackle", sign * 0.52 - 0.05, sign * 0.52 + 0.05, BUMPER_Y[0] + 0.04, BUMPER_Y[1] - 0.02, FRONT_Z - 0.05, FRONT_Z + 0.02, steel, hull)
            # Signature vertical corner width-marker poles on beveled bumper ends
            px = sign * (HALF_WIDTH - 0.09)
            pz = FRONT_Z + 0.18
            tube_y(m, "WidthPole", 0.015, BUMPER_Y[1], BUMPER_Y[1] + 0.72, (px, pz), steel, hull, 6)
            m.add_cylinder("WidthPoleTip", 0.026, 0.05, (px, BUMPER_Y[1] + 0.74, pz), mats["hazard_white"], "y", 6, parent=hull)

    # Twin cylindrical 165L side fuel tanks with ribbed cab entry step plate and stirrup rung
    for sign in (-1, 1):
        if lod < 2:
            tank_z0, tank_z1 = CAB_FRONT_Z + 0.16, CAB_REAR_Z + 0.14
            tube_z(m, "FuelTank", 0.25, tank_z0, tank_z1, (sign * 0.88, 0.77), paint, hull, (12, 8)[lod])
            # Upper grated steel cab entry step atop fuel tank right below cab door
            ux0, ux1 = sorted((sign * 0.90, sign * 1.24))
            box(m, "CabEntryStep", ux0, ux1, 1.02, 1.06, CAB_FRONT_Z + 0.16, CAB_REAR_Z - 0.10, steel, hull)
            # Lower boarding stirrup rung and vertical steel hanger straps
            lx0, lx1 = sorted((sign * 1.04, sign * 1.25))
            box(m, "CabLowerStep", lx0, lx1, 0.54, 0.58, CAB_FRONT_Z + 0.28, CAB_REAR_Z - 0.24, steel, hull)
            if lod == 0:
                hx0, hx1 = sorted((sign * 1.15, sign * 1.19))
                for hz in (CAB_FRONT_Z + 0.32, CAB_REAR_Z - 0.28):
                    box(m, "CabStepHanger", hx0, hx1, 0.56, 1.04, hz - 0.02, hz + 0.02, steel, hull)
                # Tank mounting bands and step anti-slip ribs
                for sz in (tank_z0 + 0.24, tank_z1 - 0.24):
                    tube_z(m, "FuelTankStrap", 0.262, sz - 0.025, sz + 0.025, (sign * 0.88, 0.77), steel, hull, 12, caps="none")
                for k in range(5):
                    rz = CAB_FRONT_Z + 0.24 + k * 0.19
                    box(m, "CabStepRib", ux0 + 0.02, ux1 - 0.02, 1.055, 1.072, rz - 0.015, rz + 0.015, mats["deck_steel"], hull)
        x0, x1 = sorted((sign * 0.60, sign * 1.16))
        box(m, "SideLocker", x0, x1, 0.68, FRAME_Y[1], -0.45, AXLE_Z[1] - WHEEL_R - 0.16, paint, hull, tint=0.90)
        # Heavy rear tandem mudguards / splash shields over giant 1300x530 rear bogie tires
        mx0, mx1 = sorted((sign * 0.74, sign * (HALF_WIDTH - 0.01)))
        box(m, "RearMudguard", mx0, mx1, ARCH_TOP_Y - 0.04, ARCH_TOP_Y + 0.02, AXLE_Z[1] - WHEEL_R - 0.12, AXLE_Z[2] + WHEEL_R + 0.12, paint, hull, tint=0.93)
        if lod < 2:
            box(m, "RearMudFlap", mx0, mx1, 0.52, ARCH_TOP_Y - 0.04, AXLE_Z[2] + WHEEL_R + 0.10, AXLE_Z[2] + WHEEL_R + 0.14, rubber, hull)
            box(m, "TailLight", sign * 0.84 - 0.08, sign * 0.84 + 0.08, 0.96, 1.10, 4.18, 4.24, red, hull)
    box(m, "RearCrossBeam", -1.16, 1.16, 0.92, FRAME_Y[1], 4.12, 4.26, steel, hull)


def build_front(m, hull, mats, lod):
    """Distinctive KrAZ-255B long squared crocodile hood, flat angular fenders, and fender-top headlight pods."""
    paint, steel, cavity, lamp, amber = mats["paint"], mats["steel"], mats["cavity"], mats["lamp"], mats["amber"]
    chamfer = (0.14, 0.10, 0.0)[lod]
    w = HOOD_HALF_WIDTH
    front_sec = hex_section(w, 1.16, w - 0.03, HOOD_FRONT_TOP_Y, chamfer)
    rear_sec = hex_section(w + 0.05, 1.16, w + 0.02, HOOD_REAR_TOP_Y, chamfer)
    loft_sections(m, "Hood", [(NOSE_Z, front_sec), (CAB_FRONT_Z, rear_sec)], paint, hull)

    # Vertical flat KrAZ radiator grille with slatted bars
    box(m, "GrilleCavity", -0.46, 0.46, GRILLE_Y[0], GRILLE_Y[1], NOSE_Z - 0.025, NOSE_Z + 0.01, cavity, hull)
    if lod == 0:
        for i in range(9):
            gx = -0.40 + i * 0.10
            box(m, "GrilleVBar", gx - 0.014, gx + 0.014, GRILLE_Y[0] + 0.02, GRILLE_Y[1] - 0.02, NOSE_Z - 0.04, NOSE_Z - 0.015, paint, hull, tint=0.94)
        box(m, "GrilleHBar", -0.45, 0.45, 1.59, 1.63, NOSE_Z - 0.045, NOSE_Z - 0.015, paint, hull, tint=0.96)
        # Sloped center hood hinge spine following the crocodile hood rake
        spine_profile = [
            (NOSE_Z + 0.04, HOOD_FRONT_TOP_Y - 0.01),
            (CAB_FRONT_Z - 0.03, HOOD_REAR_TOP_Y - 0.01),
            (CAB_FRONT_Z - 0.03, HOOD_REAR_TOP_Y + 0.018),
            (NOSE_Z + 0.04, HOOD_FRONT_TOP_Y + 0.018),
        ]
        prism_x(m, "HoodCenterSeam", spine_profile, -0.022, 0.022, steel, hull)
        # Side cooling louver strips on hood flanks
        for sign in (-1, 1):
            lx = sign * (w + 0.022)
            for k in range(6):
                lz = NOSE_Z + 0.42 + k * 0.22
                box(m, "HoodLouver", lx - 0.014, lx + 0.014, 1.54, 1.84, lz, lz + 0.04, cavity, hull)

    # Signature angular KrAZ-255B wide front fenders: 3 convex segments forming a crisp flat-topped
    # trapezoidal wheel arch over the 1.30m balloon tire, plus rear rubber splash mudflap
    for sign in (-1, 1):
        x_in, x_out = sorted((sign * (HOOD_HALF_WIDTH - 0.02), sign * HALF_WIDTH))
        fender_front = [
            (NOSE_Z - 0.04, 1.18),
            (NOSE_Z - 0.04, 1.54),
            (NOSE_Z + 0.30, WING_TOP_Y),
            (AXLE_Z[0] - 0.53, WING_TOP_Y),
            (AXLE_Z[0] - 0.53, 1.54),
            (AXLE_Z[0] - 0.81, 1.18),
        ]
        prism_x(m, "FrontFenderFront", fender_front, x_in, x_out, paint, hull, tint=0.96)
        box(m, "FrontFenderBridge", x_in, x_out, 1.54, WING_TOP_Y, AXLE_Z[0] - 0.53, AXLE_Z[0] + 0.53, paint, hull, tint=0.96)
        fender_rear = [
            (AXLE_Z[0] + 0.53, 1.54),
            (AXLE_Z[0] + 0.53, WING_TOP_Y),
            (CAB_FRONT_Z + 0.04, WING_TOP_Y),
            (CAB_FRONT_Z + 0.04, 1.14),
            (CAB_FRONT_Z - 0.02, 1.14),
        ]
        prism_x(m, "FrontFenderRear", fender_rear, x_in, x_out, paint, hull, tint=0.95)
        if lod < 2:
            # Heavy vertical rubber splash mudflap behind the front balloon tire
            mx0, mx1 = sorted((sign * (HOOD_HALF_WIDTH + 0.08), sign * (HALF_WIDTH - 0.02)))
            box(m, "FrontMudFlap", mx0, mx1, 0.56, 1.16, CAB_FRONT_Z - 0.03, CAB_FRONT_Z + 0.01, mats["rubber"], hull)
        # Inner splash apron connecting hood base to fender
        ax0, ax1 = sorted((sign * (HOOD_HALF_WIDTH - 0.04), sign * (HOOD_HALF_WIDTH + 0.14)))
        box(m, "FenderApron", ax0, ax1, 1.18, WING_TOP_Y - 0.02, NOSE_Z + 0.04, CAB_FRONT_Z, paint, hull, tint=0.90)

        # Signature KrAZ boxed headlight pods perched ON TOP of each front fender
        px0, px1 = sorted((sign * 0.80, sign * 1.16))
        box(m, "HeadlightPod", px0, px1, WING_TOP_Y, WING_TOP_Y + 0.25, NOSE_Z + 0.18, NOSE_Z + 0.50, paint, hull, tint=0.92)
        lx = sign * 0.98
        sides = (10, 8, 6)[lod]
        m.add_disc("HeadlightLens", 0.095, (lx, WING_TOP_Y + 0.13, NOSE_Z + 0.172), lamp, "z", sides, hull, -1.0)
        if lod < 2:
            box(m, "TurnLamp", sign * 1.18 - 0.05, sign * 1.18 + 0.05, WING_TOP_Y, WING_TOP_Y + 0.10, NOSE_Z + 0.34, NOSE_Z + 0.46, amber, hull)
        if lod == 0:
            # Brush guard bars around fender-top headlight pod
            box(m, "LampGuardTop", px0 - 0.02, px1 + 0.02, WING_TOP_Y + 0.25, WING_TOP_Y + 0.275, NOSE_Z + 0.14, NOSE_Z + 0.18, steel, hull)
            box(m, "LampGuardBot", px0 - 0.02, px1 + 0.02, WING_TOP_Y + 0.02, WING_TOP_Y + 0.045, NOSE_Z + 0.14, NOSE_Z + 0.18, steel, hull)
            box(m, "LampGuardL", px0 - 0.02, px0 + 0.005, WING_TOP_Y + 0.02, WING_TOP_Y + 0.275, NOSE_Z + 0.14, NOSE_Z + 0.18, steel, hull)
            box(m, "LampGuardR", px1 - 0.005, px1 + 0.02, WING_TOP_Y + 0.02, WING_TOP_Y + 0.275, NOSE_Z + 0.14, NOSE_Z + 0.18, steel, hull)

    # Right-side air cleaner barrel and vertical exhaust stack
    if lod < 2:
        tube_y(m, "AirCleaner", 0.15, WING_TOP_Y, WING_TOP_Y + 0.44, (0.82, CAB_FRONT_Z - 0.26), steel, hull, (10, 6)[lod])
    tube_y(m, "ExhaustStack", 0.065, FRAME_Y[1], CAB_ROOF_Y + 0.18, (1.12, CAB_REAR_Z + 0.10), steel, hull, (10, 6, 6)[lod], caps="neg")


def cab_section(top_y, lod):
    chamfer = (0.10, 0.08, 0.0)[lod]
    return hex_section(CAB_HALF_WIDTH, CAB_BOTTOM_Y, CAB_HALF_WIDTH - 0.04, top_y, chamfer)


def build_cab(m, hull, mats, lod):
    paint, glass, steel, cavity, lamp, amber = (
        mats["paint"], mats["glass"], mats["steel"], mats["cavity"], mats["lamp"], mats["amber"],
    )
    w = CAB_HALF_WIDTH - 0.04
    chamfer = (0.10, 0.08, 0.0)[lod]
    stations = [
        (CAB_FRONT_Z, cab_section(CAB_BELT_Y, lod)),
        (CAB_FRONT_Z + CAB_RAKE, cab_section(CAB_ROOF_Y, lod)),
        (CAB_REAR_Z, cab_section(CAB_ROOF_Y, lod)),
    ]
    loft_sections(m, "Cab", stations, paint, hull)

    # Slight sun visor overhang above the two-pane windscreen
    if lod < 2:
        box(m, "CabVisor", -(w - chamfer), w - chamfer, CAB_ROOF_Y - 0.07, CAB_ROOF_Y - 0.02, CAB_FRONT_Z - 0.05, CAB_FRONT_Z + CAB_RAKE + 0.02, paint, hull, tint=0.90)

    # Split two-pane windscreen (CCW facing -Z so glass renders outward cleanly!)
    y0, y1 = CAB_BELT_Y + 0.05, CAB_ROOF_Y - chamfer - 0.07
    z0 = CAB_FRONT_Z + (y0 - CAB_BELT_Y) / (CAB_ROOF_Y - CAB_BELT_Y) * CAB_RAKE - 0.016
    z1 = CAB_FRONT_Z + (y1 - CAB_BELT_Y) / (CAB_ROOF_Y - CAB_BELT_Y) * CAB_RAKE - 0.016
    panes = [(-(w - chamfer - 0.05), w - chamfer - 0.05)] if lod == 2 else [(-(w - chamfer - 0.05), -0.045), (0.045, w - chamfer - 0.05)]
    for x0, x1 in panes:
        # Frame surround slightly behind glass for crisp KrAZ window rubber seal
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

    # Roof amber engineering beacon and searchlight
    tube_y(m, "RoofBeacon", 0.08, CAB_ROOF_Y, CAB_ROOF_Y + 0.16, (0.0, CAB_FRONT_Z + 0.45), amber, hull, (10, 6, 6)[lod])
    if lod == 2:
        return

    def side_x(y):
        yb, yt = CAB_BOTTOM_Y, CAB_ROOF_Y - chamfer
        return CAB_HALF_WIDTH + (w - CAB_HALF_WIDTH) * (y - yb) / (yt - yb) + 0.012

    wy0, wy1 = CAB_BELT_Y + 0.06, CAB_ROOF_Y - chamfer - 0.07
    for sign in (-1, 1):
        xa, xb = sign * side_x(wy0), sign * side_x(wy1)
        wz0, wz1 = CAB_FRONT_Z + CAB_RAKE + 0.08, CAB_REAR_Z - 0.18
        if sign > 0:
            # Right side (+X outward normal)
            quad = [(xa, wy0, wz1), (xa, wy0, wz0), (xb, wy1, wz0), (xb, wy1, wz1)]
        else:
            # Left side (-X outward normal)
            quad = [(xa, wy0, wz0), (xa, wy0, wz1), (xb, wy1, wz1), (xb, wy1, wz0)]
        m.add_flat_mesh("DoorWindow", quad, [(0, 1, 2, 3)], glass, hull)
        # External mirrors on twin tubular arms
        mx = sign * MIRROR_X
        for my in (CAB_BELT_Y - 0.02, CAB_BELT_Y + 0.28):
            box(m, "MirrorArm", min(sign * CAB_HALF_WIDTH, mx), max(sign * CAB_HALF_WIDTH, mx), my, my + 0.03, CAB_FRONT_Z + 0.10, CAB_FRONT_Z + 0.13, steel, hull)
        box(m, "MirrorHead", mx - 0.03, mx + 0.03, CAB_BELT_Y - 0.06, CAB_BELT_Y + 0.34, CAB_FRONT_Z + 0.06, CAB_FRONT_Z + 0.16, steel, hull)

    # Rear cab window (+Z outward normal)
    m.add_flat_mesh(
        "RearWindow",
        [(-0.46, CAB_BELT_Y + 0.08, CAB_REAR_Z + 0.012), (0.46, CAB_BELT_Y + 0.08, CAB_REAR_Z + 0.012),
         (0.46, CAB_ROOF_Y - 0.24, CAB_REAR_Z + 0.012), (-0.46, CAB_ROOF_Y - 0.24, CAB_REAR_Z + 0.012)],
        [(0, 1, 2, 3)],
        glass,
        hull,
    )
    if lod == 0:
        # Center windscreen divider + wiper blades
        pillar_profile = [
            (z0 - 0.012, y0 - 0.01),
            (z1 - 0.012, y1 + 0.01),
            (z1 + 0.012, y1 + 0.01),
            (z0 + 0.012, y0 - 0.01),
        ]
        prism_x(m, "WindscreenPillar", pillar_profile, -0.042, 0.042, paint, hull)
        for wx in (-0.42, 0.36):
            box(m, "WiperBlade", wx - 0.012, wx + 0.012, y0 + 0.03, y0 + 0.34, z0 - 0.016, z0 + 0.012, steel, hull)
        # Three Soviet convoy marker lamps along cab roof front
        for mx in (-0.28, 0.0, 0.28):
            box(m, "ConvoyLamp", mx - 0.04, mx + 0.04, CAB_ROOF_Y, CAB_ROOF_Y + 0.06, CAB_FRONT_Z + CAB_RAKE + 0.06, CAB_FRONT_Z + CAB_RAKE + 0.13, lamp, hull)
        # Left roof spotlight
        tube_z(m, "RoofSpotlight", 0.09, CAB_FRONT_Z + 0.12, CAB_FRONT_Z + 0.24, (-0.72, CAB_ROOF_Y + 0.12), steel, hull, 10)
        m.add_disc("RoofSpotlightLens", 0.075, (-0.72, CAB_ROOF_Y + 0.12, CAB_FRONT_Z + 0.115), lamp, "z", 10, hull, -1.0)
        for sign in (-1, 1):
            seam_x = sign * (CAB_HALF_WIDTH + 0.005)
            box(m, "DoorHandle", seam_x - 0.015, seam_x + 0.015, CAB_BELT_Y - 0.18, CAB_BELT_Y - 0.13, CAB_REAR_Z - 0.42, CAB_REAR_Z - 0.28, steel, hull)
            box(m, "DoorSeam", seam_x - 0.005, seam_x + 0.005, CAB_BOTTOM_Y + 0.05, CAB_BELT_Y - 0.02, CAB_REAR_Z - 0.14, CAB_REAR_Z - 0.12, cavity, hull)


def build_winch_and_spare(m, hull, mats, lod):
    """Heavy behind-cab winch gantry, hydraulic cable drum, and upright spare 1300x530 wheel."""
    paint, steel, rubber = mats["paint"], mats["steel"], mats["rubber"]
    z0, z1 = WINCH_Z
    # Vertical steel headache frame protecting the cab from the pontoon bay
    for sign in (-1, 1):
        box(m, "GantryPost", sign * 1.06 - 0.05, sign * 1.06 + 0.05, FRAME_Y[1], 2.58, z0, z0 + 0.10, steel, hull)
    box(m, "GantryTop", -1.11, 1.11, 2.50, 2.60, z0, z0 + 0.10, steel, hull)
    if lod < 2:
        box(m, "GantryMid", -1.06, 1.06, 1.88, 1.96, z0, z0 + 0.08, steel, hull)
        # Hydraulic winch drum mounted low on the right-center frame
        tube_x(m, "WinchDrum", 0.22, 0.04, 0.78, (FRAME_Y[1] + 0.28, (z0 + z1) / 2.0), steel, hull, (12, 8)[lod])
        box(m, "WinchGearbox", 0.78, 1.08, FRAME_Y[1], FRAME_Y[1] + 0.56, z0 + 0.06, z1 - 0.04, paint, hull, tint=0.88)

    # Upright spare 1300x530 tire on left side of the rack
    sx, sy, sz = SPARE_CENTER
    r = WHEEL_R * 0.88
    hw = TIRE_WIDTH * 0.44
    sides = (14, 10, 8)[lod]
    if lod == 2:
        m.add_cylinder("SpareTire", r, hw * 2.0, (sx, sy, sz), rubber, "z", sides, parent=hull)
    else:
        rim_r = r * 0.52
        tire_band(m, "SpareTire", sx, sy, sz, "z", 1, tire_profile(1, hw, r, rim_r), sides, rubber, hull, tint=0.90)
        m.add_disc("SpareRimF", rim_r * 1.02, (sx, sy, sz - hw * 0.58), paint, "z", sides, hull, -1.0)
        m.add_disc("SpareRimB", rim_r * 1.02, (sx, sy, sz + hw * 0.58), paint, "z", sides, hull, 1.0)


# ----------------------------------------------------------------------------
# Rear tilting launch cradle and folded 4-pontoon PMP river bay
# ----------------------------------------------------------------------------


def to_cradle(x, y, z):
    return x - CRADLE_PIVOT[0], y - CRADLE_PIVOT[1], z - CRADLE_PIVOT[2]


def box_cradle(m, name, x0, x1, y0, y1, z0, z1, mat, parent, tint=1.0):
    px, py, pz = CRADLE_PIVOT
    box(m, name, x0 - px, x1 - px, y0 - py, y1 - py, z0 - pz, z1 - pz, mat, parent, tint=tint)


def build_launch_cradle(m, cradle, mats, lod):
    """Longitudinal tilting roller cradle over the rear tandem chassis."""
    paint, steel, red, white = mats["paint"], mats["steel"], mats["marker_red"], mats["hazard_white"]
    cz0, cz1 = CRADLE_Z_WORLD
    px, py, pz = CRADLE_PIVOT

    # Twin heavy longitudinal launch rails + outer side skirts
    for sign in (-1, 1):
        box_cradle(m, "CradleRail", sign * 0.68 - 0.09, sign * 0.68 + 0.09, 1.24, CRADLE_TOP_Y, cz0, cz1, steel, cradle)
        box_cradle(m, "CradleSideBeam", sign * 1.18 - 0.05, sign * 1.18 + 0.05, 1.32, CRADLE_TOP_Y, cz0 + 0.10, cz1 - 0.12, paint, cradle, tint=0.90)
    # Rear launch hinge cross-tube and guide rollers
    tube_x(m, "LaunchHinge", 0.09, -1.24, 1.24, (1.32 - py, 3.65 - pz), steel, cradle, (12, 8, 6)[lod])
    tube_x(m, "RearRoller", 0.11, -1.08, 1.08, (1.42 - py, cz1 - 0.04 - pz), steel, cradle, (12, 8, 6)[lod])

    if lod < 2:
        for z in (-0.20, 0.70, 1.65, 2.65, 3.55):
            box_cradle(m, "CradleCross", -1.16, 1.16, 1.30, 1.46, z - 0.06, z + 0.06, steel, cradle)
        # Side guide rollers along the launch rails
        for sign in (-1, 1):
            for z in (0.20, 1.30, 2.40, 3.50):
                tube_x(
                    m, "GuideRoller", 0.07,
                    sign * 0.68 - 0.14, sign * 0.68 + 0.14,
                    (1.48 - py, z - pz), steel, cradle, (8, 6)[lod],
                )
            # Rear tilt-ram lift housings
            tube_y(m, "TiltCylinder", 0.07, 1.02 - py, 1.34 - py, (sign * 0.34, 1.65 - pz), steel, cradle, (8, 6)[lod])
        # Rear corner marker bumper pads
        for sign in (-1, 1):
            bx0, bx1 = sorted((sign * 0.92, sign * 1.22))
            box_cradle(m, "RearPadRed", bx0, bx1, 1.28, 1.46, cz1 - 0.04, cz1 + 0.02, red, cradle)
            if lod == 0:
                box_cradle(m, "RearPadWhite", bx0 + 0.08, bx1 - 0.08, 1.32, 1.42, cz1 + 0.01, cz1 + 0.03, white, cradle)


def build_pontoon_cargo(m, cargo, mats, lod):
    """Folded 4-pontoon PMP river bay (two lower inner pontoons + two upper folded outer pontoons).

    Produces the signature Soviet PMP silhouette: flat steel barge lower deck, prominent outer
    horizontal hinge line at mid-height, and twin beveled boat keels forming a deep central V-trough
    along the top of the folded clamshell.
    """
    pontoon, deck, steel, red, white = (
        mats["pontoon"], mats["deck_steel"], mats["steel"], mats["marker_red"], mats["hazard_white"],
    )
    px, py, pz = CRADLE_PIVOT
    z0, z1 = BAY_FRONT_Z - pz, BAY_REAR_Z - pz
    ly0, ly1 = BAY_LOWER_Y[0] - py, BAY_LOWER_Y[1] - py
    uy0, uy1 = BAY_UPPER_Y[0] - py, BAY_UPPER_Y[1] - py
    hw = BAY_HALF_WIDTH

    if lod == 2:
        # Clean twin-ridge silhouette block for distant LOD2
        lower_sec = [
            (-hw * 0.90, ly0), (hw * 0.90, ly0),
            (hw, ly0 + 0.24), (hw, ly1), (-hw, ly1), (-hw, ly0 + 0.24),
        ]
        prism_z(m, "PontoonLowerBlock", lower_sec, z0, z1, pontoon, cargo)
        for sign in (-1, 1):
            x_in, x_out = sorted((sign * 0.12, sign * hw))
            upper_sec = [
                (x_in, uy0), (x_out, uy0),
                (x_out, uy1 - 0.24), (sign * 0.72, uy1), (x_in, uy0 + 0.30),
            ]
            prism_z(m, "PontoonUpperHalf", upper_sec, z0 + 0.05, z1 - 0.05, pontoon, cargo, tint=0.95)
        box_cradle(m, "RearHazardStrip", -1.18, 1.18, BAY_LOWER_Y[0] + 0.20, BAY_LOWER_Y[0] + 0.36, BAY_REAR_Z, BAY_REAR_Z + 0.03, white, cargo)
        return

    # 1. Lower inner pontoon pair (left and right steel barge hulls with central deck fold gap)
    for sign in (-1, 1):
        # Cross-section in (x, y): chamfered outer bilge + vertical freeboard + flat inner deck
        if sign > 0:
            sec = [
                (0.05, ly0), (hw - 0.16, ly0),
                (hw, ly0 + 0.26), (hw, ly1), (0.05, ly1),
            ]
            bow_sec = [
                (0.08, ly0 + 0.24), (hw - 0.24, ly0 + 0.24),
                (hw - 0.06, ly0 + 0.44), (hw - 0.06, ly1 - 0.04), (0.08, ly1 - 0.04),
            ]
        else:
            sec = [
                (-hw, ly0 + 0.26), (-hw + 0.16, ly0),
                (-0.05, ly0), (-0.05, ly1), (-hw, ly1),
            ]
            bow_sec = [
                (-hw + 0.06, ly0 + 0.44), (-hw + 0.24, ly0 + 0.24),
                (-0.08, ly0 + 0.24), (-0.08, ly1 - 0.04), (-hw + 0.06, ly1 - 0.04),
            ]
        loft_sections(
            m, "LowerPontoonHull",
            [(z0, bow_sec), (z0 + 0.42, sec), (z1 - 0.42, sec), (z1, bow_sec)],
            pontoon, cargo, tint=0.96,
        )
        # Exposed steel anti-slip roadway plate on the outer face / top seam of lower pontoon
        dx0, dx1 = sorted((sign * 0.08, sign * (hw - 0.06)))
        box_cradle(m, "LowerDeckPlate", dx0, dx1, BAY_LOWER_Y[1] - 0.04, BAY_LOWER_Y[1] + 0.015, BAY_FRONT_Z + 0.30, BAY_REAR_Z - 0.30, deck, cargo)

    # 2. Upper folded outer pontoon pair: beveled boat hulls hinged upward onto the lower deck,
    #    forming the iconic twin-keel ridge and deep central V-trough down the spine of the truck.
    for sign in (-1, 1):
        if sign > 0:
            u_sec = [
                (0.10, uy0), (hw, uy0),
                (hw, uy1 - 0.34), (0.86, uy1), (0.52, uy1), (0.10, uy0 + 0.24),
            ]
            u_bow = [
                (0.14, uy0 + 0.06), (hw - 0.08, uy0 + 0.06),
                (hw - 0.08, uy1 - 0.48), (0.82, uy1 - 0.20), (0.56, uy1 - 0.20), (0.14, uy0 + 0.20),
            ]
        else:
            u_sec = [
                (-hw, uy0), (-0.10, uy0),
                (-0.10, uy0 + 0.24), (-0.52, uy1), (-0.86, uy1), (-hw, uy1 - 0.34),
            ]
            u_bow = [
                (-hw + 0.08, uy0 + 0.06), (-0.14, uy0 + 0.06),
                (-0.14, uy0 + 0.20), (-0.56, uy1 - 0.20), (-0.82, uy1 - 0.20), (-hw + 0.08, uy1 - 0.48),
            ]
        loft_sections(
            m, "UpperPontoonHull",
            [(z0 + 0.04, u_bow), (z0 + 0.56, u_sec), (z1 - 0.56, u_sec), (z1 - 0.04, u_bow)],
            pontoon, cargo, tint=1.02,
        )
        # Twin slender keel wear runners along the top flat of each folded outer pontoon
        for rx_in, rx_out in ((0.54, 0.59), (0.79, 0.84)):
            kx0, kx1 = sorted((sign * rx_in, sign * rx_out))
            box_cradle(m, "PontoonWearRunner", kx0, kx1, BAY_UPPER_Y[1] - 0.01, BAY_UPPER_Y[1] + 0.022, BAY_FRONT_Z + 0.56, BAY_REAR_Z - 0.56, deck, cargo)
        if lod == 0:
            # Circular ballast/inspection hatch covers seated between the top keel runners
            for hz in (0.85, 2.15, 3.45):
                hx_c = sign * 0.69
                tube_y(m, "PontoonHatchRim", 0.105, BAY_UPPER_Y[1] - py, BAY_UPPER_Y[1] + 0.028 - py, (hx_c, hz - pz), pontoon, cargo, 10)
                box_cradle(m, "PontoonHatchBar", hx_c - 0.075, hx_c + 0.075, BAY_UPPER_Y[1] + 0.025, BAY_UPPER_Y[1] + 0.040, hz - 0.014, hz + 0.014, steel, cargo)
            # Low-profile mooring cleats / lifting eyes fore and aft on upper hull deck shoulder
            for cz in (0.42, 3.88):
                cx0, cx1 = sorted((sign * 0.64, sign * 0.74))
                box_cradle(m, "MooringCleatBase", cx0, cx1, BAY_UPPER_Y[1] - 0.005, BAY_UPPER_Y[1] + 0.032, cz - 0.06, cz + 0.06, steel, cargo)
                box_cradle(m, "MooringCleatHorn", cx0 + 0.015, cx1 - 0.015, BAY_UPPER_Y[1] + 0.030, BAY_UPPER_Y[1] + 0.052, cz - 0.11, cz + 0.11, steel, cargo)

    # 3. Subtle recessed fold shadow seam, olive-painted discrete hinge knuckles, and hull ribs
    hinge_z_list = (0.15, 0.95, 1.75, 2.55, 3.35, 4.10) if lod == 0 else (0.35, 2.15, 3.95)
    for sign in (-1, 1):
        # Recessed shadow strip inside the 3cm clamshell fold gap (not a heavy protruding black bar)
        sx0, sx1 = sorted((sign * (hw - 0.04), sign * (hw - 0.004)))
        box_cradle(m, "FoldSeamRecess", sx0, sx1, BAY_LOWER_Y[1] - 0.01, BAY_UPPER_Y[0] + 0.01, BAY_FRONT_Z + 0.42, BAY_REAR_Z - 0.42, mats["cavity"], cargo)
        for hz in hinge_z_list:
            # Discrete olive-painted steel hinge knuckle protruding cleanly at the fold seam
            tube_z(m, "SideHingeKnuckle", 0.046, hz - 0.13 - pz, hz + 0.13 - pz, (sign * (hw + 0.038), BAY_LOWER_Y[1] + 0.015 - py), pontoon, cargo, (8, 6)[lod])
            if lod == 0:
                # Steel hinge pin caps and short olive-steel mounting lugs gripping hull edge
                px0, px1 = sorted((sign * (hw - 0.005), sign * (hw + 0.035)))
                box_cradle(m, "HingeBracketLower", px0, px1, BAY_LOWER_Y[1] - 0.11, BAY_LOWER_Y[1] - 0.01, hz - 0.09, hz + 0.09, deck, cargo)
                box_cradle(m, "HingeBracketUpper", px0, px1, BAY_UPPER_Y[0] + 0.01, BAY_UPPER_Y[0] + 0.11, hz - 0.09, hz + 0.09, deck, cargo)
                # Vertical corrugated hull stiffening ribs on both lower and upper pontoons
                rx0, rx1 = sorted((sign * hw, sign * (hw + 0.026)))
                box_cradle(m, "LowerHullRib", rx0, rx1, BAY_LOWER_Y[0] + 0.28, BAY_LOWER_Y[1] - 0.12, hz - 0.026, hz + 0.026, pontoon, cargo, tint=0.88)
                box_cradle(m, "UpperHullRib", rx0, rx1, BAY_UPPER_Y[0] + 0.12, BAY_UPPER_Y[1] - 0.36, hz - 0.026, hz + 0.026, pontoon, cargo, tint=0.90)

    # 4. Central spine deck locking latches, end coupling locks, and compact lower cradle turnbuckles
    for z in (BAY_FRONT_Z + 0.70, BAY_FRONT_Z + 2.40, BAY_REAR_Z - 0.70):
        box_cradle(m, "TopLockLatch", -0.22, 0.22, BAY_UPPER_Y[0] + 0.18, BAY_UPPER_Y[0] + 0.30, z - 0.08, z + 0.08, steel, cargo)
    if lod == 0:
        for end_z in (BAY_FRONT_Z + 0.02, BAY_REAR_Z - 0.04):
            for sign in (-1, 1):
                cx0, cx1 = sorted((sign * 0.42, sign * 0.62))
                box_cradle(m, "CouplingHook", cx0, cx1, BAY_LOWER_Y[1] - 0.16, BAY_LOWER_Y[1] + 0.06, end_z - 0.05, end_z + 0.05, steel, cargo)
        # Compact lower cradle clamping brackets and turnbuckles near the launch bed rail
        for sign in (-1, 1):
            bx0, bx1 = sorted((sign * (hw - 0.16), sign * (hw - 0.02)))
            for z in (0.35, 2.15, 3.85):
                box_cradle(m, "CradleClampBracket", bx0, bx1, 1.42, 1.62, z - 0.05, z + 0.05, steel, cargo)
                tube_y(m, "CradleTurnbuckle", 0.022, 1.46 - py, 1.84 - py, (sign * (hw - 0.04), z - pz), steel, cargo, 6)

    # 5. Rear oversized-cargo hazard stripe panels (distinctive red/white chevrons on pontoon stern)
    for sign in (-1, 1):
        hx0, hx1 = sorted((sign * 0.56, sign * 1.18))
        box_cradle(m, "HazardPlateWhite", hx0, hx1, BAY_LOWER_Y[0] + 0.32, BAY_LOWER_Y[0] + 0.56, BAY_REAR_Z - 0.01, BAY_REAR_Z + 0.02, white, cargo)
        if lod == 0:
            for k in range(3):
                sx = min(hx0, hx1) + 0.06 + k * 0.20
                box_cradle(m, "HazardStripeRed", sx, sx + 0.09, BAY_LOWER_Y[0] + 0.34, BAY_LOWER_Y[0] + 0.54, BAY_REAR_Z + 0.015, BAY_REAR_Z + 0.03, red, cargo)


# ----------------------------------------------------------------------------
# Running gear (giant KrAZ-255B 1300x530-533 balloon tires)
# ----------------------------------------------------------------------------


def road_wheel(m, sign, z, mats, parent, lod):
    x = sign * WHEEL_X
    y, r = WHEEL_Y, WHEEL_R
    hw = TIRE_WIDTH / 2.0
    sides = (18, 10, 8)[lod]
    rim_r = r * 0.48
    if lod == 2:
        tire_band(m, "Tire", x, y, z, "x", sign, [(-hw, r), (hw, r)], sides, mats["rubber"], parent)
        m.add_disc("TireWall", r * 0.95, (x + sign * hw, y, z), mats["rubber"], "x", sides, parent, float(sign))
        return
    tire_band(m, "TireCarcass", x, y, z, "x", sign, tire_profile(lod, hw, r, rim_r), sides, mats["rubber"], parent, tint=0.92)
    rim_x = x + sign * hw * 0.54
    m.add_disc("RimShadow", rim_r * 1.02, (rim_x, y, z), mats["cavity"], "x", sides, parent, float(sign))
    m.add_disc("RimDish", rim_r * 0.90, (rim_x + sign * 0.012, y, z), mats["paint"], "x", sides, parent, float(sign))
    # Prominent KrAZ CTIS central tire-inflation hub cap
    m.add_cylinder(
        "CtisHub", r * 0.22, 0.11, (rim_x + sign * 0.055, y, z),
        mats["steel"], "x", max(6, sides // 2), parent=parent, caps="pos" if sign > 0 else "neg",
    )
    if lod == 0:
        # Heavy off-road VI-3 chevron tread lugs across the 530mm balloon tire
        lugs = 16
        for i in range(lugs):
            a = -math.pi / 2.0 + i * math.tau / lugs
            radial = (0.0, math.sin(a), math.cos(a))
            tangent = (0.0, math.cos(a), -math.sin(a))
            center = (x, y + radial[1] * (r - 0.018), z + radial[2] * (r - 0.018))
            obox(m, "TireLug", center, ((1.0, 0.0, 0.0), radial, tangent), (TIRE_WIDTH * 0.44, 0.018, 0.055), mats["rubber"], parent, tint=0.80)
        for i in range(8):
            a = i * math.tau / 8
            m.add_disc(
                "RimBolt", 0.017,
                (rim_x + sign * 0.020, y + rim_r * 0.64 * math.sin(a), z + rim_r * 0.64 * math.cos(a)),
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
            dirt = np.clip(0.32 + 0.36 * rad**1.5, 0.25, 0.72)
            colors = [(float(a), float(a), float(a), float(d)) for a, d in zip(ao, dirt)]
        else:
            cols = np.asarray(colors, dtype=float)
            nrms = np.asarray(normals, dtype=float)
            hx = np.sin(pts[:, 0] * 6.3 + pts[:, 2] * 4.7 + pts[:, 1] * 8.1)
            hy = np.cos(pts[:, 0] * 13.7 - pts[:, 2] * 11.3 + pts[:, 1] * 5.9)
            micro = 1.0 + 0.042 * hx + 0.020 * hy
            upward = np.clip(nrms[:, 1], 0.0, 1.0)
            rgb = np.clip(cols[:, :3] * (micro * (1.0 + 0.05 * upward))[:, None], 0.18, 1.15)
            splash = np.clip((1.50 - pts[:, 1]) / 1.15, 0.0, 1.0) * (0.20 + 0.14 * np.abs(hx))
            alpha = np.clip(cols[:, 3] + splash, 0.0, 1.0)
            colors = [(float(c[0]), float(c[1]), float(c[2]), float(a)) for c, a in zip(rgb, alpha)]
        m.parts[index] = (node_id, parent, mat, points, normals, indices, colors)


def build_pmp_kraz255_lod(lod=0, output_dir=None):
    m = GltfModel(f"PmpKraz255_LOD{lod}")
    m.data["asset"]["generator"] = "Dead Ground KrAZ-255B PMP model authoring"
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

    bake_vertex_shading(m, gear_nodes=("LeftTrack", "RightTrack"), max_edge=(0.65, None, None)[lod])
    bake_wear_and_grime(m, glass=mats["glass"])
    emit_motion_parts(m)

    name = "pmp_kraz255.glb" if lod == 0 else f"pmp_kraz255_lod{lod}.glb"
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
    lods = [build_pmp_kraz255_lod(lod, out_dir) for lod in range(3)]
    bounds = measure_glb(out_dir / "pmp_kraz255.glb")
    lo, hi = bounds["min"], bounds["max"]
    manifest = {
        "asset": "Soviet PMP Pontoon Bridge Park river bay carrier on KrAZ-255B 6x6 chassis",
        "configuration": "KrAZ-255B 6x6 heavy truck with wide 1300x530-533 balloon tires, long squared crocodile hood, flat angular front fenders with fender-top headlight pods, behind-cab hydraulic winch and spare wheel rack, tilting rear roller launch cradle, and folded 4-pontoon PMP river bay",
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
                "role": "rear tilt-rail pontoon launching cradle",
                "parent": "Hull",
                "local_position": list(CRADLE_PIVOT),
                "axis": "+X",
            },
            "PontoonCargo": {
                "role": "folded 4-pontoon PMP river bay (toggle visibility when bridge is deployed)",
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
