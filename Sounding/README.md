# 심층 측선 / Sounding 1.0.0

세 곳의 심층 관측소를 하나의 전력망에 연결하는 Planet Miner 외부 콘텐츠 팩이다. 지중 호박을 찾아 벨트를 멀리 뻗을지, 가까운 석탄과 돌을 합성할지 선택한다. 세 동분을 모두 합성 경로로 조달하면 직접 채취보다 작업 에너지가 약 89% 더 든다. 마지막 위상 교정대에서는 두 유체의 공급과 자이로 반출 속도를 함께 맞춘다.

**[배포 ZIP](Sounding-1.0.0.zip) / [바로 설치할 폴더](Mod/sounding/) / [처음 시작하기](Mod/sounding/README.md) / [그림 도감 열기](Mod/sounding/Handbook.html)**

설치에는 ZIP을 풀어 얻은 `sounding` 폴더 하나만 필요하다. 저장 슬롯은 하나이며 팩 내용이 바뀌면 불러오기가 제한된다. 기존 진행은 게임을 종료한 뒤 슬롯과 원래 팩을 별도로 보관하고 빈 슬롯에서 시작한다. 본 작업에서는 사용자 Mods와 저장에 설치하지 않았다.

![건물, 아이템, 유체를 두 지형과 여러 축척에서 비교한 시트](Art/Proof.png)

## 읽는 순서

| 목적 | 자료 |
| --- | --- |
| 생산 라인 설계 | [기획서와 공정도](Reports/Design.md) / [품목, 레시피와 연구 해금](Mod/sounding/Guide.md) / [원본 데이터](Mod/sounding/manifest.json) |
| 주문량과 동력 계산 | [계산 가정, 3가지 경로, 건설비와 병목](Reports/Balance.md) / [도감 미리보기](Art/Handbook.png) / [작은 창](Art/Narrow.png) |
| 외부 제작 경험 | [허용 조합, 문서 차이, 결함 후보와 개선 순서](Reports/Authoring.md) |
| 실행 근거와 수정 | [검증 범위와 결과](Reports/Verification.md) / [독립 검수와 반영](Reports/Review.md) |
| 배포 대조 | [ZIP과 파일별 SHA-256](Evidence/Package.json) / [최종 해제본 / 보관 001](Archive.md) / [B4 Unity 시험 입력 / 보관 002](Archive.md) / [전체 결과물 SHA-256 / 보관 003](Archive.md) |
| Unity 기록 | [게임 데이터 동일성](Evidence/ReleaseComparison.json) / [B4 EditMode 9건 / 보관 004](Archive.md) / [기존 지형 3건 / 보관 005](Archive.md) / [측정치와 16개 시작 지역](Evidence/Final/) |

## 제작 자료와 재현 범위

게임 설치에는 아래 도구를 쓰지 않는다. 생성 도구는 이미 만들어진 파일을 다시 쓰므로 완성본을 열람할 때는 위 링크만 사용한다. 작업 기준은 이 저장소 루트와 본편 `8df579a3`이다.

- [author.py](Tools/author.py)는 manifest를 작성한다. 신규 원화 [광물과 제품](Art/goods.png), [생산 설비](Art/machines.png), [청색 단층대](Art/land.png), [호박 퇴적대](Art/shelf.png)는 [Split-Atlas.ps1](Tools/Split-Atlas.ps1)에서 Windows System.Drawing으로 분리한다. 배포판에는 개별 PNG만 들어간다.
- Python 3.13.15에서 [balance.py](Tools/balance.py)는 본편 표와 팩을 읽어 계산서를 만든다. [guide.py](Tools/guide.py)와 [도감 틀](Tools/handbook.tpl)은 제작표와 브라우저 도감을 만든다. [package_release.py](Tools/package_release.py)는 Pillow 13.0.0을 사용해 디코드, 참조, 압축, 해제 검사를 수행한다. 기존 해제본과 내용이 다르면 보호를 위해 중단한다. 배포 파일 목록과 해시로 해제 경로를 구분한다. 후속 Unity 실행은 시험 입력을 새 해제본 경로에 맞춰야 한다.
- [시험 코드 / 보관 006](Archive.md)는 실행 당시 이 워크스페이스의 `Assets/Editor/Tests`에서만 컴파일했다. 현재는 저장소 내 `Sounding/Tools`에 보관하며 Unity 자동 임포트 대상에서 제외된다. 경로 확인을 유지하고 이 프로젝트 절대 경로의 전용 Editor에서만 `SoundingPackTests`, `Phase4FloorBiomeGenerationTests` 필터를 각각 사용했다. [검증 기록](Reports/Verification.md)에 격리 방식과 미검증 범위를 적었다.
- 검증 절차에 사용한 Unity 스킬 자료는 `using-unity/SKILL.md`, `unity-cli.md`, `unity-pipeline.md`, `worktrees.md`, `projects-templates.md`, `integration-advanced.md`, `build-run-test.md`, `diagnostics-maintenance.md`와 Pipeline 패키지 참조 문서다. 원화는 `planetminer-visuals`와 `imagegen` 지침 및 실제 본편 스프라이트를 참고했다.
