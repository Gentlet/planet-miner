# 실행 기록과 증거 해석

[우선순위와 재현](README.md) / [검수 범위](Scope.md) / [원본 실행 보관소](../../TestResults/SessionARecheck/) / [읽기 전용 검증기](verify.py)

## 결과를 읽는 단위

- **정적 검수**  기준 커밋과 수정본의 차이, 등록/공개 경계, 직접 호출자와 소비자, 기존 테스트의 판정 조건을 대조했다. 기준 커밋을 새로 내려받거나 실행하지 않았다. 이번 입력/드론 문제의 신규성은 당시 소스와 현재 실행을 비교한 판단이다. 이전 검수의 실행 파일은 이력 비교용으로 사용했다.
- **컴파일**  Unity CLI 1.1.0이 지정된 워크스페이스에서 Unity Editor 6000.6.8f1을 실행했다. 독립 시험을 추가/제거할 때의 실제 Editor 빌드와 테스트 실행을 확인했다. 전체 실행 로그 네 개에 `error CS`가 없고 `warning CS0618`은 각각 26회 등장했다. 예시는 기존 테스트의 `EntityManager.GetComponentObject` 사용이다. 같은 경고의 반복 출력을 서로 다른 결함 수로 집계하지 않았다. Player 빌드 증거는 없다.
- **EditMode**  정규 테스트와 독립 시험을 분리했다. 일부 독립 시험은 실제 SubScene 프리팹과 `GameSimulationGroup`을 돌린다. 일부는 입력 컨트롤러나 선택한 시스템만 실행한다. 두 방식 모두 Editor 시험이다.
- **저장 장면 Play**  전용 배치 Editor에서 디스크에 저장된 V2 Test Scene으로 Play에 진입했다. 메뉴 처리 메서드의 직접 호출, 실제 PlayerLoop, 일시정지 저장과 월드 교체, 별도 가상 입력 관측을 수행했다. Unity Test Runner의 PlayMode 스위트와 구별한다.
- **Player 및 미검증**  배포 실행 파일, 실물 입력 장치, 임의의 사용자 모드/슬롯, 장시간의 Player 메모리/프레임 분포, 모든 OS와 멀티 마우스는 확인하지 않았다. 공용 설정과 실제 저장 위치를 쓰는 실행은 하지 않았다.

## 기존 EditMode의 보존과 반복

|실행|NUnit 결과|NUnit 초|판정|
|---|---:|---:|---|
|[초기 검수](../../TestResults/SessionA/baseline.xml)|1,606 / 1,606|123.409|기존 기록|
|[수정 직후](../../TestResults/SessionARepairs/full03/results.xml)|1,669 / 1,669|122.293|이전 수정 단계의 기록|
|[이번 full01](../../TestResults/SessionARecheck/full01/results.xml)|1,669 / 1,669|107.333|재검수|
|[이번 full02](../../TestResults/SessionARecheck/full02/results.xml)|1,669 / 1,669|114.983|독립 50건 실행 뒤|
|[이번 full03](../../TestResults/SessionARecheck/full03/results.xml)|1,669 / 1,669|118.300|독립 74건 실행과 임시 코드 제거 뒤|
|[이번 full04](../../TestResults/SessionARecheck/full04/results.xml)|1,669 / 1,669|112.736|반출/예약 관측을 보강한 후 임시 코드 제거와 최종 대조|

- `fullname`과 판정의 출현 횟수를 비교했다. 초기 1,606건이 모두 남고 63건이 추가됐다. 수정 직후와 재검수 네 번의 목록/결과가 같다. `DroneDemolitionTests.ProtectedOrDeferredBuildingTypes_AreRejectedWithoutStopping(0)`과 `GameBootstrapTests.RejectedPendingSpawn_DoesNotBecomeBootstrapOccupancy(0,False)`가 두 건씩 있다. 전체 고유 이름은 1,667개다. 같은 이름의 인수가 실제로 같은 입력을 의미하는지는 이름 비교만으로 단정하지 않는다.
- 전체 네 번 모두 CLI 성공 JSON과 NUnit 결과, 절대 프로젝트 및 결과 경로가 일치한다. 앞 두 실행은 종료 코드 0을 콘솔에서 확인했고 별도 종료 코드 파일은 남기지 않았다. 세 번째부터 종료 코드를 파일에도 기록했다. 마지막 [실행 옵션](../../TestResults/SessionARecheck/full04/options.txt) / [CLI](../../TestResults/SessionARecheck/full04/cli.txt) / [종료 코드](../../TestResults/SessionARecheck/full04/exit.txt) / [Editor 로그](../../TestResults/SessionARecheck/full04/editor.log)를 보존했다. PowerShell에서 VBCSCompilerPreWarmer의 표준 오류가 NativeCommandError로 표시된 경우에도 CLI 요약과 XML을 함께 확인했다.
- [직전 실행 기록](../FixRuns.md)의 옛 검수 시험 28건 중 26건 통과는 이번 74건에 포함하지 않았다. 비충전 목적지에서 예약 없이 대기하는 경우와 잘못된 슬롯을 캡처에서 먼저 차단하는 경우를 이번 대조군과 구별했다. 이전에 통과한 제작기 시험의 선소비 상태 주입도 이번 장면에서 실제 철광석 소비를 관찰한 증거와 구분했다.

## 추가 EditMode 74건

|실행 XML|시험 코드|통과|실패|관찰 범위|
|---|---|---:|---:|---|
|[binding01](../../TestResults/SessionARecheck/binding01/results.xml)|[Binding](Probes/SessionACBinding.cs)|5|4|표준/대체 경로와 패널/모달. 2번 2건과 정책 비교 2건|
|[profileworld01](../../TestResults/SessionARecheck/profileworld01/results.xml)|[ProfileWorld](Probes/SessionACProfileWorld.cs)|2|2|2번, 구운 프리팹을 넣은 게임 월드와 180틱의 실제 철거|
|[toolbar01](../../TestResults/SessionARecheck/toolbar01/results.xml)|[Toolbar](Probes/SessionACToolbar.cs)|3|2|9번, HUD 레이블과 실제 회전/해제|
|[gesture01](../../TestResults/SessionARecheck/gesture01/results.xml)|[Gesture](Probes/SessionACGesture.cs)|3|1|10번, 일반 선택과 붙여넣기 순서/같은 갱신 여부|
|[range01](../../TestResults/SessionARecheck/range01/results.xml)|[Range](Probes/SessionACRange.cs)|6|0|A05, 두 배관과 벨트, 같은 칸 교체, 양방향 보호/유체 전환|
|[completion04](../../TestResults/SessionARecheck/completion04/results.xml)|[Completion](Probes/SessionACCompletion.cs)|3|3|1번 2건, 8번 1건. 실제 제작/단일 및 범위 복사와 형식 18|
|[relay01](../../TestResults/SessionARecheck/relay01/results.xml)|[Relay](Probes/SessionACRelay.cs)|2|7|3번, 부분 시스템에서 출고 직전 비활성화/철거와 연결 유지|
|[liverelay04](../../TestResults/SessionARecheck/liverelay04/results.xml)|[LiveRelay](Probes/SessionACLiveRelay.cs)|1|2|3번, 실제 전 구간에서 취소 후 복원 유무와 대체 충전소|
|[home01](../../TestResults/SessionARecheck/home01/results.xml)|[Home](Probes/SessionACHome.cs)|4|2|5번, 원점/칸 중앙과 대체 정거장 유무|
|[network02](../../TestResults/SessionARecheck/network02/results.xml)|[Network](Probes/SessionACNetwork.cs)|2|2|4번 1건과 5번 1건, 창고 배치와 수동 출고|
|[retarget01](../../TestResults/SessionARecheck/retarget01/results.xml)|[Retarget](Probes/SessionACRetarget.cs)|2|1|원본 철거 취소 뒤 정전 상태에서의 수납 정책 비교|
|[claims01](../../TestResults/SessionARecheck/claims01/results.xml)|[Claims](Probes/SessionACClaims.cs)|7|0|A09, 슬롯 범위/멤버/재계획, 캡처와 진단 설정별 복원|
|[restore03](../../TestResults/SessionARecheck/restore03/results.xml)|[Restore](Probes/SessionACRestore.cs)|2|3|6번 2건, 7번 1건. 원본과 모순 파일 대조|
|[overwrite01](../../TestResults/SessionARecheck/overwrite01/results.xml)|[Overwrite](Probes/SessionACOverwrite.cs)|2|1|11번, 같은 파일/교체/정상과 취소 뒤 파일 바이트 대조|
|합계|14개 묶음|44|30|동일 명칭 중복 없음|

실패는 **기대 동작과 실제 관측의 차이**다. 입력 경로 별칭과 배관 구성원 교환 등 사용자가 실제로 그 입력을 만들 수 있는지는 [조건별 판정](README.md)을 확인해야 한다. 30건 중 정전 시 다른 망 사용 1건과 일반 UI 위 재지정 이동 2건은 정책을 가늠하기 위한 기대다. 최종 실행의 적색 결과는 시험 단계 준비 실패가 아니다. 실패한 독립 시험의 CLI 종료는 8이며 JSON은 `TESTS_FAILED`다. 실패한 시험은 XML에 기대값/관측값과 스택을 남겼다. 추가 계측은 각 시험의 출력에 있으며 통과 사례 중에는 판정만 있는 것도 있다.

- `home01`, `relay01`, `retarget01`은 일부 시스템만 구성했다. `DroneChargingPreparationSystem`이 참조하는 `BuildingPowerDemandPreparationSystem`이 없어 `UpdateBefore`를 무시했다는 경고가 있다. 전력 공급값을 준비한 부분 시험의 결과다. 현위치 수납은 `network02`, 경유지 폐쇄는 `liverelay04`로 전체 시스템에서도 대조했다.
- [network01](../../TestResults/SessionARecheck/network01/results.xml)의 `AssignedWorkers`는 철거 집결 인원이었다. [network02](../../TestResults/SessionARecheck/network02/results.xml)는 하위 반출 작업 ID와 연결된 배정을 모든 완료 틱에서 검사했다. [restore02](../../TestResults/SessionARecheck/restore02/results.xml)에 이어 [restore03](../../TestResults/SessionARecheck/restore03/results.xml)은 같은 슬롯의 미정산 성공 건수와 복원 직후/1–4/480틱의 예약 소유자와 기체 생존을 추가 기록했다. 두 묶음 모두 이전 버전과 같은 판정이다. 매번 실행한 수를 합산하지 않았다.
- 독립 시험은 **현재 상태의 진단용**이다. 8번은 모순 파일의 수용 후 삭제를 포착한다. 수정 후에는 거절 예외와 원본 보존을 상시 시험으로 검증해야 한다. 11번의 정상/교체 파일 대조는 현행 문구를 사용하며, 안내를 중립적으로 바꾸는 정책을 채택하면 그 문구에 맞는 별도 검증이 필요하다. [메뉴 EditMode 도구](../../Assets/Editor/Tests/ModSelectionTests.cs#L576)의 `SimulateSingleClick`과 장면에서 메뉴 함수를 직접 호출한 경로를 구분했다.

## 저장 장면 Play

|입력 시점|메뉴/월드 교체|설정 관측|다음 TickCompleted|
|---|---|---|---|
|완공 직후 [첫 회](../../TestResults/SessionA/clipbefore03/play.txt)|통과|[실패](../../TestResults/SessionA/clipbefore03/clipboard.txt)|붙여넣기 0, 대상 0, 비가동, 진행 0, 재고 0, 제품 슬롯 0|
|다음 Command 이후 [대조](../../TestResults/SessionA/clipafter01/play.txt)|통과|[통과](../../TestResults/SessionA/clipafter01/clipboard.txt)|붙여넣기와 대상 13000001, 가동, 진행 약 0.07358에서 0.10812|
|완공 직후 [반복](../../TestResults/SessionA/clipbefore04/play.txt)|통과|[실패](../../TestResults/SessionA/clipbefore04/clipboard.txt)|첫 회와 같은 값, 직전 진행 약 0.05169|

- [기존 메뉴 시험](../Probes/SessionAPlay.cs#L45)은 타이틀 컴포넌트를 메모리에서 비활성화한 상태로 Play에 들어간다. 격리된 저장 슬롯과 빈 Mods 경로를 먼저 전달하고 `_settingsLoaded`를 설정한 뒤 활성화한다. [버튼 상태와 메뉴 처리 함수](../Probes/SessionAPlay.cs#L158)는 리플렉션으로 확인/호출했다. 장면의 실제 메뉴 클릭 전달은 검사하지 않았다. 새 게임 60틱 뒤 일시정지, 저장용 한 틱과 형식 15 확인, 타이틀 복귀 후 이어하기, 다른 World로 교체와 120틱 진행을 관측했다.
- [독립 관측기](Probes/SessionACScene.cs)는 가상 키보드/마우스와 해당 장면의 카메라를 사용한다. 배치 Editor의 포커스와 Game View 전달은 이 시험의 컴포넌트와 수명이 한정된 입력 복제본에 적용했다. 장면을 다시 저장하지 않았다. 시험용 납품과 철광석 한 개를 준비했고 실제 소비, 전력과 제작을 거쳤다. 종료 시 장치와 설정 복제본 상태를 정리했다.
- `play.txt`와 `success`는 메뉴 판정이다. [장면 실행기](scene.py)는 `clipboard.txt`의 결과도 별도로 요구한다. 기본 Play가 성공해도 해당 검증 실패는 종료 1이다. [증거 검사](verify.py)는 마지막 표기와 다음 틱의 Settings/target/paid를 다시 대조한다. 세 관측의 마지막 표기만 메모리에서 뒤집은 반례는 모두 거절했다.
- 준비에 실패한 `clipbefore01`은 포인터 전달이 없었고 `clipbefore02`는 가상 버튼 상태를 재사용해 전이 네 개를 독립적으로 만들지 못했다. [첫 진단](../../TestResults/SessionA/clipbefore01/clipboard.txt)과 [두 번째 진단](../../TestResults/SessionA/clipbefore02/clipboard.txt)을 남기고 두 실행은 통계에서 제외했다.

## 보존한 중간 실패와 정리 대조

- [completion01](../../TestResults/SessionARecheck/completion01/results.xml)의 가동 조건/월드 교체 후 첫 프레임과 [completion02](../../TestResults/SessionARecheck/completion02/results.xml)의 칸 경계 좌표가 잘못됐다. 전력 경로와 입력 준비, 정수 중심 좌표를 맞춘 [completion03](../../TestResults/SessionARecheck/completion03/results.xml) 이후는 3건 통과/3건 실패다.
- [liverelay01](../../TestResults/SessionARecheck/liverelay01/results.xml)은 연결 대조의 180틱 제한과 취소 적용 확인 시점이 어긋났다. 다음 Command를 기다린 [liverelay02](../../TestResults/SessionARecheck/liverelay02/results.xml)에서 관측을 360틱으로 연장했다. [liverelay03](../../TestResults/SessionARecheck/liverelay03/results.xml)은 2,400틱에 대체 경유지를 설치하고 560틱 더 추적했다. 새 경로가 생기면 52기가 정산된다는 근거다.
- [restore01](../../TestResults/SessionARecheck/restore01/editor.log), [completion03](../../TestResults/SessionARecheck/completion03/editor.log), [liverelay03](../../TestResults/SessionARecheck/liverelay03/editor.log)은 실패 시 각각 Persistent 24,895 / 6,835 / 8,648, TransformAccessArray 3 / 1 / 1 및 JobTempAlloc 잔여 경고를 남겼다. 원본 World의 수명을 가진 바깥 열거자가 복원 검증 열거자를 `using` 안에서 직접 진행하게 했다. 정리 방식을 바꾼 restore02, completion04, liverelay04의 케이스 이름과 결과는 앞선 세 실행과 같았다. 대량 할당 경고와 JobTempAlloc 잔여 경고는 사라졌다. 시험 종료 절차가 경고에 영향을 줬으므로 이 수치를 제품 누수로 분류하지 않았다.
- 전체 실행 네 번 모두 종료 시 미정리 preview scene 2개와 `Found N leak(s)` 호출 스택 10묶음이 기록됐다. 마지막 실행에서 각 묶음의 건수 합은 24였다. 기준판과 직전 수정 실행도 같은 묶음 수였고 일부 스택에 Unity.Scenes의 SceneSectionStreamingSystem이 포함됐다. 첫 유효 장면 clipbefore03에는 Persistent 8개가 보였으나 clipbefore04와 clipafter01에는 같은 기록이 없었다. 기존 [M1 조사](../Coverage.md)도 참고한다. 남은 경고의 최초 소유자, 증가 추세 및 Player 영향은 확정하지 않았다.

## 2,000틱 부하 시험

[기존 시험](../../Assets/Editor/Tests/DroneFullPipelineTests.cs#L102)의 같은 조건을 반복했다. 시스템 113개, 초기 아이템 200 / 1,000 / 2,000개, 최고 활성 기체 10 / 50 / 100기, 완료 4회, 석탄 1 / 15 / 30개로 일치했다. 아래 셀 하나는 중앙값 / P95 / 최대값이며 단위는 ms다.

|회차 원본|10기|50기|100기|
|---|---|---|---|
|[full01](../../TestResults/SessionARecheck/full01/Task920/)|2.1389 / 3.2301 / 10.7906|2.7187 / 6.5548 / 16.2557|3.4175 / 10.7722 / 26.0075|
|[full02](../../TestResults/SessionARecheck/full02/Task920/)|2.1473 / 3.2039 / 16.2812|2.7245 / 6.5401 / 21.2025|3.4163 / 10.7687 / 24.2865|
|[full03](../../TestResults/SessionARecheck/full03/Task920/)|2.3693 / 4.2217 / 26.4906|2.9396 / 6.9609 / 16.9628|3.7497 / 11.2821 / 31.5485|
|[full04](../../TestResults/SessionARecheck/full04/Task920/)|2.2651 / 3.4557 / 11.9121|2.7441 / 6.6521 / 15.9222|3.5459 / 10.8619 / 27.3121|

[full03의 100기 기록](../../TestResults/SessionARecheck/full03/Task920/load-100.json)에서 관리 메모리는 77,533,184 → 72,630,272바이트이고 Editor 할당량은 830,815,016 → 823,579,036바이트였다. 같은 회차 50기의 관리 메모리는 오히려 71,159,808 → 77,418,496바이트였다. 시작/끝 표본과 Editor 틱 요약만 있다. 정상 운송 4회의 동일 집계로 전체 실행 궤적의 동일성, 성능 개선/회귀, 메모리 누수 유무를 추론하지 않았다. 개별 틱, P99, 시간 예산 초과 횟수, 전체 프레임 피크, 대규모 동시 망 단절과 GPU 부하는 미측정이다.

## 격리와 재확인 방법

- `unity:using-unity`의 `SKILL.md`, `references/unity-cli/unity-cli.md`, `references/unity-cli/references/build-run-test.md`와 [프로젝트 검증 절차](../../Docs/Development/Verification.md)를 참고했다. CLI 1.4.0 업데이트는 적용하지 않았다. 환경/설정과 다른 세션은 그대로 두고 워크스페이스 절대 경로를 지정했다.
- [EditMode 실행기](check.py)는 대상 경로/브랜치/HEAD/인덱스와 파일 지문, 전용 Editor 상태 및 테스트 파일의 부재를 확인한다. 실행별 TMP/TEMP와 `SESSION_A_RESULTS`를 지정하고 필요한 시험 하나만 임시 설치했다. 원문과 생성된 메타의 형식을 확인하고 임시 파일을 회수했다. 원본 C#은 [Probes](Probes/)에 남아 있다. [장면 실행기](scene.py)는 [격리된 Play 실행](../run.py#L53)에 관측기를 추가했다. 사용한 Editor는 `<Unity 설치 폴더>\6000.6.8f1\Editor\Unity.exe`다.
- 전체 시험에는 고정 경로 `Logs/Task920`에 쓰는 기존 사례가 있다. [앞선 검수 파일](../../TestResults/SessionARecheck/legacy-Task920/) 4개를 해시로 확인해 보관하고, 매회 생성 시각/내용/잠금과 경로를 확인한 뒤 각 회차의 Task920 폴더에 복사하고 이전 4개를 복원했다. [과거 검수 지문](../../TestResults/SessionA/evidence-index.sha256) 117개와 [수정 단계 지문](../../TestResults/SessionARepairs/evidence-index.sha256) 305개가 모두 일치했다. 실행은 한 번에 하나씩 진행했다. 사전 상태 검사는 동시 실행을 완전히 막는 프로세스 간 잠금이 아니다.
- 최신 14개 묶음과 유효 장면 3개 아래 시험용 `.sav` 21개의 PMGZ 버전/길이/SHA-256, GZip 해제와 PMSV 표식을 검사했다. 형식 15가 8개, 18이 13개다. 체크섬은 내용의 논리적 일관성을 보장하지 않는다. 이 형식별 수는 앞선 실험, 정규 시험의 임시 파일, 사용자 슬롯을 포함하지 않는다.
- 아래 명령은 현재 워크스페이스 루트에서 Unity 실행 없이 증거를 다시 읽는다. `--check`는 고정된 검수 입력의 일치 여부를 확인한다. `verify.py`의 종료 코드는 0이면 검증 대상 전부 정상, **1이면 증거가 일치하고 시험 실패가 남음**, 2이면 증거 오류다. 현재 예상 결과는 **1**이다. [검수 지문 목록](../../TestResults/SessionARecheck/recheck.sha256)은 검수 코드와 보고서, 실행 자료를 고정한다. 자체 파일과 임시 캐시는 제외했다.

```powershell
python -B -X utf8 QualityAudit/Recheck/check.py --check
python -B -X utf8 QualityAudit/Recheck/verify.py
```

- 재현에 쓴 명령은 예를 들어 `python -B -X utf8 QualityAudit/Recheck/check.py ProfileWorld profileworld01`, `python -B -X utf8 QualityAudit/Recheck/scene.py clipbefore03`이다. 기존 실행 이름은 덮어쓸 수 없다. 이 실행기는 당시 입력 지문에 고정돼 있어 수정 후 그대로 돌리는 용도가 아니다. 새 실행은 검수 입력과 출력 인덱스를 분리해 이전 증거를 보존해야 한다. 재실행 시 쓴 옵션은 실행 폴더의 `options.txt`와 장면 로그가 정본이다.
