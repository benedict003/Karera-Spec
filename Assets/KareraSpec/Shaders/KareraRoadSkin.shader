Shader "Karera/RoadSkin"
{
    // Procedural FullMap road surface: brushed concrete slab photo
    // (concrete_road.jpg) sampled in world XZ (seamless across every
    // tile/component), plus procedural concrete slab joints, slab-to-slab
    // tone and hairline cracks, with anti-aliased lane lines generated from
    // the converter-baked ribbon attributes. kind 0 (Lane1 strips and the
    // textured concrete roadside apron) draws the plain concrete surface.
    // Asphalt roads (vertex colour blue > 0.5, marked from
    // Resources/Data/fullmap_asphalt.json) sample asphalt_road.jpg instead
    // and skip the concrete joints/cracks.
    //   TEXCOORD0.uv  = (lf 0..1 across the drawn carriageway, lon metres)
    //   COLOR.r       = drawn width / 16 (byte)
    //   COLOR.g       = kind * 64 + 32 (byte): 0 Lane1, 1 TwoLane,
    //                   2 TwoLaneBike, 3 FourLane
    //   COLOR.b       = surface: 255 asphalt, 0 concrete
    Properties
    {
        _Color ("Color", Color) = (0.93,0.94,0.96,1)
        _MainTex ("Surface", 2D) = "white" {}
        _TileM ("World tile metres", Float) = 4.6
        _TexAspect ("Tex width/height", Float) = 1.5
        _AsphaltTex ("Asphalt Surface", 2D) = "white" {}
        _AsphaltColor ("Asphalt Color", Color) = (0.86,0.87,0.90,1)
        _AsphaltTileM ("Asphalt tile metres", Float) = 3.6
        _AsphaltTexAspect ("Asphalt tex width/height", Float) = 1.0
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
                float _TexAspect;
                float4 _AsphaltColor;
                float _AsphaltTileM;
                float _AsphaltTexAspect;
                float _FillLight;
            CBUFFER_END

            TEXTURE2D(_MainTex);
            SAMPLER(sampler_MainTex);
            TEXTURE2D(_AsphaltTex);
            SAMPLER(sampler_AsphaltTex);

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

            float Hash21(float2 p)
            {
                p = frac(p * float2(123.34, 456.21));
                p += dot(p, p + 45.32);
                return frac(p.x * p.y);
            }

            float VNoise(float2 p)
            {
                float2 ip = floor(p), f = frac(p);
                f = f * f * (3.0 - 2.0 * f);
                float a = Hash21(ip);
                float b = Hash21(ip + float2(1.0, 0.0));
                float c = Hash21(ip + float2(0.0, 1.0));
                float d = Hash21(ip + float2(1.0, 1.0));
                return lerp(lerp(a, b, f.x), lerp(c, d, f.x), f.y);
            }

            float4 frag(Varyings i) : SV_Target
            {
                UNITY_SETUP_INSTANCE_ID(i);
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(i);

                // Square pixels in world space: tile is _TileM wide and
                // _TileM / _TexAspect deep (concrete_road.jpg is 740 x 493).
                float2 wuv = float2(i.worldXZ.x, i.worldXZ.y * _TexAspect) * (1.0 / max(_TileM, 0.5));
                float3 surf = SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, wuv).rgb * _Color.rgb;

                // Asphalt roads (vertex blue = 255): asphalt_road.jpg instead
                // of the concrete slab photo; subtle large-scale tone patches
                // keep the 3.6 m world tile from reading flat.
                float asphalt = step(0.5, i.color.b);
                float2 wuvA = float2(i.worldXZ.x, i.worldXZ.y * _AsphaltTexAspect) * (1.0 / max(_AsphaltTileM, 0.5));
                float3 asp = SAMPLE_TEXTURE2D(_AsphaltTex, sampler_AsphaltTex, wuvA).rgb * _AsphaltColor.rgb;
                asp *= 0.92 + 0.16 * VNoise(i.worldXZ * 0.045 + 11.3);
                surf = lerp(surf, asp, asphalt);

                float wM = max(i.color.r * 16.0, 0.5);
                int kind = (int)floor(i.color.g * 4.0 + 0.001);
                float lf = i.roadUv.x;
                float lon = i.roadUv.y;
                float lat = (lf - 0.5) * wM;         // metres from centreline (-half..+half)
                float halfW = wM * 0.5;
                float fwLat = max(fwidth(lat), 1e-4);
                float fwLon = max(fwidth(lon), 1e-4);

                // ---- concrete slab joints, slab tone and hairline cracks ----
                // Only on real carriageways (kind >= 1). kind 0 (Lane1 access
                // strips and the textured roadside apron) stays plain concrete.
                if (kind >= 1 && asphalt < 0.5)
                {
                    const float slabM = 4.6; // transverse joint spacing (m)
                    float slabId = floor(lon / slabM);
                    float r1 = Hash21(float2(slabId, 17.3));
                    float r2 = Hash21(float2(slabId, 43.7));
                    // Per-slab tone: each poured slab reads a little lighter or darker.
                    surf *= 0.93 + 0.12 * r1;
                    // Transverse contraction joint every slab. Coverage-based
                    // anti-aliasing (band half-width 2.8 cm, edge = fwidth):
                    // a fixed-width smoothstep broke the thin joint into
                    // dashes with distance because a 6 cm band is under one
                    // pixel there.
                    float tj = abs(frac(lon / slabM + 0.5) - 0.5) * slabM;
                    float fwT = max(fwidth(tj), 1e-4);
                    float jt = 1.0 - smoothstep(0.028 - fwT, 0.028 + fwT, tj);
                    float joint = jt;
                    // Longitudinal centre joint (two-lane and up), plus the lane
                    // joints of four-lane roads.
                    float aj = abs(lat);
                    float fwL = max(fwidth(aj), 1e-4);
                    float lj = 1.0 - smoothstep(0.024 - fwL, 0.024 + fwL, aj);
                    if (kind == 3)
                    {
                        float laneOff = wM * 0.25;
                        float al = abs(abs(lat) - laneOff);
                        lj = max(lj, 1.0 - smoothstep(0.024 - fwL, 0.024 + fwL, al));
                    }
                    joint = max(joint, lj);
                    // Slightly dirty strip beside each joint (tire dust / water stain).
                    surf *= 1.0 - 0.10 * (1.0 - smoothstep(0.0, 0.45, tj));
                    // Wandering longitudinal crack (on ~half of the slabs).
                    // Hairline: keep the band narrow in fwidth units, a wider
                    // band read as dark smudges/blobs on the road.
                    float r3 = Hash21(float2(slabId, 71.9));
                    float crack = 0.0;
                    float sd = slabId * 7.31 + 0.5;
                    float n1 = VNoise(float2(lon * 0.05 + sd, lat * 0.55 + sd * 3.1));
                    float fw1 = max(fwidth(n1), 1e-5);
                    float c1 = 1.0 - smoothstep(fw1 * 0.5, fw1 * 1.5, abs(n1 - 0.5));
                    c1 *= saturate(1.0 - fw1 * 2.5); // fade out with distance (no shimmer)
                    crack = max(crack, c1 * step(0.48, r2));
                    // Transverse crack across some slabs (rare).
                    float sd2 = slabId * 11.7 + 2.3;
                    float n2 = VNoise(float2(lon * 0.38 + sd2 * 2.7, lat * 0.06 + sd2));
                    float fw2 = max(fwidth(n2), 1e-5);
                    float c2 = 1.0 - smoothstep(fw2 * 0.5, fw2 * 1.5, abs(n2 - 0.5));
                    c2 *= saturate(1.0 - fw2 * 2.5);
                    crack = max(crack, c2 * step(0.80, r3));
                    surf *= 1.0 - 0.74 * joint;
                    surf *= 1.0 - 0.34 * crack;
                }

                float whiteMask = 0.0;
                float yellowMask = 0.0;

                if (kind >= 1 && halfW > 0.5)
                {
                    // Solid white edge lines inset 0.16 m from the drawn edge.
                    // Real metre-scale paint widths, slightly widened (15 cm
                    // edges, 17.6 cm yellow centre) for clear readable lines
                    // at driving distance.
                    float edgeC = halfW - 0.16;
                    float he = 0.075;
                    whiteMask = max(LineMask(lat - edgeC, he, fwLat), LineMask(lat + edgeC, he, fwLat));

                    if (kind == 1)
                    {
                        // Two-lane rural road: dashed white centre line.
                        float dash = DashMask(lon, 3.0, 5.0, fwLon);
                        whiteMask = max(whiteMask, LineMask(lat, 0.075, fwLat) * dash);
                    }
                    else if (kind == 2)
                    {
                        // Two-lane + bike/shoulder: solid yellow centre line.
                        yellowMask = LineMask(lat, 0.088, fwLat);
                    }
                    else
                    {
                        // Four-lane main road: yellow centre + dashed white
                        // lane dividers at lf 0.25 / 0.75.
                        yellowMask = LineMask(lat, 0.088, fwLat);
                        float laneOff = wM * 0.25;
                        float he2 = 0.072;
                        float dash = DashMask(lon, 3.0, 5.0, fwLon);
                        float div = max(LineMask(lat - laneOff, he2, fwLat), LineMask(lat + laneOff, he2, fwLat));
                        whiteMask = max(whiteMask, div * dash);
                    }
                }

                float3 col = surf;
                col = lerp(col, float3(0.96, 0.96, 0.93), whiteMask);
                col = lerp(col, float3(0.98, 0.82, 0.20), yellowMask);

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
