shader_type spatial;
render_mode cull_back, diffuse_burley, specular_schlick_ggx;

global uniform float weather_wetness;

uniform sampler2D fog_texture : filter_linear, repeat_disable;
uniform vec2 map_size = vec2(5000.0, 5000.0);
uniform bool fog_enabled = false;

// Per-wreck deterministic damage parameters set once on spawn (ember_intensity decays while cooling).
// remnant_paint is passed in linear RGB space matching authored Soviet 4BO / US MERDC paint tones.
instance uniform float wreck_seed = 0.0;
instance uniform float char_amount = 0.78;
instance uniform float ember_intensity = 0.0;
instance uniform vec3 remnant_paint = vec3(0.088, 0.092, 0.040);

varying vec3 local_pos;
varying vec3 world_pos;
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
	return 0.6667 * value_noise(p) + 0.3333 * value_noise(p * 2.04);
}

// Blistered heat-oxidized armor scale and velvety soot micro-relief heightfield.
float wreck_micro_height(vec3 p, float blister_amt) {
	float grain = value_noise(p * 24.0);
	float fine = value_noise(p * 48.0 + vec3(3.1, 7.4, 2.9));
	float h = grain * 0.56 + fine * 0.44;
	if (blister_amt > 0.02) {
		float scale = value_noise(p * 11.5 + vec3(6.2, 1.8, 9.4));
		float blister = smoothstep(0.46, 0.78, scale);
		h = mix(h, h * 0.55 + blister * 0.65, blister_amt);
	}
	return h;
}

void vertex() {
	local_pos = VERTEX;
	world_pos = (MODEL_MATRIX * vec4(VERTEX, 1.0)).xyz;
	world_normal = normalize((MODEL_MATRIX * vec4(NORMAL, 0.0)).xyz);
}

void fragment() {
	vec3 wnorm = normalize(world_normal);
	vec3 seed_offset = vec3(wreck_seed * 13.7, wreck_seed * 5.3, wreck_seed * 19.1);
	vec3 p = local_pos + seed_offset;

	// Baked vertex AO (COLOR.rgb) and crevice/lower-hull dirt mask (COLOR.a) from vehicle_kit.
	float ao = clamp(dot(COLOR.rgb, vec3(0.3333)), 0.16, 1.0);
	float crevice = clamp(COLOR.a, 0.0, 1.0);

	float n_broad = fbm2(p * 1.25);
	float n_med = value_noise(p * 3.8 + vec3(4.2, 1.7, 8.3));
	float n_fine = value_noise(p * 9.5 + vec3(9.1, 3.5, 2.4));

	// Anatomically anchored heat zones: engine deck (rear) and fighting compartment / turret ring (center).
	float ring_dist = length(local_pos.xz - vec2(0.0, -0.05));
	float engine_dist = length((local_pos.xz - vec2(0.0, 1.55)) * vec2(0.85, 0.65));
	float flank_bias = (fract(wreck_seed * 7.13) - 0.5) * 0.9;
	float impact_dist = length(local_pos - vec3(flank_bias, 1.25, 0.35));

	float ring_heat = 1.0 - smoothstep(0.65, 2.45, ring_dist + (n_broad - 0.5) * 0.65);
	float engine_heat = 1.0 - smoothstep(0.55, 2.15, engine_dist + (n_broad - 0.5) * 0.60);
	float impact_heat = 1.0 - smoothstep(0.45, 1.95, impact_dist + (n_broad - 0.5) * 0.55);
	float heat_zone = max(max(ring_heat, engine_heat), impact_heat * 0.85);

	// Vertical carbon soot plumes streaking upward along turret sides and rear fenders.
	float wall = 1.0 - smoothstep(0.35, 0.85, abs(wnorm.y));
	float soot_plume = value_noise(vec3(p.x * 4.5, p.y * 0.75, p.z * 4.5) + vec3(2.7));
	float vertical_soot = smoothstep(0.38, 0.74, soot_plume) * wall * smoothstep(0.35, 1.70, local_pos.y);

	// Coherent archetype burn curves:
	// - Immobilized (char_amount ~0.40): preserves authentic olive/MERDC armor with a focused blast/engine scorch.
	// - InternalFire (char_amount ~0.78): entire hull darkened and soot-coated (floor >= 0.56, zero pale cow-spots).
	// - CatastrophicCookOff (char_amount ~0.94): whole hull heavily carbonized & heat-oxidized (floor >= 0.82).
	float severe_fire = smoothstep(0.56, 0.80, char_amount);
	float catastrophic = smoothstep(0.84, 0.96, char_amount);
	float hull_burn_floor = mix(0.04, mix(0.56, 0.84, catastrophic), severe_fire);
	float burn = clamp(
		max(hull_burn_floor, char_amount * mix(0.18, 1.25, heat_zone)) +
		vertical_soot * (0.16 + 0.30 * char_amount) +
		(n_med - 0.5) * 0.14,
		0.0, 1.0);

	// 1. Dusty remnant military paint (linear RGB, grounded by baked AO and lower-hull mud).
	vec3 paint_col = remnant_paint * mix(0.76, 1.06, n_broad) * mix(0.48, 1.0, ao);
	vec3 mud_col = vec3(0.068, 0.056, 0.042) * mix(0.60, 1.0, ao);
	paint_col = mix(paint_col, mud_col, crevice * 0.65);

	// 2. Heat-blistered dark gunmetal steel and deep velvety carbon soot.
	vec3 dark_steel = vec3(0.042, 0.041, 0.040) * mix(0.72, 1.18, n_fine) * mix(0.45, 1.0, ao);
	vec3 carbon_soot = vec3(0.014, 0.0135, 0.013) * mix(0.78, 1.15, n_fine);

	// 3. Fine heat-oxidized iron scale (tightly grained dark burnt-umber crust on torched upper steel, never muddy blotches).
	vec3 oxide_col = mix(vec3(0.056, 0.028, 0.016), vec3(0.092, 0.044, 0.022), n_fine) * mix(0.50, 1.0, ao);
	float oxide_grain = smoothstep(0.50, 0.84, n_fine * 0.64 + n_med * 0.36);
	float oxide_zone = smoothstep(0.22, 0.80, wnorm.y + 0.22) * smoothstep(0.50, 0.95, burn);
	float oxide_mask = clamp(oxide_grain * oxide_zone * severe_fire * mix(0.28, 0.48, catastrophic), 0.0, 0.48);

	// 4. Subtle fine calcified ash dusting strictly around the breached turret ring on Cook-Off hulls.
	vec3 ash_col = vec3(0.15, 0.145, 0.138) * mix(0.60, 1.0, ao);
	float ring_rim = (1.0 - smoothstep(0.95, 1.65, ring_dist)) * smoothstep(1.05, 1.50, local_pos.y);
	float ash_dust = ring_rim * smoothstep(0.45, 0.85, wnorm.y) * smoothstep(0.52, 0.82, n_fine) * catastrophic;

	vec3 col = mix(paint_col, dark_steel, smoothstep(0.30, 0.66, burn));
	col = mix(col, oxide_col, oxide_mask);
	float soot_mask = smoothstep(0.56, 0.92, burn + vertical_soot * 0.30);
	col = mix(col, carbon_soot, soot_mask * 0.82);
	col = mix(col, ash_col, ash_dust * 0.48);

	// Physically grounded PBR: soot, rust scale, and ash are dead matte; bare blistered steel and torn edges catch subtle sky sheen.
	float edge_curv = length(fwidth(wnorm));
	float scorched_edge = smoothstep(0.18, 0.52, edge_curv) * smoothstep(0.45, 0.88, ao) * severe_fire * (1.0 - crevice * 0.8);
	float exposed_steel = clamp(
		smoothstep(0.38, 0.68, burn) * (1.0 - soot_mask * 0.84) * (1.0 - oxide_mask * 0.82) * (1.0 - crevice * 0.85) +
		scorched_edge * 0.42,
		0.0, 1.0);
	col = mix(col, vec3(0.12, 0.115, 0.11) * ao, scorched_edge * 0.24);
	float rough = mix(0.88, 0.97, clamp(soot_mask * 0.65 + oxide_mask * 0.55 + ash_dust * 0.5, 0.0, 1.0));
	rough = mix(rough, 0.48, exposed_steel);
	float metal = exposed_steel * 0.52;
	float spec = mix(0.10, 0.40, exposed_steel);

	// Live weather rain wetness: organically broken damp film (never shiny plastic glare).
	float wet = clamp(weather_wetness, 0.0, 1.0);
	if (wet > 0.001) {
		float wet_breakup = smoothstep(0.28, 0.76, n_med * 0.62 + n_fine * 0.38);
		float rain_top = smoothstep(0.25, 0.88, wnorm.y);
		float wet_film = clamp(rain_top * 0.82 + 0.14, 0.0, 1.0) * wet * mix(0.45, 1.0, wet_breakup) * (1.0 - ash_dust * 0.65);
		col *= mix(1.0, 0.74, wet);
		rough = mix(rough, mix(0.42, 0.56, 1.0 - wet_breakup), wet_film);
		spec = mix(spec, 0.44, wet_film);
	}

	// Localized internal fire glow inside breached turret ring & engine louvers plus warm firelight bounce onto nearby charred plates.
	vec3 emission = vec3(0.0);
	if (ember_intensity > 0.005) {
		float pulse = 0.78 + 0.22 * sin(TIME * 7.4 + wreck_seed * 11.3 + local_pos.x * 2.0 + local_pos.z * 1.7)
			+ 0.08 * cos(TIME * 13.1 + local_pos.z * 3.2);
		float ring_core = 1.0 - smoothstep(0.44, 1.32, ring_dist);
		float engine_core = (1.0 - smoothstep(0.34, 1.12, engine_dist)) * 0.80;
		float compartment_mask = max(ring_core, engine_core);
		float height_gate = smoothstep(0.96, 1.36, local_pos.y);
		float barrel_exclude = 1.0 - smoothstep(1.40, 2.15, -local_pos.z);
		float crevice_vent = smoothstep(0.78, 0.24, ao);
		float ember_veins = smoothstep(0.40, 0.78, n_fine * 0.58 + n_med * 0.42);
		float ember_mask = compartment_mask * height_gate * barrel_exclude * mix(0.40, 1.0, crevice_vent) * ember_veins;
		vec3 deep_red = vec3(1.25, 0.20, 0.018);
		vec3 hot_amber = vec3(2.65, 0.86, 0.12);
		vec3 hot_col = mix(deep_red, hot_amber, smoothstep(0.22, 0.80, ember_mask));
		// Tight warm firelight bounce strictly on upper deck & turret cheeks around burning hatches/ring
		float bounce_prox = max(1.0 - smoothstep(0.50, 1.72, ring_dist), (1.0 - smoothstep(0.45, 1.48, engine_dist)) * 0.72);
		float bounce_facing = smoothstep(-0.05, 0.70, wnorm.y + 0.18) * barrel_exclude * smoothstep(0.95, 1.38, local_pos.y);
		vec3 fire_bounce = vec3(0.40, 0.11, 0.016) * bounce_prox * bounce_facing * (0.65 + 0.35 * n_med) * pulse;
		emission = (hot_col * ember_mask * 0.95 * pulse + fire_bounce * 0.45) * ember_intensity;
	}

	// Distance-faded 3D procedural micro-normal relief for heat-blistered paint, oxidized iron scale, and velvety soot.
	float detail_fade = 1.0 - smoothstep(18.0, 58.0, length(VERTEX));
	if (detail_fade > 0.01) {
		float blister = clamp(smoothstep(0.32, 0.88, burn) * 0.75 + oxide_mask * 0.65, 0.0, 1.0);
		float eps = 0.015;
		float h0 = wreck_micro_height(p, blister);
		float hx = wreck_micro_height(p + vec3(eps, 0.0, 0.0), blister);
		float hy = wreck_micro_height(p + vec3(0.0, eps, 0.0), blister);
		float hz = wreck_micro_height(p + vec3(0.0, 0.0, eps), blister);
		vec3 grad_local = vec3(hx - h0, hy - h0, hz - h0) / eps;
		vec3 grad_view = mat3(VIEW_MATRIX) * (mat3(MODEL_MATRIX) * grad_local);
		vec3 grad_tan = grad_view - NORMAL * dot(grad_view, NORMAL);
		float bump_amp = mix(0.006, 0.015, blister) * detail_fade;
		NORMAL = normalize(NORMAL - grad_tan * bump_amp);
	}

	// Honest Fog of War dimming and ember suppression outside LOS.
	if (fog_enabled) {
		vec2 fog_uv = clamp(world_pos.xz / map_size, vec2(0.0), vec2(1.0));
		float vis = texture(fog_texture, fog_uv).r;
		float gray = dot(col, vec3(0.299, 0.587, 0.114));
		vec3 unseen = mix(col, vec3(gray), 0.35) * 0.45;
		col = mix(unseen, col, vis);
		emission *= vis;
	}

	float cavity_ao = mix(1.0, smoothstep(0.20, 0.90, ao), 0.62) * (1.0 - soot_mask * 0.22);

	ALBEDO = col;
	EMISSION = emission;
	ROUGHNESS = clamp(rough, 0.14, 1.0);
	SPECULAR = clamp(spec, 0.04, 0.80);
	METALLIC = clamp(metal, 0.0, 0.75);
	AO = clamp(cavity_ao, 0.22, 1.0);
	AO_LIGHT_AFFECT = 0.46;
}
