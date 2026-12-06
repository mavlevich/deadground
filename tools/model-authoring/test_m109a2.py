"""Tests for the procedural M109A2 155 mm self-propelled howitzer model.

Run from the repository root:
    python3 -B -m unittest tools/model-authoring/test_m109a2.py
"""

import json
import math
from pathlib import Path
import sys
import tempfile
import unittest

import numpy as np

_THIS_DIR = Path(__file__).resolve().parent
if str(_THIS_DIR) not in sys.path:
    sys.path.insert(0, str(_THIS_DIR))

import build_m109a2 as bm  # noqa: E402

ASSET_DIR = bm.DEFAULT_OUTPUT_DIR
LOD_FILES = ("m109a2.glb", "m109a2_lod1.glb", "m109a2_lod2.glb")


def _rot_y(deg):
    a = math.radians(deg)
    c, s = math.cos(a), math.sin(a)
    return np.array([[c, 0, s, 0], [0, 1, 0, 0], [-s, 0, c, 0], [0, 0, 0, 1]], dtype=float)


def _rot_x(deg):
    a = math.radians(deg)
    c, s = math.cos(a), math.sin(a)
    return np.array([[1, 0, 0, 0], [0, c, -s, 0], [0, s, c, 0], [0, 0, 0, 1]], dtype=float)


def _translate(t):
    m = np.eye(4)
    m[:3, 3] = t
    return m


def _node_map(data):
    return {node["name"]: (idx, node) for idx, node in enumerate(data["nodes"])}


def _parent_map(data):
    parents = {}
    for idx, node in enumerate(data["nodes"]):
        for child in node.get("children", []):
            parents[child] = idx
    return parents


def _mesh_points_under(data, binary, root_name):
    nodes = data["nodes"]
    by_name = _node_map(data)
    root_idx = by_name[root_name][0]
    pts_all = []

    def visit(idx, mat):
        node = nodes[idx]
        world = mat @ _translate(node.get("translation", [0.0, 0.0, 0.0]))
        if "mesh" in node:
            for prim in data["meshes"][node["mesh"]]["primitives"]:
                pts = bm.accessor_array(data, binary, prim["attributes"]["POSITION"]).astype(float)
                pts = (world[:3, :3] @ pts.T).T + world[:3, 3]
                pts_all.append(pts)
        for child in node.get("children", []):
            visit(child, world)

    visit(root_idx, np.eye(4))
    return np.concatenate(pts_all, axis=0)


class M109A2AssetTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.manifest = json.loads((ASSET_DIR / "manifest.json").read_text())
        cls.lods = [bm.read_glb(ASSET_DIR / name) for name in LOD_FILES]

    def test_triangle_budgets_and_lods(self):
        for lod_idx, entry in enumerate(self.manifest["lods"]):
            self.assertEqual(entry["file"], LOD_FILES[lod_idx])
            self.assertLessEqual(
                entry["triangles"],
                bm.LOD_BUDGETS[lod_idx],
                f"{entry['file']} exceeded budget ({entry['triangles']} > {bm.LOD_BUDGETS[lod_idx]})",
            )
        self.assertGreater(self.manifest["lods"][0]["triangles"], self.manifest["lods"][1]["triangles"])
        self.assertGreater(self.manifest["lods"][1]["triangles"], self.manifest["lods"][2]["triangles"])

    def test_rig_hierarchy_and_anchors_match_across_lods(self):
        required_nodes = [
            "Hull",
            "LeftTrack",
            "RightTrack",
            "TurretYaw",
            "GunPitch",
            "BarrelRecoil",
            "Muzzle",
        ]
        base_world, _ = bm.node_world_positions(self.lods[0][0])
        base_by_name = _node_map(self.lods[0][0])

        for lod_idx, (data, _binary) in enumerate(self.lods):
            by_name = _node_map(data)
            parents = _parent_map(data)
            world, _ = bm.node_world_positions(data)
            for name in required_nodes:
                self.assertIn(name, by_name, f"LOD{lod_idx} missing rig node {name}")
                idx, node = by_name[name]
                self.assertNotIn("rotation", node, f"LOD{lod_idx} {name} must have no rest rotation")
                self.assertNotIn("scale", node, f"LOD{lod_idx} {name} must have unit scale")
                np.testing.assert_allclose(
                    world[idx],
                    base_world[base_by_name[name][0]],
                    atol=1e-4,
                    err_msg=f"LOD{lod_idx} {name} world anchor diverged from LOD0",
                )

            self.assertEqual(data["nodes"][parents[by_name["GunPitch"][0]]]["name"], "TurretYaw")
            self.assertEqual(data["nodes"][parents[by_name["BarrelRecoil"][0]]]["name"], "GunPitch")
            self.assertEqual(data["nodes"][parents[by_name["Muzzle"][0]]]["name"], "BarrelRecoil")

    def test_running_gear_motion_meshes_exist(self):
        for lod_idx, (data, _binary) in enumerate(self.lods):
            by_name = _node_map(data)
            for side in ("LeftTrack", "RightTrack"):
                side_children = [data["nodes"][c]["name"] for c in by_name[side][1].get("children", [])]
                motion = [n for n in side_children if "_Motion_" in n]
                self.assertGreater(len(motion), 0, f"LOD{lod_idx} {side} missing *_Motion_* running gear meshes")

    def test_ground_contact_and_proportions(self):
        measured = self.manifest["measured"]
        self.assertAlmostEqual(measured["lowest_point_meters"], 0.0, delta=0.01)
        self.assertAlmostEqual(measured["overall_length_meters"], bm.REFERENCE_OVERALL_LENGTH, delta=0.45)
        self.assertAlmostEqual(measured["overall_width_meters"], bm.REFERENCE_WIDTH, delta=0.18)
        self.assertGreater(measured["combat_rest_height_meters"], 3.0)

    def test_muzzle_forward_of_hull_and_elevates_skyward(self):
        data, binary = self.lods[0]
        world, _ = bm.node_world_positions(data)
        by_name = _node_map(data)
        muzzle_pos = world[by_name["Muzzle"][0]]
        self.assertLess(muzzle_pos[2], bm.HULL_FRONT_Z - 2.0, "155 mm M185 barrel must protrude far ahead of front glacis")

        gun_pts = _mesh_points_under(data, binary, "BarrelRecoil")
        trunnion_world = np.asarray(bm.TURRET_POS) + np.asarray(bm.TRUNNION_LOCAL)

        for pitch_deg in (bm.ELEVATION_MIN_DEG, 0.0, 42.0, bm.ELEVATION_MAX_DEG):
            rot = _rot_x(pitch_deg)[:3, :3]
            posed = (rot @ gun_pts.T).T + trunnion_world
            self.assertGreater(
                float(posed[:, 1].min()),
                1.95,
                f"155 mm barrel dropped too low at pitch={pitch_deg} deg",
            )
            if pitch_deg > 10.0:
                muzzle_local = np.array([0.0, 0.0, bm.MUZZLE_LOCAL_Z])
                muzzle_posed = rot @ muzzle_local + trunnion_world
                self.assertGreater(
                    float(muzzle_posed[1]),
                    float(trunnion_world[1]) + 0.8,
                    f"Positive +X pitch={pitch_deg} deg must elevate 155 mm muzzle skyward",
                )

    def test_deterministic_regeneration(self):
        with tempfile.TemporaryDirectory() as tmp:
            bm.generate_all(Path(tmp))
            for name in (*LOD_FILES, "manifest.json"):
                self.assertEqual(
                    (ASSET_DIR / name).read_bytes(),
                    (Path(tmp) / name).read_bytes(),
                    f"{name} drifted from generator output",
                )


if __name__ == "__main__":
    unittest.main()
