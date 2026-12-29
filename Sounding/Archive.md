# Sounding 원본 자료 위치

이전 실행의 원본 증거와 연결된 문서 원본은 **로컬 보관, 저장소에 포함되지 않음**. 프로젝트의 `Logs/ModArchive/` 아래에 다음 경로가 그대로 있다. 목록과 해시는 `Logs/ModArchive/manifest.csv`에서 확인할 수 있다. 본문 수치와 결과는 과거 기록이다. 현재 위치에 남긴 읽기용 문서는 보관 자료로 가는 링크만 이 목록 또는 별도 시험 입력으로 바꿨다. 이전 검증이나 패키지 생성을 다시 실행하지 않았다. 원본 경로를 요구하는 일회성 도구는 보관본을 별도 작업 사본에 복원한 뒤 사용한다.

## 1.0 검증 도구

현재 남긴 [1.1 캠페인 시험](../ModSystemResults/Tools/ExpandedCampaignTests.cs)은 1.0을 그대로 재현하지 않는다. 1.0 재현에는 보관한 `Sounding/Tools/SoundingPackTests.cs`와 같은 버전의 `Evidence/Unpacked/Mods/sounding`을 사용한다. 1.0은 전용 임시 경로와 클래스명, 이전 ID/순환 진단 문구, 직선 배치와 벨트 방향, 구형 취수기 배치, 단일 산출 처리, 스키마 17 및 SupplyRatio 착수 검사를 쓴다. 1.1에는 batch 검사, 모드 점검 경로와 목표 제출/복원, 비활성 건물 점유, 촉매와 부산물, 배치 보정 및 스키마 18 검사가 추가됐다.

| 번호 | 원래 상대 경로 |
| --- | --- |
| 001 | `Sounding/Evidence/Release-bbad37f79e112bec/Mods/sounding` |
| 002 | `Sounding/Evidence/Unpacked/Mods/sounding` |
| 003 | `Sounding/Evidence/Checksums.sha256` |
| 004 | `Sounding/Evidence/r8-final.json` |
| 005 | `Sounding/Evidence/floor-final.json` |
| 006 | `Sounding/Tools/SoundingPackTests.cs` |
| 007 | `Examples/Mods` |
| 008 | `Assets/Scripts` |
| 009 | `Assets/Editor/Tests` |
| 010 | `Sounding/Evidence/Final/AuthoringErrorsAreRejectedWithoutTouchingTheRelease.txt` |
| 011 | `Sounding/Evidence/Final/CalibratorWaitsAtPartialPowerAndStartsAtEightyPercent.txt` |
| 012 | `Sounding/Evidence/B4Package.json` |
| 013 | `Sounding/Evidence/Dependencies.sha256` |
| 014 | `Sounding/Evidence/Final/SelectionDetectsChangedImageAndManifestAndAcceptsExactPack.txt` |
| 015 | `Sounding/Evidence/ready.json` |
| 016 | `Sounding/Evidence/close.json` |
| 017 | `Sounding/Evidence/r8-compile.json` |
| 018 | `Sounding/Evidence/r8-editor.json` |
| 019 | `Sounding/Evidence/r8-receipt.json` |
| 020 | `Sounding/Evidence/r8-job.json` |
| 021 | `Sounding/Evidence/floor-receipt.json` |
| 022 | `Sounding/Evidence/floor-job.json` |
| 023 | `Sounding/Evidence/r8-console.json` |
| 024 | `Sounding/Evidence/console-errors.json` |
| 025 | `Sounding/Evidence/recent-warnings.json` |
| 026 | `Sounding/Evidence/Final/StartsTogetherWithFiveExamplePacks.txt` |
| 027 | `Sounding/Evidence/Final/GeneratesDepositsAndSourcesAndMinesEveryOre.txt` |
| 028 | `Sounding/Evidence/Final/SurveysNewBiomesAndSixteenStartingRegions.txt` |
| 029 | `Sounding/Evidence/Final/StoneAndNaturalBrineReachWafersByBeltsAndPipe.txt` |
| 030 | `Sounding/Evidence/r2-final.json` |
| 031 | `Sounding/Evidence/r3-final.json` |
| 032 | `Sounding/Evidence/r4-final.json` |
| 033 | `Sounding/Evidence/r6-final.json` |
| 034 | `Sounding/Evidence/r7-final.json` |
