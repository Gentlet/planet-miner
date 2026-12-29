Shader "Planet Miner/Floor Biome"
{
    Properties
    {
        [NoScaleOffset] _FloorTiles("Floor tiles", 2DArray) = "" {}
        [NoScaleOffset] _VariantIntervals("Variant intervals", 2D) = "black" {}
        [NoScaleOffset] _GrasslandDetail("Grassland", 2D) = "white" {}
        [NoScaleOffset] _OchreDetail("Sand", 2D) = "white" {}
        [NoScaleOffset] _RedMesaDetail("Red clay", 2D) = "white" {}
        [HideInInspector] _DetailLayers("Detail layer starts", Vector) = (-1,-1,-1,-1)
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
            #include "TerrainNoise.hlsl"

            TEXTURE2D_ARRAY(_FloorTiles);
            SAMPLER(sampler_FloorTiles);
            TEXTURE2D(_VariantIntervals);
            // 세 지면 그림은 같은 Clamp/Trilinear 임포트 설정으로 샘플러를 공유한다.
            TEXTURE2D(_GrasslandDetail);
            SAMPLER(sampler_GrasslandDetail);
            TEXTURE2D(_OchreDetail);
            TEXTURE2D(_RedMesaDetail);

            CBUFFER_START(UnityPerMaterial)
                float4 _DetailLayers;
                uint _WorldSeed;
            CBUFFER_END

            struct Attributes
            {
                float3 positionOS : POSITION;
                float2 cellUV : TEXCOORD0;
                float4 firstLayers : TEXCOORD1;
                float4 layerCounts : TEXCOORD2;
                float4 cornerDistances : COLOR;
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float2 cellUV : TEXCOORD0;
                float2 worldXY : TEXCOORD1;
                nointerpolation int4 firstLayers : TEXCOORD2;
                nointerpolation int4 layerCounts : TEXCOORD3;
                nointerpolation float4 cornerDistances : TEXCOORD4;
                float2 tileVariation : TEXCOORD5;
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
                output.cornerDistances = input.cornerDistances;
                // 무늬와 명암의 변화는 같은 월드 꼭짓점에서 일치시킨다. 경계의 잔결은 픽셀마다 계산한다.
                output.tileVariation = WorldNoise(positionWS.xy * 0.49, _WorldSeed ^ 0x12BA462Bu);
                return output;
            }

            float2 BoundaryUV(float2 cellUV, float2 world, float pixelSize)
            {
                // 월드에 고정한 굴곡과 잔결을 겹치고 축소할 때 픽셀보다 작은 무늬를 줄인다.
                float2 p = mul(float2x2(0.8, -0.6, 0.6, 0.8), world);
                const float3 frequencies = float3(2.7, 9.5, 32.0);
                float3 detail = 1.0 - smoothstep(0.35, 1.0, pixelSize * frequencies);
                float2 offset = WorldNoise(p * 0.77, _WorldSeed) * 1.9
                    + WorldNoise(world * frequencies.x, _WorldSeed ^ 0x68E31DA4u) * (1.4 * detail.x)
                    + WorldNoise(p * frequencies.y, _WorldSeed ^ 0x1B56C4E9u) * (1.05 * detail.y)
                    + WorldNoise(world * frequencies.z, _WorldSeed ^ 0x6D2B79F5u) * (0.73 * detail.z);
                // 축 양끝의 가중치 비율만 바꿔 셀 변에서 0과 1을 보존한다.
                float2 shifted = cellUV * exp2(offset);
                return shifted / (shifted + (1.0 - cellUV));
            }

            float4 ReadTile(int layer, float2 uv, float2 uvDx, float2 uvDy)
            {
                return SAMPLE_TEXTURE2D_ARRAY_GRAD(_FloorTiles, sampler_FloorTiles, uv, layer, uvDx, uvDy);
            }

            int SelectPatchLayer(int2 patch, int firstLayer, int lastLayer)
            {
                uint hash = HashLattice(patch, _WorldSeed ^ ((uint)firstLayer * 0x9E3779B9u));
                float selection = (hash >> 8u) * (1.0 / 16777216.0);
                int layer = firstLayer;
                for (; layer < lastLayer; layer++)
                {
                    if (selection < LOAD_TEXTURE2D(_VariantIntervals, int2(layer, 0)).r)
                        break;
                }
                return layer;
            }

            static const float DetailPatchSize = 5.0;

            float4 SamplePatch(int2 patch, int firstLayer, int lastLayer, float2 uv, float2 uvDx, float2 uvDy)
            {
                int layer = SelectPatchLayer(patch, firstLayer, lastLayer);
                float4 tile = ReadTile(layer, uv, uvDx, uvDy);
                bool3 detail = firstLayer == (int3)_DetailLayers.xyz;
                if (!any(detail)) return tile;

                // 한 패치에 그림 일부를 골라 좌우 방향과 시작점을 바꾼다. 겹치는 구간도 그림 안쪽만 읽는다.
                float2 variation = LatticeOffset(patch, _WorldSeed ^ 0x752985F7u);
                float2 scale = float2(variation.y < 0.0 ? -0.54 : 0.54, 0.54);
                float2 detailUV = 0.5 + (uv / DetailPatchSize - patch) * scale + variation * 0.12;
                float2 dx = uvDx * scale / DetailPatchSize;
                float2 dy = uvDy * scale / DetailPatchSize;
                float3 painted;
                if (detail.x)
                    painted = SAMPLE_TEXTURE2D_GRAD(_GrasslandDetail, sampler_GrasslandDetail, detailUV, dx, dy).rgb;
                else if (detail.y)
                    painted = SAMPLE_TEXTURE2D_GRAD(_OchreDetail, sampler_GrasslandDetail, detailUV, dx, dy).rgb;
                else
                    painted = SAMPLE_TEXTURE2D_GRAD(_RedMesaDetail, sampler_GrasslandDetail, detailUV, dx, dy).rgb;
                // 풀의 건조한 부분과 푸른 부분, 퇴적층의 밝기 차이를 패치 단위로 준다.
                float3 grade = detail.x ? float3(0.87, 1.12, 1.45) + variation.x * float3(0.13, 0.05, -0.12)
                    : (detail.y ? float3(0.94, 1.03, 1.10) : float3(0.96, 1.08, 1.26)) * (1.0 + 0.09 * variation.y);
                tile.rgb = lerp(tile.rgb, painted * grade, 0.83);
                return tile;
            }

            float4 SamplePatchRow(int2 patch, float blendX, int firstLayer, int lastLayer,
                float2 uv, float2 uvDx, float2 uvDy)
            {
                float4 color = SamplePatch(patch, firstLayer, lastLayer, uv, uvDx, uvDy);
                if (blendX > 0.0)
                {
                    float4 right = SamplePatch(patch + int2(1, 0), firstLayer, lastLayer, uv, uvDx, uvDy);
                    color = lerp(color, right, blendX);
                }
                return color;
            }

            float4 SampleBiome(int firstLayer, int layerCount, float2 uv, float2 uvDx, float2 uvDy)
            {
                float4 color;
                bool hasDetail = any(firstLayer == (int3)_DetailLayers.xyz);
                if (layerCount == 1 && !hasDetail)
                {
                    color = ReadTile(firstLayer, uv, uvDx, uvDy);
                }
                else
                {
                    // 각 월드 영역은 Table 가중치로 한 변형을 고른다. 영역 사이에서만 이웃 변형과 섞는다.
                    float2 patchPosition = uv / (hasDetail ? DetailPatchSize : 2.0);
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
                // 무늬를 격자와 비스듬히 놓되 정점별 변위가 삼각형마다 다른 밉 레벨을 만들지 않게 한다.
                float2 baseUV = mul(float2x2(0.74, 0.12, -0.12, 0.74), input.worldXY);
                float2 tileUV = baseUV + input.tileVariation * 0.21;
                float brightness = 1.0 + dot(input.tileVariation, float2(0.08, 0.05));
                float4 tone = float4(brightness.xxx, 1.0);
                float2 uvDx = ddx(baseUV);
                float2 uvDy = ddy(baseUV);
                float pixelSize = max(length(ddx(input.cellUV)), length(ddy(input.cellUV)));
                if (all(firstLayers == firstLayers.x))
                    return tone * SampleBiome(firstLayers.x, input.layerCounts.x, tileUV, uvDx, uvDy);

                // 대각선 배치의 중앙은 Table에서 먼저 오는 바이옴이 잇는다. 변에서는 공유 꼭짓점 둘만 기여한다.
                bool diagonal = firstLayers.x == firstLayers.z && firstLayers.y == firstLayers.w &&
                    firstLayers.x != firstLayers.y;
                float2 cellUV = saturate(input.cellUV);
                float2 centerWeight = 4.0 * cellUV * (1.0 - cellUV);
                float diagonalCenterMask = diagonal ? centerWeight.x * centerWeight.y : 0.0;
                float2 warpedUV = lerp(BoundaryUV(cellUV, input.worldXY, pixelSize), cellUV, diagonalCenterMask);
                float u = warpedUV.x;
                float v = warpedUV.y;
                float4 cornerWeights = float4((1.0 - u) * (1.0 - v), u * (1.0 - v), u * v, (1.0 - u) * v);
                // 영역 안쪽 꼭짓점에 더 큰 비중을 주되 경계 위의 꼭짓점도 자신의 바이옴을 유지한다.
                float4 distanceWeights = lerp(0.12, 0.88, input.cornerDistances);
                cornerWeights *= lerp(distanceWeights, 0.5, diagonalCenterMask);

                int connectedLayer = diagonal ? min(firstLayers.x, firstLayers.y) : -1;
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
                        weight *= 1.0 + 0.5 * diagonalCenterMask;

                    weight *= weight * weight;
                    color += weight * SampleBiome(firstLayer, input.layerCounts[corner], tileUV, uvDx, uvDy);
                    totalWeight += weight;
                }

                return tone * color / totalWeight;
            }
            ENDHLSL
        }
    }
}
