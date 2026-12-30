"""Unit tests for the procedural US Army M577 Command Post Carrier 3-LOD model."""

import hashlib
import json
from pathlib import Path
import sys
import tempfile
import unittest

_THIS_DIR = Path(__file__).resolve().parent
if str(_THIS_DIR) not in sys.path:
    sys.path.insert(0, str(_THIS_DIR))

import build_m577 as m577  # noqa: E402


class M577AssetTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls._tmp = tempfile.TemporaryDirectory()
        cls.out_dir = Path(cls._tmp.name)
        cls.manifest = m577.generate_all(cls.out_dir)

    @classmethod
    def tearDownClass(cls):
        cls._tmp.cleanup()

    def test_triangle_budgets_and_lod_monotonicity(self):
        lods = self.manifest["lods"]
        self.assertEqual(len(lods), 3)
        tris = [entry["triangles"] for entry in lods]
        for entry, budget in zip(lods, m577.LOD_BUDGETS):
            self.assertGreater(entry["triangles"], 0)
            self.assertLessEqual(entry["triangles"], budget, f"{entry['file']} exceeded budget {budget}")
        self.assertGreater(tris[0], tris[1])
        self.assertGreater(tris[1], tris[2])

    def test_rig_hierarchy_and_motion_meshes_across_lods(self):
        required_nodes = {"Hull", "LeftTrack", "RightTrack", "RearRamp"}
        for entry in self.manifest["lods"]:
            data, _ = m577.read_glb(self.out_dir / entry["file"])
            names = {node["name"] for node in data["nodes"]}
            missing = required_nodes - names
            self.assertFalse(missing, f"{entry['file']} missing required nodes: {missing}")

            motion_nodes = [node["name"] for node in data["nodes"] if "_Motion_" in node["name"]]
            self.assertGreater(len(motion_nodes), 0, f"{entry['file']} has no *_Motion_* running gear meshes")

            parent_map = {}
            for idx, node in enumerate(data["nodes"]):
                for child in node.get("children", []):
                    parent_map[child] = node["name"]
            by_name = {node["name"]: idx for idx, node in enumerate(data["nodes"])}
            self.assertEqual(parent_map.get(by_name["RearRamp"]), "Hull")

    def test_dimensions_and_ground_contact(self):
        measured = self.manifest["measured"]
        self.assertAlmostEqual(measured["lowest_point_meters"], 0.0, delta=0.01)
        self.assertGreaterEqual(measured["overall_length_meters"], 4.80)
        self.assertLessEqual(measured["overall_length_meters"], 5.25)
        self.assertGreaterEqual(measured["overall_width_meters"], 2.60)
        self.assertLessEqual(measured["overall_width_meters"], 2.85)
        # Raised M577 command cabin plus roof whip antennas must stand taller than M113A1
        self.assertGreaterEqual(measured["overall_height_meters"], 3.40)
        self.assertLessEqual(measured["overall_height_meters"], 4.20)
        self.assertGreater(self.manifest["track_wrap_meters"], 700.0)

    def test_generator_is_deterministic(self):
        with tempfile.TemporaryDirectory() as second_tmp:
            second_dir = Path(second_tmp)
            m577.generate_all(second_dir)
            for filename in ("m577.glb", "m577_lod1.glb", "m577_lod2.glb", "manifest.json"):
                h1 = hashlib.sha256((self.out_dir / filename).read_bytes()).hexdigest()
                h2 = hashlib.sha256((second_dir / filename).read_bytes()).hexdigest()
                self.assertEqual(h1, h2, f"{filename} is not deterministic across runs")


if __name__ == "__main__":
    unittest.main()
