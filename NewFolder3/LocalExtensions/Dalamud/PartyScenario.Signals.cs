using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud.Runtime.Floor;
using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Game.ClientState.Conditions;

namespace DeepDungeon.Fsd.Dalamud.Runtime;

internal sealed partial class PartyScenario
{
    private readonly PartyFloorGate bossGate = new(policy.Participants);
    internal readonly PartyFloorGate Arrival = new(policy.Participants);
    private readonly PartyRelief grants = new();
    private readonly PartyRelief requests = new();
    private readonly Dictionary<uint,long> fullChests = new();
    private readonly Dictionary<uint,long> pendingRelief = new();
    private int signalNumber;

    private void ResetSignals(int floor)
    {
        ResetDig();
        bossGate.Reset(floor);
        if (Arrival.Floor == 0) Arrival.Reset(floor);
        fullChests.Clear();
        pendingRelief.Clear();
    }

    internal void ResyncFloor()
    {
        RequestDigReply();
        Arrival.RequestReply(Environment.TickCount64);
        bossGate.RequestReply(Environment.TickCount64);
    }

    private bool SendArrival(int missing) => task.Send($"{PartyOrder.Prefix} {task.Order.Id} IN {Floor} {missing}");
    private bool SendBoss(int missing) => task.Send($"{PartyOrder.Prefix} {task.Order.Id} BOSS {Floor} {missing}");

    private bool WaitForArrival()
    {
        if (Floor != Arrival.Floor || context!.DutyCompletionObserved) return false;
        if (task.Attach)
        {
            if (task.ReattachedGroup == task.Group && Floor == task.Group && !rejoinAnnounced)
            {
                rejoinAnnounced = true;
                SendArrival(0);
            }
            return false;
        }
        bool ready = Arrival.Announce(self, Environment.TickCount64, SendArrival);
        return !ready && !Service.Condition[ConditionFlag.InCombat] && !Rescuing;
    }

    private bool rejoinAnnounced;

    internal bool WaitForBoss()
    {
        if (Service.Condition[ConditionFlag.InCombat]) return false;
        if (Rescuing || Held || Floor == 0 || context?.Duty.IsBossFloor != true) return true;
        if (bossGate.Announce(self, Environment.TickCount64, SendBoss))
        {
            if (!WaitForPull) return false;
            State = context.StatusLine = "等待開怪並建立仇恨";
            return true;
        }
        State = context.StatusLine = "等待隊員完成 Boss 戰前準備";
        return true;
    }

    internal void ReceiveSignal(int sender, string[] fields)
    {
        if (context == null || !entered || !context.Duty.IsInDuty || context.Duty.IsTransitioning ||
            context.Duty.DungeonId != plan.DungeonId || context.Duty.Floor != Floor ||
            (policy.Participants & 1 << sender) == 0 || !int.TryParse(fields[3], out int floor) ||
            floor <= 0 || floor != Floor) return;
        long now = Environment.TickCount64;
        if (fields[2] == "DIG")
        {
            ReceiveDig(sender, fields, now);
            return;
        }
        if (fields.Length == 5 && int.TryParse(fields[4], out int missing) &&
            fields[2] is "BOSS" or "IN")
        {
            if (fields[2] == "BOSS" && context.Duty.IsBossFloor)
                bossGate.Receive(floor, sender, missing, self, now);
            if (fields[2] == "IN" && !task.Attach)
                Arrival.Receive(floor, sender, missing, self, now);
            return;
        }
        if (fields[2] == "RAISE" && fields.Length == 5 && int.TryParse(fields[4], out int victim) &&
            (uint)victim < seats.Length && (previousDead & 1 << victim) != 0 && (liveMask & 1 << sender) != 0)
        { nextRescue = Math.Max(nextRescue, now + 9000); return; }
        if (fields.Length != 8 || context.Duty.IsBossFloor ||
            !int.TryParse(fields[4], out int seq) || !uint.TryParse(fields[5], out uint slot) ||
            !int.TryParse(fields[6], out int recipient) || !long.TryParse(fields[7], out long at) ||
            Math.Abs((double)DateTimeOffset.UtcNow.ToUnixTimeSeconds() - at) > 6) return;
        if (fields[2] == "FULL" && task.Captain)
            AllocateRelief(sender, seq, slot, now);
        if (fields[2] == "USE" && sender == task.Leader)
            ReceiveGrant(sender, seq, slot, recipient, now);
    }

    internal void RequestSpace(uint chest, uint slot)
    {
        if (Held || Rescuing || !fullChests.TryAdd(chest, Environment.TickCount64 + 6500)) return;
        long now = Environment.TickCount64;
        if (task.Captain) AllocateRelief(self, ++signalNumber, slot, now);
        else task.Send($"{PartyOrder.Prefix} {task.Order.Id} FULL {Floor} {++signalNumber} {slot} 0 {DateTimeOffset.UtcNow.ToUnixTimeSeconds()}");
    }

    internal bool WaitingForSpace(uint chest) =>
        fullChests.TryGetValue(chest, out long until) && Environment.TickCount64 < until;

    private void AllocateRelief(int requester, int sequence, uint slot, long now)
    {
        int candidates = PartyCooperation.Candidates(policy, slot, liveMask);
        if (candidates == 0 || Rescuing || Held) return;
        uint buff = slot == FloorInitPlanner.StrengthPomanderSlotIndex ?
            FloorExplorationController.StrengthStatusId : FloorExplorationController.SteelStatusId;
        Span<float> time = stackalloc float[4];
        time.Fill(float.MaxValue);
        var members = Service.PartyList;
        for (int i = 0; i < members.Length; i++)
        {
            var member = members[i];
            if (member?.GameObject is not IBattleChara pc) continue;
            int seat = Array.FindIndex(seats, s => s.Id == (ulong)member.ContentId);
            if (seat < 0) continue;
            time[seat] = 0;
            foreach (var status in pc.StatusList)
                if (status.StatusId == buff) time[seat] = Math.Abs(status.RemainingTime);
        }
        int recipient = PartyCooperation.Recipient(candidates, time);
        if (!requests.Accept(policy, requester, sequence, recipient, slot, liveMask, now)) return;
        int grant = ++signalNumber;
        if (recipient == self) ReceiveGrant(self, grant, slot, recipient, now);
        else task.Send($"{PartyOrder.Prefix} {task.Order.Id} USE {Floor} {grant} {slot} {recipient} {DateTimeOffset.UtcNow.ToUnixTimeSeconds()}");
    }

    private void ReceiveGrant(int leader, int seq, uint slot, int recipient, long now)
    {
        if (recipient == self && grants.Accept(policy, leader, seq, recipient, slot, liveMask, now))
            pendingRelief[slot] = now + 3600;
    }

    internal bool HasGrant(uint slot)
    {
        if (!pendingRelief.TryGetValue(slot, out long until)) return false;
        if (Environment.TickCount64 < until && !Rescuing && !Held) return true;
        pendingRelief.Remove(slot);
        return false;
    }
    internal void CompleteGrant(uint slot) => pendingRelief.Remove(slot);
}
