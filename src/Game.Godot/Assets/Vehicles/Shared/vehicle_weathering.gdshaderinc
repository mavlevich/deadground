// Weathering for procedural vehicles without UVs.
// Vertex color rgb: tint times baked ambient occlusion (linear multiplier).
// Vertex color alpha: baked dirt mask (lower hull, running gear, crevices).
// Noise uses mesh-local positions, so patterns stay fixed to the vehicle
// while it drives and to the turret while it turns.
// Running gear motion (meshes exported by vehicle_kit.emit_motion_parts):
//   wheel: UV = axle center (y, z), UV2 = (rolling radius, 0)
//   link:  UV = position one cycle later (y, z), UV2 = (link turn over the cycle, cycle length)
// Only vehicle_weathering_motion.gdshader (VEHICLE_MOTION) runs this; static meshes use
// vehicle_weathering.gdshader and carry no per-instance parameter.

global uniform float weather_wetness;

uniform vec4 base_color : source_color = vec4(0.32, 0.33, 0.24, 1.0);
uniform float roughness_value : hint_range(0.0, 1.0) = 0.82;
uniform float metallic_value : hint_range(0.0, 1.0) = 0.0;
uniform vec4 dirt_color : source_color = vec4(0.30, 0.26, 0.20, 1.0);
uniform vec4 dust_color : source_color = vec4(0.60, 0.56, 0.46, 1.0);
uniform float dirt_strength : hint_range(0.0, 1.0) = 0.65;
uniform float dust_strength : hint_range(0.0, 1.0) = 0.12;
uniform float mottle_strength : hint_range(0.0, 0.3) = 0.11;
uniform float streak_strength : hint_range(0.0, 0.5) = 0.18;
uniform float fade_strength : hint_range(0.0, 0.5) = 0.10;
uniform float specular_value : hint_range(0.0, 1.0) = 0.36;
uniform float edge_wear_strength : hint_range(0.0, 0.5) = 0.18;
uniform float noise_scale = 1.0;
#ifdef VEHICLE_MOTION
// Track travel of this side in model meters, set per mesh instance by the client.
instance uniform float track_travel = 0.0;
#endif
// Optional four-color pattern (for example MERDC Winter Verdant), painted over base_color.
uniform float camo_strength : hint_range(0.0, 1.0) = 0.0;
uniform vec4 camo_color_a : source_color = vec4(0.43, 0.36, 0.24, 1.0);
uniform vec4 camo_color_b : source_color = vec4(0.65, 0.55, 0.41, 1.0);
uniform vec4 camo_color_c : source_color = vec4(0.11, 0.11, 0.10, 1.0);
uniform float camo_scale = 0.38;

varying vec3 local_pos;
varying vec3 world_normal;

float hash31(vec3 p) {
	p = fract(p * 0.3183099 + vec3(0.71, 0.113, 0.419));
	p *= 17.0;
	return fract(p.x * p.y * p.z * (p.x + p.y + p.z));
}

float value_noise(vec3 x) {
	vec3 i = floor(x);
	vec3 f = fract(x);
	f = f * f * (3.0 - 2.0 * f);
	return mix(
		mix(mix(hash31(i), hash31(i + vec3(1, 0, 0)), f.x),
			mix(hash31(i + vec3(0, 1, 0)), hash31(i + vec3(1, 1, 0)), f.x), f.y),
		mix(mix(hash31(i + vec3(0, 0, 1)), hash31(i + vec3(1, 0, 1)), f.x),
			mix(hash31(i + vec3(0, 1, 1)), hash31(i + vec3(1, 1, 1)), f.x), f.y),
		f.z);
}

float fbm2(vec3 p) {
	return 0.6667 * value_noise(p) + 0.3333 * value_noise(p * 2.03);
}

float fbm3(vec3 p) {
	float v = 0.5714 * value_noise(p);
	p *= 2.03;
	v += 0.2857 * value_noise(p);
	p *= 2.03;
	v += 0.1429 * value_noise(p);
	return v;
}

// Rotates a (y, z) vector about the x axis; the angle is measured as atan2(y, z).
vec2 rotate_yz(vec2 yz, float a) {
	float c = cos(a);
	float s = sin(a);
	return vec2(yz.y * s + yz.x * c, yz.y * c - yz.x * s);
}

void vertex() {
	// Noise follows the rest position, so paint and dirt stay attached to moving parts.
	local_pos = VERTEX * noise_scale;
#ifdef VEHICLE_MOTION
	if (UV2.y > 0.0) {
		float phase = fract(track_travel / UV2.y);
		VERTEX.yz = mix(VERTEX.yz, UV, phase);
		NORMAL.yz = rotate_yz(NORMAL.yz, UV2.x * phase);
	} else if (UV2.x > 0.0) {
		float angle = track_travel / UV2.x;
		VERTEX.yz = UV + rotate_yz(VERTEX.yz - UV, angle);
		NORMAL.yz = rotate_yz(NORMAL.yz, angle);
	}
#endif
	world_normal = normalize((MODEL_MATRIX * vec4(NORMAL, 0.0)).xyz);
}

void fragment() {
	vec3 tint = COLOR.rgb;
	float dirt_mask = COLOR.a;

	vec3 paint = base_color.rgb;
	if (camo_strength > 0.0) {
		// Large hard-edged blotches with a slightly soft spray edge, plus thin black bands.
		vec3 p = local_pos * camo_scale;
		float n1 = fbm3(p + vec3(7.1, 2.3, 0.0));
		float n2 = fbm2(p * 1.3 + vec3(1.9, 9.4, 4.2));
		float n3 = fbm2(p * 1.7 + vec3(4.4, 0.7, 8.8));
		// Roughly 45 % green, 45 % field drab, small sand and black patches, as in MERDC.
		float a = smoothstep(0.465, 0.485, n1);
		float b = smoothstep(0.665, 0.685, n2) * (1.0 - a);
		float k = smoothstep(0.655, 0.675, n3) * (1.0 - b);
		vec3 camo = mix(paint, camo_color_a.rgb, a);
		camo = mix(camo, camo_color_b.rgb, b);
		camo = mix(camo, camo_color_c.rgb, k);
		paint = mix(paint, camo, camo_strength);
	}
	float mottle = fbm2(local_pos * 1.7);
	vec3 color = paint * tint * (1.0 + (mottle - 0.5) * 2.0 * mottle_strength);

	float grime = fbm2(local_pos * 5.0 + vec3(3.1, 0.0, 1.7));
	float dirt = clamp(dirt_mask * (0.25 + 1.3 * grime), 0.0, 1.0) * dirt_strength;
	color = mix(color, dirt_color.rgb * (0.55 + 0.45 * tint), dirt);

	// Rain and grime streaks run down walls: noise stretched along the vertical axis.
	float wall = 1.0 - smoothstep(0.35, 0.8, abs(world_normal.y));
	// A broad mask keeps them in patches under hatches and edges instead of covering every wall.
	float streak_noise = value_noise(vec3(local_pos.x * 7.0, local_pos.y * 0.6, local_pos.z * 7.0) + vec3(5.3));
	float patches = smoothstep(0.40, 0.64, mottle);
	float streak = smoothstep(0.38, 0.74, streak_noise) * patches * wall * streak_strength;
	color *= 1.0 - streak;

	// Subtle diesel exhaust soot staining around rear engine deck louvers and exhaust ports (reuses grime & mottle).
	float rear_zone = smoothstep(1.15, 2.45, local_pos.z) * smoothstep(0.55, 1.35, local_pos.y);
	float exhaust_noise = smoothstep(0.34, 0.78, grime * 0.62 + mottle * 0.38);
	float exhaust_soot = rear_zone * exhaust_noise * 0.24 * (1.0 - dirt * 0.5);
	color *= 1.0 - exhaust_soot;

	// Sun and weather fade the paint on top surfaces toward a dry, lighter olive.
	vec3 wnorm = normalize(world_normal);
	float up = smoothstep(0.5, 0.95, wnorm.y);
	color = mix(color, color * vec3(1.10, 1.08, 1.0) + vec3(0.012), up * fade_strength * (0.6 + 0.8 * mottle));
	float dust = up * smoothstep(0.34, 0.88, mottle * 0.55 + grime * 0.45) * dust_strength;
	color = mix(color, dust_color.rgb * tint, dust);

	// Physically grounded PBR separation:
	// Painted armor (4BO olive, MERDC, CARC) is strictly dielectric (metallic = 0.0).
	// Bare steel tracks and gunmetal fittings catch Sky IBL specular where clean of mud.
	float bare_metal = smoothstep(0.22, 0.34, metallic_value);
	float clean_steel = (1.0 - dirt * 0.90) * (1.0 - dust * 0.72);
	float base_metallic = mix(0.0, mix(0.72, 0.82, clamp((metallic_value - 0.30) * 1.6, 0.0, 1.0)), bare_metal);
	// Subtle cast/rolled armor micro-roughness variation breaks up large curved glacis and turret surfaces.
	float base_rough = mix(roughness_value + (mottle - 0.5) * 0.09, min(roughness_value, 0.46), bare_metal);

	// Restrained edge wear on exposed painted armor bevels and hatches (reuses mottle & grime, zero extra fbm).
	float edge_wear = 0.0;
	if (edge_wear_strength > 0.001 && bare_metal < 0.5) {
		float edge_curv = length(fwidth(wnorm));
		float exposed_ao = smoothstep(0.58, 0.90, dot(tint, vec3(0.3333)));
		float wear_patch = smoothstep(0.40, 0.74, mottle * 0.60 + grime * 0.40);
		edge_wear = smoothstep(0.16, 0.48, edge_curv) * exposed_ao * wear_patch * edge_wear_strength * (1.0 - dirt * 0.85);
		vec3 worn_steel = vec3(0.31, 0.32, 0.30) * (0.65 + 0.35 * tint);
		color = mix(color, worn_steel, edge_wear * 0.65);
	}

	// Live weather rain wetness: organic rain-film breakup across cast/rolled armor (single extra noise tap).
	float wet = clamp(weather_wetness, 0.0, 1.0);
	float wet_sheen_mask = 0.0;
	if (wet > 0.001) {
		float wet_fine = value_noise(local_pos * 9.5 + vec3(2.1, 6.4, 8.7));
		float rain_breakup = smoothstep(0.24, 0.78, mottle * 0.55 + wet_fine * 0.45);
		float rain_sheet = smoothstep(0.28, 0.90, wnorm.y);
		float wall_run = wall * smoothstep(0.34, 0.74, streak_noise);
		float wet_film = clamp(rain_sheet * mix(0.42, 0.92, rain_breakup) + wall_run * 0.58 + 0.14, 0.0, 1.0) * wet;
		wet_sheen_mask = wet_film;
		// Darken dielectric paint, mud, dust, and rubber when soaked; keep bare steel reflectance crisp.
		color *= mix(1.0, 0.73, wet * (1.0 - bare_metal * 0.45));
		// Rain washes loose dry dust sheen into darker damp film.
		dust *= (1.0 - wet * 0.65);
		float wet_paint_rough = mix(0.56, 0.40, rain_breakup);
		float wet_target_rough = mix(wet_paint_rough, 0.24, bare_metal);
		base_rough = mix(base_rough, wet_target_rough, wet_film);
	}

	float final_rough = mix(base_rough, 0.96, max(dirt * (1.0 - wet * 0.40), dust));
	final_rough = mix(final_rough, 0.38, edge_wear);
	float final_spec = mix(specular_value * (1.0 - 0.55 * dirt), mix(0.46, 0.62, bare_metal), wet_sheen_mask * 0.78);
	float final_metallic = clamp(base_metallic * clean_steel + edge_wear * 0.55, 0.0, 0.92);

	ALBEDO = color;
	ROUGHNESS = clamp(final_rough, 0.08, 1.0);
	SPECULAR = clamp(final_spec, 0.05, 0.95);
	METALLIC = final_metallic;
}
