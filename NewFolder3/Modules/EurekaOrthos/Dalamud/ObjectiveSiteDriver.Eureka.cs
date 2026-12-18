using System.Numerics;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Core.EurekaOrthos;
using DeepDungeon.Fsd.Dalamud.Runtime;
using DeepDungeon.Fsd.Dalamud.Runtime.Floor;
using DeepDungeon.Fsd.Dalamud.GameState;
using DeepDungeon.Fsd.Dalamud.Map;
using FFXIVClientStructs.FFXIV.Client.Game.InstanceContent;

namespace DeepDungeon.Fsd.Dalamud.Coord;

internal sealed partial class ObjectiveSiteDriver
{
    private readonly EurekaFloorPolicy eurekaPolicy = new();
    private readonly EurekaHoardContinuity eurekaHoardContinuity = new();
    private EurekaPhase lastEurekaPhase;
    private long nextEurekaSample;
    private long passageLootGeneration = -1;
    private int passageLootOrigin = -1;
    private int passageLootDestination = -1;
    private int passageLootProgress;
    private readonly List<int> passageLootRoute = [];
    private readonly HashSet<int> passageLootNeighbors = [];

    private unsafe void LimitEurekaPassageLoot(InstanceContentDeepDungeon* dd, FloorKnowledge floor,
        List<ObjectiveSite> sites, Vector3 playerPosition, int playerRoom, int observedPassageRoom)
    {
        if (!EurekaRuntime.LimitChestSearchToRoute(_activity.PassageOpen, _activity.InCombat))
        {
            // Re-entering route mode after a full search must start from the current room.
            if (EurekaRuntime.SteadyChestStrategy) passageLootGeneration = -1;
            return;
        }
        if (!EurekaFloorPolicy.Matches(dd->DeepDungeonId, Service.ClientState.TerritoryType, dd->Floor) ||
            dd->Floor % 10 == 0 || dd->Floor == 99 || Service.LocalPlayer is not { IsDead: false }) return;

        if (passageLootGeneration != floor.Generation)
        {
            passageLootGeneration = floor.Generation;
            passageLootOrigin = passageLootDestination = -1;
            passageLootProgress = 0;
            passageLootRoute.Clear();
            passageLootNeighbors.Clear();
        }
        if (passageLootOrigin < 0 && playerRoom is >= 0 and < RoomGraph.MaxRooms)
            passageLootOrigin = playerRoom;
        int markedPassageRoom = RoomGraph.GetPassageRoomIndex(dd);
        int destination = markedPassageRoom >= 0 ? markedPassageRoom : observedPassageRoom;
        if (passageLootOrigin >= 0 && passageLootDestination != destination && destination >= 0 &&
            RoomGraph.TryBuildRoomRoute(dd, passageLootOrigin, destination, passageLootRoute))
        {
            passageLootDestination = destination;
            passageLootProgress = 0;
            passageLootNeighbors.Clear();
            Span<int> neighbors = stackalloc int[4];
            RoomGraph.EnumerateNeighbors(dd, destination, neighbors, out var count);
            foreach (var room in neighbors[..count]) passageLootNeighbors.Add(room);
            _record?.Invoke("eureka-passage-loot-route", new { floor = dd->Floor,
                route = passageLootRoute.ToArray(), neighbors = passageLootNeighbors.ToArray() });
        }

        // Room entry and the normal evidence scans discover boxes during travel.
        // Never go back through a completed leg to collect a late observation.
        int currentLeg = passageLootRoute.IndexOf(playerRoom);
        if (currentLeg > passageLootProgress) passageLootProgress = currentLeg;
        int remaining = dd->HasTimer()
            ? dd->GetTimeRemaining((int)DateTimeOffset.UtcNow.ToUnixTimeSeconds()) : -1;
        bool timeTight = EurekaPassageLootTime.IsTight(dd->Floor, remaining);
        bool atExit = passageLootRoute.Count > 0 && passageLootProgress == passageLootRoute.Count - 1;
        int clones = SiteSearchBoundary.ReadStoneCount(dd);
        bool stocked = dd->Items[2].Count >= 3 && dd->Items[3].Count >= 3 && dd->Items[5].Count >= 3;
        int nextRoom = passageLootProgress + 1 < passageLootRoute.Count
            ? passageLootRoute[passageLootProgress + 1] : destination;
        Vector3 waypoint = default;
        bool haveAnchor = destination >= 0 && playerRoom >= 0 && nextRoom >= 0 &&
            MapPos.TryGetRoomCenter(dd, nextRoom, out waypoint);
        static float Distance(Vector3 x, Vector3 y) => new Vector2(x.X-y.X,x.Z-y.Z).Length();
        Span<int> sideLinks = stackalloc int[4];
        for (int i = sites.Count - 1; i >= 0; --i)
        {
            var site = sites[i];
            if (site.Kind == ObjectiveSiteKind.RoomProbe &&
                site.Key.EndsWith(":Discovery", StringComparison.Ordinal))
            {
                sites.RemoveAt(i);
                continue;
            }
            if (site.Kind != ObjectiveSiteKind.ConfirmedChest) continue;
            // Finish an in-progress interaction even if the time budget changed.
            if (CommitProtected && SiteKey(site) == _committedKey) continue;
            if (EurekaPassageLootTime.ExitOnly(remaining))
            {
                sites.RemoveAt(i);
                continue;
            }
            int leg = passageLootRoute.IndexOf(site.RoomIndex);
            bool alongRoute = leg >= passageLootProgress;
            // The room just traversed can also border the exit, but that
            // must not reopen an earlier leg of the route.
            bool exitNeighbor = leg < 0 && atExit && passageLootNeighbors.Contains(site.RoomIndex);
            // Evaluate this leg only. Future legs may approach the chest from another door.
            if (!timeTight && haveAnchor && (site.RoomIndex == playerRoom || leg < 0))
            {
                float extra = Distance(playerPosition,site.Position) + Distance(site.Position,waypoint)
                    - Distance(playerPosition,waypoint);
                if (extra > EurekaPassageLootTime.Detour(dd->Floor, site.Chest == FloorChestKind.Silver,
                    site.Chest == FloorChestKind.Bronze, clones, stocked))
                {
                    sites.RemoveAt(i);
                    continue;
                }
            }
            if (timeTight)
            {
                // Only the chest immediately nearby is still worth stopping for.
                var delta = site.Position - playerPosition;
                bool nearby = site.RoomIndex == playerRoom && delta.X * delta.X + delta.Z * delta.Z <= 6f * 6f;
                if (!alongRoute || !nearby) sites.RemoveAt(i);
            }
            else if (!alongRoute && !exitNeighbor)
            {
                // Only known silver chests one door off the remaining route. No blind probes.
                if (dd->Floor is >= 91 and <= 98 && site.Chest == FloorChestKind.Silver &&
                    site.RoomIndex is >= 0 and < RoomGraph.MaxRooms && leg < 0 && passageLootDestination == destination)
                {
                    RoomGraph.EnumerateNeighbors(dd, site.RoomIndex, sideLinks, out var links);
                    if (EurekaPassageLootTime.AllowSideSilver(dd->Floor, site.Chest == FloorChestKind.Silver,
                        timeTight, leg, site.RoomIndex, passageLootRoute, passageLootProgress, sideLinks[..links]))
                        continue;
                }
                sites.RemoveAt(i);
            }
        }
    }

    private unsafe bool TryEurekaDecision(InstanceContentDeepDungeon* dd, FloorKnowledge fk,
        FloorObjectEvidenceSnapshot evidence, Vector3 playerPos)
    {
        if (!EurekaRuntime.Enabled || dd == null || dd->DeepDungeonId != 3) return false;
        uint territory = Service.ClientState.TerritoryType;
        if (!EurekaFloorPolicy.Matches(dd->DeepDungeonId, territory, dd->Floor)) return false;
        eurekaHoardContinuity.Update(fk, evidence, territory);
        // Use the sealed spawn room; never substitute the player's current room.
        int spawn = fk.SpawnRoom;
        ObjectiveSite? chest = _sites
            .Where(s => s.Status == ObjectiveSiteStatus.Open && s.RoomIndex == spawn &&
                s.Kind == ObjectiveSiteKind.ConfirmedChest && !_failedWorkKeys.ContainsKey(SiteKey(s)))
            .OrderBy(s => Vector3.DistanceSquared(playerPos, s.Position)).Select(s => (ObjectiveSite?)s).FirstOrDefault();
        bool boxesSelected = _workPolicy.OpenGold || _workPolicy.OpenSilver || _workPolicy.OpenBronze;
        string probeKey = $"probe:{spawn}:Discovery";
        bool observed = !boxesSelected || fk.IsIntelCompleted(spawn, RoomIntelPurpose.Discovery) ||
            _failedWorkKeys.ContainsKey(probeKey);
        bool initialDone = spawn >= 0 && evidence.Available && !chest.HasValue && observed;
        var decision = eurekaPolicy.Update(new(true, true, evidence.Available, false,
            Service.LocalPlayer is { IsDead: false }, dd->DeepDungeonId, territory, dd->Floor, fk.Generation,
            false, false, initialDone, _activity.PassageOpen, _activity.InCombat));
        EurekaRuntime.Publish(new(territory, dd->Floor, fk.Generation, decision, Environment.TickCount64));
        if (Environment.TickCount64 >= nextEurekaSample)
        {
            nextEurekaSample = Environment.TickCount64 + 5000;
            var sample = new { dungeon = 3, floor = dd->Floor, territory,
                fk.Generation, layout = FloorMapKey.For(dd)?.ToString(), spawn,
                phase = decision.Phase.ToString(), decision.Offset, position = new { playerPos.X, playerPos.Y, playerPos.Z },
                _activity.PassageOpen, _activity.InCombat, evidence.Available, siteCount = _sites.Count };
            _record?.Invoke("eureka-floor-sample", sample);
            EurekaDiagnostics.Record("eureka-floor-sample", sample);
        }
        if (lastEurekaPhase != decision.Phase)
        {
            lastEurekaPhase = decision.Phase;
            CommitProtected = false;
            ClearCommit();
            _record?.Invoke("eureka-phase", new { dungeon = 3, floor = dd->Floor, spawn,
                phase = decision.Phase.ToString(), decision.Offset, decision.AllowNewTargets });
        }
        if (decision.Phase == EurekaPhase.Explore)
        {
            // Combat phases use +14 and cannot open chests. In the later
            // looting phase, finish any revealed U coffer before ordinary chests.
            var revealedBanded = _sites
                .Where(s => s.Status == ObjectiveSiteStatus.Open && s.Kind == ObjectiveSiteKind.BandedHoard &&
                    !_failedWorkKeys.ContainsKey(SiteKey(s)))
                .Select(s => (ObjectiveSite?)s).FirstOrDefault();
            if (revealedBanded is { } banded)
            {
                CommitHead(banded);
                Status = "U宫：先开启已现身的埋藏宝箱";
                return true;
            }
            return false; // Hand off to the original ordinary-chest/passage scheduler.
        }
        if (_workPolicy.DiscoveryOnly) return false;
        if (decision.Phase == EurekaPhase.InitialRoom)
        {
            if (spawn < 0 || !evidence.Available)
            {
                CommitHead(null);
                Status = "U宫：等待初始房间的有效观测";
                return true;
            }
            if (chest.HasValue) CommitHead(chest);
            else if (!observed && MapPos.TryGetRoomCenter(dd, spawn, out var center))
            {
                // Existing probe operation completes only after arrival, dwell and a newer object snapshot.
                var probe = new ObjectiveSite(-301, ObjectiveSiteKind.RoomProbe, spawn, center,
                    .4f, 1f, ObjectiveSiteStatus.Open, Key: probeKey);
                if (!_sites.Any(s => SiteKey(s) == probeKey)) _sites.Add(probe);
                CommitHead(probe);
            }
            else CommitHead(null);
        }
        else if (decision.Phase is EurekaPhase.OpenPassage or EurekaPhase.FinishCombat)
        {
            // Keep the original chase/search implementation: no target -> search connected rooms.
            // Passage open -> it may finish existing aggro but never acquire new targets.
            var quota = new ObjectiveSite(-302, ObjectiveSiteKind.Quota, -1,
                ChasePositionProvider?.Invoke() ?? playerPos, 10, 10, ObjectiveSiteStatus.Open, Key: "quota");
            if (!_sites.Any(s => SiteKey(s) == "quota")) _sites.Add(quota);
            CommitHead(quota);
        }
        else CommitHead(null);
        Status = $"U宫：{decision.Phase}；高度 {decision.Offset:+0;-0;0}";
        return true;
    }
}
