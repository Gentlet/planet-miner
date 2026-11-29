Shader "Planet Miner/Floor Biome"
{
    Properties
    {
        [NoScaleOffset] _FloorTiles("Floor tiles", 2DArray) = "" {}
        [NoScaleOffset] _VariantIntervals("Variant intervals", 2D) = "black" {}
        _WorldSeed("World seed", Integer) = 0
    }

    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" "RenderType" = "Transparent" "Queue" = "Transparent" }
        Pass
        {
            Name "Floor"
            Tags { "LightMode" = "SRPDefaultUnlit" }
            Blend SrcAlpha OneMinusSrcAlpha, One OneMinusSrcAlpha
            Cull Off
            ZWrite Off

            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex Vert
            #pragma fragment Frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            TEXTURE2D_ARRAY(_FloorTiles);
            SAMPLER(sampler_FloorTiles);
            TEXTURE2D(_VariantIntervals);

            CBUFFER_START(UnityPerMaterial)
                uint _WorldSeed;
            CBUFFER_END

            struct Attributes
            {
                float3 positionOS : POSITION;
                float2 cellUV : TEXCOORD0;
                float4 firstLayers : TEXCOORD1;
                float4 layerCounts : TEXCOORD2;
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float2 cellUV : TEXCOORD0;
                float2 worldXY : TEXCOORD1;
                nointerpolation int4 firstLayers : TEXCOORD2;
                nointerpolation int4 layerCounts : TEXCOORD3;
            };

            Varyings Vert(Attributes input)
            {
                Varyings output;
                float3 positionWS = TransformObjectToWorld(input.positionOS);
                output.positionCS = TransformWorldToHClip(positionWS);
                output.cellUV = input.cellUV;
                output.worldXY = positionWS.xy;
                output.firstLayers = (int4)input.firstLayers;
                output.layerCounts = (int4)input.layerCounts;
                return output;
            }

            float HashLattice(int2 coordinate, uint seed)
            {
                uint hash = asuint(coordinate.x) * 0x9E3779B9u ^ asuint(coordinate.y) * 0x85EBCA6Bu ^ seed;
                hash = (hash ^ (hash >> 16u)) * 0x7FEB352Du;
                hash = (hash ^ (hash >> 15u)) * 0x846CA68Bu;
                hash ^= hash >> 16u;
                return (hash >> 8u) * (1.0 / 16777216.0);
            }

            float WorldNoise(float2 position, uint seed)
            {
                int2 lowerLeft = (int2)floor(position);
                float2 offset = frac(position);
                float2 blend = offset * offset * (3.0 - 2.0 * offset);
                float bottom = lerp(HashLattice(lowerLeft, seed), HashLattice(lowerLeft + int2(1, 0), seed), blend.x);
                float top = lerp(HashLattice(lowerLeft + int2(0, 1), seed),
                    HashLattice(lowerLeft + int2(1, 1), seed), blend.x);
                return lerp(bottom, top, blend.y);
            }

            float4 ReadTile(int layer, float2 uv, float2 uvDx, float2 uvDy)
            {
                return SAMPLE_TEXTURE2D_ARRAY_GRAD(_FloorTiles, sampler_FloorTiles, uv, layer, uvDx, uvDy);
            }

            int SelectPatchLayer(int2 patch, int firstLayer, int lastLayer)
            {
                float selection = HashLattice(patch, _WorldSeed ^ ((uint)firstLayer * 0x9E3779B9u));
                int layer = firstLayer;
                for (; layer < lastLayer; layer++)
                {
                    if (selection < LOAD_TEXTURE2D(_VariantIntervals, int2(layer, 0)).r)
                        break;
                }
                return layer;
            }

            float4 SamplePatchRow(int2 patch, float blendX, int firstLayer, int lastLayer,
                float2 uv, float2 uvDx, float2 uvDy)
            {
                int leftLayer = SelectPatchLayer(patch, firstLayer, lastLayer);
                float4 color = ReadTile(leftLayer, uv, uvDx, uvDy);
                if (blendX > 0.0)
                {
                    int rightLayer = SelectPatchLayer(patch + int2(1, 0), firstLayer, lastLayer);
                    if (leftLayer != rightLayer)
                        color = lerp(color, ReadTile(rightLayer, uv, uvDx, uvDy), blendX);
                }
                return color;
            }

            float4 SampleBiome(int firstLayer, int layerCount, float2 uv, float2 uvDx, float2 uvDy)
            {
                float4 color;
                if (layerCount == 1)
                {
                    color = ReadTile(firstLayer, uv, uvDx, uvDy);
                }
                else
                {
                    // 각 월드 영역은 Table 가중치로 한 변형을 고른다. 영역 사이에서만 이웃 변형과 섞는다.
                    float2 patchPosition = uv / 6.0;
                    float2 blend = smoothstep(0.32, 0.68, frac(patchPosition));
                    int2 patch = (int2)floor(patchPosition) + (int2)blend;
                    blend = frac(blend);
                    int lastLayer = firstLayer + layerCount - 1;
                    color = SamplePatchRow(patch, blend.x, firstLayer, lastLayer, uv, uvDx, uvDy);
                    if (blend.y > 0.0)
                    {
                        float4 upper = SamplePatchRow(patch + int2(0, 1), blend.x, firstLayer, lastLayer, uv, uvDx, uvDy);
                        color = lerp(color, upper, blend.y);
                    }
                }
                return color;
            }

            float4 Frag(Varyings input) : SV_Target
            {
                int4 firstLayers = input.firstLayers;
                float2 tileUV = input.worldXY + 0.5;
                // 분기 밖에서 미분해 혼합 경계 양쪽에서 동일한 밉 레벨을 선택한다.
                float2 uvDx = ddx(tileUV);
                float2 uvDy = ddy(tileUV);
                if (all(firstLayers == firstLayers.x))
                    return SampleBiome(firstLayers.x, input.layerCounts.x, tileUV, uvDx, uvDy);

                float2 cell = saturate(input.cellUV);
                float u = cell.x;
                float v = cell.y;
                float4 cornerWeights = float4((1.0 - u) * (1.0 - v), u * (1.0 - v), u * v, (1.0 - u) * v);

                // 대각선 배치의 중앙은 Table에서 먼저 오는 바이옴이 잇는다. 네 변의 기여율은 그대로다.
                bool diagonal = firstLayers.x == firstLayers.z && firstLayers.y == firstLayers.w &&
                    firstLayers.x != firstLayers.y;
                int connectedLayer = diagonal ? min(firstLayers.x, firstLayers.y) : -1;
                float centerBias = 8.0 * u * (1.0 - u) * v * (1.0 - v);
                float4 color = 0.0;
                float totalWeight = 0.0;
                int4 corners = int4(0, 1, 2, 3);
                [unroll]
                for (int corner = 0; corner < 4; corner++)
                {
                    int firstLayer = firstLayers[corner];
                    bool4 sameBiome = firstLayers == firstLayer;
                    if (any(sameBiome & (corners < corner)))
                        continue;

                    float weight = dot((float4)sameBiome, cornerWeights);
                    if (weight <= 0.0)
                        continue;
                    if (firstLayer == connectedLayer)
                        weight *= 1.0 + centerBias;

                    // 해당 위치의 바이옴 비율만 조절해 경계와 교차부에 월드 노이즈를 반영한다.
                    float noise = WorldNoise(input.worldXY * 1.65, _WorldSeed ^ ((uint)firstLayer + 0x6D2B79F5u));
                    weight *= weight;
                    weight = weight * weight * (0.5 + noise);
                    color += weight * SampleBiome(firstLayer, input.layerCounts[corner], tileUV, uvDx, uvDy);
                    totalWeight += weight;
                }

                return color / totalWeight;
            }
            ENDHLSL
        }
    }
}
