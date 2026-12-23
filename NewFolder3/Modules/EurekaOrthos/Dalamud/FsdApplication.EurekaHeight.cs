using DeepDungeon.Fsd.Core.EurekaOrthos;
using DeepDungeon.Fsd.Dalamud.GameState;
using DeepDungeon.Fsd.Runtime;
using DeepDungeon.Fsd.Dalamud.Runtime;
using FFXIVClientStructs.FFXIV.Client.Game.Event;
using global::Dalamud.Game.ClientState.Conditions;

namespace DeepDungeon.Fsd.Dalamud;

public sealed partial class FsdApplication
{
    // Called on the framework thread by the original Y-axis controller.
    public EurekaDecision ResolveEurekaHeight(bool automatic) => _module.ResolveEurekaHeight(automatic);
}

internal partial class FsdEngine
{
    private readonly EurekaHeightPolicy eurekaHeightPolicy = new();
    private (int Floor, EurekaPhase Phase, float Offset, bool Automatic) lastEurekaHeight;

    internal EurekaDecision ResolveEurekaHeight(bool automatic)
    {
        var facts = ReadEurekaHeightFacts();
        EurekaDecision? scheduled = EurekaRuntime.TryRead(facts.Dungeon, facts.Territory,
            facts.Floor, Environment.TickCount64, out var current) ? current : null;
        var height = eurekaHeightPolicy.Update(automatic, facts, scheduled);
        var signature = (facts.Floor, height.Phase, height.Offset, automatic);
        if (lastEurekaHeight != signature)
        {
            lastEurekaHeight = signature;
            EurekaDiagnostics.Record("eureka-height-state", new { automatic, floor = facts.Floor,
                phase = height.Phase.ToString(), height.Offset, active = height.OwnsFlow,
                source = scheduled.HasValue ? "mapped-scheduler" : "native-room-and-passage",
                facts.InitialRoomResolved, facts.PassageOpen, facts.InCombat });
        }
        // Never publish this decision to EurekaRuntime: height cannot authorize AI movement/targeting.
        return height;
    }

    private unsafe EurekaFacts ReadEurekaHeightFacts()
    {
        if (!IsRunActive || _ddHost?.Context is not { EntryReadyForDuty: true, StatusIsError: false,
                AttemptAborted: false, DutyFailureObserved: false, FarmingPlan.DungeonId: 3 } context ||
            !EurekaRuntime.Enabled || Service.LocalPlayer is not { IsDead: false } ||
            !context.Duty.IsInDuty || context.Duty.StateReadFailed || context.Duty.IsTransitioning ||
            DutyState.IsClientTransitioning || !PartyScenario.AllowsController()) return default;
        uint territory = Service.ClientState.TerritoryType;
        var ef = EventFramework.Instance();
        var dd = ef == null ? null : ef->GetInstanceContentDeepDungeon();
        if (dd == null || dd->DeepDungeonId != context.Duty.DungeonId || dd->Floor != context.Duty.Floor ||
            !EurekaFloorPolicy.Matches(dd->DeepDungeonId, territory, dd->Floor)) return default;
        int home = RoomGraph.GetHomeRoomIndex(dd), room = RoomGraph.GetLocalPlayerRoomIndex(dd);
        bool roomsReady = home is >= 0 and < RoomGraph.MaxRooms && room is >= 0 and < RoomGraph.MaxRooms;
        bool passage = DeepDungeonHelper.IsPassageOpen(dd);
        bool combat = Service.Condition[ConditionFlag.InCombat];
        bool fixedFloor = DeepDungeonFloorClassifier.Classify(3, dd->Floor) is DeepDungeonFloorKind.Boss or DeepDungeonFloorKind.Result;
        return new(true, true, fixedFloor || roomsReady || passage || combat, false, true,
            3, territory, dd->Floor, 0, false, false, roomsReady && home != room, passage, combat);
    }
}
