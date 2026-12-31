"""Export the 6 approved ArtReview Blender 5.3 vehicles (with riders/drivers) into
normalized GPU-instanced Unity FBX meshes matching Traffic/VehicleInstanced.

Usage:
    blender -b -t 4 -P scripts/assets/export_artreview_vehicles_to_unity.py
"""

import math
import os
import bpy
from mathutils import Vector, Matrix

ROOT = os.path.abspath(os.path.join(os.path.dirname(__file__), "..", ".."))
OUT_DIR = os.path.join(ROOT, "UnityProject", "Assets", "Project", "Hanoi", "StreetProps", "Vehicles")

PAINT_MAT_KEYWORDS = {
    "motorbike": ("factory enamel",),
    "car": ("harbour blue", "mineral bronze"),
    "bus": ("marigold",),  # Fixed Hanoi 32 Marigold yellow at runtime via TrafficVisualRenderer
}
LIGHT_MAT_KEYWORDS = (
    "fluted reflector", "ruby lens", "amber lens",
    "opal polycarbonate", "ruby acrylic", "amber marker", "reflector",
    "amber led", "ruby", "tail", "headlamp",
)


def make_mat(name, rgb, rough=0.55, metal=0.0):
    m = bpy.data.materials.new(name)
    m.use_nodes = True
    bsdf = m.node_tree.nodes.get("Principled BSDF")
    if bsdf:
        bsdf.inputs["Base Color"].default_value = (*rgb, 1.0)
        bsdf.inputs["Roughness"].default_value = rough
        bsdf.inputs["Metallic"].default_value = metal
    return m


def add_limb(col, name, p0, p1, r0, r1, mat):
    p0, p1 = Vector(p0), Vector(p1)
    d = p1 - p0
    length = d.length
    if length < 1e-4:
        return
    bpy.ops.mesh.primitive_cone_add(
        vertices=12, radius1=r0, radius2=r1, depth=length, location=(p0 + p1) * 0.5
    )
    o = bpy.context.active_object
    o.name = name
    o.rotation_euler = d.to_track_quat("Z", "Y").to_euler()
    o.data.materials.append(mat)
    for c in list(o.users_collection):
        c.objects.unlink(o)
    col.objects.link(o)


def add_sphere(col, name, loc, scale, mat):
    bpy.ops.mesh.primitive_uv_sphere_add(segments=14, ring_count=10, radius=1.0, location=loc)
    o = bpy.context.active_object
    o.name = name
    o.scale = scale
    o.data.materials.append(mat)
    for c in list(o.users_collection):
        c.objects.unlink(o)
    col.objects.link(o)


def add_motorbike_rider(kind_idx, foot_down):
    col = bpy.data.collections.new("Rider")
    bpy.context.scene.collection.children.link(col)

    jacket = make_mat("rider_jacket", (0.18, 0.36, 0.42), rough=0.62)
    helmet = make_mat("rider_helmet", (0.14, 0.16, 0.20), rough=0.26, metal=0.15)
    visor = make_mat("rider_visor", (0.02, 0.03, 0.04), rough=0.10, metal=0.20)
    skin = make_mat("rider_skin", (0.72, 0.50, 0.38), rough=0.58)
    jeans = make_mat("rider_jeans", (0.10, 0.14, 0.20), rough=0.72)
    shoe = make_mat("rider_shoe", (0.06, 0.06, 0.07), rough=0.55)

    # Motorbike coords: +X forward, Y lateral (+Y left side), +Z up (metres)
    seat_x = [-0.26, -0.25, -0.29][kind_idx]
    seat_z = [0.77, 0.76, 0.82][kind_idx]
    grip_x = [0.30, 0.29, 0.35][kind_idx]
    grip_y = 0.285
    grip_z = [1.00, 1.03, 1.07][kind_idx]
    foot_x = [-0.05, 0.02, 0.01][kind_idx]
    foot_y = [0.19, 0.16, 0.17][kind_idx]
    foot_z = [0.22, 0.29, 0.32][kind_idx]

    hip = Vector((seat_x, 0.0, seat_z + 0.06))
    chest = Vector((seat_x + 0.11, 0.0, seat_z + 0.46))
    neck = Vector((seat_x + 0.14, 0.0, seat_z + 0.56))
    head = Vector((seat_x + 0.16, 0.0, seat_z + 0.68))

    # Pelvis & torso
    add_sphere(col, "Pelvis", hip, (0.13, 0.16, 0.10), jeans)
    add_limb(col, "Torso", hip + Vector((0, 0, 0.03)), chest + Vector((0, 0, 0.05)), 0.135, 0.165, jacket)
    add_sphere(col, "Shoulders", chest + Vector((0, 0, 0.02)), (0.12, 0.21, 0.09), jacket)
    add_limb(col, "Neck", chest + Vector((0, 0, 0.06)), head - Vector((0, 0, 0.06)), 0.055, 0.05, skin)

    # Head + 3/4 Helmet + Dark Visor
    add_sphere(col, "Face", head + Vector((0.02, 0, -0.02)), (0.095, 0.088, 0.105), skin)
    add_sphere(col, "Helmet", head + Vector((-0.01, 0, 0.015)), (0.132, 0.122, 0.128), helmet)
    add_sphere(col, "Visor", head + Vector((0.085, 0, 0.005)), (0.055, 0.105, 0.052), visor)

    # Arms reaching to handlebar grips
    for s in (-1, 1):
        sh = chest + Vector((0.0, s * 0.18, 0.01))
        el = Vector((seat_x + 0.22, s * 0.25, seat_z + 0.32))
        hd = Vector((grip_x, s * grip_y, grip_z))
        add_limb(col, "UpperArm", sh, el, 0.055, 0.045, jacket)
        add_limb(col, "Forearm", el, hd, 0.044, 0.034, jacket)
        add_sphere(col, "Hand", hd, (0.042, 0.036, 0.032), skin)

    # Legs: riding vs left-foot-down when stopped!
    for s in (-1, 1):
        hp = hip + Vector((0.02, s * 0.10, -0.01))
        if foot_down and s == 1:
            # Left leg planted firmly on ground (z ~ 0.03m)
            kn = Vector((seat_x + 0.12, 0.26, 0.44))
            ft = Vector((seat_x + 0.08, 0.32, 0.045))
        else:
            kn = Vector((seat_x + 0.30, s * (foot_y + 0.03), seat_z - 0.14))
            ft = Vector((foot_x, s * foot_y, foot_z))
        add_limb(col, "Thigh", hp, kn, 0.078, 0.060, jeans)
        add_limb(col, "Shin", kn, ft, 0.056, 0.042, jeans)
        add_sphere(col, "Shoe", ft + Vector((0.04, 0, -0.01)), (0.095, 0.046, 0.042), shoe)


def add_car_driver(is_suv):
    col = bpy.data.collections.new("Driver")
    bpy.context.scene.collection.children.link(col)
    shirt = make_mat("driver_shirt", (0.14, 0.17, 0.22), rough=0.68)
    skin = make_mat("driver_skin", (0.68, 0.48, 0.36), rough=0.58)
    hair = make_mat("driver_hair", (0.04, 0.04, 0.05), rough=0.72)

    # Cars: +X forward, left seat is -Y (-0.375)
    z0 = 0.66 if is_suv else 0.58
    hip = Vector((-0.02, -0.38, z0))
    chest = Vector((0.02, -0.38, z0 + 0.36))
    head = Vector((0.05, -0.38, z0 + 0.56))
    add_limb(col, "DriverTorso", hip, chest, 0.14, 0.16, shirt)
    add_sphere(col, "DriverHead", head, (0.095, 0.088, 0.105), skin)
    add_sphere(col, "DriverHair", head + Vector((-0.015, 0, 0.025)), (0.098, 0.092, 0.088), hair)
    for dy in (-0.15, 0.15):
        sh = chest + Vector((0.0, dy, 0.0))
        hd = Vector((0.52, -0.41 + dy * 0.85, z0 + 0.28))
        add_limb(col, "DriverArm", sh, hd, 0.05, 0.038, shirt)


def add_bus_driver():
    col = bpy.data.collections.new("BusDriver")
    bpy.context.scene.collection.children.link(col)
    shirt = make_mat("bus_driver_shirt", (0.20, 0.36, 0.58), rough=0.62)
    skin = make_mat("bus_driver_skin", (0.68, 0.48, 0.36), rough=0.58)
    hair = make_mat("bus_driver_hair", (0.04, 0.04, 0.05), rough=0.72)

    # Bus: -Y forward, driver on +X (~0.70), y ~ -4.15
    hip = Vector((0.66, -4.10, 1.18))
    chest = Vector((0.66, -4.16, 1.56))
    head = Vector((0.66, -4.18, 1.78))
    add_limb(col, "BusDriverTorso", hip, chest, 0.15, 0.17, shirt)
    add_sphere(col, "BusDriverHead", head, (0.10, 0.095, 0.11), skin)
    add_sphere(col, "BusDriverHair", head + Vector((0, 0.015, 0.025)), (0.104, 0.098, 0.092), hair)
    for dx in (-0.16, 0.16):
        sh = chest + Vector((dx, 0.0, 0.0))
        hd = Vector((0.66 + dx * 0.9, -4.60, 1.46))
        add_limb(col, "BusDriverArm", sh, hd, 0.052, 0.040, shirt)


def remove_studio():
    for col in list(bpy.data.collections):
        if "studio" in col.name.lower():
            for o in list(col.objects):
                bpy.data.objects.remove(o, do_unlink=True)
            bpy.data.collections.remove(col)
    for o in list(bpy.context.scene.objects):
        if o.type in ("CAMERA", "LIGHT", "EMPTY") or "seamless" in o.name.lower() or "cyclorama" in o.name.lower():
            bpy.data.objects.remove(o, do_unlink=True)


def extract_pbr(mat, paint_keywords):
    if mat is None:
        return (0.75, 0.75, 0.75), False, 0.0, 0.3, 0.0, 0.0
    nl = mat.name.lower()
    is_paint = any(k in nl for k in paint_keywords)
    if "rider_jacket" in nl:
        tint_zone = 0.5
    elif "rider_helmet" in nl:
        tint_zone = 1.0
    else:
        tint_zone = 0.0

    base_lin = (0.75, 0.75, 0.75)
    metallic = 0.0
    roughness = 0.50
    emis_str = 0.0
    if mat.node_tree:
        for node in mat.node_tree.nodes:
            if node.type == "BSDF_PRINCIPLED":
                bc = node.inputs.get("Base Color")
                if bc is not None:
                    v = bc.default_value
                    base_lin = (float(v[0]), float(v[1]), float(v[2]))
                met = node.inputs.get("Metallic")
                if met is not None:
                    metallic = max(0.0, min(1.0, float(met.default_value)))
                rgh = node.inputs.get("Roughness")
                if rgh is not None:
                    roughness = max(0.04, min(0.95, float(rgh.default_value)))
                es = node.inputs.get("Emission Strength")
                if es is not None and float(es.default_value) > 0.01:
                    emis_str = min(2.0, float(es.default_value))
                break

    if emis_str < 0.15 and any(k in nl for k in LIGHT_MAT_KEYWORDS):
        emis_str = 0.75

    smoothness = max(0.05, min(0.96, 1.0 - roughness))
    return base_lin, is_paint, metallic, smoothness, emis_str, tint_zone


def export_vehicle(blend_path, out_name, category, rotate_x_to_neg_y, target_polys, extra_fn=None):
    bpy.ops.wm.open_mainfile(filepath=blend_path)
    remove_studio()
    if extra_fn:
        extra_fn()

    # Batch-convert curves & fonts to meshes in one depsgraph update
    bpy.ops.object.select_all(action="DESELECT")
    non_mesh = [o for o in list(bpy.context.scene.objects) if o.type in ("CURVE", "FONT", "SURFACE")]
    if non_mesh:
        for o in non_mesh:
            o.select_set(True)
        bpy.context.view_layer.objects.active = non_mesh[0]
        bpy.ops.object.convert(target="MESH")

    mesh_objs = [o for o in bpy.context.scene.objects if o.type == "MESH" and len(o.data.polygons) > 0]
    paint_keywords = PAINT_MAT_KEYWORDS[category]

    for o in mesh_objs:
        if o.data.users > 1:
            o.data = o.data.copy()
        for mod in list(o.modifiers):
            if category == "bus" and mod.type in ("BEVEL", "WEIGHTED_NORMAL"):
                o.modifiers.remove(mod)
                continue
            if mod.type == "SUBSURF" and mod.levels > 1:
                mod.levels = 1
                mod.render_levels = 1
            try:
                bpy.ops.object.select_all(action="DESELECT")
                o.select_set(True)
                bpy.context.view_layer.objects.active = o
                bpy.ops.object.modifier_apply(modifier=mod.name)
            except Exception:
                o.modifiers.remove(mod)

        me = o.data
        if o.matrix_world != Matrix.Identity(4):
            me.transform(o.matrix_world)
            o.matrix_world = Matrix.Identity(4)
        while len(me.uv_layers) < 2:
            me.uv_layers.new(name="UVMap" if len(me.uv_layers) == 0 else "UVMap1")
        uv0 = me.uv_layers[0]
        uv1 = me.uv_layers[1]

        col_attr = me.color_attributes.get("Col")
        if col_attr is None:
            col_attr = me.color_attributes.new(name="Col", type="FLOAT_COLOR", domain="CORNER")

        mats = list(me.materials)
        for poly in me.polygons:
            mat = mats[poly.material_index] if poly.material_index < len(mats) else None
            base_lin, is_paint, metallic, smoothness, emis, tint_zone = extract_pbr(mat, paint_keywords)
            rgba = (base_lin[0], base_lin[1], base_lin[2], 1.0 if is_paint else 0.0)
            for li in poly.loop_indices:
                col_attr.data[li].color = rgba
                uv0.data[li].uv = (metallic, smoothness)
                uv1.data[li].uv = (emis, tint_zone)

    # Join all parts
    bpy.ops.object.select_all(action="DESELECT")
    for o in mesh_objs:
        o.select_set(True)
    bpy.context.view_layer.objects.active = mesh_objs[0]
    if len(mesh_objs) > 1:
        bpy.ops.object.join()

    merged = bpy.context.view_layer.objects.active
    merged.name = os.path.splitext(out_name)[0]
    me = merged.data
    me.name = merged.name

    # Gentle decimation for real-time GPU instancing while preserving sharp silhouettes
    poly_count = len(me.polygons)
    if poly_count > target_polys:
        ratio = max(0.06, min(0.95, float(target_polys) / float(poly_count)))
        dec = merged.modifiers.new(name="RT_Decimate", type="DECIMATE")
        dec.decimate_type = "COLLAPSE"
        dec.ratio = ratio
        bpy.ops.object.modifier_apply(modifier=dec.name)

    me.materials.clear()
    me.materials.append(bpy.data.materials.new(name="M_V2_Vehicle"))

    # Rotate +X-forward models by -90 deg around Z so -Y is forward (matching convert_sculta_vehicles_to_unity.py)
    if rotate_x_to_neg_y:
        rot = Matrix.Rotation(-math.pi * 0.5, 4, "Z")
        me.transform(rot)

    xs = [v.co.x for v in me.vertices]
    ys = [v.co.y for v in me.vertices]
    zs = [v.co.z for v in me.vertices]
    min_x, max_x = min(xs), max(xs)
    min_y, max_y = min(ys), max(ys)
    min_z, max_z = min(zs), max(zs)
    sx = max(max_x - min_x, 1e-4)
    sy = max(max_y - min_y, 1e-4)
    sz = max(max_z - min_z, 1e-4)
    cx = 0.5 * (min_x + max_x)
    cy = 0.5 * (min_y + max_y)

    for v in me.vertices:
        v.co.x = (v.co.x - cx) / sx
        v.co.y = (v.co.y - cy) / sy
        v.co.z = (v.co.z - min_z) / sz
    me.update()

    os.makedirs(OUT_DIR, exist_ok=True)
    fbx_path = os.path.join(OUT_DIR, out_name)
    bpy.ops.export_scene.fbx(
        filepath=fbx_path,
        use_selection=True,
        object_types={"MESH"},
        use_mesh_modifiers=True,
        mesh_smooth_type="FACE",
        add_leaf_bones=False,
        bake_anim=False,
        colors_type="SRGB",
        axis_forward="-Z",
        axis_up="Y",
        bake_space_transform=True,
    )
    print(f"[EXPORT] {out_name}: raw=({sx:.2f}x{sy:.2f}x{sz:.2f}m) final_polys={len(me.polygons)} -> {fbx_path}")


def main():
    import sys
    only = sys.argv[sys.argv.index("--") + 1:] if "--" in sys.argv else []
    jobs = [
        ("ArtReview/Motorbikes/01_Underbone_110.blend", "Veh_Motorbike.fbx", "motorbike", True, 9000, lambda: add_motorbike_rider(0, False)),
        ("ArtReview/Motorbikes/01_Underbone_110.blend", "Veh_Motorbike_Stop.fbx", "motorbike", True, 9000, lambda: add_motorbike_rider(0, True)),
        ("ArtReview/Motorbikes/02_Compact_125.blend", "Veh_Motorbike_Compact.fbx", "motorbike", True, 9000, lambda: add_motorbike_rider(1, False)),
        ("ArtReview/Motorbikes/02_Compact_125.blend", "Veh_Motorbike_Compact_Stop.fbx", "motorbike", True, 9000, lambda: add_motorbike_rider(1, True)),
        ("ArtReview/Motorbikes/03_HighWheel_160.blend", "Veh_Motorbike_HighWheel.fbx", "motorbike", True, 9000, lambda: add_motorbike_rider(2, False)),
        ("ArtReview/Motorbikes/03_HighWheel_160.blend", "Veh_Motorbike_HighWheel_Stop.fbx", "motorbike", True, 9000, lambda: add_motorbike_rider(2, True)),
        ("ArtReview/Cars/Hanoi_Sedan.blend", "Veh_Sedan.fbx", "car", True, 11000, lambda: add_car_driver(False)),
        ("ArtReview/Cars/Hanoi_Urban_SUV.blend", "Veh_SUV.fbx", "car", True, 11000, lambda: add_car_driver(True)),
        ("ArtReview/Bus/HanoiBus.blend", "Veh_Bus.fbx", "bus", False, 14000, add_bus_driver),
    ]
    for rel, out_name, cat, rot_x, target_polys, extra_fn in jobs:
        if only and out_name not in only:
            continue
        export_vehicle(os.path.join(ROOT, rel), out_name, cat, rot_x, target_polys, extra_fn)
    print("EXPORT COMPLETED.")


if __name__ == "__main__":
    main()
