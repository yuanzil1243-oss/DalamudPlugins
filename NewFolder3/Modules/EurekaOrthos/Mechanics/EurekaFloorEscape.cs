using System.Threading;
using DeepDungeon.MechanicGeometry;

namespace MasterPlayer.MechanicRuntime;

/// <summary>Find a reachable stop for ordinary Orthos casts, independent of the attack goal.</summary>
public sealed class EurekaFloorEscape
{
    internal const string Reason = "u-floor-cast-escape";
    // A verified short leg may replace a stationary hold. The regular timed solver
    // still validates the route. Never treat a wall-cover sample as a walkable safe area.
    public static bool CanAdvance(EncounterPlanningSnapshot? snap, INavigationGrid? grid,
        Vector2 feet, Vector2 goal, DateTime now)
    {
        if (grid == null || snap is not { Territory: >=1099 and <=1108, UsesDutyTerrain:true,
                BossOID:0, BossDead:false, Displacement:null, Knockbacks.Length:0, MovingObstacles.Length:0,
                StaticObstacles.Length:0, TemporaryObstacles.Length:0, ChasingHazards.Length:0, Hazards.Length:>0,
                PositionGoal:null, PathMechanic:null } || snap.Hints is { KeepMoving:true } or
                { Mode:not EncounterMovementMode.Normal } or { Goals.Length:>0 } or { StackGoals.Length:>0 }) return false;
        var length = Vector2.Distance(feet,goal);
        if (!float.IsFinite(length) || length < .5f || length > 12) return false;
        foreach (var h in snap.Hazards)
        {
            var raw = h.Shape is EurekaCoveredAOE cover ? cover.Uncovered : h.Shape;
            if (h.ActionId is not (32381 or 32410 or 32452 or 32496 or 32874 or 32680 or 32931 or 32937)
                || h.BlocksTerrain || raw is not SDCircle circle ||
                h.ExpiresAt is { } expiry && expiry < now) return false;
            var center = new Vector2(circle.Center.X,circle.Center.Z);
            var delta = goal - feet;
            var closest = feet + delta * Math.Clamp(Vector2.Dot(center - feet, delta) / delta.LengthSquared(), 0f, 1f);
            if (EncounterHazardRules.Clearance(h with { Shape = circle },closest) < PreferredMargin) return false;
        }
        return grid.CanTraverse(ToWorld(feet),ToWorld(goal)) && NavigationGrid.CanStopAt(grid,ToWorld(goal));
    }

    // Stay off the casting channel while exposed, even when the solver returned a stationary min-hit plan.
    public static ulong ExposedToThump(EncounterPlanningSnapshot? snapshot, Vector2 feet, DateTime now)
    {
        if (snapshot is not { Territory: 1106, UsesDutyTerrain: true, BossOID: 0, BossDead: false } ||
            now - snapshot.CapturedAt > TimeSpan.FromMilliseconds(500)) return 0;
        foreach (var h in snapshot.Hazards)
            if (h is { ActionId: 32680, Kind: EncounterHazardKind.Impact } &&
                (h.ExpiresAt ?? h.Activation.AddMilliseconds(250)) >= now &&
                EncounterHazardRules.Clearance(h, feet) < StopMargin) return h.SourceId;
        return 0;
    }

    public static bool ExposedToWinter(EncounterPlanningSnapshot? snapshot, Vector2 feet, DateTime now) =>
        snapshot is { Territory: 1106, UsesDutyTerrain: true, BossOID: 0, BossDead: false } &&
        snapshot.Hazards.Any(h => h is { ActionId: 33194, Kind: EncounterHazardKind.Impact } &&
            h.Activation <= now.AddSeconds(6) && (h.ExpiresAt ?? h.Activation.AddMilliseconds(250)) >= now &&
            EncounterHazardRules.Clearance(h, feet) < StopMargin);

    private const double ArrivalReserve = .25;
    private const float PreferredMargin = 3.4f;
    private const float StopMargin = .35f;
    private readonly GridAStar.Search search = new();
    private readonly List<Vector3> path = [];

    // A drone continues casting after death. Keep the real persistent timing for validation.
    private static bool Drone(EncounterPlanningSnapshot s, EncounterHazard h) =>
        s.Territory == 1108 && h is { ActionId: 32874, Kind: EncounterHazardKind.Persistent };

    public static bool UrgentExit(EncounterPlanningSnapshot? s, Vector2 feet, DateTime now) =>
        s is { UsesDutyTerrain: true, BossOID: 0, BossDead: false, Territory: 1108 } &&
        now >= s.CapturedAt && now - s.CapturedAt <= TimeSpan.FromMilliseconds(500) &&
        s.Hazards.Any(h => (Drone(s,h) || h.ActionId == 32931) &&
            (h.ExpiresAt ?? h.Activation.AddMilliseconds(800)) >= now &&
            EncounterHazardRules.Clearance(h, feet) < 1.5f);

    // Only nearby ordinary-floor raidwides take ownership away from pursuit.
    // Once acquired, a cast keeps control until its threat has actually retired.
    public static bool ShouldOwnMovement(EncounterPlanningSnapshot snapshot, Vector2 position, DateTime now, bool active)
    {
        if (snapshot is not { UsesDutyTerrain: true, BossOID: 0, BossDead: false, Displacement: null,
                Knockbacks.Length: 0 } || snapshot.Territory is < 1099 or > 1108) return false;
        return snapshot.Hazards.Any(h => (h.Kind == EncounterHazardKind.Impact || Drone(snapshot,h)) &&
            h.Activation <= now.AddSeconds(16) && (h.ExpiresAt ?? h.Activation.AddMilliseconds(250)) >= now &&
            (active || IsKnightSwing(snapshot, h) ||
                (h.Activation >= now || Drone(snapshot,h)) && EncounterHazardRules.Clearance(h, position) < PreferredMargin));
    }

    // A ranged player already clear of the swing must not chase back to melee
    // between the end of Electromagnetism and the actual damage event.
    private static bool IsKnightSwing(EncounterPlanningSnapshot snapshot, EncounterHazard h) =>
        snapshot.Territory == 1101 && h.ActionId == EurekaKnightFollowup.SteelAction;

    public static bool HoldOutsideSwing(EncounterPlanningSnapshot snapshot, Vector2 feet) =>
        snapshot is { Territory: 1101, Hazards.Length: > 0, PositionGoal: null, PathMechanic: null,
            MovingObstacles.Length: 0, ChasingHazards.Length: 0, TemporaryObstacles.Length: 0 } &&
        snapshot.Hints is not ({ KeepMoving: true } or { Mode: not EncounterMovementMode.Normal }
            or { Goals.Length: > 0 } or { StackGoals.Length: > 0 }) &&
        snapshot.Hazards.All(h => IsKnightSwing(snapshot,h) && EncounterHazardRules.Clearance(h,feet) >= 1f);

    // Reject a lethal reversal only for a single thump. Allow bends to verified cover,
    // multi-hazard tradeoffs and any validated zero-hit route.
    public static bool ThumpBacktrack(EncounterPlanningSnapshot? s, EncounterRoute route, Vector2 feet)
    {
        if (route.PredictedHits <= 0 || s is not { Territory: 1106, UsesDutyTerrain: true, BossOID: 0,
            Hazards: [{ ActionId: 32680 } h] } || EncounterHazardRules.Clearance(h, feet) >= StopMargin) return false;
        var raw = h.Shape is EurekaCoveredAOE cover ? cover.Uncovered : h.Shape;
        if (raw is not SDCircle disk || route.Points.Any(p => EncounterHazardRules.Clearance(h, p.Position) >= StopMargin))
            return false;
        var center = new Vector2(disk.Center.X, disk.Center.Z);
        float current = Vector2.Distance(feet, center);
        foreach (var pt in route.Points.Skip(1))
            if (Vector2.DistanceSquared(feet, pt.Position) > .04f)
                return Vector2.Distance(pt.Position, center) < current - .15f;
        return false;
    }

    // Do not exchange an outward escape for a still-lethal route which
    // first walks back across Gamma. A validated detour always takes priority.
    public static bool RejectPulseFallback(EncounterPlanningSnapshot? snapshot, EncounterRoute route, Vector2 feet)
    {
        if (route.PredictedHits <= 0 || snapshot is not { Territory: 1108, UsesDutyTerrain: true,
            BossOID: 0, Hazards: [{ ActionId: 32877, Shape: SDCircle circle }] }) return false;
        var center = new Vector2(circle.Center.X, circle.Center.Z);
        var current = feet - center;
        foreach (var point in route.Points.Skip(1))
        {
            var step = point.Position - feet;
            if (step.LengthSquared() <= .01f) continue;
            return Vector2.Dot(step, current) < 0;
        }
        return true;
    }

    public EncounterRoute? Plan(in NavigationRequest request, CancellationToken token)
    {
        var q = request;
        if (q.Encounter is not { UsesDutyTerrain: true, BossOID: 0, BossDead: false,
                Territory: >= 1099 and <= 1108, Hazards.Length: > 0, PositionGoal: null,
                Displacement: null, Knockbacks.Length: 0, MovingObstacles.Length: 0, ChasingHazards.Length: 0,
                StaticObstacles.Length: 0, TemporaryObstacles.Length: 0, PathMechanic: null } snapshot
            || snapshot.Hints is { KeepMoving: true } or { Mode: not EncounterMovementMode.Normal }
                or { Goals.Length: > 0 } or { StackGoals.Length: > 0 }
            || q.Region != null || q.AttackApproachTarget != 0 || q.Map is not { } terrain
            || q.Observation is not { MovementLocked: false, ForcedMovement: false, Displacement: null } observation
            || !float.IsFinite(q.Speed) || q.Speed <= 0 || EncounterHintEvaluator.Validate(snapshot) != null)
            return null;
        token.ThrowIfCancellationRequested();
        var impacts = snapshot.Hazards;
        // Only an observed drone countdown has a known pre-blast escape window.
        if (impacts.Any(h => h.BlocksTerrain || h.Kind != EncounterHazardKind.Impact &&
            (!Drone(snapshot,h) || h.Activation <= q.Now))) return null;
        var future = impacts.Where(h => h.Activation >= q.Now).ToArray();
        if (future.Length == 0) return null;
        double first = (future.Min(h => h.Activation) - q.Now).TotalSeconds;
        // A harmless earlier cast used to cut off every route to a later thump.
        // Keep all hazards in validation, including the exact position at the earlier hit.
        if (snapshot.Territory == 1106 && future.Length > 1 && future.Any(h => h.ActionId == 32680))
        {
            var exposed = future.Where(h => EncounterHazardRules.Clearance(h, q.Position) < PreferredMargin).ToArray();
            if (exposed.Length > 0) first = (exposed.Min(h => h.Activation) - q.Now).TotalSeconds;
        }
        double last = (future.Max(h => h.Activation) - q.Now).TotalSeconds;
        if (last > 16) return null;
        var old = q.Continuation is { Reason: Reason, Points.Length: >= 2 } previous ? previous : null;
        float Shortfall(Vector2 point, float margin = StopMargin) => future.Max(h =>
            Math.Max(0, margin - EncounterHazardRules.Clearance(h, point)));
        if (old == null && Shortfall(q.Position, PreferredMargin) <= 0) return null;
        var from = new Vector3(q.Position.X, 0, q.Position.Y);
        var validation = new EncounterRouteRequest(snapshot, q.Now, q.PlayerId, q.Position,
            q.Goal, q.GoalRadius, q.Speed, default) { Observation = observation, Grid = terrain, Terrain = terrain };

        EncounterRoute? Build(IEnumerable<Vector2> waypoints, int expanded)
        {
            var points = new List<EncounterRoutePoint> { new(q.Position, 0) };
            var position = q.Position;
            var seconds = 0d;
            var velocity = observation.Velocity;
            foreach (var destination in waypoints)
            {
                var length = Vector2.Distance(position, destination);
                if (length <= NavigationFollower.Arrival) continue;
                if (!terrain.CanTraverse(ToWorld(position), ToWorld(destination))) return null;
                var travel = observation.Motion.TravelSeconds(length, velocity.Length(), q.Speed);
                if (!double.IsFinite(travel) || travel <= 0) return null;
                seconds += travel;
                velocity = (destination - position) / length * q.Speed;
                points.Add(new(destination, seconds) { CommandVelocity = velocity });
                position = destination;
            }
            if (Shortfall(position) > 0 || !NavigationGrid.CanStopAt(terrain, ToWorld(position))
                || points.Count > 1 && seconds + ArrivalReserve > first) return null;
            // Stay at the stop through resolution: do not turn back to the enemy mid-cast.
            var horizon = last + .10;
            points.Add(new(position, horizon) { CommandVelocity = Vector2.Zero });
            var routePoints = points.ToArray();
            var result = EncounterCandidateValidator.Evaluate(validation, routePoints, horizon);
            return result is { GeometryValid: true, Complete: true, Violations: 0, TimingUnresolved: false }
                ? new(snapshot.EncounterId, q.Now, EncounterRouteKind.Ready, routePoints, 0,
                    result.Exposure, expanded, Reason) { AllowCorrection = false }
                : null;
        }

        // Keep the validated destination across the hazard edge until resolution.
        var claw = future.FirstOrDefault(h => h.ActionId == 33193).Shape as EurekaSweep;
        var sweep = future.FirstOrDefault(h => h.ActionId == 32893).Shape as EurekaSweep;
        var circle = future.FirstOrDefault(h => Drone(snapshot,h) ||
            snapshot.Territory == 1108 && h.ActionId == 32931 || h.ActionId is 32971 or 32656).Shape as SDCircle;
        EncounterRoute? backup = null;
        if (old != null)
        {
            bool arrived = Vector2.DistanceSquared(old.Points[^1].Position, q.Position) <=
                NavigationFollower.Arrival * NavigationFollower.Arrival;
            var remaining = old.Points.Skip(Math.Clamp(q.ContinuationIndex + 1, 1, old.Points.Length - 1))
                .Select(p => p.Position);
            backup = arrived ? Build([], 0) : Build(remaining, 0);
            // A newly overlapping impact may graze the previous destination even if still technically outside.
            // Preserve the original route as a fallback when a wider exit cannot be reached.
            if (backup != null && future.All(h => EncounterHazardRules.Clearance(h, backup.Points[^1].Position)
                >= (h.ActionId is 32971 or 32656 ? 2f : 3f))) return backup;
        }
        if (Shortfall(q.Position, PreferredMargin) <= 0 || first <= ArrivalReserve) return backup ?? Build([], 0);
        // A second roar can put a previously safe stop just inside its radius.
        // Probe short outward segments before starting a full-floor search.
        if (future.Length > 1 && future.Any(h => h.ActionId == 32937))
        {
            var worst = future.Where(h => h.ActionId == 32937)
                .OrderBy(h => EncounterHazardRules.Clearance(h, q.Position)).First();
            if (worst.Shape is SDCircle roar)
            {
                var center = new Vector2(roar.Center.X, roar.Center.Z);
                var outward = q.Position - center;
                float heading = MathF.Atan2(outward.Y, outward.X);
                foreach (float extra in new[] { 3.6f, 2f, 1.1f })
                    for (int i = 0; i <= 24; ++i)
                    {
                        token.ThrowIfCancellationRequested();
                        float angle = heading + (i % 2 == 0 ? -(i / 2) : (i + 1) / 2) * (MathF.PI / 60);
                        var candidate = center + (roar.Radius + extra) * new Vector2(MathF.Cos(angle), MathF.Sin(angle));
                        if (Shortfall(candidate, extra - .05f) <= 0 && Build([candidate], 0) is { } clear)
                            return clear;
                    }
            }
        }
        if (claw != null)
        {
            var side = new Vector2(-claw.Forward.Y, claw.Forward.X);
            foreach (float lateral in new[] { 0f, 2f, -2f, 4f, -4f })
                if (Build([claw.Center - 4.8f * claw.Forward + lateral * side], 0) is { } rear) return rear;
        }
        if (circle != null)
        {
            var center = new Vector2(circle.Center.X, circle.Center.Z);
            var radial = q.Position - center;
            float heading = MathF.Atan2(radial.Y, radial.X);
            // Leave stopping tolerance beyond the requested 15 m or 11 m. If blocked, retain the normal grid escape.
            for (int i = 0; i < 24; ++i)
            {
                float angle = heading + (i % 2 == 0 ? -(i / 2) : (i + 1) / 2) * (MathF.PI / 12);
                float reserve = snapshot.Territory == 1108 ? 1.6f : 2.6f;
                var stop = center + (circle.Radius + reserve) * new Vector2(MathF.Cos(angle), MathF.Sin(angle));
                if (Build([stop], 0) is { } safe) return safe;
            }
        }
        if (sweep != null)
        {
            var side = new Vector2(-sweep.Forward.Y, sweep.Forward.X);
            if (Vector2.Dot(q.Position - sweep.Center, side) < 0) side = -side;
            // Probe both rear flanks, then lateral exits. Build checks all simultaneous
            // impacts, travel time, traversability and the final stand point.
            foreach (float back in new[] { 2f, 1f, 0f })
                foreach (float width in new[] { 4f, 6f, 3f, 8f })
                    foreach (float sign in new[] { 1f, -1f })
                    {
                        var flank = sweep.Center - back * sweep.Forward + sign * width * side;
                        if (Build([flank], 0) is { } safe) return safe;
                    }
        }

        float range = q.Speed * (float)(first - ArrivalReserve);
        // A 1m cover disk minus the planner margin and stop margin leaves
        // only 5cm of tolerance. Test the actual sample rather than relying on
        // a grid-cell center coinciding with it. Validate every route as usual.
        bool CoverAction(uint action) => (snapshot.Territory, action) is (1103, 32452) or (1106, 33194 or 32680);
        if (future.Any(h => CoverAction(h.ActionId) && h.Shape is EurekaCoveredAOE))
        {
            if (backup != null) return backup;
            if (Shortfall(q.Position) <= 0 && Build([], 0) is { } hold) return hold;
            var candidates = new List<Vector2>();
            foreach (var danger in future)
                if (CoverAction(danger.ActionId) && danger.Shape is EurekaCoveredAOE cover)
                    foreach (var stop in cover.VerifiedStops)
                    {
                        var pt = new Vector2(stop.X, stop.Z);
                        if (Vector2.DistanceSquared(pt, q.Position) <= range * range && Shortfall(pt) <= 0 &&
                            NavigationGrid.CanStopAt(terrain, ToWorld(pt))) candidates.Add(pt);
                    }
            candidates.Sort((a,b) => Vector2.DistanceSquared(a,q.Position).CompareTo(Vector2.DistanceSquared(b,q.Position)));
            foreach (var pt in candidates)
                if (Build([pt], 0) is { } direct) return direct;
            // A valid hiding spot will often require walking around a corner.
            // Bound the detour search and reject late or obstructed connectors.
            foreach (var pt in candidates.Take(4))
            {
                var end = ToWorld(pt);
                search.Begin(terrain, from, p => Vector2.DistanceSquared(ToXZ(p), pt) <= 1 &&
                    terrain.CanTraverse(p, end), p => Vector2.Distance(ToXZ(p), pt));
                search.Step(4000, 4, token);
                if (search.Status != GridSearchStatus.Found) continue;
                search.CopyPath(path);
                if (path.Count > 1 && terrain.CanTraverse(path[^2], end)) path.RemoveAt(path.Count - 1);
                if (Build(path.Skip(1).Select(ToXZ).Append(pt), search.Expanded) is { } detour) return detour;
            }
        }
        EncounterRoute? SearchStop(float margin, bool bounded)
        {
            float Gap(Vector3 p) => Shortfall(ToXZ(p), margin);
            if (Gap(from) > range) return null;
            search.Begin(terrain, from, p => Vector3.DistanceSquared(from, p) <= range * range
                && Gap(p) <= 0 && NavigationGrid.CanStopAt(terrain, p), Gap);
            // Limit the optional extra clearance search. Keep the full-floor fallback for large circles.
            while (search.Status == GridSearchStatus.Running)
            {
                search.Step(bounded ? 3000 : 12000, bounded ? 6 : 20, token);
                if (bounded) break;
            }
            if (search.Status != GridSearchStatus.Found) return null;
            search.CopyPath(path);
            var route = Build(path.Skip(1).Select(ToXZ), search.Expanded);
            return route != null && Shortfall(route.Points[^1].Position, margin) <= 0 ? route : null;
        }
        return SearchStop(PreferredMargin, true) ?? backup ??
            (Shortfall(q.Position) <= 0 ? Build([], 0) : SearchStop(StopMargin, false));
    }

    private static Vector3 ToWorld(Vector2 p) => new(p.X, 0, p.Y);
    private static Vector2 ToXZ(Vector3 p) => new(p.X, p.Z);
}
