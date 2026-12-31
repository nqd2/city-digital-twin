#!/usr/bin/env python3
"""
Blender 5.3 headless generator for Hanoi LibraryV2 (30 hero Vietnamese shophouse FBXs + library.json).
Run with:
  blender --background --python scripts/assets/build_hanoi_library_v2.py

Coordinate convention (matches legacy library.json -> Unity FBX import):
  Blender space: X = frontage [-2..+2], -Y = street/front, +Y = lot depth [0..D], +Z = up.
  Exported with axis_forward='-Z', axis_up='Y' so Unity receives:
    X = frontage, +Y = up, +Z = street/front (FacadeDir), -Z = lot depth.
"""

from __future__ import annotations

import json
import math
import random
from pathlib import Path
from typing import Dict, List, Tuple

import bpy
import bmesh
from mathutils import Matrix, Vector

REPO_ROOT = Path(__file__).resolve().parents[2]
LIB_V2_DIR = REPO_ROOT / "UnityProject" / "Assets" / "Project" / "Hanoi" / "Library"
MODELS_DIR = LIB_V2_DIR / "Models"
MANIFEST_PATH = LIB_V2_DIR / "library.json"

MAT_NAMES = [
    "M_V2_Plaster",
    "M_V2_Signage",
    "M_V2_Awning",
    "M_V2_MetalTrim",
    "M_V2_Glass",
    "M_V2_Roof",
    "M_V2_Interior",
]
MAT_IDX = {name: i for i, name in enumerate(MAT_NAMES)}

# Authentic Hanoi weathered shophouse wall palettes (sRGB)
WALL_PALETTES = [
    (0.88, 0.78, 0.50),  # Hanoi ochre yellow
    (0.90, 0.87, 0.80),  # Warm weathered cream
    (0.70, 0.80, 0.75),  # Faded sage mint
    (0.84, 0.69, 0.60),  # Dusty peach / terracotta plaster
    (0.76, 0.77, 0.74),  # Concrete off-white
    (0.83, 0.66, 0.44),  # Colonial mustard
    (0.68, 0.74, 0.80),  # Pale blue-grey
    (0.86, 0.82, 0.72),  # Sandstone beige
    (0.74, 0.70, 0.64),  # Warm stone grey
    (0.89, 0.76, 0.66),  # Apricot cream
]

# 10 distinct Vietnamese shophouse archetypes
ARCHETYPES = [
    # (code, floors, ground_kind, upper_kind, has_awning, has_blade_sign, roof_kind, wall_color_idx)
    ("Colonial",    3, "wood_door",   "shutter_balcony", False, False, "gable_tile",   0),
    ("PhoShop",     4, "open_shop",   "balcony_rail",    True,  True,  "terrace_tank", 1),
    ("ModernLam",   5, "glass_shop",  "modern_fins",     False, True,  "terrace_shed", 4),
    ("TigerCage",   4, "roller_half", "tiger_cage",      True,  False, "terrace_tank", 2),
    ("RollerStore", 3, "roller_shut", "recess_balcony",  True,  True,  "terrace_shed", 3),
    ("Pharmacy",    4, "glass_shop",  "double_win_hood", True,  True,  "terrace_tank", 6),
    ("CafeBrick",   3, "open_shop",   "balcony_rail",    True,  False, "gable_tile",   5),
    ("OldTwoFlr",   2, "fold_gate",   "shutter_balcony", True,  False, "gable_tile",   0),
    ("CornerMix",   4, "open_shop",   "tiger_cage",      True,  True,  "terrace_tank", 7),
    ("MiniOffice",  5, "glass_shop",  "modern_fins",     False, True,  "terrace_shed", 8),
]

DEPTH_BUCKETS = [
    ("D09", 9.0),
    ("D12", 12.0),
    ("D16", 16.0),
]

# Exposed side distribution across the 10 archetypes per depth bucket
EXPOSED_BY_ARCH = ["", "", "", "", "L", "R", "", "L", "LR", "R"]


def ensure_materials() -> List[bpy.types.Material]:
    mats = []
    for name in MAT_NAMES:
        mat = bpy.data.materials.get(name) or bpy.data.materials.new(name=name)
        mat.use_nodes = True
        mats.append(mat)
    return mats


def sign_uv_horizontal(idx: int) -> Tuple[float, float, float, float]:
    """Returns (u0, v0, u1, v1) in Blender UV space (bottom-left origin) for horizontal sign 0..15."""
    idx = idx % 16
    col = idx % 2
    row_top = idx // 2  # 0..7 from top in PIL (height 192px each, total 2048px)
    u0 = col * 0.5 + 0.003
    u1 = (col + 1) * 0.5 - 0.003
    v1 = 1.0 - (row_top * 192.0) / 2048.0 - 0.002
    v0 = 1.0 - ((row_top + 1) * 192.0) / 2048.0 + 0.002
    return (u0, v0, u1, v1)


def sign_uv_vertical(idx: int) -> Tuple[float, float, float, float]:
    """Returns (u0, v0, u1, v1) for vertical blade sign 0..7 (bottom 512px strip)."""
    idx = idx % 8
    u0 = idx * 0.125 + 0.003
    u1 = (idx + 1) * 0.125 - 0.003
    v0 = 0.003
    v1 = 512.0 / 2048.0 - 0.003
    return (u0, v0, u1, v1)


def awning_uv(idx: int) -> Tuple[float, float, float, float]:
    """Returns (u0, v0, u1, v1) in 2x3 awning atlas."""
    idx = idx % 6
    col = idx % 2
    row_top = idx // 2
    u0 = col * 0.5 + 0.005
    u1 = (col + 1) * 0.5 - 0.005
    v1 = 1.0 - row_top / 3.0 - 0.005
    v0 = 1.0 - (row_top + 1) / 3.0 + 0.005
    return (u0, v0, u1, v1)


def interior_uv(idx: int) -> Tuple[float, float, float, float]:
    idx = idx % 4
    col = idx % 2
    row_top = idx // 2
    u0 = col * 0.5 + 0.008
    u1 = (col + 1) * 0.5 - 0.008
    v1 = 1.0 - row_top * 0.5 - 0.008
    v0 = 1.0 - (row_top + 1) * 0.5 + 0.008
    return (u0, v0, u1, v1)


class MeshBuilder:
    """Bmesh helper with metric box UV mapping, explicit UV rects, and vertex color tinting."""

    def __init__(self):
        self.bm = bmesh.new()
        self.uv_layer = self.bm.loops.layers.uv.new("UVMap")
        self.col_layer = self.bm.loops.layers.color.new("Color")

    def add_box(
        self,
        x0: float, x1: float,
        y0: float, y1: float,
        z0: float, z1: float,
        mat_name: str,
        color: Tuple[float, float, float, float] = (1.0, 1.0, 1.0, 1.0),
        uv_scale: float = 0.35,
        front_uv_rect: Tuple[float, float, float, float] = None,
        side_uv_rect: Tuple[float, float, float, float] = None,
        ground_ao: bool = False,
    ):
        if x1 <= x0 + 1e-4 or y1 <= y0 + 1e-4 or z1 <= z0 + 1e-4:
            return
        mat_i = MAT_IDX[mat_name]
        v = [
            self.bm.verts.new((x0, y0, z0)),  # 0 front-left-bot
            self.bm.verts.new((x1, y0, z0)),  # 1 front-right-bot
            self.bm.verts.new((x1, y1, z0)),  # 2 back-right-bot
            self.bm.verts.new((x0, y1, z0)),  # 3 back-left-bot
            self.bm.verts.new((x0, y0, z1)),  # 4 front-left-top
            self.bm.verts.new((x1, y0, z1)),  # 5 front-right-top
            self.bm.verts.new((x1, y1, z1)),  # 6 back-right-top
            self.bm.verts.new((x0, y1, z1)),  # 7 back-left-top
        ]
        # Outward CCW faces
        face_defs = [
            ((0, 1, 5, 4), "front", x1 - x0, z1 - z0),  # -Y (facing street)
            ((2, 3, 7, 6), "back",  x1 - x0, z1 - z0),  # +Y
            ((3, 0, 4, 7), "left",  y1 - y0, z1 - z0),  # -X
            ((1, 2, 6, 5), "right", y1 - y0, z1 - z0),  # +X
            ((4, 5, 6, 7), "top",   x1 - x0, y1 - y0),  # +Z
            ((3, 2, 1, 0), "bot",   x1 - x0, y1 - y0),  # -Z
        ]
        for idxs, tag, fw, fh in face_defs:
            try:
                f = self.bm.faces.new([v[k] for k in idxs])
            except ValueError:
                continue
            f.material_index = mat_i
            rect = None
            if tag == "front" and front_uv_rect is not None:
                rect = front_uv_rect
            elif tag in ("left", "right") and side_uv_rect is not None:
                rect = side_uv_rect

            if rect is not None:
                u0, v0, u1, v1 = rect
                uvs = [(u0, v0), (u1, v0), (u1, v1), (u0, v1)]
            else:
                uvs = [(0.0, 0.0), (fw * uv_scale, 0.0), (fw * uv_scale, fh * uv_scale), (0.0, fh * uv_scale)]

            for lp, uv in zip(f.loops, uvs):
                lp[self.uv_layer].uv = uv
                c = color
                if ground_ao:
                    z_vert = lp.vert.co.z
                    if z_vert < 1.3:
                        ao = 0.78 + 0.22 * max(0.0, z_vert / 1.3)
                        c = (color[0] * ao, color[1] * ao, color[2] * ao, color[3])
                lp[self.col_layer] = c

    def add_sloped_quad_prism(
        self,
        x0: float, x1: float,
        y_back: float, z_back: float,
        y_front: float, z_front: float,
        thickness: float,
        mat_name: str,
        uv_rect: Tuple[float, float, float, float],
        color: Tuple[float, float, float, float] = (1.0, 1.0, 1.0, 1.0),
    ):
        mat_i = MAT_IDX[mat_name]
        t = thickness
        v = [
            self.bm.verts.new((x0, y_front, z_front - t)),
            self.bm.verts.new((x1, y_front, z_front - t)),
            self.bm.verts.new((x1, y_back,  z_back - t)),
            self.bm.verts.new((x0, y_back,  z_back - t)),
            self.bm.verts.new((x0, y_front, z_front)),
            self.bm.verts.new((x1, y_front, z_front)),
            self.bm.verts.new((x1, y_back,  z_back)),
            self.bm.verts.new((x0, y_back,  z_back)),
        ]
        u0, v0, u1, v1 = uv_rect
        uvs = [(u0, v0), (u1, v0), (u1, v1), (u0, v1)]
        for idxs in [(4, 5, 6, 7), (3, 2, 1, 0), (0, 1, 5, 4), (2, 3, 7, 6), (3, 0, 4, 7), (1, 2, 6, 5)]:
            try:
                f = self.bm.faces.new([v[k] for k in idxs])
            except ValueError:
                continue
            f.material_index = mat_i
            for lp, uv in zip(f.loops, uvs):
                lp[self.uv_layer].uv = uv
                lp[self.col_layer] = color

    def add_cylinder_z(
        self,
        cx: float, cy: float, z0: float, z1: float,
        radius: float, sides: int,
        mat_name: str,
        color: Tuple[float, float, float, float] = (0.82, 0.85, 0.88, 1.0),
    ):
        mat_i = MAT_IDX[mat_name]
        bot = []
        top = []
        for i in range(sides):
            a = i * math.tau / sides
            px = cx + math.cos(a) * radius
            py = cy + math.sin(a) * radius
            bot.append(self.bm.verts.new((px, py, z0)))
            top.append(self.bm.verts.new((px, py, z1)))
        for i in range(sides):
            nxt = (i + 1) % sides
            f = self.bm.faces.new([bot[i], bot[nxt], top[nxt], top[i]])
            f.material_index = mat_i
            for lp in f.loops:
                lp[self.uv_layer].uv = (i / sides, 0.0 if lp.vert.co.z == z0 else 1.0)
                lp[self.col_layer] = color
        for ring in (top, list(reversed(bot))):
            f = self.bm.faces.new(ring)
            f.material_index = mat_i
            for lp in f.loops:
                lp[self.uv_layer].uv = (0.5, 0.5)
                lp[self.col_layer] = color

    def add_gable_roof(
        self,
        x0: float, x1: float,
        y0: float, y1: float,
        z_eave: float, ridge_h: float,
        mat_roof: str, mat_gable: str,
        wall_col: Tuple[float, float, float, float],
        roof_col: Tuple[float, float, float, float],
    ):
        ym = 0.5 * (y0 + y1)
        z_top = z_eave + ridge_h
        # Front and back sloped planes (ridge parallel to street X axis)
        self.add_sloped_quad_prism(
            x0 - 0.10, x1 + 0.10,
            ym, z_top, y0 - 0.35, z_eave,
            0.10, mat_roof, (0.0, 0.0, 2.0, 2.5), roof_col,
        )
        self.add_sloped_quad_prism(
            x0 - 0.10, x1 + 0.10,
            y1 + 0.25, z_eave, ym, z_top,
            0.10, mat_roof, (0.0, 0.0, 2.0, 2.5), roof_col,
        )
        # Side gable triangles
        mat_g = MAT_IDX[mat_gable]
        for gx, flip in ((x0, False), (x1, True)):
            va = self.bm.verts.new((gx, y0, z_eave))
            vb = self.bm.verts.new((gx, y1, z_eave))
            vc = self.bm.verts.new((gx, ym, z_top))
            verts = [va, vc, vb] if flip else [va, vb, vc]
            f = self.bm.faces.new(verts)
            f.material_index = mat_g
            for lp in f.loops:
                lp[self.uv_layer].uv = (lp.vert.co.y * 0.25, lp.vert.co.z * 0.25)
                lp[self.col_layer] = wall_col

    def to_object(self, name: str, mats: List[bpy.types.Material]) -> bpy.types.Object:
        bmesh.ops.recalc_face_normals(self.bm, faces=self.bm.faces)
        mesh = bpy.data.meshes.new(name)
        self.bm.to_mesh(mesh)
        self.bm.free()
        for m in mats:
            mesh.materials.append(m)
        obj = bpy.data.objects.new(name, mesh)
        bpy.context.collection.objects.link(obj)
        return obj


def build_shophouse_lod(
    lod: int,
    frontage: float,
    depth: float,
    floors: int,
    ground_kind: str,
    upper_kind: str,
    has_awning: bool,
    has_blade_sign: bool,
    roof_kind: str,
    exposed: str,
    wall_rgb: Tuple[float, float, float],
    seed: int,
    mats: List[bpy.types.Material],
    name: str,
) -> Tuple[bpy.types.Object, float, float]:
    rng = random.Random(seed)
    mb = MeshBuilder()

    hw = frontage * 0.5  # 2.0m
    gf_h = 3.75
    uf_h = 3.25
    roof_z = gf_h + (floors - 1) * uf_h

    # Subtle per-variant hue/value jitter
    j = rng.uniform(0.92, 1.06)
    wall_col = (min(1.0, wall_rgb[0] * j), min(1.0, wall_rgb[1] * j), min(1.0, wall_rgb[2] * j), 1.0)
    trim_col = (min(1.0, wall_col[0] * 1.08), min(1.0, wall_col[1] * 1.08), min(1.0, wall_col[2] * 1.08), 1.0)
    plinth_col = (0.42, 0.42, 0.44, 1.0)
    metal_dark = (0.20, 0.22, 0.25, 1.0)
    metal_light = (0.76, 0.78, 0.80, 1.0)
    wood_shutter = (0.16, 0.36, 0.24, 1.0)
    glass_col = (0.14, 0.20, 0.26, 1.0)
    roof_col = (0.76, 0.34, 0.24, 1.0) if roof_kind == "gable_tile" else (0.34, 0.44, 0.54, 1.0)

    sign_h_idx = seed % 16
    sign_v_idx = (seed // 3) % 8
    awn_idx = seed % 6
    int_idx = seed % 4

    # LOD2: ultra-light solid silhouette box + roof
    if lod == 2:
        mb.add_box(-hw, hw, 0.0, depth, -0.3, roof_z, "M_V2_Plaster", wall_col, ground_ao=True)
        mb.add_box(-hw, hw, 0.0, depth, roof_z, roof_z + 0.8, "M_V2_Roof", roof_col)
        return mb.to_object(name, mats), roof_z, roof_z + 0.8

    # ---------- MAIN MASSING ----------
    # Ground plinth below 0.0 so uneven terrain never shows gaps
    mb.add_box(-hw, hw, -0.05, depth, -0.35, 0.16, "M_V2_MetalTrim", plinth_col, uv_scale=0.5)

    # Core structural volume behind recessed facade (y = 0.35..depth)
    mb.add_box(-hw, hw, 0.35, depth, 0.16, roof_z, "M_V2_Plaster", wall_col, ground_ao=True)

    # ---------- GROUND FLOOR (z = 0.16 .. gf_h) ----------
    # Left & right structural pilasters framing storefront (y = 0.0..0.35)
    pil_w = 0.32
    mb.add_box(-hw, -hw + pil_w, 0.0, 0.35, 0.16, gf_h, "M_V2_Plaster", trim_col, ground_ao=True)
    mb.add_box(hw - pil_w, hw,   0.0, 0.35, 0.16, gf_h, "M_V2_Plaster", trim_col, ground_ao=True)
    # Transom beam above shop opening
    door_top = 2.85
    mb.add_box(-hw + pil_w, hw - pil_w, 0.0, 0.35, door_top, gf_h, "M_V2_Plaster", trim_col)
    # Sidewalk entry step
    mb.add_box(-hw + 0.05, hw - 0.05, -0.22, 0.35, 0.0, 0.18, "M_V2_MetalTrim", (0.58, 0.56, 0.54, 1.0))

    sx0, sx1 = -hw + pil_w, hw - pil_w
    if ground_kind == "open_shop":
        mb.add_box(sx0, sx1, 0.28, 0.36, 0.18, door_top, "M_V2_Interior", (1.0, 1.0, 1.0, 1.0), front_uv_rect=interior_uv(int_idx))
        # Rolled-up shutter box at top of opening
        mb.add_box(sx0, sx1, 0.04, 0.30, door_top - 0.24, door_top, "M_V2_MetalTrim", metal_light)
    elif ground_kind == "glass_shop":
        mb.add_box(sx0 + 0.06, sx1 - 0.06, 0.24, 0.35, 0.22, door_top - 0.06, "M_V2_Glass", glass_col)
        # Aluminum mullions
        mb.add_box(sx0, sx0 + 0.07, 0.18, 0.35, 0.18, door_top, "M_V2_MetalTrim", metal_dark)
        mb.add_box(sx1 - 0.07, sx1, 0.18, 0.35, 0.18, door_top, "M_V2_MetalTrim", metal_dark)
        mb.add_box(-0.04, 0.04, 0.18, 0.35, 0.18, door_top, "M_V2_MetalTrim", metal_dark)
        mb.add_box(sx0, sx1, 0.18, 0.35, 2.20, 2.28, "M_V2_MetalTrim", metal_dark)
    elif ground_kind == "roller_half":
        mb.add_box(sx0, sx1, 0.28, 0.36, 0.18, 1.85, "M_V2_Interior", (1.0, 1.0, 1.0, 1.0), front_uv_rect=interior_uv(int_idx))
        mb.add_box(sx0, sx1, 0.16, 0.28, 1.75, door_top, "M_V2_MetalTrim", (0.64, 0.68, 0.72, 1.0), uv_scale=1.2)
    elif ground_kind == "wood_door":
        mb.add_box(sx0, sx1, 0.20, 0.35, 0.18, door_top, "M_V2_Plaster", (0.36, 0.24, 0.15, 1.0))
        mb.add_box(sx0 + 0.35, -0.10, 0.16, 0.22, 1.15, 2.45, "M_V2_Glass", glass_col)
        mb.add_box(0.10, sx1 - 0.35, 0.16, 0.22, 1.15, 2.45, "M_V2_Glass", glass_col)
    else:  # roller_shut or fold_gate
        shutter_c = (0.58, 0.62, 0.66, 1.0) if ground_kind == "roller_shut" else (0.22, 0.32, 0.30, 1.0)
        mb.add_box(sx0, sx1, 0.18, 0.35, 0.18, door_top, "M_V2_MetalTrim", shutter_c, uv_scale=1.2)
        if lod == 0:
            for k in range(5):
                zx = sx0 + (sx1 - sx0) * (k + 0.5) / 5.0
                mb.add_box(zx - 0.025, zx + 0.025, 0.13, 0.19, 0.18, door_top, "M_V2_MetalTrim", metal_dark)

    # ---------- 3D VIETNAMESE HORIZONTAL SIGNBOARD BOX ----------
    sign_z0, sign_z1 = 2.92, 3.72
    mb.add_box(
        -hw + 0.08, hw - 0.08,
        -0.20, 0.02,
        sign_z0, sign_z1,
        "M_V2_Signage",
        (1.0, 1.0, 1.0, 1.0),
        front_uv_rect=sign_uv_horizontal(sign_h_idx),
    )

    # ---------- 3D RETRACTABLE STRIPED / CORRUGATED AWNING ----------
    # Stays >= 2.42m above ground and <= 0.92m projection so sidewalk walking corridor stays clear
    if has_awning:
        proj = 0.88 if lod == 0 else 0.78
        mb.add_sloped_quad_prism(
            -hw + 0.06, hw - 0.06,
            -0.02, 2.86,
            -proj, 2.44,
            0.05,
            "M_V2_Awning",
            awning_uv(awn_idx),
            (1.0, 1.0, 1.0, 1.0),
        )
        # Hanging front valance flap
        mb.add_box(-hw + 0.06, hw - 0.06, -proj - 0.02, -proj + 0.02, 2.26, 2.44, "M_V2_Awning", (1.0, 1.0, 1.0, 1.0), front_uv_rect=awning_uv(awn_idx))
        if lod == 0:
            # Diagonal iron awning support struts
            for sx in (-hw + 0.14, hw - 0.14):
                mb.add_box(sx - 0.025, sx + 0.025, -proj + 0.06, 0.0, 2.42, 2.47, "M_V2_MetalTrim", metal_dark)

    # ---------- 3D VERTICAL BLADE SIGN (PROJECTING) ----------
    if has_blade_sign and floors >= 3:
        side_x = hw - 0.18 if (seed % 2 == 0) else -hw + 0.06
        bx0, bx1 = side_x, side_x + 0.12
        bz0, bz1 = 3.85, 5.25
        by0, by1 = -0.78, -0.08
        mb.add_box(bx0, bx1, by0, by1, bz0, bz1, "M_V2_Signage", (1.0, 1.0, 1.0, 1.0), side_uv_rect=sign_uv_vertical(sign_v_idx))
        if lod == 0:
            mb.add_box(bx0 + 0.03, bx1 - 0.03, -0.08, 0.02, bz0 + 0.15, bz0 + 0.21, "M_V2_MetalTrim", metal_dark)
            mb.add_box(bx0 + 0.03, bx1 - 0.03, -0.08, 0.02, bz1 - 0.21, bz1 - 0.15, "M_V2_MetalTrim", metal_dark)

    # ---------- UPPER FLOORS (lvl = 1 .. floors-1) ----------
    for lvl in range(1, floors):
        z0 = gf_h + (lvl - 1) * uf_h
        z1 = z0 + uf_h

        # Floor cornice / slab edge
        mb.add_box(-hw - 0.04, hw + 0.04, -0.14, 0.36, z0 - 0.06, z0 + 0.12, "M_V2_Plaster", trim_col)

        if upper_kind in ("balcony_rail", "shutter_balcony", "tiger_cage"):
            # Cantilevered balcony slab
            bal_proj = 0.72
            mb.add_box(-hw + 0.04, hw - 0.04, -bal_proj, 0.36, z0, z0 + 0.14, "M_V2_Plaster", trim_col)
            # Side cheeks
            mb.add_box(-hw, -hw + 0.18, 0.0, 0.36, z0, z1, "M_V2_Plaster", wall_col)
            mb.add_box(hw - 0.18, hw,   0.0, 0.36, z0, z1, "M_V2_Plaster", wall_col)

            # Balcony door + flanking window on recessed facade wall (y = 0.26..0.36)
            win_mat = "M_V2_Plaster" if upper_kind == "shutter_balcony" else "M_V2_Glass"
            win_c = wood_shutter if upper_kind == "shutter_balcony" else glass_col
            mb.add_box(-1.35, -0.15, 0.24, 0.36, z0 + 0.14, z0 + 2.38, win_mat, win_c)
            mb.add_box(0.15, 1.35,   0.24, 0.36, z0 + 0.92, z0 + 2.38, win_mat, win_c)
            # Window frame + sill
            mb.add_box(-1.42, 1.42, 0.16, 0.36, z0 + 2.38, z0 + 2.50, "M_V2_Plaster", trim_col)
            mb.add_box(0.08, 1.42,  0.16, 0.36, z0 + 0.84, z0 + 0.92, "M_V2_Plaster", trim_col)

            # Balcony railing (z0+0.14 .. z0+1.05)
            rail_h = z0 + 1.05
            mb.add_box(-hw + 0.08, hw - 0.08, -bal_proj, -bal_proj + 0.06, rail_h - 0.05, rail_h, "M_V2_MetalTrim", metal_dark)
            if lod == 0:
                bars = 11
                for bi in range(bars):
                    bx = -hw + 0.14 + (frontage - 0.28) * bi / (bars - 1)
                    mb.add_box(bx - 0.018, bx + 0.018, -bal_proj + 0.01, -bal_proj + 0.05, z0 + 0.14, rail_h, "M_V2_MetalTrim", metal_dark)
                # Side railing rails
                for rx in (-hw + 0.08, hw - 0.12):
                    mb.add_box(rx, rx + 0.04, -bal_proj, 0.0, rail_h - 0.05, rail_h, "M_V2_MetalTrim", metal_dark)
            else:
                mb.add_box(-hw + 0.08, hw - 0.08, -bal_proj, -bal_proj + 0.06, z0 + 0.14, rail_h, "M_V2_Plaster", trim_col)

            # Hanoi iconic "chuồng cọp" (upper iron security cage)
            if upper_kind == "tiger_cage":
                mb.add_box(-hw + 0.08, hw - 0.08, -bal_proj, -bal_proj + 0.06, z1 - 0.16, z1 - 0.10, "M_V2_MetalTrim", metal_dark)
                if lod == 0:
                    for bi in range(9):
                        bx = -hw + 0.14 + (frontage - 0.28) * bi / 8.0
                        mb.add_box(bx - 0.015, bx + 0.015, -bal_proj + 0.01, -bal_proj + 0.05, rail_h, z1 - 0.12, "M_V2_MetalTrim", metal_dark)
                    for hz in (z0 + 1.65, z0 + 2.25):
                        mb.add_box(-hw + 0.08, hw - 0.08, -bal_proj, -bal_proj + 0.05, hz, hz + 0.035, "M_V2_MetalTrim", metal_dark)
        elif upper_kind == "modern_fins":
            # Full-width recessed glass ribbon + vertical architectural sun-shading fins
            mb.add_box(-hw + 0.18, hw - 0.18, 0.22, 0.36, z0 + 0.35, z1 - 0.25, "M_V2_Glass", glass_col)
            mb.add_box(-hw, hw, -0.04, 0.36, z0, z0 + 0.38, "M_V2_Plaster", trim_col)
            mb.add_box(-hw, hw, -0.04, 0.36, z1 - 0.25, z1, "M_V2_Plaster", trim_col)
            fin_count = 6 if lod == 0 else 3
            for fi in range(fin_count):
                fx = -hw + 0.12 + (frontage - 0.24) * fi / (fin_count - 1)
                mb.add_box(fx - 0.04, fx + 0.04, -0.26, 0.24, z0 + 0.12, z1 - 0.04, "M_V2_MetalTrim", metal_dark)
        else:
            # Punched double windows with projecting rain hoods (ô văng) & sills
            mb.add_box(-hw, hw, 0.02, 0.36, z0, z0 + 0.90, "M_V2_Plaster", wall_col)
            mb.add_box(-hw, hw, 0.02, 0.36, z0 + 2.35, z1, "M_V2_Plaster", wall_col)
            mb.add_box(-hw, -1.45, 0.02, 0.36, z0 + 0.90, z0 + 2.35, "M_V2_Plaster", wall_col)
            mb.add_box(-0.22, 0.22, 0.02, 0.36, z0 + 0.90, z0 + 2.35, "M_V2_Plaster", wall_col)
            mb.add_box(1.45, hw, 0.02, 0.36, z0 + 0.90, z0 + 2.35, "M_V2_Plaster", wall_col)
            # Recessed glass windows
            mb.add_box(-1.45, -0.22, 0.22, 0.36, z0 + 0.92, z0 + 2.34, "M_V2_Glass", glass_col)
            mb.add_box(0.22, 1.45,   0.22, 0.36, z0 + 0.92, z0 + 2.34, "M_V2_Glass", glass_col)
            # Projecting rain hood (ô văng) + sill
            mb.add_box(-1.58, 1.58, -0.34, 0.04, z0 + 2.36, z0 + 2.50, "M_V2_Plaster", trim_col)
            mb.add_box(-1.50, 1.50, -0.10, 0.04, z0 + 0.82, z0 + 0.92, "M_V2_Plaster", trim_col)

        # Wall-mounted AC outdoor condenser unit on LOD0 (very authentic Hanoi detail!)
        if lod == 0 and ((seed + lvl) % 2 == 0):
            ac_x = hw - 0.72 if (lvl % 2 == 1) else -hw + 0.16
            mb.add_box(ac_x, ac_x + 0.56, -0.36, -0.02, z0 + 0.32, z0 + 0.76, "M_V2_MetalTrim", (0.86, 0.86, 0.83, 1.0))

        # Exposed side-wall windows for corner houses (L / R / LR)
        if lod <= 1 and exposed:
            win_ys = [y for y in (2.2, 5.2, 8.2, 11.2) if y + 1.1 < depth - 0.6]
            for wy in win_ys:
                if "L" in exposed:
                    mb.add_box(-hw - 0.04, -hw + 0.04, wy, wy + 1.10, z0 + 0.95, z0 + 2.20, "M_V2_Glass", glass_col)
                    mb.add_box(-hw - 0.20, -hw + 0.02, wy - 0.08, wy + 1.18, z0 + 2.20, z0 + 2.30, "M_V2_Plaster", trim_col)
                if "R" in exposed:
                    mb.add_box(hw - 0.04, hw + 0.04, wy, wy + 1.10, z0 + 0.95, z0 + 2.20, "M_V2_Glass", glass_col)
                    mb.add_box(hw - 0.02, hw + 0.20, wy - 0.08, wy + 1.18, z0 + 2.20, z0 + 2.30, "M_V2_Plaster", trim_col)

    # ---------- ROOFTOP ----------
    total_h = roof_z
    if roof_kind == "gable_tile":
        ridge_h = 1.95
        mb.add_gable_roof(-hw, hw, 0.0, depth, roof_z, ridge_h, "M_V2_Roof", "M_V2_Plaster", wall_col, roof_col)
        total_h = roof_z + ridge_h
    else:
        # Rooftop parapet + slab
        parapet_h = 0.85
        mb.add_box(-hw, hw, 0.0, depth, roof_z, roof_z + 0.14, "M_V2_Roof", (0.52, 0.52, 0.50, 1.0))
        mb.add_box(-hw, hw, -0.04, 0.20, roof_z, roof_z + parapet_h, "M_V2_Plaster", trim_col)
        mb.add_box(-hw, hw, depth - 0.20, depth, roof_z, roof_z + parapet_h, "M_V2_Plaster", wall_col)
        mb.add_box(-hw, -hw + 0.18, 0.20, depth - 0.20, roof_z, roof_z + parapet_h, "M_V2_Plaster", wall_col)
        mb.add_box(hw - 0.18, hw,   0.20, depth - 0.20, roof_z, roof_z + parapet_h, "M_V2_Plaster", wall_col)

        # Rooftop stair house ("tum")
        tum_y0 = depth * 0.35
        tum_y1 = min(depth - 0.4, tum_y0 + 3.4)
        tum_h = 2.45
        mb.add_box(-hw + 0.25, hw - 0.25, tum_y0, tum_y1, roof_z + 0.14, roof_z + tum_h, "M_V2_Plaster", wall_col)

        if roof_kind == "terrace_shed":
            # Sloped corrugated metal heat-shield roof over terrace
            mb.add_sloped_quad_prism(
                -hw + 0.08, hw - 0.08,
                tum_y1 + 0.2, roof_z + tum_h + 0.35,
                0.15, roof_z + tum_h - 0.15,
                0.08, "M_V2_Roof", (0.0, 0.0, 2.0, 3.0), (0.32, 0.46, 0.58, 1.0),
            )
            if lod == 0:
                for px in (-hw + 0.22, hw - 0.22):
                    mb.add_box(px - 0.04, px + 0.04, 0.25, 0.33, roof_z + 0.14, roof_z + tum_h - 0.15, "M_V2_MetalTrim", metal_dark)
            total_h = roof_z + tum_h + 0.45
        else:
            # Iconic stainless steel rooftop water tank (téc nước Sơn Hà)
            mb.add_box(-hw + 0.22, hw - 0.22, tum_y0 - 0.08, tum_y1 + 0.08, roof_z + tum_h, roof_z + tum_h + 0.14, "M_V2_Roof", (0.50, 0.50, 0.50, 1.0))
            if lod <= 1:
                tx = 0.75 if (seed % 2 == 0) else -0.75
                ty = 0.5 * (tum_y0 + tum_y1)
                mb.add_cylinder_z(tx, ty, roof_z + tum_h + 0.25, roof_z + tum_h + 1.55, 0.46, 10 if lod == 0 else 6, "M_V2_MetalTrim", (0.82, 0.85, 0.89, 1.0))
            total_h = roof_z + tum_h + 1.60

    return mb.to_object(name, mats), roof_z, total_h


def main():
    MODELS_DIR.mkdir(parents=True, exist_ok=True)
    variants_meta = []

    for d_code, depth in DEPTH_BUCKETS:
        for arch_idx, (code, floors, g_kind, u_kind, has_awn, has_blade, r_kind, col_idx) in enumerate(ARCHETYPES):
            exposed = EXPOSED_BY_ARCH[arch_idx]
            exp_tag = exposed if exposed else "C"
            var_id = f"V2_{d_code}_{exp_tag}_{arch_idx:02d}_{code}"
            seed = 5000 + int(depth) * 100 + arch_idx * 17

            bpy.ops.wm.read_factory_settings(use_empty=True)
            mats = ensure_materials()

            root = bpy.data.objects.new(var_id, None)
            bpy.context.collection.objects.link(root)

            roof_z_val = 0.0
            total_h_val = 0.0
            tris = []
            for lod in (0, 1, 2):
                obj, rz, th = build_shophouse_lod(
                    lod=lod,
                    frontage=4.0,
                    depth=depth,
                    floors=floors,
                    ground_kind=g_kind,
                    upper_kind=u_kind,
                    has_awning=has_awn,
                    has_blade_sign=has_blade,
                    roof_kind=r_kind,
                    exposed=exposed,
                    wall_rgb=WALL_PALETTES[col_idx],
                    seed=seed,
                    mats=mats,
                    name=f"{var_id}_LOD{lod}",
                )
                obj.parent = root
                if lod == 0:
                    roof_z_val = rz
                    total_h_val = th
                tri_count = sum(len(p.vertices) - 2 for p in obj.data.polygons)
                tris.append(tri_count)

            fbx_out = MODELS_DIR / f"{var_id}.fbx"
            bpy.ops.object.select_all(action="SELECT")
            bpy.ops.export_scene.fbx(
                filepath=str(fbx_out),
                use_selection=True,
                axis_forward="-Z",
                axis_up="Y",
                apply_unit_scale=True,
                apply_scale_options="FBX_SCALE_ALL",
                bake_space_transform=True,
                object_types={"EMPTY", "MESH"},
                mesh_smooth_type="FACE",
                add_leaf_bones=False,
                path_mode="AUTO",
            )

            variants_meta.append({
                "id": var_id,
                "type": "tube",
                "archetype": code,
                "file": f"Models/{var_id}.fbx",
                "seed": seed,
                "floors": floors,
                "frontage": 4.0,
                "depth": depth,
                "depth_scale": [0.75, 1.18],
                "height": round(total_h_val, 2),
                "roof_z": round(roof_z_val, 2),
                "top": r_kind,
                "exposed": exposed,
                "ground": g_kind,
                "lods": 3,
                "tris": tris,
            })
            print(f"[LibraryV2] Exported {var_id}.fbx (floors={floors}, depth={depth}m, tris={tris})")

    manifest = {
        "version": 3,
        "library": "HanoiLibraryV2",
        "materials": MAT_NAMES,
        "variants": variants_meta,
    }
    MANIFEST_PATH.write_text(json.dumps(manifest, indent=2), encoding="utf-8")
    print(f"\n[LibraryV2] Done: {len(variants_meta)} hero shophouse variants -> {MANIFEST_PATH}")


if __name__ == "__main__":
    main()
