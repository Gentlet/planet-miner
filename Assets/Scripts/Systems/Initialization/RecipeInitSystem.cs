using System;
using PlanetMiner.Config;
using Unity.Entities;

/// <summary>
/// 역할/목적: Initialization에서 레시피와 재료/출력 목록을 새로 게시하거나 사전 등록 원본을 검증/보존한다.
/// 입력/생성: 건물 설정 게시 후 각 레시피의 제작 건물과 품목/유체 참조를 검증한다.
/// 출력/소유권: 새 RecipeRegistry와 세 버퍼를 즉시 게시한다. 사전 등록 경로는 버퍼/품목/출력/필수 ID를 확인하고 원본을 보존하며 중복 게시 API 호출은 거부한다.
/// 이용: 레시피 Command, 제작 Decision/Execution과 입력 슬롯/검증 경계가 읽기 전용 설정을 이용한다.
/// 정리·가시화: 성공 후 시스템을 비활성화하고 설정 엔티티는 World 수명 동안 보존한다. ECB와 런타임 설정 교체를 사용하지 않는다.
/// 실패: 파싱/게시 검증 오류는 로그와 즉시 SimulationFatalError로 게임 시뮬레이션을 차단하고 재시도하지 않는다.
/// </summary>
[UpdateInGroup(typeof(InitializationSystemGroup))]
[UpdateAfter(typeof(BuildingConfigInitSystem))]
public partial class RecipeInitSystem : SystemBase
{
    protected override void OnUpdate()
    {
        if (SimulationFailureUtility.HasFatalError(EntityManager))
        {
            Enabled = false;
            return;
        }

        using var query = EntityManager.CreateEntityQuery(ComponentType.ReadOnly<RecipeRegistry>());
        int registered = query.CalculateEntityCount();
        if (registered > 1)
        {
            ReportFailure(EntityManager, "Duplicate RecipeRegistry.");
            Enabled = false;
            return;
        }
        if (registered == 1)
        {
            if (World.GetExistingSystemManaged<ContentCatalogInitializationSystem>()?.Packs != null)
            {
                ReportFailure(EntityManager, "Pre-registered recipe configuration would replace pack recipes.");
                Enabled = false;
                return;
            }
            Entity registryEntity = query.GetSingletonEntity();
            if (!EntityManager.HasBuffer<RecipeConfigElement>(registryEntity) ||
                !EntityManager.HasBuffer<RecipeIngredientElement>(registryEntity) ||
                !EntityManager.HasBuffer<RecipeOutputElement>(registryEntity))
            {
                ReportFailure(EntityManager, "The pre-registered RecipeRegistry requires recipe, ingredient and output buffers.");
                Enabled = false;
                return;
            }

            try
            {
                var recipes = EntityManager.GetBuffer<RecipeConfigElement>(registryEntity, true);
                var ingredients = EntityManager.GetBuffer<RecipeIngredientElement>(registryEntity, true);
                var outputs = EntityManager.GetBuffer<RecipeOutputElement>(registryEntity, true);
                // 원본 행과 순서를 보존한 초기화용 복사본으로 공통 검증을 수행한다.
                var config = new RecipeConfigData();
                foreach (var recipe in recipes)
                {
                    config.Recipes.Add(recipe);
                }
                foreach (var ingredient in ingredients)
                {
                    config.Ingredients.Add(ingredient);
                }
                foreach (var output in outputs)
                {
                    config.Outputs.Add(output);
                }
                if (EntityManager.HasBuffer<RecipeStartCheckElement>(registryEntity))
                {
                    foreach (var check in EntityManager.GetBuffer<RecipeStartCheckElement>(registryEntity, true))
                    {
                        config.Checks.Add(check);
                    }
                }
                RecipeConfigLoader.ValidateConfig(config);
                RecipeConfigLoader.ValidateRequiredRecipes(config);
                RecipeConfigLoader.ValidateItemSlots(EntityManager, config);
                RecipeConfigLoader.ValidateCraftingBuildings(EntityManager, config);
                RecipeConfigLoader.ValidateFluidReferences(EntityManager, config);
            }
            catch (ArgumentException exception)
            {
                ReportFailure(EntityManager, exception.Message);
            }

            Enabled = false;
            return;
        }

        InitializeRecipeRegistry(EntityManager);
        Enabled = false;
    }

    /// <summary>
    /// 읽는 시스템을 실행하기 전 World당 한 번 게시한다. 사전 등록도 이 API를 사용한다.
    /// 기존 Registry가 있으면 입력을 읽거나 변경하기 전에 거부한다. 실행 중 교체/삭제는 지원하지 않는다.
    /// 반환 엔티티와 버퍼는 World가 소유하므로 호출자와 Init 시스템은 따로 해제하지 않는다.
    /// 입력 검증 실패는 설정을 게시하지 않고 중단 오류를 남긴 뒤 Entity.Null을 반환한다.
    /// </summary>
    public static Entity InitializeRecipeRegistry(EntityManager entityManager, string jsonOverride = null)
    {
        using var query = entityManager.CreateEntityQuery(ComponentType.ReadOnly<RecipeRegistry>());
        if (!query.IsEmptyIgnoreFilter)
        {
            throw new InvalidOperationException("RecipeRegistry is already registered. Runtime replacement is not supported.");
        }

        try
        {
            var itemIds = ItemConfigInitSystem.ReadRegisteredItemIds(entityManager);
            var content = entityManager.World.GetExistingSystemManaged<ContentCatalogInitializationSystem>();
            if (content?.Recipes != null)
            {
                if (jsonOverride != null)
                {
                    throw new InvalidOperationException("Cannot replace pack recipes.");
                }
                return RecipeConfigLoader.PublishConfig(entityManager, content.Recipes);
            }
            var config = jsonOverride == null
                ? RecipeConfigLoader.LoadFromResources(itemIds: itemIds)
                : RecipeConfigLoader.ParseJson(jsonOverride, itemIds);
            if (jsonOverride != null)
            {
                RecipeConfigLoader.ValidateRequiredRecipes(config);
            }
            return RecipeConfigLoader.PublishConfig(entityManager, config);
        }
        catch (Exception exception)
        {
            ReportFailure(entityManager, exception.Message);
            return Entity.Null;
        }
    }

    private static void ReportFailure(EntityManager entityManager, string reason)
    {
        SimulationFailureUtility.RecordInitializationFailure(entityManager,
            $"[RecipeInitSystem] {reason} Game simulation stopped.",
            "Recipe initialization failed. See error log.");
    }
}
