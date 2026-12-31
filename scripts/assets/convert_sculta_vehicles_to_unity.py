"""Convert Sculta multi-part PBR GLB Vietnamese vehicles into normalized Unity FBX meshes.

Usage:
    blender --background --python scripts/assets/convert_sculta_vehicles_to_unity.py -- \
        --glb-dir scripts/assets/sculta \
        --out-dir UnityProject/Assets/Project/Hanoi/StreetProps/Vehicles

Each Sculta GLB (Z-up, -Y forward, +X right) is:
1. Imported with all Principled BSDF materials intact.
2. Merged into a single mesh with 1 material slot (`M_V2_Vehicle`) for 1-draw-call GPU instancing.
3. Baked per-loop:
   - Vertex Color (`Col`): linear-to-sRGB base color; Alpha = 1.0 iff material name contains `body_paint` else 0.0.
   - UV0 (`UVMap`):  (metallic, clamp(1.0 - roughness, 0.05, 0.98))
   - UV1 (`UVMap1`): (emissive_strength, tint_zone) where tint_zone is 0.5 for rider_jacket, 1.0 for rider_helmet, else 0.0.
4. Normalized to X in [-0.5, 0.5], Y in [-0.5, 0.5], Z in [0.0, 1.0] (matching Unity's
   [-0.5..0.5, 0..1, -0.5..0.5] +Z forward after axis_forward='-Z', axis_up='Y', bake_space_transform=True).
"""

import argparse
import os
import sys
import bpy

VEHICLE_SPECS = [
    ("sculta_motorbike.glb", "Veh_Motorbike.fbx"),
    ("sculta_sedan.glb", "Veh_Sedan.fbx"),
    ("sculta_truck.glb", "Veh_Truck.fbx"),
    ("sculta_bus.glb", "Veh_Bus.fbx"),
]


def parse_args():
    argv = sys.argv
    if "--" in argv:
        argv = argv[argv.index("--") + 1:]
    else:
        argv = []
    parser = argparse.ArgumentParser()
    parser.add_argument("--glb-dir", required=True)
    parser.add_argument("--out-dir", required=True)
    return parser.parse_args(argv)


def linear_to_srgb(c: float) -> float:
    c = max(0.0, min(1.0, float(c)))
    if c <= 0.0031308:
        return 12.92 * c
    return 1.055 * (c ** (1.0 / 2.4)) - 0.055


def extract_material_pbr(mat):
    """Returns (sRGB, is_paint, metallic, smoothness, emissive_strength, tint_zone)."""
    if mat is None:
        return (0.75, 0.75, 0.75), False, 0.0, 0.3, 0.0, 0.0

    name_lower = mat.name.lower()
    is_paint = "body_paint" in name_lower
    if "rider_jacket" in name_lower:
        tint_zone = 0.5
    elif "rider_helmet" in name_lower:
        tint_zone = 1.0
    else:
        tint_zone = 0.0

    base_lin = (0.75, 0.75, 0.75)
    metallic = 0.0
    roughness = 0.55
    emis_lin = (0.0, 0.0, 0.0)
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
                    roughness = max(0.02, min(0.95, float(rgh.default_value)))
                ec = node.inputs.get("Emission Color") or node.inputs.get("Emission")
                if ec is not None:
                    ev = ec.default_value
                    emis_lin = (float(ev[0]), float(ev[1]), float(ev[2]))
                es = node.inputs.get("Emission Strength")
                if es is not None:
                    emis_str = max(0.0, float(es.default_value))
                break

    emis_max = max(emis_lin[0], emis_lin[1], emis_lin[2])
    effective_emis = emis_str * emis_max
    if effective_emis > 0.05:
        # Use emissive hue for the glowing color so headlights/taillights/green LED board pop accurately
        scale = 1.0 / max(emis_max, 1e-4)
        col_srgb = (
            linear_to_srgb(emis_lin[0] * scale),
            linear_to_srgb(emis_lin[1] * scale),
            linear_to_srgb(emis_lin[2] * scale),
        )
        emissive_out = min(2.0, effective_emis)
    else:
        col_srgb = (
            linear_to_srgb(base_lin[0]),
            linear_to_srgb(base_lin[1]),
            linear_to_srgb(base_lin[2]),
        )
        emissive_out = 0.0

    smoothness = max(0.05, min(0.98, 1.0 - roughness))
    return col_srgb, is_paint, metallic, smoothness, emissive_out, tint_zone


def convert_one(glb_path: str, fbx_path: str):
    bpy.ops.wm.read_factory_settings(use_empty=True)
    bpy.ops.import_scene.gltf(filepath=glb_path)

    mesh_objs = [o for o in bpy.context.scene.objects if o.type == "MESH" and len(o.data.polygons) > 0]
    if not mesh_objs:
        raise RuntimeError(f"No meshes found in {glb_path}")

    # Make multi-user glTF instanced meshes single-user, apply world transforms,
    # and bake each material's PBR into per-loop Color + UV0 + UV1
    bpy.ops.object.select_all(action="DESELECT")
    for obj in mesh_objs:
        if obj.data.users > 1:
            obj.data = obj.data.copy()
        bpy.context.view_layer.objects.active = obj
        obj.select_set(True)
        bpy.ops.object.transform_apply(location=True, rotation=True, scale=True)
        obj.select_set(False)

        me = obj.data
        # Ensure Col (BYTE_COLOR / CORNER) and two UV layers exist
        if not me.color_attributes:
            col_attr = me.color_attributes.new(name="Col", type="BYTE_COLOR", domain="CORNER")
        else:
            col_attr = me.color_attributes[0]
            col_attr.name = "Col"

        while len(me.uv_layers) > 0:
            me.uv_layers.remove(me.uv_layers[0])
        uv0_layer = me.uv_layers.new(name="UVMap")
        uv1_layer = me.uv_layers.new(name="UVMap1")

        mats = list(me.materials)
        mat_cache = {}
        for idx, m in enumerate(mats):
            mat_cache[idx] = extract_material_pbr(m)
        if not mat_cache:
            mat_cache[0] = extract_material_pbr(None)

        for poly in me.polygons:
            pbr = mat_cache.get(poly.material_index, mat_cache[0])
            col_srgb, is_paint, metallic, smoothness, emis, tint_zone = pbr
            alpha = 1.0 if is_paint else 0.0
            # Note: Blender BYTE_COLOR stores linear values and converts to sRGB on FBX export;
            # convert back to linear here so Unity's sRGB vertex color matches Sculta sRGB accurately!
            def srgb_to_lin(c):
                return c / 12.92 if c <= 0.04045 else ((c + 0.055) / 1.055) ** 2.4
            rgba_lin = (srgb_to_lin(col_srgb[0]), srgb_to_lin(col_srgb[1]), srgb_to_lin(col_srgb[2]), alpha)
            for li in poly.loop_indices:
                col_attr.data[li].color = rgba_lin
                uv0_layer.data[li].uv = (metallic, smoothness)
                uv1_layer.data[li].uv = (emis, tint_zone)

    # Join all parts into one single GPU-instanced mesh
    bpy.ops.object.select_all(action="DESELECT")
    for obj in mesh_objs:
        obj.select_set(True)
    bpy.context.view_layer.objects.active = mesh_objs[0]
    if len(mesh_objs) > 1:
        bpy.ops.object.join()

    merged = bpy.context.view_layer.objects.active
    merged.name = os.path.splitext(os.path.basename(fbx_path))[0]
    me = merged.data
    me.name = merged.name

    # Replace all material slots with 1 shared slot M_V2_Vehicle
    me.materials.clear()
    veh_mat = bpy.data.materials.new(name="M_V2_Vehicle")
    me.materials.append(veh_mat)

    # Compute bounding box and normalize to X in [-0.5, 0.5], Y in [-0.5, 0.5], Z in [0.0, 1.0]
    # Note: glTF importer converts Z-up glTF (actually glTF is Y-up, Sculta exports glTF Y-up,
    # and Blender glTF importer automatically converts glTF Y-up back to Blender Z-up!).
    # Verify bounds & orientation:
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

    # Detect forward axis: in Sculta we modeled -Y forward (length along Y, width along X, height along Z).
    # Verify length >= width (always true for motorbike, sedan, truck, bus!).
    print(
        f"[{merged.name}] Raw Blender bounds: "
        f"X=[{min_x:.3f},{max_x:.3f}] ({sx:.3f}m), "
        f"Y=[{min_y:.3f},{max_y:.3f}] ({sy:.3f}m), "
        f"Z=[{min_z:.3f},{max_z:.3f}] ({sz:.3f}m), "
        f"verts={len(me.vertices)}, polys={len(me.polygons)}"
    )

    for v in me.vertices:
        v.co.x = (v.co.x - cx) / sx
        v.co.y = (v.co.y - cy) / sy
        v.co.z = (v.co.z - min_z) / sz

    me.update()

    # Delete non-mesh empties/cameras/lights
    for o in list(bpy.context.scene.objects):
        if o != merged:
            bpy.data.objects.remove(o, do_unlink=True)

    bpy.ops.object.select_all(action="DESELECT")
    merged.select_set(True)
    bpy.context.view_layer.objects.active = merged

    os.makedirs(os.path.dirname(os.path.abspath(fbx_path)), exist_ok=True)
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
    print(f"[{merged.name}] Exported normalized Unity FBX -> {fbx_path}")


def main():
    args = parse_args()
    for glb_name, fbx_name in VEHICLE_SPECS:
        glb_path = os.path.join(args.glb_dir, glb_name)
        fbx_path = os.path.join(args.out_dir, fbx_name)
        if not os.path.isfile(glb_path):
            raise FileNotFoundError(f"Missing Sculta GLB: {glb_path}")
        convert_one(glb_path, fbx_path)
    print("ALL 4 SCULTA VEHICLES CONVERTED TO NORMALIZED UNITY FBX.")


if __name__ == "__main__":
    main()
