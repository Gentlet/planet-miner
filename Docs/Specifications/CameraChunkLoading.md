# 카메라 주변 청크 로딩

## 확정 범위

직교 카메라가 Z=0 월드 평면에 보는 사각 영역을 청크로 변환하고 사방1청크의 여유를 더한다. 이동/줌/화면비가 바뀌면 현재 시야를 다시 사용한다. CameraChunkLoadController의 Inspector 여유 값은 기본1이며 카메라 이동/줌 설정과 생성 시드/초기 크기를 변경하지 않는다.

카메라가 새로 추가하는 요청은 프레임당 GameConstants.MaxCameraChunkRequestsPerFrame개이며 현재 기본4다. 화면 중심과 청크 중심의 거리순으로 선택하고 동률은 후보의 Y/X 순서를 사용한다. 이 상수는 카메라 Producer의 상한이다. 기존 초기3×3 요청이나 ResourceGenerationCommandSystem 전체 처리량을 제한하는 전역 생성 예산이 아니다.

## Producer와 원본 소유권

CameraChunkLoadController는 Main Camera의 입력 처리 뒤 LateUpdate에서 한 번 요청한다. Camera/World가 유효하고 기존 Queue/Tracker가 준비된 동안만 동작하며 공통 Fatal 이후에는 새 요청을 추가하지 않는다. 큐/Tracker를 생성하거나 고치지 않는다. 카메라의 포인터 위치나 UI의 가림 여부를 청크 로드 범위로 사용하지 않는다.

생성 완료 Map/접수 대기 Pending의 단독 Writer는 기존 ChunkLoadCommandSystem이다. 두 집합은 같은 메인 스레드 Command에서 쓰고 카메라 LateUpdate에서 읽는다. 새 Job/Fence/공간 인덱스나 생성 완료 사본은 추가하지 않는다. 카메라는 Map/Pending/아직 소비되지 않은 Queue의 좌표를 모두 제외한 뒤 기존 요청 버퍼에 추가한다.

초기 요청/카메라 요청은 기존 Command 접수→Ready/생성→EndCommand 실체화→다음 Command 완료 확정을 따른다. EndCommand 직후에도 Pending이 재요청을 막는다. 정상 빈 청크도 완료되며 재방문 시 자원을 재생성하지 않는다. 생성된 청크를 언로드/삭제하지 않는다.

## 시야와 후보 수명

여유를 적용하기 전 시야에는 정수 셀이 중심인 기존 반열린 셀 영역을 사용한다. 기본 시야의 최대 경계에 닿기만 하는 다음 청크는 제외한 뒤 여유 범위를 더한다. 네 viewport 꼭짓점의 평면 교차를 사용하므로 포인터의 pixelRect 밖 입력 거부 규칙을 재사용하지 않는다. 유효한 완전 청크 좌표 범위와 교차한 영역만 요청하고 표현 범위 밖 시야는 정수 wrap이나 카메라 위치 보정으로 처리하지 않는다. 기존 float 위치 정밀도 제한을 확장하는 기능은 아니다.

후보는 현재 시야의 가장 가까운 청크부터 인접 좌표를 확장한다. 넓은 미생성 사각 영역 전체를 미리 열거하지 않는다. 방문/정렬 집합은 한 호출의 순회 scratch이며 호출 종료와 비활성화 때 비운다. World/완료 청크 이력을 보관하지 않는다. 빠른 이동 시 아직 제출하지 않은 이전 시야 후보를 이어서 요청하거나 이동 경로 전체를 생성하지 않는다. 이미 Queue/Pending으로 인계한 요청은 기존 소유자가 끝까지 처리한다.

화면 중심이 청크 중심 사이의 등거리 경계에 있으면 작은 Y/X의 최소 거리 청크를 시작점으로 골라 첫 요청부터 동률 순서를 유지한다. X/Y/양축 경계의 첫 두 요청을 회귀 테스트로 확인한다.

## 연결과 검증

2026-11-04 저장된 V2 Test Scene의 Main Camera에 로더/여유1 연결, dirty=false/Play stopped를 확인했다. C# 컴파일과 runtime fresh/test assembly fresh_before_test, 관련 EditMode37/37(CameraChunkLoading10/ChunkLifecycle4/ResourceGeneration6/WorldInput17, 실패/생략/불확정0)을 확인했다. 원본은 Logs/Codex/Task10B5/initial-tests.json이며 독립 검수/수정본의 최신 근거는 같은 폴더의 버전별 Packet/manifest와 Task 문서를 따른다.

독립 검수 후 등거리 시작점 순서와 소유권/경계 주석을 정리했다. X/Y/양축 경계의 순서 회귀3개는 수정 전 실패했고(tie-red-tests.json), 수정 후 C# 컴파일/runtime fresh/test fresh_before_test 및 관련 EditMode40/40(CameraChunkLoading13/ChunkLifecycle4/ResourceGeneration6/WorldInput17, 실패/생략/불확정0)을 확인했다(review-fixes-tests.json). 최초37과 합산하지 않으며 새 요청 상수를 바꿨을 때도 테스트가 고정된4 대신 실제 상한/후보 수와 거리 조건을 검사하도록 보완했다.

저장 장면 연결, 최신 자동 검증 결과와 미검증 범위는 [Task10B.5](../architecture%20v2%20plan/V2%20Transition%20History.md) 및 Logs/Codex/Task10B5를 따른다. CameraChunkLoadingTests는 통제된 Camera/viewport와 독립 World에서 선택한 콜백을 호출하며 실제 키보드/휠 입력이나 Play 증거가 아니다. 초기 로딩/실제 자원 생성/EndCommand/다음 Command와의 중복 방지, 프레임 요청 상한, 빠른 이동/재방문, 이동 없는 줌/화면비 변경, 음수/경계, 의존성/Fatal/World 교체와 큰 시야를 확인한다.

바닥 렌더러는 카메라 요청의 생성 완료 Map을 읽고 독립적인 프레임 상한으로 메시를 구성한다. 꼭짓점 경계 타일 도입 전 C2-10 Editor Play에서 저장 V2 장면의 카메라 이동·줌·화면비 변경과 재방문을 확인했다. [청크 바닥 렌더링](FloorChunkRendering.md) / [당시 C2 실행 기록](../architecture%20v2%20plan/V2%20Editor%20Play%20Results.md)
