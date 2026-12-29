# ECS 원본, 요청과 공유 인덱스

## 원본과 요청

- `GridPosition.Value`가 실제 격자 좌표다. 건물과 현장은 좌하단을 사용한다. `LocalTransform`은 표현용이다. `BuildingFootprint.Size`는 설정의 원본 크기다. 공통 점유 Reader는 `Direction`이 있으면 방향을 적용하고, 없으면 원본 크기를 쓴다. 모든 건물과 현장을 찾는 쿼리는 `Direction`을 필수로 요구하지 않는다. [건설](../Systems/Construction.md)
- 상태는 원본, Decision은 현재 계획, Request는 처리 의도, Result는 소비자가 읽는 적용 결과다. 존재와 enable을 구분한다. `IgnoreComponentEnabledState`는 실제 조회 범위를 검토한다.
- 일회성 요청은 성공/최종 거부/명시적 Pending 인계에 소비한다. 접수와 중복 단위는 Producer API를 따른다. 소비자가 결과 엔티티를 삭제하는 형태에서는 요청 컴포넌트 제거와 결과 기록을 함께 한다. Enableable 요청은 비활성화하며 임시 버퍼는 지정 소비자가 정리한다.
- ECB 기록은 실제 Playback 뒤 보인다. Deferred Entity는 같은 ECB의 기록에서만 remap한다. 구조 변경 전후 `DynamicBuffer`를 보관하지 말고 필요한 값을 복사하거나 다시 가져온다. [공개 경계](Simulation.md)
- `ISystem.OnUpdate`는 `SystemAPI.Get*Lookup` 캐시를 쓴다. 일반 유틸리티가 받는 Lookup은 호출 시스템이 생성/보관하고 사용 전 `Update(ref state)` 한다. RO/RW, JobHandle, Fence 등록은 별도다.

[자동 수집](../Systems/ItemLogistics.md#바닥-수집)의 범위/조건/행동은 건물 생성과 복원에서 `BuildingBehavior` 값으로 구성한다. 후보 버퍼와 결정은 해당 건물 수명 안에서 생성하며 영속 재고가 아니다. 탐색 Job은 품목/벨트 인덱스의 Fence에 Reader로 등록하고 드론 보호 목록은 탐색이 끝난 뒤 해제한다.

### 확장팩의 설정과 상태

- 레시피의 재료/촉매, 주산물/부산물과 착수 조건 구간은 [제작 레지스트리](../Systems/Production.md)에 속한다. 건물의 [유체 포트](../Systems/Fluids.md)와 접점 순번은 다르다. 포트는 설정에서 재구성하고 접점 순번은 현재 월드의 연결 기록으로 다룬다.
- [목표](../Systems/ModGoals.md)의 `ModGoalBoard` 소유자에 완료/납품 누계 버퍼가 있다. `ModGoalRequest`는 접수 의도, `ModGoalPlan`과 `ModGoalDebit`은 이번 처리에만 쓰는 계획이다. 주 시설 일반 슬롯의 실물과 정산한 누계만 [완료 틱 캡처](../Systems/SaveLoad.md)에 들어간다.
- `PowerSupplyResult.StartSupplyRatio`는 착수 비교에만 사용한다. 진행이나 소비를 계산할 때는 작업에 확정된 `AllocatedEnergy`와 망의 실제 `SupplyRatio`를 확인한다. [전력](../Systems/Power.md#착수-하한과-실제-공급)

## 인덱스와 Job

`Assets/Scripts/Systems/Synchronization`의 `BeltSpatialSyncSystem`, `BuildingSpatialSyncSystem`, `ItemSpatialSyncSystem`, `ResourceSpatialSyncSystem`, `PowerGridConnectionSyncSystem`, `DroneStationSpatialSyncSystem`이 각 맵과 Fence의 수명 소유자다. 공개 ECS가 원본이며 현재 구조 변경은 마지막 Synchronization 전까지 인덱스에 즉시 반영되지 않는다.

| 접근 | 의존성 |
| --- | --- |
| 생성/해제 | 소유자가 Persistent 맵과 Fence를 같은 singleton에 게시. 종료는 Fence 완료 뒤 생성된 맵 Dispose |
| Reader Job | `state.Dependency`와 `GetReaderDependency()` 결합 → `AddReader(handle)`와 시스템 의존성에 등록 |
| Writer Job | `GetWriterDependency()`의 이전 Writer/Reader와 시스템 의존성 결합 → `SetWriter(handle)`와 시스템 의존성에 등록 |
| 메인 스레드 조회 | 마지막 Writer 완료 |
| Clear/재할당/Dispose 등 직접 쓰기 | `State.Complete()`로 Writer와 모든 Reader 완료 후 추적 초기화 |
| managed ECB를 쓰는 Job | ECB 소유자의 `AddJobHandleForProducer(handle)` 별도 등록 |

- `BuildingSpatialSyncSystem`은 같은 소유자의 `InactiveBuildingFootprint` 버퍼에 비활성 일반 건물/현장의 원점과 회전 크기, 현장 여부를 별도로 복사한다. 물류용 맵에서는 이 대상을 제외하고 비활성 지하 끝점을 포함한다. 재사용 판단은 양쪽의 원본을 확인한다. 재구축 시 맵에 게시할 대상이 0개여도 버퍼를 갱신한다. 버퍼의 Writer는 Synchronization의 메인 스레드다. 재사용 검사에서 원본 쓰기가 진행 중이면 재구축으로 넘어간다. 이때 비활성 점유와 맵 용량을 위한 면적 조회는 원본 Writer를 기다릴 수 있다. [배치](../Systems/Construction.md#배치)와 [수원 생성](../Systems/World.md) Reader는 직접 읽는 동안만 참조하고 맵은 기존 Fence로 대기한다.
- Synchronization은 인덱스를 갱신할 때 원본 0개도 Clear한다. 자원과 건물 인덱스는 최초 게시 이후에 재사용할 수 있다. 자원 인덱스는 구성 또는 위치 변경이 감지되지 않으면 기존 Map과 Fence를 유지한다. 건물 인덱스는 점유에 영향을 주는 구성, 위치, 크기, 방향, 건물 ID의 변경이 감지되지 않고 원본 Writer가 완료됐을 때 기존 게시를 유지한다. `SetWriter`는 Reader 추적을 비우므로 선행 Reader를 먼저 의존성에 넣는다. `NativeContainerFence`는 값 타입이므로 `ref ...ValueRW.State`로 쓰거나 수정한 전체 컴포넌트를 다시 게시한다.
- `GeneratedChunkTracker`는 `ChunkLoadCommandSystem` 소유의 메인 스레드 생성 수명 자료다. 별도 Fence 없이 청크 접수/완료를 추적한다. [청크](../Systems/World.md)
- 불변식 검사는 `WorldInvariantValidationSystem`이 마지막에 수행한다. 개발 빌드의 진단이며 원본 수정/보상 수단이나 전체 도메인의 안전 보증이 아니다.
- Unity 에디터의 `Tools > Planet Miner > World Entities`에서 **월드 정합성 검사 ON/OFF**를 누르면 Play Mode의 활성 World에서 다음 틱부터 검사 여부가 바뀐다. 기본값은 ON이다. 선택은 에디터를 닫을 때까지 유지되며 활성 World가 교체되면 새 World에도 적용된다. [불러오기](../Systems/SaveLoad.md)의 후보 World는 활성화 전에 검사한다.
