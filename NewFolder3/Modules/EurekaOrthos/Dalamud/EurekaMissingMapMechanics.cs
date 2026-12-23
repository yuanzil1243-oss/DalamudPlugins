using System.Numerics;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Core.EurekaOrthos;
using DeepDungeon.Fsd.Dalamud.Coord;
using DeepDungeon.Fsd.Dalamud.GameState;
using DeepDungeon.Fsd.Dalamud.Movement;
using DeepDungeon.Fsd.Dalamud.Runtime;
using DeepDungeon.Fsd.Dalamud.Utilities;
using MasterPlayer.MechanicRuntime;

namespace DeepDungeon.Fsd.Dalamud;

/// <summary>Run-owned missing-map assistance. Does not schedule exploration,
/// choose/attack enemies, open chests, use items or control transitions.</summary>
internal sealed class EurekaMissingMapMechanics : IDisposable
{
    private readonly RunContext context;
    private readonly IEurekaTerrainProbe probe = new EurekaLocalCollisionProbe();
    private readonly NavigationSurface navigation;
    private readonly DirectMovementController facing = new("U gaze");
    private readonly ManualNavigationYield manualYield = new();
    private EurekaObservedTerrain.Builder? builder;
    private EurekaObservedTerrain? terrain;
    private EncounterPlanningSnapshot? snapshot;
    private Vector3? hold;
    private (uint Territory, int Floor) scope;
    private DateTime nextBuild, lastUpdate, lastDiagnostic;
    private string lastState = "";
    private ulong restoreAutosTarget;
    private DateTime nextCastCancel;
    private bool bossFacing;
    private Vector3? fitterStart;
    private DateTime fitterStepUntil;
    private bool fitterStepDone;

    internal EurekaMissingMapMechanics(RunContext context)
    {
        this.context = context;
        navigation = new(() => null, (kind, data) => context.RecordDiagnostic?.Invoke(kind, data), () => snapshot);
        navigation.ConfigureEurekaMechanicOnly(() => terrain, GuardWalk);
        facing.CancelOnManualInput = true;
        facing.ObserveUserInput = true;
        NativeNavigationOutput.GuardWalkInput(facing);
        var original = facing.BeforeWalkInput;
        facing.BeforeWalkInput = () =>
        {
            original?.Invoke();
            if (!ScopeValid(bossFacing) || DateTime.UtcNow - lastUpdate > TimeSpan.FromMilliseconds(150)) facing.Release();
        };
    }

    private unsafe bool ScopeValid(bool boss = false)
    {
        var facts = new EurekaMechanicAssistanceFacts(context.Duty.DungeonId, Service.ClientState.TerritoryType,
            context.Duty.Floor, EurekaRuntime.Enabled, context.Duty.IsInDuty,
            context.EntryReadyForDuty && !context.StatusIsError && !context.Duty.StateReadFailed,
            Service.LocalPlayer is { IsDead: false }, context.Duty.IsTransitioning || DutyState.IsClientTransitioning,
            context.CancellationSource.IsCancellationRequested || context.AttemptAborted, context.DutyFailureObserved,
            context.DutyCompletionObserved);
        if (!boss ? !EurekaMechanicAssistancePolicy.Allows(facts) :
            !facts.Enabled || !facts.InDuty || !facts.Ready || !facts.Alive || facts.Transitioning ||
            facts.Cancelled || facts.Failed || facts.Complete || !EurekaFloorPolicy.Matches(facts.Dungeon, facts.Territory, facts.Floor))
            return false;
        var ef = FFXIVClientStructs.FFXIV.Client.Game.Event.EventFramework.Instance();
        var dd = ef == null ? null : ef->GetInstanceContentDeepDungeon();
        return dd != null && dd->DeepDungeonId == 3 && dd->Floor == context.Duty.Floor;
    }

    internal static bool HasMappedGaze(RunContext context)
    {
        var now = DateTime.UtcNow;
        return EurekaGazePolicy.IsActive(ReadCurrent(context, now)?.Hints, now);
    }

    private static EncounterPlanningSnapshot? ReadCurrent(RunContext context, DateTime now, bool boss = false)
    {
        var view = context.Encounters.Read();
        var current = boss ? view.Encounter : view.LocalHazards;
        return current != null && current.Territory == Service.ClientState.TerritoryType && now >= current.CapturedAt &&
            now - current.CapturedAt <= TimeSpan.FromMilliseconds(500) ? current : null;
    }

    internal void UpdateBossGaze()
    {
        if (!ScopeValid(boss: true)) { Reset(); return; }
        var now = DateTime.UtcNow;
        var hints = ReadCurrent(context, now, boss: true)?.Hints;
        if (!EurekaGazePolicy.IsActive(hints, now))
        {
            if (bossFacing) Reset(restoreAutos: true);
            return;
        }
        bossFacing = true;
        lastUpdate = now;
        UpdateHoldFire(now, active: true);
        UpdateFacing(hints, now);
    }

    internal unsafe void Update(bool mappedGaze = false)
    {
        if (!ScopeValid()) { Reset(); return; }
        var now = DateTime.UtcNow;
        var key = (Service.ClientState.TerritoryType, (int)context.Duty.Floor);
        if (scope != key || now - lastUpdate > TimeSpan.FromMilliseconds(500)) { Reset(); scope = key; }
        lastUpdate = now;
        var player = Service.LocalPlayer!;
        var position = player.Position;
        // Keep scanning during manual exploration, before the first dangerous
        // cast. A complete immutable observation is the worker's only terrain.
        // Let an in-progress scan finish while the player remains inside its local coverage.
        // Restarting after only 3m of movement starves the collision map during normal combat movement.
        if (builder != null && Vector2.Distance(new(builder.Center.X, builder.Center.Z), new(position.X, position.Z)) > 8)
            builder = null;
        if (builder == null && (terrain?.Fresh(now, position) != true || now >= nextBuild ||
            Vector2.Distance(new(terrain.Center.X, terrain.Center.Z), new(position.X, position.Z)) > 2))
            builder = new(position, now, probe);
        if (builder?.Advance(256) is { } ready)
        { terrain = ready; builder = null; nextBuild = now.AddSeconds(4); }

        snapshot = ReadCurrent(context, now);
        if (snapshot == null)
        {
            UpdateHoldFire(now, active: false);
            navigation.Cancel(); facing.Release(); hold = null; State(now, "no-current-hazard"); return;
        }

        bool activeGaze = EurekaGazePolicy.IsActive(snapshot.Hints, now);
        UpdateHoldFire(now, activeGaze);
        bool cancelled = facing.WasCancelledByUser;
        facing.ClearCancellation();
        if (manualYield.Observe(now, UserMovementInput.IsActive || cancelled))
        {
            navigation.Cancel(); facing.Release(); hold = null; State(now, "manual-input"); return;
        }

        facing.Release();
        // On mapped floors the normal navigator is suspended for gaze. Use live collision
        // for the next step instead of waiting for the full local grid to finish building.
        if (mappedGaze && activeGaze && scope.Floor is >= 95 and <= 98 && !player.IsCasting &&
            EurekaGazePolicy.OutwardStep(snapshot, now, position, player.Rotation) is { } outward)
        {
            var end = position + new Vector3(outward.X, 0, outward.Y) * 1.6f;
            if (probe.TryStand(end, out var ground) && probe.CanTraverse(position, ground))
            {
                navigation.Cancel();
                if (DirectMovementController.ActiveOwner == null)
                {
                    facing.SetWorldDirectionalInput(outward);
                    State(now, "fitter-gaze-escape");
                    return;
                }
            }
        }
        if (snapshot.RequiresTimedPlanning)
        {
            if (terrain?.Fresh(now, position) != true)
            {
                navigation.Cancel(); hold = null;
                if (!mappedGaze)
                    context.StatusLine = $"第{scope.Floor}层缺少探索底图；附近地形尚未校验，请手动避让。机制识别和数据采集继续运行。";
                State(now, "waiting-local-collision");
            }
            else
            {
                hold ??= position;
                navigation.PositionForEncounter(0, hold.Value, position, .5f);
                if (!mappedGaze && navigation.Failure == "u-pulse-no-safe-exit")
                    context.StatusLine = "排斥炮未找到安全出口，请立即手动出圈。";
                State(now, navigation.Status);
            }
        }
        else { navigation.Cancel(); hold = null; State(now, "gaze-only"); }

        if (mappedGaze && activeGaze && TryFitterStep(snapshot, now, position))
        {
            State(now, "fitter-step");
            return;
        }
        if (UpdateFacing(snapshot.Hints, now) && activeGaze) State(now, "gaze-facing");
    }

    // A stationary turn was visible locally even on repeated confusion hits.
    // Take one short ordinary step away, only with a clear floor and no competing movement.
    private bool TryFitterStep(EncounterPlanningSnapshot plan, DateTime now, Vector3 position)
    {
        if (plan.EurekaFitterFinish == default || fitterStepDone || scope.Floor is < 95 or > 98 ||
            UserMovementInput.IsActive || DirectMovementController.ActiveOwner is { } owner && owner != facing.Name ||
            Service.LocalPlayer is not { IsCasting: false } pc ||
            EurekaGazePolicy.Heading(plan.Hints, now, pc.Rotation) is not { } heading) return false;
        if (!EurekaGazePolicy.CanStep(now, plan.EurekaFitterFinish, pc.Rotation, heading,
            fitterStart is { } start ? Vector3.DistanceSquared(position, start) : 0)) return false;
        if (fitterStart == null)
        {
            fitterStart = position;
            fitterStepUntil = now.AddMilliseconds(140);
        }
        if (now >= fitterStepUntil)
        {
            fitterStepDone = true;
            return false;
        }
        var dir = new Vector2(MathF.Sin(heading), MathF.Cos(heading));
        var end = position + new Vector3(dir.X, 0, dir.Y) * 1.3f;
        if (plan.Hazards.Any(h => h.Shape.Distance(new(position.X, position.Z)) < 2.3f) ||
            !probe.TryStand(end, out var ground) || !probe.CanTraverse(position, ground))
        {
            fitterStepDone = true;
            return false;
        }
        facing.SetWorldDirectionalInput(dir);
        return true;
    }

    private unsafe bool UpdateFacing(EncounterHintState? hints, DateTime now)
    {
        // Movement that actually avoids an AOE has priority. Never take over manual movement.
        if (UserMovementInput.IsActive || Service.LocalPlayer is not { } player ||
            DirectMovementController.ActiveOwner is { } owner && owner != facing.Name ||
            EurekaGazePolicy.Heading(hints, now, player.Rotation) is not { } heading)
        {
            facing.Release();
            return false;
        }
        // Reuse the client's native facing request when available; directional input
        // also covers clients with automatic facing disabled.
        if (MathF.Abs(MathF.IEEERemainder(heading - player.Rotation, MathF.Tau)) > .12f &&
            (player is not global::Dalamud.Game.ClientState.Objects.Types.IBattleChara battle || !battle.IsCasting) &&
            ActionManager.Instance() is var manager && manager != null)
        {
            var point = player.Position + new Vector3(MathF.Sin(heading), 0, MathF.Cos(heading)) * 3;
            manager->AutoFaceTargetPosition(&point, 0xE0000000);
        }
        facing.SetFacingInput(heading);
        return true;
    }

    private unsafe void UpdateHoldFire(DateTime now, bool active)
    {
        var ui = UIState.Instance();
        if (active)
        {
            EurekaGazePolicy.Hold(context);
            var actions = ActionManager.Instance();
            if (actions != null) actions->ActionQueued = false;
            if (ui == null) return;
            if (ui->WeaponState.AutoAttackState.Get())
            {
                restoreAutosTarget = Service.TargetManager.Target?.GameObjectId ?? 0;
                EurekaGazePolicy.StopAutos(() => UIState.Instance()->WeaponState.AutoAttackState.Set(false));
            }
            if (Service.LocalPlayer?.IsCasting == true && now >= nextCastCancel)
            {
                ui->Hotbar.CancelCast();
                nextCastCancel = now.AddMilliseconds(250);
            }
            return;
        }
        ReleaseHoldFire(restoreAutos: true);
    }

    private unsafe void ReleaseHoldFire(bool restoreAutos)
    {
        EurekaGazePolicy.Release(context);
        if (restoreAutos && restoreAutosTarget != 0 && !MechanicExecutionState.ActionsBlocked &&
            Service.TargetManager.Target?.GameObjectId == restoreAutosTarget &&
            UIState.Instance() != null)
            UIState.Instance()->WeaponState.AutoAttackState.Set(true);
        restoreAutosTarget = 0;
        nextCastCancel = default;
    }

    private bool GuardWalk(Vector3 from, Vector3 destination)
    {
        var now = DateTime.UtcNow;
        if (!ScopeValid() || now - lastUpdate > TimeSpan.FromMilliseconds(150) || terrain?.Fresh(now, from) != true) return false;
        var delta = destination - from;
        delta.Y = 0;
        // Revalidate the next ordinary walking step against live collision.
        // The full proposed path has already used observed cells and edges.
        if (delta.Length() > .75f) delta = Vector3.Normalize(delta) * .75f;
        return probe.CanTraverse(from, from + delta);
    }

    private void State(DateTime now, string state)
    {
        if (state == lastState && now - lastDiagnostic < TimeSpan.FromSeconds(2)) return;
        lastState = state; lastDiagnostic = now;
        context.RecordDiagnostic?.Invoke("eureka-missing-map-mechanics", new
        { floor = scope.Floor, territory = scope.Territory, state, exploration = false,
            hazardCount = snapshot?.Hazards.Length ?? 0, gazeCount = snapshot?.Hints?.ForbiddenDirections.Length ?? 0,
            collisionReady = terrain?.Fresh(now, Service.LocalPlayer?.Position ?? default) == true,
            input = navigation.InputEnabled, heading = Service.LocalPlayer?.Rotation,
            desiredHeading = snapshot?.Hints?.LockedFacing?.Rad, turnAvailable = facing.ControlsAvailable,
            holdFire = EurekaGazePolicy.Holds(context) });
    }

    internal void Reset(bool restoreAutos = false)
    {
        ReleaseHoldFire(restoreAutos && ScopeValid(bossFacing));
        bossFacing = false;
        fitterStart = null;
        fitterStepDone = false;
        navigation.Cancel(); facing.Release(); builder = null; terrain = null; snapshot = null; hold = null;
        scope = default; lastUpdate = nextBuild = default;
    }

    public void Dispose() { Reset(); navigation.Dispose(); facing.Dispose(); }
}

internal static class EurekaGazePolicy
{
    private sealed record Lease(RunContext Context, int Floor, long At);
    private static Lease? lease;
    private static bool stoppingAutos;

    internal static void Hold(RunContext context) => Volatile.Write(ref lease,
        new(context, context.Duty.Floor, Environment.TickCount64));

    internal static void Release(RunContext context)
    {
        var current = Volatile.Read(ref lease);
        if (current?.Context == context) Interlocked.CompareExchange(ref lease, null, current);
    }

    internal static bool Holds(RunContext? context = null)
    {
        var current = Volatile.Read(ref lease);
        if (current == null || (context != null && current.Context != context)) return false;
        var ctx = current.Context;
        if (!EurekaRuntime.Enabled || Environment.TickCount64 - current.At > 250 ||
            ctx.CancellationSource.IsCancellationRequested || ctx.StatusIsError || ctx.AttemptAborted ||
            ctx.DutyFailureObserved || ctx.DutyCompletionObserved || !ctx.EntryReadyForDuty ||
            ctx.Duty.IsTransitioning || ctx.Duty.StateReadFailed || !ctx.Duty.IsInDuty ||
            ctx.Duty.DungeonId != 3 || ctx.Duty.Floor != current.Floor) return false;
        return !Service.Framework.IsInFrameworkUpdateThread ||
            (Service.LocalPlayer is { IsDead: false } && !DutyState.IsClientTransitioning);
    }

    internal static bool Blocks(ActionType type, uint action) => Holds() &&
        (type == ActionType.Action || type == ActionType.GeneralAction && action == 1 && !stoppingAutos);

    internal static void StopAutos(Action stop)
    {
        stoppingAutos = true;
        try { stop(); } finally { stoppingAutos = false; }
    }

    internal static bool CanStep(DateTime now, DateTime finish, float current, float heading, float travelledSquared) =>
        finish - now > TimeSpan.FromMilliseconds(800) && travelledSquared < .55f * .55f &&
        MathF.Abs(MathF.IEEERemainder(current - heading, MathF.Tau)) < .12f;

    internal static bool IsActive(EncounterHintState? hints, DateTime now) =>
        hints is { LockedFacing: not null } && hints.FacingExpire >= now;

    internal static Vector2? OutwardStep(EncounterPlanningSnapshot s, DateTime now, Vector3 position, float rotation)
    {
        if (s.Territory != 1108 || s.BossOID != 0 || s.EurekaFitterFinish == default ||
            s.Displacement != null || s.Knockbacks.Length != 0 ||
            s.MovingObstacles.Length != 0 || s.ChasingHazards.Length != 0 || s.PositionGoal != null ||
            !IsActive(s.Hints, now) || Heading(s.Hints, now, rotation) is not { } angle) return null;
        var dir = new Vector2(MathF.Sin(angle), MathF.Cos(angle));
        var feet = new Vector2(position.X, position.Z);
        bool escape = false;
        foreach (var hazard in s.Hazards)
        {
            if (hazard.ExpiresAt is { } expires && expires < now) continue;
            if (hazard.ActionId != 32931 || hazard.Shape is not DeepDungeon.MechanicGeometry.SDCircle circle ||
                hazard.BlocksTerrain) return null;
            var delta = feet - new Vector2(circle.Center.X, circle.Center.Z);
            if (delta.Length() > circle.Radius + 2) continue;
            // The same heading must increase clearance from every nearby unengaged fitter.
            if (Vector2.Dot(delta, dir) < .35f * delta.Length()) return null;
            escape = true;
        }
        return escape ? dir : null;
    }

    internal static float? Heading(EncounterHintState? hints, DateTime now, float current)
    {
        bool locked = IsActive(hints, now);
        var active = hints?.ForbiddenDirections.Where(d => locked ? d.Activation >= now :
            d.Activation >= now.AddMilliseconds(-100) && d.Activation <= now.AddSeconds(1.5)).ToArray();
        if (active == null || active.Length == 0 || !float.IsFinite(current)) return null;
        bool Safe(float a) => active.All(d => MathF.Abs(MathF.IEEERemainder(a - d.Center.Rad, MathF.Tau)) > d.HalfWidth.Rad + .12f);
        if (locked && hints!.LockedFacing is { } back && Safe(back.Rad))
            return MathF.IEEERemainder(back.Rad, MathF.Tau);
        if (Safe(current)) return current;
        for (int i = 1; i <= 36; i++)
            foreach (int sign in new[] { 1, -1 })
            {
                float angle = current + sign * i * MathF.PI / 36;
                if (Safe(angle)) return MathF.IEEERemainder(angle, MathF.Tau);
            }
        return null;
    }
}
