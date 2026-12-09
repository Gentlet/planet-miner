# 전역 연구와 연구 건물

## 선택과 입력

- `ResearchConfigInitializationSystem`이 연구 정의/선행/재료/보상과 빈 전역 상태를 한 번 게시한다. 건물 초기 해금/필요 연구는 건물 정의가, 제작 레시피 해금은 레시피 게시값과 연구 완료가 소유한다. 한 World의 활성 연구 ID 0은 선택 없음이다.
- `ResearchSelectionRequestUtility`로 접수한 요청을 `ResearchSelectionCommandSystem`이 접수 순대로 검증한다. 등록된 미완료 연구이며 모든 선행 연구를 완료했어야 승인한다. 거부 시 기존 선택을 보존한다. 같은 ID 재선택은 무변경이며 A → B → A의 실제 변경을 기록한다. 최종 활성 ID, Disabled 건물까지 포함한 로컬 주기 초기화, 개별 결과를 EndCommand에 공개한다. 선택 처리로 전역 진척도를 지우거나 재료를 소비하지 않는다.
- `ResearchWorkPreparationSystem`은 고정 품목 슬롯과 전력 외 자격을 준비하고 낮은 슬롯부터 현재 연구의 2주기분을 남긴다. 초과/불필요한 재료는 슬롯별 `ResearchRecoveryElement`로 표시하며 회수 중 새 입고/주기는 멈춘다.
- 드론이 실제 회수한 양을 슬롯과 회수 가능량에서 함께 차감한다. 운송 중 화물이 남으면 root를 유지하고, 다음 연구에 필요한 미인계 재료는 한도 내에서 다시 사용한다. 자동 회수와 명시 영역 운반은 목적이 다른 작업이다.

## 실행과 보상

- `ResearchDecisionSystem`은 확정 공급을 반영한다. `ResearchExecutionSystem`은 전체 재료 선소비와 틱당 최대 한 주기 완료를 처리한다. 재료 부족이나 무전력이면 새 주기를 착수하지 않는다. 전력 0에서 현재 진행을 보존해 공급 복구 뒤 이어가고, 한 주기 완료의 초과 진행 시간은 이월하지 않는다.
- `ResearchProgressApplySystem`은 여러 건물의 완료 기여를 double로 합하고 초과 진척도도 보존한다. 건물 삭제를 기록하기 전에 Disabled 포함 로컬 주기를 정리하고 전역 완료/활성 해제/보상을 EndBuilding에 공개한다. 미완료 → 완료 전이만 보상한다. `ResearchCycleResetResult`는 UI의 마지막 리셋 표시다.
- `ResearchStatBonuses`는 건물 설정 엔티티의 합계다. 기존/신규 건물의 채굴/제작/연구/벨트 속도 소비자가 다음 틱부터 읽는다. 기본 속도/소비 전력은 유지한다. 일반 벨트 연구 후 속도도 표면 상한 검증 대상이다. 지하벨트는 전용 보너스 규칙을 쓴다. [지하 운송](Underground.md)
- 잠긴 레시피 변경은 기존 상태를 보존한다. 완료 출력과 풀린 설정은 해당 도메인 공개 시점을 따른다. 연구 UI는 요구량/전체 계획과 실제 주기 진행을 구분한다. [월드 UI](../UI/WorldPanels.md)
