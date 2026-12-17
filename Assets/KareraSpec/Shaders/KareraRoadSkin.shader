Shader "Karera/RoadSkin"
{
    // Procedural FullMap road surface: concrete/asphalt grain sampled in
    // world XZ (seamless across every tile/component), with anti-aliased
    // lane lines generated from the converter-baked ribbon attributes.
    //   TEXCOORD0.uv  = (lf 0..1 across the drawn carriageway, lon metres)
    //   COLOR.r       = drawn width / 8 (byte)
    //   COLOR.g       = kind * 64 + 32 (byte): 0 Lane1, 1 TwoLane,
    //                   2 TwoLaneBike, 3 FourLane
    Properties
    {
        _Color ("Color", Color) = (0.70,0.72,0.76,1)
        _MainTex ("Surface", 2D) = "white" {}
        _TileM ("World tile metres", Float) = 9
        _Cull ("Cull", Float) = 0
        _FillLight ("Fill Light", Float) = 0
    }
    SubShader
    {
        Tags { "RenderType"="Opaque" "Queue"="Geometry" "RenderPipeline"="UniversalPipeline" }
        Cull [_Cull]
        Pass
        {
            Name "ForwardRoadSkin"
            Tags { "LightMode"="UniversalForward" }
            HLSLPROGRAM
            #pragma target 3.0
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
                float _TileM;
                float _FillLight;
            CBUFFER_END

            TEXTURE2D(_MainTex);
            SAMPLER(sampler_MainTex);

            struct Attributes
            {
                float4 positionOS : POSITION;
                float3 normalOS : NORMAL;
                float2 uv : TEXCOORD0;
                float4 color : COLOR;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float2 roadUv : TEXCOORD0;   // lf, lon metres
                float2 worldXZ : TEXCOORD1;
                float3 normalWS : TEXCOORD2;
                float4 color : COLOR;
                float4 shadowCoord : TEXCOORD3;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            Varyings vert(Attributes v)
            {
                Varyings o = (Varyings)0;
                UNITY_SETUP_INSTANCE_ID(v);
                UNITY_TRANSFER_INSTANCE_ID(v, o);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                VertexPositionInputs pi = GetVertexPositionInputs(v.positionOS.xyz);
                VertexNormalInputs ni = GetVertexNormalInputs(v.normalOS);
                o.positionCS = pi.positionCS;
                o.worldXZ = pi.positionWS.xz;
                o.normalWS = ni.normalWS;
                o.roadUv = v.uv;
                o.color = v.color;
                o.shadowCoord = ShadowCoordInterpolatorAvailable() ? GetShadowCoord(pi, false) : float4(0, 0, 0, 0);
                return o;
            }

            float LineMask(float d, float halfW, float fw)
            {
                return 1.0 - smoothstep(halfW - fw, halfW + fw, abs(d));
            }

            float DashMask(float lon, float dash, float gap, float fw)
            {
                float period = dash + gap;
                float f = frac(lon / period) * period;
                float rise = smoothstep(-fw, fw, f);
                float fall = 1.0 - smoothstep(dash - fw, dash + fw, f);
                return rise * fall;
            }

            float4 frag(Varyings i) : SV_Target
            {
                UNITY_SETUP_INSTANCE_ID(i);
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(i);

                float2 wuv = i.worldXZ * (1.0 / max(_TileM, 0.5));
                float3 surf = SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, wuv).rgb * _Color.rgb;

                float wM = max(i.color.r * 8.0, 0.5);
                int kind = (int)floor(i.color.g * 4.0 + 0.001);
                float lf = i.roadUv.x;
                float lon = i.roadUv.y;
                float lat = (lf - 0.5) * wM;         // metres from centreline (-half..+half)
                float halfW = wM * 0.5;
                float fwLat = max(fwidth(lat), 1e-4);
                float fwLon = max(fwidth(lon), 1e-4);

                float whiteMask = 0.0;
                float yellowMask = 0.0;

                if (kind >= 1 && halfW > 0.5)
                {
                    // Solid white edge lines inset ~0.12 m from the drawn edge.
                    // Half-widths are deliberately slim (~5 cm painted lines at
                    // the 0.36x small-world road scale) so the road reads clean
                    // instead of toylike/thick.
                    float edgeC = halfW - 0.12;
                    float he = 0.024;
                    whiteMask = max(LineMask(lat - edgeC, he, fwLat), LineMask(lat + edgeC, he, fwLat));

                    if (kind == 1)
                    {
                        // Two-lane rural road: dashed white centre line.
                        float dash = DashMask(lon, 2.6, 3.4, fwLon);
                        whiteMask = max(whiteMask, LineMask(lat, 0.024, fwLat) * dash);
                    }
                    else if (kind == 2)
                    {
                        // Two-lane + bike/shoulder: solid yellow centre line.
                        yellowMask = LineMask(lat, 0.028, fwLat);
                    }
                    else
                    {
                        // Four-lane main road: yellow centre + dashed white
                        // lane dividers at lf 0.25 / 0.75.
                        yellowMask = LineMask(lat, 0.028, fwLat);
                        float laneOff = wM * 0.25;
                        float he2 = 0.022;
                        float dash = DashMask(lon, 2.6, 3.4, fwLon);
                        float div = max(LineMask(lat - laneOff, he2, fwLat), LineMask(lat + laneOff, he2, fwLat));
                        whiteMask = max(whiteMask, div * dash);
                    }
                }

                float3 col = surf;
                col = lerp(col, float3(0.86, 0.86, 0.82), whiteMask);
                col = lerp(col, float3(0.90, 0.76, 0.20), yellowMask);

                float3 N = normalize(i.normalWS);
                Light mainLight = GetMainLight(i.shadowCoord, true, false);
                float diff = saturate(dot(N, mainLight.direction));
                float3 ambient = SampleSH(N);
                float3 fill = _FillLight * float3(0.86, 0.90, 0.95);
                float3 lit = col * (ambient + fill + mainLight.color * diff * mainLight.shadowAttenuation);
                lit = BlendDistanceFog(lit, i.positionCS);
                return float4(lit, _Color.a);
            }
            ENDHLSL
        }
        Pass
        {
            Name "ShadowCaster"
            Tags { "LightMode"="ShadowCaster" }
            ZWrite On
            ZTest LEqual
            ColorMask 0
            Cull Back
            HLSLPROGRAM
            #pragma target 2.0
            #pragma vertex ShadowVert
            #pragma fragment ShadowFrag
            #pragma multi_compile_instancing
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"

            struct Attributes
            {
                float4 positionOS : POSITION;
                float3 normalOS : NORMAL;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            Varyings ShadowVert(Attributes v)
            {
                Varyings o = (Varyings)0;
                UNITY_SETUP_INSTANCE_ID(v);
                UNITY_TRANSFER_INSTANCE_ID(v, o);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                VertexNormalInputs normalInputs = GetVertexNormalInputs(v.normalOS);
                Light mainLight = GetMainLight();
                float3 positionWS = TransformObjectToWorld(v.positionOS.xyz);
                positionWS = ApplyShadowBias(positionWS, normalInputs.normalWS, mainLight.direction);
                o.positionCS = TransformWorldToHClip(positionWS);
                return o;
            }

            float4 ShadowFrag(Varyings i) : SV_Target
            {
                UNITY_SETUP_INSTANCE_ID(i);
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(i);
                return 0;
            }
            ENDHLSL
        }
    }
}
