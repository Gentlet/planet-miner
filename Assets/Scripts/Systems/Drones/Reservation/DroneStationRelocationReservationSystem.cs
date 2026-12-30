using Unity.Burst;
using Unity.Collections;
using Unity.Entities;
using Unity.Jobs;
using Unity.Mathematics;
using Unity.Transforms;

/// <summary>전원분 도착 수량이 함께 확보될 때만 배치를 시작한다. 예약은 실물/정박과 별도 원본이다.</summary>
[UpdateInGroup(typeof(DroneReservationGroup))]
[UpdateBefore(typeof(DroneTaskReservationSystem))]
[UpdateBefore(typeof(DroneStationLifecycleReservationSystem))]
public partial struct DroneStationRelocationReservationSystem : ISystem
{
    private Entity _candidates;
    private EntityQuery _stations;

    public void OnCreate(ref SystemState state)
    {
        _candidates = DroneSchedulingUtility.GetOrCreateCandidates(state.EntityManager);
        _stations = DroneStationRelocationUtility.ChargingStations(ref state);
        state.RequireForUpdate<DroneBatteryConfig>();
        state.RequireForUpdate<DroneMovementConfig>();
        state.RequireForUpdate<ItemRegistry>();
    }

    public void OnUpdate(ref SystemState state)
    {
        if (state.EntityManager.GetBuffer<DroneStationRelocationCandidateElement>(_candidates, true).IsEmpty) return;
        var stations = _stations.ToEntityArray(Allocator.TempJob);
        var end = state.World.GetOrCreateSystemManaged<EndSimulationEntityCommandBufferSystem>();
        var handle = new ReserveRelocationsJob
        {
            CandidateOwner = _candidates, Stations = stations,
            ChargingStation = _stations.GetEntityQueryMask(),
            Candidates = SystemAPI.GetBufferLookup<DroneStationRelocationCandidateElement>(true),
            TransitionIntents = SystemAPI.GetBufferLookup<DroneStationRelocationIntentElement>(true),
            Preparations = SystemAPI.GetComponentLookup<PreparingStationDemolition>(),
            Members = SystemAPI.GetBufferLookup<DroneStationRelocationMemberElement>(),
            Reserved = SystemAPI.GetBufferLookup<DroneStationReservedSlotElement>(),
            Positions = SystemAPI.GetComponentLookup<GridPosition>(true),
            Footprints = SystemAPI.GetComponentLookup<BuildingFootprint>(true),
            Directions = SystemAPI.GetComponentLookup<Direction>(true),
            FuelSlots = SystemAPI.GetComponentLookup<FuelStorageSlots>(true),
            Networks = SystemAPI.GetComponentLookup<DroneStationNetworkDecision>(true), Storages = SystemAPI.GetComponentLookup<Storage>(true),
            Dedicated = SystemAPI.GetComponentLookup<DroneStationStorage>(true), Stamps = SystemAPI.GetComponentLookup<PlacementStamp>(true),
            Pending = SystemAPI.GetComponentLookup<PendingBuildingDemolition>(true),
            Items = SystemAPI.GetBufferLookup<StorageSlotElement>(true),
            Batteries = SystemAPI.GetComponentLookup<DroneBatteryState>(true),
            Workers = SystemAPI.GetComponentLookup<DroneWorker>(true), Transforms = SystemAPI.GetComponentLookup<LocalTransform>(true),
            Movements = SystemAPI.GetComponentLookup<DroneMovementDecision>(true),
            Maximum = SystemAPI.GetSingleton<DroneBatteryConfig>().MaximumCharge,
            MaximumStack = ItemRegistry.GetMaxStack(SystemAPI.GetSingletonBuffer<ItemConfigElement>(true), ItemIndex.Drone),
            Rate = SystemAPI.GetSingleton<DroneMovementConfig>().EnergyPerDistance, ECB = end.CreateCommandBuffer()
        }.Schedule(state.Dependency);
        end.AddJobHandleForProducer(handle);
        state.Dependency = stations.Dispose(handle);
    }

    [BurstCompile]
    private struct ReserveRelocationsJob : Unity.Jobs.IJob
    {
        public Entity CandidateOwner;

        private struct SlotReservationPlan
        {
            public DroneStationRelocationCandidateElement Member;
            public Entity Destination;
            public int Slot;
        }
        private struct AvailableStation
        {
            public Entity Station;
            public int Capacity;
            public int NextSlot;
            public int EndSlot;
            public bool SameNetwork;
        }

        private struct AvailableSlot
        {
            public int Index;
            public int Quantity;
        }
        [ReadOnly] public NativeArray<Entity> Stations;
        [ReadOnly] public EntityQueryMask ChargingStation;
        [ReadOnly] public BufferLookup<DroneStationRelocationCandidateElement> Candidates;
        [ReadOnly] public BufferLookup<DroneStationRelocationIntentElement> TransitionIntents;
        public ComponentLookup<PreparingStationDemolition> Preparations;
        public BufferLookup<DroneStationRelocationMemberElement> Members;
        public BufferLookup<DroneStationReservedSlotElement> Reserved;
        [ReadOnly] public ComponentLookup<GridPosition> Positions;
        [ReadOnly] public ComponentLookup<BuildingFootprint> Footprints;
        [ReadOnly] public ComponentLookup<Direction> Directions;
        [ReadOnly] public ComponentLookup<DroneStationNetworkDecision> Networks;
        [ReadOnly] public ComponentLookup<Storage> Storages;
        [ReadOnly] public ComponentLookup<FuelStorageSlots> FuelSlots;
        [ReadOnly] public ComponentLookup<DroneStationStorage> Dedicated;
        [ReadOnly] public ComponentLookup<PlacementStamp> Stamps;
        [ReadOnly] public ComponentLookup<PendingBuildingDemolition> Pending;
        [ReadOnly] public BufferLookup<StorageSlotElement> Items;
        [ReadOnly] public ComponentLookup<DroneWorker> Workers;
        [ReadOnly] public ComponentLookup<DroneBatteryState> Batteries;
        [ReadOnly] public ComponentLookup<LocalTransform> Transforms;
        [ReadOnly] public ComponentLookup<DroneMovementDecision> Movements;
        public float Maximum, Rate;
        public int MaximumStack;
        public EntityCommandBuffer ECB;

        public void Execute()
        {
            var candidates = Candidates[CandidateOwner];
            for (int first = 0; first < candidates.Length; first++)
            {
                var seed = candidates[first];
                // 초기 배치는 정거장별 하나다. 목적지 소실의 재계획은 같은 원본 정거장의 미완료 개체를 묶는다.
                bool visited = false;
                for (int earlier = 0; earlier < first; earlier++)
                    visited |= candidates[earlier].Source == seed.Source && candidates[earlier].Task == seed.Task &&
                        candidates[earlier].Replan == seed.Replan;
                if (visited) continue;
                using var members = new NativeList<DroneStationRelocationCandidateElement>(Allocator.Temp);
                for (int i = first; i < candidates.Length; i++)
                    if (candidates[i].Source == seed.Source && candidates[i].Task == seed.Task && candidates[i].Replan == seed.Replan)
                        members.Add(candidates[i]);
                bool replan = seed.Replan;
                PreparingStationDemolition preparation = default;
                if (!replan && (!Preparations.TryGetComponent(seed.Source, out preparation) || preparation.Started))
                {
                    continue;
                }
                if (!Members.TryGetBuffer(seed.Task, out var roster)) continue;
                using var previousReservations = new NativeList<SlotReservationPlan>(Allocator.Temp);
                if (replan)
                {
                    foreach (var candidate in members)
                    {
                        ReleasePreviousClaim(candidate, roster[candidate.MemberIndex], previousReservations);
                    }
                }
                using var plans = new NativeList<SlotReservationPlan>(Allocator.Temp);
                using var flights = new NativeList<DroneFlightStation>(Allocator.Temp);
                bool matched = TryBuildCompleteActorSlotPlan(members, flights, plans, 0);
                if (!matched && replan)
                {
                    // 재계획 대상 모두에게 도달 가능한 슬롯을 배정할 수 없을 때만 같은 명부의 대기/이동 기체와 교환한다.
                    using var fallback = new NativeList<DroneStationRelocationCandidateElement>(Allocator.Temp);
                    for (int index = 0; index < roster.Length; index++)
                    {
                        var member = roster[index];
                        if (member.Finished || member.Request != Entity.Null ||
                            Preparations.HasComponent(member.Destination) || Pending.HasComponent(member.Destination))
                            continue;
                        if (member.Stage != DroneStationRelocationStageEnum.WaitingForActivation &&
                            (member.Stage != DroneStationRelocationStageEnum.Travelling ||
                             !Movements.TryGetComponent(member.Drone, out var movement) ||
                             movement.Purpose != DroneFlightPurposeEnum.StationRelocation ||
                             movement.RelocationDestination == Entity.Null))
                            continue;
                        bool changing = false;
                        foreach (var candidate in members)
                            changing |= candidate.MemberIndex == index;
                        foreach (var intent in TransitionIntents[CandidateOwner])
                            changing |= intent.Task == seed.Task && intent.MemberIndex == index;
                        if (changing) continue;
                        var flexible = new DroneStationRelocationCandidateElement
                        {
                            Source = member.Source, Task = seed.Task, Drone = member.Drone, MemberIndex = index,
                            SourceSlotIndex = member.SourceSlotIndex, Replan = true
                        };
                        if (ReleasePreviousClaim(flexible, member, previousReservations))
                            fallback.Add(flexible);
                    }
                    int retainedCount = fallback.Length;
                    if (retainedCount > 0)
                    {
                        fallback.AddRange(members.AsArray());
                        matched = TryBuildCompleteActorSlotPlan(fallback, flights, plans, retainedCount);
                    }
                }
                if (!matched)
                {
                    foreach (var previous in previousReservations)
                    {
                        // 경로 경합으로 풀었던 유효 예약만 되돌린다. 수납할 수 없는 목적지는 다시 점유하지 않는다.
                        if (!ChargingStation.MatchesIgnoreFilter(previous.Destination))
                        {
                            int index = previous.Member.MemberIndex;
                            var member = roster[index];
                            member.Destination = Entity.Null;
                            member.SlotIndex = -1;
                            roster[index] = member;
                            continue;
                        }
                        Reserved[previous.Destination].Add(new DroneStationReservedSlotElement
                            { Task = seed.Task, MemberIndex = previous.Member.MemberIndex, SlotIndex = previous.Slot });
                    }
                    continue;
                }
                if (!replan) roster.Resize(plans.Length, NativeArrayOptions.ClearMemory);
                foreach (var plan in plans)
                {
                    int index = plan.Member.MemberIndex;
                    Reserved[plan.Destination].Add(new DroneStationReservedSlotElement
                    {
                        Task = seed.Task, MemberIndex = index, SlotIndex = plan.Slot
                    });
                    var member = roster[index];
                    if (!replan)
                    {
                        member = new DroneStationRelocationMemberElement
                        {
                            Source = seed.Source, Task = seed.Task, Drone = plan.Member.Drone,
                            SourceSlotIndex = plan.Member.SourceSlotIndex,
                            Stage = DroneStationRelocationStageEnum.WaitingForActivation
                        };
                        if (member.Drone != Entity.Null)
                            ECB.AddComponent(member.Drone, new DroneStationRelocation { Task = seed.Task, MemberIndex = index });
                    }
                    member.Destination = plan.Destination;
                    member.SlotIndex = plan.Slot;
                    roster[index] = member;
                }
                if (!replan)
                {
                    preparation.Started = true; preparation.TotalCount = plans.Length; preparation.CompletedCount = 0;
                    Preparations[seed.Source] = preparation;
                }
            }
        }

        private bool ReleasePreviousClaim(in DroneStationRelocationCandidateElement candidate,
            in DroneStationRelocationMemberElement member, NativeList<SlotReservationPlan> previous)
        {
            if (!Reserved.TryGetBuffer(member.Destination, out var reservations)) return false;
            int slot = DroneStationRelocationUtility.ReservedSlot(reservations, candidate.Task, candidate.MemberIndex);
            if (slot < 0 || slot != member.SlotIndex) return false;
            previous.Add(new SlotReservationPlan { Member = candidate, Destination = member.Destination, Slot = slot });
            DroneStationRelocationUtility.ReleaseSlots(reservations, candidate.Task, candidate.MemberIndex);
            return true;
        }

        private bool TryBuildCompleteActorSlotPlan(NativeList<DroneStationRelocationCandidateElement> members,
            NativeList<DroneFlightStation> flights, NativeList<SlotReservationPlan> plans, int retainedCount)
        {
            using var actors = new NativeList<DroneStationRelocationCandidateElement>(Allocator.Temp);
            foreach (var member in members) if (member.MemberIndex >= 0) actors.Add(member);
            if (actors.IsEmpty) return true;
            using var destinations = new NativeList<AvailableStation>(Stations.Length, Allocator.Temp);
            using var slots = new NativeList<AvailableSlot>(Allocator.Temp);
            if (!ReadAvailableDestinations(actors[0].Source, actors.Length, destinations, slots, retainedCount > 0)) return false;
            // 출고 재고는 앵커에서 완충으로 생성된다. 이미 출고된 멤버는 실제 위치·배터리로 첫 구간을 판단한다.
            using var origins = new NativeList<ActorRouteOrigin>(actors.Length, Allocator.Temp);
            foreach (var actor in actors)
            {
                origins.Add(Workers.HasComponent(actor.Drone)
                    ? new ActorRouteOrigin { Position = Transforms[actor.Drone].Position.xy, Charge = Batteries[actor.Drone].AvailableFlightCharge }
                    : new ActorRouteOrigin { Position = Positions[actor.Source].Value, Charge = Maximum });
            }
            using var geometry = new NativeHashMap<Entity, StationGeometryRead>(Stations.Length, Allocator.Temp);
            using var occupancyStorage = new NativeArray<int>(destinations.Length, Allocator.Temp);
            using var actorDestinationStorage = new NativeArray<int>(actors.Length, Allocator.Temp);
            using var parentStorage = new NativeArray<int>(destinations.Length, Allocator.Temp);
            using var seenActorStorage = new NativeArray<byte>(actors.Length, Allocator.Temp);
            // 해제 소유자는 using 변수이며 쓰기 뷰는 같은 메모리를 참조한다.
            var occupancy = occupancyStorage;
            var actorDestinations = actorDestinationStorage;
            var parentActors = parentStorage;
            var visitedActors = seenActorStorage;
            using var queue = new NativeList<int>(Allocator.Temp);
            using var distances = new NativeHashMap<int2, float>(16, Allocator.Temp);
            BuildChargingStationsForCohort(flights, actors[0].Source, geometry);
            for (int i = 0; i < actorDestinations.Length; i++) actorDestinations[i] = -1;
            var roster = Members[actors[0].Task];
            // 기존 유효 수납처로 매칭을 시작해서 새 멤버를 수용하는 증가 경로에 필요한 멤버만 옮긴다.
            for (int i = 0; i < retainedCount; i++)
            {
                Entity prior = roster[actors[i].MemberIndex].Destination;
                for (int dest = 0; dest < destinations.Length; dest++)
                {
                    if (destinations[dest].Station != prior || occupancy[dest] >= destinations[dest].Capacity) continue;
                    actorDestinations[i] = dest;
                    occupancy[dest]++;
                    break;
                }
                if (actorDestinations[i] < 0) return false;
            }
            // 같은 정거장의 슬롯들은 도달 조건이 같다. 정거장이 가득 차면 배정된 드론의 대체 경로를 탐색한다.
            for (int start = retainedCount; start < actors.Length; start++)
            {
                for (int i = 0; i < parentActors.Length; i++) parentActors[i] = -1;
                for (int i = 0; i < visitedActors.Length; i++) visitedActors[i] = 0;
                queue.Clear(); queue.Add(start); visitedActors[start] = 1;
                bool matched = false;
                for (int queueIndex = 0; queueIndex < queue.Length && !matched; queueIndex++)
                {
                    int actor = queue[queueIndex];
                    for (int step = 0; step < destinations.Length; step++)
                    {
                        int best = -1;
                        float bestDistance = float.MaxValue;
                        for (int index = 0; index < destinations.Length; index++)
                        {
                            if (parentActors[index] >= 0) continue;
                            var key = new int2(actor, index);
                            if (!distances.TryGetValue(key, out float distance))
                            {
                                var path = DroneFlightPlanningUtility.Plan(origins[actor].Position, geometry[destinations[index].Station].Center,
                                    origins[actor].Charge, Maximum, Rate, flights);
                                distance = path.Status == DroneRouteEvaluationStatusEnum.Reachable ? path.Distance : float.MaxValue;
                                distances.Add(key, distance);
                            }
                            if (distance == float.MaxValue) continue;
                            if (best < 0 || IsPreferredDestination(destinations[index], distance, destinations[best], bestDistance, geometry))
                            {
                                best = index;
                                bestDistance = distance;
                            }
                        }
                        if (best < 0) break;
                        parentActors[best] = actor;
                        if (occupancy[best] < destinations[best].Capacity)
                        {
                            // 경로의 중간 정거장은 한 기씩 교체된다. 빈자리를 제공한 끝 정거장의 점유만 증가한다.
                            occupancy[best]++;
                            for (int destination = best; destination >= 0;)
                            {
                                int assigned = parentActors[destination];
                                int previous = actorDestinations[assigned];
                                actorDestinations[assigned] = destination;
                                destination = previous;
                            }
                            matched = true;
                            break;
                        }
                        for (int assigned = 0; assigned < start; assigned++)
                        {
                            if (actorDestinations[assigned] != best || visitedActors[assigned] != 0) continue;
                            visitedActors[assigned] = 1;
                            queue.Add(assigned);
                        }
                    }
                }
                if (!matched) return false;
            }
            // 전원 매칭 뒤 실제 슬롯의 잔량을 한 개씩 배정한다.
            var availableStations = destinations.AsArray();
            var availableSlots = slots.AsArray();
            using var retainedSlotStorage = new NativeArray<int>(retainedCount, Allocator.Temp);
            var retainedSlots = retainedSlotStorage;
            for (int i = 0; i < retainedCount; i++)
            {
                retainedSlots[i] = -1;
                var old = roster[actors[i].MemberIndex];
                var station = availableStations[actorDestinations[i]];
                if (old.Destination != station.Station) continue;
                for (int s = station.NextSlot; s < station.EndSlot; s++)
                {
                    var slot = availableSlots[s];
                    if (slot.Index != old.SlotIndex || slot.Quantity <= 0) continue;
                    retainedSlots[i] = slot.Index;
                    slot.Quantity--;
                    availableSlots[s] = slot;
                    break;
                }
            }
            for (int i = 0; i < actors.Length; i++)
            {
                int destinationIndex = actorDestinations[i];
                var station = availableStations[destinationIndex];
                if (i < retainedCount && retainedSlots[i] >= 0)
                {
                    plans.Add(new SlotReservationPlan { Member = actors[i], Destination = station.Station, Slot = retainedSlots[i] });
                    continue;
                }
                while (availableSlots[station.NextSlot].Quantity == 0) station.NextSlot++;
                var slot = availableSlots[station.NextSlot];
                plans.Add(new SlotReservationPlan { Member = actors[i], Destination = station.Station, Slot = slot.Index });
                slot.Quantity--;
                availableSlots[station.NextSlot] = slot;
                if (slot.Quantity == 0)
                {
                    station.NextSlot++;
                    availableStations[destinationIndex] = station;
                }
            }
            return true;
        }

        private bool ReadAvailableDestinations(Entity source, int actorCount, NativeList<AvailableStation> destinations,
            NativeList<AvailableSlot> slots, bool preserveExistingSlots)
        {
            bool hasSourceNetwork = Networks.TryGetComponent(source, out var sourceNetwork);
            int totalCapacity = 0;
            foreach (Entity station in Stations)
            {
                if (Preparations.HasComponent(station) || Pending.HasComponent(station)) continue;
                int slotCount = FuelSlots.TryGetComponent(station, out var fuel) ? fuel.Start : Storages[station].SlotCount;
                int firstSlot = slotCount - Dedicated[station].DedicatedSlotCount;
                var storedItems = Items[station];
                Reserved.TryGetBuffer(station, out var reservations);
                int nextSlot = slots.Length;
                int capacity = 0;
                for (int slot = firstSlot; slot < slotCount && (capacity < actorCount || preserveExistingSlots); slot++)
                {
                    int quantity = math.min(preserveExistingSlots ? actorCount : actorCount - capacity,
                        StationStorageUtility.FreeDroneQuantity(storedItems[slot], reservations, slot, MaximumStack));
                    if (quantity <= 0) continue;
                    slots.Add(new AvailableSlot { Index = slot, Quantity = quantity });
                    capacity += math.min(actorCount - capacity, quantity);
                }
                if (capacity == 0) continue;
                destinations.Add(new AvailableStation
                {
                    Station = station, Capacity = capacity, NextSlot = nextSlot, EndSlot = slots.Length,
                    SameNetwork = hasSourceNetwork && Networks[station].RepresentativeStation == sourceNetwork.RepresentativeStation
                });
                totalCapacity += math.min(actorCount - totalCapacity, capacity);
            }
            return totalCapacity == actorCount;
        }

        private bool IsPreferredDestination(in AvailableStation candidate, float distance,
            in AvailableStation current, float currentDistance, NativeHashMap<Entity, StationGeometryRead> geometry)
        {
            if (candidate.SameNetwork != current.SameNetwork) return candidate.SameNetwork;
            if (distance != currentDistance) return distance < currentDistance;
            return IsStationEarlierForTieBreak(candidate.Station, current.Station, geometry);
        }

        private struct ActorRouteOrigin
        {
            public double Charge;
            public float2 Position;
        }

        private struct StationGeometryRead
        {
            public int2 Position;
            public float2 Center;
            public Entity Network;
            public bool HasStamp;
            public PlacementStamp Stamp;
        }

        private static bool IsStationEarlierForTieBreak(Entity left, Entity right,
            NativeHashMap<Entity, StationGeometryRead> geometry)
        {
            var leftGeometry = geometry[left];
            var rightGeometry = geometry[right];
            if (leftGeometry.HasStamp && rightGeometry.HasStamp)
            {
                int order = PlacementStamp.Compare(true, leftGeometry.Stamp, leftGeometry.Position,
                    true, rightGeometry.Stamp, rightGeometry.Position);
                return order < 0;
            }
            return left.Index < right.Index || (left.Index == right.Index && left.Version < right.Version);
        }

        /// <summary>전용 수납칸 확보와 독립적인 이관 충전 경유 후보를 준비한다.</summary>
        private void BuildChargingStationsForCohort(NativeList<DroneFlightStation> flights, Entity source,
            NativeHashMap<Entity, StationGeometryRead> geometry)
        {
            flights.Clear();
            foreach (Entity station in Stations)
            {
                if (Pending.HasComponent(station)) continue;
                bool hasGeometry = geometry.TryGetValue(station, out var row);
                if (!hasGeometry)
                {
                    row.HasStamp = Stamps.TryGetComponent(station, out row.Stamp);
                    row.Position = Positions[station].Value;
                    var direction = BuildingFootprintUtility.GetFootprintDirection(Directions, station);
                    row.Center = (float2)row.Position + (float2)Footprints[station].GetEffectiveSize(direction) * 0.5f;
                }
                // 목적지 보관 예약은 경유 충전을 막지 않는다. 철거 준비 원점은 기존 이관 기체만 쓴다.
                bool canDock = !Preparations.HasComponent(station) || station == source;
                if (!hasGeometry)
                {
                    row.Network = Networks[station].RepresentativeStation;
                    geometry.Add(station, row);
                }
                flights.Add(new DroneFlightStation
                {
                    Entity = station, Position = row.Center, CanDock = canDock,
                    Network = row.Network, HasStamp = row.HasStamp, Stamp = row.Stamp
                });
            }
        }
    }
}
