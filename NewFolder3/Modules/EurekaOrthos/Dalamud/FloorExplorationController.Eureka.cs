using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Core.EurekaOrthos;
using DeepDungeon.Fsd.Dalamud.Movement;
using System.Numerics;
using global::Dalamud.Game.ClientState.Objects.Types;
using DeepDungeon.Fsd.Dalamud.Runtime.Helpers;
using DeepDungeon.Fsd.Dalamud.Runtime.Navigation;

namespace DeepDungeon.Fsd.Dalamud.Runtime.Floor;

internal sealed partial class FloorExplorationController
{
    // Boss floors do not run the ordinary-room scheduler that publishes height
    // phases. Publish only after the shared floor controller validates this run.
    internal unsafe void RefreshEurekaBossAuthorization(
        FFXIVClientStructs.FFXIV.Client.Game.InstanceContent.InstanceContentDeepDungeon* dd)
    {
        if (DungeonId != 3 || Kind != FloorRuntimeKind.Boss) return;
        if (IsDisposed || !EurekaRuntime.Enabled || dd == null || dd->DeepDungeonId != 3 ||
            dd->Floor != Floor || !EurekaFloorPolicy.Matches(3, Service.ClientState.TerritoryType, Floor) ||
            _ctx is not { EntryReadyForDuty: true, StatusIsError: false, AttemptAborted: false,
                DutyFailureObserved: false, FarmingPlan.DungeonId: 3 } ctx ||
            !ctx.Duty.IsInDuty || ctx.Duty.IsTransitioning || ctx.Duty.StateReadFailed ||
            ctx.Duty.DungeonId != 3 || ctx.Duty.Floor != Floor ||
            Service.LocalPlayer is not { IsDead: false } || !PartyScenario.AllowsController())
        { EurekaRuntime.Release(Generation); return; }
        EurekaRuntime.Publish(new(Service.ClientState.TerritoryType, Floor, Generation,
            new(EurekaPhase.Boss, 0, true, false), Environment.TickCount64));
    }

    private bool EurekaAllowNewTargets(bool requested)
    {
        if (DungeonId != 3) return requested;
        return requested && EurekaRuntime.TryRead(DungeonId, Service.ClientState.TerritoryType,
            Floor, Environment.TickCount64, out var decision) && decision.AllowNewTargets;
    }

    private readonly EurekaTargetWait eurekaWait = new();
    private readonly EurekaPullSteel pullSteel = new();
    private bool preparingPullSteel;

    private unsafe bool ReadyForEurekaPull(ulong id)
    {
        if (_scopeDd == null || CombatTargetingHelpers.GetBattleCharaByGameObjectId(id) is not { } mob)
            return false;
        if (!EurekaThreatPolicy.NeedsPullSteel(DungeonId, Service.ClientState.TerritoryType,
                Floor, mob.BaseId, mob.NameId)) return true;
        const uint slot = FloorInitPlanner.SteelPomanderSlotIndex;
        long now = Environment.TickCount64;
        bool active = HasLocalPlayerStatus(SteelStatusId) || _pomanderManager.IsActive(slot);
        int stock = _pomanderManager.GetCount(slot);
        bool allowed = FloorItemExecutor.CanUsePomanderOnFloor(slot, _scopeDd) &&
            Items.IsPomanderAvailableForFloorUse(slot);
        bool ready = ItemUse.Pending == null && !ItemUse.DispatchedThisUpdate &&
            !UserMovementInput.IsActive && _navigation?.NeedsSafetyPlan != true &&
            !MasterPlayer.MechanicRuntime.MechanicExecutionState.ActionsBlocked && CanAttemptPomanderUse();
        var step = pullSteel.Decide(id, now, active, stock, allowed, ready);
        if (step == EurekaSteelStep.Engage)
        {
            _ctx.EurekaSinglePullFloor = Floor;
            return true;
        }
        preparingPullSteel = true;
        if (step == EurekaSteelStep.Dispatch &&
            _pomanderManager.GetCount(slot) > EurekaPullSteel.BossReserve &&
            TryUsePomander(slot, _scopeDd, "U high-floor pull steel, reserve one for boss"))
        {
            pullSteel.Sent(now);
            RecordReplayEvent("eureka-pull-steel", new { floor = Floor, target = id, mob.NameId, stock });
        }
        return false;
    }

    private EnemyChaseTarget? ResolveEurekaTargetWait(Vector3 position, float range,
        Func<IBattleChara, bool>? canEngage, EnemyChaseAcquisitionFailure reason)
    {
        var target = SelectEurekaSecondaryPull(position, range, canEngage, timed: true);
        if (eurekaWait.JustExpired)
        {
            RecordReplayEvent("eureka-target-wait", new { floor = Floor, seconds = 60,
                reason = reason.ToString(), target = target?.GameObjectId });
            if (target == null && !preparingPullSteel)
                Service.Chat.Print($"[U宫] {Floor} 层连续 60 秒无可接战目标，继续巡查。");
        }
        if (target != null && _ctx.EurekaSecondaryPullTargetId != 0)
        {
            if (eurekaWait.LockedTarget == 0)
                RecordReplayEvent("eureka-timed-pull", new { floor = Floor, target = target.Value.GameObjectId });
            eurekaWait.LockTarget(target.Value.GameObjectId);
            if (Floor is >= 91 and <= 98) stormCandidate = target.Value.GameObjectId;
            _ctx.EurekaSinglePullFloor = Floor;
        }
        else
        {
            // A normal, directly attackable candidate preempts the exception.
            if (target != null) eurekaWait.Update(Environment.TickCount64, true, false, false, true);
            eurekaWait.LockTarget(0);
        }
        return target;
    }

    private unsafe EnemyChaseTarget? SelectEurekaSecondaryPull(Vector3 position, float range,
        Func<IBattleChara, bool>? canEngage, bool timed = false)
    {
        if (_scopeDd == null || _scopeDd->DeepDungeonId != 3 || _scopeDd->Floor != Floor ||
            _ctx is not { StatusIsError: false, AttemptAborted: false, DutyFailureObserved: false }) return null;

        bool CanAttackFromHere(IBattleChara actor) => CombatPositionNavigation.CheckAttack(position, actor.Position, range).Allowed;
        bool Available(IBattleChara actor) => actor.CurrentHp > 0 && !_ctx.IsCombatTargetSuppressed(actor.GameObjectId) &&
            canEngage?.Invoke(actor) != false;
        // Rooms may be unbound during corridor travel. Give a normal target
        // already in range and sight a chance before opening the secondary list.
        var primary = CombatTargetingHelpers.PickNearestHostile(range, out _, actor =>
            Available(actor) && _ctx.IsNewCombatTargetAllowed(actor) && CanAttackFromHere(actor));
        if (primary != null) return new(primary.GameObjectId, primary.Position);

        bool Eligible(IBattleChara actor) => Available(actor) &&
            (timed ? EurekaThreatPolicy.IsTimedPull(DungeonId, Service.ClientState.TerritoryType,
                Floor, actor.BaseId, actor.NameId) && (eurekaWait.LockedTarget == 0 || eurekaWait.LockedTarget == actor.GameObjectId)
                : EurekaThreatPolicy.IsSecondaryPull(DungeonId, Service.ClientState.TerritoryType,
                    Floor, actor.BaseId, actor.NameId)) &&
            EurekaCombatGate.AllowsSecondaryPull(_ctx, actor);
        var target = _chaseHelper.GetFallbackClearingTarget(_scopeDd, NormalGraph, LastObservedRoomIndex, position, Eligible);
        if (target == null &&
            CombatTargetingHelpers.PickNearestHostile(range, out _, actor => Eligible(actor) && CanAttackFromHere(actor)) is { } nearby)
            target = new(nearby.GameObjectId, nearby.Position);
        if (target is { } chosen && !ReadyForEurekaPull(chosen.GameObjectId)) return null;
        _ctx.EurekaSecondaryPullTargetId = target?.GameObjectId ?? 0;
        return target;
    }

    private ulong eurekaPriorityTarget;

    private Func<IBattleChara, bool>? EurekaPrioritizeThreats(Vector3 position, float range,
        Func<IBattleChara, bool>? original)
    {
        var ctx = _ctx;
        IBattleChara? best = null;
        EurekaThreatRank rank = default;
        if (ctx is { EntryReadyForDuty: true, StatusIsError: false, AttemptAborted: false } &&
            !ctx.Duty.IsTransitioning && !ctx.Duty.StateReadFailed && !ctx.Duty.IsBossFloor &&
            EurekaRuntime.TryRead(DungeonId, Service.ClientState.TerritoryType, Floor,
                Environment.TickCount64, out var decision) &&
            EurekaThreatPolicy.Applies(DungeonId, Service.ClientState.TerritoryType, Floor, decision))
        {
            foreach (var obj in Service.GameObjects)
            {
                if (obj is not IBattleNpc { IsTargetable: true, IsDead: false, CurrentHp: > 0 } npc ||
                    !EurekaRangedPullPolicy.NeedsGuard(DungeonId, Service.ClientState.TerritoryType, Floor, npc.BaseId, npc.NameId) ||
                    npc.StatusList.Any(s => s.StatusId == EurekaCombatGate.DreadBeastAura) ||
                    ctx.IsCombatTargetSuppressed(npc.GameObjectId) || original?.Invoke(npc) == false ||
                    !EnemyChaseHelper.IsAggroedToPlayer(npc.GameObjectId)) continue;
                var delta = npc.Position - position;
                var candidate = new EurekaThreatRank(npc.CurrentHp, delta.X * delta.X + delta.Z * delta.Z, npc.GameObjectId);
                if (best != null && !candidate.Precedes(rank)) continue;
                // Do not turn priority into a distant pull or bypass upstream sight/range checks.
                if (!CombatPositionNavigation.CheckAttack(position, npc.Position, range).Allowed) continue;
                best = npc;
                rank = candidate;
            }
        }
        ulong id = best?.GameObjectId ?? 0;
        if (id != eurekaPriorityTarget)
        {
            eurekaPriorityTarget = id;
            var data = new { floor = Floor, targetId = id, baseId = best?.BaseId,
                nameId = best?.NameId, name = best?.Name.TextValue, hp = best?.CurrentHp,
                reason = id == 0 ? "upstream-ranking-restored" : "high-phase-risk-already-aggroed" };
            RecordReplayEvent("eureka-threat-priority", data);
            EurekaDiagnostics.Record("eureka-threat-priority", data);
        }
        return id == 0 ? original : actor => actor.GameObjectId == id && original?.Invoke(actor) != false;
    }
}
