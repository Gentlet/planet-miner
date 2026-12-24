using Unity.Entities;

/// <summary>기본 프리팹의 Inspector 직렬화와 기존 저장 번호를 보존한다. 외부 품목은 여기에 추가하지 않는다.</summary>
public enum BuiltInItemEnum : byte
{
    None = 0,
    Iron_Ore = 1,
    Copper_Ore = 2,
    Coal = 3,
    Stone = 4,
    Iron = 5,
    Copper = 6,
    Iron_Stick = 7,
    Copper_Stick = 8,
    Drone = 9
}

/// <summary>
/// ItemRegistry의 World 전용 인덱스. 0은 비어 있는 슬롯이며 팩 품목은 기본 품목 뒤에 영구 키 순으로 배정한다.
/// 실물, 예약 및 요청이 같은 인덱스를 사용한다. 저장할 때는 대상 World의 품목 키로 변환한다.
/// </summary>
public readonly struct ItemIndex : System.IEquatable<ItemIndex>, System.IComparable<ItemIndex>
{
    public readonly int Value;
    public const int BuiltInCount = (int)BuiltInItemEnum.Drone;
    public static ItemIndex None => default;
    public static ItemIndex Iron_Ore => BuiltInItemEnum.Iron_Ore;
    public static ItemIndex Copper_Ore => BuiltInItemEnum.Copper_Ore;
    public static ItemIndex Coal => BuiltInItemEnum.Coal;
    public static ItemIndex Stone => BuiltInItemEnum.Stone;
    public static ItemIndex Iron => BuiltInItemEnum.Iron;
    public static ItemIndex Copper => BuiltInItemEnum.Copper;
    public static ItemIndex Iron_Stick => BuiltInItemEnum.Iron_Stick;
    public static ItemIndex Copper_Stick => BuiltInItemEnum.Copper_Stick;
    public static ItemIndex Drone => BuiltInItemEnum.Drone;
    public bool IsBuiltIn => Value > 0 && Value <= BuiltInCount;

    private ItemIndex(int value) => Value = value;
    public static implicit operator ItemIndex(BuiltInItemEnum type) => new((int)type);
    public static explicit operator ItemIndex(int value) => new(value);
    public static explicit operator int(ItemIndex item) => item.Value;
    public static explicit operator uint(ItemIndex item) => (uint)item.Value;
    public static bool operator ==(ItemIndex left, ItemIndex right) => left.Value == right.Value;
    public static bool operator !=(ItemIndex left, ItemIndex right) => left.Value != right.Value;
    public bool Equals(ItemIndex other) => Value == other.Value;
    public override bool Equals(object obj) => obj is ItemIndex item && Equals(item);
    public override int GetHashCode() => Value;
    public int CompareTo(ItemIndex other) => Value.CompareTo(other.Value);
    public override string ToString() => (uint)Value <= BuiltInCount ? ((BuiltInItemEnum)Value).ToString() : $"Item #{Value}";
}

/// <summary>
/// 역할·목적: 실물 아이템 하나의 품목 원본을 제공한다. 아이템 하나는 엔티티 하나로 유지한다.
/// 부착 엔티티: 베이킹된 아이템 프리팹과 그 프리팹에서 인스턴스화한 런타임 아이템 실물이다.
/// 생성: ItemAuthoring.Baker가 프리팹에 붙이고 ItemLifecycleUtility가 등록된 프리팹을 인스턴스화하면서 요청 품목으로 설정한다.
/// 이용: ItemLifecycleApplySystem(StateApply)의 생성·삭제, 채굴/제작·입출고·드론의 품목 검사, ItemSpatialSyncSystem(Synchronization)의 실물 조회가 읽는다.
/// 제거: 실물 엔티티 삭제 시 함께 제거한다. 소유자 이동으로 품목을 바꾸거나 다른 실물을 생성하지 않는다.
/// </summary>
public struct ItemIdentity : IComponentData
{
    public ItemIndex Type;

    public ItemIdentity(ItemIndex type)
    {
        Type = type;
    }
}
