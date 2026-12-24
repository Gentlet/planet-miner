using Unity.Entities;

/// <summary>
/// 역할·목적: 전체 허용·Whitelist·Blacklist의 품목 필터 해석 방식을 구분한다.
/// 부착 엔티티: 열거형 자체는 부착하지 않고 StorageFilter.Mode 값으로 사용한다.
/// 생성·이용: BuildingLifecycleUtility/CrafterRecipeCommandSystem이 설정하며 입고·드론 보관 검사에서 StorageFilter.IsItemAllowed가 해석한다.
/// 제거: StorageFilter 갱신·소유자 삭제의 수명을 따른다.
/// </summary>
public enum StorageFilterMode : byte
{
    AllowAll,   // 모든 아이템 허용
    Whitelist,  // FilterMask에 지정된 아이템만 허용
    Blacklist   // FilterMask에 지정된 아이템 차단
}

/// <summary>
/// 실제로 선택된 가장 큰 품목까지만 64개씩 확장한다. 설정 이전의 초안, 요청, 예약과 본체는
/// 서로 독립적인 값 복사본을 소유하므로 World 밖에서 해제할 버퍼나 공유 포인터가 없다.
/// 품목 등록 한도는 초기화에서 Capacity와 함께 검사한다.
/// </summary>
public struct ItemMask : System.IEquatable<ItemMask>
{
    private Unity.Collections.FixedList128Bytes<ulong> _words;
    public static int Capacity => default(Unity.Collections.FixedList128Bytes<ulong>).Capacity * 64;
    public bool IsEmpty => _words.Length == 0;

    public static ItemMask All()
    {
        ItemMask mask = default;
        while (mask._words.Length < mask._words.Capacity)
        {
            mask._words.Add(ulong.MaxValue);
        }
        return mask;
    }

    public bool IsSet(int index)
    {
        int block = index >> 6;
        return (uint)block < (uint)_words.Length && (_words[block] & (1UL << (index & 63))) != 0;
    }

    public void Set(int index, bool value)
    {
        if ((uint)index >= (uint)Capacity)
        {
            return;
        }
        int block = index >> 6;
        ulong bit = 1UL << (index & 63);
        if (value)
        {
            while (_words.Length <= block)
            {
                _words.Add(0);
            }
            _words[block] |= bit;
        }
        else if (block < _words.Length)
        {
            _words[block] &= ~bit;
            // 마지막 선택을 지우면 같은 선택을 가진 두 마스크의 길이도 같아야 한다.
            while (_words.Length > 0 && _words[_words.Length - 1] == 0)
            {
                _words.Length--;
            }
        }
    }

    public bool IsSubsetOf(in ItemMask other)
    {
        if (_words.Length > other._words.Length)
        {
            return false;
        }
        for (int i = 0; i < _words.Length; i++)
        {
            if ((_words[i] & ~other._words[i]) != 0)
            {
                return false;
            }
        }
        return true;
    }

    public bool Equals(ItemMask other) => _words.Equals(other._words);
}

/// <summary>
/// 역할·목적: 보관 건물이 수용할 품목을 Mode와 품목 Mask로 제한한다.
/// 부착 엔티티: 품목 필터가 필요한 보관/제작 건물 엔티티다. 일반 보관은 AllowAll을 사용하며 컴포넌트가 없는 검사 경로도 허용한다.
/// 생성: BuildingLifecycleUtility가 일반 보관 필터 또는 Crafter 빈 Whitelist를 붙인다.
/// 이용: BuildingItemInputDecisionSystem(Decision), BuildingStorageInputReservationSystem(Reservation), 드론 보관 Utility가 허용 품목을 검사한다. CrafterRecipeCommandSystem(Command)이 레시피 변경 때 갱신한다.
/// 제거: 레시피 변경으로 값이 재작성되며 컴포넌트는 건물 삭제 시 함께 제거한다.
/// </summary>
public struct StorageFilter : IComponentData
{
    public StorageFilterMode Mode;
    public ItemMask Mask;

    public StorageFilter(StorageFilterMode mode)
    {
        Mode = mode;
        Mask = default;
    }

    /// <summary>
    /// 지정된 아이템이 현재 필터 규칙에 의해 허용되는지 판정.
    /// </summary>
    public bool IsItemAllowed(ItemIndex itemType)
    {
        return Mode switch
        {
            StorageFilterMode.AllowAll => true,
            StorageFilterMode.Whitelist => Mask.IsSet((int)itemType),
            StorageFilterMode.Blacklist => !Mask.IsSet((int)itemType),
            _ => true
        };
    }
}
