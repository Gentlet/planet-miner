# 전력망, 배정과 연료

건물별 전력 데이터 원본은 `BuildingDefinitions.xml`의 전력 기능과 게시된 `BuildingConfigElement`다. 공급자/전신주/소비 역할은 공통 Spawn이 부착한다.

| 단계 / Writer | 다음 단계에 전달하는 값 |
| --- | --- |
| Preparation / `PowerSupplyResetPreparationSystem` | 공급 결과와 검증 scratch 초기화 |
| Preparation / `BuildingPowerDemandPreparationSystem` | 작업 가능하면 작업 정격 × 틱 시간, 그 외에는 정박 충전 요청 합 |
| Decision / `PowerGridConnectionDecisionSystem`, `PowerSupplyDecisionSystem` | 이번 틱 전신주, 가용 발전 에너지 |
| Reservation / `PowerGridTopologyReservationSystem`, `PowerBudgetReservationSystem` | 연결 집합/유지권/대표, 배정, 연료 슬롯별 계획 |
| Execution / `PowerSupplyExecutionSystem` | 전체 계획 검증 뒤 연료 차감/잔량/확정 공급 |
| StateApply / `PowerGridTopologyApplySystem` 및 EndPower | 망 생성/병합/분리 및 연결과 공급 공개 |

`PowerConsumer` 활성은 양수 요청이다. `PowerDemand`, `PowerGeneratorSupplyPlan`, `PowerSupplyReservation` 활성은 각 단계의 준비 완료이며 정상적인 에너지 0도 포함한다.

수집기 후보와 조건부 제작기의 재고 조건은 Preparation에서 수요 계산 전에 확인한다. [모드 전력 조건](../LocalMods.md#건물-행동-정의)은 EndPower 이후 Building 판단에만 쓰며, 수집 경합이나 착수 거절로 전력 배정을 되돌리지 않는다. 실제 배정량이 양수인 소비자는 공개된 망 공통 공급률 `PowerSupplyResult.SupplyRatio`로 착수 하한을 검사한다. 진행 시간은 공통 공급률과 개별 배정량/요청량 중 작은 비율을 따른다.

## 연결과 계산

- 서로의 연결 범위 중 하나에 들어오는 전신주를 묶는다. 공급 범위 겹침만으로 망을 합치지 않는다. 참가자의 점유 footprint에서 가장 가까운 유효 전신주를 매 틱 구하고 동률은 Stamp로 해결한다. 방향이 없는 건물은 설정 크기를 쓴다. Disabled/Prefab/승인 철거는 참가 대상에서 제외한다.
- 주 시설은 기초 발전과 자기 원점 셀에만 공급하는 가상 전신주를 갖는다. 주변 셀의 공급은 연결한 일반 전신주가 확장한다. 원본은 `BuildingDefinitions.xml`이다.
- 분리 후 가장 이른 활성 멤버 쪽이 기존 망 유지권을 갖는다. 병합 전에 유지권을 확정한다. 배정은 이번 틱 대표를 사용한다. 공개 `PowerGridConnection` 및 마지막 Synchronization의 맵은 같은 틱 계획과 구분한다.
- 무연료 발전을 우선 배정한다. 같은 우선순위 발전기는 정격 기준으로 분담하고 가용 연료/정격 한도를 지킨다. 소비자는 망의 확정 발전 배정량 / 총 요청량을 최대 1로 제한한 공통 공급률을 쓴다. 발전기는 기존 에너지를 먼저 쓰고 부족분만 낮은 연료 슬롯부터 정수 개수로 전환한다. `기존 잔량 + 전환 에너지 - 배정량`을 남긴다. 연료 잔량은 double로 예산 계획부터 실행 직전 대조와 반영까지 유지한다. 고에너지 연료에서 작은 양을 차감할 때 매 틱 내림하지 않는다. 단일 틱의 미반영 차감분은 같은 발전기 잔량의 보정분으로 유지한다. Decision에서 가용량을 내림할 때 이를 포함하고 Reservation과 Execution은 같은 차감 계획을 계산해 앞뒤 잔량/보정분/연료 기준값 및 슬롯별 사용량을 대조한다.
- 공급을 사용하지 못해도 확정 에너지는 소비한다. 미사용분은 환급/재배분하지 않는다. EndPower에서 연료가 빠진 슬롯은 이번 Building 입고에 사용한다. 방금 입고한 연료와 새 건물은 다음 틱 Power에 반영한다.

## 검증과 실패

- `PowerValidationInitializationSystem`의 Persistent scratch는 첫 오류부터 EndPower까지 유지한다. `GetDependency`로 등록된 접근을 결합하고 마지막 핸들/해제를 `Register`에 등록한다. 예산의 로컬 Ready는 모든 준비와 대표 입력이 유효할 때만 배정/게시를 연다.
- 계획, 연료 품목/수량/잔량/에너지 한도를 전부 확인한 뒤 실제 연료를 소비한다. 같은 틱의 선택/수요/망을 다시 계산하지 않는다. 실패는 EndPower의 `RemainingDomains` Fatal로 그 틱 Building/Drone을 막는다. [게임 틱](../Architecture/Simulation.md)
- 정보 UI는 공개 망과 이번 확정 배정, EndPower가 확인한 초 단위 환산 시간을 읽는다. 발전 연료 막대는 마지막 전환 단위 대비 실제 남은 에너지다. [월드 UI](../UI/WorldPanels.md)
