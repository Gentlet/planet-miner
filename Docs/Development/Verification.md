# Unity 검증과 증거 범위

## 무엇을 실행할지

| 변경 | 확인 |
| --- | --- |
| 문서만 | 경로/앵커, 문서와 소스 근거, 해당 검수 |
| C# / 에셋 | 프로젝트 경로를 지정한 Unity CLI 컴파일 확인 |
| 실행 계약 또는 구체적 회귀 위험 | 실제 호출 관계에 맞는 가장 작은 기존 EditMode 필터 |
| 전체 EditMode / Play Mode | 사용자가 요청했을 때 실행 |

기존 통합 테스트에 필요한 assertion을 보완한다. 실제 버그나 미검증 핵심 흐름에 한해 테스트를 추가하고 근거를 밝힌다. 단순 조회/메서드 이동/존재 검사는 새 테스트를 만들 이유가 되지 않는다.

## 연결된 Editor에서 실행

PowerShell 7, 저장소 루트에서 [Verify-Unity.ps1](../../Tools/Codex/Verify-Unity.ps1)을 사용한다. Unity 버전은 `ProjectSettings/ProjectVersion.txt`, 패키지는 `Packages/manifest.json`을 확인한다.

```powershell
pwsh -File ./Tools/Codex/Verify-Unity.ps1 -CheckOnly
pwsh -File ./Tools/Codex/Verify-Unity.ps1 -CompileOnly
pwsh -File ./Tools/Codex/Verify-Unity.ps1 -TestFilter '<관련 테스트>'
```

- 위는 선택할 명령들이다. `-CheckOnly`는 연결/진행 상태 확인이다. 필터 명령은 컴파일까지 포함한다. 대상 경로가 자동 감지와 다르면 `-ProjectPath`로 절대 경로를 지정한다. CLI 기본 위치는 래퍼의 `UnityCliPath`, 결과는 `Logs/Codex/VerifyUnity/<runId>.json` 또는 `-ResultPath`다.
- 연결된 Editor는 CLI `command`를 사용한다. 없으면 설치된 CLI의 연결 절차를 먼저 확인한다. MCP는 보조 수단이며 같은 Pipeline을 쓰므로 독립 검증으로 중복 계산하지 않는다. CLI/MCP 상태에서 프로젝트 절대 경로가 일치하는지 확인한다.
- 같은 Editor를 바꾸는 명령은 한 번에 하나다. 완료/오류를 확인하고 다음을 제출한다. 타임아웃/연결 중단에는 기존 작업 ID/상태/로그부터 읽고 실행 중인 작업을 중복 제출하지 않는다. 래퍼 오류로 직접 진단할 때도 `script recompile_status`와 `test status`의 최종 결과를 읽는다.
- 컴파일 완료 또는 up_to_date, failed=false, 오류 없음, Editor ready/비컴파일/비리로드와 최신 runtime/Editor 어셈블리를 확인한다. 테스트는 탐색 대상 이름/횟수와 접수/완료 결과가 맞아야 한다. 0건, 누락, 생략/불확정, 귀속 불명은 통과로 처리하지 않는다.
- 테스트 접수는 CLI의 `jobId`로 확인한다. Pipeline 1.2에서 `job status` 응답의 `data.result.operation.id`는 실제 테스트 실행 ID다. 비동기 컴파일도 `operation`이 있으면 같은 방식으로 확인한다. 상태 명령과 조회 인자가 일치할 때만 `test status --id <실행 ID>` 또는 `script recompile_status --id <실행 ID>`로 조회한다. 응답 ID가 다르거나 없거나 `superseded`이면 `MismatchedReceipt`로 종료한다.
- 중단 시 결과 JSON의 `operation.jobId`(테스트 접수)와 `operation.operationId`(실행)를 구분한다. 완료된 필터별 ID는 `tests`에 남긴다. 이전 Pipeline의 실행 ID 없는 접수 형식에서는 공용 상태와 테스트 이름/횟수를 확인하므로 외부 CLI가 같은 필터를 실행하면 구별할 수 없다.
- `-CommandTimeoutSeconds`는 테스트 접수와 그 CLI 작업 완료까지, `-TimeoutSeconds`는 컴파일/준비, `-TestWaitSeconds`는 테스트 완료 대기다. NUnit/Pipeline 자체 실행 제한은 별도다. `NoTests`, `MismatchedReceipt`, `TestExecutionError`를 각각 0건, 접수/결과 불일치, 실행 준비 오류로 구분한다.
- 래퍼 자체의 변경은 `Tools/Codex/Tests/Verify-Unity.Tests.ps1` 모의 CLI로 우선 확인한다. 결과와 변경 버전이 일치하면 같은 검증을 불필요하게 반복하지 않는다.

## 테스트와 보고

`Assets/Editor/Tests`를 실제 시스템과 계약으로 좁힌다. `EcsWorldTestFixture`는 격리 World를 제공한다. 전 제품 그룹 순서가 필요한 경우 `CreateFullGameSimulation`과 `TestSimulationDriver.CreateFullPipeline`을 사용한다. 설정/Ready 누락을 검증하는 격리 사례에서는 누락 자체를 숨기지 않는다.

`BakedV2WorldTestUtility`는 사용자 프로필의 자동 모드 로딩을 끈다. 팩 테스트는 `WaitForPrefabs` 전에 임시 폴더의 카탈로그를 주입하고, 기본 게임 테스트는 빈 모드 목록으로 시작한다. 저장 복원 후보에도 테스트별 임시 모드 폴더를 넘긴다. 미등록 품목 표본은 해당 World에 실제로 등록된 번호를 제외해 고른다.

[V2 시험 World](../../Assets/Editor/Tests/TestSupport/BakedV2WorldTestUtility.cs)는 재컴파일 직후 임포트 작업자의 도메인 리로드가 늦어질 수 있어 `BlockOnImport`로 SubScene을 요청한다. `WaitForPrefabs`는 먼저 `SceneSystemGroup`을 한 번 실행해 임포트와 헤더를 확인한다. 그 뒤 비동기 섹션 로딩과 `PrefabDatabaseReady` 게시에 45초를 허용한다. 동기 임포트 시간까지 포함하면 시험 전체는 더 길 수 있다. 실패 시 씬/섹션 상태와 대상 프로젝트의 `Logs/AssetImportWorker*.log`에서 SubSceneImporter 요청 시각을 함께 확인한다. `VerifyRestoredWorld`의 후보 초기화 한계 45초는 별도다.

- [ModKitParityTests](../../Assets/Editor/Tests/ModKitParityTests.cs)는 [표본 생성기](../../Tools/ModKit/tests/unity_cases.py)를 실행해 매번 `Temp` 아래에 새 입력을 만든다. Windows는 `python`, 그 외는 `python3`가 Editor의 PATH에 필요하다. 예제 팩과 [시험 전용 입력](../../Tools/ModKit/tests/fixtures)의 Sounding 1.0과 1.1 ZIP을 읽고 허용 여부, 확정 지문, 등록 키와 목표 수를 대조한다. `precise`는 소수 변환 정밀도 경고를 요구하며 지문 일치 대상에서 제외한다. 입력이나 Python이 없으면 실패다.
- [PowerBudgetReferenceTests](../../Assets/Editor/Tests/PowerBudgetReferenceTests.cs)는 [유리수 기준 사례](../../Tools/Tests/Fixtures/PowerCases.json)에서 착수 비율과 장치별 배정 비트를 대조한다. `MeasureAllocation`은 망별 계산 Job을, [ModScaleTests](../../Assets/Editor/Tests/ModScaleTests.cs)는 공간 인덱스 재구축과 목표 화면/판정의 공통 집계를 측정한다. 각 5회 예열 후 51회의 중앙값/P95/최댓값을 Editor 로그의 `ModScale /`로 확인한다. 시간으로 통과를 판정하지 않는다.

결과에는 필터/실제 건수, 실패/생략/불확정, 실패 원문과 관련 스택, 미확인 범위를 적는다. 직접 호출, 정렬 그룹, 실제 SubScene 베이킹, 실제 입력/화면, Player/성능과 저장 왕복은 각각 별도의 증거다. Play Mode 수동 확인은 사용자 소유이며 요청된 실제 확인만 수행한다. [과거 기록](../History/README.md)
