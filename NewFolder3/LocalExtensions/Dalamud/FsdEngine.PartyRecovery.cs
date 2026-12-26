using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud.Runtime;
using DeepDungeon.Fsd.Dalamud.Runtime.Scenarios;

namespace DeepDungeon.Fsd.Dalamud;

internal sealed partial class PartyDispatch
{
    internal readonly string?[] Failures = new string?[4];
    internal string StartFailure = "CHECK";
    internal string? EndFailure;
    internal int Retries, ReattachedGroup, GoAttempts, ConfirmFailures;
    internal uint RoundJob;
    internal long RetryAfter, RetryUntil;
    private long nextResend, nextReply;
    internal bool Exhausted => Polls >= 4;

    internal void BeginHandshake()
    {
        Array.Clear(Failures);
        StartFailure = "CHECK";
        GoAttempts = ConfirmFailures = 0;
        EndFailure = null;
        nextReply = 0;
    }

    internal void SchedulePoll(long now)
    {
        if (Exhausted) return;
        NextPoll = now + (++Polls switch { 1 => 9000, 2 => 18000, _ => 30000 });
    }

    internal void RestartPolling(long now)
    {
        Polls = 0;
        GoAttempts = ConfirmFailures = 0;
        NextPoll = now + 1800;
        ReleaseAfter = now + 1500;
    }

    internal bool AllowResend(long now)
    {
        if (now < nextResend) return false;
        nextResend = now + 3000;
        return true;
    }

    internal void RequestState(long now)
    {
        if (now < nextReply) return;
        nextReply = now + 2000;
        Attempts = 1;
        NextSend = now + 300 + 460 * Self;
    }

    internal string FailurePacket(string code) =>
        $"{PartyOrder.Prefix} {Order.Id} FAIL {Group} {++Serial} {code}";

    internal bool ReceiveFailure(int sender, string[] fields)
    {
        if (!Captain || sender == Self || fields.Length != 6 || fields[0] != PartyOrder.Prefix ||
            fields[1] != Order.Id.ToString() || fields[2] != "FAIL" || fields[3] != Group.ToString() ||
            !int.TryParse(fields[4], out var sequence)) return false;
        string? status = fields[5] switch
        {
            "CHECK" => "角色、職業或入場條件未通過",
            "START" => "本機任務未能啟動",
            "ROTATION" => "輸出循環未就緒",
            "SAVE" => "無法確認本機存檔",
            "MANUAL" => "已手動停止協作",
            "ENTRY" => "入場中止",
            "HALT" => "本內任務已停止",
            "INTERRUPTED" => "協作意外中斷，可重送狀態",
            _ => null
        };
        if (status == null || !Barrier.Withdraw(sender, sequence, Group)) return false;
        Failures[sender] = status;
        return true;
    }

    // No saved credentials or persistent autostart. Only accept a fresh prompt for
    // this locally retained round. A CHECK cannot start or resume an active duty.
    internal bool CanRecover(string text, long now, bool inDuty, uint dungeon, int floor)
    {
        if (Captain || Cancelled || Wiped || Completed || Paused || EndFailure != null ||
            Retries >= 2 || now < RetryAfter || now > RetryUntil) return false;
        string prefix = $"{PartyOrder.Prefix} {Order.Id}";
        if (inDuty && Released)
            return dungeon == Order.Dungeon && floor >= Group && floor <= Group + 9 &&
                text == $"{prefix} RESUME {Group} {floor}";
        return !Released && inDuty == Attach && (!inDuty || dungeon == Order.Dungeon &&
            floor >= Group && floor <= Group + 9) && text == $"{prefix} CHECK {Group}";
    }
}

internal partial class FsdEngine
{
    private PartyDispatch? recoverable;

    private void ReportPartyFailure(PartyDispatch task, string code, bool retry)
    {
        if (retry && task.Retries < 2 && !task.Paused)
        {
            long now = Environment.TickCount64;
            task.RetryAfter = now + 2500;
            if (task.Retries == 0) task.RetryUntil = now + 120000;
            recoverable = task;
            lastOrder = Math.Max(lastOrder, task.Order.Id);
        }
        // Only transmit a predefined stage, never the local exception or player data.
        task.Send(task.FailurePacket(code));
    }

    private bool TryRecoverParty(PartySeat[] seats, int sender, string text)
    {
        if (recoverable is not { } task) return false;
        long now = Environment.TickCount64;
        if (!respond || now > task.RetryUntil || IsRunActive || ProgressionPauseLocked)
        { recoverable = null; return false; }
        if (sender != task.Leader || !seats.SequenceEqual(partySeats) || PartySelf != task.Self ||
            !seats[sender].Leader) return false;
        if (text == $"{PartyOrder.Prefix} {task.Order.Id} STOP")
        { recoverable = null; return true; }
        var facts = CurrentDutyResumeScenario.ReadFacts(_dutyState, IsRunActive);
        if (facts.Transitioning || !facts.ObservationValid || !facts.PlayerAlive ||
            task.RoundJob != 0 && facts.Job != task.RoundJob ||
            !task.CanRecover(text, now, facts.InDuty, facts.DungeonId, facts.Floor)) return false;
        recoverable = null;
        bool resume = task.Released;
        if (resume) task.ReattachedGroup = task.Group;
        ++task.Retries;
        invalidSince = 0;
        dispatch = task;
        BeginRound(task);
        if (dispatch == null) return true;
        if (resume)
        {
            task.Waiting = false;
            task.Released = true;
            PublishState(task, false);
        }
        _ddHost?.Context?.RecordDiagnostic?.Invoke("party-recovered", new { task.Group, task.Retries, resume });
        return true;
    }
}
