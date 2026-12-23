using System.Numerics;
using DeepDungeon.Fsd.Core.EurekaOrthos;
using DeepDungeon.Fsd.Dalamud.Movement;
using DeepDungeon.Fsd.Dalamud.Utilities;
using global::Dalamud.Game.ClientState.Conditions;

namespace DeepDungeon.Fsd.Dalamud.Runtime.Floor;

internal sealed partial class TerminalRoomController
{
    private DirectMovementController? orthosMove;
    private int orthosFloor, orthosIndex;
    private DateTime orthosStart, orthosProgress, orthosYield;
    private Vector3 orthosLast;
    private bool orthosDescentDone;
    private readonly EurekaTerminalRoute.BridgeProgress bridgeProgress = new();
    private int bridgeStage;

    internal void ReleaseOrthos()
    {
        bridgeProgress.Reset();
        bridgeStage = 0;
        orthosMove?.Dispose();
        orthosMove = null;
    }

    internal bool TryOrthosTransfer(int floor)
    {
        var duty = _ctx.Duty;
        bool inCombat = Service.Condition[ConditionFlag.InCombat];
        bool bridge = EurekaTerminalRoute.CanCross(duty.DungeonId, Service.ClientState.TerritoryType,
            floor, duty.PassageOpen, inCombat);
        bool descent = duty.DungeonId == 3 && Service.ClientState.TerritoryType == 1108 && floor == 100 &&
            _resultEntered && !orthosDescentDone && !_resultAltarComplete && _resultAltarInteractedId == 0;
        if ((!bridge && !descent) || _ctx.DutyFailureObserved || _ctx.AttemptAborted ||
            _ctx.FarmingPlan?.StopsForTerminalReview == true || _ctx.StatusIsError)
        {
            ReleaseOrthos();
            return false;
        }
        if (Service.LocalPlayer is not { IsDead: false } pc || inCombat || pc.IsCasting ||
            Service.Condition[ConditionFlag.OccupiedInEvent] || Service.Condition[ConditionFlag.OccupiedInCutSceneEvent] ||
            Service.Condition[ConditionFlag.OccupiedInQuestEvent])
        {
            ReleaseOrthos();
            return true;
        }
        var now = DateTime.UtcNow;
        var pos = pc.Position;
        if (orthosFloor != floor)
        {
            ReleaseOrthos();
            if (bridge) DestroyFloorRuntime(99, "orthos-bridge");
            _navHelper.Cancel();
            orthosFloor = floor;
            orthosIndex = 0;
            orthosProgress = orthosStart = now;
            orthosLast = pos;
        }
        if (UserMovementInput.IsActive || orthosMove?.WasCancelledByUser == true)
        {
            ReleaseOrthos();
            orthosYield = now.AddSeconds(1);
            orthosIndex = 0;
            orthosProgress = now;
        }
        if (now < orthosYield) return true;
        int index = EurekaTerminalRoute.Next(floor, pos, orthosIndex);
        var path = EurekaTerminalRoute.Waypoints(floor);
        if (index < 0 || (now - orthosStart).TotalSeconds > (bridge ? 60 : 180))
        {
            ReleaseOrthos();
            StopResultReview($"第{floor}层固定路线偏离或超时，已保留现场。", now);
            return true;
        }
        if (index != orthosIndex)
        {
            orthosIndex = index;
            orthosProgress = now;
            RecordReplayEvent("orthos-terminal-route", new { floor, index, count = path.Length, pos.X, pos.Y, pos.Z });
        }
        if (index == path.Length)
        {
            ReleaseOrthos();
            if (descent) { orthosDescentDone = true; return false; }
            _ctx.StatusLine = Status = "99层已到传送装置，等待100层。";
            return true;
        }
        if (Vector3.DistanceSquared(orthosLast, pos) >= .25f)
        {
            orthosProgress = now;
            orthosLast = pos;
        }
        if (!bridge && (now - orthosProgress).TotalSeconds > 8)
        {
            ReleaseOrthos();
            StopResultReview($"第{floor}层固定路线第{index}点无法前进，已停止移动。", now);
            return true;
        }
        _ctx.StatusLine = Status = bridge ? "99层已通关，经桥面前往传送装置。" :
            $"100层沿通道前往领奖台（{index}/{path.Length - 1}）。";
        if (DirectMovementController.ActiveOwner is { } owner && owner != orthosMove?.Name)
        {
            bridgeProgress.Reset();
            if (bridge && bridgeStage != -1)
            {
                RecordReplayEvent("orthos-bridge-yield", new { floor, index, owner, pos.X, pos.Y, pos.Z });
                bridgeStage = -1;
            }
            return true;
        }
        var goal = path[index];
        if (bridge)
        {
            var step = bridgeProgress.Observe(index, pos, now);
            goal = step.Goal;
            if (step.Stage != bridgeStage)
            {
                bridgeStage = step.Stage;
                RecordReplayEvent("orthos-bridge-recovery", new { floor, index, bridgeStage, pos.X, pos.Y, pos.Z,
                    nextX = goal.X, nextZ = goal.Z });
            }
            if (step.Stage == 3)
            {
                ReleaseOrthos();
                StopResultReview($"99层桥面第{index}点两次回正后仍无法前进，已保留现场。", now);
                return true;
            }
        }
        var delta = goal - pos;
        orthosMove ??= new("Orthos terminal");
        orthosMove.SetWorldDirectionalInput(new(delta.X, delta.Z));
        return true;
    }
}
