#ifndef PLANET_MINER_TERRAIN_NOISE
#define PLANET_MINER_TERRAIN_NOISE

uint HashLattice(int2 coordinate, uint seed)
{
    uint row = asuint(coordinate.y) * 0x85EBCA6Bu;
    uint hash = asuint(coordinate.x) * 0x9E3779B9u ^ ((row << 16u) | (row >> 16u)) ^ seed;
    hash = (hash ^ (hash >> 16u)) * 0x7FEB352Du;
    hash = (hash ^ (hash >> 15u)) * 0x846CA68Bu;
    return hash ^ (hash >> 16u);
}

float2 LatticeOffset(int2 coordinate, uint seed)
{
    uint hash = HashLattice(coordinate, seed);
    return float2(hash & 65535u, hash >> 16u) * (2.0 / 65535.0) - 1.0;
}

float2 WorldNoise(float2 position, uint seed)
{
    int2 lowerLeft = (int2)floor(position);
    float2 offset = frac(position);
    float2 blend = offset * offset * (3.0 - 2.0 * offset);
    float2 bottom = lerp(LatticeOffset(lowerLeft, seed), LatticeOffset(lowerLeft + int2(1, 0), seed), blend.x);
    float2 top = lerp(LatticeOffset(lowerLeft + int2(0, 1), seed),
        LatticeOffset(lowerLeft + int2(1, 1), seed), blend.x);
    return lerp(bottom, top, blend.y);
}

#endif
