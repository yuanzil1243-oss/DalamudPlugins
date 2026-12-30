using System.Numerics;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Utility;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud.Actions;
using DeepDungeon.Fsd.Dalamud.GameState;
using DeepDungeon.Fsd.Dalamud.Map;
using DeepDungeon.Fsd.Dalamud.Runtime.Entry;
using DeepDungeon.Fsd.Dalamud.Runtime.Navigation;
using DeepDungeon.Fsd.Dalamud.Runtime.Scenarios;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using FFXIVClientStructs.FFXIV.Client.Game.Event;
using FFXIVClientStructs.FFXIV.Client.Game.InstanceContent;
using FFXIVClientStructs.FFXIV.Client.UI;

namespace DeepDungeon.Fsd.Dalamud.Runtime;

internal sealed partial class PartyScenario
{
    private NavigationHelper? rescueNav;
    private bool rescueOwnsMovement;
    private long downSince, nextRescue, nextAccept;
    private bool wipeResultObserved;
    private int previousDead;
    private string? pendingPhoenixTarget;
    private long confirmUntil, featherSince, retryFeatherAt;
    private ulong featherTarget;

    private void DeferFeather(RunContext ctx, long now, string reason)
    {
        StopRescueMovement();
        retryFeatherAt = now + 15000;
        featherSince = 0;
        ctx.RecordDiagnostic?.Invoke("party-feather-deferred", new { Floor, reason });
    }

    private unsafe void ConfirmPhoenix(long now)
    {
        if (pendingPhoenixTarget == null || now > confirmUntil ||
            !DeepDungeonUi.TryGetVisibleAddon("SelectYesno", out var yesno) ||
            !DeepDungeonUi.TryGetConfirmationPromptText(yesno, out string prompt, out _)) return;
        var button = ((AddonSelectYesno*)yesno)->YesButton;
        string expected = $"確定要用「不死鳥之尾」復活「{pendingPhoenixTarget}」嗎？";
        string cn = $"确定要用“不死鸟之尾”复活“{pendingPhoenixTarget}”吗？";
        string normalized = PtEntryText.Normalize(prompt);
        if ((normalized == PtEntryText.Normalize(cn) || normalized == PtEntryText.Normalize(expected)) &&
            button != null && button->IsEnabled && DeepDungeonUi.Fire(yesno, 0)) pendingPhoenixTarget = null;
    }
    private const uint PhoenixDown = 4570;
    private readonly HashSet<ulong> offeredRaise = new();

    private void StopRescueMovement()
    {
        if (rescueOwnsMovement) rescueNav?.Cancel();
        rescueOwnsMovement = false;
    }

    private void ResetCooperation(int floor)
    {
        StopRescueMovement();
        Rescuing = false;
        previousDead = 0;
        downSince = nextRescue = nextAccept = nextSpell = swiftUntil = raiseStarted = 0;
        reservingRaise = false;
        raiseCandidates = 0;
        featherSince = retryFeatherAt = 0;
        featherTarget = 0;
        offeredRaise.Clear();
        pendingPhoenixTarget = null;
        pull.Reset();
        mainEnemyId = coverId = 0;
        nextCoverScan = nextBossScan = 0;
        WaitForPull = false;
        ResetSignals(floor);
    }

    private unsafe void AcceptRaise()
    {
        long now = Environment.TickCount64;
        if (now < nextAccept || Service.LocalPlayer is not { IsDead: true } ||
            !DeepDungeonUi.TryGetVisibleAddon("SelectYesno", out var addon) ||
            !DeepDungeonUi.TryGetConfirmationPromptText(addon, out var prompt, out _)) return;
        nextAccept = now + 700;
        string text = PtEntryText.Normalize(prompt);
        string expected = PtEntryText.Normalize(Service.DataManager.GetExcelSheet<Lumina.Excel.Sheets.Addon>()
            .GetRow(112).Text.ExtractText());
        var button = ((AddonSelectYesno*)addon)->YesButton;
        if (expected.Length > 0 && text.EndsWith(expected, StringComparison.Ordinal) &&
            button != null && button->IsEnabled) DeepDungeonUi.Fire(addon, 0);
    }

    private bool Approach(RunContext ctx, Vector3 pos, float range, string message)
    {
        if (!rescueOwnsMovement)
        {
            ctx.Navigator.CancelAll();
            ctx.CombatAssist.Suspend();
            rescueNav ??= new NavigationHelper(ctx.Navigator);
            rescueOwnsMovement = true;
        }
        Hold(message);
        var player = Service.LocalPlayer!;
        var distance = new NavigationRange(range, NavigationDistanceMetric.Spatial);
        if (distance.HasArrived(player.Position, pos))
        {
            rescueNav!.Cancel();
            return true;
        }
        if (!player.IsCasting) rescueNav!.Navigate(pos, player.Position, distance);
        return false;
    }

    private unsafe bool UpdateRescue(RunContext ctx, bool casualty)
    {
        long now = Environment.TickCount64;
        int dead = ((1 << seats.Length) - 1) & ~liveMask;
        if (previousDead != dead)
        {
            pendingPhoenixTarget = null;
            previousDead = dead;
            featherSince = retryFeatherAt = 0;
            featherTarget = 0;
            downSince = raiseStarted = now;
            raiseCandidates = dead == 0 ? 0 : ReadyCasters();
            nextSpell = swiftUntil = 0;
            nextRescue = now + 2400;
            for (int i = 0; i < seats.Length; i++)
                if ((dead & 1 << i) == 0) offeredRaise.Remove(seats[i].Id);
            StopRescueMovement();
        }
        bool combat = Service.Condition[ConditionFlag.InCombat];
        reservingRaise = false;
        if (!casualty ||
            Service.LocalPlayer is not { IsDead: false } player)
        {
            StopRescueMovement();
            return false;
        }
        if (ctx.DutyCompletionObserved && now - downSince >= 20000)
        {
            StopRescueMovement();
            return false;
        }
        if (combat) StopRescueMovement();
        if (combat && now < nextRescue) return false;
        if (offeredRaise.Count > 0 && now > confirmUntil && now >= nextRescue)
        {
            pendingPhoenixTarget = null;
            offeredRaise.Clear(); // no raise status or receipt: allow a later retry
        }
        if (now < nextRescue)
        {
            ConfirmPhoenix(now);
            if (rescueOwnsMovement) rescueNav?.Cancel();
            Hold("等待復活結果");
            return true;
        }
        var framework = EventFramework.Instance();
        var dd = framework == null ? null : framework->GetInstanceContentDeepDungeon();
        if (dd == null || dd->Floor != Floor || dd->DeepDungeonId != plan.DungeonId)
        { StopRescueMovement(); Hold("等待救援樓層確認"); return true; }

        if (TryPartyRaise(ctx, player, dead, now, combat))
        {
            if (combat) return false;
            StopRescueMovement();
            ctx.Navigator.CancelAll();
            ctx.CombatAssist.Suspend();
            Hold("等待復生或隊員接受復活");
            return true;
        }
        if (combat) return false;
        int helpers = policy.Participants & liveMask;
        bool active = !ctx.Duty.IsBossFloor && dd->ReturnProgress >= 11;
        int rescuer = PartyCooperation.First(helpers);
        if (active && rescuer == self && now - downSince < 45000)
        {
            uint id = PartyCooperation.Altar(plan.DungeonId);
            var actor = NpcInteractionGuard.FindByBaseId(id);
            if (actor is { IsTargetable: true, Address: not 0 } &&
                actor.ObjectKind == global::Dalamud.Game.ClientState.Objects.Enums.ObjectKind.EventObj)
            {
                if (Approach(ctx, actor.Position, 3.4f, "前往再生設施") && !player.IsCasting &&
                    !MasterPlayer.MechanicRuntime.MechanicExecutionState.ActionsBlocked &&
                    !DeepDungeonUi.TryGetVisibleAddon("SelectYesno", out _))
                {
                    var ts = TargetSystem.Instance();
                    if (ts != null)
                    {
                        var native = (FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject*)actor.Address;
                        ts->Target = native;
                        ts->InteractWithObject(native);
                        nextRescue = now + 7000;
                    }
                }
                return true;
            }
            for (int i = 0; i < dd->MapData.Length; i++)
                if ((dd->MapData[i] & InstanceContentDeepDungeon.RoomFlags.Return) != 0 &&
                    MapPos.TryGetRoomCenter(dd, i, out var position) &&
                    Vector3.DistanceSquared(position, player.Position) > 16 && now - downSince < 45000)
                { Approach(ctx, position, 3f, "搜索再生設施"); return true; }
        }
        // Give each helper a turn if the altar is unavailable. An accepted request
        // suppresses further local attempts until that member has revived.
        int featherSeat = PartyCooperation.RescueSeat(helpers, now - downSince, active);
        if (now >= retryFeatherAt && (!active || now - downSince > 45000) && self == featherSeat &&
            DeepDungeonLootTracker.GetItemCount(PhoenixDown) > 0)
        {
            var party = Service.PartyList;
            for (int i = 0; i < seats.Length; i++)
            {
                if ((dead & 1 << i) == 0 || offeredRaise.Contains(seats[i].Id)) continue;
                for (int j = 0; j < party.Length; j++)
                {
                    var member = party[j];
                    if (member == null || (ulong)member.ContentId != seats[i].Id || member.CurrentHP != 0 ||
                        member.GameObject is not IBattleChara { IsDead: true, IsTargetable: true } target) continue;
                    if (target.StatusList.Any(status => status.StatusId is 148 or 1140)) continue;
                    var pos = target.Position;
                    float dy = pos.Y - player.Position.Y;
                    if (!float.IsFinite(pos.X) || !float.IsFinite(dy) || !float.IsFinite(pos.Z)) continue;
                    var range = PartyCooperation.PhoenixApproach(dy);
                    if (featherSince == 0 || featherTarget != target.GameObjectId)
                    {
                        featherSince = now;
                        featherTarget = target.GameObjectId;
                        ctx.RecordDiagnostic?.Invoke("party-feather-approach", new { Floor, seat = i, dy, range.Radius });
                    }
                    if (!range.HasArrived(player.Position, pos))
                    {
                        if (!rescueOwnsMovement)
                        {
                            ctx.Navigator.CancelAll();
                            ctx.CombatAssist.Suspend();
                            rescueNav ??= new NavigationHelper(ctx.Navigator);
                            rescueOwnsMovement = true;
                        }
                        Hold("前往使用不死鳥之尾");
                        if (Math.Abs(dy) > 12) pos.Y = player.Position.Y;
                        var state = player.IsCasting ? default : rescueNav!.Navigate(pos, player.Position, range);
                        if (!PartyCooperation.PhoenixStalled(featherSince, now, !player.IsCasting && state is (NavigationState.Failed or NavigationState.StuckGiveUp))) return true;
                        DeferFeather(ctx, now, "unreachable");
                        break;
                    }
                    StopRescueMovement();
                    Hold("嘗試使用不死鳥之尾");
                    var am = ActionManager.Instance();
                    if (am != null && !player.IsCasting &&
                        am->GetActionStatus(ActionType.Item, PhoenixDown, target.GameObjectId) == Service.ActionStatus_Ready &&
                        FsdActionExecutor.TryUseAction(ActionType.Item, PhoenixDown, target.GameObjectId, false))
                    {
                        featherSince = 0;
                        pendingPhoenixTarget = seats[i].Name;
                        confirmUntil = now + 6000;
                        offeredRaise.Add(seats[i].Id);
                        task.Send($"{PartyOrder.Prefix} {task.Order.Id} RAISE {Floor} {i}");
                        nextRescue = now + 10000;
                        return true;
                    }
                    if (now - featherSince < 2500) return true;
                    DeferFeather(ctx, now, "item-not-ready");
                    break;
                }
            }
        }
        StopRescueMovement();
        if (active && self == rescuer && (now - downSince >= 57000 || now < retryFeatherAt && now - downSince >= 45000))
            downSince = now;
        if (ctx.DutyCompletionObserved && now - downSince < 20000)
        { Hold("通關，等待隊友復活"); return true; }
        if (active && self != rescuer) { Hold("等待再生設施救援"); return true; }
        // While the altar is dark the ordinary combat planner must keep earning kills.
        return false;
    }

    internal unsafe bool TryWipeWindow()
    {
        var ctx = context;
        if (!entered || ctx == null || ctx.DutyCompletionObserved || ctx.Duty.StateReadIncompatible ||
            Service.PlayerState.ContentId != plan.ExternalSaveCharacter || DutyState.IsClientTransitioning ||
            !DungeonCatalog.TryGetByDungeonId(plan.DungeonId, out var dungeon) ||
            !dungeon.TerritoryFloorRanges.TryGetValue(Service.ClientState.TerritoryType, out var range) ||
            range.Item1 != group || (!ctx.DutyFailureObserved && Service.LocalPlayer is not { IsDead: true }) ||
            !FarmingScenario.TryReadFailureResult(out _, out _)) return false;
        if (!ctx.DutyFailureObserved) ctx.MarkDutyFailed();
        if (!wipeResultObserved)
        {
            ctx.Navigator.CancelAll();
            ctx.CombatAssist.Suspend();
            wipeResultObserved = true;
        }
        HandleWipe(ctx);
        return true;
    }

    private void HandleWipe(RunContext ctx)
    {
        StopRescueMovement();
        task.Wiped = true;
        Hold("等待團滅結算，保留組隊存檔");
        if (DutyState.IsClientTransitioning || ctx.Duty.IsTransitioning ||
            ctx.Duty.IsInDuty && (!wipeResultObserved || ctx.Duty.DungeonId != plan.DungeonId)) return;
        if (!DungeonCatalog.TryGetByDungeonId(plan.DungeonId, out var dungeon)) { Hold("無法識別入口", true); return; }
        exit ??= new(true, dungeon.NpcDataId);
        if (!exit.IsPrepared) exit.Prepare(ctx);
        if (exit.Update() == ExitOutcome.Completed) Hold("團滅已退本，任務結束，存檔保留。", true);
        else State = ctx.StatusLine ?? State;
    }
}
