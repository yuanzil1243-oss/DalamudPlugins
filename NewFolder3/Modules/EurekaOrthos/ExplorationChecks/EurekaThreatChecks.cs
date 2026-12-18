using DeepDungeon.Fsd.Core.EurekaOrthos;

internal static class EurekaThreatChecks
{
    internal static int Run()
    {
        int checks = 0;
        void Check(bool value, string message) { checks++; if (!value) throw new Exception(message); }
        Check(EurekaPace.PotionRecheck(580,true) == 100 && EurekaPace.PotionRecheck(580,false) == 500 &&
            EurekaPace.PotionRecheck(null,true) == 500, "retry status check only for 580 with cooldown ready");
        Check(EurekaPace.RepeatPenalty(3,2,2) > 1 && EurekaPace.RepeatPenalty(3,3,2) == 0 &&
            EurekaPace.RepeatPenalty(1,2,2) == 0, "soft patrol preference applies to the last U room only");
        Check(EurekaThreatPolicy.AmphibianRooms(3,1105,61) && EurekaThreatPolicy.AmphibianRooms(3,1105,69) &&
            !EurekaThreatPolicy.AmphibianRooms(3,1105,70) && !EurekaThreatPolicy.AmphibianRooms(1,1105,61) &&
            !EurekaThreatPolicy.AmphibianRooms(3,1106,61), "amphibian rules are local to U61-69");
        Check(EurekaThreatPolicy.IsAmphibian(15937,12189) && !EurekaThreatPolicy.IsAmphibian(15937,12209) &&
            EurekaThreatPolicy.EvasionUp == 2402, "amphibian identity and evasion aura");
        Check(EurekaThreatPolicy.DeferAmphibian(24,1u<<24) && !EurekaThreatPolicy.DeferAmphibian(24,1u<<23) &&
            !EurekaThreatPolicy.DeferAmphibian(0,0) && !EurekaThreatPolicy.DeferAmphibian(-1,uint.MaxValue),
            "only an eligible non-amphibian in the same room defers the pull");
        for (int floor = 91; floor <= 99; ++floor)
            Check(EurekaThreatPolicy.IsRoomPriority(3, 1108, floor, 12230, 17, 17) == (floor is >= 93 and <= 95),
                "room Zaghnal only on its ordinary floors");
        Check(EurekaThreatPolicy.IsRoomPriority(3,1106,77,12203,12,12) &&
            !EurekaThreatPolicy.IsRoomPriority(3,1106,77,12203,12,13) &&
            !EurekaThreatPolicy.IsRoomPriority(3,1106,80,12203,12,12), "same-room giant priority");
        foreach (int floor in Enumerable.Range(91, 8))
            Check(EurekaThreatPolicy.AvoidVoluntaryPull(3,1108,floor,15971,12223) &&
                !EurekaThreatPolicy.IsSecondaryPull(3,1108,floor,15971,12223) &&
                !EurekaThreatPolicy.PreferPull(3,1108,floor,12223) &&
                EurekaThreatPolicy.IsTimedPull(3,1108,floor,15971,12223) &&
                EurekaThreatPolicy.NeedsPullSteel(3,1108,floor,15971,12223) &&
                !EurekaThreatPolicy.AvoidVoluntaryPull(3,1108,floor,15971,12231),
                $"Orthodrone only via timed fallback on U{floor}, mining drone unchanged");
        Check(!EurekaThreatPolicy.IsTimedPull(3,1108,99,15971,12223) &&
            !EurekaThreatPolicy.IsTimedPull(4,1108,94,15971,12223) &&
            !EurekaThreatPolicy.IsTimedPull(3,1107,94,15971,12223) &&
            EurekaThreatPolicy.IsSecondaryPull(3,1107,87,15970,12222) &&
            !EurekaThreatPolicy.IsSecondaryPull(3,1108,94,15970,12222), "drone floor and dungeon isolation");
        Check(!EurekaThreatPolicy.IsRoomPriority(3,1108,95,12230,17,18) &&
            !EurekaThreatPolicy.IsRoomPriority(3,1108,95,12230,-1,-1) &&
            EurekaThreatPolicy.IsRoomPriority(3,1108,95,12227,17,17) &&
            EurekaThreatPolicy.IsRoomPriority(3,1108,98,12227,17,17) &&
            !EurekaThreatPolicy.IsRoomPriority(3,1108,94,12227,17,17) &&
            !EurekaThreatPolicy.IsRoomPriority(3,1108,95,12227,17,18) &&
            !EurekaThreatPolicy.IsRoomPriority(4,1108,95,12230,17,17), "Engineer shares room priority on floors 95-98 only");
        for (int f = 41; f <= 49; f++)
            Check(EurekaThreatPolicy.IsTimedPull(3, 1103, f, 15866, 12158) &&
                !EurekaThreatPolicy.IsSecondaryPull(3, 1103, f, 15866, 12158), "Gelato requires timed fallback");
        Check(!EurekaThreatPolicy.IsTimedPull(3, 1103, 50, 15866, 12158) &&
            !EurekaThreatPolicy.IsTimedPull(3, 1103, 48, 15867, 12158) &&
            !EurekaThreatPolicy.IsTimedPull(3, 1103, 48, 15866, 12159) &&
            !EurekaThreatPolicy.IsTimedPull(2, 1103, 48, 15866, 12158), "Gelato identity and ordinary floor only");
        var steel = new EurekaPullSteel();
        Check(steel.Decide(1, 0, false, 1, true, true) == EurekaSteelStep.Engage &&
            steel.Decide(2, 0, false, 0, true, true) == EurekaSteelStep.Engage, "reserve one for boss, no stock still engages");
        Check(steel.Decide(3, 0, true, 3, true, true) == EurekaSteelStep.Engage &&
            steel.Decide(4, 0, false, 2, false, true) == EurekaSteelStep.Engage, "reuse active buff or skip banned steel");
        Check(steel.Decide(5, 0, false, 2, true, false) == EurekaSteelStep.Wait &&
            steel.Decide(5, 3000, false, 2, true, false) == EurekaSteelStep.Engage, "busy channel cannot stall indefinitely");
        Check(steel.Decide(6, 0, false, 2, true, true) == EurekaSteelStep.Dispatch, "spare steel before engaging");
        steel.Sent(100);
        Check(steel.Decide(6, 200, false, 1, false, false) == EurekaSteelStep.Wait &&
            steel.Decide(6, 3099, false, 2, true, true) == EurekaSteelStep.Wait &&
            steel.Decide(6, 3100, false, 2, true, true) == EurekaSteelStep.Engage &&
            steel.Decide(6, 4000, false, 2, true, true) == EurekaSteelStep.Engage, "missing buff permits pull without repeat dispatch");
        steel.Reset();
        Check(steel.Decide(6, 5000, false, 3, true, true) == EurekaSteelStep.Dispatch, "fresh pull");
        steel.Sent(5000);
        Check(steel.Decide(6, 5200, true, 2, true, true) == EurekaSteelStep.Engage, "confirmed buff releases immediately");
        var wait = new EurekaTargetWait();
        bool Tick(long now) => wait.Update(now, true, false, false, false);
        for (int ms = 0; ms < 60000; ms += 1000) Check(!Tick(ms), "wait for a full minute");
        Check(!Tick(59999) && Tick(60000) && wait.JustExpired && Tick(60001) && !wait.JustExpired, "single timeout notice");
        wait.LockTarget(123);
        Check(Tick(61000) && wait.LockedTarget == 123, "retain only the chosen sprite");
        Check(!wait.Update(62000, true, true, false, true) && wait.LockedTarget == 0 && Tick(93000) && !wait.JustExpired,
            "combat clears the selected enemy, not the same-floor unlock");
        Check(!wait.Update(94000, true, false, false, true) && Tick(95000), "primary target takes precedence without another minute");
        Check(!wait.Update(96000, false, false, true, false) && !Tick(97000), "passage closes the exception");
        foreach (var state in new[] { (false,false,false), (true,true,false), (true,false,true) })
        {
            for (int ms = 0; ms <= 60000; ms += 1000) Tick(ms);
            wait.LockTarget(123);
            Check(!wait.Update(61000, state.Item1, false, state.Item2, state.Item3) && wait.LockedTarget == 0 &&
                Tick(62000) == !state.Item2, "only passage retires an expired same-floor wait");
        }
        wait = new();
        Check(!Tick(0) && !Tick(150000), "paused time does not count");
        for (int level = 90; level <= 100; level++)
            for (int n = 0; n <= 3; n++)
            {
                bool due = level switch { 96 => n == 3, 97 => n >= 2, 98 => n >= 1, _ => false };
                Check(EurekaFinalItems.SpendSerenity(3, level, n, true, false) == due &&
                    !EurekaFinalItems.SpendSerenity(3, level, n, false, false) &&
                    !EurekaFinalItems.SpendSerenity(3, level, n, true, true) &&
                    !EurekaFinalItems.SpendSerenity(4, level, n, true, false), "Serenity budget through 98");
            }
        bool Storm(bool combat = true, bool hate = true, ulong actor = 42, uint name = 12232,
            bool elite = false, bool open = false, int level = 93) =>
            EurekaFinalItems.StormReady(3,1108,level,15980,name,42,actor,combat,hate,elite,open);
        Check(Storm() && !Storm(false) && !Storm(hate:false) && !Storm(actor:43) &&
            !Storm(name:12224) && !Storm(elite:true) && !Storm(open:true) && !Storm(level:99),
            "Storms requires the exact fallback enemy with real aggro before passage opens");
        Check(EurekaThreatPolicy.IsTimedPull(3,1104,51,15888,12180) &&
            EurekaThreatPolicy.IsTimedPull(3,1104,59,15888,12180) &&
            !EurekaThreatPolicy.IsTimedPull(3,1104,60,15888,12180) &&
            EurekaThreatPolicy.IsTimedPull(3,1104,51,15888,12178) &&
            EurekaThreatPolicy.IsTimedPull(3,1107,87,15964,12216) &&
            !EurekaThreatPolicy.IsTimedPull(3,1107,87,15970,12222) &&
            EurekaThreatPolicy.IsTimedPull(3,1108,94,0,12232) &&
            EurekaThreatPolicy.IsTimedPull(3,1102,32,15857,12149) &&
            EurekaThreatPolicy.IsTimedPull(3,1103,41,15874,12166) &&
            EurekaThreatPolicy.IsTimedPull(3,1106,72,15947,12209),
            "timeout uses the entire ordinary exclusion list, separate from secondary pulls");
        for (int level = 1; level <= 100; ++level)
        {
            uint territory = (uint)(1099 + (level - 1) / 10);
            Check(EurekaThreatPolicy.CanWaitForPull(3, territory, level) == (level % 10 != 0 && level != 99) &&
                !EurekaThreatPolicy.CanWaitForPull(4, territory, level) &&
                !EurekaThreatPolicy.CanWaitForPull(3, territory + 1, level), "timeout is scoped to ordinary U floors");
        }
        Check(EurekaThreatPolicy.IsKnownThreat(0x3DD0, 12116), "recorded ghost");
        Check(EurekaThreatPolicy.IsKnownThreat(0x3DD2, 12118), "recorded water sprite");
        Check(EurekaThreatPolicy.IsKnownThreat(0x3DCC, 12112), "recorded imp repeated high-phase hits");
        Check(!EurekaThreatPolicy.IsKnownThreat(0x3DCC, 12116), "imp requires matching name identity");
        Check(EurekaThreatPolicy.IsKnownThreat(0x3DCE, 12114), "recorded ghost eye repeated stable high-phase hits");
        Check(!EurekaThreatPolicy.IsKnownThreat(0x3DCE, 12116), "ghost eye requires matching name identity");
        Check(!EurekaThreatPolicy.IsKnownThreat(0x3DD0, 12114), "ghost eye name alone must not promote another object");
        Check(EurekaThreatPolicy.IsKnownThreat(0x3DE0, 12132), "recorded demolishers on two stable high-phase floors");
        Check(!EurekaThreatPolicy.IsKnownThreat(0x3DE0, 12114), "demolisher requires matching name identity");
        Check(!EurekaThreatPolicy.IsKnownThreat(0x3DCE, 12132), "demolisher name alone must not promote another object");
        Check(EurekaThreatPolicy.IsKnownThreat(0x3DE2, 12134), "recorded OID15842 repeated stable high-phase hits");
        Check(!EurekaThreatPolicy.IsKnownThreat(0x3DE2, 12132), "OID15842 requires matching name identity");
        Check(!EurekaThreatPolicy.IsKnownThreat(0x3DE0, 12134), "name 12134 alone must not promote another object");
        foreach (var unknown in new (uint Oid, uint Name)[] { (0, 0), (0x3DD0, 12118), (0x3DD2, 12116), (15902, 12324) })
            Check(!EurekaThreatPolicy.IsKnownThreat(unknown.Oid, unknown.Name), "unknown or elite must retain upstream ranking");
        Check(EurekaThreatPolicy.AvoidVoluntaryPull(3, 1104, 53, 0x12345678, 12178), "Orthos Leech is not voluntarily pulled on U floors 51-59");
        Check(!EurekaThreatPolicy.AvoidVoluntaryPull(3, 1104, 53, 0x12345678, 12177), "avoidance requires Orthos Leech name identity");
        Check(!EurekaThreatPolicy.AvoidVoluntaryPull(3, 1103, 53, 0x12345678, 12178), "Orthos Leech avoidance is territory-isolated");
        Check(!EurekaThreatPolicy.AvoidVoluntaryPull(2, 1104, 53, 0x12345678, 12178), "Orthos Leech avoidance is Eureka-isolated");
        for (int floor = 51; floor <= 59; floor++)
            Check(EurekaThreatPolicy.AvoidVoluntaryPull(3, 1104, floor, 15888, 12180),
                $"U{floor}: observed Ice Sprite identity is excluded from voluntary pulls");
        Check(!EurekaThreatPolicy.AvoidVoluntaryPull(3, 1104, 51, 15891, 12183) &&
            !EurekaThreatPolicy.AvoidVoluntaryPull(3, 1104, 60, 15888, 12180) &&
            !EurekaThreatPolicy.AvoidVoluntaryPull(3, 1105, 61, 15888, 12180) &&
            !EurekaThreatPolicy.AvoidVoluntaryPull(4, 1104, 51, 15888, 12180),
            "Ice Sprite exclusion is limited to its identity and U51–59");
        for (int floor = 81; floor <= 89; floor++)
            Check(!EurekaThreatPolicy.AvoidVoluntaryPull(3, 1107, floor, 15958, 12212) &&
                EurekaThreatPolicy.IsSecondaryPull(3, 1107, floor, 15958, 12212),
                "Hundred-Eyed Demon belongs to the secondary pull list on U81–89");
        Check(!EurekaThreatPolicy.IsSecondaryPull(3, 1107, 90, 15958, 12212) &&
            !EurekaThreatPolicy.IsSecondaryPull(3, 1106, 81, 15958, 12212) &&
            !EurekaThreatPolicy.IsSecondaryPull(4, 1107, 81, 15958, 12212) &&
            !EurekaThreatPolicy.IsSecondaryPull(3, 1107, 81, 15958, 12216) &&
            !EurekaThreatPolicy.IsSecondaryPull(3, 1107, 81, 15964, 12212),
            "secondary list validates the dungeon, territory, floor and both identities");
        Check(EurekaThreatPolicy.NeedsPullSteel(3,1107,87,15970,12222) &&
            EurekaThreatPolicy.IsSecondaryPull(3,1107,87,15970,12222) &&
            !EurekaThreatPolicy.IsTimedPull(3,1107,87,15970,12222), "Abyss needs steel at secondary priority");
        Check(EurekaThreatPolicy.NeedsPullSteel(3,1107,87,15964,12216) &&
            EurekaThreatPolicy.IsTimedPull(3,1107,87,15964,12216) &&
            !EurekaThreatPolicy.IsSecondaryPull(3,1107,87,15964,12216), "Evil Eye needs steel after timeout only");
        Check(EurekaThreatPolicy.NeedsPullSteel(3,1108,98,15980,12232) &&
            !EurekaThreatPolicy.NeedsPullSteel(3,1107,81,15958,12212) &&
            !EurekaThreatPolicy.NeedsPullSteel(3,1104,51,15888,12180) &&
            !EurekaThreatPolicy.NeedsPullSteel(3,1107,90,15964,12216) &&
            !EurekaThreatPolicy.NeedsPullSteel(3,1108,99,15980,12232) &&
            !EurekaThreatPolicy.NeedsPullSteel(4,1107,87,15970,12222), "steel exception is limited to U high ordinary floor risks");
        Check(EurekaThreatPolicy.CanUseSecondaryPull(allowNewTargets: true, passageOpen: false, hasPrimaryTarget: false) &&
            !EurekaThreatPolicy.CanUseSecondaryPull(allowNewTargets: true, passageOpen: false, hasPrimaryTarget: true) &&
            !EurekaThreatPolicy.CanUseSecondaryPull(allowNewTargets: true, passageOpen: true, hasPrimaryTarget: false) &&
            !EurekaThreatPolicy.CanUseSecondaryPull(allowNewTargets: false, passageOpen: false, hasPrimaryTarget: false),
            "secondary pulls require an open-passage objective, a closed passage and no primary candidate");
        for (int floor = 81; floor <= 89; floor++)
            Check(EurekaThreatPolicy.AvoidVoluntaryPull(3, 1107, floor, 15964, 12216) &&
                !EurekaThreatPolicy.AvoidVoluntaryPull(3, 1107, floor, 15970, 12222) &&
                EurekaThreatPolicy.IsSecondaryPull(3, 1107, floor, 15970, 12222) &&
                !EurekaThreatPolicy.IsSecondaryPull(3, 1107, floor, 15964, 12216),
                $"U{floor}: Abyss is secondary, Evil Eye stays excluded");
        Check(!EurekaThreatPolicy.AvoidVoluntaryPull(3, 1107, 83, 15964, 12222) &&
            !EurekaThreatPolicy.AvoidVoluntaryPull(3, 1107, 83, 15970, 12216),
            "remote exclusions require paired base and name identities");
        Check(!EurekaThreatPolicy.AvoidVoluntaryPull(3, 1107, 90, 15964, 12216) &&
            !EurekaThreatPolicy.AvoidVoluntaryPull(3, 1107, 90, 15970, 12222),
            "U81–89 Evil Eye and Abyss exclusions do not extend to the boss floor");
        Check(!EurekaThreatPolicy.IsSecondaryPull(3, 1107, 90, 15970, 12222) &&
            !EurekaThreatPolicy.IsSecondaryPull(3, 1107, 81, 15964, 12222) &&
            !EurekaThreatPolicy.IsSecondaryPull(3, 1106, 81, 15970, 12222),
            "Abyss requires the exact identity and ordinary floor");
        for (int floor = 71; floor <= 79; floor++)
            Check(EurekaThreatPolicy.AvoidVoluntaryPull(3, 1106, floor, 15947, 12209), "Kargas is excluded on its ordinary floors");
        Check(!EurekaThreatPolicy.AvoidVoluntaryPull(3, 1106, 80, 15947, 12209) &&
            !EurekaThreatPolicy.AvoidVoluntaryPull(2, 1106, 77, 15947, 12209) &&
            !EurekaThreatPolicy.AvoidVoluntaryPull(3, 1106, 77, 15947, 12203), "Kargas exclusion validates dungeon, floor and both IDs");
        var active = new EurekaDecision(EurekaPhase.OpenPassage, 14, true, true);
        for (int floor = 1; floor <= 30; floor++)
        {
            uint territory = (uint)(1099 + (floor - 1) / 10);
            Check(EurekaThreatPolicy.Applies(3, territory, floor, active) == (floor % 10 != 0), "boss isolation");
            Check(!EurekaThreatPolicy.Applies(1, territory, floor, active), "Palace isolation");
            Check(!EurekaThreatPolicy.Applies(2, territory, floor, active), "Heaven isolation");
            Check(!EurekaThreatPolicy.Applies(4, territory, floor, active), "Pilgrim isolation");
            Check(!EurekaThreatPolicy.Applies(3, territory + 1, floor, active), "territory identity");
        }
        foreach (var phase in Enum.GetValues<EurekaPhase>())
            Check(EurekaThreatPolicy.Applies(3, 1099, 6, active with { Phase = phase }) ==
                (phase is EurekaPhase.OpenPassage or EurekaPhase.FinishCombat), "only high combat phases");
        foreach (float offset in new[] { -7f, 0f, 13f, float.NaN })
            Check(!EurekaThreatPolicy.Applies(3, 1099, 6, active with { Offset = offset }), "no low or unknown phase promotion");
        Check(!EurekaThreatPolicy.Applies(3, 1099, 6, active with { OwnsFlow = false }), "requires owner");
        foreach (int floor in Enumerable.Range(91, 8))
        {
            Check(EurekaThreatPolicy.AvoidVoluntaryPull(3, 1108, floor, 0, 12235) &&
                !EurekaThreatPolicy.IsSecondaryPull(3, 1108, floor, 0, 12235) &&
                EurekaThreatPolicy.IsTimedPull(3, 1108, floor, 0, 12235) &&
                EurekaThreatPolicy.NeedsPullSteel(3, 1108, floor, 0, 12235) &&
                !EurekaThreatPolicy.AvoidVoluntaryPull(3, 1108, floor, 0, 12225), "Durga only via timed fallback, Mithridates unchanged");
            Check(EurekaThreatPolicy.AvoidVoluntaryPull(3, 1108, floor, 0, 12232) &&
                !EurekaThreatPolicy.IsSecondaryPull(3, 1108, floor, 0, 12232) &&
                !EurekaThreatPolicy.PreferPull(3, 1108, floor, 12232), "Motherbit never becomes a fallback pull");
            Check(EurekaThreatPolicy.PreferPull(3, 1108, floor, 12227) == (floor >= 95) &&
                EurekaThreatPolicy.PreferPull(3, 1108, floor, 12230) == (floor is >= 93 and <= 95), "final-set pull priorities");
            Check(EurekaThreatPolicy.DeferAdditionalPull(3, 1108, floor, true) &&
                !EurekaThreatPolicy.DeferAdditionalPull(3, 1108, floor, false), "do not add to a final-set fight");
            foreach (uint name in new uint[] { 12225, 12232, 12235 })
                Check(EurekaRangedPullPolicy.NeedsGuard(3, 1108, floor, 0, name) &&
                    !EurekaRangedPullPolicy.Allows(3, 1108, floor, 0, name, 60, 100, false, false) &&
                    !EurekaRangedPullPolicy.Allows(3, 1108, floor, 0, name, 99, 100, true, false, true) &&
                    EurekaRangedPullPolicy.Allows(3, 1108, floor, 0, name, 5, 100, false, true),
                    "reported -7 threats use +14 HP guards and permit self-defense");
        }
        Check(!EurekaThreatPolicy.AvoidVoluntaryPull(3, 1108, 99, 0, 12232) &&
            !EurekaThreatPolicy.AvoidVoluntaryPull(3, 1107, 93, 0, 12232) &&
            !EurekaThreatPolicy.AvoidVoluntaryPull(4, 1108, 93, 0, 12232) &&
            !EurekaThreatPolicy.AvoidVoluntaryPull(3, 1108, 93, 0, 12231) &&
            !EurekaThreatPolicy.Applies(3, 1108, 99, active), "Motherbit and final-set threat isolation");
        Check(EurekaThreatPolicy.CanInterruptVoltage(3, 1108, 91, 23, 12224, 32878, true, true) &&
            !EurekaThreatPolicy.CanInterruptVoltage(3, 1108, 91, 25, 12224, 32878, true, true) &&
            !EurekaThreatPolicy.CanInterruptVoltage(3, 1108, 91, 23, 12224, 32878, false, true) &&
            !EurekaThreatPolicy.CanInterruptVoltage(3, 1108, 91, 23, 12224, 32878, true, false) &&
            !EurekaThreatPolicy.CanInterruptVoltage(3, 1108, 91, 23, 12224, 32876, true, true), "Head Graze scope");
        Check(!EurekaThreatPolicy.AvoidVoluntaryPull(3,1108,99,0,12235) &&
            !EurekaThreatPolicy.AvoidVoluntaryPull(4,1108,96,0,12235) &&
            EurekaThreatPolicy.TargetHint(12235,0)?.Contains("禁止主动接战") == true &&
            EurekaThreatPolicy.TargetHint(12235,32925)?.Contains("洗脑") == true &&
            EurekaThreatPolicy.TargetHint(12235,32928)?.Contains("气化炸弹") == true, "Durga scope and mechanic hints");
        Check(EurekaThreatPolicy.TargetHint(12232, 0)?.Contains("禁止主动接战") == true &&
            EurekaThreatPolicy.TargetHint(12226, 32894)?.Contains("猛扫") == true &&
            EurekaThreatPolicy.TargetHint(12227, 32896)?.Contains("背对") == true &&
            EurekaThreatPolicy.TargetHint(12231, 0)?.Contains("四次") == true &&
            EurekaThreatPolicy.TargetHint(12224, 32877)?.Contains("10 米") == true &&
            EurekaThreatPolicy.TargetHint(12227, 32895)?.Contains("25 米") == true &&
            EurekaThreatPolicy.TargetHint(0, 0) == null, "manual final-set target hints");
        var wounded = new EurekaThreatRank(100, 100, 2);
        var healthy = new EurekaThreatRank(200, 1, 1);
        Check(wounded.Precedes(healthy) && !healthy.Precedes(wounded), "finish injured threat instead of highest HP");
        Check(new EurekaThreatRank(100, 1, 2).Precedes(wounded), "equal hp distance");
        Check(new EurekaThreatRank(100, 100, 1).Precedes(wounded) && !wounded.Precedes(wounded), "deterministic ties");
        return checks;
    }
}
