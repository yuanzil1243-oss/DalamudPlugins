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

    internal void DrawPartyPanel()
    {
        ImGui.PushID("NF3Party");
        try
        {
            ImGui.TextWrapped("測試模式 · 支援 2–4 人，建議 4 名遠程 DPS。尚未適配正攻（不使用飛天遁地的常規地面打法）。");
            if (ImGui.CollapsingHeader("首次使用與操作指引", ImGuiTreeNodeFlags.DefaultOpen))
            {
                ImGui.TextWrapped("1. 全隊使用同版 NF3，組好小隊並到同一地宮入口。各自確認輸出循環，使用內置循環時請關閉外部循環。");
                ImGui.TextWrapped("2. 隊員保持「允許自動響應」即可。任務期間採用隊長的高度設定，結束後恢復本機設定。隊長在 FSD 選好地宮，回本頁核對名單，必要時點「識別小隊」。調度訊息會顯示在小隊頻道。");
                ImGui.TextWrapped("3. 隊長選擇參與者、帶隊者及兩種強化的使用者。集火起始層填 0 表示分打，填 1 表示全程集火。可另選分房搜箱。");
                ImGui.TextWrapped("4. 核對起始層和目標層，續打時勾選「使用既有存檔」。隊長點「開始組隊任務」，等全員就緒。只發設定不會啟動。");
                ImGui.TextWrapped("若卡在等待，先核對隊頻、隊員和選檔視窗，再點「重送狀態」。本層手動會在換層後恢復；暫停由發起人解除，僅影響下次入場。");
            }
            ImGui.TextWrapped("內置循環支援四宮機工士、U 宮與妖宮黑魔法師。");
            ImGui.Spacing();
            DrawDispatch();
            if (dispatch == null && respond)
                ImGui.TextWrapped("自動響應會在本次組隊任務內套用隊長的 Y 軸設定，包括本機平時關閉自動偏移的情況。");
            if (PartyScenario.Current is { } active)
            {
                ImGui.TextWrapped(active.State);
                ImGui.TextWrapped("本層手動只影響自己，下一層自動恢復。");
                if (ImGui.Button("本層手動")) active.Pause.Pause(active.Floor);
                ImGui.SameLine();
                if (ImGui.Button("立即恢復")) active.Pause.Resume();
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
            if (ImGui.Button("識別小隊")) IdentifyParty();
            if (partyListening)
            {
                ImGui.SameLine();
                if (ImGui.Button("清除識別")) { ForgetParty(); partyNote = ""; }
            }
            if (partyListening)
            {
                if (partyProposal is { } proposed)
                {
                    if (ImGui.Button("載入隊頻設定（不啟動）") && PartyStillMatches())
                    { partySettings = proposed; partyProposal = null; partyNote = "請核對下方設定，再啟動。"; }
                    if (!partyListening) return;
                }
                ImGui.Spacing();
                ImGui.Separator();
                ImGui.TextUnformatted("隊員分工");
                var p = partySettings;
                int members = p.Participants, caller = p.Caller, strength = p.Strength, steel = p.Steel;
                for (int i = 0; i < partySeats.Length; i++)
                {
                    ImGui.PushID(i);
                    int bit = 1 << i;
                    var seat = partySeats[i];
                    ImGui.TextUnformatted(seat.Name + (i == PartySelf ? "（我）" : "") + (seat.Leader ? "（隊長）" : ""));
                    ImGui.BeginDisabled(i == caller);
                    members = PartyBit("參與", members, bit);
                    ImGui.EndDisabled();
                    ImGui.SameLine();
                    ImGui.BeginDisabled((members & bit) == 0);
                    if (ImGui.RadioButton("帶隊", caller == i)) caller = i;
                    ImGui.SameLine();
                    strength = PartyBit("強化自身", strength, bit);
                    ImGui.SameLine();
                    steel = PartyBit("強化防禦", steel, bit);
                    ImGui.EndDisabled();
                    ImGui.Spacing();
                    ImGui.PopID();
                }
                ImGui.Separator();
                ImGui.TextUnformatted("戰鬥與探索");
                int focus = p.FocusFrom;
                ImGui.SetNextItemWidth(130);
                ImGui.InputInt("集火起始層（0 分打，1 全程集火）", ref focus);
                bool split = p.Divide;
                ImGui.Checkbox("分房搜普通箱（可能繞路）", ref split);
                ImGui.SameLine();
                int boxes = PartyBit("金", p.Chests, 1);
                ImGui.SameLine();
                boxes = PartyBit("銀", boxes, 2);
                ImGui.SameLine();
                boxes = PartyBit("銅", boxes, 4);
                partySettings = new(members, caller, members & strength, members & steel, Math.Clamp(focus, 0, 200), boxes, split);
                ImGui.Spacing();
                ImGui.Separator();
                ImGui.TextWrapped("手動分享只含分工。組隊挖寶與高度由隊長按開始時統一同步。");
                ImGui.BeginDisabled(Environment.TickCount64 < partyShareAfter || PartySelf < 0 || !partySeats[PartySelf].Leader);
                if (ImGui.Button("發到隊伍頻道") && PartyStillMatches())
                {
                    partyShareAfter = Environment.TickCount64 + 5000;
                    partyNote = DispatchCompanionCommand("/p " + partySettings.Encode(partyKey)) ? "已提交隊頻設定。" : "發送失敗，請手動對齊設定。";
                }
                ImGui.EndDisabled();
                ImGui.SameLine();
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
