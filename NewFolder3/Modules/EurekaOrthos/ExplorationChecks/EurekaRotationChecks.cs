using DeepDungeon.Fsd.Core.EurekaOrthos;
using DeepDungeon.Fsd.Runtime;
using DeepDungeon.Fsd.Dalamud;

internal static class EurekaRotationChecks
{
    internal static int Run(Lumina.GameData data)
    {
        int checks=0;
        void Check(bool ok,string message) { checks++; if(!ok) throw new Exception(message); }
        var settings=new FsdRotationSettings { Provider = FsdRotationProvider.AEAssist };
        Check(!settings.UseBuiltIn(3,true),"new option defaults off");
        settings.EurekaBuiltIn=true;
        Check(settings.UseBuiltIn(3,true) && settings.UseBuiltIn(3,false) &&
            !settings.UseBuiltIn(1,true) && !settings.UseBuiltIn(4,true) &&
            settings.Provider==FsdRotationProvider.AEAssist,"preserve provider outside U");
        Check(EurekaJobs.For(25,81)!=null && EurekaJobs.For(25,90)!=null &&
            EurekaJobs.For(25,80)==null && EurekaJobs.For(35,90)==null,"job registry scope");
        Check(EurekaJobs.CheckExternal(_=>null,out _) && EurekaJobs.CheckExternal(_=>false,out _),
            "absent and stopped providers");
        foreach (var name in new[]{"AEAssist.CombatRoutine.IsRunning","AEAssist4.AutorotationActive",
            "PromeRotation.IPC.IsRunning","RotationSolverReborn.AutorotationActive","WrathCombo.GetAutoRotationState"})
            Check(!EurekaJobs.CheckExternal(key=>key==name,out var reason) && reason.Contains(name),
                $"block concurrent {name}");
        Check(!EurekaJobs.CheckExternal(_=>throw new InvalidOperationException(),out _),"failed IPC read");
        Check(EurekaDreadFinisher.IdleCandidates(25).SequenceEqual(new uint[]{16507}) &&
            EurekaDreadFinisher.Candidates(25).Length == 0, "emergency instants stay out of elite finishers");
        var blm=new EurekaBlackMage();
        var f=new EurekaCombatFrame(90,10000,10000,true,false,false,false,true,.85f,0,false,false,0);
        BlackMageResources ice=new(0,3,3,0,false,false,false,false);
        BlackMageResources fire=new(3,0,0,0,false,false,false,false);
        uint First(EurekaCombatFrame input,BlackMageResources gauge) => blm.Choose(input,gauge).FirstOrDefault().Id;
        Check(First(f,default)==154 && First(f,ice with { Hearts=0 })==3576 && First(f,ice)==149,"full ice grants Paradox on the shift");
        var bossWindow = f with { Boss=true, GcdLeft=1 };
        Check(First(bossWindow,fire)==3573 && First(bossWindow with { Moving=true },fire)!=3573 &&
            First(bossWindow with { AbilitySealed=true },fire)!=3573,"Ley Lines only in safe boss weave");
        var seal=f with { AbilitySealed=true };
        Check(First(seal with { Mp=0 },fire)==154 &&
            First(seal,ice with { Hearts=0,Paradox=true })==3576 &&
            First(seal with { Mp=8000 },ice with { Paradox=true })==25797 &&
            First(seal,ice)==152,"sealed B3 B4 Paradox F3");
        Check(First(f with { Mp=2400 },fire)==3577 && First(f with { Mp=2399 },fire)==16505 &&
            First(f with { Mp=1600 },fire with {Hearts=1})==3577 &&
            First(f with { Mp=0 },fire)==158 && First(f,fire)==3577,"reserve and Manafont recomputation");
        Check(First(f with { HpRatio=.799f },fire with {Thunderhead=true})!=153 &&
            First(f with { HpRatio=.8f },fire with {Thunderhead=true})==153 &&
            First(f with { Boss=true,HpRatio=.5f },fire with {Thunderhead=true})==153 &&
            First(f with { DotSeconds=10 },fire with {Thunderhead=true})!=153,"Thunder thresholds");
        Check(First(f with { Moving=true },fire)==7561 &&
            !blm.Choose(f with {Moving=true,InCombat=false},fire).Any(x=>x.Ability) &&
            First(f with { Moving=true },fire with {Polyglot=1})==16507,"movement instants");
        var idle=f with {HasTarget=false,InCombat=false};
        Check(First(idle,fire)==0 && First(idle with {IdleRecovery=true},fire)==149 &&
            First(idle with {IdleRecovery=true},ice with {Hearts=1})==16506 &&
            First(idle with {IdleRecovery=true,AbilitySealed=true},fire)==0,"out of combat recovery");
        var state=new EurekaRotationSession();
        var nextPull=idle with { HasTarget=true, IdleRecovery=true, Moving=true, Mp=0, GcdLeft=1 };
        Check(First(nextPull,fire)!=149,"no idle transpose with a selected target");
        state.PullPendingUntil=3500;
        Check(!state.CanRecover(2500,false,false,false) && !state.CanRecover(3600,false,false,true) &&
            state.CanRecover(3600,false,false,false),"protect delayed engagement, release after timeout");
        state.Reset(41);
        Check(state.CanRecover(0,false,false,false),"floor reset clears pull guard");
        var dotIce=ice with { Hearts=0, Thunderhead=true, Paradox=true };
        Check(First(f with {Boss=true,HpRatio=.2f,DotSeconds=3},dotIce)==153 &&
            First(f with {Boss=true,DotSeconds=4},dotIce)==3576 &&
            First(f with {RecentGcd=153},dotIce)==3576 &&
            First(f with {HpRatio=.7f},dotIce)==3576,"ice Thunder window, receipt and HP limits");
        Check(First(f with {RecentGcd=3576},dotIce with {Hearts=3,Thunderhead=false})==25797,
            "preserve ice Paradox after refresh");
        Check(First(nextPull,ice with {Ice=1,Hearts=0})==16506,"Umbral Soul before a queued pull");
        Check(First(nextPull with {AbilitySealed=true},ice with {Hearts=1})==3576,
            "selected target proceeds to Blizzard IV even with abilities sealed");
        Check(!blm.Choose(nextPull with {AbilitySealed=true},fire).Any(s=>s.Id==149) &&
              !blm.Choose(nextPull with {InCombat=true},fire).Any(s=>s.Id==149) &&
              !blm.Choose(nextPull with {Boss=true},fire).Any(s=>s.Id==149),"no unsafe recovery");
        Check(!blm.Choose(idle with {IdleRecovery=true},ice).Any(),"full ice MP and hearts stop recovery");
        Check(blm.Choose(idle with {IdleRecovery=true},fire).All(s=>s.Aim==EurekaAim.Self),
            "a stale target cannot trigger attacks during recovery");
        Check(EurekaJobs.For(25,81)?.AdditionalPull==0,"BLM proactive pulls off");
        state.PublishPack(1000,20,1,3,21);
        Check(!state.Fresh(1000,20) && state.ExtraTarget==0,"do not initiate a second pull");
        state.PublishPack(1000,20,3,3,0);
        Check(state.AllowArea(1040,20,3,true) && !state.AllowArea(1040,21,3,true) &&
            !state.AllowArea(1181,20,3,true) && !state.AllowArea(1040,20,2,true) &&
            !state.AllowArea(1040,20,3,false),"pack identity freshness and aggro");
        state.PublishPack(1000,20,3,4,22);
        Check(!state.AllowArea(1010,20,3,true),"do not splash an idle fourth enemy");
        state.PublishPack(1000,20,3,4,0);
        Check(!state.Fresh(1010,20),"incomplete pack");
        state.PublishPack(1000,20,4,4,0);
        Check(state.AllowArea(1010,20,4,true),"four engaged enemies");
        state.Sent(153,2000);
        Check(!state.ObserveResult(154,2490,true) && state.Waiting(2500,false) &&
            state.ObserveResult(153,2500,true) && !state.Waiting(2510,false),"effect matching");
        state.Sent(3577,3000);
        Check(state.Waiting(5000,true) && !state.Waiting(5010,false),"cast hold and timeout");
        state.Reset(2);
        Check(!state.Fresh(1020,20) && state.ExtraTarget==0,"floor reset");
        state.Sent(3576,5100,target:42);
        Check(state.PendingTarget==42 && state.RecentGcd(5101)==0 && state.ObserveResult(3576,6900,true),"only a matching result counts");
        state.Sent(25796,7450,true);
        Check(state.ObserveResult(25796,7490,true) && state.RecentGcd(7500)==3576 &&
            state.RecentGcd(9901)==0,"abilities preserve last GCD and stale receipts expire");
        var lag=f with {Level=85,Mp=0,RecentGcd=state.RecentGcd(7500)};
        Check(First(lag,ice with {Hearts=0})==152,"confirmed Ice IV before both MP and hearts refresh");
        Check(First(lag with {Level=90},ice with {Hearts=0,Paradox=true})==0 &&
            First(lag with {Level=90},ice)==149,"do not recast or shift before the ice hearts arrive");
        Check(First(f with {AwaitingFireProc=true},fire with {Fire=1})==0,"wait for the new fire gauge");
        Check(First(f with {Level=89},ice)==152 && First(seal,ice)==152,"unlearned Paradox or sealed abilities use the standard entry");
        var ready = ice with { Paradox=true };
        var af1 = fire with { Fire=1, Paradox=true };
        var afterIce4 = f with { Boss=true, Mp=200, RecentGcd=3576, GcdLeft=1.2f };
        foreach (bool proc in new[] {false,true})
        foreach (bool moving in new[] {false,true})
        foreach (bool sealedAbility in new[] {false,true})
        {
            var frame = afterIce4 with { Moving=moving, AbilitySealed=sealedAbility };
            var gauge = ready with { Firestarter=proc };
            Check(blm.Choose(frame,gauge).Single() is { Id:25797, InstantOnly:true, Ability:false },
                "floor 50: no Transpose fallback during ice Paradox recast");
            Check(blm.Choose(frame with { GcdLeft=0, Mp=10000 },gauge).Single().Id==25797,
                "full MP and Firestarter cannot skip ice Paradox");
        }
        var history = new EurekaRotationSession();
        history.Sent(25797,1000,iceParadox:true);
        Check(history.ObserveResult(25797,1100,false) && !history.LastParadoxInIce &&
            First(f,ready)==25797,"rejected Paradox allows retry");
        history.Sent(25797,1300,iceParadox:true);
        Check(history.ObserveResult(25797,1400,true) && history.LastParadoxInIce,"confirmed ice Paradox");
        var spent = f with { RecentGcd=history.RecentGcd(1500), LastParadoxInIce=history.LastParadoxInIce };
        Check(First(spent,ready)==149 && First(spent,ice)==149 && First(f,ice with { Firestarter=true })==149,
            "shift after ice Paradox even with delayed gauge");
        Check(First(spent with { AbilitySealed=true, Mp=200 },ready with { Firestarter=true })==152,
            "sealed transition skips Transpose and second Blizzard IV");
        history.Sent(149,1800,true);
        Check(history.ObserveResult(149,1900,true) && history.LastParadoxInIce &&
            First(spent,af1)==25797 && First(spent,af1 with { Firestarter=true })==152,
            "ice Paradox is not a spent fire Paradox");
        history.Sent(25797,3700);
        Check(history.ObserveResult(25797,3800,true) && !history.LastParadoxInIce,"fire receipt clears ice flag");
        Check(blm.Choose(f,af1).Single().Id==25797 &&
            blm.Choose(f,af1 with { Firestarter=true }).Single() is {Id:152,InstantOnly:true} &&
            !blm.Choose(f with {RecentGcd=25797},af1 with {Paradox=false}).Any(),"AF1 waits for Firestarter");
        Check(First(f,fire with { Paradox=true })==3577 && First(f with { Moving=true },fire with { Paradox=true })==25797 &&
            !blm.Choose(f,fire with {Firestarter=true}).Any(s=>s.Id==152),"reserve AF3 procs for mobility and re-entry");
        Check(First(f with {InCombat=false,IdleRecovery=true},af1)==25797,"finish pre-pull transition before recovery");
        state.Sent(3576,7550,target:43);
        Check(state.ObserveResult(3576,7590,false) && state.PendingTarget==0 &&
            state.RecentGcd(7600)==0 && First(lag with {RecentGcd=state.RecentGcd(7600)},ice with {Hearts=0})==3576,
            "miss resets pending state but does not skip Blizzard IV");
        state.Reset(3);
        Check(state.RecentGcd(7600)==0,"no cross-floor receipt");
        var actions=data.GetExcelSheet<Lumina.Excel.Sheets.Action>()!;
        foreach (int level in Enumerable.Range(81,10))
        {
            var empty=f with { Level=level, Mp=0, GcdLeft=1.4f };
            var exhausted=fire with {Thunderhead=true, Polyglot=2};
            var sequence=blm.Choose(empty,exhausted).ToArray();
            Check(sequence.Select(x=>x.Id).SequenceEqual(new uint[]{158,154}) &&
                !sequence.Last().InstantOnly,"Manafont unavailable: hold fire for direct Blizzard III");
            Check(!blm.Choose(empty with {Moving=true},fire).Any(x=>x.Id==149),
                "moving with empty MP must not weave Transpose");
            foreach (int stacks in new[]{1,2})
            {
                var weak=ice with {Ice=stacks,Hearts=0};
                Check(blm.Choose(empty,weak).Single().Id==16506,"weak ice without instant uses Umbral Soul");
                var proc=blm.Choose(empty,weak with {Instant=true}).ToArray();
                Check(proc[0].Id==154 && proc[0].InstantOnly && proc[1].Id==16506,
                    "weak ice with instant must recheck cast time and tolerate proc expiry");
            }
            if (level<90)
            {
                foreach (int mp in new[]{0,3200,6400,9999,10000})
                {
                    var low=empty with { Mp=mp, GcdLeft=0, AbilitySealed=true };
                    Check(First(low,ice with {Hearts=0})==3576,"Blizzard IV after entering ice");
                    var next=blm.Choose(low,ice with {Paradox=true}).ToArray();
                    Check(next[0].Id==152 && !next.Any(s=>s.Id is 3576 or 25797),
                        "81-89: full hearts go straight to Fire III even below full MP");
                }
            }
        }
        HashSet<(int,EurekaSpell)> verified=[];
        foreach(var level in Enumerable.Range(81,10))
        foreach(var banned in new[]{true,false})
        foreach(var aoe in new[]{true,false})
        foreach(var moving in new[]{true,false})
        foreach(var boss in new[]{true,false})
        foreach(var mp in new[]{0,800,1600,2400,10000})
        foreach(var gauge in new[]{default,ice,ready,fire,ice with { Ice=1, Hearts=0 },ice with {Ice=2,Instant=true},ice with { Hearts=0,Paradox=true },fire with { Thunderhead=true,Polyglot=2,Firestarter=true }})
        {
            var frame=f with { Level=level, AbilitySealed=banned,AllowArea=aoe,Moving=moving,Boss=boss,Mp=mp,GcdLeft=1 };
            var spells=blm.Choose(frame,gauge).ToList();
            bool shift = level==90 && !banned && (!aoe || boss) && gauge.Ice==3 && gauge.Hearts==3 && !gauge.Paradox;
            Check(spells.All(s=>s.Id!=156) && (shift ? spells.Count==1 && spells[0] is {Id:149,Ability:true,Aim:EurekaAim.Self}
                    : spells.All(s=>s.Id!=149)) && (!banned || !spells.Any(s=>s.Ability)) &&
                (aoe && !boss || spells.All(s=>s.Aim!=EurekaAim.Area)),"job policy combinations");
            foreach(var spell in spells)
            {
                if(!verified.Add((level,spell))) continue;
                var row=actions.GetRow(spell.Id);
                Check(row.ClassJobLevel<=level && (spell.Aim switch {
                    EurekaAim.Target => row.CanTargetHostile && row.CastType==1,
                    EurekaAim.Area => row.CanTargetHostile && row.CastType==2 && row.EffectRange==5,
                    _=>spell.Id==3573 ? row.CastType==7 : row.CanTargetSelf }), $"action metadata {spell.Id} at {level} cast={row.CastType} range={row.EffectRange}");
            }
        }
        Console.WriteLine($"U built-in BLM checks: {checks} passed");
        return checks;
    }
}
