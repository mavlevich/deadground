shader_type spatial;
render_mode blend_mix, depth_draw_never, cull_disabled, diffuse_lambert;

// 0 = 2-lane asphalt road, 1 = rural gravel road, 2 = dirt track/footpath,
// 3 = 4-lane arterial highway, 4 = 4-lane bridge deck asphalt, 5 = 2-lane bridge deck asphalt
uniform int road_type = 0;
uniform sampler2D asphalt_albedo : source_color, filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2D asphalt_normal : hint_normal, filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2D gravel_albedo : source_color, filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2D gravel_normal : hint_normal, filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2D macro_tex : filter_linear_mipmap_anisotropic, repeat_enable;

uniform vec4 base_color : source_color = vec4(0.22, 0.23, 0.24, 1.0);
uniform vec4 shoulder_color : source_color = vec4(0.36, 0.33, 0.28, 1.0);
uniform float wetness : hint_range(0.0, 1.0) = 0.0;
uniform sampler2D fog_texture : filter_linear, repeat_disable;
uniform vec2 map_size = vec2(5000.0, 5000.0);
uniform bool fog_enabled = false;

varying vec3 world_pos;
varying vec2 road_right_xz;

void vertex() {
    world_pos = (MODEL_MATRIX * vec4(VERTEX, 1.0)).xyz;
    road_right_xz = UV2;
}

// Exact 1D analytical box integral of a road stripe [center - half_w, center + half_w] over the pixel
// footprint [u - r, u + r]. Preserves exact luminance across sub-pixel camera shifts and smoothly merges
// closely-spaced double centerlines below Nyquist with zero moire or jumping during camera pan.
float aa_stripe_exact(float u, float center, float half_w, float fw) {
    float r = max(fw * 1.35, 0.0010);
    float lo = max(u - r, center - half_w);
    float hi = min(u + r, center + half_w);
    return clamp((hi - lo) / (2.0 * r), 0.0, 1.0);
}

// Exact antiderivative of a periodic 1D pulse [0, duty] with period 1.0 (Inigo Quilez filtered grid).
float dash_antideriv(float x, float duty) {
    return floor(x) * duty + min(fract(x), duty);
}

// Exact analytical box integral of road dashes along distance (zero dash-end strobing at any zoom or pan speed).
float aa_dash_exact(float dist_m, float period, float duty, float fw_m) {
    float p = dist_m / period;
    float r = max((fw_m / period) * 1.35, 0.0025);
    return clamp((dash_antideriv(p + r, duty) - dash_antideriv(p - r, duty)) / (2.0 * r), 0.0, 1.0);
}

void fragment() {
    float u = UV.x;
    float dist_m = UV.y;
    float dist_from_center = abs(u - 0.5) * 2.0; // 0 at center, 1 at outer verge
    vec2 xz = world_pos.xz;
    float px_size = max(length(dFdx(xz)), length(dFdy(xz)));
    float fw_u = max(fwidth(u), 0.0005);
    float fw_m = max(fwidth(dist_m), 0.02);
    float road_norm_fade = smoothstep(0.45, 0.08, px_size);

    // Single mipmapped macro lookup drives organic edge breakup and longitudinal wear
    vec4 macro = texture(macro_tex, xz * 0.025);
    float edge_var = (macro.a - 0.5) * 0.12 + (macro.g - 0.5) * 0.05;

    float uv_u_scale = (road_type == 3) ? 2.2 : (road_type == 4 ? 1.8 : 1.6);
    vec2 uv_asph = vec2(u * uv_u_scale, dist_m * 0.14);
    vec2 uv_grav = xz * 0.12;

    // Gentle +0.50 mip bias calms high-frequency asphalt aggregate shimmer while panning obliquely
    vec3 asph_tex = texture(asphalt_albedo, uv_asph, 0.50).rgb;
    vec2 asph_n_uv = road_norm_fade > 0.01 ? (texture(asphalt_normal, uv_asph, 0.45).xy * 2.0 - 1.0) : vec2(0.0);
    vec3 grav_tex = texture(gravel_albedo, uv_grav, 0.45).rgb;
    vec2 grav_n_world = road_norm_fade > 0.01 ? (texture(gravel_normal, uv_grav, 0.45).xy * 2.0 - 1.0) : vec2(0.0);

    // Transform road-aligned asphalt normal into world XZ using per-vertex road basis (UV2 = +UV.x in XZ)
    float rlen = length(road_right_xz);
    vec2 right_xz = rlen > 0.001 ? (road_right_xz / rlen) : vec2(1.0, 0.0);
    vec2 fwd_xz = vec2(right_xz.y, -right_xz.x);
    vec2 asph_n_world = right_xz * asph_n_uv.x + fwd_xz * asph_n_uv.y;

    // Normalize against linear equivalents of default sRGB profile anchors (#353638 and #585246)
    vec3 asph_tint = clamp(base_color.rgb / vec3(0.036, 0.037, 0.040), vec3(0.55), vec3(1.55));
    vec3 grav_tint = clamp(shoulder_color.rgb / vec3(0.097, 0.084, 0.062), vec3(0.55), vec3(1.55));

    // Sun-faded 1980s European highway tarmac tone
    vec3 col = asph_tex * asph_tint * 1.32;
    vec2 world_n = asph_n_world;
    float rough = 0.88;
    float spec = 0.08;
    float alpha = 1.0;

    if (road_type == 0 || road_type == 5) {
        // 2-lane asphalt road (0) or matching 2-lane bridge deck (5): identical weathered tarmac, tire ruts, and dashed centerline
        bool is_bridge = (road_type == 5);
        col *= mix(0.88, 1.12, macro.r);

        float rut_l = exp(-pow((u - (is_bridge ? 0.28 : 0.33)) / 0.08, 2.0));
        float rut_r = exp(-pow((u - (is_bridge ? 0.72 : 0.67)) / 0.08, 2.0));
        float rut = clamp(rut_l + rut_r, 0.0, 1.0);
        // Worn aggregate in tire tracks reads slightly cooler/lighter dry, darker glossy when wet
        col *= mix(1.0, mix(1.09, 0.82, wetness), rut * 0.72);

        // Weathered dashed centerline (~14cm width), exact analytical antiderivative AA (zero pan shimmer)
        float center_w = is_bridge ? 0.015 : 0.013;
        float center_band = aa_stripe_exact(u, 0.5, center_w, fw_u);
        float dash = aa_dash_exact(dist_m, 9.5, 0.42, fw_m);
        // Smooth macro wear only (no high-frequency asphalt grain sparkle inside thin paint stripes)
        float paint_wear = smoothstep(0.18, 0.68, macro.g * 0.68 + macro.a * 0.32);
        float line_fade = smoothstep(0.72, 0.16, px_size);
        vec3 line_col = vec3(0.49, 0.47, 0.42);
        float paint_mask = center_band * dash;
        if (is_bridge) {
            // Subtle worn gutter/edge lines tucked inside the bridge curbs
            float edge_l = aa_stripe_exact(u, 0.055, 0.014, fw_u);
            float edge_r = aa_stripe_exact(u, 0.945, 0.014, fw_u);
            paint_mask = clamp(paint_mask + (edge_l + edge_r) * 0.72, 0.0, 1.0);
            // Subtle dust accumulation directly against the concrete bridge curbs
            float curb_dust = smoothstep(0.86, 1.0, dist_from_center);
            col = mix(col, col * vec3(1.06, 1.03, 0.96), curb_dust * 0.32);
        }
        col = mix(col, line_col, paint_mask * paint_wear * 0.52 * line_fade);

        float shoulder_blend = 0.0;
        if (!is_bridge) {
            // Real dusty gravel shoulder outside asphalt crown
            shoulder_blend = smoothstep(0.73, 0.84, dist_from_center + edge_var * 0.40);
            vec3 sh_col = grav_tex * grav_tint * mix(0.92, 1.12, macro.g);
            col = mix(col, sh_col, shoulder_blend);
            world_n = mix(asph_n_world, grav_n_world, shoulder_blend);
            alpha = 1.0 - smoothstep(0.86, 1.0, dist_from_center + edge_var);
        }

        // Wet asphalt darkens naturally and catches overcast sky sheen in tire tracks
        col *= mix(1.0, 0.68, wetness);
        float wet_rut = clamp(rut * 0.75 + (1.0 - shoulder_blend) * 0.35, 0.0, 1.0) * wetness;
        rough = mix(mix(0.88, 0.94, shoulder_blend), 0.20, wet_rut);
        spec = mix(0.08, 0.68, wet_rut);
    } else if (road_type == 3 || road_type == 4) {
        // 4-lane Soviet arterial highway (3) and matching 4-lane CROSS-C bridge deck (4)
        bool is_bridge = (road_type == 4);
        col *= mix(0.88, 1.12, macro.r);

        // Four lane tire-track ruts aligned identically between highway and bridge deck
        float r1 = exp(-pow((u - (is_bridge ? 0.14 : 0.21)) / 0.055, 2.0));
        float r2 = exp(-pow((u - (is_bridge ? 0.37 : 0.39)) / 0.055, 2.0));
        float r3 = exp(-pow((u - (is_bridge ? 0.63 : 0.61)) / 0.055, 2.0));
        float r4 = exp(-pow((u - (is_bridge ? 0.86 : 0.79)) / 0.055, 2.0));
        float rut = clamp(r1 + r2 + r3 + r4, 0.0, 1.0);
        col *= mix(1.0, mix(1.09, 0.82, wetness), rut * 0.72);

        // Weathered Soviet 4-lane road markings: exact analytical box/antiderivative AA prevents double-line moire
        float paint_wear = smoothstep(0.16, 0.66, macro.g * 0.68 + macro.a * 0.32);
        float line_fade = smoothstep(0.68, 0.16, px_size);
        vec3 line_col = vec3(0.52, 0.50, 0.44);

        float c_off = is_bridge ? 0.014 : 0.0114;
        float lw = is_bridge ? 0.0075 : 0.0062;
        float dbl_l = aa_stripe_exact(u, 0.5 - c_off, lw, fw_u);
        float dbl_r = aa_stripe_exact(u, 0.5 + c_off, lw, fw_u);
        float center_double = clamp(dbl_l + dbl_r, 0.0, 1.0);

        float lane_off = is_bridge ? 0.246 : 0.200;
        float lane_l = aa_stripe_exact(u, 0.5 - lane_off, lw, fw_u);
        float lane_r = aa_stripe_exact(u, 0.5 + lane_off, lw, fw_u);
        float dash = aa_dash_exact(dist_m, 9.0, 0.42, fw_m);
        float lane_dashes = clamp(lane_l + lane_r, 0.0, 1.0) * dash;

        float edge_off = is_bridge ? 0.468 : 0.385;
        float edge_l = aa_stripe_exact(u, 0.5 - edge_off, lw * 1.08, fw_u);
        float edge_r = aa_stripe_exact(u, 0.5 + edge_off, lw * 1.08, fw_u);
        float edge_lines = clamp(edge_l + edge_r, 0.0, 1.0) * 0.72;

        float paint_mask = clamp(center_double + lane_dashes + edge_lines, 0.0, 1.0);
        col = mix(col, line_col, paint_mask * paint_wear * 0.54 * line_fade);

        float shoulder_blend = 0.0;
        if (is_bridge) {
            float curb_dust = smoothstep(0.90, 1.0, dist_from_center);
            col = mix(col, col * vec3(1.06, 1.03, 0.96), curb_dust * 0.34);
        } else {
            // Compact gravel verge outside the full 11.5m 4-lane asphalt crown
            shoulder_blend = smoothstep(0.82, 0.90, dist_from_center + edge_var * 0.32);
            vec3 sh_col = grav_tex * grav_tint * mix(0.92, 1.12, macro.g);
            col = mix(col, sh_col, shoulder_blend);
            world_n = mix(asph_n_world, grav_n_world, shoulder_blend);
            alpha = 1.0 - smoothstep(0.91, 1.0, dist_from_center + edge_var * 0.85);
        }

        col *= mix(1.0, 0.68, wetness);
        float wet_rut = clamp(rut * 0.75 + (1.0 - shoulder_blend) * 0.35, 0.0, 1.0) * wetness;
        rough = mix(mix(0.88, 0.94, shoulder_blend), 0.20, wet_rut);
        spec = mix(0.08, 0.68, wet_rut);
    } else if (road_type == 1) {
        // Rural gravel road with compacted ruts and soft grassy verge
        vec3 road_tint = clamp(base_color.rgb / vec3(0.097, 0.084, 0.062), vec3(0.55), vec3(1.55));
        col = grav_tex * road_tint * mix(0.90, 1.10, macro.r);
        world_n = grav_n_world;

        float rut_l = exp(-pow((u - 0.34) / 0.095, 2.0));
        float rut_r = exp(-pow((u - 0.66) / 0.095, 2.0));
        float rut = clamp(rut_l + rut_r, 0.0, 1.0);
        col *= mix(1.04, 0.84, rut);

        alpha = 1.0 - smoothstep(0.75, 1.0, dist_from_center + edge_var * 1.3);
        col *= mix(1.0, 0.76, wetness);
        rough = mix(0.94, 0.42, wetness * (0.5 + 0.5 * rut));
        spec = mix(0.05, 0.42, wetness * (0.4 + 0.6 * rut));
    } else {
        // Dirt track / footpath
        vec3 dirt_tint = clamp(base_color.rgb / vec3(0.128, 0.104, 0.072), vec3(0.55), vec3(1.55));
        col = grav_tex * dirt_tint * mix(0.86, 1.06, macro.g);
        world_n = grav_n_world;

        float center_grass = (1.0 - smoothstep(0.08, 0.30, dist_from_center)) * smoothstep(0.32, 0.72, macro.r);
        col = mix(col, vec3(0.06, 0.08, 0.03), center_grass * 0.45);
        alpha = 1.0 - smoothstep(0.68, 1.0, dist_from_center + edge_var * 1.5);

        col *= mix(1.0, 0.76, wetness);
        rough = mix(0.96, 0.50, wetness);
        spec = mix(0.04, 0.32, wetness);
    }

    vec3 perturbed = normalize(vec3(world_n.x * 0.35 * road_norm_fade, 1.0, world_n.y * 0.35 * road_norm_fade));
    NORMAL = normalize(mat3(VIEW_MATRIX) * perturbed);

    if (fog_enabled) {
        vec2 fog_uv = clamp(world_pos.xz / map_size, vec2(0.0), vec2(1.0));
        float vis = texture(fog_texture, fog_uv).r;
        float gray = dot(col, vec3(0.299, 0.587, 0.114));
        vec3 desaturated = mix(col, vec3(gray), 0.35);
        vec3 unseen_color = desaturated * 0.45;
        col = mix(unseen_color, col, vis);
    }

    ALBEDO = col;
    ALPHA = clamp(alpha, 0.0, 1.0);
    ROUGHNESS = rough;
    SPECULAR = spec;
}
