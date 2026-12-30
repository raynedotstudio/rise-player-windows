Texture2D scene : register(t0);
Texture2D blurred : register(t1);
SamplerState between : register(s0);

cbuffer Page : register(b0) {
    // How much of the scene the page has room for.
    float2 part;
    // The size of the page, in its own pixels.
    float2 dips;
    // How far a pixel of the small picture is.
    float2 along;
    // How many of the page's pixels are in one that is drawn.
    float pixel;
    float count;
    // Left, top, width and height.
    float4 places[4];
    // How round the corners are, and how much of the blur is there.
    float4 shapes[4];
};

struct Corner {
    float4 at : SV_Position;
    float2 on_page : TEXCOORD0;
};

Corner corner(uint n : SV_VertexID) {
    Corner made;
    // Clockwise, since what turns the other way is seen from behind and left out.
    made.at = float4(n == 2 ? 3 : -1, n == 1 ? 3 : -1, 0, 1);
    made.on_page = float2(n == 2 ? 2 : 0, n == 1 ? -1 : 1);
    return made;
}

float4 seen(float2 on_page) {
    return scene.SampleLevel(between, 0.5 + (on_page - 0.5) * part, 0);
}

float4 shrink(Corner here) : SV_Target {
    float4 sum = 0;
    [unroll] for (int x = 0; x < 4; x++)
        [unroll] for (int y = 0; y < 4; y++)
            sum += seen(here.on_page + (float2(x, y) - 1.5) / 4 * along);
    return sum / 16;
}

float4 soften(Corner here) : SV_Target {
    float4 sum = 0;
    float all = 0;
    [unroll] for (int n = -10; n <= 10; n++) {
        float share = exp(-n * n / (2 * 3.75 * 3.75));
        sum += scene.SampleLevel(between, here.on_page + along * n, 0) * share;
        all += share;
    }
    return sum / all;
}

float4 whole(Corner here) : SV_Target {
    float4 colour = seen(here.on_page);
    float4 soft = blurred.SampleLevel(between, here.on_page, 0);
    float2 at = here.on_page * dips;
    [unroll] for (int n = 0; n < 4; n++) {
        float2 reach = places[n].zw / 2;
        float radius = min(shapes[n].x, min(reach.x, reach.y));
        float2 past = abs(at - places[n].xy - reach) - reach + radius;
        float away = length(max(past, 0)) + min(max(past.x, past.y), 0) - radius;
        float cover = n < count ? saturate(0.5 - away / pixel) * shapes[n].y : 0;
        colour = lerp(colour, soft, cover);
    }
    return colour;
}
