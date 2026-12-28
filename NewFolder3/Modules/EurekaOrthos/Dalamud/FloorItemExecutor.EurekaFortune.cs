using DeepDungeon.Fsd.Core;
using FFXIVClientStructs.FFXIV.Client.Game.InstanceContent;
using DeepDungeon.Fsd.Core.EurekaOrthos;
using DeepDungeon.Fsd.Runtime;
using global::Dalamud.Game.ClientState.Conditions;

namespace DeepDungeon.Fsd.Dalamud.Runtime.Floor;

internal sealed partial class FloorItemExecutor
{
    private bool eurekaPassageOpened;

    // A coordination hold can hide the open passage from the movement policy.
    // Check the director itself again for late chest pickups and dispatch retries.
    internal static unsafe bool AllowsEurekaSerenity(uint slot, InstanceContentDeepDungeon* dd) =>
        slot != FloorInitPlanner.SerenityPomanderSlotIndex || dd->DeepDungeonId != 3 ||
        DeepDungeonFloorClassifier.Classify(3, dd->Floor) != DeepDungeonFloorKind.Mob ||
        !DeepDungeonHelper.IsPassageOpen(dd);

    partial void RestrictOptionalPomanderUse(uint slotIndex, ref bool allowed)
    {
        if (!allowed || _ctx.Duty.DungeonId != 3) return;
        var duty = _ctx.Duty;
        if (slotIndex == FloorInitPlanner.SerenityPomanderSlotIndex &&
            DeepDungeonFloorClassifier.Classify(3, duty.Floor) == DeepDungeonFloorKind.Mob)
        {
            allowed = !eurekaPassageOpened && !duty.PassageOpen && _phase is FloorPhase.FloorSetup or FloorPhase.FloorActive;
            return;
        }
        if (slotIndex == FloorInitPlanner.RaisingPomanderSlotIndex)
        {
            allowed = EurekaRaisingPolicy.Allows(duty.Floor, _pomanderManager.GetCount(slotIndex));
            return;
        }
        if (slotIndex == FloorInitPlanner.StrengthPomanderSlotIndex)
        {
            allowed = EurekaStrengthPolicy.Allows(duty.DungeonId, duty.Floor, _pomanderManager.GetCount(slotIndex));
            return;
        }
        if (slotIndex != FloorInitPlanner.FortunePomanderSlotIndex) return;
        var floor = _ctx.Knowledge.Floor;
        bool initialRoom = _getPhase() == FloorPhase.FloorSetup;
        if (!initialRoom && floor != null && EurekaRuntime.Frame?.Generation == floor.Generation &&
            EurekaRuntime.TryRead(3, Service.ClientState.TerritoryType, duty.Floor,
                Environment.TickCount64, out var decision))
            initialRoom = decision.Phase == EurekaPhase.InitialRoom;
        bool ready = !_disposed && _ctx is { EntryReadyForDuty: true, StatusIsError: false,
            AttemptAborted: false, DutyFailureObserved: false, FarmingPlan.DungeonId: 3 } &&
            duty.IsInDuty && !duty.IsTransitioning && !duty.StateReadFailed &&
            floor is { DungeonId: 3 } && floor.Floor == duty.Floor &&
            Service.LocalPlayer is { IsDead: false } && PartyScenario.AllowsController(sharedItem: true);
        allowed = floor?.WasPomanderUseConfirmed(slotIndex) != true &&
            EurekaFortunePolicy.AllowsUse(slotIndex, new(3, Service.ClientState.TerritoryType,
            duty.Floor, EurekaRuntime.Enabled, ready, initialRoom, duty.PassageOpen,
            Service.Condition[ConditionFlag.InCombat]));
    }
}
