using System;
using System.Collections.Generic;
using Unity.Entities;
using UnityEngine;

/// <summary>기본 Sprite와 팩 PNG에서 만든 바닥 텍스처 배열과 머티리얼을 소유한다. 준비가 실패한 인스턴스도 호출자가 해제한다.</summary>
internal sealed class FloorBiomeTextures : IDisposable
{
    private const int TextureSize = 128;
    private static readonly int TilesProperty = Shader.PropertyToID("_FloorTiles");
    private static readonly int IntervalsProperty = Shader.PropertyToID("_VariantIntervals");
    private static readonly int WorldSeedProperty = Shader.PropertyToID("_WorldSeed");
    private static readonly int DetailLayersProperty = Shader.PropertyToID("_DetailLayers");

    private readonly List<(int FirstLayer, int LayerCount)> _biomeLayers = new();
    private Texture2DArray _tiles;
    private Texture2D _variantIntervals;

    public Material Material { get; private set; }

    public (int FirstLayer, int LayerCount) GetLayers(int biomeIndex) => _biomeLayers[biomeIndex];

    public bool TryPrepare(Material template, uint seed, DynamicBuffer<FloorBiomeElement> biomes,
        DynamicBuffer<FloorVariantElement> variants, out string error, PackVisuals visuals = null)
    {
        if (template == null)
        {
            error = "바닥 머티리얼이 지정되지 않았습니다.";
            return false;
        }
        if (!template.HasProperty(TilesProperty) || !template.HasProperty(IntervalsProperty) ||
            !template.shader.isSupported || !SystemInfo.supports2DArrayTextures ||
            !SystemInfo.SupportsTextureFormat(TextureFormat.RFloat))
        {
            error = "공통 경계 바닥 머티리얼 또는 텍스처 형식을 사용할 수 없습니다.";
            return false;
        }

        var sources = new List<(Texture2D Texture, Rect PixelRect)>();
        var intervals = new List<float>();
        // 기본 바이옴의 호환 ID로 연결한다. 변형 개수가 달라져도 팩의 첫 레이어에 기본 그림이 섞이지 않는다.
        var detailLayers = new Vector4(-1, -1, -1, -1);
        foreach (FloorBiomeElement biome in biomes)
        {
            int firstLayer = sources.Count;
            switch (biome.Id)
            {
                case BuiltInBiomeIds.Grass when template.GetTexture("_GrasslandDetail") != null:
                    detailLayers.x = firstLayer;
                    break;
                case BuiltInBiomeIds.Sand when template.GetTexture("_OchreDetail") != null:
                    detailLayers.y = firstLayer;
                    break;
                case BuiltInBiomeIds.RedDirt when template.GetTexture("_RedMesaDetail") != null:
                    detailLayers.z = firstLayer;
                    break;
            }
            double totalWeight = 0;
            for (int index = 0; index < biome.VariantCount; index++)
            {
                var variant = variants[biome.VariantStart + index];
                if (variant.PackTextureIndex > 0)
                {
                    var image = visuals?.FloorTexture(variant.PackTextureIndex);
                    if (image == null)
                    {
                        error = $"바닥 PNG가 현재 World에 없습니다 ({variant.PackTextureIndex}).";
                        return false;
                    }
                    sources.Add((image, new Rect(0, 0, image.width, image.height)));
                    totalWeight += variant.Weight;
                    continue;
                }
                string path = variant.SpriteResourcePath.ToString();
                var sprite = Resources.Load<Sprite>(path);
                if (sprite == null)
                {
                    error = $"바닥 Sprite를 찾을 수 없습니다 ({path}).";
                    return false;
                }
                // Sprite의 rect는 원본 기준이므로 아틀라스에 패킹된 경우에도 원본 텍스처에서 읽는다.
                var texture = sprite.packed ? Resources.Load<Texture2D>(path) : sprite.texture;
                if (texture == null)
                {
                    error = $"바닥 Sprite의 원본 텍스처를 찾을 수 없습니다 ({path}).";
                    return false;
                }
                sources.Add((texture, sprite.rect));
                totalWeight += variant.Weight;
            }
            _biomeLayers.Add((firstLayer, biome.VariantCount));

            double cumulativeWeight = 0;
            for (int index = 0; index < biome.VariantCount; index++)
            {
                cumulativeWeight += variants[biome.VariantStart + index].Weight;
                intervals.Add((float)(cumulativeWeight / totalWeight));
            }
        }

        if (sources.Count > SystemInfo.maxTextureArraySlices || sources.Count > SystemInfo.maxTextureSize)
        {
            error = $"바닥 텍스처 변형 {sources.Count}개가 그래픽 장치의 한도를 초과했습니다.";
            return false;
        }

        _tiles = new Texture2DArray(TextureSize, TextureSize, sources.Count, TextureFormat.RGBA32, true, false)
        {
            name = "Floor Biome Tiles",
            hideFlags = HideFlags.DontSave,
            filterMode = FilterMode.Trilinear,
            wrapMode = TextureWrapMode.Repeat
        };
        CopySprites(sources);
        _tiles.Apply(updateMipmaps: true, makeNoLongerReadable: true);

        _variantIntervals = new Texture2D(sources.Count, 1, TextureFormat.RFloat, false, true)
        {
            name = "Floor Variant Intervals",
            hideFlags = HideFlags.DontSave
        };
        _variantIntervals.SetPixelData(intervals.ToArray(), 0);
        _variantIntervals.Apply(updateMipmaps: false, makeNoLongerReadable: true);

        Material = new Material(template) { name = "Floor Biome Material", hideFlags = HideFlags.DontSave };
        Material.SetTexture(TilesProperty, _tiles);
        Material.SetTexture(IntervalsProperty, _variantIntervals);
        Material.SetInteger(WorldSeedProperty, unchecked((int)seed));
        Material.SetVector(DetailLayersProperty, detailLayers);
        error = null;
        return true;
    }

    private void CopySprites(List<(Texture2D Texture, Rect PixelRect)> sources)
    {
        var previousTarget = RenderTexture.active;
        bool previousSrgbWrite = GL.sRGBWrite;
        var target = RenderTexture.GetTemporary(TextureSize, TextureSize, 0, RenderTextureFormat.ARGB32,
            RenderTextureReadWrite.sRGB);
        Texture2D pixels = null;
        try
        {
            pixels = new Texture2D(TextureSize, TextureSize, TextureFormat.RGBA32, false, false);
            for (int layer = 0; layer < sources.Count; layer++)
            {
                var (texture, rect) = sources[layer];
                Vector2 textureSize = new(texture.width, texture.height);
                // 원본은 읽기 전용 GPU 텍스처여도 된다. 공통 해상도로 한 번만 변환한다.
                GL.sRGBWrite = QualitySettings.activeColorSpace == ColorSpace.Linear;
                Graphics.Blit(texture, target, rect.size / textureSize, rect.position / textureSize);
                RenderTexture.active = target;
                pixels.ReadPixels(new Rect(0, 0, TextureSize, TextureSize), 0, 0, false);
                _tiles.SetPixelData(pixels.GetRawTextureData<Color32>(), 0, layer);
            }
        }
        finally
        {
            RenderTexture.active = previousTarget;
            GL.sRGBWrite = previousSrgbWrite;
            UnityObjectLifecycleUtility.DestroyOwned(pixels);
            RenderTexture.ReleaseTemporary(target);
        }
    }

    public void Dispose()
    {
        UnityObjectLifecycleUtility.DestroyOwned(Material);
        UnityObjectLifecycleUtility.DestroyOwned(_tiles);
        UnityObjectLifecycleUtility.DestroyOwned(_variantIntervals);
        Material = null;
        _tiles = null;
        _variantIntervals = null;
        _biomeLayers.Clear();
    }
}
