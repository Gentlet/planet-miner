# 건설 요청, 현장과 완공

## 배치

- `BuildingId`가 정의/프리팹/비용/현장 목표/완공 Identity를 연결한다. 종류별 기능은 정의와 생성한 실제 컴포넌트로 결정한다. 표시 이름과 양수 footprint는 테이블에 둔다. 공통 직접 생성에서 크기 미지정 `(0,0)`은 정의를 사용하고 명시한 값은 일치해야 한다.
- `BuildingPlacementRequestUtility.Submit`이 World의 양수 `ReceiptSequence`를 발급한다. `BuildingPlacementCommandSystem`은 접수 순으로 최종 검증한다. Tick과 Entity 열거 순서는 접수 순서로 쓰지 않는다. 접수번호 중복/누락은 해당 묶음을 오류로 소비한다.
- `StrictAllOrNothing` 실패는 묶음 전체를 거절한다. `AllowPartialPlacement`는 통과한 후보를 남긴다. 묶음 임시 점유와 같은 Command의 최종 승인 점유는 구분한다. 취소/철거가 있는 틱의 재배치는 기존 공간 인덱스 점유를 기준으로 하며 해제된 점유는 Synchronization 이후 신규 요청에 사용한다.
- `BuildingPlacementValidationUtility`가 점유 크기, 방향, 해금, 건물/현장, 자원/유체원, 요청 내 경합을 검사한다. 일반 건물은 설정 footprint와 기본 방향을 쓴다. 채굴기는 아래 광물 노드가 하나 이상 필요하다. 일반 건설은 공개/접수 중인 유체원 셀을 피한다. 취수기는 원점의 공개 유체원이 설정 ID와 일치해야 한다. 바닥 아이템은 현장 자체보다 완공을 막는다.
- 채굴기의 미리보기와 단일/묶음 배치는 점유 범위에 [채굴 가능한 광맥](Production.md#채굴-대상-선택)이 하나 이상 있어야 한다. 다른 칸에 유체원이 있거나 접수 중이면 계속 거부한다. 승인 후 고갈된 현장은 완공할 수 있고, 기존 건물을 복원할 때는 신규 설치 조건을 다시 검사하지 않는다.
- 저장된 일반 건물/현장의 `Disabled`는 복원 후에도 유지된다. 비활성 영역에 다시 배치하면 다음 저장에서 점유가 겹치므로 이 영역도 배치를 막는다. [공간 인덱스](../Architecture/EcsData.md)의 `InactiveBuildingFootprint`가 해당 영역을 보존한다. 단일 입구 미리보기와 묶음 미리보기, Command가 모두 이 영역을 검사한다. 물류나 선택 대상은 그대로이며 비활성 지하 끝점은 기존 맵으로 검사한다. [저장과 복원](SaveLoad.md#스냅샷과-공개)
- 같은 ID/원점의 기존 벨트는 배치 검증과 표면/다음 셀 아이템 간격을 만족할 때 방향을 바꿀 수 있다. 기존 `PlacementStamp`를 보존한다. 다른 경우 새 현장 규칙을 적용한다. [벨트](ItemLogistics.md)
- 현장 Stamp는 접수번호를 승계한다. 비교는 표식 유무 → Tick → 유효 접수번호 유무/값 → 요청 내부 Order → 좌표 순이다. 완공은 표식 전체를 보존한다. `BootstrapOnly` 주 시설은 플레이어 권위 배치/선택 도구/복사 대상에서 제외하고 정보 조회 및 공통 직접 생성 경로를 유지한다.

## 현장과 실물

- EndCommand가 `ConstructionSite`와 footprint, 자재 요구/도착량 및 예정 설정을 공개한다. `BuildingConfigElement.UsesDirection`이 참인 모든 현장에 `Direction`을 붙인다. 벨트/지하벨트/펌프뿐 아니라 명시적 [유체 포트](Fluids.md)가 있는 제작기와 취수기도 해당한다. 이 방향으로 점유 영역과 완공 후 접속면을 회전한다. 지하파이프 현장은 끝점 쌍으로 방향을 구한다. `ConstructionCancelCommandSystem`은 먼저 Cancelled를 세워 중복 소비를 막고 실제 도착분의 월드 반환과 현장 삭제를 EndCommand에 기록한다.
- 공급 예약 및 성공한 납품량은 [드론 작업](../Drones/Tasks.md) / [실물 인계](../Drones/FlightAndTransfer.md)의 소유자에게 맡긴다. 현장 `DeliveredQuantity`와 점유 칸의 바닥 차단이 다음 완공 판단의 입력이다.
- `ConstructionLifecycleApplySystem`은 BuildingStateApply 마지막에 `ConstructionCompletionUtility`로 모든 요구 충족과 바닥 정리를 검사한다. `BuildingLifecycleUtility.SpawnBuilding`이 성공한 뒤에만 자재/현장 삭제를 기록한다. 완공은 EndBuilding에 공개한다. 직접 `SpawnBuildingRequest`는 `BuildingLifecycleApplySystem`이 소비한다.
- 복사한 보관 필터는 완공과 같은 EndBuilding, 제작 레시피는 다음 Command에 적용한다. 다음 Command에서 [철거가 승인](../Drones/Demolition.md#완공-건물)되면 예정 레시피도 거부해 소비하며 철거 취소 후 자동 재적용하지 않는다. 기존 완공 건물 필터 붙여넣기는 `StorageFilterCommandSystem`이 처리한다. [건설 입력](../UI/WorldInput.md)
- 프리팹의 저장 이미지 비율과 footprint로 기본 표시 메시를 계산한다. 일반 건물은 기본 자세를 쓰고, 벨트/펌프/지하 설비와 명시적 유체 포트가 있는 설비는 이동 방향이나 접속면에 맞춰 표시한다. 표시 너비는 점유 범위에 맞추고 넘는 높이는 하단에 정렬한다. 표시 겹침 폭은 `BuildingFootprintUtility.GetVisualOverlapPerSide`가 정하며 벨트/지하 설비는 0이다. 프리팹 루트에 작성된 `PostTransformMatrix`는 우선한다.
