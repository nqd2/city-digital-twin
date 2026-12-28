#!/usr/bin/env python3
"""
Generates clean T-pose low-poly PS2-style Vietnamese humanoid .obj meshes + 256x256 hand-painted
PS2 textures + Vietnamese accessories (nón lá, mũ bảo hiểm, khẩu trang, balo) into:
  scripts/assets/ps2_objs/

These .obj files feed directly into `scripts/assets/ps2_obj_to_rigged_fbx.py` (Blender 5.3)
which builds a 22-bone Mixamo Armature, binds Automatic Weights, retargets Mixamo mocap clips
via `ps2-story-shorts/scripts/rig.py`, and exports Unity-ready FBXs.

Coordinate convention (OBJ Y-up, meters, T-pose facing +Z so Blender OBJ import lands facing -Y, Z-up):
  X = left/right (character left = +X, right = -X)
  Y = height [0.0 .. H]
  Z = front/back (+Z = front/face)
"""

from __future__ import annotations

import math
from pathlib import Path
from typing import Dict, List, Tuple

import numpy as np
from PIL import Image, ImageDraw, ImageFilter

REPO_ROOT = Path(__file__).resolve().parents[2]
OUT_DIR = REPO_ROOT / "scripts" / "assets" / "ps2_objs"


class ObjBuilder:
    def __init__(self, name: str):
        self.name = name
        self.verts: List[Tuple[float, float, float]] = []
        self.uvs: List[Tuple[float, float]] = []
        self.faces: List[List[Tuple[int, int]]] = []  # list of [(vi, uvi), ...] (1-based)

    def add_v(self, x: float, y: float, z: float) -> int:
        self.verts.append((x, y, z))
        return len(self.verts)

    def add_uv(self, u: float, v: float) -> int:
        self.uvs.append((u, v))
        return len(self.uvs)

    def add_loft(
        self,
        rings: List[Tuple[float, float, float, float, float]],  # (cx, cy, cz, rx, rz)
        axis: str,  # 'y' (vertical rings) or 'x' (arm rings along X)
        sides: int,
        uv_rect: Tuple[float, float, float, float],
        cap_start: bool = True,
        cap_end: bool = True,
    ):
        """Builds a smooth segmented low-poly limb/torso tube with clean joint edge loops."""
        u0, v0, u1, v1 = uv_rect
        ring_v: List[List[int]] = []
        ring_uv: List[List[int]] = []
        n_rings = len(rings)

        for ri, (cx, cy, cz, ra, rb) in enumerate(rings):
            tv = v0 + (v1 - v0) * (ri / max(1, n_rings - 1))
            vs = []
            uvs = []
            for si in range(sides):
                ang = si * math.tau / sides
                ca, sa = math.cos(ang), math.sin(ang)
                if axis == "y":
                    vx, vy, vz = cx + ca * ra, cy, cz + sa * rb
                else:  # arm extending along X; ra = radius Y, rb = radius Z
                    vx, vy, vz = cx, cy + ca * ra, cz + sa * rb
                vs.append(self.add_v(vx, vy, vz))
                tu = u0 + (u1 - u0) * (si / sides)
                uvs.append(self.add_uv(tu, tv))
            # seam UV
            uvs.append(self.add_uv(u1, tv))
            ring_v.append(vs)
            ring_uv.append(uvs)

        for ri in range(n_rings - 1):
            for si in range(sides):
                sn = (si + 1) % sides
                a = (ring_v[ri][si], ring_uv[ri][si])
                b = (ring_v[ri][sn], ring_uv[ri][si + 1])
                c = (ring_v[ri + 1][sn], ring_uv[ri + 1][si + 1])
                d = (ring_v[ri + 1][si], ring_uv[ri + 1][si])
                if axis == "y":
                    self.faces.append([a, d, c, b])
                else:
                    # Ensure outward winding for both +X and -X arms
                    if rings[-1][0] >= rings[0][0]:
                        self.faces.append([a, b, c, d])
                    else:
                        self.faces.append([a, d, c, b])

        if cap_start:
            cx, cy, cz, _, _ = rings[0]
            cv = self.add_v(cx, cy, cz)
            cuv = self.add_uv(0.5 * (u0 + u1), v0)
            for si in range(sides):
                sn = (si + 1) % sides
                p1 = (ring_v[0][si], ring_uv[0][si])
                p2 = (ring_v[0][sn], ring_uv[0][si + 1])
                if axis == "y" or rings[-1][0] < rings[0][0]:
                    self.faces.append([(cv, cuv), p1, p2])
                else:
                    self.faces.append([(cv, cuv), p2, p1])

        if cap_end:
            cx, cy, cz, _, _ = rings[-1]
            cv = self.add_v(cx, cy, cz)
            cuv = self.add_uv(0.5 * (u0 + u1), v1)
            for si in range(sides):
                sn = (si + 1) % sides
                p1 = (ring_v[-1][si], ring_uv[-1][si])
                p2 = (ring_v[-1][sn], ring_uv[-1][si + 1])
                if axis == "y" or rings[-1][0] < rings[0][0]:
                    self.faces.append([(cv, cuv), p2, p1])
                else:
                    self.faces.append([(cv, cuv), p1, p2])

    def add_sphere(
        self,
        cx: float, cy: float, cz: float,
        rx: float, ry: float, rz: float,
        stacks: int, slices: int,
        uv_rect: Tuple[float, float, float, float],
    ):
        rings = []
        for i in range(1, stacks):
            phi = -math.pi * 0.5 + math.pi * (i / stacks)
            y = cy + math.sin(phi) * ry
            c = math.cos(phi)
            rings.append((cx, y, cz, rx * c, rz * c))
        self.add_loft(rings, axis="y", sides=slices, uv_rect=uv_rect, cap_start=True, cap_end=True)

    def add_box(
        self,
        x0: float, x1: float,
        y0: float, y1: float,
        z0: float, z1: float,
        uv_rect: Tuple[float, float, float, float],
    ):
        u0, v0, u1, v1 = uv_rect
        vs = [
            self.add_v(x0, y0, z1),  # 0 front-left-bot
            self.add_v(x1, y0, z1),  # 1 front-right-bot
            self.add_v(x1, y1, z1),  # 2 front-right-top
            self.add_v(x0, y1, z1),  # 3 front-left-top
            self.add_v(x0, y0, z0),  # 4 back-left-bot
            self.add_v(x1, y0, z0),  # 5 back-right-bot
            self.add_v(x1, y1, z0),  # 6 back-right-top
            self.add_v(x0, y1, z0),  # 7 back-left-top
        ]
        uvs = [self.add_uv(u0, v0), self.add_uv(u1, v0), self.add_uv(u1, v1), self.add_uv(u0, v1)]
        quads = [
            (0, 1, 2, 3), (5, 4, 7, 6), (4, 0, 3, 7),
            (1, 5, 6, 2), (3, 2, 6, 7), (4, 5, 1, 0),
        ]
        for a, b, c, d in quads:
            self.faces.append([(vs[a], uvs[0]), (vs[b], uvs[1]), (vs[c], uvs[2]), (vs[d], uvs[3])])

    def write(self, obj_path: Path, tex_filename: str):
        mtl_path = obj_path.with_suffix(".mtl")
        mtl_name = mtl_path.name
        mat_name = f"Mat_{self.name}"
        mtl_path.write_text(
            f"newmtl {mat_name}\n"
            f"Ka 0.2 0.2 0.2\n"
            f"Kd 1.0 1.0 1.0\n"
            f"Ks 0.0 0.0 0.0\n"
            f"d 1.0\n"
            f"map_Kd {tex_filename}\n",
            encoding="utf-8",
        )
        lines = [f"# PS2 Low-Poly OBJ: {self.name}", f"mtllib {mtl_name}", f"o {self.name}", f"usemtl {mat_name}", "s 1"]
        for x, y, z in self.verts:
            lines.append(f"v {x:.5f} {y:.5f} {z:.5f}")
        for u, v in self.uvs:
            lines.append(f"vt {u:.5f} {v:.5f}")
        for f in self.faces:
            lines.append("f " + " ".join(f"{vi}/{uvi}" for vi, uvi in f))
        obj_path.write_text("\n".join(lines) + "\n", encoding="utf-8")
        print(f"[PS2-OBJ] Wrote {obj_path.name} (verts={len(self.verts)}, faces={len(self.faces)})")


def paint_ps2_character_texture(
    out_path: Path,
    skin_rgb: Tuple[int, int, int],
    shirt_rgb: Tuple[int, int, int],
    shirt_accent_rgb: Tuple[int, int, int],
    pants_rgb: Tuple[int, int, int],
    shoe_rgb: Tuple[int, int, int],
    hat_rgb: Tuple[int, int, int],
    hat_trim_rgb: Tuple[int, int, int],
    hair_rgb: Tuple[int, int, int],
    has_mask: bool = False,
    stripe_pants: bool = False,
    seed: int = 100,
):
    """
    256x256 PS2 GTA-San-Andreas-style hand-painted UV atlas:
      Top-left  [0..128, 0..128]   (UV v=0.5..1.0, u=0.0..0.5): Shirt / Jacket with collar, folds, pocket/stripes
      Top-right [128..256, 0..128] (UV v=0.5..1.0, u=0.5..1.0): Face + hair + optional surgical mask
      Bot-left  [0..128, 128..256] (UV v=0.0..0.5, u=0.0..0.5): Trousers + belt + shoes
      Bot-right [128..256, 128..256] (UV v=0.0..0.5, u=0.5..1.0): Hat (nón lá / helmet / kepi) + skin hands
    """
    sz = 256
    img = Image.new("RGB", (sz, sz), shirt_rgb)
    d = ImageDraw.Draw(img)

    # 1. Shirt / Jacket (PIL y=0..128, x=0..128 -> UV u=[0..0.5], v=[0.5..1.0])
    d.rectangle([0, 0, 127, 127], fill=shirt_rgb)
    # Shoulder/sleeve accent stripe & front zipper/placket + PS2 painted shadow folds
    d.rectangle([0, 0, 127, 24], fill=shirt_accent_rgb)
    d.rectangle([58, 10, 68, 127], fill=tuple(max(0, c - 36) for c in shirt_rgb))
    d.rectangle([20, 48, 46, 72], fill=tuple(max(0, c - 22) for c in shirt_rgb), outline=shirt_accent_rgb, width=2)
    d.rectangle([82, 48, 108, 72], fill=tuple(max(0, c - 22) for c in shirt_rgb), outline=shirt_accent_rgb, width=2)
    for fy in (36, 68, 96, 114):
        d.line([4, fy, 124, fy + 4], fill=tuple(max(0, c - 24) for c in shirt_rgb), width=3)

    # 2. Head / Face / Hair (PIL y=0..128, x=128..256 -> UV u=[0.5..1.0], v=[0.5..1.0])
    # Sphere u wraps around: center front (+Z) sits around u=0.625 (x=160) in our loft
    d.rectangle([128, 0, 255, 127], fill=skin_rgb)
    # Hair cap top & back
    d.rectangle([128, 0, 255, 42], fill=hair_rgb)
    d.rectangle([196, 20, 255, 92], fill=hair_rgb)
    # Simple PS2 painted eyes, brows, nose shadow, mouth around front x=142..182
    for ex in (148, 168):
        d.rectangle([ex, 52, ex + 8, 56], fill=(32, 26, 24))  # brow
        d.rectangle([ex + 1, 60, ex + 7, 66], fill=(242, 240, 236))  # sclera
        d.rectangle([ex + 3, 61, ex + 6, 65], fill=(28, 22, 18))  # pupil
    if has_mask:
        d.rectangle([140, 72, 186, 104], fill=(208, 232, 242), outline=(146, 178, 194), width=2)
    else:
        d.line([158, 70, 158, 82], fill=tuple(max(0, c - 28) for c in skin_rgb), width=2)
        d.line([152, 92, 168, 92], fill=(166, 98, 90), width=3)

    # 3. Pants + Belt + Shoes (PIL y=128..256, x=0..128 -> UV u=[0..0.5], v=[0..0.5])
    d.rectangle([0, 128, 127, 255], fill=pants_rgb)
    # Belt at top (v near 0.5 -> PIL y=128..142)
    d.rectangle([0, 128, 127, 142], fill=(42, 34, 28))
    d.rectangle([54, 130, 74, 140], fill=(198, 176, 86))  # buckle
    if stripe_pants:
        d.rectangle([28, 142, 36, 224], fill=(198, 34, 30))
        d.rectangle([92, 142, 100, 224], fill=(198, 34, 30))
    # Shoes at bottom (v near 0.0 -> PIL y=224..255)
    d.rectangle([0, 222, 127, 255], fill=shoe_rgb)
    d.rectangle([0, 246, 127, 255], fill=(212, 210, 204))  # sole

    # 4. Hat / Helmet + Skin hands (PIL y=128..256, x=128..256 -> UV u=[0.5..1.0], v=[0..0.5])
    # Left half (x=128..192) = Hat/Helmet; Right half (x=192..256) = Hands skin
    d.rectangle([128, 128, 191, 255], fill=hat_rgb)
    d.rectangle([128, 228, 191, 246], fill=hat_trim_rgb)
    for hy in range(138, 228, 10):
        d.line([128, hy, 191, hy], fill=tuple(max(0, c - 18) for c in hat_rgb), width=1)
    d.rectangle([192, 128, 255, 255], fill=skin_rgb)

    # Subtle PS2 painterly grain
    rng = np.random.default_rng(seed)
    arr = np.asarray(img, dtype=np.float32)
    noise = rng.normal(0.0, 5.5, arr.shape).astype(np.float32)
    arr = np.clip(arr + noise, 0, 255).astype(np.uint8)
    Image.fromarray(arr, mode="RGB").filter(ImageFilter.SMOOTH_MORE).save(out_path)


def build_humanoid_obj(
    name: str,
    height: float,
    slim: bool,
    hat_kind: str,  # "helmet", "non_la", "kepi"
    tex_path: Path,
):
    """Builds a clean anatomical T-pose humanoid OBJ ready for 22-bone Blender Auto-Rig."""
    ob = ObjBuilder(name)
    s = height / 1.72
    w_k = 0.88 if slim else 1.0

    uv_shirt = (0.02, 0.52, 0.48, 0.98)
    uv_head = (0.52, 0.52, 0.98, 0.98)
    uv_pants = (0.02, 0.14, 0.48, 0.48)
    uv_shoe = (0.02, 0.01, 0.48, 0.12)
    uv_hat = (0.52, 0.02, 0.73, 0.48)
    uv_hand = (0.77, 0.02, 0.98, 0.48)

    # Torso + pelvis (y = 0.86 .. 1.44)
    torso_rings = [
        (0.0, 0.84 * s, 0.0, 0.155 * w_k * s, 0.110 * w_k * s),
        (0.0, 0.96 * s, 0.0, 0.165 * w_k * s, 0.115 * w_k * s),
        (0.0, 1.12 * s, 0.0, 0.148 * w_k * s, 0.105 * w_k * s),
        (0.0, 1.28 * s, 0.0, 0.175 * w_k * s, 0.118 * w_k * s),
        (0.0, 1.42 * s, 0.0, 0.195 * w_k * s, 0.105 * w_k * s),
        (0.0, 1.47 * s, 0.0, 0.068 * s, 0.064 * s),
    ]
    ob.add_loft(torso_rings, axis="y", sides=10, uv_rect=uv_shirt)

    # Neck + Head (y = 1.46 .. 1.72)
    neck_rings = [
        (0.0, 1.45 * s, 0.0, 0.058 * s, 0.056 * s),
        (0.0, 1.53 * s, 0.0, 0.054 * s, 0.054 * s),
    ]
    ob.add_loft(neck_rings, axis="y", sides=8, uv_rect=uv_hand, cap_start=False, cap_end=False)
    ob.add_sphere(0.0, 1.63 * s, 0.01 * s, 0.095 * s, 0.112 * s, 0.105 * s, stacks=6, slices=10, uv_rect=uv_head)

    # Arms in clean T-pose (x = +-0.18 .. +-0.76, y = 1.38*s)
    arm_y = 1.37 * s
    for side in (-1.0, 1.0):
        # Upper + forearm sleeves (shirt UV)
        arm_rings = [
            (side * 0.16 * w_k * s, arm_y, 0.0, 0.062 * s, 0.058 * s),
            (side * 0.30 * s,       arm_y, 0.0, 0.054 * s, 0.052 * s),
            (side * 0.44 * s,       arm_y, 0.0, 0.048 * s, 0.046 * s),  # elbow
            (side * 0.56 * s,       arm_y, 0.0, 0.042 * s, 0.040 * s),
            (side * 0.65 * s,       arm_y, 0.0, 0.036 * s, 0.034 * s),  # wrist
        ]
        ob.add_loft(arm_rings, axis="x", sides=8, uv_rect=uv_shirt)
        # Hand (skin UV)
        hand_rings = [
            (side * 0.65 * s, arm_y, 0.0, 0.034 * s, 0.038 * s),
            (side * 0.72 * s, arm_y, 0.0, 0.030 * s, 0.042 * s),
            (side * 0.78 * s, arm_y, 0.0, 0.020 * s, 0.030 * s),
        ]
        ob.add_loft(hand_rings, axis="x", sides=6, uv_rect=uv_hand)

    # Legs (y = 0.07 .. 0.90) + Shoes (y = 0.0 .. 0.09)
    hip_x = 0.092 * w_k * s
    for side in (-1.0, 1.0):
        lx = side * hip_x
        leg_rings = [
            (lx, 0.08 * s, 0.0, 0.046 * s, 0.048 * s),  # ankle
            (lx, 0.28 * s, 0.0, 0.058 * s, 0.060 * s),  # calf
            (lx, 0.48 * s, 0.0, 0.062 * s, 0.064 * s),  # knee
            (lx, 0.68 * s, 0.0, 0.078 * w_k * s, 0.080 * w_k * s),  # thigh
            (lx, 0.89 * s, 0.0, 0.084 * w_k * s, 0.086 * w_k * s),  # hip
        ]
        ob.add_loft(leg_rings, axis="y", sides=8, uv_rect=uv_pants)
        # Shoe facing +Z
        ob.add_box(lx - 0.048 * s, lx + 0.048 * s, 0.0, 0.085 * s, -0.065 * s, 0.165 * s, uv_shoe)

    # Headgear (modeled as part of the head crown so Automatic Weights bind it 100% to Head bone)
    if hat_kind == "non_la":
        # Iconic Vietnamese conical leaf hat (nón lá)
        hat_rings = [
            (0.0, 1.67 * s, 0.01 * s, 0.235 * s, 0.235 * s),
            (0.0, 1.76 * s, 0.01 * s, 0.125 * s, 0.125 * s),
            (0.0, 1.85 * s, 0.01 * s, 0.015 * s, 0.015 * s),
        ]
        ob.add_loft(hat_rings, axis="y", sides=12, uv_rect=uv_hat)
    elif hat_kind == "helmet":
        # Vietnamese half-shell motorbike helmet + front visor brim
        ob.add_sphere(0.0, 1.665 * s, 0.005 * s, 0.120 * s, 0.105 * s, 0.130 * s, stacks=5, slices=10, uv_rect=uv_hat)
        ob.add_box(-0.085 * s, 0.085 * s, 1.66 * s, 1.69 * s, 0.09 * s, 0.175 * s, uv_hat)
    elif hat_kind == "kepi":
        # Vietnamese traffic police kepi cap + front glossy peak
        kepi_rings = [
            (0.0, 1.70 * s, 0.01 * s, 0.102 * s, 0.112 * s),
            (0.0, 1.76 * s, 0.01 * s, 0.128 * s, 0.138 * s),
            (0.0, 1.78 * s, 0.01 * s, 0.115 * s, 0.125 * s),
        ]
        ob.add_loft(kepi_rings, axis="y", sides=10, uv_rect=uv_hat)
        ob.add_box(-0.08 * s, 0.08 * s, 1.69 * s, 1.715 * s, 0.09 * s, 0.18 * s, uv_shoe)

    ob.write(OUT_DIR / f"{name}.obj", tex_path.name)


def build_accessory_objs():
    """Builds reusable standalone Vietnamese accessories (.obj) mounted on localized Tripo PS2 characters."""
    # 1. Nón lá (origin at inner crown resting on head)
    tex_acc = OUT_DIR / "acc_vn_props.png"
    img = Image.new("RGB", (256, 256), (218, 194, 134))
    d = ImageDraw.Draw(img)
    # Left half: woven palm leaf (nón lá); top-right: helmet; bot-right: backpack/mask
    for y in range(0, 256, 6):
        d.line([0, y, 127, y], fill=(196, 170, 110), width=2)
    d.rectangle([128, 0, 255, 127], fill=(24, 148, 72))    # Grab-green helmet
    d.rectangle([128, 108, 255, 127], fill=(235, 238, 240))
    d.rectangle([128, 128, 191, 255], fill=(204, 228, 242))  # Medical mask
    d.rectangle([192, 128, 255, 255], fill=(42, 54, 78))     # Navy backpack
    img.save(tex_acc)

    non = ObjBuilder("acc_non_la")
    non.add_loft([(0, -0.02, 0, 0.24, 0.24), (0, 0.08, 0, 0.12, 0.12), (0, 0.17, 0, 0.014, 0.014)], "y", 12, (0.02, 0.02, 0.48, 0.98))
    non.write(OUT_DIR / "acc_non_la.obj", tex_acc.name)

    hlm = ObjBuilder("acc_helmet")
    hlm.add_sphere(0.0, 0.03, 0.0, 0.122, 0.102, 0.132, 5, 10, (0.52, 0.52, 0.98, 0.98))
    hlm.add_box(-0.085, 0.085, 0.01, 0.04, 0.08, 0.17, (0.52, 0.52, 0.98, 0.98))
    hlm.write(OUT_DIR / "acc_helmet.obj", tex_acc.name)

    msk = ObjBuilder("acc_mask")
    msk.add_box(-0.068, 0.068, -0.06, 0.015, 0.085, 0.112, (0.52, 0.02, 0.73, 0.48))
    msk.write(OUT_DIR / "acc_mask.obj", tex_acc.name)

    bag = ObjBuilder("acc_backpack")
    bag.add_box(-0.15, 0.15, -0.22, 0.18, -0.24, -0.08, (0.77, 0.02, 0.98, 0.48))
    bag.write(OUT_DIR / "acc_backpack.obj", tex_acc.name)


def main():
    OUT_DIR.mkdir(parents=True, exist_ok=True)

    # 1. Tài xế xe ôm công nghệ (Grab/Be green jacket + yellow shoulder stripe + helmet + mask)
    t1 = OUT_DIR / "vn_xe_om.png"
    paint_ps2_character_texture(
        t1, skin_rgb=(218, 178, 146), shirt_rgb=(22, 142, 68), shirt_accent_rgb=(242, 206, 48),
        pants_rgb=(36, 42, 54), shoe_rgb=(34, 34, 38), hat_rgb=(24, 148, 72), hat_trim_rgb=(242, 244, 246),
        hair_rgb=(26, 22, 20), has_mask=True, seed=301,
    )
    build_humanoid_obj("vn_xe_om", height=1.70, slim=False, hat_kind="helmet", tex_path=t1)

    # 2. Cô bán hàng / người đi chợ đội nón lá
    t2 = OUT_DIR / "vn_non_la.png"
    paint_ps2_character_texture(
        t2, skin_rgb=(226, 188, 158), shirt_rgb=(176, 82, 114), shirt_accent_rgb=(214, 142, 166),
        pants_rgb=(30, 30, 34), shoe_rgb=(62, 46, 36), hat_rgb=(218, 194, 134), hat_trim_rgb=(186, 154, 96),
        hair_rgb=(28, 22, 18), has_mask=False, seed=302,
    )
    build_humanoid_obj("vn_non_la", height=1.60, slim=True, hat_kind="non_la", tex_path=t2)

    # 3. Chiến sĩ CSGT (cảnh sát giao thông áo vàng + quần vàng sọc đỏ + mũ kê-pi)
    t3 = OUT_DIR / "vn_csgt.png"
    paint_ps2_character_texture(
        t3, skin_rgb=(216, 176, 144), shirt_rgb=(216, 176, 68), shirt_accent_rgb=(188, 32, 28),
        pants_rgb=(196, 156, 56), shoe_rgb=(26, 26, 28), hat_rgb=(212, 172, 64), hat_trim_rgb=(188, 32, 28),
        hair_rgb=(24, 22, 20), has_mask=False, stripe_pants=True, seed=303,
    )
    build_humanoid_obj("vn_csgt", height=1.75, slim=False, hat_kind="kepi", tex_path=t3)

    build_accessory_objs()
    print("[PS2-OBJ] Done generating 3 Vietnamese humanoid OBJs + 4 accessory OBJs.")


if __name__ == "__main__":
    main()
