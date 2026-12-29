# 검증 자료를 다시 확인하는 법

여기는 개발자용 재검사 자료다. 모드는 [설치 폴더](../Release/sounding/) 하나만 쓰고, 외부 제작 도구는 [ModKit 1.2.1 휴대판](../ModKit-1.2.1.zip)과 [시작 안내](../../Tools/ModKit/StartHere.md)를 사용한다. [검증 색인 / 보관 002](../Archive.md)은 인터넷 연결 없이 브라우저에서 열린다.

## 새로 실행하지 않고 보는 자료

- [검증 기록](../Verification.md)에서 정적 분석, Unity 컴파일, EditMode 결과, 저장 장면 Play, Windows 개발 Player를 각각 구분했다. [실패 이력 / 보관 029](../Archive.md)의 `passingFiles`는 사례명과 후속 시험을 연결한다. 다른 인수로 바뀐 예제의 `earlierRepair`는 당시 같은 이름으로 통과한 기록이다.
- [상시 시험 집계](../Evidence/Verified-Game.json)와 [별도 시험 집계](../Evidence/Verified-External.json)는 Unity CLI의 필터별 접수, 상태, 결과와 파일의 SHA-256을 묶어 둔 것이다. `Before`는 앞선 실행을 가리킬 수 있다. `Receipt`와 `Job`의 ID, 컴파일 상태, `Final`의 사례 이름과 총계를 함께 본다. CLI가 공유하는 `Final` 자체에는 작업 ID가 없다.
- [실행 전후 / 보관 005](../Archive.md)에는 실행마다 달라질 수 있는 게임/시험 코드, 예제와 설정, 어셈블리, ZIP을 기록했다. [검수 시점 목록 / 보관 004](../Archive.md)은 직접 읽은 파일의 내용을 대조하는 데 쓴다. 두 목록 모두 프로젝트 전체의 재현 환경을 나타내지는 않는다. 실행 자료의 경로와 해시는 그 시점의 파일 기준이다.
- [제작 설계](../Release/sounding/Guide.md)와 [주문별 계산](../Balance.md)을 비교한다. [수요 전개](Industry.py)와 [병렬 설비 계산](Lines.py)은 예상 수치다. 실제 게임 시스템으로 확인한 소비와 공급/납품 구간은 [캠페인 11건](../Evidence/Campaign14/Index.json)에서 확인한다.

## 기록만 재집계하기

다음 명령은 이 워크스페이스 루트에서 실행한다. 기존 기록을 읽어 표준 출력으로 내보내며 Unity나 게임을 기동하지 않는다. Python 3.11 이상을 권장한다.

```powershell
python -B -X utf8 ModSystemResults/Tools/CheckRuns.py Game15
python -B -X utf8 ModSystemResults/Tools/CheckRuns.py B14 Legacy14 Oracle14 Race5 Campaign14
python -B -X utf8 ModSystemResults/Tools/TraceFailures.py Game15 B14 Legacy14 Oracle14 Race5 Campaign14 CheckBridge Repairs RepairB7 RepairB12
```

- 첫째 줄이 프로젝트에 남은 시험이다. 둘째 줄이 별도 하니스다. 마지막 줄의 `CheckBridge`는 정상 체크포인트의 점유 검사이고 `Repairs`, `RepairB7`, `RepairB12`는 시험명/인수 변경 전의 재검사 자료다. 마지막 네 실행을 최종 합계에 더하지 않는다.
- [필터 목록](ExpectedFilters.json)의 71개와 별도 5개는 이번 검증을 위해 선택한 집합이다. [색인 생성기](BuildEvidence.py)는 이 목록을 원본에서 재집계한 결과와 대조한다. 누락, 중복, 해시 불일치가 있으면 멈춘다. [검증기 자체 시험](CheckEvidenceInputs.py)에서는 메모리의 복사본에서 입력을 교란한다.
- 다음 명령은 기존 자료를 재검사하고 로컬 색인, 브라우저 화면과 보고서를 다시 쓴다. 마지막 실행에는 Windows용 Edge 또는 Chrome과 Python Playwright가 필요하다. 별도 임시 프로필로 오프라인에서 열고 닫는다. 화면을 다시 생성하면 그 파일의 해시는 달라질 수 있다.

```powershell
python -B -X utf8 ModSystemResults/Tools/CheckEvidenceInputs.py
python -B -X utf8 ModSystemResults/Tools/BuildEvidence.py
python -B -X utf8 ModSystemResults/Tools/CheckEvidence.py
```

## 제작 도구와 ZIP

현재 ModKit은 [release.py](../../Tools/ModKit/release.py)로 새 ZIP을 만들고 [portable.py](../../Tools/ModKit/tests/portable.py)로 대조한다. [버전별 해시와 변경점](../Verification.md#현재-제작-도구-121)을 참고한다.

[BuildPlus.py](BuildPlus.py), [CheckPlus.py](CheckPlus.py), [CheckPortable.py](CheckPortable.py), [CheckDistribution.py](CheckDistribution.py)는 **ModKit 1.2.0 전용**이다. 당시의 소스와 증거가 필요하며 현재 소스로는 1.2.0과 일치하지 않는다. 아래는 당시 절차다.

[모드 묶음](Bundle.py)은 확장팩과 설치 구조를 만든다. 모드와 도구의 기존 ZIP을 덮어쓰지 않는다. [배포 대조](CheckDistribution.py)는 두 배포본과 원본, 이전 Unity 관측, [타일 공방](CheckTileStudio.py)의 다운로드와 [Editor 디코드](CompareAtlas.csx) 결과를 확인한다. PNG를 읽는 Pillow와 당시의 `Library/ModSystemValidation` 자료가 필요하다. 이 안의 `ToolTemp/LoaderCases`는 로더 재대조, `ToolTemp`에 보존된 일반 검사 샌드박스는 임시 재생성 ZIP 대조, `Legacy`와 `History-` 폴더는 저장 19개 해시 대조에 사용한다.

- [일반 배포 검사](CheckPortable.py)와 [저장 조합/타일 검사](CheckPlus.py)는 새 임시 폴더에 ZIP을 풀어 실행한다. 후자는 지정된 19개 시험 사본과 원본 해시가 있어야 한다. 두 검사 모두 결과 폴더 이름을 인수로 받으며 기존 결과가 있으면 진행하지 않는다. [기존 결과](../Evidence/ModKit/)만으로도 각 명령과 종료 코드를 확인할 수 있다.
- [타일 화면 검사](CheckTileStudio.py)와 [도감 검사](CheckHandbook.py)는 Edge와 Playwright를 사용한다. 검사 중 생성한 이미지를 실제 설치된 팩에 넣지 않는다. 타일 파일의 압축 해시는 픽셀이 같아도 다를 수 있다.
- `ModKit-1.1.0.zip`은 게임 검증 당시의 비교 자료다. [이전 배포본 1.2.0](../ModKit-1.2.0.zip)의 [당시 배포 결과](../Evidence/FinalDistribution.json)는 1.2.0의 전체 파일과 기존 관측 재대조 결과를 담고 있다.

## Unity 실행이 필요한 자료

[장면 검증 방법](SceneProbe.md)과 [전용 프로필 기록 / 보관 030](../Archive.md)을 먼저 확인한다. 현재 작업 폴더의 검증용 스크립트는 `Assets` 밖에 있다. 검증에 쓰인 전용 배치 Editor는 정상 종료했다. 실제 게임 프로필, 공용 설치 모드, 사용자 저장과 설정은 검증 입력이 아니다.

| 범위 | 유지한 코드와 결과 |
| --- | --- |
| 생산과 복원 | [캠페인](ExpandedCampaignTests.cs) / [구형 저장](SessionBLegacyTests.cs) / [외부 프로세스의 파일 교체](SessionBWriterRaceTests.cs) / [팩 검사기 대조](../../Tools/ModKit/tests/ModKitLoaderTests.cs) |
| 시드와 수치 | [생성 표본](ReleaseSurveyTests.cs) / [전력 기준값 대조](PowerBudgetCasesTests.cs) / [넓은 수치 범위](WidePowerCases.py) |
| 장면과 Player | [장면 검사](SessionBSceneProbe.cs) / [체크포인트 점유 검사](SessionBCheckpoints.cs) / [빌드](SessionBBuild.cs) / [실행기](RunPlayer.ps1) |
| 이미지 | [Unity 아틀라스 생성](SessionBAtlasBuilder.cs) / [공방 다운로드 대조](../Evidence/TileStudioUnity.json) |

`.inc` 파일은 검증 코드를 작성할 때의 발췌 자료다. 현재 실행 입력은 위 C# 파일과 각 실행 기록을 기준으로 한다. 이전 실패나 중간 빌드의 원본을 최종 판정으로 바꾸지 않는다. [정리 후 상태 / 보관 031](../Archive.md)에서 시험용 임시 파일과 실제 프로젝트 파일을 구분할 수 있다.
