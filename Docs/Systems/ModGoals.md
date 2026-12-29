# 확장팩 목표

팩에서 건물 완공, 작업 전력 공급, 주 시설 납품을 조합해 공장 건설 목표를 제시할 수 있다. 활성 팩 중 하나라도 목표를 정의하면 게임 화면의 **목표** 메뉴가 열린다. 이 문서의 예시와 수치는 제작 방법을 설명하기 위한 제안이다.

## 진행 방법

1. **목표**에서 선행 목표, 현재 완공 수, 필요 납품량과 주 시설 보유량을 확인한다. 잠긴 목표도 선택해 조건을 볼 수 있다.
2. 벨트나 드론으로 주 시설에 필요한 품목을 보낸다. **주 시설 물품 납품 및 완료 확인**을 누르면 다음 처리 시점의 일반 슬롯에서 남은 요구량까지만 가져간다. 여러 번 나누어 납품할 수 있고 납품한 물품은 돌려받을 수 없다. 목표를 누르거나 패널을 여는 것만으로는 차감하지 않는다.
3. 건물 조건과 누적 납품량이 함께 충족되어야 완료된다. 납품을 모두 마쳤거나 건설 전용 목표라면 **완료 조건 확인**을 누른다. 이번 틱에 완공되거나 입고된 물량은 다음 요청에 반영된다.
4. 완료한 목표는 같은 월드에서 한 번만 기록한다. 이후 건물을 철거해도 완료 기록은 유지된다. 선행 조건을 만족하면 다음 목표에 납품할 수 있다. 별도의 아이템 지급이나 연구 해금은 없다.

건물 조건은 팩의 기능과 원형을 합친 최종 설정을 검사한다. 목표 전용 팩을 사전 등록 건물과 함께 초기화하면 같은 ID가 실제로 존재하는지, `powered`에 작업 전력 기능이 있는지, 시작 전용 건물을 여러 동 요구하지 않는지 확인한다. 보드를 만들기 전과 건물 초기화 시 해당 설정을 확인하며 모순된 설정으로 플레이를 시작하지 않는다.

## 작성 예시

[모드 설치와 제작](../LocalMods.md)에 따라 팩 루트에 `manifest.json`을 둔다. 목표만 선언하는 팩은 `recipes`, `researches`를 생략할 수 있다.

```json
{
  "format": 1,
  "id": "relay",
  "version": "1.0.0",
  "goals": [
    {
      "id": "relay:goal/depot",
      "displayName": "환적 기지",
      "description": "창고 두 곳을 완공하고 주 시설로 철을 보낸다.",
      "buildings": [{ "building": "base:building/storage", "count": 2 }],
      "deliveries": [{ "item": "base:item/iron", "amount": 80 }]
    },
    {
      "id": "relay:goal/line",
      "displayName": "연속 가공",
      "description": "제작기 두 곳에 작업 전력이 동시에 공급될 때 목표를 확인한다.",
      "prerequisites": ["relay:goal/depot"],
      "buildings": [{ "building": "base:building/crafter", "count": 2, "powered": true }]
    }
  ]
}
```

| 필드 | 규칙 |
| --- | --- |
| `goals` | 선택 배열이다. 선언하면 한 개 이상이며 활성 팩 전체에서 64개까지 허용한다. 각 목표는 전체 외부 정의 512개 제한에 포함한다. |
| `id` | 해당 팩의 영구 키다. 예시로 `relay:goal/depot`을 쓴다. 저장에 연결되므로 배포한 키를 재사용하지 않는다. |
| `displayName`, `description` | 필수 일반 텍스트다. 각각 UTF-8 125바이트와 509바이트까지 허용한다. |
| `prerequisites` | 선택 배열이다. 모든 선행 목표가 완료되어야 한다. 자기 참조, 중복과 순환은 거부한다. |
| `buildings` | 지정하면 서로 다른 건물 조건 1~16개가 필요하다. `building`은 건물 키, `count`는 1~1,000,000의 정수다. 최초 주 시설은 한 곳만 요구할 수 있다. |
| `powered` | 건물 조건의 선택 불리언이다. 기본값은 `false`다. `true`이면 작업 전력을 소비하는 건물만 지정할 수 있다. 실제 작업 수요와 받은 전력이 모두 양수인 건물을 센다. 단순 전력망 연결, 드론 충전, 발전량과 구별한다. 생산품이 나왔는지나 연속 가동 시간은 검사하지 않는다. |
| `deliveries` | 지정하면 서로 다른 품목 조건 1~16개가 필요하다. `item`은 품목 키, `amount`는 1~1,000,000의 누적 수량이다. 드론 품목은 전용 슬롯을 사용하므로 납품 조건으로 지정할 수 없다. 드론을 이용해 다른 납품 품목을 주 시설로 운반할 수 있다. |

`buildings`와 `deliveries` 중 하나 이상이 필요하다. 다른 팩의 건물, 품목이나 목표를 사용할 때는 해당 버전을 `dependencies`에 명시한다. UI의 보유량은 주 시설 일반 슬롯에서 드론 수납 예약이 있는 칸을 제외한 조회값이다. 벨트 출고와 재고 이동에 따라 실제 납품량은 달라질 수 있다.

## 실행과 저장 계약

| 단계 | 소유자와 공개 |
| --- | --- |
| 초기화 | [PackGoals](../../Assets/Scripts/Config/PackGoals.cs)가 키, 선행 관계, 조건을 검증한다. `ContentCatalogInitializationSystem`이 목표가 있는 World에만 [ModGoalBoard](../../Assets/Scripts/Components/Buildings/ModGoalComponents.cs)와 진척 버퍼를 만든다. |
| 입력 | [ModGoalsView](../../Assets/Scripts/Input/ModGoalsView.cs)는 활성 World와 보드 소유자를 확인한 뒤 `TrySubmit`으로 한 건만 접수한다. 처리 중에는 새 요청을 받지 않는다. |
| Command | [ModGoalCommandSystem](../../Assets/Scripts/Systems/Command/ModGoalCommandSystem.cs)이 완료 여부와 선행 관계를 검사한다. EndCommand에서 요청을 제거하고 거부 결과 또는 승인 계획을 공개한다. |
| Building Decision | [ModGoalDecisionSystem](../../Assets/Scripts/Systems/Buildings/Decision/ModGoalDecisionSystem.cs)이 비활성 건물, 공사 현장, 철거가 승인된 `PendingBuildingDemolition` 건물을 제외한다. 정거장 이관 준비만 시작한 `PreparingStationDemolition` 상태에서는 여전히 집계한다. 전력 조건은 EndPower가 공개한 작업 수요와 공급 결과를 읽는다. |
| Building Reservation | [ModGoalReservationSystem](../../Assets/Scripts/Systems/Buildings/Reservation/ModGoalReservationSystem.cs)이 벨트 목적지 중재가 끝난 뒤 승인된 출고 수량을 남기고 나머지 일반 실물만 예약한다. 연료, 드론 전용 칸과 드론 수납 예약이 있는 칸은 건드리지 않는다. |
| Building StateApply | [ModGoalApplySystem](../../Assets/Scripts/Systems/Buildings/StateApply/ModGoalApplySystem.cs)이 건물 입출고 적용 전에 계획한 칸의 품목과 수량을 대조하고 실제 차감량만 납품 누계에 반영한다. 계획을 새로 탐색하지 않는다. EndBuilding에서 계획 제거와 함께 처리 결과를 공개한다. |
| 저장/복원 | [GameModGoalSave](../../Assets/Scripts/Saving/GameModGoalSave.cs)는 목표별 완료 여부와 품목별 누적 수량을 영구 키로 기록한다. 후보 World에서 키 집합, 선행 완료, 납품 범위, 완료와 납품량의 일치를 확인한 뒤 진척을 반영한다. |

[실행 경계](../Architecture/Simulation.md) / [저장 형식과 호환](SaveLoad.md#콘텐츠-호환-경계) / [목표 EditMode 검증 코드](../../Assets/Editor/Tests/PackGoalTests.cs)
