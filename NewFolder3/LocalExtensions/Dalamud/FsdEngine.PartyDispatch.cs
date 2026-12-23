using Dalamud.Bindings.ImGui;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud.GameState;
using DeepDungeon.Fsd.Dalamud.Runtime;
using DeepDungeon.Fsd.Dalamud.Runtime.Entry;
using global::Dalamud.Game.ClientState.Conditions;
using DeepDungeon.Fsd.Dalamud.Runtime.Scenarios;
using DeepDungeon.Fsd.Runtime;

namespace DeepDungeon.Fsd.Dalamud;

internal sealed class PartyDispatch(PartyOrder order, int self, int leader)
{
    internal required Func<string, bool> Send;
    internal readonly PartyOrder Order = order;
    internal readonly PartyBarrier Barrier = new(order.Policy.Participants);
    internal readonly int Self = self;
    internal readonly int Leader = leader;
    internal bool Captain => Self == Leader;
    internal int Group = order.First;
    internal bool Waiting = true, Completed, Cancelled, Released, Wiped;
    internal int? Slot;
    internal int Serial, Attempts;
    internal bool RepeatState;
    internal long NextSend, NextOffer;
    internal int Offers, Polls;
    internal long NextPoll;
    internal long ReleaseAfter, StartedAt;
    internal string Go => $"{PartyOrder.Prefix} {Order.Id} GO {Group}";
    internal bool Paused => (Barrier.Paused & 1 << Self) != 0;
    internal bool Attach => Group == Order.First && Order.Mode == 2;
    internal bool Prepared => Group != Order.First || Order.Mode == 1;
    internal string StatePacket(bool pause)
    {
        int ready = Waiting ? Group : 0;
        Barrier.Observe(Self, ++Serial, ready, pause);
        return $"{PartyOrder.Prefix} {Order.Id} {Serial} {ready} {(pause ? 1 : 0)}";
    }
}

internal partial class FsdEngine
{
    private PartyDispatch? dispatch;
    private readonly Queue<(string Name, uint World, string Text)> inbox = new();
    private bool subscribed, respond = true, useExisting;
    private PartyHeightMode partyHeightMode = PartyHeightMode.Automatic;
    private float partyHeightFixed = -7f;
    private int first = 1, last = 10;
    private long lastOrder, invalidSince;
    private static long PartyNow => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    private void DrawDispatch()
    {
        if (dispatch is not { } task)
        {
            ImGui.Checkbox("允許自動響應小隊隊長（本次載入）", ref respond);
            return;
        }
        ImGui.TextWrapped($"第 {task.Group}–{task.Group + 9} 層，目標 {task.Order.Last} 層");
        ImGui.TextWrapped($"隊長同步的飛天遁地：{task.Order.Height.Label}");
        if (observedPartyHeight is { } h && h.Order == task.Order.Id)
            ImGui.TextWrapped($"本機偏移：{h.Actual:+0.0;-0.0;0.0} 米" +
                (h.Planned == h.Actual ? "" : $"（預期 {h.Planned:+0.0;-0.0;0.0} 米，未生效）"));
        if (task.Waiting) ImGui.TextWrapped("等待參與者就緒及所有暫停發起人繼續。");
        for (int i = 0; i < partySeats.Length; i++)
        {
            if ((partySettings.Participants & 1 << i) == 0) continue;
            string status = (task.Barrier.Paused & 1 << i) != 0 ? "申請暫停" :
                task.Waiting ? task.Barrier.Ready(i, task.Group) ? "已就緒" : "等待回覆" :
                task.Attach ? "接續中" : PartyScenario.Current is { } active &&
                    (active.Arrival.Missing & 1 << i) == 0 ? "已入場" : "等待入場";
            ImGui.TextUnformatted($"{partySeats[i].Name} · {status}");
        }
        if (ImGui.Button(!task.Paused ? "暫停" : task.Waiting ? "繼續" : "取消暫停"))
        {
            PublishState(task, !task.Paused);
            task.RepeatState = true;
            task.Attempts = 1;
            task.NextSend = Environment.TickCount64 + 3500;
        }
        ImGui.SameLine();
        if (ImGui.Button("重送狀態"))
        {
            if (PartyScenario.Current is { Floor: > 0 } scenario) scenario.ResyncFloor();
            else if (task.Captain && task.Released) task.Send(task.Go);
            else if (task.Captain && task.Group == task.Order.First)
                task.Send(task.Order.Encode(partyKey));
            else PublishState(task, task.Paused);
        }
        if (task.Waiting && Environment.TickCount64 - task.StartedAt > 30000 && task.Barrier.Paused == 0)
            ImGui.TextWrapped("等待超過 30 秒，請確認全隊版本一致、隊頻與隊員狀態正常，必要時重送或停止。");
        if (partyNote.Length > 0) ImGui.TextWrapped(partyNote);
    }

    private void DrawPartyStart()
    {
        bool captain = PartySelf >= 0 && partySeats[PartySelf].Leader;
        if (!captain) { ImGui.TextWrapped("調度者須與遊戲小隊隊長一致，請由小隊隊長開始。"); return; }
        var facts = CurrentDutyResumeScenario.ReadFacts(_dutyState, IsRunActive);
        uint dungeon = facts.InDuty ? facts.DungeonId : _configuration.Farming.DungeonId;
        ImGui.TextWrapped($"地宮：{ExtensionDungeonCatalog.ShortName(dungeon)}（本外沿用 FSD 選擇）");
        ImGui.TextUnformatted("飛天遁地（全隊，開始時同步）");
        if (ImGui.RadioButton("自動##party-height", partyHeightMode == PartyHeightMode.Automatic))
            partyHeightMode = PartyHeightMode.Automatic;
        ImGui.SameLine();
        if (ImGui.RadioButton("固定##party-height", partyHeightMode == PartyHeightMode.Fixed))
            partyHeightMode = PartyHeightMode.Fixed;
        ImGui.SameLine();
        if (ImGui.RadioButton("關閉##party-height", partyHeightMode == PartyHeightMode.Off))
            partyHeightMode = PartyHeightMode.Off;
        if (partyHeightMode == PartyHeightMode.Fixed)
            ImGui.SliderFloat("普通層偏移（米）", ref partyHeightFixed, -15, 15, "%.1f");
        ImGui.TextWrapped("自動沿用各宮規則。固定只在普通層生效。Boss、結算、過圖、倒地與本層手動時歸零。");
        if (facts.InDuty && facts.Floor > last) last = (facts.Floor + 9) / 10 * 10;
        if (!facts.InDuty)
        {
            ImGui.Checkbox("使用既有存檔", ref useExisting);
            ImGui.InputInt("起始層", ref first, 10);
        }
        ImGui.InputInt("目標層（10 的倍數）", ref last, 10);
        if (!ImGui.Button("開始組隊任務") || !PartyStillMatches()) return;
        int floor = first;
        if (facts.InDuty && !ContinueExplorationPolicy.TryAttach(facts, out floor, out partyNote)) return;
        var height = new PartyHeight(partyHeightMode, partyHeightMode == PartyHeightMode.Fixed
            ? (int)MathF.Round(partyHeightFixed * 10) : 0);
        var order = new PartyOrder(PartyNow, dungeon, floor, last, facts.InDuty ? 2 : useExisting ? 1 : 0, partySettings, height);
        if (!PartyOrder.Read(order.Encode(partyKey), partyKey, partySeats.Length, PartyNow, out _) ||
            (partySettings.Participants & 1 << PartySelf) == 0)
        { partyNote = "請核對參與名單、起始層（1、11…）與目標層。"; return; }
        StartOrder(order);
    }

    private void StartOrder(PartyOrder order)
    {
        int leader = Array.FindIndex(partySeats, x => x.Leader);
        if (leader < 0 || PartySelf < 0 || (order.Policy.Participants & 1 << leader) == 0 ||
            (order.Policy.Participants & 1 << PartySelf) == 0 || IsRunActive || ProgressionPauseLocked) return;
        partySettings = order.Policy;
        partyProposal = null;
        invalidSince = 0;
        dispatch = new(order, PartySelf, leader) { Send = SendPartyPacket };
        BeginRound(dispatch);
        if (dispatch != null) lastOrder = order.Id;
    }

    private void BeginRound(PartyDispatch task)
    {
        var o = task.Order;
        var facts = CurrentDutyResumeScenario.ReadFacts(_dutyState, IsRunActive);
        string error = "";
        if (!task.Attach && (Service.Condition[ConditionFlag.BoundByDuty] ||
            Service.Condition[ConditionFlag.BoundByDuty56] || Service.Condition[ConditionFlag.BoundByDuty95] ||
            !PtEntryText.TryForDungeon(o.Dungeon, out var text) ||
            !task.Prepared && !text.SupportsStartFloor(task.Group)))
        { partyNote = "請確認已離開其他副本，並選擇有效的新建樓層或既有存檔。"; dispatch = null; return; }
        if (facts.Transitioning || !facts.PlayerAlive || facts.Character != partySeats[task.Self].Id ||
            facts.Job == 0 || facts.InDuty != task.Attach ||
            task.Attach && (!ContinueExplorationPolicy.TryAttach(facts, out int group, out error) ||
                group != task.Group || facts.DungeonId != o.Dungeon) ||
            o.Dungeon is 1 or 2 && facts.Job is not (23 or 31 or 38) ||
            !FarmingPlan.TryCreate(FarmingMode.DeepProgression, SaveUse.Create, 1, 1, false, false,
                true, true, false, out var template, out error, o.Dungeon))
        { partyNote = error.Length > 0 ? error : "請核對職業、角色存活、地宮與樓層。"; dispatch = null; return; }
        var p = o.Policy;
        var plan = template! with { ExternalSave = true, ExternalSaveCharacter = facts.Character,
            ExternalSaveJob = facts.Job, StartFloor = task.Group, OpenGold = (p.Chests & 1) != 0,
            OpenSilver = (p.Chests & 2) != 0, OpenBronze = (p.Chests & 4) != 0 };
        task.Waiting = true;
        task.Released = false;
        task.StartedAt = Environment.TickCount64;
        task.ReleaseAfter = task.StartedAt + 1500;
        task.Completed = false;
        partyNote = "";
        if (!TryStartOutsideDutyFsd(() => new PartyScenario(plan, task.Group, partySeats, task.Self, p,
            s => partyNote = s, task), 1, false, DetailedMapUsagePolicy.ScenarioKey(plan), out error, partySession: true)
            || PartyScenario.Current == null)
        { dispatch = null; if (partyNote.Length == 0) partyNote = error; return; }
        task.RepeatState = false;
        task.Attempts = task.Polls = 0;
        task.NextPoll = Environment.TickCount64 + 26000;
        task.NextSend = Environment.TickCount64 + 500 + 430 * task.Self;
        if (task.Captain) PublishState(task, task.Paused);
    }

    private void PublishState(PartyDispatch task, bool paused)
    {
        var text = task.StatePacket(paused);
        if (!task.Captain && !task.Send(text))
            partyNote = "隊頻發送失敗，請重送狀態。";
    }

    private bool SendPartyPacket(string data)
    {
        bool sent = DispatchCompanionCommand("/p " + data);
        RecordPartyPacket(data, sent ? "sent" : "send-failed", dispatch?.Self ?? -1);
        return sent;
    }

    // Log routing information only. Never write chat, names or roster fingerprints.
    private void RecordPartyPacket(string data, string direction, int seat)
    {
        var fields = data.Split(' ', 9);
        string action = fields.Length switch
        {
            9 => "ORDER",
            >= 3 when fields[2] is "STOP" or "CHECK" or "GO" or "IN" or "BOSS" or "USE" or "FULL" or "RAISE" => fields[2],
            5 => "STATE",
            _ => "UNKNOWN"
        };
        _ddHost?.Context?.RecordDiagnostic?.Invoke("party-message", new {
            protocol = PartyOrder.Prefix, direction, action, seat, group = dispatch?.Group,
            floor = PartyScenario.Current?.Floor });
    }

    private void ReceiveParty(string name, uint world, string text)
    {
        if (text.Length > 180 || world == 0) return;
        var seats = PartyRoster.Read();
        int sender = Array.FindIndex(seats, s => s.Name == name && s.World == world);
        if (sender < 0 || seats[sender].Id == Service.PlayerState.ContentId) return;
        if (!text.StartsWith(PartyOrder.Prefix + " ", StringComparison.Ordinal))
        {
            partyNote = "偵測到舊版組隊訊息，請全隊更新至相同版本後再開始。";
            return;
        }
        if (dispatch is not { } task)
        {
            if (!respond || IsRunActive || !seats[sender].Leader ||
                !PartyOrder.Read(text, PartyRoster.Key(seats), seats.Length, PartyNow, out var order) ||
                order.Id <= lastOrder) return;
            int local = Array.FindIndex(seats, s => s.Id == Service.PlayerState.ContentId);
            if (local < 0 || (order.Policy.Participants & 1 << local) == 0) return;
            IdentifyParty();
            if (partySeats.SequenceEqual(seats))
            {
                StartOrder(order);
                if (dispatch != null) RecordPartyPacket(text, "received", sender);
            }
            return;
        }
        if (task.Cancelled || !seats.SequenceEqual(partySeats) || (task.Order.Policy.Participants & 1 << sender) == 0 ||
            !text.StartsWith($"{PartyOrder.Prefix} {task.Order.Id} ", StringComparison.Ordinal)) return;
        RecordPartyPacket(text, "received", sender);
        if (text == $"{PartyOrder.Prefix} {task.Order.Id} CHECK {task.Group}" && sender == task.Leader && task.Waiting)
        {
            task.Attempts = task.Paused ? 2 : 5;
            task.NextSend = Environment.TickCount64 + 300 + 460 * task.Self;
            return;
        }
        if (text == task.Go && sender == task.Leader && task.Waiting && !task.Paused)
        {
            task.Released = true;
            task.Waiting = false;
            return;
        }
        if (text == $"{PartyOrder.Prefix} {task.Order.Id} STOP" && sender == task.Leader)
        { task.Cancelled = true; return; }
        var fields = text.Split(' ');
        if (fields.Length >= 4 && fields[1] == task.Order.Id.ToString() &&
            fields[2] is "IN" or "BOSS" or "FULL" or "USE" or "RAISE")
        {
            PartyScenario.Current?.ReceiveSignal(sender, fields);
            return;
        }
        if (fields.Length != 5 || fields[1] != task.Order.Id.ToString() ||
            !int.TryParse(fields[2], out int seq) || !int.TryParse(fields[3], out int ready) ||
            fields[4] is not ("0" or "1")) return;
        if (task.Barrier.Observe(sender, seq, ready, fields[4] == "1") &&
            task.Captain && task.Released && ready == task.Group && fields[4] == "0" &&
            Environment.TickCount64 >= task.ReleaseAfter)
        {
            task.Send(task.Go);
            task.ReleaseAfter = Environment.TickCount64 + 2500;
        }
    }

    private void TickPartyDispatch()
    {
        if (!subscribed) { Service.Chat.ChatMessage += OnPartyProposal; subscribed = true; }
        while (inbox.TryDequeue(out var item)) ReceiveParty(item.Name, item.World, item.Text);
        if (dispatch is not { } t) return;
        long now = Environment.TickCount64;
        if (!t.Cancelled && !DutyState.IsClientTransitioning && !partySeats.SequenceEqual(PartyRoster.Read()))
        {
            if (invalidSince == 0) invalidSince = now;
            if (now - invalidSince < 5000)
            { partyNote = "隊伍或隊長不一致，暫停調度並等待確認。"; return; }
            partyNote = "小隊隊長或成員不一致，任務已停止。";
            t.Cancelled = true;
        }
        else
        {
            if (invalidSince != 0) partyNote = "";
            invalidSince = 0;
        }
        if (t.Cancelled || PartyScenario.Current == null)
        {
            if (!t.Cancelled && t.Completed && t.Group + 9 < t.Order.Last)
            {
                if (DutyState.IsClientTransitioning || IsRunActive || _dutyState?.IsTransitioning == true ||
                    Service.Condition[ConditionFlag.BoundByDuty] || Service.Condition[ConditionFlag.BoundByDuty56] ||
                    Service.Condition[ConditionFlag.BoundByDuty95] || Service.Condition[ConditionFlag.WatchingCutscene] ||
                    Service.Condition[ConditionFlag.OccupiedInCutSceneEvent]) return;
                t.Group += 10;
                BeginRound(t);
                return;
            }
            if (!t.Completed && !t.Wiped && t.Captain) t.Send($"{PartyOrder.Prefix} {t.Order.Id} STOP");
            dispatch = null;
            if (PartyScenario.Current != null) _ddHost?.StopFsd("party-cancel");
            return;
        }
        if (DutyState.IsClientTransitioning) return;
        if (!t.Waiting)
        {
            if (!t.Captain && t.Attempts < 3 && now >= t.NextSend && t.RepeatState)
            {
                PublishState(t, t.Paused);
                t.Attempts++;
                t.NextSend = now + 6000;
            }
            return;
        }
        if (t.Captain && t.Group == t.Order.First && t.Offers < 3 && now >= t.NextOffer &&
            (t.Offers == 0 || !t.Barrier.CanStart(t.Group) && t.Barrier.Paused == 0))
        {
            t.Send(t.Order.Encode(partyKey));
            t.Offers++;
            t.NextOffer = now + 9000;
        }
        if (t.Captain && (t.Group != t.Order.First || t.Offers > 0) && now >= t.ReleaseAfter && t.Barrier.CanStart(t.Group))
        {
            t.ReleaseAfter = now + 2500;
            if (t.Send(t.Go)) { t.Waiting = false; t.Released = true; }
            else partyNote = "開始訊息發送失敗，等待重送。";
        }
        if (t.Captain && t.Waiting && t.Barrier.Paused == 0 && now >= t.NextPoll && t.Polls < 3)
        {
            t.Polls++;
            t.NextPoll = now + 20000;
            t.Send($"{PartyOrder.Prefix} {t.Order.Id} CHECK {t.Group}");
        }
        if (!t.Captain && now >= t.NextSend && t.Attempts < 6 && (!t.Paused || t.Attempts < 3))
        {
            PublishState(t, t.Paused);
            t.NextSend = now + (t.Attempts < 3 ? 8500 : 20000);
            t.Attempts++;
        }
    }
}
