Shader "Pavilion/VoxelPoints"
{
    Properties
    {
        _Size ("Point size in metres", Float) = 0.075
        _Dim ("Unmatched dim factor", Range(0,1)) = 0.34
    }
    SubShader
    {
        Tags { "Queue"="Geometry" "RenderType"="Opaque" }
        Pass
        {
            Cull Off
            ZWrite On
            ZTest LEqual
            Lighting Off
            Fog { Mode Off }

            CGPROGRAM
            #pragma target 4.5
            #pragma vertex vert
            #pragma geometry geom
            #pragma fragment frag
            #include "UnityCG.cginc"

            struct appdata
            {
                float4 vertex : POSITION;
                fixed4 color : COLOR;
            };
            struct v2g
            {
                float4 world : TEXCOORD0;
                fixed4 color : COLOR;
            };
            struct g2f
            {
                float4 pos : SV_POSITION;
                fixed4 color : COLOR;
            };
            float _Size;

            v2g vert(appdata v)
            {
                v2g o;
                o.world = mul(unity_ObjectToWorld, v.vertex);
                o.color = v.color;
                return o;
            }

            [maxvertexcount(4)]
            void geom(point v2g input[1], inout TriangleStream<g2f> tri)
            {
                float3 center = input[0].world.xyz;
                // Camera right/up in world space: each voxel becomes a small square
                // splat without needing a textured point primitive on D3D11.
                float3 right = UNITY_MATRIX_V[0].xyz;
                float3 up = UNITY_MATRIX_V[1].xyz;
                float halfSize = _Size * 0.5;
                float2 corner;
                g2f o;
                for (int i = 0; i < 4; i++)
                {
                    corner = float2((i == 1 || i == 3) ? 1.0 : -1.0, (i >= 2) ? 1.0 : -1.0);
                    float3 world = center + right * (corner.x * halfSize) + up * (corner.y * halfSize);
                    o.pos = UnityWorldToClipPos(world);
                    o.color = input[0].color;
                    tri.Append(o);
                }
                tri.RestartStrip();
            }

            fixed4 frag(g2f i) : SV_Target
            {
                return i.color;
            }
            ENDCG
        }
    }
}
