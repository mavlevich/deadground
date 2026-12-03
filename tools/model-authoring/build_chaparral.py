"""Procedural M48 Chaparral (M730 carrier + M54 launcher + 4x MIM-72) tracked IR SAM launcher.

Three explicit LODs with animated tracked running gear (M730 / M113 5-wheel chassis),
360-degree M54 turret traverse, and -5 to +80 degree elevation for the four exposed
MIM-72 Sidewinder-derived surface-to-air missiles on twin side launch beams.

Sources (URLs in SOURCES and in the manifest):
- M48 Chaparral / M730 tracked carrier (M548/M113 family): hull length 6,060 mm, width 2,680 mm,
  combat height 2,680-2,890 mm, ground clearance 406 mm, track gauge 2,160 mm, track width 380 mm,
  5 dual road wheels per side with front drive sprockets and no return rollers.
- M54 launching station: 360-degree continuous traverse, -9 to +90 degree elevation (modeled for
  full -5 to +80 degree combat envelope), central panoramic glazed gunner canopy flanked by
  twin cantilevered side launch beams carrying 4 exposed MIM-72 missiles (2.91 m long, 127 mm dia,
  0.63 m cruciform X-tail fin span).

Coordinates: meters, +Y up, -Z forward, +X right, ground plane at Y = 0. Every node has unit scale
and no rotation in the rest pose. Rig nodes match Dead Ground vehicles: Hull, LeftTrack,
RightTrack, TurretYaw, GunPitch, Muzzle, plus Launch_01 to Launch_04.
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

DEFAULT_OUTPUT_DIR = _THIS_DIR.parents[1] / "src/Game.Godot/Assets/Vehicles/Chaparral"

SOURCES = [
    "https://en.wikipedia.org/wiki/MIM-72_Chaparral",
    "https://en.wikipedia.org/wiki/M548",
    "https://www.afvdatabase.com/usa/chaparral.html",
    "https://designation-systems.net/dusrm/m-72.html",
]

# ----------------------------------------------------------------------------
# Reference layout in meters (+Y up, -Z forward, +X right, ground at Y = 0)
# ----------------------------------------------------------------------------

REFERENCE_LENGTH = 6.06
REFERENCE_WIDTH = 2.68
REFERENCE_CAB_HEIGHT = 1.84
REFERENCE_CLEARANCE = 0.406

HULL_FRONT_Z = -REFERENCE_LENGTH / 2.0      # -3.03 m (front nose/bumper)
HULL_REAR_Z = REFERENCE_LENGTH / 2.0        # +3.03 m (rear tailgate)
HALF_WIDTH = REFERENCE_WIDTH / 2.0          # 1.34 m

BED_DECK_Y = 1.30                           # stepped-down rear flatbed cargo deck
FENDER_Y = 1.15                             # track sponson fender top
CAB_ROOF_Y = REFERENCE_CAB_HEIGHT           # 1.84 m (combat folded-windshield blast shield roof)
SIDE_BOX_TOP_Y = 1.62                       # rear side spare-missile stowage box top

# M730 / M548 / M113 running gear: 5 dual road wheels per side, front sprocket, rear idler, no return rollers
TRACK_GAUGE = 2.16                          # center-to-center distance between tracks
TRACK_WIDTH = 0.38
TRACK_X_CENTER = TRACK_GAUGE / 2.0          # 1.080 m
TRACK_X_INNER = TRACK_X_CENTER - TRACK_WIDTH / 2.0   # 0.890 m
TRACK_X_OUTER = TRACK_X_CENTER + TRACK_WIDTH / 2.0   # 1.270 m
TRACK_THICKNESS = 0.055
TRACK_PAD_HEIGHT = 0.022                    # T130E1 detachable rubber track pads

ROAD_WHEEL_Z = [-1.52, -0.80, -0.08, 0.64, 1.36]
ROAD_WHEEL_R = 0.305                        # 24-inch M113/M730 road wheel
ROAD_WHEEL_Y = ROAD_WHEEL_R + TRACK_THICKNESS + TRACK_PAD_HEIGHT  # 0.382 m -> pads rest flush on Y = 0.0
SPROCKET = (-2.38, 0.72, 0.255)             # front drive sprocket (z, y, r)
IDLER = (2.30, 0.66, 0.235)                 # rear tension idler (z, y, r)

# M54 launcher turret on rear flatbed deck: 360-degree continuous hydraulic traverse
TURRET_POS = (0.0, BED_DECK_Y, 0.98)
CANOPY_HALF_W = 0.41
CANOPY_ROOF_LOCAL_Y = 1.48                  # world Y = 2.78 m (official combat height 2.68-2.89 m)

# Side trunnion pivot on gunner turret cheeks: clears rear boxes at +80 deg and cab roof at -5 deg
TRUNNION_LOCAL = (0.0, 1.08, 0.04)          # world (0.0, 2.38, 1.02)
ELEVATION_MIN_DEG = -5.0
ELEVATION_MAX_DEG = 80.0

# Four exposed MIM-72 Sidewinder SAMs mounted on twin horizontal side beams
MISSILE_LENGTH = 2.91
MISSILE_RADIUS = 0.064                      # 127 mm diameter
MISSILE_REAR_Z = 0.54                       # nozzle aft of trunnion
MISSILE_FRONT_Z = MISSILE_REAR_Z - MISSILE_LENGTH  # -2.37 m (forward bias clears deck at +80 deg)
MISSILE_Y = 0.04                            # missile centerline above launch rail
LAUNCH_Z = MISSILE_FRONT_Z - 0.03           # -2.40 m

# Launch order: outer left, outer right, inner left, inner right (balanced visual pairs)
MISSILE_SLOTS = [
    ("Launch_01", -1.26, MISSILE_Y),
    ("Launch_02", 1.26, MISSILE_Y),
    ("Launch_03", -0.74, MISSILE_Y),
    ("Launch_04", 0.74, MISSILE_Y),
]

LOD_BUDGETS = (21000, 5800, 2000)


def materials(m):
    return {
        "paint": m.material("Chaparral_Paint", "51553e", metal=0.08, rough=0.82),
        "paint_dark": m.material("Chaparral_PodPaint", "454934", metal=0.06, rough=0.84),
        "missile": m.material("Chaparral_Missile", "b8b6a8", metal=0.04, rough=0.76),
        "seeker": m.material("Chaparral_Seeker", "24292b", metal=0.14, rough=0.26),
        "band_yellow": m.material("Chaparral_BandYellow", "a88f34", metal=0.04, rough=0.78),
        "band_brown": m.material("Chaparral_BandBrown", "66422a", metal=0.04, rough=0.80),
        "rubber": m.material("Chaparral_Rubber", "2d2d29", rough=0.96),
        "track": m.material("Chaparral_TrackSteel", "42423b", metal=0.38, rough=0.78),
        "steel": m.material("Chaparral_DarkSteel", "34372f", metal=0.32, rough=0.70),
        "glass": m.material("Chaparral_Optics", "1f323a", metal=0.18, rough=0.18),
        "cavity": m.material("Chaparral_Cavity", "161712", rough=1.0),
        "soot": m.material("Chaparral_Soot", "23221d", rough=1.0),
        "tail_red": m.material("Chaparral_TailRed", "8e261f", rough=0.30),
    }


def _extruded_fin_prism(m, name, profile_rz, angle_deg, thickness, mat, parent, pos=(0.0, 0.0, 0.0), tint=1.0):
    """Build a closed 3D swept-delta fin aligned radially at `angle_deg` around the Z axis.

    `profile_rz` is a list of (radius_from_axis, z) points in CCW order in the (r, z) plane.
    """
    a = math.radians(angle_deg)
    rx, ry = math.cos(a), math.sin(a)
    tx, ty = -math.sin(a), math.cos(a)
    ht = thickness / 2.0
    n = len(profile_rz)
    verts = []
    for side in (-1.0, 1.0):
        for r, z in profile_rz:
            verts.append((rx * r + tx * side * ht, ry * r + ty * side * ht, z))
    faces = []
    # Side caps (fan triangulation works for convex swept-delta fins)
    for i in range(1, n - 1):
        faces.append((0, i, i + 1))
        faces.append((n, n + i + 1, n + i))
    # Perimeter edge quads
    for i in range(n):
        j = (i + 1) % n
        faces.append((i, n + i, n + j, j))
    m.add_flat_mesh(name, verts, faces, mat, parent=parent, position=pos, auto_orient=True, tint=tint)


def _hull_tub_section(wb, yb, wt, yt):
    return [
        (wb, yb),
        (wt, yt),
        (-wt, yt),
        (-wb, yb),
    ]


# ----------------------------------------------------------------------------
# Hull (M730 tracked carrier in combat-ready configuration)
# ----------------------------------------------------------------------------


def build_hull(m, hull, mats, lod):
    paint = mats["paint"]
    paint_dark = mats["paint_dark"]
    steel = mats["steel"]
    glass = mats["glass"]
    cavity = mats["cavity"]

    # 1. Lower M113/M730 armored tub cleanly between the tracks (|X| <= 0.86 < TRACK_X_INNER=0.89)
    loft_sections(
        m,
        "LowerTub",
        [
            (HULL_FRONT_Z + 0.05, _hull_tub_section(0.84, 0.90, 0.86, FENDER_Y)),
            (-2.50, _hull_tub_section(0.84, REFERENCE_CLEARANCE, 0.86, FENDER_Y)),
            (2.68, _hull_tub_section(0.84, REFERENCE_CLEARANCE, 0.86, FENDER_Y)),
            (HULL_REAR_Z - 0.04, _hull_tub_section(0.84, 0.62, 0.86, FENDER_Y)),
        ],
        paint,
        hull,
        tint=0.78,
    )

    # 2. Full-length flat M730 hull sponson deck & fenders over the tracks
    m.add_box("MainSponsonDeck", (REFERENCE_WIDTH - 0.04, 0.14, REFERENCE_LENGTH - 0.08), (0.0, 1.18, 0.0), paint, hull, tint=0.90)

    # Side upper track shrouds / mudguard skirts along outer fender edges (signature M548/M730 clean side line)
    for sign in (-1, 1):
        m.add_box("TrackShroud", (0.032, 0.22, 5.76), (sign * (HALF_WIDTH - 0.016), 1.06, -0.02), paint, hull, tint=0.84)
        # Front and rear angled mudflaps
        for z0, z1, y1 in [(-2.90, -3.02, 0.82), (2.86, 3.01, 0.84)]:
            mid_z = (z0 + z1) / 2.0
            mid_y = (1.12 + y1) / 2.0
            seg_len = math.hypot(z1 - z0, y1 - 1.12)
            tangent = (0.0, (y1 - 1.12) / seg_len, (z1 - z0) / seg_len)
            normal = (0.0, -tangent[2], tangent[1])
            obox(m, "MudFlap", (sign * 1.09, mid_y, mid_z), ((1.0, 0.0, 0.0), normal, tangent), (0.21, 0.015, seg_len / 2.0), mats["rubber"], hull)

    # 3. Forward M730 Crew Cab (authentic M548/M730 boxy truck cab in combat blast-shield configuration)
    # Crisp vertical rear cab bulkhead stepping straight down to the open flatbed deck
    loft_sections(
        m,
        "ForwardCab",
        [
            (HULL_FRONT_Z, hex_section(1.26, 0.96, 1.24, 1.48, 0.04)),
            (-2.88, hex_section(1.30, 1.16, 1.26, 1.54, 0.04)),
            (-2.58, hex_section(1.30, 1.18, 1.26, CAB_ROOF_Y, 0.04)),
            (-1.20, hex_section(1.30, 1.18, 1.26, CAB_ROOF_Y, 0.04)),
        ],
        paint,
        hull,
        tint=0.96,
    )

    # Heavy one-piece hinged aluminum M730 cab blast shield covering the folded windshield & roof
    brow_dz = -2.58 - (-2.88)
    brow_dy = CAB_ROOF_Y - 1.54
    brow_len = math.hypot(brow_dz, brow_dy)
    brow_along = (0.0, brow_dy / brow_len, brow_dz / brow_len)
    brow_norm = (0.0, brow_dz / brow_len, -brow_dy / brow_len)

    brow_mid_z = (-2.88 - 2.58) / 2.0
    brow_mid_y = (1.54 + CAB_ROOF_Y) / 2.0
    obox(
        m,
        "CabBlastBrow",
        (0.0, brow_mid_y + brow_norm[1] * 0.020, brow_mid_z + brow_norm[2] * 0.020),
        ((1.0, 0.0, 0.0), brow_norm, brow_along),
        (1.22, 0.018, brow_len * 0.48),
        paint_dark,
        hull,
        tint=0.92,
    )

    # Narrow armored combat vision slits cut into the one-piece blast shield (utilitarian M730 look)
    for sign in (-1, 1):
        wx = sign * 0.56
        obox(
            m,
            "CabVisionFrame",
            (wx, brow_mid_y + brow_norm[1] * 0.036, brow_mid_z + brow_norm[2] * 0.036),
            ((1.0, 0.0, 0.0), brow_norm, brow_along),
            (0.32, 0.014, 0.078),
            steel,
            hull,
        )
        obox(
            m,
            "CabVisionGlass",
            (wx, brow_mid_y + brow_norm[1] * 0.046, brow_mid_z + brow_norm[2] * 0.046),
            ((1.0, 0.0, 0.0), brow_norm, brow_along),
            (0.27, 0.006, 0.046),
            glass,
            hull,
        )

    # Utilitarian flat M730 folding blast-shield roof with structural ribs and single right-side commander cupola/hatch
    m.add_box("CabRoofShield", (2.42, 0.034, 1.32), (0.0, CAB_ROOF_Y + 0.016, -1.89), paint_dark, hull, tint=0.94)
    if lod < 2:
        # Single asymmetric right-side M548/M730 crew roof hatch + transverse blast-shield stiffener ribs
        m.add_cylinder("CommanderRingHatch", 0.27, 0.042, (0.58, CAB_ROOF_Y + 0.045, -1.86), paint, "y", 14 if lod == 0 else 8, parent=hull)
        if lod == 0:
            m.add_box("HatchHinge", (0.12, 0.026, 0.05), (0.58, CAB_ROOF_Y + 0.055, -1.58), steel, hull)
            for rx in (-0.98, -0.34, 0.06, 1.04):
                m.add_box("BlastShieldRib", (0.045, 0.024, 1.26), (rx, CAB_ROOF_Y + 0.040, -1.89), paint, hull, tint=0.88)
        # Rear cab blast-deflector lip along back edge of cab roof
        m.add_box("CabRearLip", (2.46, 0.065, 0.065), (0.0, CAB_ROOF_Y + 0.032, -1.23), steel, hull)

    # Forward cab side doors with recessed vision slits and grab handles
    if lod < 2:
        for sign in (-1, 1):
            m.add_box("CabDoorPanel", (0.025, 0.54, 0.88), (sign * 1.285, 1.50, -1.86), paint_dark, hull, tint=0.92)
            m.add_box("CabSideFrame", (0.032, 0.17, 0.44), (sign * 1.292, 1.64, -1.86), steel, hull)
            m.add_box("CabSideGlass", (0.018, 0.11, 0.36), (sign * 1.304, 1.64, -1.86), glass, hull)
            if lod == 0:
                m.add_box("CabDoorHandle", (0.035, 0.03, 0.10), (sign * 1.308, 1.44, -1.52), steel, hull)
                # Side cab entry step stirrup below door
                m.add_box("CabStep", (0.06, 0.025, 0.22), (sign * 1.32, 1.02, -1.86), steel, hull)

    # Front nose radiator intake grille, bumper, stowed canvas bow bars, headlights, and tow shackles
    m.add_box("FrontRadiatorFrame", (1.16, 0.30, 0.045), (0.0, 1.28, HULL_FRONT_Z - 0.01), steel, hull)
    if lod == 0:
        m.add_box("FrontRadiatorCavity", (1.06, 0.23, 0.02), (0.0, 1.28, HULL_FRONT_Z - 0.025), cavity, hull)
        for i in range(4):
            m.add_box("RadiatorLouver", (1.04, 0.024, 0.03), (0.0, 1.20 + i * 0.055, HULL_FRONT_Z - 0.032), paint, hull, tint=0.84)
    else:
        m.add_box("FrontRadiatorGrille", (1.06, 0.23, 0.025), (0.0, 1.28, HULL_FRONT_Z - 0.025), steel, hull, tint=0.78)

    # Heavy front M548/M730 steel bumper bar & stowed canopy bows folded across lower nose
    m.add_box("FrontBumper", (2.50, 0.12, 0.10), (0.0, 1.01, HULL_FRONT_Z - 0.04), steel, hull)
    if lod < 2:
        # Stowed tubular canvas-cover bows (iconic M48 Chaparral combat-mode detail on front nose)
        for i in range(3 if lod == 0 else 2):
            m.add_cylinder(
                "StowedCanopyBow",
                0.018,
                2.12,
                (0.0, 1.49 + i * 0.038, HULL_FRONT_Z + 0.02 + i * 0.018),
                paint_dark,
                "x",
                8,
                parent=hull,
            )
        if lod == 0:
            for bx in (-0.82, 0.82):
                m.add_box("BowClamp", (0.06, 0.14, 0.06), (bx, 1.52, HULL_FRONT_Z + 0.03), steel, hull)

    for sign in (-1, 1):
        # Twin front tow hooks
        m.add_box("FrontTowHook", (0.09, 0.11, 0.14), (sign * 0.66, 0.96, HULL_FRONT_Z - 0.07), steel, hull)
        # Headlights with brush cages flanking radiator grille
        if lod < 2:
            hl_x, hl_y, hl_z = sign * 1.02, 1.28, HULL_FRONT_Z - 0.03
            m.add_box("HeadlightHousing", (0.18, 0.16, 0.12), (hl_x, hl_y, hl_z), steel, hull)
            m.add_disc("HeadlightLens", 0.058, (hl_x, hl_y, hl_z - 0.063), glass, "z", 10, hull, -1.0)
            if lod == 0:
                rod(m, "HeadlightGuard", (hl_x - 0.10, hl_y - 0.09, hl_z + 0.04), (hl_x - 0.10, hl_y + 0.10, hl_z - 0.09), 0.009, steel, hull)
                rod(m, "HeadlightGuard", (hl_x + 0.10, hl_y - 0.09, hl_z + 0.04), (hl_x + 0.10, hl_y + 0.10, hl_z - 0.09), 0.009, steel, hull)
                rod(m, "HeadlightGuard", (hl_x - 0.10, hl_y + 0.10, hl_z - 0.09), (hl_x + 0.10, hl_y + 0.10, hl_z - 0.09), 0.009, steel, hull)

    # Right-side M730 armored exhaust muffler tucked behind cab bulkhead (clear of turret sweep)
    m.add_box("ExhaustGuard", (0.20, 0.56, 0.24), (1.16, 1.50, -1.10), steel, hull)
    if lod < 2:
        m.add_cylinder("ExhaustStack", 0.055, 0.42, (1.16, 1.62, -1.10), steel, "y", 10, parent=hull)
        m.add_box("ExhaustSoot", (0.26, 0.006, 0.44), (1.14, 1.844, -1.36), mats["soot"], hull)

    # 4. Stepped-Down Rear Flatbed Deck & Left/Right Spare-Missile Stowage Compartments
    # Central flatbed deck floor between side stowage bays
    m.add_box("RearBedFloor", (1.76, 0.10, 4.06), (0.0, BED_DECK_Y - 0.05, 0.96), paint_dark, hull, tint=0.84)

    # Left & right boxy aluminum stowage compartments (housing 8 spare MIM-72 missiles + gear)
    for sign in (-1, 1):
        box_x = sign * 1.10
        m.add_box("SpareMissileBay", (0.44, 0.44, 4.02), (box_x, 1.40, 0.97), paint, hull, tint=0.94)
        # Top hinged weatherproof access lids over spare missile compartments
        if lod < 2:
            m.add_box("BayTopLid", (0.40, 0.032, 3.88), (box_x, SIDE_BOX_TOP_Y + 0.012, 0.97), paint_dark, hull, tint=0.90)
            if lod == 0:
                for lz in (-0.65, 0.30, 1.35, 2.35):
                    m.add_box("BayLatch", (0.04, 0.06, 0.08), (sign * 1.325, 1.56, lz), steel, hull)
                    m.add_box("BaySeam", (0.42, 0.008, 0.025), (box_x, SIDE_BOX_TOP_Y + 0.028, lz), cavity, hull)
                # External side tie-down footman loops / stowage rail
                rod(m, "SideStowRail", (sign * 1.345, 1.24, -0.80), (sign * 1.345, 1.24, 2.72), 0.012, steel, hull, sides=6)

    # Forward flatbed equipment box / battery pack tucked flush against rear cab bulkhead
    m.add_box("BulkheadEquipBox", (1.64, 0.28, 0.40), (0.0, BED_DECK_Y + 0.14, -0.84), paint_dark, hull, tint=0.88)

    # 5. Rear M730 Transom & Drop Tailgate (between side bays)
    m.add_box("RearTailgate", (1.76, 0.72, 0.08), (0.0, 1.18, HULL_REAR_Z - 0.04), paint, hull, tint=0.90)
    if lod < 2:
        for sx in (-0.62, 0.0, 0.62):
            m.add_box("TailgateRib", (0.07, 0.66, 0.04), (sx, 1.18, HULL_REAR_Z + 0.01), paint_dark, hull, tint=0.84)
        for sign in (-1, 1):
            # Rear taillights in armored steel housings
            m.add_box("TailLightHousing", (0.16, 0.10, 0.06), (sign * 1.10, 1.44, HULL_REAR_Z + 0.01), steel, hull)
            m.add_box("TailLightLens", (0.10, 0.055, 0.02), (sign * 1.10, 1.44, HULL_REAR_Z + 0.038), mats["tail_red"], hull)
            m.add_box("RearTowHook", (0.09, 0.11, 0.12), (sign * 0.68, 0.88, HULL_REAR_Z + 0.04), steel, hull)
            if lod == 0:
                m.add_box("TailgateHinge", (0.08, 0.08, 0.06), (sign * 0.78, 0.84, HULL_REAR_Z + 0.01), steel, hull)
                m.add_box("TailgateLatch", (0.06, 0.09, 0.05), (sign * 0.86, 1.48, HULL_REAR_Z + 0.01), steel, hull)
        # Center rear tow pintle
        m.add_cylinder("RearPintle", 0.055, 0.14, (0.0, 0.86, HULL_REAR_Z + 0.05), steel, "z", 8, parent=hull)

    # 6. Turret Ring Collar on rear bed
    m.add_cylinder("TurretRingCollar", 0.70, 0.06, (TURRET_POS[0], BED_DECK_Y + 0.03, TURRET_POS[2]), steel, "y", (28, 18, 12)[lod], parent=hull)


# ----------------------------------------------------------------------------
# Running gear (M730 / M113 5-wheel suspension, front sprocket, rear idler)
# ----------------------------------------------------------------------------


def road_wheel(m, sign, z, sides, mats, parent, lod):
    x, y, r = sign * TRACK_X_CENTER, ROAD_WHEEL_Y, ROAD_WHEEL_R
    if lod == 0:
        for offset in (-0.10, 0.10):
            m.add_cylinder("RoadWheelTire", r, 0.13, (x + offset, y, z), mats["rubber"], "x", sides, parent=parent, caps="none")
        m.add_cylinder("RoadWheelGap", r * 0.56, 0.08, (x, y, z), mats["steel"], "x", sides, parent=parent, caps="none")
        m.add_disc("RoadWheelInner", r, (x - sign * 0.035, y, z), mats["rubber"], "x", sides, parent, float(sign))
        m.add_disc("RoadWheelInner", r, (x + sign * 0.035, y, z), mats["rubber"], "x", sides, parent, float(-sign))
    else:
        m.add_cylinder("RoadWheelTire", r, 0.33, (x, y, z), mats["rubber"], "x", sides, parent=parent, caps="none")

    face_x = x + sign * 0.168
    m.add_disc("RoadWheelTireWall", r, (face_x, y, z), mats["rubber"], "x", sides, parent, float(sign))
    m.add_disc("RoadWheelFace", r * 0.80, (face_x + sign * 0.004, y, z), mats["paint"], "x", sides, parent, float(sign))
    if lod < 2:
        m.add_cylinder(
            "RoadWheelHub",
            r * 0.28,
            0.065,
            (face_x + sign * 0.030, y, z),
            mats["paint"],
            "x",
            max(8, sides // 2),
            parent=parent,
            caps="pos" if sign > 0 else "neg",
        )
    if lod == 0:
        # Classic M113/M730 pressed aluminum dished wheel with 6-bolt ring and steel grease cap
        cap = "pos" if sign > 0 else "neg"
        m.add_cylinder("RoadWheelDish", r * 0.62, 0.02, (face_x + sign * 0.012, y, z), mats["paint"], "x", sides, parent=parent, caps=cap)
        for i in range(6):
            a = i * math.tau / 6
            m.add_disc(
                "RoadWheelBolt",
                0.014,
                (face_x + sign * 0.026, y + r * 0.44 * math.sin(a), z + r * 0.44 * math.cos(a)),
                mats["steel"],
                "x",
                6,
                parent,
                float(sign),
            )
        m.add_disc("RoadWheelHubCap", r * 0.15, (face_x + sign * 0.065, y, z), mats["steel"], "x", 10, parent, float(sign))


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
    # M730 is front-drive: pass SPROCKET (front) then IDLER (rear)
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
            0.132,
            mats["track"],
            pad_mat=mats["rubber"],
            pin_mat=mats["steel"],
            pad=(TRACK_PAD_HEIGHT, 0.52),
            horn=(0.075, 0.052),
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
# M54 Launcher Turret (TurretYaw) and Elevating Quad-Rail Launcher (GunPitch)
# ----------------------------------------------------------------------------


def build_turret(m, turret, mats, lod):
    paint = mats["paint"]
    paint_dark = mats["paint_dark"]
    steel = mats["steel"]
    glass = mats["glass"]
    cavity = mats["cavity"]

    # 1. Circular armored pedestal turntable base seated flush on the hull turret ring
    m.add_cylinder("TurntableBase", 0.62, 0.18, (0.0, 0.09, 0.0), paint_dark, "y", (24, 16, 10)[lod], parent=turret)
    m.add_cylinder("TurntableGearRing", 0.66, 0.06, (0.0, 0.03, 0.0), steel, "y", (24, 16, 10)[lod], parent=turret)

    # 2. Sleek tapered M54 lower gunner's tub (lower waist so panoramic canopy dominates silhouette)
    loft_sections(
        m,
        "GunnerLowerTub",
        [
            (-0.62, hex_section(0.30, 0.30, 0.38, 0.68, 0.06)),
            (-0.34, hex_section(0.37, 0.18, 0.40, 0.70, 0.06)),
            (0.42, hex_section(0.37, 0.18, 0.40, 0.70, 0.06)),
            (0.56, hex_section(0.34, 0.22, 0.36, 0.70, 0.05)),
        ],
        paint,
        turret,
        tint=0.96,
    )

    # 3. Compact sloped rear turret APU / environmental pack bustle (clean low profile behind canopy)
    loft_sections(
        m,
        "TurretApuBustle",
        [
            (0.46, hex_section(0.32, 0.24, 0.30, 0.74, 0.05)),
            (0.84, hex_section(0.30, 0.26, 0.26, 0.66, 0.05)),
        ],
        paint_dark,
        turret,
        tint=0.92,
    )
    if lod < 2:
        m.add_box("ApuVentFrame", (0.40, 0.20, 0.04), (0.0, 0.47, 0.845), steel, turret)
        m.add_box("ApuVentCavity", (0.34, 0.15, 0.02), (0.0, 0.47, 0.860), cavity, turret)
        if lod == 0:
            for i in range(3):
                m.add_box("ApuLouver", (0.32, 0.018, 0.022), (0.0, 0.42 + i * 0.048, 0.865), paint, turret, tint=0.84)
            m.add_cylinder("ApuExhaust", 0.026, 0.18, (0.22, 0.76, 0.68), steel, "y", 8, parent=turret)
        # Turret rear whip antenna (rotates with turret cleanly between missile pairs, never crosses front view)
        ax, az = -0.26, 0.72
        m.add_cylinder("TurretAntennaBase", 0.036, 0.08, (ax, 0.72, az), steel, "y", 8, parent=turret)
        rod(m, "TurretAntenna", (ax, 0.75, az), (ax - 0.03, 2.15, az + 0.08), 0.007, steel, turret, sides=4)

    # 4. Signature M54 Tall Panoramic Sloped Glass Gunner's Canopy (Y = 0.68..1.48 -> prominent greenhouse)
    # Rear solid armored headrest spine behind the glass canopy (Z = +0.20..+0.50)
    loft_sections(
        m,
        "CanopyRearSpine",
        [
            (0.18, hex_section(0.40, 0.68, 0.32, CANOPY_ROOF_LOCAL_Y, 0.04)),
            (0.48, hex_section(0.37, 0.68, 0.29, CANOPY_ROOF_LOCAL_Y - 0.06, 0.04)),
        ],
        paint,
        turret,
        tint=0.98,
    )

    # Tall wrap-around panoramic glass greenhouse (sloped windscreen, deep side panes, overhead sky view)
    loft_sections(
        m,
        "CanopyGlassShell",
        [
            (-0.60, hex_section(0.36, 0.68, 0.34, 0.86, 0.02)),
            (-0.28, hex_section(0.39, 0.68, 0.30, CANOPY_ROOF_LOCAL_Y - 0.02, 0.03)),
            (0.20, hex_section(0.39, 0.68, 0.30, CANOPY_ROOF_LOCAL_Y - 0.02, 0.03)),
        ],
        glass,
        turret,
        tint=1.0,
    )

    # Crisp olive-drab aluminum canopy structural mullions & roof frame framing the panoramic glass
    m.add_box("CanopyRoofCenter", (0.60, 0.042, 0.50), (0.0, CANOPY_ROOF_LOCAL_Y - 0.005, -0.04), paint, turret, tint=0.98)
    m.add_box("CanopyFrontSill", (0.74, 0.050, 0.07), (0.0, 0.69, -0.60), steel, turret)
    if lod < 2:
        m.add_box("OpticalSightHood", (0.14, 0.11, 0.14), (0.0, 0.76, -0.54), steel, turret)
        for sign in (-1, 1):
            rod(m, "CanopyFrontPillar", (sign * 0.37, 0.69, -0.59), (sign * 0.31, CANOPY_ROOF_LOCAL_Y - 0.01, -0.28), 0.022, paint, turret, sides=5)
            rod(m, "CanopyRoofRail", (sign * 0.31, CANOPY_ROOF_LOCAL_Y - 0.01, -0.28), (sign * 0.31, CANOPY_ROOF_LOCAL_Y - 0.01, 0.20), 0.022, paint, turret, sides=5)
            rod(m, "CanopyWaistRail", (sign * 0.39, 0.70, -0.58), (sign * 0.39, 0.70, 0.20), 0.020, steel, turret, sides=5)
            rod(m, "CanopySidePillar", (sign * 0.39, 0.70, -0.18), (sign * 0.31, CANOPY_ROOF_LOCAL_Y - 0.01, -0.18), 0.018, paint, turret, sides=5)
        rod(m, "CanopyBrowBar", (-0.31, CANOPY_ROOF_LOCAL_Y - 0.01, -0.28), (0.31, CANOPY_ROOF_LOCAL_Y - 0.01, -0.28), 0.022, paint, turret, sides=5)

    # Compact FLIR / target acquisition electro-optical pod on left lower turret cheek
    if lod < 2:
        m.add_box("FlirMount", (0.12, 0.12, 0.16), (-0.42, 0.56, -0.32), steel, turret)
        m.add_box("FlirHousing", (0.18, 0.22, 0.32), (-0.52, 0.56, -0.34), paint_dark, turret, tint=0.90)
        m.add_disc("FlirLens", 0.062, (-0.52, 0.58, -0.505), mats["seeker"], "z", 12 if lod == 0 else 8, turret, -1.0)
        if lod == 0:
            m.add_box("FlirHood", (0.20, 0.022, 0.09), (-0.52, 0.675, -0.47), steel, turret)

    # 5. External Heavy Side Elevation Trunnion Housings on upper rear turret spine cheeks
    ty, tz = TRUNNION_LOCAL[1], TRUNNION_LOCAL[2]
    for sign in (-1, 1):
        m.add_box("TrunnionCheek", (0.10, 0.34, 0.32), (sign * 0.40, ty - 0.04, tz + 0.08), paint_dark, turret, tint=0.88)
        m.add_cylinder("TrunnionHousing", 0.115, 0.14, (sign * 0.45, ty, tz), steel, "x", (16, 10, 6)[lod], parent=turret)


def _build_mim72_missile(m, cx, cy, mats, parent, lod):
    """Build one iconic MIM-72 Sidewinder-derived SAM along Z from MISSILE_FRONT_Z to MISSILE_REAR_Z."""
    missile_mat = mats["missile"]
    seeker = mats["seeker"]
    steel = mats["steel"]
    r = MISSILE_RADIUS
    z0 = MISSILE_FRONT_Z   # -2.37 m (nose tip)
    z1 = MISSILE_REAR_Z    # +0.54 m (exhaust exit)
    sides = (10, 6, 5)[lod]

    # 1. Dark hemispherical IR seeker dome nose (z0 .. z0 + 0.11)
    seeker_rings = (
        [(z0, 0.010), (z0 + 0.025, 0.036), (z0 + 0.060, 0.055), (z0 + 0.105, r)]
        if lod == 0
        else [(z0, 0.014), (z0 + 0.055, 0.052), (z0 + 0.105, r)]
    )
    tube(
        m,
        "MissileSeekerDome",
        seeker_rings,
        sides,
        seeker,
        parent,
        pos=(cx, cy, 0.0),
        cap_back=False,
    )

    # 2. Main slender cylindrical off-white tactical missile body (z0 + 0.105 .. z1 - 0.04)
    tube(
        m,
        "MissileBody",
        [
            (z0 + 0.105, r),
            (z1 - 0.04, r),
        ],
        sides,
        missile_mat,
        parent,
        pos=(cx, cy, 0.0),
        cap_front=False,
        cap_back=True,
    )

    # 3. Standard US ordnance color bands (muted yellow HE warhead band + brown rocket motor band)
    if lod == 0:
        tube(
            m,
            "WarheadBand",
            [(z0 + 0.72, r + 0.0025), (z0 + 0.84, r + 0.0025)],
            sides,
            mats["band_yellow"],
            parent,
            pos=(cx, cy, 0.0),
            cap_front=False,
            cap_back=False,
        )
        tube(
            m,
            "MotorBand",
            [(z0 + 1.48, r + 0.0025), (z0 + 1.60, r + 0.0025)],
            sides,
            mats["band_brown"],
            parent,
            pos=(cx, cy, 0.0),
            cap_front=False,
            cap_back=False,
        )

    # 4. Rocket motor steel exhaust nozzle collar & dark cavity at rear
    if lod < 2:
        tube(
            m,
            "MissileNozzle",
            [(z1 - 0.04, r * 0.94), (z1, r * 0.78)],
            sides,
            steel,
            parent,
            pos=(cx, cy, 0.0),
            cap_front=False,
            cap_back=True,
        )
        m.add_disc("MissileNozzleCavity", r * 0.64, (cx, cy, z1 + 0.003), mats["cavity"], "z", sides, parent, 1.0)

    # 5. Four swept-delta forward steering canard fins in 45-degree X-configuration
    if lod < 2:
        canard_profile = [
            (r * 0.85, z0 + 0.24),
            (r * 0.85, z0 + 0.56),
            (0.185, z0 + 0.54),
            (0.165, z0 + 0.44),
        ]
        canard_thick = 0.012 if lod == 0 else 0.016
        for ang in (45.0, 135.0, 225.0, 315.0):
            _extruded_fin_prism(m, "MissileCanard", canard_profile, ang, canard_thick, steel, parent, pos=(cx, cy, 0.0), tint=1.06)
    else:
        # Compact crossed fin block at distant LOD2
        m.add_box("MissileCanardBlock", (0.28, 0.025, 0.28), (cx, cy, z0 + 0.42), steel, parent)
        m.add_box("MissileCanardBlock", (0.025, 0.28, 0.28), (cx, cy, z0 + 0.42), steel, parent)

    # 6. Four large clipped-delta cruciform tail stabilizer fins in 45-degree X-configuration
    # Span = 0.63 m tip-to-tip (r_tip = 0.315 m -> projected X/Y half-span = 0.223 m)
    if lod < 2:
        tail_profile = [
            (r * 0.85, z1 - 0.52),
            (r * 0.85, z1 - 0.03),
            (0.315, z1 - 0.03),
            (0.315, z1 - 0.22),
        ]
        tail_thick = 0.014 if lod == 0 else 0.020
        for idx, ang in enumerate((45.0, 135.0, 225.0, 315.0)):
            _extruded_fin_prism(m, "MissileTailFin", tail_profile, ang, tail_thick, steel, parent, pos=(cx, cy, 0.0), tint=1.02)
            # Signature MIM-72 rolleron tab on two opposing tail fins (LOD0)
            if lod == 0 and idx % 2 == 0:
                a = math.radians(ang)
                rx, ry = math.cos(a), math.sin(a)
                tx, ty = -math.sin(a), math.cos(a)
                obox(
                    m,
                    "TailRolleron",
                    (cx + rx * 0.295, cy + ry * 0.295, z1 - 0.045),
                    ((tx, ty, 0.0), (rx, ry, 0.0), (0.0, 0.0, 1.0)),
                    (0.014, 0.024, 0.034),
                    mats["paint_dark"],
                    parent,
                )
    else:
        # Simplified diagonal X-fin plates at distant LOD2 (preserves silhouette & clearance bounds)
        for ang in (45.0, 135.0):
            a = math.radians(ang)
            rx, ry = math.cos(a), math.sin(a)
            tx, ty = -math.sin(a), math.cos(a)
            obox(
                m,
                "MissileTailCross",
                (cx, cy, z1 - 0.26),
                ((tx, ty, 0.0), (rx, ry, 0.0), (0.0, 0.0, 1.0)),
                (0.014, 0.31, 0.22),
                steel,
                parent,
            )


def build_launcher_cradle(m, pitch, mats, lod):
    paint = mats["paint"]
    paint_dark = mats["paint_dark"]
    steel = mats["steel"]

    # Left and right solid cantilevered M54 box-girder launch arms (|X| >= 0.48 m -> ZERO overlap with canopy or APU!)
    # Replaces thin wire-like ladder trusses with authentic heavy welded M54 horizontal launch beams.
    for sign in (-1, 1):
        # Heavy trunnion pivot hub drum mated flush to turret trunnion housing
        m.add_cylinder("WingPivotHub", 0.11, 0.12, (sign * 0.53, 0.0, 0.0), steel, "x", (14, 10, 6)[lod], parent=pitch)
        # Main solid cantilevered M54 launch beam (monolithic tapered horizontal girder supporting both rails)
        m.add_box("LaunchWingMainBeam", (0.86, 0.15, 0.34), (sign * 0.92, -0.09, -0.08), paint, pitch, tint=0.95)
        # Molded lower reinforcement flange & tapered forward fairing plate (no hollow truss rods)
        m.add_box("LaunchWingFlange", (0.80, 0.06, 0.46), (sign * 0.94, -0.15, -0.20), paint_dark, pitch, tint=0.90)
        if lod < 2:
            # Clean outboard end cap fairing on each wing beam
            m.add_box("LaunchWingCap", (0.04, 0.15, 0.34), (sign * 1.35, -0.09, -0.08), steel, pitch)

    # Four extruded M54 launch rails + missile launch shoes + 4x individually toggleable MIM-72 SAM nodes
    for idx, (_launch_name, cx, cy) in enumerate(MISSILE_SLOTS):
        # Extruded aluminum launch rail running underneath the missile body (sleek M54 profile)
        m.add_box("LaunchRailBeam", (0.072, 0.070, 2.02), (cx, cy - 0.132, -0.58), paint_dark, pitch, tint=0.92)
        if lod < 2:
            m.add_box("LaunchRailTrack", (0.040, 0.030, 2.08), (cx, cy - 0.086, -0.58), steel, pitch)
            for sz in (-1.38, -0.62, 0.18):
                m.add_box("LaunchShoe", (0.066, 0.042, 0.095), (cx, cy - 0.064, sz), steel, pitch)
            if lod == 0:
                m.add_box("RailEndCap", (0.085, 0.095, 0.032), (cx, cy - 0.12, 0.44), steel, pitch)
                m.add_box("UmbilicalBox", (0.038, 0.052, 0.18), (cx, cy - 0.155, -0.14), steel, pitch)

        # Exposed MIM-72 Sidewinder SAM under its own Missile_0k node so the client can hide expended missiles
        missile_node = m.node(f"Missile_0{idx + 1}", (cx, cy, 0.0), pitch)
        _build_mim72_missile(m, 0.0, 0.0, mats, missile_node, lod)


# ----------------------------------------------------------------------------
# US Army Tactical Markings (white star + tactical unit code on flat side bays)
# ----------------------------------------------------------------------------


def build_markings(m, hull):
    atlas = MarkingAtlas(512, 256)
    atlas.star((0.0, 0.0, 0.5, 1.0), fill=(236, 234, 222, 255))
    atlas.text((0.5, 0.18, 1.0, 0.82), "A14", fill=(236, 234, 222, 255))
    material = decal_material(m, atlas, "Chaparral_Markings")

    # Crisp flat vertical side panels on rear spare-missile stowage bays (|X| = 1.320, Y = 1.18..1.62)
    for sign in (-1, 1):
        normal = (float(sign), 0.0, 0.0)
        up = (0.0, 1.0, 0.0)
        x_side = sign * 1.324
        y_mid = 1.40
        add_decal(m, "MarkingStar", hull, (x_side, y_mid, -0.18), normal, up, (0.34, 0.34), (0.0, 0.0, 0.5, 1.0), material)
        add_decal(m, "MarkingCode", hull, (x_side, y_mid, 0.46), normal, up, (0.56, 0.30), (0.5, 0.0, 1.0, 1.0), material)


# ----------------------------------------------------------------------------
# Assembly, measurement, and manifest export
# ----------------------------------------------------------------------------


def build_chaparral_lod(lod=0, output_dir=None):
    m = GltfModel(f"Chaparral_LOD{lod}")
    m.data["asset"]["generator"] = "Dead Ground M48 Chaparral model authoring"
    mats = materials(m)

    hull = m.node("Hull")
    left = m.node("LeftTrack")
    right = m.node("RightTrack")
    turret = m.node("TurretYaw", TURRET_POS)
    pitch = m.node("GunPitch", TRUNNION_LOCAL, turret)
    m.node("Muzzle", (0.0, MISSILE_Y, LAUNCH_Z), pitch)
    for launch_name, cx, cy in MISSILE_SLOTS:
        m.node(launch_name, (cx, cy, LAUNCH_Z), pitch)

    build_hull(m, hull, mats, lod)
    build_running_gear(m, left, -1, mats, lod)
    build_running_gear(m, right, 1, mats, lod)
    build_turret(m, turret, mats, lod)
    build_launcher_cradle(m, pitch, mats, lod)

    bake_vertex_shading(m, gear_nodes=("LeftTrack", "RightTrack"), max_edge=(0.42, 0.85, None)[lod])
    emit_motion_parts(m)
    if lod < 2:
        build_markings(m, hull)

    out_dir = Path(output_dir) if output_dir else DEFAULT_OUTPUT_DIR
    out_dir.mkdir(parents=True, exist_ok=True)
    name = "chaparral.glb" if lod == 0 else f"chaparral_lod{lod}.glb"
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
    lods = [build_chaparral_lod(lod, out_dir) for lod in range(3)]
    bounds = measure_glb(out_dir / "chaparral.glb")
    lo, hi = bounds["min"], bounds["max"]
    trunnion_world = [round(TURRET_POS[i] + TRUNNION_LOCAL[i], 4) for i in range(3)]

    launch_points = [
        {"name": name, "local_position": [round(cx, 4), round(cy, 4), round(LAUNCH_Z, 4)]}
        for name, cx, cy in MISSILE_SLOTS
    ]

    manifest = {
        "asset": "M48 Chaparral (M730 carrier with M54 launcher and 4x MIM-72 SAMs)",
        "configuration": "Combat-ready firing configuration with folded cab blast shield, stowed canopy bows, panoramic glazed M54 gunner turret, and 4 exposed MIM-72 Sidewinder missiles on cantilevered side rails",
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
            "cab_roof_height_meters": REFERENCE_CAB_HEIGHT,
            "ground_clearance_meters": REFERENCE_CLEARANCE,
            "track_gauge_meters": TRACK_GAUGE,
            "track_width_meters": TRACK_WIDTH,
            "road_wheels_per_side": len(ROAD_WHEEL_Z),
            "missile_length_meters": MISSILE_LENGTH,
            "missile_count": len(MISSILE_SLOTS),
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
                "role": "M54 launcher turret pedestal ring",
                "position": list(TURRET_POS),
                "axis": "+Y",
                "rotation_y_range_degrees": [-180.0, 180.0],
                "continuous_traverse": True,
                "note": "positive rotation about +Y turns the turret to the left",
            },
            "GunPitch": {
                "role": "MIM-72 quad-rail elevation trunnions",
                "parent": "TurretYaw",
                "local_position": list(TRUNNION_LOCAL),
                "rest_world_position": trunnion_world,
                "axis": "+X",
                "rotation_x_range_degrees": [ELEVATION_MIN_DEG, ELEVATION_MAX_DEG],
                "note": "positive rotation about +X raises the missile noses skyward; clears hull cab and rear bays over full 360-degree traverse",
            },
            "Muzzle": {
                "parent": "GunPitch",
                "role": "generic effect anchor at launcher front center",
                "local_position": [0.0, round(MISSILE_Y, 4), round(LAUNCH_Z, 4)],
            },
            "launch_points": {
                "parent": "GunPitch",
                "count": len(MISSILE_SLOTS),
                "bore_axis": "-Z of GunPitch",
                "points": launch_points,
                "firing_order": [name for name, _, _ in MISSILE_SLOTS],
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
        "simplifications": [
            "Modeled in combat-ready firing configuration with cab blast shield deployed and canvas cover stowed.",
            "Small external tie-downs, spare track links, and gunner interior controls are simplified for RTS readability.",
            "No reload handling crane or internal hull interior.",
        ],
        "unsupported_motions": [
            "Suspension travel and folding travel canvas bow erection.",
            "Cab door, crew hatch, and rear tailgate opening.",
            "No BarrelRecoil node: missile launch uses rocket exhaust/backblast rather than barrel recoil.",
        ],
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
