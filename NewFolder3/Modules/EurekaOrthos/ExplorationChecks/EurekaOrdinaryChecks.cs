using System.Numerics;
using DeepDungeon.Fsd.Dalamud.Coord;
using DeepDungeon.Fsd.Dalamud.Map;
using DeepDungeon.Fsd.Core.EurekaOrthos;
using DeepDungeon.MechanicGeometry;
using MasterPlayer.MechanicRuntime;

internal static class EurekaOrdinaryChecks
{
    internal static int Run()
    {
        int checks = 0;
        void Check(bool ok, string why) { checks++; if (!ok) throw new Exception(why); }
        Check(EurekaIdleCastPolicy.NeedsEmergencyPull(3,1108,94,1,12230,false,32937,4,24,2,12,true) &&
            !EurekaIdleCastPolicy.NeedsEmergencyPull(3,1108,94,1,12230,false,32937,4,24,2,12) &&
            !EurekaIdleCastPolicy.NeedsEmergencyPull(3,1108,94,1,12230,true,32937,4,24,2,12,true) &&
            !EurekaIdleCastPolicy.NeedsEmergencyPull(3,1108,94,1,12230,false,32937,4,34,2,12,true),
            "Double roar early pull is scoped to a live threatening idle cast");
        var pace = new EurekaPace();
        Check(pace.Eligible(1,15819,12111) && !pace.Eligible(1,15819,12112) && !pace.Eligible(21,15840,12132) &&
            !pace.Eligible(51,15819,12111),"paired identity, floors, and no self destructors in group list");
        pace.Retire(15819);
        Check(!pace.Eligible(1,15819,12111),"withdraw group permission after a hit");
        Check(EurekaPace.CanAdd(3,4,14,false,false) && !EurekaPace.CanAdd(1,5,14,false,false) &&
            !EurekaPace.CanAdd(1,3,-7,false,false) && !EurekaPace.CanAdd(1,3,14,true,false) &&
            !EurekaPace.CanAdd(1,3,14,false,true), "height, hazard, count and passage gates");
        pace.Observe(25,1,10); pace.Observe(25,1,11);
        Check(pace.Score(25,1,21,12,false)<pace.Score(25,2,21,8,false) &&
            pace.Score(35,1,21,12,false)>pace.Score(35,2,21,8,false), "measured combat times are scoped to job");
        Check(EurekaPace.Storm(73,3,2,false,true) && !EurekaPace.Storm(73,2,2,false,true) &&
            !EurekaPace.Storm(73,3,2,true,true) && !EurekaPace.Storm(73,3,2,false,false) &&
            !EurekaPace.Storm(70,3,2,false,true), "full stock storm requires confirmed aggro on ordinary floor");
        Check(EurekaTerminalRoute.CanCross(3,1108,99,true,false) &&
            !EurekaTerminalRoute.CanCross(3,1108,99,true,true) &&
            !EurekaTerminalRoute.CanCross(3,1108,99,false,false) &&
            !EurekaTerminalRoute.CanCross(4,1108,99,true,false) &&
            !EurekaTerminalRoute.CanCross(3,1108,100,true,false), "U99 bridge gates");
        foreach (int floor in new[] { 99, 100 })
        {
            var track = EurekaTerminalRoute.Waypoints(floor);
            int step = 0;
            for (int i = 1; i < track.Length; ++i)
                for (int j = 0; j <= 15; ++j)
                {
                    var p = Vector3.Lerp(track[i-1], track[i], j / 15f);
                    int next = EurekaTerminalRoute.Next(floor,p,step);
                    Check(next >= step && next <= i + 1, "U terminal route advances in order");
                    step = next;
                }
            Check(step == track.Length && EurekaTerminalRoute.Next(floor,Vector3.Zero,0) == -1,
                "U terminal route arrived or off path");
        }
        var at = new DateTime(2026, 12, 11, 8, 0, 0, DateTimeKind.Utc);
        MechanicActorSnapshot Actor(ulong id, uint oid, bool combat = true) => new(id, oid, 0, 0, "fixture", oid == 15954 ? 12203u : 0,
            id == 1 ? (byte)1 : (byte)2, id == 1 ? (byte)0 : (byte)5, id == 1 ? 25u : 0, 90,
            id == 1 ? new(0, 0, 3) : default, 0, 2, 100, 100, 0, 100, 100, true, id == 1, false, combat,
            0, id == 1 ? 0u : 1u, 0, 0, 0, 0, 0, 0, 0, 0, null, []);
        var player = Actor(1, 0);
        var mob = Actor(8, 15954, false);
        EncounterWorldFrame Frame(DateTime time, MechanicActorSnapshot actor, params MechanicFeedEvent[] events) =>
            new(time, 1106, 904, 1, 0, [], [], [player, actor]) { Events = events };
        EncounterCastStarted Start(uint action, float duration = 4.7f) => new(8, new(action, true, 8, 0, default, duration, false));
        MechanicEventActionEffect Effect(uint action) => new(8, 1, action, 1, 0, default, 0, 0, 0, []);
        foreach (var (action, radius) in new (uint, float)[] { (33194, 40), (32785, 40),
            (32410, 40), (32452, 60), (32467, 30), (32470, 30), (32878, 30), (33043, 50), (32500, 50) })
        {
            var encounter = new EncounterContext();
            encounter.Update(Frame(at, mob with { OID = 0x3E4B, NameID = 12209 }, Start(action)));
            var threat = encounter.CaptureOrdinary()?.Hazards.Single(h => h.ActionId == action);
            Check(threat?.Shape.Contains(new(0, radius - .1f)) == true &&
                threat?.Shape.Contains(new(0, radius + .1f)) == false, $"large ordinary action {action} uses its verified radius");
            Check(threat.HasValue && EurekaFloorEscape.ShouldOwnMovement(encounter.CaptureOrdinary()!, new(0, 3), at, false),
                $"large ordinary action {action} owns avoidance immediately");
        }
        foreach (var (action, radius) in new (uint, float)[] { (32444, 30), (32910, 30), (32979, 44), (33186, 60), (32876, 40) })
        {
            var encounter = new EncounterContext();
            encounter.Update(Frame(at, mob with { OID = 0x3E45 }, Start(action)));
            var threat = encounter.CaptureOrdinary()!.Hazards.Single(h => h.ActionId == action);
            Check(!threat.Shape.Contains(new(0, 7)) && threat.Shape.Contains(new(0, 9)) &&
                !threat.Shape.Contains(new(0, radius + .1f)), $"donut {action} has 8m inner safety and exact outer radius");
            Check(EurekaFloorEscape.ShouldOwnMovement(encounter.CaptureOrdinary()!, new(0, 9), at, false),
                $"donut {action} can override pursuit");
        }
        var bridgeWatch = new EurekaTerminalRoute.BridgeProgress();
        Vector3 bridgePos = new(-602,0,-317);
        Check(bridgeWatch.Observe(2,bridgePos,at).Stage == 0 &&
            bridgeWatch.Observe(2,new(-603,0,-317),at.AddSeconds(2)).Stage == 1 &&
            bridgeWatch.Observe(2,bridgePos,at.AddSeconds(4)).Stage == 2 &&
            bridgeWatch.Observe(2,bridgePos,at.AddSeconds(8)).Stage == 3,
            "U99 lateral jitter cannot keep the bridge watchdog alive");
        Check(bridgeWatch.Observe(2,new(-602,0,-320),at.AddSeconds(9)).Stage == 0,
            "U99 actual forward progress resumes normal routing");
        Check(EurekaTerminalRoute.Next(99,new(-599.95f,-.24f,-342.03f),5)==5 &&
            EurekaTerminalRoute.Next(99,new(-600,0,-339),5)==4, "U99 wait on pad, reacquire if displaced");
        bridgeWatch.Reset();
        bridgeWatch.Observe(2,bridgePos,at);
        Check(bridgeWatch.Observe(2,bridgePos,at.AddSeconds(4)).Goal.Z > bridgePos.Z &&
            bridgeWatch.Observe(2,bridgePos,at.AddSeconds(4.6)).Goal.Z < bridgePos.Z,
            "U99 second recovery backs off briefly then reapproaches");
        var banana = new EncounterContext();
        banana.Update(Frame(at, mob, Start(33195, 1.7f)));
        Check(banana.CaptureOrdinary()?.Hazards is [{ ActionId: 32680, Predicted: true }], "banana forecasts Chest Thump before the short cast");
        var warning = banana.CaptureOrdinary()! with { UsesDutyTerrain = true };
        Check(EurekaFloorEscape.ExposedToThump(warning, new(0,27), at) == 8 &&
            EurekaFloorEscape.ExposedToThump(warning, new(0,36), at) == 8 &&
            EurekaFloorEscape.ExposedToThump(warning, new(0,56), at) == 0 &&
            EurekaFloorEscape.ExposedToThump(warning, new(0,27), at.AddSeconds(1)) == 0,
            "U76 both lethal distances demand instant spells, stale and outside observations do not");
        banana.Update(Frame(at.AddSeconds(2), mob, Effect(33195)));
        Check(banana.CaptureOrdinary()?.Hazards.Single().Shape.Contains(new(0, 51.9f)) == true,
            "Chest Thump includes the caster hitbox");
        banana.Update(Frame(at.AddSeconds(2.1), mob with { InCombat = true }));
        Check(banana.CaptureOrdinary() == null, "entering combat clears the out-of-combat forecast immediately");
        var thump = new EncounterContext();
        thump.Update(Frame(at, mob, Start(32680, 1.7f)));
        Check(thump.CaptureOrdinary()?.Hazards is [{ ActionId: 32680 }], "mid-cast acquisition detects Chest Thump without banana event");
        thump.Update(Frame(at.AddSeconds(.2), mob with { InCombat = true }));
        Check(thump.CaptureOrdinary() == null, "engagement suppresses the already observed out-of-combat cast");
        var cancelled = new EncounterContext();
        cancelled.Update(Frame(at, mob, Start(33195, 1.7f)));
        cancelled.Update(Frame(at.AddSeconds(.3), mob, new EncounterCastCancelled(8, 33195)));
        Check(cancelled.CaptureOrdinary() == null, "explicit cancellation releases banana forecast");
        foreach (uint action in new uint[] { 33195, 32680 })
        {
            var engaged = new EncounterContext(); engaged.Update(Frame(at, mob with { InCombat = true }, Start(action, 1.7f)));
            Check(engaged.CaptureOrdinary() == null, "combat Bigfoot never creates the out-of-combat AOE");
        }
        var claw = new EncounterContext();
        var wolverine = mob with { OID = 15952, NameID = 12202, InCombat = true };
        claw.Update(Frame(at, wolverine, Start(33193, 2.7f)));
        Check(claw.CaptureOrdinary()?.Hazards.Any(h => h.ActionId == 32654 && h.Predicted) == true,
            "Killing Paw forecasts instant Savage Swipe at cast start");
        claw.Update(Frame(at.AddSeconds(3), wolverine, Effect(33193)));
        Check(claw.CaptureOrdinary()?.Hazards is [{ ActionId: 32654 }], "claw followup survives first effect");
        claw.Update(Frame(at.AddSeconds(3.5), wolverine, Effect(32654)));
        claw.Update(Frame(at.AddSeconds(3.8), wolverine));
        Check(claw.CaptureOrdinary() == null, "claw followup releases after confirmed effect settle");
        foreach (uint action in new uint[] { 32491, 32492 })
        {
            var sewer = new EncounterContext(); sewer.Update(Frame(at, wolverine, Start(action, 2.7f)));
            var hazards = sewer.CaptureOrdinary()!.Hazards;
            Check(hazards.Length == 2 && hazards.Any(h => h.Predicted), "Sewer Water predicts its opposite-side followup");
            var direct = hazards.Single(h => h.ActionId == action);
            Check(direct.Shape.Contains(new(0, action == 32491 ? 5 : -5)) &&
                !direct.Shape.Contains(new(0, action == 32491 ? -5 : 5)), "front and back Sewer Water use correct facing");
        }
        foreach (var (action, followup) in new (uint, uint)[] { (33178, 32473), (32748, 32749) })
        {
            var inhale = new EncounterContext(); inhale.Update(Frame(at, wolverine, Effect(action)));
            Check(inhale.CaptureOrdinary()?.Hazards is [{ Predicted: true, ActionId: var id }] && id == followup,
                "instant inhale forecasts its following sneeze");
        }
        var cover = new EncounterContext();
        cover.Update(Frame(at, wolverine, Start(32452)) with { EurekaWallCover = [new(8, 32452, [new(0, 3)])] });
        Check(cover.CaptureOrdinary()!.Hazards.Single().Shape.Distance(new(0, 3)) > .9f,
            "verified LOS action accepts a detached wall-cover stop");
        // U49 at 15:40 CST: the old route stopped 59.36m from the caster.
        var explosionAt = new DateTime(2026, 12, 12, 7, 40, 24, DateTimeKind.Utc).AddMilliseconds(215);
        var oldStop = new Vector2(364.92184f, -300.875f);
        var oldStopWorld = new WPos(oldStop.X, oldStop.Y);
        var explosion = Start(32452, 7);
        var gelato = Actor(8, 15866) with
        {
            NameID = 12158, Position = new(303.71045f, .20089911f, -300.92322f), Cast = explosion.Cast
        };
        var moved = gelato with { Position = new(305.5619f, -.006826883f, -300.92322f) };
        EncounterWorldFrame GelatoFrame(DateTime tick, MechanicActorSnapshot actor, params MechanicFeedEvent[] signals) =>
            Frame(tick, actor, signals) with { Territory = 1103, ContentFinderConditionId = 901,
                Actors = [player with { Position = new(oldStop.X, 0, oldStop.Y) }, actor] };

        var gelatoEncounter = new EncounterContext();
        gelatoEncounter.Update(GelatoFrame(explosionAt, gelato, explosion));
        var opening = gelatoEncounter.CaptureOrdinary()!.Hazards.Single();
        Check(opening is { Shape: SDCircle { Radius: 60 } } && opening.Shape.Distance(oldStopWorld) > 1,
            "U49 replay old stop is safe for the opening center");
        var late = explosionAt.AddSeconds(5.08);
        var obsoleteCover = new EurekaWallCover(8, 32452, [oldStopWorld]) { CasterPosition = gelato.Position };
        gelatoEncounter.Update(GelatoFrame(late, moved) with { EurekaWallCover = [obsoleteCover] });
        var updated = gelatoEncounter.CaptureOrdinary()! with { UsesDutyTerrain = true };
        var revised = updated.Hazards.Single();
        Check(revised.Activation == opening.Activation && revised.SourceId == opening.SourceId &&
            revised.Shape.Distance(oldStopWorld) is > -.65f and < -.63f,
            "U49 replay follows the same caster and rejects the old stop and stale wall cover");
        Check(EurekaFloorEscape.ShouldOwnMovement(updated, oldStop, late, active: true),
            "U49 replay an invalidated hold still owns movement");

        var key = new FloorMapKey(3, 5, 1103, 1);
        var map = FloorMap.Get(key, 49) ?? throw new Exception("Missing U49 replay map");
        var terrain = new NavBitmap(map, key, new ushort[25]);
        var previousHold = new EncounterRoute(0, late.AddMilliseconds(-100), EncounterRouteKind.Ready,
            [new(oldStop, 0), new(oldStop, 2.1)], 0, 0, 0, "u-floor-cast-escape");
        var request = new NavigationRequest(late, oldStop, oldStop, 60, 12, terrain, updated)
        {
            Observation = new(oldStop, Vector2.Zero, late, NavigationMotion.Instant),
            Continuation = previousHold
        };
        var continuing = new EurekaFloorEscape().Plan(request, default)
            ?? throw new Exception("U49 blast has no safe route from the invalidated stop");
        var stop = continuing.Points[^1].Position;
        Check(stop.X > oldStop.X && revised.Shape.Distance(new(stop.X, stop.Y)) > .55f &&
            continuing.Points[^2].Seconds < (revised.Activation - late).TotalSeconds,
            "U49 replay moves farther along the escape corridor and reaches safety before impact");
        var currentCover = obsoleteCover with { CasterPosition = moved.Position };
        gelatoEncounter.Update(GelatoFrame(late.AddMilliseconds(10), moved) with { EurekaWallCover = [currentCover] });
        Check(gelatoEncounter.CaptureOrdinary()!.Hazards.Single().Shape.Distance(oldStopWorld) > .9f,
            "U49 replay retains cover sampled for the current caster position");
        gelatoEncounter.Update(GelatoFrame(late.AddMilliseconds(20), moved with { Cast = null },
            new EncounterCastCancelled(8, 32452)));
        Check(gelatoEncounter.CaptureOrdinary() == null, "U49 cancelled explosion releases the hazard");

        // U48 06:51:42.54. No cover was observed. The second case supplies a
        // synthetic verified stop on this layout, not a claim about the live wall.
        {
            var start48 = new Vector2(386.875f, -392.40366f);
            var mob48 = gelato with { Position = new(386.67883f, .14691257f, -396.71936f) };
            var frame48 = GelatoFrame(explosionAt, mob48, explosion) with
                { Actors = [player with { Position = new(start48.X, 0, start48.Y) }, mob48] };
            var context48 = new EncounterContext();
            context48.Update(frame48);
            var snap48 = context48.CaptureOrdinary()! with { UsesDutyTerrain = true };
            var req48 = new NavigationRequest(explosionAt, start48, start48, 60, 6, terrain, snap48)
                { Observation = new(start48, Vector2.Zero, explosionAt, NavigationMotion.Instant) };
            Check(new EurekaFloorEscape().Plan(req48, default) == null, "U48 cannot claim 60m escape in 7s from 4.35m at speed 6");
            var fakeStop = new WPos(386.875f, -380.40366f);
            var sample = new EurekaWallCover(8, 32452, [fakeStop]) { CasterPosition = mob48.Position };
            var behindWall = new EncounterContext();
            behindWall.Update(frame48 with { EurekaWallCover = [sample] });
            var protected48 = behindWall.CaptureOrdinary()! with { UsesDutyTerrain = true };
            var escape48 = new EurekaFloorEscape().Plan(req48 with { Encounter = protected48 }, default);
            Check(escape48 is { PredictedHits: 0 } && escape48.Points[^2].Seconds < 6.7 &&
                Vector2.Distance(escape48.Points[^1].Position, new(fakeStop.X, fakeStop.Z)) < .05f,
                "U48 validates a reachable stop beyond the old 8m scan");
        }

        // Captured U75 position and map. The wall evidence is synthetic.
        {
            var feet75 = new Vector2(-222.125f, 417.625f);
            var winter = Start(33194, 5);
            var kargas = mob with { OID = 15947, NameID = 12209,
                Position = new(-220.38611f, .23593685f, 422.17126f), Cast = winter.Cast };
            var key75 = new FloorMapKey(3, 8, 1106, 0);
            var map75 = FloorMap.Get(key75, 75) ?? throw new Exception("Missing U75 replay map");
            var nav75 = new NavBitmap(map75, key75, new ushort[25]);
            var stop75 = Enumerable.Range(0, 32).Select(i => feet75 + 11f * new Vector2(MathF.Cos(i*.2f), MathF.Sin(i*.2f)))
                .First(p => NavigationGrid.CanStopAt(nav75, new(p.X, 0, p.Y)) &&
                    nav75.CanTraverse(new(feet75.X, 0, feet75.Y), new(p.X, 0, p.Y)));
            var sample75 = new EurekaWallCover(8, 33194, [new(stop75.X, stop75.Y)]) { CasterPosition = kargas.Position };
            EncounterPlanningSnapshot WinterScene(EurekaWallCover sample)
            {
                var encounter = new EncounterContext();
                encounter.Update(Frame(at, kargas, winter) with { EurekaWallCover = [sample],
                    Actors = [player with { Position = new(feet75.X, 0, feet75.Y) }, kargas] });
                return encounter.CaptureOrdinary()! with { UsesDutyTerrain = true };
            }
            var scene = WinterScene(sample75);
            Check(EurekaFloorEscape.ExposedToWinter(scene, feet75, at) &&
                !EurekaFloorEscape.ExposedToWinter(scene, stop75, at) &&
                !EurekaFloorEscape.ExposedToWinter(scene, feet75, at.AddSeconds(7)), "U75 cast hold only while exposed");
            var stale = WinterScene(sample75 with { CasterPosition = default });
            Check(EurekaFloorEscape.ExposedToWinter(stale, stop75, at), "U75 ignores stale cover");
            var req75 = new NavigationRequest(at, feet75, feet75, 80, 6, nav75, scene)
                { Observation = new(feet75, Vector2.Zero, at, NavigationMotion.Instant) };
            var escape75 = new EurekaFloorEscape().Plan(req75, default);
            Check(escape75 is { PredictedHits: 0 } && Vector2.Distance(escape75.Points[^1].Position, stop75) < .05f,
                "U75 reaches verified cover beyond 8m before winter impact");
            Check(new EurekaFloorEscape().Plan(req75 with { Encounter = stale }, default) == null,
                "U75 cannot reach 40m at normal speed without cover");
        }

        // U81 22:07 replay, seen 1.85s into a 9.7s client cast.
        var washFeet = new Vector3(300.62503f, 0, -217.375f);
        var washedAt = at.AddSeconds(1.854);
        var hundredEyed = Actor(8, 15958) with { NameID = 12212, Position = new(301.38086f, .234f, -214.12988f) };
        var washSpell = Start(32732, 9.7f).Cast with { ElapsedTime = 1.854f, Location = washFeet, TargetId = 1 };
        var washActor = hundredEyed with { Cast = washSpell };
        EncounterWorldFrame WashFrame(DateTime time, MechanicActorSnapshot actor, params MechanicFeedEvent[] events) =>
            Frame(time, actor, events) with { Territory = 1107, ContentFinderConditionId = 905,
                Actors = [player with { Position = washFeet }, actor] };
        var washContext = new EncounterContext();
        washContext.Update(WashFrame(at, hundredEyed with { InCombat = false }));
        Check(washContext.CaptureOrdinary() == null, "idle Hundred-Eyed without a cast creates no danger");
        washContext.Update(WashFrame(washedAt, washActor) with
            { EurekaWallCover = [new(8, 32732, [new(washFeet.X, washFeet.Z)])] });
        var washSnapshot = washContext.CaptureOrdinary() ?? throw new Exception("engaged Wash hazard missing");
        var washDanger = washSnapshot.Hazards.Single();
        var washPoint = new Vector2(washFeet.X, washFeet.Z);
        Check(washDanger is { ActionId: 32732, Shape: SDCircle { Radius: 40.75f } washCircle } &&
            washCircle.Center == new WPos(hundredEyed.Position.X, hundredEyed.Position.Z) &&
            washCircle.Contains(new(washFeet.X, washFeet.Z)),
            "Wash is a 40.75m circle centered on the caster and ignores wall-cover hints");
        Check(EurekaFloorEscape.ShouldOwnMovement(washSnapshot, washPoint, washedAt, active: false),
            "engaged Wash overrides ordinary attack positioning");
        var washMapKey = new FloorMapKey(3, 9, 1107, 1);
        var washMap = FloorMap.Get(washMapKey, 81) ?? throw new Exception("Missing U81 replay map");
        ushort[] washDoors = [0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,200,12,46,20,0,0,0,1,0];
        var washTerrain = new NavBitmap(washMap, washMapKey, washDoors);
        var washRequest = new NavigationRequest(washedAt, washPoint, new(hundredEyed.Position.X, hundredEyed.Position.Z),
            3, 6, washTerrain, washSnapshot) { Observation = new(washPoint, Vector2.Zero, washedAt, NavigationMotion.Instant) };
        var washRoute = new EurekaFloorEscape().Plan(washRequest, default)
            ?? throw new Exception("U81 replay has no validated route out of Wash at normal movement speed");
        var washStop = washRoute.Points[^1].Position;
        Check(washDanger.Shape.Distance(new(washStop.X, washStop.Y)) >= .35f &&
            washRoute.Points[^2].Seconds < (washDanger.Activation - washedAt).TotalSeconds,
            "U81 replay reaches safety before impact with its captured door layout");
        Console.WriteLine($"U81 Wash replay: reaches safety after {washRoute.Points[^2].Seconds:F2}s with {(washDanger.Activation - washedAt).TotalSeconds:F2}s remaining");
        washContext.Update(WashFrame(washedAt.AddMilliseconds(100), washActor with
            { Position = hundredEyed.Position + new Vector3(1, 0, 0) }));
        var shiftedWash = washContext.CaptureOrdinary()!.Hazards.Single();
        Check(shiftedWash.Activation == washDanger.Activation &&
            shiftedWash.Shape is SDCircle movedWash && MathF.Abs(movedWash.Center.X - hundredEyed.Position.X - 1) < .01f,
            "caster movement updates Wash origin without resetting its timing");
        washContext.Update(WashFrame(washedAt.AddSeconds(1.4), hundredEyed with { IsDead = true, CurHp = 0 }));
        Check(washContext.CaptureOrdinary() == null, "killing the caster cancels Wash and releases avoidance");
        washContext = new();
        washContext.Update(WashFrame(at, hundredEyed with { InCombat = false },
            new EncounterCastStarted(8, washSpell with { ElapsedTime = 0 })));
        Check(washContext.CaptureOrdinary()?.Hazards is [{ ActionId: 32732 }],
            "real Wash cast start is usable before the combat flag catches up");
        washContext.Update(WashFrame(at.AddSeconds(10), hundredEyed, Effect(32732)));
        Check(washContext.CaptureOrdinary() == null, "completed Wash releases avoidance");
        Check(EurekaIdleCastPolicy.NeedsEmergencyPull(3, 1106, 77, 15954, 12203, false, 32680, 1.7f, 10, 2, 6),
            "unreachable out-of-combat thump requests emergency engagement");
        Check(!EurekaIdleCastPolicy.NeedsEmergencyPull(3, 1106, 77, 15954, 12203, true, 32680, 1.7f, 10, 2, 6),
            "engaged Bigfoot never triggers emergency pull");
        Check(!EurekaIdleCastPolicy.NeedsEmergencyPull(3, 1106, 77, 15954, 12203, false, 32680, 1.7f, 51, 2, 6),
            "reachable exit preserves normal avoidance");
        Check(!EurekaIdleCastPolicy.NeedsEmergencyPull(2, 1106, 77, 15954, 12203, false, 32680, 1.7f, 10, 2, 6) &&
            !EurekaIdleCastPolicy.NeedsEmergencyPull(3, 1106, 80, 15954, 12203, false, 32680, 1.7f, 10, 2, 6),
            "emergency engagement is dungeon and floor isolated");
        Check(!EurekaIdleCastPolicy.MatchesMonster(1107, 15958, 12212) &&
            EurekaIdleCastPolicy.Recognize(1107, 15958, 12212, 32732, .5f) == null &&
            !EurekaIdleCastPolicy.NeedsEmergencyPull(3, 1107, 83, 15958, 12212, false, 32732, .7f, 3, .5f, 6),
            "Wash is not part of the idle cast and emergency pull policy");
        foreach (var (name, action, floor, otherFloor) in new (uint, uint, int, int)[]
        {
            (12227, 32931, 95, 94), // Fitter: Unholy
            (12230, 32937, 93, 96), // Zaghnal: Beastly Roar
        })
        {
            var idle = wolverine with { NameID = name, InCombat = false };
            EncounterWorldFrame DeepFrame(DateTime time, MechanicActorSnapshot actor, params MechanicFeedEvent[] events) =>
                Frame(time, actor, events) with { Territory = 1108, ContentFinderConditionId = 906 };
            var deep = new EncounterContext();
            deep.Update(DeepFrame(at, idle, Start(action)));
            var danger = deep.CaptureOrdinary()?.Hazards.Single();
            Check(danger is { Shape: SDCircle { Radius: 30 } } && danger.Value.ActionId == action,
                $"out-of-combat action {action} registers its self-centered 30m AOE");
            deep.Update(DeepFrame(at.AddSeconds(.2), idle with { InCombat = true }));
            Check(deep.CaptureOrdinary() == null, $"engagement retires out-of-combat action {action}");
            deep = new EncounterContext();
            deep.Update(DeepFrame(at, idle with { InCombat = true }, Start(action)));
            Check(deep.CaptureOrdinary() == null, $"stale {action} cast start cannot create an engaged hazard");
            deep = new EncounterContext();
            deep.Update(DeepFrame(at, idle, Start(action)));
            deep.Update(DeepFrame(at.AddSeconds(.2), idle, new EncounterCastCancelled(8, action)));
            Check(deep.CaptureOrdinary() == null, $"cast cancel clears action {action} even before engagement is observed");
            bool NeedsPull(int onFloor, uint seenAction, bool engaged = false, float distance = 10, float remaining = .9f) =>
                EurekaIdleCastPolicy.NeedsEmergencyPull(3, 1108, onFloor, idle.OID, name,
                    engaged, seenAction, remaining, distance, idle.HitboxRadius, 6);
            Check(NeedsPull(floor, action), $"late {action} requests emergency attack on its floor");
            Check(!NeedsPull(floor, action, distance: 29) && !NeedsPull(floor, action, remaining: 5),
                $"reachable exits for {action} preserve ordinary avoidance");
            Check(!NeedsPull(floor, action, engaged: true) && !NeedsPull(otherFloor, action) &&
                !NeedsPull(floor, action == 32931 ? 32937u : 32931u) && !NeedsPull(99, action) &&
                !NeedsPull(floor, 32895) && !NeedsPull(floor, 32896),
                $"{action} cannot trigger on the wrong actor, floor, combat state, or its regular actions");
        }
        var paw75 = new EncounterContext();
        paw75.Update(Frame(at, wolverine, Start(33193)) with { Territory = 1106, ContentFinderConditionId = 904 });
        var pawHits = paw75.CaptureOrdinary()!.Hazards;
        Check(pawHits.Any(h => h.ActionId == 33193 && h.Shape is EurekaSweep) &&
            pawHits.Any(h => h.ActionId == 32654 && h.Predicted), "U75 rear escape retains predicted followup");
        var tail76 = new EncounterContext();
        tail76.Update(Frame(at, wolverine with { OID = 15953, NameID = 12207 }, Start(32656)) with
            { Territory = 1106, ContentFinderConditionId = 904 });
        Check(tail76.CaptureOrdinary()!.Hazards.Any(h => h.ActionId == 32656 && h.Shape is SDCircle { Radius: 9 }),
            "U76 tail overrides client radius");
        var earth61 = new EncounterContext();
        earth61.Update(Frame(at, wolverine with { InCombat = true, OID = 15939, NameID = 12191 }, Start(32971)) with
            { Territory = 1105, ContentFinderConditionId = 903 });
        var zone61 = earth61.CaptureOrdinary()!.Hazards.Single(h => h.ActionId == 32971).Shape;
        Check(zone61.Contains(new(12.99f,0)) && !zone61.Contains(new(13.01f,0)), "U61 Earth radius override");
        foreach (var (action, radius, angle) in new (uint, float, float)[] { (32893, 12, 60), (32880, 20, 135), (32923, 30, 60) })
        {
            var deep = new EncounterContext();
            deep.Update(Frame(at, wolverine with { InCombat = true }, Start(action)) with
                { Territory = 1108, ContentFinderConditionId = 906 });
            var shape = deep.CaptureOrdinary()!.Hazards.Single(h => h.ActionId == action).Shape;
            WPos Point(float degrees, float r) => new WPos(0, 0) + r * degrees.Degrees().ToDirection();
            Check(shape.Contains(Point(angle - 1, radius - .1f)) && !shape.Contains(Point(angle + 1, radius - .1f)) &&
                !shape.Contains(Point(0, radius + .1f)), $"U91-98 cone {action} matches its client omen");
        }
        // 2026-12-13 00:05:29 +08. Use the first observation, not the final death position.
        var pulseTime = new DateTime(2026, 12, 12, 16, 5, 29, 108, DateTimeKind.Utc);
        var pulseStart = new Vector3(-416.68823f, 2.2972019f, 300.5697f);
        var gamma = Actor(8, 15972) with { NameID = 12224, Position = new(-417.65472f, 2.37631f, 300.9536f) };
        var pulse = Start(32877, 3.6785977f);
        var pulseCtx = new EncounterContext();
        pulseCtx.Update(new(pulseTime, 1108, 906, 1, 0, [], [], [player with { Position = pulseStart }, gamma])
            { Events = [pulse with { Cast = pulse.Cast with { Location = gamma.Position } }] });
        var pulseSnapshot = pulseCtx.CaptureOrdinary() ?? throw new Exception("U91 Repelling Cannons missing");
        var pulseDanger = pulseSnapshot.Hazards.Single();
        Check(pulseDanger is { ActionId: 32877, Shape: SDCircle { Radius: 10 } } &&
            pulseDanger.Shape.Contains(new(-420.72305f, 302.88123f)), "U91 fatal point inside pulse");
        var pulseKey = new FloorMapKey(3, 10, 1108, 0);
        var pulseMap = FloorMap.Get(pulseKey, 91) ?? throw new Exception("U91 A missing");
        var pulseNav = new NavBitmap(pulseMap, pulseKey, [0,0,0,0,0,0,0,0,0,0,136,198,0,0,0,24,39,0,0,0,0,1,0,0,0]);
        var feet91 = new Vector2(pulseStart.X, pulseStart.Z);
        var pulseRequest = new NavigationRequest(pulseTime, feet91, feet91, 60, 6, pulseNav, pulseSnapshot)
            { Observation = new(feet91, Vector2.Zero, pulseTime, NavigationMotion.Instant), PlayerId = 1 };
        var pulseRoute = new EurekaFloorEscape().Plan(pulseRequest, default)
            ?? throw new Exception("U91 A cannot leave pulse at normal speed");
        var stop91 = pulseRoute.Points[^1].Position;
        Check(pulseRoute.PredictedHits == 0 && pulseRoute.Points[^2].Seconds < 3.9786 &&
            pulseRoute.Points[^2].Position == stop91 && pulseRoute.Points[^1].Seconds >= 3.9786 &&
            pulseDanger.Shape.Distance(new(stop91.X, stop91.Y)) >= .35f, "U91 reach and hold safe ground");
        Console.WriteLine($"U91 A Repelling Cannons: {pulseRoute.Points[^2].Seconds:F2}s of 3.98s, stop {stop91}, distance {Vector2.Distance(stop91, new(gamma.Position.X, gamma.Position.Z)):F2}m");
        EncounterWorldFrame FinalFrame(double seconds, MechanicActorSnapshot npc, params MechanicFeedEvent[] events) =>
            Frame(at.AddSeconds(seconds), npc, events) with { Territory = 1108, ContentFinderConditionId = 906 };
        var pulseHandoff = new EncounterContext();
        pulseHandoff.Update(FinalFrame(0, gamma with { Cast = pulse.Cast }, pulse));
        pulseHandoff.Update(FinalFrame(3.9, gamma));
        Check(pulseHandoff.CaptureOrdinary()?.Hazards is [{ ActionId: 32877 }], "pulse survives cast bar disappearing before damage");
        pulseHandoff.Update(FinalFrame(4, gamma, Effect(32877)));
        Check(pulseHandoff.CaptureOrdinary() == null, "pulse stops on damage");
        pulseHandoff.Update(FinalFrame(5, gamma, pulse));
        pulseHandoff.Update(FinalFrame(5.2, gamma, new EncounterCastCancelled(8, 32877)));
        Check(pulseHandoff.CaptureOrdinary() == null, "real pulse cancellation retires avoidance");
        foreach (var (name, action, radius) in new (uint, uint, float)[] {
            (12227, 32895, 25), (12232, 32899, 6), (12230, 32888, 10), (12235, 32928, 5) })
        {
            var ground = new EncounterContext();
            var start = Start(action);
            ground.Update(FinalFrame(0, wolverine with { NameID = name },
                start with { Cast = start.Cast with { TargetId = 0, Location = new(29, 0, 3) } }));
            var hit = ground.CaptureOrdinary()!.Hazards.Single();
            Check(hit.Shape is SDCircle c && c.Radius == radius && c.Center == new WPos(29, 3) &&
                !c.Contains(new(0, 0)), $"U91 ground action {action} uses its locked location");
        }
        foreach (var (name, action, length, halfAngle) in new (uint, uint, float, float)[] {
            (12229, 32884, 50, 60), (12231, 33200, 40, 90), (12234, 32921, 35, 30), (12228, 32913, 40, 30) })
        {
            var fan = new EncounterContext();
            fan.Update(FinalFrame(0, wolverine with { NameID = name }, Start(action)));
            var shape = fan.CaptureOrdinary()!.Hazards.Single().Shape;
            WPos Point(float angle) => new WPos(0, 0) + (length - .1f) * angle.Degrees().ToDirection();
            Check(shape.Contains(Point(halfAngle - 1)) && !shape.Contains(Point(halfAngle + 1)) &&
                !shape.Contains(new(0, length + .1f)), $"U91 cone {action} length and angle");
        }
        foreach (var (name, action, width) in new (uint, uint, float)[] { (12223, 32873, 2.5f), (12232, 32900, 2) })
        {
            var line = new EncounterContext();
            line.Update(FinalFrame(0, wolverine with { NameID = name }, Start(action)));
            var rect = line.CaptureOrdinary()!.Hazards.Single().Shape;
            Check(rect.Contains(new(width - .1f, 39.9f)) && !rect.Contains(new(width + .1f, 39.9f)) &&
                !rect.Contains(new(0, 40.1f)), $"U91 line {action} uses full range and half width");
        }
        var durga = wolverine with { NameID = 12235 };
        var combo = new EncounterContext();
        combo.Update(FinalFrame(0, durga, Effect(32925) with { MainTargetId = 7 }));
        Check(combo.CaptureOrdinary() == null, "other targets do not seed a local bomb");
        combo.Update(FinalFrame(.1, durga, Effect(32925) with { LocalPosition = new(8, 1) }));
        Check(combo.CaptureOrdinary()?.Hazards is [{ ActionId: 32928, Predicted: true, Shape: SDCircle predicted }] &&
            predicted.Center == new WPos(8, 1), "local Brainjack seeds a fixed bomb forecast");
        var realBomb = Start(32928);
        combo.Update(FinalFrame(.5, durga, realBomb with { Cast = realBomb.Cast with { Location = new(10, 0, 4) } }));
        Check(combo.CaptureOrdinary()?.Hazards is [{ ActionId: 32928, Predicted: false, Shape: SDCircle actual }] &&
            actual.Center == new WPos(10, 4), "actual bomb replaces prediction even before sampled cast appears");
        combo.Update(FinalFrame(5.6, durga, Effect(32928)));
        Check(combo.CaptureOrdinary() == null, "no phantom bomb after resolution");
        var deadDrone = new EncounterContext();
        deadDrone.Update(Frame(at, wolverine with { NameID = 12223, IsDead = true }, Start(32874)) with
            { Territory = 1108, ContentFinderConditionId = 906 });
        Check(deadDrone.CaptureOrdinary()?.Hazards is [{ ActionId: 32874, Kind: EncounterHazardKind.Persistent }],
            "Orthodrone explosion is retained after death");
        var foreign = new EncounterContext(); foreign.Update(Frame(at, wolverine, Start(33194)) with { Territory = 1032, ContentFinderConditionId = 1032 });
        Check(foreign.CaptureOrdinary()?.Hazards.Length is null or 0, "Orthos overrides do not leak to other dungeons");
        return checks;
    }
}
