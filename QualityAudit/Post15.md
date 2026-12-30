# rev15 이후 품질 검수 후속 조치

2026-12-29 KST / `Gentlet/planetminer-quality-audit` / HEAD `8df579a3b4300d3c464fb17eb9d41cac4adb6f87`

시작 시 추적 파일 57개와 미추적 `QualityAudit/`의 수정 상태를 기준으로 작업했다. rev15의 `input.txt` SHA-256은 `d87f487f19e73d60cf508f30c125b71a9b46c42067c134311e037bff67779d21`로 유지했다. 그 목록과 현재 Git 파일 식별값을 대조하면 C# 9개와 문서 5개가 다르다. 아래 수치는 이 후속 버전의 결과다. 모든 결과 경로는 저장소 루트 기준이며 `TestResults/Post15/`는 로컬 증거 폴더다.

## 항목별 판정

|번호|판정|변경과 근거|검증|
|---|---|---|---|
|1|수정함|[저장](../Docs/Systems/SaveLoad.md#슬롯과-호환), [철거](../Docs/Drones/Demolition.md#정거장-준비와-재배치), [입력](../Docs/UI/WorldInput.md#설정-적용), [생산](../Docs/Systems/Production.md#레시피-변경), [정거장](../Docs/Drones/Stations.md#망과-귀환)을 현행 코드와 대조했다. 완공 요청 또는 정거장 철거 회수 사유가 있을 때만 18을 쓰며 17까지만 지원하는 실행 파일은 읽지 못한다. 타망 회수의 소유권, 전원 경로 재확인, 마우스 재지정과 재확인 범위, 동일 설정의 주기 보존과 완공 요청 선처리, 충전 설비 자격을 반영했다.|아래 필터와 문서 정적 대조. 이전 실행 파일을 직접 구동하지 않았다.|
|2|수정함|`GameDroneSaveValidation.cs`가 명부/요청/결과/기체/슬롯별 거절 사유를 예외에 남긴다. `GameSessionStartView.cs`가 캡처 도중 InvalidDataException/InvalidOperationException을 상태 검사 실패로 안내하고 원래 예외를 기록한다. `DroneStationRelocationReplanTests.cs`에서 표식 누락, 잘못된 수납 성공, 로그/안내 및 쓰기 미시작을 검사한다.|DroneStationWorldTests, ContentSaveCompatibilityTests, GameSessionStartViewTests|
|3|수정함|`GameSaveSlot.cs`의 파일 작업자에서만 0x80070497에 최대 2회 재시도한다. 대기 요청은 10ms + 20ms다. 매번 원본 상태/식별값과 검증한 임시 파일을 확인한다. 이미 게시됐으면 재교체하지 않는다. 원본만 옮겨진 경우 검증한 임시 원본을 빈 본 경로에 되돌린다. 복구가 막혀 원본만 남으면 다음 세션도 접근 오류로 처리한다. `GameSessionStartViewTests.cs`에서 11개 오류/부분 진행 사례를 주입했다.|GameSessionStartViewTests. 실제 OS의 간헐 오류를 무작위로 재현한 수치는 아니다.|
|4|수정함|`DroneStationRelocationDecisionSystem.cs`에서 한 명부의 보관 기체 중 같은 출발/도착 Entity 쌍의 직전 결과만 재사용한다. 각 기체의 요청/취소/예약을 먼저 확인한다. 정박 기체는 개별 위치와 잔량을 사용한다. 이번 Reservation의 새 목적지는 다음 Decision에서 확인한다.|DroneStationDemolitionTests, DroneStationWorldTests 및 아래 격리 측정|
|5|사용자 결정 필요|`GameFluidSave.cs`의 설비 수 검사를 유지했다. 현재 정의로 생성하는 `GameWorldRestore.RecordBuildings`와 `BuildingLifecycleUtility`를 거쳐 유체 역할이 추가되거나 사라지면 수가 달라질 수 있다. 유체 역할끼리 바뀌면 수 비교만으로는 식별되지 않는다.|ContentSaveCompatibilityTests 및 아래 대조 실험|
|6|수정함|[도구 구분](README.md#현재-소스에서-읽는-방법)에 로컬 증거와 재사용 범위를 적었다. `run.py`, `run_recipe_play.py`, `Recheck/check.py`, `Resolution/snapshot.py`, `Resolution/run.py`, `Resolution/verify_resolution.py`에서 저장소 위치와 Editor 경로의 PC 의존성을 제거했다. 과거 증거 자체의 절대 경로/버전/지문은 유지했다.|Python 11개 구문 검사, 문서 링크/앵커 검사, rev15 사전 검사. 과거 장면 실행기와 보고서 생성기는 실행하지 않았다.|
|7|수정함|`DroneTaskDecisionSystem.cs`의 private WaitingForEnergy와 전용 플래그를 없앴다. 평가 미완료와 도달 가능 후보의 우선순위를 유지한다. 경로 평가의 WaitingForEnergy는 화물을 버리지 않고 기다리는 판정에 계속 사용한다.|DroneRetargetingTests, DroneStationDemolitionTests|
|8|수정함|`WorldInputFrame.cs`에 오른쪽 버튼의 전이 직후 상태와 구간 겹침을 구분했다. 기존 개별 입력 사례에는 연속 전이와 독립 정방향 기준의 조합 검사가 없었다. `WorldInputPipelineTests.cs`가 초기 상태 4개 × 네 전이의 변경 패턴 81개 × 설정 키 패턴 16개, 총 5,184개를 검사한다.|WorldInputPipelineTests. 기존 257,424개 진단은 이번에 다시 실행하지 않았다.|

## 이관 대기 측정

[격리 측정 코드](Resolution/Diagnostics/BlockedRelocation.cs)는 실제 테스트 World에서 전용 재고를 확보한 후 목적지를 5,000칸으로 옮겨 경로를 막는다. 모든 보관 기체의 원점/목적지가 같다. 매번 재계획 후보의 개수/작업/명부 순서와 의도 0건을 확인했다. 같은 입력으로 Decision 한 번과 의존성 완료만 측정했다. 예열 5회 뒤 31개 표본의 중앙값과 최대값이며 단위는 ms다. `before-bench.json`, `after-bench.json`, `after-repeat.json`, `after-r3.json` 순이다.

|정거장|기체|수정 전 중앙/최대|수정 후 1차 중앙/최대|수정 후 2차 중앙/최대|최종 중앙/최대|
|---:|---:|---:|---:|---:|---:|
|8|1|0.1802 / 0.2233|0.2221 / 0.2814|0.3425 / 0.3737|0.2593 / 0.4032|
|8|8|0.6407 / 0.8707|0.3710 / 0.7801|0.4972 / 0.5478|0.3903 / 0.5282|
|8|32|2.2130 / 2.6046|0.8081 / 1.0950|0.7514 / 1.2792|0.7340 / 0.9183|
|64|1|2.1632 / 3.2386|4.0935 / 41.3115|3.1456 / 4.3111|3.2395 / 4.3498|
|64|8|14.1091 / 25.7963|6.2425 / 14.3816|3.3156 / 4.4520|3.2176 / 4.5304|
|64|32|56.6955 / 75.6255|4.7046 / 9.5127|3.9736 / 5.0959|4.0033 / 4.9462|

재사용이 없는 1기 조건은 수정 후 모두 느리게 관측됐다. 별도 Editor 부하를 통제하지 않았으므로 이 차이의 원인을 단정하지 않는다. 목적지가 매번 바뀌는 경우, 대기와 출고가 섞인 실전 전체 틱/프레임, Player, P99와 프레임 누락은 측정하지 않았다.

## 유체 역할 변경 대조

[FluidRoleChange.cs](Diagnostics/FluidRoleChange.cs)로 실제 기본 설정과 SubScene을 사용해 전신주 11000005가 있는 World를 캡처했다. 같은 스냅샷은 기존 정의로 복원됐다. 별도 후보에서 이 건물에만 Pipe 역할을 더한 게시 설정은 `BuildingConfigLoader.ValidatePublishedConfig`를 통과했지만 복원은 `저장한 유체 설비 기록 수가 복원된 설비 수와 다릅니다.`로 거절됐다(`fluid.json`). 메모리에서 향후 정의 변경을 모의했으며 배포된 과거 슬롯의 실패를 확인한 것은 아니다.

설비 누락은 손상된 저장에서도 발생한다. 일괄 허용하면 기존 잔량과 망이 소실될 수 있다. 향후 호환되지 않는 정의 변경 시 콘텐츠 버전을 올려 이전 저장을 차단하거나, 이전 버전/건물 ID별 명시적 변환을 도입해 신규 설비의 초기값과 제거되는 재고/배관의 처리 규칙을 정할 수 있다.

## 실행과 실패 기록

Unity 6000.6.8f1 / CLI 1.1.0 / 이 경로 전용 batchmode Editor. PowerShell 7을 찾지 못해 Verify-Unity.ps1의 컴파일 상태/테스트 탐색/개별 접수 작업 ID/완료 결과 대조를 CLI로 직접 실행했다. `compile.json`은 completed, failed=false, compilationFailed=false, errors=[]다. `editor.json`은 ready, 비컴파일/비리로드다. 최종 필터별 탐색과 실행 이름이 일치했다. 각 파일은 `TestResults/Post15/`에 있다.

|필터|통과/전체|실패/생략/불확정|결과 파일|
|---|---:|---|---|
|GameSessionStartViewTests|19/19|0/0/0|GameSessionStartViewTests.json|
|DroneStationWorldTests|10/10|0/0/0|DroneStationWorldTests.json|
|ContentSaveCompatibilityTests|23/23|0/0/0|ContentSaveCompatibilityTests.json|
|WorldInputPipelineTests|43/43|0/0/0|WorldInputPipelineTests.json|
|DroneRetargetingTests|21/21|0/0/0|DroneRetargetingTests.json|
|DroneStationDemolitionTests|66/66|0/0/0|DroneStationDemolitionTests.json|

최종 182/182. 이전 실패는 아래와 같다. 세 테스트 실패의 전체 스택은 각 파일의 `results[].stackTrace`에 있다.

- 첫 컴파일에서 `DroneStationRelocationDecisionSystem.cs(126,46): error CS1003: Syntax error, ',' expected`가 발생했다. 호출 인자 중복을 고쳤다.
- `DroneStationWorldTests-R1.json` 9/10. RelocationReceiptsCannotBeSharedOrReplacedByATask에서 기체 소유권 검사가 먼저 거절했다. 원래 단언을 유지하고 표식 누락을 분리했다.

```text
  Expected: String containing "이관 요청 표식이 없습니다"
  But was:  "드론 이관 요청 또는 멤버에 등록되지 않은 기체가 있습니다."
```

- `DroneStationWorldTests-R2.json` 9/10. 같은 사례의 592행에서 `System.ObjectDisposedException : Attempted to access BufferTypeHandle<DroneStationRelocationMemberElement> which has been invalidated by a structural change.`가 발생했다. 캡처 뒤 버퍼를 다시 가져왔다.
- `WorldInputPipelineTests-R2.json` 42/43. SelectionPressMatchesForwardButtonIntervals 79행에서 이전 누름이 유지된 경우의 테스트 입력을 잘못 구성했다. 최종 Held를 실제 상태에서 구성했다.

```text
  initial=2, pattern=0, modifiers=0
  Expected: -1
  But was:  2
```

- 첫 비동기 테스트의 빈 접수 본문에서 `JSONDecodeError: Expecting value: line 1 column 1 (char 0)`가 발생했다. 완료 상태를 조회한 후 작업 ID까지 확인하는 방식으로 재실행했다. 최종 실행만 합산했다.
- 콘솔 상태 확인 시 consoleErrors=3이었다. 두 UI 누락 오류와 이관 요청 표식 오류는 테스트가 예상한 로그다. 누적 버퍼에는 초기 컴파일 오류와 콘솔 명령 탐색 오류도 있다. 콘솔을 지우지 않았다.
- 과거 검증기 `verify_resolution.py --preflight`가 Editor 연결 중 `Evidence mismatch: Editor lock present`로 차단됐다. 전용 Editor 정상 종료 뒤 `Evidence mismatch: Unexpected Assets or worktree changes`로 종료했다. 기존 정본 문서 변경이 범위 검사에서 먼저 검출된다. rev15 지문 갱신이나 재봉인은 하지 않았다.

## 검수와 남은 범위

격리된 읽기 전용 검수에서 Decision/컴포넌트, 저장/재시도, 월드 입력/UI, 가독성/주석, 문서 계약을 확인했다. 문서에서는 미해제 누름의 판정 시점과 완공 레시피 요청의 복원/적용 시점을 구분하고, 콘텐츠 버전 변경을 향후 선택지로 명시했다. 복구 실패의 임시 원본이 남은 경우를 빈 슬롯으로 표시할 수 있다는 지적을 반영해 새 세션의 읽기와 쓰기를 모두 차단했다. 실행 테스트에서는 임시 원본이 잠겨 검증할 수 없는 경우를 주입했다. 검증 성공 직후 이동만 실패하는 경우는 정적으로 확인했다.

문서 20개에서 링크 998개(로컬 증거 253개), 앵커 470개를 확인했고 누락은 없었다. 줄 번호 앵커는 파일 범위만 확인했다. 반복 절차 검수에서 기존 검증 도구를 유지하기로 했다. 경로 이식성은 Windows에서 소스와 구문을 확인했다. 다른 PC/운영체제에서 실행하지 않았다.

프로젝트에 `.codex/agents/*.toml`과 `.claude/agents/*.md`가 없어 역할 원문 일치와 Claude 지정 프로필 검수는 미완료다. 공통 절차를 사용했으며 가독성은 Terra 대체 검수다. 전체 EditMode, Play Mode, 실제 사용자 슬롯과 배포 Player는 실행하지 않았다. 전체 임시 파일 복구를 자동화하거나 새 정책을 정하지 않았다. 일반 UI 위의 재지정 카메라 입력, 무전력 경유 대기, 극단 좌표 정박 문제는 변경하지 않았다. Unity가 생성한 미추적 `planetminer-quality-audit.slnx`는 제출에서 제외할 후보다. 기존 증거 파일의 삭제는 제안하지 않는다.

## 후속 조치 / 저장 슬롯 복구와 기본 유체 역할 호환 정책

2026-12-29 KST / 앞의 항목 3과 5를 후속 지시로 보완했다. 앞선 기록의 판정과 수치는 그 실행 당시의 값이다. 아래 증거는 저장소 루트의 로컬 전용 `TestResults/SlotRecovery/`에 있다.

### 저장 슬롯별 처리

- 같은 잠금 규약을 따르는 작업끼리 직렬화한다. `Assets/Scripts/Saving/GameSaveSlot.cs`의 읽기와 쓰기는 파일 작업자에서 `SlotAccess`와 같은 슬롯의 `.lock`을 차례로 얻는다. 잠금 획득 실패는 `IoError`다. 남은 파일을 복구하거나 정리하지 않는다.
- 정상 본 파일이 있으면 검증 후 `slot-01.sav.<소문자 16진수 32자리 GUID>.previous`만 정리한다. 심볼릭 링크 등 재분석 지점과 유사 이름, `.bak`는 제외한다. 하드 링크는 판별하지 않는다. 손상/비호환 본 파일에서는 정리하지 않는다. 삭제 실패는 경고를 남기며 성공을 바꾸지 않는다. 정상 파일을 다음에 읽거나 저장할 때 다시 시도한다.
- 본 파일이 없고 모든 후보가 제품 Reader 검증을 통과하며 식별값이 같으면 본 파일 재검증까지 `FileShare.Read` 핸들을 유지한 채 하나를 새 `.recovery.tmp` 파일로 복사한다. 복사본과 후보를 다시 대조한 뒤 빈 본 경로로만 이동한다. 이동한 본 파일의 식별값까지 검증하고 핸들을 놓은 뒤 후보별로 삭제 직전에 다시 비교한다. 달라진 후보는 남긴다. 이번 복사본만 실패 정리 대상으로 삼으며 기존 `slot-01.sav.tmp`와 남은 다른 복사본은 복구에 쓰지 않는다. 슬롯 한 개 분량의 추가 여유 공간과 파일 입출력이 필요하다.
- 여러 후보가 다르거나 일부가 손상된 경우, 미지원 형식, 후보 접근 실패, 복사/검증/이동 실패는 `RecoveryRequired`로 원본을 보존한다. `Assets/Scripts/Input/GameSessionStartView.cs`는 일반 접근 오류와 다르게 복구 실패, `Saves` 폴더와 파일 이름 형식을 안내한다. 로그에 경로와 실패 사유가 남는다.
- 단일 손상 파일과 식별 가능한 이전 스키마는 원래 위치에 보존하고 손상/비호환과 복구 실패를 함께 안내한다. 관측한 식별값과 새로 읽은 값이 일치하고 사용자가 확인한 경우에만 새 저장을 게시한다. 정상 복구도 불러오기나 저장 성공으로 간주하지 않는다. 불러오지 않은 세션에는 덮어쓰기 동의를 요구한다. 기존 교체 재시도의 오류 코드, 최대 두 번과 10/20ms 대기, 원본 및 임시 파일 재검사는 유지했다.
- `Assets/Editor/Tests/GameSessionStartViewTests.cs`는 실제 격리 폴더에서 후보 개수/손상/잠금, 복사 중 공간 부족 예외, 잘못된 복사본, 후보 교체, 이동 실패와 본 경로 선점, 게시 직후 변경, 정리 실패, 버튼에 쓰이는 안내 문자열과 동의를 검사한다. 기존 `ReplacementRetriesOnlyWithBothVerifiedFiles("lockedOriginal")`은 잠긴 임시 원본을 일반 접근 오류로 고정했다. 이제 최초 실패는 복구 오류이고 잠금 해제 뒤 원래 세 바이트는 단일 손상 후보이므로 `Corrupt`와 `IsPreviousFile`, 저장 시 `ConfirmOverwrite`와 식별값 일치를 검사한다. 본 파일 부재와 원본 바이트 보존 검사도 유지했다.

### 유체 역할 변경 정책

- 스키마 15가 도입된 `86e1a3b6`부터 `8df579a3`까지 61개 커밋과 작업본을 대조했다. `Assets/Resources/Config/BuildingDefinitions.json`과 `BuildingFluidConfigLoader.cs`는 각각 Git blob 하나였고, `BuildingConfigLoader`의 역할 해석 입력, `FluidBuildingRole` 열거형, `BuildingLifecycleUtility`의 설비 생성 조건과 역할 전달도 동일했다. `history.json`에 비교 범위와 지문을 기록했다. 같은 ID의 역할 변경이 없으므로 `GameSaveSlot.ContentVersion`은 `v2-dev-1`로 유지했다.
- `Assets/Editor/Tests/ContentSaveCompatibilityTests.cs`가 외부 팩 없이 초기화한 World에 게시된 `BuildingConfigElement`의 17개 ID와 `Fluid.Role`을 현재 콘텐츠 버전의 기준표와 비교한다. 기존 ID 삭제, 역할 추가/제거/교체에는 콘텐츠 버전 상향과 기준표 갱신을 요구한다. 새 ID는 기준표 추가만 요구한다. 수치 변경은 비교하지 않는다. 역할과 기준표를 동시에 바꾸는 변경에서는 검수 시 이전 버전과의 차이도 확인해야 한다.
- `GameSessionStartViewTests`는 제품 Writer의 본문에서 콘텐츠 버전만 바꾸고 압축과 해시를 다시 구성했다. 읽기와 새 게임 저장, 확인 저장이 모두 `Incompatible`이며 원본 바이트가 유지됐다. 타이틀과 저장 결과 문자열은 손상이 아닌 버전 문제로 구별했다. 해당 파일이 단일 슬롯에 있는 동안 새 게임 진행을 그 슬롯에 저장할 수 없다.
- `Docs/Systems/SaveLoad.md`에 복구 및 호환 정책을 반영했다. 건물별 변환을 추가하지 않았으며 `GameFluidSave.Restore`의 설비 수 검사와 외부 팩의 버전/해시 비교는 그대로다.

### 중간 실행과 실패 원문

`GameSessionStartViewTests`는 `R1.json` 30/30, `R2.json` 33/33, 복사본 게시로 전환한 `R3.json` 36/36이었다. 최초 검수에서 후보 이동 직전 변경과 이동 후 되돌리기 실패가 겹치면 다음 조회에서 다른 원본을 지울 수 있다는 지적이 나왔다. 원본 대신 별도 검증한 복사본을 이동하는 방식으로 변경한 뒤 재검수했다.

`ContentSaveCompatibilityTests`의 중간 두 실행은 `BakedV2WorldTestUtility.WaitForPrefabs`의 기존 45초 한도를 넘었다. 이 한도와 테스트 단언은 그대로 유지했다. 아래 스택은 공통 부분이다. 각 실행의 전체 스택은 해당 JSON에 있다.

```text
at PlanetMiner.Tests.BakedV2WorldTestUtility+<WaitForPrefabs>d__1.MoveNext () [0x000cc] in Assets/Editor/Tests/TestSupport/BakedV2WorldTestUtility.cs:51
at UnityEngine.TestTools.TestEnumerator+<Execute>d__8.MoveNext () [0x0004e] in Library/PackageCache/com.unity.test-framework@ee3fe9477490/UnityEngine.TestRunner/NUnitExtensions/Attributes/TestEnumerator.cs:52
```

`R2-Content-status.json` 23건 중 통과 20 / 실패 3

```text
ContentSaveCompatibilityTests.BakedWorld_SlotRestoresAndUnknownItemLeavesOriginalIntact
  The V2 prefab database was not ready.
  Expected: less than 46.441456903911558d
  But was:  46.4416204039116d
ContentSaveCompatibilityTests.CancelledStationPreparation_FinishedMembersDoNotCountAsStored
  The V2 prefab database was not ready.
  Expected: less than 91.605700903911554d
  But was:  91.605976803911574d
ContentSaveCompatibilityTests.CompletionWithUnownedFluid_IsRejectedBeforeFirstRecipeCommand
  The V2 prefab database was not ready.
  Expected: less than 137.17587730391159d
  But was:  137.17683260391158d
```

`R4-Content.json` 24건 중 통과 23 / 실패 1

```text
ContentSaveCompatibilityTests.BakedWorld_SlotRestoresAndUnknownItemLeavesOriginalIntact
  The V2 prefab database was not ready.
  Expected: less than 47.651880803968311d
  But was:  47.652844603968333d
```

Editor 시작 직후 CLI는 `EDITOR_NOT_READY`를 반환했다. 준비가 끝난 뒤 같은 프로젝트에서 다시 실행했다. R2 실패 때 `test status --result-only`의 오류 응답은 `R2-Content.json`에 보존했고, 일반 JSON 조회로 위 결과를 회수했다.

```text
"<저장소 루트>"을(를) 연 Unity Editor가 스크립트를 컴파일하거나 다시 로드하는 중입니다. 완료된 후 명령을 다시 실행하세요.
Failed to execute command 'test': Command execution failed: Unknown error
```

R2 시간 초과 후 다음 스크립트 리로드 시 `Logs/Editor.log`의 누수 진단에 `BakedV2WorldTestUtility.CreateWorld`와 실패한 호환성 테스트의 스택이 있었다. 실행 중 발견한 별도 문제로 기록한다. 원인과 Player에서의 재현 여부는 확인하지 않았다.

```text
Leak Detected : Persistent allocates 19239 individual allocations.
Leak Detected : TransformAccessArray allocates 3 individual allocations.
```

전용 Editor는 미저장 항목 없이 정상 종료됐다(`closed.json`). 종료 로그에도 `ContentSaveCompatibilityTests.CheckSlot`의 World 생성 스택이 포함된 누수 진단과 JobTempAlloc 경고가 있었다. 발췌는 `leak-excerpts.txt`에 남겼다. 실패한 실행과 재실행이 같은 프로세스를 사용했으므로 어느 실행에서 할당이 남았는지는 분리하지 못했다.

```text
Leak Detected : Persistent allocates 6437 individual allocations.
Leak Detected : TransformAccessArray allocates 1 individual allocations.
Internal: There are remaining Allocations on the JobTempAlloc. This is a leak, and will impact performance
```

### 최종 검증과 범위

전용 Windows Editor 6000.6.8f1에서 Unity CLI 1.1.0으로 프로젝트 경로를 지정했다. PowerShell 7을 사용할 수 없어 기존 검증 래퍼와 같은 CLI 명령을 순서대로 실행했다. `compile.json`에서 completed, failed=false, compilationFailed=false, 오류 0건을 확인했다. 런타임과 Editor 어셈블리의 수정 시각은 각 소스보다 늦었다. `inventory.json`의 탐색 이름과 결과의 전체 테스트 이름/건수, 각 필터의 `-receipt.json`과 `-job.json`의 작업 ID 및 완료 상태를 대조했다. 아래 파일은 모두 로컬 `TestResults/SlotRecovery/` 기준이다. 중간 실행은 최종 집계에서 제외했다.

| EditMode 필터 | 통과 | 실패 | 결과 파일 |
| --- | ---: | ---: | --- |
| `GameSessionStartViewTests` | 37 | 0 | `GameSessionStartViewTests.json` |
| `ContentSaveCompatibilityTests` | 24 | 0 | `ContentSaveCompatibilityTests.json` |
| `DroneStationWorldTests.SeparatedRanges_` | 7 | 0 | `DroneStationWorldTests.SeparatedRanges_.json` |
| `LocalContentTests.ExampleUnlocksProducesAndRestoresWithoutReplacingIncompatibleWorldOrSlot` | 1 | 0 | `LocalContentTests.ExampleUnlocksProducesAndRestoresWithoutReplacingIncompatibleWorldOrSlot.json` |
| `ModSelectionTests.TitleRepairRejectsInvalidCandidateAndCommitsOnlyValidatedSelection` | 1 | 0 | `ModSelectionTests.TitleRepairRejectsInvalidCandidateAndCommitsOnlyValidatedSelection.json` |
| `ModSelectionTests.ChangedSlotRejectsOldMatchAndAllowsMatchingAgain` | 1 | 0 | `ModSelectionTests.ChangedSlotRejectsOldMatchAndAllowsMatchingAgain.json` |
| `ModSelectionTests.MissingSlotWhileMatchingKeepsTitleAndDoesNotPublishPreferences` | 1 | 0 | `ModSelectionTests.MissingSlotWhileMatchingKeepsTitleAndDoesNotPublishPreferences.json` |
| `ModSelectionTests.TimedOutMatchRechecksTheSlotBeforeContinueCanBeEnabled` | 1 | 0 | `ModSelectionTests.TimedOutMatchRechecksTheSlotBeforeContinueCanBeEnabled.json` |
| `ModSelectionTests.InvalidWorldData_BlocksOnlyTheRejectedFileAndNeverTrustsItForOverwrite` | 1 | 0 | `ModSelectionTests.InvalidWorldData_BlocksOnlyTheRejectedFileAndNeverTrustsItForOverwrite.json` |
| `ModSelectionTests.OverwritePrompt_ReportsRestoreFailureOnlyForTheExactRejectedFile` | 1 | 0 | `ModSelectionTests.OverwritePrompt_ReportsRestoreFailureOnlyForTheExactRejectedFile.json` |
| `ModSelectionTests.MissingOrChangedPackBlocksRefreshAndFailedContinueUntilRestored` | 1 | 0 | `ModSelectionTests.MissingOrChangedPackBlocksRefreshAndFailedContinueUntilRestored.json` |
| `ModSelectionTests.BrokenPackDuringPlayCanBeDisabledAfterFailedReturnOrCancelled` | 1 | 0 | `ModSelectionTests.BrokenPackDuringPlayCanBeDisabledAfterFailedReturnOrCancelled.json` |
| `PackBehaviorTests.DemolishingOnlyRelayBeforeLaunch_RestoresUnlaunchedStockAndDockAfterCancellation` | 1 | 0 | `PackBehaviorTests.DemolishingOnlyRelayBeforeLaunch_RestoresUnlaunchedStockAndDockAfterCancellation.json` |
| `PackBehaviorTests.NoPowerOrStockThresholdPreventsCollectionAndSaveRecreatesTheRule` | 1 | 0 | `PackBehaviorTests.NoPowerOrStockThresholdPreventsCollectionAndSaveRecreatesTheRule.json` |
| `PackBehaviorTests.CompletionRecipe_UsesPermanentPackKeyAndResumesAfterRestore` | 1 | 0 | `PackBehaviorTests.CompletionRecipe_UsesPermanentPackKeyAndResumesAfterRestore.json` |
| `PackBiomeTests.AppendsWeightedTerrainBeforeCornersAndRestoresTheSameSeed` | 1 | 0 | `PackBiomeTests.AppendsWeightedTerrainBeforeCornersAndRestoresTheSameSeed.json` |
| `PackBuildingTests.ResearchBuildProduceAndRestoreCustomRenderer` | 1 | 0 | `PackBuildingTests.ResearchBuildProduceAndRestoreCustomRenderer.json` |
| `PackFluidTests.RegistersBothPhasesAndPreservesPipeIdentityThroughSlot` | 1 | 0 | `PackFluidTests.RegistersBothPhasesAndPreservesPipeIdentityThroughSlot.json` |
| `PackFluidTests.FluidChainPublishesOnlyAfterCraftingAndRestoresNetworks` | 1 | 0 | `PackFluidTests.FluidChainPublishesOnlyAfterCraftingAndRestoresNetworks.json` |
| `PackFluidTests.SingleCycleRoundingCannotHideExcessOrFillAFullTank` | 1 | 0 | `PackFluidTests.SingleCycleRoundingCannotHideExcessOrFillAFullTank.json` |
| `PackItemTests.DynamicItemSurvivesFilterWorldSwapAndFirstTick` | 1 | 0 | `PackItemTests.DynamicItemSurvivesFilterWorldSwapAndFirstTick.json` |
| `PackItemTests.InFlightReservationAndUndergroundCargoKeepDistinctItemKeys` | 1 | 0 | `PackItemTests.InFlightReservationAndUndergroundCargoKeepDistinctItemKeys.json` |

22개 필터의 최종 실행은 87건 통과, 실패/생략/미확정 0건이다. 호환성 필터는 코드 변경 없이 같은 Editor에서 다시 실행해 24건 전부 통과했다. `editor.json`은 ready, 컴파일/리로드 중 아님, Play 중지 상태다. `console.json`의 consoleErrors는 5였다. `console-errors.json`의 누적 오류 11건은 UI 참조 누락 8건과 잘못된 팩 manifest 3건으로, 각각 `GameSessionStartViewTests`와 `ModSelectionTests`의 예상 오류 로그와 일치했다. 콘솔을 지우지 않았다.

독립 검수는 저장/실패 처리, 메뉴 표시와 입력, 가독성/주석, 문서 계약을 대상으로 했다. 저장과 문서는 GPT-6.2 Sol / high, UI는 GPT-6 Luna / high, 가독성은 GPT-6.1 Terra / high로 검수했다. 저장소에 역할별 TOML과 Claude 정의가 없어 프로필 원문 일치 및 지정 Claude 실행은 확인하지 못했다. 반복 검증 절차를 기존 도구와 대조했고 공용 도구를 추가하지 않았다. Markdown 문서 20개의 링크 998개와 앵커 470개에서 누락은 없었다. 로컬 증거 링크 253개를 포함하며 줄 번호는 범위만 검사했다.

실제 사용자 저장 폴더, 전체 EditMode, Play Mode, 배포 Player와 다른 운영체제는 실행하지 않았다. 메뉴는 상태 및 문자열을 검사했고 실제 버튼 클릭과 화면 표시는 검증하지 않았다. 공간 부족은 예외를 주입했다. 디스크를 직접 채우거나 전원을 차단하지 않았다. 외부 프로그램이 `.lock`과 읽기 핸들을 무시하고 최종 검증과 이동 사이 또는 후보 대조와 삭제 사이에 파일을 바꾸는 경우의 안전성은 보장하지 않는다.

## 전체 EditMode 재검증 / 2026-12-29 KST

**1,742건 전부 통과했다.** 실패, 생략, 미확정은 각각 0건이다. XML 기준 231.086초, 새 프로세스 시작과 종료를 포함한 CLI 실행은 266.252초였다. 필터 없이 한 번만 실행했다. 실패 원문이나 재실행 대상은 없다. 아래 경로는 저장소 루트의 로컬 전용 `TestResults/Post15Full/` 기준이다.

### 실행 범위와 원본 확인

- `before.json`에 HEAD `8df579a3b4300d3c464fb17eb9d41cac4adb6f87`, 변경한 추적 파일 63개와 미추적 파일 75개의 목록, Git 추적 파일과 무시되지 않은 미추적 파일 총 1,856개의 SHA-256을 기록했다. 실행 후 이 절을 쓰기 전 `after.json`과 비교해 HEAD, 변경 목록과 파일 지문이 모두 일치했다.
- 이 경로의 Editor와 잠금이 없는 상태에서 Unity CLI 1.1.0으로 새 Unity 6000.6.8f1 Editor(PID 44116)를 열었다. `compile/compile.json`은 up_to_date, failed=false, compilationFailed=false, 오류 0건이었다. `compile/editor.json`, `compile/assemblies.json`에서 준비 상태, 컴파일/리로드 종료, 런타임과 Editor 어셈블리 수정 시각을 확인했다. 테스트 목록을 수집하고 이 Editor를 정상 종료했다.
- 별도 새 프로세스(PID 25612)에서 이전 `TestResults/SessionAResolution/full08` 및 `full09`와 같은 EditMode 옵션으로 실행했다. `full/options.txt`와 `full/editor.log`에서 테스트 이름, 그룹, 카테고리, 어셈블리 필터가 없음을 확인했다. `full/results.xml`이 전체 결과이고 `full/cli.json`과 `full/exit.json`에서 성공과 종료 코드 0을 확인했다.

### 테스트 목록 대조

- `compile/inventory.json`의 탐색 수와 XML 케이스 수는 모두 1,742건이다. `DroneDemolitionTests.ProtectedOrDeferredBuildingTypes_AreRejectedWithoutStopping(0)`와 `GameBootstrapTests.RejectedPendingSpawn_DoesNotBecomeBootstrapOccupancy(0,False)`에는 각각 같은 인수를 지정한 TestCase가 두 개씩 있다. 탐색 API는 각 두 번째 이름에 `GeneratedTestCase2`를 붙인다. XML은 같은 이름을 두 번 기록한다. 두 이름만 대응시켜 중복 횟수까지 비교했고 누락이나 초과는 없었다.
- `full08/results.xml`과 `full09/results.xml`은 각각 1,711건 전부 통과했다. 이전 XML과 이번 XML의 전체 이름을 중복 횟수까지 그대로 비교하면 빠진 항목은 0건, 추가는 31건이다. `GameSessionStartViewTests`의 교체 재시도 11건, 원본 복구/정리 17건과 콘텐츠 버전 차단 1건, `ContentSaveCompatibilityTests`의 기본 유체 역할 1건, `WorldInputPipelineTests`의 입력 전이 1건과 일치한다. `comparison.json`에 원래 이름, 대응 관계와 추가 목록을 남겼다.

### 프리팹 대기와 종료 진단

- `BakedV2WorldTestUtility.WaitForPrefabs`의 기존 45초 한도에서 시간 초과는 없었다. 앞서 실패했던 `ContentSaveCompatibilityTests` 세 건은 이번 XML의 100~102번째 케이스였다. `BakedWorld_SlotRestoresAndUnknownItemLeavesOriginalIntact` 6.127초, `CancelledStationPreparation_FinishedMembersDoNotCountAsStored` 0.397초, `CompletionWithUnownedFluid_IsRejectedBeforeFirstRecipeCommand` 0.330초로 모두 통과했다. 각 시간은 테스트 전체 소요 시간이다.
- 이번 `full/editor.log`와 이전 두 `editor.log` 어디에도 `Persistent allocates`, `TransformAccessArray allocates`, `JobTempAlloc` 경고는 없었다. 실패가 없었던 이번 새 프로세스에서 앞선 경고가 재현되지 않았으므로 이번 변경 때문에 새로 생겼다고 판단할 근거는 부족하다. 앞선 실패나 Editor 재사용이 원인이었는지도 미확인이다.
- 세 종료 로그 모두 `Leak detected: 2 preview scene(s) were not closed prior to shutdown.` 경고와 할당 스택 10묶음(보고 합계 24건)이 있었다. 메모리 주소와 네이티브 래퍼 주소를 제외하고 할당 건수와 169개 프레임을 묶음 단위로 대조한 결과가 모두 같았다(`stack-comparison.json`). 이 종료 진단은 이전에도 있었다. 근본 원인이나 게임 실행 중 누수 여부는 확인하지 못했다. 추가 조사 시 프리팹 대기 실패가 있는 실행과 없는 실행을 별도 프로세스로 나누고 World 및 preview scene 해제 시점을 비교할 수 있다.

소스/테스트/에셋과 정본 문서는 수정하지 않았다. 기존 프로젝트의 Library를 사용했다. 단일 전체 실행으로 간헐적 실패를 배제할 수 없다. Play Mode와 Player는 실행하지 않았다.

## 드론 자동 운송 부하 재측정 / 2026-12-30 KST

**단독 자동 운송 부하에서는 두 Decision 변경으로 인한 성능 회귀가 관찰되지 않았다.** 이전 전체 실행에서 본 두 배 이상의 틱 지연은 재현되지 않았다. 10/50/100기 순으로 수정 후와 수정 전의 틱 중앙값 차이는 +0.32% / -2.01% / +1.87%였다. 절대 차이는 0.007 / 0.058 / 0.064ms이고, 각 버전 안의 최소~최대 폭은 모두 0.16ms 이상이다. P95, 최대, 테스트 전체 시간도 각 드론 수에서 두 버전의 범위가 겹쳤고 버전 간 중앙값 차이가 양쪽의 회차 간 폭보다 작았다. 수정 후만 일관되게 느린 패턴이 없어 두 변경을 하나씩 분리하는 추가 실행은 하지 않았다.

결과는 저장소 기준 로컬 전용 `TestResults/DroneLoadAB/`에 있다. 회차별 폴더의 `results.xml`, `Task920/load-*.json`, `editor.log`, `cpu.jsonl`이 원자료다. `runs.csv`, `summary.json`, `cpu-summary.json`, `validation.json`에 회차, 집계, 부하 표본, Editor PID와 결과 지문을 기록했다.

### 비교 조건

- 저장소 밖 전용 사본 하나에 `Assets`, `Packages`, `ProjectSettings`를 복사하고 새 `Library`를 만든 뒤 같은 경로와 캐시를 두 버전에서 사용했다. 복사 전 입력은 약 41MB, 기존 Library는 5.05GB, 남은 공간은 약 351GB였다. 기존 Library는 복사하지 않았다.
- A는 현재 소스에서 `DroneTaskDecisionSystem.cs`를 rev15의 `977381e6349dfd180f21f2c551e4b759dc234237`로, `DroneStationRelocationDecisionSystem.cs`를 `b40c6d2f91b653f6f9dd5272cae5955006b05184`로 바꾼 사본이다. B는 현재 작업본 그대로다. `delta.json`의 나머지 차이는 다른 테스트 4개, 메뉴/입력 2개, 저장 2개다. `DroneFullPipelineTests`와 전용 Rig 및 등록 경로를 대조했다. 이 부하는 GameSimulation의 시스템을 실행하며 다른 테스트나 메뉴, 저장 검사, 월드 입력 전이를 실행하지 않는다. 비교에 추가할 파일이나 컴파일 보정은 없었다.
- 최초 import가 사본의 URP 전역 설정을 다시 직렬화했다. 첫 측정 전에 이 사본의 파일만 원본 바이트로 맞췄다. 이후 각 실행의 `input.json`은 1,697개 입력에서 A의 두 파일 외에 차이가 없음을 기록한다. 첫 준비 실행의 프로세스 조회가 느려 이후 회차는 Windows 성능 카운터로 수집했다. 전환 과정에서 미리 만든 출력 폴더와 URP 입력 지문 검사로 실행기가 두 번 중단됐지만 두 경우 모두 첫 측정용 Editor를 시작하기 전이었다.
- Unity 6000.6.8f1 / EditMode / `-job-worker-count 6` / 제한 5,400초다. 전체 실행과 같은 CLI 옵션에서 `DroneFullPipelineTests.Load_RepeatedAutomaticTransport_SettlesWithoutLosingItemsOrClaims`만 선택했다. 각 회차는 새 Editor다. 최초와 버전이 바뀔 때마다 세 건을 한 번씩 먼저 실행해 import/컴파일과 Burst 캐시를 준비했다. 프로세스마다 발생하는 초기화까지 제거되었다고 가정하지 않았다.
- 유효 순서는 `ABBAABBAAB`다. A 5회와 B 5회 총 30건 통과, 준비 6회 총 18건 통과다. 실패/생략/미확정은 모두 0건이었다. 집계에서 제외한 회차는 `w01A`, `w02B`, `w03A`, `w04B`, `w05A`, `w06B`뿐이며 느린 회차도 보존했다.
- `FullGameSimulationTestRig.Tick`에서 시뮬레이션 업데이트와 추적 Job 완료까지 측정한다. 뒤따르는 단언과 Editor 프레임 대기는 제외한다. 각 사례는 113개 시스템과 2,000틱을 사용했다. 10/50/100기 순서로 `CompletedWaves`는 4/4/4, `CoalConsumed`는 1/15/30, `PeakActiveDrones`는 10/50/100이었다. 두 버전과 이전 전체 실행의 집계값이 같았다. 개별 틱의 전체 상태를 추적한 결과는 아니다.

### 회차별 측정값

각 칸은 틱 중앙값 / P95 / 최대(ms) / 테스트 전체 시간(초) 순서다. CPU는 시스템 전체의 실행 전 / 운송 중 표본 중앙값 / 실행 후(%)다.

| 회차 | 10기 | 50기 | 100기 | CPU (%) |
|---|---|---|---|---|
| m01A | 2.361 / 3.703 / 53.371 / 21.538 | 3.095 / 7.016 / 17.741 / 10.485 | 3.693 / 11.409 / 35.125 / 14.366 | 12.1 / 29.8 / 19.7 |
| m02B | 2.336 / 3.838 / 42.224 / 18.988 | 2.900 / 6.921 / 14.321 / 9.962 | 3.664 / 11.077 / 26.923 / 13.498 | 10.0 / 23.9 / 20.4 |
| m03B | 2.381 / 3.875 / 44.653 / 8.319 | 2.915 / 6.808 / 16.978 / 9.943 | 3.662 / 11.208 / 31.067 / 13.362 | 13.7 / 25.2 / 11.5 |
| m04A | 2.161 / 3.701 / 39.871 / 18.591 | 2.896 / 6.654 / 18.384 / 10.246 | 3.433 / 10.938 / 26.426 / 13.338 | 15.0 / 19.5 / 11.7 |
| m05A | 2.326 / 4.247 / 40.613 / 8.438 | 2.866 / 6.838 / 22.066 / 10.132 | 3.441 / 10.840 / 34.117 / 13.170 | 7.4 / 25.4 / 14.0 |
| m06B | 2.179 / 3.845 / 40.670 / 18.842 | 2.809 / 6.593 / 37.830 / 10.144 | 3.497 / 10.977 / 29.033 / 13.553 | 12.1 / 24.2 / 12.9 |
| m07B | 2.199 / 3.986 / 40.312 / 8.083 | 2.729 / 6.848 / 21.670 / 9.818 | 3.509 / 10.950 / 37.500 / 13.442 | 10.0 / 23.9 / 14.7 |
| m08A | 2.192 / 3.707 / 39.287 / 18.003 | 2.806 / 7.427 / 30.279 / 10.404 | 3.444 / 11.094 / 25.945 / 13.310 | 10.7 / 19.8 / 14.6 |
| m09A | 2.183 / 3.641 / 43.706 / 7.851 | 2.761 / 6.689 / 24.769 / 10.150 | 3.463 / 10.835 / 32.658 / 13.468 | 14.4 / 21.0 / 11.6 |
| m10B | 2.186 / 3.496 / 39.914 / 18.090 | 2.687 / 6.496 / 18.255 / 9.356 | 3.448 / 10.558 / 27.752 / 12.980 | 7.0 / 20.5 / 9.4 |

### 버전별 회차 중앙값과 범위

대괄호는 다섯 회차의 최솟값~최댓값이다. 각 회차의 2,000틱을 합친 분포는 아니다.

| 기체 | 버전 | 틱 중앙값(ms) | 틱 P95(ms) | 틱 최대(ms) | 테스트 시간(초) |
|---:|---|---|---|---|---|
| 10 | A | 2.192 [2.161~2.361] | 3.703 [3.641~4.247] | 40.613 [39.287~53.371] | 18.003 [7.851~21.538] |
| 10 | B | 2.199 [2.179~2.381] | 3.845 [3.496~3.986] | 40.670 [39.914~44.653] | 18.090 [8.083~18.988] |
| 50 | A | 2.866 [2.761~3.095] | 6.838 [6.654~7.427] | 22.066 [17.741~30.279] | 10.246 [10.132~10.485] |
| 50 | B | 2.809 [2.687~2.915] | 6.808 [6.496~6.921] | 18.255 [14.321~37.830] | 9.943 [9.356~10.144] |
| 100 | A | 3.444 [3.433~3.693] | 10.938 [10.835~11.409] | 32.658 [25.945~35.125] | 13.338 [13.170~14.366] |
| 100 | B | 3.509 [3.448~3.664] | 10.977 [10.558~11.208] | 29.033 [26.923~37.500] | 13.442 [12.980~13.553] |

### 실행 환경과 해석

- 이전 전체 실행 `full09`의 틱 중앙값은 2.377 / 3.135 / 4.013ms, `Post15Full`은 4.613 / 7.732 / 7.541ms였다. 이번 두 버전의 중앙값과 P95는 대체로 `full09` 수준이거나 더 낮다. 개별 최대값이 항상 더 낮았던 것은 아니다. 예를 들어 B의 50기 최대값은 m06B에서 37.830ms였고 `full09`는 16.930ms였다.
- 매번 먼저 실행되는 10기의 테스트 시간은 첫 준비 또는 버전 변경 준비 직후 18.00~21.54초였고, 같은 버전을 연속 측정한 두 번째 회차에서는 7.85~8.44초였다. 두 버전 모두 같은 양상이었다. XML 시작 시각부터 10기 진행 파일이 처음 표본에 잡힐 때까지의 시간도 각각 약 11~17초와 2~4초로 달랐다. 진행 파일은 200틱 간격, CPU 표본은 약 3초 간격이고 XML 시작 시각은 초 단위이므로 정확한 첫 틱 시작 시각은 아니다. 초기화/컴파일/스케줄링 중 어느 요인이 얼마를 차지했는지는 확인하지 못했다.
- 유효 회차마다 실행 직전/직후와 실행 중 CPU 및 상위 프로세스를 수집했다. 운송 중 수치는 XML 테스트 구간 안에 있고 진행 파일이 관찰된 표본 98개(회차당 9~10개)로 계산했다. 회차별 시스템 CPU 중앙값은 19.5~29.8%였다. 다른 Unity 프로세스도 열려 있었고 종료하지 않았다. 사본 경로로 식별되지 않은 Unity 프로세스들의 운송 중 합산 최대 표본은 7.47%였다. `WmiPrvSE.exe`는 운송 중 최대 10.88%, `dotnet.exe`는 시작 구간을 포함해 최대 82.85%였다. 다른 프로세스에는 이번 Editor가 띄운 도구가 포함될 수 있다. 프로세스별 비율은 논리 CPU 16개 전체를 기준으로 계산했다.
- `Post15Full/full/process.jsonl`의 CPU 필드는 해당 Editor의 누적 CPU 시간이다. 기존 50기 테스트 내부 표본에서 30.41초 동안 19.53 CPU초가 늘었다(`baseline/Post15Full/editorCPU.json`). 당시 시스템 전체 부하나 경쟁 프로세스 기록은 없다. 그때 다른 프로그램이 원인이었다고 확정할 수 없고, 전체 테스트 순서나 누적된 Editor 상태에서만 발생하는 지연도 배제할 수 없다. 추가 진단이 필요하면 다음 전체 실행에서 시스템 CPU와 프로세스별 부하, 테스트 시작부터 첫 틱까지의 시간을 함께 기록하는 편이 좋다.
- 이 테스트는 보관소 간 반복 운송을 측정한다. 철거 이관 대기, 경로 재탐색 분기별 비용, 개별 프레임/P99, Player 성능은 확인하지 않았다. 전체 EditMode, Play Mode, Player는 다시 실행하지 않았다.
- 실행 전후 `before.json`과 `after.json`의 HEAD, 변경 목록과 1,856개 파일 지문이 일치했다. 16개 회차의 증거와 사본 경로를 확인했다. 영구 삭제 명령은 실행 정책에 막혀 사본을 휴지통으로 보냈고 원래 사본 경로가 사라진 것을 확인했다. 휴지통을 비우지 않았다.

## 다른 게임 버전의 저장을 확인 후 교체 / 2026-12-31 KST

앞선 유체 역할 정책 중 다른 콘텐츠 버전의 저장이 새 게임 저장도 막던 부분을 변경했다. 이어하기는 계속 막는다. 저장 형식과 콘텐츠 버전 `v2-dev-1`, 월드 생성 버전 1은 유지했다.

- `Assets/Scripts/Saving/GameWorldBinarySnapshot.cs` 182/370행에서 콘텐츠 또는 월드 생성 버전 불일치만 전용 예외로 구분한다. `Assets/Scripts/Saving/GameSaveSlot.cs` 33/454행에서 컨테이너 해시, PMSV, 스키마 15~18과 저장 시각 검증을 통과한 해당 파일에 한해 `Incompatible` 상태와 식별값/시각/스키마를 반환한다. 스냅샷은 반환하지 않는다.
- 팩 해석 전에 거절된 이 파일은 팩을 비교하지 않는다. 새 게임 저장은 기존 `ConfirmOverwrite`와 `WriteConfirmedAsync`를 거치며 관측한 식별값이 바뀌면 다시 묻는다. 단일 버전 불일치 `.previous`는 자동 복구하지 않고 동의 후 게시한다. 여러 후보 중 버전 불일치가 있으면 `RecoveryRequired`로 보존한다.
- 현재 버전에서 읽히는 정상 저장은 팩 구성이 다르면 동의해도 교체하지 않는다. 미지원 컨테이너, 이후 스키마, 저장 형식과 팩 종류 불일치 등 다른 미지원 사유, 접근 오류와 복구 필요 상태도 덮어쓸 수 없다. 손상 파일과 이전 스키마의 기존 동의 규칙, 잠금/임시 파일 검증/교체 재시도/복구는 유지했다.
- `Assets/Scripts/Input/GameSessionStartView.cs` 1311/1332행에서 타이틀과 확인창에 다른 게임 버전임을 표시한다. 첫 저장 때의 확인 안내, 복구 불가 경고와 기본 선택/포커스인 취소는 유지했다. `Docs/Systems/SaveLoad.md` 8~14행을 갱신했다. 문서 검수에서 `Docs/LocalMods.md` 117행이 지원 형식을 15~17로만 안내한 점을 확인했다. 조건부 18을 포함하도록 바로잡고 게임 버전과 팩 구성의 차이를 명시했다. `Docs/Systems/Production.md`에는 충돌하는 규칙이 없었다.
- `Assets/Editor/Tests/GameSessionStartViewTests.cs` 338~503행에서 새 게임의 저장까지 막던 `DifferentContentVersionBlocksContinueAndNewGameSaveWithoutReplacingTheSlot`을 새 정책에 맞게 교체했다. 두 버전 값 각각에 대해 확인 전 보존, 변경된 파일 재확인, 동의 후 재조회, 교체 오류 `0x80070497` 3회 후 보존, 해시 손상 분류를 검증했다. 단일/복수 후보, 스키마 19, 컨테이너 2, 팩 종류 오류도 검사했다. 789행 부근에서 이어하기 비활성, 안내와 경고, 취소 순서, 취소 동작 후 원본 보존을 확인했다.

### 선택한 EditMode 시험과 검수

Unity 6000.6.8f1 전용 Editor에서 CLI 컴파일을 확인했다. 로컬 증거는 `TestResults/VersionConsent/`의 `compile.json`, `inventory.json`, 아래 필터 이름에 `.json`을 붙인 결과 파일과 각 `-receipt.json`, `-job.json`에 있다. 등록된 이름과 실행 결과를 대조했고 7개 작업에서 서로 다른 74건이 모두 통과했다. 중간 시험 실패와 생략/미확정은 없었다.

| 필터 | 통과 | 실패 |
| --- | ---: | ---: |
| `GameSessionStartViewTests` | 45 | 0 |
| `ContentSaveCompatibilityTests` | 24 | 0 |
| `ModSelectionTests.InvalidWorldData_BlocksOnlyTheRejectedFileAndNeverTrustsItForOverwrite` | 1 | 0 |
| `ModSelectionTests.OverwritePrompt_ReportsRestoreFailureOnlyForTheExactRejectedFile` | 1 | 0 |
| `LocalContentTests.ExampleUnlocksProducesAndRestoresWithoutReplacingIncompatibleWorldOrSlot` | 1 | 0 |
| `PackFluidTests.RegistersBothPhasesAndPreservesPipeIdentityThroughSlot` | 1 | 0 |
| `ContentCompatibilityTests.Schema15_RestoresInventoryAndDroneItems` | 1 | 0 |

`errors.json`의 오류 2건은 HUD 패널과 프리팹 SubScene 참조 누락 시험의 `LogAssert.Expect`와 일치했다. 전용 Editor는 정상 종료했다. 종료 로그에는 이전 실행에도 나온 `Leak detected: 2 preview scene(s) were not closed prior to shutdown.` 경고가 있었다. 원인은 확인하지 않았다.

저장/복구, 화면 입력, 가독성/주석 독립 검수에서 필수 수정 지적은 없었다. 문서 계약 검수에서는 위 모드 안내의 누락을 반영했다. PowerShell 7이 없어 Unity CLI를 직접 호출했고 반복 절차 검토에서 기존 도구와 중복되는 공용 도구를 추가하지 않았다. 역할별 TOML과 Claude 정의가 없어 지정 프로필 원문 일치와 Claude 검수는 확인하지 못했다. 저장 검수에서 지적한 직접 시험 공백은 다음과 같다. 잘못된 PMSV/시각과 버전 불일치가 겹친 파일, 월드 생성 버전이 다른 단일 후보는 공통 분기를 정적으로 확인했다. 단일 후보 실행 시험에는 콘텐츠 버전 불일치를 사용했다. 실제 키보드 포커스와 확인 버튼부터 완료 틱 캡처/게시까지의 연속 조작은 실행하지 않았다. 임시 폴더만 사용했고 실제 사용자 저장, 전체 EditMode, Play Mode, Player와 다른 운영체제는 검증하지 않았다.
