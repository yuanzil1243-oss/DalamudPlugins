using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud.GameState;
using DeepDungeon.Fsd.Dalamud.Runtime;
using DeepDungeon.Fsd.Runtime;

namespace DeepDungeon.Fsd.Dalamud;

public sealed partial class FsdApplication
{
    public float? ResolvePartyHeight() => _module.ResolvePartyHeight(CurrentDeepDungeonState);
    public void ObservePartyHeight(float? planned, float actual) => _module.ObservePartyHeight(planned, actual);
}

internal partial class FsdEngine
{
    private (long Order, int Floor, float Planned, float Actual)? observedPartyHeight;

    internal float? ResolvePartyHeight(in DeepDungeonStateSnapshot state)
    {
        if (dispatch is not { } task) return null;
        var scenario = PartyScenario.Current;
        bool ready = task.Released && !task.Cancelled && !task.Completed && invalidSince == 0 &&
            IsRunActive && !DutyState.IsClientTransitioning && Service.LocalPlayer is { IsDead: false } &&
            scenario is { Held: false, IsComplete: false } && scenario.Matches(task);
        float? phase = null;
#if NEWFOLDER3_U_MODULE
        if (task.Order.Dungeon == 3 && task.Order.Height.Mode == PartyHeightMode.Automatic)
        {
            var decision = ResolveEurekaHeight(ready);
            if (decision.OwnsFlow) phase = decision.Offset;
        }
#endif
        return PartyHeightPolicy.Resolve(task.Order.Height, task.Order.Dungeon, scenario?.Floor ?? 0, state, ready, phase);
    }

    internal void ObservePartyHeight(float? planned, float actual)
    {
        if (dispatch is not { } task || planned == null) { observedPartyHeight = null; return; }
        int floor = PartyScenario.Current?.Floor ?? 0;
        var key = (task.Order.Id, floor, planned.Value, actual);
        if (observedPartyHeight == key) return;
        observedPartyHeight = key;
        _ddHost?.Context?.RecordDiagnostic?.Invoke("party-height-state", new {
            protocol = PartyOrder.Prefix, task.Order.Dungeon, floor, task.Captain,
            mode = task.Order.Height.Mode.ToString(), task.Order.Height.Tenths, planned, actual });
    }
}
