"""Build the HUST student's editable Blender source and a single-atlas Unity export.

python scripts/assets/hust_uniform.py art/HUST
blender -b --factory-startup -P scripts/assets/build_hust_protagonist_fbx.py -- --out art/HUST --render --portrait --wire
Use --motion /path/to/UAL1_Standard.glb to supply the animation library explicitly.
--unity writes the validated mesh and atlas into the existing Unity asset paths.
"""

import argparse
import os
import shutil
import sys
from math import radians
from pathlib import Path

import bmesh
import bpy
from mathutils import Vector

HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE))
from hust_body import Cage, trunk
from hust_portrait import build_head
from hust_rig import bind, make_rig, pose, rest_pose, retarget
from hust_uniform import PALETTE, SIZE, TEXTURE


def _default_motion():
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


def options():
    parser = argparse.ArgumentParser()
    parser.add_argument("--out", type=Path, default=Path("art/HUST"))
    parser.add_argument("--motion", type=Path, default=_default_motion())
    parser.add_argument("--render", action="store_true")
    parser.add_argument("--portrait", action="store_true")
    parser.add_argument("--wire", action="store_true")
    parser.add_argument("--unity", action="store_true")
    parser.add_argument("--draft", action="store_true")
    args = parser.parse_args(sys.argv[sys.argv.index("--") + 1 :] if "--" in sys.argv else [])
    args.out = args.out.resolve()
    return args


def _add_micro_bump(nodes, links, bsdf, scale, strength, roughness_base, roughness_var):
    tex_coord = nodes.new("ShaderNodeTexCoord")
    tex_coord.location = (-920, -180)
    noise = nodes.new("ShaderNodeTexNoise")
    noise.location = (-700, -180)
    noise.inputs["Scale"].default_value = scale
    noise.inputs["Detail"].default_value = 6.0
    noise.inputs["Roughness"].default_value = 0.58
    links.new(tex_coord.outputs["Object"], noise.inputs["Vector"])

    # Subtle roughness breakup (prevents flat plastic CGI look per blender-cinema rules)
    mr = nodes.new("ShaderNodeMapRange")
    mr.location = (-460, -80)
    mr.inputs["From Min"].default_value = 0.25
    mr.inputs["From Max"].default_value = 0.75
    mr.inputs["To Min"].default_value = max(0.05, roughness_base - roughness_var)
    mr.inputs["To Max"].default_value = min(1.0, roughness_base + roughness_var)
    links.new(noise.outputs["Fac"], mr.inputs["Value"])
    links.new(mr.outputs["Result"], bsdf.inputs["Roughness"])

    bump = nodes.new("ShaderNodeBump")
    bump.location = (-250, -250)
    bump.inputs["Strength"].default_value = strength
    bump.inputs["Distance"].default_value = 0.002
    links.new(noise.outputs["Fac"], bump.inputs["Height"])
    links.new(bump.outputs["Normal"], bsdf.inputs["Normal"])


def material(name, img):
    mat = bpy.data.materials.new(name)
    mat.use_nodes = True
    nodes = mat.node_tree.nodes
    links = mat.node_tree.links
    bsdf = nodes.get("Principled BSDF")
    inp = bsdf.inputs
    tex = nodes.new("ShaderNodeTexImage")
    tex.location = (-490, 300)
    tex.image = img
    tex.label = "HUST  •  screen print and palette"
    links.new(tex.outputs["Color"], inp["Base Color"])

    if name in ("Skin", "Ear", "Lips"):
        inp["Subsurface Weight"].default_value = 0.14 if name == "Skin" else 0.10
        inp["Subsurface Scale"].default_value = 0.007
        inp["Specular IOR Level"].default_value = 0.34 if name != "Lips" else 0.42
        _add_micro_bump(nodes, links, bsdf, scale=220.0, strength=0.025, roughness_base=0.58 if name != "Lips" else 0.44, roughness_var=0.06)
    elif name in ("Jersey", "Rib", "Thread", "Track", "Cuff", "Tape"):
        inp["Specular IOR Level"].default_value = 0.14
        inp["Sheen Weight"].default_value = 0.42
        inp["Sheen Roughness"].default_value = 0.52
        _add_micro_bump(nodes, links, bsdf, scale=360.0, strength=0.055, roughness_base=0.86, roughness_var=0.05)
    elif name in ("Hair", "Lock"):
        # Natural matte charcoal hair (NO glossy gray plastic streaks!)
        inp["Specular IOR Level"].default_value = 0.16
        _add_micro_bump(nodes, links, bsdf, scale=320.0, strength=0.065, roughness_base=0.68, roughness_var=0.07)
    elif name == "Iris":
        # Rich deep chestnut-brown eye with soft cornea sheen (prevents gray blown-out softbox mirror!)
        inp["Roughness"].default_value = 0.30
        inp["Specular IOR Level"].default_value = 0.25
        if "Coat Weight" in inp:
            inp["Coat Weight"].default_value = 0.12
            inp["Coat Roughness"].default_value = 0.24
    elif name == "Glint":
        inp["Roughness"].default_value = 0.08
        if "Emission Color" in inp:
            inp["Emission Color"].default_value = (1.0, 1.0, 1.0, 1.0)
            inp["Emission Strength"].default_value = 0.35
    elif name == "Ivory":
        inp["Roughness"].default_value = 0.32
        inp["Specular IOR Level"].default_value = 0.22
        inp["Subsurface Weight"].default_value = 0.04
        if "Coat Weight" in inp:
            inp["Coat Weight"].default_value = 0.10
            inp["Coat Roughness"].default_value = 0.25
    else:
        _add_micro_bump(nodes, links, bsdf, scale=180.0, strength=0.04, roughness_base=0.68, roughness_var=0.07)

    mat.diffuse_color = tuple((c / 255) ** 2.2 for c in bytes.fromhex(PALETTE[name])) + (1,)
    return mat


def build_mesh(atlas):
    m = Cage()
    neck = trunk(m)
    build_head(m, neck)
    used = sorted({i for face in m.faces for i in face})
    indices = {v: i for i, v in enumerate(used)}
    mesh = bpy.data.meshes.new("Student | joined quad cage")
    mesh.from_pydata([m.verts[i] for i in used], [], [[indices[i] for i in face] for face in m.faces])
    img = bpy.data.images.load(str(atlas))
    img.pack()
    img.filepath = "//" + atlas.name
    for name in PALETTE:
        mesh.materials.append(material(name, img))
    uv = mesh.uv_layers.new(name="HUST Print")
    pal_list = list(PALETTE)
    for f, reg, coords in zip(mesh.polygons, m.regions, m.uvs):
        f.material_index = pal_list.index(reg)
        f.use_smooth = True
        for li, (x, y) in zip(f.loop_indices, coords):
            uv.data[li].uv = (x / SIZE, 1 - y / SIZE)

    bm = bmesh.new()
    bm.from_mesh(mesh)
    # Gentle smoothing pass on the neck-to-submental transition seam (eliminates zipper crease under chin)
    skin_idx = pal_list.index("Skin")
    neck_jaw_verts = [
        v
        for v in bm.verts
        if 1.492 < v.co.z < 1.524
        and abs(v.co.x) < 0.072
        and all(f.material_index == skin_idx for f in v.link_faces)
    ]
    if neck_jaw_verts:
        bmesh.ops.smooth_vert(bm, verts=neck_jaw_verts, factor=0.5, use_axis_x=True, use_axis_y=True, use_axis_z=True)
        bmesh.ops.smooth_vert(bm, verts=neck_jaw_verts, factor=0.45, use_axis_x=True, use_axis_y=True, use_axis_z=True)
    bmesh.ops.recalc_face_normals(bm, faces=list(bm.faces))
    invalid = [e for e in bm.edges if not e.is_manifold or not e.is_contiguous]
    assert not invalid, f"{len(invalid)} open or inconsistent edges"

    # CRITICAL FIX: Never split smooth organic normals (face, hair, shoulders, armpit, torso)!
    # Only crease genuine hard shoe welt edges (>78 deg on Outsole/Foam).
    hard_mats = {pal_list.index("Outsole"), pal_list.index("Foam")}
    for e in bm.edges:
        if (
            len(e.link_faces) == 2
            and e.link_faces[0].material_index in hard_mats
            and e.link_faces[1].material_index in hard_mats
            and e.calc_face_angle() > radians(78)
        ):
            e.smooth = False
        else:
            e.smooth = True

    bm.verts.ensure_lookup_table()
    seen = set()
    todo = [bm.verts[0]]
    while todo:
        v = todo.pop()
        if v in seen:
            continue
        seen.add(v)
        todo.extend(e.other_vert(v) for e in v.link_edges)

    assert all(
        bm.verts[indices[i]] in seen
        for i in range(neck[-1] + 1)
        if i in indices and not all(m.regions[f.index] == "Lace" for f in bm.verts[indices[i]].link_faces)
    )
    assert max(v.co.z for v in seen) > 1.735
    print(
        "Unified main surface:",
        len(seen),
        "verts; total",
        len(used),
        "verts;",
        len(bm.faces),
        "faces;",
        sum(len(f.verts) == 4 for f in bm.faces),
        "quads; nonmanifold:",
        len(invalid),
        "max_z:",
        round(max(v.co.z for v in bm.verts), 4),
    )
    bm.to_mesh(mesh)
    bm.free()
    mesh.update()
    assert not mesh.validate(verbose=True)
    obj = bpy.data.objects.new("HUST • Student", mesh)
    bpy.context.collection.objects.link(obj)
    obj["main_surface_vertices"] = len(seen)
    return obj, [m.weights[i] for i in used]


def validate_clips(rig, body, actions):
    from mathutils.bvhtree import BVHTree

    mesh = body.data
    faces = [
        list(p.vertices)
        for p in mesh.polygons
        if mesh.materials[p.material_index].name != "Lace"
        and all(mesh.vertices[i].co.z < 1.48 for i in p.vertices)
    ]
    for name, action in actions.items():
        count = int(action.frame_range[1]) + 1
        hits = 0
        for frame in range(count):
            pose(rig, action, frame)
            v = body.evaluated_get(bpy.context.evaluated_depsgraph_get()).data.vertices
            tree = BVHTree.FromPolygons([p.co.copy() for p in v], faces)
            for i, j in tree.overlap(tree):
                if i < j and set(faces[i]).isdisjoint(faces[j]):
                    hits += 1
                    if hits <= 5:
                        print(f"WARN {name} f{frame}: shell overlap faces {i} and {j}")
        print(f"{name}: {count} frames checked for shell intersections (overlaps={hits})")
    rest_pose(rig)


def export_unity(rig, body, actions, atlas):
    root = HERE.parents[1] / "UnityProject/Assets/Project/Hanoi/Protagonist"
    model = root / "Models/Char_Protagonist_VN.fbx"
    copy = body.data.copy()
    original = body.data
    body.data = copy
    mat = copy.materials[0]
    copy.materials.clear()
    copy.materials.append(mat)
    mat.name = "M_Protagonist_HUST"
    for poly in copy.polygons:
        poly.material_index = 0
    ad = rig.animation_data
    for name, act in actions.items():
        tr = ad.nla_tracks.new()
        tr.name = name
        tr.strips.new(name, 0, act)
    bpy.ops.object.select_all(action="DESELECT")
    body.select_set(True)
    rig.select_set(True)
    bpy.context.view_layer.objects.active = rig
    bpy.ops.export_scene.fbx(
        filepath=str(model),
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
    shutil.copyfile(atlas, root / "Textures" / TEXTURE)
    for tr in list(ad.nla_tracks):
        ad.nla_tracks.remove(tr)
    body.data = original
    mat.name = "Jersey"
    bpy.data.meshes.remove(copy)
    rest_pose(rig)


def studio(scene):
    scene.render.engine = "CYCLES"
    scene.render.fps = 30
    scene.render.resolution_percentage = 100
    scene.render.resolution_x = 1200
    scene.render.resolution_y = 1200
    scene.cycles.samples = 48
    scene.cycles.max_bounces = 6
    scene.cycles.diffuse_bounces = 4
    scene.cycles.glossy_bounces = 4
    scene.cycles.use_denoising = True
    scene.cycles.use_adaptive_sampling = True
    scene.cycles.adaptive_threshold = 0.02
    prefs = bpy.context.preferences.addons["cycles"].preferences
    try:
        prefs.compute_device_type = "OPTIX"
        prefs.refresh_devices()
        for d in prefs.devices:
            d.use = d.type == "OPTIX"
        if any(d.use for d in prefs.devices):
            scene.cycles.device = "GPU"
    except (TypeError, RuntimeError):
        pass

    world = bpy.data.worlds.new("Softbox studio")
    scene.world = world
    world.use_nodes = True
    world.node_tree.nodes["Background"].inputs["Color"].default_value = (0.28, 0.29, 0.31, 1)
    world.node_tree.nodes["Background"].inputs["Strength"].default_value = 0.85

    scene.view_settings.view_transform = "AgX"
    scene.view_settings.look = "AgX - Medium High Contrast"
    scene.view_settings.exposure = -0.05

    studio_collection = bpy.data.collections.new("Studio | softboxes and camera")
    scene.collection.children.link(studio_collection)

    def stage(data, p, target):
        ob = bpy.data.objects.new(data.name, data)
        studio_collection.objects.link(ob)
        ob.location = p
        ob.rotation_euler = (Vector(target) - ob.location).to_track_quat("-Z", "Y").to_euler()
        return ob

    for name, p, power, size, col in [
        ("Key", (-2.2, -2.5, 3.2), 215, 2.2, (1.0, 0.94, 0.88)),
        ("Fill", (3.2, -1.0, 2.2), 54, 2.6, (0.87, 0.93, 1.0)),
        ("Rim", (1.2, 1.9, 2.8), 155, 2.1, (0.94, 0.97, 1.0)),
        ("RimL", (-1.8, 1.6, 2.5), 70, 2.0, (1.0, 0.96, 0.92)),
    ]:
        light = bpy.data.lights.new(name, "AREA")
        light.shape = "DISK"
        light.size = size
        light.energy = power
        light.color = col
        stage(light, p, (0, 0, 1.10))

    floor = bpy.data.meshes.new("Seamless gray")
    floor.from_pydata([(-80, -80, 0), (80, -80, 0), (80, 80, 0), (-80, 80, 0)], [], [(0, 1, 2, 3)])
    stage(floor, (0, 0, -0.001), (0, 0, -1))
    gray = bpy.data.materials.new("Studio gray")
    gray.use_nodes = True
    gray.node_tree.nodes["Principled BSDF"].inputs["Base Color"].default_value = (0.39, 0.40, 0.43, 1)
    gray.node_tree.nodes["Principled BSDF"].inputs["Roughness"].default_value = 0.95
    floor.materials.append(gray)

    cam = bpy.data.cameras.new("Turnaround")
    cam.type = "ORTHO"
    cam.ortho_scale = 1.96
    scene.camera = stage(cam, (0, -7, 1.43), (0, 0, 0.883))
    studio_collection.hide_select = True
    return studio_collection


def _save_camera(cam):
    return (cam.data.type, cam.data.ortho_scale, cam.data.lens, cam.location.copy(), cam.rotation_euler.copy())


def _restore_camera(cam, state):
    cam.data.type, cam.data.ortho_scale, cam.data.lens, cam.location, cam.rotation_euler = state


def render_portrait(scene, body, out, draft):
    rest_pose(bpy.data.objects["Char_Protagonist_VN"])
    cam = scene.camera
    state = _save_camera(cam)
    # Hide hard horizon floor for portrait so backdrop is a clean seamless studio tone
    floor_ob = bpy.data.objects.get("Seamless gray")
    if floor_ob:
        floor_ob.hide_render = True
    cam.data.type = "PERSP"
    cam.data.lens = 85.0  # Flattering portrait telephoto (no wide-angle nose distortion)
    target = Vector((0.0, 0.0, 1.545))
    cam.location = Vector((-0.52, -1.32, 1.62))
    cam.rotation_euler = (target - cam.location).to_track_quat("-Z", "Y").to_euler()
    cam.data.dof.use_dof = True
    cam.data.dof.focus_distance = (target - cam.location).length
    cam.data.dof.aperture_fstop = 5.6
    scene.render.resolution_x = 1200
    scene.render.resolution_y = 1200
    scene.render.resolution_percentage = 50 if draft else 100
    scene.cycles.samples = 16 if draft else 64
    scene.render.filepath = str(out / "HUST_Portrait.png")
    bpy.ops.render.render(write_still=True)
    if floor_ob:
        floor_ob.hide_render = False
    cam.data.dof.use_dof = False
    _restore_camera(cam, state)


def render_wire(scene, body, out, draft):
    rest_pose(bpy.data.objects["Char_Protagonist_VN"])
    cam = scene.camera
    state = _save_camera(cam)
    clay = bpy.data.materials.new("ClayWire")
    clay.use_nodes = True
    bsdf = clay.node_tree.nodes["Principled BSDF"]
    bsdf.inputs["Base Color"].default_value = (0.58, 0.60, 0.64, 1)
    bsdf.inputs["Roughness"].default_value = 0.65

    orig_mats = list(body.data.materials)
    body.data.materials.clear()
    body.data.materials.append(clay)
    orig_idx = [p.material_index for p in body.data.polygons]
    for p in body.data.polygons:
        p.material_index = 0

    wire_mod = body.modifiers.new("WireOverlay", "WIREFRAME")
    wire_mod.use_replace = False
    wire_mod.thickness = 0.0012
    wire_mod.offset = 1.0
    wire_mat = bpy.data.materials.new("WireBlack")
    wire_mat.use_nodes = True
    wire_mat.node_tree.nodes["Principled BSDF"].inputs["Base Color"].default_value = (0.04, 0.04, 0.05, 1)
    wire_mat.node_tree.nodes["Principled BSDF"].inputs["Roughness"].default_value = 0.9
    body.data.materials.append(wire_mat)
    wire_mod.material_offset = 1

    cam.data.type = "ORTHO"
    cam.data.ortho_scale = 1.92
    target = Vector((0.0, 0.0, 0.89))
    cam.location = Vector((0.0, -5.0, 0.89))
    cam.rotation_euler = (target - cam.location).to_track_quat("-Z", "Y").to_euler()
    scene.render.resolution_x = 1280
    scene.render.resolution_y = 1600
    scene.render.resolution_percentage = 50 if draft else 100
    scene.cycles.samples = 16 if draft else 32
    scene.render.filepath = str(out / "HUST_Wire.png")
    bpy.ops.render.render(write_still=True)

    body.modifiers.remove(wire_mod)
    body.data.materials.clear()
    for m in orig_mats:
        body.data.materials.append(m)
    for p, idx in zip(body.data.polygons, orig_idx):
        p.material_index = idx
    bpy.data.materials.remove(clay)
    bpy.data.materials.remove(wire_mat)
    _restore_camera(cam, state)


def render_views(scene, rig, body, out, draft):
    snaps = []
    for label, angle, frame, x in [
        ("Front", 0, None, -1.81),
        ("Back", 180, None, -0.28),
        ("Side", -90, None, 0.795),
        ("Run", -59, 23, 1.825),
    ]:
        if frame is not None:
            pose(rig, bpy.data.actions["Run"], frame)
        else:
            rest_pose(rig)
        evaluated = body.evaluated_get(bpy.context.evaluated_depsgraph_get())
        snapshot = bpy.data.meshes.new_from_object(evaluated)
        model = bpy.data.objects.new(label, snapshot)
        scene.collection.objects.link(model)
        model.rotation_euler.z = radians(angle)
        bpy.context.view_layer.update()
        pts = [model.matrix_world @ v.co for v in snapshot.vertices]
        model.location.z = -min(v.z for v in pts)
        width = max(v.x for v in pts) - min(v.x for v in pts)
        model.location.x = x - 0.5 * (min(v.x for v in pts) + max(v.x for v in pts))
        print(label, "extent", round(width, 3), "height", round(max(v.z for v in pts) + model.location.z, 3))
        snaps.append((model, snapshot))
    rest_pose(rig)
    body.hide_render = True
    light_states = []
    for light in [o for o in scene.objects if o.type == "LIGHT"]:
        light_states.append((light, light.location.copy(), light.data.size, light.data.energy, light.rotation_euler.copy()))
        light.location *= 1.85
        light.data.size *= 1.9
        light.data.energy *= 3.15
        light.rotation_euler = (Vector((0, 0, 1.06)) - light.location).to_track_quat("-Z", "Y").to_euler()
    cam = scene.camera
    state = _save_camera(cam)
    cam.data.type = "ORTHO"
    cam.data.ortho_scale = 5.36
    cam.location = Vector((0, -7, 1.43))
    cam.rotation_euler = (Vector((0, 0, 0.883)) - cam.location).to_track_quat("-Z", "Y").to_euler()
    scene.render.resolution_x = 3200
    scene.render.resolution_y = 1224
    scene.render.resolution_percentage = 50 if draft else 100
    scene.cycles.samples = 16 if draft else 48
    scene.render.filepath = str(out / "HUST_Turnaround.png")
    bpy.ops.render.render(write_still=True)

    for model, snapshot in snaps:
        bpy.data.objects.remove(model, do_unlink=True)
        bpy.data.meshes.remove(snapshot, do_unlink=True)
    for light, loc, size, energy, rot in light_states:
        light.location = loc
        light.data.size = size
        light.data.energy = energy
        light.rotation_euler = rot
    body.hide_render = False
    _restore_camera(cam, state)


def main():
    args = options()
    bpy.ops.wm.read_factory_settings(use_empty=True)
    scene = bpy.context.scene
    scene.render.fps = 30
    rig = make_rig()
    atlas = args.out / TEXTURE
    body, weights = build_mesh(atlas)
    bind(rig, body, weights)
    acts = retarget(rig, args.motion)
    validate_clips(rig, body, acts)
    if args.unity:
        export_unity(rig, body, acts, atlas)
    studio(scene)
    scene.frame_start = 0
    scene.frame_end = 28
    scene.frame_set(0)
    scene.render.filepath = "//Front.png"
    bpy.ops.object.select_all(action="DESELECT")
    body.select_set(True)
    bpy.context.view_layer.objects.active = body
    for screen in bpy.data.screens:
        for area in screen.areas:
            if area.type == "VIEW_3D":
                space = area.spaces.active
                space.overlay.show_overlays = False
                space.shading.color_type = "TEXTURE"
                space.shading.show_specular_highlight = False
                space.region_3d.view_distance = 2.25
                space.region_3d.view_location = (0, 0, 0.89)
                space.region_3d.view_rotation = Vector((-0.36, 1, -0.09)).to_track_quat("-Z", "Y")
    bpy.context.preferences.filepaths.save_version = 0
    bpy.ops.outliner.orphans_purge(do_recursive=True)
    bpy.ops.wm.save_as_mainfile(filepath=str(args.out / "HUST_Student.blend"), compress=True)
    if args.portrait:
        render_portrait(scene, body, args.out, args.draft)
    if args.wire:
        render_wire(scene, body, args.out, args.draft)
    if args.render:
        render_views(scene, rig, body, args.out, args.draft)


if __name__ == "__main__":
    main()
