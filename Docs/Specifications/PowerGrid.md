# 전력망 명세

2026-10-15 사용자 확정 1A·2A·3A·4A·5A·6A를 구현한다. 배정 에너지를 이번 틱 소비로 확정하며 미사용분은 환급하거나 재배분하지 않는다. Preparation은 작업 자격/수요, Power는 선택·망·가용량·배분·연료 소비·공개를, Building/Drone은 공개 공급에 따른 작업을 소유한다. 현재 검사는 실제 Writer와 공개 경계를 기준으로 좁혔으며 상세 계약은 아래 「Writer와 검사 경계」를 따른다. 충전 Producer는 [충전 계약](DroneCharging.md)을 따르고 연구 Producer는 ResearchWorkPreparation을 기존 수요 Writer에 전달하며 과거 검증 수치는 각 변경 시점의 별도 기록이다.

## 설정 원본과 검증

전력 능력은 `BuildingConfigElement.Power`의 `BuildingPowerConfig`에 통합한다. 별도 PowerConfig/시계/Tick singleton은 없다. 능력은 게시 후 불변이며 BuildingId별 기능 설정을 검증한다. maximumGeneration/maximumConsumption은 에너지/초, energyPerItem/RemainingEnergy/RequestedEnergy/AllocatedEnergy는 에너지 단위다. World 시간의 `min(DeltaTime, GameConstants.MaxSimulationDeltaTime)`을 모든 도메인이 공유한다.

- MainFacility는 기초 발전과 자기 셀의 가상 전신주, 동적 충전 수요를 갖는다. 주변 셀 공급은 일반 전신주가 확장한다.
- FuelStorage는 허용하는 품목의 ID, 품목별 전환 에너지와 별도 슬롯 구간을 사용한다. 기존 석탄 발전기는 1슬롯과 석탄당 에너지 600이다. 다른 건물은 여러 연료와 독립 일반 보관 구간을 정의할 수 있다.
- Miner/Crafter의 정격 수요는 작업 가능한 경우에만 작성한다. 제작 완료/출력 확정 대기는 수요 0이다.
- DroneStation/MainFacility는 정박 충전 준비를 기존 수요 Writer가 합산한다. ResearchBuilding도 준비된 작업 자격이 있을 때 같은 수요 Writer가 연구 정격 수요를 작성한다. 정거장에 고정 충전 수요는 추가하지 않는다.

## 데이터 소유와 활성 상태

`PowerConsumer`와 `PowerGenerator`는 enableable 역할이다. 컴포넌트의 존재는 역할, 활성은 이번 틱 양수 요청/양수 발전 가용량을 뜻한다. 공급 부족 때문에 소비 의도를 비활성화하지 않는다. 공통 생성은 두 역할을 비활성으로 부착한다.

`PowerDemand`, `PowerGeneratorSupplyPlan`, `PowerSupplyReservation`의 활성은 각 단계의 준비 완료다. 정상적인 0도 준비 완료이며 역할 활성과 구분한다. 역할의 필수 구성은 공통 생성이 부착하고 설정은 게시 전에 검증한다. 매 단계에서 전체 구성을 재검사하지 않으며 미준비와 정상 0을 구분한다. Prefab·Disabled·승인 철거는 처리 쿼리에서 제외한다.

`PowerSupplyResult.AllocatedEnergy`는 Power에서 확정한 소비량이다. `PowerUsageResult`와 소비 이후 정산 Writer는 제거한다. 생산 진행·충전량은 배정 에너지를 초과하지 않으며, 미사용분은 손실이다. 망별 집계는 임시 double Native 맵, 개별 필드는 float이다. 아래 방향 반올림과 미세 미배정량도 손실로 처리하며 같은 틱 재배분하지 않는다.

`PowerFrameState`는 제거했다. 공통 `SimulationFatalError.StopScope`는 NextTick/RemainingDomains를 구분한다. Power 내부 검증 메시지는 PowerValidationInitializationSystem이 소유하는 비공개 Native scratch이며 원본·연결·위치 캐시나 시계가 아니다. 전력 원본은 설정, 전신주/건물 ECS, `StorageSlotElement`의 연료 구간 수량과 `FuelEnergyState`다.

## 실행 순서와 공개 경계

```text
Command → EndCommand → Preparation
    → Power: Decision → Reservation → Execution → StateApply → EndPower
    → Building: Decision → Reservation → Execution → StateApply → EndBuilding
    → Drone: Decision → Reservation → Execution → StateApply
    → SimulationCommit: EndSimulation → Synchronization
```

| 단계 | 책임 |
| --- | --- |
| Command/EndCommand | 철거 승인과 레시피 변경을 확정한다. 승인 철거는 이번 틱 전력 후보에서 제외한다. |
| Preparation | PowerSupplyResetPreparationSystem은 공급/검증 scratch를 초기화한다. MinerWorkPreparationSystem/CrafterWorkPreparationSystem이 전력 외 작업 자격을 준비하고 BuildingPowerDemandPreparationSystem이 요청과 소비 역할을 작성한다. 준비 enable은 완료이며 정상 작업 불가도 준비 완료다. |
| PowerDecision | 일반 참가자의 전체 회전 footprint 공급 전신주를 매 틱 선택한다. 발전 가용량은 정격 한도와 이전 잔량·연료 구간의 전환 가능 에너지로 제한한다. 계획·활성을 먼저 초기화한다. |
| PowerReservation | 토폴로지의 연결 집합, 유지권과 대표를 준비한 뒤 망별 예산을 배분한다. 발전기별 기준 에너지 잔량, 슬롯별 연료 품목과 차감 수량, 소비 후 잔량을 작성한다. |
| PowerExecution | 계획/예약 준비와 현재 연료 슬롯의 범위, 품목, 수량 및 에너지 잔량을 확인한다. 전체 발전기 검증 뒤 슬롯 수량을 차감하고 잔량과 공급을 게시한다. 연결, 범위, 수요와 망 총량은 다시 계산하지 않는다. |
| PowerStateApply/EndPower | 망 생성·병합·분리·빈 망 삭제와 연결 변경을 같은 ECB에 기록한다. EndPower가 공급·연료 수량 Writer와 ECB Producer를 완료한 뒤 Building이 실행된다. |
| Building | MinerDecisionSystem/CrafterDecisionSystem이 준비 자격과 공급으로 실행/완료 출력·상태 후보를 작성한다. 입출고·채굴/제작·수명주기를 기존 경계에서 수행한다. 진행은 공급률과 배정/요청 에너지 비율 중 작은 값으로 제한하고, 무전력 신규 제작은 재료를 소비하지 않는다. 이미 완료된 결과의 확정/출고는 전력 때문에 막지 않는다. |
| Drone | EndBuilding의 재고/건물을 읽는다. 드론 충전은 사전 수요와 공급을 사용하며 실행하지 못한 예산도 환급하지 않는다. |
| EndSimulation/Synchronization | 드론 결과와 최종 인덱스를 공개한다. 전력 연료 정산은 다시 실행하지 않는다. |

EndBuilding의 새 건물과 새 입고 석탄은 N+1부터 공급 계산에 참여한다. EndPower에서 비워진 보관 공간은 N Building 입고에 사용하지만 그 입고가 N 전력 예산을 늘리지는 않는다. 정박을 공개한 드론은 다음 틱 Preparation부터 충전 수요에 참여할 수 있다.

### 전력망 현황 표시

전신주 상세는 `PowerGridConnection.Grid`가 가리키는 공개 망의 참가자를 읽는다. 최대 생산량은 발전 설비의 정격 합계다. 최대 소비량은 건물별 작업 정격과 이번 전력 틱에 양수 충전을 요청한 정박 드론 수에 드론당 충전 전력을 곱한 값 중 큰 쪽의 합계다. 현재 생산량은 발전 계획의 확정 배정량, 현재 소비량은 공급 결과의 확정 배정량을 합산한다. Power Execution은 공급 확정을 마친 뒤 기존 전력 검증 자료에 이번 틱의 완료를 기록한다. `EndPowerEntityCommandBufferSystem`은 이 완료와 검증을 확인하고 Playback 뒤 환산 시간을 노출한다. HUD는 시간 상한을 적용한 그 틱의 초로 에너지를 나눈다. 공급 미확정, 검증 실패, 양수 틱 시간이 없는 경우 현재값은 대기 상태로 표시한다. 발전기 상세의 연료 막대는 같은 EndPower에서 확정한 잔량과 마지막으로 변환한 연료 한 개의 에너지를 사용한다. 연료함의 미사용 재고는 막대에 포함하지 않는다. 표시 값은 시뮬레이션에 입력되지 않는다.

## 공급 선택과 망 수명주기

전신주 연결 범위는 종류/Tier별 OR 판정이며 공급 범위 중첩만으로 망을 병합하지 않는다. 일반 참가자는 회전 footprint의 가장 가까운 점유 셀 거리로 공급 가능한 전신주를 선택하고 동률은 PlacementStamp.Compare를 사용한다. 기존 연결이 유효해도 매 틱 재선택한다. ECS Disabled·Prefab·승인 철거는 새 선택에서 제외하고 비활성 참가자의 기존 참조는 정리한다.

분리 시 가장 이른 남은 활성 멤버의 집합이 기존 망 유지권을 갖고, 유지권을 확정한 뒤 병합한다. 준비 실패를 빈 망으로 처리하지 않는다. 예약 망 Entity는 같은 EndPower ECB 안에서만 사용하고, 배분은 공개 Grid 대신 이번 틱 선택/토폴로지 대표를 사용한다. 공개 위치/연결의 복제 컴포넌트나 영속 망 집계는 추가하지 않는다. 같은 OnUpdate의 선택용 pole 기하와 예산 검증의 대표 전달 자료는 임시 Job 입력으로 공유하며 마지막 Reader 뒤 해제한다. 공개 연결 인덱스/Fence는 마지막 Synchronization의 기존 수명·Reader/Writer 계약을 유지한다.

## 배분과 연료 소비

무연료 발전을 먼저 배정하고 부족분을 연료 발전에 배정한다. 같은 배분 우선순위의 발전기는 정격 기준 동일 가동률로 분담하며 연료 제한 발전기를 제외한 나머지가 가능한 범위에서 보충한다. 발전기별 배정량은 정격·가용 연료를 넘지 않는다. 망별 공통 공급률은 `min(1, 발전 배정 합계 / 총 요청량)`이며 연결된 무수요 망은 비율 1/에너지 0, 단절은 비율/에너지 0이다.

배정 이전의 잔량을 먼저 사용한다. 부족하면 연료 구간의 낮은 슬롯 번호부터 품목별 에너지를 적용해 필요한 정수 개수를 계획한다. 소비 직전에 기준 잔량과 슬롯별 품목/수량, 소비 후 에너지 한도를 확인한다. 전체 계획 검증이 성공하면 Power Execution이 슬롯 수량을 차감하고 잔량과 공급량을 갱신한다. Building 입고는 EndPower 뒤의 슬롯 수량을 읽는다.

`소비 후 잔량 = 이전 잔량 + Σ(품목별 전환 개수 × energyPerItem) - 발전기 AllocatedEnergy`다. 소비자 실제 성공량을 다시 모으지 않는다. 예를 들어 잔량 0·Coal 1개·배정 10이면 600을 전환하고 10을 확정 소비해 590을 보존한다. 이후 작업을 하지 못해도 590이며 환급하지 않는다. 철거는 미전환 실물만 기존 반환 경로를 사용한다.

정상 틱은 `0 ≤ 소비자 AllocatedEnergy ≤ RequestedEnergy`, `0 ≤ 발전기 AllocatedEnergy ≤ AvailableEnergy ≤ 정격 × DeltaTime`, `소비자 배정 합계 ≤ 발전기 배정 합계`를 만족한다. 부동소수 반올림 차이와 미사용 예산은 손실이며 음수 잔량·연료 없는 공급·이중 실물 소비를 허용하지 않는다.

## 실패 정책과 검증 범위

Power 검증 실패는 내부 검증 결과에 첫 메시지를 기록하고 EndPower에서 공통 Fatal을 RemainingDomains로 게시한다. 정상 공급/연료/망 변경을 확정하지 않으며 BuildingSimulationGroup/DroneSimulationGroup은 같은 틱 실행을 건너뛴다. 이미 EndCommand에서 확정한 변경은 롤백하지 않는다. EndBuilding에서 새로 발생한 Fatal은 기존 다음 틱 전체 차단 계약을 유지한다. 실패 월드는 폐기하며 자동 복구/재개를 제공하지 않는다.

전력 EditMode의 범위는 실제 생성/완공/철거 경계, 준비 누락과 연료 소비 조건, 부분 공급과 무전력 착수/완료, 다음 틱 연료 사용과 소비로 빈 슬롯의 재사용, 공급 확정 및 도메인 중단이다. 연구와 드론 충전의 실행 검증은 [연구 계약](../CodeMemory/Components/Research.md)과 [충전 계약](DroneCharging.md)에 기록한다. Play Mode, 베이킹, Player 빌드와 성능은 각 실행 환경의 검증 기록을 따른다.


## 준비/결정과 Job 의존성

연구의 MiningSpeed/CraftingSpeed/ResearchSpeed 보상은 기본 소비 전력과 이 단계의 수요/배정/확정 소비를 변경하지 않는다. 기존/신규 건물의 다음 틱 진행 속도만 증가하며 미사용 배정 에너지의 환급/재배분은 없다. 완료/보너스 공개는 기존 EndBuilding에 연결한다. 전력 외 자격과 공급 반영 실행 결정을 분리하는 계약은 유지한다.

Preparation 이름을 유지한다. MinerWorkPreparation은 자원/출력 조건의 자격과 대상을, CrafterWorkPreparation은 재료/진행 자격만 전달한다. 기존 MinerDecision/CrafterDecision/CrafterStateDecision의 단독 Writer는 BuildingDecision이다. 전력 요청에 필요하지 않은 완료 출력/표시 상태 판단은 Building에서 수행하며 자원 탐색·재료 자격 검사는 준비 결과를 재사용한다. Execution은 실제 변경 전 자원/재료를 최종 검사한다.

PowerSimulationGroup은 단계 구성만 맡고 PowerValidationInitializationSystem이 Native 검증 결과와 마지막 접근 핸들의 수명을 소유한다. 생성 → Preparation Reset → Job/해제 핸들 등록 → EndPower 완료/공통 Fatal·ECB 게시 → 종료 시 완료/Dispose 순서다. Entity 목록은 필요한 처리에만 비동기 수집하며 해제를 의존성에 포함한다. 예산 Reservation과 연료 Execution은 로컬 Ready로 검사 완료를 전달하고 StateApply는 토폴로지/선택의 준비 여부만 확인한다. 공급 결과 초기화는 Preparation의 단독 책임이다. 중간 EntityManager 검증/CompleteDependencyBeforeRO나 Lookup 묶음은 없고 기존 Fence·ECB Producer 계약을 유지한다.

[이전 전력망 검증 이력](../Development/V2DomainVerificationHistory.md#전력망-검증)

## Writer와 검사 경계 (2026-10-15)

| 원본/계획 | Writer와 가시성 | 런타임 Reader의 계약 |
| --- | --- | --- |
| BuildingConfigElement.Power | 외부 TableBuilder가 원본 XML의 역할별 전력 설정을 검증한다. Initialization은 생성된 JSON의 전력 값을 옮겨 게시한다. 직접 ECS 게시와 사전 등록은 Unity에서 전력 입력값을 확인한다. 게시 후 불변이다. | 설치된 건물의 BuildingId로 전력 설정값을 조회한다. |
| 건물 종류·Tier·위치·방향·footprint·전력 필수 구성 | 공통 Spawn/완공이 EndBuilding에 부착한다. 승인 철거는 Command에 게시하고 실물 삭제는 EndBuilding이다. | Power 내부 Writer가 없으므로 생성된 구성을 사용한다. 각 단계가 존재·종류·설정·범위를 다시 검증하지 않는다. |
| PowerDemand·작업 준비 | Preparation의 단독 Writer. | Reservation은 준비 상태와 배분에 필요한 유한/비음수 수요를 검사한다. Execution은 수요를 다시 읽거나 대조하지 않는다. |
| PowerGridConnectionDecision | Power Decision의 단독 Writer. | Reservation이 대표 참조/준비를 확인하고 StateApply는 준비된 선택을 사용한다. |
| PowerGridTopologyDecision | Power Reservation의 단독 Writer. | Reservation의 대표/유지권을 후속 단계가 사용한다. ExpectedGrid 복사와 소비 직전/Apply의 재대조는 제거했다. |
| PowerGeneratorSupplyPlan·PowerSupplyReservation | 가용량은 Decision, 배정량·정수 연료 계획·소비자 공급률은 Reservation이 작성한다. | Execution은 준비 상태·실제 소비 조건을 확인하고 배분 결과를 게시한다. 대조 전용 대표·수요 사본은 제거했다. |
| FuelEnergyState / 연료 슬롯 수량 | 생성 시 잔량 0. Power Execution이 잔량과 슬롯 수량을 갱신한다. EndPower 뒤 Building/Drone이 입출고한다. | 가용량은 현재 수량과 잔량으로 계산하며, Execution이 계획을 검증한 뒤 해당 수량을 소비한다. |
| PowerGridConnection·PowerGrid | StateApply가 EndPower에 기록한다. | Topology Reservation이 이전 공개 망을 읽어 유지권을 계산한다. 그 이후에는 같은 틱 원본 변경이 없으므로 Execution/StateApply가 다시 전체 검사하지 않는다. |

구성 불변식은 생성/변경 Writer가 유지한다. 슬롯의 품목과 수량 정합성은 Editor/Development Player의 `WorldInvariantValidationSystem`이 별도로 검사한다. Power Execution은 소비 계획에 들어간 연료 슬롯을 검증하며, Topology는 이전 공개 망의 유지권과 삭제 대상을 계획할 때 연결을 검사한다. 단계 사이에 위치, 연결, 수요나 필수 컴포넌트를 변경하는 Writer를 추가할 때는 준비 시점과 의존성 경계를 다시 설계해야 한다.

### 2026-10-15 개별 실물 보관 구조의 검증

당시 Preparation/Decision의 소비자, 발전기, 선택 전체 검증 Job을 제거했다. 예산 검증 Lookup은 22개에서 9개, Execution은 26개에서 9개, StateApply 수집은 14개에서 2개로 줄었다. 당시 개별 아이템의 Owner, 품목, 중복 및 Destroy 검사와 전체 소비 전 검증을 유지했다. 이 기록은 이전 보관 구조의 검증이며 성능 개선 측정 결과와 구분한다.

테스트는 중간 Writer가 없는 구간에 공개 연결·위치·수요를 임의로 바꾸고 재검증을 요구하던 4사례를 제거했다. 공급 Reset 검사는 필수 컴포넌트 임의 제거 대신 정상 Preparation의 단독 초기화를 확인한다. 예산 준비 누락/무효 대표 6사례를 유지하고 소비 직전 준비 누락 2사례를 추가했다. 연료 Owner/중복 실패 사례는 실제 전환이 필요한 Miner 수요와 두 발전기를 사용해 어느 쪽도 부분 소비하지 않는지 검사한다.

Unity 컴파일 completed/failed false/errors 없음/compilationFailed false, Editor ready/비컴파일/비리로드와 최신 runtime/Editor DLL을 확인했다. 관련 선택 EditMode는 Phase8PowerTopologyTests 51/51, Phase8PowerContractTests 26/26, Phase4MinerPipelineTests 5/5, Phase4EndToEndPipelineTests 3/3, Phase5CrafterExecutionTests 6/6, Phase5CrafterInputPipelineTests 19/19, Phase7BuildingLifecycleTests 11/11, Phase7ConstructionCompletionTests 8/8, Phase7BuildingDemolishTests 19/19, Phase7ItemCreationDemolitionTests 16/16, Phase4ResourceAuthoringAndSpawnTests 10/10으로 총 174/174(실패·생략·불확정 0)이다. 이전 실행과 합산하지 않으며 Play Mode·베이킹·Player 빌드·성능은 미수행이다.
