# 월드 아이템의 사용자 회수 계약

## 확정 범위

Task 9.18은 확정한 1A/2A를 적용한다. 일반 바닥 실물의 단일 생성 요청과 일회성 사각 범위 요청을 기존 WorldItemRecovery 작업에 연결한다. 현장 방해물과 안전 방출품의 자동 회수는 유지한다. 기존 철거 표시 입력의 자격은 유지하며, 새 건물 철거는 대상 벨트 실물을 철거 전에 직접 회수한다.

사용자 일반 회수는 현재 World 소유이고 활성 Destroy/Disabled/Prefab이 아닌 실물만 허용한다. 실제 벨트 엔티티가 있는 셀은 벨트 속도/막힘/Disabled/철거 대기 여부와 관계없이 제외한다. 실제 철거 후 남은 실물은 회수할 수 있다. 이 구분은 아이템의 Disabled나 BeltMovementState만으로 소유권을 추론하지 않는다.

## API와 선택 시점

단일 실물은 기존 DroneTaskRequestUtility.SubmitCreate의 Kind=WorldItemRecovery/Target=실물/ItemType=실제 품목을 사용한다. 기존 한정 사유가 없으면 Decision이 UserRequested 사유를 작성한다. 최초 RecoveryReason은 유지하며, Created/Existing으로 승인된 사용자 회수 의도는 같은 root의 HasExplicitRecoveryIntent로 별도 보존한다. 아이템에 자동 재생성 표시를 새로 붙이지 않는다.

```csharp
Entity request = DroneTaskRequestUtility.SubmitCreate(manager,
    DroneLogisticsTaskKindEnum.WorldItemRecovery, item, itemType);
Entity[] requests = DroneTaskRequestUtility.SubmitRecoveryRange(manager, firstCell, lastCell);
// 각 핸들의 결과는 EndSimulation 뒤 개별 소비한다.
foreach (Entity handle in requests)
{
    if (RequestResultUtility.TryConsumeResult<DroneTaskRequest, DroneTaskRequestResult>(manager, handle, out var result))
    {
        // Created/Existing은 이 실물의 root다. 이후 취소는 기존 SubmitCancel을 사용한다.
    }
}
```

범위 API는 시뮬레이션 전 메인 스레드 접수 시 두 끝점을 축별 정규화하고 양 끝 셀을 포함해 현재 실물을 한 번 선택한다. 선택한 각 Entity에 기존 Create 요청을 접수하고 핸들 배열을 반환한다. 같은 셀의 여러 실물도 각각 선택하며 빈 범위는 빈 배열이다. 셀 전체를 순회하거나 새 청크를 생성하지 않으므로 int 끝점의 폭/넓이를 더하지 않는다.

선택 뒤 추가로 생성/유입된 실물은 포함하지 않는다. 선택한 실물이 원래 사각형 밖으로 이동해도 같은 Entity를 대상으로 진행하지만, 실제 판단/픽업 시점의 바닥 자격은 계속 필요하다. 지속 영역/영역 해제 상태는 없다. 여러 품목을 필터 없이 각각의 현재 품목으로 요청한다.

범위 선택은 이전 Synchronization의 공간 인덱스를 원본으로 사용하지 않고 현재 ECS의 실물과 벨트 좌표를 읽는다. 같은 틱 EndBuilding의 신설/철거 이후 Decision과 최종 인계도 현재 원본으로 자격을 확인한다. 조회용 임시 자료는 호출 종료 시 해제하며 공유 인덱스/Fence/영속 캐시를 추가하지 않는다.

## 접수/중복/취소

범위 내 발급 순서는 Entity Index/Version 순서로 고정하고 각 요청에는 기존 World 접수 순번을 부여한다. 이 정렬은 범위 요청의 발급 순서를 정할 뿐 수동 우선순위를 추가하지 않는다. 선택분 전체의 번호를 발급할 수 있는지 먼저 검사하여 번호 0/소진 때문에 일부만 접수되는 것을 막는다. 이후의 개별 요청은 현재 자격에 따라 독립적으로 승인/거부하며 범위 전체 rollback을 하지 않는다.

겹치는 범위/단일 요청/기존 자동 회수는 같은 실물 키를 사용한다. 기존 유효 root 또는 같은 ECB에서 생성한 root를 Existing으로 공유하며 새 root의 결과 참조는 같은 EndSimulation ECB에서 remap한다. Reservation의 기존 실물 중재로 한 아이템은 한 수행자만 선택한다. 일반 회수는 영속 공간을 예약하지 않는다. 철거에 연결된 벨트 회수는 해당 운반분의 목적지 공간을 확보한다.

새 명시 회수 root의 HasExplicitRecoveryIntent는 Execution이 생성과 같은 ECB에 기록한다. 공개된 기존 root는 Execution의 CreationRecorded가 성공인 요청에 한해 Lifecycle이 내부 원본에 병합한다. 거부된 요청은 의도를 남기지 않는다. 같은 ECB의 새 root를 EntityManager로 읽지 않으며, 기존 root 전체의 과거 상태를 ECB Set으로 예약해 뒤의 명시 취소를 덮지 않는다. 외부 요청 결과와 새 root 공개는 기존 EndSimulation 경계를 유지한다.

기존 취소는 같은 틱의 미수행 행동을 차단하고 root/배정/화물을 정산한다. 같은 키 자동 생성 차단은 유지하며 유효한 새 단일/범위 생성 요청만 해제한다. 거부된 생성 요청은 차단을 해제하지 않는다. 선택이 계속 유지되는 영역이 없으므로 취소한 일반 바닥 실물을 다음 틱에 자동으로 다시 모집하지 않는다.

## 진행과 공개

네트워크 범위 밖이나 보관 공간 부족은 기존 작업 대기/재평가를 사용한다. 수행자의 현재 위치 네트워크, 같은 망의 대상/보관처, 실제 전체 경로와 기존 비공급 생성 순번 선택을 유지한다. 보관 드론의 수요 기반 출고도 기존 작업 자격을 소비한다.

작업/경로/배정과 요청 결과는 EndSimulation에 공개하고 다음 틱부터 사용한다. 공개 도착 뒤 자동 픽업/납품 요청을 접수한다. DroneTaskLifecycleApplySystem은 픽업에 성공한 바닥 실물의 삭제와 화물 수량 증가를 처리하며, 납품 성공량을 수납 측에 반영한다. 회수 출처는 Recovery이며 공사 현장에 직접 공급하는 품목으로 전용하지 않는다.

회수 root는 현재 실물이 유효하고 최초 자동 사유가 유효하거나 승인된 명시 의도의 일반 바닥 자격이 유효하면 계속 진행한다. 현장 취소로 SiteClearance 근거가 사라져도 HasExplicitRecoveryIntent가 있는 같은 실물은 일반 바닥 회수를 계속하며 root/생성 순번을 새로 만들지 않는다. 명시 의도가 없는 자동 단독 현장 정리는 종전처럼 현장 취소 뒤 종료한다. 드론 방출과 기존 철거 표시 입력의 자동 자격도 유지한다.

자동 회수 작업의 생성 판단은 활성 공사 현장과 `DroneRecoveryPending` 표시가 있는 실물이 모두 없으면 전체 실물 조회 전에 종료한다. 이어서 같은 실물 쿼리의 청크 순서와 청크 안의 실물 순서를 사용한다. 현장이 없으면 회수 표시가 없는 청크를 건너뛰고, 현장이 있으면 표시가 없는 실물은 회전한 현장 범위에 들어올 때만 자격과 생성 차단을 검사한다. 회수 표시와 현장 겹침이 함께 있으면 회수 표시의 사유를 적용한다.

일반 바닥 자격은 새 벨트 위에 놓이면 무효가 되고, 수납/파괴된 실물은 공통 자격 검사로 제외해 오래된 빈 작업/배정을 닫는다. 이미 실물을 인계한 화물은 기존 보존/보관 재배정을 유지한다. root의 명시 취소는 원래 사유와 병합된 사용자 의도 모두를 종료하며 기존 자동 생성 차단을 적용한다. 취소 뒤 유효한 재생성은 새 root를 사용한다.

## 후속 범위와 검증

클릭/드래그 입력과 작업 표시는 [월드 건설 입력](WorldConstructionInput.md) 및 [작업 표시](ResearchAndTaskPresentation.md)에 연결한다. 정거장 철거 재배치는 [정거장 철거 계약](DroneStationDemolition.md), 공사 취소 통합의 범위와 실행 근거는 [드론 통합 검증 이력](../Development/V2DomainVerificationHistory.md#드론-통합-검증)를 따른다. 수동 우선순위/일시 중단/재개와 전체 바닥 자동 회수는 이 기능의 범위에서 제외한다.

기존 DroneTaskRequestTests에 일회 선택/경계/중복 remap/벨트와 무효 실물 제외/접수 소진/취소 재요청/소유권과 소멸 정리를 추가했다. DroneDeliveryTests는 실제 경로/이동/공개 도착/인계를 사용해 네트워크와 공간 대기 뒤 같은 실물의 보관 및 픽업 전 새 벨트 입력의 거부를 검사한다. 네트워크 범위는 fixture 입력이며 Play Mode/Player/성능/전체 Burst AOT의 증거와 구분한다.

현장 취소의 명시 의도 보존 회귀는 신규/기존 자동 root 두 경우에서 수정 전 root가 사라져 2/2 실패했다. 실제 ConstructionCancelCommandSystem/EndCommand 뒤 같은 root/생성 순번이 유지되고 실제 비행/픽업/보관으로 같은 실물이 이동하는지 확인한다. 자동 단독 현장 정리의 종료, 거부 요청의 의도 미병합, 회수 생성/취소 순서에 따른 이전 root 재활성화 방지도 기존 fixture에서 검사한다.
