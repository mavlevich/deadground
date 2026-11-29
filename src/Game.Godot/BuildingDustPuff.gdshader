shader_type spatial;
render_mode blend_mix, depth_draw_never, cull_disabled, unshaded;

uniform sampler2D noise_tex : filter_linear_mipmap, repeat_enable;
uniform vec4 puff_color : source_color = vec4(0.70, 0.68, 0.63, 0.72);
uniform float puff_seed = 0.0;
uniform float puff_age = 0.0;
uniform float puff_is_flash = 0.0;

varying vec2 v_uv;

void vertex() {
    v_uv = UV;
    // Camera-facing billboard with deterministic per-puff gentle rotation so billows never look like identical quads
    float angle = puff_seed * 6.2831853 + puff_age * mix(0.28, -0.28, step(0.5, fract(puff_seed * 13.7)));
    float cs = cos(angle);
    float sn = sin(angle);
    vec3 scale_vec = vec3(
        length(MODEL_MATRIX[0].xyz),
        length(MODEL_MATRIX[1].xyz),
        length(MODEL_MATRIX[2].xyz)
    );
    vec3 cam_right = vec3(INV_VIEW_MATRIX[0].xyz);
    vec3 cam_up = vec3(INV_VIEW_MATRIX[1].xyz);
    vec3 rot_right = cam_right * cs + cam_up * sn;
    vec3 rot_up = -cam_right * sn + cam_up * cs;
    vec3 world_center = MODEL_MATRIX[3].xyz;
    vec3 world_v = world_center
        + rot_right * (VERTEX.x * scale_vec.x)
        + rot_up * (VERTEX.y * scale_vec.y);
    POSITION = PROJECTION_MATRIX * VIEW_MATRIX * vec4(world_v, 1.0);
}

void fragment() {
    vec2 p = v_uv * 2.0 - 1.0;
    float r = length(p);
    if (r >= 1.0) {
        discard;
    }

    // Multi-octave billowy turbulence using macro_noise.png
    vec2 drift = vec2(puff_seed * 1.73, puff_seed * 2.41 - puff_age * 0.14);
    float n1 = texture(noise_tex, v_uv * 1.35 + drift).r;
    float n2 = texture(noise_tex, v_uv * 2.85 - drift * 1.3).g;
    float n3 = texture(noise_tex, v_uv * 5.2 + vec2(drift.y, -drift.x)).b;
    float fbm = n1 * 0.55 + n2 * 0.30 + n3 * 0.15;

    // Soft ragged cloud edge (zero hard circular bubble rim)
    float radial = smoothstep(1.0, 0.12, r + (fbm - 0.5) * 0.48);
    float density = radial * smoothstep(0.18, 0.78, fbm + (1.0 - r) * 0.42);

    // Subtle sunlit top-to-bottom billowing volume shading (or bright core for blast flash)
    float top_lit = clamp(0.55 - p.y * 0.38 + (n2 - 0.5) * 0.25, 0.22, 1.12);
    vec3 col = mix(puff_color.rgb * top_lit, puff_color.rgb * (1.25 + (1.0 - r) * 0.65), puff_is_flash);

    ALBEDO = col;
    ALPHA = clamp(density * puff_color.a, 0.0, 0.92);
}
