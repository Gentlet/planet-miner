# 검증 절차와 보존 증거

[요약](README.md) / [케이스 및 성능 표](Cases.md) / [결함별 재현](Findings.md) / [구조와 한계](Coverage.md)

## 실행 기준

- 2026-12-26 KST. `<저장소 루트>`, `Gentlet/planetminer-quality-audit`, HEAD와 로컬 main `8df579a3b4300d3c464fb17eb9d41cac4adb6f87`. 시작 시 변경 없음. 이 경로에서만 작업했다.
- `Assets/Scripts` 트리 `8446ac5a1f709ef04709952ba087be0c1c759afe`, `Assets/Editor` `91f9d182061a976747edce1768abdf78bb0e6707`, `Docs` `f9cf75b41257796ab52b96d8e8f3ca0ea90f8361`. `TestResults/SessionA/inputs.sha256`은 이 세 경로와 Packages/ProjectSettings의 파일 1,170개를 기록한다. SessionA 이름의 임시 파일은 제외한다. 이후 실행은 장면/서브장면/automation 매니페스트/URP 에셋 네 경로의 전후 지문도 기록했다. 초기 실행에 이 네 경로의 별도 사전 지문은 없다. URP SHA-256은 자동 직렬화 뒤 probe3/flow2에서 f6173883…, 원래 상태로 되돌린 뒤 slot1/slot2/cargo1에서 3d3a65af…였다. 전후 일치는 해당 실행 내부에 한정된다.
- AGENTS와 Docs 안내, Architecture의 Simulation/EcsData, Development의 CodeReviewWorkflow/Verification/Style, 관련 도메인 문서와 실제 구현을 대조했다. Unity 스킬의 SKILL.md, unity-cli.md, worktrees.md, common-workflows.md, build-run-test.md를 참조했다.
- Windows PowerShell 환경에서 PowerShell 7 명령 pwsh는 찾지 못했다. 기존 `Tools/Codex/Verify-Unity.ps1`이 전제로 하는 연결된 대상 Editor도 없어, 설치된 Unity CLI 1.1.0의 `unity test` 배치를 절대 경로로 사용했다. 업데이트 확인에서 1.4.0이 안내됐으며 설치는 변경하지 않았다. `<Unity 설치 폴더>\6000.6.8f1\Editor\Unity.exe`, Entities 6.6.0, Test Framework 1.8.0, Input System 1.20.1, Pipeline 1.0.1. 전용 배치의 작업자 수 6. 다른 Editor를 조작하거나 종료하지 않았다.

## 격리와 예외

1. 독립 도구 [run.py](run.py)는 현재 절대 경로/HEAD/Editor 잠금/출력 중복을 검사한다. TEMP/TMP를 작업 폴더 안으로 지정한다. 프로브는 실행할 때만 비어 있는 `Assets/Editor/Tests` 하위의 해당 새 파일명에 설치한다. 종료/잠금/내용이 확인된 경우에만 추가한 테스트와 단순 생성 메타를 제거한다. 중단 등으로 확신할 수 없으면 파일을 남긴다. 기존 테스트와 기대값은 변경하지 않았다.
2. 기본 베이크 시험은 자동 모드 선택을 끄며 예제 팩은 테스트 전용 경로에 넣었다. 슬롯은 테스트별 임시 경로나 실행 전용 폴더다. 실제 설치 모드, 사용자 게임 저장, PlayerPrefs 쓰기를 요구하는 경로는 사용하지 않았다. 수동 키 저장을 시험하지 않았다.
3. **확인된 공용 테스트 보고서 쓰기**  `baseline.log:78084-78085`, `probe1.log:759-760`은 명시적 NUnit 출력 경로 외에 `%USERPROFILE%\AppData\LocalLow\<회사 이름>\planet miner\TestResults.xml`에도 저장을 기록했다. 프로젝트 게임 슬롯과 다른 파일이다. 이전 테스트 결과가 덮였을 가능성이 있다. 해당 공용 파일은 확인/삭제/복구하지 않았다. `Library/PackageCache/com.unity.test-framework.performance@e8b39e3ef3d9/Editor/PerformanceTestRunSaver.cs:68`의 기본 출력과 `TestRunnerInitializer.cs:15-21,63-66`의 조건을 확인했다. 이후 EditMode에는 절대 `-perfTestResults`도 지정했고 Save 결과 로그에서 같은 공용 파일이 나타나지 않았다. Unity 자체 캐시/라이선스 동작을 포함한 OS 전체 쓰기 감시는 수행하지 않았다.
4. 최초 Editor의 자동 직렬화로 `Assets/UniversalRenderPipelineGlobalSettings.asset`의 런타임 참조 목록이 비었다. 시작 시 깨끗한 원본과 해당 변경만 대조하고 생성 내용 Git 해시 `53cc49dfcef1fcade6fa7bd92ead10753a3ce72b`를 확인한 후 그 파일만 원래 상태로 되돌렸다. 자동 생성 `planetminer-quality-audit.slnx`도 생성 내용 `311c3c14670a452e8f37642399054b4ff85e6e84`가 일치할 때만 제거했다. 원래 `planet miner.slnx`는 유지했다. 추가 실행 시에도 자동 생성이 가능하다.
5. 로그와 임시 출력은 Git에서 무시되지만 이 워크스페이스에 남아 있다. `Logs/Task920`은 기존 테스트가 고정 이름으로 쓰는 경로다. 초기 probe1/2도 `order.tsv`를 공유해 원본은 두 번째 관측만 남았다. 현 도구는 새 라벨의 디렉터리를 배타적으로 만들며 probe3가 같은 순서를 다시 기록했다. 종료 로그에는 라이선스 토큰 갱신 메시지와 축소 World의 무효 UpdateBefore 경고도 있다. 결과 XML과 Play 추적을 우선했다.

## 증거 단계별 결과

|단계|실제 수행과 결과|증명하지 못한 것|
|---|---|---|
|정적|원장 134개, 런타임 관측 131개, 관측된 프로젝트 시스템의 부모와 형제 순서 등급 및 상호 before/after 79건 차이 0. 외부 그룹/시스템 참조 4건은 제외. 이름이 기존 *Tests.cs에서 직접 발견되지 않은 항목 13개(베이킹 3개 포함)|조건별 실행 횟수, 모든 Job 별칭의 안전성, 라인 커버리지|
|컴파일|배치 import와 Assembly-CSharp/Assembly-CSharp-Editor 컴파일 뒤 테스트 진입 성공. baseline의 CS0618 50행은 위치 기준 25곳으로 중복 제거했다. 게임 12곳/테스트 13곳. 유체 상태의 관리형 Add/GetComponentObject 경로에 집중된다.|Player 전용 심볼과 IL2CPP, 패키지 업그레이드 호환. 구조 변경과 저장 호환을 보존하는 대체 자료구조 검토 필요|
|기존 EditMode|필터 없는 baseline.xml. 89개 fixture의 1,606건 전부 통과, 실패/생략/불확정 0, XML 123.409초, CLI 성공. noScene 6, saveOnly 2, modOnly 12 별도 재실행도 통과|추가 시험의 실패, 종료 경고와 성능은 이 통과 집계에서 별도 관리|
|추가 EditMode|현행 소스 지문 일치 실행 6개에서 28건 중 16 통과/12 실패, 생략/불확정 0. 재실행 중복 제외. 실패를 그대로 보존했다.|실패 12건을 독립 버그 수로 환산하지 않는다. 팩/오류 주입과 정책 가정 포함|
|저장 장면 Play|실제 V2 장면과 SubScene을 배치 Editor에서 실행. scene1 실패 후 scene2 성공. 60틱 → 일시정지 → 저장 1틱 → 타이틀 → 복원 후 120틱|수동 조작, 화면/오디오 품질, 실제 사용자 설정과 모드, 배포 환경|
|Player|빌드/실행/프로파일링 미수행. 사용자 경로 격리용 Editor 주입과 달리 배포본에서 동일한 경계를 보장할 수 없었다.|비진단 빌드, GPU/프레임 시간, 장시간 메모리와 배포 파일 호환|

### 추가 시험과 실패 원문

`TestResults/SessionA`를 기준으로 [Cases.md](Cases.md)의 실행명에 `.xml`, `.log`, `.cli.txt`를 붙이면 각각 결과/스택, Editor 로그, 실행기 출력을 찾을 수 있다. 프로브는 `.sha256`도 남겼다. 사례별 첫 메시지는 Cases에 있다. FAIL을 유도하는 검증은 원래 프로젝트의 상시 테스트 검색 경로 밖에 유지했다.

|도구 / 실행명|필터 또는 방식|확인한 결과|
|---|---|---|
|[SessionAAuditTests](Probes/SessionAAuditTests.cs) / probe3/probe3|SessionAAuditTests와 DroneStationDemolitionTests.SessionARelocationDestination|4/8 통과. 등록, 팩 생성, 정상 이관, 왕복 통과. A06a/b, A08, A09 실패. `probe3/claims`에 진단 활성 상태의 위반 기록|
|[SessionAEdgeTests](Probes/SessionAEdgeTests.cs) / edge1|SessionAEdgeTests와 DroneStationDemolitionTests.SessionACrossNetwork|4/10 통과. A01/A02/A03/A04/A07/A10의 핵심 분기 관측|
|[SessionAReleaseTests](Probes/SessionAReleaseTests.cs) / release1|SessionAReleaseTests|2/3 통과. A01의 같은 갱신 이동만 실패, 기본 World 보존과 후보 반복 폐기 통과|
|[SessionAFlowTests](Probes/SessionAFlowTests.cs) / flow2/flow2|SessionAFlowTests|1/2 통과. A05 실패와 2,000틱 운송 통과. flow1과 같은 판정|
|[SessionASlotTests](Probes/SessionASlotTests.cs) / slot2/slot2|SessionASlotTests|3/3 통과. 8개 세션, 변경된 확인 대상, 쓰기 잠금, 절단 파일과 남은 임시본을 검사|
|[SessionACargoTests](Probes/SessionACargoTests.cs) / cargo1/cargo1|SessionACargoTests|2/2 통과. 실제 드론에 실린 공사 자재를 저장하고 복원 후 완공/취소 분기 비교|
|[SessionAPlay](Probes/SessionAPlay.cs) / scene2|배치 `-executeMethod SessionAPlay.Run`, `-projectPath` 절대 지정|`scene2/play.txt`와 `scene2/success`, `scene2/Saves/slot-01.sav` 보존|

**실패 입력과 시험 자체의 오류**  probe1에서 임시 팩의 recipes/researches 배열을 빠뜨려 필수 배열 오류가 났다. 새 입력에 빈 배열만 추가해 probe2에서 팩 검증 성공, 다른 실패 4건 유지. 출력 분리 뒤 probe3의 케이스별 결과도 일치했다. slot1의 동시 요청 시험은 `GameSaveSlot.cs:43-46`의 표시 요약에 식별자가 든다고 가정해 null로 실패했다. 실제 보류 토큰과 요약 시각을 각각 검증해 slot2에서 통과했다. 이전 XML은 교체하지 않았다. 각 실패한 EditMode 묶음의 CLI가 실패를 반환했으며 XML 내부에서 원인을 구분했다.

**저장 무결성 대조군**  (-7,8)에 32회 중복 요청 후 완료 콜백에서 생성 1/대기 0을 확인했다. 같은 World에 배관과 1.25를 준비해 격리 슬롯 쓰기/읽기와 후보 복원을 세 차례 반복했다. 매번 60틱 후 생성 좌표 집합과 자원 셀/품목/잔량 및 망 잔량을 비교했다. 전체 스냅샷 바이트나 모든 드론 작업의 동치 비교는 아니다.

**경합과 복구**  slot2에서 같은 빈 슬롯에 8개 GameSaveSlot 인스턴스의 비동기 쓰기를 대기 없이 제출해 한 건 성공, 7건 ConfirmOverwrite를 확인했다. 먼저 저장한 쪽이 다른 스냅샷을 게시한 뒤 이전 토큰을 가진 쪽의 동의는 재확인을 요구했고 파일 바이트가 유지됐다. 새 확인은 성공했다. 독점 .lock 보유 중에는 IoError, 원본 유지와 읽기가 확인됐고 해제 후 재시도가 성공했다. 정상본을 .tmp로 남기고 주 파일을 반으로 자르자 Corrupt, 명시적 덮어쓰기 확인 전까지 바이트 보존, 확인 후 읽기 성공이었다. `GameSaveSlot.cs:57,107-178`의 프로세스 내 직렬화와 파일 접근 시험이다. 다른 프로세스와의 경쟁, .tmp 쓰기나 File.Replace 도중의 실패, 실제 전원 손실을 재현하지 않았다.

**운반 중 공사 저장과 복원**  cargo1은 기본 드론을 제거하는 StartSimulation 대신 V2 베이크 World의 시작 게이트만 해제했다. (12,1)에 벨트 건설을 신청하고 주 시설 철 30개 중 1개가 드론에 실리고 현장 납품은 0인 시점에 캡처했다. 두 실행 모두 격리 슬롯 파일을 읽어 후보를 활성화한 직후 철 재고 29/화물 1/납품 0이었다. `BakedV2WorldTestUtility.cs:58-86,102-107`에 따라 이전 World를 보관하고 후보의 GameSimulationGroup.Update를 EditMode에서 직접 구동한 뒤 원래 루프를 복구했다. 각 600틱 후 정상 분기는 건물 1개와 철 29개, 복원 직후 CancelConstructionRequest를 보낸 분기는 건물 0개와 철 30개였다. 두 경우 모두 주 시설 드론 10개, 남은 작업/활성 작업자/철 화물/월드 아이템 0, 불변식 위반 0이었다. 활성 쿼리와 최종 수량 중심이며 모든 내부 예약 바이트를 비교하지 않았다. 저장 파일은 cargo1 아래 complete/Saves와 cancel/Saves에 있다.

### 장면 Play

`Assets/Scenes/V2 Test Scene.unity`를 열어 메모리에서 시작 UI만 비활성화하고 Play에 진입했다. DefaultWorldInitialized에서 빈 Mods 카탈로그를 주입했다. 시작 화면 필드에 격리 슬롯과 장면 카메라 값을 넣고 `_settingsLoaded`로 기본 사용자 설정 읽기를 건너뛴 후 다시 켰다. `GameSessionStartView.cs:166-175`의 기본 경로 초기화를 피했다. 메뉴 메서드를 리플렉션으로 호출하고 실제 PlayerLoop, 파일 저장과 후보 교체를 기다렸다. 장면을 저장하지 않았다.

- scene1은 `scene1.log:667-673`의 UnityEditor.Search.SearchDatabase.EnumerateAll ArgumentOutOfRangeException으로 시작 단계에서 중단됐다. 게임 결함으로 집계하지 않았다. 검색 초기화를 고려해 하네스에 5초와 Editor 갱신 해제 대기를 더한 뒤 scene2에서 통과했다. 1회 성공으로 원인 제거를 확정하지 않는다.
- scene2의 프레임 3에 새 게임을 시작했다. 63에 60틱 후 정지, 67까지 정지 중 0틱, 113에 정확히 한 틱을 진행한 저장과 재정지, 스키마 15 재읽기와 체크포인트 식별 일치를 확인했다. 116에 이전 게임 World 폐기/타이틀, 120에 타이틀 World 폐기/복원 활성, 240에 복원 후 120틱과 불변식 위반 0을 확인했다. 종료 경고는 [M1](Coverage.md)에 남겼다.

### 장시간/부하 수치

기존 `DroneFullPipelineTests.cs:102-126`의 `Logs/Task920/load-{10,50,100}.json`은 각 2,000틱에 운송 4회 도착이다. 단위는 ms다.

|드론|중앙|P95|최대|
|---:|---:|---:|---:|
|10|3.1950|5.0651|11.8188|
|50|4.1712|9.5414|23.1054|
|100|4.4696|13.3247|51.9809|

추가 flow1과 flow2는 각각 100기, 1,000틱 요청 생성 구간과 1,000틱 정산 구간에서 매 틱 철 합계 1,800 유지, 최대 활동 100기, 도착 4회, 마지막 정산 검사를 통과했다. `transport-aa7d9f2701eb4d759b226f1e156d48a4.csv`와 `flow2/transport.csv`에 매 틱 수량, 시간, 관리 힙을 보존했다. 두 번째 실행의 ECS P99 30.0333/최대 61.6125, Editor 갱신 간격 P99 34.5114/최대 63.9599였다. 16.67ms 초과는 각각 86/2,000, 150/1,999, 33.33ms 초과는 10, 23회다. 첫 실행과 전체 분포 요약은 [Cases](Cases.md)에 있다. 관리 힙 범위는 순서대로 62,726,144~78,581,760B와 62,312,448~78,626,816B다.

`FullGameSimulationTestRig.cs:197-198`은 ECS 갱신과 추적 Job 완료까지 포함한다. Editor 간격에는 단언/기록/yield와 외부 부하가 들어간다. 동시 세션이 있는 단일 PC에서 측정했으며 배포 프레임 누락 횟수나 개별 시스템 원인으로 환산할 수 없다. 강제 GC 뒤 생존량, 실제 대형 공장/수 시간 누적은 미측정이다.

## 재확인 도구

작업 루트에서 아래 두 명령으로 **보존된 증거만** 다시 검산할 수 있다. Python 최적화 옵션 없이 실행한다. [inventory.py](inventory.py)는 기준 입력 지문과 순서 관측을 검사하고 Systems를 재생성한다. [evidence.py](evidence.py)는 XML/CSV/프로브 지문과 후속 네 파일 변화를 검사해 Cases를 재생성한다.

```powershell
python -X utf8 QualityAudit/inventory.py
python -X utf8 QualityAudit/evidence.py
```

실행 라벨은 영숫자/하이픈/밑줄만 허용한다. 새 실행의 예시는 `python -X utf8 QualityAudit/run.py slot slotNext`다. 모드는 baseline 전체, probe/extra/release/flow/slot/cargo 추가 시험, scene 장면 Play, empty/control/leak는 각각 Phase3ItemConfigTests/ContentSaveCompatibilityTests/ModSelectionTests다. 새 로그는 `TestResults/SessionA/<라벨>/<라벨>.*`에 생긴다. 새 시험이 기존 원장의 기준 실행을 자동 교체하지 않는다. 마지막 실행 후 중복 라벨 거절 안내와 지문 불일치/정리 실패 시 성공 종료 차단을 보완했다. 중복 라벨 거절과 원장 재생성은 재검사했다. 이 종료 조건을 추가한 뒤 Unity를 다시 실행하지는 않았다. 이 도구는 Unity의 프로젝트 파일 자동 생성이나 기존 부하 테스트의 고정 Logs 출력을 차단하지 않는다. 장면은 플레이 진입 후 180초 감시를 두며 진입 자체가 멈춘 상황에는 적용되지 않는다.
