shader_type spatial;
render_mode cull_disabled, diffuse_lambert;

uniform sampler2D foliage_albedo : source_color, filter_linear_mipmap, repeat_disable;
uniform sampler2D macro_tex : filter_linear_mipmap, repeat_enable;
uniform sampler2D fog_texture : filter_linear, repeat_disable;

uniform vec4 foliage_tint : source_color = vec4(0.18, 0.30, 0.16, 1.0);
uniform vec4 foliage_alt_tint : source_color = vec4(0.28, 0.36, 0.18, 1.0);
uniform vec4 foliage_autumn_tint : source_color = vec4(0.46, 0.38, 0.19, 1.0);
uniform vec4 bark_tint : source_color = vec4(0.28, 0.22, 0.17, 1.0);
uniform float birch_bark_mix : hint_range(0.0, 1.0) = 0.0;
uniform float wetness : hint_range(0.0, 1.0) = 0.0;
uniform float wind_strength : hint_range(0.0, 0.4) = 0.09;
uniform vec2 map_size = vec2(5000.0, 5000.0);
uniform bool fog_enabled = false;

varying vec3 world_pos;
varying vec3 local_pos;
varying float v_is_foliage;
varying float v_hue_var;
varying float v_char;
varying float v_burn;
varying float v_foliage_health;
varying float v_cluster_vis;
varying float v_snap_tip;

void vertex() {
    // INSTANCE_CUSTOM: r=hue_var (negative encodes snapped matchstick trunk), g=char_amount, b=burn_glow, a=foliage_health
    float raw_r = INSTANCE_CUSTOM.r;
    bool is_snapped = raw_r < -0.0001;
    float hue_var = abs(raw_r);
    float char_amt = clamp(INSTANCE_CUSTOM.g, 0.0, 1.0);
    float burn_glow = clamp(INSTANCE_CUSTOM.b, 0.0, 1.0);
    float foliage_hp = clamp(INSTANCE_CUSTOM.a, 0.0, 1.0);

    // Untouched MultiMesh slot defaults to (0,0,0,0); treat zeroed slot as intact living tree
    bool initialized = (hue_var > 0.0001 || char_amt > 0.0001 || burn_glow > 0.0001 || foliage_hp > 0.0001);
    if (!initialized) {
        hue_var = 0.5;
        foliage_hp = 1.0;
    }

    v_is_foliage = COLOR.a;
    v_hue_var = hue_var;
    v_char = char_amt;
    v_burn = burn_glow;
    v_foliage_health = foliage_hp;
    v_cluster_vis = 1.0;
    v_snap_tip = 0.0;

    vec3 pos = VERTEX;

    // Mid-height artillery snap: shears upper trunk & crown into a jagged standing charred matchstick
    if (is_snapped) {
        float snap_h = mix(3.2, 5.6, fract(hue_var * 7.13));
        if (pos.y > snap_h) {
            float jagged = sin(atan(pos.z, pos.x) * 3.0 + hue_var * 17.0) * 0.35;
            pos.y = snap_h + max(0.0, jagged);
            pos.xz *= 0.24;
            v_snap_tip = 1.0;
            if (COLOR.a > 0.5) {
                v_cluster_vis = 0.0;
            }
        }
    }

    // Progressive combat defoliation: staggered bough/cluster loss and gentle living wind sway
    if (COLOR.a > 0.5) {
        float cluster_seed = fract(UV2.x * 3.73 + hue_var * 1.91);
        float cluster_min = cluster_seed * 0.56;
        float cluster_scale = smoothstep(cluster_min, cluster_min + 0.36, foliage_hp);
        v_cluster_vis *= cluster_scale;

        pos.xz *= mix(0.18, 1.0, cluster_scale);
        pos.y = mix(pos.y * 0.90, pos.y, cluster_scale);

        // Subtle wind flutter in living canopy (damps out on scorched/stripped trees)
        vec3 inst_origin = (MODEL_MATRIX * vec4(0.0, 0.0, 0.0, 1.0)).xyz;
        float phase = TIME * 1.65 + inst_origin.x * 0.08 + inst_origin.z * 0.06 + UV2.x * 4.5;
        float sway_amp = wind_strength * clamp(pos.y / 8.0, 0.0, 1.25) * cluster_scale * (1.0 - char_amt * 0.80);
        pos.x += sin(phase) * sway_amp;
        pos.z += cos(phase * 0.81) * sway_amp * 0.72;
        pos.y += sin(phase * 1.35) * sway_amp * 0.25;
    }

    local_pos = pos;
    world_pos = (MODEL_MATRIX * vec4(pos, 1.0)).xyz;
    VERTEX = pos;
}

void fragment() {
    float cam_dist = length(CAMERA_POSITION_WORLD - world_pos);
    vec4 grain = texture(macro_tex, world_pos.xz * 0.14 + vec2(local_pos.y * 0.12, v_hue_var));
    // Skip high-frequency noise fetch on distant unburned trees to save bandwidth across wide horizon forests
    vec4 fine = (cam_dist < 280.0 || v_burn > 0.01)
        ? texture(macro_tex, world_pos.xz * 0.44 + vec2(v_hue_var * 0.7, local_pos.y * 0.35))
        : grain;

    vec3 col;
    vec3 backlight_col = vec3(0.0);

    if (v_is_foliage > 0.5) {
        vec4 leaf_tex = texture(foliage_albedo, UV);

        // Preserve silhouette fullness across far mipmaps so distant forests stay rich at 500 m
        float mip_boost = mix(1.0, 1.55, smoothstep(85.0, 440.0, cam_dist));
        float erosion_thresh = mix(0.38, 0.76, (1.0 - v_foliage_health) * 0.65);

        ALPHA = leaf_tex.a * mip_boost * v_cluster_vis;
        ALPHA_SCISSOR_THRESHOLD = erosion_thresh;

        // Multi-species palette: deep spruce/birch green -> olive -> subtle dry/autumn European gold
        vec3 base_tint = mix(foliage_tint.rgb, foliage_alt_tint.rgb, smoothstep(0.05, 0.72, v_hue_var));
        float autumn_w = smoothstep(0.76, 0.96, v_hue_var);
        base_tint = mix(base_tint, foliage_autumn_tint.rgb, autumn_w * 0.65);

        // Normalize bright painted leaf albedo around 1.0 so biome tint stays crisp without crushing shadows
        vec3 leaf_detail = leaf_tex.rgb * 1.48;
        float dapple = mix(0.90, 1.12, grain.g * 0.55 + fine.a * 0.45);
        col = base_tint * leaf_detail * COLOR.rgb * dapple;

        // Combat scorching: living green -> singed rust-brown -> dark ash-soot
        vec3 singed = vec3(0.14, 0.095, 0.052) * mix(0.80, 1.18, grain.r);
        vec3 ash_black = vec3(0.028, 0.026, 0.025);
        vec3 charred_foliage = mix(singed, ash_black, smoothstep(0.32, 0.92, v_char));
        col = mix(col, charred_foliage, smoothstep(0.06, 0.84, v_char));

        // Gentle sky-scattered foliage translucency lifts deep shadows cleanly without glowing top tips
        backlight_col = col * mix(0.42, 0.05, v_char);
    } else {
        // Furrowed oak/spruce bark or silver-white European birch bark on selected deciduous trees
        float bark_grain = mix(0.80, 1.18, fine.a * 0.60 + grain.r * 0.40);
        vec3 base_bark = bark_tint.rgb * bark_grain;

        if (birch_bark_mix > 0.01 && v_hue_var > (1.0 - birch_bark_mix)) {
            float root_dark = smoothstep(0.45, 1.45, local_pos.y);
            float lenticel = smoothstep(0.68, 0.84, sin(local_pos.y * 14.0 + fine.r * 8.0) * 0.5 + 0.5);
            vec3 birch_white = mix(vec3(0.68, 0.66, 0.61), vec3(0.14, 0.13, 0.12), lenticel * 0.72);
            base_bark = mix(base_bark * 0.75, birch_white, root_dark);
        }

        col = base_bark * COLOR.rgb;

        // Grim charred timber and soot-black trunk after shelling or fire
        vec3 charred_bark = vec3(0.022, 0.020, 0.019) * mix(0.75, 1.35, fine.g);
        col = mix(col, charred_bark, smoothstep(0.06, 0.85, v_char));
    }

    // Rain wetness darkening
    col *= mix(1.0, 0.82, wetness);

    // Active smoldering ember veins and glowing snapped-trunk tips (HDR emission)
    vec3 emission = vec3(0.0);
    if (v_burn > 0.01) {
        float flicker = 0.72 + 0.28 * sin(TIME * 10.5 + world_pos.x * 1.7 + local_pos.y * 2.3);
        float height_mask = 1.0 - smoothstep(1.2, 8.5, local_pos.y);
        float ember_noise = smoothstep(0.38, 0.76, fine.b * 0.62 + grain.a * 0.38);
        float tip_boost = v_snap_tip * 0.85;
        float ember = max(ember_noise * mix(0.45, 1.0, height_mask), tip_boost) * v_burn * flicker;
        vec3 hot_col = mix(vec3(1.25, 0.24, 0.02), vec3(2.35, 0.86, 0.16), clamp(ember_noise + tip_boost * 0.5, 0.0, 1.0));
        emission = hot_col * ember * 1.65;
    }

    if (fog_enabled) {
        vec2 fog_uv = clamp(world_pos.xz / map_size, vec2(0.0), vec2(1.0));
        float vis = texture(fog_texture, fog_uv).r;
        float gray = dot(col, vec3(0.299, 0.587, 0.114));
        vec3 unseen = mix(col, vec3(gray), 0.35) * 0.45;
        col = mix(unseen, col, vis);
        emission *= vis;
        backlight_col *= vis;
    }

    ALBEDO = col;
    BACKLIGHT = backlight_col;
    EMISSION = emission;
    ROUGHNESS = mix(0.92, 0.72, wetness);
    SPECULAR = mix(0.04, 0.16, wetness);
}
