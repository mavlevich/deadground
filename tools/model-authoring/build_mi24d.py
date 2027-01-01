"""Blender 5.2+ rigging, LOD, and Cold War PBR grading pipeline for Mil Mi-24D (Hind-D).

Source 3D asset (CC-BY-4.0):
  Title:   Hind Attack Helicopter
  Author:  Ashley Aslett (https://sketchfab.com/AshleyAslett)
  Source:  https://sketchfab.com/3d-models/hind-attack-helicopter-bb65bdfde2c54007a52dfbe1d91d930d
  License: CC-BY-4.0 (https://creativecommons.org/licenses/by/4.0/)

Pipeline operations:
  1. Imports the source GLB (default search: tools/model-authoring/sources/hind_attack_helicopter.glb,
     then ~/Downloads/hind_attack_helicopter.glb, or explicit --source <path>).
  2. Normalizes coordinates to Dead Ground 1:1 metric scale (17.30 m main rotor diameter,
     Blender +Y forward -> glTF -Z forward, port -X tail rotor, tires seated flush at Z = 0.0 m).
  3. Upgrades the 4K source PBR atlas for Dead Ground Cold War realism:
     - Converts murky olive opaque canopy windows into dark smoked dielectric armored glass
     - Shifts overly bright cyan belly paint into authentic weathered Soviet AMT-7 blue-grey
     - Warms cool grey camo tones into dusty 1980 GSFG field olive / earth khaki
     - Mutes neon-yellow warning blobs & bright rotor tips into operational low-vis markings
     - Calibrates dielectric matte armor roughness (0.72-0.88 on paint, crisp gloss on glass,
       metallic sheen preserved on gun barrels, rotor hub, exhausts, and landing struts)
  4. Partitions the 107 source sub-meshes into Dead Ground's articulated helicopter rig:
     Fuselage, MainRotor, MainRotorBlur, TailRotor, TailRotorBlur, TurretYaw -> GunPitch ->
     BarrelRecoil -> Muzzle, RocketPodLeft/Right, AtgmLeft/Right, and FlareDispenser.
  5. Exports 3 monotonic LOD GLBs (LOD0 full detail @ 3072px, LOD1 @ 1024px, LOD2 @ 512px)
     with packed JPEG92 PBR textures and writes manifest.json with CC-BY-4.0 attribution.

Run via Blender headless:
  blender --background --python-exit-code 1 --python tools/model-authoring/build_mi24d.py
"""

from __future__ import annotations

import json
import math
import sys
from pathlib import Path

import bmesh
import bpy
import numpy as np
from mathutils import Euler, Matrix, Vector

REPO_ROOT = Path(__file__).resolve().parents[2]
OUT_DIR = REPO_ROOT / "src" / "Game.Godot" / "Assets" / "Vehicles" / "MI24D"
DEFAULT_SOURCES = [
    REPO_ROOT / "tools" / "model-authoring" / "sources" / "hind_attack_helicopter.glb",
    Path.home() / "Downloads" / "hind_attack_helicopter.glb",
]

TARGET_ROTOR_DIAMETER_M = 17.30  # Historical Mil Mi-24D 5-blade main rotor diameter

# Exact sub-mesh prefix assignments from the source Hind GLB
MAIN_ROTOR_PREFIXES = (
    "rotorblades_",
    "rotorbladeclamps_",
    "rotorbladehinge_",
    "rotorbladeblockjoint_",
    "rotorbladehub_",
    "rotorbladecap_",
    "rotorshaft_",
    "rotorconnectingrods_",
    "rotorcrown_",
    "rotorrods_",
    "rotorhinges_",
    "rotorbolts_",
    "rotorring_",
)

TAIL_ROTOR_PREFIXES = (
    "tailrotorblades_",
    "tailrotorblocks_",
    "tailrotorshaft_",
    "tailrotorconnectingrods_",
    "tailrotorhub_",
    "tailrotorring_",
)

TURRET_YAW_PREFIXES = (
    "cannonturretball_",
    "cannonturretpivot_",
)

GUN_PITCH_PREFIXES = (
    "cannonbase_",
    "cannonbarrelbaseslope_",
    "cannonbarrelshround_",
    "cannondrums_",
)

BARREL_RECOIL_PREFIXES = (
    "cannonbarrels_",
    "cannonbarrelspacer_",
    "cannonbarrelspring_",
    "cannonbarrelcap_",
)

# Small ornamental details dropped at distant LOD2 to keep triangle budget <= 10,000
LOD2_DROP_PREFIXES = (
    "Bellywires_",
    "Flarewires_",
    "missilewires",
    "tailwires_",
    "rotorbolts_",
    "rotorconnectingrods_",
    "rotorrods_",
    "tailrotorconnectingrods_",
    "cockpitlatch_",
    "windwipers_",
    "sensorpodvane_",
    "missilerailspacers_",
    "misslestarterbracket_",
    "rockettubes",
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
        "Source GLB 'hind_attack_helicopter.glb' (CC-BY-4.0 by Ashley Aslett) not found. "
        "Download from https://sketchfab.com/3d-models/hind-attack-helicopter-bb65bdfde2c54007a52dfbe1d91d930d "
        "and place at tools/model-authoring/sources/hind_attack_helicopter.glb or pass -- --source <path>."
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
    """Clean area/bilinear resize for power-of-2 or arbitrary square texture sizes."""
    h, w, c = arr.shape
    if h == target_size and w == target_size:
        return arr
    # Fast exact integer block average when divisible (4096 -> 2048 -> 1024 -> 512)
    if h % target_size == 0 and w % target_size == 0:
        fy = h // target_size
        fx = w // target_size
        return arr.reshape(target_size, fy, target_size, fx, c).mean(axis=(1, 3))
    # Smooth bilinear resampling for non-power-of-two target (e.g. 4096 -> 3072)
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


def grade_coldwar_pbr_textures(
    alb_rgba: np.ndarray,
    orm_rgba: np.ndarray,
    nrm_rgba: np.ndarray,
) -> tuple[np.ndarray, np.ndarray, np.ndarray]:
    """Surgical Cold War Soviet Army Aviation (1980 GSFG) texture enhancement on the 4K atlas.

    Operates in top-down (row 0 = top) coordinates matching standard UV inspection:
    1. Canopy glass & cabin window islands: replaces murky opaque olive with deep smoked
       dark dielectric armored glass + smooth specular sheen.
    2. Bright cyan belly paint: desaturates & softens into weathered Soviet AMT-7 blue-grey.
    3. Cool grey-green upper camo: warms into authentic dusty field olive / earth-khaki
       with subtle panel micro-sharpening.
    4. Neon yellow warning strips & rotor tips: tones down into faded operational ochre,
       and paints bright rotor tips low-vis matte grey-olive.
    5. Bright neon Red Star / bort 88: slight operational sun-fade for battlefield realism.
    6. Dielectric matte roughness calibration: lifts painted metal roughness to 0.72-0.88
       while preserving bare metal sheen, grime variation, and glossy armored glazing.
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

    r = alb[..., 0]
    g = alb[..., 1]
    b = alb[..., 2]
    luma = 0.299 * r + 0.587 * g + 0.114 * b

    # 1. Identify canopy glass & troop cabin window pixels cleanly by UV region + smooth roughness feathering
    # (feathered mask avoids blotchy edges where artist painted dust/wear on glass with roughness 0.35-0.55)
    in_canopy_box = (xn >= 0.575) & (xn <= 0.728) & (yn >= 0.100) & (yn <= 0.365)
    canopy_glass_w = np.where(in_canopy_box, np.clip((0.56 - rough) / 0.22, 0.0, 1.0), 0.0)
    in_cabin_win_box = (xn >= 0.145) & (xn <= 0.195) & (yn >= 0.115) & (yn <= 0.265)
    cabin_win_w = np.where(in_cabin_win_box & (metal > 0.30), np.clip((0.46 - rough) / 0.20, 0.0, 1.0), 0.0)
    glass_w = np.maximum(canopy_glass_w, cabin_win_w)
    all_glass = glass_w > 0.35

    # 2. Identify bright cyan-blue belly paint (R < B - 0.08, B > 0.30)
    cyan_strength = np.clip((b - r - 0.05) / 0.18, 0.0, 1.0) * np.clip((b - 0.24) / 0.18, 0.0, 1.0)
    cyan_strength = cyan_strength * (1.0 - glass_w)

    # 3. Identify bright neon-yellow warning markings & bright yellow rotor tip cap
    yellow_strength = (
        np.clip((r - 0.44) / 0.22, 0.0, 1.0)
        * np.clip((g - 0.34) / 0.22, 0.0, 1.0)
        * np.clip((0.30 - b) / 0.14, 0.0, 1.0)
        * np.clip((r - b - 0.28) / 0.20, 0.0, 1.0)
    )
    in_rotor_tip_box = (xn >= 0.895) & (yn <= 0.045)
    rotor_tip_yellow = in_rotor_tip_box & (yellow_strength > 0.18)

    # 4. Identify bright red Soviet star & tactical bort numerals
    red_strength = (
        np.clip((r - 0.42) / 0.24, 0.0, 1.0)
        * np.clip((0.26 - g) / 0.14, 0.0, 1.0)
        * np.clip((0.26 - b) / 0.14, 0.0, 1.0)
    )

    # --- Apply Albedo Enhancements ---
    # Subtle micro-detail unsharp mask on airframe paint (makes rivets & panel lines pop!)
    blurred = _box_blur_3x3(alb)
    alb = np.clip(alb + (alb - blurred) * 0.45, 0.0, 1.0)

    # A) Warm cool grey-green camo into authentic 1980 Soviet GSFG field olive / dusty khaki
    paint_mask = (1.0 - cyan_strength) * (1.0 - yellow_strength) * (1.0 - red_strength) * (1.0 - all_glass.astype(np.float32))
    paint_mask *= np.clip((0.45 - metal) / 0.25, 0.0, 1.0)
    warmed = np.stack(
        [
            np.clip(alb[..., 0] * 1.08 + 0.012, 0.0, 1.0),
            np.clip(alb[..., 1] * 1.03 + 0.006, 0.0, 1.0),
            np.clip(alb[..., 2] * 0.85, 0.0, 1.0),
        ],
        axis=-1,
    )
    # Slightly darken overly bright pale grey patches so camouflage reads gritty and cohesive
    pale_damp = 1.0 - 0.14 * np.clip((luma - 0.36) / 0.28, 0.0, 1.0)
    warmed *= pale_damp[..., None]
    alb = alb * (1.0 - paint_mask[..., None]) + warmed * paint_mask[..., None]

    # B) Shift bright cyan belly paint -> weathered Soviet AMT-7 light blue-grey
    luma_now = 0.299 * alb[..., 0] + 0.587 * alb[..., 1] + 0.114 * alb[..., 2]
    amt7_target = np.stack(
        [
            luma_now * 0.86,
            luma_now * 0.96,
            luma_now * 1.04,
        ],
        axis=-1,
    ) * 0.84
    alb = alb * (1.0 - cyan_strength[..., None] * 0.72) + amt7_target * (cyan_strength[..., None] * 0.72)

    # C) Tone down neon-yellow warning markings into realistic faded operational ochre
    muted_yel = np.stack(
        [
            alb[..., 0] * 0.64 + 0.05,
            alb[..., 1] * 0.68 + 0.04,
            alb[..., 2] * 0.75 + 0.14,
        ],
        axis=-1,
    )
    alb = alb * (1.0 - yellow_strength[..., None] * 0.75) + muted_yel * (yellow_strength[..., None] * 0.75)
    # Replace bright yellow airshow rotor tips with weathered low-vis matte grey-olive
    lowvis_tip = np.array([0.22, 0.23, 0.19], dtype=np.float32)
    alb[rotor_tip_yellow] = alb[rotor_tip_yellow] * 0.15 + lowvis_tip * 0.85

    # D) Slight operational fade on neon crimson Red Star & red markings
    muted_red = np.stack(
        [
            alb[..., 0] * 0.72 + 0.04,
            alb[..., 1] * 0.90 + 0.07,
            alb[..., 2] * 0.90 + 0.06,
        ],
        axis=-1,
    )
    alb = alb * (1.0 - red_strength[..., None] * 0.70) + muted_red * (red_strength[..., None] * 0.70)

    # E) Upgrade murky olive canopy windows & cabin glass -> sleek dark smoked armored glass!
    # Smooth feathered blend eliminates harsh dust blotch boundaries on front windshields.
    glass_grad = np.clip((0.36 - yn) / 0.26, 0.0, 1.0)
    glass_col = np.stack(
        [
            0.022 + 0.024 * glass_grad,
            0.038 + 0.034 * glass_grad,
            0.048 + 0.042 * glass_grad,
        ],
        axis=-1,
    )
    alb = alb * (1.0 - canopy_glass_w[..., None] * 0.90) + glass_col * (canopy_glass_w[..., None] * 0.90)
    win_col = np.array([0.026, 0.040, 0.046], dtype=np.float32)
    alb = alb * (1.0 - cabin_win_w[..., None] * 0.92) + win_col[None, None, :] * (cabin_win_w[..., None] * 0.92)

    # Subtle ambient occlusion deepening in panel crevices
    ao_boost = np.clip(0.82 + 0.22 * ao, 0.74, 1.02)
    alb = np.clip(alb * ao_boost[..., None], 0.0, 1.0)

    # --- Calibrate ORM (R=AO, G=Roughness, B=Metallic) for Metal 3.2 PBR ---
    non_metal_paint = (~all_glass) & (metal < 0.35)
    # Matte military enamel (0.70 - 0.92), preserving original weathering variation
    rough_matte = np.clip(0.64 + (rough - 0.35) * 0.62, 0.68, 0.94)
    rough = np.where(non_metal_paint, rough_matte, rough)
    metal = np.where(non_metal_paint, np.minimum(metal, 0.04), metal)

    # Keep bare steel / gunmetal / exhaust / struts crisp metallic PBR
    bare_metal = (~all_glass) & (metal >= 0.35)
    rough = np.where(bare_metal, np.clip(rough * 0.88 + 0.06, 0.28, 0.56), rough)

    # Smooth feathered glossy armored glass reflections
    rough = rough * (1.0 - glass_w) + 0.065 * glass_w
    metal = metal * (1.0 - glass_w) + 0.18 * glass_w
    ao = ao * (1.0 - glass_w) + 0.96 * glass_w
    ao = np.clip(ao, 0.18, 1.0)

    # --- Subtly reinforce normal map XY relief (+18%) for crisp raking sunlight ---
    nxy = (nrm[..., :2] - 0.5) * 1.18
    nz = np.sqrt(np.clip(1.0 - nxy[..., 0] ** 2 - nxy[..., 1] ** 2, 0.05, 1.0))
    nrm_out = np.stack([np.clip(nxy[..., 0] + 0.5, 0.0, 1.0), np.clip(nxy[..., 1] + 0.5, 0.0, 1.0), nz], axis=-1)

    ones = np.ones((h, w, 1), dtype=np.float32)
    alb_out = np.concatenate([np.clip(alb, 0.0, 1.0), ones], axis=-1)
    orm_out = np.concatenate([np.stack([ao, rough, metal], axis=-1), ones], axis=-1)
    nrm_rgba_out = np.concatenate([np.clip(nrm_out, 0.0, 1.0), ones], axis=-1)
    return alb_out, orm_out, nrm_rgba_out


def make_graded_airframe_material(
    alb_rgba: np.ndarray,
    orm_rgba: np.ndarray,
    nrm_rgba: np.ndarray,
    lod: int,
) -> bpy.types.Material:
    tex_size = 3072 if lod == 0 else (1024 if lod == 1 else 512)
    a_ds = downsample_box(alb_rgba, tex_size)
    o_ds = downsample_box(orm_rgba, tex_size)
    n_ds = downsample_box(nrm_rgba, tex_size)

    img_alb = numpy_to_packed_image(f"Mi24_Airframe_Alb_L{lod}", a_ds, "sRGB")
    img_orm = numpy_to_packed_image(f"Mi24_Airframe_ORM_L{lod}", o_ds, "Non-Color")
    img_nrm = numpy_to_packed_image(f"Mi24_Airframe_Nrm_L{lod}", n_ds, "Non-Color")

    mat = bpy.data.materials.new(name=f"Mi24_AirframePBR_L{lod}")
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

    # Standard glTF occlusion node so AO channel (Red) exports cleanly into occlusionTexture
    gltf_occ = nt.nodes.new("ShaderNodeGroup")
    occ_tree = bpy.data.node_groups.get("glTF Material Output")
    if occ_tree is None:
        occ_tree = bpy.data.node_groups.new("glTF Material Output", "ShaderNodeTree")
        occ_tree.interface.new_socket(name="Occlusion", in_out="INPUT", socket_type="NodeSocketFloat")
    gltf_occ.node_tree = occ_tree
    nt.links.new(sep.outputs["Red"], gltf_occ.inputs["Occlusion"])

    tex_nrm = nt.nodes.new("ShaderNodeTexImage")
    tex_nrm.image = img_nrm
    nrm_node = nt.nodes.new("ShaderNodeNormalMap")
    nrm_node.inputs["Strength"].default_value = 1.0
    nt.links.new(tex_nrm.outputs["Color"], nrm_node.inputs["Color"])
    nt.links.new(nrm_node.outputs["Normal"], bsdf.inputs["Normal"])

    mat.use_fake_user = True
    return mat


def make_rotor_blur_material() -> bpy.types.Material:
    mat = bpy.data.materials.new(name="Mi24_RotorBlur")
    mat.use_nodes = True
    nt = mat.node_tree
    nt.nodes.clear()
    out = nt.nodes.new("ShaderNodeOutputMaterial")
    bsdf = nt.nodes.new("ShaderNodeBsdfPrincipled")
    bsdf.inputs["Base Color"].default_value = (0.10, 0.11, 0.095, 1.0)
    bsdf.inputs["Roughness"].default_value = 0.85
    bsdf.inputs["Metallic"].default_value = 0.02
    bsdf.inputs["Alpha"].default_value = 0.22
    nt.links.new(bsdf.outputs["BSDF"], out.inputs["Surface"])
    mat.blend_method = "BLEND"
    mat.use_fake_user = True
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


def _matches_any(name: str, prefixes: tuple[str, ...]) -> bool:
    return any(name.startswith(p) for p in prefixes)


def _join_meshes_in_local_space(
    name: str,
    objs: list[bpy.types.Object],
    pivot_world: Vector,
    mat: bpy.types.Material,
    parent: bpy.types.Object,
    decimate_ratio: float = 1.0,
) -> bpy.types.Object:
    """Bake world transforms of `objs` cleanly into one mesh whose local origin is `pivot_world`."""
    inv_pivot = Matrix.Translation(-pivot_world)
    bm_all = bmesh.new()
    for o in objs:
        me = o.data
        bm_tmp = bmesh.new()
        bm_tmp.from_mesh(me)
        bmesh.ops.transform(bm_tmp, matrix=inv_pivot @ o.matrix_world, verts=bm_tmp.verts)
        # Copy into combined BMesh preserving UV layer!
        tmp_mesh = bpy.data.meshes.new("_tmp_merge")
        bm_tmp.to_mesh(tmp_mesh)
        bm_tmp.free()
        bm_all.from_mesh(tmp_mesh)
        bpy.data.meshes.remove(tmp_mesh)

    mesh = bpy.data.meshes.new(name)
    bm_all.to_mesh(mesh)
    bm_all.free()

    obj = bpy.data.objects.new(name, mesh)
    bpy.context.scene.collection.objects.link(obj)
    obj.parent = parent
    obj.data.materials.clear()
    obj.data.materials.append(mat)
    obj.data.polygons.foreach_set("use_smooth", [True] * len(obj.data.polygons))
    obj.data.update()

    if decimate_ratio < 0.999 and len(obj.data.polygons) > 64:
        mod = obj.modifiers.new("Decimate", "DECIMATE")
        mod.decimate_type = "COLLAPSE"
        mod.ratio = decimate_ratio
        mod.delimit = {"UV", "SHARP"}
        dg = bpy.context.evaluated_depsgraph_get()
        eval_m = bpy.data.meshes.new_from_object(obj.evaluated_get(dg))
        obj.modifiers.clear()
        old_m = obj.data
        obj.data = eval_m
        bpy.data.meshes.remove(old_m)

    # Ensure triangulated clean export
    bm_tri = bmesh.new()
    bm_tri.from_mesh(obj.data)
    bmesh.ops.triangulate(bm_tri, faces=bm_tri.faces)
    bm_tri.to_mesh(obj.data)
    bm_tri.free()
    obj.data.polygons.foreach_set("use_smooth", [True] * len(obj.data.polygons))
    obj.data.update()
    return obj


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
    alb_graded: np.ndarray,
    orm_graded: np.ndarray,
    nrm_graded: np.ndarray,
    lod: int,
) -> dict:
    clear_scene()
    bpy.ops.import_scene.gltf(filepath=str(source_glb))

    src_meshes = [o for o in bpy.data.objects if o.type == "MESH"]
    if not src_meshes:
        raise RuntimeError(f"No meshes imported from {source_glb}")

    # Measure source rotor diameter & ground contact in raw world space
    rotor_objs = [o for o in src_meshes if o.name.startswith("rotorblades_")]
    rmn, rmx = _world_bounds(rotor_objs)
    raw_rotor_diam = max(rmx.x - rmn.x, rmx.y - rmn.y)
    scale = TARGET_ROTOR_DIAMETER_M / max(raw_rotor_diam, 1e-4)

    gmn, gmx = _world_bounds(src_meshes)
    z_floor_shift = -gmn.z * scale

    # Source faces -Y forward; rotate 180 deg around Z so nose = +Y in Blender (-Z forward in Godot!).
    # Also shift Y slightly forward so the hull CG / main gearbox sits near origin (+1.35 m).
    shaft_objs = [o for o in src_meshes if o.name.startswith("rotorshaft_")]
    smn, smx = _world_bounds(shaft_objs)
    shaft_center_raw = (smn + smx) * 0.5
    y_center_shift = 1.25 - (-shaft_center_raw.y * scale)
    x_center_shift = -(-shaft_center_raw.x * scale)

    norm_mat = (
        Matrix.Translation(Vector((x_center_shift, y_center_shift, z_floor_shift)))
        @ Matrix.Rotation(math.pi, 4, "Z")
        @ Matrix.Scale(scale, 4)
    )

    # Apply normalization cleanly to every imported mesh's world matrix (bake parent hierarchy)
    bpy.context.view_layer.update()
    for o in src_meshes:
        mw = o.matrix_world.copy()
        o.parent = None
        o.matrix_world = norm_mat @ mw
    bpy.context.view_layer.update()

    # Partition source meshes into Dead Ground's articulated helicopter groups
    grp_main_rotor: list[bpy.types.Object] = []
    grp_tail_rotor: list[bpy.types.Object] = []
    grp_turret_yaw: list[bpy.types.Object] = []
    grp_gun_pitch: list[bpy.types.Object] = []
    grp_barrel_recoil: list[bpy.types.Object] = []
    grp_fuselage: list[bpy.types.Object] = []

    for o in src_meshes:
        nm = o.name
        if lod == 2 and _matches_any(nm, LOD2_DROP_PREFIXES):
            continue
        if _matches_any(nm, MAIN_ROTOR_PREFIXES):
            grp_main_rotor.append(o)
        elif _matches_any(nm, TAIL_ROTOR_PREFIXES):
            grp_tail_rotor.append(o)
        elif _matches_any(nm, TURRET_YAW_PREFIXES):
            grp_turret_yaw.append(o)
        elif _matches_any(nm, GUN_PITCH_PREFIXES):
            grp_gun_pitch.append(o)
        elif _matches_any(nm, BARREL_RECOIL_PREFIXES):
            grp_barrel_recoil.append(o)
        else:
            grp_fuselage.append(o)

    # Compute exact articulated pivot centers & weapon anchors directly from normalized geometry!
    mr_hub_objs = [o for o in grp_main_rotor if o.name.startswith("rotorbladehub_")] or grp_main_rotor
    mr_mn, mr_mx = _world_bounds(mr_hub_objs)
    main_rotor_pivot = (mr_mn + mr_mx) * 0.5
    mr_blade_mn, mr_blade_mx = _world_bounds([o for o in grp_main_rotor if o.name.startswith("rotorblades_")])
    main_rotor_radius = max(mr_blade_mx.x - mr_blade_mn.x, mr_blade_mx.y - mr_blade_mn.y) * 0.5

    tr_shaft_objs = [o for o in grp_tail_rotor if o.name.startswith("tailrotorshaft_")] or grp_tail_rotor
    tr_mn, tr_mx = _world_bounds(tr_shaft_objs)
    tail_rotor_pivot = (tr_mn + tr_mx) * 0.5
    tr_blade_mn, tr_blade_mx = _world_bounds([o for o in grp_tail_rotor if o.name.startswith("tailrotorblades_")])
    tail_rotor_radius = max(tr_blade_mx.z - tr_blade_mn.z, tr_blade_mx.y - tr_blade_mn.y) * 0.5

    tur_mn, tur_mx = _world_bounds(grp_turret_yaw)
    turret_pivot = (tur_mn + tur_mx) * 0.5

    pitch_mn, pitch_mx = _world_bounds(grp_gun_pitch)
    gun_pitch_pivot = Vector((turret_pivot.x, (pitch_mn.y + pitch_mx.y) * 0.5, (pitch_mn.z + pitch_mx.z) * 0.5))

    bbl_mn, bbl_mx = _world_bounds(grp_barrel_recoil)
    barrel_pivot = Vector((gun_pitch_pivot.x, bbl_mn.y, (bbl_mn.z + bbl_mx.z) * 0.5))
    muzzle_world = Vector((gun_pitch_pivot.x, bbl_mx.y + 0.02, (bbl_mn.z + bbl_mx.z) * 0.5))

    # Weapon & flare anchor locations measured from the actual pod/missile/flare meshes
    rpod_objs = [o for o in src_meshes if o.name.startswith("rocketpod")]
    rp_mn, rp_mx = _world_bounds(rpod_objs)
    rpod_x = max(abs(rp_mn.x), abs(rp_mx.x)) * 0.80
    rpod_y = rp_mx.y
    rpod_z = (rp_mn.z + rp_mx.z) * 0.5

    atgm_objs = [o for o in src_meshes if o.name.startswith("missile_")]
    at_mn, at_mx = _world_bounds(atgm_objs)
    atgm_x = max(abs(at_mn.x), abs(at_mx.x)) * 0.94
    atgm_y = at_mx.y
    atgm_z = (at_mn.z + at_mx.z) * 0.5

    flare_objs = [o for o in src_meshes if o.name.startswith("flarelauncher")]
    fl_mn, fl_mx = _world_bounds(flare_objs)
    flare_pos = Vector((0.0, (fl_mn.y + fl_mx.y) * 0.5, (fl_mn.z + fl_mx.z) * 0.5))

    # Build graded PBR materials for this LOD
    mat_airframe = make_graded_airframe_material(alb_graded, orm_graded, nrm_graded, lod)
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
    _make_empty("AtgmLeft", Vector((-atgm_x, atgm_y, atgm_z)), fuselage)
    _make_empty("AtgmRight", Vector((atgm_x, atgm_y, atgm_z)), fuselage)
    _make_empty("FlareDispenser", flare_pos, fuselage)

    dec_fuse = 1.0 if lod == 0 else (0.42 if lod == 1 else 0.19)
    dec_rotor = 1.0 if lod == 0 else (0.45 if lod == 1 else 0.24)
    dec_gun = 1.0 if lod == 0 else (0.50 if lod == 1 else 0.30)

    created_meshes = [
        _join_meshes_in_local_space("Fuselage_Airframe", grp_fuselage, Vector((0.0, 0.0, 0.0)), mat_airframe, fuselage, dec_fuse),
        _join_meshes_in_local_space("MainRotor_Assembly", grp_main_rotor, main_rotor_pivot, mat_airframe, main_rotor, dec_rotor),
        _join_meshes_in_local_space("TailRotor_Assembly", grp_tail_rotor, tail_rotor_pivot, mat_airframe, tail_rotor, dec_rotor),
        _join_meshes_in_local_space("Turret_USPU24", grp_turret_yaw, turret_pivot, mat_airframe, turret_yaw, dec_gun),
        _join_meshes_in_local_space("Gun_YakBReceiver", grp_gun_pitch, gun_pitch_pivot, mat_airframe, gun_pitch, dec_gun),
        _join_meshes_in_local_space("Gun_YakBBarrels", grp_barrel_recoil, barrel_pivot, mat_airframe, barrel_recoil, dec_gun),
        _create_blur_disc("MainRotorBlur_Disc", main_rotor_radius, 0.024, "Z", mat_blur, main_rotor_blur, 32 if lod == 0 else 20),
        _create_blur_disc("TailRotorBlur_Disc", tail_rotor_radius, 0.020, "X", mat_blur, tail_rotor_blur, 24 if lod == 0 else 16),
    ]

    # Remove all raw imported source objects & orphan materials/images so export is 100% clean!
    keep_objs = {fuselage, main_rotor, main_rotor_blur, tail_rotor, tail_rotor_blur, turret_yaw, gun_pitch, barrel_recoil}
    keep_objs.update(created_meshes)
    for child in list(fuselage.children) + list(barrel_recoil.children):
        keep_objs.add(child)

    for o in list(bpy.data.objects):
        if o not in keep_objs:
            bpy.data.objects.remove(o, do_unlink=True)

    for m in list(bpy.data.materials):
        if m not in (mat_airframe, mat_blur):
            bpy.data.materials.remove(m, do_unlink=True)

    for img in list(bpy.data.images):
        if not img.name.startswith("Mi24_Airframe_"):
            bpy.data.images.remove(img, do_unlink=True)

    bpy.context.view_layer.update()
    total_tris = sum(len(o.data.polygons) for o in created_meshes)

    OUT_DIR.mkdir(parents=True, exist_ok=True)
    fname = "mi24d.glb" if lod == 0 else f"mi24d_lod{lod}.glb"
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
        f"[MI24D] LOD{lod} exported {out_path.name}: {total_tris} tris, "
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
    print(f"[MI24D] Loading source CC-BY-4.0 GLB: {source_glb}")

    # Load and enhance the 4K PBR texture atlas once, then reuse across all 3 LODs
    clear_scene()
    bpy.ops.import_scene.gltf(filepath=str(source_glb))
    imgs = sorted(bpy.data.images, key=lambda im: im.name)
    if len(imgs) < 3:
        raise RuntimeError(f"Expected 3 PBR textures (BaseColor, ORM, Normal) in {source_glb}, found {len(imgs)}")

    alb_raw = img_to_numpy(imgs[0])
    orm_raw = img_to_numpy(imgs[1])
    nrm_raw = img_to_numpy(imgs[2])
    print(f"[MI24D] Grading 4K source PBR atlas ({alb_raw.shape[1]}x{alb_raw.shape[0]}) for Cold War Metal 3.2...")
    alb_graded, orm_graded, nrm_graded = grade_coldwar_pbr_textures(alb_raw, orm_raw, nrm_raw)

    lod_entries = []
    for lod in (0, 1, 2):
        lod_entries.append(build_lod(source_glb, alb_graded, orm_graded, nrm_graded, lod))

    manifest = {
        "unit_id": "mi24d",
        "display_name": "Mil Mi-24D Hind-D",
        "faction": "soviet",
        "category": "attack_helicopter",
        "source": {
            "title": "Hind Attack Helicopter",
            "author": "Ashley Aslett",
            "author_url": "https://sketchfab.com/AshleyAslett",
            "url": "https://sketchfab.com/3d-models/hind-attack-helicopter-bb65bdfde2c54007a52dfbe1d91d930d",
            "license": "CC-BY-4.0",
            "license_url": "https://creativecommons.org/licenses/by/4.0/",
            "modifications": "Normalized to 1:1 metric scale, rigged for Dead Ground rotors/turret/ordnance anchors, Cold War PBR texture grading, and 3-LOD decimation.",
        },
        "lods": lod_entries,
    }
    manifest_path = OUT_DIR / "manifest.json"
    manifest_path.write_text(json.dumps(manifest, indent=2) + "\n", encoding="utf-8")
    print(f"[MI24D] Wrote {manifest_path}")


if __name__ == "__main__":
    main()
