using Dalamud.Bindings.ImGui;
using Dalamud.Game.Chat;
using Dalamud.Game.Text;
using Dalamud.Game.Text.SeStringHandling.Payloads;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud.GameState;
using DeepDungeon.Fsd.Dalamud.Runtime;
using DeepDungeon.Fsd.Dalamud.Runtime.Scenarios;
using DeepDungeon.Fsd.Runtime;

namespace DeepDungeon.Fsd.Dalamud;

public sealed partial class FsdApplication
{
    public void DrawPartyPanel()
    {
        ThrowIfDisposed();
        _module.DrawPartyPanel();
    }
}

internal partial class FsdEngine
{
    private PartySeat[] partySeats = [];
    private string partyKey = "", partyNote = "";
    private PartyPolicy partySettings;
    private PartyPolicy? partyProposal;
    private long partyShareAfter;
    private bool partyListening;
    private int PartySelf => Array.FindIndex(partySeats, s => s.Id == Service.PlayerState.ContentId);

    private void ForgetParty()
    {
        recoverable = null;
        partyListening = false;
        partyProposal = null;
        partySeats = [];
        partyKey = "";
    }

    private void IdentifyParty()
    {
        ForgetParty();
        partySeats = PartyRoster.Read();
        partyKey = PartyRoster.Key(partySeats);
        int leader = Array.FindIndex(partySeats, s => s.Leader);
        if (partyKey.Length == 0 || leader < 0 || PartySelf < 0)
        {
            ForgetParty();
            partyNote = "請先組成 2–4 人小隊，等待隊員資料完整再識別。";
            return;
        }
        partySettings = new((1 << partySeats.Length) - 1, leader, 1 << leader, 1 << leader, 61, 3, true);
        partyListening = true;
        partyNote = "已識別。手動隊友請取消參與分工。";
    }

    private void OnPartyProposal(IHandleableChatMessage message)
    {
        if (message.LogKind != XivChatType.Party) return;
        if (message.Message.TextValue.StartsWith(PartyOrder.Prefix + " ", StringComparison.Ordinal) ||
            message.Message.TextValue.StartsWith("NF3P4 ", StringComparison.Ordinal) ||
            message.Message.TextValue.StartsWith("NF3P3 ", StringComparison.Ordinal))
        {
            var player = message.Sender.Payloads.OfType<PlayerPayload>().FirstOrDefault();
            if (player != null && inbox.Count < 32)
                inbox.Enqueue((player.PlayerName, player.World.RowId, message.Message.TextValue.Trim()));
            return;
        }
        if (!partyListening || IsRunActive) return;
        var text = message.Message.TextValue.Trim();
        if (!PartyPolicy.TryRead(text, partyKey, partySeats.Length, out var proposal)) return;
        var sender = message.Sender.Payloads.OfType<PlayerPayload>().FirstOrDefault();
        if (sender != null && !partySeats.Any(s => s.Leader && s.Name == sender.PlayerName)) return;
        if (PartySelf >= 0 && !partySeats[PartySelf].Leader)
            partyProposal = proposal;
    }

    private bool PartyStillMatches()
    {
        if (PartySelf >= 0 && partyKey.Length != 0 && partySeats.SequenceEqual(PartyRoster.Read())) return true;
        ForgetParty();
        partyNote = "小隊隊長或成員不一致，請重新識別。";
        return false;
    }

    private static int PartyBit(string label, int mask, int bit)
    {
        bool value = (mask & bit) != 0;
        return ImGui.Checkbox(label, ref value) ? value ? mask | bit : mask & ~bit : mask;
    }

    private static void PartySection(string title)
    {
        ImGui.Spacing();
        ImGui.Separator();
        ImGui.Spacing();
        ImGui.TextUnformatted(title);
    }

    private static bool PartyButton(string label) =>
        ImGui.Button(label, new System.Numerics.Vector2(
            Math.Min(ImGui.GetFontSize() * 7, ImGui.GetContentRegionAvail().X), 0));

    private static void PartyInputWidth() =>
        ImGui.SetNextItemWidth(Math.Min(260, ImGui.GetContentRegionAvail().X * .57f));

    private void DrawPartyAssignments()
    {
        PartySection("隊員分工");
        var p = partySettings;
        int members = p.Participants, caller = p.Caller, strength = p.Strength, steel = p.Steel;
        if (ImGui.BeginTable("##PartyAssignments", 5, ImGuiTableFlags.BordersInnerH | ImGuiTableFlags.SizingStretchProp))
        {
            try
            {
                ImGui.TableSetupColumn("成員", ImGuiTableColumnFlags.WidthStretch, 1);
                float width = ImGui.GetFontSize() * 2.5f;
                ImGui.TableSetupColumn("參與", ImGuiTableColumnFlags.WidthFixed, width);
                ImGui.TableSetupColumn("帶隊", ImGuiTableColumnFlags.WidthFixed, width);
                ImGui.TableSetupColumn("自身", ImGuiTableColumnFlags.WidthFixed, width);
                ImGui.TableSetupColumn("防禦", ImGuiTableColumnFlags.WidthFixed, width);
                ImGui.TableHeadersRow();
                for (int i = 0; i < partySeats.Length; i++)
                {
                    ImGui.PushID(i);
                    int bit = 1 << i;
                    var seat = partySeats[i];
                    ImGui.TableNextRow();
                    ImGui.TableSetColumnIndex(0);
                    ImGui.TextUnformatted(seat.Name + (i == PartySelf ? " · 我" : "") + (seat.Leader ? " · 隊長" : ""));
                    ImGui.TableSetColumnIndex(1);
                    ImGui.BeginDisabled(i == caller);
                    members = PartyBit("##參與", members, bit);
                    ImGui.EndDisabled();
                    ImGui.TableSetColumnIndex(2);
                    ImGui.BeginDisabled((members & bit) == 0);
                    if (ImGui.RadioButton("##帶隊", caller == i)) caller = i;
                    ImGui.EndDisabled();
                    ImGui.TableSetColumnIndex(3);
                    ImGui.BeginDisabled((members & bit) == 0);
                    strength = PartyBit("##強化自身", strength, bit);
                    ImGui.EndDisabled();
                    ImGui.TableSetColumnIndex(4);
                    ImGui.BeginDisabled((members & bit) == 0);
                    steel = PartyBit("##強化防禦", steel, bit);
                    ImGui.EndDisabled();
                    ImGui.PopID();
                }
            }
            finally { ImGui.EndTable(); }
        }
        PartySection("戰鬥與探索");
        int focus = p.FocusFrom;
        PartyInputWidth();
        ImGui.InputInt("集火起始層", ref focus);
        ImGui.TextDisabled("0 分打，1 全程集火，其他數值從指定層開始");
        bool split = p.Divide;
        ImGui.Checkbox("分房搜普通箱", ref split);
        ImGui.SameLine();
        int boxes = PartyBit("金", p.Chests, 1);
        ImGui.SameLine();
        boxes = PartyBit("銀", boxes, 2);
        ImGui.SameLine();
        boxes = PartyBit("銅", boxes, 4);
        partySettings = new(members, caller, members & strength, members & steel, Math.Clamp(focus, 0, 200), boxes, split);
    }

    private void SharePartyAssignment()
    {
        if (!PartyStillMatches()) return;
        partyShareAfter = Environment.TickCount64 + 5000;
        partyNote = DispatchCompanionCommand("/p " + partySettings.Encode(partyKey))
            ? "已提交隊頻設定。" : "發送失敗，請手動對齊設定。";
    }

    internal void DrawPartyPanel()
    {
        ImGui.PushID("NF3Party");
        try
        {
            ImGui.TextWrapped("組隊協作（測試） · 2–4 人，可由戰士帶遠程 DPS，亦可全遠程。尚未適配正攻（非飛天遁地）。");
            if (ImGui.CollapsingHeader("操作指引##PartyHelp"))
            {
                ImGui.TextWrapped("全隊更新至同版 NF3，確認輸出循環，到同一入口。四宮組隊內置循環支援戰士、機工士、召喚師及黑魔法師。");
                ImGui.TextWrapped("召喚優先瞬發，普通層停用主動範圍攻擊。戰士在集火層前優先探索開箱，集火後用飛斧；使用外部循環時請關閉普通層近戰追擊、轉王突進及重複復活。");
                ImGui.TextWrapped("有守護的戰士優先開王。死宮、天宮沿用轉王策略（天宮 30 層除外），其他隊員遠程輸出。");
                ImGui.TextWrapped("隊員開啟自動響應。隊長在 FSD 選好地宮，設定分工、起始層和目標層後開始。自身、防禦欄指定強化道具使用者。");
                ImGui.TextWrapped("分享分工不啟動任務。開始時統一套用隊長的挖寶和高度設定，任務結束後恢復。");
                ImGui.TextWrapped("續打填存檔起始層。兩檔同層時，開始前各自指定槽位。暫停在出本後生效，由發起人解除。");
            }
            DrawDispatch();
            if (PartyScenario.Current is { } active)
            {
                ImGui.TextWrapped(active.State);
                ImGui.TextWrapped("本層手動只影響自己，下一層自動恢復。");
                if (PartyButton("本層手動")) active.Pause.Pause(active.Floor);
                ImGui.SameLine();
                if (PartyButton("立即恢復")) active.Pause.Resume();
                ImGui.SameLine();
                if (ImGui.Button("停止協作"))
                {
                    if (dispatch != null) dispatch.EndFailure = "MANUAL";
                    _ddHost?.StopFsd("party-manual");
                }
                return;
            }
            if (dispatch is { } pending)
            {
                if (ImGui.Button("停止協作")) pending.Cancelled = true;
                return;
            }
            if (IsRunActive || ProgressionPauseLocked) { ImGui.TextWrapped("請先結束目前任務。"); return; }
            if (!partyListening && Service.PartyList.Length is >= 2 and <= 4 &&
                PartyRoster.Read().Any(s => s.Leader && s.Id == Service.PlayerState.ContentId))
                IdentifyParty();
            if (PartyButton("識別小隊")) IdentifyParty();
            if (partyListening)
            {
                ImGui.SameLine();
                if (PartyButton("清除識別")) { ForgetParty(); partyNote = ""; }
            }
            if (partyListening)
            {
                if (partyProposal is { } proposed)
                {
                    if (ImGui.Button("載入隊頻設定（不啟動）") && PartyStillMatches())
                    { partySettings = proposed; partyProposal = null; partyNote = "請核對下方設定，再啟動。"; }
                    if (!partyListening) return;
                }
                DrawPartyAssignments();
                DrawPartyStart();
            }
            if (partyNote.Length != 0) ImGui.TextWrapped(partyNote);
        }
        catch (Exception ex)
        {
            ImGui.TextWrapped($"組隊面板錯誤：{ex.Message}");
        }
        finally { ImGui.PopID(); }
    }
}
