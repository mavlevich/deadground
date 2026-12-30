"""Tests for the procedural US Army M113A1 APC 3-LOD model.

Run from the repository root:
    python3 -B -m unittest tools/model-authoring/test_m113a1.py
"""

import hashlib
import json
from pathlib import Path
import sys
import tempfile
import unittest

import numpy as np

_THIS_DIR = Path(__file__).resolve().parent
if str(_THIS_DIR) not in sys.path:
    sys.path.insert(0, str(_THIS_DIR))

import build_m113a1 as m113  # noqa: E402

ASSET_DIR = m113.DEFAULT_OUTPUT_DIR
LOD_FILES = ("m113a1.glb", "m113a1_lod1.glb", "m113a1_lod2.glb")


def _node_map(data):
    return {node["name"]: (idx, node) for idx, node in enumerate(data["nodes"])}


def _parent_map(data):
    parents = {}
    for idx, node in enumerate(data["nodes"]):
        for child in node.get("children", []):
            parents[child] = idx
    return parents


class M113A1AssetTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.manifest = json.loads((ASSET_DIR / "manifest.json").read_text())
        cls.lods = [m113.read_glb(ASSET_DIR / name) for name in LOD_FILES]

    def test_triangle_budgets_and_lod_monotonicity(self):
        counts = []
        for lod_idx, entry in enumerate(self.manifest["lods"]):
            self.assertEqual(entry["file"], LOD_FILES[lod_idx])
            tris = entry["triangles"]
            self.assertLessEqual(
                tris,
                m113.LOD_BUDGETS[lod_idx],
                f"{entry['file']} exceeded budget ({tris} > {m113.LOD_BUDGETS[lod_idx]})",
            )
            counts.append(tris)
        self.assertGreater(counts[0], counts[1])
        self.assertGreater(counts[1], counts[2])

    def test_rig_hierarchy_and_motion_meshes_across_lods(self):
        required_nodes = [
            "Hull",
            "LeftTrack",
            "RightTrack",
            "TurretYaw",
            "GunPitch",
            "BarrelRecoil",
            "Muzzle",
            "RearRamp",
        ]
        base_world, _ = m113.node_world_positions(self.lods[0][0])
        base_by_name = _node_map(self.lods[0][0])

        for lod_idx, (data, _binary) in enumerate(self.lods):
            by_name = _node_map(data)
            parents = _parent_map(data)
            world, _ = m113.node_world_positions(data)

            for name in required_nodes:
                self.assertIn(name, by_name, f"LOD{lod_idx} missing rig node {name}")
                idx, node = by_name[name]
                self.assertNotIn("rotation", node, f"LOD{lod_idx} node {name} must not have rest rotation")
                self.assertNotIn("scale", node, f"LOD{lod_idx} node {name} must have unit scale")
                np.testing.assert_allclose(
                    world[idx],
                    base_world[base_by_name[name][0]],
                    atol=1e-4,
                    err_msg=f"LOD{lod_idx} rig anchor {name} drifted from LOD0",
                )

            self.assertEqual(parents[by_name["GunPitch"][0]], by_name["TurretYaw"][0])
            self.assertEqual(parents[by_name["BarrelRecoil"][0]], by_name["GunPitch"][0])
            self.assertEqual(parents[by_name["Muzzle"][0]], by_name["BarrelRecoil"][0])
            self.assertEqual(parents[by_name["RearRamp"][0]], by_name["Hull"][0])

            motion_nodes = [n["name"] for n in data["nodes"] if "_Motion_" in n["name"]]
            self.assertGreaterEqual(len(motion_nodes), 2, f"LOD{lod_idx} lost track/wheel motion meshes")

    def test_dimensions_and_ground_contact(self):
        measured = self.manifest["measured"]
        self.assertAlmostEqual(measured["lowest_point_meters"], 0.0, places=3)
        self.assertGreaterEqual(measured["overall_length_meters"], 4.75)
        self.assertLessEqual(measured["overall_length_meters"], 5.20)
        self.assertGreaterEqual(measured["overall_width_meters"], 2.60)
        self.assertLessEqual(measured["overall_width_meters"], 2.82)
        self.assertGreaterEqual(measured["overall_height_meters"], 2.40)
        self.assertLessEqual(measured["overall_height_meters"], 3.25)

    def test_generator_is_deterministic(self):
        with tempfile.TemporaryDirectory() as tmp1, tempfile.TemporaryDirectory() as tmp2:
            m113.generate_all(tmp1)
            m113.generate_all(tmp2)
            for name in LOD_FILES + ("manifest.json",):
                h1 = hashlib.sha256((Path(tmp1) / name).read_bytes()).hexdigest()
                h2 = hashlib.sha256((Path(tmp2) / name).read_bytes()).hexdigest()
                self.assertEqual(h1, h2, f"{name} is not byte-for-byte deterministic")


if __name__ == "__main__":
    unittest.main()
