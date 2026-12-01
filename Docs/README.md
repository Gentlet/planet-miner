# Planet Miner 문서 안내

최초 안내 기준은 2026-10-06이며 아래 연결 상태는 현재 소스/명세를 따른다. 현재 구현 설명, 합의된 설계, 과거 구조와 실행 기록을 구분해서 읽는다. 실제 코드와 사용자 결정이 문서보다 우선하며 공통 규칙은 저장소 루트의 AGENTS.md 한 곳에 둔다.

| 확인할 내용 | 시작 문서 | 역할과 한계 |
| --- | --- | --- |
| 현재 실행 순서·소유권·변경 및 검증 규칙 | [AGENTS.md](../AGENTS.md) | 프로젝트의 기준 문서. Preparation/Power를 포함한 도메인 그룹과 네 ECB 경계, 구현/후속 범위를 설명한다. |
| ECS 타입의 필드·Writer/Reader·수명 | [컴포넌트 색인](CodeMemory/Components/README.md) | 도메인별 타입과 해당 소유 시스템을 추적한다. 과거 전체 조사 수치는 현재 전체 수와 구분한다. 타입이나 enum의 존재를 기능 완료로 판단하지 않는다. |
| 코드 흐름과 주요 파일 위치 | [V2 코드 지도](architecture%20v2%20plan/CodeMemory/README.md), [C# 파일 색인](architecture%20v2%20plan/CodeMemory/CSharpFileIndex.md) | 현재 주요 경로의 탐색 보조. 전체 파일의 개별 내용 재감사나 실행 성공 증거는 아니다. |
| 건설/공급/회수의 확정 규칙 | [건설/드론 명세](Specifications/ConstructionAndDroneSupply.md) | 관리 계층과 실제 드론 수행부의 연결을 구분한다. 경로/이동/공개 도착/자동 행동은 각 드론 명세에 연결되어 있으며 실행 검증 범위는 별도로 확인한다. |
| 액체와 기체의 공용 배관 | [공용 파이프 기획](Specifications/FluidLogistics.md) | 배관망/펌프/공동 잔량, 건설 자재와 취수 규칙, 저장 및 공개 경계를 설명한다. |
| 드론 상태 전이/귀환/충전/수납 정책 | [드론 Lifecycle 계약](Specifications/DroneLifecycle.md) | 확정된 상태/이벤트/Owner와 일반 운반 대기/중단 예외를 설명한다. 현재 수행자/이동/충전은 관련 명세로 연결하며 계약 확정과 실행 검증을 구분한다. |
| 드론 정거장 등록/활동 범위/네트워크 | [정거장 네트워크 명세](Specifications/DroneStationNetwork.md) | 단일 Range/정사각형/무전력 참가/대표/공개 조회와 현재 작업 망 필터를 설명한다. 수용량과 충전은 관련 정거장/충전 명세를 따른다. |
| 드론 Authoring/DB/생성 초기화 | [드론 생성 명세](Specifications/DroneCreation.md) | 실제 Baker/4종 DB 준비/생성 초기화를 설명한다. Identity/수용량, 실제 출고/배차/이동/충전은 각 실행 소유자의 명세와 구분한다. |
| 드론 Identity/정거장 수용량 | [Identity/정거장 보관 명세](Specifications/DroneIdentityAndStationStorage.md) | 같은 Entity 전환/전용 및 일반 슬롯/요청 중재/벨트 정책/EndSimulation 공개를 설명한다. 현재 귀환 경로와 충전은 별도 관련 명세를 따른다. |
| 공통 적재량/최대 배터리 초기화 | [초기화 계약](Specifications/DroneCapacityInitializationPlan.md) | 적재량/최대 배터리/이동/충전 설정을 한 번 게시하며 유효한 기존 상태를 보존한다. 이동 소비와 실제 충전은 해당 실행 소유자가 담당한다. |
| 드론 작업 계획/망 필터 | [작업 계획 명세](Specifications/DroneTaskPlanning.md) | 일반 반입/반출의 일회성 요청/계획, 현재 위치 네트워크와 부분 footprint 포함을 설명한다. 배정 공개/실제 운반/경로 평가는 현재 관련 드론 명세에 연결되어 있다. |
| 일반 운반 목표량 확보/정산 | [운반 확보 명세](Specifications/DroneTransportReservations.md) | 작업 내 다중 수행자 수량 중재/미인계 반환/완료량 귀속을 설명한다. 작업 간 선택/실제 배차/인계와 별도 책임을 유지한다. |
| 드론 작업 생성/취소 요청 | [작업 요청 명세](Specifications/DroneTaskRequests.md) | 접수 순서/중복/진행 중 취소/자동 재생성 차단/EndSimulation 결과를 설명한다. 유형별 취소 거부 조건을 구분하며 수동 우선순위/일시 중단/재개는 제외한다. |
| 연구의 합의된 게임 규칙 | [연구건물 명세](Specifications/ResearchBuilding.md) | 확정 게임 규칙과 임시 데이터를 구분한다. 현재 연구 진행/완료 보상/해금/속도 보너스의 Writer와 검증 범위는 [연구 컴포넌트 계약](CodeMemory/Components/Research.md)을 따른다. |
| 공통 월드 입력/카메라/UI 차단 | [월드 입력/카메라 명세](Specifications/WorldInputAndCamera.md) | 키보드/마우스와 입력 프레임의 수명, UI 차단, 후속 요청 소비 계약. 실제 제품 명령/UI 화면과 수동 조작 검증은 별도다. |
| 개발 마일스톤·설계 배경 | [V2 작업 목록](architecture%20v2%20plan/Architecture%20V2%20Tasks.md), [V2 설계](architecture%20v2%20plan/Architecture%20V2%20Plan_0.2.md) | Phase 번호와 체크는 해당 개발 작업의 범위다. 현재 런타임 그룹 수/순서나 전체 기능 완료를 뜻하지 않는다. |
| 기능 이식 대응/실행 증거 | [V2 기능 대응 및 실행 증거 대조](architecture%20v2%20plan/V2%20Porting%20Evidence%20and%20Acceptance.md) | 기능별 담당 Task/대표 원본/기존 근거를 연결하고, 제품 흐름에서 확인할 항목을 10C.2에 배정한다. |
| 아직 이식하지 않은 게임 동작·정책 차이 | [V2 작업 목록](architecture%20v2%20plan/Architecture%20V2%20Tasks.md)의 도메인별 레거시 검토 항목 | 이전 CodeMemory에서 필요한 동작만 보존했다. 현재 확정 계약과 충돌하는 내용은 후속 결정 사항이며 구현 승인이나 완료를 뜻하지 않는다. |

문서가 충돌하면 현재 코드의 타입·쿼리·Writer/Reader·그룹 속성·ECB 소비 시점을 확인한다. 코드 정의, 테스트 구성, 실제 실행 결과는 서로 다른 근거다. 미확정 게임 규칙은 문서 보완 과정에서 새로 정하지 않는다.

제품 설정 JSON은 `Assets/Resources/Config`에 둔다. 대체가 끝난 StorageLimitConfig·ResourceGenerationConfig는 [레거시 설정 보관](../Assets/Legacy/Config/README.md)으로 이동했다. Drone/Research/StartingItem 설정은 현재 초기화 시스템이 읽는 제품 입력이다. 초기 지급과 연구 실행의 연결 및 검증 범위는 부트스트랩/연구 계약을 따른다.
