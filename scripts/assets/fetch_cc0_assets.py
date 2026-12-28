#!/usr/bin/env python3
"""
Fetches CC0 PBR texture sets and HDRI skies from Poly Haven's public API
(https://api.polyhaven.com, CC0 1.0 Universal), converts roughness/metallic maps
into Unity URP Lit channel-packed maps, and provides high-detail procedural
NumPy/Pillow fallbacks if any download is unavailable.
"""

from __future__ import annotations

import json
import math
import os
import sys
import urllib.error
import urllib.request
from pathlib import Path
from typing import Dict, Optional, Tuple

import numpy as np
from PIL import Image, ImageFilter

REPO_ROOT = Path(__file__).resolve().parents[2]
HANOI_ROOT = REPO_ROOT / "UnityProject" / "Assets" / "Project" / "Hanoi"
TEX_V2_DIR = HANOI_ROOT / "MaterialsV2" / "Textures"
LIGHTING_DIR = HANOI_ROOT / "Lighting"
CREDITS_PATH = HANOI_ROOT / "MaterialsV2" / "CREDITS_CC0.md"

USER_AGENT = "CityDigitalTwin-HanoiV2/1.0 (CC0 asset fetcher)"

# Poly Haven CC0 asset candidates (first reachable asset wins)
TEXTURE_SPECS = [
    {
        "name": "plaster_weathered",
        "candidates": ["plastered_wall_02", "plastered_wall", "beige_wall_001", "painted_plaster_wall"],
        "res": "1k",
        "metallic": 0.0,
        "fallback": "plaster",
    },
    {
        "name": "asphalt_worn",
        "candidates": ["asphalt_02", "asphalt_04", "asphalt_pit_lane", "road_asphalt_01"],
        "res": "1k",
        "metallic": 0.0,
        "fallback": "asphalt",
    },
    {
        "name": "sidewalk_paver",
        "candidates": ["concrete_pavers", "concrete_floor_02", "stone_tiles_02", "concrete_tiles_02"],
        "res": "1k",
        "metallic": 0.0,
        "fallback": "sidewalk",
    },
    {
        "name": "corrugated_metal",
        "candidates": ["corrugated_iron", "corrugated_iron_02", "corrugated_iron_03"],
        "res": "1k",
        "metallic": 0.72,
        "fallback": "corrugated",
    },
    {
        "name": "terracotta_roof",
        "candidates": ["roof_07", "roof_09", "roof_tiles_14", "clay_roof_tiles_02"],
        "res": "1k",
        "metallic": 0.0,
        "fallback": "roof",
    },
    {
        "name": "concrete_raw",
        "candidates": ["concrete_wall_007", "concrete_wall_004", "raw_concrete"],
        "res": "1k",
        "metallic": 0.0,
        "fallback": "concrete",
    },
    {
        "name": "bark_tropical",
        "candidates": ["bark_brown_02", "bark_willow", "tree_bark_02", "bark_brown_01"],
        "res": "1k",
        "metallic": 0.0,
        "fallback": "bark",
    },
]

HDRI_SPECS = [
    {
        "out_name": "HDRI_HanoiGolden.hdr",
        "json_name": "HDRI_HanoiGolden.json",
        "candidates": ["kloofendal_48d_partly_cloudy_puresky", "citrus_orchard_puresky", "venice_sunset", "kiara_1_dawn"],
        "res": "2k",
        "sun_meta": {"sun_u": 0.28, "sun_elevation": 19.5, "horizon": [0.74, 0.56, 0.42]},
    },
    {
        "out_name": "HDRI_HanoiDay_V2.hdr",
        "json_name": "HDRI_HanoiDay_V2.json",
        "candidates": ["kloppenheim_06_puresky", "kloofendal_43d_clear_puresky", "syferfontein_18d_clear_puresky"],
        "res": "2k",
        "sun_meta": {"sun_u": 0.59, "sun_elevation": 52.0, "horizon": [0.56, 0.65, 0.78]},
    },
]


def http_get_json(url: str, timeout: int = 15) -> Optional[dict]:
    req = urllib.request.Request(url, headers={"User-Agent": USER_AGENT})
    try:
        with urllib.request.urlopen(req, timeout=timeout) as resp:
            return json.loads(resp.read().decode("utf-8"))
    except Exception as exc:
        print(f"  [warn] GET {url} failed: {exc}")
        return None


def http_download(url: str, dest: Path, timeout: int = 30) -> bool:
    req = urllib.request.Request(url, headers={"User-Agent": USER_AGENT})
    try:
        with urllib.request.urlopen(req, timeout=timeout) as resp:
            data = resp.read()
        dest.parent.mkdir(parents=True, exist_ok=True)
        dest.write_bytes(data)
        return True
    except Exception as exc:
        print(f"  [warn] Download {url} failed: {exc}")
        return False


def pick_polyhaven_map_url(files_json: dict, map_keys: Tuple[str, ...], res: str) -> Optional[str]:
    for mk in map_keys:
        node = files_json.get(mk)
        if not isinstance(node, dict):
            continue
        res_node = node.get(res) or node.get("1k") or node.get("2k")
        if not isinstance(res_node, dict):
            continue
        for fmt in ("png", "jpg"):
            fmt_node = res_node.get(fmt)
            if isinstance(fmt_node, dict) and fmt_node.get("url"):
                return fmt_node["url"]
    return None


def pack_urp_metallic_smoothness(rough_path: Optional[Path], out_path: Path, metallic_val: float, size: Tuple[int, int]):
    if rough_path and rough_path.exists():
        with Image.open(rough_path) as r_open:
            r_img = r_open.convert("L").resize(size, Image.Resampling.BILINEAR)
            rough = np.asarray(r_img, dtype=np.float32) / 255.0
    else:
        rough = np.full((size[1], size[0]), 0.72, dtype=np.float32)
    smooth = np.clip((1.0 - rough) * 255.0, 0, 255).astype(np.uint8)
    m_byte = int(np.clip(metallic_val * 255.0, 0, 255))
    rgba = np.zeros((size[1], size[0], 4), dtype=np.uint8)
    rgba[..., 0] = m_byte
    rgba[..., 1] = m_byte
    rgba[..., 2] = m_byte
    rgba[..., 3] = smooth
    Image.fromarray(rgba, mode="RGBA").save(out_path)


def fbm_noise(h: int, w: int, seed: int, octaves: int = 5) -> np.ndarray:
    rng = np.random.default_rng(seed)
    acc = np.zeros((h, w), dtype=np.float32)
    amp = 1.0
    total = 0.0
    for o in range(octaves):
        gh = max(4, h >> (octaves - o + 1))
        gw = max(4, w >> (octaves - o + 1))
        grid = rng.random((gh, gw), dtype=np.float32)
        up = np.asarray(
            Image.fromarray((grid * 255).astype(np.uint8), mode="L").resize((w, h), Image.Resampling.BICUBIC),
            dtype=np.float32,
        ) / 255.0
        acc += up * amp
        total += amp
        amp *= 0.5
    return acc / max(total, 1e-6)


def height_to_normal(height: np.ndarray, strength: float = 2.5) -> Image.Image:
    gy, gx = np.gradient(height)
    nx = -gx * strength
    ny = -gy * strength
    nz = np.ones_like(height)
    inv = 1.0 / np.sqrt(nx * nx + ny * ny + nz * nz + 1e-8)
    rgb = np.stack([(nx * inv * 0.5 + 0.5), (ny * inv * 0.5 + 0.5), (nz * inv * 0.5 + 0.5)], axis=-1)
    return Image.fromarray(np.clip(rgb * 255.0, 0, 255).astype(np.uint8), mode="RGB")


def generate_fallback_pbr(name: str, kind: str, metallic_val: float, out_dir: Path):
    sz = 512
    n1 = fbm_noise(sz, sz, seed=abs(hash(name)) % 10000, octaves=5)
    n2 = fbm_noise(sz, sz, seed=(abs(hash(name)) + 77) % 10000, octaves=4)
    yy, xx = np.mgrid[0:sz, 0:sz].astype(np.float32) / sz

    if kind == "plaster":
        streaks = fbm_noise(sz, sz // 4, seed=101, octaves=4)
        streaks = np.asarray(Image.fromarray((streaks * 255).astype(np.uint8)).resize((sz, sz)), dtype=np.float32) / 255.0
        base = 0.84 - 0.14 * n1 - 0.10 * np.clip(streaks - 0.45, 0, 1)
        rgb = np.stack([base * 0.99, base * 0.97, base * 0.93], axis=-1)
        height = n1 * 0.7 + n2 * 0.3
        rough = np.clip(0.76 + 0.16 * n2, 0.55, 0.96)
    elif kind == "asphalt":
        grit = np.random.default_rng(202).random((sz, sz)).astype(np.float32)
        base = 0.22 + 0.08 * n1 + 0.04 * grit
        rgb = np.stack([base * 0.98, base * 0.99, base * 1.02], axis=-1)
        height = n1 * 0.4 + grit * 0.6
        rough = np.clip(0.68 + 0.22 * n2, 0.45, 0.95)
    elif kind == "sidewalk":
        gx = (np.abs(((xx * 4.0) % 1.0) - 0.5) > 0.485).astype(np.float32)
        gy = (np.abs(((yy * 4.0) % 1.0) - 0.5) > 0.485).astype(np.float32)
        grout = np.clip(gx + gy, 0.0, 1.0)
        base = (0.66 + 0.09 * n1) * (1.0 - 0.32 * grout)
        rgb = np.stack([base * 0.98, base * 0.99, base * 1.00], axis=-1)
        height = (1.0 - grout) * (0.7 + 0.3 * n2)
        rough = np.clip(0.65 + 0.20 * n1 + 0.15 * grout, 0.45, 0.96)
    elif kind == "corrugated":
        wave = 0.5 + 0.5 * np.sin(xx * math.pi * 2.0 * 24.0)
        base = 0.46 + 0.14 * wave - 0.08 * n1
        rgb = np.stack([base * 0.92, base * 0.95, base * 1.0], axis=-1)
        height = wave * 0.85 + n2 * 0.15
        rough = np.clip(0.38 + 0.28 * n1, 0.22, 0.78)
    elif kind == "roof":
        wx = 0.5 + 0.5 * np.sin(xx * math.pi * 2.0 * 14.0)
        ry = (yy * 10.0) % 1.0
        step = np.clip(ry * 1.2, 0.0, 1.0)
        rgb = np.stack(
            [0.54 + 0.10 * wx - 0.10 * n1, 0.22 + 0.05 * wx - 0.06 * n1, 0.14 + 0.03 * wx - 0.04 * n1],
            axis=-1,
        ) * (0.78 + 0.22 * step)[..., None]
        height = wx * 0.5 + step * 0.5
        rough = np.clip(0.72 + 0.18 * n2, 0.5, 0.95)
    elif kind == "bark":
        ridges = fbm_noise(sz // 4, sz, seed=404, octaves=4)
        ridges = np.asarray(Image.fromarray((ridges * 255).astype(np.uint8)).resize((sz, sz)), dtype=np.float32) / 255.0
        base = 0.28 + 0.16 * ridges
        rgb = np.stack([base * 1.05, base * 0.90, base * 0.74], axis=-1)
        height = ridges * 0.8 + n2 * 0.2
        rough = np.clip(0.84 + 0.12 * n1, 0.70, 0.98)
    else:
        base = 0.58 + 0.12 * n1
        rgb = np.stack([base, base * 0.99, base * 0.97], axis=-1)
        height = n1 * 0.6 + n2 * 0.4
        rough = np.clip(0.78 + 0.15 * n2, 0.55, 0.96)

    Image.fromarray(np.clip(rgb * 255.0, 0, 255).astype(np.uint8), mode="RGB").save(out_dir / f"{name}_albedo.png")
    height_to_normal(height, strength=3.0).save(out_dir / f"{name}_normal.png")
    rough_img = Image.fromarray(np.clip(rough * 255.0, 0, 255).astype(np.uint8), mode="L")
    rough_tmp = out_dir / f"_{name}_rough_tmp.png"
    rough_img.save(rough_tmp)
    pack_urp_metallic_smoothness(rough_tmp, out_dir / f"{name}_metal_smooth.png", metallic_val, (sz, sz))
    rough_tmp.unlink(missing_ok=True)


def fetch_texture_set(spec: dict) -> str:
    name = spec["name"]
    albedo_out = TEX_V2_DIR / f"{name}_albedo.png"
    normal_out = TEX_V2_DIR / f"{name}_normal.png"
    ms_out = TEX_V2_DIR / f"{name}_metal_smooth.png"

    if albedo_out.exists() and normal_out.exists() and ms_out.exists():
        print(f"[skip] {name} already present")
        return f"cached ({name})"

    for asset_id in spec["candidates"]:
        print(f"[polyhaven] querying texture '{asset_id}' for {name}...")
        files = http_get_json(f"https://api.polyhaven.com/files/{asset_id}")
        if not files:
            continue
        diff_url = pick_polyhaven_map_url(files, ("Diffuse", "diff", "albedo", "col"), spec["res"])
        norm_url = pick_polyhaven_map_url(files, ("nor_gl", "Normal", "nor_dx"), spec["res"])
        rough_url = pick_polyhaven_map_url(files, ("Rough", "rough", "arm"), spec["res"])
        if not diff_url or not norm_url:
            continue

        tmp_diff = TEX_V2_DIR / f"_{name}_diff_dl"
        tmp_norm = TEX_V2_DIR / f"_{name}_norm_dl"
        tmp_rough = TEX_V2_DIR / f"_{name}_rough_dl"
        ok = http_download(diff_url, tmp_diff) and http_download(norm_url, tmp_norm)
        if not ok:
            tmp_diff.unlink(missing_ok=True)
            tmp_norm.unlink(missing_ok=True)
            continue

        with Image.open(tmp_diff) as d_open:
            diff_im = d_open.convert("RGB")
            if max(diff_im.size) > 1024:
                diff_im = diff_im.resize((1024, 1024), Image.Resampling.LANCZOS)
            diff_im.save(albedo_out)
            target_size = diff_im.size

        with Image.open(tmp_norm) as n_open:
            norm_im = n_open.convert("RGB")
            if norm_im.size != target_size:
                norm_im = norm_im.resize(target_size, Image.Resampling.BILINEAR)
            norm_im.save(normal_out)

        has_rough = False
        if rough_url and http_download(rough_url, tmp_rough):
            with Image.open(tmp_rough) as r_src:
                is_arm = r_src.mode in ("RGB", "RGBA") and "arm" in rough_url.lower()
                if is_arm:
                    r_ch = r_src.split()[1]
                    r_ch.save(tmp_rough.with_suffix(".png"))
            if is_arm:
                pack_urp_metallic_smoothness(tmp_rough.with_suffix(".png"), ms_out, spec["metallic"], target_size)
                tmp_rough.with_suffix(".png").unlink(missing_ok=True)
            else:
                pack_urp_metallic_smoothness(tmp_rough, ms_out, spec["metallic"], target_size)
            has_rough = True
        if not has_rough:
            pack_urp_metallic_smoothness(None, ms_out, spec["metallic"], target_size)

        tmp_diff.unlink(missing_ok=True)
        tmp_norm.unlink(missing_ok=True)
        tmp_rough.unlink(missing_ok=True)
        print(f"  [ok] Poly Haven CC0 '{asset_id}' -> {name} ({target_size[0]}x{target_size[1]})")
        return f"Poly Haven CC0: `{asset_id}` (https://polyhaven.com/a/{asset_id})"

    print(f"  [fallback] Generating procedural PBR for {name}")
    generate_fallback_pbr(name, spec["fallback"], spec["metallic"], TEX_V2_DIR)
    return f"Procedural fallback ({name})"


def fetch_hdri(spec: dict) -> str:
    out_hdr = LIGHTING_DIR / spec["out_name"]
    out_json = LIGHTING_DIR / spec["json_name"]
    if out_hdr.exists() and out_json.exists():
        print(f"[skip] {spec['out_name']} already present")
        return f"cached ({spec['out_name']})"

    for asset_id in spec["candidates"]:
        print(f"[polyhaven] querying HDRI '{asset_id}' for {spec['out_name']}...")
        files = http_get_json(f"https://api.polyhaven.com/files/{asset_id}")
        if not files:
            continue
        hdri_node = files.get("hdri", {})
        res_node = hdri_node.get(spec["res"]) or hdri_node.get("2k") or hdri_node.get("1k")
        if not isinstance(res_node, dict):
            continue
        hdr_entry = res_node.get("hdr")
        if not isinstance(hdr_entry, dict) or not hdr_entry.get("url"):
            continue

        if http_download(hdr_entry["url"], out_hdr, timeout=45):
            out_json.write_text(json.dumps(spec["sun_meta"], indent=2), encoding="utf-8")
            print(f"  [ok] Poly Haven CC0 HDRI '{asset_id}' -> {out_hdr.name} ({out_hdr.stat().st_size // 1024} KB)")
            return f"Poly Haven CC0 HDRI: `{asset_id}` (https://polyhaven.com/a/{asset_id})"

    print(f"  [warn] Could not download HDRI {spec['out_name']}; Unity will fall back to existing HDRI_HanoiDay.hdr")
    return f"Fallback to existing HDRI_HanoiDay.hdr"


def main() -> int:
    TEX_V2_DIR.mkdir(parents=True, exist_ok=True)
    LIGHTING_DIR.mkdir(parents=True, exist_ok=True)

    credits = [
        "# Hanoi V2 CC0 Asset Credits",
        "",
        "All downloaded textures and HDRIs below are released under **CC0 1.0 Universal (Public Domain)** via Poly Haven.",
        "",
        "## PBR Texture Sets (`MaterialsV2/Textures/`)",
    ]
    for spec in TEXTURE_SPECS:
        src = fetch_texture_set(spec)
        credits.append(f"- **{spec['name']}**: {src}")

    credits.append("")
    credits.append("## HDRI Skies (`Lighting/`)")
    for spec in HDRI_SPECS:
        src = fetch_hdri(spec)
        credits.append(f"- **{spec['out_name']}**: {src}")

    CREDITS_PATH.write_text("\n".join(credits) + "\n", encoding="utf-8")
    print(f"\nWrote credits manifest: {CREDITS_PATH}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
