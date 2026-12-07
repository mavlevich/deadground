shader_type spatial;
render_mode blend_mix, depth_draw_opaque, cull_disabled;

// Physically-based Baltic river & coastal water:
// 512x512 FFT wind-chop normal map with lively downstream spline flow-mapping & wind-gust slicks,
// distance-culled real-time planar world reflections (bridge arch, buildings, trees, sky),
// zero-flush TBDR Beer-Lambert translucency, shallow sunlit micro-caustics, and organic lapping waterline.
uniform sampler2D water_normal : hint_normal, filter_linear_mipmap, repeat_enable;
uniform sampler2D macro_tex : filter_linear_mipmap, repeat_enable;
uniform sampler2D reflection_texture : source_color, filter_linear_mipmap;
uniform bool has_planar_reflection = false;
uniform float planar_reflection_strength : hint_range(0.0, 1.0) = 1.0;
// No hint_screen_texture: hardware alpha blending keeps Metal TBDR in on-chip tile memory without MSAA resolve flushes
uniform sampler2D depth_texture : hint_depth_texture, filter_linear;

uniform vec4 shallows_color : source_color = vec4(0.22, 0.30, 0.27, 0.86);
uniform vec4 deep_color : source_color = vec4(0.08, 0.14, 0.16, 0.98);
uniform float depth_distance : hint_range(0.1, 6.0) = 2.4;
uniform float roughness : hint_range(0.0, 1.0) = 0.085;
uniform float metallic : hint_range(0.0, 1.0) = 0.0;
uniform float flow_speed : hint_range(0.0, 1.0) = 0.16;
uniform vec4 horizon_reflect_color : source_color = vec4(0.54, 0.60, 0.64, 1.0);
uniform float horizon_reflect_strength : hint_range(0.0, 1.0) = 0.0;
uniform float rain_ripple : hint_range(0.0, 1.0) = 0.0;

varying vec3 world_pos;
varying vec2 flow_dir;
varying float is_river;

float hash21(vec2 p) {
    p = fract(p * vec2(127.1, 311.7));
    p += dot(p, p + 34.57);
    return fract(p.x * p.y);
}

float rain_ring_layer(vec2 xz, float scale, float speed, float time) {
    vec2 g = xz * scale;
    vec2 cell = floor(g);
    vec2 f = fract(g);
    vec2 drop_center = vec2(
        0.22 + 0.56 * hash21(cell + vec2(1.7, 9.2)),
        0.22 + 0.56 * hash21(cell + vec2(8.3, 2.8)));
    float age = fract(time * speed + hash21(cell + vec2(4.1, 5.6)));
    float dist = length(f - drop_center);
    float radius = age * 0.42;
    float ring = smoothstep(0.055, 0.0, abs(dist - radius));
    return ring * smoothstep(0.0, 0.08, age) * (1.0 - age) * (1.0 - age);
}

float reconstruct_linear_depth(vec2 uv, mat4 inv_proj) {
    float depth_raw = textureLod(depth_texture, uv, 0.0).r;
    vec3 ndc = vec3(uv * 2.0 - 1.0, depth_raw);
    vec4 view_pos = inv_proj * vec4(ndc, 1.0);
    view_pos.xyz /= view_pos.w;
    return -view_pos.z;
}

void vertex() {
    world_pos = (MODEL_MATRIX * vec4(VERTEX, 1.0)).xyz;
    vec2 encoded = COLOR.rg * 2.0 - 1.0;
    float len = length(encoded);
    flow_dir = len > 0.05 ? (encoded / len) : vec2(0.0, 1.0);
    is_river = COLOR.b;
}

void fragment() {
    vec2 xz = world_pos.xz;
    float px_size = max(length(dFdx(xz)), length(dFdy(xz)));
    float mid_fade = smoothstep(2.60, 0.16, px_size);
    float detail_fade = smoothstep(1.10, 0.08, px_size);

    // Exact metric spline coordinates from mesh UV (meters across river, meters downstream along spline -> zero bend shear!)
    vec2 fwd = normalize(flow_dir);
    vec2 right = vec2(-fwd.y, fwd.x);
    vec2 flow_coords = UV;
    float current_mult = mix(0.28, 1.0, is_river);
    float speed_scale = max(flow_speed / 0.16, 0.5);
    float t_sec = TIME * speed_scale;

    // Downstream-drifting current eddies & organic wind-gust slicks (~2.2 m/s visible drift)
    vec2 rot1_xz = vec2(xz.x * 0.80 - xz.y * 0.60, xz.x * 0.60 + xz.y * 0.80);
    vec4 eddy_sample = texture(macro_tex, flow_coords * vec2(0.016, 0.010) - vec2(0.0, t_sec * 0.036 * current_mult));
    vec4 gust_sample = texture(macro_tex, rot1_xz * 0.011 + vec2(t_sec * 0.012, -t_sec * 0.009));
    float wind_gust = smoothstep(0.24, 0.80, gust_sample.r * 0.58 + eddy_sample.g * 0.42);

    // Layer 1: smooth dual-phase spline flow on the 512x512 FFT normal map (~2.4 m/s broad river current)
    float flow_cycle = t_sec * 0.22 * current_mult;
    float ph0 = fract(flow_cycle);
    float ph1 = fract(flow_cycle + 0.5);
    float ph_blend = abs(2.0 * ph0 - 1.0);
    float flow_dist = 0.42;

    vec2 uv_base = flow_coords * vec2(0.038, 0.034);
    vec2 n_flow0 = texture(water_normal, uv_base - vec2(0.0, ph0 * flow_dist)).xy * 2.0 - 1.0;
    vec2 n_flow = n_flow0;
    vec2 n_mid = vec2(0.0);
    if (mid_fade > 0.01) {
        vec2 n_flow1 = texture(water_normal, uv_base - vec2(0.0, ph1 * flow_dist) + vec2(0.37, 0.19)).xy * 2.0 - 1.0;
        n_flow = mix(n_flow0, n_flow1, ph_blend);
        // Layer 2: continuous downstream river chop (never pulses; unmistakably conveys current direction in motion)
        vec2 uv_mid = flow_coords * vec2(0.088, 0.076) - vec2(t_sec * 0.018, t_sec * 0.19 * current_mult);
        n_mid = texture(water_normal, uv_mid).xy * 2.0 - 1.0;
    }

    // Layer 3: lively cross-angled fine capillary shimmer (culled cleanly at wide strategic zoom)
    vec2 n_fine = vec2(0.0);
    if (detail_fade > 0.01) {
        vec2 uv_fine = flow_coords * vec2(0.205, 0.185) - vec2(-t_sec * 0.075, t_sec * 0.34 * current_mult);
        n_fine = texture(water_normal, uv_fine).xy * 2.0 - 1.0;
    }

    vec2 local_slope = (
        n_flow * 0.22 +
        n_mid * (0.27 * mix(0.42, 1.0, mid_fade)) +
        n_fine * (0.19 * detail_fade)
    ) * mix(0.58, 1.16, wind_gust);
    vec2 world_slope = right * local_slope.x + fwd * local_slope.y;

    vec3 wave_n = normalize(vec3(world_slope.x, 1.0, world_slope.y));
    vec3 view_n = normalize(mat3(VIEW_MATRIX) * wave_n);
    NORMAL = view_n;

    // Exact water column depth along view ray
    float surface_z = -VERTEX.z;
    float scene_z = reconstruct_linear_depth(SCREEN_UV, INV_PROJECTION_MATRIX);
    float water_depth = max(0.0, scene_z - surface_z);
    float depth_factor = clamp(water_depth / depth_distance, 0.0, 1.0);

    // Beer-Lambert optical absorption & depth-graded Baltic river palette (zero-flush TBDR hardware alpha blending)
    vec3 base_water = mix(shallows_color.rgb, deep_color.rgb, smoothstep(0.0, 1.0, depth_factor));
    base_water *= mix(0.85, 1.15, eddy_sample.r * 0.65 + gust_sample.g * 0.35);

    // Animated sunlit micro-caustics shimmering through clear shallow water (< 1.55m)
    float shallow_vis = (1.0 - smoothstep(0.06, 1.55, water_depth)) * smoothstep(0.02, 0.22, water_depth);
    float caustic_pat = clamp(1.0 - length(n_mid - n_flow * 0.72) * 1.15, 0.0, 1.0);
    float caustic_web = caustic_pat * caustic_pat * caustic_pat;
    vec3 caustic_tint = mix(vec3(0.18, 0.23, 0.19), vec3(0.28, 0.19, 0.09), clamp(horizon_reflect_strength * 3.0, 0.0, 1.0));
    vec3 water_col = base_water + caustic_tint * caustic_web * shallow_vis * 0.38 * mid_fade;

    // Dynamic downstream current streaks & wave-facet contrast so ~2.4 m/s river flow reads clearly in motion
    float ripple_luma = clamp(0.5 + (n_mid.x * 0.58 - n_flow.y * 0.42 + n_fine.x * 0.35 * detail_fade) * 0.62, 0.0, 1.0);
    water_col *= mix(0.82, 1.18, ripple_luma);
    if (is_river > 0.5 && water_depth > 0.40) {
        float streak = smoothstep(0.64, 0.88, eddy_sample.g) * smoothstep(0.50, 0.85, ripple_luma);
        water_col += vec3(0.038, 0.046, 0.048) * streak * mid_fade;
    }

    // Physical Schlick Fresnel (IOR 1.333 => F0 = 0.02)
    vec3 view_dir = normalize(VIEW);
    float ndotv = clamp(dot(view_n, view_dir), 0.0, 1.0);
    float fresnel = 0.02 + 0.98 * pow(1.0 - ndotv, 4.2);

    vec3 reflection_emission = vec3(0.0);
    float active_planar = has_planar_reflection ? planar_reflection_strength : 0.0;
    if (active_planar > 0.01) {
        // Real-time mirrored world reflection softened slightly & distorted by flowing FFT ripples (zero pixelation at 480p)
        vec2 refl_distort = vec2(wave_n.x * 0.078, wave_n.z * 0.105) * mix(0.48, 1.0, mid_fade);
        vec2 refl_uv = clamp(vec2(SCREEN_UV.x, 1.0 - SCREEN_UV.y) + refl_distort, vec2(0.004), vec2(0.996));
        float refl_lod = mix(0.88, 1.85, wind_gust);
        vec3 refl_col = textureLod(reflection_texture, refl_uv, refl_lod).rgb;
        vec3 refl_tonemapped = refl_col / (vec3(1.0) + refl_col * 0.45);
        float depth_refl_fade = smoothstep(0.05, 0.52, water_depth);
        float refl_weight = clamp((0.06 + fresnel * 0.64) * depth_refl_fade * active_planar, 0.0, 0.58);
        water_col *= (1.0 - refl_weight * 0.78);
        reflection_emission = refl_tonemapped * vec3(0.82, 0.88, 0.90) * refl_weight * 0.68;
    }
    if (active_planar < 0.99 && horizon_reflect_strength > 0.001) {
        // Smooth sky Fresnel fallback when planar reflections fade out at wide strategic zoom
        float fallback_w = (1.0 - active_planar) * clamp(fresnel * (0.16 + horizon_reflect_strength * 0.42), 0.0, 0.34);
        vec3 warm_amber = mix(vec3(0.36, 0.30, 0.24), vec3(0.72, 0.50, 0.28), 0.5);
        water_col = mix(water_col, warm_amber, fallback_w);
    }

    // Variable wind-slick roughness: glassy eddies (0.045) mirror the bridge/sky, wind-ruffled patches sparkle (0.125)
    float effective_roughness = mix(0.048, 0.128, wind_gust);
    if (rain_ripple > 0.001) {
        float ripple_fade = smoothstep(0.95, 0.10, px_size);
        if (ripple_fade > 0.001) {
            float rings = rain_ring_layer(xz, 0.42, 1.25, TIME) * rain_ripple * ripple_fade;
            vec3 ring_col = mix(horizon_reflect_color.rgb, vec3(0.78, 0.84, 0.90), 0.50);
            water_col = mix(water_col, ring_col, rings * 0.30);
            effective_roughness = mix(effective_roughness, 0.24, rain_ripple * 0.48);
        }
    }

    // Smooth domain-warped organic waterline with Beer-Lambert optical opacity so shallow riverbed dissolves cleanly into wet bank
    float lap = sin(t_sec * 2.1 - eddy_sample.r * 6.28318) * 0.032 * mid_fade;
    float edge_warp = (eddy_sample.a - 0.5) * 0.24 + (n_flow.x * 0.06) + lap;
    float warped_depth = max(0.0, water_depth + edge_warp);
    float optical_opacity = clamp(1.0 - exp(-warped_depth * 1.35), 0.0, 0.96);

    ALBEDO = water_col;
    EMISSION = reflection_emission;
    ALPHA = smoothstep(0.0, 0.36, warped_depth) * mix(0.42, 1.0, optical_opacity);
    ROUGHNESS = effective_roughness;
    METALLIC = 0.0;
    SPECULAR = 0.26;
}
