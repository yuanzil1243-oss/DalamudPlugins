using DeepDungeon.MechanicGeometry;
using DeepDungeon.MechanicPlanning;

namespace MasterPlayer.MechanicRuntime;

// Search at mechanic boundaries. Walking and waiting between boundaries are
// still evaluated by the same simulator as a replayed or retained route.
internal sealed class EncounterEventSearch(int budget) : IResearchPlanner<EncounterForecastState>, ITreeDiagnostics
{
    private const int BeamWidth = 8;
    private const int DestinationsPerBranch = 12;
    private const int Directions = 16;
    private const int RouteProbesPerSector = 8;
    private static readonly int[] DirectionOrder = [0, 4, 8, 12, 2, 6, 10, 14, 1, 3, 5, 7, 9, 11, 13, 15];
    private sealed record Branch(EncounterForecastState State, Branch? Parent, Vector2 Command,
        double Depart, double Arrive, PlanScore Score, double Priority, WalkingControl[]? Turns = null);
    private readonly record struct WalkingControl(Vector2 Velocity, double Until);
    private readonly record struct Destination(Vector2 Position, double Travel, double Depart, double Priority,
        Vector2[]? Turns, int Sector);

    private readonly EncounterReachablePaths _reachable = new();
    private readonly List<(EncounterReachablePaths.Endpoint Endpoint, double Rank)> _rankedEndpoints = new();
    private ShapeDistance? _region;
    private INavigationGrid? _topology;
    private Vector2[] _resetPoints = [], _contactPoints = [];

    // Only the prefix up to the first rock is executable without a fresh status receipt.
    internal double? RockStop { get; private set; }
    private Vector2? _preferredRock;
    public int Evaluations { get; private set; }
    public double LastCost { get; private set; }
    public TreeDiagnostics? SearchDiagnostics { get; private set; }

    public ControlPlan Plan(PlanningProblem<EncounterForecastState> problem)
    {
        var model = (EncounterForwardProblem)problem;
        var q = model.Request;
        var residence = q.Snapshot.Residence;
        var diagnostics = SearchDiagnostics = new TreeDiagnostics();
        Evaluations = 0;
        PreparePoints(q.Grid!, residence);
        RockStop = null;
        if (q.Snapshot is { Territory: 1285, BossOID: 0x4872 } &&
            residence is { StatusId: 567, StatusPresent: true, RequiresImmunityAt: { } wind } &&
            wind > q.Now && (residence.InitialDeadline - wind).TotalSeconds <= residence.SafetyMarginSeconds &&
            q.Displacement == null && q.Snapshot.Knockbacks.Length == 1 &&
            TryRockReset(model, residence, wind, out var reset))
        {
            diagnostics.Exit = "pt50-rock-reset";
            LastCost = reset.Assessment!.Value.Display;
            return reset;
        }
        _preferredRock = null;

        var start = problem.CreateState();
        var best = new ControlPlan([Vector2.Zero], [problem.End], problem.Evaluate([Vector2.Zero], [problem.End]));
        ++Evaluations;
        var boundaries = Boundaries(model);
        var layer = new List<Branch> { new(start, null, Vector2.Zero, start.Time, start.Time, best.Assessment!.Value, 0) };
        for (var i = 0; i < boundaries.Length; ++i)
        {
            var next = new List<Branch>();
            var remaining = budget - diagnostics.Extensions;
            var perBranch = Math.Max(1, remaining / (boundaries.Length - i) / layer.Count);
            if (layer.Count > 1) perBranch = Math.Min(DestinationsPerBranch, perBranch);
            var at = boundaries[i];
            foreach (var parent in layer)
            {
                var available = Math.Min(perBranch, budget - diagnostics.Extensions);
                if (available == 0) break;
                foreach (var target in Destinations(model, parent.State, at, residence).Take(available))
                {
                    ++diagnostics.Extensions;
                    var state = problem.Copy(parent.State);
                    var delta = target.Position - state.P;
                    var command = delta.LengthSquared() < 1e-8f ? Vector2.Zero : Vector2.Normalize(delta) * problem.Speed;
                    var depart = target.Depart;
                    var arrival = Math.Min(at, depart + target.Travel);
                    if (depart > state.Time) problem.Advance(state, Vector2.Zero, depart);
                    WalkingControl[]? turns = null;
                    if (target.Turns != null)
                    {
                        turns = Walk(model, state, target.Turns, at);
                        if (turns == null) continue;
                    }
                    else if (arrival > state.Time) problem.Advance(state, command, arrival);
                    if (at > state.Time) problem.Advance(state, Vector2.Zero, at);
                    if (!problem.CanExpand(state)) continue;
                    var score = problem.Score(state, i + 1 == boundaries.Length);
                    var priority = Priority(model, state, residence);
                    var branch = new Branch(state, parent, command, depart, arrival, score, priority, turns);
                    if (i + 1 == boundaries.Length)
                    {
                        if (score.CompareTo(best.Assessment!.Value) < 0) best = Controls(branch);
                    }
                    else if (CanResetBeforeDeadline(q, state, residence))
                        next.Add(branch);
                }
            }
            if (i + 1 == boundaries.Length) break;
            if (next.Count == 0) { diagnostics.Exit = diagnostics.Extensions == budget ? "budget" : "event-exhausted"; break; }
            layer = SelectLayer(next);
        }
        Evaluations += diagnostics.Extensions;
        LastCost = best.Assessment!.Value.Display;
        if (diagnostics.Extensions < budget && diagnostics.Exit == "budget")
            diagnostics.Exit = best.Assessment.Value is { GeometryFailures: 0, Failures: 0, RecoveryPending: false, StackDistance: 0 }
                ? "event-complete" : "event-no-feasible-route";
        return best;
    }

    // A chase can end between two event boundaries. The general beam may then
    // discard every rock -> wait -> sand -> rock path before reaching the wind.
    // Check a small set of these paths explicitly, including the complete return.
    private bool TryRockReset(EncounterForwardProblem model, EncounterResidenceHazard sand,
        DateTime wind, out ControlPlan plan)
    {
        plan = default;
        var q = model.Request;
        double launch = model.StartTime + (wind - q.Now).TotalSeconds;
        double deadline = model.StartTime + (sand.InitialDeadline - q.Now).TotalSeconds;
        if (deadline <= model.StartTime || launch >= model.End) return false;
        var speed = model.Speed;
        var onRock = sand.UnsafeRegion.Distance(new(q.Position.X, q.Position.Y)) >= EncounterHintPlanner.HintMargin;
        var rocks = onRock ? [q.Position] : _resetPoints
            .OrderBy(p => Vector2.DistanceSquared(p, q.Position)).Take(6).ToArray();
        double bestSlack = double.NegativeInfinity;
        Vector2 chosen = default;
        foreach (var rock in rocks)
        {
            model.Cancellation.ThrowIfCancellationRequested();
            var delta = rock - q.Position;
            var go = onRock ? Vector2.Zero : Vector2.Normalize(delta) * speed;
            var arrive = model.StartTime + q.Motion.TravelSeconds(delta.Length(), q.Velocity.Length(), speed);
            var dwell = Math.Max(.10, sand.ResetDwellSeconds - (onRock ? sand.InitialSafeContact : 0));
            if (arrive + dwell >= deadline || !q.Terrain!.CanStandXZ(rock)) continue;
            foreach (var edge in _contactPoints.OrderBy(p => Vector2.DistanceSquared(rock, p)).Take(5))
            {
                var distance = Vector2.Distance(rock, edge);
                var travel = q.Motion.TravelSeconds(distance, 0, speed);
                var spare = launch - sand.ImmunityGrantSeconds - travel - arrive - dwell;
                if (spare <= .05 || !q.Terrain.CanStandXZ(edge)) continue;
                // Leave the rock late enough for a fresh sand timer but early
                // enough to acquire immunity even with a short input delay.
                var depart = launch - travel - sand.ImmunityGrantSeconds - Math.Min(sand.TargetContactSlack, spare * .5);
                var back = launch + .25;
                if (back + travel + sand.ResetDwellSeconds > model.End) continue;
                var enter = Vector2.Normalize(edge - rock) * speed;
                Vector2[] moves = [go, Vector2.Zero, enter, Vector2.Zero, -enter, Vector2.Zero];
                double[] times = [arrive, depart, depart + travel, back, back + travel, model.End];
                ++Evaluations;
                var score = model.Evaluate(moves, times);
                if (score is not { GeometryFailures: 0, Failures: 0, ProjectedDeath: false,
                    RecoveryPending: false, CompletionSlack: > 0 }) continue;
                var slack = Math.Min(deadline - arrive - dwell, sand.SafetyMarginSeconds)
                    + score.CompletionSlack.Value - .1 * (arrive - model.StartTime)
                    + (rock == _preferredRock ? .15 : 0);
                if (slack <= bestSlack) continue;
                bestSlack = slack;
                chosen = rock;
                plan = new(moves, times, score);
                RockStop = depart;
            }
        }
        if (!RockStop.HasValue) return false;
        _preferredRock = chosen;
        return true;
    }

    private static WalkingControl[]? Walk(EncounterForwardProblem model, EncounterForecastState state,
        Vector2[] waypoints, double at)
    {
        var speed = model.Speed;
        var motion = model.Request.Motion;
        var turns = new WalkingControl[waypoints.Length];
        var count = 0;
        foreach (var waypoint in waypoints)
        {
            if (state.Time >= at - 1e-8) break;
            var delta = waypoint - state.P;
            var distance = delta.Length();
            if (distance <= 1e-5f) continue;
            var until = Math.Min(at, state.Time + motion.TravelSeconds(distance, state.Velocity.Length(), speed));
            var command = delta * (speed / distance);
            model.Advance(state, command, until);
            if (!model.CanExpand(state)) return null;
            turns[count++] = new(command, until);
        }
        return count == turns.Length ? turns : turns[..count];
    }

    private static double[] Boundaries(EncounterForwardProblem problem)
    {
        var result = new List<double>();
        var last = problem.StartTime;
        var continuous = problem.Request.Snapshot.Hints is { KeepMoving: true } or { Mode: EncounterMovementMode.Freezing };
        var maxLeg = continuous ? 1.2 : 4;
        var times = problem.DecisionTimes;
        if (problem.Request.Snapshot.Residence is { } sand)
        {
            // PT50: a single straight leg from the last chase to the wind
            // cannot represent rock -> wait for reset -> sand -> rock.
            if (sand.RequiresImmunityAt is { } wind)
            {
                var launch = problem.StartTime + (wind - problem.Request.Now).TotalSeconds;
                times = times.Append(launch - 1.5);
            }
            if (sand.InitialActive == true && sand.InitialDeadline != DateTime.MaxValue)
            {
                var left = (sand.InitialDeadline - problem.Request.Now).TotalSeconds;
                var resetBy = left - Math.Min(sand.SafetyMarginSeconds, left * .35);
                // Reserve enough time to leave the rock before the next chase
                // lands. A late checkpoint pins the player on that impact.
                foreach (var chase in problem.Request.Snapshot.ChasingHazards)
                {
                    var next = (chase.NextActivation - problem.Request.Now).TotalSeconds;
                    for (int i = 0; i < Math.Min(64, chase.Remaining); i++, next += chase.Interval)
                        if (next > resetBy && next - resetBy < .85) resetBy = next - .85;
                }
                if (resetBy > sand.ResetDwellSeconds)
                    times = times.Append(problem.StartTime + resetBy);
            }
        }
        foreach (var at in times.Append(problem.End).Where(t => t > problem.StartTime && t <= problem.End).Order())
        {
            if (at - last < 1e-7) continue;
            while (at - last > maxLeg * 1.5) result.Add(last += maxLeg);
            result.Add(last = at);
        }
        return result.ToArray();
    }

    private IEnumerable<Destination> Destinations(EncounterForwardProblem model, EncounterForecastState state,
        double at, EncounterResidenceHazard? residence)
    {
        var q = model.Request;
        var duration = at - state.Time;
        var walkingVelocity = state.Velocity;
        var range = q.Motion.Advance(ref walkingVelocity, new(q.Speed, 0), duration).X;
        var continuous = model.RequiresMovement(state.Time, at);
        var chase = model.ChaseAt(state, at);
        var contact = residence?.ResolutionAt is { } resolution
            && Math.Abs(at - model.StartTime - (resolution - q.Now).TotalSeconds) < 1e-6;
        var contactSlack = residence?.TargetContactSlack ?? 0;
        var afterContact = residence != null && state.Mechanic.Residence.Immune
            && state.Mechanic.WindAt <= state.Time
            && state.Time < state.Mechanic.WindAt + contactSlack;
        var targets = new List<Destination>();
        var grid = q.Grid!;
        var terrain = q.Terrain!;
        var cellSize = Vector3.Distance(grid.GridToWorld(0, 0), grid.GridToWorld(1, 0));
        bool considerTurns = !continuous && range >= 3 * cellSize &&
            state.Forced == null && q.Snapshot.Knockbacks.Length == 0 && q.Displacement == null;
        bool obstructedRay = false;

        double ChasePriority(Vector2 point)
        {
            if (chase is not { } c) return 0;
            var landing = EncounterChaseRules.Landing(c.Previous, new(point.X, point.Y), c.Step);
            var clearance = Vector2.Distance(point, new(landing.X, landing.Z)) - c.Radius;
            return Math.Clamp(clearance, -6, 2) * 2;
        }

        double Rank(Vector2 point, float distance, double bias) =>
            Math.Round(bias - distance * .015 + ChasePriority(point), 4);

        void Add(Vector2 point, double bias, double depart, bool beforeContact = false, bool fullLeg = false)
        {
            if (continuous && !fullLeg) return;
            var distance = Vector2.Distance(state.P, point);
            if ((!fullLeg && distance > range + 1e-6) || !terrain.CanStandXZ(point)) return;
            var travel = fullLeg ? duration : q.Motion.TravelSeconds(distance, depart > state.Time || beforeContact ? 0 : state.Velocity.Length(), q.Speed);
            if (beforeContact)
                depart = Math.Max(state.Time, at - travel - residence!.ImmunityGrantSeconds - contactSlack);
            if (travel + depart > at + 1e-6) return;
            targets.Add(new(point, travel, depart, Rank(point, distance, bias), null,
                EncounterReachablePaths.Sector(point - state.P)));
        }

        void AddHeading(Vector2 direction, double bias)
        {
            if (!continuous)
            {
                var far = state.P + direction * (range * .99f);
                if (considerTurns && !obstructedRay)
                    obstructedRay = !terrain.CanStandXZ(far) || !terrain.CanTraverseXZ(state.P, far);
                Add(far, bias, state.Time);
                Add(state.P + direction * (range * .55f), bias - .2, state.Time);
                return;
            }
            var velocity = state.Velocity;
            var startup = state.StartupRemaining;
            var point = state.P + q.AdvanceWalking(ref velocity, ref startup, direction * q.Speed, duration);
            Add(point, bias, state.Time, fullLeg: true);
        }

        Add(state.P, !contact && residence != null && !state.Mechanic.Residence.Active ? 3.1 : 0, state.Time);
        Add(q.Goal, 0, state.Time);
        if (residence != null)
        {
            foreach (var p in contact ? _contactPoints : _resetPoints)
            {
                if (afterContact) Add(p, 3.1, state.Mechanic.WindAt + contactSlack);
                if (contact)
                {
                    Add(p, 8, state.Time, true);
                    continue;
                }
                // Aim inside a rock, including during a chase. Keep the chase
                // clearance term and simulate the complete leg before accepting it.
                var distance = Vector2.Distance(state.P, p);
                if (distance > range + 1e-6) continue;
                var travel = q.Motion.TravelSeconds(distance, state.Velocity.Length(), q.Speed);
                var remaining = state.Mechanic.Residence.Deadline - state.Time;
                var urgent = state.Mechanic.Residence.Active &&
                    remaining <= Math.Max(2, travel + residence.ResetDwellSeconds + residence.SafetyMarginSeconds);
                var depth = Math.Min(1.5f, residence.UnsafeRegion.Distance(new(p.X, p.Y)));
                var priority = 3 + depth * .5 - travel * .35;
                if (urgent && travel + residence.ResetDwellSeconds < remaining)
                    priority += 5 - travel;
                Add(p, priority, state.Time);
            }
        }
        foreach (var d in DirectionOrder)
        {
            var angle = d * MathF.Tau / Directions;
            AddHeading(new(MathF.Cos(angle), MathF.Sin(angle)), -.1);
        }
        if (chase is { } chaser)
        {
            var outward = state.P - new Vector2(chaser.Previous.X, chaser.Previous.Z);
            if (outward.LengthSquared() > 1e-6f)
                AddHeading(Vector2.Normalize(outward), .1);
        }

        if (considerTurns && obstructedRay)
        {
            // Keep distinct approach directions and separated endpoints.
            // Simulate only the string-pulled routes that survive sampling.
            var candidates = _reachable.Search(grid, terrain, state.P, range, model.Cancellation);
            var spacing = Math.Max(cellSize * 2, Math.Min(range * .18f, 2));
            Span<Vector2> firstEnd = stackalloc Vector2[EncounterReachablePaths.SectorCount];
            Span<int> chosen = stackalloc int[EncounterReachablePaths.SectorCount];
            Span<int> probes = stackalloc int[EncounterReachablePaths.SectorCount];
            chosen.Clear();
            probes.Clear();
            _rankedEndpoints.Clear();
            _rankedEndpoints.EnsureCapacity(candidates.Count);
            foreach (var candidate in candidates)
                _rankedEndpoints.Add((candidate, Rank(candidate.Position, candidate.Distance, -.1)));
            _rankedEndpoints.Sort(static (first, second) => second.Rank.CompareTo(first.Rank));
            foreach (var (candidate, _) in _rankedEndpoints)
            {
                var sector = candidate.Sector;
                if (chosen[sector] == 2 || probes[sector] == RouteProbesPerSector || (chosen[sector] == 1 &&
                    Vector2.DistanceSquared(candidate.Position, firstEnd[sector]) < spacing * spacing)) continue;
                ++probes[sector];
                if (terrain.CanTraverseXZ(state.P, candidate.Position)) continue;
                var turns = _reachable.StringPull(candidate.Cell);
                if (turns.Length == 0) continue;
                if (chosen[sector]++ == 0) firstEnd[sector] = candidate.Position;
                var distance = 0f;
                var from = state.P;
                foreach (var point in turns)
                {
                    distance += Vector2.Distance(from, point);
                    from = point;
                }
                targets.Add(new(candidate.Position, 0, state.Time, Rank(candidate.Position, distance, -.1), turns, sector));
            }
        }

        // Sample diverse endpoints before spending the simulation budget on
        // neighbouring variants of the same walk.
        var selected = new List<Destination>();
        var separation = Math.Clamp(range * .22f, .5f, 1.35f);
        foreach (var target in targets.OrderByDescending(t => t.Priority))
        {
            if (selected.Any(t => t.Sector == target.Sector && Math.Abs(t.Depart - target.Depart) < .15
                && Vector2.DistanceSquared(t.Position, target.Position) < separation * separation)) continue;
            selected.Add(target);
            yield return target;
        }
    }

    private void PreparePoints(INavigationGrid grid, EncounterResidenceHazard? residence)
    {
        var shape = residence?.UnsafeRegion;
        if (ReferenceEquals(_region, shape) && ReferenceEquals(_topology, grid.Topology)) return;
        _region = shape;
        _topology = grid.Topology;
        _resetPoints = [];
        _contactPoints = [];
        if (shape == null) return;

        var reset = new List<Vector2>();
        var contact = new List<Vector2>();
        var cellSize = Vector3.Distance(grid.GridToWorld(0, 0), grid.GridToWorld(1, 0));
        var spacing = Math.Max(1, (int)MathF.Round(1 / cellSize));
        for (var z = 0; z < grid.Height; z += spacing)
            for (var x = 0; x < grid.Width; x += spacing)
            {
                if (!grid.IsFree(x, z)) continue;
                var p = grid.GridToWorld(x, z);
                var distance = shape.Distance(new(p.X, p.Z));
                if (distance >= EncounterHintPlanner.HintMargin + NavigationFollower.Arrival) reset.Add(new(p.X, p.Z));
                if (distance <= -EncounterHintPlanner.HintMargin - NavigationFollower.Arrival && distance >= -2)
                    contact.Add(new(p.X, p.Z));
            }
        _resetPoints = reset.ToArray();
        _contactPoints = contact.ToArray();
    }

    private static bool CanResetBeforeDeadline(in EncounterRouteRequest request,
        EncounterForecastState state, EncounterResidenceHazard? rule)
    {
        ref readonly var residence = ref state.Mechanic.Residence;
        if (rule == null || !residence.Active || residence.Reported) return true;
        var reset = Math.Max(0, rule.ResetDwellSeconds - residence.SafeContact);
        // A straight line to the nearest boundary is optimistic. An upcoming
        // forced displacement can beat that walking bound, so use dwell alone.
        if ((request.Snapshot.Knockbacks.Length == 0 || rule.RequiresImmunityAt is { } wind &&
             wind >= rule.InitialDeadline && rule.StatusPresent == true && !double.IsFinite(residence.LastResetAt)) &&
            request.Displacement == null && rule.ResetBoundary is { } boundary)
            reset += boundary.DistanceLowerBound(state.P) / request.Speed;
        return state.Time + reset < residence.Deadline;
    }

    private static double Priority(EncounterForwardProblem model, EncounterForecastState s, EncounterResidenceHazard? rule)
    {
        var value = -s.ImpactMarginShortfall * 10 - model.Heuristic(s) * .04;
        if (double.IsFinite(s.MinimumChaseClearance)) value += s.MinimumChaseClearance;
        if (rule != null) value -= rule.MarginShortfall(s.Mechanic.Residence) * 4;
        if (rule != null && s.Mechanic.Residence is { Active: true } r)
            value -= 2 + Math.Max(0, 2 - (r.Deadline - s.Time - rule.SafetyMarginSeconds)) * 2;
        if (rule != null && double.IsFinite(s.Mechanic.WindAt)) value += s.Mechanic.WindSlack;
        return value;
    }

    private static List<Branch> SelectLayer(List<Branch> candidates)
    {
        var selected = new List<Branch>();
        foreach (var candidate in candidates.OrderBy(b => b.Score.ProjectedDeath).ThenBy(b => b.Score.Failures)
                     .ThenByDescending(b => b.Score.Failures > 0 ? b.Score.FirstViolation : 0)
                     .ThenBy(b => b.Score.MovedBeforeContactResolved)
                     .ThenByDescending(b => b.Priority).ThenBy(b => b.Score))
        {
            var state = candidate.State;
            // Diversity, not dominance: nearby states on different chase or
            // residence histories must remain eligible as separate branches.
            if (selected.Any(b => SameNeighbourhood(b.State, state))) continue;
            selected.Add(candidate);
            if (selected.Count == BeamWidth) break;
        }
        return selected;
    }

    private static bool SameNeighbourhood(EncounterForecastState first, EncounterForecastState second)
    {
        ref readonly var a = ref first.Mechanic.Residence;
        ref readonly var b = ref second.Mechanic.Residence;
        if (Vector2.DistanceSquared(first.P, second.P) >= 1.44f
            || Vector2.DistanceSquared(first.Velocity, second.Velocity) > 1
            || first.Forced != second.Forced || first.Failures != second.Failures
            || first.RemainingHealth != second.RemainingHealth
            || first.EventIndex != second.EventIndex || first.Stopped != second.Stopped
            || a.Immune != b.Immune || a.Active != b.Active || a.Reported != b.Reported
            || Math.Abs(a.Deadline - b.Deadline) > .12 || Math.Abs(a.SafeContact - b.SafeContact) > .12
            || Math.Abs(a.ImmunityContact - b.ImmunityContact) > .12
            || !first.Unsafe.AsSpan().SequenceEqual(second.Unsafe))
            return false;
        for (var i = 0; i < first.Centers.Length; ++i)
            if (Vector2.DistanceSquared(first.Centers[i], second.Centers[i]) >= 1) return false;
        return true;
    }

    private static ControlPlan Controls(Branch terminal)
    {
        var chain = new Stack<Branch>();
        for (var current = terminal; current.Parent != null; current = current.Parent) chain.Push(current);
        var controls = new List<Vector2>();
        var ends = new List<double>();
        var at = chain.Peek().Parent!.State.Time;
        void Add(Vector2 command, double until)
        {
            if (until <= at) return;
            controls.Add(command);
            ends.Add(at = until);
        }
        foreach (var leg in chain)
        {
            Add(Vector2.Zero, leg.Depart);
            if (leg.Turns is { } turns)
                foreach (var turn in turns) Add(turn.Velocity, turn.Until);
            else Add(leg.Command, leg.Arrive);
            Add(Vector2.Zero, leg.State.Time);
        }
        return new(controls.ToArray(), ends.ToArray(), terminal.Score);
    }
}
