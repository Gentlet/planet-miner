# 세션 A / 11건 수정 후 검증 원장

[항목별 수정과 판정](README.md) / [직전 독립 재검수](../Recheck/README.md) / [이전 검증 경계](../Recheck/Evidence.md)

## 1. 비교 기준과 보호한 데이터

검증한 루트는 `<저장소 루트>`이고 브랜치는 `Gentlet/planetminer-quality-audit`다. HEAD와 로컬 main은 `8df579a3b4300d3c464fb17eb9d41cac4adb6f87`이다. [수정 직전 목록](../../TestResults/SessionARecheck/scope.txt)과 [이미 존재하던 변경](../../TestResults/SessionAResolution/before.patch)을 기준으로 경로별 Git blob을 비교했다. 이전 수정 47파일은 작업 폴더를 되감지 않고 메모리에서 원래 내용을 재구성했다.

[rev15 입력](../../TestResults/SessionAResolution/rev15/input.txt)의 SHA-256은 `d87f487f19e73d60cf508f30c125b71a9b46c42067c134311e037bff67779d21`다. [차이 37파일](../../TestResults/SessionAResolution/rev15/delta.txt)과 [이번 패치](../../TestResults/SessionAResolution/rev15/changes.patch)의 범위는 직전 독립 검수 기준이다. 패치 SHA-256은 `ab58c5f8e9db6c1609fa745f2b87ada86d8578b678472f21dd4407311f20f16b`다. 599개는 선정한 소스/시험/문서의 지문 수다. 전체 Unity 프로젝트 파일 수를 뜻하지 않는다. HEAD 대비 누적 57개 추적 파일의 변경은 런타임 46개와 테스트 관련 11개로 모두 C#이다. 직전 검수본에서 삭제된 시험 코드 세 줄은 `StartRelocation` 접근 범위와 `ReadFluidNetwork`에서 공통 토폴로지 조회를 분리한 변경이다. 기존 단언은 삭제하지 않았다. 신규 검증 도구와 보고서는 이 수에 포함되지 않는다.

- Unity 6000.6.8f1의 전용 Editor에 이 루트의 절대 경로를 지정해 한 번에 하나만 실행했다. 자식 프로세스의 실행별 `TEMP`, `TMP`, `SESSION_A_RESULTS`를 작업 폴더 안으로 지정했다. 설치된 모드나 실제 저장 슬롯, 사용자 설정으로 검증하지 않았다. 사용자 제공 원본이나 다른 워크스페이스에 검증 데이터를 복사하지 않았다.
- [격리 실행 도구](run.py)는 워크스페이스/버전/실행 충돌과 임시 파일 이름을 검사한다. 독립 시험은 그 회차에만 테스트 어셈블리에 넣고 종료 뒤 직접 넣은 내용과 자동 생성한 기본 메타데이터를 확인한 다음 제거했다. 대상/독립/장면 실행의 주 장면, SubScene, 예제 팩 매니페스트와 렌더링 설정 에셋은 [실행 전](../../TestResults/SessionAResolution/edge21/before.sha256)과 [실행 후](../../TestResults/SessionAResolution/edge21/after.sha256) 지문을 대조했다. 전체 실행에는 독립 시험을 주입하지 않았다.
- 전체 EditMode에서는 [기존 부하 시험](../../Assets/Editor/Tests/DroneFullPipelineTests.cs#L102)이 고정한 네 JSON 파일을 쓴다. 원래 [최초 증거 목록](../../TestResults/SessionA/evidence-index.sha256)과 일치한 파일만 보관하고, 회차별 실행 구간과 형식을 검사해 새 결과를 별도 채집했다. 복구 직전 채집본을 다시 대조하고 원래 파일의 바이트를 복구했다. 결과 내용이 같은 `load-progress.json`도 실행 중 생성됐는지 시각으로 검사했다. 파일 시각 자체는 보존을 보장하지 않는다.
- [검증기](verify_resolution.py)는 최초 감사 117건, 직전 독립 검수 383건, 첫 수정의 원본 258파일과 당시 C# 47파일의 재구성 지문을 대조한다. 이전 보고서가 가리키는 줄 번호와 실패 결과는 당시 소스에 관한 기록이다. 이전 보고서, 기존 프로젝트 문서, 테스트 기대값, 에셋과 설정을 수정하지 않았다.

## 2. 어떤 실행이 무엇을 증명하는가

실행명은 `TestResults/SessionAResolution/<실행명>/` 아래 폴더와 같다. EditMode의 `results.xml`과 `cli.txt`, `exit.txt`가 시험 수와 종료 상태의 근거다. 저장 장면 Play는 `clipboard.txt`, `play.txt`, `success` 및 종료 상태를 함께 판정한다. `editor.log`에 남은 종료 진단은 합격 건수와 분리했다.

|최종 회차|실행과 판정|
|---|---|
|[focus11](../../TestResults/SessionAResolution/focus11/results.xml)|[런타임](../../TestResults/SessionAResolution/focus11/editor.log#L301)과 [Editor](../../TestResults/SessionAResolution/focus11/editor.log#L344) C# 컴파일 후 [빌드 성공](../../TestResults/SessionAResolution/focus11/editor.log#L398). 대상 407건 모두 통과. 두 전체 결과에서 같은 필터로 추린 407건과 일치했고 이번에 추가한 42건도 모두 포함한다.|
|[full08](../../TestResults/SessionAResolution/full08/results.xml) / [full09](../../TestResults/SessionAResolution/full09/results.xml)|전체 EditMode 각 1,711건 전부 통과. [full08](../../TestResults/SessionAResolution/full08/editor.log#L312)에서는 Editor 어셈블리만 다시 컴파일했고 [full09](../../TestResults/SessionAResolution/full09/editor.log#L292)에서는 ILPP 설정만 갱신했다. [수정 직전 1,669건](../../TestResults/SessionARecheck/full04/results.xml)의 전체 이름, 상태와 각각의 출현 횟수를 대조했다. 같은 표시 이름의 중복을 지우지 않았다. 상시 회귀 시험은 42건 늘었다.|
|[probes07](../../TestResults/SessionAResolution/probes07/results.xml) / [fixtures06](../../TestResults/SessionAResolution/fixtures06/results.xml)|원래 재현기 14파일을 바이트 단위로 비교했다. 슬롯 경로를 재사용하는 두 묶음을 따로 실행했다. 56/62, 12/12다. 합계 68/74이고 CLI는 각각 8, 0이다. [실패 6건](README.md#원래-독립-시험의-실패-6건)은 자동 합격으로 바꾸지 않았다.|
|[edge21](../../TestResults/SessionAResolution/edge21/results.xml)|추가 독립 시험 124/124. 이전 42건, 준비 표식과 명부 12건, 명부 소유와 실행 확정 15건, 출고 재고와 정박 7건, 복원한 출발 요청과 충전 14건, 극단 좌표와 대조 2건, 요청 분류와 철거 표식 및 화물 24건, 취소/삭제된 작업과 배정 8건이다.|
|[scale06](../../TestResults/SessionAResolution/scale06/results.xml) / [history05](../../TestResults/SessionAResolution/history05/results.xml)|같은 추가 시험의 5건을 별도 반복했다. 거절된 파일 A와 B를 번갈아 표시하는 절차를 격리 슬롯 32개에서 반복해 32건 통과했다. 이 수를 124건에 추가 합산하지 않는다.|
|[selection01](../../TestResults/SessionAResolution/selection01/results.xml)|별도 입력 진단 3/3. 실제 선택 함수의 조합 검산 1건과 카메라/가상 마우스/UI 동작 2건이다. 독립 시험 124건 및 전체 실행과 합산하지 않는다. 이 실행의 종료 로그에는 미종료 preview scene 문구가 없었다.|
|저장 장면 / Player|V2 Test Scene Play 3회. 결과와 입력 방식은 아래에 기록했다. Player 빌드와 실행은 하지 않았다.|

[대상 필터](../../TestResults/SessionAResolution/focus11/options.txt)의 14개 이름에 모두 일치하는 시험이 있다. 앞서 `focus07`에서 파일명을 썼던 자리에 `DroneStationLifecycleTests`를 넣어 26건을 포함했다. `DroneStationRelocationReplanTests.cs`의 [DroneStationDemolitionTests](../../Assets/Editor/Tests/DroneStationRelocationReplanTests.cs#L13)와 [DroneStationWorldTests](../../Assets/Editor/Tests/DroneStationRelocationReplanTests.cs#L521)는 실제 클래스명 필터로 실행했다.

### 전체 실행과 분리한 독립 시험

|계약|정상/반례와 관찰 지점|
|---|---|
|복사/선택|[입력 순서](Probes/S11Pointer.cs)와 [제작 진행](Probes/S11PaidCopy.cs)에서 복사 실패와 명시 해제, 두 버튼의 순서, 드래그와 독립 선택을 대조한다.|
|드론|[이관 장기 추적](Probes/S11RelayTrace.cs), [재배정](Probes/S11Retarget.cs), [계속 바뀌는 경로와 덮어쓰기 동의](Probes/S11Integrity.cs), [후보 조회](Probes/S11NetworkScale.cs)를 사용한다. 같은 틱 배정의 실제 소유자, 예약, 화물과 입고량을 대조한다.|
|캡처/복원|[출고](Probes/S11Departures.cs), [정박과 결과](Probes/S11Receipts.cs), [정거장 소실](Probes/S11DockLoss.cs), [준비 상태](Probes/S11Preparation.cs), [소유와 확정](Probes/S11PreparationOwner.cs), [출고 원본](Probes/S11StationOrigin.cs), [복원한 요청과 충전](Probes/S11Pending.cs), [좌표와 정박 거절](Probes/S11Precision.cs)을 사용한다. 비정상 후보의 일부 시험은 별도 진단 시스템을 끄고 제품 복원 검사가 단독으로 중단하는지 확인한다. 정해진 정상 대조군에는 원래 검증을 유지한다.|
|요청과 기체의 소유권|[일반/자동/이관](Probes/S11Classification.cs), [빈 표식](Probes/S11OrphanMarkers.cs), [기체의 화물](Probes/S11RelocationCargo.cs), [종료 작업](Probes/S11EndedOwner.cs), [활성 배정](Probes/S11Assignment.cs)에서 정상 상태와 모순된 상태를 파일로 저장하고 후보를 검사한다. 직접 요청의 실행 결과도 별도로 확인한다.|
|덮어쓰기|[거부 이력](Probes/S11RejectionHistory.cs)과 [파일 접근](Probes/S11SlotAccess.cs)에서 파일별 표시, 쓰기 동의, 취소, 동시 쓰기 잠금과 읽기 중 교체 실패를 대조한다.|

## 3. 중간 실패와 반박

모든 수치는 그 버전에서 실행한 시험의 통과 수/전체 수다. 같은 시험의 반복이나 이전 단계 결과를 최종 전체 실행 건수에 더하지 않는다. 중간에 바뀐 추가 시험은 회차별 `.cs.txt`와 결과 XML로 구분한다.

|버전|근거|관찰과 조치|
|---|---|---|
|rev01 / rev02|[첫 변경](../../TestResults/SessionAResolution/rev01/delta.txt), [focus01](../../TestResults/SessionAResolution/focus01/results.xml) 257/258|새로 작성한 메뉴 시험이 확인창 취소와 같은 프레임에 저장을 다시 눌렀다. [입력 차단을 지나는 한 프레임](../../Assets/Editor/Tests/ModSelectionTests.cs#L422)을 재현했다. 원래 단언은 유지했다. 첫 회차는 변경된 53파일 지문이 rev02와 일치하며 599개 전체의 실행 직전/직후 기록은 없다.|
|rev02|[probes01](../../TestResults/SessionAResolution/probes01/results.xml) 56/62, [fixtures01](../../TestResults/SessionAResolution/fixtures01/results.xml) 12/12|앞선 독립 검수의 실패 30건 중 6건이 남았다. 남은 6건은 이후에도 이름과 실패 조건을 대조했다.|
|rev02 → rev03|[edge01](../../TestResults/SessionAResolution/edge01/results.xml) 1/4, [edge02](../../TestResults/SessionAResolution/edge02/results.xml) 3/6, [edge03](../../TestResults/SessionAResolution/edge03/results.xml) 3/7 → [edge04](../../TestResults/SessionAResolution/edge04/results.xml) 7/7|초기 시험의 시작 게이트를 해제하고 실제 완료 틱을 확인했다. 작업자가 없는 이동 상태의 미해소 예약, 창고 필터 교대 시 고정 후보 미배정, B 교체에 동의한 사이 예전 A를 덮어쓰는 경로, 거절 이력 A/B 중 A를 잃는 경로를 구분해 수정했다.|
|rev03|[full01](../../TestResults/SessionAResolution/full01/results.xml) 1,693/1,693, [edge05](../../TestResults/SessionAResolution/edge05/results.xml) 8/16|전체 통과 뒤에도 일반칸/범위 밖/중복 출고와 출고 성공을 실패로 바꾼 파일, 적재 후 재배정 정체, 좌버튼 선행 겹침, 실패한 복사본 재사용을 발견했다. 나머지 1건은 시험 좌표 문제였다.|
|rev04|[edge06](../../TestResults/SessionAResolution/edge06/results.xml) 22/23, [edge07](../../TestResults/SessionAResolution/edge07/results.xml) 7/9, [edge08](../../TestResults/SessionAResolution/edge08/results.xml) 4/7|시뮬레이션의 정수 셀 중심에 0.5를 더한 시험 좌표가 (8,3)을 (9,4)로 골랐다. 좌표 입력을 수정하고 셀 단언과 다음 갱신에서 명시 해제하는 대조를 유지했다. 정박/활성화 결과 오표기, 정박 기체의 이동 중 표시 오류가 남았다. 복원 후 다음 틱의 직접 검증 실패와 실제 저장 시도는 구별했다.|
|rev04|[focus02](../../TestResults/SessionAResolution/focus02/results.xml) 367/367, [probes02](../../TestResults/SessionAResolution/probes02/results.xml) 56/62, [clipbefore01](../../TestResults/SessionAResolution/clipbefore01/clipboard.txt) 통과|정상 대조, 원문 실패와 저장 장면의 선소비 진행을 다시 확인했다.|
|rev05|[edge09](../../TestResults/SessionAResolution/edge09/results.xml) 31/32, [edge10](../../TestResults/SessionAResolution/edge10/results.xml) 8/8, [edge11](../../TestResults/SessionAResolution/edge11/results.xml) 16/19|IO 오류는 아래에 별도 기록했다. 출발 전 정박 기체에 출발 완료 표시나 출고 칸이 있으면 취소 후 주 시설로 옮겨졌다. 비활성 요청은 480틱 뒤에도 예약이 2건 남았다.|
|rev06 → rev07|[edge12](../../TestResults/SessionAResolution/edge12/results.xml) 40/40, [scale01](../../TestResults/SessionAResolution/scale01/results.xml) 5/5 → [edge13](../../TestResults/SessionAResolution/edge13/results.xml) 42/42, [scale02](../../TestResults/SessionAResolution/scale02/results.xml) 5/5|출고 대조, 잠금에 따른 IO 오류, 전달 중인 화물의 재탐색을 확인했다. 빈 망 합집합과 직전 망의 정렬 결과를 해당 호출에서 재사용했다.|
|rev07|[focus03](../../TestResults/SessionAResolution/focus03/results.xml) 368/368, [full02](../../TestResults/SessionAResolution/full02/results.xml) 및 [full03](../../TestResults/SessionAResolution/full03/results.xml) 각 1,697/1,697|원문 56/62와 12/12가 유지됐다. 완공 직후 두 번과 첫 명령 이후 한 번의 장면 검증이 통과했다.|
|rev08 / rev09|[focus04](../../TestResults/SessionAResolution/focus04/results.xml) 368/368, [full04](../../TestResults/SessionAResolution/full04/results.xml) 1,697/1,697, [focus05](../../TestResults/SessionAResolution/focus05/results.xml) 368/368, [edge14](../../TestResults/SessionAResolution/edge14/results.xml) 42/42|rev08은 테스트에서 관리 컴포넌트 API를 직접 한 번 더 쓰던 부분을 [기존 도우미](../../Assets/Editor/Tests/TestSupport/BakedV2WorldTestUtility.cs#L153)와 공유했다. rev09는 드론 세 파일의 주석만 달라졌다. 명부, 철거에 딸린 반출, 공유 캐시 해제 주체를 명시했다. 주석 변경만 거꾸로 적용한 메모리상의 소스 지문이 rev08과 같았다.|
|rev09|[preparation01](../../TestResults/SessionAResolution/preparation01/results.xml) 5/12, [owner01](../../TestResults/SessionAResolution/owner01/results.xml) 6/12, [owner02](../../TestResults/SessionAResolution/owner02/results.xml) 7/15|외부 검수의 추가 지적을 수용했다. 수납 성공 보고와 철거 준비 표식의 모순, 완료 수 초과와 미달, 명부 제거 후 인덱스 읽기 예외를 재현했다. owner01의 비활성 정거장은 활성 대상만 탐색한 시험 오류였다. 비활성 포함 조회로 바꾸고 좌표와 실제 비활성 여부를 단언했다.|
|rev10|[focus06](../../TestResults/SessionAResolution/focus06/results.xml) 371/371, [edge15](../../TestResults/SessionAResolution/edge15/results.xml) 69/69|준비 진행량, 양방향 소유와 실행 확정을 검사했다. preparation01과 owner02의 실패 7+8건을 같은 시험으로 다시 실행해 통과했다. 명부 자체가 없을 때 잔여 예약이 이미 거절하는 경우도 대조했다.|
|rev10|[origin01](../../TestResults/SessionAResolution/origin01/results.xml) 1/7, [origin02](../../TestResults/SessionAResolution/origin02/results.xml) 3/7, [origin03](../../TestResults/SessionAResolution/origin03/results.xml) 3/7, [origin04](../../TestResults/SessionAResolution/origin04/results.xml) 5/7|원본의 유휴 정박과 명부 밖 재고를 추가로 재현했다. 대조군의 종점만 비교한 초기 판정 오류는 아래와 같다. 480틱 뒤 재고 1기 또는 정박 1기가 남는 두 실패를 분리했다.|
|rev11|[edge16](../../TestResults/SessionAResolution/edge16/results.xml) 76/76|[슬롯별 미출고 수와 정박 소유자](../../Assets/Scripts/Saving/GameDroneSaveValidation.cs#L524)를 대조했다. 준비 진행량 7건, 소유/확정 8건, 원본 2건은 각각 이전에 실패했던 시험 파일과 바이트가 같다. 정상 대조도 모두 통과했다.|
|rev11|[focus07](../../TestResults/SessionAResolution/focus07/results.xml) 372/372, [full05](../../TestResults/SessionAResolution/full05/results.xml) 및 [full06](../../TestResults/SessionAResolution/full06/results.xml) 각 1,701/1,701|[원문](../../TestResults/SessionAResolution/probes05/results.xml) 56/62와 [슬롯](../../TestResults/SessionAResolution/fixtures04/results.xml) 12/12가 유지됐다. 완공 직후 두 번과 첫 명령 이후 한 번의 장면 시험도 통과했다. 이후 미처리 요청을 복원한 상황을 별도 검증했다.|
|rev11 → rev12|[pending01](../../TestResults/SessionAResolution/pending01/results.xml) 3/9 → [pending02](../../TestResults/SessionAResolution/pending02/results.xml) 6/9, [focus08](../../TestResults/SessionAResolution/focus08/results.xml) 398/399|저장 문서에서 보존을 명시한 미처리 요청을 구성했다. 취소/경로 폐쇄 시 재고, 정박, 양쪽 모두에서 첫 틱에 출발했다. 같은 시험 파일로 재실행한 결과 1틱째의 출발은 사라졌다. 남은 세 실패와 새 상시 시험의 실패는 취소 후에도 정박을 유지한다는 가정에서 나왔다.|
|rev12|[pending03](../../TestResults/SessionAResolution/pending03/results.xml) 10/12, [pending04](../../TestResults/SessionAResolution/pending04/results.xml) 11/14, [pending05](../../TestResults/SessionAResolution/pending05/results.xml) 10/14|취소 뒤 2~3틱째 일반 자동 요청이 정박을 푸는 경우를 확인했다. 새 시험은 실제 요청 소유와 남은 이관 예약을 구분했다. 출발 전 기체의 단계만 충전으로 바꾸면 검사를 우회했고, 실제 비행 후 경유지에 미처리 요청이 있으면 잔량 5로 재출발했다.|
|rev13|[focus09](../../TestResults/SessionAResolution/focus09/results.xml) 400/400, [edge17](../../TestResults/SessionAResolution/edge17/results.xml) 90/90, [precision01](../../TestResults/SessionAResolution/precision01/results.xml) 1/2|pending05의 파일 그대로 14건이 통과했다. 정상 비행 후 원래 경유와 미처리 요청을 추가한 양쪽 모두 96틱째 완충 100으로 재출발했다. 추가로 극단 좌표에서 출발하지 않은 기체가 정박을 거절당하면 5/8/11/14틱에 드론 저장 검사가 거절하는 회귀를 발견했다.|
|rev14|[focus10](../../TestResults/SessionAResolution/focus10/results.xml) 400/400, [edge18](../../TestResults/SessionAResolution/edge18/results.xml) 92/92|실패가 공개됐고 실제로도 정박하지 않은 상태와 정박 성공/미처리를 구분했다. 앞선 14건과 동일한 좌표 시험 2건을 포함해 통과했다. 극단 좌표에서 정박 거절은 4회 재현됐다. 부분 그룹의 드론 검사와 실제 슬롯 복원을 구분했다.|
|rev14|[전체](../../TestResults/SessionAResolution/full07/results.xml) 1,704/1,704, [class01](../../TestResults/SessionAResolution/class01/results.xml) 3/9, [markers01](../../TestResults/SessionAResolution/markers01/results.xml) 2/8, [cargo01](../../TestResults/SessionAResolution/cargo01/results.xml) 3/7|원문 재현기 68/74와 저장 장면 3회가 유지됐다. 외부 재검수의 새 반례로 일반 요청이 이관 예약을 사용해 기체를 잃거나 다음 저장이 막히는 현상, 작업이 없는 철거 표식, 이관 기체의 화물/출처 잔류를 재현했다. 중복 표식은 소유권 모순까지만 확인했다.|
|rev15|[focus11](../../TestResults/SessionAResolution/focus11/results.xml) 407/407, [owners15](../../TestResults/SessionAResolution/owners15/results.xml) 24/24|세 시험의 소스 그대로 16건의 실패가 해소됐다. 일반 기체와 이관 기체의 배정, 철거 작업의 종료 시점을 추가로 대조했다.|
|rev15|[ended01](../../TestResults/SessionAResolution/ended01/results.xml) 3/5 → [ended02](../../TestResults/SessionAResolution/ended02/results.xml) 6/6, [assignment01](../../TestResults/SessionAResolution/assignment01/results.xml) 2/2|직접 작성한 대조에서 즉시 취소된 작업이 여전히 존재한다고 가정하고 읽다가 예외가 발생했다. 실제로는 명부 확정 전 취소한 작업은 삭제됐다. 명부 확정 전/후의 존재 여부를 명시하고 각 복원 상태와 다음 틱을 다시 확인했다. 기체와 일반 배정의 양방향 참조를 모두 일치시킨 반례도 실행했다.|

### 시험으로 분리한 의심

1. **정박 기체가 있던 원본이 남는 경우**  `origin01`은 480틱의 원본 유무만 보았다. `origin02`에서 정상 파일은 이미 이관 1/1, 남은 재고와 정박 0, 철거 인원 0/2였다. 보유 기체 1기가 반드시 배정된다는 시험 가정이 틀렸다. `origin03`에서 보유 1기를 확인한 후 두 번째 작업자를 공급했더니 499틱에 철거됐다. 그 시점의 예약 2건을 누수로 볼 수 없었다. `origin04`와 `edge16`에서 두 예약은 작업자가 지정된 환급 철 5개용으로 확인됐다. 515틱에 철 5개 입고와 예약 0을 확인했다. 최초 무인 빈 정거장 대조는 360틱에 원본이 남아 있어 그 대조에서는 복원과 예약 상태까지만 확인했다.
2. **귀환 기체가 사라진다는 의심**  일부 시스템만 구성한 시험에서 다른 수납처로 간 기체는 [0부터 매긴 로그](Probes/S11StationOrigin.cs#L205)의 `Tick 10` 또는 `Tick 11`에서 보관 1기 / 활성 0기였다. `Tick 12`에서 보관 0 / 활성 1로 바뀌었다. 각 반복에서 두 상태를 합친 수가 1임을 확인했다. 이전 작업의 기체가 취소 후 새 명부가 빈 원본에 돌아와 충전할 때도 [이관 검증](Probes/S11StationOrigin.cs)을 통과했다. 두 경우는 부분 그룹에서 검사했다. 같은 파일의 [나머지 다섯 조건](Probes/S11StationOrigin.cs#L78)에서는 격리한 슬롯 파일을 읽어 베이크된 World에서 복원 또는 거절을 확인했다.
3. **취소와 삭제 참조**  [이전 명부](Probes/S11EndedOwner.cs)를 확정하기 전에는 취소 틱에 작업이 삭제됐다. 명부가 이미 있으면 취소된 작업이 당시 남아 있었다. [종료 대조 6건](../../TestResults/SessionAResolution/ended02/results.xml)은 시작 전 취소, 명부 확정 후 취소, 새 철거 접수와 합성한 삭제 참조를 포함한다. 삭제 참조를 둔 비활성 정거장과 동일한 삭제 참조의 두 표식도 첫 틱에 정리됐다. 준비/실행이 모두 있는 이 합성 조합이 정상 조작에서 실제로 발생한다는 근거는 없다. 미정리 차단 가설은 이 범위에서 기각했다. [배정 대조](../../TestResults/SessionAResolution/assignment01/results.xml)는 실제 회수 작업의 활성 배정을 옮겨 기체와 배정의 양쪽 참조가 일치해도 이관 멤버가 맡으면 거절됨을 확인했다.
4. **같은 갱신 안의 UI 재누름**  [선택 진단](Diagnostics/SelectionButtonTrace.cs#L14)은 초기 좌우 버튼 상태 4개에 왼쪽, 오른쪽 또는 양쪽 변경을 1~8회 적용한다. 기본 39,360개 경로에서 좌클릭을 시작할 때마다 설정 키를 켠 경우와 끈 경우를 나눠 257,424개를 확인했다. [제품 함수](../../Assets/Scripts/Input/WorldInputFrame.cs#L97)의 역순 탐색을 독립적인 순방향 구간 판정과 대조해 선택 39,561개, 불일치 0개였다. 이 검산은 전이를 직접 주입해 UI 차단 전의 이벤트 생산자를 거치지 않는다. 별도 두 사례는 가상 마우스로 월드 클릭 해제 후 UI 이동과 UI 재누름을 대조했다. [입력 이력](../../Assets/Scripts/Input/WorldInputController.cs#L576), [이벤트 전달](../../Assets/Scripts/Input/WorldInputController.cs#L431) 및 [전이 필터](../../Assets/Scripts/Input/WorldInputController.cs#L464)를 기준 커밋 및 직전 소스와 비교했다. 같은 버튼을 UI에서 다시 누르면 앞선 완료 클릭까지 빠지는 동작은 이번 수정에서 생긴 회귀로 보지 않았다. 이전 버전에서 같은 가상 입력을 재실행한 것은 아니다.

### 파일 교체 오류와 확인창 검증

|근거|관측과 한계|
|---|---|
|[edge09](../../TestResults/SessionAResolution/edge09/results.xml), [edge19](../../TestResults/SessionAResolution/edge19/results.xml), [edge20](../../TestResults/SessionAResolution/edge20/results.xml)|[두 번째 파일 준비](Probes/S11RejectionHistory.cs#L51) 중 세 번 `IoError`였다. 덮어쓰기 확인창의 단언까지 도달하지 못했다. rev15의 두 실패 회차는 각각 **123/124**이며 같은 시험 하나만 실패했다. [edge21](../../TestResults/SessionAResolution/edge21/results.xml)에서 같은 소스와 같은 입력 599개로 재실행해 124/124였다. 반복 성공을 앞선 실패의 해소로 계산하지 않았다.|
|[반복 1](../../TestResults/SessionAResolution/history01/results.xml), [2](../../TestResults/SessionAResolution/history02/results.xml), [3](../../TestResults/SessionAResolution/history03/results.xml), [4](../../TestResults/SessionAResolution/history04/results.xml), [5](../../TestResults/SessionAResolution/history05/results.xml)|rev09, rev10, rev11, rev14, rev15에서 같은 시험의 NUnit 번호와 슬롯 위치를 나눠 각 32/32, 총 160건을 통과했다. 최종 코드만으로는 32/32다. 실행 시기에 따른 차이, 다른 시험의 영향, 운영체제나 외부 프로그램의 관여는 특정하지 못했다.|
|[별도 교체 진단](../../TestResults/SessionAResolution/io01/results.xml) 2/4|[제품 API와 단계별 대조](Diagnostics/SlotPublicationExperiment.cs)에서 `WriteAsync` 직접 교체는 512회 성공했다. 별도 진단은 제품의 잠금/읽기/임시 파일 검증을 호출하고 `File.Replace`를 직접 실행해 예외 단계를 기록했다. 정상 순번 243회 중 1회, 잘못된 순번 254회 중 1회가 이 단계에서 `IOException 0x80070497`로 실패했다. 실패한 묶음의 나머지 쓰기를 중단하고 다음 슬롯으로 옮겼다. 실패 당시 원본 식별값은 같고 임시 파일이 남았다. 의도한 읽기 잠금의 코드는 `0x80070020`으로 달랐다. 읽기 잠금과 해제 후 별도 저장은 총 62쌍을 확인했다.|
|[쓰기와 읽기 잠금](Probes/S11SlotAccess.cs)|쓰기 잠금은 임시 파일을 만들기 전에 실패했다. 읽기 핸들이 있는 경우에만 임시 파일이 남았다. 둘 모두 본 파일을 보존했다. 이후 다른 저장이 성공했을 때 기존 동의로 새 파일을 교체하지 않았다.|
|[menu01](../../TestResults/SessionAResolution/menu01/results.xml) 0/4 → [menu02](../../TestResults/SessionAResolution/menu02/results.xml) 4/4|[초기 진단](../../TestResults/SessionAResolution/menu01/RejectedOverwriteMenu.cs.txt)에서 일시정지 중 비활성인 HUD의 `save-game`을 눌러 네 건 모두 중단됐다. 새 [진단](Diagnostics/RejectedOverwriteMenu.cs)만 [일시정지 메뉴 버튼](../../Assets/Scripts/Input/GameSessionStartView.cs#L1422)으로 교체하고 오류 표시도 검사했다. 각 조건마다 파일 A와 B를 별도 슬롯에서 최초 저장했다. A와 B의 거부 후 A 복귀, 취소, 확인 중 B 교체와 새 동의, 쓰기 및 읽기 잠금 각각의 오류, 이후 동의 재요청, 일시정지/원본 유지와 성공 미게시를 확인했다. [읽기 잠금 임시 파일](../../TestResults/SessionAResolution/menu02/reader/session/Saves/slot-01.sav.tmp)은 새 게임을 저장하려다 게시하지 못한 별도 대조물이다.|

위 세 회차의 [처음](../../TestResults/SessionAResolution/edge09/history/Saves/slot-01.sav.tmp), [재발](../../TestResults/SessionAResolution/edge19/history/Saves/slot-01.sav.tmp), [반복](../../TestResults/SessionAResolution/edge20/history/Saves/slot-01.sav.tmp), 진단의 [정상 순번](../../TestResults/SessionAResolution/io01/steps-False/7/Saves/slot-01.sav.tmp), [잘못된 순번](../../TestResults/SessionAResolution/io01/steps-True/5/Saves/slot-01.sav.tmp) 임시 파일과 각 본 파일을 보존했다. 다섯 쌍은 모두 길이와 체크섬이 유효한 형식 15이며 압축을 푼 뒤 헤더의 저장 시각을 제외한 바이트가 일치했다. 일부는 의도적으로 배치 순번을 0으로 둔 파일이다. 컨테이너 검증으로 복원까지 보장할 수 없다. 세 묶음 시험의 정확한 예외 코드는 남지 않아 진단의 두 실패와 동일 원인인지 미확정이다.

[저장 계약](../../Docs/Systems/SaveLoad.md#L9)은 접근 오류 때 기존 파일을 보존하도록 한다. [제품 Writer](../../Assets/Scripts/Saving/GameSaveSlot.cs#L123)는 교체 성공 뒤에만 메타데이터를 바꾸며 [메뉴](../../Assets/Scripts/Input/GameSessionStartView.cs#L907)는 실패하면 저장 성공이나 종료를 게시하지 않는다. 신뢰한 파일을 외부에서 바꿨을 때 동의가 잘못 적용되지 않도록 자동 재시도를 추가하지 않았다. 추후 신뢰성 개선 시 최초 실패 지점과 오류 코드를 수집하고 잠금 유지, 본 파일 및 임시 파일의 동일성, 사용자가 동의한 대상이 여전히 일치하는지를 먼저 확인할 필요가 있다.

## 4. 장면과 성능의 증거 범위

### 저장 장면 Play

[장면 실행기](../Probes/SessionAPlay.cs#L90)는 `Assets/Scenes/V2 Test Scene.unity`를 열고 Play에 들어간다. 장면 파일은 저장하지 않는다. 활성화 전 메뉴에 테스트 슬롯과 빈 모드 폴더의 카탈로그를 연결하고 설정 로드 완료 상태로 시작했다. [입력 시험](../Recheck/Probes/SessionACScene.cs#L89)은 가상 키보드/마우스에 Shift와 오른쪽/왼쪽 누름 및 해제를 보낸다. 실제 UI를 화면 좌표로 조작하지 않았고, 창이 비활성인 경우 포커스 핸들러를 호출했다. 자재, 레시피와 광석은 시험이 준비했다. 실제 게임 시스템의 제작과 다음 틱 결과를 확인했다.

|회차|복사 시점|진행률 관측 → 다음 틱|저장과 복원|
|---|---|---:|---|
|[clipbefore08](../../TestResults/SessionAResolution/clipbefore08/clipboard.txt)|완공 직후, 첫 명령 전|0.060674 → 0.104845|[형식 15, 이어하기 후 120틱](../../TestResults/SessionAResolution/clipbefore08/play.txt)|
|[clipbefore09](../../TestResults/SessionAResolution/clipbefore09/clipboard.txt)|같은 조건 반복|0.059863 → 0.111082|[형식 15, 이어하기 후 120틱](../../TestResults/SessionAResolution/clipbefore09/play.txt)|
|[clipafter04](../../TestResults/SessionAResolution/clipafter04/clipboard.txt)|첫 Command 이후|0.068001 → 0.098886|[형식 15, 이어하기 후 120틱](../../TestResults/SessionAResolution/clipafter04/play.txt)|

세 번 모두 `13000001`을 복사하고 다음 틱에도 대상이 같은 레시피로 가동됐다. 시작 60틱에 일시정지한 뒤 저장, 타이틀, 이어하기를 거쳤다. 이 시점에는 첫 Command가 이미 끝나 있어 형식 15가 맞다. 첫 Command 대기 상태의 저장과 복원은 별도 형식 18 시험에서 확인했다. 완공 순간의 저장과 장면 시험의 저장 시점은 다르다.

### 전체 EditMode의 부하 시나리오

[기존 시험](../../Assets/Editor/Tests/DroneFullPipelineTests.cs#L51)에서 시스템 113개를 돌렸다. 각 행은 생성 1,000틱과 정리 1,000틱을 합친 결과다. 두 실행 모두 동시 활성 최고치 10/50/100기, 공급 4회 완료, 석탄 1/15/30개를 확인했다. 단언과 Editor의 대기 시간을 제외하고 Job과 틱별 검사 시간을 포함한다.

|회차|드론 / 초기 아이템|틱 중앙값 / P95 / 최대 ms|관리 메모리 전 → 후 MiB|Editor 할당 전 → 후 MiB|
|---|---:|---:|---:|---:|
|[full08](../../TestResults/SessionAResolution/full08/Task920/load-10.json)|10 / 200|2.4588 / 3.6264 / 7.7474|74.44 → 84.26|791.76 → 788.81|
|[full08](../../TestResults/SessionAResolution/full08/Task920/load-50.json)|50 / 1000|3.0902 / 7.4177 / 15.8903|84.47 → 73.69|791.76 → 788.83|
|[full08](../../TestResults/SessionAResolution/full08/Task920/load-100.json)|100 / 2000|3.9230 / 12.4113 / 29.2716|73.82 → 70.46|795.76 → 788.86|
|[full09](../../TestResults/SessionAResolution/full09/Task920/load-10.json)|10 / 200|2.3765 / 3.7755 / 29.6162|66.73 → 66.74|789.68 → 786.74|
|[full09](../../TestResults/SessionAResolution/full09/Task920/load-50.json)|50 / 1000|3.1350 / 7.4960 / 16.9296|66.93 → 80.89|789.69 → 786.76|
|[full09](../../TestResults/SessionAResolution/full09/Task920/load-100.json)|100 / 2000|4.0132 / 12.6370 / 38.6408|81.33 → 64.89|793.70 → 786.80|

이 시험은 P99, 프레임 전체 시간, 예산을 넘긴 프레임 수를 기록하지 않는다. 메모리는 각 실행 전후의 표본으로 최고치나 장기 증가율은 알 수 없다. 장면 Play나 Player의 성능을 대표하지도 않는다.

|회차|NUnit 구간 UTC|보관본 수정 UTC 시각 10 / 50 / 100 / 진행|전체 시험 초|
|---|---|---|---:|
|full08|2026-12-26 10:50:10Z / 10:52:25Z|10:50:43.273 / 10:50:53.976 / 10:51:08.806 / 10:51:08.170|134.84|
|full09|2026-12-26 10:53:14Z / 10:55:25Z|10:53:45.193 / 10:53:56.112 / 10:54:11.714 / 10:54:10.963|130.96|

|고정 파일|full08 지문|full09 지문|원본 및 복구 후 지문|
|---|---|---|---|
|load-10.json|0808a31996081c53|9323b006f91a1f80|ee3c1051e1cc41bd|
|load-50.json|041254bda26b7269|6809efd23105b206|ac3c2854b1f51f78|
|load-100.json|ef891544465a75cd|e30326f108fa668a|b816d105a79f9531|
|load-progress.json|b6e062de9106e0ed|b6e062de9106e0ed|b6e062de9106e0ed|

표의 지문은 SHA-256 앞 16자리다. 검증은 전체 64자리와 파일 본문을 사용한다. 전체 실행과 해당 부하 시험의 개별 NUnit 구간을 모두 대조했다. 초 단위 XML의 종료 초까지 허용했다. 검증기는 인덱스로 보호한 SourceUtc와 ArchiveUtc를 읽는다. 복사 후 로컬 파일 메타데이터는 다시 읽지 않는다. 진행 파일은 매번 같은 100기, 1,800틱, 공급 4회와 최대 100기를 기록하고 뒤의 200틱은 각 완료 JSON에서 확인한다.

### 창고 후보 계산

[측정 코드](Probes/S11NetworkScale.cs)는 64개 대표 망과 창고 위치 2,048개를 직접 만든다. 인접한 두 범위가 한 칸 겹치며 실제 망 구성은 겹친 범위를 같은 대표로 합칠 수 있다. 포함/중복 제거와 수행자 망의 우선 범위를 각 반복마다 확인했다. 빈 목록의 재사용과 망별 정렬 비용을 분리하기 위한 합성 시험이다.

|회차 / 조건|합집합 첫 구성 ms|후보 조회 256회 P50 / P95 / P99 / 최대 ms|
|---|---:|---|
|[rev06](../../TestResults/SessionAResolution/scale01/results.xml) 빈 목록, 직전 망|3.91170|0.01840 / 0.02180 / 0.02340 / 0.03890|
|[rev07](../../TestResults/SessionAResolution/scale02/results.xml) 빈 목록, 직전 망|3.99580|0.00070 / 0.00080 / 0.00080 / 0.00090|
|[rev11](../../TestResults/SessionAResolution/scale04/results.xml) 빈 목록, 직전 망|3.88420|0.00070 / 0.00110 / 0.00170 / 0.00490|
|[rev14](../../TestResults/SessionAResolution/scale05/results.xml) 빈 목록, 직전 망|3.87540|0.00070 / 0.00070 / 0.00080 / 0.00090|
|[rev15](../../TestResults/SessionAResolution/scale06/results.xml) 빈 목록, 직전 망|3.89510|0.00070 / 0.00070 / 0.00080 / 0.00490|
|rev06 창고 있음, 망 교대|14.95750|0.18110 / 0.18890 / 0.21230 / 1.39110|
|rev07 창고 있음, 망 교대|15.47460|0.18490 / 0.19370 / 0.27180 / 1.14470|
|rev11 창고 있음, 망 교대|14.83580|0.17530 / 0.18290 / 0.22400 / 1.13590|
|rev11 창고 있음, 직전 망|위와 같은 객체|0.00090 / 0.00120 / 0.00300 / 0.03580|
|rev14 창고 있음, 망 교대|16.61180|0.16770 / 0.33350 / 0.34450 / 1.60730|
|rev14 창고 있음, 직전 망|위와 같은 객체|0.00100 / 0.00430 / 0.00540 / 0.00860|
|rev15 창고 있음, 망 교대|14.20290|0.17030 / 0.17910 / 0.31840 / 1.13170|
|rev15 창고 있음, 직전 망|위와 같은 객체|0.00090 / 0.00120 / 0.00390 / 0.00640|

[후보 계산](../../Assets/Scripts/Common/DroneTaskNetworkUtility.cs#L231)은 첫 계산이 비어 있어도 완료 상태를 남긴다. 망마다 전체 순서를 복제하지 않고 직전 망의 순서만 보존한다. 망이 계속 바뀌고 후보가 많으면 다시 정렬하는 비용이 남는다. [할당과 망별 질의](../../Assets/Scripts/Common/DroneTaskNetworkUtility.cs#L202)에서 후보 배열과 `NativeReference`는 호출 안의 임시 소유다. 복사본은 상태를 공유하고 생성한 쪽에서 해제한다. 다른 망의 목록으로 교체하기 전 반환 배열을 순회한다. 이 배열을 다른 틱이나 비동기 작업으로 넘기지 않는다. 이 수치는 경로 탐색, 전체 배정, Job 대기, 렌더링을 포함하지 않는다. 성능 회귀나 개선을 게임 전체로 일반화할 수 없다.

### 컴파일 및 Editor 종료 진단

- [focus11 로그](../../TestResults/SessionAResolution/focus11/editor.log)에서 프로젝트의 CS0618 발생 위치는 같은 행 반복을 제거해 25개다. 런타임 12개, 시험 13개다. rev07의 26개 위치와 비교해 추가 배관 시험에서 직접 읽던 관리 컴포넌트 경고 한 곳이 줄었다. 관리 컴포넌트 의존 자체는 남아 있다. 기존 API의 전면 교체나 경고 억제는 수행하지 않았다.
- 일부 그룹 구성 시험에서는 같은 그룹에 대상 시스템이 없어 Unity가 순서 속성을 무시한다. 예를 들어 원문 재배정 시험의 `DroneChargingPreparationSystem`과 `BuildingPowerDemandPreparationSystem` 사이 경고가 있다. 해당 조건에서 저장 장면 전체의 실행 순서를 입증할 수 없다.
- [대상](../../TestResults/SessionAResolution/focus11/editor.log), [전체 1차](../../TestResults/SessionAResolution/full08/editor.log)와 [반복](../../TestResults/SessionAResolution/full09/editor.log)에는 각각 미종료 preview scene 2개와 10개 할당 스택 묶음의 보고 합계 24건이 남았다. [첫 완공 직후 Play](../../TestResults/SessionAResolution/clipbefore08/editor.log)에는 종료 정리 단계에서 `Persistent` 8건이 별도로 나왔다. 같은 조건 반복과 첫 Command 이후에는 이 문구가 없었다. [rev11의 같은 조건](../../TestResults/SessionAResolution/clipbefore04/editor.log)과 [rev14의 첫 실행](../../TestResults/SessionAResolution/clipbefore06/editor.log)에서도 종료 때 8건이 보고됐다. 최종 장면 세 회차에는 모두 preview scene 2개 경고가 있었다.
- [수정 직전](../../TestResults/SessionARecheck/full04/editor.log#L62711)과 [전체 1차](../../TestResults/SessionAResolution/full08/editor.log#L63174), [전체 반복](../../TestResults/SessionAResolution/full09/editor.log#L63149)의 종료 경고를 대조했다. 스택 묶음 순서와 메모리 주소를 제외하고, 같은 문장임을 대조한 [시작 게이트 생성](../../Assets/Scripts/Input/GameSessionStartView.cs#L291)과 [메뉴 호출](../../Assets/Editor/Tests/ModSelectionTests.cs#L583)의 줄 이동만 보정했다. 세 전체 로그의 10개 묶음에 기록된 호출 169줄과 묶음별 보고 수가 일치했다. 대상 실행 `focus11`은 일부 네이티브 호출이 미표기여서 이 동일성 판정에서 제외했다. 비교 함수를 메모리에서 검산해 묶음의 보고 수 변경, 프레임 누락, 메서드 이름 변경과 다른 줄 번호를 각각 거절하고 주소만 바뀐 표본은 허용함을 확인했다. 세 전체 로그에는 `Cleanup mono` 이후 스레드 종료와 디버거 수신 실패 메시지도 있었다.
- [기존 조사](../Coverage.md#m1--p2-조사-필요--editor-종료-경고)와 [수정 전 장면](../../TestResults/SessionA/clipbefore03/clipbefore03.log)에도 비슷한 종료 진단이 있다. 동일한 근본 원인, 게임 실행 중 반복 누수, 이번 코드와의 무관함 중 어느 것도 단정할 수 없다. 이번 검사에서 컴파일 오류, JobTempAlloc 장기 보유와 미해제 Native Collection의 지정된 로그 문구는 발견하지 못했다. 종료 경고는 유지보수 조사 대상으로 남긴다.

## 5. 독립 검수와 대표 판정

[프로젝트 검수 규칙](../../Docs/Development/CodeReviewWorkflow.md)에 따라 작업 폴더, HEAD, 변경 전후 지문, 패치, 직접 생산자/소비자와 검수 질문을 지정했다. 각 검수자는 읽기 전용으로 소스와 증거를 확인했다. 실행과 반례 작성, 지적 수용 여부, 실제 적용은 대표가 맡았다. 별도로 검수자가 Unity를 실행한 것으로 계산하지 않는다.

|범위|독립 검수와 재검수|판정|
|---|---|---|
|설정 / UI / 완공|초기 UI 검수 후 rev04 입력 검수자가 클릭 생산자, 고정 클릭 차단, 등록/안내, 건설 소비, 선택과 자원 표시를 재확인했다. 입력/UI 배정에는 GPT-6 Luna / high를 사용했다. 별도로 Command, Execution, Apply/Commit 역할로 완공 요청의 공개 시점을 점검했다.|복사 실패 시 같은 입력 묶음의 이전 값 재사용과 양 버튼 겹침 지적을 수용했다. 실제 레시피 선택은 다음 Command에 둔다. 새 재고에 따른 판단을 같은 틱에 추가하지 않았다.|
|이관 / 철거 / 예약|Decision, Reservation, Boundary 역할이 슬롯 경합, 출고 직전 경로, 재계획과 취소 후 정산을 대조했다. rev07에서 조회 캐시, rev09에서 설명, rev10/11에서 저장과 실행 경계를 각각 다시 확인했다.|다른 망 반출의 고정 후보 정체와 경로 대기 반복을 수용했다. 일반 운송과 실제 철거 소유 작업을 분리했다. 이전 작업의 재충전과 정기적인 신규 수요에 따른 출고를 잘못된 취소로 판정하지 않았다.|
|복원 / 상태 소유|저장/복원, 초기화, 컴포넌트, 방어 조건과 동기화 담당이 등록 경로와 직접 소비자를 대조했다. rev04~06에서 미출고 수량과 정박 전이, 거절 이력과 파일 교체를 보강했다.|도착지에 남아야 할 재고 하한과 시작된 원본의 정확한 대기 재고를 분리했다. 명부와 무관한 활성 정박과 다른 작업이 소유한 정박도 구분했다.|
|외부 시각 / 반박|rev07 외부 전수 대조 뒤 rev08의 테스트 도우미를 별도 검수했다. 새 외부 검수자가 rev09에서 34개 파일과 11개 항목을 다시 대조해 철거 준비 진행량 누락을 찾았다. 경계 검수자가 교차 확인했고 rev10에서 두 검수자가 정박/원본 재고의 추가 반례를 지적했다.|대표가 예외와 정체를 실행 재현해 둘 다 수용했다. rev11 재검수에서 앞선 누락이 해소됐으며 검수 범위에서 추가로 차단할 기능 회귀를 찾지 못했다. 당시 코드 검수자가 판정한 rev11 XML은 focus07과 edge16이다. 문서 검수에서 전체 회차를 추가 대조했다.|
|가독성 / 문서|가독성 대체 검수는 GPT-6.1 Terra / high로 배정했다. 금지된 재판단을 새로 만들지 않는지, 필드와 실패 분기, 실제 소유권과 주석을 대조했다. 문서 계약은 별도 판정으로 분리했다.|정거장 철거에 귀속된 재고 회수도 타망을 쓸 수 있다는 주석 지적을 반영했다. 신규 준비 검사와 직접 의존 코드를 rev11까지 재검수했다.|
|저장 문서 / 취소 / 충전|문서 검수자가 미소비 요청의 복원 문제를 지적했다. 별도 저장/Decision 검수자와 기존 드론 경계 검수자, 가독성 검수자가 rev12~14의 변경과 직접 계약을 다시 읽었다.|대표가 첫 틱의 잘못된 출고, 충전 생략과 출발 표시 없는 충전 단계를 재현해 수용했다. 중간 수정이 실패한 정박까지 거부한다는 반례도 수용했다. 두 코드 검수자가 rev14에서 실패/성공/미처리와 정박 여부를 구별하는 조건을 재확인했다. 해당 회차 XML은 대표가 확인했다.|
|최종 외부 검수와 교차 확인|새 검수자가 rev14 변경 35파일을 원문 11건 및 직접 소비자와 대조했다. 이관 권한, 빈 철거 표식, 화물 잔류 지적을 대표가 재현해 수용했다. 외부 검수자와 별도 실행 경계 검수자, 가독성 검수자가 rev15의 증분 5파일(제품 3, 시험 2)을 다시 확인했다.|세 지적이 해소됐다는 정적 결론과 삭제 작업의 정리 경계에 관한 의문을 받았다. 대표가 정상 취소와 별도로 구성한 두 표식의 해제, 비활성 정거장, 재신청, 양방향으로 유효한 배정의 소유권까지 시험했다.|
|저장 파일 경합|또 다른 독립 검수자가 저장 Writer/Reader와 메뉴의 종료 흐름을 읽고 실패한 다섯 위치의 파일 쌍을 각각 검사했다.|11번의 잘못된 확인창 표시와 시험용 파일 교체 실패를 분리했다. 별도 파일 준비 대조를 추가하고, 접근 오류 때 원본을 보존하는 제품 동작과 기존 시험 기대를 유지했다.|
|rev15 전체 재검수|앞선 수정에 참여하지 않은 새 외부 시각 검수자가 이번 패치와 직접 생산자/소비자를 확인했다. 문서 검수자와 검증 증거 검수자는 실제 회차, 결과와 가설을 각각 대조했다.|추가로 차단할 정상 저장, 재고, 진행 회귀를 찾지 못했다. 외부 검수자의 UI 차단 경계와 39,360개 전이 모사를 바탕으로 대표가 설정 키를 포함한 실제 함수 및 UI 시험을 실행했다. 자격 거절과 `Busy`, 빈 작업과 삭제된 작업의 차이가 명확하도록 문구를 보완했다.|

이 환경에서 프로젝트 전용 역할 정의 파일과 Serena를 사용할 수 없었다. 정의된 검수 질문별로 같은 작업 폴더의 독립 에이전트를 배정하고 심볼과 참조를 직접 검색했다. 지정한 개별 역할 TOML/Claude 프로필/effort의 로드와 실행을 입증할 수 없는 부분은 정식 프로필 검수로 집계하지 않는다. 사용자 요청에 따라 실제 파일을 바꾸는 검증 절차는 대표가 수행했고, 재사용 절차 검수는 GPT-6.2 Sol / medium에 배정했다. 같은 내용을 쓰는 진행 JSON도 보관 회차를 검증하라는 지적을 수용했다. [1차](../../TestResults/SessionAResolution/full05/Task920/captured-utc.txt)와 [반복](../../TestResults/SessionAResolution/full06/Task920/captured-utc.txt)의 원본/보관 직후 UTC 시각과 변경본/복구본 해시를 텍스트로 기록해 인덱스가 시간 정보도 보호하게 했다. 개별 부하 시험의 시간 구간까지 대조하라는 증거 검수 지적도 반영했다. 과거 두 회차의 NUnit 사례가 중복도까지 같은지와 슬롯을 바꾼 다섯 회차의 CLI, 입력 버전, XML 및 보관 파일도 대조했다. full05의 기록을 메모리에서 바꿔 항목 누락/중복, 지난 회차 시간, 바뀐 쓰기 시각, 보관/복구 해시 불일치, 같은 실행의 다른 부하 시험 시각을 넣은 경우까지 일곱 조건이 거절됨을 확인했다. [최종 1차](../../TestResults/SessionAResolution/full08/Task920/captured-utc.txt)와 [최종 반복](../../TestResults/SessionAResolution/full09/Task920/captured-utc.txt)에도 같은 검증을 적용했다.

### 문서와 실제 구현

- [저장 문서](../../Docs/Systems/SaveLoad.md#L8)는 [팩](../../Docs/Systems/SaveLoad.md#L16)과 [정밀도](../../Docs/Systems/SaveLoad.md#L27)를 포함해 기존 형식 15/16/17을 설명한다. 실제 [Writer](../../Assets/Scripts/Saving/GameWorldBinarySnapshot.cs#L37)는 [완공 레시피나 정거장 철거 회수 사유](../../Assets/Scripts/Saving/GameWorldBinarySnapshot.cs#L130)가 필요한 경우 18을 기록한다. 이 버전 분기는 직전 수정본에 이미 있었다. 이번 11건에서 형식이나 필드를 바꾸지 않았다. [15/18](../../Assets/Editor/Tests/ContentSaveCompatibilityTests.cs#L88), [16](../../Assets/Editor/Tests/PackBehaviorTests.cs#L648), [17 바이옴](../../Assets/Editor/Tests/PackBiomeTests.cs#L118), [17 유체](../../Assets/Editor/Tests/PackFluidTests.cs#L185)의 상시 시험과 별도 슬롯에 남은 파일 증거를 구분했다. 모든 과거 팩/월드 파일 조합에 대한 호환성 시험은 아니다.
- [저장 전후의 이관](../../Docs/Systems/SaveLoad.md#L39)에서 미소비 요청의 보존과 무조건적인 실행을 구분해야 한다. 일반 요청의 이관 작업 참조, 이관과 자동 요청의 중복 소유, 이관 기체의 별도 배정이나 잔여 화물은 거절한다. 철거 표식의 [빈 작업 참조나 두 표식의 불일치](../../Assets/Scripts/Saving/GameDroneSaveValidation.cs#L477)도 거절한다. 취소로 삭제된 동일 작업을 가리키는 참조는 허용하고 [다음 Command](../../Assets/Scripts/Systems/Command/BuildingDemolitionCommandSystem.cs#L176)에서 해제한다. 활성화 요청을 복원해도 현재 명부/경로/충전 상태를 다시 판정한다. 명부의 출발 여부, 충전 단계, 정박 성공과 실패, 원본의 미출고 재고, 철거 진행량과 다른 기체의 수납이 함께 일치해야 한다.
- [입력 문서](../../Docs/UI/WorldInput.md#L15)의 단일 제어 경로와 [건설/선택 절](../../Docs/UI/WorldInput.md#L21)에 마우스 별칭 정규화 범위, 재지정된 고정 동작 숨김, 동일 입력 갱신의 일반 선택과 붙여넣기 우선순위를 보완할 수 있다. [일반 UI와 모달](../../Docs/UI/WorldInput.md#L6)은 재지정 이동에 관한 정책 결정이 남아 있다.
- [철거 문서](../../Docs/Drones/Demolition.md#L16)의 출고 인원 전체 예약과 [마무리 철거의 망 간 접근](../../Docs/Drones/Demolition.md#L19)을 구분해야 한다. 실제 고정 명부의 현재 경로 재검사, 소유권이 일치하는 반출, 취소 뒤 이미 적재한 물품의 대체처, 전원 없는 충전 경유 대기와 완료 수 공개 시점을 보완할 수 있다.
- 기존 문서는 사용자가 보호 대상으로 지정했다. 이 보고서에 차이와 판단을 기록했으며 문서의 기존 문구는 바꾸지 않았다.

## 6. 재검증 및 증거 인덱스

같은 루트에서 이 작업의 소스와 결과 체계를 읽기 전용으로 확인할 수 있다. 전용 Editor와 독립 시험 주입이 모두 끝난 상태에서 다음 명령을 사용한다.

```powershell
python -B -X utf8 QualityAudit/Resolution/verify_resolution.py
```

[검증기](verify_resolution.py)는 HEAD, 로컬 main, 브랜치, 인덱스, [기준 소스](snapshot.py), 고정 버전의 차이, 실행 전후 목록, 원문 시험, 단계별 실패와 최종 XML, 장면의 진행률과 이어하기, 보관한 슬롯의 길이/해시, 부하 결과의 생성 구간과 각 파일 해시를 확인한다. 검증 종료 코드 0은 기록과 판정이 일치한다는 뜻이다. 원문 실패 6건도 명시적으로 요구한다. 실행한 회차를 재실행하거나 수정하지 않는다. 이번 수정의 독립 결과 경로에 남긴 `.sav`는 1,283개로 형식 15가 469개, 18이 814개다. 별도로 게시되지 않은 형식 15 임시 파일이 6개 있다. 묶음 시험의 두 번째 저장 실패 3개, 파일 교체 진단의 실패 2개와 일시정지 중 읽기 잠금 대조 1개다. 시험 자체가 삭제한 임시 슬롯과 회차별 `tmp`는 이 수에 포함하지 않았다.

- `TestResults/SessionAResolution/resolution.sha256`은 새 도구와 Markdown, 결과 디렉터리의 증거 파일을 함께 기록한다. 인덱스 자신, 휘발성 `tmp`와 `.lock`, Python 캐시는 제외한다. `--preflight`는 인덱스 작성 전에도 확인할 수 있다. 최초 `--seal`은 새 파일을 한 번만 생성하며 기존 인덱스를 덮어쓰지 않는다. 인덱스 이후 새 실행을 더하면 목록이 달라진다.
- [전체 CLI 인자](../../TestResults/SessionAResolution/full08/options.txt)와 [대상 CLI 인자](../../TestResults/SessionAResolution/focus11/options.txt)는 절대 프로젝트 위치, Editor 버전, 모드, 출력, 로그와 워커 수를 기록한다. CLI의 전체 실행은 필터 없이 `unity test`로 호출했다. 저장된 인자를 그대로 실행하면 같은 경로가 재사용될 수 있다. 기존 회차의 시험 증거를 보존하려면 별도 결과 이름을 쓰고 앞의 고정 쓰기 경로 보호 절차를 함께 적용해야 한다.
- [격리 실행 도구](run.py)의 `focus`는 이번 검증에서 고른 시험 묶음만 허용한다. `edge`, `probes`, `fixtures`, `history`, `scene`은 각각 독립 시험, 직전 원문 두 묶음, 슬롯 반복, 장면용이다. `io`는 제품 API와 교체 단계 대조, `menu`는 독립된 두 파일과 실제 일시정지 확인창 대조용이다. `selection`은 버튼 전이 조합과 UI 차단을 판정한다. `history`는 추가한 시험의 NUnit 번호/경로 두 줄만 달리해 32개 슬롯을 만든다. [장면 인자](../../TestResults/SessionAResolution/clipbefore08/options.txt)에 사용한 Editor 실행 파일은 `<Unity 설치 폴더>\6000.6.8f1\Editor\Unity.exe`다.
- 이번 목적에 맞는 단계별 증거만 판정했다. 실제 설치 프로필에 대한 마이그레이션, 사용자 모드, 긴 자동 플레이, 다중 PC, Player의 실시간 지연/메모리 증가, 파일 시스템 장애에 대한 내구성은 미확인이다. 테스트 데이터에 대한 오프라인 체크섬 검증은 실제 월드 복원을 대체하지 않는다.
