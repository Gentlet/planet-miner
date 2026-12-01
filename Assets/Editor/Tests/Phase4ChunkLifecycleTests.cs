using System;
using NUnit.Framework;
using PlanetMiner.Tests;
using Unity.Entities;
using Unity.Mathematics;

/// <summary>
/// 역할·목적: 청크 좌표 변환과 요청/Tracker 수명주기에 대한 NUnit EditMode 회귀 검증.
/// 입력·검사: 음수/양수 좌표와 청크 요청으로 Bootstrap/ChunkLoadCommand의 중복 제거·기생성 처리를 검사한다. 요청 등록과 자원 실물 완료는 구분한다.
/// 수명: EcsWorldTestFixture가 각 사례의 독립 World를 준비하고 종료 시 해제한다.
/// </summary>
public class Phase4ChunkLifecycleTests : EcsWorldTestFixture
{
    [Test]
    public void Test01_ChunkUtility_CoordinateConversions_HandleNegativeAndPositiveCoordinates()
    {
        // 1. 양수 영역 변환 검증
        int2 cellZero = new int2(0, 0);
        Assert.AreEqual(new int2(0, 0), ChunkUtility.ToChunkPosition(cellZero));
        Assert.AreEqual(new int2(0, 0), ChunkUtility.ToLocalCell(cellZero));
        Assert.AreEqual(0, ChunkUtility.ToCellIndex(new int2(0, 0)));

        int2 cellChunkEdge = new int2(15, 15);
        Assert.AreEqual(new int2(0, 0), ChunkUtility.ToChunkPosition(cellChunkEdge));
        Assert.AreEqual(new int2(15, 15), ChunkUtility.ToLocalCell(cellChunkEdge));
        Assert.AreEqual(255, ChunkUtility.ToCellIndex(new int2(15, 15)));

        int2 cellNextChunk = new int2(16, 0);
        Assert.AreEqual(new int2(1, 0), ChunkUtility.ToChunkPosition(cellNextChunk));
        Assert.AreEqual(new int2(0, 0), ChunkUtility.ToLocalCell(cellNextChunk));

        // 2. 음수 영역 변환 검증 (FloorDiv 정합성)
        int2 cellNegOne = new int2(-1, -1);
        Assert.AreEqual(new int2(-1, -1), ChunkUtility.ToChunkPosition(cellNegOne));
        Assert.AreEqual(new int2(15, 15), ChunkUtility.ToLocalCell(cellNegOne));
        Assert.AreEqual(255, ChunkUtility.ToCellIndex(ChunkUtility.ToLocalCell(cellNegOne)));

        int2 cellNegChunkOrigin = new int2(-16, -16);
        Assert.AreEqual(new int2(-1, -1), ChunkUtility.ToChunkPosition(cellNegChunkOrigin));
        Assert.AreEqual(new int2(0, 0), ChunkUtility.ToLocalCell(cellNegChunkOrigin));
        Assert.AreEqual(0, ChunkUtility.ToCellIndex(ChunkUtility.ToLocalCell(cellNegChunkOrigin)));

        int2 cellNegFurther = new int2(-17, -1);
        Assert.AreEqual(new int2(-2, -1), ChunkUtility.ToChunkPosition(cellNegFurther));
        Assert.AreEqual(new int2(15, 15), ChunkUtility.ToLocalCell(cellNegFurther));

        // 3. 청크 바운드(타일 경계) 검증
        ChunkUtility.GetChunkBounds(new int2(-1, -1), out int2 minCell, out int2 maxCell);
        Assert.AreEqual(new int2(-16, -16), minCell);
        Assert.AreEqual(new int2(-1, -1), maxCell);

        ChunkUtility.GetChunkBounds(new int2(0, 0), out minCell, out maxCell);
        Assert.AreEqual(new int2(0, 0), minCell);
        Assert.AreEqual(new int2(15, 15), maxCell);
    }

    [Test]
    public void ChunkCoordinates_IntegerExtremes_PreserveMixedAxisBoundsAndLocalCells()
    {
        var cases = new[]
        {
            (Cell: new int2(int.MinValue, int.MaxValue),
                Chunk: new int2(-134217728, 134217727), Local: new int2(0, 15),
                Min: new int2(int.MinValue, 2147483632), Max: new int2(-2147483633, int.MaxValue), Index: 240),
            (Cell: new int2(int.MaxValue, int.MinValue),
                Chunk: new int2(134217727, -134217728), Local: new int2(15, 0),
                Min: new int2(2147483632, int.MinValue), Max: new int2(int.MaxValue, -2147483633), Index: 15)
        };

        // 16x16 격자의 지원 끝값을 독립 상수로 지정해 곱셈/내림 오류를 기대값과 공유하지 않는다.
        foreach (var sample in cases)
        {
            Assert.AreEqual(sample.Chunk, ChunkUtility.ToChunkPosition(sample.Cell), sample.Cell.ToString());
            Assert.AreEqual(sample.Local, ChunkUtility.ToLocalCell(sample.Cell), sample.Cell.ToString());
            Assert.AreEqual(sample.Index, ChunkUtility.ToCellIndex(sample.Local), sample.Cell.ToString());
            Assert.IsTrue(ChunkUtility.IsChunkCoordinateRepresentable(sample.Chunk));
            ChunkUtility.GetChunkBounds(sample.Chunk, out int2 minCell, out int2 maxCell);
            Assert.AreEqual(sample.Min, minCell, sample.Cell.ToString());
            Assert.AreEqual(sample.Max, maxCell, sample.Cell.ToString());
            Assert.IsTrue(ChunkUtility.IsInsideChunk(sample.Cell, sample.Chunk));
        }
    }

    [TestCase(-134217729, 0)]
    [TestCase(134217728, 0)]
    [TestCase(0, -134217729)]
    [TestCase(0, 134217728)]
    public void ChunkBounds_OneChunkOutsideSupportedCellRange_RejectsWithoutWrapping(int x, int y)
    {
        int2 chunk = new int2(x, y);
        Assert.IsFalse(ChunkUtility.IsChunkCoordinateRepresentable(chunk));
        var error = Assert.Throws<ArgumentOutOfRangeException>(() =>
            ChunkUtility.GetChunkBounds(chunk, out _, out _));
        Assert.AreEqual("chunkCoord", error.ParamName);
    }

    [Test]
    public void Test04_ChunkLoadCommandSystem_DeduplicatesPendingChunksWithoutCompletingThem()
    {
        // 요청 중복 제거와 생성 완료는 다른 상태다. Command만으로 청크가 완성된 것으로 해석하지 않는다.
        var loadSystem = _world.GetOrCreateSystem(typeof(ChunkLoadCommandSystem));

        // 요청 큐에 중복 좌표 포함 3건 인큐
        Entity queueEntity = _entityManager.CreateEntity(typeof(ChunkLoadRequestQueue));
        var requestBuffer = _entityManager.AddBuffer<ChunkLoadRequestElement>(queueEntity);
        requestBuffer.Add(new ChunkLoadRequestElement(new int2(0, 0)));
        requestBuffer.Add(new ChunkLoadRequestElement(new int2(1, 0)));
        requestBuffer.Add(new ChunkLoadRequestElement(new int2(0, 0))); // 중복 요청

        loadSystem.Update(_world.Unmanaged);

        // 중복 제거되어 2개만 등록되었는지 확인
        Entity trackerEntity = _entityManager.CreateEntityQuery(typeof(GeneratedChunkTracker)).GetSingletonEntity();
        var tracker = _entityManager.GetComponentData<GeneratedChunkTracker>(trackerEntity);
        Assert.AreEqual(0, tracker.Map.Count());
        Assert.AreEqual(2, tracker.Pending.Count());
        Assert.IsTrue(tracker.Pending.Contains(new int2(0, 0)));
        Assert.IsTrue(tracker.Pending.Contains(new int2(1, 0)));

        // 신규 전달 버퍼(GeneratedChunkReadyElement)에 2개만 기록되었는지 확인
        var readyBuffer = _entityManager.GetBuffer<GeneratedChunkReadyElement>(trackerEntity);
        Assert.AreEqual(2, readyBuffer.Length);

        // Consume-on-Apply: 요청 버퍼는 비워졌는지 확인
        Assert.IsTrue(requestBuffer.IsEmpty);
        requestBuffer.Add(new ChunkLoadRequestElement(new int2(0, 0)));
        loadSystem.Update(_world.Unmanaged);
        Assert.AreEqual(2, readyBuffer.Length, "대기 중 재요청은 합쳐야 한다.");
        Assert.AreEqual(0, tracker.Map.Count());
    }

    [Test]
    public void Test05_ChunkLoadCommandSystem_AlreadyGeneratedChunk_IsQuietlyDropped()
    {
        var loadSystem = _world.GetOrCreateSystem(typeof(ChunkLoadCommandSystem));

        Entity trackerEntity = _entityManager.CreateEntityQuery(typeof(GeneratedChunkTracker)).GetSingletonEntity();
        var tracker = _entityManager.GetComponentData<GeneratedChunkTracker>(trackerEntity);
        tracker.Map.Add(new int2(5, 5)); // 이미 생성 완료된 청크 시뮬레이션

        Entity queueEntity = _entityManager.CreateEntity(typeof(ChunkLoadRequestQueue));
        var requestBuffer = _entityManager.AddBuffer<ChunkLoadRequestElement>(queueEntity);
        requestBuffer.Add(new ChunkLoadRequestElement(new int2(5, 5))); // 재요청

        loadSystem.Update(_world.Unmanaged);

        // 이미 생성된 청크는 무시되므로 readyBuffer는 비어있어야 함
        var readyBuffer = _entityManager.GetBuffer<GeneratedChunkReadyElement>(trackerEntity);
        Assert.AreEqual(0, readyBuffer.Length);

        // 요청 버퍼는 정상적으로 비워져야 함 (Consume)
        Assert.IsTrue(requestBuffer.IsEmpty);
    }

    [Test]
    public void Test06_FullPipeline_BootstrapToChunkLoad_RegistersInitialChunks()
    {
        // 1. 설정 등록
        Entity settingsEntity = _entityManager.CreateEntity(typeof(ResourceGenerationSettings));
        _entityManager.SetComponentData(settingsEntity, new ResourceGenerationSettings(worldSeed: 1, initialChunkSize: 3));

        // 2. 부트스트랩 시스템 실행 (요청 인큐)
        var bootstrapSystem = _world.GetOrCreateSystem(typeof(InitialChunkLoadBootstrapSystem));
        bootstrapSystem.Update(_world.Unmanaged);

        // 3. 로드 시스템 실행 (요청 소비 및 청크 등록)
        var loadSystem = _world.GetOrCreateSystem(typeof(ChunkLoadCommandSystem));
        loadSystem.Update(_world.Unmanaged);

        Entity trackerEntity = _entityManager.CreateEntityQuery(typeof(GeneratedChunkTracker)).GetSingletonEntity();
        var tracker = _entityManager.GetComponentData<GeneratedChunkTracker>(trackerEntity);
        Assert.AreEqual(0, tracker.Map.Count());
        Assert.AreEqual(9, tracker.Pending.Count(), "초기 청크는 생성 완료가 아니라 대기 상태여야 한다.");

        var readyBuffer = _entityManager.GetBuffer<GeneratedChunkReadyElement>(trackerEntity);
        Assert.AreEqual(9, readyBuffer.Length, "첫 프레임에는 9개 신규 청크가 후속 파이프라인에 전달되어야 함");

        // 4. 소비자가 아직 처리하지 않았으므로 다음 프레임에도 요청을 유지한다.
        loadSystem.Update(_world.Unmanaged);
        Assert.AreEqual(9, readyBuffer.Length);
        Assert.AreEqual(9, tracker.Pending.Count());
        Assert.AreEqual(0, tracker.Map.Count());
    }
}
