using System.Numerics;
using System.Reflection;
using DeepDungeon.Fsd.Core.EurekaOrthos;
using DeepDungeon.Fsd.Dalamud;
using DeepDungeon.Fsd.Dalamud.Runtime;
using DeepDungeon.Fsd.Dalamud.Runtime.Scenarios;
using DeepDungeon.MechanicGeometry;
using MasterPlayer.MechanicRuntime;

internal static class EurekaMissingMapMechanicChecks
{
    internal static int Run()
    {
        int checks = 0;
        void Check(bool ok, string why) { checks++; if (!ok) throw new Exception(why); }
        var now = new DateTime(2026, 12, 7, 3, 0, 0, DateTimeKind.Utc);
        for (int floor = 1; floor <= 100; floor++)
        {
            var f = new EurekaMechanicAssistanceFacts(3, (uint)(1099 + (floor - 1) / 10), floor);
            bool normal = floor % 10 != 0 && floor != 99;
            Check(EurekaMechanicAssistancePolicy.Allows(f) == normal, "missing-map assistance belongs only to ordinary U floors");
            foreach (var invalid in new[] { f with { Enabled = false }, f with { InDuty = false }, f with { Ready = false },
                f with { Alive = false }, f with { Transitioning = true }, f with { Cancelled = true },
                f with { Failed = true }, f with { Complete = true }, f with { Territory = f.Territory + 1 } })
                Check(!EurekaMechanicAssistancePolicy.Allows(invalid), "lifecycle failure revokes missing-map assistance");
            foreach (uint other in new uint[] { 0, 1, 2, 4 })
                Check(!EurekaMechanicAssistancePolicy.Allows(f with { Dungeon = other }), "other dungeons cannot acquire local assistance");
        }

        EurekaObservedTerrain Build(Probe p)
        {
            var builder = new EurekaObservedTerrain.Builder(Vector3.Zero, now, p);
            EurekaObservedTerrain? t = null;
            for (int i = 0; i < 200 && t == null; i++) t = builder.Advance(200, 1000);
            return t ?? throw new Exception("Local observation did not complete within bounded work");
        }
        var boundedProbe = new Probe();
        var bounded = new EurekaObservedTerrain.Builder(Vector3.Zero, now, boundedProbe);
        Check(bounded.Advance(1, 1000) == null && boundedProbe.Queries == 1, "native sampling respects per-update operation cap");
        var p = new Probe(); var terrain = Build(p);
        Check(terrain.CanStand(Vector3.Zero) && !terrain.CanStand(new(30, 0, 0)), "observed terrain has finite coverage");
        Check(terrain.Fresh(now, Vector3.Zero) && terrain.Fresh(now.AddSeconds(11.9), Vector3.Zero) &&
            !terrain.Fresh(now.AddSeconds(12), Vector3.Zero) && !terrain.Fresh(now.AddTicks(-1), Vector3.Zero),
            "same-floor collision observation remains usable during refresh, then expires");
        Check(terrain.CanTraverse(Vector3.Zero, new(5, 0, 5)), "validated ground connectors form usable local terrain");
        var unknown = Build(new Probe(unknown: true));
        Check(!unknown.CanStand(Vector3.Zero) && !unknown.CanTraverse(Vector3.Zero, new(1, 0, 0)), "unknown collision never becomes walkable");
        var cut = Build(new Probe(blockEdges: true));
        Check(cut.CanStand(Vector3.Zero) && !cut.CanTraverse(Vector3.Zero, new(1, 0, 0)), "free cell endpoints do not prove a connecting route");
        var wall = Build(new Probe(wall: true));
        Check(!wall.CanTraverse(new(-2, 0, 0), new(4, 0, 0)), "local terrain cannot smooth a route through a wall");

        var snapshot = new EncounterPlanningSnapshot(1102, 0, 0, now, default, 0, false, false,
            default, new ArenaBoundsSquare(30), [new(new SDCircle(default, 3), now.AddSeconds(3), EncounterHazardKind.Impact)], [], [], [])
            { UsesDutyTerrain = true };
        var observation = new NavigationObservation(Vector2.Zero, Vector2.Zero, now, NavigationMotion.Instant);
        var q = new NavigationRequest(now, Vector2.Zero, Vector2.Zero, .5f, 6, terrain, snapshot)
            { PlayerId = 1, Observation = observation, IntervalBudget = new(50000, TimeSpan.FromSeconds(3)) };
        p.Throw = true; // Prove the planning worker only reads detached terrain.
        var planner = new NavigationPlanner();
        var route = planner.Plan(q, default);
        Check(route.Kind == EncounterRouteKind.Ready && route.PredictedHits == 0 &&
            route.Points.Any(point => point.Position.Length() > 3), "actual timed planner dodges without an exploration bitmap");
        Check(route.Points.Zip(route.Points.Skip(1)).All(pair => terrain.CanTraverse(
            new(pair.First.Position.X, 0, pair.First.Position.Y), new(pair.Second.Position.X, 0, pair.Second.Position.Y))),
            "every planned leg stays within collision-observed terrain");
        route = new NavigationPlanner().Plan(q with { Map = wall }, default);
        Check(route.Kind == EncounterRouteKind.Ready && route.PredictedHits == 0 && route.Points.All(point => point.Position.X < 1.5f),
            "avoidance respects an observed wall while escaping the hazard");
        route = new NavigationPlanner().Plan(q with { Map = unknown }, default);
        Check(route.Kind == EncounterRouteKind.NoRoute, "no terrain proof means no automatic walking route");
        route = new NavigationPlanner().Plan(q with { Map = null }, default);
        Check(route.Kind == EncounterRouteKind.NoRoute && route.Reason == "terrain-unavailable", "missing map cannot become fictitious open arena");
        route = new NavigationPlanner().Plan(q with { Encounter = snapshot with { Hazards = [] } }, default);
        Check(route.Points.All(point => point.Position.LengthSquared() < 1e-5), "no hazard means no exploration or chase movement");
        route = new NavigationPlanner().Plan(q with { Observation = observation with { MovementLocked = true } }, default);
        Check(route.AllowCorrection == false && route.Points.All(point => point.Position == Vector2.Zero), "native movement restrictions stay effective");

        // Reconstruct the U91 corridor with the same relative start and caster.
        // This is a synthetic local collision probe, separate from the captured map replay.
        var corridor = Build(new Probe(corridor: true));
        var pulse = new EncounterHazard(new SDCircle(new(-.96649f, .3839f), 10),
            now.AddSeconds(3.9786), EncounterHazardKind.Impact, 8) { ActionId = 32877 };
        var localPulse = q with { Map = corridor, GoalRadius = 60,
            Encounter = snapshot with { Territory = 1108, Hazards = [pulse] } };
        var localEscape = new EurekaFloorEscape();
        var escape = localEscape.Plan(localPulse, default) ?? throw new Exception("U91 narrow-corridor exit missing");
        var stop = escape.Points[^1].Position;
        Check(escape.PredictedHits == 0 && stop.X > 9 && pulse.Shape.Distance(new(stop.X, stop.Y)) > .35f &&
            escape.Points[^2].Seconds < 3.9786 && escape.Points[^2].Position == stop,
            "U91 local corridor reaches beyond the old 9m window and holds");
        var nextTime = now.AddSeconds(.25);
        var moving = new Vector2(1.5f, 0);
        Check(localEscape.Plan(localPulse with { Position = moving, Now = nextTime, Continuation = escape,
            Observation = new(moving, new(6, 0), nextTime, NavigationMotion.Instant) }, default)?.Points[^1].Position == stop,
            "U91 local repath preserves the same safe exit");
        Check(localEscape.Plan(localPulse with { Map = cut }, default) == null,
            "U91 local exit never traverses unverified edges");
        Console.WriteLine($"U91 simulated local corridor: safe at {escape.Points[^2].Seconds:F2}s, stop {stop}");
        var inward = escape with { PredictedHits = 1,
            Points = [new(moving, 0), new(Vector2.Zero, .25)] };
        Check(EurekaFloorEscape.RejectPulseFallback(localPulse.Encounter, inward, moving) &&
            !EurekaFloorEscape.RejectPulseFallback(localPulse.Encounter, inward with { PredictedHits = 0 }, moving) &&
            !EurekaFloorEscape.RejectPulseFallback(localPulse.Encounter, escape with { PredictedHits = 1 }, moving) &&
            !EurekaFloorEscape.RejectPulseFallback(snapshot, inward, moving), "reject only unsafe local pulse reversals");
        var hints = EncounterHintState.Empty with { ForbiddenDirections = [(new Angle(0), new Angle(MathF.PI / 4), now.AddSeconds(1))] };
        var holy = new EncounterHazard(new SDCircle(new(0,13.1f),30),now.AddSeconds(4),
            EncounterHazardKind.Impact,2) { ActionId=32931 };
        var dual = snapshot with { Territory=1108, BossOID=0, Hazards=[holy], EurekaFitterFinish=now.AddSeconds(1),
            Hints=hints with { LockedFacing=new Angle(MathF.PI), FacingExpire=now.AddSeconds(1) } };
        Check(EurekaGazePolicy.OutwardStep(dual,now,Vector3.Zero,0) is { Y: < -.99f },
            "U97 face away and retreat from the other fitter at 13m");
        Check(EurekaGazePolicy.OutwardStep(dual with { Hazards=[holy with { Shape=new SDCircle(new(0,-13),30) }] },
            now,Vector3.Zero,0)==null && EurekaGazePolicy.OutwardStep(dual,now.AddSeconds(2),Vector3.Zero,0)==null,
            "U97 skip conflicting or expired gaze shortcut");
        float? facing = EurekaGazePolicy.Heading(hints, now, 0);
        Check(facing.HasValue && Math.Abs(facing.Value) > MathF.PI / 4 + .1f, "gaze-only assistance chooses a safe heading without terrain");
        Check(EurekaGazePolicy.Heading(hints, now, MathF.PI) == MathF.PI, "safe facing is retained instead of spinning");
        Check(EurekaGazePolicy.Heading(hints, now.AddSeconds(-3), 0) == null &&
            EurekaGazePolicy.Heading(hints, now.AddSeconds(2), 0) == null, "gaze assistance is bounded to the real cast window");
        var allDirections = hints with { ForbiddenDirections = Enumerable.Range(0, 4)
            .Select(i => (new Angle(i * MathF.PI / 2), new Angle(MathF.PI / 3), now)).ToArray() };
        Check(EurekaGazePolicy.Heading(allDirections, now, 0) == null, "no safe facing is not replaced with a guessed direction");

        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var held = typeof(FarmingScenario).GetMethod("UpdateHeldExtensionControllers", flags)!;
        Check(EurekaStartupChecks.Calls(held).Any(m => m.Name == "UpdateHeldControllers"), "actual held path dispatches module mechanic assistance");
        var host = typeof(RunHost).GetMethod("UpdateFsdMode", flags)!;
        var calls = EurekaStartupChecks.Calls(host).Select(m => m.Name).ToArray();
        Check(Array.IndexOf(calls, "CancelActiveMovement") < Array.IndexOf(calls, "UpdateHeldExtensionControllers") &&
            calls.Contains("UpdateHeldExtensionControllers"), "ordinary navigation releases ownership before mechanic-only navigation");
        return checks;
    }

    private sealed class Probe(bool unknown = false, bool blockEdges = false, bool wall = false, bool corridor = false) : IEurekaTerrainProbe
    {
        internal int Queries;
        internal bool Throw;
        public bool TryStand(Vector3 seed, out Vector3 ground)
        {
            if (Throw) throw new Exception("Planning worker invoked native stand probe");
            Queries++; ground = seed;
            return !unknown && (!corridor || Math.Abs(seed.Z) <= 2) && (!wall || seed.X < 1.5f || seed.X > 2.5f);
        }
        public bool CanTraverse(Vector3 a, Vector3 b)
        {
            if (Throw) throw new Exception("Planning worker invoked native connector probe");
            Queries++;
            return !unknown && !blockEdges && (!wall || a.X < 1.5f && b.X < 1.5f || a.X > 2.5f && b.X > 2.5f);
        }
    }
}
