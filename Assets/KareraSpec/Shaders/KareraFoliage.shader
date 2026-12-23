Shader "Karera/Foliage"
{
    // Alpha-cutout double-sided foliage (oak leaf cards). Similar to
    // Karera/Lite but with clip(alpha - _Cutoff), a wrap/up-biased sun term
    // and fixed upward sky ambient so leaf cards stay bright green on both
    // sides and never turn into dark blue silhouettes. No shadow caster pass
    // (foliage cards cast no shadows, saving the Intel UHD shadow pass) and
    // the forward pass samples no shadow map at all: the old shadowCoord
    // interpolation was never used in the shade, so it is gone along with its
    // multi_compile variants. Sky ambient is evaluated per-vertex.
    Properties
    {
        _Color ("Color", Color) = (1,1,1,1)
        _MainTex ("Map", 2D) = "white" {}
        _Cutoff ("Alpha Cutoff", Range(0,1)) = 0.35
        _Cull ("Cull", Float) = 0
        _FillLight ("Fill Light", Float) = 0.22
        // Grass cards only (default 0 = off): dithered fade from 58 % to 100 %
        // of this distance, with tips lowering partway. Leaves/trees keep 0.
        _GrassFarDist ("Grass Far Dist", Float) = 0
    }
    SubShader
    {
        Tags { "RenderType"="TransparentCutout" "Queue"="AlphaTest" "RenderPipeline"="UniversalPipeline" }
        Cull [_Cull]
        Pass
        {
            Name "ForwardLit"
            Tags { "LightMode"="UniversalForward" }
            HLSLPROGRAM
            #pragma target 2.0
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_fog
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DistanceFog.hlsl"

            CBUFFER_START(UnityPerMaterial)
                float4 _Color;
                float4 _MainTex_ST;
                float _Cutoff;
                float _FillLight;
                float _GrassFarDist;
            CBUFFER_END

            TEXTURE2D(_MainTex);
            SAMPLER(sampler_MainTex);

            struct Attributes
            {
                float4 positionOS : POSITION;
                float2 uv : TEXCOORD0;
                float3 normalOS : NORMAL;
                float4 color : COLOR;
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float2 uv : TEXCOORD0;
                float3 normalWS : TEXCOORD1;
                float3 ambient : TEXCOORD2;
                float4 color : COLOR;
                float3 worldPos : TEXCOORD3;
                float farFade : TEXCOORD4;
            };

            Varyings vert(Attributes v)
            {
                Varyings o = (Varyings)0;
                VertexPositionInputs positionInputs = GetVertexPositionInputs(v.positionOS.xyz);
                VertexNormalInputs normalInputs = GetVertexNormalInputs(v.normalOS);
                float farFade = 0.0;
                if (_GrassFarDist > 0.001f)
                {
                    float3 wpos = positionInputs.positionWS;
                    float cd = distance(wpos, GetCameraPositionWS());
                    farFade = saturate((cd - _GrassFarDist * 0.70) / max(_GrassFarDist * 0.30, 1.0));
                    // v.color.a = blade-height weight (baked at build): tips bend down.
                    wpos.y -= farFade * farFade * v.color.a * 0.42;
                    positionInputs.positionWS = wpos;
                    positionInputs.positionCS = TransformWorldToHClip(wpos);
                }
                o.positionCS = positionInputs.positionCS;
                o.normalWS = normalInputs.normalWS;
                o.uv = TRANSFORM_TEX(v.uv, _MainTex);
                o.color = v.color;
                o.ambient = SampleSH(float3(0.0, 1.0, 0.0));
                o.worldPos = positionInputs.positionWS;
                o.farFade = farFade;
                return o;
            }

            half4 frag(Varyings i) : SV_Target
            {
                // Dithered far fade before the texture fetch.
                if (_GrassFarDist > 0.001f)
                {
                    float ign = frac(52.9829189 * frac(dot(i.positionCS.xy, float2(0.06711056, 0.00583715))));
                    if (i.farFade > ign) discard;
                }
                half4 tex = SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, i.uv);
                // Grass cards: sharpen the cutout around the cutoff so mip
                // averaging does not turn distant blades into soft grey-green
                // haze (alpha extremes are restored after the mip blend).
                half alpha = tex.a;
                if (_GrassFarDist > 0.001f)
                    alpha = saturate((alpha - _Cutoff) * 1.7 + _Cutoff);
                clip(alpha - _Cutoff);
                float3 N = normalize(i.normalWS);
                Light mainLight = GetMainLight();
                float ndl = abs(dot(N, mainLight.direction));
                float up = saturate(dot(float3(0.0, 1.0, 0.0), mainLight.direction));
                float sun = 0.50 * ndl + 0.50 * up;
                // Foliage cards stay bright on both sides and in canopy
                // shade: no shadow attenuation (cards cast none anyway) and a
                // generous sky/fill term so oaks read as green, not dark.
                // Scenic Vista pass: the old x(1.18,1.30,1.12) lift pushed the
                // yellow-green kit albedo into neon lime; a gentler, greener
                // lift keeps leaves lush against the deeper terrain greens.
                float3 shade = i.ambient + _FillLight * float3(0.95, 1.0, 0.92)
                             + mainLight.color * (0.35 + 0.65 * sun);
                float3 col = tex.rgb * float3(1.08, 1.23, 1.04) * i.color.rgb * _Color.rgb * shade;
                // Grass only: world-space macro colour drift (tile / meadow
                // mottling) replaces the flat uniform green on far hills.
                if (_GrassFarDist > 0.001f)
                {
                    float g1 = 0.5 + 0.5 * sin(i.worldPos.x * 0.031 + sin(i.worldPos.z * 0.027) * 2.1);
                    float g2 = 0.5 + 0.5 * sin(i.worldPos.z * 0.071 - i.worldPos.x * 0.053 + 1.7);
                    float3 macro = lerp(float3(0.84, 0.92, 0.78), float3(1.10, 1.06, 0.86), g1);
                    col *= macro * lerp(0.92, 1.08, g2);
                }
                col = BlendDistanceFog(col, i.positionCS);
                return half4(col, 1.0);
            }
            ENDHLSL
        }
    }
}
