using System.Numerics;
using DeepDungeon.Fsd.Dalamud.Movement;
using DeepDungeon.Fsd.Core.EurekaOrthos;
using FFXIVClientStructs.FFXIV.Client.Game.Event;
using MasterPlayer.MechanicRuntime;

namespace DeepDungeon.Fsd.Dalamud.Coord;

internal sealed partial class NavigationSurface
{
    private readonly EurekaChaseRecovery chaseRecovery = new();
    private long chaseWrites;
    private bool chasingWaypoint;
    internal Action<ulong>? OnEurekaStall { get; init; }
    private ulong correctedTarget;
    private DateTime correctionAt;
    private int corrections;

    private void NoteEurekaCorrection(ulong id, DateTime now)
    {
        if (correctedTarget != id || (now-correctionAt).TotalSeconds > .25) corrections = 0;
        correctedTarget = id;
        correctionAt = now;
        corrections++;
    }

    private unsafe bool PrepareEurekaChase(DateTime now, Vector3 player, Vector3 target, EncounterPlanningSnapshot? snap,
        ref INavigationGrid? map, NavigationRegionGoal? region, out Vector3 waypoint)
    {
        waypoint = default;
        bool wrote = chaseWrites != _nativeWrites;
        chaseWrites = _nativeWrites;
        string? change = null;
        bool pursuing = EurekaRuntime.Enabled && map != null && region != null && region == _attackRegion &&
            !region.Holding && snap == null && !_observed.ForcedMovement && !_observed.MovementLocked &&
            _observed.NativeInputAllowed == true && _observed.Displacement == null &&
            !MechanicExecutionState.ActionsBlocked && !MechanicExecutionState.MovementBlocked &&
            Service.LocalPlayer is { IsDead:false, IsCasting:false } && !GameState.DutyState.IsClientTransitioning;
        var framework = pursuing ? EventFramework.Instance() : null;
        var dd = framework == null ? null : framework->GetInstanceContentDeepDungeon();
        if (dd != null && dd->Floor % 10 != 0 && dd->Floor != 99 &&
            EurekaRuntime.TryRead(dd->DeepDungeonId, Service.ClientState.TerritoryType, dd->Floor,
                Environment.TickCount64, out var phase) &&
            phase.Phase is EurekaPhase.OpenPassage or EurekaPhase.FinishCombat &&
            EurekaRuntime.Frame is { } frame)
        {
            bool driving = wrote && _direct.Enabled && _nativeAppliedInput.LengthSquared() > .01f &&
                (now-_nativeWriteAtUtc).TotalSeconds is >= 0 and < .25;
            bool micro = corrections >= 3 && correctedTarget == region!.TargetId &&
                (now-correctionAt).TotalSeconds is >= 0 and < .25 && !UserMovementInput.IsActive;
            change = chaseRecovery.Update(map!,frame.Generation,now,_observed.Position,
                micro ? new(target.X,target.Z) : new(_nativeWriteDestination.X,_nativeWriteDestination.Z),
                driving || micro);
            if (change == "avoid-segment" && correctedTarget == region!.TargetId && corrections >= 3 &&
                (now-correctionAt).TotalSeconds < .75) OnEurekaStall?.Invoke(region.TargetId);
            map = chaseRecovery.Grid;
            if (change != null)
                _record("eureka-chase-recovery",new { floor = frame.Floor, step = change,
                    target = region!.TargetId, x = player.X, z = player.Z,
                    nextX = chaseRecovery.Waypoint?.X, nextZ = chaseRecovery.Waypoint?.Y });
        }
        else { chaseRecovery.Reset(); corrections = 0; }

        bool detour = chaseRecovery.Waypoint.HasValue;
        if (change != null || detour != chasingWaypoint)
        {
            InvalidatePlanning(now);
            DropRoute();
            ReleaseDirect();
            if (change == "reset") region!.ClearRejected();
        }
        chasingWaypoint = detour;
        if (chaseRecovery.Waypoint is not { } p) return false;
        waypoint = new(p.X,player.Y,p.Y);
        return true;
    }
}
