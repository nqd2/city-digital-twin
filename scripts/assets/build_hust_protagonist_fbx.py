"""Build the HUST student's editable Blender source and a single-atlas Unity export.

python scripts/assets/hust_uniform.py art/HUST
blender -b --factory-startup -P scripts/assets/build_hust_protagonist_fbx.py -- --out art/HUST --render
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


def options():
    parser = argparse.ArgumentParser()
    parser.add_argument("--out", type=Path, default=Path("art/HUST"))
    skills = Path.home() / ".gemini/config/plugins/tech-talk-tiktok/skills/ps2-story-shorts"
    path = Path(os.environ.get("PS2_STORY_SHORTS_DIR", skills)) / "assets/animations/UAL1_Standard.glb"
    parser.add_argument("--motion", type=Path, default=path)
    parser.add_argument("--render", action="store_true")
    parser.add_argument("--unity", action="store_true")
    parser.add_argument("--draft", action="store_true")
    args = parser.parse_args(sys.argv[sys.argv.index("--") + 1 :] if "--" in sys.argv else [])
    args.out = args.out.resolve()
    return args


def material(name, img):
    mat = bpy.data.materials.new(name)
    mat.use_nodes = True
    nodes = mat.node_tree.nodes
    bsdf = nodes.get("Principled BSDF")
    inp = bsdf.inputs
    tex = nodes.new("ShaderNodeTexImage")
    tex.location = (-490, 300)
    tex.image = img
    tex.label = "HUST  •  screen print and palette"
    mat.node_tree.links.new(tex.outputs["Color"], inp["Base Color"])
    if name in ("Skin", "Ear", "Lips"):
        inp["Roughness"].default_value = 0.70
        inp["Subsurface Weight"].default_value = 0.10
        inp["Subsurface Scale"].default_value = 0.008
    elif name in ("Jersey", "Rib", "Thread", "Track", "Cuff", "Tape"):
        inp["Roughness"].default_value = 0.90
        inp["Specular IOR Level"].default_value = 0.15
        inp["Sheen Weight"].default_value = 0.30
        inp["Sheen Roughness"].default_value = 0.57
    elif name in ("Hair", "Lock"):
        inp["Roughness"].default_value = 0.6
        inp["Specular IOR Level"].default_value = 0.26
    else:
        inp["Roughness"].default_value = 0.72 if name not in ("Iris", "Glint") else 0.36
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
    for f, reg, coords in zip(mesh.polygons, m.regions, m.uvs):
        f.material_index = list(PALETTE).index(reg)
        f.use_smooth = True
        for li, (x, y) in zip(f.loop_indices, coords):
            uv.data[li].uv = (x / SIZE, 1 - y / SIZE)
    bm = bmesh.new()
    bm.from_mesh(mesh)
    bmesh.ops.recalc_face_normals(bm, faces=list(bm.faces))
    invalid = [e for e in bm.edges if not e.is_manifold or not e.is_contiguous]
    assert not invalid, f"{len(invalid)} open or inconsistent edges"
    for e in bm.edges:
        if e.calc_face_angle() > radians(55):
            e.smooth = False
    bm.verts.ensure_lookup_table()
    seen = set()
    todo = [bm.verts[0]]
    while todo:
        v = todo.pop()
        if v in seen:
            continue
        seen.add(v)
        todo.extend(e.other_vert(v) for e in v.link_edges)
    # The full body including the cranium must be connected; eyes, locks and
    # laces are intentional detail islands in the same weighted object.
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
    """Check the moving shell, excluding inset laces and separate portrait details."""
    from mathutils.bvhtree import BVHTree

    mesh = body.data
    faces = [
        list(p.vertices)
        for p in mesh.polygons
        if mesh.materials[p.material_index].name != "Lace"
        and all(mesh.vertices[i].co.z < 1.5 for i in p.vertices)
    ]
    for name, action in actions.items():
        count = int(action.frame_range[1]) + 1
        for frame in range(count):
            pose(rig, action, frame)
            v = body.evaluated_get(bpy.context.evaluated_depsgraph_get()).data.vertices
            tree = BVHTree.FromPolygons([p.co.copy() for p in v], faces)
            for i, j in tree.overlap(tree):
                if i < j and set(faces[i]).isdisjoint(faces[j]):
                    raise ValueError(f"{name} {frame}: shell intersection between faces {i} and {j}")
        print(f"{name}: {count} frames checked for shell intersections")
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
    scene.render.resolution_x = 1000
    scene.render.resolution_y = 2000
    scene.cycles.samples = 32
    scene.cycles.max_bounces = 4
    scene.cycles.use_denoising = True
    scene.cycles.use_adaptive_sampling = True
    scene.cycles.adaptive_threshold = 0.03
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
    world.node_tree.nodes["Background"].inputs["Color"].default_value = (0.26, 0.26, 0.26, 1)
    scene.view_settings.view_transform = "AgX"
    scene.view_settings.look = "AgX - Medium High Contrast"
    studio_collection = bpy.data.collections.new("Studio | softboxes and camera")
    scene.collection.children.link(studio_collection)

    def stage(data, p, target):
        ob = bpy.data.objects.new(data.name, data)
        studio_collection.objects.link(ob)
        ob.location = p
        ob.rotation_euler = (Vector(target) - ob.location).to_track_quat("-Z", "Y").to_euler()
        return ob

    for name, p, power, size, col in [
        ("Key", (-2.5, -3.1, 3.5), 205, 2.5, (1, 0.93, 0.87)),
        ("Fill", (2.5, -2.1, 2.45), 61, 2.8, (0.86, 0.92, 1)),
        ("Rim", (1.3, 1.8, 3.3), 150, 2.4, (0.93, 0.97, 1)),
    ]:
        light = bpy.data.lights.new(name, "AREA")
        light.shape = "DISK"
        light.size = size
        light.energy = power
        light.color = col
        stage(light, p, (0, 0, 1.06))
    floor = bpy.data.meshes.new("Seamless gray")
    floor.from_pydata([(-80, -80, 0), (80, -80, 0), (80, 80, 0), (-80, 80, 0)], [], [(0, 1, 2, 3)])
    stage(floor, (0, 0, -0.001), (0, 0, -1))
    gray = bpy.data.materials.new("Studio gray")
    gray.use_nodes = True
    gray.node_tree.nodes["Principled BSDF"].inputs["Base Color"].default_value = (0.41, 0.42, 0.44, 1)
    gray.node_tree.nodes["Principled BSDF"].inputs["Roughness"].default_value = 1
    floor.materials.append(gray)
    cam = bpy.data.cameras.new("Turnaround")
    cam.type = "ORTHO"
    cam.ortho_scale = 1.96
    scene.camera = stage(cam, (0, -7, 1.43), (0, 0, 0.883))
    studio_collection.hide_select = True
    return studio_collection


def render_views(scene, rig, body, out, draft):
    # Render the four evaluations on one floor, after saving the uncluttered editable rig.
    for label, angle, frame, x in [
        ("Front", 0, None, -1.81),
        ("Back", 180, None, -0.28),
        ("Side", -90, None, 0.795),
        ("Run", -59, 23, 1.825),
    ]:
        if frame is not None:
            pose(rig, bpy.data.actions["Run"], frame)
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
        print(label, "extent", width, "height", max(v.z for v in pts) + model.location.z)
    body.hide_render = True
    for light in [o for o in scene.objects if o.type == "LIGHT"]:
        light.location *= 1.85
        light.data.size *= 1.9
        light.data.energy *= 3.15
        light.rotation_euler = (Vector((0, 0, 1.06)) - light.location).to_track_quat("-Z", "Y").to_euler()
    scene.camera.data.ortho_scale = 5.36
    scene.render.resolution_x = 5360
    scene.render.resolution_y = 2050
    if draft:
        scene.cycles.samples = 8
        scene.render.resolution_percentage = 36
    scene.render.filepath = str(out / "HUST_Turnaround.png")
    bpy.ops.render.render(write_still=True)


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
    scene.render.resolution_x = 1450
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
    if args.render:
        render_views(scene, rig, body, args.out, args.draft)


if __name__ == "__main__":
    main()
