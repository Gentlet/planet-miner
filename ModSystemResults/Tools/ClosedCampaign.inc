    [UnityTest, Timeout(1800000)]
    public IEnumerator FullCampaignFromFiniteRawMaterials()
    {
        using var world = CreateWorld("Sounding finite campaign");
        yield return Start(world);
        var campaign = new ClosedCampaign(this, world);
        campaign.Bootstrap();

        foreach (string research in ClosedCampaign.ResearchOrder)
        {
            campaign.StudyAndBuild(research);
            switch (research)
            {
                case "sounding:research/survey":
                    campaign.Deliver("section");
                    break;
                case "sounding:research/phase":
                    campaign.Deliver("echo");
                    break;
                case "sounding:research/lock":
                    campaign.Deliver("baseline", whileCalibrating: true);
                    break;
                case "sounding:research/array":
                    for (int index = 0; index < 3; index++)
                    {
                        campaign.Build("sounding:building/beacon");
                        yield return null;
                    }
                    campaign.Deliver("triangle");
                    break;
            }
            yield return null;
        }

        campaign.Verify();
        var checkpoint = new GameSaveSlot(_root, 3).ReadWorldAsync().GetAwaiter().GetResult();
        Assert.AreEqual(GameSaveStatusEnum.Success, checkpoint.Status);
        yield return VerifyRestoredWorld(world, checkpoint.Snapshot, _mods, restored =>
        {
            var manager = restored.EntityManager;
            Tick(restored);
            var catalog = restored.GetExistingSystemManaged<ContentCatalogInitializationSystem>();
            var final = catalog.Goals.Definitions.Single(g => g.Key == "sounding:goal/triangle");
            Assert.IsTrue(ModGoalBoard.TryGet(manager, out var board));
            var progress = manager.GetBuffer<ModGoalProgressElement>(board, true);
            foreach (var goal in catalog.Goals.Definitions)
                Assert.AreEqual(goal.Id != final.Id, progress[goal.Index].Completed, goal.Key);
            Assert.IsTrue(ModGoalBoard.TrySubmit(manager, board, final.Id));
            Tick(restored);
            Assert.AreEqual(3, manager.GetComponentData<ModGoalBoard>(board).Accepted);
            Assert.IsTrue(manager.GetBuffer<ModGoalProgressElement>(board, true)[final.Index].Completed);
            Log("restored checkpoint / delivery of three final units / four goals completed again");
        });
    }

    private sealed class ClosedCampaign
    {
        private const string Brine = "sounding:fluid/brine";
        private const string Intake = "sounding:building/intake";
        private const string Assembly = "sounding:building/assembly";
        private const string Beacon = "sounding:building/beacon";
        private const string Lab = "base:building/research_building";
        private const string Pole = "base:building/power_pole";
        private const string Gyro = "sounding:recipe/gyro";

        internal static readonly string[] ResearchOrder =
        {
            "sounding:research/survey", "base:research/material_processing", "sounding:research/strata",
            "sounding:research/springfield", "sounding:research/wind", "base:research/logistics_distribution",
            "sounding:research/salvage", "base:research/coal_power", "sounding:research/heat",
            "sounding:research/phase", "sounding:research/reflux", "sounding:research/damping",
            "sounding:research/readout", "base:research/drone_logistics", "sounding:research/downhole",
            "sounding:research/uplink", "sounding:research/lock", "sounding:research/array"
        };

        private readonly ExpandedCampaignTests _test;
        private readonly World _world;
        private readonly EntityManager _manager;
        private readonly JObject _expected;
        private readonly Dictionary<string, int> _stock = new();
        private readonly Dictionary<string, int> _credits = new();
        private readonly Dictionary<string, Dictionary<string, int>> _costs = new();
        private readonly Dictionary<string, int> _batches = new();
        private readonly Dictionary<string, List<Entity>> _buildings = new();
        private readonly Dictionary<ItemIndex, string> _itemKeys = new();
        private readonly Dictionary<string, JToken> _recipeByProduct = new();
        private readonly HashSet<string> _making = new();
        private readonly List<Entity> _stoppedSources = new();
        private Entity _main;
        private int _mainSlots;
        private int _researches;
        private int _cycles;
        private int _intakeCycles;

        internal ClosedCampaign(ExpandedCampaignTests test, World world)
        {
            _test = test;
            _world = world;
            _manager = world.EntityManager;
            var ordersPath = Path.Combine(Workspace, "ModSystemResults", "Evidence", "Balance", "Orders.json");
            _expected = (JObject)JObject.Parse(File.ReadAllText(ordersPath))["runs"]["all"];
            foreach (JObject tally in ((JObject)_expected["costs"]).Properties().Select(property => property.Value)
                         .Append(_expected["starting"]).Cast<JObject>())
            {
                foreach (var entry in tally.Properties().Where(property => property.Name.Contains(":item/")))
                {
                    _itemKeys[_test.Item(entry.Name)] = entry.Name;
                }
            }

            foreach (string metal in new[] { "iron", "copper" })
            {
                Register(BaseRecipe(metal, metal + "_ore", 1));
                Register(BaseRecipe(metal + "_stick", metal, 2));
            }
            foreach (JToken recipe in _test._pack["recipes"])
            {
                string recipeKey = (string)recipe["id"];
                if (_expected["batches"][recipeKey] != null)
                {
                    Register(recipe);
                }
            }
        }

        private void Register(JToken recipe)
        {
            string product = (string)recipe["output"]?["item"] ?? (string)Rows(recipe, "fluidOutputs").Single()["fluid"];
            Assert.IsEmpty(Rows(recipe, "catalysts"), (string)recipe["id"]);
            Assert.IsEmpty(Rows(recipe, "byproducts"), (string)recipe["id"]);
            _recipeByProduct.Add(product, recipe);
        }

        internal void Bootstrap()
        {
            Assert.IsTrue(ModGoalConditions.TryGetMainStorage(_manager, out _main, out _mainSlots));
            var storage = _manager.GetBuffer<StorageSlotElement>(_main);
            for (int index = 0; index < _mainSlots; index++)
            {
                var slot = storage[index];
                if (slot.Quantity == 0) continue;
                int taken = InventorySlotUtility.Take(storage, index, slot.ItemType, slot.Quantity);
                Assert.AreEqual(slot.Quantity, taken);
                Credit(_itemKeys[slot.ItemType], taken);
            }
            // 공용 시작 도우미가 제외한 드론 10대는 수동 운송 장부에 들어오지 않는다.
            CheckTally((JObject)_expected["starting"], _stock, "starting", omitDrones: true);
            var source = (JObject)_expected["sources"];
            Assert.AreEqual(1137, source.Properties().Where(property => property.Name.Contains(":item/"))
                .Sum(property => (int)property.Value));
            foreach (string key in new[] { Pole, "base:building/belt", "base:building/miner", "base:building/crafter", Lab })
            {
                Build(key);
            }
            _test.Log("assembled five starting buildings from the actual starting stock");
            MineOrder(source);
        }

        private int2 FindVein(string key, int count)
        {
            var cells = ReadNodes(_manager);
            ItemIndex resource = _test.Item(key);
            foreach (int2 cell in cells.Keys.OrderBy(p => math.lengthsq((float2)p)).ThenBy(p => p.y).ThenBy(p => p.x))
            {
                if (cells[cell].ResourceType != resource) continue;
                long available = 0;
                // 채굴기의 좌하단 우선 순서로 다른 광종이 나오기 전까지의 연속 수량을 확인한다.
                for (int j = 0; j < 4; j++)
                {
                    if (!cells.TryGetValue(cell + new int2(j % 2, j / 2), out var node) || node.Amount == 0) continue;
                    if (node.ResourceType != resource) break;
                    available += node.Amount;
                }
                if (available >= count && CanPlace(_manager, TestBuildingIds.Miner, new int2(2), cell)) return cell;
            }
            throw new InvalidOperationException($"Missing accessible vein {key} x{count}");
        }

        private void MineOrder(JObject source)
        {
            // 고형 원료는 실제 월드에서 회수한 것만 장부에 넣는다. 추가 채굴기와 전신주는 시험 설비다.
            Expand(_world);
            const string iron = "base:item/iron_ore";
            var amounts = source.Properties().Where(row => row.Name.Contains(":item/")).OrderBy(row => row.Name != iron);
            foreach (var deposit in amounts)
            {
                string key = deposit.Name;
                int amount = (int)deposit.Value;
                var type = _test.Item(key);
                var first = _buildings["base:building/miner"].Single();
                var cell = key == iron ? _manager.GetComponentData<GridPosition>(first).Value : FindVein(key, amount);
                var machine = first;
                if (key != iron)
                {
                    SpawnBuilding(_manager, TestBuildingIds.Miner, cell, DirectionEnum.Up);
                    Tick(_world);
                    machine = At<MinerState>(_manager, cell);
                }
                _test.Connect(_world, cell);
                int collected = 0;
                int ticks = 0;
                while (collected < amount)
                {
                    var products = _manager.GetBuffer<ProductSlotElement>(machine);
                    if (products.Length != 0)
                    {
                        Assert.AreEqual(type, products[0].ItemType, key);
                        collected += InventorySlotUtility.TakeProduct(products, 0, type, amount - collected);
                        if (collected == amount) break;
                    }
                    Assert.Less(++ticks, amount * 80, key);
                    Tick(_world, GameConstants.MaxSimulationDeltaTime);
                }
                Assert.AreEqual(amount, collected);
                Assert.AreEqual(0, ProductCount(_manager, machine, type));
                Credit(key, collected);
                _manager.SetEnabled(machine, false);
                _stoppedSources.Add(machine);
                _test.Log($"natural mine {key} {cell} recovered={collected} ticks={ticks}");
            }
            _test.Log("all 1137 solid units recovered from seed 1 / five additional fixture miners");
            AssertWorldIsValid(_world);
        }

        internal void StudyAndBuild(string key)
        {
            int id = _test.Id(key, ContentKindEnum.Research);
            var data = _test._catalog.Research;
            var definition = data.Definitions.Single(research => research.StableId == id);
            var ingredients = data.Ingredients.GetRange(definition.IngredientStart, definition.IngredientCount);
            var lab = _buildings[Lab].Single();
            Assert.That(Progress(id).Progress, Is.Zero, key);
            ResearchSelectionRequestUtility.Submit(_manager, id);
            Tick(_world);
            Assert.AreEqual(id, ReadSingleton<ResearchState>(_manager).ActiveResearchId, key);
            int count = (int)Math.Ceiling((double)definition.RequiredProgress / definition.ProgressPerCycle);
            for (int cycle = 0; cycle < count; cycle++)
            {
                foreach (var ingredient in ingredients)
                {
                    Take("research", _itemKeys[ingredient.ItemType], ingredient.Amount);
                    Supply(_manager, lab, ingredient.ItemType, ingredient.Amount);
                }
                double expected = (cycle + 1) * (double)definition.ProgressPerCycle;
                WaitFor(() => Progress(id).Progress >= expected, key, definition.CycleDuration);
                Assert.AreEqual(expected, Progress(id).Progress, 1e-6, key);
                Assert.AreEqual(0, InventoryTestUtility.Count(_manager, lab), key);
                Assert.AreEqual(0, _manager.GetComponentData<ResearchCycleState>(lab).ResearchId, key);
                _cycles++;
            }
            Assert.IsTrue(Progress(id).IsCompleted, key);
            Assert.AreEqual(0, ReadSingleton<ResearchState>(_manager).ActiveResearchId, key);
            _researches++;

            foreach (var reward in data.Rewards.GetRange(definition.RewardStart, definition.RewardCount))
            {
                if (reward.Type == ResearchRewardTypeEnum.RecipeUnlock)
                {
                    Assert.IsTrue(Recipe(_manager, reward.RecipeId).IsUnlocked, key);
                }
                if (reward.Type != ResearchRewardTypeEnum.BuildingUnlock) continue;
                Assert.IsTrue(Building(_manager, reward.BuildingId).IsUnlocked, key);
                var row = _test._pack["buildings"].SingleOrDefault(building =>
                    _test.Id((string)building["id"], ContentKindEnum.Building) == reward.BuildingId);
                string buildingKey = (string)row?["id"];
                if (buildingKey == null || buildingKey == Beacon) continue;
                Build(buildingKey);
                if (buildingKey == Assembly) Build(buildingKey);
            }
            _test.Log($"studied {key} cycles={count} cumulative={_cycles} crafted={_batches.Values.Sum()}");
        }

        private ResearchProgressElement Progress(int id)
        {
            using var query = _manager.CreateEntityQuery(typeof(ResearchRegistry), typeof(ResearchProgressElement));
            foreach (var progress in query.GetSingletonBuffer<ResearchProgressElement>(true))
            {
                if (progress.ResearchId == id) return progress;
            }
            Assert.Fail($"Missing research progress for {id}");
            return default;
        }

        internal void Build(string key)
        {
            int id = _test.Id(key, ContentKindEnum.Building);
            var config = ExpandedCampaignTests.Building(_manager, id);
            Assert.IsTrue(config.IsUnlocked, key);
            int2 cell = key switch
            {
                Intake => FindBrineSource(id, config.Footprint),
                "base:building/miner" => FindVein("base:item/iron_ore", (int)_expected["sources"]["base:item/iron_ore"]),
                _ => Nearby(_manager, id, config.Footprint, int2.zero, key == Beacon ? config.Power.Grid.ConnectionRange : 15)
            };
            var candidate = new PlacementRequestCandidateElement(id, config.Footprint, cell, DirectionEnum.Up);
            Entity request = BuildingPlacementRequestUtility.Submit(_manager,
                new BuildingPlacementRequest(PlacementFlags.StrictAllOrNothing), new[] { candidate });
            _manager.AddComponent<WorldUiRequestOwner>(request);
            Tick(_world);
            Assert.AreEqual(PlacementValidationCode.Success,
                _manager.GetComponentData<WorldUiBuildingCommandResult>(request).Rejection, key);
            _manager.DestroyEntity(request);
            Entity site = At<ConstructionSite>(_manager, cell);
            // 생산 틱에서 버퍼를 다시 잡을 수 있도록 공사 요구사항을 값으로 복사한다.
            using var requirements = _manager.GetBuffer<ConstructionMaterialRequirementElement>(site, true).ToNativeArray(Allocator.Temp);
            foreach (var cost in requirements)
            {
                Assert.AreEqual(0, cost.DeliveredQuantity, key);
                Take("construction", _itemKeys[cost.ItemType], cost.RequiredQuantity);
            }
            var materials = _manager.GetBuffer<ConstructionMaterialRequirementElement>(site);
            for (int index = 0; index < materials.Length; index++)
            {
                var cost = materials[index];
                cost.DeliveredQuantity = requirements[index].RequiredQuantity;
                materials[index] = cost;
            }
            Tick(_world);
            Assert.IsFalse(_manager.Exists(site), key);
            Entity building = At<BuildingIdentity>(_manager, cell);
            Assert.AreEqual(id, _manager.GetComponentData<BuildingIdentity>(building).BuildingId, key);
            if (!_buildings.TryGetValue(key, out var built))
            {
                built = new List<Entity>();
                _buildings.Add(key, built);
            }
            built.Add(building);

            if (key == Pole) _test._poles.Add(cell);
            if (config.Power.Work.IsPresent && key != "base:building/miner")
            {
                _test.Connect(_world, cell);
                Entity grid = _manager.GetComponentData<PowerGridConnection>(_main).Grid;
                Assert.AreNotEqual(Entity.Null, grid, key);
                Assert.AreEqual(grid, _manager.GetComponentData<PowerGridConnection>(building).Grid, key);
            }
            if (key == Intake) CollectBrine(building);
            _test.Log($"completed {key} at {cell} costs={requirements.Length}");
        }

        private int2 FindBrineSource(int id, int2 size)
        {
            int brine = _test.Id(Brine, ContentKindEnum.Fluid);
            using var query = _manager.CreateEntityQuery(typeof(FluidSourceElement));
            var sources = new List<int2>();
            foreach (var source in query.GetSingletonBuffer<FluidSourceElement>(true))
            {
                if (source.FluidId == brine && CanPlace(_manager, id, size, source.Cell)) sources.Add(source.Cell);
            }
            Assert.IsNotEmpty(sources, "No natural brine source in the starting chunks");
            return sources.OrderBy(cell => math.lengthsq((float2)cell)).First();
        }

        private void CollectBrine(Entity intake)
        {
            int id = _test.Id(Brine, ContentKindEnum.Fluid);
            int budget = (int)_expected["sources"][Brine];
            Assert.AreEqual(600, budget);
            int collected = 0;
            while (collected < budget)
            {
                WaitFor(() => Fluid(_manager, intake, id, FluidInventoryMode.Output) > 0, Brine, 1);
                double observed = Fluid(_manager, intake, id, FluidInventoryMode.Output);
                Assert.AreEqual(5d, observed, 1e-6, Brine);
                var inventory = _manager.GetBuffer<FluidInventoryElement>(intake);
                FluidInventoryUtility.SetAmount(ref inventory, id, FluidInventoryMode.Output, 0);
                Credit(Brine, 5);
                collected += 5;
                _intakeCycles++;
            }
            // 정해진 자연 취수량을 회수한 뒤 공용 운송 fixture의 취수를 닫는다.
            _manager.SetEnabled(intake, false);
            _stoppedSources.Add(intake);
            _test.Log($"natural brine collected={collected} cycles={_intakeCycles}");
        }

        private void Take(string owner, string key, int amount)
        {
            while (_stock.GetValueOrDefault(key) < amount)
            {
                Assert.IsTrue(_recipeByProduct.TryGetValue(key, out var recipe),
                    $"Finite stock exhausted for {owner}: {key} needs {amount}, available {_stock.GetValueOrDefault(key)}");
                Craft(recipe);
            }
            _stock[key] -= amount;
            if (!_costs.TryGetValue(owner, out var tally))
            {
                tally = new Dictionary<string, int>();
                _costs.Add(owner, tally);
            }
            tally[key] = tally.GetValueOrDefault(key) + amount;
        }

        private void Credit(string key, int amount)
        {
            Assert.Greater(amount, 0, key);
            _stock[key] = _stock.GetValueOrDefault(key) + amount;
            _credits[key] = _credits.GetValueOrDefault(key) + amount;
        }

        private void Craft(JToken recipe, Action duringWork = null)
        {
            string key = (string)recipe["id"];
            int batch = _batches.GetValueOrDefault(key) + 1;
            Assert.LessOrEqual(batch, (int)_expected["batches"][key], key);
            Assert.IsTrue(_making.Add(key), $"Cyclic supply for {key}");
            string owner = (string)recipe["building"];
            var machine = _buildings[owner][0];
            foreach (var input in Rows(recipe, "ingredients"))
            {
                Take("production", (string)input["item"], (int)input["amount"]);
            }
            foreach (var input in Rows(recipe, "fluidIngredients"))
            {
                Take("production", (string)input["fluid"], (int)input["amount"]);
            }
            // 같은 기계의 하위 공정도 있으므로 재료 생산을 마친 뒤 이 레시피를 선택한다.
            int id = _test.Id(key, ContentKindEnum.Recipe);
            Assert.IsTrue(Recipe(_manager, id).IsUnlocked, key);
            if (_manager.GetComponentData<CrafterState>(machine).SelectedRecipeId != id)
            {
                _test.Select(_world, machine, recipe);
            }
            Assert.AreEqual(0, InventoryTestUtility.Count(_manager, machine), key);
            Assert.AreEqual(0, _manager.GetBuffer<ProductSlotElement>(machine, true).Length, key);
            foreach (var input in Rows(recipe, "fluidIngredients"))
            {
                Assert.AreEqual(0d, Fluid(_manager, machine, _test.Id((string)input["fluid"], ContentKindEnum.Fluid),
                    FluidInventoryMode.Input), key);
            }
            _test.SupplyRecipe(_world, machine, recipe);

            float seconds = (float?)recipe["craftTime"] ?? 2f;
            if (duringWork != null)
            {
                WaitFor(() => _manager.GetComponentData<CrafterState>(machine).IsCraftingActive, key, seconds);
                Assert.Greater(_manager.GetComponentData<PowerDemand>(machine).RequestedWorkPower, 0f, key);
                Assert.Greater(_manager.GetComponentData<PowerSupplyResult>(machine).AllocatedEnergy, 0f, key);
                duringWork();
            }
            WaitFor(() => _test.OutputReady(_manager, machine, recipe), $"{key} batch={batch}", seconds);
            Assert.AreEqual(0, InventoryTestUtility.Count(_manager, machine), key);
            foreach (var input in Rows(recipe, "fluidIngredients"))
            {
                Assert.AreEqual(0d, Fluid(_manager, machine, _test.Id((string)input["fluid"], ContentKindEnum.Fluid),
                    FluidInventoryMode.Input), key);
            }
            if (recipe["output"] != null)
            {
                string product = (string)recipe["output"]["item"];
                int amount = (int)recipe["output"]["amount"];
                var output = _manager.GetBuffer<ProductSlotElement>(machine);
                int taken = InventorySlotUtility.TakeProduct(output, 0, _test.Item(product), amount);
                Assert.AreEqual(amount, taken, key);
                Credit(product, taken);
            }
            else
            {
                var output = Rows(recipe, "fluidOutputs").Single();
                string product = (string)output["fluid"];
                int fluidId = _test.Id(product, ContentKindEnum.Fluid);
                int amount = (int)output["amount"];
                double observed = Fluid(_manager, machine, fluidId, FluidInventoryMode.Output);
                Assert.AreEqual((double)amount, observed, 1e-6, key);
                var inventory = _manager.GetBuffer<FluidInventoryElement>(machine);
                FluidInventoryUtility.SetAmount(ref inventory, fluidId, FluidInventoryMode.Output, 0);
                Credit(product, amount);
            }
            _batches[key] = batch;
            _making.Remove(key);
        }

        internal void Deliver(string name, bool whileCalibrating = false)
        {
            var goal = _test._catalog.Goals.Definitions.Single(row => row.Key == "sounding:goal/" + name);
            Assert.IsTrue(ModGoalBoard.TryGet(_manager, out var board));
            int slot = 0;
            foreach (var delivery in goal.Deliveries)
            {
                Take("delivery", _itemKeys[delivery.Item], delivery.Amount);
                Assert.Less(slot, _mainSlots, goal.Key);
                var storage = _manager.GetBuffer<StorageSlotElement>(_main);
                Assert.AreEqual(0, storage[slot].Quantity, goal.Key);
                storage[slot++] = new StorageSlotElement(delivery.Item, delivery.Amount);
            }
            if (name == "triangle") SaveForScene();
            int total = goal.Deliveries.Sum(delivery => delivery.Amount);
            if (whileCalibrating)
            {
                Submit(ModGoalStatusEnum.Delivered, total);
                var gyro = _test._pack["recipes"].Single(row => (string)row["id"] == Gyro);
                Craft(gyro, () => Submit(ModGoalStatusEnum.Completed, 0));
            }
            else
            {
                Submit(ModGoalStatusEnum.Completed, total);
            }
            foreach (var delivery in goal.Deliveries)
            {
                Assert.AreEqual(0, CountCargoTypeInStorage(_manager, _main, delivery.Item), goal.Key);
            }
            Assert.IsTrue(_manager.GetBuffer<ModGoalProgressElement>(board, true)[goal.Index].Completed, goal.Key);
            _test.Log($"completed {goal.Key} from {total} physical deliveries with {_batches.Values.Sum()} crafted batches");
            return;

            void Submit(ModGoalStatusEnum status, int accepted)
            {
                Assert.IsTrue(ModGoalBoard.TrySubmit(_manager, board, goal.Id), goal.Key);
                Tick(_world);
                var result = _manager.GetComponentData<ModGoalBoard>(board);
                Assert.AreEqual(status, result.Status, goal.Key);
                Assert.AreEqual(accepted, result.Accepted, goal.Key);
            }
        }

        private void SaveForScene()
        {
            // 시험용 채취량 제한은 저장하지 않는다. 아직 납품하지 않은 장치 세 개는 실제 주 시설에 있다.
            Assert.AreEqual(7, _stoppedSources.Count);
            foreach (var source in _stoppedSources) _manager.SetEnabled(source, true);
            try
            {
                var slot = new GameSaveSlot(_test._root, 3);
                var data = GameWorldCapture.Capture(_manager);
                Assert.AreEqual(GameSaveStatusEnum.Success, slot.WriteAsync(data).GetAwaiter().GetResult());
                var read = slot.ReadWorldAsync().GetAwaiter().GetResult();
                Assert.AreEqual(GameSaveStatusEnum.Success, read.Status);
                Assert.AreEqual(18, read.SchemaVersion);
                Assert.IsNull(ModSelection.CheckInstalled(_test._mods, read.Packs));
                _test.Log("checkpoint slot 03 / schema 18 / seed 1 / three beacons / goals 3 of 4 / final cargo pending");
            }
            finally
            {
                foreach (var source in _stoppedSources) _manager.SetEnabled(source, false);
            }
        }

        internal void Verify()
        {
            Assert.AreEqual(18, _researches);
            Assert.AreEqual(99, _cycles);
            Assert.AreEqual(120, _intakeCycles);
            Assert.AreEqual(1746, _batches.Values.Sum());
            Assert.AreEqual(24, _buildings.Values.Sum(entities => entities.Count));
            CheckTally((JObject)_expected["batches"], _batches, "recipe batches", recipesOnly: true);
            CheckTally((JObject)_expected["buildings"],
                _buildings.ToDictionary(entry => entry.Key, entry => entry.Value.Count), "buildings");
            foreach (string owner in new[] { "construction", "research", "production", "delivery" })
            {
                CheckTally((JObject)_expected["costs"][owner], _costs[owner], owner);
            }
            foreach (var entry in _credits)
            {
                int used = _costs.Values.Sum(tally => tally.GetValueOrDefault(entry.Key));
                Assert.AreEqual(entry.Value, used + _stock.GetValueOrDefault(entry.Key), entry.Key);
            }
            CheckTally((JObject)_expected["leftover"], _stock, "remaining stock", omitDrones: true);
            Tick(_world);
            _test.CheckArray(_manager, _buildings[Beacon].Select(entity => _manager.GetComponentData<GridPosition>(entity).Value));
            _test.CheckGoals(_manager);
            AssertWorldIsValid(_world);
            _test.Log($"verified researches={_researches} cycles={_cycles} recipe batches={_batches.Values.Sum()} " +
                $"buildings={_buildings.Values.Sum(entities => entities.Count)} goals=4 beacons=3 " +
                $"intake cycles={_intakeCycles} additional fixture poles={_test._poles.Count - 1}");
        }

        private static void CheckTally(JObject expected, Dictionary<string, int> actual, string label,
            bool omitDrones = false, bool recipesOnly = false)
        {
            var rows = expected.Properties()
                .Where(row => !omitDrones || row.Name != "base:item/drone")
                .Where(row => !recipesOnly || row.Name.Contains(":recipe/"))
                .ToArray();
            CollectionAssert.AreEquivalent(rows.Select(row => row.Name),
                actual.Where(row => row.Value != 0).Select(row => row.Key), label);
            foreach (var row in rows)
            {
                Assert.AreEqual((int)row.Value, actual[row.Name], label + " / " + row.Name);
            }
        }

        private void WaitFor(Func<bool> reached, string label, float nominalSeconds)
        {
            int timeout = (int)Math.Ceiling(nominalSeconds * 40f) + 32;
            for (int tick = 0; tick < timeout; tick++)
            {
                if (reached()) return;
                Tick(_world, GameConstants.MaxSimulationDeltaTime);
            }
            Assert.IsTrue(reached(), $"Timed out waiting for {label} after {timeout} ticks");
        }
    }
