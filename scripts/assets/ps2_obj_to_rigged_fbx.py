#!/usr/bin/env python3
"""
Blender 5.3 headless pipeline leveraging `ps2-story-shorts` (`rig.py`, `ps2.py`, bundled Mixamo clips,
and Tripo PS2 cast) to produce Unity-ready rigged PS2 characters & a posed PS2 motorbike rider:

  1. OBJ -> 22-bone Mixamo Armature -> Automatic Weights (+ fallback nearest-bone repair)
     -> rig.py Mixamo retarget (Idle, Walk, Sit_Idle, Talk) -> Unity FBX (3 VN characters).
  2. Localized Tripo PS2 GLBs (6 characters) -> attach Vietnamese OBJ accessories (nón lá,
     khẩu trang, balo) -> 256px PS2 texture crunch -> rig.py Mixamo retarget -> Unity FBX.
  3. Optional -- --legacy-vehicles: replace the Sculta bike with the original PS2 rider
     -> normalized Veh_Motorbike.fbx (preserving TrafficVisualRenderer GPU instancing).

Run with:
  blender --background --factory-startup --python scripts/assets/ps2_obj_to_rigged_fbx.py
"""

from __future__ import annotations

import math
import os
import sys
from pathlib import Path
from typing import Dict, List, Optional, Tuple

import bpy
import bmesh
from mathutils import Euler, Matrix, Vector

REPO_ROOT = Path(__file__).resolve().parents[2]
_SKILL_CANDIDATES = [
    Path(os.environ["PS2_STORY_SHORTS_DIR"]) if os.environ.get("PS2_STORY_SHORTS_DIR") else None,
    Path.home() / ".gemini" / "config" / "plugins" / "tech-talk-tiktok" / "skills" / "ps2-story-shorts",
    Path.home() / ".agents" / "skills" / "ps2-story-shorts",
]
SKILL_DIR = next((p for p in _SKILL_CANDIDATES if p is not None and p.exists()), _SKILL_CANDIDATES[1])
SCRIPTS_DIR = SKILL_DIR / "scripts"
MIXAMO_DIR = SKILL_DIR / "assets" / "animations" / "mixamo"
TRIPO_DIR = SKILL_DIR / "library" / "characters_tripo"
OBJS_DIR = REPO_ROOT / "scripts" / "assets" / "ps2_objs"

OUT_ROOT = REPO_ROOT / "UnityProject" / "Assets" / "Project" / "Hanoi" / "CharactersPS2"
OUT_MODELS = OUT_ROOT / "Models"
OUT_TEX = OUT_ROOT / "Textures"
OUT_VEH = REPO_ROOT / "UnityProject" / "Assets" / "Project" / "Hanoi" / "StreetProps" / "Vehicles"

if str(SCRIPTS_DIR) not in sys.path:
    sys.path.insert(0, str(SCRIPTS_DIR))

import rig  # from ps2-story-shorts/scripts/rig.py

# The 4 Mixamo mocap clips baked into every Unity Generic-rig character FBX
CLIP_SPECS = [
    ("Idle", "Mx_Idle.fbx"),
    ("Walk", "Mx_Walk.fbx"),
    ("Sit_Idle", "Mx_Sit_Idle.fbx"),
    ("Talk", "Mx_Talk.fbx"),
]

OBJ_CHARACTERS = [
    ("Char_VN_XeOm",  "vn_xe_om.obj",  "vn_xe_om.png",  1.70),
    ("Char_VN_NonLa", "vn_non_la.obj", "vn_non_la.png", 1.60),
    ("Char_VN_CSGT",  "vn_csgt.obj",   "vn_csgt.png",   1.75),
]

TRIPO_LOCALIZED = [
    # (out_id, glb_file, height, accessories: list of (obj_name, bone_canon, local_offset, scale))
    ("Char_PS2_YoungWoman_VN",    "young_woman.glb",   1.65, [("acc_mask.obj", "head", (0.0, 0.0, 0.0), 0.95), ("acc_backpack.obj", "spine2", (0.0, 0.05, 0.0), 0.92)]),
    ("Char_PS2_OfficeGuy_VN",     "office_guy.glb",    1.76, [("acc_backpack.obj", "spine2", (0.0, 0.06, 0.0), 1.0)]),
    ("Char_PS2_Mom_VN",           "mom.glb",           1.64, [("acc_non_la.obj", "head", (0.0, 0.14, 0.0), 1.0)]),
    ("Char_PS2_Businesswoman_VN", "businesswoman.glb", 1.70, [("acc_mask.obj", "head", (0.0, 0.0, 0.0), 0.95)]),
    ("Char_PS2_Skater_VN",        "skater_guy.glb",    1.74, [("acc_backpack.obj", "spine2", (0.0, 0.06, 0.0), 1.0)]),
    ("Char_PS2_Grandma_VN",       "grandma.glb",       1.58, [("acc_non_la.obj", "head", (0.0, 0.13, 0.0), 0.96)]),
]


def import_obj_clean(path: Path) -> bpy.types.Object:
    before = set(bpy.data.objects)
    bpy.ops.wm.obj_import(filepath=str(path), forward_axis="NEGATIVE_Z", up_axis="Y")
    new_objs = [o for o in bpy.data.objects if o not in before and o.type == "MESH"]
    obj = new_objs[0]
    bpy.ops.object.select_all(action="DESELECT")
    obj.select_set(True)
    bpy.context.view_layer.objects.active = obj
    bpy.ops.object.transform_apply(location=True, rotation=True, scale=True)
    for p in obj.data.polygons:
        p.use_smooth = True
    return obj


def build_mixamo_armature_for_tpose(mesh_obj: bpy.types.Object, name: str) -> bpy.types.Object:
    """
    Constructs a clean 22-bone Mixamo-compatible humanoid Armature inside a T-pose mesh
    (Z-up, facing -Y, character left = +X, feet at Z = 0).
    """
    pts = [mesh_obj.matrix_world @ Vector(c) for c in mesh_obj.bound_box]
    min_z = min(p.z for p in pts)
    max_z = max(p.z for p in pts)
    min_x = min(p.x for p in pts)
    max_x = max(p.x for p in pts)
    # Use core body height (excluding conical hat tip if tall)
    h = min(max_z - min_z, 1.76)
    half_span = max(abs(min_x), abs(max_x))
    s = h / 1.72

    arm_data = bpy.data.armatures.new(name + "_Rig")
    arm_obj = bpy.data.objects.new(name, arm_data)
    bpy.context.collection.objects.link(arm_obj)
    bpy.context.view_layer.objects.active = arm_obj
    bpy.ops.object.mode_set(mode="EDIT")
    eb = arm_data.edit_bones

    def add_bone(bname: str, head: Tuple[float, float, float], tail: Tuple[float, float, float], parent_name: Optional[str]):
        b = eb.new(bname)
        b.head = Vector(head)
        b.tail = Vector(tail)
        if parent_name:
            b.parent = eb[parent_name]
        return b

    # Spine chain (feet at z=0, hips at 0.90*s, shoulders at 1.38*s, head at 1.56..1.72*s)
    add_bone("Hips",   (0, 0, 0.90 * s), (0, 0, 1.02 * s), None)
    add_bone("Spine",  (0, 0, 1.02 * s), (0, 0, 1.15 * s), "Hips")
    add_bone("Spine1", (0, 0, 1.15 * s), (0, 0, 1.29 * s), "Spine")
    add_bone("Spine2", (0, 0, 1.29 * s), (0, 0, 1.44 * s), "Spine1")
    add_bone("Neck",   (0, 0, 1.44 * s), (0, 0, 1.54 * s), "Spine2")
    add_bone("Head",   (0, 0, 1.54 * s), (0, 0, 1.72 * s), "Neck")

    # Arms (character left = +X, right = -X; arms in T-pose at z=1.37*s)
    arm_z = 1.37 * s
    sh_x = min(0.18 * s, half_span * 0.24)
    el_x = min(0.44 * s, half_span * 0.56)
    wr_x = min(0.65 * s, half_span * 0.84)
    hd_x = min(0.77 * s, half_span * 0.98)
    for prefix, sg in (("Left", 1.0), ("Right", -1.0)):
        add_bone(f"{prefix}Shoulder", (sg * 0.04 * s, 0, arm_z), (sg * sh_x, 0, arm_z), "Spine2")
        add_bone(f"{prefix}Arm",      (sg * sh_x, 0, arm_z),     (sg * el_x, 0, arm_z), f"{prefix}Shoulder")
        add_bone(f"{prefix}ForeArm",  (sg * el_x, 0, arm_z),     (sg * wr_x, 0, arm_z), f"{prefix}Arm")
        add_bone(f"{prefix}Hand",     (sg * wr_x, 0, arm_z),     (sg * hd_x, 0, arm_z), f"{prefix}ForeArm")

    # Legs (character left = +X, right = -X)
    hip_x = 0.092 * s
    for prefix, sg in (("Left", 1.0), ("Right", -1.0)):
        add_bone(f"{prefix}UpLeg",   (sg * hip_x, 0, 0.88 * s),     (sg * hip_x, 0, 0.48 * s),     "Hips")
        add_bone(f"{prefix}Leg",     (sg * hip_x, 0, 0.48 * s),     (sg * hip_x, 0, 0.085 * s),    f"{prefix}UpLeg")
        add_bone(f"{prefix}Foot",    (sg * hip_x, 0, 0.085 * s),    (sg * hip_x, -0.10 * s, 0.02), f"{prefix}Leg")
        add_bone(f"{prefix}ToeBase", (sg * hip_x, -0.10 * s, 0.02), (sg * hip_x, -0.17 * s, 0.02), f"{prefix}Foot")

    bpy.ops.object.mode_set(mode="OBJECT")
    return arm_obj


def bind_mesh_with_auto_weights_and_repair(mesh_obj: bpy.types.Object, arm_obj: bpy.types.Object):
    """Parents mesh to armature with Automatic Weights, then repairs any unweighted island (e.g. hat/shoe)."""
    bpy.ops.object.select_all(action="DESELECT")
    mesh_obj.select_set(True)
    arm_obj.select_set(True)
    bpy.context.view_layer.objects.active = arm_obj
    try:
        bpy.ops.object.parent_set(type="ARMATURE_AUTO")
    except Exception as exc:
        print(f"  [warn] ARMATURE_AUTO failed ({exc}); using pure nearest-bone skinning")
        bpy.ops.object.parent_set(type="ARMATURE_NAME")

    # Ensure every vertex group exists
    for b in arm_obj.data.bones:
        if b.name not in mesh_obj.vertex_groups:
            mesh_obj.vertex_groups.new(name=b.name)

    # Precompute bone segments in mesh local space
    segs = []
    for b in arm_obj.data.bones:
        segs.append((b.name, b.head_local.copy(), b.tail_local.copy()))

    def dist_to_seg(p: Vector, a: Vector, b: Vector) -> float:
        ab = b - a
        l2 = ab.length_squared
        if l2 < 1e-8:
            return (p - a).length
        t = max(0.0, min(1.0, (p - a).dot(ab) / l2))
        return (p - (a + ab * t)).length

    repaired = 0
    for v in mesh_obj.data.vertices:
        total_w = sum(g.weight for g in v.groups)
        # Force headgear vertices above z=1.55m cleanly onto Head bone
        if v.co.z > 1.54 and abs(v.co.x) < 0.28:
            for g in list(v.groups):
                mesh_obj.vertex_groups[g.group].remove([v.index])
            mesh_obj.vertex_groups["Head"].add([v.index], 1.0, "REPLACE")
            continue
        if total_w < 0.05:
            best_b = min(segs, key=lambda s: dist_to_seg(v.co, s[1], s[2]))[0]
            mesh_obj.vertex_groups[best_b].add([v.index], 1.0, "REPLACE")
            repaired += 1
    if repaired:
        print(f"  [rig] Repaired {repaired} unweighted vertices on {mesh_obj.name}")


def load_mixamo_clips() -> Dict[str, Tuple[bpy.types.Action, bpy.types.Object]]:
    clips = {}
    for clip_name, fname in CLIP_SPECS:
        fpath = MIXAMO_DIR / fname
        if not fpath.exists():
            raise FileNotFoundError(f"Missing Mixamo clip: {fpath}")
        before_objs = set(bpy.data.objects)
        before_acts = set(bpy.data.actions)
        bpy.ops.import_scene.fbx(filepath=str(fpath), automatic_bone_orientation=False)
        new_objs = [o for o in bpy.data.objects if o not in before_objs]
        new_acts = [a for a in bpy.data.actions if a not in before_acts]
        arm = next(o for o in new_objs if o.type == "ARMATURE")
        for o in new_objs:
            if o.type == "MESH":
                bpy.data.objects.remove(o, do_unlink=True)
        arm.hide_render = True
        act = new_acts[0]
        act.name = "SRC_" + clip_name
        clips[clip_name] = (act, arm)
    return clips


def retarget_clips_and_export_fbx(
    arm_obj: bpy.types.Object,
    mesh_objs: List[bpy.types.Object],
    clips: Dict[str, Tuple[bpy.types.Action, bpy.types.Object]],
    out_fbx: Path,
    arm_drop: float = 8.0,
):
    scene = bpy.context.scene
    scene.render.fps = 30
    baked_actions = []

    for clip_name, (src_act, src_arm) in clips.items():
        baked = rig.retarget(src_arm, arm_obj, src_act, scene, clip_name, arm_drop=arm_drop, keep_torso=True)
        baked_actions.append(baked)

    # Push all 4 actions to NLA tracks so Unity FBX importer sees 4 clean clips (Idle, Walk, Sit_Idle, Talk)
    ad = arm_obj.animation_data or arm_obj.animation_data_create()
    ad.action = baked_actions[0]
    while len(ad.nla_tracks) > 0:
        ad.nla_tracks.remove(ad.nla_tracks[0])
    for act in baked_actions:
        tr = ad.nla_tracks.new()
        tr.name = act.name
        f0, f1 = act.frame_range
        tr.strips.new(act.name, int(round(f0)), act)

    # Remove source Mixamo armatures & source actions before exporting
    for _, src_arm in clips.values():
        bpy.data.objects.remove(src_arm, do_unlink=True)
    for act in list(bpy.data.actions):
        if act.name.startswith("SRC_"):
            bpy.data.actions.remove(act, do_unlink=True)

    # Export only target armature + its skinned meshes
    bpy.ops.object.select_all(action="DESELECT")
    arm_obj.select_set(True)
    for m in mesh_objs:
        m.select_set(True)
    bpy.context.view_layer.objects.active = arm_obj

    out_fbx.parent.mkdir(parents=True, exist_ok=True)
    bpy.ops.export_scene.fbx(
        filepath=str(out_fbx),
        use_selection=True,
        axis_forward="-Z",
        axis_up="Y",
        apply_unit_scale=True,
        apply_scale_options="FBX_SCALE_ALL",
        bake_space_transform=False,
        object_types={"ARMATURE", "MESH"},
        mesh_smooth_type="FACE",
        add_leaf_bones=False,
        bake_anim=True,
        bake_anim_use_all_bones=True,
        bake_anim_use_nla_strips=True,
        bake_anim_use_all_actions=False,
        bake_anim_step=1.0,
        bake_anim_simplify_factor=0.5,
    )
    tri_total = sum(sum(len(p.vertices) - 2 for p in m.data.polygons) for m in mesh_objs)
    print(f"[PS2-RIG] Exported {out_fbx.name} (tris={tri_total}, clips={[a.name for a in baked_actions]})")


def process_obj_characters():
    for char_id, obj_file, tex_file, target_h in OBJ_CHARACTERS:
        bpy.ops.wm.read_factory_settings(use_empty=True)
        mesh_obj = import_obj_clean(OBJS_DIR / obj_file)
        mesh_obj.name = f"{char_id}_Mesh"

        # Assign clean named material so Unity remaps to M_PS2_<char_id>
        mat_name = f"M_PS2_{char_id}"
        mat = bpy.data.materials.new(mat_name)
        mat.use_nodes = True
        mesh_obj.data.materials.clear()
        mesh_obj.data.materials.append(mat)

        # Copy 256x256 PS2 texture directly to Unity Textures folder
        OUT_TEX.mkdir(parents=True, exist_ok=True)
        (OUT_TEX / f"{char_id}.png").write_bytes((OBJS_DIR / tex_file).read_bytes())

        arm_obj = build_mixamo_armature_for_tpose(mesh_obj, char_id)
        bind_mesh_with_auto_weights_and_repair(mesh_obj, arm_obj)
        clips = load_mixamo_clips()
        retarget_clips_and_export_fbx(arm_obj, [mesh_obj], clips, OUT_MODELS / f"{char_id}.fbx", arm_drop=6.0)


def crunch_and_save_glb_texture(mesh_objs: List[bpy.types.Object], out_png: Path, max_px: int = 256):
    """Extracts the primary color texture from an imported Tripo GLB, crunches it to 256px PS2 res, and saves PNG."""
    for obj in mesh_objs:
        for mat in obj.data.materials:
            if not mat or not mat.node_tree:
                continue
            for nd in mat.node_tree.nodes:
                if nd.type == "TEX_IMAGE" and nd.image is not None:
                    img = nd.image
                    if max(img.size) > max_px:
                        s = max_px / max(img.size)
                        img.scale(max(8, int(img.size[0] * s)), max(8, int(img.size[1] * s)))
                    out_png.parent.mkdir(parents=True, exist_ok=True)
                    img.filepath_raw = str(out_png)
                    img.file_format = "PNG"
                    img.save()
                    return True
    return False


def attach_accessory_to_bone(
    acc_obj_path: Path,
    arm_obj: bpy.types.Object,
    bone_name: str,
    local_offset: Tuple[float, float, float],
    scale: float,
    mat: bpy.types.Material,
) -> bpy.types.Object:
    acc = import_obj_clean(acc_obj_path)
    acc.scale = (scale, scale, scale)
    bpy.ops.object.select_all(action="DESELECT")
    acc.select_set(True)
    bpy.context.view_layer.objects.active = acc
    bpy.ops.object.transform_apply(location=False, rotation=False, scale=True)

    # Place accessory at target bone head + offset in armature space, and skin 100% to that single bone
    b = arm_obj.data.bones[bone_name]
    b_pos = arm_obj.matrix_world @ b.head_local
    acc.location = b_pos + Vector((local_offset[0], local_offset[2], local_offset[1]))
    bpy.ops.object.transform_apply(location=True, rotation=False, scale=False)

    acc.data.materials.clear()
    acc.data.materials.append(mat)
    acc.parent = arm_obj
    mod = acc.modifiers.new("Armature", "ARMATURE")
    mod.object = arm_obj
    vg = acc.vertex_groups.new(name=bone_name)
    vg.add([v.index for v in acc.data.vertices], 1.0, "REPLACE")
    return acc


def process_localized_tripo_characters():
    OUT_TEX.mkdir(parents=True, exist_ok=True)
    (OUT_TEX / "acc_vn_props.png").write_bytes((OBJS_DIR / "acc_vn_props.png").read_bytes())

    for char_id, glb_file, target_h, accessories in TRIPO_LOCALIZED:
        bpy.ops.wm.read_factory_settings(use_empty=True)
        before = set(bpy.data.objects)
        bpy.ops.import_scene.gltf(filepath=str(TRIPO_DIR / glb_file))
        new_objs = [o for o in bpy.data.objects if o not in before]
        for o in list(new_objs):
            if o.type == "MESH" and o.parent is None and o.name.startswith("Icosphere"):
                new_objs.remove(o)
                bpy.data.objects.remove(o, do_unlink=True)
            elif o.rotation_mode == "QUATERNION":
                e = o.rotation_quaternion.to_euler()
                o.rotation_mode = "XYZ"
                o.rotation_euler = e

        arm = next(o for o in new_objs if o.type == "ARMATURE")
        arm.name = char_id
        meshes = [o for o in new_objs if o.type == "MESH"]
        if arm.animation_data:
            arm.animation_data.action = None

        # Normalize rotation/scale and turn character to face -Y (exact kit.add_character logic)
        bpy.ops.object.select_all(action="DESELECT")
        for o in [arm] + meshes:
            o.select_set(True)
        bpy.context.view_layer.objects.active = arm
        bpy.ops.object.transform_apply(location=False, rotation=True, scale=True)

        bpy.context.view_layer.update()
        bm0 = rig.bone_map(arm)
        if "upperarm_l" in bm0 and "upperarm_r" in bm0:
            lpos = arm.matrix_world @ arm.data.bones[bm0["upperarm_l"]].head_local
            rpos = arm.matrix_world @ arm.data.bones[bm0["upperarm_r"]].head_local
            side = lpos - rpos
            ang = math.atan2(side.y, side.x)
            q = math.radians(90) * round(ang / math.radians(90))
            if abs(ang - q) < math.radians(15):
                ang = q
            if abs(ang) > math.radians(5):
                for o in [arm] + meshes:
                    if o.parent not in [arm] + meshes:
                        o.rotation_euler.z -= ang
                bpy.ops.object.select_all(action="DESELECT")
                for o in [arm] + meshes:
                    o.select_set(True)
                bpy.context.view_layer.objects.active = arm
                bpy.ops.object.transform_apply(location=False, rotation=True, scale=True)

        # Scale to real-world Vietnamese height & stand feet at Z=0
        bpy.context.view_layer.update()
        pts = [o.matrix_world @ Vector(c) for o in meshes for c in o.bound_box]
        min_z, max_z = min(p.z for p in pts), max(p.z for p in pts)
        sf = target_h / max(1e-4, max_z - min_z)
        arm.scale = (sf, sf, sf)
        bpy.context.view_layer.update()
        pts = [o.matrix_world @ Vector(c) for o in meshes for c in o.bound_box]
        cx = 0.5 * (min(p.x for p in pts) + max(p.x for p in pts))
        cy = 0.5 * (min(p.y for p in pts) + max(p.y for p in pts))
        arm.location = Vector((-cx, -cy, -min(p.z for p in pts)))
        bpy.ops.object.select_all(action="DESELECT")
        for o in [arm] + meshes:
            o.select_set(True)
        bpy.context.view_layer.objects.active = arm
        bpy.ops.object.transform_apply(location=True, rotation=True, scale=True)

        # Save 256px crunched texture & unify material name
        crunch_and_save_glb_texture(meshes, OUT_TEX / f"{char_id}.png", max_px=256)
        body_mat = bpy.data.materials.new(f"M_PS2_{char_id}")
        body_mat.use_nodes = True
        for m in meshes:
            m.data.materials.clear()
            m.data.materials.append(body_mat)
            for p in m.data.polygons:
                p.use_smooth = True

        # Attach Vietnamese OBJ accessories bound to Head / Spine2 bone
        acc_mat = bpy.data.materials.new("M_PS2_VN_Accessories")
        acc_mat.use_nodes = True
        bm = rig.bone_map(arm)
        for acc_file, canon_b, off, ascale in accessories:
            if canon_b in bm:
                acc_obj = attach_accessory_to_bone(OBJS_DIR / acc_file, arm, bm[canon_b], off, ascale, acc_mat)
                meshes.append(acc_obj)

        clips = load_mixamo_clips()
        retarget_clips_and_export_fbx(arm, meshes, clips, OUT_MODELS / f"{char_id}.fbx", arm_drop=8.0)


def build_posed_ps2_motorbike_vehicle():
    """
    Poses our rigged Vietnamese motorbike rider (vn_xe_om) into an authentic seated handlebar-grip
    riding posture, bakes the deformed rider mesh onto a sleek PS2 low-poly scooter chassis,
    applies Traffic/VehicleInstanced vertex colors (scooter paintable A=1.0, rider/wheels/lights A=0.0),
    normalizes strictly to [-0.5..0.5, 0..1, -0.5..0.5], and exports Veh_Motorbike.fbx.
    """
    bpy.ops.wm.read_factory_settings(use_empty=True)
    rider_mesh = import_obj_clean(OBJS_DIR / "vn_xe_om.obj")
    arm = build_mixamo_armature_for_tpose(rider_mesh, "RiderTemp")
    bind_mesh_with_auto_weights_and_repair(rider_mesh, arm)

    # Pose rider sitting on scooter: thighs forward, knees bent down to floorboard, arms reaching handlebars (-Y forward)
    bpy.context.view_layer.objects.active = arm
    bpy.ops.object.mode_set(mode="POSE")
    pb = arm.pose.bones
    for b in pb:
        b.rotation_mode = "XYZ"

    # Slight forward lean on torso
    pb["Spine"].rotation_euler = (math.radians(-12), 0, 0)
    pb["Spine1"].rotation_euler = (math.radians(-10), 0, 0)
    pb["Head"].rotation_euler = (math.radians(16), 0, 0)
    # Legs straddling scooter floorboard
    pb["LeftUpLeg"].rotation_euler = (math.radians(76), 0, math.radians(-14))
    pb["LeftLeg"].rotation_euler = (math.radians(-70), 0, 0)
    pb["RightUpLeg"].rotation_euler = (math.radians(76), 0, math.radians(14))
    pb["RightLeg"].rotation_euler = (math.radians(-70), 0, 0)

    # Aim both arms accurately DOWN and FORWARD (-Y) straight onto the handlebars using exact vector math!
    bpy.context.view_layer.update()
    for prefix, side_sign in (("Left", 1.0), ("Right", -1.0)):
        u_pb = pb[f"{prefix}Arm"]
        f_pb = pb[f"{prefix}ForeArm"]
        u_pb.rotation_mode = "QUATERNION"
        f_pb.rotation_mode = "QUATERNION"
        # Desired world direction from shoulder toward handlebar grip (slightly down & forward -Y)
        rest_dir = Vector((side_sign, 0.0, 0.0))
        target_upper = Vector((side_sign * 0.28, -0.78, -0.56)).normalized()
        u_pb.rotation_quaternion = rest_dir.rotation_difference(target_upper)
        # Bend forearm gently forward/inward onto the grip
        f_pb.rotation_quaternion = Euler((0.0, math.radians(side_sign * -18), math.radians(side_sign * 14)), "XYZ").to_quaternion()

    bpy.ops.object.mode_set(mode="OBJECT")

    # Bake posed rider mesh via depsgraph
    deps = bpy.context.evaluated_depsgraph_get()
    eval_obj = rider_mesh.evaluated_get(deps)
    rider_baked = bpy.data.meshes.new_from_object(eval_obj)

    # Build combined scooter + posed rider bmesh
    bm = bmesh.new()
    bm.from_mesh(rider_baked)
    col_layer = bm.loops.layers.color.verify()

    # Position rider cleanly on seat (seat at z=0.72, y=0.18)
    min_rz = min(v.co.z for v in bm.verts)
    for v in bm.verts:
        v.co = Vector((v.co.x * 0.92, v.co.y * 0.92 + 0.16, v.co.z * 0.92 + (0.24 - min_rz)))

    # Color rider by height/zone (A=0.0 so vehicle bucket color only tints the scooter fairing!)
    for f in bm.faces:
        cz = sum(v.co.z for v in f.verts) / len(f.verts)
        if cz > 1.38:
            c = (0.14, 0.56, 0.28, 0.0)   # Helmet
        elif cz > 1.24:
            c = (0.85, 0.70, 0.57, 0.0)   # Face/neck
        elif cz > 0.72:
            c = (0.16, 0.54, 0.30, 0.0)   # Jacket
        else:
            c = (0.18, 0.21, 0.28, 0.0)   # Trousers/shoes
        for lp in f.loops:
            lp[col_layer] = c

    # Add sleek PS2 scooter chassis around rider (-Y forward)
    def add_box(x0, x1, y0, y1, z0, z1, col):
        vs = [
            bm.verts.new((x0, y0, z0)), bm.verts.new((x1, y0, z0)),
            bm.verts.new((x1, y1, z0)), bm.verts.new((x0, y1, z0)),
            bm.verts.new((x0, y0, z1)), bm.verts.new((x1, y0, z1)),
            bm.verts.new((x1, y1, z1)), bm.verts.new((x0, y1, z1)),
        ]
        for idxs in [(0, 1, 5, 4), (2, 3, 7, 6), (3, 0, 4, 7), (1, 2, 6, 5), (4, 5, 6, 7), (3, 2, 1, 0)]:
            f = bm.faces.new([vs[k] for k in idxs])
            for lp in f.loops:
                lp[col_layer] = col

    def add_wheel(cy, cz, r, w):
        p0 = Vector((-w * 0.5, cy, cz))
        p1 = Vector((w * 0.5, cy, cz))
        ring0, ring1 = [], []
        for i in range(10):
            a = i * math.tau / 10
            dy, dz = math.cos(a) * r, math.sin(a) * r
            ring0.append(bm.verts.new((p0.x, cy + dy, cz + dz)))
            ring1.append(bm.verts.new((p1.x, cy + dy, cz + dz)))
        for i in range(10):
            n = (i + 1) % 10
            f = bm.faces.new([ring0[i], ring0[n], ring1[n], ring1[i]])
            for lp in f.loops:
                lp[col_layer] = (0.10, 0.10, 0.12, 0.0)
        for ring in (ring1, list(reversed(ring0))):
            f = bm.faces.new(ring)
            for lp in f.loops:
                lp[col_layer] = (0.68, 0.72, 0.76, 0.0)

    paint = (0.95, 0.95, 0.95, 1.0)
    dark = (0.14, 0.14, 0.16, 0.0)
    add_wheel(-0.68, 0.25, 0.25, 0.12)
    add_wheel( 0.64, 0.25, 0.25, 0.13)
    add_box(-0.22, 0.22, -0.68, -0.34, 0.34, 0.88, paint)  # Front leg shield
    add_box(-0.20, 0.20,  0.08,  0.78, 0.34, 0.70, paint)  # Rear fairing
    add_box(-0.18, 0.18, -0.36,  0.14, 0.22, 0.34, dark)   # Floorboard
    add_box(-0.17, 0.17, -0.02,  0.70, 0.68, 0.78, dark)   # Seat
    add_box(-0.36, 0.36, -0.58, -0.46, 0.88, 0.98, paint)  # Handlebars
    add_box(-0.11, 0.11, -0.71, -0.64, 0.82, 0.94, (0.98, 0.96, 0.86, 0.0))  # Headlight
    add_box(-0.11, 0.11,  0.76,  0.81, 0.56, 0.66, (0.88, 0.12, 0.10, 0.0))  # Taillight

    # Normalize strictly to X in [-0.5..0.5], Y in [-0.5..0.5], Z in [0..1]
    bmesh.ops.recalc_face_normals(bm, faces=bm.faces)
    xs = [v.co.x for v in bm.verts]
    ys = [v.co.y for v in bm.verts]
    zs = [v.co.z for v in bm.verts]
    sx = max(max(xs) - min(xs), 1e-4)
    sy = max(max(ys) - min(ys), 1e-4)
    sz = max(max(zs) - min(zs), 1e-4)
    cx, cy, min_z = 0.5 * (min(xs) + max(xs)), 0.5 * (min(ys) + max(ys)), min(zs)
    for v in bm.verts:
        v.co.x = (v.co.x - cx) / sx
        v.co.y = (v.co.y - cy) / sy
        v.co.z = (v.co.z - min_z) / sz

    bpy.ops.wm.read_factory_settings(use_empty=True)
    m = bpy.data.meshes.new("Veh_Motorbike")
    bm.to_mesh(m)
    bm.free()
    mat = bpy.data.materials.new("M_V2_Vehicle")
    mat.use_nodes = True
    m.materials.append(mat)
    for p in m.polygons:
        p.use_smooth = True
    obj = bpy.data.objects.new("Veh_Motorbike", m)
    bpy.context.collection.objects.link(obj)

    out_path = OUT_VEH / "Veh_Motorbike.fbx"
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
    print(f"[PS2-VEH] Exported upgraded Veh_Motorbike.fbx with posed PS2 rider (tris={sum(len(p.vertices)-2 for p in m.polygons)})")


def main():
    OUT_MODELS.mkdir(parents=True, exist_ok=True)
    OUT_TEX.mkdir(parents=True, exist_ok=True)
    process_obj_characters()
    process_localized_tripo_characters()
    if "--legacy-vehicles" in sys.argv:
        build_posed_ps2_motorbike_vehicle()
    print("\n[PS2-RIG] Completed all 9 rigged PS2 characters.")


if __name__ == "__main__":
    main()
