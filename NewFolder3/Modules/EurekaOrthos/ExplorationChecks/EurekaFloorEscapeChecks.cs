using System.Numerics;
using DeepDungeon.Fsd.Dalamud.Coord;
using DeepDungeon.Fsd.Dalamud.Map;
using DeepDungeon.MechanicGeometry;
using MasterPlayer.MechanicRuntime;

internal static class EurekaFloorEscapeChecks
{
    internal static int Run()
    {
        int checks = 0;
        void Check(bool ok, string why) { ++checks; if (!ok) throw new Exception(why); }
        var now = new DateTime(2026, 12, 9, 7, 2, 40, DateTimeKind.Utc).AddMilliseconds(519);
        var position = new Vector2(295.522f, -376.679f);
        var enemy = new WPos(294.45325f, -374.25806f);
        var cast = new EncounterHazard(new SDCircle(enemy, 12), now.AddSeconds(3.984), EncounterHazardKind.Impact, 1)
            { ActionId = 32440 };
        var key = new FloorMapKey(3, 4, 1102, 1);
        ushort[] flags = [0,0,194,0,0,0,0,11,12,20,0,0,33,0,0,0,0,0,0,0,0,0,0,0,0];
        var map = FloorMap.Get(key, 37) ?? throw new Exception("Missing U37 replay map");
        var terrain = new NavBitmap(map, key, flags);
        EncounterPlanningSnapshot Snapshot(DateTime at, params EncounterHazard[] hazards) => new(1102, 0, 0, at,
            default, 0, false, false, new(300, -375), new ArenaBoundsSquare(30), hazards, [], [], []) { UsesDutyTerrain = true };
        var imminent = cast with { Activation=now.AddSeconds(2) };
        (bool, bool) Danger(EncounterHazard h, int age=0) => BlackMageImpact.Read(
            Snapshot(now.AddMilliseconds(-age),h),1102,new(position.X,0,position.Y),10000,1,now);
        Check(Danger(imminent)==(false,true) && Danger(imminent with {SourceId=2})==(true,false),
            "mitigation source identity");
        Check(Danger(imminent,501)==default && Danger(imminent with {Predicted=true})==default &&
            Danger(cast)==default && Danger(imminent with {Shape=new SDCircle(new(0,0),1)})==default,
            "skip stale, hypothetical, early and avoided impacts");
        NavigationRequest Request(DateTime at, Vector2 atPosition, EncounterPlanningSnapshot snapshot) =>
            new(at, atPosition, new(enemy.X, enemy.Z), 15, 12, terrain, snapshot)
            { Observation = new(atPosition, Vector2.Zero, at, NavigationMotion.Instant) };
        foreach (var id in new uint[]{32496,32874,32381,32410,32452,32931,32937,32680})
        {
            var nearby = position+new Vector2(.8f,0);
            var safeCast = cast with {ActionId=id,Shape=new SDCircle(new(position.X-70,position.Y),40),
                Kind=id is 32496 or 32874 ? EncounterHazardKind.Persistent : EncounterHazardKind.Impact};
            Check(EurekaFloorEscape.CanAdvance(Snapshot(now,safeCast),terrain,position,nearby,now),
                $"safe progress outside {id}");
            Check(!EurekaFloorEscape.CanAdvance(Snapshot(now,safeCast,cast),terrain,position,nearby,now) &&
                !EurekaFloorEscape.CanAdvance(Snapshot(now,safeCast),null,position,nearby,now),
                "additional mechanics or missing terrain must keep avoidance");
            var crossed=safeCast with { Shape=new SDCircle(new(position.X+5,position.Y),1) };
            Check(!EurekaFloorEscape.CanAdvance(Snapshot(now,crossed),terrain,position,position+new Vector2(10,0),now),
                "safe endpoints cannot authorize crossing a blast");
        }
        var planner = new EurekaFloorEscape();
        var request = Request(now, position, Snapshot(now, cast));
        var route = planner.Plan(request, default) ?? throw new Exception("U37 cast has no validated escape path");
        var drone = cast with { ActionId = 32874, Kind = EncounterHazardKind.Persistent,
            Shape = new SDCircle(enemy, 10) };
        var explosion = Snapshot(now, drone) with { Territory = 1108 };
        Check(EurekaFloorEscape.ShouldOwnMovement(explosion, position, now, false) &&
            EurekaFloorEscape.UrgentExit(explosion, position, now), "dying drone overrides pursuit before detonation");
        Check(!EurekaFloorEscape.ShouldOwnMovement(Snapshot(now, drone), position, now, false) &&
            !EurekaFloorEscape.UrgentExit(explosion, position, now.AddSeconds(1)), "no stale or cross-duty drone escape");
        var droneRoute = planner.Plan(Request(now, position, explosion), default);
        Check(droneRoute is { PredictedHits: 0 } && Vector2.Distance(droneRoute.Points[^1].Position,
            new(enemy.X,enemy.Z)) > 10, "U drone exits past blast on real terrain");
        var thump = Snapshot(now, cast with { ActionId = 32680, Shape = new SDCircle(new(0,0),52) }) with { Territory = 1106 };
        var reversal = route with { PredictedHits = 1, Points = [new(new(22,0),0),new(new(19,0),.4)] };
        Check(EurekaFloorEscape.ThumpBacktrack(thump,reversal,new(22,0)) &&
            !EurekaFloorEscape.ThumpBacktrack(thump,reversal with { PredictedHits = 0 },new(22,0)) &&
            !EurekaFloorEscape.ThumpBacktrack(thump,reversal,new(15,0)), "U78 reject lethal reversal only");
        var earlySafe = cast with { Shape = new SDCircle(new(0,0),6), Activation = now.AddSeconds(.1) };
        var delayed = Snapshot(now, earlySafe, cast with { ActionId = 32680 }) with { Territory = 1106 };
        Check(planner.Plan(Request(now,position,delayed),default) is {PredictedHits:0},
            "U78 safe early cast does not erase travel time for thump");
        var stop = route.Points[^1].Position;
        Check(cast.Shape.Distance(new(stop.X, stop.Y)) > .6f && route.Points[^2].Seconds < 3.7,
            "U37 exits real circle before impact");
        Check(route.Points.Zip(route.Points.Skip(1)).All(p => terrain.CanTraverse(
            new(p.First.Position.X, 0, p.First.Position.Y), new(p.Second.Position.X, 0, p.Second.Position.Y))),
            "U37 route respects captured room walls and doors");
        var tick = now.AddMilliseconds(140);
        var advancing = Vector2.Lerp(position, route.Points[1].Position, .2f);
        var next = Request(tick, advancing, Snapshot(tick, cast)) with { Continuation = route };
        Check(planner.Plan(next, default)?.Points[^1].Position == stop, "same cast keeps reachable stop on the next plan");
        // U43 KDY 03:32:46. Layout type 2 and 25 room flags, plus the last reported
        // player position and fourth Earthquake center. Replay only the route calculation.
        var key43 = new FloorMapKey(3,5,1103,1);
        var grid43 = new NavBitmap(FloorMap.Get(key43,43)!,key43,[0,2,18,0,0,0,9,15,204,36,0,0,1,0,0,0,0,0,0,0,0,0,0,0,0]);
        var p43 = new Vector2(319.814f,-353.689f);
        var quake43 = new EncounterHazard(new SDCircle(new(318.84f,-353.48f),30),
            now.AddSeconds(4.7),EncounterHazardKind.Impact,1073761293) { ActionId=32470 };
        EncounterPlanningSnapshot quakeFrame = new(1103,0,0,now,default,0,false,false,
            new(p43.X,p43.Y),new ArenaBoundsSquare(30),[quake43],[],[],[]) { UsesDutyTerrain=true };
        var request43 = new NavigationRequest(now,p43,p43,60,15,grid43,quakeFrame)
            { Observation = new(p43,Vector2.Zero,now,NavigationMotion.Instant) };
        Check(EurekaFloorEscape.ShouldOwnMovement(quakeFrame,p43,now,false),"U43 Earthquake interrupts pursuit");
        var escape43 = planner.Plan(request43,default) ?? throw new Exception("U43 fourth Earthquake missing route");
        var end43 = escape43.Points[^1].Position;
        Check(escape43.Points[^2].Seconds < 4.45 && quake43.Shape.Distance(new(end43.X,end43.Y)) > .6f &&
            escape43.Points.Zip(escape43.Points.Skip(1)).All(p => grid43.CanTraverse(
                new(p.First.Position.X,0,p.First.Position.Y),new(p.Second.Position.X,0,p.Second.Position.Y))),
            "U43 reachable outside Earthquake");
        Console.WriteLine($"U43 Earthquake: {escape43.Points[^2].Seconds:F2}s to {end43} at 15m/s, reconstructed");
        // U94 17:44:38.585, two 30m roars. The old stop clipped the second by 0.396m.
        var key94 = new FloorMapKey(3,10,1108,1);
        var grid94 = new NavBitmap(FloorMap.Get(key94,94)!,key94,[0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,24,14,14,14,4,0,1,33,193,0]);
        EncounterPlanningSnapshot pair = new(1108,0,0,now,default,0,false,false,new(300,-120),
            new ArenaBoundsSquare(30), [
                new(new SDCircle(new(286.6102f,-151.5373f),30), now.AddSeconds(4.086), EncounterHazardKind.Impact,5182){ActionId=32937},
                new(new SDCircle(new(298.146f,-149.279f),30), now.AddSeconds(4.983), EncounterHazardKind.Impact,5184){ActionId=32937}
            ], [], [], []) { UsesDutyTerrain = true };
        foreach (var p94 in new[] { new Vector2(296.9133f,-121.096375f), new Vector2(298.5859f,-119.6586f) })
        {
            var req94 = new NavigationRequest(now,p94,p94,60,12,grid94,pair)
                { Observation = new(p94,Vector2.Zero,now,NavigationMotion.Instant) };
            Check(planner.Plan(req94,default) == null, "U94 wall cannot be treated as a safe double-roar stop");
            // Counterfactual with 3 m more space to the wall, same room and deadlines.
            var shifted = pair with { Hazards = [pair.Hazards[0], pair.Hazards[1] with
                { Shape = new SDCircle(new(298.146f,-152.279f),30) }] };
            var escape94 = planner.Plan(req94 with { Encounter = shifted },default)
                ?? throw new Exception($"No reachable double-roar escape from {p94}");
            var end94 = escape94.Points[^1];
            Check(shifted.Hazards.All(h => h.Shape.Distance(new(end94.Position.X,end94.Position.Y)) >= 1f) &&
                escape94.Points[^2].Seconds < 3.836 && end94.Seconds >= 4.983, $"U94 clear both roars from {p94} via {end94}");
        }
        // Replay the U81 failure class: a 40.75m raidwide cannot be escaped inside
        // the old 30m room-local planning window. Full captured floor terrain must find it.
        var deepRaidwide = new EncounterHazard(new SDCircle(new(position.X, position.Y), 40.75f),
            now.AddSeconds(9), EncounterHazardKind.Impact, 3) { ActionId = 32732 };
        var deepSnapshot = Snapshot(now, deepRaidwide);
        var deepRoute = planner.Plan(Request(now, position, deepSnapshot), default)
            ?? throw new Exception("U81 40.75m raidwide has no full-floor escape route");
        var deepStop = deepRoute.Points[^1].Position;
        Check(deepRaidwide.Shape.Distance(new(deepStop.X, deepStop.Y)) > .6f,
            "U81 full-floor raidwide route stops outside 40.75m with reserve");
        Check(deepRoute.Points.Zip(deepRoute.Points.Skip(1)).All(p => terrain.CanTraverse(
            new(p.First.Position.X, 0, p.First.Position.Y), new(p.Second.Position.X, 0, p.Second.Position.Y))),
            "U81 full-floor escape still respects captured walls and doors");
        var later = now.AddSeconds(2.7);
        var hold = planner.Plan(Request(later, stop, Snapshot(later, cast)) with { Continuation = route }, default);
        Check(hold is { Points.Length: 2 } && hold.Points.All(p => p.Position == stop), "stop stays outside until impact");
        var overlap = new EncounterHazard(new SDCircle(new(stop.X, stop.Y), 2), cast.Activation,
            EncounterHazardKind.Impact, 2);
        var edgeCenter = stop + Vector2.Normalize(stop-position) * 3.15f;
        var edge = overlap with { Shape = new SDCircle(new(edgeCenter.X,edgeCenter.Y),2) };
        var wider = planner.Plan(next with { Encounter = Snapshot(tick,cast,edge) },default);
        Check(wider != null && Vector2.Distance(wider.Points[^1].Position,edgeCenter) >= 5,
            "new impact grazing a previously safe stop forces a wider route");
        var changed = planner.Plan(next with { Encounter = Snapshot(tick, cast, overlap) }, default);
        Check(changed != null && overlap.Shape.Distance(new(changed.Points[^1].Position.X, changed.Points[^1].Position.Y)) > .6f,
            "new overlapping cast invalidates prior stop and chooses a new one");
        Check(planner.Plan(request with { Encounter = request.Encounter! with { Territory = 1032 } }, default) == null,
            "other dungeons are excluded");
        Check(planner.Plan(request with { Encounter = request.Encounter! with { BossOID = 123 } }, default) == null,
            "boss planning stays separate");
        Check(planner.Plan(request with { Map = null }, default) == null, "unobserved terrain cannot be guessed");
        Check(planner.Plan(Request(later, position, Snapshot(later, cast with { Activation = later.AddMilliseconds(35) })), default) == null,
            "late casts never produce a false safe route");
        var key61 = new FloorMapKey(3, 7, 1105, 0);
        var grid61 = new NavBitmap(FloorMap.Get(key61,61)!, key61,
            new ushort[] {0,0,0,2,0,0,0,0,27,4,0,0,0,11,36,0,0,0,201,4,0,0,0,0,0});
        var center61 = new WPos(-191.33289f,371.81653f);
        var start61 = new Vector2(-194.53204f,371.7787f);
        var earth = new EncounterHazard(new SDCircle(center61,13), now.AddSeconds(3.484),
            EncounterHazardKind.Impact,1073769632) { ActionId = 32971 };
        EncounterPlanningSnapshot Battle61(DateTime at) => Snapshot(at,earth) with { Territory = 1105, ArenaCenter = center61 };
        NavigationRequest Req61(DateTime at, Vector2 feet) => Request(at,feet,Battle61(at)) with
            { Map = grid61, Speed = 6, Goal = new(center61.X,center61.Z) };
        var evac = planner.Plan(Req61(now,start61), default) ?? throw new Exception("U61 Earth route missing");
        var end61 = evac.Points[^1].Position;
        Check(earth.Shape.Contains(new(-202.32082f,371.87433f)) && Vector2.Distance(end61,new(center61.X,center61.Z)) >= 15 &&
            evac.Points[^2].Seconds + .25 < 3.484, "U61 unsafe death point and reachable 15m exit");
        var mid61 = planner.Plan(Req61(now.AddSeconds(1.8),Vector2.Lerp(start61,end61,.87f)) with { Continuation = evac }, default);
        Check(mid61?.Points[^1].Position == end61, "U61 continue past 13m");
        var hold61 = planner.Plan(Req61(now.AddSeconds(3),end61) with { Continuation = evac }, default);
        Check(hold61 != null && hold61.Points.All(p => p.Position == end61) && hold61.Points[^1].Seconds >= .484,
            "U61 hold until resolution");
        Console.WriteLine($"U61 Earth: {evac.Points[^2].Seconds:f2}s to {end61} at 6m/s");
        Check(cast.Shape.Distance(new(stop.X,stop.Y)) >= 3, "ordinary cast prefers 3m clearance");
        var tight = cast with { Activation = now.AddSeconds(2.18) };
        var fallback = planner.Plan(Request(now,position,Snapshot(now,tight)) with { Speed = 6 },default);
        Check(fallback != null && fallback.Points[^2].Seconds + .25 <= 2.18, "short deadline keeps near safe stop");
        foreach (bool paw in new[] {true,false})
        {
            var key7 = new FloorMapKey(3,8,1106,paw ? 0 : 1);
            ushort[] doors = paw ? [0,0,2,0,0,0,0,35,0,0,0,0,9,206,20,0,0,0,1,0,0,0,0,0,0]
                : [0,0,0,0,0,0,0,0,0,0,0,200,14,12,20,0,0,11,12,36,0,0,1,0,0];
            var grid = new NavBitmap(FloorMap.Get(key7,(byte)(paw ? 75 : 76))!,key7,doors);
            Vector2 start = paw ? new(-296.9405f,251.83571f) : new(312.82782f,-236.58766f);
            Vector2 center = paw ? new(-297.963f,249.43921f) : new(317.58594f,-239.33783f);
            var origin = new WPos(center.X,center.Y);
            var facing = MathF.Atan2(start.X-center.X,start.Y-center.Y).Radians();
            double deadline = paw ? 2.981 : 3.482;
            var impact = new EncounterHazard(paw ? new EurekaSweep(origin,facing,9) : new SDCircle(origin,9),
                now.AddSeconds(deadline), EncounterHazardKind.Impact, 1) { ActionId = paw ? 33193u : 32656u };
            var follow = new EncounterHazard(new SDCone(origin,6,facing,60.Degrees()),now.AddSeconds(deadline+.5),
                EncounterHazardKind.Impact,1,true) { ActionId = 32654 };
            var frame = Snapshot(now,paw ? [impact,follow] : [impact]) with { Territory = 1106, ArenaCenter = origin };
            var req = Request(now,start,frame) with { Map = grid, Speed = 6, Goal = center };
            var path = planner.Plan(req,default) ?? throw new Exception($"U75/76 missing route {paw}");
            var delta = path.Points[^1].Position - center;
            Check(path.Points[^2].Seconds + .25 < deadline && (paw ? delta.Length() >= 4 &&
                Vector2.Dot(delta,start-center)<0 : delta.Length() >= 11), "U75 rear / U76 range escape");
            Console.WriteLine($"U{(paw?75:76)} {delta.Length():f2}m in {path.Points[^2].Seconds:f2}s at 6m/s");
        }
        var key97 = new FloorMapKey(3, 10, 1108, 1);
        var map97 = FloorMap.Get(key97, 97) ?? throw new Exception("U97 B map missing");
        var grid97 = new NavBitmap(map97, key97, new ushort[] {0,0,0,0,0,0,0,0,0,0,8,172,142,196,0,0,0,17,0,0,0,0,0,0,0});
        var start97 = new Vector2(215.125f, -305.375f);
        var caster97 = new WPos(210.46765f, -306.3554f);
        // The cast heading is reconstructed from the pre-dodge player position.
        var sweep = new EurekaSweep(caster97, MathF.Atan2(start97.X-caster97.X, start97.Y-caster97.Z).Radians());
        Check(sweep.Contains(new(219.36261f,-305.375f)), "U97 fatal stop remains unsafe");
        var hit = new EncounterHazard(sweep, now.AddSeconds(2.983), EncounterHazardKind.Impact, 1073769179) { ActionId = 32893 };
        var battle = Snapshot(now, hit) with { Territory = 1108, ArenaCenter = caster97 };
        var request97 = Request(now, start97, battle) with { Map = grid97, Speed = 6, Goal = sweep.Center };
        var escape = planner.Plan(request97, default) ?? throw new Exception("U97 B sweep route missing");
        var end97 = escape.Points[^1].Position;
        Check(Vector2.Dot(end97 - sweep.Center, sweep.Forward) < 0 &&
            !sweep.Contains(new(end97.X,end97.Y)) && escape.Points[^2].Seconds + .25 < 2.983,
            "U97 B reaches rear flank in time");
        Console.WriteLine($"U97 Sweep: {escape.Points[^2].Seconds:f2}s to {end97}, 6m/s, reconstructed heading");
        // 65 A: the two pursuit targets in the log share the same first leg.
        // Only replay that local section. The log did not include all door flags.
        var key65 = new FloorMapKey(3,7,1105,0);
        var map65 = FloorMap.Get(key65,65) ?? throw new Exception("Missing U65 A");
        INavigationGrid grid65 = new NavBitmap(map65,key65,Enumerable.Repeat(ushort.MaxValue,25).ToArray());
        var stuck = new Vector2(-403.11075f,300.38504f);
        var firstLeg = new Vector2(-383.125f,296.375f);
        var recovery = new EurekaChaseRecovery();
        var events = new List<string>();
        var previous = new Vector2(-405.0193f,300.98804f);
        recovery.Update(grid65,65,now.AddMilliseconds(-100),previous,firstLeg,true);
        for (int i=0; i<=310; ++i)
        {
            var step = recovery.Update(grid65,65,now.AddMilliseconds(i*100),stuck,
                recovery.Waypoint ?? firstLeg,true);
            if (step == null) continue;
            events.Add(step);
            if (step != "sidestep") continue;
            var via = recovery.Waypoint!.Value;
            Check(grid65.CanTraverseXZ(stuck,via) && recovery.Grid!.CanTraverseXZ(stuck,via) &&
                !recovery.Grid.CanTraverseXZ(stuck,firstLeg) && grid65.CanTraverseXZ(stuck,firstLeg),
                "F65 temporary block excludes the failed segment without changing the bitmap");
            var detour = new NavigationRequest(now,stuck,via,.35f,6,recovery.Grid,null)
                { Observation = new(stuck,Vector2.Zero,now,NavigationMotion.Instant) };
            var path65 = new NavigationPlanner().Plan(detour,default);
            Check(path65.Points.Length >= 2 && Vector2.Distance(path65.Points[^1].Position,via) < .6f,
                "F65 real planner reaches the alternate waypoint");
        }
        Check(events.Contains("sidestep") && events.Contains("backoff") && events.Contains("avoid-segment")
            && events.Contains("backtrack") && events.Contains("reset"), "F65 staged recovery: "+string.Join(",",events));
        recovery.Reset();
        for (int i=0;i<=120;++i)
            Check(recovery.Update(grid65,65,now.AddMilliseconds(100*i),stuck,firstLeg,false)==null,
                "F65 stationary without walk input is not a stall");
        for (int i=121;i<200;++i)
            Check(recovery.Update(grid65,65,now.AddMilliseconds(100*i),stuck+new Vector2((i-121)*.1f,0),firstLeg,true)==null,
                "F65 progressing walk never detours");
        for (int i=200;i<245;++i)
            recovery.Update(grid65,65,now.AddMilliseconds(100*i),stuck,firstLeg,true);
        Check(recovery.Waypoint != null,"F65 stationary pursuit acquires a waypoint");
        recovery.Update(grid65,66,now.AddMilliseconds(24500),stuck,firstLeg,true);
        Check(recovery.Waypoint == null && recovery.Grid == grid65,"floor change clears all recovery state");
        return checks;
    }
}
