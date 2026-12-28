"""Mixamo body hierarchy. UAL supplies motion only, never geometry or weights."""

from math import cos, pi, sin

import bpy
from hust_body import SIDES, skeleton
from mathutils import Matrix, Quaternion, Vector

CLIPS = {
    "Idle": "Idle_Loop",
    "Walk": "Walk_Loop",
    "Run": "Jog_Fwd_Loop",
    "Jump": "Jump_Start",
    "HitStumble": "Hit_Chest",
}


def make_rig():
    data = bpy.data.armatures.new("HUST | A-pose")
    rig = bpy.data.objects.new("Char_Protagonist_VN", data)
    bpy.context.collection.objects.link(rig)
    bpy.context.view_layer.objects.active = rig
    rig.select_set(True)
    bpy.ops.object.mode_set(mode="EDIT")
    for name, parent, head, tail in skeleton():
        b = data.edit_bones.new(name)
        b.head = head
        b.tail = tail
        if parent:
            b.parent = data.edit_bones[parent]
            b.use_connect = (b.parent.tail - b.head).length < 1e-6
    bpy.ops.object.mode_set(mode="OBJECT")
    data.display_type = "STICK"
    return rig


def _relax(mesh, weights):
    # Use edge neighbours, never spatial neighbours across the air gap at a joint.
    neighbours = [[] for v in mesh.vertices]
    for edge in mesh.edges:
        i, j = edge.vertices
        neighbours[i].append(j)
        neighbours[j].append(i)
    regions = []
    for v in mesh.vertices:
        x, _, z = v.co
        if 0.66 < z < 0.918 and abs(x) < 0.125:
            regions.append((v.index, 2))
        if 1.19 < z < 1.42 and 0.106 < abs(x) < 0.28:
            regions.append((v.index, 6))
    for step in range(6):
        relaxed = weights.copy()
        for i, iterations in regions:
            if step >= iterations:
                continue
            w = {name: 0.28 * value for name, value in weights[i].items()}
            for j in neighbours[i]:
                for name, value in weights[j].items():
                    w[name] = w.get(name, 0) + 0.72 * value / len(neighbours[i])
            top = sorted(w.items(), key=lambda pair: -pair[1])[:4]
            total = sum(value for _, value in top)
            relaxed[i] = {name: value / total for name, value in top}
        weights = relaxed
    return weights


def bind(rig, body, weights):
    # Generate heat weights before applying the joint-specific envelopes. Restrict their
    # influence to the correct chain: armpits and adjacent thighs must not cross-bind.
    bpy.ops.object.select_all(action="DESELECT")
    body.select_set(True)
    rig.select_set(True)
    bpy.context.view_layer.objects.active = rig
    bpy.ops.object.parent_set(type="ARMATURE_AUTO")
    groups = body.vertex_groups
    for b in rig.data.bones:
        if b.name not in groups:
            groups.new(name=b.name)
    initial = []
    for v in body.data.vertices:
        initial.append({groups[g.group].name: g.weight for g in v.groups if g.weight > 0.0001})
    for g in groups:
        g.remove(list(range(len(initial))))
    refined = []
    for auto, envelope in zip(initial, weights):
        w = {k: v for k, v in envelope.items() if v > 1e-5}
        valid = sum(auto.get(k, 0) for k in w)
        factor = 0.08 if valid > 0.1 and len(w) > 1 and "Neck" not in w else 0.0
        refined.append(
            {k: (1 - factor) * x + factor * auto.get(k, 0) / max(valid, 0.001) for k, x in w.items()}
        )
    for i, w in enumerate(_relax(body.data, refined)):
        for name, value in w.items():
            groups[name].add([i], value, "REPLACE")
    assert all(abs(sum(g.weight for g in v.groups) - 1) < 0.0001 for v in body.data.vertices)
    print(
        "Heat assignment:",
        sum(bool(w) for w in initial),
        "of",
        len(initial),
        "vertices. Final weights normalized.",
    )
    body.modifiers[0].use_deform_preserve_volume = False  # Match Unity linear skinning.
    body.modifiers[0].name = "Skin | A-pose"


def _bone_mapping():
    mapping = {
        "Hips": "pelvis",
        "Spine": "spine_01",
        "Spine1": "spine_02",
        "Spine2": "spine_03",
        "Neck": "neck_01",
        "Head": "Head",
    }
    offsets = {}
    for s, side in SIDES:
        for dst, src in [
            ("Shoulder", "clavicle"),
            ("Arm", "upperarm"),
            ("ForeArm", "lowerarm"),
            ("Hand", "hand"),
            ("UpLeg", "thigh"),
            ("Leg", "calf"),
            ("Foot", "foot"),
            ("ToeBase", "ball"),
        ]:
            mapping[side + dst] = src + ("_l" if s == 1 else "_r")
            if dst in ("Arm", "ForeArm", "Hand"):
                offsets[side + dst] = Quaternion((0, 1, 0), -s * pi / 4)
    return mapping, offsets


def retarget(rig, path):
    # Sample world-space rest deltas to make the source T-pose and target A-pose
    # independent of both bone rolls and the glTF armature's coordinate system.
    scene = bpy.context.scene
    before = set(bpy.data.objects)
    bpy.ops.import_scene.gltf(filepath=str(path))
    imported = set(bpy.data.objects) - before
    src = next(o for o in imported if o.type == "ARMATURE")
    for obj in imported:
        if obj.type == "MESH":
            obj.hide_set(True)
    mapping, offsets = _bone_mapping()
    rest = {b.name: b.matrix_local.to_quaternion() for b in rig.data.bones}
    srest = {b.name: (src.matrix_world @ b.matrix_local).to_quaternion().inverted() for b in src.data.bones}
    base = src.matrix_world @ src.data.bones["pelvis"].head_local
    actions = {}
    for name, take in CLIPS.items():
        src.animation_data.action = bpy.data.actions[take]
        duration = round(src.animation_data.action.frame_range[1])
        rig.animation_data_create().action = None
        previous = {}
        for f in range(duration + 1):
            scene.frame_set(f)
            pose = {}
            for b in rig.pose.bones:
                key = b.name
                source = mapping[key]
                motion = (src.matrix_world @ src.pose.bones[source].matrix).to_quaternion() @ srest[source]
                # Keep the thicker sleeve clear of the ribs when the arms lower.
                if key.endswith(("Arm", "Hand")):
                    sign = 1 if key.startswith("Left") else -1
                    lift = {"Run": 0.048, "Jump": 0.205}.get(name, 0.10)
                    motion = Quaternion((0, 1, 0), -sign * lift) @ motion
                    if name == "Run":
                        # Lead with the wrist on the forward swing; relax the trailing arm.
                        swing = src.pose.bones["lowerarm_" + ("l" if sign > 0 else "r")].head
                        lead = max(0.0, min(1.0, 0.5 - 3.2 * (src.matrix_world @ swing).y))
                        # Guide the existing swing towards a relaxed distance-running form.
                        # Rotate the long axis without replacing the source's wrist twist.
                        pitch = (
                            (0.94 - 1.43 * lead)
                            if key.endswith(("LeftArm", "RightArm"))
                            else (-0.60 - 1.44 * lead)
                        )
                        side = 0.36 * sign if key.endswith(("LeftArm", "RightArm")) else -0.065 * sign
                        aim = Vector((side, sin(pitch), -cos(pitch))).normalized()
                        align = (motion @ Vector((sign, 0, 0))).rotation_difference(aim)
                        motion = Quaternion().slerp(align, 0.86) @ motion
                if name in ("Run", "Jump") and key.endswith("UpLeg"):
                    # Leave room for the fabric between the pelvis and the lifted thigh.
                    forward = -(motion @ Vector((0, 0, -1))).y
                    motion = Quaternion((1, 0, 0), max(0, forward - 0.72) * 0.85) @ motion
                if (
                    name in ("Run", "Jump")
                    and key.endswith(("Leg", "Foot", "ToeBase"))
                    and not key.endswith("UpLeg")
                ):
                    # The source has bare, thin calves. Limit heel recovery for baggy cloth.
                    leg = "Left" if key.startswith("Left") else "Right"
                    upper = pose[leg + "UpLeg"] @ rest[leg + "UpLeg"].inverted()
                    lower_name = mapping[leg + "Leg"]
                    lower = (src.matrix_world @ src.pose.bones[lower_name].matrix).to_quaternion() @ srest[
                        lower_name
                    ]
                    flex = (upper @ Vector((0, 0, -1))).angle(lower @ Vector((0, 0, -1)))
                    if flex > 1.53:
                        # Match the shank, shoe and toe rotations to preserve ankle flex.
                        if name == "Jump":
                            axis = (lower @ Vector((0, 0, -1))).cross(upper @ Vector((0, 0, -1)))
                            motion = Quaternion(axis.normalized(), flex - 1.53) @ motion
                        else:
                            motion = Quaternion((1, 0, 0), -(flex - 1.53) * 0.94) @ motion
                if name == "Jump" and key in ("Neck", "LeftFoot", "RightFoot", "LeftToeBase", "RightToeBase"):
                    # Damp the initial deep crouch at the raised collar and trainer cuff.
                    parent = (
                        "Spine2" if key == "Neck" else ("LeftLeg" if key.startswith("Left") else "RightLeg")
                    )
                    inherit = pose[parent] @ rest[parent].inverted()
                    motion = motion.slerp(inherit, (0.55 if key == "Neck" else 0.35) * max(0.0, 1 - f / 4))
                pose[key] = motion @ offsets.get(key, Quaternion()) @ rest[key]
                if b.parent:
                    p = b.parent.name
                    local = rest[key].inverted() @ rest[p] @ pose[p].inverted() @ pose[key]
                else:
                    local = rest[key].inverted() @ pose[key]
                    dp = (src.matrix_world @ src.pose.bones[source].head - base) * 0.99
                    dp.z += 0.008
                    b.location = rest[key].inverted() @ dp
                    b.keyframe_insert("location", frame=f, group=key)
                if key in previous and previous[key].dot(local) < 0:
                    local.negate()
                previous[key] = local.copy()
                b.rotation_quaternion = local
                b.keyframe_insert("rotation_quaternion", frame=f, group=key)
        act = rig.animation_data.action
        # Keep foot plants on the floor after retargeting different tibia lengths.
        mesh = next(o for o in rig.children if o.type == "MESH")
        soles = [v.index for v in mesh.data.vertices if v.co.z < 0.021]
        for f in range(duration + 1):
            scene.frame_set(f)
            points = mesh.evaluated_get(bpy.context.evaluated_depsgraph_get()).data.vertices
            floor = min(points[i].co.z for i in soles)
            if floor < 0 or name in ("Idle", "Walk", "HitStumble"):
                hips = rig.pose.bones["Hips"]
                hips.location += rest["Hips"].inverted() @ Vector((0, 0, -floor))
                hips.keyframe_insert("location", frame=f, group="Hips")
        act.name = name
        act.use_fake_user = True
        actions[name] = act
    for obj in imported:
        bpy.data.objects.remove(obj, do_unlink=True)
    for act in list(bpy.data.actions):
        if act not in actions.values():
            bpy.data.actions.remove(act, do_unlink=True)
    for collection in list(bpy.data.collections):
        if not collection.all_objects:
            bpy.data.collections.remove(collection)
    rest_pose(rig)
    return actions


def rest_pose(rig):
    rig.animation_data.action = None
    for b in rig.pose.bones:
        b.matrix_basis = Matrix.Identity(4)
    bpy.context.view_layer.update()


def pose(rig, action, frame):
    rig.animation_data.action = action
    bpy.context.scene.frame_set(frame)
    bpy.context.view_layer.update()
