#!/usr/bin/env python3
"""
Blender 5.3 headless generator for Hanoi StreetPropsV2 (4 urban trees, 2 utility/streetlamp poles,
6 Vietnamese sidewalk clutter props). Pass -- --legacy-vehicles only to replace the Sculta fleet
with the four original placeholder meshes.
Run with:
  blender --background --python scripts/assets/build_street_props_v2.py

All FBXs export with axis_forward='-Z', axis_up='Y' so Blender (+X right, -Y forward, +Z up)
maps to Unity (+X right, +Y up, +Z forward).

Traffic vehicles are strictly normalized to Unity local bounds:
  X in [-0.5, +0.5], Y in [0.0, 1.0], Z in [-0.5, +0.5] (+Z = forward)
so TrafficSimulationEngine's existing InstanceMatrices scale them to real-world dimensions
with zero changes to Project.Traffic!
Vertex Color convention for vehicles:
  RGB = base material color (tires dark rubber, glass dark reflective, headlights warm white, taillights red)
  A   = 1.0 for paintable body panels (tinted by TrafficVisualRenderer bucket / brain role), 0.0 for fixed details.
"""

from __future__ import annotations

import math
import random
import sys
from pathlib import Path
from typing import List, Tuple

import bpy
import bmesh
from mathutils import Vector

REPO_ROOT = Path(__file__).resolve().parents[2]
PROPS_MODELS_DIR = REPO_ROOT / "UnityProject" / "Assets" / "Project" / "Hanoi" / "StreetProps" / "Models"
VEH_MODELS_DIR = REPO_ROOT / "UnityProject" / "Assets" / "Project" / "Hanoi" / "StreetProps" / "Vehicles"


def get_or_create_mats(names: List[str]) -> List[bpy.types.Material]:
    out = []
    for n in names:
        m = bpy.data.materials.get(n) or bpy.data.materials.new(name=n)
        m.use_nodes = True
        out.append(m)
    return out


class PropMeshBuilder:
    def __init__(self, mat_names: List[str]):
        self.mat_idx = {n: i for i, n in enumerate(mat_names)}
        self.mat_names = mat_names
        self.bm = bmesh.new()
        self.uv_layer = self.bm.loops.layers.uv.new("UVMap")
        self.col_layer = self.bm.loops.layers.color.new("Color")

    def add_box(
        self,
        x0: float, x1: float,
        y0: float, y1: float,
        z0: float, z1: float,
        mat: str,
        col: Tuple[float, float, float, float] = (1.0, 1.0, 1.0, 1.0),
        uv_rect: Tuple[float, float, float, float] = None,
    ):
        mi = self.mat_idx[mat]
        v = [
            self.bm.verts.new((x0, y0, z0)),
            self.bm.verts.new((x1, y0, z0)),
            self.bm.verts.new((x1, y1, z0)),
            self.bm.verts.new((x0, y1, z0)),
            self.bm.verts.new((x0, y0, z1)),
            self.bm.verts.new((x1, y0, z1)),
            self.bm.verts.new((x1, y1, z1)),
            self.bm.verts.new((x0, y1, z1)),
        ]
        u0, v0, u1, v1 = uv_rect if uv_rect else (0.0, 0.0, 1.0, 1.0)
        uvs = [(u0, v0), (u1, v0), (u1, v1), (u0, v1)]
        for idxs in [(0, 1, 5, 4), (2, 3, 7, 6), (3, 0, 4, 7), (1, 2, 6, 5), (4, 5, 6, 7), (3, 2, 1, 0)]:
            try:
                f = self.bm.faces.new([v[k] for k in idxs])
            except ValueError:
                continue
            f.material_index = mi
            for lp, uv in zip(f.loops, uvs):
                lp[self.uv_layer].uv = uv
                lp[self.col_layer] = col

    def add_tapered_tube(
        self,
        p0: Vector, p1: Vector,
        r0: float, r1: float,
        sides: int,
        mat: str,
        col: Tuple[float, float, float, float] = (1.0, 1.0, 1.0, 1.0),
        cap: bool = True,
    ):
        axis = p1 - p0
        length = axis.length
        if length < 1e-4:
            return
        axis.normalize()
        ref = Vector((1, 0, 0)) if abs(axis.z) > 0.92 else Vector((0, 0, 1))
        u = axis.cross(ref).normalized()
        v = axis.cross(u).normalized()
        mi = self.mat_idx[mat]

        ring0, ring1 = [], []
        for i in range(sides):
            a = i * math.tau / sides
            rad = u * math.cos(a) + v * math.sin(a)
            ring0.append(self.bm.verts.new(p0 + rad * r0))
            ring1.append(self.bm.verts.new(p1 + rad * r1))

        for i in range(sides):
            nxt = (i + 1) % sides
            f = self.bm.faces.new([ring0[i], ring0[nxt], ring1[nxt], ring1[i]])
            f.material_index = mi
            u0 = i / sides
            u1 = (i + 1) / sides
            for lp, uv in zip(f.loops, [(u0, 0.0), (u1, 0.0), (u1, length * 0.5), (u0, length * 0.5)]):
                lp[self.uv_layer].uv = uv
                lp[self.col_layer] = col

        if cap:
            for ring in (ring1, list(reversed(ring0))):
                try:
                    f = self.bm.faces.new(ring)
                    f.material_index = mi
                    for lp in f.loops:
                        lp[self.uv_layer].uv = (0.5, 0.5)
                        lp[self.col_layer] = col
                except ValueError:
                    pass

    def add_wheel_x(self, cx: float, cy: float, cz: float, radius: float, width: float, mat: str, sides: int = 10):
        """Adds a cylindrical wheel aligned along the X axle."""
        p0 = Vector((cx - width * 0.5, cy, cz))
        p1 = Vector((cx + width * 0.5, cy, cz))
        self.add_tapered_tube(p0, p1, radius, radius, sides, mat, (0.10, 0.10, 0.11, 0.0), cap=True)
        # Metallic hubcap disk
        p0h = Vector((cx - width * 0.53, cy, cz))
        p1h = Vector((cx + width * 0.53, cy, cz))
        self.add_tapered_tube(p0h, p1h, radius * 0.54, radius * 0.54, 8, mat, (0.72, 0.75, 0.78, 0.0), cap=True)

    def add_leaf_card(
        self,
        center: Vector,
        size: float,
        yaw: float,
        pitch: float,
        mat: str,
        col: Tuple[float, float, float, float],
    ):
        mi = self.mat_idx[mat]
        hs = size * 0.5
        right = Vector((math.cos(yaw), math.sin(yaw), 0.0))
        fwd = Vector((-math.sin(yaw), math.cos(yaw), 0.0))
        up = (Vector((0, 0, 1)) * math.cos(pitch) + fwd * math.sin(pitch)).normalized()
        pts = [
            center - right * hs - up * hs,
            center + right * hs - up * hs,
            center + right * hs + up * hs,
            center - right * hs + up * hs,
        ]
        # Double-sided crossed pair for dense silhouette from street level
        verts = [self.bm.verts.new(p) for p in pts]
        f = self.bm.faces.new(verts)
        f.material_index = mi
        for lp, uv in zip(f.loops, [(0, 0), (1, 0), (1, 1), (0, 1)]):
            lp[self.uv_layer].uv = uv
            lp[self.col_layer] = col

    def add_cone_canopy(
        self,
        cx: float, cy: float, z_eave: float, z_apex: float,
        radius: float, sides: int,
        mat: str,
        uv_rect: Tuple[float, float, float, float],
        col: Tuple[float, float, float, float] = (1.0, 1.0, 1.0, 1.0),
    ):
        mi = self.mat_idx[mat]
        apex = self.bm.verts.new((cx, cy, z_apex))
        ring = []
        for i in range(sides):
            a = i * math.tau / sides
            ring.append(self.bm.verts.new((cx + math.cos(a) * radius, cy + math.sin(a) * radius, z_eave)))
        u0, v0, u1, v1 = uv_rect
        for i in range(sides):
            nxt = (i + 1) % sides
            f = self.bm.faces.new([ring[i], ring[nxt], apex])
            f.material_index = mi
            for lp, uv in zip(f.loops, [(u0, v0), (u1, v0), (0.5 * (u0 + u1), v1)]):
                lp[self.uv_layer].uv = uv
                lp[self.col_layer] = col

    def finish_object(self, name: str, mats, is_vehicle: bool = False):
        """Consume the builder and link its materialized mesh to the current scene."""
        bmesh.ops.recalc_face_normals(self.bm, faces=self.bm.faces)

        if is_vehicle:
            # Strictly normalize Blender bounds: X in [-0.5, 0.5], Y in [-0.5, 0.5], Z in [0, 1]
            xs = [v.co.x for v in self.bm.verts]
            ys = [v.co.y for v in self.bm.verts]
            zs = [v.co.z for v in self.bm.verts]
            min_x, max_x = min(xs), max(xs)
            min_y, max_y = min(ys), max(ys)
            min_z, max_z = min(zs), max(zs)
            sx = max(max_x - min_x, 1e-4)
            sy = max(max_y - min_y, 1e-4)
            sz = max(max_z - min_z, 1e-4)
            cx = 0.5 * (min_x + max_x)
            cy = 0.5 * (min_y + max_y)
            for v in self.bm.verts:
                v.co.x = (v.co.x - cx) / sx
                v.co.y = (v.co.y - cy) / sy
                v.co.z = (v.co.z - min_z) / sz

        mesh = bpy.data.meshes.new(name)
        self.bm.to_mesh(mesh)
        self.bm.free()
        for m in mats:
            mesh.materials.append(m)
        obj = bpy.data.objects.new(name, mesh)
        bpy.context.collection.objects.link(obj)
        return obj

    def export_single(self, name: str, out_path: Path, is_vehicle: bool = False):
        bpy.ops.wm.read_factory_settings(use_empty=True)
        mesh = self.finish_object(name, get_or_create_mats(self.mat_names), is_vehicle).data
        out_path.parent.mkdir(parents=True, exist_ok=True)
        bpy.ops.object.select_all(action="SELECT")
        bpy.ops.export_scene.fbx(
            filepath=str(out_path),
            use_selection=True,
            axis_forward="-Z",
            axis_up="Y",
            apply_unit_scale=True,
            apply_scale_options="FBX_SCALE_ALL",
            bake_space_transform=True,
            object_types={"MESH"},
            mesh_smooth_type="FACE",
            add_leaf_bones=False,
        )
        print(f"[PropsV2] Exported {out_path.name} (tris={sum(len(p.vertices)-2 for p in mesh.polygons)})")


def build_urban_tree(name: str, seed: int, height: float, canopy_r: float, tint: Tuple[float, float, float]):
    """Builds a 2-LOD lush Hanoi street tree (LOD0 curved multi-branch + dense foliage, LOD1 lighter)."""
    bpy.ops.wm.read_factory_settings(use_empty=True)
    mat_names = ["M_V2_TreeBark", "M_V2_TreeFoliage"]
    mats = get_or_create_mats(mat_names)
    root = bpy.data.objects.new(name, None)
    bpy.context.collection.objects.link(root)

    for lod in (0, 1):
        rng = random.Random(seed)
        mb = PropMeshBuilder(mat_names)
        trunk_h = height * 0.46  # Keep lower crown >= 3.4m above sidewalk!
        base_r = max(0.16, height * 0.028)
        mid_r = base_r * 0.65
        lean = Vector((rng.uniform(-0.22, 0.22), rng.uniform(-0.22, 0.22), 0.0))

        # Slight natural curve in trunk (2 segments)
        p0 = Vector((0, 0, -0.15))
        p1 = lean * 0.5 + Vector((0, 0, trunk_h * 0.52))
        p2 = lean + Vector((0, 0, trunk_h))
        sides = 7 if lod == 0 else 5
        mb.add_tapered_tube(p0, p1, base_r * 1.18, base_r * 0.85, sides, "M_V2_TreeBark")
        mb.add_tapered_tube(p1, p2, base_r * 0.85, mid_r, sides, "M_V2_TreeBark")

        # 5 primary boughs radiating out and upward
        bough_tips = []
        n_boughs = 5 if lod == 0 else 4
        for b in range(n_boughs):
            ang = b * (math.tau / n_boughs) + rng.uniform(-0.28, 0.28)
            start = p1.lerp(p2, rng.uniform(0.65, 1.0))
            spread = canopy_r * rng.uniform(0.55, 0.82)
            tip_z = height * rng.uniform(0.68, 0.88)
            tip = Vector((start.x + math.cos(ang) * spread, start.y + math.sin(ang) * spread, tip_z))
            mb.add_tapered_tube(start, tip, mid_r * 0.72, mid_r * 0.26, 5 if lod == 0 else 4, "M_V2_TreeBark")
            bough_tips.append(tip)

            # Secondary fork on LOD0
            if lod == 0:
                ang2 = ang + rng.choice([-0.55, 0.55])
                mid_b = start.lerp(tip, 0.55)
                tip2 = Vector((mid_b.x + math.cos(ang2) * spread * 0.52, mid_b.y + math.sin(ang2) * spread * 0.52, tip_z + rng.uniform(-0.4, 0.7)))
                mb.add_tapered_tube(mid_b, tip2, mid_r * 0.42, mid_r * 0.16, 4, "M_V2_TreeBark")
                bough_tips.append(tip2)

        # Top central crown leader
        crown_top = p2 + Vector((rng.uniform(-0.3, 0.3), rng.uniform(-0.3, 0.3), height - trunk_h - 0.5))
        mb.add_tapered_tube(p2, crown_top, mid_r * 0.65, mid_r * 0.20, 4, "M_V2_TreeBark")
        bough_tips.append(crown_top)

        # Lush layered alpha-cutout leaf cluster cards around each bough tip
        cards_per_tip = 5 if lod == 0 else 2
        for tip in bough_tips:
            for c in range(cards_per_tip):
                off = Vector((
                    rng.uniform(-canopy_r * 0.36, canopy_r * 0.36),
                    rng.uniform(-canopy_r * 0.36, canopy_r * 0.36),
                    rng.uniform(-0.65, 0.95),
                ))
                pos = tip + off
                pos.z = max(pos.z, 3.45)  # Never droop into pedestrian/vehicle clearance!
                sz = canopy_r * rng.uniform(0.68, 1.05) * (1.25 if lod == 1 else 1.0)
                # Vertical gradient lighting (brighter sunlit top, richer emerald underside)
                h_t = max(0.0, min(1.0, (pos.z - trunk_h) / max(height - trunk_h, 1.0)))
                shade = 0.72 + 0.36 * h_t
                col = (min(1.0, tint[0] * shade), min(1.0, tint[1] * shade), min(1.0, tint[2] * shade), 1.0)
                yaw = rng.uniform(0, math.tau)
                pitch = rng.uniform(-0.55, 0.55)
                mb.add_leaf_card(pos, sz, yaw, pitch, "M_V2_TreeFoliage", col)
                if lod == 0:
                    mb.add_leaf_card(pos, sz * 0.92, yaw + math.pi * 0.5, -pitch * 0.7, "M_V2_TreeFoliage", col)

        mb.finish_object(f"{name}_LOD{lod}", mats).parent = root

    out_path = PROPS_MODELS_DIR / f"{name}.fbx"
    out_path.parent.mkdir(parents=True, exist_ok=True)
    bpy.ops.object.select_all(action="SELECT")
    bpy.ops.export_scene.fbx(
        filepath=str(out_path),
        use_selection=True,
        axis_forward="-Z",
        axis_up="Y",
        apply_unit_scale=True,
        apply_scale_options="FBX_SCALE_ALL",
        bake_space_transform=True,
        object_types={"EMPTY", "MESH"},
        mesh_smooth_type="FACE",
        add_leaf_bones=False,
    )
    print(f"[PropsV2] Exported {out_path.name} (height={height}m, canopy_r={canopy_r}m)")


def build_poles_and_clutter():
    # 1. Arterial Streetlamp + Utility Pole (arm extends toward -Y = street in Blender -> +Z in Unity)
    mb = PropMeshBuilder(["M_V2_MetalTrim", "M_V2_Signage"])
    pole_c = (0.36, 0.39, 0.42, 1.0)
    dark_c = (0.18, 0.20, 0.24, 1.0)
    # Tapered steel/concrete pole (0..7.2m)
    mb.add_tapered_tube(Vector((0, 0, -0.2)), Vector((0, 0, 7.2)), 0.13, 0.065, 8, "M_V2_MetalTrim", pole_c)
    # Curved luminaire bracket reaching -Y (street)
    mb.add_tapered_tube(Vector((0, 0, 6.75)), Vector((0, -0.95, 7.35)), 0.045, 0.032, 6, "M_V2_MetalTrim", pole_c)
    mb.add_tapered_tube(Vector((0, -0.95, 7.35)), Vector((0, -1.75, 7.50)), 0.032, 0.028, 6, "M_V2_MetalTrim", pole_c)
    # Luminaire head + warm lens
    mb.add_box(-0.14, 0.14, -2.15, -1.62, 7.42, 7.56, "M_V2_MetalTrim", dark_c)
    # Utility cable crossarm at z = 5.45m (wire anchor height!)
    mb.add_box(-0.48, 0.48, -0.06, 0.06, 5.40, 5.50, "M_V2_MetalTrim", dark_c)
    # Coiled telecom cable loop + electrical meter box (iconic Vietnam street pole!)
    mb.add_box(-0.18, 0.18, 0.08, 0.26, 2.05, 2.65, "M_V2_MetalTrim", (0.76, 0.78, 0.80, 1.0))
    mb.add_tapered_tube(Vector((0.12, 0.08, 4.95)), Vector((0.12, 0.08, 5.25)), 0.20, 0.20, 8, "M_V2_MetalTrim", (0.10, 0.10, 0.12, 1.0))
    mb.export_single("Pole_StreetLamp_Arterial", PROPS_MODELS_DIR / "Pole_StreetLamp_Arterial.fbx")

    # 2. Alley concrete utility pole
    mb = PropMeshBuilder(["M_V2_MetalTrim"])
    mb.add_tapered_tube(Vector((0, 0, -0.2)), Vector((0, 0, 6.1)), 0.12, 0.075, 6, "M_V2_MetalTrim", (0.56, 0.56, 0.54, 1.0))
    mb.add_box(-0.40, 0.40, -0.05, 0.05, 5.35, 5.45, "M_V2_MetalTrim", dark_c)
    mb.add_box(-0.15, 0.15, 0.08, 0.24, 1.95, 2.45, "M_V2_MetalTrim", (0.72, 0.74, 0.76, 1.0))
    mb.export_single("Pole_Utility_Alley", PROPS_MODELS_DIR / "Pole_Utility_Alley.fbx")

    # 3. Parked Vietnamese Scooters (A = glossy red/silver Wave/Lead, B = navy/cream Vision/SH)
    for tag, body_col in (("A", (0.68, 0.14, 0.14, 1.0)), ("B", (0.16, 0.26, 0.44, 1.0))):
        mb = PropMeshBuilder(["M_V2_MetalTrim"])
        # Wheels (scooter oriented along -Y forward, ~1.85m long, 0.68m wide, 1.12m tall)
        mb.add_wheel_x(0.0, -0.62, 0.26, 0.25, 0.11, "M_V2_MetalTrim", 10)
        mb.add_wheel_x(0.0,  0.58, 0.26, 0.25, 0.12, "M_V2_MetalTrim", 10)
        # Rear body fairing + floorboard + front leg shield
        mb.add_box(-0.20, 0.20, 0.12, 0.72, 0.38, 0.72, "M_V2_MetalTrim", body_col)
        mb.add_box(-0.17, 0.17, -0.35, 0.18, 0.26, 0.36, "M_V2_MetalTrim", (0.18, 0.18, 0.20, 1.0))
        mb.add_box(-0.22, 0.22, -0.62, -0.32, 0.36, 0.90, "M_V2_MetalTrim", body_col)
        # Black leather seat
        mb.add_box(-0.16, 0.16, -0.02, 0.64, 0.70, 0.80, "M_V2_MetalTrim", (0.12, 0.12, 0.13, 1.0))
        # Handlebars + headlight cowl
        mb.add_box(-0.34, 0.34, -0.56, -0.44, 0.92, 1.04, "M_V2_MetalTrim", body_col)
        mb.add_box(-0.10, 0.10, -0.64, -0.54, 0.88, 1.00, "M_V2_MetalTrim", (0.94, 0.94, 0.88, 1.0))
        mb.export_single(f"Prop_Scooter_Parked_{tag}", PROPS_MODELS_DIR / f"Prop_Scooter_Parked_{tag}.fbx")

    # 4. Sidewalk Market Umbrella (green-white striped like Ben Thanh!)
    mb = PropMeshBuilder(["M_V2_MetalTrim", "M_V2_Awning"])
    mb.add_tapered_tube(Vector((0, 0, 0.0)), Vector((0, 0, 2.38)), 0.03, 0.025, 6, "M_V2_MetalTrim", (0.75, 0.77, 0.80, 1.0))
    mb.add_tapered_tube(Vector((0, 0, 0.0)), Vector((0, 0, 0.18)), 0.22, 0.20, 8, "M_V2_MetalTrim", (0.42, 0.42, 0.44, 1.0))
    # UV cell 2 = emerald green & white stripes in T_AwningVN_Albedo
    mb.add_cone_canopy(0.0, 0.0, 1.98, 2.42, 1.15, 8, "M_V2_Awning", (0.01, 0.34, 0.49, 0.66))
    mb.export_single("Prop_Umbrella_Stall", PROPS_MODELS_DIR / "Prop_Umbrella_Stall.fbx")

    # 5. Vietnamese Tea Stall Plastic Stools & Low Table Cluster (ghế nhựa xanh đỏ)
    mb = PropMeshBuilder(["M_V2_MetalTrim"])
    blue_p = (0.12, 0.42, 0.84, 1.0)
    red_p = (0.82, 0.18, 0.18, 1.0)
    # Low square plastic table in center
    mb.add_box(-0.28, 0.28, -0.22, 0.22, 0.44, 0.49, "M_V2_MetalTrim", blue_p)
    for lx in (-0.23, 0.23):
        for ly in (-0.17, 0.17):
            mb.add_box(lx - 0.025, lx + 0.025, ly - 0.025, ly + 0.025, 0.0, 0.44, "M_V2_MetalTrim", blue_p)
    # 3 plastic stools around it
    for sx, sy, scol in ((-0.52, -0.18, red_p), (0.52, 0.12, blue_p), (0.04, -0.50, red_p)):
        mb.add_box(sx - 0.13, sx + 0.13, sy - 0.13, sy + 0.13, 0.26, 0.30, "M_V2_MetalTrim", scol)
        for dx in (-0.10, 0.10):
            for dy in (-0.10, 0.10):
                mb.add_box(sx + dx - 0.02, sx + dx + 0.02, sy + dy - 0.02, sy + dy + 0.02, 0.0, 0.26, "M_V2_MetalTrim", scol)
    mb.export_single("Prop_PlasticStools_Cluster", PROPS_MODELS_DIR / "Prop_PlasticStools_Cluster.fbx")

    # 6. Public Street Trash Bin + Traffic Sign + Tree Planter Box
    mb = PropMeshBuilder(["M_V2_MetalTrim"])
    mb.add_box(-0.22, 0.22, -0.18, 0.18, 0.0, 0.72, "M_V2_MetalTrim", (0.16, 0.56, 0.28, 1.0))
    mb.add_box(-0.24, 0.24, -0.20, 0.20, 0.72, 0.88, "M_V2_MetalTrim", (0.90, 0.52, 0.14, 1.0))
    mb.export_single("Prop_TrashBin_VN", PROPS_MODELS_DIR / "Prop_TrashBin_VN.fbx")

    mb = PropMeshBuilder(["M_V2_MetalTrim"])
    mb.add_tapered_tube(Vector((0, 0, 0.0)), Vector((0, 0, 2.55)), 0.035, 0.035, 6, "M_V2_MetalTrim", (0.78, 0.80, 0.82, 1.0))
    mb.add_box(-0.30, 0.30, -0.04, 0.02, 2.05, 2.65, "M_V2_MetalTrim", (0.84, 0.16, 0.16, 1.0))
    mb.add_box(-0.21, 0.21, -0.05, -0.03, 2.14, 2.56, "M_V2_MetalTrim", (0.94, 0.94, 0.94, 1.0))
    mb.export_single("Prop_TrafficSign_VN", PROPS_MODELS_DIR / "Prop_TrafficSign_VN.fbx")

    mb = PropMeshBuilder(["M_V2_MetalTrim"])
    curb = (0.58, 0.57, 0.54, 1.0)
    soil = (0.24, 0.20, 0.15, 1.0)
    mb.add_box(-0.62, 0.62, -0.62, -0.50, 0.0, 0.14, "M_V2_MetalTrim", curb)
    mb.add_box(-0.62, 0.62,  0.50,  0.62, 0.0, 0.14, "M_V2_MetalTrim", curb)
    mb.add_box(-0.62, -0.50, -0.50, 0.50, 0.0, 0.14, "M_V2_MetalTrim", curb)
    mb.add_box( 0.50,  0.62, -0.50, 0.50, 0.0, 0.14, "M_V2_MetalTrim", curb)
    mb.add_box(-0.50,  0.50, -0.50, 0.50, 0.0, 0.08, "M_V2_MetalTrim", soil)
    mb.export_single("Prop_PlanterBox", PROPS_MODELS_DIR / "Prop_PlanterBox.fbx")


def build_normalized_vehicles():
    """
    Generates 5 cohesive low-poly 3D vehicle meshes normalized to [-0.5..0.5, 0..1, -0.5..0.5].
    Blender -Y is forward (-> Unity +Z forward).
    Vertex color Alpha = 1.0 marks paintable body panels; Alpha = 0.0 marks fixed details (glass/tires/lights).
    """
    paint = (0.95, 0.95, 0.95, 1.0)
    paint_shade = (0.82, 0.82, 0.84, 1.0)
    glass = (0.10, 0.14, 0.18, 0.0)
    dark = (0.14, 0.15, 0.17, 0.0)
    headlight = (0.98, 0.96, 0.86, 0.0)
    taillight = (0.88, 0.12, 0.10, 0.0)
    chrome = (0.76, 0.78, 0.82, 0.0)

    # 1. Veh_Motorbike (scooter + helmeted rider silhouette!)
    mb = PropMeshBuilder(["M_V2_Vehicle"])
    mb.add_wheel_x(0.0, -0.68, 0.24, 0.24, 0.12, "M_V2_Vehicle", 10)
    mb.add_wheel_x(0.0,  0.64, 0.24, 0.24, 0.13, "M_V2_Vehicle", 10)
    # Body & leg shield (paintable)
    mb.add_box(-0.22, 0.22, -0.66, -0.30, 0.34, 0.86, "M_V2_Vehicle", paint)
    mb.add_box(-0.20, 0.20,  0.10,  0.76, 0.34, 0.70, "M_V2_Vehicle", paint)
    mb.add_box(-0.18, 0.18, -0.32,  0.14, 0.24, 0.35, "M_V2_Vehicle", dark)
    mb.add_box(-0.34, 0.34, -0.56, -0.44, 0.86, 0.96, "M_V2_Vehicle", paint_shade)
    mb.add_box(-0.10, 0.10, -0.68, -0.62, 0.80, 0.92, "M_V2_Vehicle", headlight)
    mb.add_box(-0.10, 0.10,  0.74,  0.79, 0.56, 0.66, "M_V2_Vehicle", taillight)
    # Rider torso (jacket), legs & helmet so street-level motorbikes feel alive!
    mb.add_box(-0.18, 0.18, -0.05, 0.36, 0.70, 1.24, "M_V2_Vehicle", (0.24, 0.32, 0.42, 0.0))
    mb.add_box(-0.12, 0.12, -0.02, 0.26, 1.24, 1.48, "M_V2_Vehicle", (0.86, 0.86, 0.88, 0.0))
    mb.export_single("Veh_Motorbike", VEH_MODELS_DIR / "Veh_Motorbike.fbx", is_vehicle=True)

    # 2. Veh_Sedan (Camry-inspired 3-box modern sedan)
    mb = PropMeshBuilder(["M_V2_Vehicle"])
    # 4 wheels
    for wx in (-0.82, 0.82):
        for wy in (-1.38, 1.32):
            mb.add_wheel_x(wx, wy, 0.33, 0.33, 0.24, "M_V2_Vehicle", 12)
    # Lower body chassis + bumpers
    mb.add_box(-0.90, 0.90, -2.28, 2.24, 0.24, 0.86, "M_V2_Vehicle", paint)
    mb.add_box(-0.92, 0.92, -2.32, -2.14, 0.22, 0.56, "M_V2_Vehicle", paint_shade)
    mb.add_box(-0.92, 0.92,  2.10,  2.28, 0.22, 0.58, "M_V2_Vehicle", paint_shade)
    # Front grille + headlights + rear taillights
    mb.add_box(-0.56, 0.56, -2.34, -2.26, 0.30, 0.56, "M_V2_Vehicle", dark)
    mb.add_box(-0.84, -0.52, -2.33, -2.24, 0.54, 0.70, "M_V2_Vehicle", headlight)
    mb.add_box( 0.52,  0.84, -2.33, -2.24, 0.54, 0.70, "M_V2_Vehicle", headlight)
    mb.add_box(-0.84, -0.44,  2.22,  2.30, 0.58, 0.74, "M_V2_Vehicle", taillight)
    mb.add_box( 0.44,  0.84,  2.22,  2.30, 0.58, 0.74, "M_V2_Vehicle", taillight)
    # Cabin roof + recessed dark glossy greenhouse windows
    mb.add_box(-0.74, 0.74, -0.82, 1.06, 0.86, 1.42, "M_V2_Vehicle", glass)
    mb.add_box(-0.70, 0.70, -0.58, 0.84, 1.34, 1.46, "M_V2_Vehicle", paint)
    # Side mirrors
    mb.add_box(-1.02, -0.88, -0.68, -0.52, 0.84, 0.96, "M_V2_Vehicle", paint_shade)
    mb.add_box( 0.88,  1.02, -0.68, -0.52, 0.84, 0.96, "M_V2_Vehicle", paint_shade)
    mb.export_single("Veh_Sedan", VEH_MODELS_DIR / "Veh_Sedan.fbx", is_vehicle=True)

    # 3. Veh_Truck (Urban box delivery truck)
    mb = PropMeshBuilder(["M_V2_Vehicle"])
    for wx in (-0.98, 0.98):
        for wy in (-1.85, 1.45):
            mb.add_wheel_x(wx, wy, 0.42, 0.42, 0.28, "M_V2_Vehicle", 12)
    # Chassis frame
    mb.add_box(-0.92, 0.92, -2.65, 2.75, 0.36, 0.64, "M_V2_Vehicle", dark)
    # Cab (paintable) + windshield
    mb.add_box(-1.02, 1.02, -2.70, -1.15, 0.56, 2.22, "M_V2_Vehicle", paint)
    mb.add_box(-0.94, 0.94, -2.72, -2.60, 1.32, 2.02, "M_V2_Vehicle", glass)
    mb.add_box(-1.04, 1.04, -2.20, -1.35, 1.32, 1.98, "M_V2_Vehicle", glass)
    mb.add_box(-0.94, -0.62, -2.72, -2.64, 0.68, 0.88, "M_V2_Vehicle", headlight)
    mb.add_box( 0.62,  0.94, -2.72, -2.64, 0.68, 0.88, "M_V2_Vehicle", headlight)
    # Cargo box (bright off-white metallic container)
    mb.add_box(-1.08, 1.08, -1.00, 2.80, 0.66, 2.65, "M_V2_Vehicle", (0.90, 0.91, 0.92, 0.0))
    mb.add_box(-0.96, -0.62, 2.78, 2.84, 0.44, 0.60, "M_V2_Vehicle", taillight)
    mb.add_box( 0.62,  0.96, 2.78, 2.84, 0.44, 0.60, "M_V2_Vehicle", taillight)
    mb.export_single("Veh_Truck", VEH_MODELS_DIR / "Veh_Truck.fbx", is_vehicle=True)

    # 4. Veh_Bus (Hanoi urban transit bus with continuous panoramic side windows + roof AC pod)
    mb = PropMeshBuilder(["M_V2_Vehicle"])
    for wx in (-1.14, 1.14):
        for wy in (-3.05, 2.65):
            mb.add_wheel_x(wx, wy, 0.48, 0.48, 0.30, "M_V2_Vehicle", 12)
    # Lower & upper bus body (paintable)
    mb.add_box(-1.22, 1.22, -4.85, 4.85, 0.34, 1.48, "M_V2_Vehicle", paint)
    mb.add_box(-1.22, 1.22, -4.85, 4.85, 2.52, 2.98, "M_V2_Vehicle", paint_shade)
    # Continuous panoramic window band
    mb.add_box(-1.20, 1.20, -4.86, 4.82, 1.48, 2.52, "M_V2_Vehicle", glass)
    # Window pillars
    for py in (-4.4, -2.2, 0.0, 2.2, 4.4):
        mb.add_box(-1.23, 1.23, py - 0.08, py + 0.08, 1.46, 2.54, "M_V2_Vehicle", paint_shade)
    # Rooftop AC unit
    mb.add_box(-0.78, 0.78, -1.80, 1.60, 2.98, 3.24, "M_V2_Vehicle", chrome)
    # Headlights & taillights
    mb.add_box(-1.12, -0.74, -4.88, -4.80, 0.56, 0.78, "M_V2_Vehicle", headlight)
    mb.add_box( 0.74,  1.12, -4.88, -4.80, 0.56, 0.78, "M_V2_Vehicle", headlight)
    mb.add_box(-1.12, -0.78,  4.82,  4.89, 0.62, 1.02, "M_V2_Vehicle", taillight)
    mb.add_box( 0.78,  1.12,  4.82,  4.89, 0.62, 1.02, "M_V2_Vehicle", taillight)
    mb.export_single("Veh_Bus", VEH_MODELS_DIR / "Veh_Bus.fbx", is_vehicle=True)


def main():
    PROPS_MODELS_DIR.mkdir(parents=True, exist_ok=True)
    VEH_MODELS_DIR.mkdir(parents=True, exist_ok=True)

    # 4 Hanoi street tree species
    build_urban_tree("Tree_XaCu_01",     seed=7101, height=10.6, canopy_r=4.2, tint=(0.88, 0.96, 0.82))
    build_urban_tree("Tree_BangLang_02", seed=7102, height=8.8,  canopy_r=3.5, tint=(0.94, 0.98, 0.84))
    build_urban_tree("Tree_Phuong_03",   seed=7103, height=9.4,  canopy_r=4.5, tint=(0.96, 0.94, 0.78))
    build_urban_tree("Tree_SaoDen_04",   seed=7104, height=11.2, canopy_r=3.4, tint=(0.82, 0.92, 0.80))

    build_poles_and_clutter()
    if "--legacy-vehicles" in sys.argv:
        build_normalized_vehicles()
    print("\n[PropsV2] Trees, poles and sidewalk clutter generated.")


if __name__ == "__main__":
    main()
