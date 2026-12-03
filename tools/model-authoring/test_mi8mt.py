"""Validation checks for the procedural Mil Mi-8MT (Hip-H) model assets and manifest."""

import json
import math
import struct
import unittest
from pathlib import Path


REPO_ROOT = Path(__file__).resolve().parents[2]
ASSET_DIR = REPO_ROOT / "src" / "Game.Godot" / "Assets" / "Vehicles" / "MI8MT"
MANIFEST_PATH = ASSET_DIR / "manifest.json"
REQUIRED_CHILDREN = {
    "Fuselage",
    "MainRotor",
    "MainRotorBlur",
    "TailRotor",
    "TailRotorBlur",
    "RearDoorLeft",
    "RearDoorRight",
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


def node_by_name(gltf: dict) -> dict[str, dict]:
    return {node["name"]: node for node in gltf["nodes"] if "name" in node}


def mesh_bounds(gltf: dict, mesh_index: int) -> tuple[list[float], list[float]]:
    mins = [math.inf, math.inf, math.inf]
    maxs = [-math.inf, -math.inf, -math.inf]
    for prim in gltf["meshes"][mesh_index]["primitives"]:
        acc = gltf["accessors"][prim["attributes"]["POSITION"]]
        for axis in range(3):
            mins[axis] = min(mins[axis], acc["min"][axis])
            maxs[axis] = max(maxs[axis], acc["max"][axis])
    return mins, maxs


def mesh_triangle_count(gltf: dict) -> int:
    total = 0
    for mesh in gltf["meshes"]:
        for prim in mesh["primitives"]:
            if "indices" in prim:
                total += gltf["accessors"][prim["indices"]]["count"] // 3
            else:
                total += gltf["accessors"][prim["attributes"]["POSITION"]]["count"] // 3
    return total


class Mi8MtAssetTests(unittest.TestCase):
    def setUp(self):
        self.assertTrue(MANIFEST_PATH.exists(), "MI8MT manifest.json is missing")
        self.manifest = json.loads(MANIFEST_PATH.read_text(encoding="utf-8"))

    def test_manifest_conventions_and_official_anchors(self):
        self.assertEqual(self.manifest["units"], "meters")
        self.assertEqual(self.manifest["up"], "+Y")
        self.assertEqual(self.manifest["forward"], "-Z")
        self.assertEqual(set(self.manifest["articulated_nodes"]), REQUIRED_CHILDREN)

        anchors = self.manifest["reference_anchors"]
        self.assertAlmostEqual(anchors["fuselage_length_meters"], 18.42, places=2)
        self.assertAlmostEqual(anchors["cabin_width_meters"], 2.50, places=2)
        self.assertAlmostEqual(anchors["height_to_main_rotor_hub_meters"], 4.75, places=2)
        self.assertAlmostEqual(anchors["main_rotor_diameter_meters"], 21.29, places=2)
        self.assertEqual(anchors["main_rotor_blades"], 5)
        self.assertAlmostEqual(anchors["tail_rotor_diameter_meters"], 3.91, places=2)
        self.assertEqual(anchors["tail_rotor_blades"], 3)
        self.assertEqual(anchors["tail_rotor_side"], "port (-X)")
        self.assertAlmostEqual(anchors["wheelbase_meters"], 4.27, places=2)
        self.assertAlmostEqual(anchors["main_gear_track_meters"], 4.50, places=2)

    def test_three_lods_exist_with_monotonic_budgets(self):
        lods = self.manifest["lods"]
        self.assertEqual(len(lods), 3)
        self.assertEqual([item["file"] for item in lods], ["mi8mt.glb", "mi8mt_lod1.glb", "mi8mt_lod2.glb"])

        tris = []
        for item in lods:
            glb_path = ASSET_DIR / item["file"]
            self.assertTrue(glb_path.exists(), f"Missing {item['file']}")
            gltf = load_glb_json(glb_path)
            measured_tris = mesh_triangle_count(gltf)
            self.assertEqual(measured_tris, item["triangles"])
            tris.append(measured_tris)

        self.assertGreater(tris[0], tris[1])
        self.assertGreater(tris[1], tris[2])
        self.assertLessEqual(tris[0], 12000)
        self.assertLessEqual(tris[1], 8000)
        self.assertLessEqual(tris[2], 5000)

    def test_hierarchy_pivots_port_tail_rotor_and_forward_tilt(self):
        for fname in ("mi8mt.glb", "mi8mt_lod1.glb", "mi8mt_lod2.glb"):
            gltf = load_glb_json(ASSET_DIR / fname)
            nodes = node_by_name(gltf)
            self.assertIn("MI8MT", nodes)
            root = nodes["MI8MT"]
            child_names = {gltf["nodes"][idx]["name"] for idx in root["children"]}
            self.assertEqual(child_names, REQUIRED_CHILDREN)

            main_t = nodes["MainRotor"]["translation"]
            tail_t = nodes["TailRotor"]["translation"]
            dl_t = nodes["RearDoorLeft"]["translation"]
            dr_t = nodes["RearDoorRight"]["translation"]

            # Main rotor sits forward of CG (-Z in glTF), 4.75 m high
            self.assertAlmostEqual(main_t[0], 0.0, places=3)
            self.assertAlmostEqual(main_t[1], 4.75, places=2)
            self.assertAlmostEqual(main_t[2], -1.00, places=2)

            # Mi-8MT signature: Tail rotor sits aft (+Z in glTF) on the PORT (-X) side!
            self.assertLess(tail_t[0], -0.35)
            self.assertAlmostEqual(tail_t[1], 4.18, places=2)
            self.assertAlmostEqual(tail_t[2], 11.72, places=2)

            # Blur discs match exact hub pivots and tilts
            for a, b in (("MainRotor", "MainRotorBlur"), ("TailRotor", "TailRotorBlur")):
                for k in range(3):
                    self.assertAlmostEqual(nodes[a]["translation"][k], nodes[b]["translation"][k], places=4)
                rot_a = nodes[a].get("rotation", [0.0, 0.0, 0.0, 1.0])
                rot_b = nodes[b].get("rotation", [0.0, 0.0, 0.0, 1.0])
                for k in range(4):
                    self.assertAlmostEqual(rot_a[k], rot_b[k], places=4)

            # Main mast tilts 4.5 deg forward around X
            expected_rx = -math.sin(math.radians(4.5) * 0.5)
            self.assertAlmostEqual(nodes["MainRotor"]["rotation"][0], expected_rx, places=3)

            # Symmetric split clamshell door hinges at rear cargo portal
            self.assertAlmostEqual(dl_t[0], -1.02, places=2)
            self.assertAlmostEqual(dr_t[0], 1.02, places=2)
            self.assertAlmostEqual(dl_t[2], 2.22, places=2)
            self.assertAlmostEqual(dr_t[2], 2.22, places=2)

    def test_scale_grounding_rotor_spans_and_packed_textures(self):
        gltf = load_glb_json(ASSET_DIR / "mi8mt.glb")
        nodes = node_by_name(gltf)

        # Fuselage grounded flush at Y=0, nose toward -Z, tail fin toward +Z
        f_min, f_max = mesh_bounds(gltf, nodes["Fuselage"]["mesh"])
        self.assertGreaterEqual(f_min[1], -0.02)
        self.assertLessEqual(f_min[1], 0.03)
        # Span across wide-track 4.50 m main gear balloon tires (~4.84 m); length including PKT/pitots ~18.4..19.1 m
        self.assertGreaterEqual(f_max[0] - f_min[0], 4.70)
        self.assertLessEqual(f_max[0] - f_min[0], 5.10)
        self.assertGreaterEqual(f_max[2] - f_min[2], 18.40)
        self.assertLessEqual(f_max[2] - f_min[2], 19.20)
        self.assertLess(f_min[2], -6.00)
        self.assertGreater(f_max[2], 12.20)

        # LOD2 omits protruding nose pitots/PKT so Z length matches official 18.42 m airframe closely
        gltf_lod2 = load_glb_json(ASSET_DIR / "mi8mt_lod2.glb")
        nodes_lod2 = node_by_name(gltf_lod2)
        f2_min, f2_max = mesh_bounds(gltf_lod2, nodes_lod2["Fuselage"]["mesh"])
        self.assertAlmostEqual(f2_max[2] - f2_min[2], 18.42, delta=0.15)

        # Main rotor blur disc diameter matches official 21.29 m
        mb_min, mb_max = mesh_bounds(gltf, nodes["MainRotorBlur"]["mesh"])
        self.assertAlmostEqual(mb_max[0] - mb_min[0], 21.29, delta=0.15)
        self.assertAlmostEqual(mb_max[2] - mb_min[2], 21.29, delta=0.15)

        # Tail rotor blur disc diameter matches official 3.91 m (in Y-Z plane!)
        tb_min, tb_max = mesh_bounds(gltf, nodes["TailRotorBlur"]["mesh"])
        self.assertAlmostEqual(tb_max[1] - tb_min[1], 3.91, delta=0.10)
        self.assertAlmostEqual(tb_max[2] - tb_min[2], 3.91, delta=0.10)

        # Packed embedded images (camo albedo, roughness, VVS markings, main blur, tail blur) + vertex colors
        self.assertGreaterEqual(len(gltf.get("images", [])), 5)
        for img in gltf["images"]:
            self.assertIn("bufferView", img, "GLB textures must be embedded, not external URIs")
        has_vcol = any(
            "COLOR_0" in prim["attributes"]
            for prim in gltf["meshes"][nodes["Fuselage"]["mesh"]]["primitives"]
        )
        self.assertTrue(has_vcol, "Fuselage must include baked COLOR_0 vertex shading")


if __name__ == "__main__":
    unittest.main()
