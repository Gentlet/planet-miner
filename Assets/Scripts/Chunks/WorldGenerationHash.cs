/// <summary>바이옴과 광물의 입력을 조합한 뒤 비트를 섞어 0이 아닌 난수 시드로 만든다.</summary>
internal static class WorldGenerationHash
{
    public static uint Mix(uint hash)
    {
        hash ^= hash >> 16;
        hash *= 0x7FEB352Du;
        hash ^= hash >> 15;
        hash *= 0x846CA68Bu;
        hash ^= hash >> 16;
        return hash == 0 ? 1u : hash;
    }
}
