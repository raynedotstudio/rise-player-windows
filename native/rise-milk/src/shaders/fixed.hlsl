// What MilkDrop 1 drew without shaders, what goes between the shaders of a preset, and the blur
// passes, after MilkDrop's blur1_ps.fx and blur2_ps.fx: see THIRD-PARTY.md.

cbuffer Given : register(b0)
{
    float4 given[8];
};

Texture2D picture : register(t0);
SamplerState look : register(s0);

struct Grid
{
    float4 colour : COLOR;
    float4 uv : TEXCOORD0;
    float2 rad_ang : TEXCOORD1;
    float4 at : SV_Position;
};

// Direct3D 9 had the middle of a pixel in its corner. MilkDrop moves only what is read by half a
// pixel for that, and not what is drawn, which shows where a preset reads the edge of a picture.
// given: half a pixel of the canvas, to draw and to read.
Grid warp_vertex(float4 at : POINT, float2 source : SOURCE)
{
    Grid grid;
    grid.colour = 1;
    grid.uv = float4(source, at.x * 0.5 + 0.5, 0.5 - at.y * 0.5) + given[0].zwzw;
    grid.rad_ang = at.zw;
    grid.at = float4(at.xy + given[0].xy, 0, 1);
    return grid;
}

// given: the colours of the four corners.
Grid composite_vertex(float4 at : POINT)
{
    float2 part = at.xy * 0.5 + 0.5;
    float4 top = lerp(given[1], given[0], part.x);
    float4 bottom = lerp(given[3], given[2], part.x);
    Grid grid;
    grid.colour = float4(lerp(bottom, top, part.y).rgb, 1);
    grid.uv = float4(part.x, 1 - part.y, part.x, 1 - part.y);
    grid.rad_ang = at.zw;
    grid.at = float4(at.xy, 0, 1);
    return grid;
}

// given: how much of the last picture is left.
float4 plain_warp(Grid grid) : SV_Target
{
    return float4(picture.Sample(look, grid.uv.xy).rgb * given[0].rgb, 1);
}

// given: 0 the brightness and opacity of the echo, 1 its size and mirroring, 2 the filters.
float4 plain_composite(Grid grid) : SV_Target
{
    float3 light = picture.Sample(look, grid.uv.xy).rgb * given[0].x;
    if (given[0].y > 0)
        light += picture.Sample(look, (grid.uv.xy - 0.5) * given[1].xy + 0.5).rgb * given[0].y;
    light = saturate(light * grid.colour.rgb);
    if (given[2].x > 0)
        light = 1 - (1 - light) * (1 - light);
    if (given[2].y > 0)
        light *= light;
    if (given[2].z > 0)
        light = 2 * light * (1 - light);
    if (given[2].w > 0)
        light = 1 - light;
    return float4(light, 1);
}

struct Mark
{
    float4 colour : COLOR;
    float2 uv : TEXCOORD0;
    float4 at : SV_Position;
};

// given: as for warp_vertex.
Mark mark_vertex(float2 at : POINT, float2 uv : TEXCOORD, float4 colour : COLOR)
{
    Mark mark;
    mark.colour = colour;
    mark.uv = uv;
    mark.at = float4(at + given[0].xy, 0, 1);
    return mark;
}

float4 mark_colour(Mark mark) : SV_Target
{
    return mark.colour;
}

float4 mark_picture(Mark mark) : SV_Target
{
    return float4(picture.Sample(look, mark.uv).rgb * mark.colour.rgb, mark.colour.a);
}

// One triangle that covers everything.
Mark full_vertex(uint n : SV_VertexID)
{
    Mark mark;
    mark.colour = 1;
    mark.uv = float2(n == 1 ? 2 : 0, n == 2 ? 2 : 0);
    mark.at = float4(mark.uv.x * 2 - 1, 1 - mark.uv.y * 2, 0, 1);
    return mark;
}

float3 two(float2 uv, float2 apart)
{
    return picture.Sample(look, uv + apart).rgb + picture.Sample(look, uv - apart).rgb;
}

// given: 0 the way to the middle of the pixels read, 1 weights, 2 distances, 3 scale and bias.
float4 blur_across(Mark mark) : SV_Target
{
    float2 uv = mark.uv + given[0].xy;
    float3 blur = two(uv, float2(given[2].x, 0)) * given[1].x
        + two(uv, float2(given[2].y, 0)) * given[1].y
        + two(uv, float2(given[2].z, 0)) * given[1].z
        + two(uv, float2(given[2].w, 0)) * given[1].w;
    return float4(blur * given[3].x + given[3].y, 1);
}

// given: 0 as above, 1 weights, 2 distances, 3 how much darker the edges are.
float4 blur_down(Mark mark) : SV_Target
{
    float2 uv = mark.uv + given[0].xy;
    float3 blur = two(uv, float2(0, given[2].x)) * given[1].x
        + two(uv, float2(0, given[2].y)) * given[1].y;
    // Where the corner of the pixel is, as Direct3D 9 has it.
    float2 edge = mark.uv + given[0].zw;
    float near = sqrt(max(0, min(min(edge.x, edge.y), 1 - max(edge.x, edge.y))));
    return float4(blur * (given[3].x + given[3].y * saturate(near * given[3].z)), 1);
}
