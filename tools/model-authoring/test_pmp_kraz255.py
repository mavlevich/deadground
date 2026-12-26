"""Structure, budget, rig, dimension, and determinism checks for the procedural KrAZ-255B PMP model."""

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

import build_pmp_kraz255 as pmp  # noqa: E402

ASSET_DIR = _THIS_DIR.parents[1] / "src/Game.Godot/Assets/Vehicles/PmpKraz255"
FILES = ("pmp_kraz255.glb", "pmp_kraz255_lod1.glb", "pmp_kraz255_lod2.glb")
RIG_NODES = ("Hull", "LeftTrack", "RightTrack", "LaunchCradle", "PontoonCargo")


def node_table(path):
    data, binary = pmp.read_glb(path)
    world, parent = pmp.node_world_positions(data)
    by_name = {}
    for i, node in enumerate(data["nodes"]):
        by_name.setdefault(node["name"], []).append(i)
    return data, binary, world, parent, by_name


def count_triangles(data):
    total = 0
    for mesh in data.get("meshes", []):
        for prim in mesh.get("primitives", []):
            total += data["accessors"][prim["indices"]]["count"] // 3
    return total


def meshes_under(data, parent, root_index):
    found = []
    for i, node in enumerate(data["nodes"]):
        if "mesh" not in node:
            continue
        cursor = parent.get(i)
        while cursor is not None:
            if cursor == root_index:
                found.append(i)
                break
            cursor = parent.get(cursor)
    return found


class PmpKraz255AssetTests(unittest.TestCase):
    def test_triangle_budgets_and_lod_monotonicity(self):
        counts = []
        for lod, filename in enumerate(FILES):
            data, _ = pmp.read_glb(ASSET_DIR / filename)
            tris = count_triangles(data)
            self.assertGreater(tris, 100)
            self.assertLessEqual(tris, pmp.LOD_BUDGETS[lod], f"{filename} exceeded budget")
            counts.append(tris)
        self.assertGreater(counts[0], counts[1])
        self.assertGreater(counts[1], counts[2])

    def test_rig_nodes_and_wheel_motion_meshes_present_in_all_lods(self):
        ref_positions = None
        for filename in FILES:
            data, _, world, parent, by_name = node_table(ASSET_DIR / filename)
            positions = {}
            for name in RIG_NODES:
                self.assertIn(name, by_name, f"{filename} missing node {name}")
                self.assertEqual(len(by_name[name]), 1, f"{filename} duplicate node {name}")
                positions[name] = tuple(round(float(v), 4) for v in world[by_name[name][0]])
            if ref_positions is None:
                ref_positions = positions
            else:
                self.assertEqual(ref_positions, positions, f"{filename} rig positions drifted from LOD0")

            for side in ("LeftTrack", "RightTrack"):
                side_meshes = meshes_under(data, parent, by_name[side][0])
                self.assertGreater(len(side_meshes), 0, f"{filename} {side} has no meshes")
                motion_meshes = [data["nodes"][idx]["name"] for idx in side_meshes if "_Motion_" in data["nodes"][idx]["name"]]
                self.assertGreater(len(motion_meshes), 0, f"{filename} {side} missing *_Motion_* meshes")

            cargo_meshes = meshes_under(data, parent, by_name["PontoonCargo"][0])
            self.assertGreater(len(cargo_meshes), 0, f"{filename} PontoonCargo has no meshes")

    def test_dimensions_and_ground_contact(self):
        for filename in FILES:
            bounds = pmp.measure_glb(ASSET_DIR / filename)
            lo, hi = bounds["min"], bounds["max"]
            self.assertAlmostEqual(lo[1], 0.0, places=2, msg=f"{filename} tires must rest on Y=0")
            length = hi[2] - lo[2]
            width = hi[0] - lo[0]
            height = hi[1]
            self.assertTrue(9.0 <= length <= 9.6, f"{filename} length {length:.3f}m out of range")
            self.assertTrue(2.70 <= width <= 3.10, f"{filename} width {width:.3f}m out of range")
            self.assertTrue(3.25 <= height <= 3.60, f"{filename} height {height:.3f}m out of range")

    def test_committed_files_match_deterministic_generator(self):
        with tempfile.TemporaryDirectory() as tmp:
            pmp.generate_all(Path(tmp))
            for filename in FILES + ("manifest.json",):
                expected = hashlib.sha256((Path(tmp) / filename).read_bytes()).hexdigest()
                actual = hashlib.sha256((ASSET_DIR / filename).read_bytes()).hexdigest()
                self.assertEqual(expected, actual, f"{filename} does not match generator output")


if __name__ == "__main__":
    unittest.main()
