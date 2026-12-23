Shader "Karera/Lite"
{
    // Lightweight diffuse shader for large-area surfaces (road, ground,
    // terrain, kerbs): one directional lambert term + SH ambient + main-light
    // shadow attenuation + distance fog. No specular, no normal maps — far
    // cheaper per pixel than URP Lit, which is reserved for cars/props.
    // (Ported to URP in Phase 1; same name/properties as the Built-in version.)
    Properties
    {
        _Color ("Color", Color) = (1,1,1,1)
        _MainTex ("Map", 2D) = "white" {}
        _Cull ("Cull", Float) = 2
        _WindStrength ("Wind Strength", Float) = 0
        _FillLight ("Fill Light", Float) = 0
        // Grass only (default 0 = off). Grass lowers its tips from 58 % of
        // this distance and dissolves by dithered fade across 58..100 %, so
        // far grass costs fewer pixels AND never pops out as the camera moves.
        _GrassFarDist ("Grass Far Dist", Float) = 0
    }
    SubShader
    {
        Tags { "RenderType"="Opaque" "Queue"="Geometry" "RenderPipeline"="UniversalPipeline" }
        Cull [_Cull]
        Pass
        {
            Name "ForwardLite"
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
                float _WindStrength;
                float _FillLight;
                float _GrassFarDist;
            CBUFFER_END

            TEXTURE2D(_MainTex);
            SAMPLER(sampler_MainTex);

            // Global (set per frame by GameManager, not per material):
            // car world position + push radius (w = 0 disables the push) and
            // the car forward direction for the capsule test.
            float4 _KareraGrassCar;
            float4 _KareraGrassCarFwd;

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
                float3 worldPos : TEXCOORD3;
                float farFade : TEXCOORD4;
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

                // Wind sway (Phase 8): only materials that opt in via
                // _WindStrength>0 (grass pack). Weight = vertex colour alpha
                // (blade-height fraction baked at build). Grass chunk GOs are
                // unrotated, so object-space offset equals world offset.
                // ShadowCaster does not sway (grass casts no shadows).
                float windW = v.color.a;
                float farFade = 0.0;
                if (_WindStrength > 0.001f)
                {
                    float3 wpos = positionInputs.positionWS;
                    float ph = _Time.y * 1.9f + wpos.x * 0.33f + wpos.z * 0.27f;
                    float sway = sin(ph) * _WindStrength * windW * windW;
                    wpos += float3(sway, sway * 0.35f, sway * 0.45f);

                    // Grass collisions with the car: blades inside the car
                    // capsule fold down and away from the car. windW is the
                    // blade-height weight (0 root, 1 tip), so roots stay
                    // planted and only the tips bend.
                    if (_KareraGrassCar.w > 0.001f)
                    {
                        float2 p = wpos.xz - _KareraGrassCar.xz;
                        float2 f = _KareraGrassCarFwd.xz;
                        float t = clamp(dot(p, f), -1.5, 1.5);
                        float2 q = p - f * t;
                        float d = length(q);
                        float fall = saturate(1.0 - d / _KareraGrassCar.w);
                        fall = fall * fall * (3.0 - 2.0 * fall);
                        float push = fall * windW;
                        float2 dir = d > 0.001 ? q / d : float2(0.0, 0.0);
                        wpos.xz += dir * (push * 0.85);
                        wpos.y -= push * 0.60;
                    }

                    // Far grass: tips lower partway (not flat) from 58 % of
                    // _GrassFarDist, then the fragment dither-fades out to 0.
                    if (_GrassFarDist > 0.001f)
                    {
                        float cd = distance(wpos, GetCameraPositionWS());
                        farFade = saturate((cd - _GrassFarDist * 0.58) / max(_GrassFarDist * 0.42, 1.0));
                        wpos.y -= farFade * farFade * windW * 0.42;
                    }

                    positionInputs.positionWS = wpos;
                    positionInputs.positionCS = TransformWorldToHClip(wpos);
                }

                o.positionCS = positionInputs.positionCS;
                o.normalWS = normalInputs.normalWS;
                o.uv = TRANSFORM_TEX(v.uv, _MainTex);
                o.color = v.color;
                o.worldPos = positionInputs.positionWS;
                o.farFade = farFade;
                o.shadowCoord = ShadowCoordInterpolatorAvailable() ? GetShadowCoord(positionInputs, false) : float4(0, 0, 0, 0);
                return o;
            }

            float4 frag(Varyings i) : SV_Target
            {
                UNITY_SETUP_INSTANCE_ID(i);
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(i);

                // Dithered far fade (interleaved gradient noise): grass
                // dissolves smoothly instead of popping out.
                if (_GrassFarDist > 0.001f)
                {
                    float ign = frac(52.9829189 * frac(dot(i.positionCS.xy, float2(0.06711056, 0.00583715))));
                    if (i.farFade > ign) discard;
                }

                float3 tex = SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, i.uv).rgb * i.color.rgb;
                float3 N = normalize(i.normalWS);

                // Grass (wind > 0) skips the shadow-map fetch: double-sided
                // cards make it the most expensive term per grass pixel.
                Light mainLight;
                if (_WindStrength > 0.001f) mainLight = GetMainLight();
                else mainLight = GetMainLight(i.shadowCoord, true, false);
                float diff = saturate(dot(N, mainLight.direction));
                float3 ambient = SampleSH(N);
                // Optional flat sky fill (default 0): lifts the shadowed side of
                // stylized rocks so steep faces never read as black silhouettes.
                float3 fill = _FillLight * float3(0.86, 0.90, 0.95);
                float3 col = tex * _Color.rgb * (ambient + fill + mainLight.color * diff * mainLight.shadowAttenuation);
                col = BlendDistanceFog(col, i.positionCS);
                return float4(col, _Color.a);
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
