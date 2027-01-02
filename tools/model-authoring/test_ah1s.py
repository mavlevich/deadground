"""Pure-Python validator for the Bell AH-1S Cobra 3-LOD PBR GLB assets."""

from __future__ import annotations

import json
import struct
import unittest
from pathlib import Path

REPO_ROOT = Path(__file__).resolve().parents[2]
ASSET_DIR = REPO_ROOT / "src" / "Game.Godot" / "Assets" / "Vehicles" / "AH1S"


def _parse_glb_json(path: Path) -> dict:
    raw = path.read_bytes()
    magic, version, total_len = struct.unpack_from("<III", raw, 0)
    if magic != 0x46546C67:
        raise AssertionError(f"{path.name} is not a valid binary glTF file")
    if version != 2 or total_len != len(raw):
        raise AssertionError(f"{path.name} header mismatch: version={version}, len={total_len}/{len(raw)}")
    chunk_len, chunk_type = struct.unpack_from("<II", raw, 12)
    if chunk_type != 0x4E4F534A:
        raise AssertionError(f"{path.name} missing JSON chunk")
    return json.loads(raw[20 : 20 + chunk_len].decode("utf-8"))


class Ah1SAssetTests(unittest.TestCase):
    def test_manifest_and_lod_monotonicity(self) -> None:
        manifest_path = ASSET_DIR / "manifest.json"
        self.assertTrue(manifest_path.is_file(), "AH1S/manifest.json missing")
        manifest = json.loads(manifest_path.read_text(encoding="utf-8"))
        self.assertEqual(manifest.get("source", {}).get("license"), "CC-BY-4.0")
        lods = manifest["lods"]
        self.assertEqual([e["lod"] for e in lods], [0, 1, 2])
        self.assertGreater(lods[0]["triangles"], lods[1]["triangles"])
        self.assertGreater(lods[1]["triangles"], lods[2]["triangles"])
        self.assertGreater(lods[0]["triangles"], 15000, "LOD0 should preserve full artist detail")
        self.assertLessEqual(lods[2]["triangles"], 10000, "LOD2 should stay within distant RTS budget")
        for entry in lods:
            self.assertTrue((ASSET_DIR / entry["file"]).is_file(), f"Missing {entry['file']}")

    def test_rig_hierarchy_rotors_and_weapons(self) -> None:
        required_nodes = {
            "Fuselage",
            "MainRotor",
            "MainRotorBlur",
            "TailRotor",
            "TailRotorBlur",
            "TurretYaw",
            "GunPitch",
            "BarrelRecoil",
            "Muzzle",
            "RocketPodLeft",
            "RocketPodRight",
            "AtgmLeft",
            "AtgmRight",
            "FlareDispenser",
        }
        for fname in ("ah1s.glb", "ah1s_lod1.glb", "ah1s_lod2.glb"):
            gltf = _parse_glb_json(ASSET_DIR / fname)
            names = {n.get("name", "") for n in gltf.get("nodes", [])}
            missing = required_nodes - names
            self.assertFalse(missing, f"{fname} missing required articulated nodes: {sorted(missing)}")

    def test_packed_pbr_textures_and_materials(self) -> None:
        gltf = _parse_glb_json(ASSET_DIR / "ah1s.glb")
        images = gltf.get("images", [])
        self.assertGreaterEqual(len(images), 6, "Expected packed Body + Details BaseColor/ORM/Normal PBR textures")
        mat_names = {m.get("name", "") for m in gltf.get("materials", [])}
        self.assertTrue(
            any("AirframePBR" in n for n in mat_names),
            f"Expected graded AirframePBR material in {sorted(mat_names)}",
        )
        self.assertIn("AH1S_RotorBlur", mat_names)

    def test_dimensions_and_ground_contact(self) -> None:
        manifest = json.loads((ASSET_DIR / "manifest.json").read_text(encoding="utf-8"))
        b0 = manifest["lods"][0]["bounds_m"]
        self.assertLessEqual(abs(b0["min_z"]), 0.05, f"Expected skids to rest flush at Z~0, got {b0['min_z']}")
        self.assertGreaterEqual(b0["width_x"], 13.0, f"Expected ~13.41 m main rotor disc width, got {b0['width_x']}")
        self.assertGreaterEqual(b0["length_y"], 14.0, f"Expected ~15-16 m overall rotor-to-tail length, got {b0['length_y']}")
        self.assertGreaterEqual(b0["height_z"], 3.6, f"Expected realistic AH-1S height >= 3.6 m, got {b0['height_z']}")


if __name__ == "__main__":
    unittest.main()
