
    private void SubmitGoals(World world, Dictionary<string, int2> machines)
    {
        var manager = world.EntityManager;
        Assert.IsTrue(ModGoalBoard.TryGet(manager, out var board));
        Assert.AreEqual(4, _catalog.Goals.Definitions.Count);
        Assert.IsTrue(ModGoalConditions.TryGetMainStorage(manager, out var main, out int count));
        foreach (var goal in _catalog.Goals.Definitions)
        {
            // 납품 전용 표본만 일반 슬롯에 직접 둔다. 요청 해석과 집계, 실제 차감은 게임에 맡긴다.
            foreach (var delivery in goal.Deliveries)
            {
                var storage = manager.GetBuffer<StorageSlotElement>(main);
                int i = 0;
                while (i < count && storage[i].Quantity > 0) i++;
                Assert.Less(i, count);
                storage[i] = new StorageSlotElement(delivery.Item, delivery.Amount);
            }
            int total = goal.Deliveries.Sum(row => row.Amount);
            if (goal.Buildings.Any(b => b.Powered))
            {
                Assert.IsTrue(ModGoalBoard.TrySubmit(manager, board, goal.Id));
                Tick(world);
                Assert.AreEqual(ModGoalStatusEnum.Delivered, manager.GetComponentData<ModGoalBoard>(board).Status);
                Assert.AreEqual(total, manager.GetComponentData<ModGoalBoard>(board).Accepted);
                total = 0;
                var row = _pack["recipes"].Single(recipe => (string)recipe["id"] == "sounding:recipe/gyro");
                int id = Id((string)row["building"], ContentKindEnum.Building);
                var extra = BuildNearBase(world, id);
                Select(world, extra, row);
                SupplyRecipe(world, extra, row);
                TickUntil(world, () => manager.GetComponentData<CrafterState>(extra).IsCraftingActive);
                Assert.IsTrue(manager.GetComponentData<PowerSupplyResult>(extra).AllocatedEnergy > 0);
                Assert.AreNotEqual(machines["sounding:recipe/gyro"], manager.GetComponentData<GridPosition>(extra).Value);
            }
            Assert.IsTrue(ModGoalBoard.TrySubmit(manager, board, goal.Id));
            Tick(world);
            Assert.AreEqual(ModGoalStatusEnum.Completed, manager.GetComponentData<ModGoalBoard>(board).Status, goal.Key);
            Assert.AreEqual(total, manager.GetComponentData<ModGoalBoard>(board).Accepted);
            Assert.IsTrue(ModGoalBoard.TrySubmit(manager, board, goal.Id));
            Tick(world);
            Assert.AreEqual(ModGoalStatusEnum.AlreadyComplete, manager.GetComponentData<ModGoalBoard>(board).Status);
            Log($"goal claimed once {goal.Key}");
        }
        CheckGoals(manager);
    }

    private void CheckGoals(EntityManager manager)
    {
        Assert.IsTrue(ModGoalBoard.TryGet(manager, out var board));
        foreach (var goal in _catalog.Goals.Definitions)
        {
            Assert.IsTrue(manager.GetBuffer<ModGoalProgressElement>(board, true)[goal.Index].Completed, goal.Key);
            foreach (var row in goal.Deliveries)
            {
                Assert.AreEqual(row.Amount, manager.GetBuffer<ModGoalDeliveryElement>(board, true)[row.Index].Quantity);
            }
        }
    }

    [UnityTest]
    public IEnumerator NewGameInspectionAndTranslatedGuideUseTheSameUnlockedDefinitions()
    {
        using var world = CreateWorld("Sounding guide");
        var selection = ModSelection.Discover(_mods);
        var before = LocalContentLoader.LoadSelected(ContentCatalogLoader.ReadResource, selection.Enabled);
        selection.SetLanguage(ModLanguageEnum.English);
        selection.Save();
        yield return Start(world);
        var manager = world.EntityManager;
        var report = ModInspectionReport.Create(manager, 24681357u, before.Packs, true);
        File.WriteAllText(Path.Combine(_root, "inspection.json"), JObject.FromObject(new
        {
            report.Seed, report.Issues, report.Packs, report.Terrain, report.Route
        }).ToString());
        Assert.IsNull(ContentPackSet.Incompatibility(before.Packs, _catalog.Packs));
        Assert.IsFalse(report.Issues.Any(m => m.Contains("미도달") || m.Contains("조달 경로 미확인")), string.Join("\n", report.Issues));
        Assert.IsTrue(report.Route.Any(m => m.Contains("sounding:goal/triangle")));
        var guide = RecipeGuide.Read(manager);
        Assert.AreEqual(34, guide.Entries.Count(e => e.Key.StartsWith("sounding:", StringComparison.Ordinal)));
        var target = guide.Entries.Single(e => e.Key == "sounding:recipe/coetch");
        Assert.AreEqual("Co-etch wafers and boards", target.Title);
        Assert.IsTrue(target.Matches(RecipeGuide.Words("phase co-ETCH sounding:fluid/mist")));
        StringAssert.Contains("촉매", target.Inputs);
        StringAssert.Contains("부산물", target.Outputs);
        Assert.AreEqual("Phase reflux", target.Research);
        StringAssert.Contains("건물 산출", guide.Entries.Single(e => e.Key == "sounding:recipe/gyro").Conditions);
        Assert.IsFalse(target.Unlocked);
        Study(world, new[] { BuildNearBase(world, TestBuildingIds.ResearchBuilding) }, target.ResearchId);
        Assert.IsTrue(guide.RefreshUnlocks(manager));
        Assert.IsTrue(target.Unlocked);
        Assert.IsFalse(guide.RefreshUnlocks(manager));
        Log("guide gate, English text, linked gas, catalyst and byproduct checked");
    }
