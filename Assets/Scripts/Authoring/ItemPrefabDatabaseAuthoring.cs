using System;
using System.Collections.Generic;
using Unity.Entities;
using UnityEngine;

/// <summary>
/// 프리팹 데이터베이스 로드 모드.
/// </summary>
public enum ItemPrefabLoadMode
{
    InspectorList,
    ResourcesAutoLoad
}

/// <summary>
/// 역할·목적: Inspector 목록 또는 Resources/Prefabs/Item에서 품목→아이템 프리팹 DB를 베이킹한다.
/// 부착 대상: SubScene의 DB Authoring GameObject. Baker는 별도 DB 엔티티에 ItemPrefabDatabase/ItemPrefabElement를 게시한다.
/// 이용: PrefabDatabaseInitializationSystem이 원형의 ItemIdentity와 필수 구성을 검증한다. 월드 아이템 생성과 벨트 출고는 품목별 원형을 조회한다.
/// 수명/경계: 검증된 DB 참조는 World 수명 동안 불변으로 사용한다. 실물의 위치와 요청/이동 상태는 ItemLifecycleUtility가 초기화한다.
/// </summary>
[DisallowMultipleComponent]
public class ItemPrefabDatabaseAuthoring : MonoBehaviour
{
    [Tooltip("프리팹 로드 방식 설정 (인스펙터 직접 지정 vs Resources 폴더 자동 탐색)")]
    public ItemPrefabLoadMode LoadMode = ItemPrefabLoadMode.InspectorList;

    /// <summary>Inspector에서 품목 enum과 원형 GameObject를 연결하는 베이킹 입력 값. 월드 실물 참조가 아니다.</summary>
    [System.Serializable]
    public struct ItemPrefabEntry
    {
        public BuiltInItemEnum Type;
        public GameObject Prefab;

        public ItemPrefabEntry(BuiltInItemEnum type, GameObject prefab)
        {
            Type = type;
            Prefab = prefab;
        }
    }

    [Tooltip("인스펙터 목록 등록 방식 사용 시 아이템 프리팹 리스트")]
    public List<ItemPrefabEntry> Prefabs = new List<ItemPrefabEntry>();

    /// <summary>
    /// Resources/Prefabs/Item 폴더에서 프리팹을 탐색하여 목록을 자동으로 채웁니다.
    /// </summary>
    [ContextMenu("Populate From Resources")]
    public void PopulateFromResources()
    {
        Prefabs.Clear();
        Prefabs.AddRange(DiscoverResourcePrefabs());
    }

    /// <summary>Editor 도구와 Baker가 선택한 로드 모드의 원형 등록 입력을 공유한다.</summary>
    public IEnumerable<ItemPrefabEntry> GetRegisteredPrefabs()
    {
        var entries = LoadMode == ItemPrefabLoadMode.ResourcesAutoLoad ? DiscoverResourcePrefabs() : Prefabs;
        foreach (var entry in entries)
        {
            if (entry.Prefab == null)
            {
                continue;
            }

            if (entry.Type != BuiltInItemEnum.None)
            {
                yield return entry;
            }
        }
    }

    private static IEnumerable<ItemPrefabEntry> DiscoverResourcePrefabs()
    {
        var loadedPrefabs = Resources.LoadAll<GameObject>("Prefabs/Item");
        if (loadedPrefabs == null)
        {
            yield break;
        }

        foreach (var prefab in loadedPrefabs)
        {
            string normalizedName = prefab.name.Replace(" Item", "").Trim().Replace(" ", "_");
            if (Enum.TryParse<BuiltInItemEnum>(normalizedName, true, out var itemType) && itemType != BuiltInItemEnum.None)
            {
                yield return new ItemPrefabEntry(itemType, prefab);
            }
        }
    }

    /// <summary>선택된 로드 모드의 원형을 Dynamic 엔티티 참조로 등록한다. 이름 추정/목록 입력과 런타임 DB 검증을 구분한다.</summary>
    public class ItemPrefabDatabaseBaker : Baker<ItemPrefabDatabaseAuthoring>
    {
        public override void Bake(ItemPrefabDatabaseAuthoring authoring)
        {
            var entity = GetEntity(TransformUsageFlags.None);
            AddComponent<ItemPrefabDatabase>(entity);
            var buffer = AddBuffer<ItemPrefabElement>(entity);

            foreach (var entry in authoring.GetRegisteredPrefabs())
            {
                Entity prefabEntity = GetEntity(entry.Prefab, TransformUsageFlags.Dynamic);
                buffer.Add(new ItemPrefabElement(entry.Type, prefabEntity));
            }
        }
    }
}
