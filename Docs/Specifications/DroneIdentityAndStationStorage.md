# 드론 수량 보관과 정박

[아이템 수량 보관 계약](ItemInventory.md)의 정거장 전환을 정의한다.

## 설정과 슬롯 원본

정거장과 주 시설의 총 슬롯 수는 일반/드론 전용/연료 용량의 합이다. 드론 전용은 일반 구간 뒤에 배치하며, 별도 연료함이 있으면 드론 전용 뒤에 배치한다. 수납 드론은 Drone 품목의 수량이며 MaxStack으로 제한한다. 정박 중인 수행자는 슬롯을 점유하지 않고 배터리/배정/화물을 유지한다. 벨트·운반 입고와 귀환 수납은 전용 공간만 사용한다.

## 요청과 공개 경계

Decision은 요청 자격을 작성한다. Reservation은 접수 순으로 전용 수납 슬롯과 출고 재고를 중재한다. Apply는 현재 활동과 공간을 재검사하고 승인 결과, 도킹 관계, 슬롯 수량, 수행자 생성·삭제를 EndSimulation에 함께 기록한다. 자동 출고는 남은 수요와 실행 가능 경로를 확인한다. 출고가 비우는 공간은 동일 예약에서 재사용하지 않는다.

### 자동 요청과 도착 대기

정상 도착의 자동 Dock/Store는 실제 현장 위치와 충전 이동 목적지를 확인한다. 충전/충전 대기 중인 정박 수행자는 배터리와 기존 배정·화물을 보존해 출발할 수 있다. 새 수행자는 다음 틱의 작업 판단부터 참가한다.

## 전환

- ActivateStored는 정거장과 출발 슬롯으로 요청한다. Drone 수량 하나를 차감하고 완충 수행자를 생성한다.
- Activate는 정박 수행자의 정박 관계를 해제한다. 배터리와 화물은 수행자에 남는다.
- Dock은 도착 수행자를 정거장과 연결한다. 보관 슬롯은 사용하지 않는다.
- Store는 완충·무배정·빈 화물·진행 중 행동 없음과 보관 공간을 확인하고, 드론 슬롯 수량을 늘리며 수행자를 삭제한다. 정박 위치와 독립적으로 사용 가능한 전용 슬롯을 선택한다.

정거장 철거의 전원분 슬롯 확보와 결과 정산은 [철거 계약](DroneStationDemolition.md)을 따른다.

## 이전 실물 보관 구조의 검증 기록

2026-10-22 Job 분리 변경은 Unity 컴파일 completed/failed false/errors 없음/compilationFailed false와 Burst 활성/동기 컴파일 설정에서 관련 선택 EditMode 119/119(실패/생략/불확정 0)를 확인했다. Lifecycle 18, 생성 6, 작업 배정 39, 실물 인계 33, 재목표 17, 통합 6이다. 서로 다른 요청 archetype의 180건을 처리해 접수 순서/100건 슬롯 한도/버퍼 순서/EndSimulation 전 원본 보존을 확인했다. 기존 왕복 테스트에 서로 다른 RenderMeshArray를 추가해 데이터/관리형 표시가 Playback 전 보존되고 함께 전환되는 경계도 검사했다.

Job 분리 후 실제 SubScene Baker/제품 설정/공통 생성의 같은 Entity 왕복 probe도 다시 통과했다. Decision/Reservation 사이에 UpdateAndComplete를 두지 않고 의존성을 연결한 직접 실행도 통과했으며 전체 게임 그룹 통합 실행과 구분한다. 이 격리 Baker 결과에는 RenderMeshArray가 없으므로 실제 Baker의 관리형 shared component 교체 증거로 해석하지 않는다. 해당 분기는 위 EditMode의 명시적 shared component 입력으로 검증했다. Task93Jobs v1의 Decision/Reservation/StateApply/경계/guard 독립 5개 역할 검수는 고정 소스 해시에서 지적 없이 완료했다. Play Mode/화면 표시/실제 비행/충전/Player 빌드/성능은 미수행이다.

이전 Task 9.3 구현의 Unity 컴파일과 선택 EditMode 340/340(실패/생략/불확정 0)은 아래 별도 실행 기록이다. 초기 실행에서 기존 fixture의 필수 ItemConfig 부재 3건과 Command 이전 설정 부재로 발생한 Fatal 2건을 보완했다. 기존 필터 거부 검사는 현재의 TargetBuilding 초기화 계약과 일치시켰고 새 Coal 회귀 1건의 기대 로그는 기존 전력 역할 오류에 맞췄다. 실패를 숨기거나 아이템/작업 정리 assertion을 제거하지 않았다.

저장된 실제 V2 SubScene 루트들을 설치된 Entities Baker로 격리 World에 베이킹하고 제품 설정/공통 건물/아이템 생성과 요청 시스템을 실행했다. Ready1/Fatal0, 정거장 총25/전용5, 공통 적재량3, 동일 Entity의 Item→Worker→Item, 활성/아이템 MaterialMeshInfo 교체, 활성 scale0.5, 최종 Owner/숨김/배터리100을 확인했다. 최대 배터리는 제품 DroneConfig 로더의 실제 입력이다. probe는 내부 BakingUtility reflection을 사용하는 검증 도구이며 제품 코드에 추가하지 않는다.

독립 6개 역할의 v1 검수에서 일반 Storage의 기존 공개/사전 등록 용량 검증 누락과 보관 타입의 JSON 정수 형식 검사를 보완했다. Coal 용량은 기존 전력 역할 검사가 이미 거부하므로 중복 검사 없이 재사용한다. 게시 중 예외는 이번 호출이 만든 Entity만 회수하도록 보완했으며 실제 게시 예외를 주입해 재현하지는 않았다. 기존 상태 보존/잘못된 입력은 회귀로, 예외 회수는 정적 재검수로 구분한다.

정거장 필수 버퍼 누락은 이를 제거하는 정상 제품 Writer가 확인되지 않은 내부 불변식 위반이다. 정상 경로의 P2 회귀로 분류하지 않고 P3 진단/방어 보완으로 Command 거부와 BuildingType 기준 누락 진단을 추가했다. 누락 진단 분기는 정적으로 확인했다. 추가 P3인 Disabled 정거장 소유권 진단 오보는 구성/등록/역방향 쿼리의 비활성 포함 범위를 맞추고 실제 Dock→Disabled→최종 Synchronization/validator에서 무위반을 실행 확인했다. v1의 독립 6개 역할, v2의 초기화/guard/경계, v3의 guard/경계 집중 재검수를 완료했고 해당 지적을 해소했다. Play Mode/화면 표시/실제 비행/충전/Player 빌드/성능 검증은 포함하지 않는다.

이전 구현의 선택 묶음은 다음 18개 클래스다. 이번 Job 변경의 119개와 합산하지 않는다.

| 테스트 | 통과 수 |
| --- | ---: |
| DroneConfigurationTests / DroneStationLifecycleTests | 24 / 17 |
| Phase3StorageDecisionTests / Phase3StorageOwnershipTests | 7 / 4 |
| DronePrefabAndSpawnTests / PrefabDatabaseInitializationTests / DroneStationNetworkTests | 6 / 27 / 14 |
| Phase3BuildingRuntimeConfigTests | 5 |
| Phase7BuildingLifecycleTests / Phase7BuildingAuthoringPrefabTests / Phase7PlacementCommandTests / Phase7EndToEndConstructionPipelineTests | 11 / 24 / 24 / 5 |
| DroneItemTransferTests / DroneTaskSchedulingTests / DroneRetargetingTests / DroneLifecycleIntegrationTests | 33 / 39 / 17 / 6 |
| Phase8PowerContractTests / Phase8PowerTopologyTests | 26 / 51 |

활성 역할 전환은 이동 State/Decision/Result도 생성/제거한다. 실제 정거장 도착은 정거장 전환의 입력이다. 자동 Dock/Store 요청도 기존 자격/공간 중재와 EndSimulation 공개를 거친다. 활성 배정/화물을 보존한 정박 대기의 실제 에너지 입력은 현재 [충전 소유자](DroneCharging.md)가 담당하며 역할 전환 자체가 충전량을 확정하지 않는다. 실제 이동/관측은 [이동 명세](DroneMovement.md)를 따른다.
