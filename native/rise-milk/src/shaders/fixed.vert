// The vertex shaders of fixed.hlsl. The first row of a picture is the top one, as in Direct3D, so
// all of them are drawn upside down for OpenGL.

uniform vec4 corners[4];

#ifdef WARP
layout(location = 0) in vec4 at;
layout(location = 1) in vec2 source;
out vec4 colour;
out vec4 uv;
out vec2 rad_ang;

void main()
{
    colour = vec4(1.0);
    uv = vec4(source, at.x * 0.5 + 0.5, 0.5 - at.y * 0.5) + corners[0].zwzw;
    rad_ang = at.zw;
    gl_Position = vec4(at.xy + corners[0].xy, 0.0, 1.0);
    gl_Position.y = -gl_Position.y;
}
#endif

#ifdef COMPOSITE
layout(location = 0) in vec4 at;
out vec4 colour;
out vec4 uv;
out vec2 rad_ang;

void main()
{
    vec2 part = at.xy * 0.5 + 0.5;
    vec4 top = mix(corners[1], corners[0], part.x);
    vec4 bottom = mix(corners[3], corners[2], part.x);
    colour = vec4(mix(bottom, top, part.y).rgb, 1.0);
    uv = vec4(part.x, 1.0 - part.y, part.x, 1.0 - part.y);
    rad_ang = at.zw;
    gl_Position = vec4(at.x, -at.y, 0.0, 1.0);
}
#endif

#ifdef MARK
layout(location = 0) in vec2 at;
layout(location = 1) in vec2 texture_at;
layout(location = 2) in vec4 own_colour;
out vec4 colour;
out vec2 uv;

void main()
{
    colour = own_colour;
    uv = texture_at;
    gl_Position = vec4(at + corners[0].xy, 0.0, 1.0);
    gl_Position.y = -gl_Position.y;
    gl_PointSize = 1.0;
}
#endif

#ifdef FULL
out vec4 colour;
out vec2 uv;

void main()
{
    colour = vec4(1.0);
    uv = vec2(gl_VertexID == 1 ? 2.0 : 0.0, gl_VertexID == 2 ? 2.0 : 0.0);
    gl_Position = vec4(uv * 2.0 - 1.0, 0.0, 1.0);
}
#endif
