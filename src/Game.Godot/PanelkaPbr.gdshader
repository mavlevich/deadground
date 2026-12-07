shader_type spatial;
render_mode cull_back, diffuse_lambert;

uniform sampler2D concrete_albedo : source_color, filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2D concrete_normal : hint_normal, filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2D roof_albedo : source_color, filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2D roof_normal : hint_normal, filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2D macro_tex : filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2D fog_texture : filter_linear, repeat_disable;

uniform float wetness : hint_range(0.0, 1.0) = 0.0;
uniform vec2 map_size = vec2(5000.0, 5000.0);
uniform bool fog_enabled = false;
uniform float porch_lamp_emission : hint_range(0.0, 3.0) = 1.15;

varying vec3 local_pos;
varying vec3 local_norm;
varying vec3 world_pos;
varying vec3 world_norm;
varying vec3 v_building_tint;

void vertex() {
    local_pos = VERTEX;
    local_norm = normalize(NORMAL);
    world_pos = (MODEL_MATRIX * vec4(VERTEX, 1.0)).xyz;
    world_norm = normalize((MODEL_MATRIX * vec4(NORMAL, 0.0)).xyz);

    // Optional per-instance Soviet facade palette variation via INSTANCE_CUSTOM.rgb (zeroed slot -> neutral 1.0)
    float custom_sum = INSTANCE_CUSTOM.r + INSTANCE_CUSTOM.g + INSTANCE_CUSTOM.b;
    v_building_tint = custom_sum > 0.05 ? INSTANCE_CUSTOM.rgb : vec3(1.0);
}

void fragment() {
    vec3 n_loc = abs(normalize(local_norm));
    vec3 w_tri = pow(n_loc, vec3(6.0));
    w_tri /= max(w_tri.x + w_tri.y + w_tri.z, 1e-5);

    vec3 wnorm = normalize(world_norm);
    vec3 vc = COLOR.rgb;
    float luma = dot(vc, vec3(0.299, 0.587, 0.114));

    // Classify architectural material from baked vertex color (preserves 1 single GLB material / 1 draw call).
    // Check painted steel door/rail (green-tinted dark metal) BEFORE glass so steel doors never trigger glass glow.
    bool in_door_zone = (abs(local_pos.x + 1.8) < 1.25) && (local_pos.y < 2.22) && (local_pos.z > 5.2);
    bool is_lamp = (vc.r > 0.65) && (vc.g > 0.42) && (vc.b < 0.22) && (local_pos.y < 2.65) && (local_pos.y > 2.0);
    bool is_roof = (n_loc.y > 0.78) && (luma < 0.20) && (local_pos.y > 2.2);
    bool is_metal = (!is_lamp && !is_roof) && (vc.g >= vc.b * 0.98) && (vc.g > vc.r * 1.08) && (luma < 0.18);
    bool is_glass = (!is_metal && !is_lamp && !is_roof && !in_door_zone) && (vc.b > vc.g * 1.06) && (vc.b > vc.r * 1.22) && (luma < 0.24);
    bool is_soot = (luma < 0.055) && !is_glass && !is_metal;

    float px_size = max(length(dFdx(world_pos)), length(dFdy(world_pos)));
    float norm_fade = smoothstep(0.55, 0.10, px_size);

    vec3 col = vc;
    vec3 emission = vec3(0.0);
    float rough = 0.90;
    float spec = 0.08;
    float metal = 0.0;

    if (is_lamp) {
        // Dim Soviet entrance bulkhead lamp (blackout-era: roughly half of bulbs still faintly lit in storm/dusk)
        float bulb_hash = fract(sin(dot(floor(world_pos.xz * 0.09), vec2(37.17, 91.53))) * 14753.31);
        float weather_glow = smoothstep(0.15, 0.85, wetness);
        float bulb_on = step(0.45, bulb_hash) * mix(0.08, 0.52, weather_glow);
        col = mix(vec3(0.55, 0.48, 0.36), vec3(0.95, 0.76, 0.42), bulb_on);
        emission = vec3(0.95, 0.62, 0.24) * bulb_on * porch_lamp_emission;
        rough = 0.26;
        spec = 0.55;
    } else if (is_glass) {
        // Reflective Soviet apartment casement glass with subtle interior curtain/room variation
        vec2 pane_id = floor(vec2(local_pos.x * 0.55 + local_pos.z * 0.55, local_pos.y / 2.75));
        float room_hash = fract(sin(dot(pane_id + floor(world_pos.xz * 0.04), vec2(12.9898, 78.233))) * 43758.5453);
        vec3 room_tint = mix(vec3(0.76, 0.86, 0.95), vec3(1.14, 1.07, 0.95), smoothstep(0.55, 0.95, room_hash));
        float curtain = smoothstep(0.15, 0.85, fract(local_pos.y * 0.85 + room_hash * 3.1));
        vec3 sky_hint = mix(vec3(0.04, 0.06, 0.08), vec3(0.16, 0.22, 0.26), clamp(wnorm.y * 0.5 + 0.5, 0.0, 1.0));
        col = vc * room_tint * mix(0.84, 1.18, curtain) + sky_hint * 0.45;
        // Wartime blackout lighting: ~92% dark windows; occasional dim curtained glow in rain/overcast
        float weather_glow = smoothstep(0.18, 0.88, wetness);
        bool is_stairwell_window = (abs(local_pos.x + 1.8) < 1.15) && (local_pos.z > 5.2) && (local_pos.y > 2.4);
        if (is_stairwell_window && weather_glow > 0.001 && room_hash > 0.72) {
            float stair_dim = smoothstep(0.72, 0.96, room_hash) * (0.24 * weather_glow);
            emission = vec3(0.72, 0.46, 0.18) * stair_dim * porch_lamp_emission;
        } else if (!is_stairwell_window && room_hash > 0.91 && weather_glow > 0.001) {
            float warm_strength = smoothstep(0.91, 0.99, room_hash) * (0.22 * weather_glow) * mix(0.45, 1.0, curtain);
            emission = vec3(0.76, 0.50, 0.20) * warm_strength;
        }
        rough = mix(0.16, 0.08, wetness);
        spec = 0.78;
        metal = 0.14;
    } else if (is_roof) {
        // Weathered Soviet ruberoid bitumen roofing felt with overlapping roll seams
        vec2 roof_uv = local_pos.xz * 0.16;
        vec3 tar_alb = texture(roof_albedo, roof_uv).rgb;
        vec4 macro = texture(macro_tex, world_pos.xz * 0.028);
        col = vc * (tar_alb * 1.28) * mix(0.84, 1.14, macro.r);
        if (norm_fade > 0.01) {
            vec2 tn = texture(roof_normal, roof_uv).xy * 2.0 - 1.0;
            vec3 perturbed = normalize(wnorm + vec3(tn.x, 0.0, tn.y) * (0.48 * norm_fade));
            NORMAL = normalize(mat3(VIEW_MATRIX) * perturbed);
        }
        rough = mix(0.88, 0.24, wetness);
        spec = mix(0.08, 0.58, wetness);
    } else {
        // Fast single-axis concrete PBR mapping on axis-aligned walls/roofs (99% of intact buildings: 1 albedo + 1 normal tap),
        // falling back to full 3-tap triplanar strictly on angled rubble fragments (cuts building texture bandwidth 3x).
        const float tile = 0.24;
        vec2 uv_x = local_pos.zy * tile;
        vec2 uv_y = local_pos.xz * tile;
        vec2 uv_z = local_pos.xy * tile;

        float max_n = max(n_loc.x, max(n_loc.y, n_loc.z));
        vec3 conc_alb;
        if (max_n > 0.92) {
            vec2 dom_uv = (n_loc.x >= n_loc.y && n_loc.x >= n_loc.z) ? uv_x : (n_loc.y >= n_loc.z ? uv_y : uv_z);
            conc_alb = texture(concrete_albedo, dom_uv).rgb;
        } else {
            vec3 alb_x = texture(concrete_albedo, uv_x).rgb;
            vec3 alb_y = texture(concrete_albedo, uv_y).rgb;
            vec3 alb_z = texture(concrete_albedo, uv_z).rgb;
            conc_alb = alb_x * w_tri.x + alb_y * w_tri.y + alb_z * w_tri.z;
        }

        // Broad multi-building weathering + vertical rainwater streaks + ground plinth splash-back grime
        vec4 macro = texture(macro_tex, world_pos.xz * 0.035 + vec2(0.0, local_pos.y * 0.045));
        vec4 streak = texture(macro_tex, vec2((world_pos.x + world_pos.z) * 0.14, local_pos.y * 0.025));

        float plinth_grime = 1.0 - smoothstep(0.0, 1.35, local_pos.y);
        float floor_drip = exp(-pow(fract(local_pos.y / 2.75) / 0.14, 2.0)) * (1.0 - n_loc.y);
        float parapet_band_5f = smoothstep(12.2, 13.75, local_pos.y) * (1.0 - smoothstep(14.1, 15.6, local_pos.y));
        float parapet_band_9f = smoothstep(23.2, 24.75, local_pos.y);
        float parapet_drip = max(parapet_band_5f, parapet_band_9f) * (1.0 - n_loc.y);
        float weather = 1.0 - plinth_grime * 0.18 - (floor_drip * 0.09 + parapet_drip * 0.14) * streak.g;

        // Apply subtle per-building Soviet precast tint only on light concrete / balcony panels (not dark soot/metal)
        vec3 tint = (is_soot || is_metal) ? vec3(1.0) : v_building_tint;
        col = vc * tint * (conc_alb * 1.18) * mix(0.90, 1.10, macro.g) * weather;

        // Concrete normal perturbation on close/mid RTS zoom (single tap on axis-aligned walls, triplanar on rubble)
        if (norm_fade > 0.01 && !is_soot) {
            vec3 n_off_loc;
            if (max_n > 0.92) {
                if (n_loc.x >= n_loc.y && n_loc.x >= n_loc.z) {
                    vec2 nx = texture(concrete_normal, uv_x).xy * 2.0 - 1.0;
                    n_off_loc = vec3(0.0, nx.y, nx.x);
                } else if (n_loc.y >= n_loc.z) {
                    vec2 ny = texture(concrete_normal, uv_y).xy * 2.0 - 1.0;
                    n_off_loc = vec3(ny.x, 0.0, ny.y);
                } else {
                    vec2 nz = texture(concrete_normal, uv_z).xy * 2.0 - 1.0;
                    n_off_loc = vec3(nz.x, nz.y, 0.0);
                }
            } else {
                vec2 nx = texture(concrete_normal, uv_x).xy * 2.0 - 1.0;
                vec2 ny = texture(concrete_normal, uv_y).xy * 2.0 - 1.0;
                vec2 nz = texture(concrete_normal, uv_z).xy * 2.0 - 1.0;
                n_off_loc =
                    vec3(0.0, nx.y, nx.x) * w_tri.x +
                    vec3(ny.x, 0.0, ny.y) * w_tri.y +
                    vec3(nz.x, nz.y, 0.0) * w_tri.z;
            }
            vec3 n_off_world = (MODEL_MATRIX * vec4(n_off_loc, 0.0)).xyz;
            vec3 perturbed = normalize(wnorm + n_off_world * (0.42 * norm_fade));
            NORMAL = normalize(mat3(VIEW_MATRIX) * perturbed);
        }

        // Faint warm lamp spill strictly on the upper vestibule lintel above the door (never illuminating the steel door)
        if (local_pos.z > 5.82 && local_pos.y > 2.18 && local_pos.y < 2.46 && abs(local_pos.x + 1.8) < 0.72 && !is_metal) {
            float bulb_hash = fract(sin(dot(floor(world_pos.xz * 0.09), vec2(37.17, 91.53))) * 14753.31);
            float transom_glow = smoothstep(0.72, 0.08, abs(local_pos.x + 1.8)) * smoothstep(2.18, 2.38, local_pos.y);
            float weather_glow = smoothstep(0.18, 0.88, wetness);
            emission += vec3(0.48, 0.28, 0.10) * transom_glow * step(0.45, bulb_hash) * (0.22 * weather_glow) * porch_lamp_emission;
        }

        if (is_metal) {
            rough = mix(0.56, 0.28, wetness);
            spec = mix(0.32, 0.62, wetness);
            metal = 0.42;
        } else if (is_soot) {
            rough = 0.96;
            spec = 0.02;
        } else {
            rough = mix(0.91, 0.52, wetness);
            spec = mix(0.06, 0.34, wetness);
        }
    }

    // Rain wetness darkens concrete, brick trim, and bitumen
    if (!is_lamp && !is_glass) {
        col *= mix(1.0, 0.78, wetness);
    }

    if (fog_enabled) {
        vec2 fog_uv = clamp(world_pos.xz / map_size, vec2(0.0), vec2(1.0));
        float vis = texture(fog_texture, fog_uv).r;
        float gray = dot(col, vec3(0.299, 0.587, 0.114));
        vec3 unseen = mix(col, vec3(gray), 0.35) * 0.45;
        col = mix(unseen, col, vis);
        emission *= vis;
    }

    ALBEDO = col;
    EMISSION = emission;
    ROUGHNESS = rough;
    SPECULAR = spec;
    METALLIC = metal;
}
