#!/usr/bin/env python3
"""
Builds realistic Vietnamese street signage, striped awnings, lit shopfront interiors,
and lush tropical foliage cluster PBR textures for Hanoi LibraryV2 and StreetPropsV2.

Outputs into UnityProject/Assets/Project/Hanoi/MaterialsV2/Textures/:
  - T_SignageVN_Albedo.png / T_SignageVN_Normal.png / T_SignageVN_Emission.png (2048x2048)
  - T_AwningVN_Albedo.png / T_AwningVN_Normal.png (1024x1024)
  - T_InteriorShop_Albedo.png / T_InteriorShop_Emission.png (1024x1024)
  - T_TreeFoliageV2_Albedo.png / T_TreeFoliageV2_Normal.png (1024x1024 RGBA cutout)
"""

from __future__ import annotations

import math
from pathlib import Path
from typing import List, Tuple

import numpy as np
from PIL import Image, ImageDraw, ImageFilter, ImageFont

REPO_ROOT = Path(__file__).resolve().parents[2]
OUT_DIR = REPO_ROOT / "UnityProject" / "Assets" / "Project" / "Hanoi" / "MaterialsV2" / "Textures"


def load_vn_font(size: int, bold: bool = True) -> ImageFont.FreeTypeFont:
    candidates = [
        r"C:\Windows\Fonts\arialbd.ttf" if bold else r"C:\Windows\Fonts\arial.ttf",
        r"C:\Windows\Fonts\segoeuib.ttf" if bold else r"C:\Windows\Fonts\segoeui.ttf",
        r"C:\Windows\Fonts\tahomabd.ttf" if bold else r"C:\Windows\Fonts\tahoma.ttf",
    ]
    for path in candidates:
        if Path(path).exists():
            return ImageFont.truetype(path, size)
    return ImageFont.load_default()


def add_subtle_weathering(img: Image.Image, seed: int, strength: float = 0.09) -> Image.Image:
    arr = np.asarray(img, dtype=np.float32) / 255.0
    h, w = arr.shape[:2]
    rng = np.random.default_rng(seed)
    # Vertical rain grime + micro grain
    cols = rng.normal(0.0, 1.0, (1, w)).astype(np.float32)
    rows = np.linspace(1.0, 0.25, h, dtype=np.float32)[:, None]
    streak = np.clip(cols * rows * 0.35, -0.3, 0.5)
    grain = rng.normal(0.0, 0.35, (h, w)).astype(np.float32)
    mask = np.clip(1.0 - strength * (0.65 * np.maximum(0.0, streak) + 0.35 * np.abs(grain)), 0.72, 1.06)
    arr[..., :3] = np.clip(arr[..., :3] * mask[..., None], 0.0, 1.0)
    return Image.fromarray((arr * 255.0).astype(np.uint8), mode=img.mode)


def height_to_normal_png(height_u8: np.ndarray, strength: float, out_path: Path):
    h = height_u8.astype(np.float32) / 255.0
    gy, gx = np.gradient(h)
    nx = -gx * strength
    ny = -gy * strength
    nz = np.ones_like(h)
    inv = 1.0 / np.sqrt(nx * nx + ny * ny + nz * nz + 1e-8)
    rgb = np.stack([nx * inv * 0.5 + 0.5, ny * inv * 0.5 + 0.5, nz * inv * 0.5 + 0.5], axis=-1)
    Image.fromarray(np.clip(rgb * 255.0, 0, 255).astype(np.uint8), mode="RGB").save(out_path)


def build_signage_atlas():
    """
    2048x2048 Atlas Layout (UV origin bottom-left in Unity/Blender, PIL top-left):
      - Top 1536px (rows 0..7 in PIL, 2 columns of 1024x192): 16 horizontal shop signboards
      - Bottom 512px (row 8 in PIL, 8 columns of 256x512): 8 vertical projecting blade signs
    """
    w, h = 2048, 2048
    albedo = Image.new("RGB", (w, h), (30, 32, 36))
    emissive = Image.new("RGB", (w, h), (0, 0, 0))
    height = Image.new("L", (w, h), 128)

    d_alb = ImageDraw.Draw(albedo)
    d_emi = ImageDraw.Draw(emissive)
    d_hgt = ImageDraw.Draw(height)

    # (title, subtitle, bg_rgb, border_rgb, title_rgb, sub_rgb, emit_scale)
    horizontal_signs = [
        ("PHỞ BÒ GIA TRUYỀN", "TÁI CHÍN NẠM GẦU • ĐT: 0912.345.678", (168, 24, 24), (242, 202, 56), (255, 224, 72), (245, 240, 225), 0.35),
        ("CÀ PHÊ TRỨNG - TRÀ ĐÁ", "MANG VỀ • WIFI MIỄN PHÍ", (38, 62, 46), (222, 188, 122), (246, 232, 194), (218, 198, 152), 0.22),
        ("TIỆM VÀNG BẠC ĐÁ QUÝ", "MUA BÁN VÀNG 9999 - TRANG SỨC", (152, 18, 22), (245, 196, 48), (255, 218, 64), (255, 244, 205), 0.45),
        ("NHÀ THUỐC ĐẠT CHUẨN GPP", "TƯ VẤN SỨC KHỎE • BÁN THUỐC THEO ĐƠN", (24, 114, 72), (235, 246, 240), (255, 255, 255), (215, 248, 228), 0.40),
        ("TẠP HÓA TỔNG HỢP", "BIA - NƯỚC NGỌT - BÁNH KẸO - THẺ CÀO", (22, 74, 158), (240, 208, 52), (255, 235, 76), (240, 246, 255), 0.25),
        ("SỬA CHỮA XE MÁY", "THAY DẦU • VÁ SĂM • CỨU HỘ 24/7", (210, 88, 24), (36, 40, 48), (255, 252, 240), (255, 232, 190), 0.18),
        ("BÚN CHẢ HÀ NỘI", "NEM CUA BỂ • CHẢ NƯỚNG THAN HOA", (184, 34, 28), (248, 238, 214), (255, 244, 215), (255, 218, 108), 0.28),
        ("ĐIỆN THOẠI - PHỤ KIỆN", "ÉP KÍNH • SỬA CHỮA LẤY NGAY", (18, 48, 98), (74, 196, 242), (248, 252, 255), (120, 220, 255), 0.45),
        ("CẮT TÓC NAM NỮ", "UỐN - NHUỘM - GỘI ĐẦU DƯỠNG SINH", (36, 36, 44), (212, 174, 96), (246, 222, 162), (220, 215, 205), 0.24),
        ("IN ẤN - PHOTOCOPY", "IN MÀU A0-A4 • ĐÓNG QUYỂN • SCAN", (26, 98, 168), (242, 245, 250), (255, 255, 255), (255, 232, 92), 0.30),
        ("CƠM BÌNH DÂN", "CƠM VĂN PHÒNG • PHỤC VỤ SÁNG - TRƯA - TỐI", (226, 176, 38), (156, 28, 24), (160, 20, 20), (42, 34, 28), 0.20),
        ("ĐIỆN NƯỚC - KIM KHÍ", "ỐNG NHỰA • ĐÈN LED • DÂY CÁP ĐIỆN", (28, 66, 128), (232, 62, 46), (255, 255, 255), (248, 222, 118), 0.22),
        ("THỜI TRANG CÔNG SỞ", "VÁY ĐẦM • ÁO SƠ MI • HÀNG VIỆT NAM", (236, 228, 218), (62, 54, 48), (48, 38, 34), (124, 92, 68), 0.16),
        ("TRÀ CHANH - ĂN VẶT", "HƯỚNG DƯƠNG • NEM CHUA RÁN • TRÀ SỮA", (32, 134, 68), (248, 224, 64), (255, 244, 112), (244, 252, 244), 0.32),
        ("GIẶT LÀ LẤY NGAY", "GIẶT KHÔ • LÀ HƠI • CHĂN GA GỐI ĐỆM", (34, 126, 186), (245, 248, 252), (255, 255, 255), (210, 244, 255), 0.28),
        ("VẬT LIỆU XÂY DỰNG", "SƠN NƯỚC • GẠCH ỐP LÁT • THIẾT BỊ VỆ SINH", (166, 44, 34), (235, 232, 224), (255, 250, 240), (252, 216, 94), 0.20),
    ]

    f_title = load_vn_font(62, bold=True)
    f_sub = load_vn_font(31, bold=True)

    for idx, (title, sub, bg, border, tcol, scol, emi_k) in enumerate(horizontal_signs):
        col = idx % 2
        row = idx // 2
        x0, y0 = col * 1024, row * 192
        x1, y1 = x0 + 1024, y0 + 192

        # Outer aluminum frame + inner painted panel
        d_alb.rectangle([x0, y0, x1 - 1, y1 - 1], fill=(145, 148, 152))
        d_alb.rectangle([x0 + 10, y0 + 10, x1 - 11, y1 - 11], fill=bg, outline=border, width=6)
        d_hgt.rectangle([x0, y0, x1 - 1, y1 - 1], fill=185)
        d_hgt.rectangle([x0 + 12, y0 + 12, x1 - 13, y1 - 13], fill=118)

        # Panel seams
        for sx in (x0 + 340, x0 + 684):
            d_alb.line([sx, y0 + 12, sx, y1 - 12], fill=(max(0, bg[0] - 25), max(0, bg[1] - 25), max(0, bg[2] - 25)), width=2)
            d_hgt.line([sx, y0 + 12, sx, y1 - 12], fill=95, width=2)

        # Centered text
        tb = d_alb.textbbox((0, 0), title, font=f_title)
        tw = tb[2] - tb[0]
        tx = x0 + (1024 - tw) // 2
        ty = y0 + 32
        d_alb.text((tx + 3, ty + 3), title, font=f_title, fill=(18, 16, 16))
        d_alb.text((tx, ty), title, font=f_title, fill=tcol)
        d_hgt.text((tx, ty), title, font=f_title, fill=215)

        sb = d_alb.textbbox((0, 0), sub, font=f_sub)
        sw = sb[2] - sb[0]
        sx = x0 + (1024 - sw) // 2
        sy = y0 + 122
        d_alb.text((sx, sy), sub, font=f_sub, fill=scol)

        # Subtle glowing backlit box emission
        emi_col = tuple(int(c * emi_k) for c in tcol)
        emi_bg = tuple(int(c * emi_k * 0.25) for c in bg)
        d_emi.rectangle([x0 + 14, y0 + 14, x1 - 15, y1 - 15], fill=emi_bg)
        d_emi.text((tx, ty), title, font=f_title, fill=emi_col)

    # 8 Vertical blade signs (256x512 each in bottom strip y=1536..2048)
    vertical_signs = [
        (["PHỞ", "BÒ", "HÀ", "NỘI"], (170, 26, 26), (255, 224, 68), 0.35),
        (["CÀ", "PHÊ", "TRÀ", "ĐÁ"], (34, 66, 48), (248, 232, 188), 0.25),
        (["NHÀ", "THUỐC", "GPP", "24H"], (22, 118, 74), (255, 255, 255), 0.42),
        (["VÀNG", "BẠC", "9999", "HN"], (156, 20, 24), (255, 214, 58), 0.45),
        (["TẠP", "HÓA", "BIA", "NƯỚC"], (22, 76, 162), (255, 236, 74), 0.25),
        (["XE", "MÁY", "SỬA", "CHỮA"], (208, 86, 24), (255, 252, 242), 0.20),
        (["IN", "ẤN", "PHOTO", "COPY"], (24, 96, 168), (255, 244, 112), 0.30),
        (["CẮT", "TÓC", "NAM", "NỮ"], (36, 36, 46), (242, 210, 134), 0.28),
    ]
    f_vert = load_vn_font(54, bold=True)
    for idx, (lines, bg, tcol, emi_k) in enumerate(vertical_signs):
        x0, y0 = idx * 256, 1536
        x1, y1 = x0 + 256, 2048
        d_alb.rectangle([x0, y0, x1 - 1, y1 - 1], fill=(138, 142, 148))
        d_alb.rectangle([x0 + 10, y0 + 10, x1 - 11, y1 - 11], fill=bg, outline=tcol, width=5)
        d_hgt.rectangle([x0, y0, x1 - 1, y1 - 1], fill=185)
        d_hgt.rectangle([x0 + 12, y0 + 12, x1 - 13, y1 - 13], fill=118)
        d_emi.rectangle([x0 + 14, y0 + 14, x1 - 15, y1 - 15], fill=tuple(int(c * emi_k * 0.22) for c in bg))
        for li, txt in enumerate(lines):
            bb = d_alb.textbbox((0, 0), txt, font=f_vert)
            tw = bb[2] - bb[0]
            tx = x0 + (256 - tw) // 2
            ty = y0 + 48 + li * 108
            d_alb.text((tx + 2, ty + 2), txt, font=f_vert, fill=(18, 18, 18))
            d_alb.text((tx, ty), txt, font=f_vert, fill=tcol)
            d_hgt.text((tx, ty), txt, font=f_vert, fill=210)
            d_emi.text((tx, ty), txt, font=f_vert, fill=tuple(int(c * emi_k) for c in tcol))

    albedo = add_subtle_weathering(albedo, seed=701, strength=0.11)
    albedo.save(OUT_DIR / "T_SignageVN_Albedo.png")
    emissive.save(OUT_DIR / "T_SignageVN_Emission.png")
    height_to_normal_png(np.asarray(height), strength=2.6, out_path=OUT_DIR / "T_SignageVN_Normal.png")
    print("[ok] Built T_SignageVN_Albedo/Normal/Emission.png (2048x2048)")


def build_awning_atlas():
    """
    1024x1024 Atlas: 2x3 grid of striped Vietnamese retractable fabric & corrugated awnings.
    """
    w, h = 1024, 1024
    img = Image.new("RGB", (w, h), (220, 220, 220))
    hgt = Image.new("L", (w, h), 128)
    d = ImageDraw.Draw(img)
    dh = ImageDraw.Draw(hgt)

    palettes = [
        ((178, 34, 34), (236, 232, 222)),   # Red & cream stripes (iconic Pho / Banh Mi)
        ((28, 92, 164), (235, 238, 240)),   # Blue & white stripes
        ((32, 118, 66), (236, 238, 228)),   # Emerald green & white (Ben Thanh umbrella/awning vibe)
        ((198, 128, 28), (48, 68, 52)),     # Warm ochre & dark green
        ((42, 98, 152), (56, 118, 174)),    # Blue corrugated metal awning
        ((146, 44, 36), (168, 56, 46)),     # Terracotta corrugated metal awning
    ]

    cw, ch = 512, 341
    for i, (c1, c2) in enumerate(palettes):
        col = i % 2
        row = i // 2
        x0, y0 = col * cw, row * ch
        x1, y1 = x0 + cw, min(h, y0 + ch + (1 if row == 2 else 0))
        stripes = 16 if i < 4 else 28
        sw = max(1, cw // stripes)
        for s in range(stripes + 1):
            sx0 = x0 + s * sw
            sx1 = min(x1, sx0 + sw)
            col_use = c1 if (s % 2 == 0) else c2
            d.rectangle([sx0, y0, sx1, y1], fill=col_use)
            dh.rectangle([sx0, y0, sx1, y1], fill=152 if (s % 2 == 0) else 108)
        # Subtle valance bottom border hem
        d.rectangle([x0, y1 - 24, x1, y1], fill=c1)
        dh.rectangle([x0, y1 - 26, x1, y1 - 22], fill=80)

    img = add_subtle_weathering(img, seed=802, strength=0.14)
    img.save(OUT_DIR / "T_AwningVN_Albedo.png")
    height_to_normal_png(np.asarray(hgt), strength=2.8, out_path=OUT_DIR / "T_AwningVN_Normal.png")
    print("[ok] Built T_AwningVN_Albedo/Normal.png (1024x1024)")


def build_interior_shop_atlas():
    """
    1024x1024 2x2 grid of warm, backlit Vietnamese ground-floor shop interiors
    (cafe, grocery shelves, pharmacy cabinet, noodle shop) so open storefronts look inhabited.
    """
    w, h = 1024, 1024
    alb = Image.new("RGB", (w, h), (38, 34, 30))
    emi = Image.new("RGB", (w, h), (0, 0, 0))
    da = ImageDraw.Draw(alb)
    de = ImageDraw.Draw(emi)

    rng = np.random.default_rng(903)
    cell_themes = [
        # (wall_col, light_col, shelf_colors)
        ((76, 62, 48), (255, 224, 158), [(196, 64, 48), (222, 182, 58), (54, 146, 94), (66, 128, 198)]),  # Grocery
        ((64, 54, 44), (255, 210, 140), [(138, 92, 56), (178, 146, 108), (94, 68, 48), (218, 198, 168)]),  # Cafe/Pho
        ((186, 206, 204), (226, 250, 248), [(236, 244, 246), (62, 168, 118), (82, 152, 212), (242, 246, 248)]),  # Pharmacy
        ((86, 78, 72), (248, 226, 186), [(196, 168, 134), (112, 136, 168), (186, 98, 86), (228, 220, 208)]),  # Clothing/General
    ]

    for idx, (wall, light, items) in enumerate(cell_themes):
        x0 = (idx % 2) * 512
        y0 = (idx // 2) * 512
        # Perspective room recess
        da.rectangle([x0, y0, x0 + 511, y0 + 511], fill=wall)
        # Ceiling fluorescent strip
        da.rectangle([x0 + 80, y0 + 26, x0 + 432, y0 + 52], fill=light)
        de.rectangle([x0 + 80, y0 + 26, x0 + 432, y0 + 52], fill=light)
        # Ambient interior warm bounce
        de.rectangle([x0 + 24, y0 + 56, x0 + 488, y0 + 380], fill=tuple(int(c * 0.28) for c in light))
        # Floor tiles
        da.rectangle([x0, y0 + 390, x0 + 511, y0 + 511], fill=(118, 106, 92))
        # Shelves packed with colorful products
        for row in range(4):
            sy = y0 + 100 + row * 68
            da.rectangle([x0 + 36, sy + 44, x0 + 476, sy + 52], fill=(48, 42, 38))
            cx = x0 + 44
            while cx < x0 + 460:
                bw = int(rng.integers(18, 42))
                bh = int(rng.integers(24, 42))
                c = items[int(rng.integers(0, len(items)))]
                da.rectangle([cx, sy + 44 - bh, min(x0 + 472, cx + bw), sy + 44], fill=c, outline=(30, 28, 26))
                cx += bw + 4
        # Front counter / glass display
        da.rectangle([x0 + 20, y0 + 360, x0 + 492, y0 + 470], fill=(92, 86, 80), outline=(42, 38, 36), width=3)
        da.rectangle([x0 + 34, y0 + 372, x0 + 478, y0 + 412], fill=(164, 188, 196))
        # Dark vignette around doorway frame
        da.rectangle([x0, y0, x0 + 511, y0 + 511], outline=(24, 22, 20), width=16)

    alb = alb.filter(ImageFilter.GaussianBlur(radius=0.6))
    alb.save(OUT_DIR / "T_InteriorShop_Albedo.png")
    emi.save(OUT_DIR / "T_InteriorShop_Emission.png")
    print("[ok] Built T_InteriorShop_Albedo/Emission.png (1024x1024)")


def build_tree_foliage_cluster():
    """
    1024x1024 RGBA lush tropical leaf-cluster alpha cutout + normal map for Hanoi street trees.
    Produces crisp silhouetted multi-leaf boughs that cast dappled shadows.
    """
    sz = 1024
    rgba = Image.new("RGBA", (sz, sz), (46, 86, 36, 0))
    hgt = Image.new("L", (sz, sz), 0)
    d = ImageDraw.Draw(rgba)
    dh = ImageDraw.Draw(hgt)

    rng = np.random.default_rng(1337)
    cx, cy = sz * 0.5, sz * 0.5

    # Central woody twigs
    for ang_deg in range(0, 360, 45):
        ang = math.radians(ang_deg + rng.uniform(-12, 12))
        r1 = rng.uniform(220, 380)
        x1 = cx + math.cos(ang) * r1
        y1 = cy + math.sin(ang) * r1
        d.line([cx, cy, x1, y1], fill=(74, 58, 42, 255), width=10)
        dh.line([cx, cy, x1, y1], fill=120, width=10)

    # Layer 340 elliptical tropical leaves radiating out from twigs
    for i in range(340):
        ang = rng.uniform(0, math.tau)
        dist = (rng.random() ** 0.62) * 395.0
        lx = cx + math.cos(ang) * dist
        ly = cy + math.sin(ang) * dist
        leaf_ang = ang + rng.uniform(-0.85, 0.85)
        la = rng.uniform(44, 78)  # half-length
        lb = rng.uniform(18, 32)  # half-width

        # Natural emerald / sunlit olive tropical variation (darker near center, brighter at tips)
        radial_t = np.clip(dist / 395.0, 0.0, 1.0)
        g_base = int(86 + 58 * radial_t + rng.uniform(-14, 16))
        r_base = int(g_base * rng.uniform(0.46, 0.62))
        b_base = int(g_base * rng.uniform(0.28, 0.42))
        leaf_col = (int(np.clip(r_base, 24, 130)), int(np.clip(g_base, 54, 178)), int(np.clip(b_base, 18, 92)), 255)
        hv = int(110 + 120 * radial_t)

        # Build pointed oval polygon (8 verts)
        pts = []
        ca, sa = math.cos(leaf_ang), math.sin(leaf_ang)
        for k in range(10):
            t = k * math.tau / 10.0
            px = math.cos(t) * la
            py = math.sin(t) * lb * (1.0 - 0.18 * abs(math.cos(t)))
            pts.append((lx + px * ca - py * sa, ly + px * sa + py * ca))
        d.polygon(pts, fill=leaf_col)
        dh.polygon(pts, fill=hv)

        # Subtle center leaf vein
        vx0, vy0 = lx - ca * la * 0.7, ly - sa * la * 0.7
        vx1, vy1 = lx + ca * la * 0.7, ly + sa * la * 0.7
        vein_col = (min(255, leaf_col[0] + 20), min(255, leaf_col[1] + 24), min(255, leaf_col[2] + 12), 255)
        d.line([vx0, vy0, vx1, vy1], fill=vein_col, width=2)

    # Dilate RGB colors into transparent pixels to prevent black mipmap fringes
    arr = np.asarray(rgba, dtype=np.uint8).copy()
    alpha = arr[..., 3]
    rgb_only = Image.fromarray(arr[..., :3], mode="RGB")
    blurred = np.asarray(rgb_only.filter(ImageFilter.GaussianBlur(radius=6)), dtype=np.uint8)
    mask_empty = alpha < 20
    arr[mask_empty, 0] = blurred[mask_empty, 0]
    arr[mask_empty, 1] = blurred[mask_empty, 1]
    arr[mask_empty, 2] = blurred[mask_empty, 2]

    Image.fromarray(arr, mode="RGBA").save(OUT_DIR / "T_TreeFoliageV2_Albedo.png")
    height_to_normal_png(np.asarray(hgt), strength=2.2, out_path=OUT_DIR / "T_TreeFoliageV2_Normal.png")
    print("[ok] Built T_TreeFoliageV2_Albedo/Normal.png (1024x1024 RGBA)")


def main() -> int:
    OUT_DIR.mkdir(parents=True, exist_ok=True)
    build_signage_atlas()
    build_awning_atlas()
    build_interior_shop_atlas()
    build_tree_foliage_cluster()
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
