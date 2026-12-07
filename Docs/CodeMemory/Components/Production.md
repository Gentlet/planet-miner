# 생산 컴포넌트: 채굴·제작·레시피·생산물

- 전체 재료 묶음 검증 뒤 InventorySlotUtility.Consume으로 필요한 품목의 수량을 낮은 슬롯부터 차감한다.

[전체 색인](README.md)

최초 조사: **2026-10-03 C# 정적 소스**. 2026-10-06 도메인 분리의 생산 결과 공개 시점을 현재 소스와 대조했다. Unity 실행·컴파일·테스트·장면 연결은 이번 문서 감사에서 검증하지 않았다. `CrafterStatusEnum` 같은 enum과 일반 C# 설정 목록은 독립 ECS 컴포넌트에 포함하지 않는다.

2026-10-04 공사 운송 제거에 따라 Product 버퍼의 공사 수령 Reader 설명을 갱신했다. 일반 생산·출고·철거 경로는 유지한다.

생산은 Preparation과 Power가 작업과 공급을 준비한 뒤 Decision이 실행/출력을 승인한다. Execution의 ProductResult는 건물 Apply가 출력 슬롯에 더하며 EndBuilding 이후 드론 생산품 운반에서 조회한다. 벨트 출고 판단은 다음 틱부터 가능하다. 공통 건물 생성이 직접 스폰과 완공에 슬롯을 구성한다.

2026-10-07 F-014에서 중복 재료 거부·초기화 중단·전체 재료 확인 후 소비를 갱신했다. 해당 변경은 Unity 컴파일 확인과 관련 EditMode 32/32로 검증했으며 문서 전체/Play Mode/baked prefab 검증으로 확대 해석하지 않는다.

2026-10-04 철거 승인 상태와 앞단 동작 중단 계약을 반영했다. 이전 조사 당시의 정적 분석과 이번 실행 검증의 범위를 구분한다.

2026-10-15 Power 분리/Task 8.6~8.7에서는 Preparation의 작업 판단·수요와 Power의 공급을 연결했다. 배정량은 이번 틱 소비로 확정하고 Miner/Crafter 진행은 공급으로 제한한다. 무전력 신규 제작은 재료를 보존하고 진행 중 상태를 유지하며 완료 출력은 기존 공간 검사 뒤 허용한다. 이번 준비/결정 분리·공통 Fatal·Job 의존성 변경은 Unity 컴파일 completed/failed false/errors 없음/compilationFailed false·Editor ready/비컴파일/비리로드·최신 runtime/Editor DLL과 관련 선택 EditMode 170/170(실패·생략·불확정 0)으로 확인했다. Play Mode·베이킹·Player 빌드·성능은 미수행이다. 이전 157/157은 준비/결정 분리 전의 별도 실행이다. 연구/충전·Play Mode·Player 빌드·성능은 이번 검증 범위에 포함하지 않는다. [전력 계약](PowerGrid.md)을 따른다.

## MinerWorkPreparation

- 공통 생성/완공이 비활성으로 부착한다. MinerWorkPreparationSystem만 자원 인덱스/Fence와 생산품 조건을 읽어 CanMine/TargetResource를 작성한다. Resource Reader 등록도 이 시스템이 소유한다.
- enable은 이번 틱 준비 완료이며 CanMine=false도 정상 준비 결과다. 수요 Writer와 BuildingDecision이 읽고 다음 Preparation이 갱신한다. 철거/Disabled의 준비는 초기화하며 실물·자원량은 변경하지 않는다.

## CrafterWorkPreparation

- 공통 생성/완공이 비활성으로 부착한다. CrafterWorkPreparationSystem만 고체/유체 재료 자격과 진행 상태로 CanStartCraft/CanAdvance를 작성한다. 완료 상태는 진행 수요 0이며 완료 출력/표시 상태는 작성하지 않는다.
- enable은 준비 완료다. 수요 Writer는 이 결과를 읽고 Building의 CrafterDecisionSystem은 공급을 함께 읽어 실행·완료 출력·상태 후보를 작성한다. Execution만 재료·진행·실물을 변경한다.

## MinerState

불러오기에서는 공개 전 World에서 채굴 진행과 제작의 선소비/진행 상태, 생산품 슬롯을 복원한다. 복원한 연구 해금과 건물 ID에 맞는 선택 레시피로 입력 슬롯을 구성한 뒤 저장 재고를 넣는다. [저장 명세](../../Specifications/GameSaveAndStartup.md)

- **종류·부착 대상·목적:** 일반 `IComponentData`; 완공된 Miner 엔티티의 `MiningSpeed`와 미처리 작업량 `Progress`를 보관한다. [정의](../../../Assets/Scripts/Components/Production/Mining/MinerComponents.cs).
- **생성·초기화:** 공통 건물 생성 경로가 `MiningSpeed = speed > 0 ? speed : 1`, `Progress = 0`으로 추가한다. 같은 엔티티에 `MinerWorkPreparation`, `MinerDecision`, `ProductResult`, `ProductSlotElement`, `BuildingItemOutputDecision`도 구성한다. 실제 부착은 EndBuilding 재생 시점이다. [초기화](../../../Assets/Scripts/Common/BuildingLifecycleUtility.cs).
- **읽기·쓰기와 단계:** `MinerDecisionSystem`(BuildingDecision)의 쿼리·Job 입력에 포함되며, `MinerExecutionSystem`(Execution)이 활성 `MinerDecision`을 가진 채굴기의 `Progress`를 직접 갱신한다. 준비/결정 Job은 이 상태 값을 변경하지 않는다. [판정](../../../Assets/Scripts/Systems/Buildings/Preparation/MinerWorkPreparationSystem.cs), [실행](../../../Assets/Scripts/Systems/Buildings/Execution/MinerExecutionSystem.cs).
- **처리:** 대상 자원과 미소비 결과를 재확인한 뒤 `유효 채굴 속도 × PowerFrameUtility.GetPoweredDeltaTime`(유효 속도는 `ResearchRewardUtility.EffectiveSpeed`가 기본 MiningSpeed에 `1 + ResearchStatBonuses.MiningSpeed`를 곱한 값)을 더한다. 이 시간은 공통 DeltaTime 상한에 공급률과 배정/요청 에너지 비율 중 작은 값을 곱하며 준비되지 않은 수요/공급은 0이다. `Progress >= 1`이면 **한 틱에 최대 한 번** 1을 차감하고 슬롯 0의 `ProductResult` 한 개를 기록한다. 반복문으로 누적 작업량 전체를 처리하지 않으므로 차감 뒤에도 `Progress >= 1`이 남을 수 있다.
- **결합 계약·대기:** 출력이 다른 품목이거나 1스택 한도에 도달했거나 자원이 없으면 Decision이 비활성화되어 기존 진행도를 보존한다. 유한 자원은 완료 한 번에 `ResourceNode.Amount`를 1 줄이고 고갈 자원 삭제만 EndBuilding ECB에 기록한다. 무한 자원 설정이어도 판정·실행의 `Amount > 0` 조건은 유지한다.
- **종료:** 개별 사이클에서는 컴포넌트를 제거하지 않는다. 채굴기 철거로 건물 엔티티가 EndBuilding에서 삭제되거나 World가 종료되면 함께 사라진다. 철거와 겹친 완료 결과의 폐기 정책은 [ProductResult](#productresult)를 따른다.

생산 Decision은 이번 틱 공급에서 `PowerTimeRatio = min(SupplyRatio, AllocatedEnergy / RequestedEnergy)`를 기록한다. 기존 양수 수요/배정/공급률 자격과 비율 계산은 구분한다. Miner/Crafter Execution은 자기 DeltaTime clamp 뒤 비율을 곱하며 전력 원본 Lookup을 다시 읽지 않는다. 비율이 0이어도 이미 완료된 출력의 기존 처리는 유지한다. 이 값은 다음 Decision에서 덮어쓰는 실행 입력이며 영속 공급 상태가 아니다.

제작/채굴 준비와 제작 실행의 공통 registry는 IJobChunk 지역 `RegistryBufferReadCache`에서 처음 필요한 시점에 취득해 chunk 안에서 공유한다. enabled mask와 기존 직렬/병렬 실행 방식은 유지하며 누락 버퍼의 반환/필수 접근 실패를 대체하지 않는다. 같은 원칙을 건물 수요/입고 예약/연구/생성 요청에도 적용한다.

## MinerDecision

- **종류·부착 대상·목적:** `IComponentData, IEnableableComponent`; Miner 엔티티의 이번 판정 결과 `CanMine`, `TargetResource`, `PowerTimeRatio`를 전달한다. 요청 엔티티가 아니다. [정의](../../../Assets/Scripts/Components/Production/Mining/MinerDecisions.cs).
- **생성·초기화:** 공통 건물 생성 경로에서 기본값으로 추가하고 비활성화한다. EndBuilding 이후 다음 Decision부터 판정 대상이 된다. [생성](../../../Assets/Scripts/Common/BuildingLifecycleUtility.cs).
- **Producer·단계:** MinerDecisionSystem(BuildingDecision)은 MinerWorkPreparation의 준비 여부/자격/대상과 PowerSupplyResult를 읽어 실행 결정을 작성한다. 완료된 기존 진행은 전력 없이 확정할 수 있고 새 진행은 배정이 필요하다. 자원 탐색은 반복하지 않는다. [판정](../../../Assets/Scripts/Systems/Buildings/Decision/MinerDecisionSystem.cs).
- **작업 자격:** MinerWorkPreparationSystem은 유효 자원, 빈 ProductResult, 같은 품목의 출력 실물과 MaxStack 여유로 자격을 준비한다. 이 자격으로 수요를 준비하며 BuildingDecision이 공급을 반영한다.
- **Consumer·반영:** `MinerExecutionSystem`(Execution)은 활성 결정만 조회하고 `CanMine`, 대상 존재, 잔량, 미소비 결과를 다시 확인한다. 자원이 같은 틱에 다른 채굴기로 고갈된 경우도 여기서 진행을 중단한다. 실행은 단일 워커 Job이며 `MinerState`·`ResourceNode`·`ProductResult`를 직접 변경한다. [실행 시스템](../../../Assets/Scripts/Systems/Buildings/Execution/MinerExecutionSystem.cs).
- **반복·종료:** Execution은 이 결정을 비활성화하지 않는다. 다음 Decision이 값과 enable 상태를 다시 기록한다. 공간 인덱스/Fence가 없으면 Preparation이 미준비로 남고 BuildingDecision은 실행을 승인하지 않는다. 부착 건물 삭제 또는 World 종료 시 함께 소멸한다.

## CrafterState

유체 레시피의 입력/출력 수량은 `FluidInventoryElement`로 유지한다. `CrafterExecutionSystem`은 고체와 유체 시작 조건을 함께 확인한 뒤 재료를 차감하고, 완료된 유체 수량을 `FluidProductionResult`로 기록한다. `CrafterDecisionSystem`과 `ItemLifecycleApplySystem`은 유체 생산품별 `MaxStack`으로 출력 여유를 확인한다. `FluidTransferDecisionSystem`이 재료 차감 전의 입력 잔량과 망 상태로 입출력 방향을 정한다. `FluidTransportApplySystem`이 확정 이송을 반영한 뒤 `ItemLifecycleApplySystem`이 전체 출력 여유를 확인하고 생산 결과를 소비한다. 이번 틱의 새 생산분, 입고분과 공간은 다음 틱 이송에서 사용한다. `CrafterRecipeCommandSystem`이 실제 레시피 변경을 적용할 때 내부 유체 잔량을 비운다. [공용 파이프 기획](../../Specifications/FluidLogistics.md#이송-페이즈-계약)

취수기 자체 생산은 [취수 생산 페이즈](../../Specifications/FluidLogistics.md#취수-생산-페이즈-분리)를 따른다. 취수 진행도와 생산한 물은 이송 반영 뒤 `WaterIntakeProductionApplySystem`이 기록한다.

- **종류·부착 대상·목적:** 일반 `IComponentData`; Crafter 엔티티의 선택/활성 레시피 ID, `Progress`, `Speed`, `Status`, 재료 선소비 여부인 `IsCraftingActive`를 보관한다. `Status`는 enum 값이고 enable 상태가 아니다. [정의](../../../Assets/Scripts/Components/Production/Crafting/CrafterComponents.cs).
- **생성·초기화:** 공통 생성 시 두 ID는 0, 진행도 0, `Speed = speed > 0 ? speed : 1`, `Status = NoRecipe`, `IsCraftingActive = false`다. 입력은 `Storage(0)`·빈 Whitelist·빈 `BuildingInputSlotElement`/`StorageSlotElement`로 시작한다. [초기화](../../../Assets/Scripts/Common/BuildingLifecycleUtility.cs).
- **Command 쓰기:** `CrafterRecipeCommandSystem`은 새 레시피의 입력 슬롯 계산이 성공한 뒤 진행도/활성 제작을 초기화하고 두 ID를 같은 값으로 쓴다. 남은 입력 수량은 출력 버퍼로 옮기며, 출력 재고가 있으면 `WaitingForByproductOutput`, 없으면 선택 여부에 따라 `Idle`/`NoRecipe`를 기록한다. 현재 런타임은 `ActiveRecipeId` 비교로 레시피 변경을 자동 감지하지 않는다. [변경 처리](../../../Assets/Scripts/Systems/Command/CrafterRecipeCommandSystem.cs).
- **BuildingDecision 읽기·Execution 쓰기:** `CrafterDecisionSystem`은 준비 자격·공급·상태를 읽어 실행/상태 전이 결정을 분리한다. `CrafterExecutionSystem`은 공급에 따른 진행 가능 시간이 양수이고 모든 재료의 소비 가능 여부를 확인한 경우에만 입력 슬롯 수량을 차감하고 제작을 시작한다. 무전력이나 재료 부족이면 보관 수량과 진행도를 보존한다. 진행은 `clamp된 Execution DeltaTime × decision.PowerTimeRatio × 유효 제작 속도 / max(0.01, CraftTime)`만큼 누적하고 1로 제한한다. 유효 속도는 `ResearchRewardUtility.EffectiveSpeed`가 기본 Speed에 `1 + ResearchStatBonuses.CraftingSpeed`를 곱한 값이다. 두 생산 역할의 보너스는 연구 완료가 EndBuilding에 공개한 뒤 다음 틱부터 적용하며, [연구 계약](Research.md)을 따른다. [판정](../../../Assets/Scripts/Systems/Buildings/Decision/CrafterDecisionSystem.cs), [실행](../../../Assets/Scripts/Systems/Buildings/Execution/CrafterExecutionSystem.cs).
- **StateApply·타이밍:** `CrafterStateApplySystem`은 앞선 Decision의 `NextStatus`를 복사한다. Execution이 처음 진행도 1에 도달한 틱에는 그 Decision의 `CanProduceOutput`이 false이므로 이후 Decision에서 출력 가능 판정을 받는다. 시간 간격이 0이어도 이미 완료된 묶음은 출력 공간이 있으면 한 번 기록하고, 없으면 대기한다. 실제 결과를 기록한 Execution은 `IsCraftingActive = false`, `Progress = 0`으로 초기화하며 Status 자체는 쓰지 않는다. 따라서 Status는 같은 틱 Execution 이후 상태를 새로 계산한 값이 아니다. [상태 반영](../../../Assets/Scripts/Systems/Buildings/StateApply/CrafterStateApplySystem.cs).
- **다른 Reader·종료:** 레시피 Command가 입력을 재구성한 제작기에 `CrafterRecipeInputHold`를 `EndCommand`에 공개한다. `BuildingItemInputDecisionSystem`과 `FluidTransferDecisionSystem`은 같은 태그로 그 틱의 입고 후보를 보류한다. 드론의 수령 가능량도 같은 태그로 0을 적용하며 수령 가능한 품목은 그대로 판단한다. 다음 틱 Command가 이전 태그의 제거를 기록해 `EndCommand`에 공개한다. 벨트는 `WaitingForByproductOutput`도 검사한다. 출력이 비어도 Status 해제는 StateApply이므로 해당 틱 입고 판정은 기존 상태를 읽는다. 개발용 `WorldInvariantValidationSystem`은 선택 레시피로 0입력 슬롯의 유효성을 확인한다. 레시피 변경은 선소비 재료를 복원하지 않고, 건물 삭제/World 종료로 상태가 소멸한다. [입고 보류 계약](../../Specifications/FluidLogistics.md#레시피-적용-틱의-입고-보류) / [검증](../../../Assets/Scripts/Validation/WorldInvariantValidationSystem.cs).

## CrafterDecision

- **종류·부착 대상·목적:** `IComponentData, IEnableableComponent`; Crafter 엔티티에 `CanCraft`, `CanStartCraft`, `CanAdvance`, `CanProduceOutput`, `RecipeId`, `RecipeIndex`, `PowerTimeRatio`를 보관하여 Execution에 전달한다. [정의](../../../Assets/Scripts/Components/Production/Crafting/CrafterDecisions.cs).
- **생성·Producer:** 공통 건물 생성 시 비활성화한다. `CrafterDecisionSystem`(BuildingDecision)은 비활성 상태를 무시하는 쿼리로 매번 다시 계산한다. Recipe Registry 및 세 설정 버퍼가 없으면 시스템은 반환한다. [생성](../../../Assets/Scripts/Common/BuildingLifecycleUtility.cs), [판정](../../../Assets/Scripts/Systems/Buildings/Decision/CrafterDecisionSystem.cs).
- **판정 분기:** 잔여물 배출 대기·무효/미선택 레시피·미소비 `ProductResult`는 제작을 막는다. 미착수 시 준비된 재료 자격과 배정을 사용하며 재료 자격 검사를 반복하지 않는다. 진행 중이고 Progress가 1 미만이면 진행을 승인한다. 이미 1 이상이면 레시피의 모든 유효 출력 슬롯이 `현재 개수 + 출력량 <= 품목 MaxStack`인지 확인하여 전체 결과의 출력을 함께 승인한다. 신규 착수와 진행은 출력 공간 부족만으로 차단하지 않는다.
- **CanCraft 의미:** 착수/진행/완료 출력 중 승인된 동작이 있는지 나타내는 요약값이다. 완료 후 출력만 승인된 분기에서도 `CanStartCraft = false`, `CanAdvance = false`, `CanProduceOutput = true`와 함께 `CanCraft = true`를 기록한다. 요약값과 아래 Execution의 개별 동작 분기를 구분한다.
- **Consumer·실제 사용 필드:** `CrafterExecutionSystem`(Execution)은 활성 결정만 조회하고 `CanStartCraft`, `CanAdvance`, `CanProduceOutput`으로 분기한다. 레시피는 같은 틱 Decision이 확정한 `RecipeIndex`로 읽는다. `SelectedRecipeId <= 0` 중단 조건과 실제 재료 재검사는 유지하며 `CanCraft`나 `RecipeId`를 실행 분기 조건으로 사용하지 않는다. Command 이후 Decision과 Execution 사이에는 선택 레시피/registry Writer가 없다. [실행](../../../Assets/Scripts/Systems/Buildings/Execution/CrafterExecutionSystem.cs).
- **enable 의미·소비:** 완료 후 출력 공간이 없을 때는 `CanCraft = false`여도 결정의 enable 상태를 true로 남긴다. 이때 세 실행 동작 플래그는 false다. Execution에서 결정을 비활성화하지 않으며 다음 Decision이 덮어쓴다. 결정을 프레임 끝에 반드시 비활성화하는 일회성 요청으로 해석하지 않는다.
- **결합·종료:** 상태 표시는 별도 [CrafterStateDecision](#crafterstatedecision)이 담당하고, 실물 생성은 [ProductResult](#productresult)를 거친다. 이 결정만으로 재료 삭제나 아이템 생성이 확정되지 않는다. 부착 건물 삭제 또는 World 종료 시 소멸한다.

## CrafterStateDecision

- **종류·부착 대상·목적:** `IComponentData, IEnableableComponent`; Crafter 엔티티의 표시/행동 상태 전이 후보 `NextStatus`를 보관한다. [정의](../../../Assets/Scripts/Components/Production/Crafting/CrafterDecisions.cs).
- **생성·초기화:** 공통 생성 경로가 `NextStatus = NoRecipe`로 추가하고 비활성화한다. `CrafterDecision`과 함께 EndBuilding 이후부터 존재한다. [초기화](../../../Assets/Scripts/Common/BuildingLifecycleUtility.cs).
- **Producer·단계:** `CrafterDecisionSystem`(BuildingDecision)이 선택 레시피, 재료, 진행, 잔여물 및 출력 공간에 따라 `NoRecipe`, `Idle`, `Crafting`, `WaitingForInput`, `WaitingForOutput`, `WaitingForByproductOutput`을 기록하고 활성화한다. 실행 불가 분기도 상태 전이 결정은 활성화한다. [판정](../../../Assets/Scripts/Systems/Buildings/Decision/CrafterDecisionSystem.cs).
- **Consumer·반영:** `CrafterStateApplySystem`(StateApply)의 병렬 Job이 활성 결정의 `NextStatus`를 `CrafterState.Status`에 직접 복사하고 즉시 비활성화한다. 이 비구조 변경은 EndBuilding ECB까지 기다리지 않는다. [반영](../../../Assets/Scripts/Systems/Buildings/StateApply/CrafterStateApplySystem.cs).
- **결합 계약:** Command의 레시피 변경은 `CrafterState.Status`를 직접 설정한다. 이 컴포넌트는 Decision 이후의 전이를 전달하며, 실행 동작 승인이나 완료 결과 생성은 `CrafterDecision`/`ProductResult`가 맡는다. `CrafterStateApplySystem`은 Execution 결과를 재평가하지 않는다.
- **반복·종료:** 적용 뒤 비활성 상태로 엔티티에 남아 다음 Decision에서 재사용된다. 부착 건물 삭제 또는 World 종료 시 함께 사라진다.

## ChangeCrafterRecipeRequest

- **종류·부착 대상·목적:** `IRequestComponent`를 구현한 일반 일회성 요청 컴포넌트; 독립 요청 엔티티에 `TargetCrafter`, `NewRecipeId`를 넣어 레시피 변경·해제를 요청한다. [정의](../../../Assets/Scripts/Components/Production/Crafting/CrafterRequests.cs).
- **생성 경로:** `BuildingInfoSettingsView.ApplyRecipe`는 `HasRecipe`와 선택한 `RecipeId`를 담은 `PlannedBuildingSettings`를 `BuildingInfoController.SubmitSettings`에 전달한다. 제출 자격을 확인한 뒤 `BuildingSettingsUtility.Submit`이 유효한 설정으로 별도 요청 엔티티를 생성한다. 완공 현장의 예정 레시피는 EndBuilding에 변경 요청으로 공개한다. 다음 Command에서 실제 건물 ID와 해금을 확인한 뒤 적용한다. [설정 UI](../../../Assets/Scripts/Input/BuildingInfoSettingsView.cs) / [Controller](../../../Assets/Scripts/Input/BuildingInfoController.cs) / [요청 생성](../../../Assets/Scripts/Common/BuildingSettingsUtility.cs)
- **Consumer 및 준비 검사:** `CrafterRecipeCommandSystem`(Command)이 의존성을 완료한 뒤 메인 스레드에서 처리한다. 음수 ID는 0으로 바꾼다. 철거 승인이 공개된 제작기의 요청은 진행과 입력 재고를 보존한 채 EndCommand에 소비한다. 대상이 유효한 제작기여야 하며 보관, 필터, 입력 슬롯, `StorageSlotElement`와 `ProductSlotElement`가 필요하다. 양수 ID인데 Item/Recipe 설정이 준비되지 않았다면 요청을 유지한다. 해제(0)는 설정이 없어도 처리한다. [소비 시스템](../../../Assets/Scripts/Systems/Command/CrafterRecipeCommandSystem.cs)
- **성공 처리:** 새 슬롯을 계산한 뒤 성공한 경우에만 제작 진행과 활성 상태를 초기화한다. 양수 수량이 남은 입력 슬롯의 품목과 수량을 1번 또는 마지막 출력 슬롯 바로 다음 번호부터 연속해서 출력 후속 슬롯에 기록한다. 기존 입력 버퍼를 비운 뒤 `Storage.SlotCount`, 품목별 입력 슬롯, Whitelist, 두 레시피 ID와 Status를 함께 갱신한다. 같은 ID 요청도 같은 절차를 거친다. 입력 슬롯 계산은 같은 품목 요구량을 합산한 `ceil(요구량/MaxStack)`을 사용한다. [슬롯 계산](../../../Assets/Scripts/Common/BuildingInputSlotUtility.cs)
- **실패·소비·ECB:** 잘못된 대상은 변경 없이 소비한다. 입력 구성 누락·알 수 없는 레시피·슬롯 계산 실패는 오류를 기록하고 기존 진행/슬롯/버퍼를 보존한 채 소비한다. 기존 컴포넌트/버퍼 변경은 Command에서 직접 적용하고 요청 삭제는 EndCommand ECB에 기록한다. 해당 ECB 시스템이 없는 독립 실행 경로에서는 임시 ECB를 즉시 재생한다.
- **결합과 종료:** 잔여 입력 수량은 같은 제작기의 출력 슬롯으로 옮긴다. 이미 선소비한 재료는 되돌리지 않는다. 처리 완료 및 거부 요청은 삭제하고 설정 대기 요청은 다음 Command에서 다시 확인한다.

## RecipeRegistry

- **종류·부착 대상·목적:** 필드 없는 일반 `IComponentData`; World의 단일 레시피 설정 엔티티를 식별한다. 같은 엔티티에 세 버퍼 `RecipeConfigElement`, `RecipeIngredientElement`, `RecipeOutputElement`가 붙는다. [정의](../../../Assets/Scripts/Components/Production/Crafting/RecipeConfigComponents.cs).
- **생성·초기화:** `RecipeInitSystem`(Initialization)이 Resources 또는 JSON 입력을 읽고 재료 품목, 아이템 또는 유체 출력, 작성된 부산물, 정의 ID의 양수·유일성과 생성 설정의 필수 ID 13000001~13000005를 확인한 뒤 엔티티와 세 버퍼를 직접 게시한다. 파일 누락·빈 목록·파싱/게시 검증·필수 ID 실패는 로그·설정 미게시·즉시 SimulationFatalError이며 기본 레시피로 대체하지 않는다. 사전 등록도 제품 Init에서 읽기 전용 세 버퍼를 RecipeConfigData로 복사하고 ValidateConfig와 ValidateRequiredRecipes로 필수 버퍼·품목·출력·ID를 확인한다. `ParseJson`/`PublishConfig`의 명시적 부분 데이터 게시와 `CreateDefaultConfig`는 격리 구성용으로 유지하며 파일 실패 경로에서는 호출하지 않는다. [초기화](../../../Assets/Scripts/Systems/Initialization/RecipeInitSystem.cs), [로드·게시](../../../Assets/Scripts/Config/RecipeConfigLoader.cs).
- **사전 등록·실패:** 자동 Init은 기존 단일 Registry의 세 버퍼를 읽기 전용으로 확보하고 행 순서/전체 필드를 보존한 RecipeConfigData 목록에 한 번 복사한다. 공통 ValidateConfig와 필수 ID 검증이 통과하면 원본 Registry를 재사용하고 자신을 비활성화한다. 버퍼 부재나 입력 검증 실패는 기존 원본을 삭제/보충하지 않고 로그·즉시 Fatal로 차단한다. 공개 초기화/게시 API는 기존 Registry가 있으면 입력 처리 또는 새 엔티티 생성 전에 예외로 거부한다. 게시 도중 실패하면 그 호출에서 생성한 미완성 엔티티만 삭제한다.
- **F-014 입력 실패:** 파싱과 공개 게시에서 레시피 내부 중복 품목을 거부하며 JSON 재료 수량의 `int` 범위 초과도 거부한다. 공개 Loader는 검증 예외를 전달한다. `InitializeRecipeRegistry`는 입력 검증 예외를 로그와 즉시 `SimulationFatalError`로 바꾸고 `Entity.Null`을 반환하며 설정을 게시하지 않는다. 자동 Init은 실패/중단 오류 뒤 비활성화하여 기본 레시피로 재시도하지 않는다. 앱 종료 대신 기존 `GameSimulationGroup`의 전체 실행 차단을 사용한다.
- **F-013 품목 계약:** 생성 JSON의 재료·주생산품·부산물은 itemId/outputItemId를 ItemConfig로 해석한다. 등록되지 않은 품목 ID를 거부한다. 파싱·공개 게시·사전 등록은 같은 enum 품목 검사와 출력 계약을 사용하며 참조 범위 밖의 원본 재료/출력 행도 품목 검사에서 제외하지 않는다. 후반 오류도 Registry 생성 전에 거부하며 제품 Init은 기존 오류 전달을 사용한다.
- **F-015 번호 계약:** 정의 ID는 명시적 양수이고 전체 입력 안에서 유일하다. JSON의 번호 누락(0)·0·음수·중복은 공통 `ValidateRecipeId`로 파싱/공개 게시/사전 등록에서 거부하며 번호 자동 부여나 우선 정의 선택은 하지 않는다. 제품 Init의 기존 예외→로그/Fatal 경로를 사용하고 잘못된 사전 등록 원본은 보존한다. 생성 설정의 필수 13000001~13000005의 존재는 전체 초기화의 별도 검사이며 격리 최소 게시에 추가하지 않는다. 서로 다른 ID의 동일 생산품은 허용한다.
- **Reader·단계:** `CrafterRecipeCommandSystem`(Command), `CrafterWorkPreparationSystem`(Preparation), `CrafterDecisionSystem`(BuildingDecision), `CrafterExecutionSystem`(Execution)이 Registry에서 설정 엔티티를 찾고 필요한 버퍼를 읽는다. 개발용 `WorldInvariantValidationSystem`(Synchronization OrderLast)도 0입력 슬롯의 유효성을 확인할 때 조회한다. Reader Job은 읽기 전용 BufferLookup과 `state.Dependency`를 사용한다.
- **수명·소유:** 설정 엔티티와 버퍼는 ECS World가 소유한다. 레시피 정의와 재료/출력 버퍼는 게시 후 World 종료까지 불변이며 런타임 교체/삭제/재등록은 지원하지 않는다. 같은 RecipeConfigElement의 IsUnlocked는 가변 해금 상태다. ResearchConfigInitializationSystem이 ResearchRewardUtility.InitializeFromProgress로 초기 해금/기존 완료 연구를 반영하고, ResearchProgressApplySystem이 새 완료의 해금을 EndBuilding에 기록한다. 상세 Writer/공개 계약은 [연구 계약](Research.md)을 따른다. Init 시스템이 비활성화되거나 제거되어도 설정 엔티티를 따로 삭제하지 않는다. 별도 Persistent NativeContainer를 호출자가 Dispose하는 구조가 아니다.
- **탐색 연결:** [RecipeConfigLookupUtility](../../../Assets/Scripts/Common/RecipeConfigLookupUtility.cs)의 `TryGetRecipe`는 ID로 레시피 행을, `TryGetRecipeIndex`는 같은 행의 원본 버퍼 인덱스를 반환한다. 게시 시 ID가 유일하며 버퍼 인덱스와 열거 순서는 보존된 입력 순서를 따른다. `RecipeConfigElement.TryGetPrimaryOutput`은 선택된 레시피의 출력 범위에서 주생산품을 찾는다. 조회는 호출자가 전달한 버퍼를 사용한다.

## RecipeConfigElement

- **종류·부착 대상·목적:** `IBufferElementData`, 내부 버퍼 용량 0; Recipe Registry 엔티티의 레시피 목록 요소다. `Id`, 제작 가능 건물의 `BuildingId`, `CraftTime`, `ConditionFlags`, 재료/출력 버퍼 내 시작 인덱스와 개수, 가변 해금 상태 `IsUnlocked`를 보관한다. [정의](../../../Assets/Scripts/Components/Production/Crafting/RecipeConfigComponents.cs).
- **생성·초기화:** `RecipeConfigLoader`가 JSON 순서로 일반 C# 목록을 만든 뒤 `PublishConfig`에서 ECS 버퍼로 복사한다. JSON 파싱, 직접 게시 및 사전 등록은 공통 `ValidateConfig`에서 제작 시간이 유한한 양수인지, 전체 재료 행의 수량이 양수인지 확인한다. 정의 ID의 양수/유일성과 재료/출력 범위를 검사한다. 직접 게시와 사전 등록은 해당 `BuildingId`에 제작 기능이 있는지 검증한다. 유체 레시피는 이 건물에 유체 제작 역할도 필요하며, 아이템 또는 유체 출력이 필요하다. 사전 등록 실패 시 원래 버퍼를 보존한다. [파싱·게시](../../../Assets/Scripts/Config/RecipeConfigLoader.cs).
- **Reader·단계:** `CrafterRecipeCommandSystem`은 ID와 재료 범위로 입력 슬롯을 계산한다. `CrafterDecisionSystem`은 재료·출력 범위를 판정하고 `CrafterExecutionSystem`은 선소비·진행·결과 기록에 사용한다. 개발용 검증 시스템은 선택 레시피의 `IngredientCount == 0`인지 확인한다. [Command](../../../Assets/Scripts/Systems/Command/CrafterRecipeCommandSystem.cs), [Decision](../../../Assets/Scripts/Systems/Buildings/Decision/CrafterDecisionSystem.cs), [Execution](../../../Assets/Scripts/Systems/Buildings/Execution/CrafterExecutionSystem.cs).
- **현재 필드 의미:** `ConditionFlags`는 현재 JSON 로더가 0으로 기록하며 제작 시스템에서 조건 판정에 사용하지 않는다. 입력 JSON의 `conditions` 목록 존재만으로 실행 조건이 구현된 것은 아니다. `CraftTime`은 Execution에서 다시 최소 0.01초로 제한하여 사용한다.
- **조회/결합.** `TryGetPrimaryOutput`은 첫 `IsByproduct == false` 출력을 찾고 없으면 첫 출력을 사용한다. `HasRequiredIngredients`는 현재 재료 행의 요구량이 양수인지 확인하고 이후 행에 같은 품목이 있으면 거부한다. 유효한 요구량은 해당 품목의 저장 수량과 비교한다. 실제 실행의 출력 슬롯은 해당 레시피 출력 범위 내 순번이다. ID 검색은 첫 일치이며 버퍼 인덱스와 레시피 ID를 혼동하지 않는다. [조회 유틸리티](../../../Assets/Scripts/Common/RecipeConfigLookupUtility.cs).
- **수명·소비:** 일회성 결과가 아니며 정의 필드는 게시 후 불변이다. IsUnlocked는 초기화/연구 완료 Writer가 갱신하는 상태이고, 완료 해금은 EndBuilding 공개 뒤 다음 틱부터 제작 자격에 반영한다. 제작 한 번이 끝나도 항목을 삭제하거나 수량을 변경하지 않는다. 같은 Registry 엔티티의 재료/출력 버퍼 범위를 계속 참조하며 World 종료 때 ECS가 해제한다.

## RecipeIngredientElement

- **종류·부착 대상·목적:** `IBufferElementData`, 내부 버퍼 용량 0; Recipe Registry 엔티티에서 모든 레시피의 재료 항목을 연속 보관한다. `ItemType`, `Amount`는 실물 엔티티 참조가 아닌 설정값이다. 각 레시피의 `IngredientStart/IngredientCount`로 범위를 구분한다. [정의](../../../Assets/Scripts/Components/Production/Crafting/RecipeConfigComponents.cs).
- **생성·초기화:** `RecipeConfigLoader`는 JSON 수량을 `long`으로 읽고 `int` 범위 밖이면 거부한다. 제작 시간과 재료/출력 수량은 양수여야 하며 생략된 주생산품 수량은 1이다. 생성 설정의 `itemId`를 ItemConfig에서 기존 enum 인덱스로 해석한다. None·미정의 품목은 공개 게시/사전 등록도 거부한다. 같은 레시피의 중복 재료는 파싱/게시/사전 등록에서 거부하고 유효 행의 입력 순서를 유지한다. 게시 후 버퍼는 읽기 전용이다. [로드·게시](../../../Assets/Scripts/Config/RecipeConfigLoader.cs).
- **Command Reader:** `CrafterRecipeCommandSystem → BuildingInputSlotUtility.TryCalculate`가 같은 품목 요구량을 합산한다. 등록 품목·양수 수량·유효 MaxStack·전체 슬롯 상한을 확인하고, 품목 최초 등장 순서로 필요한 수의 전용 입력 슬롯을 계산한다. 계산 실패 시 레시피 변경 전 상태를 유지한다. [슬롯 계산](../../../Assets/Scripts/Common/BuildingInputSlotUtility.cs).
- **Preparation Reader:** CrafterWorkPreparationSystem은 RecipeConfigLookupUtility.HasRequiredIngredients로 품목별 요구량과 슬롯 수량을 비교한다.
- **Execution Reader:** CrafterExecutionSystem은 모든 재료를 확인한 뒤 슬롯 수량을 낮은 슬롯 번호부터 차감한다.
- **수명·결합:** 레시피 변경은 이 전역 버퍼를 수정하지 않고 Crafter의 입력 구성을 바꾼다. Init 제거 후에도 살아 있으며 World 종료 시 ECS가 해제한다. 실제 입고 수량은 [StorageSlotElement](ItemsAndStorage.md#storageslotelement)가 소유한다.

## RecipeOutputElement

- **종류·부착 대상·목적:** `IBufferElementData`, 내부 버퍼 용량 0; Recipe Registry 엔티티에 `ItemType`, `Amount`, `IsByproduct`로 레시피별 출력 설정을 연속 보관한다. 각 레시피의 `OutputStart/OutputCount` 범위를 사용한다. [정의](../../../Assets/Scripts/Components/Production/Crafting/RecipeConfigComponents.cs).
- **생성·초기화:** `RecipeConfigLoader`는 아이템 출력이 있을 때 첫 요소를 주생산품(`IsByproduct = false`), 뒤의 요소를 JSON 순서의 부산물(true)로 만든다. 없는 부산물은 생략/null/빈 목록이며 None 행으로 표현하지 않는다. 생략된 주생산품 수량은 1이며 명시한 출력 수량은 JSON 입력, 직접 게시, 사전 등록 모두 양수여야 한다. 각 출력의 실제 품목·양수 수량과 레시피 내 슬롯 역할을 게시 전에 확인한다. TableBuilder는 XML 변환 시, Unity는 새 게시와 사전 등록 검증 시 각 산출량이 해당 품목의 MaxStack 이하인지 확인한다. 게시 후 불변이며 World 종료까지 유지한다. [파싱·게시](../../../Assets/Scripts/Config/RecipeConfigLoader.cs).
- **Decision Reader:** `CrafterDecisionSystem`은 유효 품목/양수 출력만 대상으로 `outIdx` 슬롯의 현재 슬롯 수량와 출력 수량을 더하여 MaxStack을 검사한다. 한 출력이라도 공간이 부족하면 완료된 제작의 전체 출력 승인을 보류한다. Item 원본 버퍼의 한도를 읽고 버퍼가 없으면 용량 0으로 처리한다. [판정](../../../Assets/Scripts/Systems/Buildings/Decision/CrafterDecisionSystem.cs).
- **Execution Reader:** `CrafterExecutionSystem`은 완료·출력 승인 시 같은 범위를 순회하여 유효 출력마다 `ProductResult(ItemType, Amount, slotIndex: outIdx)`를 기록한다. 실행의 슬롯은 `IsByproduct` 값을 재분류해서 정하지 않고 범위 내 순번을 그대로 사용한다. [실행](../../../Assets/Scripts/Systems/Buildings/Execution/CrafterExecutionSystem.cs).
- **조회 결합:** 레시피 정의는 RecipeId로 조회한다. `RecipeConfigElement.TryGetPrimaryOutput`은 주어진 정의의 출력 범위에서 `IsByproduct`로 주생산품을 찾는 API다. 실제 생성/보관/출고는 정의의 출력 범위와 슬롯 0 우선 정책을 사용한다. [레시피 조회](../../../Assets/Scripts/Common/RecipeConfigLookupUtility.cs), [출고](../../../Assets/Scripts/Systems/Buildings/Decision/ProductItemOutputDecisionSystem.cs).
- **소비·종료:** 제작이 끝나도 설정 요소를 소비하지 않는다. 출력 예정 수량은 `ProductResult`, 실제 출력 대기 아이템은 `ProductSlotElement`에 별도로 표현된다. 설정 버퍼 메모리는 Registry 엔티티/World 수명에 속한다.

## ProductResult

- **종류·부착 대상·목적:** `IBufferElementData`, 내부 버퍼 용량 4; 생산 건물에 부착된 임시 결과 버퍼다. `ItemType`, `Count`, `SlotIndex`는 아직 생성되지 않은 생산물의 종류·실물 개수·출력 슬롯을 표현한다. [정의](../../../Assets/Scripts/Components/Production/ProductResults.cs).
- **생성·Producer:** 공통 건물 생성 경로가 Miner/Crafter에 빈 버퍼를 추가한다. `MinerExecutionSystem`은 채굴 완료 때 슬롯 0에 개수 1을, `CrafterExecutionSystem`은 제작 출력 승인 때 각 출력 순번에 레시피 수량을 기록한다. 두 경로 모두 버퍼에는 직접 쓰고 실제 아이템은 만들지 않는다. [생성](../../../Assets/Scripts/Common/BuildingLifecycleUtility.cs), [채굴](../../../Assets/Scripts/Systems/Buildings/Execution/MinerExecutionSystem.cs), [제작](../../../Assets/Scripts/Systems/Buildings/Execution/CrafterExecutionSystem.cs).
- **소비와 공개:** `ProductResultApplyJob`이 미소비 결과를 생산품 슬롯에 합산하고 결과를 한 번 소비한다. 합산 실패는 중단 오류를 기록한다. 건물 단계의 출고 결정은 먼저 끝났으므로 생산 직후의 출력 재고는 EndBuilding 뒤 드론과 다음 틱 출고에서 사용한다.

## ProductSlotElement

비어 있지 않은 생산품 슬롯의 번호, 품목과 수량이다. 번호순이며 슬롯 0은 주생산품이다. 건물 Apply가 승인 생산 결과를 더하고 벨트 출고 또는 드론 픽업이 수량을 차감한다. 철거 승인 뒤에는 연결된 반출이 원본 수량을 먼저 비우고, 철거 확정은 빈 재고를 확인한 뒤 진행한다. [수량과 공개 경계](../../Specifications/ItemInventory.md) / [철거 계약](../../Specifications/DroneDemolition.md#승인과-재고-회수)
