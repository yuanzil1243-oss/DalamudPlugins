using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Conditions;
using DeepDungeon.Fsd.Core.EurekaOrthos;
using DeepDungeon.Fsd.Dalamud;
using DeepDungeon.Fsd.Runtime;
using FFXIVClientStructs.FFXIV.Client.Game.Event;
using OmenTools;

namespace NewFolder3;

internal sealed unsafe partial class YAxisAdjustController
{
    private bool eurekaOwnsHeight;
    // Packet callbacks must observe one complete height decision, never a mix
    // of the previous floor's offset and the new floor's identity/timestamp.
    private EurekaFrame? eurekaHeightFrame;
    private string? eurekaExportNotice;
    internal Func<bool> EurekaRunActive { private get; set; } = static () => false;

    internal float EffectiveEurekaOffset
    {
        get
        {
            if (_disposed) return 0;
            var framework = EventFramework.Instance();
            var dd = framework == null ? null : framework->GetInstanceContentDeepDungeon();
            bool liveU = dd != null && dd->DeepDungeonId == 3;
            if (!liveU) return eurekaOwnsHeight ? 0 : _configuration.MovementYSubtract;
            // The original checkbox is the only automatic-height switch. When
            // disabled, the original slider/buttons remain usable in U too.
            if (!_configuration.AutoYAxisAdjustment) return _configuration.MovementYSubtract;
            if (!eurekaOwnsHeight || !EurekaRuntime.Enabled || !EurekaRunActive() || _objects.LocalPlayer is not { IsDead: false } ||
                _configuration.MovementYDisableInParty && _party.Length > 1) return 0;
            var conditions = DService.Instance().Condition;
            if (conditions[ConditionFlag.BetweenAreas] || conditions[ConditionFlag.BetweenAreas51] ||
                conditions[ConditionFlag.WatchingCutscene] || conditions[ConditionFlag.OccupiedInCutSceneEvent]) return 0;
            var frame = Volatile.Read(ref eurekaHeightFrame);
            long now = Environment.TickCount64;
            return frame is { Decision.OwnsFlow: true } && dd != null && EurekaFloorPolicy.Matches(dd->DeepDungeonId,
                DService.Instance().ClientState.TerritoryType, dd->Floor) &&
                frame.Territory == DService.Instance().ClientState.TerritoryType &&
                frame.Floor == dd->Floor && now >= frame.At && now - frame.At <= 1000
                ? frame.Decision.Offset : 0;
        }
    }

    internal void UpdateEurekaHeight(FsdApplication application)
    {
        var state = application.CurrentDeepDungeonState;
        bool previousOwner = eurekaOwnsHeight;
        eurekaOwnsHeight = state.DungeonId == 3 && state.IsInDeepDungeonTerritory;
        if (previousOwner != eurekaOwnsHeight) _lastPolicyRevision = -1;
        var decision = application.ResolveEurekaHeight(_configuration.AutoYAxisAdjustment);
        bool active = eurekaOwnsHeight && _configuration.AutoYAxisAdjustment &&
            state.IsValid && state.IsInDuty && !state.IsTransitioning && decision.OwnsFlow &&
            !(_configuration.MovementYDisableInParty && _party.Length > 1);
        Volatile.Write(ref eurekaHeightFrame, active ? new EurekaFrame(
            DService.Instance().ClientState.TerritoryType, state.Floor, 0, decision, Environment.TickCount64) : null);
        if (!_configuration.AutoYAxisAdjustment || !eurekaOwnsHeight && !previousOwner) return;
        float offset = active ? decision.Offset : 0;
        // Use the original setting, packet hook and head label. Update only on
        // a real value change, exactly as the original automatic control does.
        if (_configuration.MovementYSubtract != offset) SetOffset(offset);
    }

    internal void DrawEurekaSettings(FsdApplication application)
    {
        var settings = _configuration.Eureka ??= new();
        bool steadyLoot = settings.SteadyChestStrategy;
        if (ImGui.Checkbox("稳健的箱子策略##eureka_steady_chest_strategy", ref steadyLoot))
        {
            settings.SteadyChestStrategy = EurekaRuntime.SteadyChestStrategy = steadyLoot;
            _configuration.Save(_configuration.Fsd);
        }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("开启后，门开了也会继续搜遍全层，尽量开完你勾选的箱子。\n关闭后，优先下楼，顺路开箱，时间紧就少绕路。\n强化不高、药不多时，推荐开启。");
        if (ImGui.Button("导出U宫日志##eureka_export"))
        {
            try { eurekaExportNotice = "已导出：" + application.ExportEurekaLogs(); }
            catch (Exception error) { eurekaExportNotice = "导出失败：" + error.Message; }
        }
        if (eurekaExportNotice != null) ImGui.TextWrapped(eurekaExportNotice);
    }
}
