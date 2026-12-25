using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud.Runtime.Floor;

namespace DeepDungeon.Fsd.Dalamud.Runtime;

internal sealed partial class PartyScenario
{
    internal PartyHoardBoard? DigBoard { get; private set; }
    internal string DigStatus { get; private set; } = "等待普通層";
    internal int DigSeat => self;
    internal bool DigEnabled => task.Order.Dig;
    private DigReport digReport;
    private int digSerial, digSends;
    private long digAt, lastDigSend;
    private bool digDirty, digReply;
    private int digMismatch;
    private long digElectionUntil;
    private int blockedRooms;

    private void ResetDig()
    {
        DigBoard = null;
        digReport = new(0, DigStage.Searching);
        digSerial = digSends = 0;
        digAt = lastDigSend = 0;
        digDirty = digReply = false;
        digMismatch = 0;
        digElectionUntil = 0;
        blockedRooms = 0;
        DigStatus = "等待普通層";
    }

    internal void BindDig(int floor, int spawn, List<int> rooms, Dictionary<(int From, int To), List<int>?> paths)
    {
        if (!DigEnabled || floor != Floor || !ControllerReady || DigBoard != null || !rooms.Contains(spawn)) return;
        DigBoard = new(floor, policy.Participants, spawn, rooms, (a,b) => a == b ? 0 : paths[(a,b)]!.Count - 1);
        digDirty = true;
        context?.RecordDiagnostic?.Invoke("party-dig-rooms", new { floor, self, DigBoard.Layout,
            rooms = DigBoard.Rooms, assigned = DigBoard.Assigned(self) });
    }

    private void ObserveDigRoster()
    {
        if (DigBoard is not { } board) return;
        if (board.UpdateLive(liveMask))
        {
            digDirty = true;
            RequestDigReply();
            context?.RecordDiagnostic?.Invoke("party-dig-reassign", new { Floor, liveMask, self,
                assigned = board.Assigned(self), board.Completed });
        }
    }

    internal bool DigElecting => Environment.TickCount64 < digElectionUntil;

    internal bool TickDig(long now)
    {
        if (DigBoard is not { } board || Held) return false;
        ObserveDigRoster();
        bool dirty = digDirty;
        digDirty = false;
        if (digElectionUntil > 0 && now >= digElectionUntil)
        {
            digElectionUntil = 0;
            dirty = true;
        }
        if (digSerial == 0 || now < digAt || now - lastDigSend < 1500) return dirty;
        bool urgent = digReport.Found || digReport.Stage is DigStage.Collected or DigStage.Blocked;
        bool waiting = !board.Resolved && (digReport.Stage == DigStage.Ready || board.Target >= 0);
        if (!digReply && !waiting && (!urgent || digSends >= 3)) return dirty;
        int missing = waiting ? board.Target < 0 ? board.Missing : policy.Participants & ~(1 << self) : 0;
        var line = new DigMessage(Floor, ++digSerial, board.Layout, digReport, missing).Encode(task.Order.Id);
        bool sent = task.Send(line);
        lastDigSend = now;
        digReply = !sent;
        digAt = now + (++digSends < 3 ? 5500 : 25000) + 410 * self;
        return dirty;
    }

    private void RequestDigReply()
    {
        if (DigBoard == null || digReply) return;
        digReply = true;
        digAt = Environment.TickCount64 + 350 + 440 * self;
    }

    private void ReceiveDig(int sender, string[] fields, long now)
    {
        if (!DigEnabled || DigBoard is not { } board || sender == self ||
            !DigMessage.Read(fields, task.Order.Id, policy.Participants, out var msg)) return;
        if (msg.Layout != board.Layout)
        {
            digMismatch |= 1 << sender;
            DigStatus = "房間分配不一致，等待核對地圖";
            return;
        }
        int prior = board.Finder;
        if (!board.Observe(sender, msg.Floor, msg.Layout, msg.Sequence, msg.Report)) return;
        digMismatch &= ~(1 << sender);
        if (prior != board.Finder) digElectionUntil = now + 1250;
        digDirty = true;
        if ((msg.Missing & 1 << self) != 0 && (board.Collected || board.Target < 0 && digReport.Stage != DigStage.Searching))
            RequestDigReply();
        if (prior != board.Finder || board.Collected && digReport.Stage != DigStage.Collected)
            context?.RecordDiagnostic?.Invoke("party-dig-received", new { Floor, sender, stage = msg.Report.Stage.ToString(),
                board.Target, board.Finder, board.Collected });
    }

    internal void ObserveDigTarget(FloorKnowledge fk, int playerRoom, int? exactRoom)
    {
        if (DigBoard is not { } board) return;
        if (board.Collected || fk.HoardAcquired)
        {
            PublishDig(new(digReport.Done, DigStage.Collected));
            return;
        }
        if (fk.ObservedBandedChest is { RoomIndex: >= 0 } chest && fk.ObservedTargetableBandedChest &&
            (blockedRooms & 1 << chest.RoomIndex) == 0)
            PublishDig(new(digReport.Done, playerRoom == chest.RoomIndex ? DigStage.FoundHere : DigStage.Visible, chest.RoomIndex));
        else if (exactRoom is >= 0 && (blockedRooms & 1 << exactRoom.Value) == 0 && !digReport.Found)
            PublishDig(new(digReport.Done, DigStage.Marker, exactRoom.Value));
    }

    internal void DigUnreachable(int room)
    {
        if (DigBoard is not { } board || (uint)room >= 25 || (blockedRooms & 1 << room) != 0 ||
            board.Owner(room) != self && board.Finder != self) return;
        blockedRooms |= 1 << room;
        PublishDig(new(digReport.Done & ~(1 << room), DigStage.Blocked, room));
        digDirty = true;
    }

    internal bool ResolveDig(int pendingRooms, bool observable)
    {
        if (DigBoard is not { } board) return false;
        if (observable && !board.Collected && board.Target < 0)
        {
            int assigned = board.Assigned(self);
            int done = assigned & ~pendingRooms;
            if ((assigned & blockedRooms) == 0 && (digReport.Stage != DigStage.Blocked || digSends > 0))
                PublishDig(new(done, done == assigned ? DigStage.Ready : DigStage.Searching));
        }
        DigStatus = board.Collected ? "已確認領取" : digMismatch != 0 ? "房間分配不一致，等待核對地圖" :
            board.Target >= 0 ? $"第 {board.Target + 1} 房 · 隊員 {board.Finder + 1} 處理，等待領取" :
            board.Resolved ? "全隊搜索完成" :
            digReport.Stage == DigStage.Blocked ? "路線受阻，等待接管" :
            digReport.Stage == DigStage.Ready ? "本機搜索完成，等待隊友回報" :
            $"本機房間 {string.Join("、", Enumerable.Range(0, 25).Where(r => (board.Assigned(self) & 1 << r) != 0).Select(r => r + 1))}";
        return board.Collected || digMismatch == 0 && board.Resolved;
    }

    private void PublishDig(DigReport report)
    {
        report = report with { Rejected = blockedRooms };
        if (DigBoard is not { } board || digSerial > 0 && report == digReport) return;
        bool changed = digReport.Stage != report.Stage || digReport.Room != report.Room;
        int prior = board.Finder;
        if (!board.Observe(self, Floor, board.Layout, ++digSerial, report)) return;
        if (prior != board.Finder) digElectionUntil = Environment.TickCount64 + 1250;
        digReport = report;
        if (!changed) return;
        digSends = 0;
        digReply = true;
        digAt = Environment.TickCount64 + (report.Found ? 0 : 350 + self * 440);
        context?.RecordDiagnostic?.Invoke("party-dig-status", new { Floor, self, stage = report.Stage.ToString(), report.Done, report.Room });
    }
}
