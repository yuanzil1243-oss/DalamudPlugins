using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Core.EurekaOrthos;
using DeepDungeon.Fsd.Dalamud;
using DeepDungeon.Fsd.Dalamud.Map;
using DeepDungeon.Fsd.Dalamud.Runtime;
using DeepDungeon.Fsd.Dalamud.Coord;
using DeepDungeon.Fsd.Runtime;
using MasterPlayer.MechanicRuntime;

Console.OutputEncoding = System.Text.Encoding.UTF8;
int checks = 0;
if (args.Contains("--u30-replay"))
{
    Console.WriteLine($"Passed {EurekaBoss30Checks.Run()} U30 checks.");
    return;
}
if (args.Contains("--u-floor-escape-checks"))
{
    Console.WriteLine($"Passed {EurekaFloorEscapeChecks.Run()} U floor escape checks.");
    return;
}
if (args.Contains("--u40-direction-checks"))
{
    checks = EurekaBoss40NavigationChecks.Run();
    Console.WriteLine($"Passed {checks} U40 direction-lock checks.");
    return;
}
checks += EurekaStartupChecks.Run();
checks += EurekaHitEvidenceChecks.Run();
checks += EurekaThreatChecks.Run();
checks += EurekaLootSprintChecks.Run();
checks += EurekaDreadAndRangedChecks.Run();
checks += EurekaHoardContinuityChecks.Run();
checks += EurekaHoardLootChecks.Run();
checks += EurekaEntryAndAssistanceChecks.Run();
checks += EurekaFortuneChecks.Run();
checks += EurekaBoss30Checks.Run();
checks += EurekaBoss40NavigationChecks.Run();
checks += EurekaFloorEscapeChecks.Run();
checks += EurekaFreeExplorationChecks.Run();
checks += EurekaHeightChecks.Run();
checks += EurekaMechanicFeedChecks.Run();
checks += EurekaMissingMapMechanicChecks.Run();
checks += EurekaMap3140Checks.Run();
checks += EurekaCapturedMapChecks.Run();
if (args.Contains("--boss30-benchmark")) EurekaBoss30Checks.Benchmark();
void Check(bool value, string message) { checks++; if (!value) throw new Exception(message); }

for (int floor = 1; floor <= 100; floor++)
{
    uint territory = (uint)(1099 + (floor - 1) / 10);
    Check(EurekaFloorPolicy.Matches(3, territory, floor), "supported floor boundary");
    foreach (uint other in new uint[] { 0, 1, 2, 4 })
        Check(!EurekaFloorPolicy.Matches(other, territory, floor), "other dungeon isolation");
    Check(!EurekaFloorPolicy.Matches(3, territory + 1, floor), "territory identity");
}

var policy = new EurekaFloorPolicy();
EurekaFacts facts = new(true, true, true, false, true, 3, 1099, 1, 1,
    false, false, false, false, false);
void Phase(EurekaFacts f, EurekaPhase phase, float offset, bool allow)
{
    var d = policy.Update(f);
    Check(d.Phase == phase && d.Offset == offset && d.AllowNewTargets == allow, $"phase {phase}");
}
Phase(facts, EurekaPhase.InitialRoom, -7, false);
Phase(facts with { InitialRoomResolved = true }, EurekaPhase.OpenPassage, 14, true);
Phase(facts, EurekaPhase.OpenPassage, 14, true); // Latched until a new floor.
Phase(facts with { PassageOpen = true, InCombat = true }, EurekaPhase.FinishCombat, 14, false);
Phase(facts with { PassageOpen = true }, EurekaPhase.Explore, -7, false);
Phase(facts with { Floor = 2, Generation = 2 }, EurekaPhase.InitialRoom, -7, false);
Phase(facts with { Generation = 3 }, EurekaPhase.InitialRoom, -7, false);
for (int floor = 10; floor <= 30; floor += 10)
{
    Phase(facts with { Floor = floor, Territory = (uint)(1099 + (floor - 1) / 10) }, EurekaPhase.Boss, 0, false);
    Check(!DeepDungeonBossPolicy.UsesSpin(3, floor), "U bosses use internal mechanics, not spin");
}
foreach (var boss in new (uint Oid, string Module)[] { (0x3D54, "Eureka10Encounter"),
    (0x3E77, "Eureka20Encounter"), (0x3D9A, "Eureka30Encounter") })
{
    var info = EurekaEncounterCatalog.Create(boss.Oid);
    Check(info?.GetType().Name == boss.Module,
        $"built-in encounter registry recognizes {boss.Module}");
}
foreach (var invalid in new[] { facts with { Enabled = false }, facts with { Running = false },
    facts with { Alive = false }, facts with { Transitioning = true }, facts with { Valid = false },
    facts with { Dungeon = 4 }, facts with { Floor = 101, Territory = 1109 } })
    Phase(invalid, EurekaPhase.Inactive, 0, false);

for (int floor = 1; floor <= 30; floor++)
{
    int group = (floor - 1) / 10 * 10 + 1;
    var f = new ContinueExplorationFacts(true, false, true, true, false, true, 1, 31,
        3, 3, floor, group, group + 9, true);
    uint territory = (uint)(1099 + (floor - 1) / 10);
    Check(EurekaStartPolicy.TryAttach(f, territory, out int start, out _) && start == group, "in-duty attach all supported floors");
    foreach (var bad in new[] { f with { Running = true }, f with { ObservationValid = false },
        f with { PlayerAlive = false }, f with { InDuty = false }, f with { Transitioning = true },
        f with { Character = 0 }, f with { Job = 0 }, f with { DungeonId = 4 }, f with { RangeEnd = 100 } })
        Check(!EurekaStartPolicy.TryAttach(bad, territory, out _, out _), "attach rejected when identity not reliable");
}

EurekaRuntime.Enabled = true;
Check(!EurekaRuntime.SteadyChestStrategy && EurekaRuntime.LimitChestSearchToRoute(true, false),
    "default chest strategy uses the fast route after passage opens");
Check(!EurekaRuntime.LimitChestSearchToRoute(false, false) && !EurekaRuntime.LimitChestSearchToRoute(true, true),
    "no route filter before passage or during combat");
EurekaRuntime.SteadyChestStrategy = true;
Check(!EurekaRuntime.LimitChestSearchToRoute(true, false), "steady strategy keeps full-floor chest search");
EurekaRuntime.SteadyChestStrategy = false;
Check(EurekaRuntime.LimitChestSearchToRoute(true, false), "turning steady off restores fast route");
var decision = policy.Update(facts with { InitialRoomResolved = true });
EurekaRuntime.Publish(new(1099, 1, 10, decision, 1000));
Check(EurekaRuntime.TryRead(3, 1099, 1, 1000, out _), "fresh publication");
Check(!EurekaRuntime.TryRead(3, 1099, 2, 1000, out _), "other floor rejects stale height");
Check(!EurekaRuntime.TryRead(4, 1099, 1, 1000, out _), "other dungeon rejects height");
Check(!EurekaRuntime.TryRead(3, 1099, 1, 2001, out _), "stale publication");
Check(!EurekaRuntime.TryRead(3, 1099, 1, 999, out _), "clock reversal rejects height");
EurekaRuntime.Release(9);
Check(EurekaRuntime.Frame != null, "old generation cannot release current");
EurekaRuntime.Release(10);
Check(EurekaRuntime.Frame == null, "owner releases publication");
EurekaRuntime.Publish(new(1099, 1, 11, decision, 1000));
EurekaRuntime.Enabled = false;
Check(!EurekaRuntime.LimitChestSearchToRoute(true, false), "unloaded module never filters chest routes");
Check(EurekaRuntime.Frame == null && !EurekaRuntime.TryRead(3, 1099, 1, 1000, out _), "disable clears authorization");

for (int group = 1; group <= 10; group++)
    for (int layout = 0; layout <= 1; layout++)
    {
        var key = new FloorMapKey(3, group, (uint)(1098 + group), layout);
        Check(EurekaMapAvailability.Has(key), "map resource present");
        FloorMap.Reset();
        var map = FloorMap.Get(key, (byte)((group - 1) * 10 + 1));
        Check(map != null && !FloorMap.Failed && map.Source == "built-in", "actual upstream gzip/map loader");
        Check(map!.Centers.Count(c => c.HasValue) == 21 && map.Doors.Length == 28, "room and door data survived embedding");
        Check(map.PixelSize == .25f && map.Width > 1000 && map.Height > 1000, "map scale");
        foreach (var door in map.Doors) Check(map.Centers[door.Cell].HasValue, "door maps to valid room");
        var openFlags = new ushort[25];
        for (int i = 0; i < map.Centers.Length; i++) if (map.Centers[i].HasValue) openFlags[i] = 15;
        var open = new NavBitmap(map, key, openFlags);
        Check(open.RoomAnchors.Count == 21 && open.ClosedBoxes == 0, "actual native room flags overlay: open doors");
        var closed = new NavBitmap(map, key, new ushort[25]);
        Check(closed.RoomAnchors.Count == 0 && closed.ClosedBoxes == 28, "actual native room flags overlay: closed doors");
        foreach (var anchor in open.RoomAnchors) Check(open.CanStand(anchor.Pos), "native room anchors remain walkable after clearance dilation");
    }
Check(!EurekaMapAvailability.Has(new(3, 9, 1107, 2)), "unknown U81+ layout remains unavailable");
Check(!EurekaMapAvailability.Has(new(4, 1, 1099, 0)), "other dungeon cannot read U maps");

var slots = new[] { new SaveSlotSnapshot(0, false, 11, "11", "self") { RowFingerprint = new('a', 64) },
    new SaveSlotSnapshot(1, true, 0, "empty") };
Check(FarmingPlan.TryCreate(FarmingMode.DeepProgression, SaveUse.Create, 1, 1, false, false,
    true, true, false, out var partyTemplate, out _, 3), "U party template");
foreach (int group in Enumerable.Range(0, 10).Select(i => 1 + i * 10))
foreach (int mode in new[] { 0, 1, 2 })
{
    var order = new PartyOrder(1, 3, mode == 0 ? 1 : group, 100, mode, default, Dig: true);
    var round = order.BindRoundPlan(partyTemplate!, group, 42, 25);
    Check(ExtensionDungeonCatalog.SupportsPlan(round) && round.PartyHoard && round.ExternalSave &&
        round.ExternalSaveCharacter == 42 && round.ExternalSaveJob == 25,
        $"U party execution group {group} mode {mode}");
}
Check(!ExtensionDungeonCatalog.SupportsPlan(partyTemplate! with { StartFloor = 11 }),
    "U floor 11 remains invalid as a fresh solo progression origin");
Check(PartyCooperation.TryPartySlot(slots, true, 11, 0, 100, out _, out _) &&
    !PartyCooperation.TryPartySlot(slots, true, 1, 0, 100, out _, out _) &&
    !PartyCooperation.TryPartySlot([slots[1], slots[1] with { Index = 0 }], true, 1, null, 100, out _, out _),
    "U party still verifies the actual save group and refuses empty saves");
Check(PartyCooperation.TryPartySlot([new(0, false, 31, "31"), slots[0] with { Index = 1 }],
    true, 11, null, 100, out var teamSlot, out _) && teamSlot.Index == 1,
    "U in-duty restart can continue at 11 without removing a solo save");
Check(ContinuationSavePolicy.TryResolve(slots, 1, 100, out var source, out _) && source.Index == 0 && source.StartFloor == 11,
    "post-clear original save identification");
Check(!ContinuationSavePolicy.TryResolve([slots[0], slots[0] with { Index = 1 }], 1, 100, out _, out _),
    "ambiguous save stops without selecting or deleting");

var plan = new FarmingPlan(FarmingMode.DeepProgression, SaveUse.Create, 1, 1, false, true, true, true, false)
    { DungeonId = 3, FreeExploration = true, EndFloor = 30 };
var options = new RunOptions { OpenGold = true, OpenSilver = true, BandedEnabled = true };
Check(!EurekaWorkPolicy.CanCollectRevealedBandedChest(3, 1, 1099, EurekaPhase.OpenPassage),
    "U +14 passage/combat phase defers revealed hoard opening");
Check(!EurekaWorkPolicy.CanCollectRevealedBandedChest(3, 1, 1099, EurekaPhase.FinishCombat),
    "U +14 finish-combat phase defers revealed hoard opening");
Check(EurekaWorkPolicy.CanCollectRevealedBandedChest(3, 1, 1099, EurekaPhase.Explore),
    "U looting phase permits revealed hoard opening");
Check(!EurekaWorkPolicy.CanCollectRevealedBandedChest(4, 1, 1099, EurekaPhase.Explore),
    "revealed-hoard phase exception is U-only");
var baseWork = new FloorWorkPolicy(false, false, false, true, true, false);
var uWork = EurekaWorkPolicy.Adapt(plan, options, baseWork, 1, 1099);
Check(uWork.HarvestChests && uWork.SearchHoard, "U chest exploration and hoard option work together");
Check(EurekaWorkPolicy.Adapt(plan with { DungeonId = 4 }, options, baseWork, 1, 1099) == baseWork,
    "work policy does not change other dungeons");
Check(EurekaWorkPolicy.Adapt(plan, options, baseWork, 31, 1102).HarvestChests, "mapped assisted floor adopts U exploration policy");
Check(EurekaWorkPolicy.Adapt(plan, options, baseWork, 101, 1109) == baseWork, "unsupported floor does not adopt U policy");

foreach (var enabled in new[] { false, true })
{
    var partyPlan = plan with { PartyHoard = enabled, ExternalSave = true };
    var partyOptions = new DeepDungeon.Fsd.Runtime.RunOptions { BandedEnabled = enabled, OpenGold = true, HarvestChestsRequired = true };
    var work = EurekaWorkPolicy.Adapt(partyPlan, partyOptions, baseWork, 1, 1099);
    Check(work.SearchHoard == enabled && work.HarvestChests, "U party dig independent of chest harvesting");
}

NewFolder3.YAxisPacketTests.Run();
Console.WriteLine($"U宫探索检查通过：{checks}项；包含实际嵌入底图读取。未进行游戏内实测。");



