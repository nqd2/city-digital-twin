#!/usr/bin/env python3
"""
Builds the authentic low-poly PS2 (2004 GTA San Andreas / Bully era) HUST student (v2 polished):
  - ~1,500 tris total (true PS2 game-character budget, crisp angular silhouette)
  - 1 single crisp 512x512 PS2 diffuse atlas (NO hard circles, crisp 4-line back print, NO seam bleed)
  - Seamless planar front-projected PS2 painted face INCLUDING the 3D nose wedge!
  - Seamless rounded sloping PS2 shoulders (NO detached floating sleeve tubes, NO armpit spikes!)
  - Flat wide swept low-poly hair bangs hugging the forehead (NO spiky cones, NO bald crown spot!)
  - Tapered angled PS2 ears + smooth collar + seam-free neck
  - Double white track stripes aligned down the exact OUTER sides (+X/-X) of the legs
  - 22-bone Mixamo-compatible Armature + Run pose preview + Portrait, Wireframe & Turnaround

Run:
  python scripts/assets/build_hust_ps2.py -- --out art/HUST_PS2 --face <face_png> --atlas-only
  blender -b --factory-startup -P scripts/assets/build_hust_ps2.py -- --out art/HUST_PS2 --atlas art/HUST_PS2/HUST_PS2_Atlas.png --render
"""

from __future__ import annotations

import argparse
import math
import os
import shutil
import sys
from pathlib import Path
from typing import Dict, List, Tuple

try:
    import bmesh
    import bpy
    from mathutils import Matrix, Quaternion, Vector
    HAS_BPY = True
except ModuleNotFoundError:
    HAS_BPY = False

import numpy as np
try:
    from PIL import Image, ImageDraw, ImageFilter, ImageFont
    HAS_PIL = True
except ModuleNotFoundError:
    HAS_PIL = False

ATLAS_SZ = 512

CLIPS = {
    "Idle": "Idle_Loop",
    "Walk": "Walk_Loop",
    "Run": "Jog_Fwd_Loop",
    "Jump": "Jump_Start",
    "HitStumble": "Hit_Chest",
}


def _default_motion() -> Path:
    candidates = [
        Path(os.environ["PS2_STORY_SHORTS_DIR"]) / "assets/animations/UAL1_Standard.glb"
        if "PS2_STORY_SHORTS_DIR" in os.environ
        else None,
        Path.home() / ".cache/tech-talk-tiktok-assets/ps2-story-shorts/animations/UAL1_Standard.glb",
        Path.home() / ".cache/tech-talk-tiktok-assets/blender-story-shorts/animations/UAL1_Standard.glb",
        Path.home() / ".gemini/config/plugins/tech-talk-tiktok/skills/ps2-story-shorts/assets/animations/UAL1_Standard.glb",
    ]
    for c in candidates:
        if c and c.exists():
            return c
    return candidates[-1]

# Clean non-bleeding atlas regions (PIL top-down pixels)
RECT_SHIRT_FRONT = (0, 0, 176, 176)
RECT_SHIRT_BACK = (176, 0, 352, 176)
RECT_FACE = (352, 0, 512, 160)
RECT_HAIR = (360, 168, 504, 268)       # 8px safe gutter from shirt/edge (prevents red seam bleed!)
RECT_SLEEVE = (0, 176, 128, 288)
RECT_SKIN = (134, 182, 250, 282)       # clean uniform skin gutter
RECT_COLLAR = (260, 180, 348, 220)
RECT_EAR = (260, 228, 348, 276)
RECT_PANTS = (0, 288, 256, 448)
RECT_SHOE_TOP = (256, 288, 384, 416)
RECT_SHOE_SIDE = (384, 288, 512, 416)
RECT_SHOE_SOLE = (256, 416, 512, 512)
RECT_CUFF = (0, 448, 256, 512)


def _rect_uv(r, pad: float = 0.0):
    x0, y0, x1, y1 = r
    return (
        (x0 + pad) / ATLAS_SZ,
        1.0 - (y1 - pad) / ATLAS_SZ,
        (x1 - pad) / ATLAS_SZ,
        1.0 - (y0 + pad) / ATLAS_SZ,
    )


def _paint_soft_shirt_panel(im: Image.Image, rect, base_rgb, dark_rgb, soft_lt_rgb):
    """Authentic soft-shaded PS2 hand-painted jersey panel (NO goofy hard circles!)."""
    x0, y0, x1, y1 = rect
    w, h = x1 - x0, y1 - y0
    panel = Image.new("RGB", (w, h), base_rgb)
    d = ImageDraw.Draw(panel)

    # Gentle side-seam AO darkening & bottom hem shadow
    for i in range(22):
        t = (i / 22.0) ** 1.2
        col = tuple(int(dark_rgb[k] * (1 - t) + base_rgb[k] * t) for k in range(3))
        d.line([(i, 0), (i, h)], fill=col, width=1)
        d.line([(w - 1 - i, 0), (w - 1 - i, h)], fill=col, width=1)
    for i in range(30):
        t = (i / 30.0) ** 1.2
        col = tuple(int(dark_rgb[k] * (1 - t) + base_rgb[k] * t) for k in range(3))
        d.line([(0, h - 1 - i), (w, h - 1 - i)], fill=col, width=1)

    folds = Image.new("RGBA", (w, h), (0, 0, 0, 0))
    fd = ImageDraw.Draw(folds)
    # Subtle soft armpit & lower waist creases (no circular pec blobs!)
    for dy, dx in ((48, 22), (66, 28), (112, 30), (132, 26)):
        fd.line([(8, dy), (8 + dx, dy + 12)], fill=(*dark_rgb, 115), width=4)
        fd.line([(w - 8, dy), (w - 8 - dx, dy + 12)], fill=(*dark_rgb, 115), width=4)
    # Soft central vertical chest highlight
    fd.rectangle([w // 2 - 36, 22, w // 2 + 36, 98], fill=(*soft_lt_rgb, 42))
    folds = folds.filter(ImageFilter.GaussianBlur(radius=8.0))
    panel = Image.alpha_composite(panel.convert("RGBA"), folds).convert("RGB")
    d = ImageDraw.Draw(panel)

    # Bottom hem seam & white lower side seam stripes
    d.rectangle([0, h - 9, w, h], fill=dark_rgb)
    d.line([(0, h - 10), (w, h - 10)], fill=(172, 38, 52), width=1)
    d.rectangle([0, 68, 7, h - 9], fill=(238, 234, 228))
    d.rectangle([w - 7, 68, w, h - 9], fill=(238, 234, 228))
    im.paste(panel, (x0, y0))


def _paint_soft_pants_panel(im: Image.Image, rect, base_rgb, dark_rgb):
    x0, y0, x1, y1 = rect
    w, h = x1 - x0, y1 - y0
    panel = Image.new("RGB", (w, h), base_rgb)
    folds = Image.new("RGBA", (w, h), (0, 0, 0, 0))
    fd = ImageDraw.Draw(folds)
    for fy in (32, 56, 78, 108, 128, 144):
        fd.line([(16, fy), (w - 16, fy + 4)], fill=(*dark_rgb, 110), width=4)
    folds = folds.filter(ImageFilter.GaussianBlur(radius=4.0))
    panel = Image.alpha_composite(panel.convert("RGBA"), folds).convert("RGB")
    d = ImageDraw.Draw(panel)
    # Waistband shadow & inner seam crease
    d.rectangle([0, 0, w, 14], fill=dark_rgb)
    # Single crisp pair of vertical white stripes at U = 0.25 and U = 0.75 of panel
    # (aligned strictly to outer +X / -X edges of leg cylinders!)
    for sx in (w // 4, (3 * w) // 4):
        d.rectangle([sx - 8, 0, sx - 2, h], fill=(236, 234, 228))
        d.rectangle([sx + 2, 0, sx + 8, h], fill=(236, 234, 228))
    im.paste(panel, (x0, y0))


def build_ps2_atlas(out_png: Path, face_png: Path | None = None) -> Path:
    im = Image.new("RGB", (ATLAS_SZ, ATLAS_SZ), (32, 26, 24))  # dark hair background prevents any red bleed!
    d = ImageDraw.Draw(im)

    crimson = (142, 22, 38)
    crimson_dk = (88, 12, 24)
    crimson_lt = (168, 36, 52)
    navy = (32, 44, 68)
    navy_dk = (16, 24, 42)
    skin = (204, 148, 112)

    # 1. Soft-shaded HUST Shirt front & back
    _paint_soft_shirt_panel(im, RECT_SHIRT_FRONT, crimson, crimson_dk, crimson_lt)
    _paint_soft_shirt_panel(im, RECT_SHIRT_BACK, crimson, crimson_dk, crimson_lt)

    fonts = Path(os.environ.get("WINDIR", "C:/Windows")) / "Fonts"

    def txt(text, target_w, cx, cy, fname):
        font = ImageFont.truetype(str(fonts / fname), 64)
        font = font.font_variant(size=max(8, round(64 * target_w / font.getlength(text))))
        d.text((cx, cy), text, fill=(248, 245, 240), font=font, anchor="mm")

    # Crisp HUST front chest logo (cleanly positioned on upper left chest!)
    txt("HUST", 40, RECT_SHIRT_FRONT[0] + 106, RECT_SHIRT_FRONT[1] + 54, "arialbi.ttf")
    # Crisp 4-line back print well clear of the side stripes!
    bcx = RECT_SHIRT_BACK[0] + 88
    txt("TRƯỜNG ĐẠI HỌC", 94, bcx, RECT_SHIRT_BACK[1] + 40, "arialbd.ttf")
    txt("BÁCH KHOA HÀ NỘI", 108, bcx, RECT_SHIRT_BACK[1] + 55, "arialbd.ttf")
    txt("HANOI UNIVERSITY OF", 84, bcx, RECT_SHIRT_BACK[1] + 71, "arialbd.ttf")
    txt("SCIENCE AND TECHNOLOGY", 102, bcx, RECT_SHIRT_BACK[1] + 83, "arialbd.ttf")

    # 2. Sleeves & collar rib
    d.rectangle(RECT_SLEEVE, fill=crimson)
    # Soft gradient darkening at armpit top & crisp turned cuff rib at bottom
    for i in range(18):
        t = i / 18.0
        col = tuple(int(crimson_dk[k] * (1 - t) + crimson[k] * t) for k in range(3))
        d.line([(RECT_SLEEVE[0], RECT_SLEEVE[1] + i), (RECT_SLEEVE[2], RECT_SLEEVE[1] + i)], fill=col)
    d.rectangle([RECT_SLEEVE[0], RECT_SLEEVE[3] - 20, RECT_SLEEVE[2], RECT_SLEEVE[3]], fill=crimson_dk)
    d.line([(RECT_SLEEVE[0], RECT_SLEEVE[3] - 21), (RECT_SLEEVE[2], RECT_SLEEVE[3] - 21)], fill=(176, 40, 54), width=2)

    # Collar rib (generous background margin)
    d.rectangle((256, 176, 352, 224), fill=crimson_dk)
    for x in range(256, 352, 6):
        d.line([(x, 176), (x, 224)], fill=(70, 8, 18), width=2)

    # 3. Face (AI-painted authentic PS2 face texture!)
    fw, fh = RECT_FACE[2] - RECT_FACE[0], RECT_FACE[3] - RECT_FACE[1]
    matched_skin = skin
    if face_png and face_png.exists():
        f_im = Image.open(face_png).convert("RGB").resize((fw, fh), Image.Resampling.LANCZOS)
        arr = np.asarray(f_im, dtype=np.float32)
        border = np.concatenate([arr[-10:, 20:-20, :].reshape(-1, 3), arr[30:-30, :10, :].reshape(-1, 3), arr[30:-30, -10:, :].reshape(-1, 3)])
        avg = np.median(border, axis=0)
        gain = np.array(skin, dtype=np.float32) / np.maximum(avg, 1.0)
        arr = np.clip(arr * (0.4 + 0.6 * gain), 0, 255).astype(np.uint8)
        f_im = Image.fromarray(arr, mode="RGB")
        matched_skin = tuple(int(v) for v in np.median(arr[-10:, 40:-40, :].reshape(-1, 3), axis=0))
        im.paste(f_im, (RECT_FACE[0], RECT_FACE[1]))

    # Uniform matched skin & ear gutters (NO vertical seam line on neck!)
    d.rectangle((128, 176, 256, 288), fill=matched_skin)
    # Subtle soft AO shadow only under the very top chin edge of neck
    for i in range(14):
        t = i / 14.0
        col = tuple(int(max(0, matched_skin[k] - 24) * (1 - t) + matched_skin[k] * t) for k in range(3))
        d.line([(128, 176 + i), (256, 176 + i)], fill=col)

    d.rectangle((256, 224, 352, 284), fill=matched_skin)
    ear_dk = tuple(max(0, c - 34) for c in matched_skin)
    d.ellipse([278, 234, 330, 274], fill=ear_dk)
    d.ellipse([290, 240, 326, 266], fill=matched_skin)

    # 4. Hair (generous dark espresso-charcoal gutter, zero seam bleed!)
    d.rectangle((352, 160, 512, 284), fill=(29, 23, 21))
    rng = np.random.default_rng(2004)
    for _ in range(210):
        hx = int(rng.integers(354, 510))
        hy = int(rng.integers(162, 278))
        ln = int(rng.integers(16, 36))
        c_off = int(rng.integers(-8, 16))
        d.line(
            [(hx, hy), (hx + int(rng.integers(-3, 4)), min(282, hy + ln))],
            fill=(max(12, 32 + c_off), max(10, 25 + c_off), max(9, 23 + c_off)),
            width=2,
        )

    # 5. Track Pants + Cuff
    _paint_soft_pants_panel(im, RECT_PANTS, navy, navy_dk)
    d.rectangle(RECT_CUFF, fill=navy_dk)
    for x in range(RECT_CUFF[0], RECT_CUFF[2], 8):
        d.line([(x, RECT_CUFF[1]), (x, RECT_CUFF[3])], fill=(12, 17, 28), width=2)

    # 6. Chunky White PS2 Sneakers
    d.rectangle(RECT_SHOE_TOP, fill=(236, 234, 228))
    d.rectangle([278, 316, 362, 392], fill=(186, 190, 196))
    for ly in range(328, 376, 12):
        d.line([(286, ly), (354, ly)], fill=(250, 248, 244), width=5)
    d.rectangle(RECT_SHOE_SIDE, fill=(232, 230, 224))
    d.rectangle([384, 384, 512, 404], fill=(212, 212, 208))
    d.rectangle([384, 404, 512, 416], fill=(54, 60, 70))
    d.polygon([(402, 336), (476, 356), (466, 372), (398, 354)], fill=(182, 186, 192))
    d.rectangle(RECT_SHOE_SOLE, fill=(52, 58, 68))

    # Very subtle authentic PS2 grain
    arr = np.asarray(im, dtype=np.float32)
    arr = np.clip(arr + rng.normal(0.0, 1.8, arr.shape), 0, 255).astype(np.uint8)
    out_png.parent.mkdir(parents=True, exist_ok=True)
    Image.fromarray(arr, mode="RGB").save(out_png)
    return out_png


# ==============================================================================
# 2. SEAMLESS LOW-POLY PS2 HUMANOID GEOMETRY (~1,500 tris, ZERO floating seams!)
# ==============================================================================
class PS2Mesh:
    def __init__(self):
        self.verts: List[Vector] = []
        self.faces: List[List[int]] = []
        self.uvs: List[List[Tuple[float, float]]] = []

    def v(self, p) -> int:
        self.verts.append(Vector(p))
        return len(self.verts) - 1

    def f(self, idxs, uvs):
        self.faces.append(list(idxs))
        self.uvs.append(list(uvs))

    def ring_xy(self, z, rx, ry, sides, cy=0.0, cx=0.0, sq=0.0, phase=0.0):
        pts = []
        for i in range(sides):
            a = phase + i * math.tau / sides
            x = math.sin(a)
            y = -math.cos(a)  # -Y faces viewer (front)
            k = 1.0 + sq * (x * x * y * y * 4.0)
            pts.append((cx + rx * k * x, cy + ry * k * y, z))
        return pts

    def add_loft(self, rings_xyz, uv_rect, cap_bot=False, cap_top=False, flip=False, pad=1.0, stripe_sides=False):
        u0, v0, u1, v1 = _rect_uv(uv_rect, pad=pad)
        n_r = len(rings_xyz)
        n_s = len(rings_xyz[0])
        vrings = [[self.v(p) for p in r] for r in rings_xyz]
        for ri in range(n_r - 1):
            t0 = ri / max(1, n_r - 1)
            t1 = (ri + 1) / max(1, n_r - 1)
            va = v0 + (v1 - v0) * t0
            vb = v0 + (v1 - v0) * t1
            for si in range(n_s):
                sn = (si + 1) % n_s
                ua = u0 + (u1 - u0) * (si / n_s)
                ub = u0 + (u1 - u0) * ((si + 1) / n_s)
                quad = [vrings[ri][si], vrings[ri][sn], vrings[ri + 1][sn], vrings[ri + 1][si]]
                uvs = [(ua, va), (ub, va), (ub, vb), (ua, vb)]
                if flip:
                    quad.reverse()
                    uvs.reverse()
                self.f(quad, uvs)
        if cap_bot:
            c = self.v(sum((self.verts[i] for i in vrings[0]), Vector()) / n_s)
            uc, vc = 0.5 * (u0 + u1), v0
            for si in range(n_s):
                sn = (si + 1) % n_s
                tri = [c, vrings[0][sn], vrings[0][si]] if not flip else [c, vrings[0][si], vrings[0][sn]]
                self.f(tri, [(uc, vc), (u1, vc), (u0, vc)])
        if cap_top:
            c = self.v(sum((self.verts[i] for i in vrings[-1]), Vector()) / n_s)
            uc, vc = 0.5 * (u0 + u1), v1
            for si in range(n_s):
                sn = (si + 1) % n_s
                tri = [c, vrings[-1][si], vrings[-1][sn]] if not flip else [c, vrings[-1][sn], vrings[-1][si]]
                self.f(tri, [(uc, vc), (u0, vc), (u1, vc)])
        return vrings


def _planar_face_uv(p: Vector):
    fu0, fv0, fu1, fv1 = _rect_uv(RECT_FACE, pad=2.0)
    # Tight clean framing on front face (head half-width 0.084, chin 1.515..brow 1.690)
    tx = max(0.0, min(1.0, 0.5 + p.x / 0.168))
    tz = max(0.0, min(1.0, (p.z - 1.514) / 0.180))
    return (fu0 + (fu1 - fu0) * tx, fv0 + (fv1 - fv0) * tz)


def _assign_shirt_uv(pm: PS2Mesh, quad, min_z, max_z, max_x):
    fu0, fv0, fu1, fv1 = _rect_uv(RECT_SHIRT_FRONT, pad=1.0)
    bu0, bv0, bu1, bv1 = _rect_uv(RECT_SHIRT_BACK, pad=1.0)
    cy = sum(pm.verts[k].y for k in quad) / len(quad)
    back = cy > 0.004
    u0, v0, u1, v1 = (bu0, bv0, bu1, bv1) if back else (fu0, fv0, fu1, fv1)
    uvs = []
    for k in quad:
        p = pm.verts[k]
        tx = 0.5 + ((-1.0 if back else 1.0) * p.x) / (2.06 * max_x)
        tz = (p.z - min_z) / max(1e-4, max_z - min_z)
        uvs.append((u0 + (u1 - u0) * max(0.0, min(1.0, tx)), v0 + (v1 - v0) * max(0.0, min(1.0, tz))))
    return uvs


def build_hust_ps2_mesh(atlas_png: Path):
    pm = PS2Mesh()

    # 1. TORSO (12-sided clean PS2 athletic silhouette with smooth sloping trapezius & integrated armhole!)
    # Rows k=0..6: 0=hem, 1=lower waist, 2=waist, 3=lower armhole(1.255), 4=mid armhole(1.335), 5=top shoulder(1.402), 6=trapezius/collar(1.442)
    torso_spec = [
        (0.910, 0.172, 0.112, 0.004, 0.06),
        (1.005, 0.163, 0.107, -0.002, 0.06),
        (1.125, 0.160, 0.106, -0.003, 0.06),
        (1.248, 0.174, 0.118, 0.004, 0.06),
        (1.338, 0.188, 0.120, 0.007, 0.06),
        (1.400, 0.166, 0.102, 0.003, 0.05),
        (1.440, 0.088, 0.072, -0.001, 0.01),
    ]
    n_t = 12
    t_rings = [pm.ring_xy(z, rx, ry, n_t, cy=cy, sq=sq) for z, rx, ry, cy, sq in torso_spec]
    t_vrings = [[pm.v(p) for p in r] for r in t_rings]

    # Round the two 6-vertex armhole openings cleanly (Left: i=2..4 between k=3..5; Right: i=8..10)
    # Wait: for 12-sided ring (i=0 front, i=3 Left +X, i=6 back, i=9 Right -X):
    # Skip faces k in (4,5) at i in (2,3) for Left and i in (8,9) for Right -> 8-vertex clean armhole ring!
    for s in (1.0, -1.0):
        # Smooth the 8 armhole corner vertices into a rounded oval shoulder socket
        sh_c = Vector((s * 0.168, 0.006, 1.332))
        loop_idx = [(3, 2), (4, 2), (5, 2), (5, 3), (5, 4), (4, 4), (3, 4), (3, 3)]
        for idx, (rk, ri) in enumerate(loop_idx):
            vid = t_vrings[rk][ri if s > 0 else (12 - ri) % 12]
            # Order: 0=front-bot, 1=front-mid, 2=front-top, 3=top, 4=back-top, 5=back-mid, 6=back-bot, 7=bot
            ang = -3 * math.pi / 4 - idx * math.tau / 8
            ty = math.cos(ang) * 0.068  # -Y front for idx=0..2, +Y back for idx=4..6
            tz = math.sin(ang) * 0.072  # -Z bottom for idx=0,6,7, +Z top for idx=2..4
            tx = sh_c.x + s * (0.006 * math.cos(ang) ** 2 - 0.012 * max(0.0, math.sin(ang)))
            pm.verts[vid] = pm.verts[vid].lerp(Vector((tx, sh_c.y + ty, sh_c.z + tz)), 0.72)

    min_tz, max_tz = 0.910, 1.440
    max_tx = 0.192
    for ri in range(len(t_vrings) - 1):
        for si in range(n_t):
            if ri in (3, 4) and si in (2, 3, 8, 9):
                continue  # armhole openings!
            sn = (si + 1) % n_t
            quad = [t_vrings[ri][si], t_vrings[ri][sn], t_vrings[ri + 1][sn], t_vrings[ri + 1][si]]
            pm.f(quad, _assign_shirt_uv(pm, quad, min_tz, max_tz, max_tx))

    # Underside hem cap
    c_hem = pm.v((0, 0.004, 0.918))
    cu0, cv0, cu1, cv1 = _rect_uv(RECT_COLLAR, pad=2.0)
    for si in range(n_t):
        sn = (si + 1) % n_t
        pm.f([c_hem, t_vrings[0][sn], t_vrings[0][si]], [(0.5*(cu0+cu1), cv0), (cu1, cv0), (cu0, cv0)])

    # Seamless snug dark-burgundy crew-neck collar directly extruded from t_vrings[-1]!
    collar_top_pts = []
    for i in range(n_t):
        p = pm.verts[t_vrings[-1][i]]
        a = i * math.tau / n_t
        front_w = max(0.0, math.cos(a))
        collar_top_pts.append((p.x * 0.66, p.y * 0.74 - 0.002, 1.454 - 0.020 * front_w))
    c_top_v = [pm.v(p) for p in collar_top_pts]
    for si in range(n_t):
        sn = (si + 1) % n_t
        ua = cu0 + (cu1 - cu0) * (si / n_t)
        ub = cu0 + (cu1 - cu0) * ((si + 1) / n_t)
        pm.f([t_vrings[-1][si], t_vrings[-1][sn], c_top_v[sn], c_top_v[si]], [(ua, cv0), (ub, cv0), (ub, cv1), (ua, cv1)])
    # Tuck collar slightly inward over neck base (ZERO gaps!)
    c_in_v = [pm.v((p[0] * 0.85, p[1] * 0.85, p[2] - 0.004)) for p in collar_top_pts]
    for si in range(n_t):
        sn = (si + 1) % n_t
        pm.f([c_top_v[si], c_top_v[sn], c_in_v[sn], c_in_v[si]], [(cu0, cv1), (cu1, cv1), (cu1, cv0), (cu0, cv0)])

    # 2. SEAMLESS ARMS (extruded DIRECTLY from the 8-vertex torso armhole — ZERO floating shoulder step!)
    for s in (1.0, -1.0):
        hole_pairs = [(3, 2), (4, 2), (5, 2), (5, 3), (5, 4), (4, 4), (3, 4), (3, 3)]
        edge_v = [t_vrings[rk][ri if s > 0 else (12 - ri) % 12] for rk, ri in hole_pairs]
        # Match exact winding outward along arm axis (+X for Left, -X for Right)
        sh = Vector((s * 0.172, 0.006, 1.335))
        dvec = Vector((s * 0.72, 0.0, -0.69)).normalized()
        uvec = Vector((s * 0.69, 0.0, 0.72)).normalized()
        yvec = Vector((0.0, 1.0, 0.0))

        # Order edge vertices parametrically by angle around (sh, yvec, uvec) so ZERO twist!
        def edge_ang(vid):
            dv = pm.verts[vid] - sh
            return math.atan2(dv.dot(uvec), -dv.dot(yvec))

        edge_v.sort(key=edge_ang)

        def arm_ring_at(t, ry, ru):
            c = sh + dvec * t
            pts = []
            for vid in edge_v:
                ang = edge_ang(vid)
                pts.append(c + uvec * (math.sin(ang) * ru) - yvec * (math.cos(ang) * ry))
            return [pm.v(p) for p in pts]

        su0, sv0, su1, sv1 = _rect_uv(RECT_SLEEVE, pad=1.0)
        ku0, kv0, ku1, kv1 = _rect_uv(RECT_SKIN, pad=2.0)

        def bridge(r0, r1, uv_r, t0, t1):
            uu0, vv0, uu1, vv1 = uv_r
            va = vv0 + (vv1 - vv0) * t0
            vb = vv0 + (vv1 - vv0) * t1
            n = len(r0)
            for i in range(n):
                j = (i + 1) % n
                ua = uu0 + (uu1 - uu0) * (i / n)
                ub = uu0 + (uu1 - uu0) * ((i + 1) / n)
                q = [r0[i], r0[j], r1[j], r1[i]]
                uvs = [(ua, va), (ub, va), (ub, vb), (ua, vb)]
                if s > 0:
                    q.reverse()
                    uvs.reverse()
                pm.f(q, uvs)

        prev = edge_v
        # Short sleeve extruded smoothly from torso socket -> cuff
        sleeve_steps = [(0.055, 0.068, 0.071, 0.30), (0.125, 0.064, 0.065, 0.72), (0.180, 0.061, 0.061, 1.0)]
        t_prev = 0.0
        for t_dist, ry, ru, tv in sleeve_steps:
            nxt = arm_ring_at(t_dist, ry, ru)
            # Flip V so cuff dark band sits at sleeve bottom (t_dist = 0.180 -> vv0)
            bridge(prev, nxt, (su0, sv0, su1, sv1), 1.0 - t_prev, 1.0 - tv)
            prev = nxt
            t_prev = tv
        # Turned cuff lip inward to meet bare arm cleanly
        cuff_in = arm_ring_at(0.172, 0.049, 0.049)
        bridge(prev, cuff_in, (su0, sv0, su1, sv1), 0.05, 0.0)
        prev = cuff_in

        # Bare athletic arm (bicep -> elbow -> forearm -> wrist -> chunky PS2 mitten hand)
        arm_steps = [
            (0.24, 0.047, 0.047, 0.18),
            (0.31, 0.042, 0.042, 0.36), # elbow
            (0.40, 0.043, 0.041, 0.54), # forearm
            (0.50, 0.031, 0.029, 0.72),
            (0.55, 0.027, 0.024, 0.80), # wrist
            (0.61, 0.041, 0.020, 0.89), # palm
            (0.68, 0.038, 0.017, 0.96), # grouped PS2 fingers block
            (0.72, 0.024, 0.012, 1.00), # fingertip
        ]
        t_prev = 0.0
        for t_dist, ry, ru, tv in arm_steps:
            nxt = arm_ring_at(t_dist, ry, ru)
            bridge(prev, nxt, (ku0, kv0, ku1, kv1), t_prev, tv)
            prev = nxt
            t_prev = tv
        # Cap fingertips
        tip_c = pm.v(sum((pm.verts[k] for k in prev), Vector()) / len(prev))
        for i in range(len(prev)):
            j = (i + 1) % len(prev)
            tri = [tip_c, prev[i], prev[j]]
            nrm = (pm.verts[tri[1]] - pm.verts[tri[0]]).cross(pm.verts[tri[2]] - pm.verts[tri[0]])
            if nrm.dot(dvec) < 0:
                tri.reverse()
            pm.f(tri, [(0.5*(ku0+ku1), kv1)] * 3)

        # Chunky PS2 thumb wedge
        th_base = sh + dvec * 0.575 - yvec * 0.034 - uvec * 0.008
        pm.add_loft([
            [th_base + uvec * (math.sin(i * math.tau / 6) * 0.012) + dvec * (math.cos(i * math.tau / 6) * 0.013) for i in range(6)],
            [th_base - yvec * 0.025 + dvec * 0.032 + uvec * (math.sin(i * math.tau / 6) * 0.010) + dvec * (math.cos(i * math.tau / 6) * 0.010) for i in range(6)],
            [th_base - yvec * 0.030 + dvec * 0.056 + uvec * (math.sin(i * math.tau / 6) * 0.007) + dvec * (math.cos(i * math.tau / 6) * 0.007) for i in range(6)],
        ], RECT_SKIN, cap_bot=True, cap_top=True, flip=(s < 0), pad=3.0)

    # 3. NECK (8-sided seam-free uniform skin, starting phase at back pi!)
    neck_rings = [
        pm.ring_xy(1.428, 0.052, 0.050, 8, cy=-0.001, phase=math.pi),
        pm.ring_xy(1.474, 0.048, 0.047, 8, cy=-0.005, phase=math.pi),
        pm.ring_xy(1.522, 0.049, 0.049, 8, cy=-0.009, phase=math.pi),
    ]
    pm.add_loft(neck_rings, RECT_SKIN, cap_bot=False, cap_top=False, pad=4.0)

    # 4. HEAD (12-sided angular PS2 hero head + seamless UV-projected nose wedge + tapered ears!)
    # Also check head bottom softens smoothly into neck
    head_profile = [
        (1.512, 0.050, 0.058, 0.052, 0.00),
        (1.534, 0.064, 0.086, 0.072, 0.03),
        (1.568, 0.074, 0.095, 0.086, 0.04),
        (1.606, 0.081, 0.097, 0.098, 0.04),
        (1.646, 0.083, 0.096, 0.104, 0.03),
        (1.688, 0.081, 0.090, 0.102, 0.02),
        (1.724, 0.068, 0.074, 0.088, 0.00),
        (1.748, 0.038, 0.042, 0.050, 0.00),
    ]
    n_h = 12
    h_rings = []
    for z, rx, fy, by, sq in head_profile:
        r = []
        for i in range(n_h):
            a = i * math.tau / n_h
            sx = math.sin(a)
            cy = -math.cos(a)
            y = cy * (fy if cy < 0 else by) - 0.008
            zl = z + (0.012 * max(0.0, cy) if z < 1.56 else 0.0)
            r.append((rx * sx * (1.0 + sq * sx * sx * cy * cy * 3.0), y, zl))
        h_rings.append(r)

    h_vrings = [[pm.v(p) for p in r] for r in h_rings]
    hu0, hv0, hu1, hv1 = _rect_uv(RECT_HAIR, pad=3.0)
    su0, sv0, su1, sv1 = _rect_uv(RECT_SKIN, pad=4.0)
    for ri in range(len(h_vrings) - 1):
        for si in range(n_h):
            sn = (si + 1) % n_h
            quad = [h_vrings[ri][si], h_vrings[ri][sn], h_vrings[ri + 1][sn], h_vrings[ri + 1][si]]
            cent = sum((pm.verts[k] for k in quad), Vector()) / 4.0
            if cent.y < -0.022 and cent.z < 1.696:
                pm.f(quad, [_planar_face_uv(pm.verts[k]) for k in quad])
            elif cent.z >= 1.668 or cent.y > 0.015:
                pm.f(quad, [
                    (hu0 + (hu1 - hu0) * (si / n_h), hv0 + (hv1 - hv0) * (ri / len(h_vrings))),
                    (hu0 + (hu1 - hu0) * ((si + 1) / n_h), hv0 + (hv1 - hv0) * (ri / len(h_vrings))),
                    (hu0 + (hu1 - hu0) * ((si + 1) / n_h), hv0 + (hv1 - hv0) * ((ri + 1) / len(h_vrings))),
                    (hu0 + (hu1 - hu0) * (si / n_h), hv0 + (hv1 - hv0) * ((ri + 1) / len(h_vrings))),
                ])
            else:
                pm.f(quad, [(su0, sv0), (su1, sv0), (su1, sv1), (su0, sv1)])
    c_top = pm.v((0, 0.0, 1.756))
    c_bot = pm.v((0, -0.008, 1.512))
    for si in range(n_h):
        sn = (si + 1) % n_h
        pm.f([c_top, h_vrings[-1][si], h_vrings[-1][sn]], [(0.5*(hu0+hu1), hv1), (hu0, hv0), (hu1, hv0)])
        pm.f([c_bot, h_vrings[0][sn], h_vrings[0][si]], [(0.5*(su0+su1), sv0), (su1, sv0), (su0, sv0)])

    # Seamless UV-mapped 3D PS2 nose wedge (uses EXACT planar face UV so nostrils & bridge match perfectly!)
    np_tip = Vector((0.0, -0.119, 1.588))
    np_top = Vector((0.0, -0.097, 1.628))
    np_l = Vector((0.017, -0.095, 1.586))
    np_r = Vector((-0.017, -0.095, 1.586))
    np_bot = Vector((0.0, -0.096, 1.578))
    v_tip, v_top, v_l, v_r, v_bot = pm.v(np_tip), pm.v(np_top), pm.v(np_l), pm.v(np_r), pm.v(np_bot)
    for tri in ((v_top, v_l, v_tip), (v_top, v_tip, v_r), (v_tip, v_l, v_bot), (v_tip, v_bot, v_r)):
        pm.f(tri, [_planar_face_uv(pm.verts[k]) for k in tri])

    # Clean tapered angled PS2 ears (NOT boxy rectangles!)
    eu0, ev0, eu1, ev1 = _rect_uv(RECT_EAR, pad=2.0)
    for s in (-1.0, 1.0):
        e_rings = [
            [(s * 0.075, -0.004, 1.586), (s * 0.088, 0.006, 1.586), (s * 0.086, 0.018, 1.594), (s * 0.074, 0.016, 1.592)],
            [(s * 0.078, -0.008, 1.618), (s * 0.094, 0.006, 1.618), (s * 0.092, 0.022, 1.620), (s * 0.076, 0.018, 1.618)],
            [(s * 0.076, -0.004, 1.638), (s * 0.090, 0.010, 1.640), (s * 0.086, 0.022, 1.636), (s * 0.075, 0.016, 1.634)],
        ]
        pm.add_loft(e_rings, RECT_EAR, cap_bot=True, cap_top=True, flip=(s < 0), pad=2.0)

    # 5. CHUNKY AUTHENTIC PS2 HAIR CAP (NO red seam bleed, NO bald crown, flat swept bangs!)
    hair_rings = [
        [(x * 1.07, y * 1.07 + 0.008, z + 0.004) for x, y, z in h_rings[3]],
        [(x * 1.11, y * 1.11 + 0.006, z + 0.006) for x, y, z in h_rings[4]],
        [(x * 1.13, y * 1.12 + 0.004, z + 0.009) for x, y, z in h_rings[5]],
        [(x * 1.14, y * 1.12 + 0.002, z + 0.011) for x, y, z in h_rings[6]],
        [(x * 1.10, y * 1.08, z + 0.010) for x, y, z in h_rings[7]],
    ]
    for ri, r in enumerate(hair_rings):
        for si in range(n_h):
            x, y, z = r[si]
            if y < -0.04 and ri == 0:
                z = 1.668 + (0.012 if abs(x) < 0.03 else 0.0)
            elif y < -0.05 and ri == 1:
                z = 1.678
            r[si] = (x, y, z)
    pm.add_loft(hair_rings, RECT_HAIR, cap_bot=False, cap_top=True, pad=6.0)

    # Natural layered diagonally-swept low-poly PS2 bangs hugging the forehead
    # (NOT a flat bowl-cut visor and NOT spiky devil cones!)
    bang_plates = [
        # (top_l, top_r, bot_r, bot_l) — slight taper + asymmetric sweep right above brows
        ((-0.088, -0.062, 1.698), (-0.056, -0.092, 1.702), (-0.064, -0.088, 1.656), (-0.089, -0.056, 1.648)),
        ((-0.060, -0.090, 1.704), (-0.022, -0.101, 1.706), (-0.036, -0.096, 1.662), (-0.060, -0.089, 1.668)),
        ((-0.026, -0.100, 1.708), (0.012, -0.101, 1.707), (-0.004, -0.098, 1.656), (-0.026, -0.097, 1.672)),
        ((0.008, -0.101, 1.708), (0.048, -0.095, 1.703), (0.036, -0.093, 1.660), (0.004, -0.099, 1.668)),
        ((0.042, -0.096, 1.704), (0.084, -0.066, 1.696), (0.076, -0.065, 1.652), (0.040, -0.092, 1.664)),
        # Tapered sideburns tucked neatly in front of ears
        ((-0.086, -0.062, 1.682), (-0.088, -0.012, 1.682), (-0.085, -0.008, 1.622), (-0.082, -0.036, 1.632)),
        ((0.088, -0.012, 1.682), (0.086, -0.062, 1.682), (0.082, -0.036, 1.632), (0.085, -0.008, 1.622)),
    ]
    head_c = Vector((0.0, 0.0, 1.65))
    for tl, tr, br, bl in bang_plates:
        f_q = [pm.v(tl), pm.v(tr), pm.v(br), pm.v(bl)]
        f_uv = [(hu0, hv1), (hu1, hv1), (hu1, hv0), (hu0, hv0)]
        f_n = (pm.verts[f_q[1]] - pm.verts[f_q[0]]).cross(pm.verts[f_q[2]] - pm.verts[f_q[0]])
        f_cen = sum((pm.verts[k] for k in f_q), Vector()) * 0.25
        if f_n.dot(f_cen - head_c) < 0:
            f_q.reverse()
            f_uv.reverse()
        pm.f(f_q, f_uv)
        b_q = [pm.v((p[0] * 0.93, p[1] + 0.014, p[2])) for p in (tl, bl, br, tr)]
        b_uv = [(hu0, hv1), (hu0, hv0), (hu1, hv0), (hu1, hv1)]
        b_n = (pm.verts[b_q[1]] - pm.verts[b_q[0]]).cross(pm.verts[b_q[2]] - pm.verts[b_q[0]])
        b_cen = sum((pm.verts[k] for k in b_q), Vector()) * 0.25
        if b_n.dot(b_cen - head_c) > 0:
            b_q.reverse()
            b_uv.reverse()
        pm.f(b_q, b_uv)

    # 6. PELVIS (plain navy tucked smoothly into shirt hem) + TRACK PANTS + SNEAKERS
    pu0, pv0, pu1, pv1 = _rect_uv(RECT_PANTS, pad=1.0)
    pelvis_rings = [
        pm.ring_xy(0.815, 0.158, 0.102, 12, cy=0.004, sq=0.04, phase=math.pi),
        pm.ring_xy(0.925, 0.165, 0.106, 12, cy=0.004, sq=0.04, phase=math.pi),
    ]
    p_vrings = [[pm.v(p) for p in r] for r in pelvis_rings]
    plain_nav_uv = [(pu0 + (pu1 - pu0) * 0.45, pv0 + (pv1 - pv0) * 0.35),
                    (pu0 + (pu1 - pu0) * 0.55, pv0 + (pv1 - pv0) * 0.35),
                    (pu0 + (pu1 - pu0) * 0.55, pv0 + (pv1 - pv0) * 0.55),
                    (pu0 + (pu1 - pu0) * 0.45, pv0 + (pv1 - pv0) * 0.55)]
    for si in range(12):
        sn = (si + 1) % 12
        pm.f([p_vrings[0][si], p_vrings[0][sn], p_vrings[1][sn], p_vrings[1][si]], plain_nav_uv)
    pc_bot = pm.v((0, 0.004, 0.810))
    for si in range(12):
        sn = (si + 1) % 12
        pm.f([pc_bot, p_vrings[0][sn], p_vrings[0][si]], plain_nav_uv[:3])
    for s in (1.0, -1.0):
        lx = s * 0.094
        leg_spec = [
            (0.115, 0.056, 0.060, 0.008),
            (0.285, 0.070, 0.076, 0.010),
            (0.495, 0.076, 0.082, -0.010),
            (0.695, 0.084, 0.092, -0.002),
            (0.895, 0.088, 0.098, 0.004),
        ]
        # Start ring phase at -Y front (0) so i/n=0.25 (+X outer Left) and i/n=0.75 (-X outer Right)!
        # EXACTLY aligns with double white stripes drawn at U=0.25 and U=0.75 in _paint_soft_pants_panel!
        l_rings = [pm.ring_xy(z, rx, ry, 12, cx=lx, cy=cy, phase=0.0) for z, rx, ry, cy in leg_spec]
        l_vrings = [[pm.v(p) for p in r] for r in l_rings]
        for ri in range(len(l_vrings) - 1):
            t0 = ri / (len(l_vrings) - 1)
            t1 = (ri + 1) / (len(l_vrings) - 1)
            va = pv0 + (pv1 - pv0) * t0
            vb = pv0 + (pv1 - pv0) * t1
            for si in range(12):
                sn = (si + 1) % 12
                # Only show double stripe on the OUTER leg face (Left: +X -> u~0.25; Right: -X -> u~0.75)!
                if s > 0:
                    # Map inner -X half slightly toward plain navy center (u=0.5)
                    ang_mid = (si + 0.5) * math.tau / 12
                    is_outer = math.sin(ang_mid) > 0.2
                else:
                    ang_mid = (si + 0.5) * math.tau / 12
                    is_outer = math.sin(ang_mid) < -0.2
                if is_outer:
                    ua = pu0 + (pu1 - pu0) * (si / 12)
                    ub = pu0 + (pu1 - pu0) * ((si + 1) / 12)
                else:
                    ua = pu0 + (pu1 - pu0) * 0.45
                    ub = pu0 + (pu1 - pu0) * 0.55
                pm.f([l_vrings[ri][si], l_vrings[ri][sn], l_vrings[ri + 1][sn], l_vrings[ri + 1][si]],
                     [(ua, va), (ub, va), (ub, vb), (ua, vb)])
        # Ankle cuff
        pm.add_loft([
            pm.ring_xy(0.090, 0.055, 0.059, 10, cx=lx, cy=0.008),
            pm.ring_xy(0.118, 0.058, 0.062, 10, cx=lx, cy=0.008),
        ], RECT_CUFF, cap_bot=True, cap_top=False, pad=1.0)

        # Chunky white PS2 sneaker facing -Y
        shoe_rings = [
            [(lx + 0.056 * math.sin(a), 0.02 - 0.114 * math.cos(a) - 0.056 * max(0, -math.cos(a)), 0.000) for a in (i * math.tau / 8 for i in range(8))],
            [(lx + 0.058 * math.sin(a), 0.02 - 0.116 * math.cos(a) - 0.056 * max(0, -math.cos(a)), 0.032) for a in (i * math.tau / 8 for i in range(8))],
            [(lx + 0.054 * math.sin(a), 0.02 - 0.100 * math.cos(a) - 0.038 * max(0, -math.cos(a)), 0.066) for a in (i * math.tau / 8 for i in range(8))],
            [(lx + 0.048 * math.sin(a), 0.015 - 0.064 * math.cos(a), 0.102) for a in (i * math.tau / 8 for i in range(8))],
        ]
        pm.add_loft(shoe_rings, RECT_SHOE_SIDE, cap_bot=True, cap_top=True, pad=1.0)

    # Build Blender mesh
    mesh = bpy.data.meshes.new("HUST_PS2_Mesh")
    mesh.from_pydata([tuple(v) for v in pm.verts], [], pm.faces)
    uv_layer = mesh.uv_layers.new(name="PS2_UV")
    for poly, uvs in zip(mesh.polygons, pm.uvs):
        poly.use_smooth = True
        for li, uv in zip(poly.loop_indices, uvs):
            uv_layer.data[li].uv = uv

    bm = bmesh.new()
    bm.from_mesh(mesh)
    loose = [v for v in bm.verts if not v.link_faces]
    if loose:
        bmesh.ops.delete(bm, geom=loose, context="VERTS")
    bmesh.ops.recalc_face_normals(bm, faces=list(bm.faces))
    # Ensure closed/open cylindrical arm & sleeve shells point radially OUTWARD from each arm axis
    # (skip cuff lip faces whose normal runs nearly parallel to the arm axis d_o)
    for f in bm.faces:
        c = f.calc_center_median()
        if abs(c.x) > 0.175 and 0.72 < c.z < 1.41:
            side = 1.0 if c.x > 0 else -1.0
            sh_o = Vector((side * 0.172, 0.006, 1.335))
            d_o = Vector((side * 0.72, 0.0, -0.69)).normalized()
            rel = c - sh_o
            if rel.dot(d_o) > 0.01:
                rad = rel - d_o * rel.dot(d_o)
                if rad.length > 0.005:
                    rad_dir = rad.normalized()
                    dot_r = f.normal.dot(rad_dir)
                    if abs(dot_r) > 0.35 and dot_r < 0:
                        f.normal_flip()
    for e in bm.edges:
        e.smooth = e.calc_face_angle(0.0) < math.radians(68)
    bm.to_mesh(mesh)
    bm.free()
    mesh.update()

    mat = bpy.data.materials.new("M_Protagonist_HUST")
    mat.use_nodes = True
    nodes, links = mat.node_tree.nodes, mat.node_tree.links
    bsdf = nodes.get("Principled BSDF")
    tex = nodes.new("ShaderNodeTexImage")
    tex.image = bpy.data.images.load(str(atlas_png))
    tex.image.pack()
    tex.interpolation = "Linear"
    tex.extension = "EXTEND"
    links.new(tex.outputs["Color"], bsdf.inputs["Base Color"])
    bsdf.inputs["Roughness"].default_value = 0.94
    bsdf.inputs["Specular IOR Level"].default_value = 0.06
    mesh.materials.append(mat)

    obj = bpy.data.objects.new("HUST_Student_PS2", mesh)
    bpy.context.collection.objects.link(obj)
    tris = sum(len(p.vertices) - 2 for p in mesh.polygons)
    print(f"[PS2-HUST] Built mesh: verts={len(mesh.vertices)}, faces={len(mesh.polygons)}, tris={tris}")
    return obj


# ==============================================================================
# 3. 22-BONE MIXAMO ARMATURE + CLEAN DETERMINISTIC PS2 SKINNING + RUN PREVIEW
# ==============================================================================
def make_ps2_rig():
    data = bpy.data.armatures.new("HUST_PS2_Arm")
    rig = bpy.data.objects.new("Char_Protagonist_VN", data)
    bpy.context.collection.objects.link(rig)
    bpy.context.view_layer.objects.active = rig
    bpy.ops.object.mode_set(mode="EDIT")
    eb = data.edit_bones

    def b(name, head, tail, parent=None):
        bn = eb.new(name)
        bn.head = Vector(head)
        bn.tail = Vector(tail)
        if parent:
            bn.parent = eb[parent]

    b("Hips", (0, 0, 0.90), (0, 0, 1.02))
    b("Spine", (0, 0, 1.02), (0, 0, 1.15), "Hips")
    b("Spine1", (0, 0, 1.15), (0, 0, 1.28), "Spine")
    b("Spine2", (0, 0, 1.28), (0, 0.004, 1.43), "Spine1")
    b("Neck", (0, 0.002, 1.43), (0, -0.006, 1.515), "Spine2")
    b("Head", (0, -0.006, 1.515), (0, -0.004, 1.745), "Neck")

    for s, n in ((1.0, "Left"), (-1.0, "Right")):
        sh = Vector((s * 0.172, 0.006, 1.335))
        dvec = Vector((s * 0.72, 0.0, -0.69)).normalized()
        el = sh + dvec * 0.31
        wr = sh + dvec * 0.55
        hd = sh + dvec * 0.72
        b(n + "Shoulder", (s * 0.038, 0.004, 1.382), sh, "Spine2")
        b(n + "Arm", sh, el, n + "Shoulder")
        b(n + "ForeArm", el, wr, n + "Arm")
        b(n + "Hand", wr, hd, n + "ForeArm")

        hx = s * 0.094
        b(n + "UpLeg", (hx, 0.002, 0.88), (hx, -0.010, 0.495), "Hips")
        b(n + "Leg", (hx, -0.010, 0.495), (hx, 0.008, 0.100), n + "UpLeg")
        b(n + "Foot", (hx, 0.008, 0.100), (hx, -0.100, 0.035), n + "Leg")
        b(n + "ToeBase", (hx, -0.100, 0.035), (hx, -0.165, 0.035), n + "Foot")

    bpy.ops.object.mode_set(mode="OBJECT")
    data.display_type = "STICK"
    return rig


def bind_ps2_weights(rig, body):
    bpy.ops.object.select_all(action="DESELECT")
    body.select_set(True)
    rig.select_set(True)
    bpy.context.view_layer.objects.active = rig
    bpy.ops.object.parent_set(type="ARMATURE_NAME")
    groups = body.vertex_groups
    for bn in rig.data.bones:
        groups.new(name=bn.name)

    def d_seg(p, a, b):
        ab = b - a
        t = max(0.0, min(1.0, (p - a).dot(ab) / max(1e-8, ab.length_squared)))
        return (p - (a + ab * t)).length

    bones = [(bn.name, bn.head_local.copy(), bn.tail_local.copy()) for bn in rig.data.bones]
    for v in body.data.vertices:
        p = v.co
        if p.z >= 1.522:
            groups["Head"].add([v.index], 1.0, "REPLACE")
            continue
        if p.z >= 1.448 and abs(p.x) < 0.078:
            t = max(0.0, min(1.0, (p.z - 1.448) / 0.074))
            groups["Neck"].add([v.index], 1.0 - t, "REPLACE")
            if t > 0.02:
                groups["Head"].add([v.index], t, "REPLACE")
            continue
        if p.z < 0.87 and abs(p.x) < 0.24:
            allowed = [bn for bn in bones if ("Leg" in bn[0] or "Foot" in bn[0] or "Toe" in bn[0] or bn[0] == "Hips") and (bn[0] == "Hips" or (bn[0].startswith("Left") == (p.x >= 0)))]
        elif abs(p.x) > 0.190 and p.z > 0.72:
            side = "Left" if p.x > 0 else "Right"
            allowed = [bn for bn in bones if bn[0].startswith(side) and any(k in bn[0] for k in ("Shoulder", "Arm", "ForeArm", "Hand"))]
        else:
            allowed = [bn for bn in bones if bn[0] in ("Hips", "Spine", "Spine1", "Spine2", "Neck", "LeftShoulder", "RightShoulder")]
        ranked = sorted(((d_seg(p, a, b), nm) for nm, a, b in allowed), key=lambda x: x[0])[:2]
        if len(ranked) == 1:
            groups[ranked[0][1]].add([v.index], 1.0, "REPLACE")
        else:
            d0, d1 = ranked[0][0] + 0.010, ranked[1][0] + 0.010
            w0, w1 = 1.0 / (d0 * d0), 1.0 / (d1 * d1)
            s = w0 + w1
            groups[ranked[0][1]].add([v.index], w0 / s, "REPLACE")
            groups[ranked[1][1]].add([v.index], w1 / s, "REPLACE")
    body.modifiers[0].use_deform_preserve_volume = False


def rest_pose(rig):
    if rig.animation_data:
        rig.animation_data.action = None
    for b in rig.pose.bones:
        b.matrix_basis = Matrix.Identity(4)
    bpy.context.view_layer.update()


def retarget_all_clips(rig, motion_path: Path) -> Dict[str, "bpy.types.Action"]:
    """Retarget all 5 full locomotion clips from UAL1_Standard.glb onto the PS2 rig."""
    if not motion_path or not motion_path.exists():
        raise FileNotFoundError(f"Motion library not found: {motion_path}")

    scene = bpy.context.scene
    before = set(bpy.data.objects)
    bpy.ops.import_scene.gltf(filepath=str(motion_path))
    imported = set(bpy.data.objects) - before
    src = next(o for o in imported if o.type == "ARMATURE")
    for o in imported:
        if o.type == "MESH":
            o.hide_set(True)

    # Arm rest angle matches build_hust_ps2_mesh's dvec = (s*0.72, 0, -0.69)
    arm_rest_rad = math.atan2(0.69, 0.72)
    mapping = {
        "Hips": "pelvis",
        "Spine": "spine_01",
        "Spine1": "spine_02",
        "Spine2": "spine_03",
        "Neck": "neck_01",
        "Head": "Head",
    }
    offsets = {}
    for s, side in ((1, "Left"), (-1, "Right")):
        for dst, src_n in (
            ("Shoulder", "clavicle"),
            ("Arm", "upperarm"),
            ("ForeArm", "lowerarm"),
            ("Hand", "hand"),
            ("UpLeg", "thigh"),
            ("Leg", "calf"),
            ("Foot", "foot"),
            ("ToeBase", "ball"),
        ):
            mapping[side + dst] = src_n + ("_l" if s == 1 else "_r")
            if dst in ("Arm", "ForeArm", "Hand"):
                offsets[side + dst] = Quaternion((0, 1, 0), -s * arm_rest_rad)

    rest = {b.name: b.matrix_local.to_quaternion() for b in rig.data.bones}
    srest = {b.name: (src.matrix_world @ b.matrix_local).to_quaternion().inverted() for b in src.data.bones}
    base = src.matrix_world @ src.data.bones["pelvis"].head_local
    hip_scale = rig.data.bones["Hips"].head_local.z / max(0.1, base.z)

    mesh_obj = next(o for o in rig.children if o.type == "MESH")
    soles = [v.index for v in mesh_obj.data.vertices if v.co.z < 0.025]

    actions: Dict[str, "bpy.types.Action"] = {}
    for name, take in CLIPS.items():
        if take not in bpy.data.actions:
            raise KeyError(f"Expected action '{take}' not found in {motion_path}")
        src.animation_data.action = bpy.data.actions[take]
        duration = round(src.animation_data.action.frame_range[1])
        rig.animation_data_create().action = None
        previous = {}
        for f in range(duration + 1):
            scene.frame_set(f)
            pose_q = {}
            for b in rig.pose.bones:
                key = b.name
                source = mapping[key]
                motion = (src.matrix_world @ src.pose.bones[source].matrix).to_quaternion() @ srest[source]
                # Keep short sleeves clear of ribs when arms lower
                if key.endswith(("Arm", "Hand")):
                    sign = 1 if key.startswith("Left") else -1
                    lift = {"Run": 0.11, "Jump": 0.24}.get(name, 0.18)
                    motion = Quaternion((0, 1, 0), -sign * lift) @ motion
                    if name == "Run":
                        swing = src.pose.bones["lowerarm_" + ("l" if sign > 0 else "r")].head
                        lead = max(0.0, min(1.0, 0.5 - 3.2 * (src.matrix_world @ swing).y))
                        pitch = (
                            (0.94 - 1.43 * lead)
                            if key.endswith(("LeftArm", "RightArm"))
                            else (-0.60 - 1.44 * lead)
                        )
                        side_aim = 0.36 * sign if key.endswith(("LeftArm", "RightArm")) else -0.065 * sign
                        aim = Vector((side_aim, math.sin(pitch), -math.cos(pitch))).normalized()
                        align = (motion @ Vector((sign, 0, 0))).rotation_difference(aim)
                        motion = Quaternion().slerp(align, 0.86) @ motion
                if name in ("Run", "Jump") and key.endswith("UpLeg"):
                    forward = -(motion @ Vector((0, 0, -1))).y
                    motion = Quaternion((1, 0, 0), max(0.0, forward - 0.72) * 0.85) @ motion
                if (
                    name in ("Run", "Jump")
                    and key.endswith(("Leg", "Foot", "ToeBase"))
                    and not key.endswith("UpLeg")
                ):
                    leg = "Left" if key.startswith("Left") else "Right"
                    upper = pose_q[leg + "UpLeg"] @ rest[leg + "UpLeg"].inverted()
                    lower_name = mapping[leg + "Leg"]
                    lower = (src.matrix_world @ src.pose.bones[lower_name].matrix).to_quaternion() @ srest[lower_name]
                    flex = (upper @ Vector((0, 0, -1))).angle(lower @ Vector((0, 0, -1)))
                    if flex > 1.53:
                        if name == "Jump":
                            axis = (lower @ Vector((0, 0, -1))).cross(upper @ Vector((0, 0, -1)))
                            if axis.length > 1e-6:
                                motion = Quaternion(axis.normalized(), flex - 1.53) @ motion
                        else:
                            motion = Quaternion((1, 0, 0), -(flex - 1.53) * 0.94) @ motion
                if name == "Jump" and key in ("Neck", "LeftFoot", "RightFoot", "LeftToeBase", "RightToeBase"):
                    parent_b = "Spine2" if key == "Neck" else ("LeftLeg" if key.startswith("Left") else "RightLeg")
                    inherit = pose_q[parent_b] @ rest[parent_b].inverted()
                    motion = motion.slerp(inherit, (0.55 if key == "Neck" else 0.35) * max(0.0, 1.0 - f / 4.0))

                pose_q[key] = motion @ offsets.get(key, Quaternion()) @ rest[key]
                if b.parent:
                    p = b.parent.name
                    local = rest[key].inverted() @ rest[p] @ pose_q[p].inverted() @ pose_q[key]
                else:
                    local = rest[key].inverted() @ pose_q[key]
                    dp = (src.matrix_world @ src.pose.bones[source].head - base) * hip_scale
                    b.location = rest[key].inverted() @ dp
                    b.keyframe_insert("location", frame=f, group=key)
                if key in previous and previous[key].dot(local) < 0:
                    local.negate()
                previous[key] = local.copy()
                b.rotation_quaternion = local
                b.keyframe_insert("rotation_quaternion", frame=f, group=key)

        act = rig.animation_data.action
        # Foot-plant floor correction: grounded clips stay on Z=0, airborne clips never sink below Z=0
        for f in range(duration + 1):
            scene.frame_set(f)
            points = mesh_obj.evaluated_get(bpy.context.evaluated_depsgraph_get()).data.vertices
            floor = min(points[i].co.z for i in soles)
            if floor < 0.0 or name in ("Idle", "Walk", "HitStumble"):
                hips = rig.pose.bones["Hips"]
                hips.location += rest["Hips"].inverted() @ Vector((0, 0, -floor))
                hips.keyframe_insert("location", frame=f, group="Hips")
        act.name = name
        act.use_fake_user = True
        actions[name] = act
        print(f"[PS2-HUST] Retargeted clip '{name}' <- '{take}' (frames 0..{duration})")

    for o in imported:
        bpy.data.objects.remove(o, do_unlink=True)
    for act in list(bpy.data.actions):
        if act not in actions.values():
            bpy.data.actions.remove(act, do_unlink=True)
    for coll in list(bpy.data.collections):
        if not coll.all_objects:
            bpy.data.collections.remove(coll)
    rest_pose(rig)
    return actions


def retarget_run_preview(rig, motion_path: Path):
    if not motion_path or not motion_path.exists():
        return None
    actions = retarget_all_clips(rig, motion_path)
    return actions.get("Run")


def export_unity(rig, body, actions: Dict[str, "bpy.types.Action"], atlas_png: Path):
    """Export single-material PS2 HUST protagonist FBX + atlas into UnityProject/."""
    repo_root = Path(__file__).resolve().parents[2]
    protag_root = repo_root / "UnityProject/Assets/Project/Hanoi/Protagonist"
    model_fbx = protag_root / "Models/Char_Protagonist_VN.fbx"
    tex_png = protag_root / "Textures/Char_Protagonist_HUST.png"
    model_fbx.parent.mkdir(parents=True, exist_ok=True)
    tex_png.parent.mkdir(parents=True, exist_ok=True)

    # Guarantee single material named M_Protagonist_HUST mapped to atlas_png
    assert len(body.data.materials) == 1, f"Expected 1 material, found {len(body.data.materials)}"
    body.data.materials[0].name = "M_Protagonist_HUST"
    for poly in body.data.polygons:
        poly.material_index = 0

    rest_pose(rig)
    ad = rig.animation_data_create()
    for tr in list(ad.nla_tracks):
        ad.nla_tracks.remove(tr)
    for name, act in actions.items():
        tr = ad.nla_tracks.new()
        tr.name = name
        tr.strips.new(name, 0, act)

    bpy.ops.object.select_all(action="DESELECT")
    body.select_set(True)
    rig.select_set(True)
    bpy.context.view_layer.objects.active = rig
    bpy.ops.export_scene.fbx(
        filepath=str(model_fbx),
        use_selection=True,
        object_types={"ARMATURE", "MESH"},
        axis_forward="-Z",
        axis_up="Y",
        apply_scale_options="FBX_SCALE_ALL",
        add_leaf_bones=False,
        bake_anim=True,
        bake_anim_use_nla_strips=True,
        bake_anim_use_all_actions=False,
        bake_anim_simplify_factor=0.12,
        mesh_smooth_type="FACE",
        path_mode="STRIP",
    )
    shutil.copyfile(atlas_png, tex_png)

    for tr in list(ad.nla_tracks):
        ad.nla_tracks.remove(tr)
    rest_pose(rig)
    print(f"[PS2-HUST] Exported Unity FBX: {model_fbx}")
    print(f"[PS2-HUST] Copied Unity atlas: {tex_png}")


def setup_ps2_studio(scene):
    scene.render.engine = "CYCLES"
    scene.render.fps = 30
    scene.cycles.samples = 32
    scene.cycles.use_denoising = True
    scene.cycles.use_adaptive_sampling = True
    prefs = bpy.context.preferences.addons["cycles"].preferences
    try:
        prefs.compute_device_type = "OPTIX"
        prefs.refresh_devices()
        for d in prefs.devices:
            d.use = d.type == "OPTIX"
        if any(d.use for d in prefs.devices):
            scene.cycles.device = "GPU"
    except Exception:
        pass
    world = bpy.data.worlds.new("PS2_Studio")
    scene.world = world
    world.use_nodes = True
    world.node_tree.nodes["Background"].inputs["Color"].default_value = (0.28, 0.30, 0.33, 1.0)
    world.node_tree.nodes["Background"].inputs["Strength"].default_value = 0.95
    scene.view_settings.view_transform = "Standard"
    scene.view_settings.exposure = -0.15

    for name, loc, eng, sz in (
        ("Key", (-2.4, -2.8, 3.2), 185, 2.2),
        ("Fill", (2.6, -1.8, 2.2), 62, 2.6),
        ("Rim", (1.2, 2.0, 2.8), 115, 2.0),
    ):
        ld = bpy.data.lights.new(name, "AREA")
        ld.energy = eng
        ld.size = sz
        lo = bpy.data.objects.new(name, ld)
        scene.collection.objects.link(lo)
        lo.location = loc
        lo.rotation_euler = (Vector((0, 0, 1.05)) - lo.location).to_track_quat("-Z", "Y").to_euler()

    cam_d = bpy.data.cameras.new("Cam")
    cam = bpy.data.objects.new("Cam", cam_d)
    scene.collection.objects.link(cam)
    scene.camera = cam
    return cam


def render_outputs(scene, cam, rig, body, out: Path):
    rig.animation_data.action = None
    for b in rig.pose.bones:
        b.matrix_basis = Matrix.Identity(4)
    bpy.context.view_layer.update()
    cam.data.type = "PERSP"
    cam.data.lens = 78.0
    target = Vector((0, 0, 1.535))
    cam.location = Vector((-0.52, -1.26, 1.61))
    cam.rotation_euler = (target - cam.location).to_track_quat("-Z", "Y").to_euler()
    scene.render.resolution_x, scene.render.resolution_y = 1024, 1024
    scene.render.filepath = str(out / "HUST_PS2_Portrait.png")
    bpy.ops.render.render(write_still=True)

    orig_mats = list(body.data.materials)
    clay = bpy.data.materials.new("ClayPS2")
    clay.use_nodes = True
    clay.node_tree.nodes["Principled BSDF"].inputs["Base Color"].default_value = (0.58, 0.60, 0.64, 1)
    clay.node_tree.nodes["Principled BSDF"].inputs["Roughness"].default_value = 0.85
    wmat = bpy.data.materials.new("WirePS2")
    wmat.use_nodes = True
    wmat.node_tree.nodes["Principled BSDF"].inputs["Base Color"].default_value = (0.04, 0.04, 0.05, 1)
    body.data.materials.clear()
    body.data.materials.append(clay)
    body.data.materials.append(wmat)
    wmod = body.modifiers.new("Wire", "WIREFRAME")
    wmod.use_replace = False
    wmod.thickness = 0.0022
    wmod.offset = 1.0
    wmod.material_offset = 1
    cam.data.type = "ORTHO"
    cam.data.ortho_scale = 1.94
    cam.location = Vector((0, -5.0, 0.90))
    cam.rotation_euler = (Vector((0, 0, 0.90)) - cam.location).to_track_quat("-Z", "Y").to_euler()
    scene.render.resolution_x, scene.render.resolution_y = 1024, 1320
    scene.render.filepath = str(out / "HUST_PS2_Wire.png")
    bpy.ops.render.render(write_still=True)
    body.modifiers.remove(wmod)
    body.data.materials.clear()
    for m in orig_mats:
        body.data.materials.append(m)

    floor = bpy.data.meshes.new("Floor")
    floor.from_pydata([(-40, -40, 0), (40, -40, 0), (40, 40, 0), (-40, 40, 0)], [], [(0, 1, 2, 3)])
    fm = bpy.data.materials.new("FG")
    fm.use_nodes = True
    fm.node_tree.nodes["Principled BSDF"].inputs["Base Color"].default_value = (0.34, 0.36, 0.40, 1)
    fm.node_tree.nodes["Principled BSDF"].inputs["Roughness"].default_value = 0.98
    floor.materials.append(fm)
    fo = bpy.data.objects.new("Floor", floor)
    scene.collection.objects.link(fo)

    snaps = []
    run_act = bpy.data.actions.get("Run")
    for label, ang, frame, x in (("Front", 0, None, -1.78), ("Back", 180, None, -0.32), ("Side", -90, None, 0.72), ("Run", -58, 23, 1.78)):
        if frame is not None and run_act:
            rig.animation_data.action = run_act
            scene.frame_set(frame)
        else:
            rig.animation_data.action = None
            for b in rig.pose.bones:
                b.matrix_basis = Matrix.Identity(4)
        bpy.context.view_layer.update()
        ev = body.evaluated_get(bpy.context.evaluated_depsgraph_get())
        sm = bpy.data.meshes.new_from_object(ev)
        so = bpy.data.objects.new(label, sm)
        scene.collection.objects.link(so)
        so.rotation_euler.z = math.radians(ang)
        bpy.context.view_layer.update()
        pts = [so.matrix_world @ v.co for v in sm.vertices]
        so.location.z = -min(p.z for p in pts)
        so.location.x = x - 0.5 * (min(p.x for p in pts) + max(p.x for p in pts))
        snaps.append((so, sm))
    body.hide_render = True
    cam.data.type = "ORTHO"
    cam.data.ortho_scale = 5.20
    cam.location = Vector((0, -7.0, 1.25))
    cam.rotation_euler = (Vector((0, 0, 0.89)) - cam.location).to_track_quat("-Z", "Y").to_euler()
    scene.render.resolution_x, scene.render.resolution_y = 2800, 1080
    scene.render.filepath = str(out / "HUST_PS2_Turnaround.png")
    bpy.ops.render.render(write_still=True)

    for so, sm in snaps:
        bpy.data.objects.remove(so, do_unlink=True)
        bpy.data.meshes.remove(sm, do_unlink=True)
    bpy.data.objects.remove(fo, do_unlink=True)
    body.hide_render = False
    rig.animation_data.action = None
    for b in rig.pose.bones:
        b.matrix_basis = Matrix.Identity(4)


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--out", type=Path, default=Path("art/HUST_PS2"))
    parser.add_argument("--face", type=Path, default=None)
    parser.add_argument("--atlas", type=Path, default=None)
    parser.add_argument("--motion", type=Path, default=_default_motion())
    parser.add_argument("--atlas-only", action="store_true")
    parser.add_argument("--render", action="store_true")
    parser.add_argument("--unity", action="store_true")
    args = parser.parse_args(sys.argv[sys.argv.index("--") + 1 :] if "--" in sys.argv else [])
    args.out = args.out.resolve()
    args.out.mkdir(parents=True, exist_ok=True)

    atlas_png = args.atlas.resolve() if args.atlas else (args.out / "HUST_PS2_Atlas.png")
    if args.atlas_only or not atlas_png.exists():
        build_ps2_atlas(atlas_png, args.face)
        print(f"[PS2-HUST] Built atlas: {atlas_png}")
    if args.atlas_only:
        return

    bpy.ops.wm.read_factory_settings(use_empty=True)
    scene = bpy.context.scene
    scene.render.fps = 30
    body = build_hust_ps2_mesh(atlas_png)
    rig = make_ps2_rig()
    bind_ps2_weights(rig, body)
    actions = retarget_all_clips(rig, args.motion)
    if args.unity:
        export_unity(rig, body, actions, atlas_png)
    cam = setup_ps2_studio(scene)
    bpy.ops.wm.save_as_mainfile(filepath=str(args.out / "HUST_Student_PS2.blend"), compress=True)
    if args.render:
        render_outputs(scene, cam, rig, body, args.out)
    print(f"[PS2-HUST] Saved {args.out / 'HUST_Student_PS2.blend'}")


if __name__ == "__main__":
    main()
