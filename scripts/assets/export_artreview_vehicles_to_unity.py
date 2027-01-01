"""Export the 6 approved ArtReview Blender 5.3 vehicles (with riders/drivers) into
normalized GPU-instanced Unity FBX meshes matching Traffic/VehicleInstanced,
plus real-world meter parked scooter props (Prop_Scooter_Parked_A/B.fbx) matching
Hanoi/VertexColorLit (M_V2_MetalTrim).

Usage:
    blender -b -t 4 -P scripts/assets/export_artreview_vehicles_to_unity.py
    blender -b -t 4 -P scripts/assets/export_artreview_vehicles_to_unity.py -- Veh_Bus.fbx
    blender -b -t 4 -P scripts/assets/export_artreview_vehicles_to_unity.py -- --parked-scooters
"""

import math
import os
import re
import bmesh
import bpy
from mathutils import Vector, Matrix

ROOT = os.path.abspath(os.path.join(os.path.dirname(__file__), "..", ".."))
OUT_DIR = os.path.join(ROOT, "UnityProject", "Assets", "Project", "Hanoi", "StreetProps", "Vehicles")
PROPS_OUT_DIR = os.path.join(ROOT, "UnityProject", "Assets", "Project", "Hanoi", "StreetProps", "Models")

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
BUS_GLASS_MAT_KEYWORDS = (
    "privacy", "solar aqua", "laminated glass",
)
BUS_INTERIOR_BASE_NAMES = {
    # Interior bodywork / floor / ceiling / wheel boxes (in 01 | Bodywork)
    "ceiling liner",
    "low-entry floor",
    "interior wheel box",
    # Interior doorway steps & boarding rails (in 02 | Doors)
    "boarding grab",
    "entry well",
    "non-slip step",
    "step edge",
    # Interior cab bulkhead (in 03 | Panoramic cowl)
    "driver bulkhead",
    # Microscopic sub-centimeter tread sipes, roof fan wire rings, tire bead rings, wheel hole chamfers & 0mm LED baffles
    "shoulder sipe",
    "led row baffle",
    "fan safety grid",
    "sidewall bead",
    "rolled hole",
    "wheel lip",
    "vent",
    "bolt seat",
    "cap fastener",
    "plate stud",
    "parking sensor",
    # Fallback names if ever placed outside 05 | Interior
    "console",
    "dash moulding",
    "grip",
    "handrail",
    "handrail joint",
    "headrest",
    "passenger strap",
    "scanner",
    "seat back",
    "seat cushion",
    "seat grab",
    "seat pad",
    "seat support",
    "stanchion",
    "steering column",
    "steering wheel",
    "terminal post",
    "ticket validator",
    "wheel spoke",
}
PARKED_SCOOTER_MICRO_PARTS = {
    # Microscopic bolts, spoke nipples, brake holes, hairline tire mould seams & rotor scratches
    "nipple",
    "vent recess",
    "peg grip",
    "cover bolt",
    "rotor spider",
    "rotor bobbin",
    "casting boss",
    "axle nut",
    "spring seat",
    "brake piston",
    "fixing",
    "spoke",
    "laced spoke",
    "mould line",
    "rotor scoring",
    "diamond cut edge",
    "fan guard",
    "cylinder fin",
    "rim lip",
    "floating rotor",
    "spoke flange",
    "bearing housing",
    "clutch drum",
    "drum brake",
    "cooling fan",
    "bar end",
    "damper",
    "polished shaft",
    "triple clamp",
    "upper shroud",
    "pillion footrest pivot",
    "muffler stay",
    "stand brace",
    "stand shoe",
    "stand pad",
    "axle",
    "centre",
}


def srgb_to_linear_channel(c):
    if c <= 0.04045:
        return c / 12.92
    return ((c + 0.055) / 1.055) ** 2.4


def srgb_to_linear(rgb):
    return (
        srgb_to_linear_channel(rgb[0]),
        srgb_to_linear_channel(rgb[1]),
        srgb_to_linear_channel(rgb[2]),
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


def strip_bus_interior():
    """Remove all interior collections and purely interior bodywork objects from HanoiBus.blend."""
    removed = 0
    for col in list(bpy.data.collections):
        if "interior" in col.name.lower():
            for o in list(col.objects):
                bpy.data.objects.remove(o, do_unlink=True)
                removed += 1
            bpy.data.collections.remove(col)

    for o in list(bpy.context.scene.objects):
        base = re.sub(r"\.\d+$", "", o.name).strip().lower()
        if base in BUS_INTERIOR_BASE_NAMES:
            bpy.data.objects.remove(o, do_unlink=True)
            removed += 1
    print(f"[BUS] Stripped {removed} interior objects")


def add_bus_cabin_blackout():
    """Add sealed dark-charcoal opaque inner blackout boxes strictly inside the bus exterior shell."""
    col = bpy.data.collections.new("BusCabinBlackout")
    bpy.context.scene.collection.children.link(col)
    blackout_mat = make_mat("bus_cabin_blackout", srgb_to_linear((0.025, 0.035, 0.050)), rough=0.60, metal=0.0)

    # 1. Main upper cabin blackout box spanning windscreen + all side saloon windows + rear glass
    #    Inset ~0.06m inside the ±1.24m exterior glass plane and strictly behind front/rear cowls.
    # 2. Lower front-door and mid-door blackout boxes behind -X door glazing (clear of wheel arches).
    boxes = [
        ("CabinBlackout_Upper", (-1.18, 1.18), (-4.98, 5.04), (1.14, 2.76)),
        ("CabinBlackout_FrontDoor", (-1.18, -0.95), (-4.90, -3.76), (0.42, 1.28)),
        ("CabinBlackout_MidDoor", (-1.18, -0.95), (-0.30, 0.92), (0.42, 1.28)),
    ]
    for name, (x0, x1), (y0, y1), (z0, z1) in boxes:
        cx, cy, cz = 0.5 * (x0 + x1), 0.5 * (y0 + y1), 0.5 * (z0 + z1)
        sx, sy, sz = (x1 - x0), (y1 - y0), (z1 - z0)
        bpy.ops.mesh.primitive_cube_add(size=1.0, location=(cx, cy, cz))
        o = bpy.context.active_object
        o.name = name
        o.scale = (sx, sy, sz)
        o.data.materials.append(blackout_mat)
        for c in list(o.users_collection):
            c.objects.unlink(o)
        col.objects.link(o)


def is_bus_glass_object(obj):
    nl = obj.name.lower()
    if "bead" in nl:
        return False
    if any(k in nl for k in ("saloon pane", "door glazing", "rear glass", "laminated glass", "cabinblackout")):
        return True
    for m in obj.data.materials:
        if m and any(k in m.name.lower() for k in BUS_GLASS_MAT_KEYWORDS):
            return True
    return False


def enforce_bus_outward_normals(mesh_objs):
    """Ensure 100% of bus window glazing and open exterior sheet meshes face strictly outward."""
    flipped_glass_polys = 0
    flipped_sheet_objs = 0
    for o in mesh_objs:
        me = o.data
        if len(me.polygons) == 0:
            continue
        nl = o.name.lower()
        if "cabinblackout" in nl:
            continue

        avg_n = Vector((0.0, 0.0, 0.0))
        total_area = 0.0
        for p in me.polygons:
            avg_n += p.normal * p.area
            total_area += p.area
        is_open_sheet = total_area > 1e-5 and (avg_n.length / total_area) > 0.25

        # 1. Strict outward check on all window glass objects
        if is_bus_glass_object(o):
            if not is_open_sheet:
                # Closed glass solid (e.g. Rear glass 6-face box): recalculate outward normals
                bm = bmesh.new()
                bm.from_mesh(me)
                bmesh.ops.recalc_face_normals(bm, faces=bm.faces)
                bm.to_mesh(me)
                bm.free()
                me.update()
                continue
            changed = False
            for poly in me.polygons:
                c = poly.center
                n = poly.normal
                out = None
                if abs(c.x) > 1.0 and abs(n.x) >= max(abs(n.y), abs(n.z)) * 0.5:
                    out = Vector((1.0 if c.x > 0.0 else -1.0, 0.0, 0.0))
                elif c.y < -4.5 and abs(n.y) > 0.2:
                    out = Vector((0.0, -1.0, 0.0))
                elif c.y > 4.5 and abs(n.y) > 0.2:
                    out = Vector((0.0, 1.0, 0.0))
                if out is not None and n.dot(out) < 0.0:
                    poly.flip()
                    flipped_glass_polys += 1
                    changed = True
            if changed:
                me.update()
            continue

        # 2. Check open-sheet exterior bodywork meshes (e.g. Flared wheel panel, Arch reveal,
        #    Cooling intake, Lamp surround, Windscreen wrap pillar) for inward winding,
        #    AND check closed solids for negative signed volume (e.g. Inner arch liner).
        if is_open_sheet:
            xs = [v.co.x for v in me.vertices]
            ys = [v.co.y for v in me.vertices]
            cx = 0.5 * (min(xs) + max(xs))
            cy = 0.5 * (min(ys) + max(ys))
            if abs(cy) > 4.95:
                out = Vector((cx * 0.3, -1.0 if cy < 0.0 else 1.0, 0.0))
            elif abs(cx) > 0.5:
                out = Vector((1.0 if cx > 0.0 else -1.0, 0.0, 0.0))
            else:
                out = Vector((0.0, 0.0, 0.0))
            if out.length > 1e-4 and avg_n.normalized().dot(out.normalized()) < -0.15:
                for p in me.polygons:
                    p.flip()
                me.update()
                flipped_sheet_objs += 1
        elif len(me.polygons) >= 4:
            vol = 0.0
            for p in me.polygons:
                v0 = me.vertices[p.vertices[0]].co
                for i in range(1, len(p.vertices) - 1):
                    v1 = me.vertices[p.vertices[i]].co
                    v2 = me.vertices[p.vertices[i + 1]].co
                    vol += v0.dot(v1.cross(v2)) / 6.0
            if vol < -1e-5:
                for p in me.polygons:
                    p.flip()
                me.update()
                flipped_sheet_objs += 1

    print(f"[BUS] Outward normal fix: flipped {flipped_glass_polys} glass polys and {flipped_sheet_objs} exterior sheet/solid objects")


def extract_pbr(mat, paint_keywords, category=None):
    if mat is None:
        return (0.75, 0.75, 0.75), False, 0.0, 0.3, 0.0, 0.0
    nl = mat.name.lower()

    if category == "bus":
        if "bus_cabin_blackout" in nl:
            return srgb_to_linear((0.025, 0.035, 0.050)), False, 0.0, 0.40, 0.0, 0.0
        if any(k in nl for k in BUS_GLASS_MAT_KEYWORDS):
            # Rich opaque dark blue-black charcoal tinted glossy glass, never body-tinted
            return srgb_to_linear((0.04, 0.06, 0.09)), False, 0.15, 0.90, 0.0, 0.0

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
    if category == "bus":
        strip_bus_interior()
        add_bus_cabin_blackout()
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

    if category == "bus":
        enforce_bus_outward_normals(mesh_objs)

    for o in mesh_objs:
        me = o.data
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
            base_lin, is_paint, metallic, smoothness, emis, tint_zone = extract_pbr(mat, paint_keywords, category=category)
            rgba = (base_lin[0], base_lin[1], base_lin[2], 1.0 if is_paint else 0.0)
            for li in poly.loop_indices:
                col_attr.data[li].color = rgba
                uv0.data[li].uv = (metallic, smoothness)
                uv1.data[li].uv = (emis, tint_zone)

    # For bus, preserve all low-poly architectural bodywork panels, decals & window panes untouched;
    # ONLY decimate high-poly objects (tires, curved rims, converted tubing > 120 tris) per-object!
    if category == "bus":
        for o in mesh_objs:
            if is_bus_glass_object(o):
                continue
            o_tris = sum(len(p.vertices) - 2 for p in o.data.polygons)
            if o_tris > 120:
                nl = o.name.lower()
                if "275/70" in nl or "tyre" in nl:
                    cap_tris = 480
                elif "bead" in nl or "pillar" in nl or "arm" in nl:
                    cap_tris = 140
                else:
                    cap_tris = 240
                if o_tris > cap_tris:
                    ratio = max(0.05, min(0.90, float(cap_tris) / float(o_tris)))
                    bpy.ops.object.select_all(action="DESELECT")
                    o.select_set(True)
                    bpy.context.view_layer.objects.active = o
                    dec = o.modifiers.new(name="RT_BusPartDecimate", type="DECIMATE")
                    dec.decimate_type = "COLLAPSE"
                    dec.ratio = ratio
                    bpy.ops.object.modifier_apply(modifier=dec.name)

        bpy.ops.object.select_all(action="DESELECT")
        for o in mesh_objs:
            o.select_set(True)
        bpy.context.view_layer.objects.active = mesh_objs[0]
        if len(mesh_objs) > 1:
            bpy.ops.object.join()
        merged = bpy.context.view_layer.objects.active
    else:
        bpy.ops.object.select_all(action="DESELECT")
        for o in mesh_objs:
            o.select_set(True)
        bpy.context.view_layer.objects.active = mesh_objs[0]
        if len(mesh_objs) > 1:
            bpy.ops.object.join()

        merged = bpy.context.view_layer.objects.active
        me = merged.data

        # Gentle decimation for real-time GPU instancing while preserving sharp silhouettes
        poly_count = len(me.polygons)
        if poly_count > target_polys:
            ratio = max(0.06, min(0.95, float(target_polys) / float(poly_count)))
            dec = merged.modifiers.new(name="RT_Decimate", type="DECIMATE")
            dec.decimate_type = "COLLAPSE"
            dec.ratio = ratio
            bpy.ops.object.modifier_apply(modifier=dec.name)

    merged.name = os.path.splitext(out_name)[0]
    me = merged.data
    me.name = merged.name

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
    tris = sum(len(p.vertices) - 2 for p in me.polygons)
    print(f"[EXPORT] {out_name}: raw=({sx:.2f}x{sy:.2f}x{sz:.2f}m) final_polys={len(me.polygons)} tris={tris} -> {fbx_path}")


def extract_parked_scooter_color_linear(mat, paint_srgb):
    """Extract rich linear RGB vertex color for Hanoi/VertexColorLit (M_MetalTrim)."""
    if mat is None:
        return srgb_to_linear((0.35, 0.35, 0.38))
    nl = mat.name.lower()
    if "factory enamel" in nl:
        return srgb_to_linear(paint_srgb)
    if "fluted reflector" in nl or "clear acrylic" in nl:
        return srgb_to_linear((0.92, 0.93, 0.88))
    if "ruby lens" in nl:
        return srgb_to_linear((0.78, 0.08, 0.08))
    if "amber lens" in nl:
        return srgb_to_linear((0.95, 0.52, 0.06))
    if "road rubber" in nl:
        return srgb_to_linear((0.08, 0.08, 0.09))
    if "polished nickel" in nl:
        return srgb_to_linear((0.82, 0.84, 0.86))
    if "satin aluminium" in nl or "tool steel" in nl:
        return srgb_to_linear((0.68, 0.70, 0.72))

    if mat.node_tree:
        for node in mat.node_tree.nodes:
            if node.type == "BSDF_PRINCIPLED":
                bc = node.inputs.get("Base Color")
                if bc is not None:
                    v = bc.default_value
                    # Slight lift on ultra-dark plastics/seats so they don't crush to flat black under M_MetalTrim
                    return (max(0.008, float(v[0])), max(0.008, float(v[1])), max(0.009, float(v[2])))
    return srgb_to_linear((0.35, 0.35, 0.38))


def build_box_uvs(me, uv_layer, scale=0.5):
    """Assign clean triplanar box UVs so M_MetalTrim Albedo/Bump maps sample cleanly with valid tangents."""
    for poly in me.polygons:
        n = poly.normal
        ax, ay, az = abs(n.x), abs(n.y), abs(n.z)
        for li in poly.loop_indices:
            co = me.vertices[me.loops[li].vertex_index].co
            if az >= ax and az >= ay:
                u, v = co.x * scale, co.y * scale
            elif ax >= ay:
                u, v = co.y * scale, co.z * scale
            else:
                u, v = co.x * scale, co.z * scale
            uv_layer.data[li].uv = (u, v)


def export_parked_scooter(blend_path, out_name, paint_srgb, target_tris=1550, target_length=1.84, lean_deg=6.0):
    """Export a rider-free ArtReview motorbike in real-world meters with kickstand lean for sidewalk parking."""
    bpy.ops.wm.open_mainfile(filepath=blend_path)
    remove_studio()

    # Strip microscopic fasteners / brake holes / wire spoke nipples so decimation budget goes to silhouette
    stripped_micro = 0
    for o in list(bpy.context.scene.objects):
        base = re.sub(r"\.\d+$", "", o.name).strip().lower()
        if base in PARKED_SCOOTER_MICRO_PARTS:
            bpy.data.objects.remove(o, do_unlink=True)
            stripped_micro += 1
    if stripped_micro:
        print(f"[PARKED] {out_name}: stripped {stripped_micro} microscopic fastener/spoke/vent objects")

    # Convert curves/fonts/surfaces to meshes
    bpy.ops.object.select_all(action="DESELECT")
    non_mesh = [o for o in list(bpy.context.scene.objects) if o.type in ("CURVE", "FONT", "SURFACE")]
    if non_mesh:
        for o in non_mesh:
            o.select_set(True)
        bpy.context.view_layer.objects.active = non_mesh[0]
        bpy.ops.object.convert(target="MESH")

    mesh_objs = [o for o in bpy.context.scene.objects if o.type == "MESH" and len(o.data.polygons) > 0]

    for o in mesh_objs:
        if o.data.users > 1:
            o.data = o.data.copy()
        for mod in list(o.modifiers):
            # Keep clean low-poly base cage for parked scooters (skip SUBSURF, BEVEL, WEIGHTED_NORMAL)
            if mod.type in ("SUBSURF", "BEVEL", "WEIGHTED_NORMAL"):
                o.modifiers.remove(mod)
                continue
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

        # Ensure consistent outward normals on every sub-part before decimation/joining
        bm = bmesh.new()
        bm.from_mesh(me)
        bmesh.ops.recalc_face_normals(bm, faces=bm.faces)
        bm.to_mesh(me)
        bm.free()
        me.update()

        # Per-object silhouette-preserving decimation BEFORE joining so dense tires/mudguards
        # never cause global collapse to shred the iconic fairing/seat bodywork!
        nl = o.name.lower()
        part_tris = sum(len(p.vertices) - 2 for p in me.polygons)
        if "directional tyre" in nl:
            part_cap = 180
        elif "wheel barrel" in nl:
            part_cap = 48
        elif "mudguard" in nl or "splash guard" in nl:
            part_cap = 56
        elif any(k in nl for k in ("apron", "shield", "side body", "saddle", "cowl", "floorboard", "leg")):
            part_cap = 120
        elif any(k in nl for k in ("handlebar", "mirror", "headlamp", "tail", "indicator", "silencer", "exhaust", "crankcase", "engine")):
            part_cap = 40
        else:
            part_cap = 24

        if part_tris > part_cap:
            bpy.ops.object.select_all(action="DESELECT")
            o.select_set(True)
            bpy.context.view_layer.objects.active = o
            dec = o.modifiers.new(name="RT_PartDecimate", type="DECIMATE")
            dec.decimate_type = "COLLAPSE"
            dec.ratio = max(0.005, min(0.95, float(part_cap) / float(part_tris)))
            bpy.ops.object.modifier_apply(modifier=dec.name)
            me = o.data

        # Clear extra color attributes and bake clean linear RGB into "Color"
        for ca in list(me.color_attributes):
            me.color_attributes.remove(ca)
        col_attr = me.color_attributes.new(name="Color", type="FLOAT_COLOR", domain="CORNER")

        while len(me.uv_layers) > 1:
            me.uv_layers.remove(me.uv_layers[-1])
        uv0 = me.uv_layers[0] if len(me.uv_layers) > 0 else me.uv_layers.new(name="UVMap")
        uv0.name = "UVMap"
        build_box_uvs(me, uv0, scale=0.5)

        mats = list(me.materials)
        for poly in me.polygons:
            mat = mats[poly.material_index] if poly.material_index < len(mats) else None
            rgb_lin = extract_parked_scooter_color_linear(mat, paint_srgb)
            rgba = (rgb_lin[0], rgb_lin[1], rgb_lin[2], 1.0)
            for li in poly.loop_indices:
                col_attr.data[li].color = rgba

    # Join all bike parts into a single mesh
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

    # Triangulate cleanly for GPU instancing
    tri_mod = merged.modifiers.new(name="RT_Triangulate", type="TRIANGULATE")
    tri_mod.quad_method = "BEAUTY"
    bpy.ops.object.modifier_apply(modifier=tri_mod.name)

    raw_tris = len(me.polygons)
    if raw_tris > int(target_tris * 1.08):
        ratio = max(0.45, float(target_tris) / float(raw_tris))
        dec = merged.modifiers.new(name="RT_GentleTrim", type="DECIMATE")
        dec.decimate_type = "COLLAPSE"
        dec.ratio = ratio
        bpy.ops.object.modifier_apply(modifier=dec.name)

    # Rotate +X-forward motorbike by -90 deg around Z so -Y is forward (Unity +Z forward)
    me.transform(Matrix.Rotation(-math.pi * 0.5, 4, "Z"))

    # Scale uniformly to authentic Vietnamese motorbike length (~1.82-1.88m)
    ys = [v.co.y for v in me.vertices]
    raw_len = max(max(ys) - min(ys), 1e-4)
    u_scale = target_length / raw_len
    me.transform(Matrix.Scale(u_scale, 4))

    # Lean naturally on left side kickstand (+X when facing -Y -> +lean_deg around Y)
    me.transform(Matrix.Rotation(math.radians(lean_deg), 4, "Y"))

    # Center XY at (0, 0) and ground lowest vertex strictly at Z = 0.0
    xs = [v.co.x for v in me.vertices]
    ys = [v.co.y for v in me.vertices]
    zs = [v.co.z for v in me.vertices]
    cx = 0.5 * (min(xs) + max(xs))
    cy = 0.5 * (min(ys) + max(ys))
    min_z = min(zs)
    for v in me.vertices:
        v.co.x -= cx
        v.co.y -= cy
        v.co.z -= min_z
    me.update()

    # Rebuild clean box UVs after final transform
    build_box_uvs(me, me.uv_layers[0], scale=0.5)

    # Single material named M_V2_MetalTrim (remapped by .fbx.meta to M_MetalTrim.mat)
    me.materials.clear()
    me.materials.append(bpy.data.materials.new(name="M_V2_MetalTrim"))

    os.makedirs(PROPS_OUT_DIR, exist_ok=True)
    fbx_path = os.path.join(PROPS_OUT_DIR, out_name)
    bpy.ops.object.select_all(action="DESELECT")
    merged.select_set(True)
    bpy.context.view_layer.objects.active = merged
    bpy.ops.export_scene.fbx(
        filepath=fbx_path,
        use_selection=True,
        axis_forward="-Z",
        axis_up="Y",
        apply_unit_scale=True,
        apply_scale_options="FBX_SCALE_ALL",
        bake_space_transform=True,
        object_types={"MESH"},
        mesh_smooth_type="FACE",
        add_leaf_bones=False,
        bake_anim=False,
        colors_type="SRGB",
    )

    xs = [v.co.x for v in me.vertices]
    ys = [v.co.y for v in me.vertices]
    zs = [v.co.z for v in me.vertices]
    final_tris = sum(len(p.vertices) - 2 for p in me.polygons)
    print(
        f"[PARKED] {out_name}: bounds=X[{min(xs):.3f},{max(xs):.3f}] Y[{min(ys):.3f},{max(ys):.3f}] "
        f"Z[{min(zs):.3f},{max(zs):.3f}] size=({max(xs)-min(xs):.3f}x{max(ys)-min(ys):.3f}x{max(zs)-min(zs):.3f}m) "
        f"raw_tris={raw_tris} final_tris={final_tris} -> {fbx_path}"
    )


def main():
    import sys
    only = sys.argv[sys.argv.index("--") + 1:] if "--" in sys.argv else []
    only_parked = "--parked-scooters" in only
    only_names = [a for a in only if not a.startswith("--")]

    jobs = [
        ("ArtReview/Motorbikes/01_Underbone_110.blend", "Veh_Motorbike.fbx", "motorbike", True, 9000, lambda: add_motorbike_rider(0, False)),
        ("ArtReview/Motorbikes/01_Underbone_110.blend", "Veh_Motorbike_Stop.fbx", "motorbike", True, 9000, lambda: add_motorbike_rider(0, True)),
        ("ArtReview/Motorbikes/02_Compact_125.blend", "Veh_Motorbike_Compact.fbx", "motorbike", True, 9000, lambda: add_motorbike_rider(1, False)),
        ("ArtReview/Motorbikes/02_Compact_125.blend", "Veh_Motorbike_Compact_Stop.fbx", "motorbike", True, 9000, lambda: add_motorbike_rider(1, True)),
        ("ArtReview/Motorbikes/03_HighWheel_160.blend", "Veh_Motorbike_HighWheel.fbx", "motorbike", True, 9000, lambda: add_motorbike_rider(2, False)),
        ("ArtReview/Motorbikes/03_HighWheel_160.blend", "Veh_Motorbike_HighWheel_Stop.fbx", "motorbike", True, 9000, lambda: add_motorbike_rider(2, True)),
        ("ArtReview/Cars/Hanoi_Sedan.blend", "Veh_Sedan.fbx", "car", True, 11000, lambda: add_car_driver(False)),
        ("ArtReview/Cars/Hanoi_Urban_SUV.blend", "Veh_SUV.fbx", "car", True, 11000, lambda: add_car_driver(True)),
        ("ArtReview/Bus/HanoiBus.blend", "Veh_Bus.fbx", "bus", False, 14000, None),
    ]
    parked_jobs = [
        ("ArtReview/Motorbikes/01_Underbone_110.blend", "Prop_Scooter_Parked_A.fbx", (0.62, 0.09, 0.11), 1450, 1.84, 6.0),
        ("ArtReview/Motorbikes/02_Compact_125.blend", "Prop_Scooter_Parked_B.fbx", (0.86, 0.85, 0.81), 1450, 1.82, 6.0),
    ]

    if not only_parked:
        for rel, out_name, cat, rot_x, target_polys, extra_fn in jobs:
            if only_names and out_name not in only_names:
                continue
            export_vehicle(os.path.join(ROOT, rel), out_name, cat, rot_x, target_polys, extra_fn)

    if only_parked or not only_names or any(p[1] in only_names for p in parked_jobs):
        for rel, out_name, paint_srgb, target_tris, target_len, lean_deg in parked_jobs:
            if only_names and not only_parked and out_name not in only_names:
                continue
            export_parked_scooter(os.path.join(ROOT, rel), out_name, paint_srgb, target_tris, target_len, lean_deg)

    print("EXPORT COMPLETED.")


if __name__ == "__main__":
    main()
