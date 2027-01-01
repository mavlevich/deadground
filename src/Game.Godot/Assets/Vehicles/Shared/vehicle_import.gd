@tool
extends EditorScenePostImport

# Puts the shared weathering shader on vehicles built with tools/model-authoring/vehicle_kit.py.
# Vertex colors carry baked ambient occlusion and the dirt mask; running gear meshes carry
# motion data in UV and UV2 (see the shader header). Markings and optics keep their glTF materials.

const WEATHERING := preload("res://Assets/Vehicles/Shared/vehicle_weathering.gdshader")
# Running gear meshes (named *_Motion_*) need the variant that reads the per-instance travel.
const WEATHERING_MOTION := preload("res://Assets/Vehicles/Shared/vehicle_weathering_motion.gdshader")


func _post_import(scene: Node) -> Object:
    _convert(scene, {})
    return scene


func _convert(node: Node, cache: Dictionary) -> void:
    if node is MeshInstance3D and node.mesh != null:
        for surface in node.mesh.get_surface_count():
            var material := node.mesh.surface_get_material(surface) as StandardMaterial3D
            if material == null:
                continue
            var material_name := material.resource_name
            if material_name.ends_with("_Markings") or material_name.ends_with("_Optics"):
                material.texture_filter = BaseMaterial3D.TEXTURE_FILTER_LINEAR_WITH_MIPMAPS_ANISOTROPIC
                continue
            var motion: bool = node.name.contains("_Motion_")
            if not motion and (material.albedo_texture != null or material.normal_texture != null or material.transparency != BaseMaterial3D.TRANSPARENCY_DISABLED):
                # Preserve Blender-authored PBR texture maps and translucent glass/rotor discs natively.
                material.texture_filter = BaseMaterial3D.TEXTURE_FILTER_LINEAR_WITH_MIPMAPS_ANISOTROPIC
                continue
            var key := material_name + ("|motion" if motion else "")
            if not cache.has(key):
                cache[key] = _weathered(material, WEATHERING_MOTION if motion else WEATHERING)
            node.mesh.surface_set_material(surface, cache[key])
    for child in node.get_children():
        _convert(child, cache)


func _weathered(source: StandardMaterial3D, shader: Shader) -> ShaderMaterial:
    var material := ShaderMaterial.new()
    material.resource_name = source.resource_name
    material.shader = shader
    var material_name := source.resource_name
    material.set_shader_parameter("base_color", source.albedo_color)

    if material_name.ends_with("_TrackSteel"):
        # Bare worn steel tracks catch Sky IBL on exposed lugs while mud stays matte.
        material.set_shader_parameter("metallic_value", 0.78)
        material.set_shader_parameter("roughness_value", 0.46)
        material.set_shader_parameter("specular_value", 0.55)
        material.set_shader_parameter("dirt_strength", 0.72)
        material.set_shader_parameter("dust_strength", 0.14)
        material.set_shader_parameter("edge_wear_strength", 0.0)
    elif material_name.ends_with("_DarkSteel"):
        # Bare gunmetal barrels, tow cables, exhausts, and steel fittings.
        material.set_shader_parameter("metallic_value", 0.74)
        material.set_shader_parameter("roughness_value", 0.42)
        material.set_shader_parameter("specular_value", 0.55)
        material.set_shader_parameter("dirt_strength", 0.36)
        material.set_shader_parameter("dust_strength", 0.08)
        material.set_shader_parameter("edge_wear_strength", 0.0)
    elif material_name.ends_with("_Rubber"):
        material.set_shader_parameter("metallic_value", 0.0)
        material.set_shader_parameter("roughness_value", maxf(source.roughness, 0.90))
        material.set_shader_parameter("specular_value", 0.22)
        material.set_shader_parameter("dirt_strength", 0.75)
        material.set_shader_parameter("dust_strength", 0.15)
        material.set_shader_parameter("edge_wear_strength", 0.0)
    elif material_name.ends_with("_Canvas"):
        material.set_shader_parameter("metallic_value", 0.0)
        material.set_shader_parameter("roughness_value", maxf(source.roughness, 0.94))
        material.set_shader_parameter("specular_value", 0.18)
        material.set_shader_parameter("mottle_strength", 0.12)
        material.set_shader_parameter("dirt_strength", 0.50)
        material.set_shader_parameter("edge_wear_strength", 0.0)
    elif material_name.ends_with("_Skin"):
        material.set_shader_parameter("metallic_value", 0.0)
        material.set_shader_parameter("roughness_value", 0.86)
        material.set_shader_parameter("specular_value", 0.22)
        material.set_shader_parameter("mottle_strength", 0.04)
        material.set_shader_parameter("dirt_strength", 0.10)
        material.set_shader_parameter("dust_strength", 0.04)
        material.set_shader_parameter("edge_wear_strength", 0.0)
    elif material_name.ends_with("_Wood") or material_name.ends_with("_Cavity") or material_name.ends_with("_Soot"):
        material.set_shader_parameter("metallic_value", 0.0)
        material.set_shader_parameter("roughness_value", maxf(source.roughness, 0.92))
        material.set_shader_parameter("specular_value", 0.16)
        material.set_shader_parameter("edge_wear_strength", 0.0)
    elif material_name.ends_with("_TailRed") or material_name.ends_with("_Amber") or material_name.ends_with("_Lamp"):
        material.set_shader_parameter("metallic_value", 0.0)
        material.set_shader_parameter("roughness_value", clampf(source.roughness, 0.22, 0.36))
        material.set_shader_parameter("specular_value", 0.60)
        material.set_shader_parameter("dirt_strength", 0.12)
        material.set_shader_parameter("edge_wear_strength", 0.0)
    else:
        # Painted military armor (4BO olive, MERDC, CARC) is strictly dielectric.
        material.set_shader_parameter("metallic_value", 0.0)
        material.set_shader_parameter("roughness_value", clampf(source.roughness, 0.72, 0.86))
        material.set_shader_parameter("specular_value", 0.36)
        material.set_shader_parameter("edge_wear_strength", 0.22)

    if material_name == "M60_Paint":
        # MERDC Winter Verdant over forest green, as on US tanks in Europe from 1975.
        material.set_shader_parameter("base_color", Color("3d4632"))
        material.set_shader_parameter("camo_strength", 1.0)
    elif material_name == "M812_Paint":
        # Cold War US Army MERDC Winter Verdant 4-color camouflage on M809 5-ton truck.
        material.set_shader_parameter("base_color", Color("3f4834"))
        material.set_shader_parameter("camo_strength", 0.90)
        material.set_shader_parameter("camo_scale", 0.44)
    elif material_name == "M113_Paint":
        # Cold War US Army MERDC Winter Verdant 4-color camouflage on M113A1 APC.
        material.set_shader_parameter("base_color", Color("3f4834"))
        material.set_shader_parameter("camo_strength", 1.0)
        material.set_shader_parameter("camo_scale", 0.44)
    elif material_name == "M113_PaintDark":
        # Subtle MERDC breakup on darker painted M113A1 trim, stowage boxes, and grilles.
        material.set_shader_parameter("base_color", Color("363d2d"))
        material.set_shader_parameter("camo_strength", 0.45)
        material.set_shader_parameter("camo_scale", 0.44)
    elif material_name == "M577_Paint":
        # Cold War US Army MERDC Winter Verdant 4-color camouflage on M577 Command Post Carrier.
        material.set_shader_parameter("base_color", Color("3f4834"))
        material.set_shader_parameter("camo_strength", 1.0)
        material.set_shader_parameter("camo_scale", 0.44)
    elif material_name == "M577_PaintDark":
        # Subtle MERDC breakup on darker painted M577 trim, APU housing, and stowage crates.
        material.set_shader_parameter("base_color", Color("363d2d"))
        material.set_shader_parameter("camo_strength", 0.45)
        material.set_shader_parameter("camo_scale", 0.44)
    elif material_name == "M151_Paint":
        # Cold War US Army MERDC Winter Verdant 4-color camouflage on M151A2 MUTT recon jeep.
        material.set_shader_parameter("base_color", Color("3f4834"))
        material.set_shader_parameter("camo_strength", 1.0)
        material.set_shader_parameter("camo_scale", 0.50)
    elif material_name == "M151_PaintDark":
        # Subtle MERDC breakup on darker painted M151A2 bumpers, ROPS bars, and radio box.
        material.set_shader_parameter("base_color", Color("363d2d"))
        material.set_shader_parameter("camo_strength", 0.45)
        material.set_shader_parameter("camo_scale", 0.50)
    elif material_name == "M812_Pontoon":
        # Weathered NATO olive/MERDC breakup on folded aluminum Ribbon Bridge bays.
        material.set_shader_parameter("base_color", Color("3d4433"))
        material.set_shader_parameter("camo_strength", 0.55)
        material.set_shader_parameter("camo_scale", 0.34)
        material.set_shader_parameter("streak_strength", 0.24)
        material.set_shader_parameter("edge_wear_strength", 0.28)
    elif material_name == "M812_AluminumDeck":
        # Brushed aluminum roadway trim and top wear runners catch sky specular cleanly.
        material.set_shader_parameter("metallic_value", 0.48)
        material.set_shader_parameter("roughness_value", 0.46)
        material.set_shader_parameter("specular_value", 0.56)
        material.set_shader_parameter("dirt_strength", 0.40)
        material.set_shader_parameter("edge_wear_strength", 0.0)
    return material
