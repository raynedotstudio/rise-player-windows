// What the shaders of a preset start with, after MilkDrop's include.fx: see THIRD-PARTY.md.
// On the cards of Direct3D 9, 0 times anything was 0. Now, 0 / 0 is no number, nor is the direction
// of nothing, and all that is worked out from that is black. `dialect.rs` puts _over in.
#define MOST 3.4e38
float _over(float x) { return x == 0 ? MOST : 1 / x; }
float2 _over(float2 x) { return x == 0 ? MOST : 1 / x; }
float3 _over(float3 x) { return x == 0 ? MOST : 1 / x; }
float4 _over(float4 x) { return x == 0 ? MOST : 1 / x; }
#undef MOST
float _way(float x) { return sign(x); }
float2 _way(float2 x) { return x * rsqrt(max(dot(x, x), 1e-37)); }
float3 _way(float3 x) { return x * rsqrt(max(dot(x, x), 1e-37)); }
float4 _way(float4 x) { return x * rsqrt(max(dot(x, x), 1e-37)); }
#define normalize(x) _way(x)

// Direct3D 9 took these of numbers below 0 without their sign, and presets count on that.
// The compiler passes over a macro that has the name of what it calls, so these go by another.
float _sqrt(float x) { return sqrt(abs(x)); }
float2 _sqrt(float2 x) { return sqrt(abs(x)); }
float3 _sqrt(float3 x) { return sqrt(abs(x)); }
float4 _sqrt(float4 x) { return sqrt(abs(x)); }
float _rsqrt(float x) { return rsqrt(abs(x)); }
float2 _rsqrt(float2 x) { return rsqrt(abs(x)); }
float3 _rsqrt(float3 x) { return rsqrt(abs(x)); }
float4 _rsqrt(float4 x) { return rsqrt(abs(x)); }
float _log(float x) { return log(abs(x)); }
float2 _log(float2 x) { return log(abs(x)); }
float3 _log(float3 x) { return log(abs(x)); }
float4 _log(float4 x) { return log(abs(x)); }
float _log2(float x) { return log2(abs(x)); }
float2 _log2(float2 x) { return log2(abs(x)); }
float3 _log2(float3 x) { return log2(abs(x)); }
float4 _log2(float4 x) { return log2(abs(x)); }
float _log10(float x) { return log10(abs(x)); }
float2 _log10(float2 x) { return log10(abs(x)); }
float3 _log10(float3 x) { return log10(abs(x)); }
float4 _log10(float4 x) { return log10(abs(x)); }
#define pow(x, y) exp2(_log2(x) * (y))
#define sqrt(x) _sqrt(x)
#define rsqrt(x) _rsqrt(x)
#define log(x) _log(x)
#define log2(x) _log2(x)
#define log10(x) _log10(x)

// Nor did it have numbers with twice the precision.
#define double float
#define double2 float2
#define double3 float3
#define double4 float4

#define M_PI 3.14159265359
#define M_PI_2 6.28318530718
#define M_INV_PI_2 0.159154943091895

float4 rand_frame;
float4 rand_preset;
float4 _c0;
float4 _c1, _c2, _c3, _c4;
float4 _c5;
float4 _c6;
float4 _c7;
float4 _c8;
float4 _c9;
float4 _c10;
float4 _c11;
float4 _c12;
float4 _c13;
float4 _qa;
float4 _qb;
float4 _qc;
float4 _qd;
float4 _qe;
float4 _qf;
float4 _qg;
float4 _qh;

float4x3 rot_s1;
float4x3 rot_s2;
float4x3 rot_s3;
float4x3 rot_s4;

float4x3 rot_d1;
float4x3 rot_d2;
float4x3 rot_d3;
float4x3 rot_d4;
float4x3 rot_f1;
float4x3 rot_f2;
float4x3 rot_f3;
float4x3 rot_f4;
float4x3 rot_vf1;
float4x3 rot_vf2;
float4x3 rot_vf3;
float4x3 rot_vf4;
float4x3 rot_uf1;
float4x3 rot_uf2;
float4x3 rot_uf3;
float4x3 rot_uf4;

float4x3 rot_rand1;
float4x3 rot_rand2;
float4x3 rot_rand3;
float4x3 rot_rand4;

#define time _c2.x
#define fps _c2.y
#define frame _c2.z
#define progress _c2.w
#define bass _c3.x
#define mid _c3.y
#define treb _c3.z
#define vol _c3.w
#define bass_att _c4.x
#define mid_att _c4.y
#define treb_att _c4.z
#define vol_att _c4.w
#define q1 _qa.x
#define q2 _qa.y
#define q3 _qa.z
#define q4 _qa.w
#define q5 _qb.x
#define q6 _qb.y
#define q7 _qb.z
#define q8 _qb.w
#define q9 _qc.x
#define q10 _qc.y
#define q11 _qc.z
#define q12 _qc.w
#define q13 _qd.x
#define q14 _qd.y
#define q15 _qd.z
#define q16 _qd.w
#define q17 _qe.x
#define q18 _qe.y
#define q19 _qe.z
#define q20 _qe.w
#define q21 _qf.x
#define q22 _qf.y
#define q23 _qf.z
#define q24 _qf.w
#define q25 _qg.x
#define q26 _qg.y
#define q27 _qg.z
#define q28 _qg.w
#define q29 _qh.x
#define q30 _qh.y
#define q31 _qh.z
#define q32 _qh.w

#define aspect _c0
#define texsize _c7
#define roam_cos _c8
#define roam_sin _c9
#define slow_roam_cos _c10
#define slow_roam_sin _c11
#define mip_x _c12.x
#define mip_y _c12.y
#define mip_xy _c12.xy
#define mip_avg _c12.z
#define blur1_min _c6.z
#define blur1_max _c6.w
#define blur2_min _c13.x
#define blur2_max _c13.y
#define blur3_min _c13.z
#define blur3_max _c13.w
#define GetMain(uv) (tex2D(sampler_main,uv).xyz)
#define GetPixel(uv) (tex2D(sampler_main,uv).xyz)
#define GetBlur1(uv) (tex2D(sampler_blur1,uv).xyz*_c5.x + _c5.y)
#define GetBlur2(uv) (tex2D(sampler_blur2,uv).xyz*_c5.z + _c5.w)
#define GetBlur3(uv) (tex2D(sampler_blur3,uv).xyz*_c6.x + _c6.y)

#define lum(x) (dot(x,float3(0.32,0.49,0.29)))
#define tex2d tex2D
#define tex3d tex3D

sampler2D sampler_main;
sampler2D sampler_fc_main;
sampler2D sampler_pc_main;
sampler2D sampler_fw_main;
sampler2D sampler_pw_main;
#define sampler_FC_main sampler_fc_main
#define sampler_PC_main sampler_pc_main
#define sampler_FW_main sampler_fw_main
#define sampler_PW_main sampler_pw_main

sampler2D sampler_noise_lq;
sampler2D sampler_noise_lq_lite;
sampler2D sampler_noise_mq;
sampler2D sampler_noise_hq;
sampler3D sampler_noisevol_lq;
sampler3D sampler_noisevol_hq;
float4 texsize_noise_lq;
float4 texsize_noise_lq_lite;
float4 texsize_noise_mq;
float4 texsize_noise_hq;
float4 texsize_noisevol_lq;
float4 texsize_noisevol_hq;

sampler2D sampler_blur1;
sampler2D sampler_blur2;
sampler2D sampler_blur3;
