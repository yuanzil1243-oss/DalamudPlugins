using Dalamud.Game.ClientState.Objects.Types;
using FFXIVClientStructs.FFXIV.Client.Game;
using NativeObject = FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject;

namespace DeepDungeon.Fsd.Dalamud;

/// <summary>Only direct, single-target damage. No DoT-only, ground/AOE, gap closer or long cast fallback.</summary>
internal static unsafe class EurekaDreadFinisher
{
    internal static uint[] Candidates(uint job) => job switch
    {
        5 or 23 => [97], 31 => [2866], 38 => [15989], 7 or 24 => [119],
        25 => [], 26 or 27 => [16508, 163], 28 => [17870],
        33 => [3596], 35 => [7517], 40 => [24283], 42 => [34650], _ => []
    };

    internal static uint[] IdleCandidates(uint job) => job == 25 ? [16507] : Candidates(job);

    internal static uint[] RescueCandidates(uint job, uint name) =>
        job == 25 && name is 12203 or 12227 ? [16507, 25797, 152, 154, 141, 142] : IdleCandidates(job);

    internal static bool TryChoose(IBattleChara target, out uint action, out float range, bool requireInRange = true, bool idleEmergency = false)
    {
        action = 0; range = 0;
        if (Service.LocalPlayer is not { IsDead: false, Address: not 0 } player ||
            target.Address == 0 || ActionManager.Instance() == null) return false;
        var manager = ActionManager.Instance();
        ulong readinessTarget = requireInRange ? target.GameObjectId : 0xE0000000UL;
        uint[] candidates = idleEmergency ? RescueCandidates(player.ClassJob.RowId, target.NameId) : Candidates(player.ClassJob.RowId);
        foreach (uint requested in candidates)
        {
            uint adjusted = manager->GetAdjustedActionId(requested);
            var row = Service.DataManager.GetExcelSheet<Lumina.Excel.Sheets.Action>()?.GetRowOrDefault(adjusted);
            if (row is not { } data || !data.CanTargetHostile || data.CastType != 1 ||
                data.ClassJobLevel > player.Level || data.ClassJobCategory.RowId == 0 ||
                // Apply current procs, so a formerly instant spell cannot become a hard cast at dispatch.
                ActionManager.GetAdjustedCastTime(ActionType.Action, adjusted, true) != 0 ||
                !manager->IsActionOffCooldown(ActionType.Action, adjusted) ||
                manager->GetActionStatus(ActionType.Action, adjusted, readinessTarget) != Service.ActionStatus_Ready)
                continue;
            float actualRange = data.Range == -1 ? 25 : data.Range;
            if (actualRange < 15 || requireInRange && !Service.Available_GetActinoInRangeOrLoSStatus.Contains(
                ActionManager.GetActionInRangeOrLoS(adjusted, (NativeObject*)player.Address, (NativeObject*)target.Address))) continue;
            action = adjusted; range = actualRange; return true;
        }
        return false;
    }
}
