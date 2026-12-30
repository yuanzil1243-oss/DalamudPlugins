using System.IO.Compression;
using System.Net;
using System.Reflection;
using System.Text;
using System.Text.Json;
using Dalamud.Plugin.Services;
using DeepDungeon.Fsd.Core;
using DD = DeepDungeon.Fsd.Runtime;
using Coord = DeepDungeon.Fsd.Dalamud.Coord;
using DeepDungeon.Fsd.Dalamud;
using DeepDungeon.Fsd.Dalamud.GameState;
using DeepDungeon.Fsd.Dalamud.Runtime;

namespace NewFolder3;

internal static class Program
{
    public static int Main()
    {
        int passed = 0;
        passed += Run("party-passage-assist", TestPartyPassageAssist);
        passed += Run("party-orthos-76-phoenix-offset-replay", () =>
        {
            var point = new System.Numerics.Vector3(-193.53f, 14.05f, 368.37f);
            foreach (var player in new[]{new System.Numerics.Vector3(-191.29f,.11f,368.85f),
                new System.Numerics.Vector3(-193.63f,.08f,368.37f)})
            {
                Assert(!new NavigationRange(12,NavigationDistanceMetric.Spatial).HasArrived(player,point), "old approach never arrived");
                Assert(PartyCooperation.PhoenixApproach(point.Y-player.Y).HasArrived(player,point), "attempt readiness at projected target");
            }
            Assert(PartyCooperation.PhoenixApproach(0).Radius == 12 &&
                !PartyCooperation.PhoenixApproach(14).HasArrived(System.Numerics.Vector3.Zero, new(7,14,0)), "approach closer at large height difference");
            Assert(!PartyCooperation.PhoenixStalled(0,11999,false) && PartyCooperation.PhoenixStalled(0,12000,false) &&
                PartyCooperation.PhoenixStalled(0,200,true), "bound attempts and release failed navigation");
        });
        passed += Run("potion-exchange-lots-and-receipts", TestPotionExchange);
        passed += Run("potion-exchange-readiness", TestPotionReadiness);
        passed += Run("atlas-zip-share-and-dedup", TestAtlas);
        passed += Run("food-global-config-and-meal-filter", TestMealSelection);
        passed += Run("food-four-dungeons-and-boss", TestMealFloors);
        passed += Run("food-receipts-retries-and-boss-timeout", TestMealReceipt);
        passed += Run("party-policy", TestParty);
        passed += Run("party-hoard-four-dungeons", TestPartyHoard);
        passed += Run("party-hoard-rooms", TestPartyHoardRooms);
        passed += Run("party-hoard-signals", TestPartyHoardSignals);
        passed += Run("party-hoard-four-client-replay", TestPartyHoardReplay);
        passed += Run("party-staggered-passage", TestPartyStaggeredPassage);
        passed += Run("party-clear-then-rejoin", TestPartyReturn);
        passed += Run("party-split-chat-regroup", TestPartySplitChat);
        passed += Run("party-height-four-dungeons", TestPartyHeight);
        passed += Run("party-entry-late-confirmation", TestPartyEntryGuard);
        passed += Run("party-roles-and-rescue", TestRescueRoles);
        passed += Run("party-boss-ready", TestPartyBoss);
        passed += Run("party-roles-and-pull", TestPartyRoles);
        passed += Run("party-late-loader-and-loss", TestPartyArrival);
        passed += Run("party-overflow", TestPartyRelief);
        passed += Run("party-local-save", TestPartySave);
        passed += Run("y-axis-movement-packets", YAxisPacketTests.Run);
        passed += Run("public-no-service-build-profile", TestPublicNoServiceBuildProfile);
        passed += Run("public-allow-all-access-gate", TestPublicAllowAllAccessGate);
        passed += Run("detailed-map-host-options-no-service", TestDetailedMapHostOptionsNoService);
        passed += Run("catalog-manager-no-http-when-unavailable", TestCatalogManagerNoHttpWhenUnavailable);
        passed += Run("community-evidence-upload-contract", TestCommunityEvidenceUploadContract);
        passed += Run("community-usage-scenario-index-mapping", TestCommunityUsageScenarioIndexMapping);
        passed += Run("community-usage-telemetry-contract", TestCommunityUsageTelemetryContract);
        passed += Run("community-long-run-log-contract", TestCommunityLongRunLogContract);
        passed += Run("run-log-export-loaded-version", TestRunLogExportVersion);
        passed += Run("party-same-second-run-log-ownership", TestConcurrentPartyLogs);
        passed += Run("party-failure-withdrawal-retry-and-rejoin", TestPartyRecovery);
        passed += Run("navigation-auto-provider-selection", NavigationProviderTests.Selection);
        passed += Run("navigation-plan-state-and-ownership", NavigationProviderTests.Ownership);
        passed += Run("navigation-passage-and-recovery", NavigationProviderTests.Passage);
        passed += Run("public-manifest-and-release-feed-roots", TestPublicManifestAndReleaseFeedRoots);
        passed += Run("entrance-travel", () =>
        {
            foreach (var (id,zone,crystal) in new (uint,uint,uint)[] { (1,153,5),(2,613,106),(3,156,24),(4,816,146) })
            {
                var r = EntranceRoute.For(id)!.Value;
                if (r.Territory != zone || r.Crystal != crystal ||
                    r.Decide(128,false,false,false,false,0) != TravelStep.Teleport ||
                    r.Decide(128,false,false,true,false,3000) != TravelStep.Wait ||
                    r.Decide(128,false,false,true,false,45000) != TravelStep.Failed ||
                    r.Decide(0,false,false,false,false,0) != TravelStep.Wait ||
                    r.Decide(zone,false,false,true,false,8000) != TravelStep.Navigate ||
                    r.Decide(zone,false,false,false,true,0) != TravelStep.Ready ||
                    r.Decide(128,true,false,false,false,0) != TravelStep.Ready ||
                    r.Decide(128,false,true,false,false,0) != TravelStep.Ready ||
                    r.ViaFerry(r.Entrance) || r.ViaFerry(EntranceRoute.Ferry) != (id==3))
                    throw new Exception($"Entrance route {id}");
            }
            if (!EntranceRoute.FerryPrompt("要前往八剑士前庭吗？") || EntranceRoute.FerryPrompt("确认删除存档？") ||
                EntranceRoute.For(0)!=null) throw new Exception("Travel guard");
            if (EntranceRoute.RecoveryProvider([("vnavmesh",false,true),("vnavmesh CN",false,true)]) != "vnavmesh CN" ||
                EntranceRoute.RecoveryProvider([("vnavmesh",true,true),("vnavmesh CN",false,true)]) != null ||
                EntranceRoute.RecoveryProvider([("vnavmesh CN",false,false)]) != null ||
                EntranceRoute.RecoveryProvider([("vnavmesh CN",false,true),("vnavmesh CN",false,true)]) != null)
                throw new Exception("Navigation recovery");
            var stock = new ProgressionItemStock(2,true);
            var sealedFloor = new ProgressionItemSnapshot(ProgressionItemStage.Final, ProgressionFloorPressure.Single,
                3,false,false,false,false,default,stock,default,default,default,default);
            if (ProgressionItemPolicy.Decide(sealedFloor,true,true).Item != ProgressionItem.Serenity ||
                ProgressionItemPolicy.Decide(sealedFloor,true,false).Item != ProgressionItem.None ||
                ProgressionItemPolicy.Decide(sealedFloor with { PassageOpen=true },true,true).Item != ProgressionItem.None ||
                ProgressionItemPolicy.Decide(sealedFloor with { Serenity=default, FloorClear=stock },true,true).Item != ProgressionItem.FloorClear ||
                ProgressionItemPolicy.Decide(sealedFloor with { Stage=ProgressionItemStage.Penultimate,
                    Pressure=ProgressionFloorPressure.Severe, Serenity=new(1,true) },true,true).Item != ProgressionItem.None)
                throw new Exception("HoH machinist reserves");
        });
        passed += LocalFeatureTests.Run();
        passed += OptionalDungeonEntryTests.Run();
        passed += ContinuationFeatureTests.Run();
        passed += FreeExplorationTests.Run();
        passed += OfflineMapTests.Run();
        passed += LegacyConfigTests.Run();
        passed += TerminalRewardExitTests.Run();
        passed += RecoveryAndPauseTests.Run();
        passed += RotationDiagnosticTests.Run();
        passed += GcdWaitSettingsTests.Run();
        passed += AntiKickPulseTests.Run();
        passed += FailureRestartAuditTests.Run();
        passed += ExitReceiptTests.Run();
        passed += PauseCancellationTests.Run();
        passed += AetherpoolExchangeTests.Run();
        passed += RelicPresetTests.Run();
        passed += PassageRoutingRegressionTests.Run();
        passed += ModeContinuationTests.Run();
        passed += FailedAttemptRecoveryTests.Run();
        passed += KnockbackProtectionTests.Run();
        passed += HoardProbeRegressionTests.Run();
        passed += RelicOffenseItemTests.Run();
        passed += UOrthosSilverChestOvercapTests.Run();
        passed += FreeBlindSearchTests.Run();
        passed += TriggerCounterTests.Run();
        passed += BossApproachAndManualInputTests.Run();
        Console.WriteLine($"NewFolder3 contract tests: {passed} passed");
        return 0;
    }

    private static int Run(string name, Action test)
    {
        test();
        Console.WriteLine($"  ok  {name}");
        return 1;
    }

    private static void TestPartyRoles()
    {
        var policy = new PartyPolicy(7, 1, 0, 0, 61, 7, true);
        var tank = PartyRoles.Resolve(policy, 7, 4, 4, 4);
        Assert(tank.Caller == 1 && tank.Tank == 2 && tank.Opener == 2, "captain/caller and tank independent");
        Assert(tank.Orbit(2) && !tank.Orbit(1) && !tank.Orbit(0), "tank owns spin");
        Assert(tank.Scout(2, false) && !tank.Scout(2, true) && !tank.Scout(1, false), "split then follow");
        var low = PartyRoles.Resolve(policy, 7, 2, 0, 0);
        Assert(low.Tank == -1 && low.Opener == 0 && low.Orbit(1) && low.Orbit(2) &&
            low.Scout(1, true), "no stance and no ranged action");
        var ten = PartyRoles.Resolve(policy, 7, 2, 2, 0);
        Assert(ten.Opener == 1 && ten.Scout(1, true) && ten.Caller == 0, "stance without ranged pull");
        Assert(PartyRoles.Resolve(policy, 3, 4, 4, 4).Opener == 1, "dead tank fallback");
        var multiple = PartyRoles.Resolve(policy, 15, 14, 14, 14);
        Assert(multiple.Tank == 1 && multiple.Orbit(1) && !multiple.Orbit(2), "one stable spinner even with multiple tanks");
        var gate = new PartyPullGate();
        Assert(gate.Wait(0, 2, false, false, 0) && !gate.Wait(2, 2, false, false, 50), "opener pulls first");
        Assert(gate.Wait(0, 2, true, true, 100) && gate.Wait(0, 2, true, false, 700) &&
            gate.Wait(0, 2, true, true, 900) && gate.Wait(0, 2, true, true, 1699) &&
            !gate.Wait(0, 2, true, true, 1700) && !gate.Wait(0, 2, true, false, 1800), "stable target then latch");
        Assert(gate.Wait(0, 1, true, false, 2000) && !gate.Wait(0, 1, true, false, 6000) &&
            gate.Wait(0, 1, false, false, 7000), "new lead, bounded wait, reset after fight");
        foreach (uint job in new uint[] { 21, 25, 27 })
        foreach (uint dungeon in new uint[] { 1, 2 })
        {
            var facts = new ContinueExplorationFacts(true, false, true, true, false, true, 1, job,
                dungeon, dungeon, 10, 1, 10, true);
            Assert(!ContinueExplorationPolicy.TryAttach(facts, out _, out _) &&
                ContinueExplorationPolicy.TryAttach(facts, out _, out _, party: true), "only party expands job support");
        }
        Assert(!PartyCooperation.CanRaise(27, 11, 10000) && !PartyCooperation.CanRaise(27, 12, 2399) &&
            !PartyCooperation.CanRaise(25, 100, 10000) && PartyCooperation.CanRaise(27, 12, 2400), "resurrection eligibility");
        Assert(PartyCooperation.RaiseSeat(10, 2399) == -1 && PartyCooperation.RaiseSeat(10, 2400) == 1 &&
            PartyCooperation.RaiseSeat(10, 6399) == 1 && PartyCooperation.RaiseSeat(10, 6400) == 3 &&
            PartyCooperation.RaiseSeat(10, 10400) == -1 && PartyCooperation.RaiseSeat(0, 2400) == -1,
            "summoner turns must expire into normal rescue");
    }

    private static void TestRescueRoles()
    {
        for (int mask = 1; mask < 16; mask++)
        for (int live = 0; live < 16; live++)
        {
            int helpers = live & mask;
            var p = new PartyPolicy(mask, PartyCooperation.First(mask), 0, 0, 1, 3, true);
            int caller = PartyCooperation.Caller(p, live);
            Assert(helpers == 0 ? caller == -1 : (helpers & 1 << caller) != 0, "living caller only");
            Assert(PartyCooperation.RescueSeat(helpers, 2399, false) == -1, "wait for auto raise");
            int reached = 0;
            for (int i = 0; i < 4; i++)
            {
                long elapsed = 2400 + 12000 * i;
                int who = PartyCooperation.RescueSeat(helpers, elapsed, false);
                if (who >= 0) reached |= 1 << who;
                Assert(PartyCooperation.RescueSeat(helpers, elapsed, true) == PartyCooperation.First(helpers),
                    "only one altar user");
                int owner = p.Owner(1, i, live);
                Assert(helpers == 0 ? owner == -1 : (helpers & 1 << owner) != 0, "dead excluded from rooms");
            }
            Assert(reached == helpers, "all helpers get a chance when no altar");
        }
        Assert(PartyCooperation.Altar(1) == 2007187 && PartyCooperation.Altar(2) == 0x1EA9A2 &&
            PartyCooperation.Altar(3) == 0x1EB866 && PartyCooperation.Altar(4) == 0x1EBE23 &&
            PartyCooperation.Altar(5) == 0, "CN return actor IDs");
    }

    private static void TestPartyArrival()
    {
        for (int count = 2; count <= 4; count++)
        {
            int mask = (1 << count) - 1;
            var gates = Enumerable.Range(0, count).Select(i => new PartyFloorGate(mask)).ToArray();
            foreach (var gate in gates) gate.Reset(11);
            for (long tick = 0; tick < 48000; tick += 100)
            {
                for (int i = 0; i < count; i++)
                {
                    if (i == count - 1 && tick < 12300) continue;
                    gates[i].Announce(i, tick, missing =>
                    {
                        for (int j = 0; j < count; j++)
                        {
                            if (j == i || j == count - 1 && tick < 12300 || j == 0 && tick < 14000) continue;
                            gates[j].Receive(11, i, missing, j, tick);
                        }
                        return true;
                    });
                }
                if (tick < 12300) Assert(gates.All(x => !x.Released), "wait for slow participant");
            }
            Assert(gates.All(x => x.Released), "recover missed arrival replies");
        }
        var failed = new PartyFloorGate(3);
        failed.Reset(21);
        failed.Receive(21, 1, 1, 0, 0);
        Assert(!failed.Announce(0, 0, _ => false) && failed.Announce(0, 9000, _ => true), "retry own failed reply");
    }

    private static void TestPartyBoss()
    {
        var gate = new PartyFloorGate(13);
        gate.Reset(10);
        Assert(!gate.Mark(10, 1) && !gate.Mark(9, 2) && !gate.Mark(10, 5), "no manual, stale or extra participants");
        Assert(gate.Mark(10, 3) && gate.Mark(10, 3) && gate.Mark(10, 0) && !gate.Open && gate.Missing == 4, "dedup");
        Assert(gate.Mark(10, 2) && gate.Open, "all ready");
        gate.Reset(20);
        Assert(!gate.Open && !gate.Mark(10, 2) && gate.Missing == 13, "reset on next floor");
    }

    private static void TestPartyRelief()
    {
        var p = new PartyPolicy(13, 0, 5, 8, 61, 3, true);
        var limits = new PartyRelief();
        Assert(PartyCooperation.Recipient(5, [80, 0, 15, 2]) == 2 &&
            PartyCooperation.Recipient(5, [0, 0, 0, 0]) == 0 &&
            PartyCooperation.Recipient(0, [1]) == -1, "prefer least remaining then lowest slot");
        Assert(!limits.Accept(p, 1, 1, 2, 2, 15, 1) && !limits.Accept(p, 0, 1, 2, 3, 15, 1) &&
            !limits.Accept(p, 0, 1, 2, 2, 9, 1) && !limits.Accept(p, 0, 1, 2, 14, 15, 1), "reject out of scope");
        Assert(limits.Accept(p, 0, 1, 2, 2, 15, 1) && !limits.Accept(p, 3, 1, 0, 2, 15, 2) &&
            limits.Accept(p, 0, 2, 3, 3, 15, 2) && !limits.Accept(p, 0, 1, 2, 2, 15, 9000) &&
            limits.Accept(p, 0, 3, 2, 2, 15, 9000), "independent grants, no replay or simultaneous use");
    }

    private static void TestPartySave()
    {
        var full = new SaveSlotSnapshot(1, false, 21, "21");
        var empty = new SaveSlotSnapshot(0, true, 0, "");
        Assert(PartyCooperation.TryPartySlot([full,empty], false, 1, null, 100, out var choice, out _) &&
            choice == empty, "use local empty slot");
        Assert(PartyCooperation.TryPartySlot([full,empty], true, 21, null, 100, out choice, out _) &&
            choice == full, "local existing slot");
        var other = full with { Index = 0, StartFloor = 11, Progress = "11" };
        var same = full with { Index = 0 };
        Assert(!PartyCooperation.TryPartySlot([full,empty], true, 11, 1, 100, out _, out _) &&
            !PartyCooperation.TryPartySlot([full,same], true, 21, null, 100, out _, out _) &&
            !PartyCooperation.TryPartySlot([full with { FailedRun = true },empty], true, 21, 1, 100, out _, out _) &&
            !PartyCooperation.TryPartySlot([full,empty], true, 21, 0, 100, out _, out _), "no substitution");
        Assert(!PartyCooperation.TryPartySlot([full,other], false, 1, null, 100, out _, out _) &&
            !PartyCooperation.TryPartySlot([full,other], true, 1, null, 100, out _, out _) &&
            !PartyCooperation.TryPartySlot([full,full], true, 21, null, 100, out _, out _) &&
            !PartyCooperation.TryPartySlot([full], true, 21, null, 100, out _, out _), "no free slot, no match or malformed list");
        foreach (var blocked in new[] { same with { Enterable = false }, same with { FailedRun = true }, same with { CompletedRun = true } })
            Assert(PartyCooperation.TryPartySlot([blocked,full], true, 21, null, 100, out choice, out _) && choice == full &&
                !PartyCooperation.TryPartySlot([blocked,full], true, 21, 0, 100, out _, out _), "only unbound may skip unusable slot");
        Assert(!PreparedSavePolicy.TryResolve([full,other], null, false, 11, out _, out _), "solo policy unchanged");
        foreach (uint dungeon in new uint[] { 1, 2, 3, 4 })
        {
            int max = dungeon == 1 ? 200 : 100;
            var order = new PartyOrder(123, dungeon, 1, 30, 2, new PartyPolicy(3, 0, 0, 0, 1, 7, true));
            var captain = new PartyDispatch(order, 0, 0) { Send = _ => true };
            Assert(captain.Attach && captain.EntrySource(max) == null, "in-duty attach skips entry");
            captain.Group += 10;
            var team = other with { Index = 1 };
            var binding = captain.EntrySource(max)!;
            Assert(binding.Observe([same,team], out choice, out _) && choice == team, "attach then 11 selects second slot");
            Assert(!binding.Observe([other,full], out _, out _), "never switch on re-read");
            var restart = new PartyDispatch(order with { Mode = 1, First = 11 }, 0, 0) { Send = _ => true };
            Assert(restart.EntrySource(max)!.Observe([same,team], out choice, out _) && choice == team &&
                PartyCooperation.TryPartySlot([full,other], true, 11, null, max, out choice, out _) && choice == other,
                "restart from 11 with different local slots");
            Assert(!restart.EntrySource(max)!.Observe([other,team], out _, out var why) && why.Contains("指定"),
                "ambiguous progress requests a local choice");
            var manual = new PartyDispatch(restart.Order, 0, 0, 1) { Send = _ => true };
            Assert(manual.EntrySource(max)!.Observe([other,team], out choice, out _) && choice == team &&
                !manual.EntrySource(max)!.Observe([other,full], out _, out _), "manual slot must match");
            manual.Group += 10;
            Assert(manual.EntrySource(max)!.Observe([same,full], out choice, out _) && choice == full,
                "21 follows bound slot even on tie");
            Assert(new PartyDispatch(order with { Mode = 0 }, 0, 0, 1) { Send = _ => true }.Slot == null,
                "new runs ignore local continuation preference");
            var last = full with { StartFloor = max - 9, Progress = (max - 9).ToString() };
            Assert(PartyCooperation.TryPartySlot([other,last], true, max - 9, null, max, out choice, out _) && choice == last &&
                !PartyCooperation.TryPartySlot([other,last], true, max + 1, null, max, out _, out _), "terminal group limit");
        }
    }

    private static void TestPotionExchange()
    {
        var cfg = JsonSerializer.Deserialize<DD.FsdSettings>("{}")!;
        Assert(!cfg.AutoExchangePotion && cfg.PotionExchangeThreshold == 30 && cfg.PotionExchangeGoal == 99, "opt in");
        cfg.AutoExchangePotion = true;
        cfg.AutoUseRecoveryPotion = false;
        cfg.PotionExchangeThreshold = 12;
        cfg.PotionExchangeGoal = 77;
        var saved = JsonSerializer.Deserialize<DD.FsdSettings>(JsonSerializer.Serialize(cfg))!;
        Assert(saved.AutoExchangePotion && !saved.AutoUseRecoveryPotion &&
            saved.PotionExchangeThreshold == 12 && saved.PotionExchangeGoal == 77, "independent preference");
        Assert(PotionExchange.For(0) == null && PotionExchange.For(5) == null, "unknown dungeon");
        foreach (uint id in new uint[]{1, 2, 3, 4})
        {
            var r = PotionExchange.For(id)!;
            Assert(DungeonCatalog.TryGetByDungeonId(id, out var d) && d.PotsherdItemId == r.Shard &&
                d.RecoveryPotionItemId == r.Potion && r.Matches(d.RecoveryPotionItemId,20,d.PotsherdItemId,1), "catalog pair");
            var other = PotionExchange.For(id % 4 + 1)!;
            Assert(!r.Matches(r.Potion,20,other.Shard,1) && !r.Matches(other.Potion,20,r.Shard,1) &&
                !r.Matches(r.Potion,10,r.Shard,1) && !r.Matches(r.Potion,20,r.Shard,2), "reject wrong product or cost");
        }
        Assert(PotionExchange.ExchangeMenu("道具交换") && !PotionExchange.ExchangeMenu("关于道具交换") &&
            !PotionExchange.ExchangeMenu("交换光耀圣典") && !PotionExchange.ExchangeMenu("制作光耀聚魔柄"), "exact menu");
        Assert(PotionExchange.Batches(30,9,30,99,999) == 0 && PotionExchange.Batches(29,9,30,99,999) == 4, "strict threshold");
        Assert(PotionExchange.Batches(10,9,30,99,999) == 5 && PotionExchange.Batches(19,9,30,99,999) == 4, "round up only");
        Assert(PotionExchange.Batches(0,2,30,99,999) == 2 && PotionExchange.Batches(0,0,30,99,999) == 0, "available shards");
        Assert(PotionExchange.Batches(0,9,30,99,19) == 0 && PotionExchange.Batches(0,9,30,99,45) == 2, "bag capacity");
        Assert(PotionExchange.Batches(0,99,30,10,999) == 0 && PotionExchange.Batches(0,99,1,999,2000) == 50, "limits");
        Assert(PotionExchange.Received(10,7,5,110,2) && !PotionExchange.Received(10,7,5,110,7) &&
            !PotionExchange.Received(10,7,5,10,2) && !PotionExchange.Received(10,7,5,90,3), "two-sided receipt");
    }

    private static void TestPotionReadiness()
    {
        var order = new PartyOrder(123, 3, 1, 30, 0, new PartyPolicy(3, 0, 0, 0, 1, 7, true));
        var leader = new PartyDispatch(order, 0, 0) { Send = _ => true, Restocking = true };
        var member = new PartyDispatch(order, 1, 0) { Send = _ => true, Restocking = true };
        leader.ResetReadiness(0);
        Assert(!leader.Barrier.Ready(0,1) && member.StatePacket(false).Split(' ')[3] == "0", "no premature report");
        leader.Restocking = false;
        leader.StatePacket(false);
        Assert(!leader.Barrier.CanStart(1), "wait for follower");
        member.Restocking = false;
        Assert(member.StatePacket(false).Split(' ')[3] == "1" &&
            leader.ObserveState(1, member.Serial,1,false) && leader.Barrier.CanStart(1), "resume after return");
    }

    private static void TestPartyPassageAssist()
    {
        for (int flags = 0; flags < 32; flags++)
        {
            bool allowed = PartyPassageAssist.Eligible((flags & 1) != 0, (flags & 2) != 0,
                (flags & 4) != 0, (flags & 8) != 0, (flags & 16) != 0, 7, 7, 1);
            Assert(allowed == (flags == 27), "only normal open party with two combat flags");
        }
        Assert(!PartyPassageAssist.Eligible(true,true,false,true,true,8,7,1), "outsider");
        Assert(!PartyPassageAssist.Eligible(true,true,false,true,true,1,1,1), "own aggro handled separately");
        Assert(!PartyPassageAssist.Eligible(true,true,false,true,true,0,0,1), "lost actor");
        var assist = new PartyPassageAssist();
        assist.Enter(21);
        PassageFight[] fights = [new(11, 2, .7f, 3, true), new(12, 3, .7f, 10, false),
            new(13, 3, .7f, 15, true), new(14, 4, .2f, 16, false)];
        Assert(assist.Pick(fights, 0) == 14, "low HP first");
        Assert(assist.Track(16, 100, 0) && assist.Track(12, 100, 7000) &&
            assist.Track(12, 90, 14000), "approach and damage refresh timeout");
        Assert(!assist.Track(12, 90, 22000) && assist.Target == 0, "abandon stalled target");
        Assert(assist.Pick(fights, 23000) == 13, "multiple attackers, focus teammate target");
        assist.Release(true);
        Assert(assist.Pick(fights, 24000) == 11, "skip unreachable and prefer nearby");
        assist.Release();
        Assert(assist.Pick([], 25000) == 0, "empty room returns to passage");
        assist.Enter(22);
        Assert(assist.Pick(fights, 26000) == 14, "floor clears failures");
        assist.Enter(23);
        Assert(assist.Target == 0, "floor clears lock");
    }

    private static void TestAtlas()
    {
        var tmp = Directory.CreateTempSubdirectory("nf3-atlas-");
        try
        {
            var sender = new HoardAtlas(Path.Combine(tmp.FullName,"sender"));
            var receiver = new HoardAtlas(Path.Combine(tmp.FullName,"receiver"));
            var scope = new AtlasScope(4,1283,21,1);
            var h = new AtlasPoint(scope,1,"Hoard",10,0,20,1);
            sender.Record([h,h with { X=10.1f },h with { Kind="Trap" },h with { X=float.NaN }]);
            Assert(sender.Counts() == (1,1),"count unique positions by kind");
            string zip = sender.Export();
            Directory.CreateDirectory(receiver.Root);
            File.Copy(zip,Path.Combine(receiver.Root,Path.GetFileName(zip)));
            Assert(receiver.Candidates(scope,_=>{}).Length==0,"ZIP ignored until extracted");
            ZipFile.ExtractToDirectory(zip,receiver.Root);
            File.Copy(Directory.GetFiles(receiver.Root,"*.json").Single(),Path.Combine(receiver.Root,"NF3-Map-copy.json"));
            File.WriteAllText(Path.Combine(receiver.Root,"NF3-Map-broken.json"),"bad");
            var warning = false;
            Assert(receiver.Candidates(scope,_=>warning=true).Length==1 && warning,"ignore invalid and duplicate JSON");
            Assert(receiver.Counts()==(0,0),"no re-export of imports");
            receiver.Record([h with { Z=20.2f },h with { Z=24 }]);
            Assert(receiver.Candidates(scope,_=>{}).Length==2,"near points collapse across local and imported maps");
            Assert(receiver.Candidates(scope with { Layout=0 },_=>{}).Length==0 &&
                receiver.Candidates(scope with { Floor=22 },_=>{}).Length==0,"scope separation");
            using var archive = ZipFile.OpenRead(receiver.Export());
            using var json = JsonDocument.Parse(archive.Entries.Single(e=>e.Name.EndsWith(".json")).Open());
            Assert(json.RootElement.GetProperty("Points").GetArrayLength()==2,"local only");
        }
        finally { tmp.Delete(true); }
    }

    private static void TestMealSelection()
    {
        var old = JsonSerializer.Deserialize<DD.FsdSettings>("{}")!;
        Assert(!old.AutoUseFood && old.FoodItemId == 0, "existing installs opt in");
        old.AutoUseFood = true;
        old.FoodItemId = 49248;
        var saved = JsonSerializer.Deserialize<DD.FsdSettings>(JsonSerializer.Serialize(old))!;
        Assert(saved.AutoUseFood && saved.FoodItemId == 49248, "persist a single base item ID");
        Assert(DungeonFoodPolicy.IsMeal(46,48,1800) && DungeonFoodPolicy.IsMeal(45,48,1800) &&
            !DungeonFoodPolicy.IsMeal(86,48,0) && !DungeonFoodPolicy.IsMeal(46,49,1800),
            "filter unrelated action parameters");
        Assert(DungeonFoodPolicy.ChooseQuality(2,1) == true && DungeonFoodPolicy.ChooseQuality(0,1) == true &&
            DungeonFoodPolicy.ChooseQuality(1,0) == false && DungeonFoodPolicy.ChooseQuality(0,0) == null,
            "HQ first, NQ fallback, no food means no dispatch");
    }

    private static void TestMealFloors()
    {
        for (uint d = 1; d <= 4; ++d)
        {
            int last = d == 1 ? 200 : 100;
            bool Can(int floor, bool open=false, bool fought=false, bool ban=false, bool busy=false, bool danger=false) =>
                DungeonFoodPolicy.Allowed(d,floor,DD.DeepDungeonFloorClassifier.Classify(d,floor)==DD.DeepDungeonFloorKind.Boss,
                    open,fought,ban,busy,danger);
            int boss = d >= 3 ? 99 : last - 10;
            Assert(Can(1) && Can(1,true,true) && Can(boss) && !Can(boss,true) && !Can(boss,false,true) &&
                !Can(last) && !Can(0), "boss pre-pull only, skip reward and loading");
            Assert(!Can(1,ban:true) && !Can(1,busy:true) && !Can(1,danger:true), "respect item and mechanic restrictions");
        }
        Assert(DungeonFoodPolicy.Due(0,false) && DungeonFoodPolicy.Due(299.9f,false) &&
            !DungeonFoodPolicy.Due(300,false) && DungeonFoodPolicy.Due(599,true) &&
            !DungeonFoodPolicy.Due(600,true) && !DungeonFoodPolicy.Due(-1,true), "strict five and ten minutes");
    }

    private static void TestMealReceipt()
    {
        var watch = new DungeonFoodPolicy();
        Assert(!watch.WaitingForBoss(0), "no request cannot delay pull");
        watch.Sent(100,3,95);
        Assert(watch.Observe(500,3,94)==DungeonFoodPolicy.Receipt.Waiting && watch.WaitingForBoss(500) &&
            !watch.WaitingForBoss(2600), "bounded wait on unchanged status");
        Assert(watch.Observe(2700,3,1800)==DungeonFoodPolicy.Receipt.Confirmed, "buff confirmation");
        watch.Sent(9000,2,0);
        Assert(watch.Observe(9300,1,0)==DungeonFoodPolicy.Receipt.Consumed && watch.RetryAt>=39300,
            "last HQ consumed before buff appears cannot immediately spend NQ");
        watch.Sent(50000,1,0);
        Assert(watch.Observe(56001,1,0)==DungeonFoodPolicy.Receipt.TimedOut && watch.RetryAt>56001 &&
            !watch.WaitingForBoss(56001), "no receipt backs off without blocking boss");
    }

    private static void TestPartyStaggeredPassage()
    {
        var position = new System.Numerics.Vector3(10, 0, 10);
        var facts = new Coord.FloorFacts(7, 0, default, position, default, false, false, true, null);
        var now = DateTime.UtcNow;
        var held = new Coord.OpAuthority(true, 1, 0);
        Coord.ExitPassageOp Create(Action<int>? wait) =>
            new(position, 7, 0, () => null, () => position, () => position, 42, wait);
        var solo = Create(null);
        solo.Tick(facts, null!, now, held);
        for (int i = 1; i < 8; i++)
            Assert(solo.Tick(facts, null!, now.AddSeconds(i), held) == Coord.OpStatus.Running, "solo contact budget");
        Assert(solo.Tick(facts, null!, now.AddSeconds(8), held) == Coord.OpStatus.Failed &&
            solo.Failure == Coord.FailureKind.PassageNoTransfer, "solo timeout unchanged");
        int waiting = 0;
        var four = Enumerable.Range(0, 4).Select(i => Create(f => waiting |= 1 << i)).ToArray();
        int[] arrived = [0, 9, 36, 125];
        for (int sec = 0; sec <= 126; sec++)
            for (int i = 0; i < 4; i++)
                if (sec >= arrived[i])
                    Assert(four[i].Tick(facts, null!, now.AddSeconds(sec), held) == Coord.OpStatus.Running &&
                        four[i].Failure == null, "live party passage stays committed");
        Assert(waiting == 7 && four.All(op => op.ProtectsCommit), "early three waited for the fourth");
        var displaced = facts with { PlayerPosition = position + new System.Numerics.Vector3(5, 0, 0) };
        Assert(four[0].Tick(displaced, null!, now.AddSeconds(126), Coord.OpAuthority.None) == Coord.OpStatus.Running &&
            !four[0].ProtectsCommit, "displaced member must approach again");
        Assert(four[0].Tick(facts, null!, now.AddSeconds(126), held) == Coord.OpStatus.Running &&
            four[0].ProtectsCommit, "recover contact at the same passage");
        foreach (var op in four)
            Assert(op.Tick(facts with { Floor = 8 }, null!, now.AddSeconds(127), held) == Coord.OpStatus.Succeeded,
                "only actual floor change finishes");
    }

    private static void TestPartyHoard()
    {
        var key = PartyPolicy.Fingerprint([11,12,13,14]);
        foreach (uint dungeon in new uint[] {1,2,3,4})
        foreach (bool enabled in new[] {false,true})
        foreach (bool divide in new[] {false,true})
        {
            var settings = new PartyPolicy(15, 0, 1, 2, 61, 7, divide);
            var order = new PartyOrder(100000, dungeon, 1, 100, 0, settings, new(PartyHeightMode.Fixed, -45), enabled);
            string wire = order.Encode(key);
            Assert(PartyOrder.Read(wire, key, 4, 190000, out _, out var age) && age == null &&
                PartyOrder.Read(wire, key, 4, 85000, out _, out age) && age == null &&
                !PartyOrder.Read(wire, key, 4, 260168, out var stale, out age) && stale == default && age == 160168 &&
                !PartyOrder.Read(wire, key, 4, 84999, out _, out age) && age == -15001 &&
                !PartyOrder.Read(wire, key, 4, 190001, out _, out age) && age == 90001 &&
                !PartyOrder.Read(wire + " bad", key, 4, 260168, out _, out age) && age == null,
                "only otherwise valid party orders report time discrepancy");
            Assert(wire.Length <= 180 && PartyOrder.Read(wire, key, 4, 100001, out var parsed) &&
                parsed == order, "leader settings include independent floor and hoard controls");
            Assert(!PartyOrder.Read(wire.Replace(PartyOrder.Prefix,"NF3P4"), key, 4, 100001, out _) &&
                !PartyOrder.Read(wire.Replace("-45 1 NF3P1", "-45 3 NF3P1").Replace("-45 0 NF3P1", "-45 3 NF3P1"),
                    key, 4, 100001, out _), "old and malformed orders refused");
            if (dungeon == 3) continue; // U has a separate real-territory suite.
            Assert(FarmingPlan.TryCreate(FarmingMode.DeepProgression, SaveUse.Create, 1, 1, false, false,
                true, true, false, out var template, out _, dungeon), "base plan");
            var options = new DD.RunOptions { BandedEnabled = enabled, HarvestChestsRequired = divide, OpenGold = true };
            var plan = template! with { ExternalSave = true, PartyHoard = enabled };
            var work = FloorWorkPolicyBuilder.Build(plan, options, 11);
            Assert(work.SearchHoard == enabled && work.HarvestChests == divide &&
                work.OpenGold && work.AllowBlindHoardSearch, "dig and regular chest assignment independent");
            Assert(!FloorWorkPolicyBuilder.Build(template, options, 11).SearchHoard, "solo progression unchanged");
        }
    }

    private static void TestPartyHoardRooms()
    {
        for (int num = 2; num <= 25; num++)
        for (int mask = 1; mask < 16; mask++)
        {
            var rooms = Enumerable.Range(0,num).ToArray();
            var a = new PartyHoardBoard(21, mask, 0, rooms, (x,y) => Math.Abs(x-y));
            var b = new PartyHoardBoard(21, mask, 0, rooms.Reverse(), (x,y) => Math.Abs(x-y));
            int assigned = 0;
            Assert(a.Layout == b.Layout, "graph stable across clients");
            for (int i = 0; i < 4; i++)
            {
                int mine = a.Assigned(i);
                Assert(mine == b.Assigned(i) && (mine & assigned) == 0 && (mine & 1) == 0 &&
                    (mine == 0 || (mask & 1 << i) != 0), "one live participant per non-spawn room");
                assigned |= mine;
                var region = rooms.Where(r => (mine & 1 << r) != 0).ToArray();
                if (region.Length != 0) Assert(region[^1]-region[0]+1 == region.Length, "neighboring corridor rooms");
                if ((mask & 1 << i) != 0)
                    Assert(a.Observe(i,21,a.Layout,1,new(mine, DigStage.Ready)), "local completion");
            }
            Assert(assigned == (1 << num)-2 && a.Resolved && !b.Resolved, "full coverage and no optimistic completion");
        }
        var board = new PartyHoardBoard(1, 15, 0, Enumerable.Range(0,17), (x,y) => Math.Abs(x-y));
        var previous = Enumerable.Range(0,17).Select(board.Owner).ToArray();
        int original = board.Owner(1);
        board.Observe(original,1,board.Layout,1,new(2, DigStage.Searching));
        board.UpdateLive(15 & ~(1 << original));
        for (int r = 1; r < 17; r++)
            Assert(r == 1 || previous[r] != original ? board.Owner(r) == previous[r] : board.Owner(r) != original,
                "only unfinished orphaned rooms reassigned");
        var after = Enumerable.Range(0,17).Select(board.Owner).ToArray();
        board.UpdateLive(15);
        Assert(after.SequenceEqual(Enumerable.Range(0,17).Select(board.Owner)), "revive does not reshuffle remaining rooms");
    }

    private static void TestPartyHoardReplay()
    {
        var rooms = new[] { 0,1,2,5,6,7,8,9,10,11,12,13,14,17,22 };
        for (int floor = 1; floor <= 199; floor++)
        {
            if (floor % 10 == 0) continue;
            var team = Enumerable.Range(0,4).Select(i => new PartyHoardBoard(floor,15,0,
                rooms.OrderBy(r => (r+i)%25), (x,y) => Math.Abs(x/5-y/5)+Math.Abs(x%5-y%5))).ToArray();
            for (int s = 0; s < 4; s++)
            {
                var report = new DigReport(team[s].Assigned(s), DigStage.Ready);
                for (int r = 0; r < 4; r++)
                {
                    if (s == (r+1)%4) continue;
                    Assert(team[r].Observe(s,floor,team[s].Layout,1,report), "same assignment on shuffled graphs");
                }
            }
            for (int r = 0; r < 4; r++)
            {
                int s = (r+1)%4;
                Assert(!team[r].Resolved && team[r].Missing == 1 << s, "identify dropped remote status");
                Assert(team[r].Observe(s,floor,team[s].Layout,2,new(team[s].Assigned(s),DigStage.Ready)) &&
                    team[r].Resolved, "late room bitmap completes only the scoped floor");
            }
            int owner = team[0].Owner(7);
            int observer = (owner+1)%4;
            foreach (var b in team)
            {
                b.Observe(observer, floor, b.Layout, 3, new(0,DigStage.Marker,7));
                Assert(!b.Resolved && b.Finder == owner, "new marker overrides search exhaustion");
                b.Observe(observer, floor, b.Layout, 4, new(0,DigStage.FoundHere,7));
                b.Observe(owner, floor, b.Layout, 4, new(0,DigStage.Visible,7));
                Assert(b.Finder == observer && !b.Resolved, "one discoverer wins over distant observation");
                b.Observe(observer, floor, b.Layout, 5, new(0,DigStage.Collected));
                Assert(b.Collected && b.Resolved && b.Finder == -1, "collected suppresses stale work");
            }
        }
    }

    private static void TestPartyHoardSignals()
    {
        PartyHoardBoard Create() => new(7,15,0,Enumerable.Range(0,13),(x,y)=>Math.Abs(x-y));
        var a = Create();
        var b = Create();
        int seat = a.Owner(3);
        int other = (seat + 1) % 4;
        var packet = new DigMessage(7,1,a.Layout,new(0,DigStage.Marker,3),0);
        var wire = packet.Encode(123).Split(' ');
        Assert(DigMessage.Read(wire,123,15,out var msg) && msg == packet &&
            !DigMessage.Read(wire,124,15,out _) && !DigMessage.Read([..wire,"/p"],123,15,out _), "DIG scope and shape");
        Assert(!a.Observe(seat,8,a.Layout,1,msg.Report) && !a.Observe(seat,7,a.Layout+1,1,msg.Report) &&
            !a.Observe(seat,7,a.Layout,1,new(0, DigStage.Marker,25)) &&
            !a.Observe(seat,7,a.Layout,1,new(1,DigStage.Ready)), "other floor, wrong layout and invalid rooms");
        Assert(a.Observe(seat,7,a.Layout,1,msg.Report) && a.Target == 3 && !a.Resolved &&
            !a.Observe(seat,7,a.Layout,1,new(0,DigStage.Collected)), "marker is not collection");
        Assert(a.Observe(other,7,a.Layout,1,new(0,DigStage.FoundHere,3)) && a.Finder == other && !a.Resolved,
            "discoverer opens and everyone else waits");
        a.UpdateLive(15 & ~(1 << other));
        Assert(a.Finder == seat && !a.Resolved, "live backup takes over");
        Assert(a.Observe(seat,7,a.Layout,2,new(0,DigStage.Collected)) && a.Resolved, "native acquisition broadcast");
        Assert(b.Observe(seat,7,b.Layout,3,new(0,DigStage.Ready,-1,1 << 3)) && b.Owner(3) != seat && !b.Resolved,
            "new snapshot recovers dropped blocked-room handoff");
        for (int i=0; i<4; i++) if (i != other)
            b.Observe(i,7,b.Layout,4,new(b.Assigned(i), DigStage.Ready));
        Assert((b.Missing & 1 << other) != 0 && !b.Resolved, "dropped completion cannot release passage");
        Assert(b.Observe(other,7,b.Layout,5,new(b.Assigned(other), DigStage.Ready)) && b.Resolved, "late status releases passage");
    }

    private static void TestPartySplitChat()
    {
        PartySeat[] roster = [new(1, "A", 1, true), new(2, "B", 1, false),
            new(3, "C", 1, false), new(4, "D", 1, false)];
        Assert(PartyRoster.PartialDuringReturn(roster, []) &&
            PartyRoster.PartialDuringReturn(roster, [roster[1] with { Leader = true }, roster[2]]) &&
            !PartyRoster.PartialDuringReturn(roster, [roster[0], roster[2] with { Id = 5 }]) &&
            !PartyRoster.PartialDuringReturn(roster, [roster[0] with { Leader = false },
                roster[1] with { Leader = true }, roster[2], roster[3]]), "partial roster versus changed team");

        for (int count = 2; count <= 4; count++)
        for (int leader = 0; leader < count; leader++)
        for (int early = 1; early < (1 << count) - 1; early++)
        {
            var mask = (1 << count) - 1;
            var policy = new PartyPolicy(mask, leader, 0, 0, 0, 3, true);
            var order = new PartyOrder(100000, 1, 1, 30, 0, policy);
            bool sendOk = false;
            var crew = Enumerable.Range(0, count).Select(i => new PartyDispatch(order, i, leader)
            {
                Send = s => sendOk && s == $"{PartyOrder.Prefix} 100000 CHECK 11"
            }).ToArray();
            var captain = crew[leader];
            var owner = crew[(leader + 1) % count];
            foreach (var p in crew)
            {
                p.ResetReadiness(0);
                p.Waiting = false;
            }
            owner.StatePacket(true); // Drop the in-instance pause unconditionally.
            bool Report(PartyDispatch p)
            {
                var msg = p.StatePacket(p.Paused).Split(' ');
                return captain.ObserveState(p.Self, int.Parse(msg[2]), int.Parse(msg[3]), msg[4] == "1");
            }
            void Return(PartyDispatch p, long now)
            {
                p.Waiting = true;
                p.Group = 11;
                p.ResetReadiness(now);
            }
            foreach (var p in crew.Where(p => (early & 1 << p.Self) != 0)) Return(p, 1000);
            foreach (var p in crew.Where(p => !p.Captain && p.Waiting))
            {
                if (captain.Waiting) Report(p);
                else p.StatePacket(p.Paused); // Cross-instance messages are lost in both directions.
            }
            Assert(!captain.Barrier.CanStart(11) && !captain.TryConfirmReturns(95000), "cannot release a split team");
            foreach (var p in crew.Where(p => !p.Waiting)) Return(p, 130000);
            foreach (var p in crew.Where(p => !p.Captain)) Assert(Report(p), "returned seat");
            Assert(captain.Barrier.AllReported(11) && !captain.Barrier.CanStart(11) &&
                captain.TryConfirmReturns(133000) && captain.Barrier.CollectingReturns, "failed CHECK cannot confirm");
            sendOk = true;
            Assert(captain.TryConfirmReturns(136000) && captain.Barrier.ConfirmingReturns &&
                !captain.Barrier.AllReported(11), "require fresh replies");
            Assert(!captain.ObserveState(owner.Self, owner.Serial, 11, false) &&
                !captain.ObserveState(owner.Self, owner.Serial + 1, 1, false) &&
                !captain.ObserveState(owner.Self, owner.Serial + 1, 0, false), "old and in-duty packets cannot confirm");
            foreach (var p in crew.Where(p => !p.Captain && p != owner)) Report(p);
            Assert(!captain.Barrier.CanStart(11), "missing second response holds everyone");
            Assert(Report(owner) && !captain.Barrier.CanStart(11), "recover pause lost across instance boundary");
            owner.StatePacket(false); // Also lose the first resume.
            Assert(Report(owner) && captain.Barrier.CanStart(11), "fresh owner response restores coordination");
            captain.ResetReadiness(170000);
            Assert(!captain.Barrier.CanStart(11) && !captain.Barrier.AllReported(11), "roster loss invalidates readiness");
        }
    }

    private static void TestPartyReturn()
    {
        Assert(!PartyReturnPolicy.CanExit(false, false, false, true, false, 60000) &&
            !PartyReturnPolicy.CanExit(true, true, false, true, false, 60000) &&
            !PartyReturnPolicy.CanExit(true, false, true, true, false, 60000), "require clear and verified rewards");
        Assert(PartyReturnPolicy.CanExit(true, false, false, true, false, 0) &&
            !PartyReturnPolicy.CanExit(true, false, false, true, true, 19999) &&
            !PartyReturnPolicy.CanExit(true, false, false, false, false, 19999) &&
            PartyReturnPolicy.CanExit(true, false, false, false, false, 20000), "local return and rescue grace");
        var team = new PartyBarrier(15);
        for (int i = 0; i < 4; i++) team.Observe(i, 1, 1, false);
        team.Observe(0, 2, 11, false);
        Assert(!team.CanStart(11) && PartyReturnPolicy.NeedsPoll(true, true, false, false, 180000, 120000),
            "captain back last can ask after all initial ready packets were lost");
        for (int i = 1; i < 4; i++) team.Observe(i, 3, 11, i == 2);
        Assert(!team.CanStart(11) && PartyReturnPolicy.NeedsPoll(true, true, false, false, 240000, 240000) &&
            !PartyReturnPolicy.NeedsPoll(true, true, true, false, 240000, 240000), "recover missed remote resume only");
        Assert(!team.Observe(2, 2, 11, false) && !team.CanStart(11) && team.Observe(2, 4, 11, false) &&
            team.CanStart(11) && !PartyReturnPolicy.NeedsPoll(true, true, false, true, 300000, 300000),
            "fresh resume from owner releases next group");
    }

    private static void TestPartyEntryGuard()
    {
        var grace = new PartyObservationGrace();
        Assert(!grace.Expired(true, 1000) && !grace.Expired(true, 5999) && !grace.Expired(false, 6000) &&
            !grace.Expired(true, 6100) && grace.Expired(true, 11100), "zero floor can recover, persistent loss stops");
        foreach (bool prepared in new[] { false, true })
        {
            var guard = new PartyEntryGuard();
            Assert(!guard.Blocks(EntryUiKind.ReadSaves), "fresh group needs local slot");
            guard.Sent(EntryAction.SelectSave, 100);
            if (!prepared)
            {
                Assert(!guard.Blocks(EntryUiKind.PartyChoice), "allow fixed party");
                guard.Sent(EntryAction.SelectFixedParty, 200);
                Assert(!guard.Blocks(EntryUiKind.FixedPartyConfirmation), "allow fixed confirmation");
                guard.Sent(EntryAction.Confirm, 300);
                Assert(!guard.Blocks(EntryUiKind.FloorChoice), "allow floor choice");
                guard.Sent(EntryAction.SelectFloor, 400);
                Assert(guard.Blocks(EntryUiKind.FloorChoice), "no duplicate floor");
            }
            Assert(guard.Blocks(EntryUiKind.None) && guard.Blocks(EntryUiKind.EntranceMenu) &&
                guard.Blocks(EntryUiKind.ReadSaves) && !guard.Expired(1867, false), "parent exposed after 1467ms");
            Assert(!guard.Expired(100000, true) && !guard.Blocks(EntryUiKind.DutyConfirmation), "late matching queue");
            guard.Sent(EntryAction.Commence, 100010);
            Assert(guard.Blocks(EntryUiKind.DutyConfirmation) && !guard.Expired(190009, false) &&
                guard.Expired(190010, false), "single confirmation and bounded wait");
        }
    }

    private static void TestPartyHeight()
    {
        var key = PartyPolicy.Fingerprint([12, 13, 14, 15]);
        var policy = new PartyPolicy(15, 1, 3, 5, 61, 7, true);
        var automatic = new PartyHeight(PartyHeightMode.Automatic);
        var fixedHeight = new PartyHeight(PartyHeightMode.Fixed, -43);
        var off = new PartyHeight(PartyHeightMode.Off);
        for (uint dungeon = 1; dungeon <= 4; dungeon++)
        {
            int end = dungeon == 1 ? 200 : 100;
            foreach (var height in new[] { automatic, fixedHeight, off, new PartyHeight(PartyHeightMode.Fixed, 150),
                new PartyHeight(PartyHeightMode.Fixed, -150), new PartyHeight(PartyHeightMode.Fixed, 151),
                new PartyHeight(PartyHeightMode.Fixed, -151), new PartyHeight(PartyHeightMode.Off, -70),
                new PartyHeight(PartyHeightMode.Automatic, 1), new PartyHeight((PartyHeightMode)3) })
            {
                var order = new PartyOrder(100000, dungeon, 1, end, 0, policy, height);
                var ok = PartyOrder.Read(order.Encode(key), key, 4, 100010, out var decoded);
                Assert(ok == height.Valid && (!ok || decoded == order), "roundtrip with height");
            }
            for (int floor = 1; floor <= end; floor++)
            {
                var kind = DD.DeepDungeonFloorClassifier.Classify(dungeon, floor);
                var state = new DD.DeepDungeonStateSnapshot(true, true, true, dungeon, (byte)floor, kind, false, 1);
                bool mob = floor % 10 != 0 && !(floor == 99 && dungeon >= 3);
                float Resolve(PartyHeight h, float? phase) => DD.PartyHeightPolicy.Resolve(h, dungeon, floor, state, true, phase);
                Assert(Resolve(automatic, -7) == (mob ? -7 : 0) &&
                    Resolve(automatic, 14) == (mob ? dungeon == 3 ? 14 : -7 : 0) &&
                    Resolve(automatic, null) == (mob && dungeon != 3 ? -7 : 0) &&
                    Resolve(fixedHeight, 14) == (mob ? -4.3f : 0) && Resolve(off, -7) == 0, "all floor rules");
                Assert(DD.PartyHeightPolicy.Resolve(fixedHeight, dungeon, floor, state, false, null) == 0 &&
                    DD.PartyHeightPolicy.Resolve(fixedHeight, dungeon, floor + 1, state, true, null) == 0 &&
                    DD.PartyHeightPolicy.Resolve(fixedHeight, dungeon + 1, floor, state, true, null) == 0, "stale group");
                foreach (var stale in new[] { state with { IsInDuty = false }, state with { IsValid = false },
                    state with { IsInDeepDungeonTerritory = false }, state with { IsTransitioning = true },
                    state with { FloorKind = DD.DeepDungeonFloorKind.Unknown } })
                    Assert(DD.PartyHeightPolicy.Resolve(fixedHeight, dungeon, floor, stale, true, 14) == 0, "stale observation");
            }
        }
    }

    private static void TestParty()
    {
        var key = PartyPolicy.Fingerprint([27, 11, 51]);
        Assert(key == PartyPolicy.Fingerprint([51, 11, 27]) && key.Length == 16, "local list order");
        Assert(PartyPolicy.Fingerprint([1, 1]) == "" && PartyPolicy.Fingerprint([0, 3]) == "" &&
            PartyPolicy.Fingerprint([1]) == "" && PartyPolicy.Fingerprint([1,2,3,4,5]) == "", "bad party");
        var p = new PartyPolicy(5, 2, 1, 4, 61, 3, true);
        var order = new PartyOrder(100000, 1, 51, 100, 0, p);
        var offer = order.Encode(key);
        Assert(!PartyOrder.Read(offer.Replace(PartyOrder.Prefix, "NF3P3"), key, 3, 100100, out _), "incompatible protocol");
        Assert(PartyOrder.Read(offer, key, 3, 100100, out var parsed) && parsed == order, "dispatch round trip");
        Assert(!PartyOrder.Read(offer, key, 3, 200000, out _) &&
            !PartyOrder.Read(offer, key, 3, 1000, out _) &&
            !PartyOrder.Read(offer + " /p", key, 3, 100100, out _) &&
            !PartyOrder.Read((order with { Last = 201 }).Encode(key), key, 3, 100100, out _), "reject stale or invalid task");
        var barrier = new PartyBarrier(5);
        Assert(!barrier.Observe(1, 1, 51, false) && barrier.Observe(0, 1, 51, false) &&
            !barrier.CanStart(51) && barrier.Observe(2, 1, 51, false) && barrier.CanStart(51), "only participants");
        Assert(barrier.Observe(2, 2, 0, true) && !barrier.Observe(2, 1, 51, false) &&
            barrier.Observe(0, 2, 61, true) && barrier.Observe(2, 3, 61, true) &&
            !barrier.CanStart(61), "two independent pause requests");
        Assert(barrier.Observe(0, 3, 61, false) && !barrier.CanStart(61) &&
            barrier.Observe(2, 4, 61, false) && barrier.CanStart(61) && !barrier.CanStart(71), "owners resume");
        Assert(barrier.Observe(2, 5, 0, true) && barrier.Observe(2, 6, 0, false) &&
            !barrier.CanStart(71), "cancel does not imply ready");
        var msg = p.Encode(key);
        Assert(PartyPolicy.TryRead(msg,key,3,out var read) && read == p, "round trip");
        foreach (var bad in new[]{msg + "\n/p hi", msg + " ", msg.Replace(" 61 ", " 061 "), msg[..^1]+"2",
            (p with { Caller = 1 }).Encode(key), (p with { Steel = 2 }).Encode(key), (p with { Participants = 8 }).Encode(key),
            (p with { Chests = 8 }).Encode(key), (p with { FocusFrom = 201 }).Encode(key), msg.ToLowerInvariant()})
            Assert(!PartyPolicy.TryRead(bad,key,3,out _), "invalid settings");
        Assert(!PartyPolicy.TryRead(msg,PartyPolicy.Fingerprint([27,11,52]),3,out _), "changed party");
        Assert(!p.Focus(60) && p.Focus(61) && !(p with { FocusFrom = 0 }).Focus(200) &&
            (p with { FocusFrom = 1 }).Focus(1), "focus switch");
        Assert(p.CanUse(0,2) && !p.CanUse(0,3) && p.CanUse(2,3) && !p.CanUse(2,2)
            && !p.CanUse(0,1) && p.CanUse(2,1), "independent consumables");
        for (int n = 2; n <= 4; ++n)
        for (int mask = 1; mask < (1 << n); ++mask)
        {
            var policy = new PartyPolicy(mask, System.Numerics.BitOperations.TrailingZeroCount((uint)mask),mask,mask,1,7,true);
            Assert(policy.Valid(n), "mixed party");
            int assigned = 0;
            for (int room = 0; room < 25; room++)
                assigned |= 1 << policy.Owner(91, room, (1 << n)-1);
            Assert(assigned == mask && policy.Owner(91, 1, 0) == -1, "eligible owners only");
        }
        var pause = new PartyPause();
        pause.Pause(61);
        Assert(pause.Hold(61,true) && pause.Hold(62,false) && pause.Hold(0,false) && !pause.Hold(62,true), "floor resume");
        pause.Pause(62);
        pause.Resume();
        Assert(!pause.Hold(62,true), "manual resume");
        foreach (uint dungeon in new uint[] {1,2,3,4}.Where(ExtensionDungeonCatalog.Supports))
        {
            Assert(FarmingPlan.TryCreate(FarmingMode.DeepProgression, SaveUse.Create, 1, 1, false, false,
                true, true, false, out var plan, out var error, dungeon), "party plan: " + error);
            Assert(ExtensionDungeonCatalog.SupportsPlan(plan! with { ExternalSave=true, ExternalSaveCharacter=1, ExternalSaveJob=31 }),
                "attached plan supported");
        }
    }

    private static void TestPublicManifestAndReleaseFeedRoots()
    {
        string baseDirectory = AppContext.BaseDirectory;
        string manifestPath = Path.Combine(baseDirectory, "NewFolder3.json");
        string releaseFeedPath = Path.Combine(baseDirectory, "NewFolder3-release.json");
        Assert(
            File.Exists(manifestPath),
            "Contract output must include repository NewFolder3.json.");
        Assert(
            File.Exists(releaseFeedPath),
            "Contract output must include repository NewFolder3-release.json.");

        using (JsonDocument manifest = JsonDocument.Parse(File.ReadAllText(manifestPath)))
        {
            Assert(
                manifest.RootElement.ValueKind == JsonValueKind.Object,
                "NewFolder3.json must have an Object root (plugin manifest).");
        }

        using (JsonDocument releaseFeed = JsonDocument.Parse(File.ReadAllText(releaseFeedPath)))
        {
            Assert(
                releaseFeed.RootElement.ValueKind == JsonValueKind.Array,
                "NewFolder3-release.json must have an Array root (repo feed).");
            Assert(
                releaseFeed.RootElement.GetArrayLength() == 1,
                "NewFolder3-release.json must contain exactly one feed entry.");
            Assert(
                releaseFeed.RootElement[0].ValueKind == JsonValueKind.Object,
                "NewFolder3-release.json's sole feed entry must be an Object.");
        }
    }

    private static void TestPublicNoServiceBuildProfile()
    {
        NewFolder3BuildCapabilities capabilities = NewFolder3BuildProfile.Capabilities;
        Assert(
            capabilities.DetailedMapCatalogEndpoint == null &&
            capabilities.CommunityEvidenceEndpoint == null &&
            capabilities.UsageTelemetryEndpoint == null &&
            capabilities.LongRunLogEndpoint == null &&
            !capabilities.HasOnlineCatalogService &&
            !capabilities.HasCommunityEvidenceUpload &&
            !capabilities.HasUsageTelemetry &&
            !capabilities.HasLongRunLogUpload &&
            !capabilities.ContributesAnonymousEvidence &&
            !capabilities.SupportsControlledPtSurvey &&
            capabilities.CreateAccessGate == null,
            "Public build profile must resolve to an explicit no-service configuration.");

        DetailedMapHostOptions options = NewFolder3BuildProfile.CreateDetailedMapHostOptions();
        Assert(
            !options.HasOnlineCatalogService &&
            options.CatalogBaseUri == null &&
            !options.ContributesAnonymousEvidence,
            "Public build profile must create DetailedMapHostOptions without a catalog URI.");
    }

    private static void TestPublicAllowAllAccessGate()
    {
        var gate = new NewFolder3AllowAllAccessGate();
        Assert(
            gate.Current.IsAllowed &&
            gate.TryAuthorizeFsdStart(out string error) &&
            error.Length == 0,
            "Public access gate must allow FSD start authorization.");
        Assert(
            string.IsNullOrEmpty(gate.FsdStartDenialNotice),
            "Public allow-all start-denial notice must be empty.");
    }

    private static void TestDetailedMapHostOptionsNoService()
    {
        var options = new DetailedMapHostOptions(
            catalogBaseUri: null,
            contributesAnonymousEvidence: false,
            deleteCatalogsWhenDisabled: false,
            supportsControlledPtSurvey: false);
        Assert(
            !options.HasOnlineCatalogService &&
            options.CatalogBaseUri == null,
            "Null catalog URI must mean no online catalog service.");

        bool rejected = false;
        try
        {
            _ = new DetailedMapHostOptions(
                catalogBaseUri: null,
                contributesAnonymousEvidence: true,
                deleteCatalogsWhenDisabled: false,
                supportsControlledPtSurvey: false);
        }
        catch (ArgumentException)
        {
            rejected = true;
        }

        Assert(
            rejected,
            "Anonymous evidence contribution must require an online catalog service.");
    }

    private static void TestCatalogManagerNoHttpWhenUnavailable()
    {
        string configRoot = Path.Combine(
            Path.GetTempPath(),
            $"newfolder3-catalog-noservice-{Guid.NewGuid():N}");
        try
        {
            Directory.CreateDirectory(configRoot);
            var options = new DetailedMapHostOptions(
                catalogBaseUri: null,
                contributesAnonymousEvidence: false,
                deleteCatalogsWhenDisabled: false,
                supportsControlledPtSurvey: false);
            using var manager = new DetailedMapCatalogManager(configRoot, options, bundledCatalogRoot: Path.Combine(configRoot, "no-bundle"));
            Assert(
                !manager.HasOnlineCatalogService,
                "Catalog manager must report no online catalog service.");

            string scenarioKey =
                DetailedMapEvidenceContract.PilgrimsTraverse21To30ScenarioKey;
            manager.Update(
                enabled: true,
                scenarioKey,
                runActive: false);
            DetailedMapCatalogStatusSnapshot status = manager.GetStatus(
                enabled: true,
                scenarioKey);
            Assert(
                status.Message == DetailedMapHostOptions.NoOnlineCatalogServiceMessage &&
                !status.Checking &&
                !status.HasValidCatalog,
                "Unavailable catalog service must surface the no-service status without checking.");

            Assert(
                !manager.TryAcquireRunSnapshot(
                    useDetailedMap: true,
                    scenarioKey,
                    out _,
                    out string detailedError) &&
                detailedError == DetailedMapHostOptions.NoOnlineCatalogServiceMessage,
                "Detailed-map acquisition must fail explicitly when no service is configured.");
            Assert(
                manager.TryAcquireRunSnapshot(
                    useDetailedMap: false,
                    scenarioKey,
                    out DetailedMapRunSnapshot palacePal,
                    out string palacePalError) &&
                palacePal.Policy == DetailedMapRuntimePolicy.PalantirOnly &&
                palacePalError.Length == 0,
                "PalacePal-only acquisition must remain available without an online catalog service.");
            manager.ReleaseRunSnapshot();
        }
        finally
        {
            if (Directory.Exists(configRoot))
                Directory.Delete(configRoot, recursive: true);
        }
    }

    private static void TestCommunityEvidenceUploadContract()
    {
        string configRoot = Path.Combine(
            Path.GetTempPath(),
            $"newfolder3-evidence-contract-{Guid.NewGuid():N}");
        try
        {
            Assert(
                !NewFolder3BuildProfile.Capabilities.HasCommunityEvidenceUpload,
                "Public builds must not configure a community evidence upload endpoint.");

            string pendingDirectory = Path.Combine(
                configRoot,
                "DetailedMapEvidence",
                "pending");
            Directory.CreateDirectory(pendingDirectory);
            DetailedMapEvidenceBatch batch =
                DetailedMapEvidenceContract.CreateCanonicalBatch(
                    [CreateNoHoardEvidence()]);
            byte[] payload = DetailedMapEvidenceContract.SerializeCanonical(batch);
            string pendingPath = Path.Combine(
                pendingDirectory,
                $"{DetailedMapEvidenceContract.ComputeBatchId(payload)}.json");
            File.WriteAllBytes(pendingPath, payload);

            var handler = new GatedAcceptedHandler();
            using var collector = new CommunityEvidenceCollector(
                configRoot,
                "contract-installation-token",
                new Uri("https://evidence.invalid/v1/evidence"),
                DispatchProxy.Create<IPluginLog, NoOpDispatchProxy>(),
                handler);

            try
            {
                collector.ObserveRunState(
                    isRunActive: true,
                    detailedMapEnabled: true,
                    catalogReleaseUsed: "contract-release");
                Assert(
                    handler.WaitUntilRequested(TimeSpan.FromSeconds(2)),
                    "The existing pending evidence batch was not selected for upload.");
                collector.ObserveRunState(
                    isRunActive: true,
                    detailedMapEnabled: false,
                    catalogReleaseUsed: null);
                collector.OnFloorEvidencePersisted(CreateCurrentRunEvidence());
            }
            finally
            {
                handler.AllowFirstResponse();
            }
            Assert(
                SpinWait.SpinUntil(
                    () => handler.RequestCount == 2 &&
                          !Directory.EnumerateFiles(
                              pendingDirectory,
                              "*.json",
                              SearchOption.TopDirectoryOnly).Any(),
                    TimeSpan.FromSeconds(2)),
                "Disabling detailed map prevented pending and current-run evidence from completing upload.");
            DetailedMapEvidenceBatch secondRequest =
                DetailedMapEvidenceContract.Parse(handler.GetRequestPayload(1));
            Assert(
                secondRequest.Floors is
                    [{ FloorInstanceId: "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb" }],
                "The second request was not the current-run evidence captured after detailed map was disabled.");
        }
        finally
        {
            if (Directory.Exists(configRoot))
                Directory.Delete(configRoot, recursive: true);
        }
    }

    private static DetailedMapFloorEvidence CreateNoHoardEvidence() =>
        new()
        {
            CollectorVersion = "contract",
            ScenarioKey =
                DetailedMapEvidenceContract.PilgrimsTraverse21To30ScenarioKey,
            FloorInstanceId = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa",
            Floor = 21,
            TerritoryId =
                DetailedMapEvidenceContract.PilgrimsTraverse21To30TerritoryId,
            ActiveLayoutIndex = 0,
            AcquisitionMode =
                FloorEvidenceAcquisitionMode.AutomaticCommunitySurvey,
            RoomBindings =
            [
                new DetailedMapRoomBinding
                {
                    RoomIndex = 0,
                    RoomCenter = new RawWorldPosition(0f, 0f, 0f)
                }
            ],
            Terminal = new DetailedMapTerminalObservation
            {
                State = DetailedMapTerminalState.NoHoard,
                Reason = "intuition-no-hoard"
            },
            Intuition = new DetailedMapIntuitionObservation
            {
                State = DetailedMapIntuitionState.NoHoard
            },
            TrapScan = new DetailedMapTrapScanObservation
            {
                State = DetailedMapTrapScanState.NotAttempted,
                RevealSource = DetailedMapRevealSource.None
            },
            PairEligibility = new DetailedMapPairEligibility
            {
                Eligible = false,
                JointScanComplete = false,
                Reason = "no-hoard"
            }
        };

    private static void TestCommunityUsageScenarioIndexMapping()
    {
        Assert(
            CommunityUsageTelemetryScenarios.MapScenarioIndex(0) ==
            DetailedMapEvidenceContract.PilgrimsTraverse21To30ScenarioKey,
            "Scenario index 0 must map to pt-21-30.");
        Assert(
            CommunityUsageTelemetryScenarios.MapScenarioIndex(2) ==
            DetailedMapEvidenceContract.PilgrimsTraverse21To30ScenarioKey,
            "Controlled-survey scenario index 2 must map to pt-21-30.");
        Assert(
            CommunityUsageTelemetryScenarios.MapScenarioIndex(1) ==
            DetailedMapScenarioCatalog.PilgrimsTraverse31To40.Key,
            "Scenario index 1 must map to pt-31-40.");
        Assert(
            CommunityUsageTelemetryScenarios.MapScenarioIndex(3) ==
            DetailedMapScenarioCatalog.PilgrimsTraverse31To40.Key,
            "Legacy scenario index 3 must map to pt-31-40.");
        Assert(
            CommunityUsageTelemetryScenarios.MapScenarioIndex(4) == null &&
            CommunityUsageTelemetryScenarios.MapScenarioIndex(-1) == null,
            "Unknown scenario indices must map to null without a silent fallback.");
    }

    private static void TestCommunityUsageTelemetryContract()
    {
        string configRoot = Path.Combine(
            Path.GetTempPath(),
            $"newfolder3-usage-contract-{Guid.NewGuid():N}");
        const string installationToken = "0123456789abcdef0123456789abcdef";
        string pendingDirectory = Path.Combine(configRoot, "UsageTelemetry", "pending");
        try
        {
            Assert(
                !NewFolder3BuildProfile.Capabilities.HasUsageTelemetry,
                "Public builds must not configure a usage telemetry endpoint.");

            string? pluginActiveEventId;
            {
                var handler = new GatedAcceptedHandler();
                using var collector = new CommunityUsageTelemetryCollector(
                    configRoot,
                    installationToken,
                    "0.0.0-contract",
                    new Uri("https://telemetry.invalid/v1/telemetry"),
                    DispatchProxy.Create<IPluginLog, NoOpDispatchProxy>(),
                    handler);

                string controlledScenario =
                    CommunityUsageTelemetryScenarios.MapScenarioIndex(2)
                    ?? throw new InvalidOperationException("Index 2 must map to a scenario.");
                Assert(
                    controlledScenario ==
                    DetailedMapEvidenceContract.PilgrimsTraverse21To30ScenarioKey,
                    "Index 2 mapping must remain pt-21-30 for run-start telemetry.");

                collector.ObserveRunState(
                    isRunActive: true,
                    detailedMapEnabled: true,
                    scenarioKey: null);
                collector.ObserveRunState(
                    isRunActive: false,
                    detailedMapEnabled: true,
                    scenarioKey: null);
                collector.ObserveRunState(
                    isRunActive: true,
                    detailedMapEnabled: true,
                    controlledScenario);
                collector.ObserveRunState(
                    isRunActive: true,
                    detailedMapEnabled: true,
                    controlledScenario);
                collector.ObserveFloorTerminal(
                    CreateUsageFloorTerminal(
                        floor: 29,
                        controlledSurvey: true,
                        outcome: RunFloorTerminalOutcome.PassageCompleted));
                collector.ObserveFloorTerminal(
                    CreateUsageFloorTerminal(
                        floor: 21,
                        controlledSurvey: false,
                        outcome: RunFloorTerminalOutcome.PassageCompleted));
                collector.ObserveFloorTerminal(
                    CreateUsageFloorTerminal(
                        floor: 29,
                        controlledSurvey: false,
                        outcome: RunFloorTerminalOutcome.PlayerDeath));
                collector.ObserveFloorTerminal(
                    CreateUsageFloorTerminal(
                        floor: 29,
                        controlledSurvey: false,
                        outcome: RunFloorTerminalOutcome.PassageCompleted));
                collector.ObserveRunState(
                    isRunActive: false,
                    detailedMapEnabled: true,
                    controlledScenario);

                Assert(
                    handler.WaitUntilRequested(TimeSpan.FromSeconds(2)),
                    "The usage telemetry worker did not start an upload.");
                handler.AllowFirstResponse();

                string[] expectedTypes =
                [
                    CommunityUsageEventTypes.PluginActive,
                    CommunityUsageEventTypes.FsdStarted,
                    CommunityUsageEventTypes.DetailedMapRunStarted,
                    CommunityUsageEventTypes.FsdCompleted
                ];
                Assert(
                    SpinWait.SpinUntil(
                        () => ReadUsageEvents(handler)
                            .Select(value => value.EventType)
                            .Distinct(StringComparer.Ordinal)
                            .OrderBy(value => value, StringComparer.Ordinal)
                            .SequenceEqual(
                                expectedTypes.OrderBy(value => value, StringComparer.Ordinal),
                                StringComparer.Ordinal),
                        TimeSpan.FromSeconds(2)),
                    "The usage telemetry lifecycle did not upload the expected event set.");

                CommunityUsageEvent[] events = ReadUsageEvents(handler);
                Assert(
                    events.Count(value => value.EventType == CommunityUsageEventTypes.FsdStarted) == 1,
                    "An unchanged active run emitted duplicate fsd_started events.");
                Assert(
                    events.Count(value => value.EventType == CommunityUsageEventTypes.FsdCompleted) == 1,
                    "Controlled-survey, non-final-floor, and non-completion terminals must omit fsd_completed.");
                CommunityUsageEvent started = events.Single(
                    value => value.EventType == CommunityUsageEventTypes.FsdStarted);
                Assert(
                    started.ScenarioKey ==
                    DetailedMapEvidenceContract.PilgrimsTraverse21To30ScenarioKey,
                    "Index-2 run starts must upload pt-21-30 rather than pt-31-40.");
                Assert(
                    events.All(value => IsLowerHex(value.EventId, 32)),
                    "Usage telemetry event IDs must be 32 lowercase hex characters.");

                pluginActiveEventId = events.Single(
                    value => value.EventType == CommunityUsageEventTypes.PluginActive).EventId;

                for (int index = 0; index < handler.RequestCount; index++)
                    AssertUsagePayloadAllowlist(handler.GetRequestPayload(index));
            }

            {
                var handler = new GatedAcceptedHandler();
                using var collector = new CommunityUsageTelemetryCollector(
                    configRoot,
                    installationToken,
                    "0.0.0-contract",
                    new Uri("https://telemetry.invalid/v1/telemetry"),
                    DispatchProxy.Create<IPluginLog, NoOpDispatchProxy>(),
                    handler);
                Assert(
                    handler.WaitUntilRequested(TimeSpan.FromSeconds(2)),
                    "A same-day restart did not re-queue plugin_active.");
                handler.AllowFirstResponse();
                Assert(
                    SpinWait.SpinUntil(
                        () => ReadUsageEvents(handler).Any(
                            value => value.EventType == CommunityUsageEventTypes.PluginActive),
                        TimeSpan.FromSeconds(2)),
                    "A same-day restart did not upload plugin_active.");
                string restartedPluginActiveId = ReadUsageEvents(handler)
                    .Single(value => value.EventType == CommunityUsageEventTypes.PluginActive)
                    .EventId;
                Assert(
                    restartedPluginActiveId == pluginActiveEventId,
                    "Same-day plugin_active event IDs must be deterministic for one installation token.");
            }

            {
                var failingHandler = new FixedStatusHandler(HttpStatusCode.InternalServerError);
                using (var collector = new CommunityUsageTelemetryCollector(
                    configRoot,
                    installationToken,
                    "0.0.0-contract",
                    new Uri("https://telemetry.invalid/v1/telemetry"),
                    DispatchProxy.Create<IPluginLog, NoOpDispatchProxy>(),
                    failingHandler))
                {
                    collector.ObserveRunState(
                        isRunActive: true,
                        detailedMapEnabled: false,
                        DetailedMapScenarioCatalog.PilgrimsTraverse31To40.Key);
                    Assert(
                        SpinWait.SpinUntil(
                            () => failingHandler.RequestCount > 0 &&
                                  Directory.EnumerateFiles(
                                      pendingDirectory,
                                      "*.json",
                                      SearchOption.TopDirectoryOnly).Any(),
                            TimeSpan.FromSeconds(2)),
                        "Failed uploads must leave usage telemetry events on the pending spool.");
                }

                Assert(
                    Directory.EnumerateFiles(
                        pendingDirectory,
                        "*.json",
                        SearchOption.TopDirectoryOnly).Any(),
                    "Pending usage telemetry spool must survive collector disposal.");

                var recoveryHandler = new GatedAcceptedHandler();
                using var recovered = new CommunityUsageTelemetryCollector(
                    configRoot,
                    installationToken,
                    "0.0.0-contract",
                    new Uri("https://telemetry.invalid/v1/telemetry"),
                    DispatchProxy.Create<IPluginLog, NoOpDispatchProxy>(),
                    recoveryHandler);
                Assert(
                    recoveryHandler.WaitUntilRequested(TimeSpan.FromSeconds(2)),
                    "A restarted collector did not resume pending usage telemetry upload.");
                recoveryHandler.AllowFirstResponse();
                Assert(
                    SpinWait.SpinUntil(
                        () => ReadUsageEvents(recoveryHandler).Any(
                            value =>
                                value.EventType == CommunityUsageEventTypes.FsdStarted &&
                                value.ScenarioKey ==
                                DetailedMapScenarioCatalog.PilgrimsTraverse31To40.Key) &&
                          !Directory.EnumerateFiles(
                              pendingDirectory,
                              "*.json",
                              SearchOption.TopDirectoryOnly).Any(),
                        TimeSpan.FromSeconds(2)),
                    "Pending usage telemetry events were not uploaded after collector restart.");
            }
        }
        finally
        {
            if (Directory.Exists(configRoot))
                Directory.Delete(configRoot, recursive: true);
        }
    }

    private static RunFloorTerminalTelemetry CreateUsageFloorTerminal(
        byte floor,
        bool controlledSurvey,
        RunFloorTerminalOutcome outcome) =>
        new(
            ObservedAtUtc: DateTime.UtcNow,
            StableStartedAtUtc: DateTime.UtcNow,
            StableMeasurementEndedAtUtc: DateTime.UtcNow,
            JobId: 30,
            DungeonId: DetailedMapEvidenceContract.PilgrimsTraverseDungeonId,
            FloorsetStart: 21,
            Floor: floor,
            FloorGeneration: 1,
            ControlledSurvey: controlledSurvey,
            NormalMobFloor: true,
            PassageCommitObserved: outcome == RunFloorTerminalOutcome.PassageCompleted,
            HoardOrIntelExecutionStarted: false,
            HoardOpenedThisFloor: false,
            NavigationIssueCount: 0,
            UnclassifiedSeconds: 0,
            StableBaselineSeconds: 1,
            Outcome: outcome,
            Reason: outcome == RunFloorTerminalOutcome.PassageCompleted
                ? "transitioning"
                : "player-death");

    private static void TestPartyRecovery()
    {
        var order = new PartyOrder(123, 3, 1, 30, 0, new PartyPolicy(3, 0, 0, 0, 1, 7, true));
        var captain = new PartyDispatch(order, 0, 0) { Send = _ => true };
        var member = new PartyDispatch(order, 1, 0) { Send = _ => true, RetryAfter = 2500, RetryUntil = 120000 };
        captain.ResetReadiness(0);
        member.ResetReadiness(0);
        member.StatePacket(true);
        Assert(captain.ObserveState(1, member.Serial, 1, true), "pause received");
        var failure = member.FailurePacket("START").Split(' ');
        Assert(!captain.ReceiveFailure(2, failure) && !captain.ReceiveFailure(0, failure) &&
            !captain.ReceiveFailure(1, failure[..5]) && !captain.ReceiveFailure(1, [..failure[..5], "other"]) &&
            captain.ReceiveFailure(1, failure) && !captain.ReceiveFailure(1, failure), "validate and deduplicate member failure");
        Assert(!captain.Barrier.Ready(1, 1) && captain.Barrier.Paused == 2 &&
            !captain.ObserveState(1, 1, 1, false), "failure retracts old ready without cancelling pause");
        string check = $"{PartyOrder.Prefix} 123 CHECK 1";
        Assert(!member.CanRecover(check, 3000, false, 0, 0), "paused member stays paused");
        member.StatePacket(false);
        Assert(captain.ObserveState(1, member.Serial, 1, false) && captain.Barrier.CanStart(1), "new report restores ready");
        Assert(!member.CanRecover(check, 2499, false, 0, 0) && member.CanRecover(check, 3000, false, 0, 0) &&
            !member.CanRecover(check, 120001, false, 0, 0) && !member.CanRecover(check + "1", 3000, false, 0, 0) &&
            !member.CanRecover(check.Replace("123","124"), 3000, false, 0, 0), "cooldown, expiry, group and session");
        member.Released = true;
        string resume = $"{PartyOrder.Prefix} 123 RESUME 1 8";
        Assert(member.CanRecover(resume, 4000, true, 3, 8) && !member.CanRecover(check, 4000, true, 3, 8) &&
            !member.CanRecover(resume, 4000, false, 3, 8) && !member.CanRecover(resume, 4000, true, 4, 8) &&
            !member.CanRecover(resume, 4000, true, 3, 9), "in-duty recovery needs exact local floor and dungeon");
        member.EndFailure = "MANUAL";
        Assert(!member.CanRecover(resume, 4000, true, 3, 8), "manual stop prevents recovery");
        member.EndFailure = null;
        member.Wiped = true;
        Assert(!member.CanRecover(resume, 4000, true, 3, 8), "wipe prevents recovery");
        member.Wiped = false;
        member.Retries = 2;
        Assert(!member.CanRecover(resume, 4000, true, 3, 8), "bounded recovery");
        for (int i = 0; i < 10; i++) captain.SchedulePoll(30000 * i);
        Assert(captain.Polls == 4 && captain.Exhausted && captain.AllowResend(300000) &&
            !captain.AllowResend(300001), "automatic and manual rate limits");
        captain.RestartPolling(300000);
        Assert(!captain.Exhausted && captain.NextPoll == 301800, "manual retry");
        member.RequestState(1000);
        member.RequestState(1500);
        Assert(member.NextSend == 1760, "duplicate CHECK cannot postpone the reply");
    }

    private static void TestConcurrentPartyLogs()
    {
        var dir = Directory.CreateTempSubdirectory("nf3-party-log-");
        try
        {
            var instant = new DateTime(2026, 12, 26, 6, 16, 4, DateTimeKind.Utc);
            const string name = "DeepDungeonIdle-ddrun";
            using var captain = new DeepDungeonRunRecorder(name, dir.FullName, instant);
            captain.Record("captain", new { group = 11 });
            var files = new string[3];
            Parallel.For(0, 3, i =>
            {
                using var member = new DeepDungeonRunRecorder(name, dir.FullName, instant);
                member.Record($"member-{i}", new { group = 11 });
                files[i] = member.FilePath;
            });
            captain.Record("CHECK", new { group = 11 });
            captain.Dispose();
            using var restart = new DeepDungeonRunRecorder(name, dir.FullName, instant);
            Assert(Directory.GetFiles(dir.FullName, "*.jsonl").Length == 5, "four clients and restart");
            Assert(File.ReadAllLines(captain.FilePath).Length == 2, "captain log preserved");
            for (int i = 0; i < files.Length; ++i)
                Assert(File.ReadAllText(files[i]).Contains($"member-{i}"), "member log preserved");
        }
        finally { dir.Delete(recursive: true); }
    }

    private static void TestRunLogExportVersion()
    {
        var dir = Directory.CreateTempSubdirectory("nf3-export-");
        try
        {
            const string legacy = """{"eventType":"controller-initialized","data":{"mode":"unknown"}}""";
            const string previous = """{"eventType":"controller-initialized","data":{"hostVersion":"1.2.3.4"}}""";
            File.WriteAllText(Path.Combine(dir.FullName, "legacy.jsonl"), legacy);
            File.WriteAllText(Path.Combine(dir.FullName, "previous.jsonl"), previous);
            var now = DateTime.UtcNow;
            string path = DeepDungeonRunLogExporter.ExportRecent(dir.FullName, dir.FullName,
                "NewFolder3.Plugin", "1.2.3.5", now, null, _ => false);
            using var archive = ZipFile.OpenRead(path);
            string ReadEntry(string name)
            {
                using var reader = new StreamReader(archive.GetEntry(name)!.Open());
                return reader.ReadToEnd();
            }
            using var version = JsonDocument.Parse(ReadEntry("version.json"));
            var root = version.RootElement;
            Assert(root.GetProperty("hostIdentity").GetString() == "NewFolder3.Plugin" &&
                root.GetProperty("exportHostVersion").GetString() == "1.2.3.5" &&
                root.GetProperty("exportedAtUtc").GetDateTime() == now, "loaded host at export");
            Assert(ReadEntry("legacy.jsonl") == legacy && ReadEntry("previous.jsonl") == previous,
                "export must preserve historical run versions and unversioned logs");
        }
        finally { dir.Delete(recursive: true); }
    }

    private static void TestCommunityLongRunLogContract()
    {
        string configRoot = Path.Combine(
            Path.GetTempPath(),
            $"newfolder3-long-run-log-contract-{Guid.NewGuid():N}");
        string logDirectory = Path.Combine(configRoot, "source");
        string pendingDirectory = Path.Combine(configRoot, "LongRunLogs", "pending");
        const string installationToken = "0123456789abcdef0123456789abcdef";
        string scenarioKey =
            DetailedMapEvidenceContract.PilgrimsTraverse21To30ScenarioKey;
        DateTime startedAtUtc = new(2026, 8, 22, 1, 0, 0, DateTimeKind.Utc);
        try
        {
            Assert(
                !NewFolder3BuildProfile.Capabilities.HasLongRunLogUpload,
                "Public builds must not configure a long-run log endpoint.");
            Directory.CreateDirectory(logDirectory);
            string exactThirtyPath = Path.Combine(logDirectory, "exact-thirty.jsonl");
            string longPath = Path.Combine(logDirectory, "long.jsonl");
            File.WriteAllBytes(
                exactThirtyPath,
                CreateCompletedRunLog(startedAtUtc, TimeSpan.FromMinutes(30)));
            byte[] expectedLongLog =
                CreateCompletedRunLog(startedAtUtc, TimeSpan.FromMinutes(31));
            File.WriteAllBytes(longPath, expectedLongLog);

            var handler = new GatedAcceptedHandler();
            using var collector = new CommunityLongRunLogCollector(
                configRoot,
                installationToken,
                "0.0.0-contract",
                new UriBuilder(Uri.UriSchemeHttps, IPAddress.Loopback.ToString()).Uri,
                DispatchProxy.Create<IPluginLog, NoOpDispatchProxy>(),
                handler);

            collector.ObserveFloorState(new RunFloorStateTelemetry
            {
                FloorGeneration = 1,
                DetailedMapActive = true,
                Candidates =
                [
                    new RunFloorCandidateFact(
                        RoomIndex: 1,
                        Position: new RawWorldPosition(0, 0, 0),
                        PosteriorWeight: 1,
                        DirectSightSuccessor: false)
                ],
                ExactHoardIndicator = new RawWorldPosition(0, 0, 0)
            });
            collector.ObserveRunRecordingClosed(
                CreateRunRecordingClosed(
                    exactThirtyPath,
                    startedAtUtc,
                    TimeSpan.FromMinutes(30),
                    detailedMapActive: true,
                    reason: "fsd-final-loop-complete",
                    scenarioKey));
            collector.ObserveRunRecordingClosed(
                CreateRunRecordingClosed(
                    longPath,
                    startedAtUtc,
                    TimeSpan.FromMinutes(31),
                    detailedMapActive: false,
                    reason: "fsd-final-loop-complete",
                    scenarioKey));
            collector.ObserveRunRecordingClosed(
                CreateRunRecordingClosed(
                    longPath,
                    startedAtUtc,
                    TimeSpan.FromMinutes(31),
                    detailedMapActive: true,
                    reason: "fsd-stopped",
                    scenarioKey));
            collector.ObserveRunRecordingClosed(
                CreateRunRecordingClosed(
                    longPath,
                    startedAtUtc,
                    TimeSpan.FromMinutes(31),
                    detailedMapActive: true,
                    reason: "fsd-final-loop-complete",
                    scenarioKey));

            try
            {
                Assert(
                    handler.WaitUntilRequested(TimeSpan.FromSeconds(3)),
                    "An eligible completed long detailed-map run was not uploaded.");
                CommunityRunLogEnvelope envelope =
                    CommunityRunLogContract.Parse(handler.GetRequestPayload(0));
                byte[] uploadedLog = CommunityRunLogContract.GetRawLog(envelope);
                Assert(
                    uploadedLog.SequenceEqual(expectedLongLog),
                    "The uploaded gzip envelope did not preserve the complete run log.");
                Assert(
                    envelope.ScenarioKey == scenarioKey &&
                    envelope.DurationMilliseconds ==
                        (long)TimeSpan.FromMinutes(31).TotalMilliseconds,
                    "The uploaded long-run metadata was incorrect.");
            }
            finally
            {
                handler.AllowFirstResponse();
            }

            Assert(
                SpinWait.SpinUntil(
                    () => handler.RequestCount == 1 &&
                          !Directory.EnumerateFiles(
                              pendingDirectory,
                              "*.json",
                              SearchOption.TopDirectoryOnly).Any(),
                    TimeSpan.FromSeconds(3)),
                "Ineligible runs were uploaded or the accepted log remained pending.");

            string unmatchedRoot = Path.Combine(configRoot, "unmatched-hoard");
            string shortPath = Path.Combine(logDirectory, "short-unmatched.jsonl");
            byte[] expectedShortLog =
                CreateCompletedRunLog(startedAtUtc, TimeSpan.FromMinutes(10));
            File.WriteAllBytes(shortPath, expectedShortLog);
            var unmatchedHandler = new GatedAcceptedHandler();
            using (var unmatchedCollector = new CommunityLongRunLogCollector(
                       unmatchedRoot,
                       installationToken,
                       "0.0.0-contract",
                       new UriBuilder(Uri.UriSchemeHttps, IPAddress.Loopback.ToString()).Uri,
                       DispatchProxy.Create<IPluginLog, NoOpDispatchProxy>(),
                       unmatchedHandler))
            {
                unmatchedCollector.ObserveFloorState(new RunFloorStateTelemetry
                {
                    FloorGeneration = 1,
                    DetailedMapActive = true,
                    Candidates =
                    [
                        new RunFloorCandidateFact(
                            RoomIndex: 1,
                            Position: new RawWorldPosition(0, 0, 0),
                            PosteriorWeight: 1,
                            DirectSightSuccessor: false)
                    ],
                    ExactHoardIndicator = new RawWorldPosition(6, 0, 0)
                });
                unmatchedCollector.ObserveRunRecordingClosed(
                    CreateRunRecordingClosed(
                        shortPath,
                        startedAtUtc,
                        TimeSpan.FromMinutes(10),
                        detailedMapActive: true,
                        reason: "fsd-final-loop-complete",
                        scenarioKey));
                try
                {
                    Assert(
                        unmatchedHandler.WaitUntilRequested(TimeSpan.FromSeconds(3)),
                        "A short run containing an unmatched hoard was not uploaded.");
                    CommunityRunLogEnvelope unmatchedEnvelope =
                        CommunityRunLogContract.Parse(
                            unmatchedHandler.GetRequestPayload(0));
                    Assert(
                        unmatchedEnvelope.UploadReason ==
                            CommunityRunLogContract.UnmatchedHoardReason &&
                        CommunityRunLogContract.GetRawLog(unmatchedEnvelope)
                            .SequenceEqual(expectedShortLog),
                        "The unmatched-hoard upload did not preserve its reason and full log.");
                }
                finally
                {
                    unmatchedHandler.AllowFirstResponse();
                }
            }

            byte[] personalLog = Encoding.UTF8.GetBytes(
                "{\"timestampUtc\":\"2026-08-22T01:00:00Z\",\"eventType\":\"controller-initialized\",\"data\":{\"recorderPath\":\"C:\\\\Users\\\\Example\\\\run.jsonl\"}}\n" +
                "{\"timestampUtc\":\"2026-08-22T01:31:00Z\",\"eventType\":\"run-recorder-closing\",\"data\":{\"reason\":\"fsd-final-loop-complete\"}}\n");
            bool personalLogRejected = false;
            try
            {
                _ = CommunityRunLogContract.CreateEnvelope(
                    personalLog,
                    scenarioKey,
                    "0.0.0-contract");
            }
            catch (InvalidDataException)
            {
                personalLogRejected = true;
            }
            Assert(
                personalLogRejected,
                "Run logs containing an absolute recorder path must be rejected.");
        }
        finally
        {
            if (Directory.Exists(configRoot))
                Directory.Delete(configRoot, recursive: true);
        }
    }

    private static RunRecordingClosedTelemetry CreateRunRecordingClosed(
        string path,
        DateTime startedAtUtc,
        TimeSpan duration,
        bool detailedMapActive,
        string reason,
        string scenarioKey) =>
        new(
            startedAtUtc,
            startedAtUtc + duration,
            path,
            reason,
            scenarioKey,
            detailedMapActive,
            ControlledSurvey: false);

    private static byte[] CreateCompletedRunLog(DateTime startedAtUtc, TimeSpan duration)
    {
        string first = JsonSerializer.Serialize(new
        {
            timestampUtc = startedAtUtc,
            eventType = "controller-initialized",
            data = new { mode = "unknown" }
        });
        string last = JsonSerializer.Serialize(new
        {
            timestampUtc = startedAtUtc + duration,
            eventType = "run-recorder-closing",
            data = new { reason = "fsd-final-loop-complete" }
        });
        return Encoding.UTF8.GetBytes($"{first}\n{last}\n");
    }

    private static void AssertUsagePayloadAllowlist(byte[] payload)
    {
        using JsonDocument document = JsonDocument.Parse(payload);
        Assert(
            document.RootElement.ValueKind == JsonValueKind.Object,
            "Usage telemetry payloads must be JSON objects.");
        foreach (JsonProperty property in document.RootElement.EnumerateObject())
        {
            Assert(
                property.Name is "schemaVersion" or "events",
                $"Usage telemetry batch property '{property.Name}' is outside the allowlist.");
        }

        Assert(
            document.RootElement.TryGetProperty("events", out JsonElement events) &&
            events.ValueKind == JsonValueKind.Array,
            "Usage telemetry payloads must contain an events array.");
        foreach (JsonElement value in events.EnumerateArray())
        {
            Assert(
                value.ValueKind == JsonValueKind.Object,
                "Usage telemetry events must be JSON objects.");
            foreach (JsonProperty property in value.EnumerateObject())
            {
                Assert(
                    property.Name is
                        "eventId" or
                        "eventType" or
                        "occurredDateUtc" or
                        "clientVersion" or
                        "scenarioKey",
                    $"Usage telemetry event property '{property.Name}' is outside the allowlist.");
            }
        }
    }

    private static CommunityUsageEvent[] ReadUsageEvents(GatedAcceptedHandler handler)
    {
        var events = new List<CommunityUsageEvent>();
        int requestCount = handler.RequestCount;
        for (int index = 0; index < requestCount; index++)
        {
            CommunityUsageEventBatch batch =
                CommunityUsageTelemetryContract.Parse(handler.GetRequestPayload(index));
            events.AddRange(batch.Events);
        }
        return events.ToArray();
    }

    private static bool IsLowerHex(string value, int expectedLength)
    {
        if (value.Length != expectedLength)
            return false;
        foreach (char character in value)
        {
            if (character is not (>= '0' and <= '9') and not (>= 'a' and <= 'f'))
                return false;
        }
        return true;
    }

    private static FloorEvidenceBundle CreateCurrentRunEvidence() =>
        new()
        {
            CollectorVersion = "contract",
            FloorInstanceId = "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb",
            DungeonId = DetailedMapEvidenceContract.PilgrimsTraverseDungeonId,
            Floor = DetailedMapEvidenceContract.FirstCoveredFloor,
            FloorSetStart = DetailedMapEvidenceContract.FirstCoveredFloor,
            TerritoryId =
                DetailedMapEvidenceContract.PilgrimsTraverse21To30TerritoryId,
            ActiveLayoutIndex = 0,
            AcquisitionMode =
                FloorEvidenceAcquisitionMode.ControlledReusableSaveSurvey,
            RoomBindings =
            [
                new FloorRoomBinding
                {
                    RoomIndex = 0,
                    RoomCenter = new RawWorldPosition(0f, 0f, 0f)
                }
            ],
            ControlledSurvey = new ControlledSurveyObservation
            {
                FloorRole = ControlledSurveyFloorRole.SelectedTarget,
                Outcome =
                    ControlledPtSurveyTargetOutcome.InheritedNoHoardInferred
            }
        };

    private static void Assert(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }

    private sealed class GatedAcceptedHandler : HttpMessageHandler
    {
        private readonly ManualResetEventSlim _requested = new(false);
        private readonly TaskCompletionSource _allowFirstResponse = new(
            TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly object _payloadLock = new();
        private readonly List<byte[]> _requestPayloads = [];
        private int _requestCount;

        internal int RequestCount => Volatile.Read(ref _requestCount);

        internal bool WaitUntilRequested(TimeSpan timeout) =>
            _requested.Wait(timeout);

        internal void AllowFirstResponse() => _allowFirstResponse.TrySetResult();

        internal byte[] GetRequestPayload(int index)
        {
            lock (_payloadLock)
                return _requestPayloads[index];
        }

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            byte[] payload = await request.Content!
                .ReadAsByteArrayAsync(cancellationToken)
                .ConfigureAwait(false);
            lock (_payloadLock)
                _requestPayloads.Add(payload);
            int requestCount = Interlocked.Increment(ref _requestCount);
            _requested.Set();
            if (requestCount == 1)
            {
                await _allowFirstResponse.Task.WaitAsync(cancellationToken)
                    .ConfigureAwait(false);
            }
            return new HttpResponseMessage(HttpStatusCode.Accepted)
            {
                RequestMessage = request
            };
        }
    }

    private sealed class FixedStatusHandler : HttpMessageHandler
    {
        private readonly HttpStatusCode _statusCode;
        private int _requestCount;

        internal FixedStatusHandler(HttpStatusCode statusCode) =>
            _statusCode = statusCode;

        internal int RequestCount => Volatile.Read(ref _requestCount);

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _requestCount);
            return Task.FromResult(new HttpResponseMessage(_statusCode)
            {
                RequestMessage = request
            });
        }
    }

    private class NoOpDispatchProxy : DispatchProxy
    {
        protected override object? Invoke(
            MethodInfo? targetMethod,
            object?[]? args) =>
            targetMethod?.ReturnType == typeof(void)
                ? null
                : targetMethod?.ReturnType.IsValueType == true
                    ? Activator.CreateInstance(targetMethod.ReturnType)
                    : null;
    }
}
