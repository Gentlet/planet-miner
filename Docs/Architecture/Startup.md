# 제품 시작과 런타임 생성

## 장면과 게시

- 빌드 진입은 `Assets/Scenes/V2 Test Scene.unity`다. `ProjectSettings/EditorBuildSettings.asset`과 Windows 빌드 프로필을 함께 확인한다. 메인 장면은 `Assets/Scenes/V2 Test Scene/sub.unity`를 로드한다. Editor Play Mode Start Scene은 Editor별 설정이다.
- `Tools/TableBuilder/Tables`의 XML을 빌드한 `Assets/Resources/Config` JSON을 Initialization의 각 Config Init이 읽는다. `ItemRegistry`의 품목 ID/인덱스가 건물/레시피/연구/월드/시작 품목의 연결 원본이다. 유체 ID는 `FluidDefinitionElement`에서 해석한다. 설정은 검증 뒤 한 번 게시하며 World 수명 동안 유지한다.
- 설정별 필수 버퍼/중복/참조 오류는 게시 전에 검증한다. 중복/무효로 사전 등록된 원본은 보존하고 공통 Fatal을 기록한다. 재시도나 기본 설정 교체를 전제로 삼지 않는다. 수정 지점은 `Assets/Scripts/Systems/Initialization`과 `Assets/Scripts/Config`다.
- Baker는 프리팹 참조와 정적 식별/표시 데이터를 제공한다. Runtime Spawn이 위치, 소유권, 상태와 역할별 구성을 초기화한다. 건물/아이템/자원/드론 DB는 각각 하나이며 `PrefabDatabaseInitializationSystem`이 실제 로드된 DB와 필수 엔트리를 검증해 `PrefabDatabaseReady`를 게시한다. Ready와 설정 준비는 별도다. [게임 틱](Simulation.md)
- 검증한 프리팹 DB는 World 수명 동안 불변이다. 런타임 건물/아이템의 DB나 항목이 누락되면 해당 공개 경계에서 Fatal을 게시한다. 대체 프리팹은 없으며 원본과 요청은 각 소비 경로의 실패 규칙을 따른다.

## 생성과 주 시설

- 런타임 생성은 `RuntimePrefabLifecycleUtility.Instantiate`가 루트에 `PendingPrefabSceneDetach`를 기록한다. EndCommand/EndBuilding/EndSimulation의 공통 종료 시스템이 Playback 뒤 생존 루트와 LinkedEntityGroup을 수집해 SubScene 장면 소유 컴포넌트와 표식을 제거한다. 직접 배치/원본 프리팹은 기존 장면 수명을 유지한다. 파괴된 자식은 건너뛴다.
- 메뉴 보류가 끝나면 `InitialChunkLoadBootstrapSystem`과 `GameBootstrapInitializationSystem`이 새 게임 요청을 한 번 준비한다. `GameBootstrapApplySystem`은 (0,0)/Up에서 점유/같은 경계에 생성 예정인 주 시설/시작 품목 전체의 수용량을 검사한다. 주 시설과 지급, `GameBootstrapState`의 완료 기록은 같은 EndBuilding에 공개한다.
- 기존 유효 기록은 정합성을 확인한 뒤 재사용하고 재지급하지 않는다. 기록 없는 기존 주 시설, 잘못된 기록, 충돌/용량 실패는 원본과 자원을 보존하고 Fatal을 기록한다. 새 주 시설의 Power 참가는 다음 틱, 드론 출고는 EndBuilding 뒤 기존 수요/정거장 경로를 따른다.
- 시작 품목은 `StartingItemConfig`가 양수량과 유효 ID를 게시한다. 명시적 빈 목록도 유효하다. 일반 품목의 일반 슬롯을 먼저 계산하고 드론 재고는 전용을 우선하며 남은 일반 공간을 사용할 수 있다. 부족하면 지급하지 않는다.
- 불러오기는 별도 후보 World에서 복원/검증 후 공개하며 복원 ECB 뒤에도 같은 런타임 장면 분리 유틸리티를 사용한다. [게임 저장](../Systems/SaveLoad.md)
