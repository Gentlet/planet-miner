# 게임 틱과 공개 경계

페이즈, 그룹 순서, Writer 또는 같은 틱 소비를 바꿀 때 읽는다. 소스는 `Assets/Scripts/Phases`의 `GameSimulationGroup`과 각 그룹의 등록 속성이다.

```text
Initialization (Unity 상위 그룹)
SimulationSystemGroup / GameSimulationGroup
  Command → EndCommand → Preparation
  → Power: Decision → Reservation → Execution → StateApply → EndPower
  → Building: Decision → Reservation → Execution → StateApply(완공 마지막) → EndBuilding
  → Drone: Decision → Reservation → Execution → StateApply
  → SimulationCommit / EndSimulation → Synchronization
```

| 경계 | 여기까지 공개되는 것 | 이어서 읽는 쪽 |
| --- | --- | --- |
| EndCommand | 초기 청크 자원, 배치/취소, 설정/연구 선택, 목표 제출의 거부 또는 승인 계획과 요청 소비 | 같은 틱 Preparation 이후 |
| EndPower | 실제 배정/공급과 연료 소모, [착수 하한 판정용 비율](../Systems/Power.md#착수-하한과-실제-공급), 전력망, 전력 Fatal | 같은 틱 Building/Drone |
| EndBuilding | 건물 입출고/생산, [목표 납품과 완료](../Systems/ModGoals.md), 완공과 철거 결과, [유체망 구조 정산](../Systems/Fluids.md) | 같은 틱 Drone |
| EndSimulation | 드론 작업/경로/배정/결과/삭제 및 정거장 전환 | Synchronization / 다음 틱 판단 |
| Synchronization | 최종 ECS에서 만든 파생 인덱스 | 다음 틱 공유 맵 사용처 |

- `GameSimulationGroup.OnUpdate`는 시작 보류, 프리팹 Ready, 공통 Fatal, 건물/아이템/레시피/월드 설정과 해당 버퍼를 확인한다. `ResearchStatBonuses` 역시 건물 설정 쿼리의 전제다.
- Command는 요청을 검증/소비한다. Preparation은 작업 자격과 전력 요청 입력을 준비한다. Decision은 후보, Reservation은 경합/확보, Execution은 검증 후 실행 또는 Apply 계획, StateApply는 실물/정산과 공개 기록을 소유한다. 완료/실패/성공량은 그 의미를 확정하는 Writer가 기록한다.
- 그룹은 한 번씩 돈다. 새 건물 입고/생산/유체 공간은 같은 Building 틱의 새 생산/이송에 쓰지 않는다. 드론은 EndBuilding의 결과로 이번 계획을 세우고 드론 순회 중 새 기회를 추가하지 않는다. 드론의 마지막 납품/회수는 다음 틱 완공이 읽고, 새 완공 건물은 이번 틱 드론에 보이며 자체 작업은 다음 틱에 한다.
- `SimulationFatalError`의 `NextTick`은 열린 틱을 마친 뒤 차단한다. 전력 검증 실패는 `EndPowerEntityCommandBufferSystem`이 `RemainingDomains`로 게시해 같은 틱 Building/Drone도 차단한다. 틱 전체 롤백 계약은 없다.
- 정상적인 전력 부족, 드론 배터리 부족, 미평가 경로, 정거장 만석은 작업의 대기/중단 조건이다. Fatal은 공통 불변식 또는 도메인 검증 실패에 적용한다.
- `UpdateInGroup`과 같은 그룹의 `UpdateBefore`/`UpdateAfter`/`OrderFirst`/`OrderLast`를 확인한다. 서로 다른 도메인의 순서는 공통 부모 아래 그룹으로 표현한다. ECB Playback과 Job 완료/인덱스 게시 시점은 별개다. [ECS 데이터 계약](EcsData.md)
