using Unity.Entities;
using UnityEngine;

/// <summary>
/// 역할·목적: 아이템 프리팹 원형의 품목 식별 데이터를 베이킹에 제공한다.
/// 부착 대상: 프리팹 GameObject의 MonoBehaviour. ItemAuthoringBaker는 Dynamic 엔티티에 ItemIdentity만 추가한다.
/// 이용: ItemPrefabDatabaseAuthoring의 참조와 런타임 프리팹 검증/생성이 베이킹 결과를 사용한다.
/// 수명/경계: 런타임 생성자가 위치, 삭제 요청, 벨트 이동 및 건물 입고 결정의 초기 구성을 맡는다. Authoring 제거/재베이킹과 런타임 실물 삭제는 각각의 수명을 따른다.
/// </summary>
[DisallowMultipleComponent]
public class ItemAuthoring : MonoBehaviour
{
    [Tooltip("아이템 고유 식별 타입")]
    public BuiltInItemEnum Type;

    /// <summary>Unity 베이킹 시 원형에 품목 식별 정보만 추가한다.</summary>
    public class ItemAuthoringBaker : Baker<ItemAuthoring>
    {
        public override void Bake(ItemAuthoring authoring)
        {
            var entity = GetEntity(TransformUsageFlags.Dynamic);
            AddComponent(entity, new ItemIdentity(authoring.Type));
        }
    }
}
