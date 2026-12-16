Shader "Karera/Foliage"
{
    // Alpha-cutout double-sided foliage (oak leaf cards). Similar to
    // Karera/Lite but with clip(alpha - _Cutoff), a wrap/up-biased sun term
    // and fixed upward sky ambient so leaf cards stay bright green on both
    // sides and never turn into dark blue silhouettes. No shadow caster pass
    // (foliage cards cast no shadows, saving the Intel UHD shadow pass).
    Properties
    {
        _Color ("Color", Color) = (1,1,1,1)
        _MainTex ("Map", 2D) = "white" {}
        _Cutoff ("Alpha Cutoff", Range(0,1)) = 0.35
        _Cull ("Cull", Float) = 0
        _FillLight ("Fill Light", Float) = 0.22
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
            #pragma multi_compile_instancing
            #pragma multi_compile_fog
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #pragma multi_compile _ SHADOWS_SOFT
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DistanceFog.hlsl"

            CBUFFER_START(UnityPerMaterial)
                float4 _Color;
                float4 _MainTex_ST;
                float _Cutoff;
                float _FillLight;
            CBUFFER_END

            TEXTURE2D(_MainTex);
            SAMPLER(sampler_MainTex);

            struct Attributes
            {
                float4 positionOS : POSITION;
                float2 uv : TEXCOORD0;
                float3 normalOS : NORMAL;
                float4 color : COLOR;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float2 uv : TEXCOORD0;
                float3 normalWS : TEXCOORD1;
                float4 color : COLOR;
                float4 shadowCoord : TEXCOORD2;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            Varyings vert(Attributes v)
            {
                Varyings o = (Varyings)0;
                UNITY_SETUP_INSTANCE_ID(v);
                UNITY_TRANSFER_INSTANCE_ID(v, o);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                VertexPositionInputs positionInputs = GetVertexPositionInputs(v.positionOS.xyz);
                VertexNormalInputs normalInputs = GetVertexNormalInputs(v.normalOS);
                o.positionCS = positionInputs.positionCS;
                o.normalWS = normalInputs.normalWS;
                o.uv = TRANSFORM_TEX(v.uv, _MainTex);
                o.color = v.color;
                o.shadowCoord = ShadowCoordInterpolatorAvailable() ? GetShadowCoord(positionInputs, false) : float4(0, 0, 0, 0);
                return o;
            }

            half4 frag(Varyings i) : SV_Target
            {
                UNITY_SETUP_INSTANCE_ID(i);
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(i);
                half4 tex = SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, i.uv);
                clip(tex.a - _Cutoff);
                float3 N = normalize(i.normalWS);
                Light mainLight = GetMainLight(i.shadowCoord, true, false);
                float ndl = abs(dot(N, mainLight.direction));
                float up = saturate(dot(float3(0.0, 1.0, 0.0), mainLight.direction));
                float sun = 0.50 * ndl + 0.50 * up;
                float3 ambient = SampleSH(float3(0.0, 1.0, 0.0));
                // Foliage cards stay bright on both sides and in canopy
                // shade: no shadow attenuation (cards cast none anyway) and a
                // generous sky/fill term so oaks read as green, not dark.
                float3 shade = ambient + _FillLight * float3(0.95, 1.0, 0.92)
                             + mainLight.color * (0.35 + 0.65 * sun);
                float3 col = tex.rgb * float3(1.18, 1.30, 1.12) * i.color.rgb * _Color.rgb * shade;
                col = BlendDistanceFog(col, i.positionCS);
                return half4(col, 1.0);
            }
            ENDHLSL
        }
    }
}
