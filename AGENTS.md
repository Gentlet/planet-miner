# Planet Miner 코드 지도

## 프로젝트 개요

`planet miner`는 격자 기반 2D 채굴·공장 시뮬레이션 Unity 프로젝트다. 현재 소스는 Architecture V2 기반이며, Unity Entities의 unmanaged 컴포넌트와 `ISystem`/Burst Job을 중심으로 구성한다. 설정 로드 일부와 시스템 그룹, 개발용 검증에는 managed 시스템을 사용한다.

이 지도는 2026-09-28에 작성하고 2026-10-06 건물·드론 도메인 분리까지 현재 소스 계약을 갱신했다. 현재 구현 범위는 아이템 수명주기, 벨트·저장·채굴·제작·분배/합류, 청크 자원 생성과 바닥 선택, 프리팹 DB 베이킹, 건물 배치 검증·공사 현장 생성·자재 요구 관리·현장 취소·완공 건물 직접 스폰과 드론 작업 생성·배정·현장 공급 예약이다. 기존 공사 자재 운송/수령/예약 처리는 제거했으며 새 드론의 행동 신호 기반 실물 인계·도착량·예약 정산을 연결했다. 드론 경로 평가/이동/관측/도착과 최소 비상 귀환을 구현했으며 자동 픽업은 [픽업 계약](Docs/Specifications/DronePickup.md)에 연결했으며 자동 납품/완료량은 [납품 계약](Docs/Specifications/DroneDelivery.md)에 연결했다. 정상 귀환/정거장 전환과 수요 기반 출고는 [귀환/출고 계약](Docs/Specifications/DroneReturnAndDispatch.md)을 따르며 실제 전력 충전은 [충전 계약](Docs/Specifications/DroneCharging.md)을 따른다.

`Assets/Scenes/V2 Test Scene.unity`를 빌드와 Editor 편집의 공통 진입 장면으로 사용한다. 전역 `ProjectSettings/EditorBuildSettings.asset`와 Windows 빌드 프로필에서 이 장면 하나를 활성화한다. 메인 장면은 `Assets/Scenes/V2 Test Scene/sub.unity`를 자동 로드하며, SubScene에 건물·아이템·자원·드론 프리팹 DB Authoring이 있다. 메인 카메라는 생성 완료 청크의 바닥 메시를 표시하고, `V2FloorBiomePreview`는 기본 비활성 진단으로 둔다. Editor에서는 이 메인 장면을 열어 작업하고 Play Mode Start Scene에도 지정한다. 시작 장면 지정은 Editor별 로컬 설정이다.

V2 메인 장면의 시작 화면은 초기 청크 접수, 주 시설/초기 지급 접수, GameSimulationGroup을 보류한다. `새 게임`은 기존 초기화를 시작하고, `불러오기`는 월드/생산/연구/공사와 진행 중인 드론 배정/화물/예약/철거를 별도 World에 복원해 검증 뒤 공개한다. 정식 배포 전에는 같은 개발 버전에서 저장한 진행의 복원만 호환 요건으로 삼는다. 수동 저장 범위와 단일 슬롯 교체 계약은 [게임 저장과 시작 진입](Docs/Specifications/GameSaveAndStartup.md)을 따른다.

2026-09-29 F-037 기록은 공사 완료의 건물 생성/제작기 연결 당시 검증 범위다. 현재 Task 9.22의 주 시설·초기 지급 부트스트랩은 [부트스트랩 명세](Docs/Specifications/GameBootstrap.md)를 따른다. 연구 재료/전력 진행과 최소 완료/내부 자동 회수는 [연구 계약](Docs/CodeMemory/Components/Research.md)을 따른다. 연구 완료 보상/실제 해금/속도 보너스를 연결했으며 연구/작업 표시와 건물 정보/설정/영역별 운반 UI는 저장 V2 장면의 Editor Play 결과로 완료를 기록했다. 전환 당시의 [기능 대응과 검증 이력](Docs/architecture%20v2%20plan/V2%20Transition%20History.md#저장-장면에서-확인한-시나리오)에 실제 V2 저장 장면/Baker/제품 시작/입력 및 표시의 Task 10C.2 확인 항목을 연결했다. 입력/카메라 공통 기반의 현재 범위는 아래 월드 입력 절을 따른다. enum·요청 필드·프리팹·JSON·계획이 존재하는 것과 제품 흐름에서 이를 사용하는 것은 구분한다.

현재 사용자 지시와 검증한 소스를 기억·문서보다 우선한다. `.agents/` 및 `Docs/architecture v2 plan/`의 계획은 설계 배경으로 참고하고, 현재 동작은 컴포넌트, 쿼리, 업데이트 순서, 실제 호출 관계로 확인한다. 코드 확인 결과와 실제 실행으로 검증한 결과를 구분해 보고한다.

## 문서 기준과 탐색·출력 규칙

- 이 `AGENTS.md`를 프로젝트 공통 설계·안전 규칙, 현재 코드 지도, 검색·출력 및 Unity CLI 검증 절차의 기준 문서(canonical source)로 둔다. 외부 `planet miner.md`는 시작 경로·Git 환경과 여기서 다루지 않는 고유 제약을 보관한다. 아래 상세 문서의 적용 범위를 확인하고, 같은 규칙의 전문을 다른 파일에 복제하지 않는다.
- 이미 컨텍스트에 제공되거나 이번 작업에서 읽은 동일한 지침은 변경되지 않았다면 다시 전문 출력하지 않는다. 지침 변경이나 컨텍스트 소실이 있으면 필요한 부분을 다시 확인한다.
- 대상 파일이나 심볼을 알고 있으면 저장소 전체 검색부터 시작하지 않는다. 기본 순서는 **파일명/경로 확인 → 정확한 심볼 검색 → 해당 메서드·초기화·직접 의존 구간 확인 → 필요한 경우에만 범위 확대**다. `rg --files`로 후보 경로를 좁히고, 리터럴 심볼에는 `rg -n -F`를 사용한다.
- 일반 코드 탐색은 대상이 속한 `Assets/Scripts/` 하위 경로와 관련 `Assets/Editor/` 테스트로 제한한다. 현재 `Assets/UI/`는 없다. 범위를 넓힐 때는 누락된 호출자, 변경된 데이터 계약, 실패한 테스트 등 이유를 정한다. 파일 목록·크기는 후보 선정에 사용하며 목록 전체의 내용을 읽을 이유로 삼지 않는다.
- `.meta`, `.unity`, `.prefab`, `.asset`, `Packages/`, `UIElementsSchema/`는 해당 형식·참조·직렬화·패키지 문제가 작업과 직접 관련 있을 때만 탐색한다. `Library/`, `Temp/`, `Logs/`, `.git/`도 일반 소스 검색에서 제외하고 진단 근거가 있을 때 필요한 경로만 연다. `Assets/Resources/Config/`는 관련 설정 의미를 확인할 때 추가한다. 파일 삭제나 Git 추적 제외를 뜻하지 않는다.
- 검색 결과가 많거나 출력이 잘리면 출력 한도를 늘리지 말고 경로·심볼·검색어를 좁힌다. `Get-Content -Raw ... | Select-String`은 사용하지 않는다. 줄 단위 `rg -n` 또는 `Select-String -Path`로 검색한 뒤 필요한 구간만 읽는다.
- 이미 읽은 대형 파일이 변경되지 않았다면 다시 전문 출력하지 않는다. 심볼·변경 구간과 필요한 직접 의존 부분만 확인한다. 다른 작업자의 변경이나 컨텍스트 소실이 의심되면 해당 파일의 변경 여부를 확인한다. 긴 작업의 인계 요약에는 읽은 경로·심볼, 확인한 계약과 남은 의문을 남겨 재탐색을 줄인다.
- CodeMemory 전체를 읽지 않는다. 현재 작업 영역에 직접 대응하는 문서만 읽고, 다른 영역은 변경된 계약이나 실패 근거가 생겼을 때 관련 절만 추가한다. 구버전 문서의 심볼은 현재 소스에 존재하는지 먼저 확인한다. 문서의 "함께 확인할 영역"은 해당 변경 종류에 적용하며, 모든 의존 문서를 연쇄적으로 읽으라는 뜻이 아니다. 테스트도 관련 사례의 초기화·헬퍼·assertion부터 확인한다.
- 대량 원본 로그는 컨텍스트에 재출력하지 않고 필요한 경우 파일로 보존한다. 성공 결과는 최종 상태·통계만, 실패는 실패명·메시지·관련 스택만 출력한다. 요약 과정에서 실패·경고·생략·미완료 상태를 숨기지 않는다.
- 코드 구조나 계약이 바뀌면 그 변경에 해당하는 AGENTS/CodeMemory 절의 갱신 필요성을 확인한다. 국소 변경을 이유로 모든 문서와 과거 기록을 재감사하지 않는다.

## 에이전트 검수 실행

- 게임 코드 또는 동작에 영향을 주는 에셋을 변경하면 [V2 코드 검수 실행 규칙](Docs/Development/CodeReviewWorkflow.md)에 따라 관련 페이즈와 데이터 계약의 독립 검수를 수행한다. 모든 역할을 매번 실행하지 않는다.
- Codex 검수 프로필은 `.codex/agents/*.toml`이다. 문서 검수는 GPT-6.1 Terra / xhigh, 그 외 일반 Codex 검수는 GPT-6 Luna / xhigh, 경계 통합 검수는 GPT-6.2 Sol / xhigh를 사용한다. 메인 에이전트의 모델은 변경하지 않는다.
- 작업 자격/준비 상태/전력 수요/초기화 Writer나 Decision의 선택/자격/후보 판단 또는 입력 계약이 바뀌면 `decision_review`를 선택한다. Preparation만 변경된 경우에도 준비 데이터의 직접 소비자를 함께 확인한다.
- 새 처리 흐름/조건 분기/메서드 구조나 역할 명명, 주석 또는 그 설명 대상인 소유권/페이즈/수명/실패 정책이 바뀌면 검수 실행 규칙의 가독성/주석 검수를 한 번 요청한다. 직접 영향을 받는 기존 주석과 설명 누락도 포함한다. 로컬 Claude Code 프로필을 사용할 수 있으면 우선 호출하고, 사용할 수 없으면 같은 검수 기준으로 Codex 대체 절차를 따른다.
- 문서는 메인 에이전트가 작성/갱신한다. 문서의 의미/계약/검증 상태 변경이나 코드/계약 변경에 따른 문서 갱신 필요성에는 `documentation_contract_review`를 선택하여 최신성/갱신 누락, 문서 간 모순, 코드와 명세의 불일치, 링크/경로를 읽기 전용으로 확인한다. 문서 diff가 없어도 직접 영향을 받는 기존 문서를 포함하며 상세 호출/생략 기준과 수정/재검수 절차는 위 실행 규칙을 따른다.
- 메인을 제외한 동시 검수 상한은 6개다. 평소에는 변경에 필요한 역할만 3~4개 선택하며, 작은 변경은 필요한 역할이 더 적으면 그 수만 실행한다. 여러 페이즈/데이터 경계에 걸친 변경은 필요한 경우 5~6개까지 동시에 실행한다. 검수자는 읽기 전용 분석만 수행하고, 메인이 승인된 작업 범위의 수정과 필요한 Unity 검증을 관리한다. 사용자 지시가 이 실행 규칙보다 우선한다.
- 그룹/공개 시점/Writer/소유권/예약/Fatal/공유 자료 의존성이 바뀌거나 중요한 검수 이견이 있으면 `boundary_review`를 포함한다. 결과는 같은 검수 버전의 근거로 판정하며 미확인/실패를 통과로 간주하지 않는다.
- 서브 에이전트는 페이즈 규칙 충돌의 근거와 영향을 메인에게 보고한다. 충돌하는 구현 방식이 사용자 요청/승인에 포함됐거나 요구사항을 충족하려면 예외가 필요한 경우, 메인은 최초 승인이 있더라도 충돌과 영향을 알리고 예외를 재확인할 때까지 해당 작업을 보류한다. 경고 후 확인한 같은 범위의 결정은 재사용한다. 에이전트가 자체 선택한 위반 구현을 기존 규칙에 맞게 고치는 경우와 상세 절차는 [페이즈 규칙과 충돌하는 요청](Docs/Development/CodeReviewWorkflow.md#페이즈-규칙과-충돌하는-요청)을 따른다.
- 문서/에이전트 설정만 변경한 경우에는 게임 페이즈 검수나 Unity 컴파일을 기계적으로 실행하지 않는다. 문서는 문서 검수 호출 조건을 따르고, 설정은 문법/로드/경로와 변경 범위를 확인한다.

## 반복 작업 재사용

- `workflow_reuse`는 작업 기록을 대조해 재사용 가치가 있는 절차를 찾고, 근거가 충분하면 스킬이나 툴 초안을 제작하고 검증한다. [프로필](.codex/agents/workflow_reuse.toml)의 모델은 GPT-6.2 Sol / medium이다.
- 사용자가 재사용 검토를 요청했거나, 작업을 마무리할 때 명령을 조합한 검증, 수동 자료 정리, 실패 후 복구처럼 과정이 남는 절차를 수행했다면 호출한다. 현재 요청에서 한 번 수행한 절차도 과거 요청과 대조한다. 기존 검수와 작업 완료 판정은 각자의 기존 규칙을 따른다.
- 메인은 현재 요청의 수행 기록과 같은 채팅의 관련 이전 요청을 전달한다. 다른 채팅은 같은 프로젝트의 확인 가능한 작업 요약, 검증 기록, 사용자 제공 자료에서 필요한 부분을 찾는다. 서브 에이전트가 직접 조회할 수 없는 자료는 메인이 접근 가능한 근거만 전달하고, 확인하지 못한 범위를 결과에 남긴다.
- 메인은 기존 스킬과 툴의 위치, 초안 파일의 작업 범위를 지정한다. 이 역할은 그 범위에서 샘플로 검증하고, 메인이 결과와 기존 도구와의 중복을 확인해 반영한다. 게임 코드 검수자의 읽기 전용 계약은 [V2 코드 검수 실행 규칙](Docs/Development/CodeReviewWorkflow.md)을 따른다.

## 실행 단계와 시스템 지도

2026-10-06 건물·드론 도메인 실행 그룹을 분리했다. 사용자가 확정한 1A·2A·3A·4B·5A·6A 규칙은 아래 현재 실행 계약에 반영한다. 완료된 품질 평가·검증 문서는 2026-10-12 사용자 요청으로 제거했으며, 본문에 남은 과거 실행 수치를 새 검증이나 현재 전체 동작 보장으로 확대하지 않는다.

Initialization에서 설정/초기 청크 요청과 필수 준비 뒤 부트스트랩 요청을 준비한다. SimulationSystemGroup 아래 GameSimulationGroup은 다음 순서로 각 그룹을 한 번씩 실행한다.

```text
Command → EndCommand → Preparation
        → PowerSimulation: Decision → Reservation → Execution → StateApply → EndPower
        → BuildingSimulation: Decision → Reservation → Execution → StateApply(마지막 완공)
        → EndBuilding
        → DroneSimulation: Decision → Reservation → Execution → StateApply
        → SimulationCommit: EndSimulation
        → Synchronization
```

- 건물 입출고·생산 수량과 철거 확정 환급량·건물 생성/삭제는 EndBuilding까지 확정되어 같은 틱 드론 입력으로 보인다. 기존 공급원 종류와 품목 제한은 유지한다. 유체는 [이송 페이즈 계약](Docs/Specifications/FluidLogistics.md#이송-페이즈-계약)에 따라 Building의 Decision/Reservation/Execution/StateApply에서 후보/배정/적용 계획/실제 수량을 처리한다. 새 생산분, 입고분, 빈 공간은 다음 틱부터 사용하고, 연결 및 망 분리 정산은 기존 ECB 재생 뒤 EndBuilding에서 수행한다.
- 각 도메인은 한 번만 실행한다. 건물의 이번 틱 입고 자재를 재차 생산 판단하지 않는다. 드론은 드론 실행 전 계획을 모두 준비하며, 드론 처리 도중 새 수집품이나 새 공간을 기존 계획에 추가하지 않는다.
- 작업·경로·배정과 행동 결과는 EndSimulation에 공개한다. 새 작업·배정·경로는 다음 틱부터 사용한다.
- 완공은 BuildingStateApply 마지막에서 판단한다. 이번 틱 드론의 마지막 납품·방해물 회수는 다음 틱 완공 판정에 반영된다. 이번 틱 완공된 건물은 드론에 보이지만 자체 생산·출고는 다음 틱부터 한다.
- GameSimulationGroup은 틱 시작에 PrefabDatabaseReady, 건물·아이템·레시피·자원/바닥 설정 엔티티와 필수 버퍼 및 ResearchStatBonuses, SimulationFatalError를 검사한다. 중간 EndBuilding에서 오류가 확정되어도 현재 틱은 끝까지 수행하고 다음 틱부터 차단한다. 현재 틱 전체 rollback은 보장하지 않는다. Power 검증 실패는 EndPower에서 공통 SimulationFatalError의 StopScope=RemainingDomains로 게시하여 이번 틱 Building/Drone도 건너뛴다.

| 그룹 / 소스 위치 | 시스템과 책임 |
| --- | --- |
| Initialization / Systems/Initialization | 설정/초기 청크를 준비하고 필수 Ready/프리팹 뒤 `GameBootstrapInitializationSystem`이 부트스트랩 요청을 한 번 접수한다. 실물 공개는 기존 StateApply 종료 경계를 따른다. |
| Command / Systems/Command | 청크/자원 요청, 레시피 변경, 배치/철거 승인/공사 취소와 전역 연구 선택/변경을 처리한다. ResearchSelectionCommandSystem은 접수 순서의 모든 유효 선택을 단일 Burst Job으로 처리하고 EndCommand에 최종 활성 ID/Disabled 포함 로컬 주기 초기화/개별 결과를 공개한다. EndCommandEntityCommandBufferSystem이 마지막에 현장/자원 생성과 반환/요청 소비를 확정한다. |
| Preparation / Systems/Buildings/Preparation | 공급/검증 scratch 초기화 뒤 MinerWorkPreparation/CrafterWorkPreparation/ResearchWorkPreparation에 전력 외 작업 자격을 작성하고 전력 요청을 준비한다. 활성 소비 역할은 양수 요청이며 전력 부족으로 의도를 지우지 않는다. DroneWorkerObservationPreparationSystem은 마지막 이동/배터리/수행자 상태를 다음 드론 판단의 관측으로 준비하며 정상 귀환 중 양수 배터리의 새 배차 자격을 허용한다. |
| PowerSimulation / Systems/Power | Decision은 선택/가용량, Reservation은 망/예산/연료 계획, Execution은 계획을 검증한 뒤 연료 슬롯 수량을 차감하고 공급을 게시한다. StateApply/EndPower는 망 변경의 공개와 공급·연료 Writer 완료를 보장한다. |
| BuildingDecision / Systems/Buildings/Decision, Items/Decision | 기존 이동·입출고·라우팅·아이템 생성 자격을 판단한다. MinerDecisionSystem/CrafterDecisionSystem은 준비 자격과 공급을 읽어 실행/완료 출력·상태 후보를 작성한다. |
| BuildingReservation / Systems/Buildings/Reservation | 기존 저장 슬롯/출고·라우팅 경합을 중재한다. EndPower에서 비워진 연료 공간을 이번 틱 입고에 사용한다. |
| BuildingExecution / Systems/Buildings/Execution | 벨트와 생산 진행/재료 선소비를 처리한다. Miner/Crafter/Research는 확정 공급률·에너지 한도 내에서 진행하고 무전력 신규 착수는 재료를 보존한다. 완료 결과 확정은 전력 때문에 막지 않는다. |
| BuildingStateApply / Systems/Buildings/StateApply, Items/StateApply, Construction/StateApply | 건물 입출고 수량, 라우팅과 월드 아이템/건물 수명주기를 적용한다. ConstructionLifecycleApplySystem은 마지막 완공을 담당하며 EndBuilding은 건물 도메인의 마지막 직접 자식이다. |
| DroneDecision / Systems/Drones/Decision | DroneStationNetworkDecisionSystem 뒤 DroneFlightDecisionSystem이 현재 정거장/현장으로 경로와 이동 의도를 준비한다. DroneTaskDecisionSystem은 생성/무효화/경로 의도와 배정 후보를 작성한다. 그 뒤 DroneActionRequestDecisionSystem은 공개된 수집/납품 도착에서 자동 요청을 접수하고 자기 결과만 소비하며 DroneItemTransferDecisionSystem은 행동 자격을 작성한다. DropCargo도 공개된 도착 뒤 실제 셀을 사용하고 0 배터리 방출을 허용하며 새 목표 선택 자격은 바꾸지 않는다. 작업 후보는 이번 틱 정거장 대표/범위로 망을 필터하고 부분 footprint 겹침을 허용한다. 일반 반입/반출은 별도 계획 버퍼에 작성한다. DroneStationAutomationDecisionSystem은 Task Decision 뒤 실제 도착의 Dock/Store와 실행 가능한 수요의 Activate를 접수하고 자기 결과만 소비한다. |
| DroneReservation / Systems/Drones/Reservation | DroneTaskReservationSystem은 적재 재배정 뒤 공급/회수/반입/반출을 수행자당 하나 선택하고 현장 수량을 중재한다. 선택된 일반 운반만 단일 Burst Job에서 무효/고아/미인계 확보량 반환 후 목표 잔량 안에서 승인한다. 일반 운반의 최종 감량/거부 반환과 확보 인계/배정 공개는 기존 Publish가 담당한다. DroneReturnReservationSystem은 작업 선택 뒤 정상 귀환 차단을 별도 scratch에 기록한다. DroneStationActivationReservationSystem은 실제 작업 승인/확보를 제외한 잔여 수요로 자동 출고를 제한한다. 환급 전량을 수납할 수 없어진 철거 작업도 Task Reservation 결과로 출고를 차단한다. 둘 다 기존 Station Lifecycle Reservation의 요청/슬롯 중재보다 앞선다. |
| DroneExecution / Systems/Drones/Execution | DroneItemTransferExecutionSystem은 OrderFirst로 건물 종료 상태 기준 실물·수량·공간 계획을 준비한다. DroneTaskExecutionSystem은 생성/경로 명령과 순번/유지 경로 결과의 EndSimulation 기록을 소유한다. DroneMovementExecutionSystem은 실제 위치/격자/렌더/거리 소비/활동/도착 및 중단 결과를 소유한다. |
| DroneStateApply / Systems/Drones/StateApply | DroneTaskLifecycleApplySystem은 의도 최종 재검사/종료/연결/삭제 보류와 행동 인계/실제 성공량 정산을 담당한다. DroneMovementApplySystem은 그 뒤 같은 배정/revision/action의 도착 상태만 EndSimulation에 기록한다. DroneTaskAssignmentPublishSystem은 OrderLast로 기존/일반 운반 배정을 최종 검사해 감량/거부 확보량을 반환하고 유형별 확보 기록/수행자 연결을 EndSimulation에 기록한다. 기존 Station Lifecycle Apply는 작업 Publish 뒤 정박/수납/출고와 양방향 보관 관계/요청 결과를 같은 EndSimulation에 기록한다. |
| SimulationCommit / Systems/Commit | EndSimulationEntityCommandBufferSystem이 드론 작업·경로·배정·결과 및 종료 삭제를 확정한다. |
| Synchronization / Systems/Synchronization | 최상위 OrderLast로 최종 Commit 뒤에 실행한다. Belt/Building/Item/ResourceSpatialSyncSystem, PowerGridConnectionSyncSystem, DroneStationSpatialSyncSystem이 원본 ECS로 맵을 재구축하며 WorldInvariantValidationSystem은 내부 OrderLast다. |

정박 충전은 [충전 계약](Docs/Specifications/DroneCharging.md)을 따른다. DroneChargingPreparationSystem이 정거장의 이번 틱 충전 버퍼를 작성한 뒤 기존 BuildingPowerDemandPreparationSystem만 합산 수요/enable을 작성한다. Power가 확정 소비/공급을 게시하고 DroneChargingExecutionSystem이 이동 처리 뒤 정박 배터리/활동을 갱신한다. 이번 틱의 충전량은 다음 틱 Decision부터 사용한다. float 단위 미만으로 이미 충전된 양은 기존 DroneBatteryState의 FractionalCharge로 보존하고, 새 배정과 합쳐 실제로 확보한 가용값만 게시한다. 이동/역할 전환은 잔량을 보존하며 전력 환급/재배분은 하지 않는다.

[지하 운송](Docs/Specifications/UndergroundTransport.md)은 한 쌍의 현장을 함께 완공하고 입구 소유의 벨트 운송품과 양 끝이 참여하는 유체망을 기존 Building 페이즈에서 처리한다.

### 페이즈 배치와 시스템 명명

- 새 시스템은 처리 대상과 데이터 변경 책임을 먼저 정하고 기존 실행 그룹에 배치한다. Initialization은 Unity의 별도 상위 그룹이며, Command 이후의 사용자 정의 체인은 GameSimulationGroup 안에 있다. 기능별 그룹 추가나 재배치는 기존 실행·공개 경계에 영향을 주는 구조 변경으로 다룬다.
- 시스템 이름은 `대상·책임 + 처리 역할 + System`으로 작성한다. 그룹은 `*Group`, Job은 `*Job`으로 구분한다. 아래 표는 이름 선택 기준과 현재 예외이며, 접미사와 단계 소속을 일대일 대응으로 해석하지 않는다. 실제 처리 책임은 위 시스템 지도와 현재 소스를 따른다. 기존 이름의 차이를 일괄 rename 지시로 해석하지 않는다.

| 소속 / 역할 | 이름 기준과 현재 예외 |
| --- | --- |
| Initialization | 현재 `*InitializationSystem`, `*InitSystem`, `*LoadSystem`, `*BootstrapSystem`을 사용한다. 로드·게시 책임과 BuildingConfigLoadSystem.cs의 예외는 아래 초기화 절을 따른다. |
| Command | `*CommandSystem`. 외부 입력과 시스템 내부에서 전달한 요청을 처리한다. |
| Preparation | `*PreparationSystem`. 전력 외 작업 자격과 요청 근거를 준비 컴포넌트에 작성한다. |
| Decision | `*DecisionSystem` |
| Reservation | `*ReservationSystem` |
| Execution | `*ExecutionSystem`. 진행도·재료 선소비 등 원본 값도 소유 계약에 따라 변경한다. |
| StateApply | 주된 책임에 맞춰 `*ApplySystem`, `*StateApplySystem`, `*LifecycleApplySystem`을 사용한다. 이 역할들은 상호 배타적이지 않다. |
| 공개 기록 | `*PublishSystem`. 현재 DroneTaskAssignmentPublishSystem은 DroneStateApply 마지막이며 별도 Publish 페이즈는 없다. ECB 기록과 실제 Playback 공개를 구분한다. |
| ECB 종료 경계 | `End*EntityCommandBufferSystem` |
| Synchronization / 인덱스 재구축 | `*SpatialSyncSystem` |
| Presentation / 표시 | `BeltCornerPresentationSystem`, `FluidPipePresentationSystem` |
| Synchronization / 정합성 검사 | `*ValidationSystem`. 현재 WorldInvariantValidationSystem이 그룹 마지막에 있다. |

- 실제 소속은 `UpdateInGroup`, 같은 그룹 내부 순서는 `UpdateBefore`/`UpdateAfter`/`OrderFirst`/`OrderLast`와 Job 의존성으로 확인한다. 그룹을 가로지르는 순서는 같은 부모의 도메인 그룹 사이에 선언한다. 폴더와 이름만으로 순서를 단정하거나, 그룹 순서만으로 Job 완료와 NativeContainer 안전성을 가정하지 않는다.

### 도메인별 실행 계약

DroneTaskCandidateDecisionElement는 Decision이 매 틱 Clear하고 다시 만드는 순수 후보다. DroneTaskPendingPublicationElement는 Reservation이 선택한 후보 스냅샷·Quantity·CommittedQuantity와 Publish의 PublicationQueued를 소유한다. PublicationQueued는 ECB 기록 완료이며 실제 공개 완료와 다르다. 미공개 CommittedQuantity는 다음 Reservation의 해제까지 보존하고 공개 기록은 다음 Reservation에서 제거한다. 현장 ReservedQuantity는 활성 개별 예약과 아직 공개되지 않은 CommittedQuantity를 포함한다. 후보 Clear가 예약 해제 근거를 제거하지 않는다.

드론 작업 관리에서 DroneTaskDecisionSystem은 생성·무효화·경로 의도와 배정 후보를 작성한다. DroneTaskExecutionSystem은 전달된 의도의 대상 생존·타입·중복·경로 스냅샷을 검사하며 작업 필요 여부를 새로 탐색하지 않는다. DroneTaskLifecycleApplySystem의 무효화·종료 정리는 전달된 의도와 이미 Closed인 작업 참조를 반영한다. 행동 신호 인계와 성공량 정산은 아래 행동 계약을 따른다. 적재품 재배정은 신규보다 먼저 최초 OriginalTaskCreationSequence 순서로 선택하며, 신규 공급 대표 PlacementStamp→CreationSequence, 회수/일반 반입/일반 반출 대표 CreationSequence와 두 대표의 CreationSequence 비교 규칙을 적용한다. 공통 적재량은 DroneCapacityState가 소유한다. 철거 선회수는 기존 반출/회수를 재사용한다. 환급 집결은 비공급 선두 생성 순번 비교에 참여하고 재료 운반에 필요한 전원과 수납량을 한 번에 확보한다. 공통 적재량의 초기화/연구 Writer 계약은 유지한다.

드론 행동은 DroneActionRequestUtility.Submit의 World 접수 순서로 적용한다. DroneExecution이 EndBuilding의 슬롯 수량과 화물을 기준으로 계획하고 Lifecycle이 월드 실물의 생존·Destroy·대상/버전과 슬롯의 품목·수량을 재검사한다. 성공량만 배정·화물·도착량·예약·행동 번호에 반영하며 결과는 EndSimulation에 게시한다. 출발 예산은 정거장 재고 출고와 공유하고 도착 예산은 별도로 차감한다. [아이템 수량 보관 계약](Docs/Specifications/ItemInventory.md)

안전 방출은 현재 활성·비취소 현장의 회전 footprint 외부만 허용한다. 현재 셀이 내부이면 외부 평가자의 Direct/IsDropPositionSearch 결과를 기다리며 Reachable/HasDropPosition/DropPosition을 검사한다. None/Unreachable은 적재 대기다. 최종 Drop은 선택 목표==요청 위치==관측 격자 셀과 현장 외부를 검사한다. 새 현장이 막으면 Retargeting으로 돌려 실물을 보존한다. 예정 위치 버퍼·기록 helper는 없으며 월드 아이템 생성도 Decision/최종 Apply에서 현장 내부를 거부한다.

건물 철거는 Command 승인 뒤 일반 입출고·생산을 중단한다. 철거 root에 연결된 반출과 벨트 회수만 원본을 비운다. 환급 건설비 전량을 운반할 드론과 창고 슬롯을 확보하고 전원이 도착하면 실행 요청을 EndSimulation에 공개한다. BuildingLifecycleApplySystem은 다음 EndBuilding에 삭제와 확정 환급량을 게시하고, 같은 틱 Drone Lifecycle이 화물로 인계한다. 조건 변동은 건물과 원본을 보존하고 재시도한다. 취소는 확인 공개까지 가능하며 이미 실은 화물은 납품한다. 정거장 드론 이관과 소유권·예약 수명은 [철거 계약](Docs/Specifications/DroneDemolition.md)을 따른다.

현재 드론 관리에는 Task 9.3.1의 생성 유틸리티와 Task 9.3의 명시적 출고/정박/수납 요청 처리가 있다. 실제 경로/이동/거리 소비/지속 관측과 최소 비상 귀환은 [이동 계약](Docs/Specifications/DroneMovement.md)을 따른다. 자동 픽업은 도착 공개 다음 틱 기존 인계 경로를 사용한다. 자동 납품/완료량은 [납품 계약](Docs/Specifications/DroneDelivery.md)을 따른다. 정상 귀환/정거장 전환과 수요 기반 출고는 [귀환/출고 계약](Docs/Specifications/DroneReturnAndDispatch.md)을 따른다. 실제 전력 충전은 [충전 계약](Docs/Specifications/DroneCharging.md)을 따르며 연구 Writer는 후속이다. [드론 계약](Docs/CodeMemory/Components/DroneLogistics.md), [건설 명세](Docs/Specifications/ConstructionAndDroneSupply.md)를 따른다. 기존 통합 4사례와 기존 142사례는 이전 여섯 phase의 별도 실행 기록이며 새 구조의 검증으로 합산하거나 소급 해석하지 않는다.

2026-10-15 Task 9.1은 [드론 상태 전이·Lifecycle Owner 계약](Docs/Specifications/DroneLifecycle.md)을 문서로 확정했다. 작업·배정·예약·화물은 기존 소유자를 유지하고, 수행자 자체 상태·배터리·관측의 후속 Writer와 공개 경계를 구분한다. 1A~6A의 엄격한 수납 자격, 충전 경유의 완충 전/연속 배차, 정상/비상 귀환과 실제 중단 시 예약 해제·화물 보존을 적용한다. 이 계약 완료는 실제 정거장·이동·충전 구현이나 새 실행 검증의 완료가 아니다. 슬롯 수·충전 수치·적재량 초기화의 남은 결정은 해당 후속 Task에서 다룬다.

[공통 적재량 초기화 계약](Docs/CodeMemory/Components/DroneLogistics.md#드론-공통-설정-초기화)은 2026-10-22 사용자 확정 6A(설정값 3/공통 Fatal/유효한 기존 singleton 보존)를 따른다. Task 9.3의 DroneConfigInitializationSystem이 carryingCapacity와 최대 배터리를 한 번 게시한다. 개발 마일스톤 Phase7 등의 숫자는 런타임 그룹 개수를 뜻하지 않는다.
2026-10-22 Task 9.2는 [정거장 네트워크 명세](Docs/Specifications/DroneStationNetwork.md)를 따른다. 공통 건물 생성은 주 시설·정거장에 역할/결정/공개 연결을 부착한다. BuildingConfig의 종류·티어별 단일 DroneStation.RangeInChunks와 회전 footprint 긴 변으로 정사각형 활동 영역을 계산한다. 음수 Range는 0, 홀수 여백은 양의 축에 1셀을 더 두며 long 합산을 사용한다. 무전력 참가·공유 셀 연결·PlacementStamp 대표 Entity를 적용한다. DroneDecision의 이번 틱 결과를 DroneStationNetworkApplySystem이 EndSimulation에 공개한다. DroneStationSpatialSyncSystem은 공개 연결/건물 원본으로 맵을 재구축하고 같은 singleton의 Fence를 완료한 뒤 재할당/해제한다. 작업 망 필터는 현재 틱 NetworkDecision을 사용한다. 수용량은 기존 정거장 보관 계약을 따른다. 정상 귀환/정거장 전환은 귀환/출고 계약에 연결했고 실제 충전은 충전 계약에 연결했고 철거 시 전원분 전용 수납 공간 확보와 실제 재배치는 [정거장 철거 계약](Docs/Specifications/DroneStationDemolition.md)을 따른다.

## 핵심 데이터와 변경 규칙

2026-11-05 원본 프로젝트에 Unity 6000.6.8f1 업그레이드와 검증한 수정사항을 반영했다. 이 절의 아래 재임포트/전체 EditMode 기록과 WorktreeEvidence 링크는 검증용 워크트리에서 수행한 결과다. 원본에서는 별도로 컴파일과 관련 EditMode 고유 185/185 통과, 실패/생략/불확정 0을 확인했다. [원본 검증 결과](Logs/Codex/Unity668Promotion/OriginalVerification.json) / [반영/백업 목록](Logs/Codex/Unity668Promotion/manifest.json)

공통 프리팹 생성은 `RuntimePrefabLifecycleUtility.Instantiate`로 런타임 루트에 `PendingPrefabSceneDetach`를 기록한다. EndCommand/EndBuilding/EndSimulation은 기존 ECB 재생 뒤 같은 경계 안에서 생존한 루트/LinkedEntityGroup 전체의 `SceneTag`/`SceneSection`과 일회성 표식을 제거한다. 장면에 직접 배치된 엔티티와 프리팹 원본은 표식이 없어 장면 수명을 유지한다. 시뮬레이션 실물은 제품 End* 경계에서 World 수명 전환을 마친다. 시작을 보류한 복원 World에서는 전용 ECB를 재생한 뒤 같은 수명 전환 유틸리티를 호출하고 인덱스 재구축을 거쳐 공개한다. 연결 버퍼를 모두 수집한 뒤 구조 변경하며, 같은 ECB에서 삭제된 자식 참조는 제외한다.

2026-11-05 Unity 6000.6.8f1에서 SubScene Inspector의 ForceReimport 경로로 주 시설/시작 아이템 삭제를 재현하고 위 경계에서 실물 수명을 분리했다. 수정 후 두 차례 실제 재임포트에서 같은 주 시설 Entity, 아이템 130개, 자원 23개와 보관/Owner 관계를 보존했으며 첫 재임포트 뒤 새로 생성한 벨트도 두 번째 재임포트 후 유지됐다. 건물/아이템/자원/드론 DB가 각각 1개이고 각 DB의 Prefab 참조 11/9/4/1개가 모두 유효함을 확인했다. 기존/신규 렌더링과 Ready 1/Fatal 0/정합성 위반 0도 확인했다. 기존 내용의 재임포트 검증이며 실행 중 설정/DB 스키마 변경의 재검증 계약을 확장하지 않는다. [Play 결과](Logs/Codex/Unity668Promotion/WorktreeEvidence/SubScene-lifetime-fixed-play-result.json)

관련 EditMode는 128개 자식의 수집 버퍼 확장을 포함한 새 수명 회귀 12/12, 부트스트랩 27/27, 건물 생성 11/11, 자원 생성 10/10, 드론 생성 6/6 통과다. 아이템 생성/철거는 14/16이며, 남은 제작 시작 실패 2건은 같은 Unity 버전에서 이번 수명 수정을 제외한 대조 실행에서도 재현됐다. [경계 회귀](Logs/Codex/Unity668Promotion/WorktreeEvidence/SubScene-lifetime-regression.json) / [관련 결과](Logs/Codex/Unity668Promotion/WorktreeEvidence/SubScene-lifetime-related-editmode.json) / [자원/드론 결과](Logs/Codex/Unity668Promotion/WorktreeEvidence/SubScene-lifetime-resource-drone-editmode.json) / [수정 전 대조](Logs/Codex/Unity668Promotion/WorktreeEvidence/SubScene-lifetime-baseline-crafting.json)

이후 제작 시작 실패 2건의 원인을 레시피 해금 전제가 빠진 격리 fixture로 확인했다. RecipeRegistry 초기 게시값은 잠금 상태이고 해당 제작 파이프라인에는 연구 해금 Writer가 없으므로 Preparation은 제작 자격을 내지 않는다. 같은 테스트 World에서 해금값만 바꾸자 재료 선소비와 착수가 이뤄졌다. 해당 철거/선소비 사례에서 기존 AllowAllConfiguredRecipes 헬퍼를 호출하도록 보완한 뒤 아이템 생성/철거 16/16, 제작 실행 6/6, 연구의 잠긴 레시피 변경 거절/완료 후 해금 1/1이 통과했다. 실패/생략/불확정은 0이다. [원인 대조](Logs/Codex/Unity668Promotion/WorktreeEvidence/Crafting-demolition-root-cause-probe.json) / [대상 3사례](Logs/Codex/Unity668Promotion/WorktreeEvidence/Crafting-demolition-fixture-targeted.json) / [관련 23사례](Logs/Codex/Unity668Promotion/WorktreeEvidence/Crafting-demolition-fixture-related.json)

전체 EditMode 첫 실행은 1079건 중 1074건 통과/5건 실패였다. 남은 고아 Owner 사례는 임의 Entity ID를 실제 생성 후 파괴한 핸들로 바꿔 삭제된 소유자 요청을 검증한다. 벨트 직접 실행 사례는 ResearchStatBonuses를 포함한 설정 입력을 준비하고, Phase6 생산/물류 fixture는 Miner/Crafter 준비 그룹과 해금/격리 전력 공급을 준비한다.

정거장 철거의 기존 화물은 StoreCargo 실행 계획의 deliveryAssignment를 DestinationSpace/CountStorageSpace까지 전달한다. 철거 준비 정거장의 드론 공간은 기존 CanReceiveCommittedDroneCargo가 허용한 배정만 계산하며 신규 Decision/자동 출고/예약 호출자는 기본값으로 기존 차단을 유지한다. 실제 소유권 인계와 예약 성공량 정산은 기존 StateApply/EndSimulation 계약을 따른다. 회귀는 기본/관련 없는 배정 거절, 기존 적재 화물 허용, 이관 시작 또는 작업 취소 후 재거절을 확인한다.

수정 후 기존 실패 5건과 새 용량 회귀 2건은 7/7 통과했다. 관련 클래스는 정거장 철거 27/27, 아이템 인계 43/43, 아이템 통합 13/13, 생산/물류 통합 3/3, 건물 철거 19/19로 고유 105/105 통과했다. 앞 세 클래스 뒤 남은 Editor 일시정지를 해제하고 마지막 두 클래스를 이어 실행했으며, 생략/불확정은 0이다. [대상 결과](Logs/Codex/Unity668Promotion/WorktreeEvidence/Remaining-five-targeted.json) / [관련 앞부분](Logs/Codex/Unity668Promotion/WorktreeEvidence/Remaining-five-related.json) / [관련 뒷부분](Logs/Codex/Unity668Promotion/WorktreeEvidence/Remaining-five-related-tail.json)

최종 코드 검토와 반복문 표기 보완 후 전체 EditMode를 다시 실행해 고유 1081/1081 통과, 실패/생략/불확정 0을 확인했다. 추가된 용량 회귀 2건을 포함하며 드론 10/50/100대 부하 사례도 각각 2000틱과 운송 3회를 완료했다. 컴파일/테스트 어셈블리 최신성을 확인했고 전체 실행 시간은 약 15분 40초다. [최종 전체 결과](Logs/Codex/Unity668Promotion/WorktreeEvidence/Unity-6000.6.8f1-all-editmode-fixed-results.json)

주 시설의 자동 생성/시작 지급은 [부트스트랩 계약](Docs/Specifications/GameBootstrap.md)을 따른다. GameBootstrapInitializationSystem은 설정/DB Ready 뒤 요청만 접수하고 GameBootstrapApplySystem이 단일 Burst Job으로 시작 충돌/전체 슬롯을 검사한다. 공통 건물 생성과 주 시설 슬롯 수량/World 완료 기록은 같은 EndBuilding에 공개한다. 기록 없는 기존 주 시설/공간 부족은 보존과 공통 Fatal이며 자원은 유지한다. 부트스트랩은 전력망/충전/활성 수행자 상태를 직접 작성하지 않고 기존 다음 틱 참여/수요 기반 출고를 재사용한다. 같은 EndBuilding에 실제 주 시설을 만들 완공 후보도 검사하며, ConstructionCompletionUtility의 실제 자재/바닥 차단 판정을 완공 소유자와 공유한다.

실제 GameSimulation 계층을 사용하는 자동 통합 검증의 구성/실행 근거/한계는 [드론 통합 검증 이력](Docs/Development/V2DomainVerificationHistory.md#드론-통합-검증)를 따른다. `DroneFullPipelineTests`는 제품 시스템만 기본 등록/정렬하여 실제 경로/이동/인계/석탄 전력/충전과 최종 Synchronization을 실행한다. 설정/초기 실물은 통제된 입력이며 장면/Baker/제품 시작 흐름이나 Play/Player 검증이 아니다. 기존 관측/경로/행동 입력 fixture의 과거 실행 기록과 구분한다.

정거장 철거는 [정거장 철거 계약](Docs/Specifications/DroneStationDemolition.md)의 준비/전원 수량 예약/실제 이관을 거친다. Command의 PreparingStationDemolition은 기존 충전/작업을 보존하며 새 드론 유입/배차를 차단한다. Relocation Decision의 전원 자격과 이동/기존 Station 요청, 단일 Burst Reservation의 전원 수량 매칭, Execution의 실제 출발 관측, Relocation Apply의 이전 결과/취소 정산을 사용한다. 순서상 그 뒤 Station Lifecycle Apply가 실제 수납과 해당 예약 해제를 같은 EndSimulation에 기록한다. Actor Marker가 있는 개체의 이동 의도는 전용 Decision만 쓰고 실물/정박/배터리/이동 Writer는 기존 소유자를 유지한다. Station 소실로 남은 재배치 정박은 기존 Station Lifecycle이 요청 유무와 관계없이 EndSimulation에 해제하고 전용 Decision이 공개 뒤 비행을 재개한다. 충전 경유는 보관 슬롯과 분리한다. 최종 목적지는 전용 슬롯의 스택 최대치에서 재고와 기존 예약을 뺀 여유를 사용한다. 한 멤버가 드론 한 개분을 확보하며 실제 Dock과 Store는 각자의 자격을 공개 원본에서 재검사한다. 전원 수납 실적과 원본의 보관/정박/예약/미정산 Actor가 모두 정리된 실제 드론 확인에만 Pending/ExecutionConfirmed를 EndSimulation 기록하며 다음 EndBuilding에서 삭제한다. 일반 작업의 망 필터는 유지하고 정거장 마무리 철거에만 망 간 대상 접근을 허용한다.

명시 WorldItemRecovery 생성/Existing 승인은 같은 root의 HasExplicitRecoveryIntent로 보존한다. 최초 RecoveryReason은 유지하며, 새 root는 Execution이 생성 ECB에 기록하고 기존 root는 Lifecycle이 성공한 CreationRecorded 요청만 내부 원본에 병합한다. 자동 사유가 종료되어도 명시 의도의 일반 바닥 자격이 유효하면 계속 회수한다. 자동 단독 현장 정리의 수명, root 명시 취소/생성 차단과 외부 결과의 EndSimulation 공개는 유지한다.

일반 바닥의 단일/일회 범위 회수는 [월드 회수 계약](Docs/Specifications/DroneWorldItemRecovery.md)을 따른다. SubmitRecoveryRange는 시뮬레이션 전 접수 시 현재 실물을 한 번 선택하고 실물별 기존 Create 핸들을 반환한다. 이후 유입품은 추가하지 않는다. World 소유 실물의 UserRequested 사유는 실제 벨트가 있는 셀을 제외하고 기존 Task/배정/취소/EndSimulation과 인계 소유자를 재사용한다. 현장/방출/철거의 기존 자동 회수는 유지하며 일반 바닥 전체 자동 회수나 새 영역 원본/공유 인덱스를 추가하지 않는다.

2026-10-28 일반 운반 종료/무효화는 [확보/정산 계약](Docs/Specifications/DroneTransportReservations.md#종료와-무효화)의 1A/2A를 따른다. 다음 DroneDecision의 CompleteTransportTask 의도를 Lifecycle이 최신 수량으로 확인해 Closed를 반영하고, 배정/미정산 확보/행동 참조 정리 뒤 EndSimulation에 삭제한다. Reservation은 무효 인계분과 고아 확보 기록을 반환하되 완료량/화물을 변경하지 않는다. 경로 평가 대기/계획된 충전 경유는 무효화로 만들지 않는다. 진행 중 취소는 [취소/실패 계약](Docs/Specifications/DroneTaskCancellation.md)의 CancelAssignment로 같은 틱 이동/인계를 차단하고 남은 확보를 반환한다. 인계분/배정 존재만으로 취소를 Busy로 거부하지 않는다. 기존 재배정 Publish는 정산된 0 운반 확보 기록을 새 배정과 같은 EndSimulation에 제거해 닫힌 원래 root가 새 보관/방출 이동을 무효화하지 않게 한다. 일반 운반 배정 공개는 기존 Publish에 연결했고 실제 이동 중단의 최소 연결은 9.10에서, 자동 픽업/미수집 확보량 반환은 9.11에서 제공한다. 자동 납품/실제 완료량과 일반 운반 공간 대기는 9.12에서 제공하며 사용자 진행 중 취소는 취소/실패 계약에 연결했고 실제 자동 안전 방출/표시 기반 회수는 [화물 복구 계약](Docs/Specifications/DroneCargoRecovery.md)에 연결했다. 추가 직접 작업은 해당 Producer 후속이다.

2026-10-28 [일반 운반 확보/정산 계약](Docs/Specifications/DroneTransportReservations.md)은 최초 목표량/실제 보관 완료량/미공개 및 진행 중 확보량을 구분한다. DroneTaskReservationSystem은 메인 스레드에서 공급 선두(PlacementStamp→생성 순번)와 회수/반입/반출 선두(생성 순번)를 생성 순번으로 비교한다. 선택분만 단일 Burst Job에 전달하여 무효/고아/미인계 확보량 반환 뒤 목표 잔량 안에서 승인한다. 로컬 선택 예산은 임시 Native 자료이며 추가 원본/영속 캐시는 없다. 미선택 대안은 목표량을 확보하지 않는다. 별도 미인계 버퍼는 Decision이 Clear하지 않고 다음 Reservation 또는 후속 소비자가 정산한다. Assignment Publish는 최종 가능한 양으로 감량/거부분을 즉시 반환하고 Take 후 같은 EndSimulation에 배정/확보 기록/수행자 연결을 공개한다. PublicationQueued는 반복 공개와 정거장 전환을 막으며 실패 뒤 재선택은 다음 Decision이다. 새 공급원 재고/보관 공간 예약은 없다. Progress는 Task Execution이 root와 같은 EndSimulation에 최초 생성하며 이후 실제 납품 실적은 해당 작업 하나에만 귀속한다.

2026-10-27 [작업 계획 계약](Docs/Specifications/DroneTaskPlanning.md)은 현재 위치 네트워크, 같은 망의 출발/도착과 회전 footprint 일부 겹침을 적용한다. 일반 반입/반출의 양수 일회성 요구는 작업과 같은 EndSimulation에 최초 게시하고 중복 요청으로 합산하지 않는다. Decision 전용 계획과 기존 공급/회수 배정 후보를 분리하며 실제 운반/경로 Producer는 후속이다.


2026-10-24 Task 9.4의 [작업 요청 계약](Docs/Specifications/DroneTaskRequests.md)은 현재 공급/제한된 회수/일반 반입/반출의 생성과 root 취소를 기존 Task Decision/Execution/Lifecycle에 연결한다. 생성 순번과 별도인 접수 순번으로 처리하며 중복은 기존 Task를 반환한다. Open과 비종료 배정이 남은 Closed root의 취소를 승인하고 빈 수행자 종료/적재품 보존을 적용한다. Decision 제어 의도와 Lifecycle의 영속 자동 생성 차단을 구분하고 요청 소비/결과/차단 공개는 EndSimulation이다. 입력 요청은 Submit이 시뮬레이션 전에 게시한다. 생성 결과의 deferred Entity는 생성과 같은 ECB에서만 remap한다. 수동 우선순위/일시 중단/재개는 제외한다. Lifecycle은 취소 결과/차단을 기록한 뒤 일반 종료 Closed와 명시 취소 Cancelled를 구분하고 참조가 모두 정리된 종료 root만 삭제한다. 이미 Cancelled인 root의 재취소는 새 생성/복구 revision과 관계없이 거부한다. 배정/화물 복구는 다음 Decision부터 기존 흐름을 사용하며 실제 자동 안전 방출은 화물 복구 계약을 따른다.

2026-10-15 Preparation 이름을 유지하고 준비/실행 결정 컴포넌트를 분리했다. Preparation만 MinerWorkPreparation/CrafterWorkPreparation을 작성하며 enable은 준비 완료이고 작업 불가도 정상 준비 결과다. BuildingPowerDemandPreparationSystem은 이 자격으로 전력 요청을 작성한다. BuildingDecision만 MinerDecision/CrafterDecision/CrafterStateDecision을 작성하고 공급과 완료 출력/상태를 판단한다. Power는 연결/가용량·망/예산·연료 전환/배정 소비·공급을 소유한다. PowerFrameState는 제거하고 공통 SimulationFatalError.StopScope를 사용한다. Power는 RemainingDomains로 같은 틱 Building/Drone을, 기존 오류의 NextTick은 다음 게임 틱을 차단한다. 기초 우선·정격 분담/연료 한도·미사용 배정 소비와 환급/재배분 금지·새 입고/참가자의 다음 틱 참여를 유지한다. 실제 소비할 연료 조건을 모두 확인한 뒤 소비하며 EndPower에 연료 실물/망을 확정한다. 이번 준비/결정 분리·공통 Fatal·Job 의존성 변경은 Unity 컴파일 completed/failed false/errors 없음/compilationFailed false·Editor ready/비컴파일/비리로드·최신 runtime/Editor DLL과 관련 선택 EditMode 170/170(실패·생략·불확정 0)으로 확인했다. Play Mode·베이킹·Player 빌드·성능은 미수행이다. 이전 157/157은 이 분리 전의 실행 기록이다. [전력 명세](Docs/Specifications/PowerGrid.md)를 따른다.

### 공간과 작업 의존성

- ECS 컴포넌트가 원본 상태다. `GridPosition.Value`가 격자 좌표이며 건물·공사 현장은 좌하단 기준점으로 사용한다. `LocalTransform`만 바꾸어 공간 이동을 전달하는 기존 방식은 현재 구조에 없다.
- `BeltSpatialIndex`는 셀→`BeltInfo`, `BuildingSpatialIndex`는 점유 셀→`BuildingInfo`, `ResourceSpatialIndex`는 셀→자원 엔티티, `ItemSpatialIndex`는 셀→복수 월드 아이템을 저장한다. 원본 ECS에서 파생한 검색용 데이터이며 생성·갱신·해제 위치는 다음 수명 관리 절을 따른다. `ChunkMapSystem`은 현재 소스에 없다.
- 인덱스는 Synchronization 이전의 구조 변경을 즉시 반영하지 않는다. 동일 프레임 배치·입출고·스폰 경합은 해당 요청/예약 경계에서 처리하며, 인덱스만 조회하고 이미 반영됐다고 간주하지 않는다.
- 청크 변환은 `Chunks/ChunkUtility`의 floor division, 방향 오프셋은 `DirectionExtensions`, 라우팅 회전·포트 계산은 `RoutingDirectionUtility`를 사용한다. Footprint 정규화·회전 계산은 `Common/BuildingFootprintUtility.GetEffectiveSize`를 사용한다. `BuildingFootprint.Size`는 현장과 완공 건물 모두 방향 적용 전 기본 크기다. 크기 원본은 `BuildingConfigElement.Footprint`이며 건물 종류·티어 조합별로 고정한다. 배치 후보는 Config 크기의 스냅샷이고 다른 크기를 거절한다. 직접 생성의 `(0,0)`은 생략이며 Config를 사용하고 그 외 입력은 Config와 일치해야 한다. DB/타입 기본 크기 fallback은 없다. 동명 확장 메서드도 같은 계산을 호출하며 각 Reader가 한 번 회전한다. 크기 변경은 요청→생성→인덱스의 회전 적용 횟수까지 추적한다.
- 구조 변경은 네 경계에서 확정한다. Command는 EndCommand, 전력망/전환 연료는 EndPower, 건물·일반 아이템·완공은 EndBuilding, 드론은 EndSimulation에 기록한다. Playback과 마지막 Synchronization의 인덱스 갱신을 구분한다. 구조 변경 전후 DynamicBuffer를 보관하지 않고 필요한 경우 복사 후 재조회한다.

### 공유 인덱스와 Fence의 수명·등록 관리

현재 여섯 공유 인덱스의 수명 소유자는 `Assets/Scripts/Systems/Synchronization/`에 있고 SynchronizationGroup에 속한다. 타입·접근 API의 파일 배치는 아래 소스 배치 절을 따른다.

| 공유 인덱스 / Fence | 생성·갱신·해제 소유자 |
| --- | --- |
| BeltSpatialIndex / BeltSpatialIndexFence | BeltSpatialSyncSystem |
| BuildingSpatialIndex / BuildingSpatialIndexFence | BuildingSpatialSyncSystem |
| ItemSpatialIndex / ItemSpatialIndexFence | ItemSpatialSyncSystem |
| ResourceSpatialIndex / ResourceSpatialIndexFence | ResourceSpatialSyncSystem |
| PowerGridConnectionIndex / PowerGridConnectionIndexFence | PowerGridConnectionSyncSystem |
| DroneStationSpatialIndex / DroneStationSpatialIndexFence | DroneStationSpatialSyncSystem |

여섯 Fence 컴포넌트는 `IFenceComponent : IComponentData` 마커를 유지하고 각각 독립적인 `NativeContainerFence State` 값을 소유한다. Reader/Writer 의존성 구현은 State에 공유한다. 수정은 `ref ...ValueRW.State` 또는 수정한 전체 컴포넌트의 SetComponentData로 반영한다. `State.GetReaderDependency().Complete()`는 마지막 Writer만 기다리고 `State.Complete()`는 모든 등록 접근을 완료한 뒤 상태를 초기화한다.

시스템의 `OnUpdate`에서 ComponentLookup/BufferLookup/EntityStorageInfoLookup이 필요하면 `SystemAPI.Get*Lookup`의 생성 코드 캐시를 사용한다. 일반 유틸리티에서는 SystemAPI 생성 코드가 적용되지 않으므로, 소유 시스템의 `OnCreate`에서 Lookup을 생성/보관하고 실제 사용 전에 `Update(ref state)`로 갱신한다. 캐시는 ECS 값의 사본이 아닌 접근 정보이며 기존 RO/RW, Job 의존성, ECB Producer와 Fence 등록을 대체하지 않는다. `DroneStationEligibility`는 세 정거장 소유 시스템이 각각 보관하고 현재 조회/Job 전달 전에 내부 Lookup을 갱신한다.

- **생성·공개:** 소유 시스템의 `OnCreate`가 `Allocator.Persistent` 맵을 생성하고, 새 singleton 엔티티 하나에 인덱스와 초기 Fence를 함께 게시한다. 소비 시스템은 공유 맵을 빌려 사용하며 별도 맵·Fence를 중복 생성하거나 Dispose하지 않는다.
- **내용 갱신:** 소유 시스템의 `OnUpdate`가 Synchronization에서 Clear → Populate를 예약하고 최종 Writer를 등록한다. 원본 엔티티가 0개여도 Clear한다. 맵의 수명과 매 틱 내용 갱신은 서로 다른 책임이다.
- **Reader Job 등록:** 공유 맵을 읽는 Job을 예약하는 시스템이 `state.Dependency`와 `fence.State.GetReaderDependency()`를 결합하고, 반환 핸들을 `fence.State.AddReader(handle)`와 자신의 `state.Dependency`에 등록한다. 예를 들어 Resource Reader Job은 MinerWorkPreparationSystem이, Belt Reader Job은 벨트·입출고·라우팅·예약 시스템이 예약한다.
- **Writer Job 등록:** 공유 맵을 쓰는 Job을 예약하는 시스템이 `fence.State.GetWriterDependency()`로 이전 Writer와 누적 Reader를 의존성에 포함하고, 최종 쓰기 핸들을 `fence.State.SetWriter(handle)`와 자신의 `state.Dependency`에 등록한다.
- **메인 스레드 동기 접근:** 직접 조회 전에 마지막 Writer 완료를 확보한다. BuildingPlacementCommandSystem은 필요한 세 Writer 핸들을 결합하여 완료하고, WorldInvariantValidationSystem은 해당 Fence의 `State.Complete()` 뒤 검사한다. 동기 조회에는 Reader Job 등록을 적용하지 않는다. Clear·Capacity 변경·Dispose 같은 직접 쓰기 전에는 `fence.State.Complete()`로 Writer와 모든 Reader를 기다린다. ECS 컴포넌트 의존성만으로 공유 맵 접근이 동기화된다고 가정하지 않는다.
- **핸들 추적 정리:** `NativeContainerFence.SetWriter`는 새 Writer를 저장하고 Reader 추적 핸들을 비운다. 선행 Reader가 새 Writer의 의존성에 포함되어야 하며, `NativeContainerFence.SetWriter` 자체가 완료를 기다리지는 않는다. `NativeContainerFence.Complete`는 Writer와 Reader를 기다린 뒤 양쪽 핸들을 초기화한다. Reader별 `RemoveReader`나 소비자 `OnDestroy`의 등록 해제 API는 없다.
- **최종 해제:** 소유 시스템의 `OnDestroy`가 조회 가능한 Fence를 먼저 완료하고, 조회 가능한 인덱스의 `IsCreated`인 맵을 Dispose한다. Fence 자체는 JobHandle 값만 보관하므로 별도 Dispose 대상이 아니다. 현재 여섯 시스템은 singleton 엔티티·컴포넌트의 명시적 Destroy/Remove를 수행하지 않으며, World의 ECS 정리와 NativeContainer 메모리 해제를 구분한다.
- **ECB Producer 등록:** 현재 managed ECB 시스템의 `CreateCommandBuffer` 경로에서 Job이 ECB에 기록하면 해당 종료 시스템의 `AddJobHandleForProducer(handle)`에도 기록 핸들을 등록한다. 이는 공유 맵의 Reader/Writer 등록과 별도이며 하나로 다른 쪽을 대신하지 않는다. 메인 스레드에서만 ECB를 기록하고 Job을 예약하지 않는 경로에는 Producer JobHandle이 없다.
- **다른 공유 자료의 소유자:** GeneratedChunkTracker는 ChunkLoadCommandSystem의 `OnCreate`에서 singleton이 없을 때 생성하고 기존 singleton은 재사용한다. Map/Pending은 같은 시스템의 Command `OnUpdate`가 메인 스레드에서 갱신하며, `OnDestroy`는 직접 생성했는지와 무관하게 조회한 singleton의 생성된 집합을 Dispose한다. 공간 Fence는 사용하지 않는다. 새 공유 자료도 수명 소유자·게시 엔티티·접근 방식·갱신 페이즈를 먼저 정하고, Job 접근이 있으면 그에 맞는 의존성 계약을 명시한다.
- **전력 공개 연결 자료:** PowerGridConnectionIndex/PowerGridConnectionIndexFence는 PowerGridConnectionSyncSystem이 같은 singleton에 생성하고 Synchronization에서 Query의 공개 연결을 Clear/재등록하며 종료 시 Fence 완료 후 맵을 Dispose한다. 위 Reader/Writer·재할당·해제 계약을 따른다. 위치/점유를 복제하지 않는 Entity→연결 맵이며 실제 제품 Reader는 후속이다. 같은 틱 준비는 이 맵 대신 PowerGridTopologyDecision/PowerGridConnectionDecision을 사용한다.

### 전력 검증 scratch와 Job 경계

이번 소유자/Lookup 분리 변경은 Unity 컴파일 completed/failed false/errors 없음/compilationFailed false·Editor ready/비컴파일/비리로드·최신 runtime/Editor DLL과 관련 선택 EditMode 170/170(실패·생략·불확정 0)으로 확인했다. Play Mode·베이킹·Player 빌드·성능은 미수행이다.

- PowerSimulationGroup은 단계 구성만 담당한다. PowerValidationInitializationSystem은 OnCreate에서 비공개 NativeReference<PowerValidationResult>를 Persistent로 생성한다. 값은 틱 내 검증 결과이며 ECS 상태/설정/연결을 복제하지 않는다. Preparation의 PowerSupplyResetPreparationSystem이 Reset Job을 예약한다.
- 모든 전력 소비자는 GetDependency(state.Dependency)로 선행 scratch 접근을 결합하고 최종 작업/해제 핸들을 소유자의 Register에 등록한다. 이 전력 내부 체인은 첫 오류 보존과 소비 전 연료 조건 확인을 위해 순서를 유지하며 개별 선택/수요/가용량 Job은 병렬 실행한다.
- 입력 Entity 목록은 ToEntityListAsync와 deferred array로 전달한다. 검증 Job은 필요한 RO Lookup만 직접 받고 소비는 별도 RW Job이 소유한다. 공통 PowerReadContext와 반복 소비자/발전기·선택 검증 Job은 제거했다. EndPower는 소유자의 체인 완료/오류 인계 후 공통 Fatal과 ECB를 공개한다. 소유자는 OnDestroy에서 마지막 접근 완료 후 scratch를 Dispose한다. ECS 의존성·ECB Producer 등록은 별도로 유지한다.
- 예산 Reservation은 호출별 로컬 Ready로 준비·대표·배분 수치 검사를 전달한다. 미준비 계획·수요나 무효 대표로 검증이 조기 반환하면 후속 배분·예약 게시를 생략하고 Ready 해제 핸들도 소유자에 등록한다. 공급 결과 초기화는 Preparation의 단독 책임이며 Power Decision에서 반복하지 않는다.

2026-10-15 검수 보완은 선택 전신주 삭제/토폴로지 제거·미준비 계획/수요의 회귀 6사례를 추가하고 Unity 컴파일 completed/failed false/errors 없음/compilationFailed false·Editor ready/비컴파일/비리로드·최신 runtime/Editor DLL과 관련 선택 EditMode 112/112(실패·생략·불확정 0)을 확인했다. 이전 170/170과 별도 실행이며 대상·한계는 [전력 명세](Docs/Development/V2DomainVerificationHistory.md#검수-지적-보완-2026-10-15)를 따른다.

- 전력 설정은 게시 전에 검증하고 필수 구성은 공통 생성이 부착한다. 위치·방향·footprint·선택·수요·배정은 Power 내부의 지정 Writer 이후 바뀌지 않는다. 후속 단계는 그 계약을 신뢰하며 같은 틱 원본/계획을 재대조하지 않는다. 이전 공개 망의 유지권 검사는 Topology Reservation에 한 번, 실제 소비할 석탄·잔량/수량/한도 검사는 Execution에 한 번 남긴다. 소비/망 적용의 준비 누락 차단, 일반 소유 버퍼의 개발용 불변식 검사, Fatal 중단 범위와 해제/ECB 핸들 등록은 유지한다. 자세한 Writer 표는 [전력 명세](Docs/Specifications/PowerGrid.md#writer와-검사-경계-2026-10-15)를 따른다.

2026-10-15 Writer 경계 정리는 Unity 컴파일 completed/failed false/errors 없음/compilationFailed false·Editor ready/비컴파일/비리로드·최신 runtime/Editor DLL과 관련 선택 EditMode 174/174(실패·생략·불확정 0)을 확인했다. 이전 170/170·112/112과 별도 실행이며 대상과 미수행 범위는 전력 명세를 따른다.

### 아이템·결정·요청

- 월드·벨트 아이템은 ItemIdentity와 실제 격자 위치를 가진 별도 엔티티다. 투입부와 창고 재고는 StorageSlotElement, 생산품은 ProductSlotElement, 드론 화물은 DroneCargoState, 공사 자재는 DeliveredQuantity가 수량을 소유한다.
- Storage.SlotCount와 품목별 MaxStack은 별도 제한이다. 출고는 낮은 슬롯 번호부터이며 생산품은 슬롯 0을 먼저 사용한다.
- `BuildingInputSlotElement`는 슬롯별 허용 품목을 정하고 버퍼 길이는 `Storage.SlotCount`와 같다. Crafter는 생성 시 0슬롯/빈 Whitelist로 시작하며, 레시피 변경 시 `BuildingInputSlotUtility`로 품목별 요구량을 합산하여 `ceil(요구량/MaxStack)`개의 전용 슬롯을 구성한다. 입고 예약은 해당 품목 슬롯만 사용한다. 버퍼가 없는 일반 창고에는 이 전용 슬롯 규칙을 적용하지 않는다.
- 건물 보관 Apply는 승인된 벨트 실물을 소비하거나 새 출고 실물을 생성한다. 재고와 구조 변경은 EndBuilding 경계에서 드론에 공개한다. 완충 수행자의 수납과 재고 출고는 EndSimulation에 확정한다.
- 2026-10-04 당시 개별 실물 보관 구조의 철거 승인 기록. 기존 F-004의 같은 틱 입고 후 건물 위치 반환·정상 출고 진행을 앞단 입고/출고 차단으로 대체했다. Command가 보관 실물의 이전 Transfer를 비활성화하고 이후 후보 생성도 막는다. Ownership Apply와 Building Lifecycle의 상대 순서는 추가하지 않는다. 유효한 Destroy는 기존 소유 버퍼 선행 제거 및 반환 제외 계약을 유지한다.
- 공사 운송의 예약과 인계 결과는 드론 Lifecycle이 관리한다. 현장 도착 수량은 DeliveredQuantity가 소유하며 완공과 취소가 이를 읽는다. [건설 명세](Docs/Specifications/ConstructionAndDroneSupply.md)
- 월드 아이템 생성은 공통 ItemLifecycleUtility를 사용한다. 벨트 입고 성공 실물은 EndBuilding, 월드 회수 성공 실물은 EndSimulation에서 삭제한다.
- 월드 아이템의 직접 Spawn, 벨트 출고와 드론 방출 등 별도 엔티티가 필요한 처리는 `ItemLifecycleUtility.SpawnPrefabItem`을 사용한다. 호출자가 프리팹 조회, 실패 정책과 ECB 공개 시점을 소유한다. 공사 취소 반환과 철거 환급 인계는 각 도메인 명세를 따른다.
- Execution이 `ProductResult`를 기록하면 Building StateApply의 `ProductResultApplyJob`이 `Count`를 생산품 슬롯의 수량에 합산한다. 슬롯 0은 주생산품, 이후 슬롯은 부산물이다. 정상 반영 뒤 결과를 소비하며 EndBuilding 뒤 드론과 다음 건물 틱에서 새 수량을 읽는다. 아이템 결과만 처리할 때 슬롯 합산에 실패하면 Fatal을 기록하고 결과 버퍼는 소비한다. 유체와 아이템을 함께 처리할 때 사전 수용량 검증이 실패하면 Fatal을 기록하고 반영 예정 결과와 슬롯 수량을 보존한다. [생산 계약](Docs/CodeMemory/Components/Production.md#productresult) / [유체 이송](Docs/Specifications/FluidLogistics.md#이송-페이즈-계약)
- 2026-10-12 F-006은 개별 생산품 엔티티를 생성하던 당시의 실패 정책 기록이다. Fatal로 중단된 World의 자동 복구나 재개, 현재 틱 전체 롤백을 보장하지 않는다는 정책은 유지된다. 현재 생산과 아이템의 반영 및 소비는 위 수량 보관 계약을 따른다.
- `BeltMovementState`는 enableable 실제 이동 상태, `BeltMovementDecision`은 일반 컴포넌트인 프레임 이동 계획이다. 그 밖의 입출고·채굴·제작·라우팅 결정에는 enable 상태가 처리 대상 여부를 나타낸다. 컴포넌트 존재와 활성 상태를 구분하고, `IgnoreComponentEnabledState` 쿼리는 의도한 범위를 확인한다.
- 프레임 결정과 `IRequestComponent`는 별도 계약이다. 요청 소비와 결과 엔티티의 수명은 [요청 게시와 소비](#요청-게시와-소비)를 따른다.
- `GameConstants`가 아이템 간격, 간격에서 파생한 타일 수용량과 벨트 속도 상한, 저장 슬롯 상한, 시뮬레이션 delta time 상한과 월드 광맥 반경/초기 청크 크기의 지원 상한을 제공한다. 벨트 수용량과 속도 상한을 별도 고정 숫자로 정하지 않으며 각 시스템에 숫자 규칙을 복제하지 않는다.

### 요청 게시와 소비

- 일회성 요청은 지정 소비자가 성공, 최종 거부 또는 Pending 인계를 확정할 때 소비한다. 인계한 원본과 Pending을 동시에 진행하지 않는다. 정상적인 재시도 대기는 계약의 조건이 충족될 때까지 유지한다.
- 결과를 남기지 않는 일회성 요청은 처리 경계에서 엔티티를 삭제할 수 있다. 연구 선택처럼 같은 엔티티에 결과를 게시하는 요청은 처리 시스템이 요청 컴포넌트를 제거하고 결과를 기록한다. 결과 소비자가 결과를 읽은 뒤 엔티티를 삭제한다. Enableable 요청은 비활성화하고, 임시 버퍼는 지정 소비자가 제거하거나 Clear한다. 접수 순서와 중복 처리 단위는 Producer와 Consumer의 요청 계약으로 정한다.
- ECB 기록은 Playback 이후 보인다. 값과 구조 변경을 같은 ECB에 기록할 때는 재생 순서와 실제 소비자를 확인한다. 요청의 승인·거부 결과는 해당 계약의 공개 경계에 기록한다. 실물 변경의 성공량과 완료는 실제 적용 및 정산이 성립한 경계에서 기록하고 지정 소비자가 읽는다.
- 요청 설명은 역할, Producer, Consumer, 생성·공개, 소비·순서, 대기·인계·반영, 결과·중복·복구, 검증 안전망 중 해당되는 내용을 기록한다. 검증은 실제 그룹과 ECB 경계를 사용하고 직접 호출 테스트와 제품 실행을 구분한다.

### 베이킹·프리팹

- Baker는 프리팹 참조와 정적 식별 데이터를 제공하고, 생성 시스템이 위치·소유권·진행도·요청의 런타임 상태를 초기화한다. `ItemAuthoring`은 `ItemIdentity`를 베이킹한다. 건물·아이템·자원 DB는 각각 별도 엔티티와 버퍼를 사용한다. 드론 DB는 같은 엔티티에 태그와 단일 참조를 둔다.
- 프리팹 DB 부재 fallback은 건물·아이템 생성에서 제거했다. 테스트도 명시적인 ECS 프리팹 DB를 구성한다. 설정값 기본값 fallback과는 별개다.
- `PrefabDatabaseInitializationSystem`은 Initialization 마지막에 요청된 SubScene 로딩을 기다린 뒤 건물·아이템·자원 DB의 유일성, 등록 타입·중복·필수 항목, 엔티티 생존·Prefab·LocalTransform, 아이템 ItemIdentity 일치를 검증한다. 건물은 Config에 게시된 각 BuildingId의 프리팹을 한 번씩 요구하고 설정 없는 등록도 거절한다. 아이템은 None을 제외한 종류, 자원은 활성 생성 설정의 광물 및 유체원 원형이 필수다. 실패하면 오류를 기록하고 시작을 차단하며 자동 재시도하지 않는다.
- `GameSimulationGroup`은 프리팹 DB와 필수 설정의 게시 데이터가 준비되고 `SimulationFatalError`가 없을 때만 실행한다. `PrefabDatabaseReady` 자체는 설정 준비를 뜻하지 않는다. DB는 검증 후 월드 수명 동안 불변이다. Spawn 중 DB/항목 누락은 ECB로 중단 오류를 게시하여 다음 틱을 차단한다. 현재 틱 전체 rollback은 보장하지 않는다. 공사 완료는 공통 Spawn의 non-Null 결과 이후에만 자재·현장 삭제를 기록한다. Null이면 현장과 보관 자재를 보존한다. 직접 생성 요청 소비·생산 결과 Clear·환급 실패 정책의 별도 보상은 이번 변경 범위가 아니다.

드론 DB는 V2 SubScene에 단일 Dynamic 원형을 게시한다. 공통 준비 검증은 건물·아이템·자원·드론 DB 4종을 요구한다. 원형 검증과 수행자 초기 상태, EndSimulation에 공개하는 정거장 출고, 별도 후보 World의 저장 복원은 [드론 생성과 역할 전환](Docs/CodeMemory/Components/Prefabs.md#드론-생성과-역할-전환)을 따른다.

### 드론 Identity/정거장 보관

[정거장 수량 보관](Docs/Specifications/DroneIdentityAndStationStorage.md)에서 ActivateStored는 새 완충 수행자, Store는 드론 슬롯 수량과 수행자 삭제를 EndSimulation에 공개한다. 정박 수행자 출발은 같은 Entity를 사용한다. 새 수행자는 최초 CanAcceptTask=false다. 철거는 작업과 고정 멤버 인덱스로 출고 전 재고, 도착 슬롯, 수납 이후 완료를 연결한다.

BuildingConfig의 DroneStation.DroneSlots는 기존 주 시설/정거장의 전용 5슬롯이다. 일반 StorageCapacity 50/20과 분리하며 전용 구간 뒤에 별도 연료함이 올 수 있다. 생성된 Storage.SlotCount는 일반/전용/연료 구간의 합계다. 드론 전용에는 일반 아이템이 들어가지 않는다. 드론 아이템은 ItemConfig MaxStack 50으로 전용 칸에만 보관한다. 정박 드론은 활성 수행자로 남으며 전용/일반 칸을 점유하지 않는다. 벨트 드론 입고는 전용 여유만 허용하고 드론 출고는 금지하며 일반 아이템은 낮은 슬롯부터 출고한다. 비정박 이동 소비/활동은 DroneMovementExecutionSystem, 정박 충전 증가/활동은 DroneChargingExecutionSystem이 작성하며 지속 관측은 다음 Preparation이 준비한다. 정박 배터리 증가는 DroneChargingExecutionSystem이 소유하며 판단 반영은 다음 틱부터다.

### 코드 작성 스타일

- 아래는 새로 작성하거나 수정하는 구간의 작성 기준이다. 현재 코드에는 축약명·한 줄 또는 복합 guard 같은 예외가 남아 있다. 스타일 통일을 이유로 요청 범위 밖의 코드를 일괄 변경하지 않는다.
- Allman 중괄호와 4칸 들여쓰기를 사용한다. 타입·메서드·프로퍼티·public ECS 필드와 상수는 `PascalCase`, private 인스턴스 필드는 `_camelCase`, 지역 변수·매개변수는 `camelCase`로 작성한다. static readonly 필드는 해당 타입의 기존 관례를 따른다. JSON DTO와 기존 직렬화 필드의 이름·형식 계약은 유지한다.
- 이름은 대상·행동·역할이 드러나게 작성한다. 상태·판단·요청·결과·설정을 구분하고, 단위나 수명·실행 단계가 의미를 바꾸면 이름에 드러낸다. 루프 인덱스처럼 짧은 범위의 관례적인 이름을 제외하고 의미를 숨기는 축약을 피한다. `Try`·`Can`·`Is` 접두사는 해당 메서드의 작업 성공 여부·실행 가능 여부·상태 판정과 맞춘다. 반환값과 부수 효과·실패 계약을 호출자가 오해하지 않게 작성한다.
- `DirectionEnum`의 `Up, Right, Down, Left, Count` 순서는 회전과 직렬화 의미를 가진다. 기존 enum의 값·순서·`None`·정의된 terminal `Count`를 보존하고, 모든 enum에 `Count`가 있다고 가정하지 않는다. 새 도메인 enum은 기존 `Enum` 접미사 관례를 우선한다.
- 메서드는 한 행동이나 판단에 집중하고, 상위 메서드가 처리 순서를 보여주게 구성한다. 검증·준비·실행·반영 경계가 읽히도록 의미 있는 작업 단위로 나누며, 줄 수를 줄이기 위한 분해로 흐름이나 소유권을 숨기지 않는다.
- 처리 불가능한 입력·상태는 조기 `return` 또는 `continue`로 제거한다. null guard는 각각의 조기 반환으로 분리하고, null·생존·유효성 검사와 행동 조건을 한 조건문에 섞지 않는다.
- 핵심 시뮬레이션의 자료 접근과 변경은 직접적인 `for`·`switch`·지역 변수를 우선한다. 표현 선택은 가독성과 실행 환경의 제약에 맞추며, 기존 QueryBuilder 같은 API 구성 관례는 유지한다.
- 각 변경에 필요한 유효성·불변식 검사를 먼저 수행한다. 최신 상태 재검사·소유 버퍼 변경·예약 정산·성공분 반영·롤백·요청 소비와 ECB 기록/Playback 순서는 기존 도메인 계약을 유지하며 명시한다.
- 공통 계산·판정의 중복은 기존 Utility·확장 메서드로 모은다. 공통화할 때 호출자가 소유한 실행 단계·실패 정책·반영 책임을 유지한다.
- 주석은 설계 이유와 읽는 데 필요한 소유자·생산자/소비자·수명·반영 시점을 기본적으로 한국어로 설명한다. API 이름·기술 용어와 기존 표기는 유지하고, 계약이 바뀌면 관련 주석을 함께 갱신한다. 상세 계약 문서의 전문은 반복하지 않는다.
- MonoBehaviour는 Authoring·표시·입력/요청 생성에 집중하고, 게임플레이 상태와 작업 진행은 ECS가 소유한다. 같은 역할의 새 공간 캐시나 병렬 구현을 중복 생성하지 않는다.
- 사용자의 명시적 요청이 없으면 하나의 시스템을 여러 partial 소스 파일로 분리하지 않는다. Unity Entities 소스 생성에 필요한 partial 선언은 유지한다.
- UI Toolkit 콜백은 `OnEnable`에서 연결하고 `OnDisable`에서 해제하며, 월드 입력 차단 요소는 `blocking-ui` USS 클래스를 사용한다. V2의 건설 선택 바/건물 정보/연구·작업 뷰는 장면에서 지정한 V2 HUD 패널 설정을 공유하고 각자 자기 문서와 등록 수명을 소유한다. 팝업의 입력 경계는 [월드 입력/카메라 명세](Docs/Specifications/WorldInputAndCamera.md)를 따른다.

### 월드 입력과 카메라

Task 10B.1의 [월드 입력/카메라 명세](Docs/Specifications/WorldInputAndCamera.md)는 키보드/마우스, WASD/방향키와 Shift 가속, 마우스 위치 기준 줌, 위치 제한 없는 직교 카메라를 따른다. V2 메인 장면의 Main Camera에 WorldInputController/CameraMovementController와 기존 InputSystem_Actions 참조를 연결한다. 입력 컨트롤러는 자기 Action 복제본을 소유하고 카메라 반영 후 좌표/버튼 프레임을 전달한다. 일반 blocking-ui는 포인터/휠만, 텍스트 포커스/보이는 modal-ui는 모든 월드 입력을 차단한다. 새 UIDocument는 WorldInputUiBlocker를 함께 등록/해제한다. 이벤트 병합 설정의 임시 복제/복원은 WorldInputEventScope가 공유 수명으로 관리한다. 입력 프레임과 World 문맥은 ECS 게임 상태/공간 인덱스/접수 순번을 대신하지 않는다. 건설 입력/선택 바/미리보기는 [월드 건설 입력](Docs/Specifications/WorldConstructionInput.md)의 WorldConstructionController/BuildingToolbarView/BuildingToolPreview가 기존 배치/현장 취소/드론 철거/단발 회수 요청에 연결한다. MainFacility는 건설 도구 선택/복사/권위 배치에서 제외하며 정보 선택은 허용한다. Bootstrap/직접 Spawn은 유지한다. 정보 UI의 코드 연결은 [정보/영역별 운반 계약](Docs/Specifications/BuildingInfoAndItemOperations.md)을 따른다. 연구/전체 작업 UI는 같은 입력 차단 수명으로 연결했다. CameraChunkLoadController가 입력 뒤 현재 시야+기본1청크 여유에서 프레임당 GameConstants.MaxCameraChunkRequestsPerFrame개까지 기존 큐에 추가한다. Tracker/생성 소유권은 유지하며 [카메라 청크 계약](Docs/Specifications/CameraChunkLoading.md)을 따른다. 각 UI/카메라의 실제 조작 확인은 별도다.

WorldInputController는 GetSettings/GetRebindableBindings/TryApplySettings로 현재 카메라 수치와 Move/Sprint/Construction 버튼 바인딩의 전체 스냅샷을 조회/적용한다. 설정 화면/파일 저장과 독립적인 전달 데이터이며 원본 Input Actions와 다른 컨트롤러의 Action을 변경하지 않는다. 잘못된 설정은 현재 수치/키/포인터 입력을 보존해 정상 거부하고, 정상 교체는 수치와 비공개 Action 복제본을 적용한 뒤 진행 중 포인터를 취소하고 버튼 해제 후 새 Press부터 받는다. 컴포넌트 비활성/재활성화에 적용 키를 보존하며 공유 WorldInputEventScope 소유권은 바꾸지 않는다. 건설 선택 바는 유효 키를 표시하며 설정 화면/저장은 후속 범위다. Mouse로 재바인딩한 건설 Action/조합은 WorldConstructionPointerFilter가 수행 시점의 Mouse 기여분과 이벤트 차단 이력을 보존해 UI 누름의 월드 재접수를 막고 순수 Keyboard 대체 조합을 허용한다. 맵 관찰/참조는 소유 입력의 교체/비활성화에 정리한다. 비활성 건설 컨트롤러의 선택/범위 모드/UI 콜백은 상태를 다시 만들지 않는다. 복사된 PlannedBuildingSettings는 EndCommand 현장에 붙고 완공 Storage 필터는 같은 EndBuilding, Crafter 레시피 요청은 다음 Command에 적용한다. 기존 완공 건물의 일반 Storage 필터 붙여넣기는 StorageFilterCommandSystem만 처리하며 실물/Owner/출고는 유지한다. 건설 입력의 드론 요청은 WorldUiRequestOwner로 소유권을 남기며 WorldUiRequestResultConsumptionSystem이 Presentation에서 자기 공개 결과만 소비한다. 미공개 요청/다른 호출자 결과는 보존하고 Mono 비활성/기본 World 변경과 소비자 수명을 분리한다.

이 프로젝트의 Input System 1.20.1에서는 기존 설정이 정확히 `HideAndDontSave`이면 복제본 설치 중 기존 설정을 파괴한다. `WorldInputEventScope`는 그 setter 호출 동안 원본의 `NotEditable`만 잠시 해제하고 `finally`에서 플래그를 복원한다. 마지막 소유자는 같은 원본 인스턴스를 복원하고, 그 과정에서 패키지가 이미 파괴한 복제본은 다시 해제하지 않는다.

2026-11-05 Unity `6000.6.8f1` 워크트리 검증에서 `V2 Test Scene` Play Mode 진입/종료 2회에 새 입력 수명 오류가 없었다. 실행 중 입력 컨트롤러 비활성/재활성으로 원본 참조/플래그/병합값 복원과 복제본 해제를 확인했다. `WorldInputPipelineTests`는 12/18 통과했고, 수정 전에도 발생한 UI Toolkit 테스트 준비 실패 5건과 `InputAction.enabled` 조회 예외 1건이 남았다. [Play 결과](Logs/Codex/Unity668Promotion/WorktreeEvidence/Unity-6000.6.8f1-input-scope-fix-play.json) / [EditMode 결과](Logs/Codex/Unity668Promotion/WorktreeEvidence/Unity-6000.6.8f1-input-scope-fix-editmode.json)

같은 날 Unity 6.6 EditMode fixture를 보완했다. `WorldInputPipelineTests`는 격리 런타임마다 Input Actions 에셋을 복제해 소유하고 컨트롤러 정리 뒤 해제한다. UI 준비는 접근성이 바뀐 `UpdateForRepaint`를 공개/비공개 양쪽에서 조회하며 기존 레이아웃/픽킹/클립/차단 단언을 유지한다. `WorldInputPipelineTests` 고유 18건은 같은 에디터에서 연속 두 번 모두 18/18 통과했고 실패/생략/불확정은 0이다. 원본 Input Actions 에셋과 메타의 해시도 유지됐다. [1차 결과](Logs/Codex/Unity668Promotion/WorktreeEvidence/Unity-6000.6.8f1-editmode-fixture-full-1.json) / [2차 결과](Logs/Codex/Unity668Promotion/WorktreeEvidence/Unity-6000.6.8f1-editmode-fixture-full-2.json)

## 주요 실행 흐름과 구현 경계

### 초기화·월드 생성

| 설정 입력 | 게시 시스템 / 데이터 |
| --- | --- |
| `Assets/Resources/Config/ItemConfig.json` | `ItemConfigInitSystem`이 품목 ID와 MaxStack을 `ItemRegistry`의 `ItemConfigElement` 버퍼에 기존 품목 인덱스 순서로 게시한다. None을 제외한 모든 생성 행의 ID와 양수 MaxStack이 필수이며 로드/파싱/검증 실패는 중단 오류다. |
| `Assets/Resources/Config/CrafterRecipeConfig.json` | `RecipeInitSystem` / `RecipeConfigLoader`는 건물 설정 게시 뒤 레시피의 제작 건물과 품목/유체 참조를 검증해 `RecipeRegistry`와 레시피/재료/출력 버퍼를 게시한다. 생성 설정의 전체 초기화는 ID 13000001~13000005를 요구하며 파일 실패 뒤 기본 레시피로 대체하지 않는다. |
| `Assets/Resources/Config/BuildingDefinitions.json` / `BuildingConstructionMaterials.json` | `BuildingConfigInitSystem` → `BuildingConfigLoader`(생성 JSON 해석 및 건물 ID 연결) → 전력 능력 Power를 포함한 `BuildingConfigElement`, `BuildingConstructionMaterialElement`. 역할별 값은 외부 TableBuilder가 검증하며 Unity에서 해석 또는 연결에 실패하면 게시하지 않는다. |
| `Assets/Resources/Config/FluidConfig.json` | `FluidConfigInitializationSystem`이 유체 ID/종류와 배관 최대 범위를 검증해 `FluidConfig` 및 `FluidDefinitionElement`를 게시한다. 건물/레시피 초기화에서 이 정의를 참조한다. 선택적 `textureResourcePath`는 레시피 UI에서 사용한다. |
| `Assets/Resources/Config/WorldGenerationConfig.json` | `WorldGenerationConfigLoadSystem` / `WorldGenerationConfigLoader` → 공통 자원 패치 버퍼의 품목 또는 유체 ID와 아틀라스 경로, 바닥 설정을 같은 엔티티에 게시한다. 자원·바닥·표시 참조 검증 실패 시 부분 게시하지 않는다. |
| `Assets/Resources/Config/DroneConfig.json` | `DroneConfigInitializationSystem` → 공통 `DroneCapacityState`와 읽기 전용 `DroneBatteryConfig`/`DroneMovementConfig`/`DroneChargingConfig`. 명시적 양수 적재량과 유한 양수 최대 배터리/속도/비상 속도/거리 소비를 원자적으로 검증/게시하고 유효한 기존 상태는 보존한다. 오류/중복은 공통 Fatal이며 충전 속도/드론당 전력도 명시적 유한 양수로 검증한다. |
| `Assets/Resources/Config/StartingItemConfig.json` | `StartingItemConfigInitializationSystem` / `StartingItemConfigLoader` → `StartingItemConfig`와 품목/양수 개수 버퍼. 명시적 빈 배열을 허용하고 무효/중복/누락은 공통 Fatal이다. 정의만 게시하며 실제 지급은 후속 부트스트랩이 담당한다. [시작 아이템 계약](Docs/Specifications/GameBootstrap.md#시작-아이템-설정)을 따른다. |
| `Assets/Resources/Config/ResearchConfig.json` | `ResearchConfigInitializationSystem` / `ResearchConfigLoader` → 건물/품목/레시피 뒤 검증한 읽기 전용 연구 정의/선행/재료/보상/초기 레시피 버퍼와 빈 전역 연구 상태를 한 번 게시한다. 건물 초기 해금/RequiredResearch는 기존 BuildingConfig를 재사용하며 중복 초기 목록은 거부한다. 사전 등록 원본은 보존하고 실패는 즉시 공통 Fatal이다. [연구 데이터 계약](Docs/CodeMemory/Components/Research.md)을 따른다. |

위 설정 JSON 9개의 원본은 같은 저장소의 `Tools/TableBuilder/Tables/`에 있는 XML이다. [TableBuilder](Tools/TableBuilder/README.md)의 `--all` 실행은 각 XML 스키마와 값 범위, 중복, 설정 간 참조를 검증한 뒤 Unity 로더 형식으로 각각 생성한다. Unity 초기화에서는 바닥 Sprite 리소스와 ECS 레지스트리 참조도 확인한다.

유체원은 `ResourceGenerationCommandSystem`이 같은 자원 패치에서 선택하고 광맥 및 건물 점유를 제외한 좌표와 유체 ID를 EndCommand에 `FluidSourceElement`로 게시한다. `FluidSourcePendingElement`는 같은 Command의 일반 건설과 겹치지 않게 한다. 취수기는 공개 좌표의 유체 ID를 자신의 생산 설정과 대조하고, 저장은 좌표와 유체 ID를 보존한다. [취수 위치와 공급](Docs/Specifications/FluidLogistics.md#취수-위치와-공급)을 따른다.

광물과 유체원은 자원 프리팹을 공통으로 생성한다. [자원 표시 아틀라스](Docs/CodeMemory/Components/WorldAndResources.md#자원-표시-아틀라스)의 공통 Presentation이 `ResourceSpatialIndexFence`를 따라 공개 상태의 이웃을 읽는다. 외형은 저장에 포함하지 않는다.

건물/아이템 XML의 `textureResourcePath`와 월드 생성 XML의 `atlasResourcePath`는 [Sync-TableTextures.ps1](Tools/Sync-TableTextures.ps1)에서 TableBuilder 생성부터 Unity 임포트와 머티리얼 저장 확인까지 한 번에 실행한다. Editor의 `Tools > Planet Miner > Apply Table Textures`는 생성 JSON의 텍스처를 연결하고, 광물 및 유체원 머티리얼에 아틀라스 중앙 칸 UV를 적용한다. 건물 DB 베이커는 연결된 텍스처의 비율을 저장하고, 공통 표시 변환은 그 값으로 메시 크기와 하단 위치를 계산한다. Player 빌드는 생성 JSON과 저장된 텍스처 연결을 읽기 전용으로 검증한다. 경로 편집과 XML/JSON 일치 검사는 [TableBuilder](Tools/TableBuilder/README.md)를 따른다.

건물 정의는 [BuildingDefinitions.xml](Tools/TableBuilder/Tables/BuildingDefinitions.xml), 건설 자재는 [BuildingConstructionMaterials.xml](Tools/TableBuilder/Tables/BuildingConstructionMaterials.xml)에서 편집한다. XML의 Features와 JSON의 features를 기능별 설정으로 게시한다. 프리팹과 자재는 BuildingId로 연결한다. 완공 건물의 BuildingIdentity에는 ID만 두고, 실행 자격은 실제 기능 컴포넌트와 버퍼가 결정한다. 공사 현장은 ConstructionSite에 목표 ID를 보관한다. 기본 속도와 용량은 각 기능이 소유한다. 일반 또는 작업 입력, 드론 전용, 연료 순서의 고정 슬롯 구간을 사용한다. 여러 연료는 낮은 슬롯 번호부터 이번 배정에 필요한 만큼 전환하고 EndPower에 수량과 잔여 에너지를 확정한다. Unity는 게시 전에 기능 의존성과 구간을 검사한다.

아이템·레시피·건물·월드 설정 초기화는 중복 소유자를 미등록과 구분해 기존 엔티티를 보존하고 즉시 공통 Fatal을 게시한다.

제품 배치는 `BuildingId`로 설정을 조회하고, Command는 승인된 ID를 현장에 게시한다. 완공과 현장 모델 표시는 같은 ID의 프리팹을 조회한다. 설치 후 전력/연구/정거장 설정, 정보 패널, 건설 비용과 철거 환급도 BuildingId로 연결한다. 역할과 티어는 배치 조건과 역할별 생성 구성에 사용한다. [건물 테이블 계약](Docs/Specifications/BuildingTierAndDisplayName.md)을 따른다.

`BuildingConfigLoadSystem.cs`에는 실제 로더인 managed `BuildingConfigInitSystem`과, `BuildingConfig`를 요구하고 한 번 실행 후 비활성화되는 `BuildingConfigLoadSystem`이 함께 있다. 이름만 보고 로드 책임을 잘못 배정하지 않는다. 전력 능력은 BuildingConfig로 통합했고 별도 PowerConfig.json은 제거했다. 시작 아이템 정의는 위 로더가 게시하지만 실제 초기 지급/자동 시작은 부트스트랩 계약의 별도 소유자가 담당한다. 연구 JSON의 존재는 현재 제품 로더가 사용한다는 증거가 아니다.

- 2026-10-08 F-011: 현재 네 설정 로드 경로와 프리팹 준비는 파일 누락·읽기/파싱 실패·필수 데이터 누락을 로그·해당 설정 미게시·즉시 `SimulationFatalError`로 처리한다. 앱 종료·자동 재시도는 추가하지 않는다. 건물은 None/Count/ConstructionSite를 제외한 11종, 당시 레시피는 ID 1~5가 필수였다. 생성 데이터의 현재 번호는 13000001~13000005다. 자원과 바닥은 같은 엔티티의 전체 구성을 요구한다. 정상 설정의 빈 건축 자재는 유지한다. 당시의 기본 footprint는 후속 F-022에서 명시적 양수 설정으로 변경했다. 당시 아이템의 공통값/품목별 기본 규칙은 후속 F-007에서 전체 명시 설정으로 변경했다. 격리 테스트는 Init 없이 필요한 최소 데이터를 명시적으로 게시한다. 배치와 공통 Spawn은 설정 부재를 허용하지 않으며 Spawn의 대상 종류 누락도 거부한다.
- 2026-10-11 F-022: 건물 크기는 외부 XML의 Building 행에 있는 width/height를 편집한다. TableBuilder가 이를 JSON의 footprint로 생성한다. 빌더는 명시적 양수 두 축을 요구한다. 직접 ECS 게시와 사전 등록 Init도 양수 크기를 검사한다. Init 실패는 기존 로그·미게시·Fatal 정책을 재사용하고 무효 사전 등록 원본은 보존한다. 프리팹 Authoring/DB의 크기 필드와 자동 기본 규격 표를 제거했다. 티어 구분·건물명 별도 지정, 그림 자동 배율/회전 복원, R-01 산술 상한과 F-025 진입 장면은 후속이며 이번 범위가 아니다.
- 2026-10-11 F-022 후속 티어·표시 이름: 명시적 양수 BuildingId로 설정 / 프리팹 / 배치 / 공사 목표 / 완공 건물 / 철거 비용을 연결한다. 기능과 양수 Tier는 건물 정의에서 읽는다. displayName은 Config의 필수 표시 이름이며 중복을 허용하고 125 UTF-8 bytes를 넘으면 오류다. 전체 설정에 BootstrapOnly 건물 하나를 요구한다. 직접 게시와 사전 등록도 키/이름/크기/기능을 검증한다. 프리팹은 BuildingId/Prefab을 수동 등록하고 건물 ResourcesAutoLoad/PopulateFromResources는 제거했다. 기존 11종은 1티어·현재 종류명과 기존 수치를 명시했으며 실제 상위 티어 데이터는 추가하지 않았다. 현장과 완공 건물의 티어는 각각의 건물 ID로 정의를 조회한다. 완공/직접 Spawn·Sync·환급은 선택한 티어를 유지하고 다른 티어 벨트 위의 배치는 승급으로 처리하지 않는다. 이후 선택/정보 UI와 연구 Writer를 연결했다. 설치 건물과 공사 미리보기는 베이크한 이미지 비율로 기본 크기를 정한다. 회전 후 점유 너비를 넘으면 같은 비율로 축소하며, 점유 높이를 넘는 기본 메시의 하단을 점유 영역 하단에 맞춘다. 일반 건물의 기본 메시 각 변에 BuildingFootprintUtility.VisualOverlapPerSide만큼 표시 겹침을 더한다. BeltTransport가 있는 건물의 겹침 폭은 0이다. 프리팹 루트에 PostTransformMatrix가 있으면 작성된 표시 변환을 사용한다. 기존 건물 승급은 후속이다. [명세](Docs/Specifications/BuildingTierAndDisplayName.md)를 따른다.
- 2026-10-11 F-025: 사용자가 V2를 빌드·편집 공통 기준으로 확정하여 전역/Windows 프로필의 SampleScene 진입을 기존 V2 메인 장면으로 변경했다. 장면·SubScene·프리팹·Config·제품 코드는 변경하지 않았다. 저장된 V2 SubScene의 실제 Baker에서 건물 11개(모두 Tier 1)·아이템 9개·자원 4개와 24개 정확한 원형 참조, 9개 ItemIdentity를 확인했다. 독립 World에서 현재 Config Init과 PrefabDatabaseInitializationSystem이 Ready 1/Fatal 0으로 받아들였다. 컴파일 상태와 실행 DLL 최신성을 확인했으며 Play Mode·자동 시작 실행·Player 빌드는 미실행이다. 주 시설·드론 생성/이동·UI/입력/카메라·실제 바닥 렌더링의 후속 범위를 확장하지 않는다.
- 2026-10-08 F-007: Item 설정은 None을 제외한 실제 9품목의 MaxStack을 JSON에 모두 작성하며 0·음수·누락 값·빈/무효 이름·숫자 이름·None 항목·중복을 오류로 거부한다. 이름 대소문자는 무시한다. `GetDefaultMaxStackFor`와 `DefaultMaxStack`은 제거했으며 설정 부재를 50으로 보충하지 않는다. `ItemRegistry.GetMaxStack`은 원본 버퍼를 읽는 정적 조회이고 None·범위 밖·인덱스 불일치는 용량 0이다. enum None과 숫자 순서를 유지하기 위해 버퍼 0번에만 내부 None/0을 둔다. 자동 Init의 사전 등록 검사도 전체 인덱스·실제 품목의 양수 값·내부 None/0을 요구한다. 일반 창고는 빈 슬롯 선택 전에 0 이하 한도를 거부하며 기존 F-031 예약 품목/수량·F-037 전용 슬롯·F-008 1회 게시 계약은 유지한다.

- 2026-10-11 F-017: 당시 광맥 반경은 0≤min≤max≤2칸, 초기 청크 한 변은 1~3이며 기존 0→3 해석을 유지한다. 상한/기본값은 GameConstants 한 곳에서 관리하고 JSON·공개 게시·사전 등록 Init이 공통 수치 검사를 사용한다. 관련 JSON 정수 필드의 소수·문자열·int 범위 밖 값도 거절한다. 무효 사전 등록 원본은 보존하고 기존 로그·Fatal을 재사용하며 무효 초기 크기는 Bootstrap의 큐 생성 전에 차단한다. 바닥은 양수 int 영역과 0~영역의 전이 폭을 유지하고 float 곱셈·노이즈/영역의 int 좌표 변환 안전 조건을 적용한다. 이는 전체 지도 크기·표시 정밀도·성능 보장이 아니다. 광맥 중심/셀/거리 제곱은 long 중간 계산 후 대상 청크 내부에서만 int 셀로 변환하며 표현 불가능한 완전 청크는 ChunkUtility가 거절한다. 현재 JSON·시드·난수 순서·청크 공개/완료 수명은 유지했다. R-01/R-02·대규모 로드 분할·새 월드 기능은 포함하지 않는다.
- 현재 광물과 유체원 패치의 지원 반경은 0≤min≤max≤5칸이다. Unity와 TableBuilder가 같은 범위를 검증한다.

외부 TableBuilder는 구분 110(건물)/120(품목)/130(레시피)/140(연구)/150(바이옴)/160(유체)의 숫자 ID와 참조를 검사한다. 건물 전용 출력에서도 `requiredResearchId`와 연구의 건물 해금 보상이 일치해야 한다. Unity는 아이템 설정을 먼저 게시하고, 건물·시작 지급품·레시피·연구·월드 설정 로더는 같은 World의 `ItemRegistry`에서 품목 ID를 기존 인덱스로 해석한다. 월드 자원은 같은 World에 등록된 품목 ID 또는 액체 유체 ID를 사용한다. 연구와 바이옴 ID는 `int`로 게시한다. 건물의 `requiredResearchId` 0은 필요 연구 없음, 활성 연구 ID 0은 선택 없음을 뜻한다.

외부 TableBuilder는 건설 자재의 `(buildingId, itemId)` 조합당 한 행만 허용한다. Unity의 직접 ECS 게시와 사전 등록은 변환된 `(BuildingId, ItemType)` 중복을 거부한다. 서로 다른 건물 ID의 같은 품목과 빈 자재 목록은 허용하며, 무효 사전 등록 원본은 기존 Fatal 정책으로 보존한다.

사전 등록 바닥 설정은 전이/바이옴 변형 구간과 선택적 꼭짓점 경계 구간을 검증한다. 가중 변형의 상한은 경계 구간이 있으면 그 시작 위치, 그 외에는 버퍼 길이다. 바이옴 구간은 시작 0 이상/개수 양수이며 `long`으로 계산한 끝이 상한 이하여야 한다. 전이 개수는 0 이상/상한 이하이고 전이 폭이 양수이면 개수도 양수여야 한다. 경계 구간은 서로 다른 두 바이옴을 지정하고 버퍼 끝의 혼합 타일 14개를 사용한다. 실패 시 기존 초기화 Fatal 경로를 따른다.

- 2026-10-02 F-008: Item/Recipe 설정은 시작 시 한 번 게시하고 World 종료까지 읽기 전용으로 유지한다. 자동 초기화는 필요한 버퍼를 가진 사전 등록 Registry를 사용하고 비활성화한다. 공개 초기화/Recipe 게시 API는 기존 Registry가 있으면 입력 처리·새 엔티티 생성 전에 명확히 거부한다. 게임 중 재로드, 게시된 설정의 직접 수정·삭제·재등록은 지원하지 않는다.
- 2026-10-07 F-014: 같은 레시피의 중복 재료 품목은 합산하지 않고 설정 오류로 거부한다. JSON 재료 수량은 `long`으로 읽어 런타임 `int` 범위를 확인하며, 파싱과 공개 게시 경계가 중복을 거부한다. `RecipeInitSystem`의 입력 검증 실패는 설정 미게시·오류 로그·즉시 `SimulationFatalError`로 게임 시뮬레이션 전체를 차단한다. 자동 Init은 중단 오류 뒤 재시도하지 않는다. 유효한 설정의 입력 슬롯 계산은 기존 Utility를 재사용한다.
- 2026-10-08 F-013: 레시피 JSON의 재료·주생산품·부산물은 ItemConfig의 itemId/outputItemId로 기존 품목 인덱스에 연결한다. 등록되지 않은 품목 ID는 거부한다. 레시피에는 아이템이나 유체 출력이 필요하다. 아이템 출력이 있으면 슬롯 0에는 주생산품을 두고, 없는 부산물은 생략하거나 빈 목록으로 표현한다. 공개 PublishConfig와 자동 Init의 사전 등록도 같은 품목·출력 범위·역할·양수 출력량을 확인한다. 초기화 오류는 기존 로그·미게시·즉시 Fatal을 재사용하고 잘못된 사전 등록 원본은 보존한 채 차단한다. 제작 시간과 수량은 양수이며 생략된 주생산품 수량은 1이다.
- 2026-10-09 F-015: 레시피 정의 ID는 명시적 양수이며 전체 입력 안에서 유일해야 한다. 누락 시 0인 JSON·0·음수·내용이 같더라도 중복 ID는 ParseJson/PublishConfig/제품 Init의 사전 등록에서 같은 검사로 거부한다. 번호 자동 부여·앞/뒤 정의 우선 규칙은 없다. 서로 다른 ID의 동일 생산품은 허용하고 입력 순서는 보존하되 ID로 선택한 제작법은 행 순서와 무관하다. 제품 Init은 기존 로그·미게시·즉시 Fatal을 재사용하고 잘못된 사전 등록 원본은 보존한 채 차단한다. 초기화에 필요한 레시피 ID는 13000001~13000005다. 명시적 최소 게시·0 이하 변경 요청 해제·1회 게시 계약을 적용한다.
- 설정 버퍼와 엔티티는 ECS가 소유한다. Init 시스템과 외부 호출자는 설정 메모리를 따로 보관하거나 Dispose하지 않으며, Init 시스템만 제거해도 설정은 남는다. World 종료의 tracked Job 완료 경계를 재사용하고, 읽는 Job은 읽기 전용 BufferLookup과 state.Dependency를 등록한다. 버퍼를 프레임마다 복사하거나 Init 내부 필드를 조회하지 않는다.
- ItemConfigElement는 품목 번호와 같은 인덱스에 저장하며 ItemRegistry 태그가 같은 엔티티의 원본 버퍼를 식별한다. 품목별 기본값이나 별도 원본 캐시는 없다. RecipeConfigElement는 같은 엔티티의 RecipeIngredientElement/RecipeOutputElement 버퍼 내 시작 위치와 개수를 가진다. `RecipeConfigLookupUtility.TryGetRecipe`는 RecipeId로 정의 행을, `TryGetRecipeIndex`는 원본 버퍼 인덱스를 조회한다. 선택된 레시피의 주생산품은 `RecipeConfigElement.TryGetPrimaryOutput`으로 찾는다. 레시피 입력 순서, 주생산품 슬롯 0과 기존 기본값을 유지하며, 게시 실패 시 그 호출이 만든 미완성 엔티티만 회수한다.

1. `InitialChunkLoadBootstrapSystem`이 월드 설정의 `InitialChunkSize`로 원점 주변 N×N 청크를 `ChunkLoadRequestQueue`에 한 번 넣는다.
2. `ChunkLoadCommandSystem`이 `GeneratedChunkTracker.Map`(완료)과 `Pending`(접수/반영 대기)으로 중복을 제거하고 `GeneratedChunkReadyElement`로 넘긴다. 이 Tracker는 생성 수명주기이며 공간 점유 인덱스가 아니다.
3. `ResourceGenerationCommandSystem`은 활성 자원 설정의 프리팹을 확인한 뒤 `ResourceGenerationUtility`로 광맥과 유체원 패치를 생성한다. 월드 시드·후보 청크·품목 또는 유체 ID로 표본을 뽑고 대상 청크에 속한 셀만 사용한다.
4. 자원 스폰과 `GeneratedChunkCompletedElement`를 같은 EndCommand ECB에 순서대로 기록하고 Command 끝에 재생한다. 엔티티는 같은 프레임 Decision 전에 존재하지만 공간 인덱스 등록은 Synchronization에서 이루어진다. 다음 Command가 완료 알림을 받아야 Pending에서 Map으로 이동한다. 정상적인 빈 청크도 이 완료 절차를 거친다.
5. `ResourceSpatialSyncSystem`이 생성된 자원을 등록한다. 다음 프레임의 채굴 판단이 이 인덱스를 읽는다.

`FloorBiomeSampler`는 `WorldSeed`와 좌표에서 바이옴을 샘플링한다. `FloorChunkRenderController`는 생성 완료 Map에서 카메라 시야와 사방 1청크 여유를 읽어 프레임당 최대 4개 바닥 메시를 만든다. 바닥 셰이더는 셀 네 꼭짓점의 바이옴을 공통 경계 마스크로 합성한다. 범위 밖 객체/메시를 회수하고 공유 머티리얼과 텍스처 배열을 World 수명으로 관리한다. `V2FloorBiomePreview`는 셀 단위 진단 색상을 표시한다. [청크 바닥 계약](Docs/Specifications/FloorChunkRendering.md)

### 배치·공사·완공 건물 스폰

- 플레이어만 배치 요청을 생성하며 사전 가능 여부 확인 뒤 `BuildingPlacementRequestUtility.Submit`으로 접수한다. Submit은 World의 `BuildingPlacementReceiptSequence`에서 양수 `ReceiptSequence`를 발급하고 요청·후보를 함께 만든다. 런타임 건설 UI와 테스트는 정의의 BuildingId로 같은 API를 호출한다. Command는 실제 접수번호 순서로 최종 검증하여 현장 생성/기존 벨트 방향 변경을 EndCommand에 기록한다. RequestTick·Query/Entity 순서를 접수 순서로 사용하지 않는다.
- 배치 Command는 Building/Resource/Item 공간 Fence를 요구하고 직접 Map 조회 전에 세 마지막 Writer를 완료한다. 다른 Reader 전체나 World 전체를 완료하지 않으며 Validator의 동기화 부수효과에 의존하지 않는다.
- 한 배치 묶음은 기본 `StrictAllOrNothing` 또는 `AllowPartialPlacement` 정책을 사용한다. Validation은 기존 건물/현장·자원·해금·바닥 아이템과 묶음 내부 임시 `claimedCells`, Command 전체의 `approvedCells`를 검사한다. Command는 묶음 정책 확정 뒤 최종 승인 후보만 공유하므로 Strict 실패는 선점을 남기거나 앞 요청의 승인을 해제하지 않는다. 두 목록은 한 Command 처리의 임시 데이터이며 공간 인덱스나 영속 예약을 대체하지 않는다. 접수번호 부재/중복은 오류 기록 후 요청 전체를 EndCommand에 소비한다.
- 승인된 현장은 `ConstructionSite`, 위치·크기·방향·`PlacementStamp`, 자재 요구 버퍼와 보관 버퍼를 가지며 건물 공간 인덱스에 포함된다. 바닥 아이템은 배치를 막지 않고 `AwaitingItemClearance`를 표시한다. 기존 벨트와 요청의 BuildingId 및 원점이 같고 회전 점유, 새 출구와 인접 유입의 아이템 간격, 중심 전 실물의 진입 방향이 유효하면 새 현장 대신 방향과 표시 회전을 같은 ECB에 기록하며 요청 간 중복도 앞 요청의 최종 승인 우선이다. F-041에서 ReceiptSequence를 Stamp로 승계했다. 설치 비교는 표식 유무→Tick→양수 접수번호 유무/접수번호→요청 내부 Order→좌표 x/y 순서다. 같은 Tick에서는 앞 접수 묶음 전체가 우선하며 완공은 전체 표식을 보존한다. 기본 Tick과 번호는 기존 BuildingPlacementReceiptSequence가 소유하고 Command만 Tick을 전진한다. 직접 생성은 SubmitSpawn 접수 시 생략 표식을 발급한다. API를 거치지 않은 생략 요청은 Apply 준비 묶음의 같은 표식/좌표로 비교하며 실제 접수 순서로 해석하지 않는다. 명시 표식과 기존 벨트 방향 변경의 표식은 보존한다.
- `ConstructionCancelCommandSystem`은 Command에서 취소를 처리하고 자재 반환과 현장/요청 삭제를 EndCommand에 확정한다. `ConstructionLifecycleApplySystem`은 BuildingStateApply 마지막에서 완공만 처리하며 이번 틱 드론 결과는 다음 틱에 검사한다. 기존 운송 등록·수령·예약·결과 처리와 철거 요청 조회는 없다. 완공은 요구 행의 `IsSatisfied`와 현장 플래그를 검사하며 공통 Spawn 성공 후에만 자재/현장을 삭제한다. `ConstructionSite.Progress`는 제거했고 자재 도착 비율을 보관하지 않는다. 신호 기반 드론 공급/회수 인계는 연결됐으며 적재품 재배정/바닥 차단 갱신과 실제 경로/이동/관측/도착은 연결되어 있으며 자동 픽업은 도착 공개 다음 틱 연결했고 자동 납품은 도착 공개 다음 틱 기존 Lifecycle의 실제 성공량으로 정산한다.
- 직접 생성은 `SpawnBuildingRequest` → `BuildingLifecycleApplySystem`, 공사 완료는 `ConstructionLifecycleApplySystem`에서 별도 Spawn 요청 없이 공통 `BuildingLifecycleUtility.SpawnBuilding`을 호출한다. 두 경로 모두 BuildingId에 해당하는 정의와 프리팹으로 생성하고 정의의 역할별 런타임 구성을 주입한다. F-037은 자재 요구가 충족된 현장에서 완공한 Crafter의 생성·제작 연결을 검증했으며 전체 배치·자재 배송이나 취소·철거를 검증한 것은 아니다.
- 공사 취소는 Command의 Cancel Job이 `Cancelled`를 즉시 설정하여 중복 반환을 막고, 현장 도착 수량을 월드 아이템으로 생성하고 현장/요청 삭제를 EndCommand에 기록한다. Command 취소 처리 이후 생성된 요청은 다음 Command에서 대상을 재검증하며 이미 완공된 건물은 보호한다. 같은 틱 취소/철거와 재배치는 기존 공간 인덱스의 점유를 기준으로 재배치를 거부한다. 조기 공간 동기화나 Command 중간 ECB 재생을 추가하지 않으며 Synchronization 이후 새 요청부터 변경된 점유로 검증한다. 관련 테스트는 도착 실물을 직접 준비하고 운송을 검증하지 않는다. 건물 철거의 Command 검증, 선회수, 비용 환급과 일반 입고 차단은 위 철거 계약을 따른다.
- `BuildingConfigElement.IsUnlocked`와 해금 변경 유틸리티는 기존 원본이다. 연구 정의/빈 전역 상태는 초기화가 게시하고 공통 건물 생성은 연구건물의 빈 ResearchCycleState를 EndBuilding에 부착한다. ResearchSelectionRequestUtility/ResearchSelectionCommandSystem은 같은 틱 모든 선택을 접수 순서로 검증해 최종 선택과 로컬 초기화를 EndCommand에 공개한다. 같은 연구 재선택은 무변경이고 A→B→A는 실제 변경 이력을 보존한다. 선택은 전역 진척도/아이템을 변경하지 않는다. 연구 Preparation은 고정 품목 슬롯/현재 2주기 한도와 내부 회수 대기/작업 자격을 준비하고 기존 수요 Writer에 전달한다. Decision은 공급 반영 실행 결정을, Execution은 원자적 선소비/틱당 최대 한 주기 진행을 소유한다. ResearchProgressApplySystem은 double 기여 합산/완료/활성 해제/전체 주기 정리와 건물/레시피 해금/속도 보너스를 같은 EndBuilding에 공개한다. 회수 대기 중 신규 입고/새 주기는 중단하며 실물은 건물 소유로 보존하고 기존 드론 운반/픽업/보관 경로로만 옮긴다. 보상은 미완료에서 완료로 바뀔 때만 적용한다. ResearchStatBonuses는 BuildingConfig 엔티티의 전역 합계이며 기본 속도/소비 전력은 유지한다. Miner/Crafter Execution, Research Preparation, Belt Decision이 다음 틱부터 기존/신규 건물에 같은 배율을 사용한다. RecipeConfigElement.IsUnlocked는 초기화/완료 Apply가 쓰고 Command가 잠긴 선택을 기존 상태 보존으로 거부한다. 일반 BeltTransport의 최종 연구 속도가 7.5를 넘으면 설정 로드가 실패한다. 지하벨트는 전용 연구 보너스까지 포함한 유한 속도를 허용한다. 양 끝의 표면 이동만 Decision에서 7.5칸/초까지 적용한다. 연구 트리/상세와 연구건물 로컬 상태 UI를 구현했으며 연구/작업 표시는 C2-08·C2-09 Editor Play에서 확인했다. [연구/작업 표시 명세](Docs/Specifications/ResearchAndTaskPresentation.md)와 [연구 데이터 계약](Docs/CodeMemory/Components/Research.md)을 따른다. 선택 경로와 실제 연구 진행/회수의 검증 범위는 구분한다.

### 물류·생산

- 2026-10-10 F-032: 건물 입고와 Splitter/Merger의 원본은 월드 소유이며 `BeltMovementState`가 활성인 종단 아이템만 선택한다. 정체로 이번 틱 이동량이 0인 활성 아이템은 제외하지 않는다. 입고는 매 판단 시작에 대상 Null·CanDeposit=false·슬롯 -1·결정 비활성으로 초기화하고 활성 후보만 게시한다. 비활성 프레임 결정의 재판단을 위한 `IgnoreComponentEnabledState`는 유지하며 실제 이동 활성은 별도로 검사한다. 바닥 실물의 잔여 Progress는 자격이 아니다. 기존 현장 회수 후 완공과 정상 출고의 벨트 복귀를 유지하며 재설치/직접 Spawn에 자동 복귀를 추가하지 않는다.
- 입고: `BuildingItemInputDecisionSystem`이 벨트 종단의 다음 셀, `Storage`, 필터, 제작기의 잔여물 대기를 확인한다. `BuildingStorageInputReservationSystem`이 프레임 임시 맵에 예약 품목·수량을 함께 기록하여 일반 창고의 새 슬롯도 같은 품목의 MaxStack까지 재사용하고 제작기 전용 슬롯 제한을 유지한 채 슬롯을 확정한다. 이후 BuildingItemStorageApplySystem과 EndBuilding의 실물 수명주기가 반영한다.
- 출고: 일반 창고는 `StorageItemOutputDecisionSystem`이 첫 보관품을, 생산 건물은 `ProductItemOutputDecisionSystem`이 슬롯 0 우선으로 생산품을 선택한다. 채굴기에 별도 보관 구간이 있으면 생산품이 비었을 때 보관품을 선택한다. 외향 벨트의 입구 여유를 검사하고 공통 예약/반영 경로를 사용한다.
- 벨트 이동: `BeltMovementDecisionSystem`이 벨트/건물 인덱스로 이어진 입구와 대면 정지를 판단하고 현재/다음 셀의 간격과 수용량으로 이동량을 계산한다. `BeltMovementExecutionSystem`은 격자·진행도·진입 방향과 시각 위치를 갱신한다. 두 시스템은 Building 맵을 읽은 Job을 Fence에 등록한다. 현재 `BeltDestinationReservationSystem`의 후보는 건물 출고와 라우팅 전달뿐이다. 일반 벨트 이동까지 통합 예약한다고 가정하지 않는다.
- 2026-09-30 F-030 사용자 선택: 일반 BeltTransport 이동 속도를 `GameConstants.MaxBeltSpeed = (1 - ItemSpacing) / MaxSimulationDeltaTime` 이하로 제한한다. 현재 상한은 초당 7.5칸이며 설정 속도도 7.5다. 설정 로더는 비유한 값과 상한 초과를 거부하고, 공통 완공 건물 생성 경로는 기존 기본속도 처리를 유지한 뒤 상한을 적용한다. 한 틱의 이동량은 최대 0.75칸이므로 유효한 progress 범위에서 다음 셀로 이동한 후에도 미조회 다다음 셀 입구까지 최소 간격을 남긴다. 기존 Decision/Execution과 Job/Fence 계약을 유지하며 전방 조회나 일반 이동 예약을 확장하지 않는다. 이 정책은 기존 겹침 복구나 일반 T형 직접 합류 중재를 보장하지 않는다.
- 벨트 진입: 출고 두 Decision과 Splitter/Merger Decision, 목적지 예약은 `BeltEntryUtility.HasEntrySpace`로 현재 공간 스냅샷을 검사한다. 월드 소유권과 활성 `BeltMovementState`를 모두 가진 아이템만 점유에 포함하며, `ItemSpacing`과 `AlignmentEpsilon`, 간격에서 파생한 수용량을 사용한다. 공간 검사와 신규 후보 중재는 별개다. 예약은 출고·Routing 후보 중 목적지당 한 틱 최대 한 개를 기존 `PlacementStamp` 비교로 승인한다.
- 2026-09-30 사용자 확정: 일반 벨트끼리의 T형 직접 합류는 자동 경합 중재·사전 대기·교착 해소 보장 대상에서 제외한다. 합류/분배 중재는 Merger/Splitter의 역할이며 이를 일반 벨트 예약으로 확장하지 않는다. 현재 외향 벨트의 바로 뒤 셀은 출처 건물 또는 라우터이므로, 해당 출력 셀에 추가 일반 벨트가 직접 진입하는 측면 합류도 통합 예약 구현의 근거로 삼지 않는다. 이 정책이 기존 겹침을 복구하거나 불변식 위반을 면제한다는 뜻은 아니다.
- 분배/합류: `SplitterDecisionSystem`은 입력 벨트 기준 forward→right→left, `MergerDecisionSystem`은 출력 벨트 기준 back→left→right 순환 후보를 선택한다. 예약을 통과한 `RoutingTransferDecision`은 `RoutingApplySystem`이 실제 이동과 커서 갱신에 사용한다. 설치 우선순위는 `PlacementStamp`와 해당 비교 구현을 따른다.
- 채굴: Decision이 footprint 아래 첫 유효 자원과 동일 품목 1스택 출력 여유를 검사한다. Execution은 진행도·자원량과 `ProductResult`를 갱신하며 유한 자원 고갈은 ECB로 삭제한다. `ResourceConfig` 부재 시 기본은 유한 자원이다.
- 제작: `CrafterDecisionSystem`이 실행 결정과 `CrafterStateDecision`을 나누어 기록한다. Preparation의 CrafterWorkPreparationSystem과 Execution은 기존 `RecipeConfigLookupUtility.HasRequiredIngredients`로 모든 재료 요구량과 현재 슬롯 수량을 비교한다. Execution은 전체 확인이 성공한 뒤에만 재료를 선소비하고 진행/출력 결과를 만들며, 부족하면 버퍼·삭제 요청·진행도를 변경하지 않는다. `CrafterStateApplySystem`이 상태를 반영한다. 출력은 주생산품과 모든 부산물 슬롯의 여유를 함께 검사한다. 완료한 묶음은 시간 간격이 0이어도 한 번만 출력한다. 레시피 생성기와 Unity 게시 경계는 각 산출량을 한 슬롯의 품목별 MaxStack과 대조한다.
- 레시피 변경: `CrafterRecipeCommandSystem`이 선택 레시피의 해금과 제작 건물 ID, 새 입력 슬롯 계산을 검증한 뒤 진행을 초기화하고 슬롯 수·배정·필터를 함께 갱신한다. 남은 입력 재료는 기존 입력 슬롯 구분을 유지하여 생산물 버퍼의 빈 후속 슬롯으로 옮긴다. 설정 미게시 시 선택 요청을 대기시키고, 무효 레시피/계산 실패는 기존 상태를 보존한다. 철거 승인이 공개된 제작기의 변경·해제 요청은 원본을 보존한 채 소비한다. 유효한 대상의 해제는 0슬롯/빈 Whitelist이며 설정 없이도 처리한다. 입력을 재구성한 틱에는 `EndCommand`에 공개한 `CrafterRecipeInputHold`로 벨트 아이템 및 유체 입고 후보를 보류하고 드론 입력 영역의 수령 가능량을 0으로 제한한다. `WaitingForByproductOutput`은 벨트 입고와 새 제작을 막는다. Execution은 확정된 레시피와 실행 결정으로 선소비·진행·생산 결과를 기록한다. [입고 보류 계약](Docs/Specifications/FluidLogistics.md#레시피-적용-틱의-입고-보류)

## 주요 폴더와 테스트 탐색

개발용 `WorldInvariantValidationSystem`은 [저장 용량 계약](Docs/CodeMemory/Components/ItemsAndStorage.md#storage)의 0슬롯 자격과 저장 슬롯의 길이·품목·수량, 생산품·드론 화물·공사 현장 도착량·연구 회수량을 검사한다. 보고 파일은 World별 세션 ID와 보고 순번을 사용하고 CreateNew로 기록한다. 쓰기 실패는 위반 수를 유지하고 디버그 출력으로 남긴다.

| 경로 | 역할 |
| --- | --- |
| `Assets/Scripts/Authoring/` | 건물·아이템·자원 프리팹 DB 및 아이템 정적 식별 Baker |
| `Assets/Scripts/Components/` | 격자·설정·요청·실제 상태·프레임 결정·버퍼·공간 인덱스 계약 |
| `Assets/Scripts/Phases/`, `Assets/Scripts/Systems/` | 위 실행 단계 및 각 단계의 시스템 |
| `Assets/Scripts/Common/` | 상수, 요청 인터페이스, 방향·라우팅·배치 검증 |
| `Assets/Scripts/Chunks/` | 청크 좌표 변환, 결정론적 자원 생성, 바닥 선택 |
| `Assets/Scripts/Input/`, `Assets/Scripts/Camera/` | 공통 프레임 입력/버튼 수명/UI 입력 차단과 카메라 조작 |
| `Assets/Scripts/Config/` | 건물·월드·레시피 설정 파싱/검증/게시 |
| `Assets/Scripts/Debug/`, `Assets/Scripts/Validation/` | 바닥 진단 표시와 ECS 불변식 검사 |
| `Assets/Scenes/`, `Assets/Resources/Prefabs/` | 장면/SubScene 및 도메인별 프리팹 |
| `Assets/Resources/Config/`, `Assets/StreamingAssets/` | 위 설정 입력과 기존 설정 파일 |
| `Assets/Editor/` | 건물 DB의 명시 등록, 아이템 DB의 Resources 목록 채우기 Inspector와 EditMode 테스트 |
| `Tools/Codex/Verify-Unity.ps1` | PowerShell 7 이상용 Unity 컴파일/선택 테스트 검증 래퍼 |

`Components/`는 도메인별로 나눈다. `Common/`은 격자·방향·공통 요청 계약, `Prefabs/`는 프리팹 DB, `Items/`는 아이템 식별·소유권, `Storage/`는 저장·필터·입력 슬롯, `Buildings/`는 건물 공통·생성·철거·배치 순서, `Construction/`은 배치 검증·공사·자재 요청을 둔다. `Belts/`, `Routing/`, `Resources/`, `World/`는 각각 벨트, 분배·합류, 자원, 청크·월드 생성 계약을 둔다. `Production/`에는 공통 생산 결과와 출력 대기 버퍼를, 그 아래 `Mining/`과 `Crafting/`에는 채굴·제작 전용 계약을 둔다.

각 도메인에서는 상태·버퍼를 `*Components.cs`, 일회성/enableable 요청을 `*Requests.cs`, 프레임 결정을 `*Decisions.cs`, 실행 후 소비되는 임시 결과를 `*Results.cs`, 설정을 `*ConfigComponents.cs`로 구분한다. 공통 인터페이스·독립 계약 파일은 타입 이름을 유지하며, 공간 인덱스와 Fence는 해당 도메인의 `*SpatialIndex.cs`에 함께 둔다. 입출고 결정은 `Storage/BuildingItemDecisions.cs`, 월드 공통 시드·초기 청크 설정은 `World/WorldGenerationConfigComponents.cs`, 임시 생산 결과는 `Production/ProductResults.cs`에 둔다. 파일 분류는 실행 순서나 상태 소유권을 바꾸지 않는다. 현재 파일별 타입은 [C# 파일 색인](<Docs/architecture v2 plan/CodeMemory/CSharpFileIndex.md>)에서 찾는다.

공통 정적 Utility와 확장 클래스의 기본 위치는 `Assets/Scripts/Common/`이다. 청크·바닥 전용인 ChunkUtility와 FloorBiomeSampler는 `Chunks/`의 기존 관례를 유지한다. 건물 통합 설정 BuildingConfigElement의 조회는 `BuildingConfigLookupUtility`의 버퍼/배열 오버로드로 제공한다. 프리팹 조회는 `PrefabLookupUtility`, 자원 패치 반경/매장량의 지원 범위 검사는 `ResourceGenerationConfigLookupUtility`가 담당한다. 표시/UI에서 소유한 Unity 오브젝트의 실행 모드별 해제는 `UnityObjectLifecycleUtility`가 공유한다. 컴포넌트 생성자/변환 연산자와 인덱스 조회 API는 데이터 정의와 함께 둔다. 각 Fence 컴포넌트는 `NativeContainerFence State` 필드를 두며 의존성 추적 구현은 `Components/Common/NativeContainerFence.cs`에서 공유한다. Fence 전용 JobHandle 메서드는 Fence 컴포넌트에 중복하지 않는다. 공유 맵의 생성·내용 갱신·Dispose 및 JobHandle 등록 호출의 책임은 앞의 수명 관리 절을 따른다.

관련 테스트는 `Assets/Editor/Tests/`에서 다음 범위로 먼저 좁힌다. 이름은 존재하는 검증 코드의 위치이며 최신 통과 결과를 뜻하지 않는다.

| 변경 영역 | 우선 확인할 테스트 클래스/파일 묶음 |
| --- | --- |
| 베이킹·아이템 생성·소유권 | `PrefabDatabaseInitializationTests`, `Phase1ItemIntegrationTests`, `Phase1ItemAuthoringPrefabTests` |
| 벨트 이동 | `Phase2BeltExecutionTests`, `Phase2BeltIntegrationTests` |
| 저장·입출고·공간·설정 | `Phase3Storage*`, `Phase3Building*`, `Phase3ItemConfigTests` |
| 월드·청크·자원·바닥 생성 | `Phase4WorldGenerationConfigTests`, `Phase4ChunkLifecycleTests`, `Phase4ResourceGenerationTests`, `Phase4ResourceAuthoringAndSpawnTests`, `Phase4FloorBiomeGenerationTests`, `FloorChunkRenderingTests` |
| 채굴 통합 | `Phase4MinerPipelineTests`, `Phase4EndToEndPipelineTests` |
| 제작·레시피 | `Phase5RecipeConfigTests`, `Phase5CrafterExecutionTests`, `Phase5RecipeChangePipelineTests`, `Phase5CrafterInputSlotTests`, `Phase5CrafterInputPipelineTests` |
| 분배·합류·목적지 예약 | `Phase6*` |
| 배치·현장·자재·건물 스폰 | `Phase7PlacementCommandTests`, `Phase7ConstructionCancelTests`, `Phase7ConstructionCompletionTests`, `Phase7BuildingLifecycleTests`, `Phase7BuildingAuthoringPrefabTests`, `Phase7EndToEndConstructionPipelineTests` |

2026-09-30 사용자 선택에 따라 핵심 통합 흐름과 실제 결함 회귀 중심으로 테스트를 축소했다. 개별 컴포넌트·조회·방향 계산·불변식 검사기 및 반복 정상 경로의 독립 검증 일부는 제거했다. 아이템 렌더 태그·공간 등록과 벨트 시각 위치 검사는 기존 통합 테스트에 흡수했다. F-037 제작기 입력, F-005 생성/철거 경합, F-024 완공 실패 보존 및 프리팹 초기화 검증을 유지한다. 과거 문서의 삭제된 테스트 이름과 실행 건수는 당시 기록이며 현재 검증 범위로 사용하지 않는다.

`TestSupport/EcsWorldTestFixture`가 독립 World를, `TestEntityFactory`가 테스트용 엔티티를, `TestSimulationDriver`가 시간·시스템 실행·ECB 경계를 제공한다. Factory 구성과 실제 Spawn/Baker 구성이 같은지 확인한다. 개별 시스템 직접 호출 테스트와 실제 정렬된 그룹 테스트, 테스트용 ECS 프리팹과 실제 SubScene 베이킹 결과를 구분한다.

`WorldInvariantValidationSystem`은 `OnCreate`에서 `Debug.isDebugBuild`로 활성 여부를 정해 Editor/Development Player에서만 동작하며 기본적으로 매 프레임 아이템·공간·요청 소비·벨트 간격·저장 버퍼·자원 정합성을 검사한다. 위반 횟수를 집계하고 기본 경로 `Logs/InvariantErrors/`에 진단 파일을 남긴다. `Debug.Break()`는 `Application.isPlaying`이 참일 때만 호출하므로 EditMode 테스트에서도 횟수와 기록을 확인할 수 있다. 비개발 Player에도 타입과 비활성 시스템은 존재하지만 진단 경로/세션 초기화와 틱 검사는 수행하지 않는다. 관리 코드 variant의 체크 활성 여부로 이 대상을 바꾸지 않는다. 현재 검사 범위를 모든 건설/후속 도메인에 대한 완전한 보증으로 확대 해석하지 않는다.

## 상세 문서와 적용 범위

| 문서 | 용도와 주의 |
| --- | --- |
| [ECS 컴포넌트 색인](Docs/CodeMemory/Components/README.md) | 컴포넌트별 목적·부착 엔티티·생성·Reader/Writer·단계·소비와 종료를 추적하는 현재 소스 기반 문서. 정적 분석과 실행 검증을 구분한다. |
| [건설 현장과 드론 자재 공급 명세](Docs/Specifications/ConstructionAndDroneSupply.md) | 확정한 건설·공급·회수·예약 규칙과 2026-10-05 phase 책임 분리. 기획 전체 및 실제 드론 운송의 구현 완료를 뜻하지 않는다. |
| [C# 파일 색인](<Docs/architecture v2 plan/CodeMemory/CSharpFileIndex.md>) | 현재 주요 타입과 시스템 파일을 찾는 탐색 자료. |
| [V2 전환 이력](<Docs/architecture v2 plan/V2 Transition History.md>) | 완료 기준과 이식 제외·보류 및 당시 검증 기록의 연결. |
| [프리팹 계약](Docs/CodeMemory/Components/Prefabs.md#베이킹과-런타임-구성) | 베이킹과 런타임 Spawn의 책임 및 DB 준비. |
| [연구건물 명세](Docs/Specifications/ResearchBuilding.md) | 확정된 연구 게임 규칙/보상/구현된 UI와 남은 실제 조작 확인/임시 밸런스를 구분한다. 실제 실행 근거는 연구 컴포넌트 계약과 해당 테스트 기록을 따른다. |

미이식 동작과 보류 정책은 [V2 전환 이력](<Docs/architecture v2 plan/V2 Transition History.md#이식-범위와-후속-항목>)에서 현행 도메인 명세로 연결한다. 과거 구현을 참고해 제품 동작을 바꾸려면 사용자 결정과 현재 실행 계약을 확인한다.

## 기획 불명확성 및 확인

- 기능 구현에 필요한 기획이 부족하거나 선택지에 따라 게임 동작 또는 설계가 달라지는 경우 임의로 결정하지 않는다.
- 구현 전에 현재 코드, 이 문서 및 적용 도메인 명세를 확인한다. 미이식 동작은 V2 전환 이력과 현행 기획을 함께 확인한다.
- 위 자료에서도 의도를 확인할 수 없으면 구현을 진행하지 말고, 동작이나 설계를 결정하는 선택지를 사용자에게 질문하여 확인받는다.
- 명확하게 정의되지 않은 게임 규칙이나 동작을 새로 추가하지 않는다.
- 기존 규칙 안에서 판단할 수 있는 일반적인 코드 구현 세부사항은 사용자에게 묻지 않고 진행하되, 기존 동작과 책임 경계를 유지한다.

## 변경 및 검증 시 주의

- Unity 버전은 `ProjectSettings/ProjectVersion.txt`, 패키지 버전은 `Packages/manifest.json`을 따른다.
- C# 또는 에셋을 변경한 경우에는 변경 범위에 맞는 Unity CLI 컴파일/재컴파일 확인을 수행한다. C# 변경은 크기와 무관하게 항상 확인한다. 읽기 전용 분석이나 문서만의 변경에는 새 컴파일을 실행하지 않는다. 비동기 명령은 제출만으로 완료로 간주하지 말고 최종 상태를 확인한다.
- 새 테스트는 실제 발견한 버그의 재현·재발 방지 또는 기존 테스트가 다루지 않는 핵심 게임 흐름을 검증할 때만 추가한다. 코드의 복잡성이나 변경량만으로 테스트를 추가하지 않는다.
- 새 테스트를 만들기 전에 관련된 기존 테스트를 확인한다. 같은 흐름의 기존 테스트에 필요한 assertion을 추가할 수 있으면 이를 우선하고, 동일한 실패를 잡는 테스트를 중복 생성하지 않는다.
- ECS 테스트의 빈 World/수명은 `EcsWorldTestFixture`를 재사용한다. 실제 GameSimulation 흐름은 명시적으로 `CreateFullGameSimulation`을 호출해 공통 DB/설정 전제를 준비하고 `TestSimulationDriver.CreateFullPipeline`의 제품 그룹 등록/정렬을 사용한다. 준비 누락/초기화 실패 자체를 검증하는 격리 사례에는 이 helper를 자동 적용하지 않는다. 이 입력 구성은 제품 파일 로드/장면/Baker 시작 검증의 대체가 아니다.
- 공통 그룹/필수 Config/해금/전력 전제가 바뀌면 관련 Factory/Driver와 직접 사용하는 기존 fixture를 같은 변경에서 갱신한다. 운송용 기본 스택/범위/건설 비용은 `FullGameSimulationTestRig.SeedTransport`에서 적용하며 공통 준비가 호출자의 기존 값을 덮어쓰지 않게 한다. 개별 사례의 건설비 등은 명시적 설정 helper로 준비하고, 운송 준비를 호출하는 순서 때문에 유실되지 않게 한다. 기본 준비와 시나리오 입력의 검증은 관련 기존 통합 사례에 보완하고, 매 작업마다 별도 준비 검사나 전체 테스트를 추가하지 않는다.
- 단순 대입·조회, 컴포넌트 존재 확인, 코드 이동·이름 변경만을 위한 테스트, 구현을 그대로 따라 쓰는 검사, 통합 테스트가 이미 검증하는 정상 경로의 별도 테스트는 만들지 않는다. 핵심 흐름 검증에 필요한 상태 확인은 해당 통합 테스트 안에서 수행한다.
- 세부 단위 테스트는 소유권 손실·중복 생성·데이터 유실·계산 오류 등 중요한 실패를 통합 테스트로 재현하기 어려울 때만 예외적으로 작성한다. 정상·실패·경계 사례를 형식적으로 나열해 테스트를 늘리지 않는다.
- 새 테스트를 추가할 때는 잡으려는 구체적인 실패와 기존 테스트만으로 부족한 이유를 작업 설명에 짧게 밝힌다. 이 기준 안의 테스트 추가에 별도 승인을 반복해서 요청하지 않는다.
- 동작과 데이터 계약을 유지하는 이름 변경·파일 분리 등 단순 리팩터링은 기본적으로 컴파일만 확인한다. 동작·계약 변경이나 구체적인 회귀 위험이 있으면 영향을 받는 가장 작은 기존 EditMode 테스트 묶음을 실행한다. 관련성은 폴더·Phase 이름보다 실제 호출 관계와 데이터 계약으로 판단한다.
- 실제 플레이 동작, UI·입력, 시각적 결과 등의 수동 작동 테스트는 사용자가 직접 수행한다. 명시적으로 요청받지 않은 경우 Play Mode 기반 작동 검증을 수행하지 않는다.
- 관련 테스트 실패 또는 다른 시스템에 영향을 준다는 구체적인 근거가 있을 때만 검증 범위를 확대한다. 명시적인 요청 없이 변경과 무관한 검증을 추가하지 않으며, 전체 EditMode 테스트와 Play Mode 검증은 사용자가 명시적으로 요청한 경우에만 수행한다.
- Unity 도구 선택은 아래 "Unity CLI / MCP 사용 규칙"을 따르고, 명령 경로와 검증 순서는 "Unity CLI 검증 절차"를 재사용한다.
- 관련 시스템을 수정하면 해당 영역 문서의 "함께 확인할 영역"과 `Assets/Editor/`의 연관 테스트를 먼저 확인한다.
- 컴파일/EditMode 테스트 성공은 Play Mode 입력, UI, 시각 결과, WebGL/브라우저 동작이나 persistence를 증명하지 않는다. 검증 보고에서 관련된 미수행 항목을 구분한다.
- 이 문서와 상세 문서는 현재 구조를 찾기 위한 지도다. 개별 필드와 분기 조건은 항상 실제 소스를 다시 확인한다.

### Unity CLI / MCP 사용 규칙

- Unity 작업은 CLI를 기본 실행 경로로 사용하고 MCP를 보조로 사용한다. 컴파일/테스트/빌드, 반복 실행과 로그/결과 저장은 CLI를 우선하며, 일반 검증은 아래 절차의 기존 래퍼를 재사용한다.
- Editor 상태, 씬/에셋 조회와 단발 조작도 CLI로 수행할 수 있다. MCP가 해당 작업의 입력과 결과를 더 명확하게 제공하거나 CLI 호출 경로에 문제가 있을 때 MCP를 사용할 수 있다. 도구 선택으로 작업 범위나 검증 범위를 확대하지 않는다.
- Editor를 대상으로 하는 CLI 명령에는 이 프로젝트의 절대 경로를 `--project-path`로 지정한다. MCP로 Editor 작업을 시작하거나 재연결한 뒤에는 상태 조회로 실제 대상 프로젝트 경로가 이 프로젝트와 일치하는지 확인한다.
- 같은 Editor의 컴파일, 테스트, 빌드, Play Mode 전환, 씬/에셋 변경처럼 서로 간섭하는 명령은 CLI와 MCP를 포함해 순차 실행한다. 앞선 작업의 완료 또는 오류를 확인한 뒤 다음 작업을 제출한다. 진행 확인에 필요한 상태 조회는 수행할 수 있다.
- 응답 중단이나 시간 초과를 실행 실패로 단정하지 않는다. 재시도하거나 다른 경로로 같은 작업을 제출하기 전에 Editor 상태, 진행 중인 작업과 결과를 확인하고, 중복 실행이 발생하지 않는 경우에만 다시 제출한다. 완료를 확인할 수 없으면 미확인 상태로 보고한다.
- 공식 Unity MCP(`unity mcp`)와 CLI의 Editor 명령은 같은 Pipeline 기반을 사용한다. MCP 연결에만 문제가 있으면 CLI 직접 호출로 진단할 수 있지만, 공통 Pipeline이 응답하지 않으면 두 경로 모두 Editor 제어가 제한된다. 연결 장애를 이유로 같은 명령을 반복 제출하지 않고 연결/Editor 상태와 관련 로그로 원인을 좁힌다.
- MCP를 사용해도 아래 검증 절차의 최종 완료, 컴파일 오류, Editor 준비 상태와 어셈블리 최신성 기준을 동일하게 적용한다. 같은 작업을 CLI와 MCP에서 조회한 결과는 독립된 두 번의 검증으로 계산하지 않는다.

### Unity CLI 검증 절차

Unity CLI 작업에는 설치된 스킬의 적용 지침을 따르되, 매 작업마다 전체 명령 목록이나 고급 참고 문서를 다시 출력하지 않는다. 아래 검증된 경로를 사용하고, 실행 파일 부재·버전/스키마 변경·명령 오류가 확인될 때만 해당 명령의 도움말이나 관련 참고 절을 조회한다.

```powershell
$unityCli = 'C:\Users\cyc07\AppData\Local\Unity\bin\unity.exe'
$planetMinerProject = 'C:\Projects\unity\PlanetMiner\planet miner'
```

일반 검증에서는 `Tools/Codex/Verify-Unity.ps1`을 우선 사용한다. `-CheckOnly`는 연결/현재 명령/기존 작업/Play 상태만 읽으며 컴파일·테스트 통과를 뜻하지 않는다. `-CompileOnly`는 컴파일만, `-TestFilter '<관련 테스트>'`는 컴파일 후 지정한 EditMode 테스트만 실행한다. 빈 필터/0건 실행/생략·불확정 결과는 통과로 처리하지 않는다. 전체 EditMode 테스트는 사용자가 명시적으로 요청한 경우에만 `-AllEditModeTests`로 실행한다.

래퍼는 현재 CLI가 게시한 명령 이름을 실행당 한 번 확인하고 같은 프로젝트의 래퍼 실행을 직렬화한다. 직접 CLI/MCP 호출에도 앞 절의 순차 실행 규칙을 적용한다. CLI 한 호출은 `-CommandTimeoutSeconds`(기본 30초), 컴파일/준비 완료 대기는 `-TimeoutSeconds`(기본 300초), 테스트 완료 대기는 `-TestWaitSeconds`(기본 600초)로 구분한다. 비동기 테스트 접수는 제출부터 CLI 작업 완료까지 하나의 단조 시계로 `-CommandTimeoutSeconds`를 적용한다. 상태 조회와 재시도는 남은 시간 안에서 수행한다. 테스트 완료 대기를 늘리는 것은 Pipeline/NUnit 자체의 실행 제한을 바꾸지 않는다. 장시간 부하는 명시적으로 선택한 필터와 해당 테스트의 제한을 별도로 확인하며 일반 회귀에 자동 포함하지 않는다.

결과는 기본 `Logs/Codex/VerifyUnity/<runId>.json` 또는 `-ResultPath`에 단계별로 저장한다. 비동기 테스트는 CLI 작업 ID로 제출한 명령의 접수 완료를 확인한 뒤 테스트 상태와 최종 통계를 읽는다. 필터 실행과 전체 EditMode 실행 모두 컴파일 후 탐색한 실행 대상과 완료 결과의 이름 및 각 이름의 출현 횟수를 대조한다. 명시적 실행 전용(Explicit) 테스트와 그 하위 케이스는 탐색 대상에서 제외한다. 직전 실행의 0건 또는 실행 준비 오류는 다음 검증의 접수를 허용한다. 기대 목록과 실제 결과가 모두 비면 NoTests, 일부 케이스가 누락되면 MismatchedReceipt, 실행 준비 오류가 있으면 TestExecutionError로 보고한다. 공용 테스트 상태에는 실행 ID가 없어 외부 CLI가 같은 케이스 전체를 다시 실행하면 두 결과를 구별할 수 없다. 연결 중단/시간 초과 시에는 결과 파일의 작업 종류/필터/접수 식별자(제공된 경우)/StatusPath와 기존 상태부터 확인하며 변경 작업을 자동 재제출하지 않는다. API가 결과를 해당 접수와 연결해 증명하지 못하면 미확인으로 남긴다. 오류 종류/실패명/통계만 요약하고 원본 JSON을 반복 출력하지 않는다. 래퍼 변경은 `Tools/Codex/Tests/Verify-Unity.Tests.ps1`의 모의 CLI 재현으로 먼저 확인한 뒤 필요한 실제 검증을 순차 실행한다. 래퍼가 실행되지 않거나 결과 해석 오류가 있는 경우에만 아래 개별 명령으로 진단한다.

1. 코드·에셋 변경을 한 묶음으로 마친 뒤 검증한다. 대상 프로젝트가 열린 Editor에 연결되어 있으면 `command` 경로를 사용하며 standalone `unity test`를 실행하지 않는다. 연결이 없으면 그 상태를 확인하고 설치된 CLI의 해당 연결/오프라인 절차만 조회한다. Editor 설치·교체나 무조건적인 명령 재시도로 우회하지 않는다.
2. 아래 명령으로 재컴파일을 시작한 뒤 종료 상태를 확인한다. 명령들은 순차적으로 실행하며, 다음 테스트 명령은 컴파일 확인을 마친 뒤 실행한다.

   ```powershell
   & $unityCli command script recompile --focus false --caller plugin --skill unity-cli --project-path $planetMinerProject --format json
   & $unityCli command script recompile_status --caller plugin --skill unity-cli --project-path $planetMinerProject --format json
   ```

3. 상태 응답은 외부 JSON의 성공/오류부터 확인한다. CLI beta17의 root catalog/명령 결과 응답도 사용하므로 래퍼는 명령별 필수 필드가 맞는 root 객체만 기존 envelope로 정규화한다. root 배열/null/오류를 성공으로 간주하지 않고 테스트 접수의 성공/모드/필터 검증을 유지한다. `data.result`가 문자열이면 한 번 더 JSON으로 파싱하고, 객체이면 그대로 사용한다. null·파싱 실패·연결 오류는 완료로 간주하지 않는다. `completed` 또는 `up_to_date`라는 이름만으로 통과시키지 말고 `failed:false`, `errors:[]`, Editor가 준비되어 있고 컴파일/리로드 중이 아님을 확인한다. `up_to_date`이면 `Library/ScriptAssemblies/Assembly-CSharp.dll`이 최신 프로젝트 C# 소스보다 오래되지 않았는지 확인하고, 테스트 변경 시 테스트 어셈블리의 최신성도 확인한다.
4. 비동기 작업은 polling하되 상태 변경·새 오류·최종 결과만 출력하고 동일한 전체 응답을 반복 출력하지 않는다. `error`/`failed`/`cancelled` 등 명시적 종료 상태는 즉시 실패로 처리하고 원래 메시지를 보존하며, 시간 초과까지 기다리지 않는다. 짧은 연속 polling 대신 간격을 늘리며 기다리고, 한 번의 대기는 60초 이내로 제한한다. 예상 시간을 넘기면 연결/Editor 상태와 필요한 로그만 진단한다. 재연결 중 일시 오류는 상태 조회를 복구하며, 작업 상태가 불명확하다는 이유만으로 컴파일이나 테스트를 중복 제출하지 않는다.
5. 위 기준에 따라 테스트 실행이 필요한 경우에만, 컴파일 확인 후 가장 작은 관련 테스트 필터를 지정해 실행한다. `<관련 테스트 클래스 또는 필터>`는 실제 대상 이름으로 바꾼다. 컴파일만으로 충분한 변경에는 이 단계를 생략한다.

   ```powershell
   & $unityCli command test run --mode editor --filter '<관련 테스트 클래스 또는 필터>' --async-tests true --caller plugin --skill unity-cli --project-path $planetMinerProject --format json
   & $unityCli command test status --caller plugin --skill unity-cli --project-path $planetMinerProject --format json
   ```

6. 테스트도 최종 완료를 확인한다. 성공 시 필터와 Total/Passed/Failed/Skipped/Inconclusive 등 제공된 통계만 보고하고 전체 통과 목록·원본 로그를 다시 넣지 않는다. 실패 시 해당 테스트의 메시지와 필요한 스택을 확인한다. 수정 전 assertion이 실행되었다면 테스트 어셈블리 반영 여부부터 확인한다.
7. 추가 코드/에셋 변경, 검증 실패, 오래된 어셈블리 등 결과를 무효화하는 근거가 없다면 같은 컴파일·테스트를 반복하지 않는다. 새 변경이 있으면 그 변경 이후의 컴파일을 확인하고, 테스트 재실행 여부와 범위는 위 기준으로 판단한다. 완료된 결과를 다시 보고하려는 목적만으로 재실행하거나 전체 테스트로 확대하지 않는다.

2026-10-31 자동 인계 요청은 DroneActionRequestDecisionSystem이 픽업/정상 납품/안전 방출을 함께 소유한다. 일반 운반 공간 부족은 양수 배터리의 화물/확보량을 유지하며 대기한다. 공개 도착의 실제 목적지 납품은 0 배터리를 허용하고, 잔여 화물은 기존 중단 정산/보존/비상 귀환으로 연결한다. 자세한 1A/2A는 [납품 계약](Docs/Specifications/DroneDelivery.md)을 따른다.

### 건물 정보/영역별 운반 UI

[정보/영역별 운반 계약](Docs/Specifications/BuildingInfoAndItemOperations.md)을 따른다. WorldInteractionController는 기존 입력 원본에서 건설이 소비하지 않은 프레임만 정보 선택에 전달한다. 정보 조회는 주 시설도 허용하며 현장 완공의 위치/BuildingId/PlacementStamp를 확인해 선택을 이관한다. 일반 보관/입력부의 명시 반입·반출과 생산품 반출은 영역별 root로 처리하고 자동 상대는 기존 창고류로 제한한다. 연구 명시 운반은 자동 불필요 회수와 목적을 구분하며 현재 연구/2주기/회수 대기 제한을 보존한다. 원본 UI 데이터와 작업 상태를 중복 소유하지 않고 공통 WorldUi 결과 소비자가 세션/World/요청 전체 ID가 맞는 화면에만 결과를 전달한다. Relay는 등록별 pending을 소유하고 건물 선택 변경은 대기를 비우며 World 교체/비활성은 등록을 해제한다. 기본 World 교체가 선택 갱신보다 먼저 발생해도 건물 수신자가 이전 결과의 화면 반영을 차단한다. 실제 UI 조작 인수는 자동 EditMode 및 아래 갱신 수명 Play 확인과 구분한다.

### 연구/작업/드론 표시

[연구/작업 표시 계약](Docs/Specifications/ResearchAndTaskPresentation.md)을 따른다. 연구는 선행 관계 자동 배치와 조회/시작 분리, 주기 재료/계획 총재료 구분을 적용한다. ResearchPanelController/TaskOverviewController와 SimulationOverviewView는 전역 조회와 연구 선택 요청만 담당하고 기존 정보 패널은 연구/드론/정거장 원본을 표시한다. WorldTaskVisualView는 예정 건물의 읽기 전용 Mesh와 독립 표시 객체만 소유하며 실물/점유/예약을 만들지 않는다. Registry의 ResearchCycleResetResult는 Command/EndCommand와 완료 Apply/EndBuilding이 게시하는 마지막 초기화 표시 결과이며 UI는 새 revision만 잠깐 표시한다. 기존 유효 사전 등록 Registry에 결과가 없어도 게임 진행을 차단하지 않는다. 실제 UI/Play/Player/성능은 자동 검증과 구분한다.

네 표시 타입은 PeriodicWorldView의 인스턴스별 비배율 0.2초 LateUpdate를 공유한다. 명시적 Refresh와 활성화 수명은 파생형이 유지한다. 2026-11-15의 [함수 재설계 실행 기록](Logs/Codex/MethodRefactor/execution-report.md)은 실제 Play의 timeScale=0/비활성/재활성/직접 갱신과 Windows Player 빌드/Burst AOT를 구분해 기록한다. 이는 화면 조작/시각 인수나 성능 검증 완료를 뜻하지 않는다.


