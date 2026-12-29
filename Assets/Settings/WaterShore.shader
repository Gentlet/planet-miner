Shader "Planet Miner/Water Shore"
{
    Properties
    {
        [MainTexture] _BaseMap("Water tiles", 2D) = "white" {}
        [HideInInspector] _MainTex("Water tiles", 2D) = "white" {}
        [MainColor] _BaseColor("Tint", Color) = (1,1,1,1)
        [HideInInspector] _ShoreNeighbors("Neighbors", Float) = 0
    }

    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" "RenderType" = "Transparent" "Queue" = "Transparent" }
        Pass
        {
            Name "Water"
            Tags { "LightMode" = "SRPDefaultUnlit" }
            Blend SrcAlpha OneMinusSrcAlpha, One OneMinusSrcAlpha
            Cull Off
            ZWrite Off

            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile_instancing
            #include_with_pragmas "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DOTS.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "TerrainNoise.hlsl"

            TEXTURE2D(_BaseMap);
            SAMPLER(sampler_BaseMap);

            CBUFFER_START(UnityPerMaterial)
                float4 _BaseMap_ST;
                float4 _BaseColor;
                float _ShoreNeighbors;
            CBUFFER_END

            #ifdef UNITY_DOTS_INSTANCING_ENABLED
                UNITY_DOTS_INSTANCING_START(MaterialPropertyMetadata)
                    UNITY_DOTS_INSTANCED_PROP(float, _ShoreNeighbors)
                UNITY_DOTS_INSTANCING_END(MaterialPropertyMetadata)
                #define SHORE_MASK UNITY_ACCESS_DOTS_INSTANCED_PROP_WITH_DEFAULT(float, _ShoreNeighbors)
            #else
                #define SHORE_MASK _ShoreNeighbors
            #endif

            struct Attributes
            {
                float3 positionOS : POSITION;
                float2 uv : TEXCOORD0;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float2 cellUV : TEXCOORD0;
                float2 worldXY : TEXCOORD1;
                float2 fromCellCenter : TEXCOORD2;
            };

            float2 ShoreOffset(float2 corner, uint mask)
            {
                // ResourceTileNeighbors 순서로 이 꼭짓점에 닿은 세 이웃을 읽는다.
                bool east = corner.x > 0;
                bool north = corner.y > 0;
                bool x = (mask & (east ? 2u : 8u)) != 0;
                bool y = (mask & (north ? 1u : 4u)) != 0;
                uint diagonal = east ? (north ? 16u : 32u) : (north ? 128u : 64u);
                bool d = (mask & diagonal) != 0;
                if (!x && !y) return -corner * 0.16;
                // 세 칸이 물이면 세 렌더러가 모두 비어 있는 한 칸 쪽으로 움직인다.
                if (x && y && !d) return corner * 0.19;
                if (x && !y && d) return corner * float2(-0.19, 0.19);
                if (!x && y && d) return corner * float2(0.19, -0.19);
                return 0.0;
            }

            Varyings Vert(Attributes input)
            {
                UNITY_SETUP_INSTANCE_ID(input);
                Varyings output;
                float3 world = TransformObjectToWorld(input.positionOS);
                // 같은 월드 꼭짓점을 쓰는 타일이 함께 휘어진다. 베이킹한 표시 범위 안에서만 움직인다.
                float2 contour = WorldNoise(world.xy * 0.74, 0x42E9086Bu);
                float2 curve = ShoreOffset(sign(input.positionOS.xy), (uint)SHORE_MASK);
                float2 displacement = curve + contour * (any(curve != 0.0) ? 0.06 : 0.22);
                world.xy += displacement;
                output.positionCS = TransformWorldToHClip(world);
                output.cellUV = input.uv;
                output.worldXY = world.xy;
                output.fromCellCenter = input.positionOS.xy + displacement;
                return output;
            }

            float4 Frag(Varyings input) : SV_Target
            {
                float2 p = input.worldXY;
                float2 flow = WorldNoise(p * 0.58, 0xB1365A4Fu);
                float2 ripples = WorldNoise(p * float2(1.8, 3.7) + flow * 0.42, 0x78CA36DBu);
                float2 uv = saturate(input.cellUV);
                // 각 축을 따로 보정해 실제 취수 셀의 중심에 맞춘다. 이웃과 공유한 변에서는 같은 좌표가 된다.
                float2 interior = 4.0 * uv * (1.0 - uv);
                // 타일 변에서 0과 1을 유지해 다른 아틀라스 칸을 읽지 않는다.
                float2 edge = 2.0 * min(uv, 1.0 - uv);
                float2 shifted = edge * exp2(flow * 1.1 + ripples * 0.35);
                uv = 0.5 + (uv - 0.5) / (shifted + (1.0 - edge));
                float2 centerWeight = smoothstep(0.34, 0.83, interior);
                uv = lerp(uv, 0.5 + input.fromCellCenter * 0.7, centerWeight);
                float2 atlasUV = uv * _BaseMap_ST.xy + _BaseMap_ST.zw;
                float4 color = SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, atlasUV) * _BaseColor;

                // 얕은 물과 흙은 아틀라스의 색을 유지하고 수면에만 긴 잔물결을 더한다.
                float water = smoothstep(0.04, 0.16, color.b - color.r);
                float pixelSize = max(length(ddx(input.cellUV)), length(ddy(input.cellUV)));
                float detail = 1.0 - smoothstep(0.018, 0.09, pixelSize);
                float wave = WorldNoise(p * float2(2.4, 19.0) + ripples * 0.63, 0xA5D1618Bu).x;
                color.rgb *= 1.0 + water * (flow.y * 0.18 + ripples.x * 0.08);
                color.rgb += water * float3(0.002, 0.017, -0.018);
                color.rgb += water * detail * smoothstep(0.63, 1.0, wave) * float3(0.026, 0.07, 0.065);
                return color;
            }
            ENDHLSL
        }
    }
}
