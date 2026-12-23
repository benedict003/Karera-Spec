Shader "Karera/Ground"
{
    // World-space ground shader for the FullMap terrain cover (replaces the
    // single 6 m grass_turf tile on Karera/Lite). Three ground layers sampled
    // in world metres:
    //   grass  - high-detail turf (ground_grass.jpg)
    //   forest - leaf-litter forest floor (ground_forest.jpg, Downloads forest
    //            ground pack), weight from OSM forest polygons
    //   mud    - bare / wet earth (ground_mud.jpg, Downloads muddy ground pack),
    //            weight from steep slopes and tilled farmland
    // The grass and forest layers are sampled at two scales / rotations and
    // blended by large world noise (anti-tiling), and every layer is divided by
    // its own linear mean so the vertex colour (sqrt-encoded target linear
    // colour, decoded here) fully controls the final tone. Macro brightness /
    // hue drift over ~50 m and ~210 m hides the remaining periodicity.
    Properties
    {
        _GrassTex ("Grass", 2D) = "white" {}
        _ForestTex ("Forest Floor", 2D) = "white" {}
        _MudTex ("Mud", 2D) = "white" {}
        _GrassMean ("Grass Mean Linear", Vector) = (0.2260, 0.3456, 0.1141, 0)
        _ForestMean ("Forest Mean Linear", Vector) = (0.1005, 0.0799, 0.0185, 0)
        _MudMean ("Mud Mean Linear", Vector) = (0.1698, 0.1026, 0.0325, 0)
        _GrassTile ("Grass Tile (m)", Float) = 7.5
        _ForestTile ("Forest Tile (m)", Float) = 13.0
        _MudTile ("Mud Tile (m)", Float) = 10.0
        _FillLight ("Fill Light", Float) = 0
    }
    SubShader
    {
        Tags { "RenderType"="Opaque" "Queue"="Geometry" "RenderPipeline"="UniversalPipeline" }
        Cull Back
        Pass
        {
            Name "ForwardGround"
            Tags { "LightMode"="UniversalForward" }
            HLSLPROGRAM
            #pragma target 3.0
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_fog
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #pragma multi_compile _ SHADOWS_SOFT
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DistanceFog.hlsl"

            CBUFFER_START(UnityPerMaterial)
                float4 _GrassMean;
                float4 _ForestMean;
                float4 _MudMean;
                float _GrassTile;
                float _ForestTile;
                float _MudTile;
                float _FillLight;
            CBUFFER_END

            TEXTURE2D(_GrassTex);  SAMPLER(sampler_GrassTex);
            TEXTURE2D(_ForestTex); SAMPLER(sampler_ForestTex);
            TEXTURE2D(_MudTex);    SAMPLER(sampler_MudTex);

            struct Attributes
            {
                float4 positionOS : POSITION;
                float3 normalOS : NORMAL;
                float4 color : COLOR;
                float2 uv : TEXCOORD0;   // world XZ (metres)
                float2 uv1 : TEXCOORD1;  // x = forest weight, y = mud weight
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 normalWS : TEXCOORD1;
                float4 color : COLOR;
                float4 shadowCoord : TEXCOORD2;
                float3 worldPos : TEXCOORD3;
                float2 uv1 : TEXCOORD4;
            };

            Varyings vert(Attributes v)
            {
                Varyings o = (Varyings)0;
                VertexPositionInputs positionInputs = GetVertexPositionInputs(v.positionOS.xyz);
                VertexNormalInputs normalInputs = GetVertexNormalInputs(v.normalOS);
                o.positionCS = positionInputs.positionCS;
                o.normalWS = normalInputs.normalWS;
                o.color = v.color;
                o.worldPos = positionInputs.positionWS;
                o.uv1 = v.uv1;
                o.shadowCoord = ShadowCoordInterpolatorAvailable() ? GetShadowCoord(positionInputs, false) : float4(0, 0, 0, 0);
                return o;
            }

            float KHash(float2 p)
            {
                float3 p3 = frac(float3(p.xyx) * 0.1031);
                p3 += dot(p3, p3.yzx + 33.33);
                return frac((p3.x + p3.y) * p3.z);
            }

            float KNoise(float2 p)
            {
                float2 i = floor(p), f = frac(p);
                f = f * f * (3.0 - 2.0 * f);
                float a = KHash(i), b = KHash(i + float2(1.0, 0.0));
                float c = KHash(i + float2(0.0, 1.0)), d = KHash(i + float2(1.0, 1.0));
                return lerp(lerp(a, b, f.x), lerp(c, d, f.x), f.y);
            }

            float2 KRot(float2 p, float2 cs) { return float2(p.x * cs.x - p.y * cs.y, p.x * cs.y + p.y * cs.x); }

            float4 frag(Varyings i) : SV_Target
            {
                float wf = saturate(i.uv1.x);
                float wm = saturate(i.uv1.y);
                float2 p = i.worldPos.xz;

                // ---- grass: two scales / rotations, blended by ~21 m noise ----
                float nG = KNoise(p * 0.047 + 11.3);
                float3 g1 = SAMPLE_TEXTURE2D(_GrassTex, sampler_GrassTex, p / _GrassTile).rgb;
                float2 gp2 = KRot(p, float2(0.8660, 0.5)) / (_GrassTile * 2.17) + float2(0.37, 0.61);
                float3 g2 = SAMPLE_TEXTURE2D(_GrassTex, sampler_GrassTex, gp2).rgb;
                float3 det = lerp(g1, g2, smoothstep(0.22, 0.78, nG)) / _GrassMean.rgb;

                // ---- forest floor (OSM forest polygons): anti-tiled too ----
                if (wf > 0.004)
                {
                    float nF = KNoise(p * 0.033 - 5.1);
                    float3 f1 = SAMPLE_TEXTURE2D(_ForestTex, sampler_ForestTex, KRot(p, float2(0.7660, 0.6428)) / _ForestTile).rgb;
                    float2 fp2 = KRot(p, float2(0.1736, 0.9848)) / (_ForestTile * 2.31) + float2(0.14, 0.83);
                    float3 f2 = SAMPLE_TEXTURE2D(_ForestTex, sampler_ForestTex, fp2).rgb;
                    float3 fd = lerp(f1, f2, smoothstep(0.25, 0.75, nF)) / _ForestMean.rgb;
                    det = lerp(det, fd, wf);
                }

                // ---- mud / bare earth (steep slopes, tilled fields) ----
                if (wm > 0.004)
                {
                    float2 muv = KRot(p, float2(0.9063, 0.4226)) / _MudTile;
                    float3 md = SAMPLE_TEXTURE2D(_MudTex, sampler_MudTex, muv).rgb / _MudMean.rgb;
                    det = lerp(det, md, wm);
                }

                // ---- macro variation: breaks tile repeat at all distances ----
                float m1 = KNoise(p * 0.019 - 3.7);
                float m2 = KNoise(p * 0.0047 + 8.1);
                float macro = lerp(0.84, 1.16, 0.5 * m1 + 0.5 * m2);
                det *= lerp(float3(1.05, 1.0, 0.93), float3(0.95, 1.0, 1.07), m2);

                // Vertex colour stores sqrt(target linear colour) for dark-range
                // precision; decode by squaring.
                // Stronger detail separation so the ground textures read
                // instead of a flat green tone.
                det = max(1.0 + (det - 1.0) * 1.50, 0.0);

                float3 tint = i.color.rgb * i.color.rgb;
                float3 alb = tint * det * macro;

                float3 N = normalize(i.normalWS);
                Light mainLight = GetMainLight(i.shadowCoord, true, false);
                float diff = saturate(dot(N, mainLight.direction));
                float3 ambient = SampleSH(N);
                float3 fill = _FillLight * float3(0.86, 0.90, 0.95);
                float3 col = alb * (ambient + fill + mainLight.color * diff * mainLight.shadowAttenuation);
                col = BlendDistanceFog(col, i.positionCS);
                return float4(col, 1.0);
            }
            ENDHLSL
        }
    }
}
