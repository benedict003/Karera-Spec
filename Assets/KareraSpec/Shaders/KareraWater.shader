Shader "Karera/Water"
{
    // Low-cost river/lake surface for the FullMap. Vertex TEXCOORD0 carries
    // (flowDirX, flowDirZ, depthMetres, flowSpeed01) baked at cell build time:
    //   depth     -> shallow/deep colour, alpha and shore foam (no depth texture)
    //   flow      -> ripples and foam scroll downstream with the river
    // No reflection probe, no refraction, no scene depth/opaque texture, no
    // shadow-map fetch: only procedural waves + sky gradient + sun glint.
    Properties
    {
        _ShallowColor ("Shallow Color", Color) = (0.085, 0.230, 0.205, 1)
        _DeepColor ("Deep Color", Color) = (0.018, 0.070, 0.100, 1)
        _FoamColor ("Foam Color", Color) = (0.82, 0.90, 0.93, 1)
        _DepthRange ("Depth Range (m)", Float) = 1.8
        _ShallowAlpha ("Shallow Alpha", Range(0, 1)) = 0.36
        _DeepAlpha ("Deep Alpha", Range(0, 1)) = 0.90
        _RippleScale ("Ripple Scale", Float) = 0.55
        _RippleSpeed ("Ripple Speed", Float) = 1.0
        _FlowScroll ("Flow Scroll", Float) = 2.4
        _GlintPower ("Glint Power", Float) = 140
        _GlintStrength ("Glint Strength", Float) = 0.85
        _FoamWidth ("Foam Width (m)", Float) = 0.35
        _FoamStrength ("Foam Strength", Range(0, 2)) = 1.0
        _Reflection ("Reflection Strength", Range(0, 1)) = 0.75
        _HorizonTint ("Horizon Fallback", Color) = (0.63, 0.77, 0.89, 1)
        _ZenithTint ("Zenith Fallback", Color) = (0.15, 0.37, 0.68, 1)
    }
    SubShader
    {
        Tags { "RenderType"="Transparent" "Queue"="Transparent" "RenderPipeline"="UniversalPipeline" "IgnoreProjector"="True" }
        Blend SrcAlpha OneMinusSrcAlpha
        ZWrite Off
        Cull Off
        Pass
        {
            Name "ForwardWater"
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
                float4 _ShallowColor;
                float4 _DeepColor;
                float4 _FoamColor;
                float4 _HorizonTint;
                float4 _ZenithTint;
                float _DepthRange;
                float _ShallowAlpha;
                float _DeepAlpha;
                float _RippleScale;
                float _RippleSpeed;
                float _FlowScroll;
                float _GlintPower;
                float _GlintStrength;
                float _FoamWidth;
                float _FoamStrength;
                float _Reflection;
            CBUFFER_END

            // Set per race by GameManager (sky palette); zero = use material tints.
            float4 _KareraWaterHorizon;
            float4 _KareraWaterZenith;

            struct Attributes
            {
                float4 positionOS : POSITION;
                float4 flowData : TEXCOORD0;
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 positionWS : TEXCOORD0;
                float4 flowData : TEXCOORD1;
            };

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
                float b = hash21(i + float2(1.0, 0.0));
                float c = hash21(i + float2(0.0, 1.0));
                float d = hash21(i + float2(1.0, 1.0));
                return lerp(lerp(a, b, u.x), lerp(c, d, u.x), u.y);
            }

            Varyings vert(Attributes v)
            {
                Varyings o = (Varyings)0;
                o.positionWS = TransformObjectToWorld(v.positionOS.xyz);
                o.positionCS = TransformWorldToHClip(o.positionWS);
                o.flowData = v.flowData;
                return o;
            }

            half4 frag(Varyings i) : SV_Target
            {
                float depth = max(0.0, i.flowData.z);
                clip(depth - 0.008);

                float depth01 = saturate(depth / max(_DepthRange, 0.05));
                float2 flow = i.flowData.xy;
                float flowSpeed = saturate(i.flowData.w);
                float3 V = normalize(GetCameraPositionWS() - i.positionWS);
                float t = _Time.y;
                float camDist = distance(GetCameraPositionWS(), i.positionWS);
                float detailFade = saturate(1.0 - camDist / 150.0);

                // Animated ripples: one wave train travels downstream with the
                // flow, a cross train breaks it up, a fine world-space train
                // adds chop. Analytic derivatives keep this texture-free.
                float2 flowOff = flow * (t * _FlowScroll * flowSpeed);
                float2 pf = i.positionWS.xz + flowOff;
                float2 fdir = flowSpeed > 0.05 ? flow : float2(0.80, 0.60);
                float2 cdir = float2(-fdir.y, fdir.x);
                float2 d3 = float2(0.83, 0.56);
                // Low-frequency noise warps the wave phases so parallel wave
                // trains do not read as corrugated metal on open water.
                float warp = vnoise(i.positionWS.xz * 0.13 + flowOff * 0.04 + float2(t * 0.05, 0.0));
                float ph1 = dot(pf, fdir) * 0.55 + warp * 5.0 + t * 0.85 * _RippleSpeed;
                float ph2 = dot(pf, cdir) * 1.75 + dot(pf, fdir) * 0.45 + warp * 3.0 + t * 1.35 * _RippleSpeed;
                float ph3 = dot(i.positionWS.xz, d3) * 3.90 + t * 2.15 * _RippleSpeed;
                float2 d4 = float2(-0.47, 0.88);
                float ph4 = dot(i.positionWS.xz, d4) * 6.30 - t * 2.65 * _RippleSpeed;
                float2 grad = fdir * (cos(ph1) * 0.55 * 0.55)
                            + (cdir * (1.75 * 0.50) + fdir * (0.45 * 0.50)) * cos(ph2)
                            + d3 * (cos(ph3) * 3.90 * 0.22)
                            + d4 * (cos(ph4) * 6.30 * 0.085);
                float amp = _RippleScale * lerp(0.35, 1.0, detailFade);
                float3 N = normalize(float3(-grad.x * amp * 0.35, 1.0, -grad.y * amp * 0.35));

                Light mainLight = GetMainLight();
                float3 L = normalize(mainLight.direction);
                float3 sunColor = mainLight.color;

                // Sky reflection from the palette gradient (cheap Fresnel).
                float3 R = reflect(-V, N);
                float3 horizon = dot(_KareraWaterHorizon.rgb, _KareraWaterHorizon.rgb) > 1e-4
                    ? _KareraWaterHorizon.rgb : _HorizonTint.rgb;
                float3 zenith = dot(_KareraWaterZenith.rgb, _KareraWaterZenith.rgb) > 1e-4
                    ? _KareraWaterZenith.rgb : _ZenithTint.rgb;
                float3 sky = lerp(horizon, zenith, pow(saturate(R.y), 0.65));
                float sunAmt = saturate(dot(R, L));
                sky += sunColor * (pow(sunAmt, 120.0) * 0.85 + pow(sunAmt, 8.0) * 0.14);

                float ndv = saturate(dot(N, V));
                float fresnel = 0.02 + 0.98 * pow(1.0 - ndv, 4.0);

                // Water body: clear green-teal shallows to dark blue-green deep.
                float3 ambient = SampleSH(float3(0.0, 1.0, 0.0));
                float ndl = saturate(dot(N, L));
                float depthCurve = saturate(pow(depth01, 0.55));
                float3 body = lerp(_ShallowColor.rgb, _DeepColor.rgb, depthCurve);
                body *= ambient * 0.70 + sunColor * (0.35 + 0.35 * ndl) + 0.08;
                body += _ShallowColor.rgb * (0.35 * (1.0 - depthCurve));

                // Sun glints on ripple facets.
                float3 H = normalize(L + V);
                float glint = pow(saturate(dot(N, H)), _GlintPower) * _GlintStrength;

                float3 col = lerp(body, sky, saturate(fresnel * _Reflection));
                col += sunColor * glint * (1.0 - depthCurve * 0.35);

                // Shore foam: a thin noisy band where the water is very shallow.
                float2 fo = i.positionWS.xz + flowOff * 0.75;
                float fn = vnoise(fo * 1.35 + float2(t * 0.13, -t * 0.09)) * 0.65
                         + vnoise(fo * 3.10 - flowOff * 0.5 + float2(3.7, t * 0.18)) * 0.35;
                float shore = 1.0 - saturate(depth / max(_FoamWidth, 0.01));
                float foam = smoothstep(0.55, 0.95, shore * (0.45 + fn)) * _FoamStrength;
                foam = saturate(foam);
                float3 foamCol = _FoamColor.rgb * (0.70 + 0.30 * ndl) * (0.70 + 0.30 * sunColor.g);
                col = lerp(col, foamCol, foam * 0.9);

                float alpha = lerp(_ShallowAlpha, _DeepAlpha, saturate(pow(depth01, 0.45)));
                alpha = saturate(max(alpha, fresnel * 0.55) + foam * 0.85);
                alpha *= smoothstep(0.006, 0.10, depth);

                col = BlendDistanceFog(col, i.positionCS);
                return half4(col, saturate(alpha));
            }
            ENDHLSL
        }
    }
}
