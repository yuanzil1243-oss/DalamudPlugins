using System.Numerics;
using DeepDungeon.Fsd.Dalamud.Movement;
using DeepDungeon.Fsd.Core.EurekaOrthos;
using FFXIVClientStructs.FFXIV.Client.Game.Event;
using MasterPlayer.MechanicRuntime;
using System.Diagnostics;
using System.Threading;

namespace DeepDungeon.Fsd.Dalamud.Coord;

internal sealed partial class NavigationSurface
{
    private readonly EurekaFloorEscape eurekaFloorEscape = new();
    private bool eurekaFloorAvoiding;
    private ulong thumpSource;
    private DateTime thumpExposedSince;
    private Vector3 eurekaFloorEscapeAnchor;

    internal bool CanAdvanceEureka(EncounterPlanningSnapshot snapshot, Vector3 feet, Vector3 goal) =>
        EurekaFloorEscape.CanAdvance(snapshot,_mapProvider(),new(feet.X,feet.Z),new(goal.X,goal.Z),DateTime.UtcNow);

    private bool PrioritizeEurekaFloorEscape(in NavigationRequest request, bool allowCastCancel)
    {
        var snapshot = request.Encounter;
        bool active = TryEurekaFloorEscape(request) &&
            EurekaFloorEscape.ShouldOwnMovement(snapshot!, request.Position, request.Now, eurekaFloorAvoiding);
        if (active)
        {
            // Rejoin the live job after escaping. Keep its real destination so a short
            // validation segment never counts as arriving at a distant objective.
            var delta = request.Goal-request.Position;
            var leg = delta.LengthSquared()>100 ? request.Position+Vector2.Normalize(delta)*10 : request.Goal;
            if (EurekaFloorEscape.CanAdvance(snapshot,request.Map,request.Position,leg,request.Now))
                active = false;
        }
        ulong thump = EurekaFloorEscape.ExposedToThump(snapshot, request.Position, request.Now);
        if (thumpSource != thump || !active)
        {
            thumpSource = thump;
            thumpExposedSince = request.Now;
        }
        if (thump != 0)
        {
            bool noEscape = active && (_route is { PredictedHits: > 0 } &&
                _routeSnapshot?.Hazards.Any(h => h.SourceId == thump && h.ActionId == 32680) == true ||
                _route == null && eurekaFloorAvoiding && request.Now - thumpExposedSince >= TimeSpan.FromMilliseconds(350));
            EurekaIdleCastEmergency.ReportThump(thump, noEscape);
        }
        if (active && (thump != 0 || EurekaFloorEscape.UrgentExit(snapshot, request.Position, request.Now) ||
            EurekaFloorEscape.ExposedToWinter(snapshot, request.Position, request.Now)) &&
            allowCastCancel && !UserMovementInput.IsActive)
            PrioritizeEurekaMovement(request.Now);
        if (active != eurekaFloorAvoiding)
        {
            eurekaFloorAvoiding = active;
            eurekaFloorEscapeAnchor = new(request.Position.X, request.PlayerHeight, request.Position.Y);
            InvalidatePlanning(request.Now);
            DropRoute();
            ReleaseDirect();
        }
        return active;
    }

    private bool TryPrepareEurekaFloorEscape(EncounterPlanningSnapshot snapshot, INavigationGrid? map,
        DateTime now, ref Vector3 destination, ref float arrivalRadius)
    {
        destination = eurekaFloorEscapeAnchor;
        // Safety-only requests may stop anywhere safe in the local terrain.
        arrivalRadius = 2 * snapshot.Arena.Radius;
        if (map != null && !EurekaFloorEscape.HoldOutsideSwing(snapshot, _observed.Position) &&
            (snapshot.Hazards.Any(h => h.Kind == EncounterHazardKind.Persistent || h.Activation >= now) ||
            snapshot.Hints is { Mode: not EncounterMovementMode.Normal })) return true;
        if (_route != null || _pendingPlan is { Cancellation.IsCancellationRequested: false }) InvalidatePlanning(now);
        DropRoute();
        ReleaseDirect();
        Diag(now, map == null ? "u-floor-cast-waiting-terrain" : "u-floor-cast-hold");
        return false;
    }

    private unsafe bool TryEurekaFloorEscape(in NavigationRequest request)
    {
        if (request.Encounter is not { UsesDutyTerrain: true, BossOID: 0, Hazards.Length: > 0 } snapshot
            || Service.ClientState.TerritoryType != snapshot.Territory
            || Service.LocalPlayer is not { IsDead: false }
            || GameState.DutyState.IsClientTransitioning) return false;
        var framework = EventFramework.Instance();
        var dungeon = framework == null ? null : framework->GetInstanceContentDeepDungeon();
        if (dungeon == null || !EurekaFloorPolicy.Matches(dungeon->DeepDungeonId, snapshot.Territory, dungeon->Floor)
            || dungeon->Floor % 10 == 0 || dungeon->Floor == 99) return false;
        // Manual floors deliberately have no exploration phase. Only the scoped
        // mechanic-only surface can supply this immutable local collision grid.
        if (_eurekaLocalTerrain != null)
            return EurekaRuntime.Enabled && request.Map is EurekaObservedTerrain terrain &&
                ReferenceEquals(terrain, _eurekaLocalTerrain()) &&
                terrain.Fresh(request.Now, new(request.Position.X, request.PlayerHeight, request.Position.Y));
        return EurekaRuntime.TryRead(3, snapshot.Territory, dungeon->Floor, Environment.TickCount64, out var phase)
            && phase.Phase is EurekaPhase.InitialRoom or EurekaPhase.OpenPassage or EurekaPhase.FinishCombat or EurekaPhase.Explore;
    }

    private PlanCompletion? PlanEurekaFloorEscape(in NavigationRequest request, CancellationToken token)
    {
        var started = DateTime.UtcNow;
        var stamp = Stopwatch.GetTimestamp();
        var route = eurekaFloorEscape.Plan(request, token);
        if (route == null) return null;
        return new(route, started, DateTime.UtcNow, Stopwatch.GetElapsedTime(stamp).TotalMilliseconds,
            request.Map, [], default(PlannerDiagnostics) with { Solver = "u-floor-escape", Work = route.Reason!, IntervalExpanded = route.Expanded });
    }
}
