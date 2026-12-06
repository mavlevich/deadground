shader_type spatial;
render_mode blend_mix, depth_draw_opaque, cull_disabled;

// Physically-based Baltic river & coastal water:
// 512x512 FFT wind-chop normal map with dual-phase spline flow-mapping & calm wind-gust slicks,
// real-time planar world reflections (bridge arch, buildings, trees, sky),
// depth-safe riverbed refraction, Beer-Lambert spectral absorption, and organic waterline feathering.
uniform sampler2D water_normal : hint_normal, filter_linear_mipmap, repeat_enable;
uniform sampler2D macro_tex : filter_linear_mipmap, repeat_enable;
uniform sampler2D reflection_texture : source_color, filter_linear_mipmap;
uniform bool has_planar_reflection = false;
uniform sampler2D screen_texture : hint_screen_texture, filter_linear_mipmap;
uniform sampler2D depth_texture : hint_depth_texture, filter_linear_mipmap;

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

    // River-aligned tangent frame so current visibly follows every bend of the Ustye spline
    vec2 fwd = normalize(flow_dir);
    vec2 right = vec2(-fwd.y, fwd.x);
    vec2 flow_coords = vec2(dot(xz, right), dot(xz, fwd));
    float current_mult = mix(0.35, 1.0, is_river);
    float t = TIME * max(flow_speed, 0.08);

    // Non-harmonic rotated world coordinates prevent any repeating tile grid
    vec2 rot1_xz = vec2(xz.x * 0.80 - xz.y * 0.60, xz.x * 0.60 + xz.y * 0.80);
    vec2 rot2_xz = vec2(xz.x * 0.36 + xz.y * 0.93, -xz.x * 0.93 + xz.y * 0.36);

    // Broad wind-gust patches: calm glassy river slicks alternate organically with gentle wind-ruffled ripples
    vec4 eddy_sample = texture(macro_tex, flow_coords * vec2(0.014, 0.008) - vec2(0.0, t * 0.09 * current_mult));
    vec4 gust_sample = texture(macro_tex, rot1_xz * 0.011 + vec2(t * 0.018, -t * 0.014));
    float wind_gust = smoothstep(0.24, 0.80, gust_sample.r * 0.60 + eddy_sample.g * 0.40);

    // Dual-phase spline flow-mapping on the 512x512 FFT wind-chop normal map (zero sine stripes, zero stretching)
    float flow_cycle = t * 0.22 * current_mult;
    float ph0 = fract(flow_cycle);
    float ph1 = fract(flow_cycle + 0.5);
    float ph_blend = abs(2.0 * ph0 - 1.0);
    float flow_dist = 0.55;

    vec2 uv_base = flow_coords * 0.036;
    vec2 n_flow0 = texture(water_normal, uv_base - vec2(0.0, ph0 * flow_dist)).xy * 2.0 - 1.0;
    vec2 n_flow1 = texture(water_normal, uv_base - vec2(0.0, ph1 * flow_dist) + vec2(0.37, 0.19)).xy * 2.0 - 1.0;
    vec2 n_flow = mix(n_flow0, n_flow1, ph_blend);

    // Mid-scale cross-wind FFT chop + fine capillary wind shimmer
    vec2 n_mid = texture(water_normal, rot1_xz * 0.092 + vec2(t * 0.055, -t * 0.042)).xy * 2.0 - 1.0;
    vec2 n_fine = texture(water_normal, rot2_xz * 0.245 + vec2(-t * 0.09, t * 0.075)).xy * 2.0 - 1.0;

    // Transform each normal layer cleanly into world XZ and keep calm, realistic inland-river slope amplitude
    vec2 slope_flow = right * n_flow.x + fwd * n_flow.y;
    vec2 slope_mid = vec2(n_mid.x * 0.80 + n_mid.y * 0.60, -n_mid.x * 0.60 + n_mid.y * 0.80);
    vec2 slope_fine = vec2(n_fine.x * 0.36 - n_fine.y * 0.93, n_fine.x * 0.93 + n_fine.y * 0.36);

    float calm_amp = mix(0.55, 1.15, wind_gust);
    vec2 world_slope = (
        slope_flow * 0.22 +
        slope_mid * (0.26 * mix(0.40, 1.0, mid_fade)) +
        slope_fine * (0.18 * detail_fade)
    ) * calm_amp;

    vec3 wave_n = normalize(vec3(world_slope.x, 1.0, world_slope.y));
    vec3 view_n = normalize(mat3(VIEW_MATRIX) * wave_n);
    NORMAL = view_n;

    // Exact water column depth along view ray
    float surface_z = -VERTEX.z;
    float scene_z = reconstruct_linear_depth(SCREEN_UV, INV_PROJECTION_MATRIX);
    float water_depth = max(0.0, scene_z - surface_z);
    float depth_factor = clamp(water_depth / depth_distance, 0.0, 1.0);

    // Depth-safe screen-space refraction of submerged riverbed, stones, and bridge piers
    vec2 refr_offset = wave_n.xz * clamp(water_depth * 0.008, 0.0, 0.014) * mix(0.35, 1.0, mid_fade);
    vec2 refr_uv = clamp(SCREEN_UV + refr_offset, vec2(0.002), vec2(0.998));
    float refr_scene_z = reconstruct_linear_depth(refr_uv, INV_PROJECTION_MATRIX);
    float refr_depth = refr_scene_z - surface_z;
    vec2 safe_uv = refr_depth > 0.02 ? refr_uv : SCREEN_UV;
    float safe_depth = refr_depth > 0.02 ? refr_depth : water_depth;
    vec3 seabed_col = textureLod(screen_texture, safe_uv, 0.0).rgb;

    // Subtle sunlit micro-caustics in clear shallow water (< 1.5m)
    float shallow_vis = (1.0 - smoothstep(0.06, 1.55, safe_depth)) * smoothstep(0.02, 0.20, safe_depth);
    float caustic_pat = clamp(1.0 - length(n_mid - n_flow * 0.7) * 1.15, 0.0, 1.0);
    float caustic_web = caustic_pat * caustic_pat * caustic_pat;
    vec3 caustic_tint = mix(vec3(0.20, 0.25, 0.20), vec3(0.32, 0.22, 0.10), clamp(horizon_reflect_strength * 3.0, 0.0, 1.0));
    seabed_col += caustic_tint * caustic_web * shallow_vis * 0.34 * mid_fade;

    // Beer-Lambert exponential spectral absorption through cold Baltic river water
    vec3 absorption = exp(-safe_depth * vec3(1.48, 0.92, 0.80));
    vec3 base_water = mix(shallows_color.rgb, deep_color.rgb, smoothstep(0.0, 1.0, depth_factor));
    base_water *= mix(0.86, 1.14, eddy_sample.r * 0.65 + gust_sample.g * 0.35);

    vec3 tinted_seabed = seabed_col * mix(vec3(0.78, 0.86, 0.82), shallows_color.rgb * 1.45, 0.38);
    vec3 water_col = mix(base_water, tinted_seabed, clamp(absorption * 0.85, vec3(0.0), vec3(0.86)));

    // Physical Schlick Fresnel (IOR 1.333 => F0 = 0.02) blending refracted river depths with real-time planar reflection
    vec3 view_dir = normalize(VIEW);
    float ndotv = clamp(dot(view_n, view_dir), 0.0, 1.0);
    float fresnel = 0.02 + 0.98 * pow(1.0 - ndotv, 4.2);

    // Subtle wave-facet contrast inside the water body so FFT micro-ripples read crisply across the river
    float ripple_luma = clamp(0.5 + (n_mid.x * 0.55 - n_flow.y * 0.45 + n_fine.x * 0.30 * detail_fade) * 0.45 * calm_amp, 0.0, 1.0);
    water_col *= mix(0.88, 1.12, ripple_luma);

    vec3 reflection_emission = vec3(0.0);
    if (has_planar_reflection) {
        // Real-time mirrored world reflection (already lit by scene sun & sky -> emitted with energy conservation, never double-lit!)
        vec2 refl_distort = vec2(wave_n.x * 0.056, wave_n.z * 0.078) * mix(0.45, 1.0, mid_fade);
        vec2 refl_uv = clamp(vec2(SCREEN_UV.x, 1.0 - SCREEN_UV.y) + refl_distort, vec2(0.004), vec2(0.996));
        float refl_lod = mix(0.40, 1.65, wind_gust);
        vec3 refl_col = textureLod(reflection_texture, refl_uv, refl_lod).rgb;
        // Softly compress bright HDR sky pixels so reflections stay calm & realistic without triggering bloom or neon sunset wash
        vec3 refl_tonemapped = refl_col / (vec3(1.0) + refl_col * 0.45);
        float depth_refl_fade = smoothstep(0.05, 0.52, water_depth);
        float refl_weight = clamp((0.06 + fresnel * 0.64) * depth_refl_fade, 0.0, 0.58);
        // Energy conservation: deeper water albedo attenuates as reflection increases
        water_col *= (1.0 - refl_weight * 0.78);
        // Slight cool-water attenuation tint on reflected light
        reflection_emission = refl_tonemapped * vec3(0.82, 0.88, 0.90) * refl_weight * 0.68;
    } else if (horizon_reflect_strength > 0.001) {
        vec3 warm_amber = mix(vec3(0.36, 0.30, 0.24), vec3(0.72, 0.50, 0.28), 0.5);
        water_col = mix(water_col, warm_amber, clamp(fresnel * (0.18 + horizon_reflect_strength * 0.45), 0.0, 0.34));
    }

    // Variable wind-slick roughness: glassy calm eddies (0.045) mirror the bridge/sky, wind-ruffled patches sparkle (0.125)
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

    // Smooth domain-warped organic waterline feather (zero 6.25m terrain grid sawtooth)
    float edge_warp = (eddy_sample.a - 0.5) * 0.18 + (n_flow.x * 0.06);
    float warped_depth = max(0.0, water_depth + edge_warp);

    ALBEDO = water_col;
    EMISSION = reflection_emission;
    ALPHA = smoothstep(0.0, 0.24, warped_depth);
    ROUGHNESS = effective_roughness;
    METALLIC = 0.0;
    SPECULAR = 0.26;
}
