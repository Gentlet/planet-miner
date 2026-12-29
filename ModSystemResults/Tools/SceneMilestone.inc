    private IEnumerator CompleteSectionMilestone()
    {
        var catalog = Content.Goals;
        var first = catalog.Definitions.Single(goal => goal.Key == "sounding:goal/section");
        var next = catalog.Definitions.Single(goal => goal.Key == "sounding:goal/echo");
        var waiting = Single<ModGoalBoard>();
        Check(waiting.GoalId == first.Id && waiting.Status == ModGoalStatusEnum.Waiting && waiting.Accepted == 0,
            "자재와 건물이 없을 때의 첫 목표 대기 판정을 확인할 수 없습니다.");
        CheckSectionProgress(first, next, 0, 0, false);
        var packs = Content.Packs;
        int millId = packs.Resolve("sounding:building/mill", ContentKindEnum.Building);
        int shaleRecipe = packs.Resolve("sounding:recipe/sift_shale", ContentKindEnum.Recipe);
        int gritRecipe = packs.Resolve("sounding:recipe/grit", ContentKindEnum.Recipe);
        int slateRecipe = packs.Resolve("sounding:recipe/slate", ContentKindEnum.Recipe);
        ItemIndex shale = packs.ResolveItem(packs.Resolve("sounding:item/shale", ContentKindEnum.Item));
        ItemIndex grit = packs.ResolveItem(packs.Resolve("sounding:item/grit", ContentKindEnum.Item));
        ItemIndex slate = packs.ResolveItem(packs.Resolve("sounding:item/slate", ContentKindEnum.Item));
        var coalKey = Content.Catalog.Resolve(ContentKindEnum.Item, "base:item/coal", "sounding");
        var coal = (ItemIndex)ConfigIdUtility.GetSequence(Content.Catalog[coalKey].LegacyId);

        Entity mill = Entity.Null;
        Entity auxiliary = Entity.Null;
        yield return BuildMilestoneMachine(millId, result => mill = result);
        yield return BuildMilestoneMachine(Crafter, result => auxiliary = result);
        var original = BuildingAt(Crafter, _crafterCell);
        Check(original != auxiliary && ProductCount(original) == 1, "기존 제작기 산출 수량이 다릅니다.");
        yield return SetMilestoneRecipe(auxiliary, shaleRecipe);
        yield return SetMilestoneRecipe(mill, gritRecipe);
        yield return Screenshot("mill-built");

        // 기존 제작기의 한 개는 저장 왕복 검사용으로 남기고, 두 주기분만 더 만든다.
        Supply(original, ItemIndex.Stone, 12);
        Supply(auxiliary, ItemIndex.Stone, 5);
        Supply(auxiliary, coal, 1);
        yield return Wait("sift two more quartz and two shale", () =>
            ProductCount(original) == 3 && MilestoneProducts(auxiliary, shale) == 2, 120);
        Note("sifted inputs", "fixture stone 17 + coal 1 / quartz 1 -> 3 / shale 0 -> 2");
        MoveMilestoneOutput(original, mill, Quartz, 2, 1);
        yield return WaitForMill(mill, grit, "grit");
        var main = Single<GameBootstrapState>().MainFacility;
        MoveMilestoneOutput(mill, main, grit, 4, 0);
        yield return SubmitSection(first, next, grit, false);

        yield return SetMilestoneRecipe(mill, slateRecipe);
        MoveMilestoneOutput(auxiliary, mill, shale, 2, 0);
        yield return WaitForMill(mill, slate, "slate");
        MoveMilestoneOutput(mill, main, slate, 4, 0);
        yield return SubmitSection(first, next, slate, true);
        Check(ProductCount(original) == 1 && MilestoneProducts(auxiliary, shale) == 0 &&
            MilestoneProducts(mill, grit) == 0 && MilestoneProducts(mill, slate) == 0,
            "최종 장치별 잔량이 일치하지 않습니다.");
        Note("section completed", "grit 4 + slate 4 / echo unlocked / 1 original quartz preserved");
    }

    private IEnumerator BuildMilestoneMachine(int id, Action<Entity> completed)
    {
        BuildingConfigElement config;
        using (var query = Manager.CreateEntityQuery(typeof(BuildingConfig), typeof(BuildingConfigElement)))
        {
            Check(BuildingConfigLookupUtility.TryGetConfig(query.GetSingletonBuffer<BuildingConfigElement>(true),
                id, out config) && config.IsUnlocked, "잠긴 건물 / " + id);
        }
        var preview = new List<BuildingToolPreviewItem>();
        var candidate = new PlacementRequestCandidateElement[1];
        bool found = false;
        for (int radius = 1; radius <= 4 && !found; radius++)
        {
            for (int y = -radius; y <= radius && !found; y++)
            {
                for (int x = -radius; x <= radius; x++)
                {
                    if (Math.Max(Math.Abs(x), Math.Abs(y)) != radius) continue;
                    int2 position = _poleCell + new int2(x, y);
                    candidate[0] = new PlacementRequestCandidateElement(id, config.Footprint, position, DirectionEnum.Up);
                    if (!BuildingToolWorld.Preview(Manager, candidate, preview)) continue;
                    found = true;
                    break;
                }
            }
        }
        Check(found, "기존 전신주 공급 범위 안에 배치 가능한 셀이 없습니다.");
        int2 cell = candidate[0].OriginPosition;
        var main = Single<GameBootstrapState>().MainFacility;
        int iron = MilestoneStock(main, ItemIndex.Iron);
        int copper = MilestoneStock(main, ItemIndex.Copper);
        Note("milestone placement", $"{config.DisplayName} / {id} at {cell} / iron {iron} / copper {copper}");
        BuildingPlacementRequestUtility.Submit(Manager, new BuildingPlacementRequest(PlacementFlags.StrictAllOrNothing),
            candidate);
        yield return Wait("milestone construction " + id, () => BuildingAt(id, cell) != Entity.Null, 150);
        var building = BuildingAt(id, cell);
        yield return Wait("milestone power " + id, () =>
        {
            var grid = Manager.GetComponentData<PowerGridConnection>(main).Grid;
            return grid != Entity.Null && Manager.GetComponentData<PowerGridConnection>(building).Grid == grid;
        });
        int usedIron = iron - MilestoneStock(main, ItemIndex.Iron);
        int usedCopper = copper - MilestoneStock(main, ItemIndex.Copper);
        Note("milestone construction powered", $"{id} at {cell} / main storage -{usedIron} iron, -{usedCopper} copper");
        Check(usedIron == 3 && usedCopper == (id == Crafter ? 0 : 1), "건설 전후 주 시설 자재량이 다릅니다.");
        completed(building);
    }

    private static int MilestoneStock(Entity owner, ItemIndex item)
    {
        int total = 0;
        foreach (var slot in Manager.GetBuffer<StorageSlotElement>(owner, true))
        {
            if (slot.ItemType == item) total += slot.Quantity;
        }
        return total;
    }

    private static int MilestoneProducts(Entity machine, ItemIndex item)
    {
        int total = 0;
        foreach (var slot in Manager.GetBuffer<ProductSlotElement>(machine, true))
        {
            if (slot.ItemType == item) total += slot.Quantity;
        }
        return total;
    }

    private IEnumerator SetMilestoneRecipe(Entity machine, int recipe)
    {
        var manager = Manager;
        var request = manager.CreateEntity(typeof(ChangeCrafterRecipeRequest));
        manager.SetComponentData(request, new ChangeCrafterRecipeRequest(machine, recipe));
        yield return Wait("milestone recipe " + recipe, () =>
            Manager.GetComponentData<CrafterState>(machine).SelectedRecipeId == recipe);
        Note("milestone recipe selected", $"{machine} / {recipe}");
    }

    private IEnumerator WaitForMill(Entity mill, ItemIndex output, string name)
    {
        yield return Wait("mill working " + name, () =>
        {
            var state = Manager.GetComponentData<CrafterState>(mill);
            return state.IsCraftingActive && state.Progress > 0;
        });
        Note("mill working " + name, Manager.GetComponentData<CrafterState>(mill).Progress.ToString("0.0000"));
        yield return Wait("mill output " + name, () => MilestoneProducts(mill, output) == 4, 90);
        Check(!Manager.GetComponentData<CrafterState>(mill).IsCraftingActive,
            "목표 수량 도달 뒤 추가 제작이 시작되었습니다.");
        Note("mill output", $"2 inputs / 4 {name} / actual product buffer");
        yield return Screenshot("mill-" + name);
    }

    // 수송 수단만 대체한다. 빈 목적지와 미예약 일반 슬롯을 먼저 검사하고 한 프레임 안에서 같은 실물을 옮긴다.
    private void MoveMilestoneOutput(Entity from, Entity to, ItemIndex item, int amount, int keep)
    {
        var manager = Manager;
        Check(ModGoalConditions.TryGetMainStorage(manager, out var main, out int general),
            "주 시설 일반 슬롯을 읽을 수 없습니다.");
        Check(from != to && amount > 0 && keep >= 0 && MilestoneProducts(from, item) == amount + keep &&
            MilestoneStock(to, item) == 0, "시험 운반 전 수량이 일치하지 않습니다.");
        int destination = -1;
        if (to == main)
        {
            var reserved = ModGoalConditions.ReservedSlots(manager, main, general);
            var storage = manager.GetBuffer<StorageSlotElement>(main, true);
            for (int i = 0; i < general; i++)
            {
                if (reserved[i] || storage[i].Quantity != 0) continue;
                destination = i;
                break;
            }
        }
        else
        {
            var inputs = manager.GetBuffer<BuildingInputSlotElement>(to, true);
            for (int i = 0; i < inputs.Length; i++)
            {
                if (inputs[i].ItemType == item) destination = i;
            }
        }
        var slots = manager.GetBuffer<StorageSlotElement>(to);
        Check(destination >= 0 && destination < slots.Length && slots[destination].Quantity == 0,
            "시험 운반을 받을 빈 슬롯이 없습니다.");
        var products = manager.GetBuffer<ProductSlotElement>(from);
        int index = -1;
        for (int i = 0; i < products.Length; i++)
        {
            if (products[i].ItemType == item && products[i].Quantity == amount + keep) index = i;
        }
        Check(index >= 0, "산출물의 품목 또는 수량이 예상과 다릅니다.");
        var before = products[index];
        var remainder = before;
        remainder.Quantity = keep;
        if (keep == 0) products.RemoveAt(index);
        else products[index] = remainder;
        try
        {
            slots[destination] = new StorageSlotElement(item, amount);
        }
        catch
        {
            if (keep == 0) products.Insert(index, before);
            else products[index] = before;
            throw;
        }
        Check(MilestoneProducts(from, item) == keep && MilestoneStock(to, item) == amount,
            "시험 운반 전후 수량이 보존되지 않았습니다.");
        Note("fixture transport", $"{item} / {from} product {before.Quantity} -> {keep} / {to} slot {destination} 0 -> {amount}");
    }

    private static void CheckSectionProgress(PackGoals.Goal first, PackGoals.Goal next, int grit, int slate, bool complete)
    {
        var manager = Manager;
        Check(ModGoalBoard.TryGet(manager, out var owner), "목표 진행 데이터가 없습니다.");
        var progress = manager.GetBuffer<ModGoalProgressElement>(owner, true);
        var paid = manager.GetBuffer<ModGoalDeliveryElement>(owner, true);
        Check(progress[first.Index].Completed == complete && !progress[next.Index].Completed &&
            ModGoalBoard.Unlocked(Content.Goals, next, progress) == complete, "첫 목표 완료 또는 두 번째 목표 해금 오류");
        Check(first.Deliveries.Count == 2 &&
            paid[first.Deliveries.Single(row => row.ItemKey == "sounding:item/grit").Index].Quantity == grit &&
            paid[first.Deliveries.Single(row => row.ItemKey == "sounding:item/slate").Index].Quantity == slate,
            "첫 목표의 품목별 납품 누계가 다릅니다.");
    }

    private IEnumerator SubmitSection(PackGoals.Goal first, PackGoals.Goal next, ItemIndex item, bool complete)
    {
        var main = Single<GameBootstrapState>().MainFacility;
        yield return Press("open-mod-goals");
        yield return Press("mod-goal-" + first.Id);
        Check(MilestoneStock(main, item) == 4, "납품 요청 전 주 시설 재고가 다릅니다.");
        yield return Press("mod-goal-submit");
        yield return Wait("section debit", () => MilestoneStock(main, item) == 0 &&
            Single<ModGoalBoard>().GoalId == first.Id && Single<ModGoalBoard>().Accepted == 4);
        CheckSectionProgress(first, next, 4, complete ? 4 : 0, complete);
        var board = Single<ModGoalBoard>();
        Check(board.Status == (complete ? ModGoalStatusEnum.Completed : ModGoalStatusEnum.Delivered),
            "납품 결과 상태가 다릅니다. " + board.Status);
        Note("section submission", $"{item} / accepted {board.Accepted} / {board.Status} / {GoalState()}");
        if (complete)
        {
            yield return Press("mod-goal-" + next.Id);
            yield return Wait("echo available", () => Ready("mod-goal-submit") &&
                Text("mod-goal-heading") == next.DisplayName);
            Note("echo available", Text("mod-goals-summary") + " / " + Text("mod-goal-heading"));
        }
        yield return Screenshot(complete ? "echo-unlocked" : "section-partial");
        yield return Press("close-overview");
    }

    private void VerifySectionRestored()
    {
        var catalog = Content.Goals;
        CheckSectionProgress(catalog.Definitions.Single(goal => goal.Key == "sounding:goal/section"),
            catalog.Definitions.Single(goal => goal.Key == "sounding:goal/echo"), 4, 4, true);
        int millId = Content.Packs.Resolve("sounding:building/mill", ContentKindEnum.Building);
        int shale = Content.Packs.Resolve("sounding:recipe/sift_shale", ContentKindEnum.Recipe);
        int slate = Content.Packs.Resolve("sounding:recipe/slate", ContentKindEnum.Recipe);
        var manager = Manager;
        using var query = manager.CreateEntityQuery(typeof(BuildingIdentity), typeof(CrafterState));
        using var machines = query.ToEntityArray(Allocator.Temp);
        int mills = 0;
        int auxiliaries = 0;
        foreach (var machine in machines)
        {
            int id = manager.GetComponentData<BuildingIdentity>(machine).BuildingId;
            int recipe = manager.GetComponentData<CrafterState>(machine).SelectedRecipeId;
            if (id == millId && recipe == slate) mills++;
            if (id == Crafter && recipe == shale) auxiliaries++;
        }
        Check(mills == 1 && auxiliaries == 1, "추가 건물과 선택 공정 복원 실패");
        Note("section restored", "mill / slate, auxiliary crafter / shale, section 4 + 4, echo unlocked");
    }
