# 수동 저장과 후보 World 복원

## 슬롯과 호환

- `GameSessionStartView`가 메뉴의 `GameSessionStartPending`을 소유한다. 새 게임은 기존 시작 절차를 연다. 이어하기는 현재 슬롯을 다시 읽고 후보 World 검사를 통과한 뒤에만 교체한다.
- `GameSaveSlot`은 `Application.persistentDataPath/Saves/slot-01.sav` 한 슬롯을 사용한다. `GameSaveContainer`는 PMGZ/GZip/SHA-256, `GameWorldBinarySnapshot`은 PMSV/스키마 15를 사용한다. `GameSaveSlot.ContentVersion`과 `WorldGeneratorVersion`도 일치해야 한다. `slot-01.json`만 있으면 빈 슬롯이다. 구형 바이너리는 미지원 상태로 표시한다.
- 슬롯 잠금 아래 `.sav.tmp`를 쓰고 플러시한 뒤 제품 Reader로 확인한다. 최초 파일은 이동하고 기존 파일은 원자적으로 교체한다. `.bak`는 자동 사용하지 않는다. 손상 파일과 이전 스키마는 확인 뒤에 덮어쓸 수 있다. 새 게임에서 이전 슬롯을 덮거나 관측한 파일이 달라졌으면 확인하고 잠금 안에서 해시를 다시 비교한다. 미지원 컨테이너/이후 스키마/콘텐츠 또는 생성 버전 불일치/접근 오류는 기존 파일을 보존한다.
- 캡처 대기/파일 쓰기 동안 저장/종료를 잠근다. HUD를 껐다 켜도 접수 상태와 결과를 World/세션 기준으로 이어간다. 파일 교체 성공 후만 완료를 표시한다.

## 스냅샷과 공개

- `GameSimulationGroup.TickCompleted`가 EndSimulation과 Synchronization 이후 호출되면 `GameWorldCapture`가 완료 틱을 한 번 복사한다. 슬롯 Writer는 복사본의 압축과 쓰기를 맡는다. 실제 시작 장면에 연결된 호출자는 `GameSessionStartView`다.
- 완료 청크는 Tracker와 미수신 완료 알림을 합친다. 고갈 청크도 포함한다. 생성 대기는 완료 좌표를 제외하고 복원 뒤 기존 Command 큐에 넣는다.
- 건물/벨트 배치와 진행도, 슬롯/필터, 생산/발전 잔량, 연구/보상, 공사/예정 설정, 유체원/공동 망 잔량, 지하 쌍을 보존한다. 설정/전력 배정/표시/인덱스는 재구성한다. 레시피 입력 슬롯은 해금과 건물 ID를 검사해 구성한다. 벨트는 셀 용량과 인접 간격을 캡처와 복원에서 검증하며 비활성 지하 출구의 실물도 포함한다.
- 드론과 관련 엔티티는 스냅샷 저장 ID로 연결한다. 0은 빈 참조, 삭제 참조는 삭제 ID를 공유한다. 화물/위치/배터리 소수분/미반영 이동/행동 번호/순번/개별 예약과 미인계량을 보존한다. 이미 공개한 수량은 재합산하지 않는다. 외부 행동의 복원 전용 결과는 기존 Decision 정리 경로에 인계한다. 철거 작업은 진행 기록과 환급 버퍼를 처음부터 가져야 하며 빈 환급 버퍼도 유효하다.
- 드론 데이터는 `GameDroneSaveSchema`에 등록한 타입과 `GameDroneBinaryLayout`에 명시한 필드만 저장한다. 자동 행동 소유 표식과 이미 소비한 실물에서 넘어온 화물은 보존한다. 화면의 이전 세션 토큰은 이어받지 않는다.
- 정거장 이관의 고정 멤버/단계/미소비 요청과 수납 결과를 보존한다. 공개 전 정박의 양방향 참조와 정박 슬롯 -1, 전용 슬롯 예약 위치/수량과 이관 멤버의 연결을 검사한다.
- `GameLoadWorldPreparation`과 `GameWorldRestore`는 별도 World에서 설정/프리팹, 원본/참조/양방향 관계, 슬롯/예약 합계, 점유를 검사한다. 런타임 프리팹의 장면 수명을 분리하고 인덱스를 재구축한 뒤 PlayerLoop와 기본 World를 교체한다. 실패 시 현재 World와 슬롯을 보존한다. 성공한 복원은 초기 청크/지급을 다시 넣지 않는다.

이 영역의 저장/복원 전용 테스트는 `22ebb78c`에서 제거됐다. 현재 `GameSessionStartViewTests` 및 유체/지하 운송 테스트의 범위를 전체 저장 왕복 증거로 확대하지 않는다. [과거 결과](../History/README.md)
