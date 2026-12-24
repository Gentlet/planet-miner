using Unity.Collections;

/// <summary>
/// 역할·목적: 품목 종류를 Burst 경로의 오류 메시지에서 쓸 FixedString32Bytes 이름으로 변환한다.
/// 입력·출력: 기본 품목은 기존 이름, 팩 품목은 인덱스로 표기한다. 품목 설정의 존재/유효성을 검증하는 함수는 아니다.
/// 이용·수명: 아이템 생성·환급 등의 진단 호출자가 사용하며 관리 문자열 할당이나 ECS 상태 변경을 하지 않는다.
/// </summary>
public static class ItemTypeExtensions
{
    public static FixedString32Bytes ToFixedString(this ItemIndex type)
    {
        switch (type.Value)
        {
            case (int)BuiltInItemEnum.Iron_Ore: return (FixedString32Bytes)"Iron_Ore";
            case (int)BuiltInItemEnum.Copper_Ore: return (FixedString32Bytes)"Copper_Ore";
            case (int)BuiltInItemEnum.Coal: return (FixedString32Bytes)"Coal";
            case (int)BuiltInItemEnum.Stone: return (FixedString32Bytes)"Stone";
            case (int)BuiltInItemEnum.Iron: return (FixedString32Bytes)"Iron";
            case (int)BuiltInItemEnum.Copper: return (FixedString32Bytes)"Copper";
            case (int)BuiltInItemEnum.Iron_Stick: return (FixedString32Bytes)"Iron_Stick";
            case (int)BuiltInItemEnum.Copper_Stick: return (FixedString32Bytes)"Copper_Stick";
            case (int)BuiltInItemEnum.Drone: return (FixedString32Bytes)"Drone";
            case 0: return (FixedString32Bytes)"None";
            default:
                var name = (FixedString32Bytes)"Item #";
                name.Append(type.Value);
                return name;
        }
    }
}
