# 로컬 모드의 번역

[로컬 모드](../LocalMods.md)의 원문은 각 정의에 적은 표시 이름과 설명이다. 한국어로 작성한 팩도 `translations` 없이 그대로 설치할 수 있다. 번역은 모드의 표시 문구에 적용한다. 기본 게임의 UI 문구와 숫자 형식은 유지한다.

## 플레이어 설정

모드 관리의 **모드 표시 언어**에서 고른 뒤 **검증 후 적용**을 누른다. 언어를 바꾸면 관리 화면의 제목과 설명이 바뀐다. 선택 중인 모드와 진행 중인 게임은 그대로 유지한다. 취소하면 파일에 쓰지 않는다. 검증과 적용이 성공하면 다음 타이틀 World부터 선택한 언어를 사용한다.

| 선택 | 사용하는 문구 |
| --- | --- |
| 원문 | 기본값이다. 팩 정의에 적힌 문구를 사용한다. |
| 시스템 언어 | 플랫폼이 한국어면 `ko`, 영어면 `en`을 선택한다. 다른 언어에서는 원문을 사용한다. |
| 한국어 | `ko` 번역을 사용한다. |
| English | `en` 번역을 사용한다. |

번역이 없는 필드는 원문을 유지한다. 이름만 번역해도 원래 설명은 그대로 표시된다.

## 작성 예시

[염수 처리 예제](../../Examples/Mods/saltworks/manifest.json)의 최상위 객체에 다음 `translations` 필드를 추가할 수 있다. 기존 `title`, `description`, 품목, 유체, 건물, 연구의 원문은 그대로 둔다.

```json
{
  "translations": {
    "ko": {
      "saltworks:item/salt": { "displayName": "결정염" }
    },
    "en": {
      "@pack": {
        "displayName": "Tidal Works",
        "description": "Collect and refine brine."
      },
      "saltworks:item/salt": { "displayName": "Salt" },
      "saltworks:fluid/brine": { "displayName": "Brine" },
      "saltworks:building/intake": { "displayName": "Brine intake" },
      "saltworks:research/salt": {
        "displayName": "Salt processing",
        "description": "Unlock a refinery and learn how to process brine."
      }
    }
  }
}
```

- 언어 키는 소문자 `ko`와 `en`이다. 대상은 같은 팩의 `items`, `buildings`, `fluids`, `biomes`, `recipes`, `researches`, `goals`에 선언한 영구 키다. 기본 콘텐츠와 다른 팩의 키를 덮어쓸 수 없다.
- 각 대상에는 원문에 실제로 있는 `displayName`과 `description` 중 하나 이상을 쓴다. 레시피 이름을 번역하려면 레시피에 먼저 `displayName`을 지정한다. `@pack`은 팩 자체를 가리키며 `displayName`은 매니페스트의 `title`에 대응한다.
- 일반 정의의 이름은 UTF-8 125바이트, 설명은 509바이트까지 허용한다. 팩 제목은 120바이트, 팩 설명은 500바이트까지다. 공백뿐인 문자열, 제어 문자와 `<`는 허용하지 않는다. 번역을 포함한 매니페스트 전체에 기존 크기 제한을 적용한다.
- 원문과 모든 언어를 검증한다. 현재 선택하지 않은 언어의 오류도 파일과 JSON 위치를 보고 고쳐야 한다. 숫자, 키, 재료, 해금 조건을 번역으로 교체할 수 없다.

## 저장과 적용 경계

`ModSource.Read`는 번역 선택을 적용하기 전에 전체 매니페스트와 참조한 이미지로 지문을 계산한다. 그 뒤 `ModLocalization`이 후보에서만 사용할 JSON의 표시 문자열을 바꾼다. 실행 중인 World와 다른 후보의 이름은 바뀌지 않는다. 언어 선택은 [저장](SaveLoad.md)의 키, ID, 팩 지문에 영향을 주지 않는다. 번역 문구를 직접 편집하는 경우에는 매니페스트 내용이 바뀌어 지문도 바뀐다.

`ModSelection`은 모드 폴더 옆의 `disabled-mods.json`에 비활성 목록과 언어를 함께 저장한다. 원문은 종전의 문자열 배열을 유지하고 다른 선택은 `{"format":2,"disabled":[],"language":"en"}` 형식으로 저장한다. 언어 값은 `auto`, `ko`, `en`이다. 배열만 읽는 이전 실행 파일로 돌아가려면 먼저 **원문**으로 적용한다. 손상된 선택 파일은 복구 화면을 여는 것만으로 덮어쓰지 않는다.

후보 World를 준비하면 그때 선택한 언어를 기록한다. 검증 중에 초안의 언어가 달라진 경우에는 팩 지문이 일치하더라도 미리보기와 타이틀 적용을 모두 거부한다. 기존 World와 선택 파일을 유지하고 바뀐 언어로 다시 검증한다.

선택 파일은 UTF-8로 쓰며 이전 UTF-8/16/32 BOM 형식도 읽는다. 해석할 수 없는 바이트는 손상으로 처리한다. 잘못된 문자 때문에 끄기로 한 폴더가 다시 켜지지 않도록 복구 초안은 모든 팩을 끈 상태로 시작한다. 다른 창이나 프로세스가 선택 파일을 바꿨다면 [새로고침 후 다시 선택한다](../LocalMods.md#모드-관리).

플랫폼 언어는 메인 스레드에서 새 선택 초안을 만들 때 읽는다. `ModSelection.CheckInstalled`는 백그라운드에서 설치 파일과 저장 지문만 비교하며 Unity의 플랫폼 언어 API를 호출하지 않는다. `ModSource.Local`로 폴더만 직접 읽으면 원문을 사용한다.
