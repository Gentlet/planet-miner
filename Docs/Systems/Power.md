# 전력망, 배정과 연료

건물별 전력 데이터 원본은 [BuildingDefinitions.json](../../Assets/Resources/Config/BuildingDefinitions.json)의 전력 기능과 게시된 `BuildingConfigElement`다. 공급자/전신주/소비 역할은 공통 Spawn이 부착한다.

| 단계 / Writer | 다음 단계에 전달하는 값 |
| --- | --- |
| Preparation / `PowerSupplyResetPreparationSystem` | 공급 결과, 작업 전력 자격과 검증 scratch 초기화 |
| Preparation / 각 작업의 준비 시스템 | 전력 외 자격으로 이번 틱의 `WorkPowerPreparation` 기록 |
| Preparation / `BuildingPowerDemandPreparationSystem` | 작업 요청은 정격 × 상한을 적용한 틱 시간, 충전 전용은 정박 충전 요청 합 |
| Decision / `PowerGridConnectionDecisionSystem`, `PowerSupplyDecisionSystem` | 이번 틱 전신주, 발전 계획 초기화와 가용 발전 에너지 |
| Reservation / `PowerGridTopologyReservationSystem`, `PowerBudgetReservationSystem` | 연결 집합/유지권/대표, 소비자 공급 예약 초기화와 배정, 연료 슬롯별 계획 |
| Execution / `PowerSupplyExecutionSystem` | 전체 계획 검증 뒤 연료 차감/잔량/확정 공급 |
| StateApply / `PowerGridTopologyApplySystem` 및 EndPower | 망 생성/병합/분리 및 연결과 공급 공개 |

`PowerConsumer` 활성은 양수 요청이다. `PowerDemand`, `PowerGeneratorSupplyPlan`, `PowerSupplyReservation` 활성은 각 단계의 준비 완료이며 정상적인 에너지 0도 포함한다.

소비자별 `PowerSupplyReservation`은 `PowerBudgetReservationSystem`이 예산 검증 전에 한 번 초기화한다. 비활성 건물과 철거 승인 대상도 이전 배정량과 두 공급률을 지우고 예약을 비활성화한다. 입력이 미준비라면 예약은 비활성으로 남아 Execution에서 연료를 차감하거나 공급을 확정하지 않는다. 발전기가 없어도 유효한 수요가 있는 소비자는 0 공급으로 배정을 마친다. 실제 공급 결과인 `PowerSupplyResult`는 틱 시작에 지운다. 이전 예약은 예산 예약에 진입할 때까지 남을 수 있으므로 Execution은 이번 틱의 예산 예약이 끝난 뒤에만 읽는다.

공통 생성과 복원은 작업 전력이 있는 건물에만 `WorkPowerPreparation`을 붙인다. 이 값은 저장하지 않는다. 틱 시작에는 비활성 건물까지 `Unprepared`로 지운다. 채굴 가능, 제작 또는 [연구](Research.md)의 시작/진행 가능, 펌프 이송 가능, 바닥 수집 후보 존재 여부를 각 작업이 자체 준비 결과에서 판정한다. 새 작업도 수요 집계 전에 이 값을 작성한다.

- 신호가 없거나 `Unprepared`이면 작업 건물의 `PowerDemand`는 비활성이다. 대상 소비자 중 하나라도 미준비이면 그 틱의 전력 배정이 중단된다.
- 정상 대기인 `Idle`은 준비 완료된 0 수요다. `Requested`는 정격으로 요청량을 계산한다. 비활성 건물과 철거 승인 대상은 수요 집계에서 제외한다.
- 충전 전용 건물에는 작업 신호가 필요 없다. 각 드론의 충전 준비에서 이미 계산한 `DroneChargingPreparationElement.RequestedEnergy`를 `double`로 합산한 뒤 `PowerFrameUtility.RoundEnergyUp`으로 올림한다. 작업 정격은 0으로 둔다.

수집기 후보와 조건부 제작기의 재고 조건은 Preparation에서 수요 계산 전에 확인한다. [모드 전력 조건](../LocalMods.md#건물-행동-정의)은 EndPower 이후 Building 판단에만 쓰며, 수집 경합이나 착수 거절로 전력 배정을 되돌리지 않는다.

## 착수 하한과 실제 공급

- Preparation은 작업 정격을 `PowerDemand.RequestedWorkPower`에 기록한다. Decision은 이번 틱에 배정 가능한 발전 한도(`float` 정격 × `float` 틱 시간)까지 연료가 있으면 `PowerGeneratorSupplyPlan.AvailableRatedPower`에 정격을 쓴다. 예를 들어 정격 40, 0.1초일 때 정확히 4의 연료가 있으면 전량을 충족한다. 그보다 한 단계 작은 float는 연료 제한을 받는다.
- Reservation은 위에서 인정한 정격에 같은 틱 시간(최대 0.1초)을 double로 곱해 착수 판정용으로 집계한다. 연료가 제한되면 실제 배정 가능한 에너지를, 충전은 실제 요청 에너지를 사용한다. 정격을 다시 곱한 수치로 연료 잔량이나 배정량을 늘리지 않는다.
- `PowerBudgetAmount`는 double 덧셈으로 반영하지 못한 잔차를 작은 항부터 보존한다. 큰 값을 뺀 뒤에는 남은 항을 다시 합쳐 선두 항을 정한다. 착수용 정격과 실제 틱 에너지는 별도 합계다. 같은 틱의 Reservation에서만 쓰며 저장하지 않는다. 정격 100만에 0.001 부근의 서로 이웃한 두 float가 섞인 망도 0.1초와 1/16초에서 같은 정격 부족분을 판정한다.
- 망 대표 엔티티를 `NativeParallelHashMap`에서 예산 인덱스로 변환한다. `NativeList<PowerGridBudget>`에 망별 여섯 합계를 한 번씩 두고 각 참여자는 같은 인덱스를 참조한다. 이 임시 저장소는 배정 Job 동안만 사용한다.
- 부분 착수 비율은 인접한 두 float의 중점과 가용량/요청량을 교차곱으로 비교한다. 근삿값이 가까우면 합계의 각 항을 상위 27비트와 하위 26비트로 나누어 최대 25비트인 정격 또는 중점과 정확히 곱하고 두 곱의 차이를 구한다. 정확한 동률은 마지막 비트가 짝수인 쪽으로 반올림한다.
- 실제 에너지 배정은 각 장치의 틱 에너지(float)를 기준으로 한다. 무연료 발전이 먼저 부담하고 남은 요청과 연료 가용량 중 작은 쪽을 연료 발전기가 나눈다. 발전기별 한도에 걸리면 나머지 발전기에 재분배한다. 각 발전량을 자기 몫 이하의 float로 내린 뒤 그 합으로 소비자별 비례 몫을 정하고 역시 내린다. 이때 큰 발전량을 빼고 남는 차이와 작은 충전 부족분도 같은 잔차 합산 방식으로 대조한다. `SupplyRatio`가 1로 반올림되어도 `AllocatedEnergy`는 요청보다 작을 수 있다. [충전 회귀 시험](../../Assets/Editor/Tests/DroneChargingTests.cs)
- Reservation은 발전기별 내림과 연료 계획을 반영한 망의 확정 발전량이 0이면 `StartSupplyRatio`를 0으로 정한다. 확정 발전량이 양수이면 위 집계의 가용량/요청량을 마지막에 한 번만 float로 반올림해 하한과 비교한다. 가용량이 요청량 이상이면 1이다. 조금이라도 모자라면 1 바로 아래의 float를 상한으로 둔다. 예를 들어 작업 정격 5와 23에 발전 정격이 28 바로 아래의 float라면 0.1초 틱에서 에너지가 전량으로 반올림되어도 1/16초와 같이 전량 착수를 거부한다.
- Execution은 검증 후 `PowerSupplyResult`에 착수 비율과 실제 망 공급률 `SupplyRatio`를 함께 게시한다. `MeetsStartPower`는 개별 배정과 실제 공급률이 모두 양수이고 착수 비율이 하한 이상일 때 통과한다. 착수 비율은 수집 및 새 제작 묶음에만 적용한다. 진행 시간은 실제 망 공급률과 개별 배정량/요청량 중 작은 비율을 따른다. 연료 소비, 진행 중인 묶음, 충전량에 착수 비율을 사용하지 않는다.
- 발전량 2^-80과 수요 2^80처럼 공통 공급률이 float 0으로 반올림돼도 표현 가능한 개별 에너지 몫은 보존한다. 정박 충전은 정거장 배정량/요청량을 double로 계산하고, 공통률이 양수면 그 값 이하로 제한한다. 배정량을 초과해 충전할 수 없다. 착수와 작업 시간에는 기존 양수 공급률 규칙을 유지한다. 새 배터리 잔량으로 하는 배차 판단은 다음 Decision부터 가능하다.
- 정격 40에 작업 36과 14를 연결하면 0.1초와 0.05초에서 실제 공급률은 약 0.799999952, 1/16초에서는 약 0.800000012다. 세 경우 모두 착수 비율은 `0.8f`로 80% 하한을 충족한다. 발전 정격이 40 바로 아래의 float인 약 39.9999962라면 0.1초에서 두 비율 모두 약 0.799999952이므로 대기한다. 화면에 반올림한 백분율이 같아도 착수 판정은 다를 수 있다. [회귀 시험](../../Assets/Editor/Tests/ModPowerThresholdTests.cs)

## 연결과 계산

- 서로의 연결 범위 중 하나에 들어오는 전신주를 묶는다. 공급 범위 겹침만으로 망을 합치지 않는다. 참가자의 점유 footprint에서 가장 가까운 유효 전신주를 매 틱 구하고 동률은 Stamp로 해결한다. 방향이 없는 건물은 설정 크기를 쓴다. Disabled/Prefab/승인 철거는 참가 대상에서 제외한다.
- 주 시설은 기초 발전과 자기 원점 셀에만 공급하는 가상 전신주를 갖는다. 주변 셀의 공급은 연결한 일반 전신주가 확장한다. 원본은 `BuildingDefinitions.json`이다.
- 분리 후 가장 이른 활성 멤버 쪽이 기존 망 유지권을 갖는다. 병합 전에 유지권을 확정한다. 배정은 이번 틱 대표를 사용한다. 공개 `PowerGridConnection` 및 마지막 Synchronization의 맵은 같은 틱 계획과 구분한다.
- 무연료 발전을 우선 배정한다. 같은 우선순위 발전기는 정격 기준으로 분담하고 가용 연료/정격 한도를 지킨다. 소비자는 망의 확정 발전 배정량 / 총 요청량을 최대 1로 제한한 공통 공급률을 쓴다. 발전기는 기존 에너지를 먼저 쓰고 부족분만 낮은 연료 슬롯부터 정수 개수로 전환한다. `기존 잔량 + 전환 에너지 - 배정량`을 남긴다. 연료 잔량은 double로 예산 계획부터 실행 직전 대조와 반영까지 유지한다. 고에너지 연료에서 작은 양을 차감할 때 매 틱 내림하지 않는다. 단일 틱의 미반영 차감분은 같은 발전기 잔량의 보정분으로 유지한다. Decision에서 가용량을 내림할 때 이를 포함하고 Reservation과 Execution은 같은 차감 계획을 계산해 앞뒤 잔량/보정분/연료 기준값 및 슬롯별 사용량을 대조한다.
- 공급을 사용하지 못해도 확정 에너지는 소비한다. 미사용분은 환급/재배분하지 않는다. EndPower에서 연료가 빠진 슬롯은 이번 Building 입고에 사용한다. 방금 입고한 연료와 새 건물은 다음 틱 Power에 반영한다.

## 검증과 실패

- `PowerValidationInitializationSystem`의 Persistent scratch는 첫 오류부터 EndPower까지 유지한다. `GetDependency`로 등록된 접근을 결합하고 마지막 핸들/해제를 `Register`에 등록한다. 예산의 로컬 Ready는 모든 준비와 대표 입력이 유효할 때만 전력 배정과 공급 게시를 허용한다.
- 계획, 연료 품목/수량/잔량/에너지 한도를 전부 확인한 뒤 실제 연료를 소비한다. 같은 틱의 선택/수요/망을 다시 계산하지 않는다. 실패는 EndPower의 `RemainingDomains` Fatal로 그 틱 Building/Drone을 막는다. [게임 틱](../Architecture/Simulation.md)
- 정보 UI는 공개 망과 이번 확정 배정, EndPower가 확인한 초 단위 환산 시간을 읽는다. 발전 연료 막대는 마지막 전환 단위 대비 실제 남은 에너지다. [월드 UI](../UI/WorldPanels.md)
