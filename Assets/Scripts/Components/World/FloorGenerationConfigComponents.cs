using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

/// <summary>저장 헤더에 쓰는 고정 번호다. 기존 월드의 미방문 청크도 같은 생성 규칙을 따른다.</summary>
public enum WorldGeneratorVersionEnum
{
    None = 0,
    Grid = 1,
    Natural = 2,
    Count
}

/// <summary>새 월드의 기본값과 초기화 및 저장 헤더에서 허용하는 생성 버전을 함께 관리한다.</summary>
internal static class WorldGeneratorVersions
{
    public const WorldGeneratorVersionEnum Current = WorldGeneratorVersionEnum.Natural;

    public static bool IsSupported(WorldGeneratorVersionEnum version) =>
        version >= WorldGeneratorVersionEnum.Grid && version <= Current;
}

/// <summary>
/// 역할·목적: 바닥 바이옴 경계·전이 폭·잡음·변형 선택의 공통 파라미터다. ResourceGenerationSettings.WorldSeed를 공유한다.
/// 부착 엔티티: 자원 설정과 동일한 World 설정 엔티티다.
/// 생성: WorldGenerationConfigLoadSystem(Initialization)이 WorldGenerationConfigLoader로 자원 설정과 함께 게시한다.
/// 이용: FloorBiomeSampler가 제품 바닥의 월드 꼭짓점과 진단 미리보기의 셀에 필요한 바이옴을 계산한다.
/// 제거: 샘플링으로 소비하지 않고 설정 엔티티/World 종료 시 함께 사라진다. TransitionVariantCount는 변형 버퍼 앞쪽 전이 전용 항목 수다.
/// </summary>
public struct FloorGenerationSettings : IComponentData
{
    // 바이옴, 광물과 호수 생성에 함께 쓴다. GameWorldRestore는 첫 청크 조회 전 시드와 이 값을 함께 복원한다.
    public WorldGeneratorVersionEnum GeneratorVersion;
    public int BiomeRegionSizeInChunks;
    public int TransitionWidthInChunks;
    public float BoundaryNoiseScaleInCells;
    public float BoundaryNoiseAmplitudeInCells;
    public float NearBiomePreferenceExponent;
    public int TransitionVariantCount;
    public FloorBiomeCornerTiles CornerTiles;
}

/// <summary>
/// 기존 설정에서 지정한 두 바이옴의 경계 Sprite 구간이다. 로더는 혼합 조합 1~14의 순서로 게시한다.
/// VariantStart가 0이면 이 구간이 없다. 제품 렌더러의 경계는 월드 꼭짓점의 공통 마스크로 계산한다.
/// </summary>
public struct FloorBiomeCornerTiles
{
    public const int AllGrassMask = 15;
    public const int MixedTileCount = AllGrassMask - 1;

    public int GrassBiomeIndex;
    public int DirtBiomeIndex;
    public int VariantStart;

    public readonly bool IsConfigured => VariantStart != 0;
}

/// <summary>
/// 역할·목적: 바이옴 식별자·선택 가중치와 FloorVariantElement 안의 연속 변형 구간을 정의한다.
/// 부착 엔티티: FloorGenerationSettings가 있는 World 설정 엔티티의 버퍼다.
/// 생성: WorldGenerationConfigLoadSystem(Initialization)이 WorldGenerationConfigLoader로 구간 시작/개수를 확정하여 게시한다.
/// 이용: FloorBiomeSampler가 가중치로 바이옴과 해당 변형 구간을 선택한다.
/// 제거: 샘플링으로 항목을 소비하지 않는다. 버퍼는 설정 엔티티/World 수명을 따른다.
/// </summary>
public struct FloorBiomeElement : IBufferElementData
{
    public int Id;
    public float SelectionWeight;
    public int VariantStart;
    public int VariantCount;
}

/// <summary>
/// 역할·목적: 바닥 스프라이트 Resources 경로와 구간 안의 선택 가중치를 저장한다.
/// 부착 엔티티: FloorGenerationSettings/FloorBiomeElement가 있는 World 설정 엔티티의 버퍼다.
/// 생성: WorldGenerationConfigLoadSystem(Initialization)이 셀 단위 전이, 바이옴별 변형, 꼭짓점 경계 순으로 게시한다.
/// 이용: FloorBiomeSampler는 미리보기의 가중 변형을 고르고 FloorBiomeTextures는 바이옴별 구간을 텍스처 배열로 구성한다.
/// 제거: 샘플링으로 항목을 소비하지 않는다. 버퍼는 설정 엔티티/World 수명을 따른다.
/// </summary>
public struct FloorVariantElement : IBufferElementData
{
    public FixedString128Bytes SpriteResourcePath;
    // 0은 Resources의 Sprite, 양수는 같은 World가 보관한 외부 바닥 PNG의 1부터 시작하는 번호다.
    public int PackTextureIndex;
    public float Weight;
}
