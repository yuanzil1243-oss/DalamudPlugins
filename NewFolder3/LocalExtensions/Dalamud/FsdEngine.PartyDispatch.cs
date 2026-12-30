using Dalamud.Bindings.ImGui;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud.GameState;
using DeepDungeon.Fsd.Dalamud.Runtime;
using DeepDungeon.Fsd.Dalamud.Runtime.Entry;
using global::Dalamud.Game.ClientState.Conditions;
using DeepDungeon.Fsd.Dalamud.Runtime.Scenarios;
using DeepDungeon.Fsd.Runtime;

namespace DeepDungeon.Fsd.Dalamud;

internal sealed partial class PartyDispatch(PartyOrder order, int self, int leader, int? localSlot = null)
{
    internal required Func<string, bool> Send;
    internal readonly PartyOrder Order = order;
    internal readonly PartyBarrier Barrier = new(order.Policy.Participants);
    internal readonly int Self = self;
    internal readonly int Leader = leader;
    internal bool Captain => Self == Leader;
    internal int Group = order.First;
    internal bool Waiting = true, Completed, Cancelled, Released, Wiped;
    internal bool Restocking;
    internal int? Slot = order.Mode == 0 ? null : localSlot;
    internal PreparedSaveBinding? EntrySource(int maxFloor) => Prepared
        ? new(expectedFloor: Group, requiredSlot: Slot, maxFloor: maxFloor) { PartyEntry = true }
        : null;
    internal int Serial, Attempts;
    internal bool RepeatState;
    internal long NextSend, NextOffer;
    internal int Offers, Polls;
    internal long NextPoll;
    internal long ReleaseAfter, StartedAt;
    internal string Go => $"{PartyOrder.Prefix} {Order.Id} GO {Group}";
    internal bool Paused => (Barrier.Paused & 1 << Self) != 0;
    internal bool Attach => ReattachedGroup == Group || Group == Order.First && Order.Mode == 2;
    internal bool Regrouping => Waiting && Group != Order.First;
    internal void ResetReadiness(long now)
    {
        Barrier.BeginRound(Group, Captain && Regrouping);
        Polls = Attempts = 0;
        NextPoll = now + (Regrouping ? 4000 : 26000);
        NextSend = now + 500 + 430 * Self;
        ReleaseAfter = now + 1500;
        if (Captain) StatePacket(Paused);
    }

    internal bool TryConfirmReturns(long now)
    {
        if (!Captain || !Regrouping || !Barrier.CollectingReturns || !Barrier.AllReported(Group)) return false;
        if (now < ReleaseAfter || ConfirmFailures >= 3) return true;
        if (!Send($"{PartyOrder.Prefix} {Order.Id} CHECK {Group}"))
        {
            ReleaseAfter = now + (++ConfirmFailures == 1 ? 2500 : 9000);
            return true;
        }
        ReleaseAfter = now + 2500;
        Barrier.ConfirmReturns(Leader);
        Polls = 0;
        NextPoll = now + 8000;
        return true;
    }

    internal bool ObserveState(int sender, int seq, int ready, bool paused) =>
        (!Regrouping || ready == Group) && Barrier.Observe(sender, seq, ready, paused);

    internal bool Prepared => Group != Order.First || Order.Mode == 1;
    internal string StatePacket(bool pause)
    {
        int ready = Waiting && !Restocking ? Group : 0;
        Barrier.Observe(Self, ++Serial, ready, pause);
        return $"{PartyOrder.Prefix} {Order.Id} {Serial} {ready} {(pause ? 1 : 0)}";
    }
}

internal partial class FsdEngine
{
    private PartyDispatch? dispatch;
    private readonly Queue<(string Name, uint World, string Text)> inbox = new();
    private bool subscribed, respond = true, useExisting, partyDig;
    private PartyHeightMode partyHeightMode = PartyHeightMode.Automatic;
    private float partyHeightFixed = -7f;
    private int first = 1, last = 10;
    private int? nextPartySlot;
    private static readonly string[] PartySlots = ["自動按起始層", "存檔 1", "存檔 2"];
    private static readonly string[] PartyHeightModes = ["自動", "固定", "關閉"];
    private long lastOrder, invalidSince, warnedClockOrder;
    private static long PartyNow => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    private void DrawDispatch()
    {
        if (dispatch is not { } task)
        {
            PartySection("本機設定");
            ImGui.Checkbox("允許自動響應隊長（本次載入）", ref respond);
            if (respond && !partyListening)
                ImGui.TextDisabled("隊員等待隊長開始，自動同步高度與挖寶");
            int slotIndex = (nextPartySlot ?? -1) + 1;
            PartyInputWidth();
            if (ImGui.Combo("本機續打槽位", ref slotIndex, PartySlots, PartySlots.Length))
                nextPartySlot = slotIndex == 0 ? null : slotIndex - 1;
            if (nextPartySlot.HasValue)
                ImGui.TextDisabled("僅下次任務有效。新建仍只使用空槽。");
            ImGui.Spacing();
            if (recoverable != null)
            {
                if (!respond || Environment.TickCount64 > recoverable.RetryUntil) recoverable = null;
                else
                {
                    ImGui.TextWrapped("等待原隊長重新確認，兩分鐘內最多重試兩次。本內請隊長點「重送狀態」。");
                    if (ImGui.Button("取消接續")) recoverable = null;
                }
            }
            return;
        }
        PartySection($"第 {task.Group}–{task.Group + 9} 層   /   目標 {task.Order.Last} 層");
        int floorNow = PartyScenario.Current?.Floor ?? 0;
        if (floorNow > 0)
            ImGui.ProgressBar(Math.Clamp((float)(floorNow - task.Order.First + 1) /
                (task.Order.Last - task.Order.First + 1), 0, 1), new System.Numerics.Vector2(-1, 0), $"目前第 {floorNow} 層");
        if (task.Slot is int slot) ImGui.TextUnformatted($"本機組隊存檔 {slot + 1}");
        ImGui.TextWrapped($"隊長同步的飛天遁地：{task.Order.Height.Label}");
        ImGui.TextWrapped(task.Order.Dig
            ? "組隊挖寶 · " + (PartyScenario.Current?.DigStatus ?? "等待普通層")
            : "組隊挖寶 · 關閉");
        if (observedPartyHeight is { } h && h.Order == task.Order.Id)
            ImGui.TextWrapped($"本機偏移：{h.Actual:+0.0;-0.0;0.0} 米" +
                (h.Planned == h.Actual ? "" : $"（預期 {h.Planned:+0.0;-0.0;0.0} 米，未生效）"));
        if (task.Completed)
        {
            ImGui.TextWrapped(partyNote.Length > 0 ? partyNote : "本組已通關，等待返回入口與重新核對小隊。");
            return;
        }
        if (task.Regrouping)
            ImGui.TextWrapped(task.Barrier.ConfirmingReturns ? "全員已報到，正在複核本組就緒與暫停狀態。" :
                "已回入口，等待同隊成員出本並重新報到。本內外隊頻互不可見。");
        else if (task.Waiting) ImGui.TextWrapped("等待參與者就緒及所有暫停發起人繼續。");
        PartySection("小隊狀態");
        if (ImGui.BeginTable("##PartyStatus", 2, ImGuiTableFlags.BordersInnerH | ImGuiTableFlags.SizingStretchProp))
        {
            ImGui.TableSetupColumn("成員", ImGuiTableColumnFlags.WidthStretch, 1);
            ImGui.TableSetupColumn("狀態", ImGuiTableColumnFlags.WidthStretch, 1.3f);
            for (int i = 0; i < partySeats.Length; i++)
            {
                if ((partySettings.Participants & 1 << i) == 0) continue;
                string status = task.Failures[i] ?? ((task.Barrier.Paused & 1 << i) != 0 ? "申請暫停" :
                    task.Regrouping && !task.Captain && i == task.Leader ? "等待隊長在本外放行" :
                    task.Regrouping && task.Captain && !task.Barrier.Ready(i, task.Group) ?
                        task.Barrier.ConfirmingReturns ? "等待再次確認" : "等待出本報到" :
                    task.Waiting && !task.Captain && i == task.Leader ? "隊長 · 等待放行" :
                    task.Waiting ? task.Barrier.Ready(i, task.Group) ? "已就緒" : $"等待第 {task.Group} 層就緒回覆" :
                    task.Attach ? "接續中" : PartyScenario.Current is { } active &&
                        (active.Arrival.Missing & 1 << i) == 0 ? "已入場" : "等待入場");
                ImGui.TableNextRow();
                ImGui.TableSetColumnIndex(0);
                ImGui.TextUnformatted(partySeats[i].Name);
                ImGui.TableSetColumnIndex(1);
                if (task.Failures[i] != null || (task.Barrier.Paused & (1 << i)) != 0)
                    ImGui.TextColored(new System.Numerics.Vector4(1, .72f, .32f, 1), status);
                else ImGui.TextWrapped(status);
            }
            ImGui.EndTable();
        }
        ImGui.Spacing();
        if (PartyButton(!task.Paused ? "暫停" : task.Waiting ? "繼續" : "取消暫停"))
        {
            PublishState(task, !task.Paused);
            task.RepeatState = true;
            task.Attempts = 1;
            task.NextSend = Environment.TickCount64 + 3500;
        }
        ImGui.SameLine();
        if (PartyButton("重送狀態") && task.AllowResend(Environment.TickCount64))
        {
            if (PartyScenario.Current is { Floor: > 0 } scenario)
            {
                if (task.Captain && !scenario.Returning)
                    task.Send($"{PartyOrder.Prefix} {task.Order.Id} RESUME {task.Group} {scenario.Floor}");
                scenario.ResyncFloor();
            }
            else if (task.Captain && task.Released) task.Send(task.Go);
            else if (task.Captain)
            {
                if (task.Group == task.Order.First) task.Send(task.Order.Encode(partyKey));
                task.RestartPolling(Environment.TickCount64);
            }
            else PublishState(task, task.Paused);
        }
        if (task.Captain && task.Waiting && (task.Exhausted || task.ConfirmFailures >= 3 || task.GoAttempts >= 3))
            ImGui.TextWrapped("已達詢問上限。請核對隊員自動響應、版本與雙方系統時間。校時後請重新開始。");
        else if (task.Waiting && Environment.TickCount64 - task.StartedAt > 30000 && task.Barrier.Paused == 0)
            ImGui.TextWrapped("等待超過 30 秒。請核對隊員自動響應、版本、隊頻及雙方系統時間。");
        if (partyNote.Length > 0) ImGui.TextWrapped(partyNote);
    }

    private void DrawPartyStart()
    {
        bool captain = PartySelf >= 0 && partySeats[PartySelf].Leader;
        if (!captain) { ImGui.TextWrapped("調度者須與遊戲小隊隊長一致，請由小隊隊長開始。"); return; }
        var facts = CurrentDutyResumeScenario.ReadFacts(_dutyState, IsRunActive);
        uint dungeon = facts.InDuty ? facts.DungeonId : _configuration.Farming.DungeonId;
        ImGui.Checkbox("組隊挖寶", ref partyDig);
        if (partyDig && ImGui.IsItemHovered())
            ImGui.SetTooltip("各自分房盲踩，發現者開箱，全隊完成或確認領取後下樓。");
        int heightIndex = (int)partyHeightMode;
        PartyInputWidth();
        if (ImGui.Combo("飛天遁地", ref heightIndex, PartyHeightModes, PartyHeightModes.Length))
            partyHeightMode = (PartyHeightMode)heightIndex;
        if (partyHeightMode == PartyHeightMode.Fixed)
        {
            PartyInputWidth();
            ImGui.SliderFloat("普通層偏移（米）", ref partyHeightFixed, -15, 15, "%.1f");
        }
        PartySection($"入場設定 · {ExtensionDungeonCatalog.ShortName(dungeon)}");
        if (facts.InDuty)
        {
            if (facts.Floor > last) last = (facts.Floor + 9) / 10 * 10;
            ImGui.TextDisabled($"從目前第 {facts.Floor} 層接續");
        }
        else
        {
            ImGui.Checkbox("使用既有存檔", ref useExisting);
            if (useExisting) ImGui.TextWrapped("填寫存檔顯示的起始層。若兩檔同層，請各自在上方指定本機槽位。");
            PartyInputWidth();
            ImGui.InputInt("起始層", ref first, 10);
        }
        PartyInputWidth();
        ImGui.InputInt("目標層（10 的倍數）", ref last, 10);
        ImGui.Spacing();
        bool start = PartyButton("開始組隊任務");
        ImGui.SameLine();
        ImGui.BeginDisabled(Environment.TickCount64 < partyShareAfter);
        bool share = PartyButton("分享分工");
        ImGui.EndDisabled();
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("只發送分工。開始任務時才會同步高度與組隊挖寶。");
        if (share) { SharePartyAssignment(); return; }
        if (!start || !PartyStillMatches()) return;
        int floor = first;
        if (facts.InDuty && !ContinueExplorationPolicy.TryAttach(facts, out floor, out partyNote, party: true)) return;
        var height = new PartyHeight(partyHeightMode, partyHeightMode == PartyHeightMode.Fixed
            ? (int)MathF.Round(partyHeightFixed * 10) : 0);
        var order = new PartyOrder(PartyNow, dungeon, floor, last, facts.InDuty ? 2 : useExisting ? 1 : 0, partySettings, height, partyDig);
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
        recoverable = null;
        dispatch = new(order, PartySelf, leader, nextPartySlot) { Send = SendPartyPacket };
        nextPartySlot = null;
        BeginRound(dispatch);
        if (dispatch != null) lastOrder = order.Id;
    }

    private void BeginRound(PartyDispatch task)
    {
        bool resume = task.ReattachedGroup == task.Group;
        task.Completed = false;
        task.Waiting = !resume;
        task.Released = resume;
        task.Restocking = !task.Attach && _configuration.AutoExchangePotion;
        task.BeginHandshake();
        StartPartyRound(task);
        if (dispatch == null)
        {
            if (task.Captain && task.Group != task.Order.First)
                task.Send($"{PartyOrder.Prefix} {task.Order.Id} STOP");
            else if (!task.Captain)
                ReportPartyFailure(task, task.StartFailure, true);
        }
    }

    private void StartPartyRound(PartyDispatch task)
    {
        var o = task.Order;
        var facts = CurrentDutyResumeScenario.ReadFacts(_dutyState, IsRunActive);
        string error = "";
        task.RoundJob = facts.Job;
        if (!task.Attach && (Service.Condition[ConditionFlag.BoundByDuty] ||
            Service.Condition[ConditionFlag.BoundByDuty56] || Service.Condition[ConditionFlag.BoundByDuty95] ||
            !PtEntryText.TryForDungeon(o.Dungeon, out var text) ||
            !task.Prepared && !text.SupportsStartFloor(task.Group)))
        { partyNote = "請確認已離開其他副本，並選擇有效的新建樓層或既有存檔。"; dispatch = null; return; }
        if (facts.Transitioning || !facts.PlayerAlive || facts.Character != partySeats[task.Self].Id ||
            facts.Job == 0 || facts.InDuty != task.Attach ||
            task.Attach && (!ContinueExplorationPolicy.TryAttach(facts, out int group, out error, party: true) ||
                group != task.Group || facts.DungeonId != o.Dungeon) ||
            o.Dungeon is 1 or 2 && facts.Job is not (23 or 31 or 38) && !PartyRoles.ExtraJob(facts.Job) ||
            !FarmingPlan.TryCreate(FarmingMode.DeepProgression, SaveUse.Create, 1, 1, false, false,
                true, true, false, out var template, out error, o.Dungeon))
        { partyNote = error.Length > 0 ? error : "請核對職業、角色存活、地宮與樓層。"; dispatch = null; return; }
        var p = o.Policy;
        var plan = o.BindRoundPlan(template!, task.Group, facts.Character, facts.Job);
        if (!ExtensionDungeonCatalog.SupportsPlan(plan))
        { partyNote = "此地宮不支援目前的組隊任務設定，尚未申請入場。"; dispatch = null; return; }
        task.StartedAt = Environment.TickCount64;
        partyNote = "";
        task.StartFailure = "START";
        if (!TryStartOutsideDutyFsd(() => new PartyScenario(plan, task.Group, partySeats, task.Self, p,
            s => partyNote = s, task), 1, false, DetailedMapUsagePolicy.ScenarioKey(plan), out error, partySession: true)
            || PartyScenario.Current == null)
        {
            if (!TryValidateRotation(out _)) task.StartFailure = "ROTATION";
            dispatch = null;
            if (partyNote.Length == 0) partyNote = error;
            return;
        }
        task.RepeatState = false;
        task.ResetReadiness(Environment.TickCount64);
        _ddHost?.Context?.RecordDiagnostic?.Invoke("party-round-wait", new { task.Group, task.Captain, task.Self,
            entryMode = task.Attach ? "attach" : task.Prepared ? "existing" : "new",
            sourceSlot = task.Slot, plan.StartFloor, o.Last, paused = task.Barrier.Paused, participants = task.Order.Policy.Participants });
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
            9 when fields[2] == "DIG" => "DIG",
            9 => "ORDER",
            >= 3 when fields[2] is "STOP" or "CHECK" or "GO" or "IN" or "BOSS" or "USE" or "FULL" or "RAISE" or "FAIL" or "RESUME" => fields[2],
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
            if (TryRecoverParty(seats, sender, text)) return;
            if (!respond || IsRunActive || !seats[sender].Leader) return;
            long now = PartyNow;
            if (!PartyOrder.Read(text, PartyRoster.Key(seats), seats.Length, now, out var order, out var delta))
            {
                if (delta is long skew && now - skew != warnedClockOrder && now - skew > lastOrder)
                {
                    warnedClockOrder = now - skew;
                    partyNote = $"啟動指令與本機時間相差約 {Math.Abs(skew) / 1000} 秒，已停止接收本次指令。請雙方在 Windows「設定 → 時間與語言 → 日期與時間」點「立即同步」，再由隊長重新開始。";
                    Service.Chat.Print($"[NF3] {partyNote}");
                }
                return;
            }
            if (order.Id <= lastOrder) return;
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
            // CHECK is a fresh request, including after the initial retries
            // were exhausted on the other side of an instance boundary.
            task.RequestState(Environment.TickCount64);
            return;
        }
        if (text == task.Go && sender == task.Leader && task.Waiting && !task.Paused && !task.Restocking)
        {
            task.Released = true;
            task.Waiting = false;
            return;
        }
        if (text == $"{PartyOrder.Prefix} {task.Order.Id} STOP" && sender == task.Leader)
        { task.Cancelled = true; return; }
        var fields = text.Split(' ');
        if (fields.Length >= 3 && fields[2] == "FAIL")
        {
            if (task.ReceiveFailure(sender, fields))
                partyNote = $"{seats[sender].Name} · {task.Failures[sender]}";
            return;
        }
        if (fields.Length >= 4 && fields[1] == task.Order.Id.ToString() &&
            fields[2] is "IN" or "BOSS" or "FULL" or "USE" or "RAISE" or "DIG")
        {
            PartyScenario.Current?.ReceiveSignal(sender, fields);
            return;
        }
        if (fields.Length != 5 || fields[1] != task.Order.Id.ToString() ||
            !int.TryParse(fields[2], out int seq) || !int.TryParse(fields[3], out int ready) ||
            fields[4] is not ("0" or "1")) return;
        if (!task.ObserveState(sender, seq, ready, fields[4] == "1")) return;
        if (task.Failures[sender] != null) { task.Failures[sender] = null; partyNote = ""; }
        if (task.Captain && task.Released && ready == task.Group && fields[4] == "0" &&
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
        bool checkRoster = !t.Cancelled && !DutyState.IsClientTransitioning && PartyScenario.Current?.Returning != true;
        var roster = checkRoster ? PartyRoster.Read() : partySeats;
        if (!partySeats.SequenceEqual(roster))
        {
            if (invalidSince == 0)
            {
                invalidSince = now;
                if (t.Regrouping) t.ResetReadiness(now);
            }
            if ((t.Regrouping || t.Completed && t.Group + 9 < t.Order.Last) &&
                !Service.PartyList.IsAlliance && PartyRoster.PartialDuringReturn(partySeats, roster))
            {
                partyNote = "隊員仍在退本或載入小隊，名單恢復後重新報到。可手動停止協作。";
                return;
            }
            bool loading = (t.Completed || t.Waiting) && (roster.Length == 0 || !roster.Any(x => x.Leader));
            if (now - invalidSince < (loading ? 90000 : 5000))
            { partyNote = loading ? "等待過圖後的小隊名單，尚未放行。" : "隊伍或隊長不一致，暫停調度並等待確認。"; return; }
            partyNote = "小隊隊長或成員不一致，任務已停止。";
            t.Cancelled = true;
        }
        else
        {
            if (invalidSince != 0)
            {
                partyNote = "";
                if (t.Regrouping && checkRoster)
                {
                    // Stagger from roster recovery, not from the earlier zone-out.
                    t.NextSend = now + 500 + 430 * t.Self;
                    t.NextPoll = now + 4000;
                }
            }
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
                var facts = CurrentDutyResumeScenario.ReadFacts(_dutyState, IsRunActive);
                if (!facts.ObservationValid || facts.Transitioning || facts.InDuty ||
                    !facts.PlayerAlive || facts.Character == 0 || facts.Job == 0)
                { partyNote = "已返回入口，等待本機角色與副本資料恢復。"; return; }
                t.Group += 10;
                t.Retries = 0;
                BeginRound(t);
                return;
            }
            if ((!t.Completed || t.Cancelled) && !t.Wiped && t.Captain) t.Send($"{PartyOrder.Prefix} {t.Order.Id} STOP");
            if (!t.Captain && !t.Completed && !t.Wiped && !t.Cancelled)
                ReportPartyFailure(t, t.EndFailure ?? "INTERRUPTED", t.EndFailure == null);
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
        // A first report proves the member returned, not that everyone
        // heard their latest pause. Ask again once all can share party chat.
        if (t.Restocking) return;
        if (t.TryConfirmReturns(now))
        {
            if (t.Barrier.ConfirmingReturns)
                _ddHost?.Context?.RecordDiagnostic?.Invoke("party-return-check", new { t.Group, paused = t.Barrier.Paused });
            return;
        }
        if (t.Captain && t.GoAttempts < 3 && (t.Group != t.Order.First || t.Offers > 0) && now >= t.ReleaseAfter && t.Barrier.CanStart(t.Group))
        {
            t.GoAttempts++;
            t.ReleaseAfter = now + 2500;
            if (t.Send(t.Go)) { t.Waiting = false; t.Released = true; }
            else partyNote = "開始訊息發送失敗，等待重送。";
        }
        // Once the bounded retries are spent, still accept a late report or a manual resend.
        if (!t.Exhausted && PartyReturnPolicy.NeedsPoll(t.Captain, t.Waiting, t.Paused, t.Barrier.CanStart(t.Group), now, t.NextPoll))
        {
            t.SchedulePoll(now);
            t.Send($"{PartyOrder.Prefix} {t.Order.Id} CHECK {t.Group}");
        }
        if (!t.Captain && now >= t.NextSend && t.Attempts < 3 && (!t.Paused || t.Attempts < 2))
        {
            PublishState(t, t.Paused);
            t.NextSend = now + 8500;
            t.Attempts++;
        }
    }
}
