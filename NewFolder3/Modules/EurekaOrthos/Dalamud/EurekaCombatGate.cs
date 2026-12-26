using DeepDungeon.Fsd.Core.EurekaOrthos;
using Dalamud.Game.ClientState.Objects.Types;

namespace DeepDungeon.Fsd.Dalamud.Runtime;

internal static class EurekaCombatGate
{
    // Same language-independent aura used by the existing deep-dungeon mechanic module.
    internal const uint DreadBeastAura = 2056;

    internal static bool TimedPull(RunContext context, IBattleChara target) =>
        EurekaThreatPolicy.IsTimedPull(context.Duty.DungeonId, Service.ClientState.TerritoryType,
            context.Duty.Floor, target.BaseId, target.NameId) ||
        context.Duty.DungeonId == 3 &&
        EurekaCounter.DeferPull(context.Duty.DungeonId, Service.ClientState.TerritoryType,
            context.Duty.Floor, Service.LocalPlayer?.ClassJob.RowId ?? 0, target.BaseId, target.NameId);

    internal static bool IsSecondaryPull(RunContext context, IBattleChara target) =>
        TimedPull(context, target) || EurekaThreatPolicy.IsSecondaryPull(context.Duty.DungeonId, Service.ClientState.TerritoryType,
            context.Duty.Floor, target.BaseId, target.NameId);

    internal static bool Allows(RunContext context, IBattleChara target) =>
        AllowsGeneralPull(context, target) &&
        !(EurekaThreatPolicy.AmphibianRooms(context.Duty.DungeonId, Service.ClientState.TerritoryType, context.Duty.Floor) &&
            context.EurekaDeferredAmphibians.Contains(target.GameObjectId)) &&
        (!IsSecondaryPull(context, target) ||
            !context.Duty.PassageOpen && context.EurekaSecondaryPullTargetId == target.GameObjectId &&
            context.ClearingTargetId == target.GameObjectId);

    internal static bool AllowsSecondaryPull(RunContext context, IBattleChara target) =>
        !context.Duty.PassageOpen && IsSecondaryPull(context, target) && AllowsGeneralPull(context, target) &&
        !context.IsPullExcluded(target);

    private static bool AllowsGeneralPull(RunContext context, IBattleChara target) =>
        Allows(context) &&
        !(EurekaThreatPolicy.AmphibianRooms(context.Duty.DungeonId, Service.ClientState.TerritoryType, context.Duty.Floor) &&
            target.StatusList.Any(s => s.StatusId == EurekaThreatPolicy.EvasionUp)) &&
        (context.Duty.DungeonId != 3 || context.Duty.IsBossFloor ||
            !target.StatusList.Any(status => status.StatusId == DreadBeastAura)) &&
        !(context.Duty.DungeonId == 3 &&
            (context.EurekaSinglePullFloor == context.Duty.Floor || IsSecondaryPull(context, target)) &&
            Service.Condition[global::Dalamud.Game.ClientState.Conditions.ConditionFlag.InCombat]) &&
        !(context.Duty.DungeonId == 3 && EurekaThreatPolicy.DeferAdditionalPull(context.Duty.DungeonId,
            Service.ClientState.TerritoryType, context.Duty.Floor,
            Service.Condition[global::Dalamud.Game.ClientState.Conditions.ConditionFlag.InCombat])) &&
        EurekaRangedPullRuntime.Allows(context, target);

    internal static bool Allows(RunContext context)
    {
        var duty = context.Duty;
        if (duty.DungeonId != 3) return true;
        if (!context.EntryReadyForDuty || !EurekaRuntime.Enabled || duty.IsTransitioning || duty.StateReadFailed ||
            !EurekaFloorPolicy.Matches(duty.DungeonId, Service.ClientState.TerritoryType, duty.Floor)) return false;
        if (duty.IsBossFloor) return true;
        return EurekaRuntime.TryRead(duty.DungeonId, Service.ClientState.TerritoryType, duty.Floor,
            Environment.TickCount64, out var decision) && decision.AllowNewTargets;
    }
}
