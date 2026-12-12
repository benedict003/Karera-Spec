Shader "Karera/Lite"
{
    // Lightweight diffuse shader for large-area surfaces (road, ground,
    // terrain, kerbs): one directional lambert term + ambient + shadow
    // attenuation + scene fog. No specular, no normal maps — far cheaper
    // per pixel than Standard, which is reserved for cars/props.
    Properties
    {
        _Color ("Color", Color) = (1,1,1,1)
        _MainTex ("Map", 2D) = "white" {}
    }
    SubShader
    {
        Tags { "RenderType"="Opaque" "Queue"="Geometry" }
        Pass
        {
            Tags { "LightMode"="ForwardBase" }
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 2.0
            #pragma multi_compile_fog
            #pragma multi_compile_instancing
            #pragma multi_compile SHADOWS_SCREEN SHADOWS_SHADOWMASK
            #include "UnityCG.cginc"
            #include "UnityLightingCommon.cginc"
            #include "AutoLight.cginc"

            sampler2D _MainTex;
            float4 _MainTex_ST;
            fixed4 _Color;

            struct appdata
            {
                float4 vertex : POSITION;
                float2 uv : TEXCOORD0;
                float3 normal : NORMAL;
                fixed4 color : COLOR;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct v2f
            {
                float4 pos : SV_POSITION;
                float2 uv : TEXCOORD0;
                float3 worldNormal : TEXCOORD1;
                fixed4 vcolor : COLOR;
                UNITY_VERTEX_INPUT_INSTANCE_ID
                UNITY_FOG_COORDS(2)
                SHADOW_COORDS(3)
            };

            v2f vert(appdata v)
            {
                v2f o;
                UNITY_SETUP_INSTANCE_ID(v);
                UNITY_TRANSFER_INSTANCE_ID(v, o);
                o.pos = UnityObjectToClipPos(v.vertex);
                o.uv = TRANSFORM_TEX(v.uv, _MainTex);
                o.worldNormal = UnityObjectToWorldNormal(v.normal);
                o.vcolor = v.color;
                TRANSFER_SHADOW(o);
                UNITY_TRANSFER_FOG(o, o.pos);
                return o;
            }

            fixed4 frag(v2f i) : SV_Target
            {
                UNITY_SETUP_INSTANCE_ID(i);
                fixed3 tex = tex2D(_MainTex, i.uv).rgb * i.vcolor.rgb;
                float3 N = normalize(i.worldNormal);
                float3 L = normalize(_WorldSpaceLightPos0.xyz);
                float diff = max(dot(N, L), 0.0);
                float atten = LIGHT_ATTENUATION(i);
                fixed3 col = tex * _Color.rgb * (UNITY_LIGHTMODEL_AMBIENT.rgb + _LightColor0.rgb * diff * atten);
                UNITY_APPLY_FOG(i.fogCoord, col);
                return fixed4(col, _Color.a);
            }
            ENDCG
        }
    }
    FallBack "Mobile/Diffuse"
}
