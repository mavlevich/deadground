"""Validation checks for the Blender PBR US Army M151A2 MUTT recon jeep assets."""

import json
import math
import struct
import unittest
from pathlib import Path

REPO_ROOT = Path(__file__).resolve().parents[2]
ASSET_DIR = REPO_ROOT / "src" / "Game.Godot" / "Assets" / "Vehicles" / "M151A2"
MANIFEST_PATH = ASSET_DIR / "manifest.json"
REQUIRED_NODES = {
    "Hull",
    "LeftTrack",
    "RightTrack",
    "TurretYaw",
    "GunPitch",
    "BarrelRecoil",
    "Muzzle",
    "CrewDriver",
    "CrewGunner",
}


def load_glb_json(path: Path) -> dict:
    raw = path.read_bytes()
    if len(raw) < 20:
        raise AssertionError(f"{path.name} is too small to be a valid GLB")
    magic, version, total_len = struct.unpack_from("<4sII", raw, 0)
    if magic != b"glTF" or version != 2 or total_len != len(raw):
        raise AssertionError(f"{path.name} has invalid GLB2 header")
    chunk_len, chunk_type = struct.unpack_from("<II", raw, 12)
    if chunk_type != 0x4E4F534A:
        raise AssertionError(f"{path.name} first chunk is not JSON")
    return json.loads(raw[20 : 20 + chunk_len].decode("utf-8"))


def triangle_count(gltf: dict) -> int:
    total = 0
    for mesh in gltf["meshes"]:
        for prim in mesh["primitives"]:
            if "indices" in prim:
                total += gltf["accessors"][prim["indices"]]["count"] // 3
            else:
                total += gltf["accessors"][prim["attributes"]["POSITION"]]["count"] // 3
    return total


def world_bounds(gltf: dict) -> tuple[list[float], list[float]]:
    nodes = gltf["nodes"]
    parent_of: dict[int, int] = {}
    for idx, node in enumerate(nodes):
        for child in node.get("children", []):
            parent_of[child] = idx

    def world_translation(idx: int) -> tuple[float, float, float]:
        tx, ty, tz = 0.0, 0.0, 0.0
        cur: int | None = idx
        while cur is not None:
            t = nodes[cur].get("translation", (0.0, 0.0, 0.0))
            tx += t[0]
            ty += t[1]
            tz += t[2]
            cur = parent_of.get(cur)
        return tx, ty, tz

    mins = [math.inf, math.inf, math.inf]
    maxs = [-math.inf, -math.inf, -math.inf]
    for idx, node in enumerate(nodes):
        if "mesh" not in node:
            continue
        tx, ty, tz = world_translation(idx)
        for prim in gltf["meshes"][node["mesh"]]["primitives"]:
            acc = gltf["accessors"][prim["attributes"]["POSITION"]]
            for axis, off in enumerate((tx, ty, tz)):
                mins[axis] = min(mins[axis], acc["min"][axis] + off)
                maxs[axis] = max(maxs[axis], acc["max"][axis] + off)
    return mins, maxs


class M151A2AssetTests(unittest.TestCase):
    def setUp(self):
        self.assertTrue(MANIFEST_PATH.exists(), "M151A2 manifest.json is missing")
        self.manifest = json.loads(MANIFEST_PATH.read_text(encoding="utf-8"))

    def test_manifest_and_lod_monotonicity(self):
        self.assertEqual(self.manifest["units"], "meters")
        self.assertEqual(self.manifest["up"], "+Y")
        self.assertEqual(self.manifest["forward"], "-Z")
        self.assertEqual(set(self.manifest["articulated_nodes"]), REQUIRED_NODES)

        lods = self.manifest["lods"]
        self.assertEqual([entry["lod"] for entry in lods], [0, 1, 2])
        counts = []
        for entry in lods:
            glb_path = ASSET_DIR / entry["file"]
            self.assertTrue(glb_path.exists(), f"{entry['file']} is missing")
            gltf = load_glb_json(glb_path)
            tris = triangle_count(gltf)
            self.assertEqual(tris, entry["triangles"], f"{entry['file']} manifest triangle mismatch")
            counts.append(tris)
        self.assertGreater(counts[0], counts[1], "LOD0 must have more triangles than LOD1")
        self.assertGreater(counts[1], counts[2], "LOD1 must have more triangles than LOD2")
        self.assertLessEqual(counts[2], 7000, f"LOD2 triangle count {counts[2]} is too heavy for distant zoom")

    def test_rig_hierarchy_and_motion_meshes(self):
        for entry in self.manifest["lods"]:
            gltf = load_glb_json(ASSET_DIR / entry["file"])
            names = {n["name"] for n in gltf["nodes"] if "name" in n}
            for req in REQUIRED_NODES:
                self.assertIn(req, names, f"{entry['file']} missing required node {req}")

            motion_nodes = [n for n in gltf["nodes"] if "_Motion_" in n.get("name", "")]
            self.assertGreaterEqual(len(motion_nodes), 4, f"{entry['file']} missing spinning wheel motion meshes")
            for mnode in motion_nodes:
                mesh = gltf["meshes"][mnode["mesh"]]
                for prim in mesh["primitives"]:
                    attrs = prim["attributes"]
                    self.assertIn("TEXCOORD_0", attrs, f"{mnode['name']} missing wheel axle UV0")
                    self.assertIn("TEXCOORD_1", attrs, f"{mnode['name']} missing wheel radius UV1")
                    self.assertIn("COLOR_0", attrs, f"{mnode['name']} missing baked AO/dirt vertex colors")

    def test_packed_pbr_textures_and_markings(self):
        gltf = load_glb_json(ASSET_DIR / "m151a2.glb")
        mats = {m["name"]: m for m in gltf.get("materials", []) if "name" in m}
        self.assertIn("M151_ArmorPBR", mats)
        armor = mats["M151_ArmorPBR"]
        self.assertIn("baseColorTexture", armor.get("pbrMetallicRoughness", {}))
        self.assertIn("metallicRoughnessTexture", armor.get("pbrMetallicRoughness", {}))
        self.assertIn("normalTexture", armor)
        self.assertIn("M151_Markings", mats)
        self.assertIn("baseColorTexture", mats["M151_Markings"].get("pbrMetallicRoughness", {}))

    def test_dimensions_and_ground_contact(self):
        gltf = load_glb_json(ASSET_DIR / "m151a2.glb")
        mins, maxs = world_bounds(gltf)
        width = maxs[0] - mins[0]
        height = maxs[1] - mins[1]
        length = maxs[2] - mins[2]

        self.assertAlmostEqual(mins[1], 0.0, delta=0.025, msg=f"Tires must rest on Y=0, got {mins[1]:.4f}")
        self.assertTrue(1.55 <= width <= 2.05, f"Unexpected width {width:.3f} m")
        self.assertTrue(3.25 <= length <= 3.70, f"Unexpected length {length:.3f} m")
        self.assertTrue(2.40 <= height <= 2.85, f"Unexpected total height with antenna {height:.3f} m")


if __name__ == "__main__":
    unittest.main()
