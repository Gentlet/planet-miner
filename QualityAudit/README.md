# PlanetMiner 종합 품질 검수 / 세션 A

2026-12-26 KST / `Gentlet/planetminer-quality-audit` / `8df579a3b4300d3c464fb17eb9d41cac4adb6f87`

## 현재 소스에서 읽는 방법

이 페이지의 수치와 판정은 최초 조사 당시의 기록이다. 이후 변경과 검증은 [rev15 이후 후속 점검](Post15.md)에 분리했다. 아래 보고서의 `TestResults/` 링크는 Git에서 제외한 이 PC의 로컬 증거다. 저장소만 받은 환경에서는 열리지 않는다. 과거 줄 번호도 당시 소스에 해당한다.

main에 합칠 때 저장 형식 번호와 일부 구현이 달라졌다. 이 폴더의 기록에서 완공/정거장 반출 작업을 담는 **형식(PMSV) 18은 현재 19**다. 현재 18은 확장팩 목표가 사용한다. 합치기 전에 만든 개발용 18 저장은 읽을 수 없다. 거부한 저장의 사유 표시는 main의 슬롯별 구현을 쓰므로 `ModSelectionTests.InvalidWorldData_...`와 `OverwritePrompt_...`는 `RejectedWorldProtectsTheSelectedFileUntilItChanges`로 대체됐다. 임시 원본 복구는 슬롯 세 개에 각각 적용한다. 현재 동작은 [저장과 불러오기](../Docs/Systems/SaveLoad.md)를 기준으로 한다.

- **현재도 쓰는 진단** / [이관 대기 비용](Resolution/Diagnostics/BlockedRelocation.cs)과 [기본 설비 역할 변경](Diagnostics/FluidRoleChange.cs)은 격리 World를 사용한다. 저장소 루트에서 연결된 이 프로젝트 Editor에 `unity command script run --project-path . -- --file QualityAudit/Resolution/Diagnostics/BlockedRelocation.cs`를 실행한다. 유체 대조에는 파일 인자만 `QualityAudit/Diagnostics/FluidRoleChange.cs`로 바꾼다. 정규 컴파일과 필터 실행에는 [프로젝트 검증 절차](../Docs/Development/Verification.md)를 따른다.
- **당시 실행 도구** / `run.py`, `run_recipe_play.py`, `Recheck/check.py`, `Recheck/scene.py`, `Resolution/run.py`, `Resolution/snapshot.py`는 스크립트 위치에서 저장소를 찾는다. 저장소 루트에서 실행한다. 장면 배치 실행은 `UNITY_EDITOR_PATH`에 6000.6.8f1 Editor 실행 파일을 지정한다. EditMode 실행은 PATH의 Unity CLI를 사용한다. 각 도구의 기준 커밋/브랜치/지문/로컬 증거 조건은 그대로 적용된다. 일부 실행기는 임시 테스트를 Assets에 설치하므로 현재 회귀 검증에는 사용하지 않는다.
- **기록 전용** / 각 `Probes/`와 `Resolution/Diagnostics/`의 기존 `SelectionButtonTrace.cs`, `SlotPublicationExperiment.cs`, `RejectedOverwriteMenu.cs`는 당시 조건을 사용한 일회성 시험이다. 상시 테스트는 `Assets/Editor/Tests`에 있다. `inventory.py`, `evidence.py`는 이전 보고서를 다시 작성하므로 새 버전에 실행하지 않는다. `verify_repairs.py`, `Recheck/verify.py`, `Resolution/verify_resolution.py`도 각 시점의 기록 전용이다. 장면 증거를 검사할 때는 당시 기록의 Editor 경로를 `UNITY_EDITOR_PATH`에 지정한다. rev15 이후 소스나 옮긴 증거에서 과거 지문/절대 경로 검사가 실패할 수 있다. 지문을 새로 봉인하지 않는다.

## 최초 조사 결과

**우선 조치가 필요한 두 문제는 의도하지 않은 철거 요청과 제작 재료 손실이다.** Shift를 놓는 타이밍과 우클릭을 놓은 뒤 포인터 이동이 요청 종류와 범위를 바꿨다. 동일한 레시피 붙여넣기는 이미 재료를 소비한 주기를 초기화했다. 전자는 요청 생성까지, 후자는 실제 제작 상태와 재고 변화까지 확인했다. 게임 로직은 수정하지 않았다.

|구분|결과|
|---|---|
|소스와 등록|Assets/Scripts의 C# 417개, 구체 시스템/그룹/ECB 134개. Game World 131개, 별도 베이킹 3개. 프로젝트 내부에서 대조 가능한 before/after 79건과 부모/순서 등급 차이 0건. 외부 참조 4건 제외|
|컴파일과 기존 시험|Unity 6000.6.8f1 Editor 컴파일 성공. 중복 제거 CS0618 25곳. 전체 기존 EditMode 89개 fixture에서 1,606/1,606 통과|
|신규 시험|중복 제외 EditMode 28건 중 16건 통과, 12건 실패. 10개 주제로 정리했다. 의도적 비정상 데이터, 정책 제안과 합성 조건을 포함한다.|
|장면 Play|V2 Test Scene에서 시작/정지/저장/타이틀/이어하기/120틱 통과. 첫 회 Editor 검색 예외로 실패한 기록도 보존했다. 물리 입력과 실제 프로필은 제외했다.|
|장기/복원|100기 운송 2,000틱 두 번 모두 철 1,800개 유지. 운반 중 복원 후 완공/취소에서 철 29/30, 드론 각 10. 8개 세션의 동일 슬롯 저장과 재확인, 잠금 충돌, 절단 파일 대조 통과|
|남은 위험|Editor 종료 시 preview scene과 할당 경고. 원인 미확정. Player 빌드/실행, 실제 대형 혼합 공장, 장시간 실사용과 하드웨어 프레임 비용은 미검증|

**공용 경로 예외**  초기 두 실행에서 Unity 성능 패키지가 별도로 `%USERPROFILE%\AppData\LocalLow\<회사 이름>\planet miner\TestResults.xml`에도 결과를 썼다. 이전 테스트 보고서가 있었는지는 알 수 없다. 추가 접근이나 복구를 하지 않았다. 이후 독립 출력 옵션을 적용하고 로그를 확인했다. 게임 슬롯/모드/조작 설정은 격리했다. Unity가 자동 변경한 URP 에셋과 생성한 솔루션은 지문 대조 후 실행 전 상태로 정리했다. [과정과 한계](Verification.md)에 근거를 남겼다.

## 읽는 순서

1. [문제별 원인, 재현과 권장 조치](Findings.md)에서 A01~A10의 코드 위치, 대조군, 시험 한계와 주의점을 확인한다.
2. [영역별 범위와 미확인 경로](Coverage.md)에서 페이즈/Writer/Reader/Job/ECB, 성능과 유지보수 후보 R1~R10, 종료 경고 M1과 기각 근거를 확인한다.
3. [시스템별 원장](Systems.md)은 실제 등록 순서와 소스 위치, 부모, 명시적 접근 후보, 기존 시험의 직접 언급을 연결한다.
4. [검증 조건과 실행 기록](Verification.md) 및 [전체 집계와 개별 케이스](Cases.md)는 기존 시험, 새로운 시험, 실패 원문 위치, 시간 분포와 미검증 범위를 구분한다.

## 우선순위와 판단이 필요한 규칙

|순서|판정 / 영향|권장 방향과 결정 사항|
|---|---|---|
|1|P1 A01 / 복사가 철거 요청으로 바뀜, Release 뒤 영역 확대|이벤트별 시점과 좌표를 보존한다. UI 차단과 같은 갱신의 다음 제스처까지 회귀 검사한다.|
|2|P1 A02 / 동일 설정으로 이미 지불한 제작 주기 소실|붙여넣기는 동일값이면 주기를 보존하는 방향을 권한다. 명시적 재적용의 기존 보류 규칙과 폐기 정책은 구분한다.|
|3|P2 A06a/b / 기능 조합에 따라 이관 미출발 또는 충전 대기|팩에서 허용할 기능 조합, 전용 수납/완충 필수 여부를 정하고 예약/실행 자격을 통일한다. 출고 후 취소가 더 까다로운 A06b부터 점검한다.|
|4|P2 A08/A09 / 의미가 잘못된 유체나 정거장 예약을 후보가 수용|지원 스키마에서 필수인 원본과 참조를 진단 옵션과 무관하게 검사한다. 정상 저장에서 저절로 발생한 손상은 확인되지 않았다.|
|5|P2 A04 / 자동 설정을 기다리는 완공 틱에 저장 거부|자동 설정도 저장할지, 재시도 안내를 줄지 결정한다. 정지 중 틱 추가나 설정 유실을 피한다.|
|6|P2 A03/A05 / 고정 버튼 충돌과 불필요한 재확인|고정 버튼을 예약할지 경고할지, 제외된 이동 물품도 확인 대상으로 볼지 정한다.|
|7|P2 A07 / 수납 드론 이전 뒤 타 망 회수가 정체될 수 있음|철거 하위 회수의 망 예외 여부를 정한다. 같은 망 회수가 필수면 사전 안내와 취소 경로를 제공한다.|
|8|P3 A10 / 같은 파일의 복원 실패 뒤 이어하기 가능|의도된 재시도와 지속적인 내용 오류를 안내에서 구분한다.|
|병행|M1과 R1~R10|World 수명 별 할당 추적, 전력/정거장 쌍 탐색, 매 틱 유체망 자료 준비를 우선 프로파일링한다. 측정 전 동작 변경이나 Job 동기화 제거는 피한다.|

## 문서와 구현을 대조한 결과

|현재 문서|판단과 보완할 내용|
|---|---|
|[월드 입력](../Docs/UI/WorldInput.md) 15,21–23|A01은 Shift 역할과 Release 시점이 합쳐진 갱신에서 구현상 깨진다. A03의 고정 버튼 충돌과 A05의 제외 대상 이동은 정책이 불분명하다.|
|[생산](../Docs/Systems/Production.md) 24–26|실제 변경 시 진행 초기화만 읽으면 동일 설정 손실을 예측하기 어렵다. 직접 재적용 테스트와 설정 붙여넣기의 의도를 함께 명시할 필요가 있다.|
|[저장](../Docs/Systems/SaveLoad.md) 5–10,32–40|A04의 자동 설정 보류로 인한 일시 거부, A08의 유체 레코드 필수 조건이 빠져 있다. A09의 정거장 예약 검사는 진단을 끈 후보에서 문서만큼 보장되지 않았다. A10은 파일 읽기와 후보 거부를 따로 표시할지의 문제다. 기존 검증 범위 절에서 ContentSaveCompatibilityTests가 메뉴 전환까지 확인하지 않는다는 설명은 정확하다.|
|[드론 철거](../Docs/Drones/Demolition.md) 11,16–19|수납 용량과 일반 보관/충전 자격의 차이, 망 간 상위 철거와 하위 회수 경계를 구체화해야 한다. 기존 일반 운송 망 필터를 임의로 확대하지 않았다.|
|[ECS 데이터](../Docs/Architecture/EcsData.md) / [실행 경계](../Docs/Architecture/Simulation.md)|공개와 재판단을 구분하는 구조가 기본 정렬과 일치한다. PowerGridConnectionIndex의 수명 소유자는 문서대로 존재하나 직접 게임 소비자는 확인되지 않았다. 모든 Job의 무경합을 보장한다는 결론은 내리지 않았다.|
|[검증 방법](../Docs/Development/Verification.md) 16,36–38|베이크/임시 모드 격리와 별개로 배치 실행의 성능 패키지 보조 출력 경로도 명시할 필요가 있다.|

## 독립 검수와 판정 절차

기준 트리는 [검증 기록](Verification.md)에 고정했다. 주 검수자가 명령 실행, 재현 코드와 문서 작성을 맡았다. 다른 검수자는 같은 워크스페이스의 실제 원본을 읽었다. 환경 동시 한도 때문에 최대 세 명씩 나누었다.

|회차|역할과 실행 범위|교차 확인 또는 한계|
|---|---|---|
|A1|save_restore_review, reservation_review, boundary_review / Sol 6.2 high. 로드 초기화, 예약과 적용, 도메인 경계|문서/코드 추적 후 대표가 격리 World와 직접 경로에서 확인했다.|
|A2|synchronization_review / Sol 6.2 high, outsider_ui_review / Luna 6 high, code_quality_review / Terra 6.1 high|공유 인덱스와 수명, 입력 생산자/소비자, 가독성과 방어 로직을 별도로 검토했다.|
|A3|기존 설계를 전제하지 않은 독립 outsider, boundary_review와 UI 재검토|외부 개발자 관점에서 입력 순서/대상 이동과 복사 손실을 재검토했다. 수집기 회전은 반례 검토 뒤 기각했다. outsider는 기본 모델로 실행했으며 별도 effort 고정 기록은 없다.|
|A4/A8|workflow_reuse 역할 대체 검수 / 요청 사양 Sol 6.2 medium|기존 Verify-Unity와 중복되는 기능을 피하고 독립 도구에 실행별 폴더, 지문과 정리 검사를 반영했다. probe3/flow2/slot2/cargo1에서 사용하고 결과를 재검토했다.|
|A5~A7|documentation_contract_review, reservation_review, synchronization_review, save_restore_review / Sol 6.2 high|증거 버전, A06 취소 가능 시점, A07 망 합성 조건, A08의 내부 선택 기록, A10 재시도 의도, M1 할당 스택, 순서와 케이스 수를 다시 확인했다.|

**프로필 재현 한계**  이 워크스페이스에는 `.codex/agents/*.toml`과 `.claude/agents/*.md`가 없었다. [검수 절차](../Docs/Development/CodeReviewWorkflow.md)의 역할 범위로 독립 실행을 배정했다. 프로젝트 로컬 프로필 원문 일치 검증 및 별도 Claude Code 검수는 미완료다. 다른 작업 폴더에서 프로필을 가져오지 않았다. 가독성은 문서의 Terra 대체 경로를 사용했다. 검수자 의견과 실험이 다를 때는 동작을 실제로 관측한 범위로 주장을 좁혔다.

## 최종 범위 재점검

- 신규 시험의 실패 12건은 A01 두 경로, A06 두 조합, 그 밖의 8개 주제 각 한 건이다. 동일 시험의 재실행, 하네스 오류, 종료 경고를 중복 합산하지 않았다.
- 기본 등록/순서, 입력 프레임, 건설/취소/완공, 물류/보존, 망 경합, 실제 저장 왕복과 장면 전환을 서로 다른 증거로 확인했다. UI의 수동 조작/렌더링, 모든 팩 조합, 배포 환경, 수 시간 누적은 여전히 공백이다.
- 후속 실험은 실제 배치한 팩 정거장과 주 시설이 함께 있는 이관/취소, 비진단 후보 검사, 장면 로드 취소 단계별 메모리, 대규모 혼합 공장 Player 추적 순서를 권한다. 공용 사용자 경로를 배포 실행과 분리할 수 있어야 한다.
- 원본 작업 폴더/다른 워크스페이스/기존 문서/기존 테스트를 수정하지 않았다. 신규 보고서/검증 도구/시험만 `QualityAudit`에 두고 실행 원본은 `TestResults\SessionA`와 `Logs\Task920`에 유지했다. 커밋, 병합, 푸시, 외부 게시를 하지 않았다.
