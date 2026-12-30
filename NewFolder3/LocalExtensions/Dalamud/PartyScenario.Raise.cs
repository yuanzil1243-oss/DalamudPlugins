using System.Numerics;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud.Actions;
using DeepDungeon.Fsd.Dalamud.Movement;
using global::Dalamud.Game.ClientState.Objects.Types;
using FFXIVClientStructs.FFXIV.Client.Game;
using MasterPlayer.MechanicRuntime;
using NativeObject = FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject;

namespace DeepDungeon.Fsd.Dalamud.Runtime;

internal sealed partial class PartyScenario
{
    private const uint Resurrection = 173, Swiftcast = 7561;
    private int raiseCandidates;
    private long nextSpell, swiftUntil, raiseStarted;
    private bool reservingRaise;

    private int ReadyCasters()
    {
        int mask = 0;
        var party = Service.PartyList;
        for (int j = 0; j < party.Length; j++)
        {
            var m = party[j];
            if (m == null || !PartyCooperation.CanRaise(m.ClassJob.RowId, m.Level, m.CurrentMP)) continue;
            int slot = Array.FindIndex(seats, x => x.Id == (ulong)m.ContentId);
            if (slot >= 0) mask |= 1 << slot;
        }
        return mask & policy.Participants & liveMask;
    }

    // Keep combat movement and mechanic handling alive. Only the assigned
    // summoner yields normal output, and only during its short reservation.
    private unsafe bool TryPartyRaise(RunContext ctx, IBattleChara player, int dead, long now, bool combat)
    {
        int caster = PartyCooperation.RaiseSeat(raiseCandidates, now - raiseStarted);
        int victim = -1;
        IBattleChara? target = null;
        bool waiting = false;
        for (int i = 0; i < seats.Length; i++)
        {
            if ((dead & (1 << i)) == 0) continue;
            if (memberIds[i] is 0 or 0xE0000000 ||
                Service.GameObjects.SearchById(memberIds[i]) is not IBattleChara { IsDead: true } pc)
            {
                if (victim < 0) victim = i;
                continue;
            }
            if (pc.StatusList.Any(s => s.StatusId is 148 or 1140))
            {
                waiting = true;
                continue;
            }
            if (victim < 0) { victim = i; target = pc; }
        }
        if (victim < 0) return waiting;
        if (caster < 0) return false;
        if (caster != self || target is not { IsTargetable: true, Address: not 0 } ||
            player.Address == 0 || !PartyCooperation.CanRaise(player.ClassJob.RowId, player.Level, player.CurrentMp) ||
            Vector3.DistanceSquared(player.Position, target.Position) > 30 * 30 ||
            MechanicExecutionState.ActionsBlocked || UserMovementInput.IsActive) return true;

        var am = ActionManager.Instance();
        if (am == null || !Service.Available_GetActinoInRangeOrLoSStatus.Contains(
            ActionManager.GetActionInRangeOrLoS(Resurrection, (NativeObject*)player.Address, (NativeObject*)target.Address)))
            return true;
        if (combat && !player.StatusList.Any(s => s.StatusId == 167) && now >= swiftUntil &&
            (player.Level < 18 || am->IsRecastTimerActive(ActionType.Action, Swiftcast))) return true;
        reservingRaise = true;
        if (now < nextSpell || player.IsCasting || am->ActionQueued || am->AnimationLock > .05f) return true;
        nextSpell = now + 150;
        bool instant = player.StatusList.Any(s => s.StatusId == 167);
        if (!instant && now < swiftUntil) return true;
        if (!instant && player.Level >= 18 &&
            am->GetActionStatus(ActionType.Action, Swiftcast, player.GameObjectId) == Service.ActionStatus_Ready &&
            FsdActionExecutor.Cast(Swiftcast, player.GameObjectId))
        {
            swiftUntil = now + 1400;
            ctx.RecordDiagnostic?.Invoke("party-raise-swiftcast", new { Floor, self, victim });
            return true;
        }
        if (!instant && (combat || Service.PartyList.Any(m => m?.GameObject is IBattleChara ally &&
            ally.StatusFlags.HasFlag(global::Dalamud.Game.ClientState.Objects.Enums.StatusFlags.InCombat))))
        {
            reservingRaise = false;
            return true;
        }
        if (am->GetActionStatus(ActionType.Action, Resurrection, target.GameObjectId) != Service.ActionStatus_Ready ||
            !FsdActionExecutor.Cast(Resurrection, target.GameObjectId)) return true;
        reservingRaise = false;
        nextRescue = now + (instant ? 9000 : 12000);
        task.Send($"{PartyOrder.Prefix} {task.Order.Id} RAISE {Floor} {victim}");
        ctx.RecordDiagnostic?.Invoke("party-raise-spell", new { Floor, self, victim, instant, combat });
        return true;
    }
}
