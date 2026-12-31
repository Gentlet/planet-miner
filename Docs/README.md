# Planet Miner 문서 안내

작업에 맞는 행에서 시작한다. 같은 도메인에서도 계약이 맞닿을 때만 두 번째 문서를 연다. 문서의 소스 경로와 심볼은 저장소 루트 기준이다.

| 작업 | 먼저 열기 |
| --- | --- |
| 게임 틱, 단계 배치, 공개, Fatal | [실행 경계](Architecture/Simulation.md) |
| 요청 수명, 원본, 공유 인덱스/Fence | [ECS 데이터 계약](Architecture/EcsData.md) |
| 콘텐츠 영구 키/기존 숫자 ID/World 인덱스 | [콘텐츠 식별](Architecture/Startup.md#콘텐츠-식별) |
| 모드 관리, 로컬 팩 설치, 품목/광맥/건물/유체/제작/연구/바이옴 | [모드 설치와 제작](LocalMods.md) |
| 두 제작기 연결, 부산물 활용과 드론 출고 | [철판과 슬래그로 보강재 만들기](LocalMods.md#철판과-슬래그로-보강재-만들기) |
| 후보 시드와 진행 순서, 레시피별 조건, 촉매, 부산물 | [적용 전 점검](LocalMods.md#적용-전-점검) / [공정과 목표](LocalMods.md#공정과-목표) |
| 납품/가동/완공 목표와 모드 표시 언어 | [확장팩 목표](Systems/ModGoals.md) / [번역](Systems/ModLocalization.md) |
| 광맥/유체원 연결 그림과 회전 포트 | [자원 아틀라스](Systems/World.md#팩의-광맥과-유체원-아틀라스) / [유체 포트](Systems/Fluids.md#외부-건물의-유체-포트) |
| 확장팩 실례, 배포본, 시스템 개선 목록과 실행 근거 | [심층 측선 1.1과 모드 시스템 검증](../ModSystemResults/README.md) |
| 모드 ZIP, 스키마, 공급망, 저장별 팩 목록과 광맥 이미지 제작 | [ModKit 사용법](../Tools/ModKit/README.md) / [저장 조합 확인과 연결 타일 공방](../Tools/ModKit/StartHere.md) |
| 건물 행동 정의, 바닥 수집 및 조건부 제작 | [모드 행동 규칙](LocalMods.md#건물-행동-정의) |
| Steam 연동 전 준비 사항과 향후 검증 범위 | [창작마당 연동 준비](SteamWorkshop.md) |
| 설정 게시/프리팹/주 시설/초기 지급 | [시작 및 생성](Architecture/Startup.md) |
| 저장, 복원, 시작 화면 | [슬롯과 호환](Systems/SaveLoad.md#슬롯과-호환) / [스냅샷과 공개](Systems/SaveLoad.md#스냅샷과-공개) |
| 청크, 자원/유체원, 바닥과 자원 표시 | [월드와 청크](Systems/World.md) |
| 건물 배치, 공사, 취소, 생성 | [건설](Systems/Construction.md) |
| 아이템 위치/수량 보관, 벨트 입출고/라우팅 | [아이템과 벨트](Systems/ItemLogistics.md) |
| 채굴, 제작, 레시피 교체, 생산품 반영 | [생산](Systems/Production.md) |
| 전력망, 배분, 연료, 공급 공개 | [전력](Systems/Power.md) |
| 배관, 저장, 취수, 제작 유체 | [유체](Systems/Fluids.md) |
| 지하벨트/지하파이프 설치/이동/철거 | [지하 운송](Systems/Underground.md) |
| 연구 선택/진척/해금/회수 | [연구](Systems/Research.md) |
| 드론 작업 접수, 공급원/목적지, 배정, 예약 | [작업과 예약](Drones/Tasks.md) |
| 드론 작업 취소, 종료, 자동 재생성 차단 | [취소와 종료](Drones/Tasks.md#취소와-종료) |
| 드론 경로/이동/도착/실물 인계/화물 복구 | [비행과 인계](Drones/FlightAndTransfer.md) |
| 정거장 망/출고/귀환/정박/충전/수납 | [정거장과 충전](Drones/Stations.md) |
| 일반 건물 철거와 환급 | [철거](Drones/Demolition.md) |
| 정거장 철거 준비, 슬롯 전량 확보와 이관 | [정거장 준비와 재배치](Drones/Demolition.md#정거장-준비와-재배치) |
| 카메라, 월드 입력 차단, 건설 도구 | [월드 입력](UI/WorldInput.md) |
| 공통 UI 구성, 건물 정보, 운반 버튼, 연구/작업 표시 | [월드 UI](UI/WorldPanels.md) |
| C# 명명과 코드 구조 | [스타일](Development/Style.md) |
| 검수자 선택, 인계, 페이즈 예외 | [검수 절차](Development/CodeReviewWorkflow.md) |
| 컴파일, 기존 테스트, 검증 근거 | [검증 방법](Development/Verification.md) |
| XML 설정/생성 JSON/텍스처 적용 | [TableBuilder](../Tools/TableBuilder/README.md) |
| 과거 결과/전환 이력/원본 역추적 | [기록 안내](History/README.md) |
| 기능 아이디어 | [후보 목록](Planning/FactoryIdeas.md) |

## 문서 갱신

규칙과 예외는 한 문서가 책임진다. 다른 문서에서는 필요한 절을 링크한다. 새 페이지는 독립적인 작업 질문이나 소유권으로 나눈다. 상세 심볼은 코드 검색으로 찾게 하고 판단에 필요한 소유자/공개/실패 조건만 기록한다. 과거 실행과 미승인 제안은 현행 계약과 별도 경로에 둔다.
