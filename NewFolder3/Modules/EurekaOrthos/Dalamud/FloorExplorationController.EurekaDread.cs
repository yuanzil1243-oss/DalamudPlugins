using System.Numerics;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Core.EurekaOrthos;
using DeepDungeon.Fsd.Dalamud.Actions;
using DeepDungeon.Fsd.Dalamud.GameState;
using DeepDungeon.Fsd.Dalamud.Movement;
using DeepDungeon.Fsd.Dalamud.Runtime.Helpers;
using DeepDungeon.Fsd.Dalamud.Runtime.Navigation;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Game.ClientState.Objects.Types;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.InstanceContent;

namespace DeepDungeon.Fsd.Dalamud.Runtime.Floor;

internal sealed partial class FloorExplorationController
{
    private readonly record struct DreadSnapshot(uint Base, uint Name, uint Entity, nint Address, uint MaxHp, uint Hp)
    {
        internal static DreadSnapshot Capture(IBattleChara mob) =>
            new(mob.BaseId, mob.NameId, mob.EntityId, mob.Address, mob.MaxHp, mob.CurrentHp);
        internal bool Matches(IBattleChara mob) => this == (Capture(mob) with { Hp = Hp });
    }

    private readonly EurekaDreadPolicy eurekaDread = new();
    private Dictionary<ulong, DreadSnapshot>? dreadBeforeStorm;
    private DreadSnapshot dreadIdentity;
    private uint dreadSlot;
    private int stormCountBefore;
    private bool eurekaStormDispatched;
    private bool noRegenCheckLogged;
    private ulong stormCandidate;

    internal unsafe void TryUseEurekaFinalItems(InstanceContentDeepDungeon* dd)
    {
        if (DungeonId != 3 || Floor is < 91 or > 98 || Kind != FloorRuntimeKind.Normal ||
            dd == null || dd->DeepDungeonId != 3 || dd->Floor != Floor || IsDisposed ||
            _ctx is not { EntryReadyForDuty: true, StatusIsError: false, AttemptAborted: false,
                DutyFailureObserved: false, FarmingPlan.DungeonId: 3 } ||
            !_ctx.Duty.IsInDuty || _ctx.Duty.IsTransitioning || _ctx.Duty.StateReadFailed ||
            _ctx.Duty.Floor != Floor || _ctx.Duty.PassageOpen || !EurekaRuntime.Enabled ||
            !EurekaFloorPolicy.Matches(3, Service.ClientState.TerritoryType, Floor) ||
            Service.LocalPlayer is not { IsDead: false } || !PartyScenario.AllowsController(sharedItem: true) ||
            _phase is not (FloorPhase.FloorSetup or FloorPhase.FloorActive)) return;

        bool combat = Service.Condition[ConditionFlag.InCombat];
        // Renew selection each idle frame. Aggro evidence may lag the combat flag.
        ulong candidate = stormCandidate;
        if (!combat) stormCandidate = 0;
        if (ItemUse.Pending != null || ItemUse.DispatchedThisUpdate || UserMovementInput.IsActive ||
            _navigation?.NeedsSafetyPlan == true || MasterPlayer.MechanicRuntime.MechanicExecutionState.ActionsBlocked ||
            !CanAttemptPomanderUse()) return;

        const uint serenity = FloorInitPlanner.SerenityPomanderSlotIndex;
        if (EurekaFinalItems.SpendSerenity(DungeonId, Floor, _pomanderManager.GetCount(serenity),
                HasHarmfulFloorEffect(dd), _ctx.Duty.PassageOpen) &&
            _ctx.Knowledge.Floor?.WasPomanderUseConfirmed(serenity) != true &&
            TryUsePomander(serenity, dd, "U remaining normal floors covered by Serenity", FloorItemUsePurpose.Progression))
            return;

        if (!combat || candidate == 0 || eurekaStormDispatched || _phase != FloorPhase.FloorActive ||
            CombatTargetingHelpers.GetBattleCharaByGameObjectId(candidate) is not IBattleNpc
                { IsTargetable: true, IsDead: false, CurrentHp: > 9 } mob ||
            !EurekaFinalItems.StormReady(DungeonId, Service.ClientState.TerritoryType, Floor, mob.BaseId, mob.NameId,
                candidate, mob.GameObjectId, combat, EnemyChaseHelper.IsAggroedToPlayer(mob.GameObjectId),
                mob.StatusList.Any(s => s.StatusId == EurekaCombatGate.DreadBeastAura), _ctx.Duty.PassageOpen) ||
            !TryFindVortex(dd, out uint slot) || _ctx.Knowledge.Floor?.WasPomanderUseConfirmed(slot) == true ||
            !TryUsePomander(slot, dd, "U timed pull confirmed in combat: Storms")) return;

        eurekaStormDispatched = true;
        stormCandidate = 0;
        RecordReplayEvent("eureka-aggro-storm", new { floor = Floor, target = candidate, mob.NameId, slot });
    }

    private unsafe bool IsEurekaNoRegenOpening(InstanceContentDeepDungeon* dd)
    {
        // DeepDungeonBan row 4 is the floor's HP auto-recovery penalty.
        return !IsDisposed && DungeonId == 3 && Kind == FloorRuntimeKind.Normal && _phase == FloorPhase.FloorActive &&
            dd != null && dd->DeepDungeonId == 3 && dd->Floor == Floor &&
            _ctx is { EntryReadyForDuty: true, StatusIsError: false, AttemptAborted: false,
                DutyFailureObserved: false, FarmingPlan: { DungeonId: 3 } } &&
            EurekaFinalItems.NoRegenStorm(_ctx.FarmingPlan, PartyScenario.Current != null, dd->DeepDungeonBanId,
                _ctx.Duty.PassageOpen || DeepDungeonHelper.IsPassageOpen(dd)) &&
            !_ctx.Token.IsCancellationRequested && _ctx.Duty.IsInDuty && !_ctx.Duty.IsTransitioning &&
            !_ctx.Duty.StateReadFailed && _ctx.Duty.DungeonId == 3 && _ctx.Duty.Floor == Floor &&
            Service.LocalPlayer is { IsDead: false } && PartyScenario.AllowsController(sharedItem: true) &&
            EurekaRuntime.TryRead(3, Service.ClientState.TerritoryType, Floor, Environment.TickCount64, out var frame) &&
            frame.Phase == EurekaPhase.OpenPassage && frame.AllowNewTargets;
    }

    internal unsafe bool TryUseEurekaStormForNoRegen(InstanceContentDeepDungeon* dd)
    {
        if (eurekaStormDispatched || !IsEurekaNoRegenOpening(dd)) return false;
        bool found = TryFindVortex(dd, out var slot);
        var count = found ? dd->Items[(int)slot].Count : 0;
        bool manual = UserMovementInput.IsActive;
        bool unsafeNow = _navigation?.NeedsSafetyPlan == true || MasterPlayer.MechanicRuntime.MechanicExecutionState.ActionsBlocked;
        if (!noRegenCheckLogged)
        {
            noRegenCheckLogged = true;
            RecordReplayEvent("eureka-no-regen-check", new { floor = Floor, mode = _ctx.FarmingPlan!.DisplayName,
                found, count, usable = found && dd->Items[(int)slot].IsUsable, manual, unsafeNow });
        }
        if (!found || count == 0 || manual || unsafeNow || _ctx.Knowledge.Floor?.WasPomanderUseConfirmed(slot) == true)
            return false;

        // Descent runs use the floor-wide item without opting into a detour for a dread beast.
        Dictionary<ulong, DreadSnapshot>? candidates = null;
        if (NormalGraph != null && (_ctx.FarmingPlan!.FreeExploration || PartyScenario.Current != null))
        {
            candidates = new();
            foreach (var mob in Service.GameObjects.OfType<IBattleNpc>())
                if (IsLivingDread(mob))
                    candidates.TryAdd(mob.GameObjectId, DreadSnapshot.Capture(mob));
        }
        if (!Items.TryUsePomander(slot, dd, "U no natural HP regeneration: Storms before passage")) return false;
        eurekaStormDispatched = true;
        CancelCoordMovement();
        bool floorNotice = _chatWatchers?.HasEurekaDreadNotice(Floor) == true;
        if (candidates != null && (floorNotice || candidates.Count > 0))
        {
            dreadBeforeStorm = candidates;
            dreadSlot = slot;
            stormCountBefore = count;
            eurekaDread.StormDispatched(Environment.TickCount64);
        }

        var data = new { floor = Floor, slot, ban = dd->DeepDungeonBanId, floorNotice,
            eliteCandidates = dreadBeforeStorm?.Count ?? 0 };
        RecordReplayEvent("eureka-no-regen-storm", data);
        EurekaDiagnostics.Record("eureka-no-regen-storm", data);
        return true;
    }

    private static bool IsLivingDread(IBattleNpc mob) =>
        mob.ObjectKind == ObjectKind.BattleNpc && (BattleNpcSubKind)mob.SubKind == BattleNpcSubKind.Combatant &&
        mob is { IsTargetable: true, IsDead: false, CurrentHp: > 0, Address: not 0 } &&
        mob.StatusList.Any(s => s.StatusId == EurekaCombatGate.DreadBeastAura);

    internal unsafe bool TickEurekaDread(InstanceContentDeepDungeon* dd)
    {
        if (dreadBeforeStorm == null && !eurekaDread.Active) return false;
        if (!IsEurekaNoRegenOpening(dd) || NormalGraph == null || UserMovementInput.IsActive ||
            _navigation?.NeedsSafetyPlan == true || MasterPlayer.MechanicRuntime.MechanicExecutionState.ActionsBlocked ||
            Service.LocalPlayer is not { IsDead: false } player)
        { CancelEurekaDread("scope-manual-or-mechanic"); return false; }

        long now = Environment.TickCount64;
        if (!eurekaDread.Active)
        {
            if (!eurekaDread.CanObserveStorm(now) || dreadBeforeStorm is not { } candidates)
            { CancelEurekaDread("no-eligible-elite-after-storm"); return false; }
            if (!TryFindVortex(dd, out var slot) || slot != dreadSlot ||
                dd->Items[(int)slot].Count >= stormCountBefore ||
                _ctx.Knowledge.Floor?.WasPomanderUseConfirmed(slot) != true || Service.Condition[ConditionFlag.InCombat])
                return false;

            bool floorNotice = _chatWatchers?.HasEurekaDreadNotice(Floor) == true;
            var candidate = Service.GameObjects.OfType<IBattleNpc>().Where(IsLivingDread)
                .Select(mob => (Mob: mob, Before: candidates.TryGetValue(mob.GameObjectId, out var before)
                    ? (DreadSnapshot?)before : null))
                .Where(pair => (!pair.Before.HasValue || pair.Before.Value.Matches(pair.Mob)) &&
                    EurekaDreadPolicy.CanIdentifyCollapsedElite(pair.Before?.Hp, pair.Mob.CurrentHp, floorNotice))
                .OrderBy(pair => Vector3.DistanceSquared(pair.Mob.Position, player.Position))
                .FirstOrDefault(pair => EurekaDreadFinisher.TryChoose(pair.Mob, out _, out _, requireInRange: false));
            var elite = candidate.Mob;
            if (elite == null ||
                !eurekaDread.Begin(dd->DeepDungeonBanId == 4, true, elite.GameObjectId, candidate.Before?.Hp,
                    elite.CurrentHp, now, floorNotice)) return false;

            dreadIdentity = DreadSnapshot.Capture(elite);
            dreadBeforeStorm = null;
            CancelCoordMovement();
            DreadEvent("storm-elite-found", new { target = elite.GameObjectId, hpBefore = candidate.Before?.Hp, elite.CurrentHp,
                floorNotice });
        }

        var target = CombatTargetingHelpers.GetBattleCharaByGameObjectId(eurekaDread.Target);
        if (target is not IBattleNpc mob || !dreadIdentity.Matches(mob) ||
            !mob.IsDead && mob.CurrentHp != 0 && !IsLivingDread(mob))
        { CancelEurekaDread("target-identity-changed"); return false; }
        if (Service.GameObjects.OfType<IBattleNpc>().Any(other => other.GameObjectId != mob.GameObjectId &&
            !other.IsDead && EnemyChaseHelper.IsAggroedToPlayer(other.GameObjectId)))
        { CancelEurekaDread("other-hostile-aggro"); return false; }

        var manager = ActionManager.Instance();
        uint action = 0;
        bool canFinish = manager != null && manager->AnimationLock <= .05f && !manager->ActionQueued && !player.IsCasting &&
            EurekaDreadFinisher.TryChoose(mob, out action, out var range) &&
            CombatPositionNavigation.CheckAttack(player.Position, mob.Position, range).Allowed;
        var command = eurekaDread.Update(now, mob.GameObjectId, mob.CurrentHp, mob.IsDead, canFinish);
        switch (command)
        {
            case EurekaDreadCommand.Approach:
                if (!EurekaDreadFinisher.TryChoose(mob, out _, out var approachRange, requireInRange: false))
                {
                    // A GCD or the item's animation lock can temporarily prevent a hit.
                    // Wait in place within the same short window.
                    _navigation?.Cancel();
                    return true;
                }
                _status = "U宫：寻找大漩涡压血后的精英怪";
                EnsureCoordScope(dd);
                var nav = _navigation!.NavigateToAttack(mob.GameObjectId, mob.Position, player.Position, approachRange);
                if (nav is NavigationState.Failed or NavigationState.StuckGiveUp)
                { CancelEurekaDread("no-safe-route"); return false; }
                return true;
            case EurekaDreadCommand.Finish:
                _navigation?.Cancel();
                if (!EurekaDreadPolicy.IsCollapsed(mob.CurrentHp))
                { CancelEurekaDread("elite-recovered"); return false; }
                eurekaDread.FinisherDispatched(now);
                bool accepted = FsdActionExecutor.TryUseAction(ActionType.Action, action, mob.GameObjectId, requireReady: true);
                DreadEvent("storm-elite-finisher", new { target = mob.GameObjectId, mob.CurrentHp, action, accepted });
                if (accepted) return true;
                CancelEurekaDread("finisher-rejected");
                return false;
            case EurekaDreadCommand.Complete:
                DreadEvent("death-confirmed", new { target = mob.GameObjectId });
                ReleaseEurekaDread();
                return false;
            case EurekaDreadCommand.Abort:
                DreadEvent("storm-elite-abort", new { target = mob.GameObjectId, mob.CurrentHp,
                    reason = mob.CurrentHp > 9 ? "elite-recovered" : "timeout-or-unconfirmed" });
                ReleaseEurekaDread();
                return false;
            default:
                return true;
        }
    }

    internal void CancelEurekaDread(string reason)
    {
        EndCloneHunt(reason);
        if (eurekaDread.Active)
            DreadEvent("cancelled", new { target = eurekaDread.Target, reason });
        ReleaseEurekaDread();
    }

    private void ReleaseEurekaDread()
    {
        if (eurekaDread.Active) _navigation?.Cancel();
        eurekaDread.End();
        dreadBeforeStorm = null;
    }

    private void DreadEvent(string state, object details)
    {
        var data = new { floor = Floor, generation = Generation, state, details };
        RecordReplayEvent("eureka-dread-transaction", data);
        EurekaDiagnostics.Record("eureka-dread-transaction", data);
    }

    internal static unsafe bool TryFindVortex(InstanceContentDeepDungeon* dd, out uint slot)
    {
        slot = 0;
        if (dd == null || dd->DeepDungeonId != 3) return false;
        // DeepDungeonItem row 21 is Vortex. The director slot is NOT its Excel row index.
        for (int i = 0; i < dd->Items.Length; i++)
            if (dd->Items[i].ItemId == 21) { slot = (uint)i; return true; }
        return false;
    }
}
