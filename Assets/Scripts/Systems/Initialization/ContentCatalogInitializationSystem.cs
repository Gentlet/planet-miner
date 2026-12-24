using System;
using Unity.Entities;

/// <summary>기본 World와 복원 후보가 각각 소유한다. 검증이 끝난 표만 설정 초기화 전에 한 번 공개한다.</summary>
[UpdateInGroup(typeof(InitializationSystemGroup), OrderFirst = true)]
public partial class ContentCatalogInitializationSystem : SystemBase
{
    internal ContentCatalog Catalog { get; private set; }

    protected override void OnUpdate()
    {
        Initialize(ContentCatalogLoader.ReadResource);
    }

    internal void Initialize(Func<string, string> read)
    {
        // 초기화는 한 번만 시도하며 실패한 World는 표 없이 Fatal 상태를 유지한다.
        Enabled = false;
        if (Catalog != null || SimulationFailureUtility.HasFatalError(EntityManager))
        {
            return;
        }

        try
        {
            var catalog = ContentCatalogLoader.Load(read);
            // 사전 등록 품목이 같은 번호를 다른 품목으로 해석하면 뒤의 레시피와 저장 복원도 달라진다.
            ItemConfigInitSystem.ReadRegisteredItemIds(EntityManager, catalog);
            Catalog = catalog;
        }
        catch (Exception error)
        {
            SimulationFailureUtility.RecordInitializationFailure(EntityManager,
                $"[ContentCatalogInitializationSystem] {error.Message} Game simulation stopped.",
                "Content catalog initialization failed.");
        }
    }
}
