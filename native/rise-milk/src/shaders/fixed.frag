// The pixel shaders of fixed.hlsl, which says what they are given.

uniform vec4 given[8];
uniform sampler2D picture;
in vec4 colour;
#ifdef GRID
in vec4 uv;
in vec2 rad_ang;
#else
in vec2 uv;
#endif
out vec4 shown;

vec3 two(vec2 at, vec2 apart)
{
    return texture(picture, at + apart).rgb + texture(picture, at - apart).rgb;
}

void main()
{
#ifdef PLAIN_WARP
    shown = vec4(texture(picture, uv.xy).rgb * given[0].rgb, 1.0);
#endif
#ifdef PLAIN_COMPOSITE
    vec3 light = texture(picture, uv.xy).rgb * given[0].x;
    if (given[0].y > 0.0)
        light += texture(picture, (uv.xy - 0.5) * given[1].xy + 0.5).rgb * given[0].y;
    light = clamp(light * colour.rgb, 0.0, 1.0);
    if (given[2].x > 0.0)
        light = 1.0 - (1.0 - light) * (1.0 - light);
    if (given[2].y > 0.0)
        light *= light;
    if (given[2].z > 0.0)
        light = 2.0 * light * (1.0 - light);
    if (given[2].w > 0.0)
        light = 1.0 - light;
    shown = vec4(light, 1.0);
#endif
#ifdef MARK_COLOUR
    shown = colour;
#endif
#ifdef MARK_PICTURE
    shown = vec4(texture(picture, uv).rgb * colour.rgb, colour.a);
#endif
#ifdef BLUR_ACROSS
    vec2 at = uv + given[0].xy;
    vec3 blur = two(at, vec2(given[2].x, 0.0)) * given[1].x
        + two(at, vec2(given[2].y, 0.0)) * given[1].y
        + two(at, vec2(given[2].z, 0.0)) * given[1].z
        + two(at, vec2(given[2].w, 0.0)) * given[1].w;
    shown = vec4(blur * given[3].x + given[3].y, 1.0);
#endif
#ifdef BLUR_DOWN
    vec2 at = uv + given[0].xy;
    vec3 blur = two(at, vec2(0.0, given[2].x)) * given[1].x
        + two(at, vec2(0.0, given[2].y)) * given[1].y;
    vec2 edge = uv + given[0].zw;
    float near = sqrt(max(0.0, min(min(edge.x, edge.y), 1.0 - max(edge.x, edge.y))));
    shown = vec4(blur * (given[3].x + given[3].y * clamp(near * given[3].z, 0.0, 1.0)), 1.0);
#endif
}
