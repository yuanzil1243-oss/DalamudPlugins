using System.Reflection;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Core.EurekaOrthos;
using DeepDungeon.Fsd.Dalamud;
using DeepDungeon.Fsd.Dalamud.Encounter;
using DeepDungeon.Fsd.Dalamud.Runtime;
using DeepDungeon.Fsd.Dalamud.Runtime.Combat;
using DeepDungeon.Fsd.Dalamud.Runtime.Floor;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.InstanceContent;

internal static class EurekaDreadAndRangedChecks
{
    internal static unsafe int Run()
    {
        int checks = 0;
        void Check(bool ok, string why) { checks++; if (!ok) throw new Exception(why); }
        const BindingFlags all = BindingFlags.Instance | BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public;
        foreach (int floor in new[] { 1, 80, 81, 99 })
            for (int count = 0; count <= 3; count++)
                Check(EurekaRaisingPolicy.Allows(floor, count) == (count == 3 || floor >= 81 && count > 0), "raising reserve");
        for (int mask = 0; mask < 256; mask++)
        {
            bool Bit(int n) => (mask & (1 << n)) != 0;
            Check(EurekaCloneHunt.CanStart(Bit(0)?25u:7u, Bit(1)?12323u:12322u, Bit(2), Bit(3), Bit(4), Bit(5), Bit(6), Bit(7)) == (mask == 63), "clone prerequisites");
        }
        Check(EurekaCloneHunt.InBand(25) && !EurekaCloneHunt.InBand(25.01f) && !EurekaCloneHunt.InBand(24), "clone range");
        Check(EurekaCloneHunt.CanStorm(true,true,false,false,true) && EurekaCloneHunt.CanStorm(true,false,true,true,true) &&
            !EurekaCloneHunt.CanStorm(true,true,true,true,false) && !EurekaCloneHunt.CanStorm(true,false,true,false,true) &&
            !EurekaCloneHunt.CanStorm(false,true,true,true,true), "storm on first unlocked confirmed hit");
        Check(Calls(typeof(FloorPhaseController), "Update", typeof(FloorExplorationController), "TickCloneHunt") &&
            Calls(typeof(FloorExplorationController), "TickCloneHunt", typeof(FloorItemExecutor), "TryUsePomander"), "clone dispatch wiring");
        var threats = new (uint Oid, uint Name)[] { (0x3DCC, 12112), (0x3DCE, 12114), (0x3DD0, 12116),
            (0x3DD2, 12118), (0x3DE0, 12132), (0x3DE2, 12134) };
        foreach (var (oid, name) in threats)
        {
            Check(EurekaRangedPullPolicy.IsRangedThreat(oid, name), "all confirmed high-phase ranged threats included");
            bool Can(uint hp, uint max = 100, bool pot = false, bool aggro = false, bool gloom = false) =>
                EurekaRangedPullPolicy.Allows(3, 1102, 36, oid, name, hp, max, pot, aggro, gloom);
            foreach (uint hp in new uint[] { 0, 1, 59, 60 })
                Check(!Can(hp), "no potion rejects <=60 percent before aggro");
            Check(Can(61) && Can(100), "strictly over60 can start ordinary pull");
            Check(!Can(0, 0), "unknown max HP does not prove health ready");
            Check(!Can(600, 1001) && Can(601, 1001), "fractional HP boundary is not rounded up");
            Check(Can(uint.MaxValue, uint.MaxValue) && !Can(1, uint.MaxValue), "integer multiplication cannot overflow");
            Check(Can(1, pot: true), "actual Orthos potion stock preserves ordinary pull behavior");
            foreach (bool pot in new[] { false, true })
            {
                foreach (uint hp in new uint[] { 1, 60, 61, 99 })
                    Check(!Can(hp, pot: pot, gloom: true), "gloom requires full HP even with potion stock");
                Check(Can(100, pot: pot, gloom: true), "gloom full HP permits pull");
                Check(!Can(0, 0, pot: pot, gloom: true), "gloom unknown HP cannot initiate");
            }
            Check(Can(1, aggro: true) && Can(1, aggro: true, gloom: true), "existing hate is handled below threshold");
            foreach (uint dungeon in new uint[] { 0, 1, 2, 4 })
                Check(EurekaRangedPullPolicy.Allows(dungeon, 1102, 36, oid, name, 1, 100, false, false, true),
                    "other dungeon targeting preserved");
            Check(EurekaRangedPullPolicy.Allows(3, 1102, 40, oid, name, 1, 100, false, false, true), "Boss unaffected");
            Check(EurekaRangedPullPolicy.Allows(3, 1108, 99, oid, name, 1, 100, false, false, true), "99 Boss unaffected");
            Check(!EurekaRangedPullPolicy.IsRangedThreat(oid, name + 100), "object plus name identity");
        }
        Check(EurekaRangedPullPolicy.Allows(3, 1102, 36, 999, 999, 1, 100, false, false, true),
            "unknown and ordinary melee mobs are not guessed into the list");
        Check(EurekaThreatPolicy.AvoidVoluntaryPull(3, 1103, 41, 15874, 12166),
            "U41 does not voluntarily pull the unhandled Acheron Earthquake mob");
        Check(Enumerable.Range(41, 9).All(f => EurekaThreatPolicy.IsTimedPull(3, 1103, f, 15874, 12166)) &&
            !EurekaThreatPolicy.AvoidVoluntaryPull(3, 1103, 50, 15874, 12166) &&
            !EurekaThreatPolicy.AvoidVoluntaryPull(3, 1102, 41, 15874, 12166),
            "Acheron pull avoidance covers U41-49");
        Check(EurekaThreatPolicy.AvoidVoluntaryPull(3, 1102, 32, 15857, 12149) &&
            EurekaThreatPolicy.AvoidVoluntaryPull(3, 1102, 39, 15857, 12149) &&
            !EurekaThreatPolicy.AvoidVoluntaryPull(3, 1102, 32, 15863, 12155),
            "Mirror Knight is skipped on U31–39 without skipping unrelated enemies");

        Check(!EurekaDreadPolicy.CanIdentifyCollapsedElite(null, 8, floorNotice: false),
            "a newly visible elite requires the current floor's entrance notice");
        Check(EurekaDreadPolicy.CanIdentifyCollapsedElite(null, 8, floorNotice: true) &&
            !EurekaDreadPolicy.CanIdentifyCollapsedElite(null, 104292, floorNotice: true) &&
            !EurekaDreadPolicy.CanIdentifyCollapsedElite(8, 8, floorNotice: true),
            "the entrance notice allows late observation but cannot override rebound or prior low HP");
        Check(EurekaDreadPolicy.CanIdentifyCollapsedElite(1042844, 8, floorNotice: false),
            "the same elite's observed HP collapse remains valid when entry notice is unavailable");
        var lateElite = new EurekaDreadPolicy();
        lateElite.StormDispatched(1000);
        Check(!lateElite.Begin(true, false, 9, null, 8, 1100, floorNotice: true) &&
            lateElite.Begin(true, true, 9, null, 8, 1100, floorNotice: true),
            "confirmed use is still required when the floor notice is present");

        var policy = new EurekaDreadPolicy();
        Check(!policy.Begin(true, true, 7, 1042844, 8, 1000), "never hunt before requesting the floor-wide Storms");
        policy.StormDispatched(1000);
        Check(!policy.Begin(false, true, 7, 1042844, 8, 1100), "normal floors still avoid elites");
        Check(!policy.Begin(true, false, 7, 1042844, 8, 1100), "only confirmed Storms can authorize hunting");
        Check(!policy.Begin(true, true, 7, 8, 8, 1100), "already-low HP is not evidence of collapse");
        Check(!policy.Begin(true, true, 7, 1042844, 104292, 1100), "never chase a recovered elite");
        Check(!policy.Begin(true, true, 7, 1042844, 8, 5001), "stale Storms cannot authorize hunting");
        Check(policy.Begin(true, true, 7, 1042844, 8, 1100), "the matched collapsed elite can be pursued");
        Check(!policy.Begin(true, true, 8, 1042844, 8, 1100), "one elite per use");
        Check(policy.Update(1200, 7, 8, false, false) == EurekaDreadCommand.Approach,
            "use an attack-range approach only while HP is low");
        Check(policy.Update(1433, 7, 104292, false, true) == EurekaDreadCommand.Abort,
            "field-59 regen sample cancels even a ready shot");
        Check(policy.Update(1500, 8, 8, false, true) == EurekaDreadCommand.Abort, "changed target cannot inherit the shot");
        Check(policy.Update(5001, 7, 8, false, true) == EurekaDreadCommand.Abort, "approach deadline is anchored to Storms");
        Check(policy.Update(1300, 7, 8, false, true) == EurekaDreadCommand.Finish, "ready instant can finish the matched elite");
        policy.FinisherDispatched(1300);
        Check(policy.Update(1350, 7, 8, false, true) == EurekaDreadCommand.None, "no repeat while awaiting the result");
        Check(policy.Update(1433, 7, 104292, false, true) == EurekaDreadCommand.Abort,
            "regeneration after dispatch also ends pursuit");
        Check(policy.Update(1550, 7, 0, true, false) == EurekaDreadCommand.Complete, "native death confirmation");
        Check(policy.Update(2801, 7, 8, false, true) == EurekaDreadCommand.Abort, "missing effect times out");
        policy.End();
        Check(!policy.Active && !policy.Begin(true, true, 8, 1042844, 8, 1700), "ending consumes the pursuit opportunity");

        var descent = new FarmingPlan(FarmingMode.DeepProgression, SaveUse.Create, 1, 1, false, false, true, false, false)
            { DungeonId = 3 };
        foreach (var run in new[] { descent, descent with { OrdinaryDescent = true }, descent with { FreeExploration = true } })
        {
            Check(EurekaFinalItems.NoRegenStorm(run, false, 4, false), "U94 no-regen solo " + run.DisplayName);
            Check(!EurekaFinalItems.NoRegenStorm(run, false, 0, false) &&
                !EurekaFinalItems.NoRegenStorm(run, true, 4, true), "only before opening on the no-regen floor");
        }
        Check(!EurekaFinalItems.NoRegenStorm(descent with { DungeonId = 4 }, true, 4, false) &&
            !EurekaFinalItems.NoRegenStorm(descent with { Mode = FarmingMode.Hoard }, false, 4, false),
            "no extra solo farming or non-U usage");
        var dd = new InstanceContentDeepDungeon { DeepDungeonId = 3, Floor = 94, PassageProgress = 10 };
        const uint serenity = FloorInitPlanner.SerenityPomanderSlotIndex;
        Check(FloorItemExecutor.CanUsePomanderOnFloor(serenity, &dd), "U94 Serenity before passage activation");
        dd.PassageProgress = 11;
        Check(!FloorItemExecutor.CanUsePomanderOnFloor(serenity, &dd) &&
            FloorItemExecutor.CanUsePomanderOnFloor(FloorInitPlanner.FlightPomanderSlotIndex, &dd),
            "U94 open passage bars Serenity, not next-floor Flight");
        dd.Floor = 99;
        Check(FloorItemExecutor.CanUsePomanderOnFloor(serenity, &dd), "boss item policy remains independent");
        dd.DeepDungeonId = 4;
        dd.Floor = 94;
        Check(FloorItemExecutor.CanUsePomanderOnFloor(serenity, &dd), "other dungeons retain their rules");
        dd = new InstanceContentDeepDungeon { DeepDungeonId = 3 };
        dd.Items[4].ItemId = 21; // Deliberately unlike Excel row and known historical slot numbers.
        Check(FloorExplorationController.TryFindVortex(&dd, out uint slot) && slot == 4,
            "native slot resolved by exact item identity, not Excel ID as index");
        dd.Items[4].Count = 0;
        Check(FloorExplorationController.TryFindVortex(&dd, out slot) && slot == 4,
            "zero count remains observable after consumption of last Vortex");
        dd.DeepDungeonId = 1;
        Check(!FloorExplorationController.TryFindVortex(&dd, out _) &&
            !FloorExplorationController.TryFindVortex(null, out _), "wrong/missing director cannot dispatch");
        dd.DeepDungeonId = 3; dd.Items[4].ItemId = 0;
        Check(!FloorExplorationController.TryFindVortex(&dd, out _), "no item ID cannot become slot zero");

        bool Calls(Type type, string method, Type owner, string called) =>
            type.GetMethods(all).Where(m => m.Name == method).SelectMany(EurekaStartupChecks.Calls)
                .Any(m => m.DeclaringType == owner && m.Name == called);
        Check(Calls(typeof(FloorExplorationController), "SelectEurekaSecondaryPull", typeof(FloorExplorationController), "ReadyForEurekaPull") &&
            Calls(typeof(FloorExplorationController), "ReadyForEurekaPull", typeof(EurekaThreatPolicy), "NeedsPullSteel") &&
            Calls(typeof(FloorExplorationController), "ReadyForEurekaPull", typeof(FloorExplorationController), "TryUsePomander"),
            "U guarded pull uses existing item dispatch before granting permission");
        Check(Calls(typeof(RunContext), "IsNewCombatTargetAllowed", typeof(EurekaCombatGate), "Allows"),
            "real clearing target acquisition uses optional U gates");
        Check(Calls(typeof(EurekaCombatGate), "TimedPull", typeof(EurekaCounter), "DeferPull") &&
            Calls(typeof(EurekaCombatGate), "IsSecondaryPull", typeof(EurekaCombatGate), "TimedPull"),
            "ordinary target and timed pull checks share physical counter filtering");
        Check(Calls(typeof(FsdEngine), "RestrictOptionalRotation", typeof(FsdEngine), "UpdateEurekaCounterGuard") &&
            Calls(typeof(FsdEngine), "SuspendOptionalGcdProtection", typeof(FsdEngine), "UpdateEurekaCounterGuard") &&
            Calls(typeof(FsdEngine), "UpdateEurekaCounterGuard", typeof(EurekaGazePolicy), "StopAutos"),
            "counter hold reaches rotation suppression, auto-attack stop and watchdog");
        Check(Calls(typeof(EurekaCombatGate), "AllowsGeneralPull", typeof(EurekaRangedPullRuntime), "Allows"),
            "real U target gate calls health policy adapter");
        Check(Calls(typeof(FloorExplorationController), "SelectClearingTarget", typeof(FloorExplorationController), "SelectEurekaSecondaryPull") &&
            Calls(typeof(FloorExplorationController), "SelectEurekaSecondaryPull", typeof(EnemyChaseHelper), "GetFallbackClearingTarget"),
            "secondary pulls go through the real clearing and topology selectors");
        Check(Calls(typeof(FloorPhaseController), "Update", typeof(RunContext), "set_EurekaSecondaryPullTargetId") &&
            Calls(typeof(FloorExplorationController), "SelectEurekaSecondaryPull", typeof(RunContext), "set_EurekaSecondaryPullTargetId") &&
            Calls(typeof(EurekaCombatGate), "Allows", typeof(RunContext), "get_EurekaSecondaryPullTargetId"),
            "secondary attack permission is cleared every floor update and renewed only by selection");
        Check(Calls(typeof(CombatAssistPolicy), "Tick", typeof(CombatAssistPolicy), "RestrictOptionalCombatChoice"),
            "real attack sidecar revalidates cached/clearing targets");
        Check(Calls(typeof(CombatAssistPolicy), "RestrictOptionalCombatChoice", typeof(CombatTargetRequest), "Allowed"),
            "sidecar guard checks full request policy");
        Check(Calls(typeof(FloorPhaseController), "Update", typeof(FloorExplorationController), "TickEurekaDread"),
            "real floor loop includes transaction");
        Check(Calls(typeof(FloorPhaseController), "CancelActiveMovement", typeof(FloorExplorationController), "CancelEurekaDread"),
            "manual stop/leave/missing observations cancel transaction");
        Check(Calls(typeof(FloorExplorationController), "Dispose", typeof(FloorExplorationController), "CancelEurekaDread"),
            "floor disposal releases action lease");
        Check(Calls(typeof(FsdEngine), "UpdateCompanionControls", typeof(FsdEngine), "RestrictOptionalRotation"),
            "rotation uses existing suppression channel");
        Check(Calls(typeof(FsdEngine), "UpdateGcdStallProtection", typeof(FsdEngine), "SuspendOptionalGcdProtection"),
            "GCD watchdog does not spend its attempt during hold");
        foreach (string path in new[] { "Use", "UseLocation" })
            Check(Calls(typeof(MechanicActionGate), path, typeof(MechanicActionGate), "RestrictOptionalAction"),
                "both existing native hook paths apply optional guard");
        Check(Calls(typeof(EurekaDreadFinisher), "TryChoose", typeof(ActionManager), "GetAdjustedCastTime"),
            "actual native cast time is revalidated, not base row cast time");
        Check(Calls(typeof(EurekaDreadFinisher), "TryChoose", typeof(ActionManager), "GetActionStatus"),
            "actual native action unlock/readiness/resource check");
        Check(Calls(typeof(FloorPhaseController), "Update", typeof(FloorExplorationController), "TryUseEurekaFinalItems") &&
            Calls(typeof(FloorExplorationController), "TryUseEurekaFinalItems", typeof(EnemyChaseHelper), "IsAggroedToPlayer") &&
            Calls(typeof(FloorExplorationController), "TryUseEurekaFinalItems", typeof(EurekaFinalItems), "StormReady") &&
            Calls(typeof(FloorExplorationController), "TryUseEurekaFinalItems", typeof(EurekaFinalItems), "SpendSerenity"),
            "real final-floor item decisions check aggro and remaining floors");
        Check(Calls(typeof(FloorExplorationController), "TryUseEurekaStormForNoRegen", typeof(FloorItemExecutor), "TryUsePomander"),
            "the original floor-wide Storms rule still owns the item request");
        Check(!Calls(typeof(FloorExplorationController), "TickEurekaDread", typeof(FloorItemExecutor), "TryUsePomander"),
            "elite pursuit never spends an item");
        Check(Calls(typeof(FloorExplorationController), "TickEurekaDread", typeof(EurekaDreadPolicy), "Begin"),
            "live pursuit must acquire the confirmed post-Storms policy");
        Check(EurekaDreadFinisher.Candidates(27).Contains(16508u) && !EurekaDreadFinisher.Candidates(27).Contains(172u),
            "current Summoner direct instant uses Energy Drain, not obsolete RuinII assumption");
        Check(EurekaDreadFinisher.Candidates(0).Length == 0, "unknown job has no guessed action");
        Console.WriteLine($"U dread/ranged checks: {checks} passed");
        return checks;
    }
}
