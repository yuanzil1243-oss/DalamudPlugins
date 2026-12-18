using System.Numerics;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Core.EurekaOrthos;
using DeepDungeon.Fsd.Dalamud.Coord;
using DeepDungeon.Fsd.Dalamud.Runtime;
using DeepDungeon.Fsd.Dalamud.Runtime.Floor;
using MasterPlayer.MechanicRuntime;

internal static class EurekaHoardLootChecks
{
    internal static int Run()
    {
        var checks = 0;
        void Require(bool value, string name) { if (!value) throw new Exception(name); ++checks; }
        Require(EurekaPassageLootTime.ExitOnly(360) && !EurekaPassageLootTime.ExitOnly(361) &&
            !EurekaPassageLootTime.ExitOnly(-1), "reserve boss time without treating unknown seconds as an emergency");
        Require(EurekaPassageLootTime.IsTight(98,360) && !EurekaPassageLootTime.IsTight(98,361) &&
            EurekaPassageLootTime.IsTight(97,600) && EurekaPassageLootTime.IsTight(88,600),
            "U99 is the boss, not an extra ordinary floor");
        bool Side(int level, int adjacent, int leg = -1, bool silver = true, bool tight = false) =>
            EurekaPassageLootTime.AllowSideSilver(level, silver, tight, leg, 5, new[] { 2, 3, 4 }, 1, new[] { adjacent });
        Require(Side(91, 3) && Side(98, 4) && !Side(89, 3) && !Side(99, 3), "extra silver rooms only U91-98");
        Require(!Side(95, 2) && !Side(95, 7) && !Side(95, 3, 0) && !Side(95, 3, silver:false) &&
            !Side(95, 3, tight:true), "never expand past one door, return to an earlier leg or detour under pressure");
        var obj = new FloorObjectEvidence(1, 20, 21, 0x1EA1F7, new(7, 0, 3), true, "Treasure", 1);
        var now = new DateTime(2026, 12, 10, 1, 0, 0, DateTimeKind.Utc);
        FloorObjectEvidenceSnapshot Snapshot(params FloorObjectEvidence[] boxes) =>
            new(true, 1, 1, now, obj.Position, boxes.Length, [], boxes, [], [], []);

        {
            var site = new ObjectiveSite(1,ObjectiveSiteKind.Candidate,8,new(359.1696f,2.30394f,-366.1383f),
                1,3,ObjectiveSiteStatus.Open,Key:"cand:8");
            var work = new SiteWorkOp(site,new(1,site.Key,1),()=>false,true);
            var state = new FloorFacts(31,8,default,new(360.375f,0,-365.125f),default,false,false,true,null);
            var boundary = new Native();
            for(int i=0;i<80;i++)
                Require(work.Tick(state,boundary,now.AddMilliseconds(100*i),new(false,0,.1f))==OpStatus.Running,
                    "masked by mechanics cannot fail a blind probe");
            OpStatus result=OpStatus.Running;
            for (int i=80;i<150 && result==OpStatus.Running;i++)
                result=work.Tick(state,boundary,now.AddMilliseconds(100*i),new(true,.1f,0));
            Require(result==OpStatus.Failed && work.Failure==FailureKind.Unreachable,
                "U31 unreachable blind point terminates without claiming treasure");
            Require(EurekaPassageLootTime.Detour(95,true,false,0,true)>EurekaPassageLootTime.Detour(95,true,false,3,true) &&
                EurekaPassageLootTime.Detour(95,true,false,1,true)>EurekaPassageLootTime.Detour(65,true,false,1,true),
                "silver detour responds to clone stock and floor");
        }
        {
            var box = obj with { EntityId=1073761122, GameObjectId=1073761122, Position=new(-244.9f,0,249.6f) };
            var ledger = new FloorChestLedger();
            ledger.Entries[box.EntityId] = new(box.EntityId,FloorChestKind.Gold) { Object=box, SeenSequence=0 };
            var state = new FloorFacts(56,13,default,new(-238.6f,-7,364.4f),default,false,false,true,Snapshot());
            var blocked = new Native { LastNavFailure="terrain-unreachable" };
            var op = new OpenChestOp(box.EntityId,ledger,box.Position) { Orthos=true };
            var other = new OpenChestOp(box.EntityId,ledger,box.Position);
            var held = new OpAuthority(true,.25f,0);
            for (int i=0;i<24;i++)
            {
                var t=now.AddMilliseconds(250*i);
                Require(other.Tick(state,blocked,t,held)==OpStatus.Running,"non-U chest unchanged");
                Require(op.Tick(state,blocked,t,held)==(i==23?OpStatus.Failed:OpStatus.Running),"U56 exit unreachable chest");
            }
            Require(op.Failure==FailureKind.Unreachable && blocked.Dispatches==0 && ledger.Entries[box.EntityId].InteractionTimedOut && !ledger.Entries[box.EntityId].Resolved,
                "no false claim of chest acquisition");
            var site = new ObjectiveSite(1,ObjectiveSiteKind.Candidate,13,new(-365.84f,.2f,301.38f),
                1,3,ObjectiveSiteStatus.Open,Key:"cand:13");
            var blind = new SiteWorkOp(site,new(1,site.Key,1),()=>false,true);
            var exact = new SiteWorkOp(site with {Kind=ObjectiveSiteKind.Hoard},new(1,"exact",1),()=>false,true);
            var probe = state with { Floor=41,PlayerPosition=site.Position,Evidence=Snapshot() with {PlayerPosition=site.Position} };
            for (int i=0;i<=40;i++)
            {
                var t=now.AddMilliseconds(250*i);
                Require(blind.Tick(probe,blocked,t,held)==(i==40?OpStatus.Failed:OpStatus.Running),"U41 stale blind probe");
                Require(exact.Tick(probe,blocked,t,held)==OpStatus.Running,"known hoard cannot time out as blind");
            }
        }
        foreach (bool search in new[] { false, true })
        {
            var floor = new FloorKnowledge(41, 3, 51, 0, 4);
            var policy = new FloorWorkPolicy(search, false, true, true, true, true);
            var native = new Native();
            var facts = new FloorFacts(51, 0, default, obj.Position, default, false, false, true, Snapshot(obj));
            var held = new OpAuthority(true, .5f, 0);
            bool Permit() => EurekaWorkPolicy.CanCollectRevealedBandedChest(floor, 1104, 100);
            var op = new CollectHoardOp(floor, obj.Position, true, Permit);
            void Frame(EurekaPhase phase, long generation = 41, long at = 100) =>
                EurekaRuntime.Publish(new(1104, 51, generation, new(phase, -7, true, false), at));

            EurekaRuntime.Enabled = true;
            try
            {
                floor.ObserveHoardRevealed();
                var projected = EurekaWorkPolicy.ProjectHoard(policy, floor, HoardFact.Revealed, true);
                Require(projected == (search ? HoardFact.Unknown : HoardFact.Disabled), "A message cannot create a pickup.");
                floor.ObserveBanded(obj, 0);
                foreach (var phase in new[] { EurekaPhase.OpenPassage, EurekaPhase.FinishCombat })
                {
                    Frame(phase);
                    Require(EurekaWorkPolicy.ProjectHoard(policy, floor, HoardFact.Revealed, false) == HoardFact.Disabled,
                        "Combat records the real coffer without scheduling it.");
                    Require(op.Tick(facts, native, now, held) == OpStatus.Running && op.Claim.Verb is HoldVerb && native.Dispatches == 0,
                        "Closed phase never navigates or dispatches.");
                }
                Frame(EurekaPhase.Explore, generation: 42);
                Require(!Permit(), "A different generation cannot authorize an old coffer.");
                Frame(EurekaPhase.Explore, at: 101);
                Require(!Permit(), "A frame outside the time window cannot authorize a pickup.");
                Frame(EurekaPhase.Explore);
                Require(!EurekaWorkPolicy.CanCollectRevealedBandedChest(floor, 1104, 1101), "Phase permission expires.");
                Require(op.Tick(facts with { InCombat = true }, native, now, held) == OpStatus.Running && op.Claim.Verb is HoldVerb,
                    "Live combat revokes an earlier Explore frame.");
                Require(op.Tick(facts with { Floor = 52 }, native, now, held) == OpStatus.Running && op.Claim.Verb is HoldVerb,
                    "A new floor cannot move toward an old coffer.");
                Require(EurekaWorkPolicy.ProjectHoard(policy, floor, HoardFact.Disabled, true) == HoardFact.Revealed,
                    "A real coffer becomes pickup work after battle regardless of search settings.");
                Require(EurekaWorkPolicy.ProjectHoard(policy with { DiscoveryOnly = true }, floor, HoardFact.Unknown, true) == HoardFact.Unknown,
                    "Survey mode keeps its original projection.");
                Require(op.Tick(facts, native, now, held) == OpStatus.Running && op.Claim.Verb is ChestTargetVerb,
                    "Explore offers the real coffer to navigation.");
                op.OnNavArrived();
                Require(op.Tick(facts, native, now, held) == OpStatus.Running && native.Dispatches == 1 && !floor.HoardAcquired,
                    "Dispatch alone does not prove collection.");
                Require(op.Tick(facts with { Evidence = Snapshot() }, native, now.AddMilliseconds(100), held) == OpStatus.Running,
                    "A just-opened coffer may disappear while its count settles.");
                var missing = new CollectHoardOp(floor, obj.Position, true, Permit);
                Require(missing.Tick(facts with { Evidence = Snapshot() }, native, now, held) == OpStatus.Failed,
                    "A disappeared coffer fails so the scheduler can resume the route.");
                var blocked = new CollectHoardOp(floor, obj.Position, true, Permit);
                for (var i = 0; i < 20; ++i)
                {
                    var result = blocked.Tick(facts, native, now.AddMilliseconds(i * 500), held);
                    Require(result == (i < 19 ? OpStatus.Running : OpStatus.Failed), "An unresponsive coffer has a bounded attempt.");
                }
                floor.ObserveHoardCount(5);
                Require(op.Tick(facts with { Evidence = Snapshot() }, native, now.AddSeconds(1), held) == OpStatus.Succeeded,
                    "Only the native count delta proves acquisition.");
                EurekaRuntime.Clear();
                Require(!Permit(), "Leaving the duty revokes phase authorization.");
            }
            finally { EurekaRuntime.Enabled = false; }
        }
        Console.WriteLine($"U palace revealed-coffer regressions: {checks} passed");
        return checks;
    }

    private sealed class Native : INativeBoundary
    {
        public string? LastNavFailure { get; init; }
        public int Dispatches { get; private set; }
        public NavigationRange ChestRange => new(2);
        public SiteSearchBoundary? Search => null;
        public NavResult Execute(IClaimVerb? verb) => throw new NotSupportedException();
        public NavOutcome Navigate(Vector3 dest, float arrivalRadius) => throw new NotSupportedException();
        public void CancelMovement() { }
        public ChestOvercapProgress ResolveChestOvercap(ChestEntry entry) => throw new NotSupportedException();
        public EnemyChaseTarget? ChaseTarget(Vector3 playerPos, bool allowNewTargets) => null;
        public bool DispatchChest(FloorObjectEvidence target, FloorChestKind? kind, DateTime now, ref DateTime lastDispatch)
        {
            ++Dispatches;
            lastDispatch = now;
            return true;
        }
    }
}
