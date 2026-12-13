Shader "Karera/SkyClouds"
{
    // Procedural sky (inspired by Clouds.blend world): palette gradient +
    // sun glow + drifting fbm billow clouds. Colours driven per-track.
    // (Ported to URP HLSL in Phase 1; same name/properties as before.)
    Properties
    {
        _Zenith ("Zenith", Color) = (0.25, 0.5, 0.8, 1)
        _Horizon ("Horizon", Color) = (0.75, 0.85, 0.9, 1)
        _SunDir ("Sun Direction", Vector) = (0.4, 0.6, 0.3, 0)
        _SunColor ("Sun Color", Color) = (1, 0.92, 0.78, 1)
        _CloudColor ("Cloud Color", Color) = (1, 1, 1, 1)
        _Coverage ("Cloud Coverage", Range(0, 1)) = 0.60
        _CloudScale ("Cloud Scale", Float) = 0.95
        _HazeColor ("Haze Color", Color) = (0.78, 0.84, 0.86, 1)
        _HazeStrength ("Haze Strength", Range(0, 1)) = 0.35
    }
    SubShader
    {
        Tags { "Queue"="Background" "RenderType"="Background" "PreviewType"="Skybox" "RenderPipeline"="UniversalPipeline" }
        Cull Off ZWrite Off
        Pass
        {
            Name "ForwardSky"
            Tags { "LightMode"="UniversalForward" }
            HLSLPROGRAM
            #pragma target 2.0
            #pragma vertex vert
            #pragma fragment frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            float4 _Zenith;
            float4 _Horizon;
            float4 _SunDir;
            float4 _SunColor;
            float4 _CloudColor;
            float _Coverage;
            float _CloudScale;
            float4 _HazeColor;
            float _HazeStrength;

            struct Attributes { float4 positionOS : POSITION; };
            struct Varyings { float4 positionCS : SV_POSITION; float3 dir : TEXCOORD0; };

            Varyings vert(Attributes v)
            {
                Varyings o;
                o.positionCS = TransformObjectToHClip(v.positionOS.xyz);
                o.positionCS.z = o.positionCS.w; // far-plane depth (standard skybox vertex fix)
                o.dir = v.positionOS.xyz;
                return o;
            }

            float hash21(float2 p)
            {
                p = frac(p * float2(123.34, 456.21));
                p += dot(p, p + 45.32);
                return frac(p.x * p.y);
            }

            float vnoise(float2 p)
            {
                float2 i = floor(p), f = frac(p);
                float2 u = f * f * (3.0 - 2.0 * f);
                float a = hash21(i);
                float b = hash21(i + float2(1, 0));
                float c = hash21(i + float2(0, 1));
                float d = hash21(i + float2(1, 1));
                return lerp(lerp(a, b, u.x), lerp(c, d, u.x), u.y);
            }

            float fbm(float2 p)
            {
                float v = 0.0, amp = 0.55;
                float2 rot = float2(0.8, 0.6);
                for (int i = 0; i < 5; i++)
                {
                    v += amp * vnoise(p);
                    p = float2(p.x * rot.x - p.y * rot.y, p.x * rot.y + p.y * rot.x) * 2.03;
                    amp *= 0.55;
                }
                return v;
            }

            float4 frag(Varyings i) : SV_Target
            {
                float3 dir = normalize(i.dir);
                float3 sd = normalize(_SunDir.xyz);
                float h = saturate(dir.y * 1.35);
                float3 col = lerp(_Horizon.rgb, _Zenith.rgb, pow(h, 0.62));
                float sdAmt = max(dot(dir, sd), 0.0);
                col += _SunColor.rgb * (pow(sdAmt, 220.0) * 1.35 + pow(sdAmt, 7.0) * 0.16);
                if (dir.y > -0.01)
                {
                    // Planar cloud-plane projection; the +0.38 offset stops the
                    // extreme stretching/noisy band at the horizon (standard
                    // technique), and the height mask now reaches full alpha by
                    // ~6 deg elevation so clouds fill the visible chase-cam sky
                    // instead of only appearing near the zenith.
                    float2 uv = dir.xz / (dir.y + 0.38) * _CloudScale + float2(_Time.y * 0.004, _Time.y * 0.0016);
                    float n = fbm(uv);
                    // Density remap: fbm values cluster around ~0.55, so boost
                    // before thresholding or coverage reads far lower than set.
                    float cover = smoothstep(1.0 - _Coverage, 1.12 - _Coverage, n * 1.12);
                    float horizonFade = smoothstep(0.0, 0.10, dir.y);
                    float3 cloudCol = _CloudColor.rgb * (0.82 + 0.30 * n + 0.30 * pow(sdAmt, 3.0));
                    col = lerp(col, cloudCol, cover * horizonFade * 0.96);
                }
                // Phase 4 haze band: extra fog-coloured veil hugging the
                // horizon (per-palette strength) so ridges and far ground
                // melt into the sky instead of ending at a hard line.
                float hazeBand = exp(-max(dir.y, 0.0) * 9.0);
                col = lerp(col, _HazeColor.rgb, hazeBand * _HazeStrength * 0.85);
                col = lerp(_Horizon.rgb * 0.94, col, smoothstep(-0.08, 0.015, dir.y));
                return float4(col, 1.0);
            }
            ENDHLSL
        }
    }
}
