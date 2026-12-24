# 채굴, 제작과 생산품 확정

| 단계 | 채굴 / 제작 |
| --- | --- |
| Preparation | `MinerWorkPreparationSystem` / `CrafterWorkPreparationSystem`이 전력 외 자격을 쓴다. enable은 준비 완료이며 정상 작업 불가도 준비 완료다. |
| Decision | `MinerDecisionSystem` / `CrafterDecisionSystem`이 확정 공급과 준비 자격을 읽고 각 출력 조건을 적용한다. 제작 실행 결정과 상태 결정은 별도다. |
| Execution | `MinerExecutionSystem` / `CrafterExecutionSystem`이 진행을 갱신한다. 제작 재료는 전체 확인 뒤 원자적으로 선소비한다. |
| StateApply | `CrafterStateApplySystem`이 상태를, `ProductResultApplyJob`이 실제 산출량을 반영한다. |
| EndBuilding | 원본 출력이 드론에 공개된다. 다음 Building 틱이 새 입고와 생산품을 읽는다. |

- 채굴은 footprint 아래 유효 광물과 생산품 1스택 여유를 확인한다. 진행도 1 이상이면 틱당 한 번만 산출하고 초과분을 보존한다. 유한 자원 고갈 삭제는 ECB에 기록한다. `ResourceConfig` 미지정 시 유한으로 처리한다. [광물/유체원](World.md)
- 제작기의 신규 착수는 선택 레시피, 필요한 전체 재료와 전력을 요구한다. 입력 부족/무전력 신규 착수는 슬롯과 진행도를 보존한다. 진행은 공급률과 배정 에너지 한도를 지킨다. 완료한 묶음은 주생산품과 부산물을 함께 수용할 때까지 기다리고, 공간이 생기면 전력 부족/시간 간격 0에도 한 번만 확정한다.
- `ProductResult.Count`는 StateApply에서 생산품 슬롯에 합산한다. 아이템 단독 합산 실패는 Fatal과 결과 소비, 아이템/유체 혼합 결과의 사전 용량 실패는 Fatal과 결과/수량 보존이다. [유체](Fluids.md)

- 채굴/제작과 [연구](Research.md)의 진행 원본은 double이다. `PowerFrameUtility.AccumulateWork`는 전력이 충분하고 진행도를 단정밀도로 정확히 표현할 수 있을 때 이번 틱 작업량의 절반보다 작은 누적 반올림 오차를 별도로 보관해 기존 완료 틱을 유지한다. 부분 공급, 미세한 작업량으로 인한 정밀도 부족, 더 큰 누적 오차가 있으면 이전 틱의 오차를 합쳐 double로 계산한다. 정밀 누적에서 올림된 소수분은 표현 가능한 바로 아래 값과 남은 보정분으로 나눠 완료 판정을 앞당기지 않는다. 진행 중인 묶음을 바꾸면 해당 보정분도 초기화한다. 채굴은 결과 1개당 1을 빼면서 보정분을 반영한다. 다음 틱에 전력이 없어도 처리할 수 있는 잔량은 보정 후의 진행도를 기준으로 한다. 연료와 진행도의 [저장 정밀도](SaveLoad.md#콘텐츠-호환-경계)는 별도다.

## 조건부 제작

[행동 정의](../LocalMods.md#조건부-제작)가 있는 제작기의 새 묶음에만 추가 조건을 적용한다. `CrafterWorkPreparationSystem`은 선소비 전의 입력 및 산출 수량을 검사한다. `CrafterDecisionSystem`은 기존 전력 승인과 최소 공급률을 함께 검사한다. 진행 중인 묶음과 배출은 기존 규칙으로 처리한다. 실제 소비와 결과는 기존 Execution 및 StateApply에서만 처리한다.

## 레시피 변경

- `RecipeInitSystem`과 `RecipeConfigLoader`가 양수 고유 레시피 ID, Crafting 기능 건물 ID, 등록된 아이템/유체와 중복 없는 입력, 산출량과 MaxStack을 검증한다. 공개 설정은 `RecipeRegistry`와 정의/재료/출력 버퍼다. 주 아이템 산출은 슬롯 0이다. 행 배열 순서는 레시피 ID가 아니다.
- `CrafterRecipeCommandSystem`은 건물 ID와 해금 및 슬롯 생성 가능 여부를 확인한다. 설정 미게시 선택은 대기, 철거 건물/무효 레시피는 기존 상태를 보존하고 소비한다. 유효한 해제는 0슬롯과 빈 Whitelist다.
- 실제 변경은 진행을 초기화하고 요구량별 `ceil(요구량 / MaxStack)` 전용 슬롯을 구성한다. 남은 아이템 재료는 빈 후속 생산품 슬롯으로 옮기며 대기 중 새 제작과 벨트 입고를 막는다. 남은 유체는 폐기한다.
- 새 입력 구조를 만든 틱에는 `CrafterRecipeInputHold`가 벨트/유체 입고 후보를 보류하고 드론 입력 수령 가능량을 0으로 제한한다. 예정 레시피가 붙은 완공 건물도 기존 Command 적용부터 시작한다.
