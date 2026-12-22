using System.Numerics;
using DeepDungeon.Fsd.Dalamud.Runtime.Entry;
using global::Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Plugin.Services;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud.GameState;
using DeepDungeon.Fsd.Dalamud.Runtime.Scenarios;
using DeepDungeon.Fsd.Runtime;

namespace DeepDungeon.Fsd.Dalamud.Runtime;

internal sealed record PartySeat(ulong Id, string Name, uint World, bool Leader);

internal static class PartyRoster
{
    internal static PartySeat[] Read()
    {
        var list = Service.PartyList;
        if (list.IsAlliance || list.Length is < 2 or > 4) return [];
        var seats = new List<PartySeat>();
        for (int i = 0; i < list.Length; i++)
        {
            var member = list[i];
            if (member == null || member.ContentId == 0) return [];
            seats.Add(new((ulong)member.ContentId, member.Name.TextValue, member.World.RowId, i == list.PartyLeaderIndex));
        }
        return seats.OrderBy(x => x.Id).ToArray();
    }
    internal static string Key(PartySeat[] seats) => PartyPolicy.Fingerprint(seats.Select(x => x.Id));
}

// Each successful group gets a fresh host context. No deletion or solo retry path.
internal sealed partial class PartyScenario(FarmingPlan plan, int group, PartySeat[] seats, int self,
    PartyPolicy policy, Action<string> report, PartyDispatch task) : IScenario
{
    internal static PartyScenario? Current { get; private set; }
    internal readonly PartyPause Pause = new();
    internal string State { get; private set; } = "等待樓層";
    internal int Floor { get; private set; }
    private int ActiveCaller => PartyCooperation.Caller(policy, liveMask);
    internal bool FocusFollower => policy.Focus(Floor) && self != ActiveCaller && !Rescuing;
    internal bool Rescuing { get; private set; }
    internal bool BlockPassage => Rescuing && context?.Duty.IsBossFloor == false;
    internal ulong FocusTarget { get; private set; }
    internal Vector3? CallerPosition { get; private set; }
    internal bool SharedItems => self == ActiveCaller;
    internal bool MayUse(uint slot) => slot is FloorInitPlanner.StrengthPomanderSlotIndex or
        FloorInitPlanner.SteelPomanderSlotIndex ? policy.CanUse(self, slot) : SharedItems;
    internal bool Owns(int room) => !policy.Divide || room < 0 || policy.Owner(Floor, room, liveMask) == self;
    internal int SearchPenalty(int room) => Owns(room) ? 0 : 2;
    internal bool Held => context?.EntryReadyForDuty != true;
    internal bool Travelling => entry != null || exit != null || rescueOwnsMovement;
    private DungeonEntryController? entry;
    private DungeonExitController? exit;
    private bool entered, commenced;
    private string? entryRevision;
    private long nextEntryAction;
    private long nextRead;
    private int liveMask;
    private RunContext? context;
    private IExtensionDungeonAttempt? module;
    private long unavailableSince, floorLoadedAt, deadAtClear;
    private bool disposed;

    public string Name => "組隊協作（測試）";
    public bool IsComplete { get; private set; }
    public bool ShouldLoop => false;
    public bool CountsAsCycle => false;
    public bool RequiresDutyCompletionEvent => false;
    public void Initialize(RunContext ctx)
    {
        if (Current != null) throw new InvalidOperationException("Duplicate party session");
        context = ctx;
        Current = this;
        ctx.ResetAttemptState();
        ctx.FarmingPlan = plan;
        ctx.EntryReadyForDuty = false;
        ctx.RunOptions.Set(new RunOptions { OpenGold = plan.OpenGold, OpenSilver = plan.OpenSilver,
            OpenBronze = plan.OpenBronze, BandedEnabled = false,
            HarvestChestsRequired = policy.Divide && policy.Chests != 0, LeaveMode = LeaveMode.AfterFinishDungeon,
            RequireValidatedAbandonPrompt = true });
        if (!ExtensionDungeonExecution.ValidateStart(plan.DungeonId, out var reason))
        {
            report(reason);
            throw new InvalidOperationException(reason);
        }
        ctx.TerminalRewardsRequired = group == plan.TerminalEntryFloor &&
            TerminalRewardExitPolicy.TryGetExitBaseId(plan.DungeonId, plan.MaxFloor, out _);
    }

    private unsafe bool Enter(RunContext ctx)
    {
        if (!task.Released)
        { Hold("等待隊員就緒或解除暫停"); return false; }
        if (task.Attach) return true;
        if (!DungeonCatalog.TryGetByDungeonId(plan.DungeonId, out var dungeon))
        { Hold("無法識別入口", true); return false; }
        if (task.Captain)
        {
            task.Waiting = false;
            if (entry == null)
            {
                PreparedSaveBinding? source = task.Prepared ?
                    new(expectedFloor: group, requiredSlot: task.Slot, maxFloor: plan.MaxFloor) : null;
                entry = new(dungeon, group, prepared: source);
                entry.Prepare(ctx);
            }
            var result = entry.Update();
            State = ctx.StatusLine ?? "等待入場";
            if (result.Outcome == EntryOutcome.Pending) return false;
            if (result.Outcome != EntryOutcome.Entered) { Hold(result.Reason, true); return false; }
            task.Slot = result.Slot;
            entry.Dispose();
            entry = null;
            return true;
        }
        if (ctx.Duty.IsInDuty) return ctx.Duty.Floor > 0;
        Hold("等待隊長申請入場");
        long now = Environment.TickCount64;
        if (now < nextRead) return false;
        nextRead = now + 250;
        var text = PtEntryText.ForDungeon(plan.DungeonId);
        var ui = EntryUiReader.Read(text, group);
        if (entryRevision != ui.Revision)
        {
            entryRevision = ui.Revision;
            nextEntryAction = now + 200;
            return false;
        }
        if (now < nextEntryAction || ui.ConfirmDisabled || ui.QueuePending && !ui.QueueMatches) return false;
        nextEntryAction = now + 1600;
        if (ui.Kind == EntryUiKind.DutyConfirmation && ui.QueueMatches)
        {
            if (DeepDungeonUi.ClickCommenceButton()) commenced = true;
            return false;
        }
        if (commenced || ui.QueuePending || ui.Address == 0) return false;
        // Followers never initiate NPC interaction, alter another save or choose a random party.
        if (ui.Kind == EntryUiKind.ReadSaves && ui.Slots != null)
        {
            if (!PartyCooperation.TryFollowerSlot(ui.Slots, task.Prepared, group, task.Slot, plan.MaxFloor, out var slot))
            { Hold("本機無法確認對應的組隊存檔，保留所有存檔。", true); return false; }
            if (EntryUiReader.Read(text, group).Revision == ui.Revision && DeepDungeonUi.ClickSaveSlotForEntry(slot.Index))
                task.Slot = slot.Index;
        }
        else if (ui.Kind == EntryUiKind.PartyChoice && !task.Prepared && task.Slot.HasValue)
            EntryUiReader.ActivateSelectStringChoice((FFXIVClientStructs.FFXIV.Component.GUI.AtkUnitBase*)ui.Address,
                text["ENTER_MENU_FIXED"]);
        else if (ui.Kind == EntryUiKind.FloorChoice && !task.Prepared && task.Slot.HasValue && text.SupportsStartFloor(group))
            EntryUiReader.ActivateSelectStringChoice((FFXIVClientStructs.FFXIV.Component.GUI.AtkUnitBase*)ui.Address,
                text.FloorLabel(group));
        else if (ui.Kind == EntryUiKind.FixedPartyConfirmation && !task.Prepared && task.Slot.HasValue)
            DeepDungeonUi.Fire((FFXIVClientStructs.FFXIV.Component.GUI.AtkUnitBase*)ui.Address, 0);
        return false;
    }

    private void Finish(RunContext ctx)
    {
        ctx.EntryReadyForDuty = false;
        if (ctx.TerminalRewardsRequired || !DungeonCatalog.TryGetByDungeonId(plan.DungeonId, out var dungeon))
        { Hold("終局獎勵或出口未確認，保留現場。", true); return; }
        exit ??= new(returnToEntrance: true, entranceNpcBaseId: dungeon.NpcDataId);
        if (!exit.IsPrepared) exit.Prepare(ctx);
        if (exit.Update() != ExitOutcome.Completed || !ctx.VerifyOrthosDelivery())
        { State = ctx.StatusLine ?? "等待退本"; return; }
        task.Completed = true;
        Hold("本組通關並已返回入口，存檔保留。", true);
    }

    private bool ObserveRoster(out bool casualty)
    {
        var party = Service.PartyList;
        casualty = false;
        int seen = 0, alive = 0;
        FocusTarget = 0;
        CallerPosition = null;
        if (party.IsAlliance || party.Length != seats.Length) return false;
        for (int i = 0; i < party.Length; i++)
        {
            var member = party[i];
            if (member == null || member.MaxHP == 0) return false;
            int slot = Array.FindIndex(seats, seat => seat.Id == (ulong)member.ContentId);
            if (slot < 0 || (seen & (1 << slot)) != 0 || (i == party.PartyLeaderIndex) != seats[slot].Leader) return false;
            seen |= 1 << slot;
            if (member.CurrentHP > 0) alive |= 1 << slot;
        }
        liveMask = alive;
        casualty = seen != alive;
        for (int i = 0; i < party.Length; i++)
        {
            var member = party[i];
            if (member == null || ActiveCaller < 0 || (ulong)member.ContentId != seats[ActiveCaller].Id) continue;
            var pos = member.Position;
            if (pos != Vector3.Zero && float.IsFinite(pos.X) && float.IsFinite(pos.Y) && float.IsFinite(pos.Z))
                CallerPosition = pos;
            if (member.GameObject is IBattleChara caller &&
                Service.GameObjects.SearchById(caller.TargetObjectId) is IBattleNpc { IsTargetable: true,
                    IsDead: false, CurrentHp: > 0 } target &&
                (global::Dalamud.Game.ClientState.Objects.Enums.BattleNpcSubKind)target.SubKind ==
                    global::Dalamud.Game.ClientState.Objects.Enums.BattleNpcSubKind.Combatant)
                FocusTarget = target.GameObjectId;
        }
        return true;
    }

    private void Hold(string message, bool stop = false)
    {
        State = message;
        context!.StatusLine = message;
        context.EntryReadyForDuty = false;
        if (stop) { IsComplete = true; report(message); }
    }

    public void Update(IFramework framework)
    {
        var ctx = context!;
        if (IsComplete) return;
        if (ctx.DutyFailureObserved && !ctx.StatusIsError && entered) { HandleWipe(ctx); return; }
        if (ctx.DutyFailureObserved || ctx.AttemptAborted || ctx.StatusIsError)
        { Hold("本次副本已結束或中止，請手動處理結算與存檔。", true); return; }
        var facts = CurrentDutyResumeScenario.ReadFacts(ctx.Duty, false);
        if (facts.Transitioning || !facts.ObservationValid) { StopRescueMovement(); Hold("等待切層"); return; }
        if (facts.Character != plan.ExternalSaveCharacter || facts.Job != plan.ExternalSaveJob)
        { Hold("角色或職業變更。", true); return; }
        if (!entered)
        {
            if (!seats.SequenceEqual(PartyRoster.Read())) { ctx.Navigator.CancelAll(); Hold("等待小隊資料"); return; }
            if (ctx.Duty.IsInDuty && (!facts.FloorClassified || !facts.InDuty)) { Hold("等待入場資料"); return; }
            if (!Enter(ctx)) return;
            if (!facts.FloorClassified || !facts.InDuty) { Hold("等待入場資料"); return; }
            if (!task.Attach && facts.Floor != group) { Hold("入場樓層與申請不一致。", true); return; }
            if (!ContinueExplorationPolicy.TryAttach(facts, out int observed, out var reason) ||
                observed != group || facts.DungeonId != plan.DungeonId)
            { Hold(reason.Length > 0 ? reason : "實際地宮或層組不符。", true); return; }
            task.Waiting = false;
            entered = true;
            module = ExtensionDungeonExecution.Create(plan);
            module?.DutyEntered(ctx, task.Attach);
        }
        if (!ctx.Duty.IsInDuty && ctx.DutyCompletionObserved) { Finish(ctx); return; }
        if (!ctx.Duty.IsInDuty ||
            facts.DungeonId != plan.DungeonId || facts.Floor < group || facts.Floor > group + 9)
        { Hold("副本、角色或職業已變更，已停止協作。", true); return; }
        if (!facts.FloorClassified) { Hold("等待樓層資料"); return; }
        if (Floor != facts.Floor)
        {
            floorLoadedAt = Environment.TickCount64;
            ResetCooperation(facts.Floor);
            Floor = facts.Floor;
        }
        if (!ctx.DutyCompletionObserved && ctx.Duty.IsBossFloor && ctx.Duty.PassageOpen &&
            !Service.DutyState.IsDutyStarted && !Service.Condition[ConditionFlag.InCombat])
            ctx.MarkDutyCompleted();
        if (!ObserveRoster(out bool casualty))
        {
            StopRescueMovement();
            if (unavailableSince == 0) unavailableSince = Environment.TickCount64;
            bool loading = Environment.TickCount64 - floorLoadedAt < 90000 && seats.SequenceEqual(PartyRoster.Read());
            Hold(loading ? "等待隊員載入角色資料" : "隊伍資料缺失或成員變更，請重新識別。",
                !loading && Environment.TickCount64 - unavailableSince > 5000);
            return;
        }
        unavailableSince = 0;
        Rescuing = casualty;
        if (Pause.Hold(Floor, true)) { StopRescueMovement(); Hold("本層手動，下一層自動恢復"); return; }
        if (!facts.PlayerAlive && ctx.DutyCompletionObserved && !ctx.TerminalRewardsRequired)
        {
            StopRescueMovement();
            AcceptRaise();
            if (deadAtClear == 0) deadAtClear = Environment.TickCount64;
            if (Environment.TickCount64 - deadAtClear > 20000)
            {
                // The verified clear permits the normal exit controller to finish
                // even if no resurrection offer reached this client.
                Finish(ctx);
                return;
            }
        }
        if (!facts.PlayerAlive)
        {
            StopRescueMovement();
            AcceptRaise();
            Hold("等待復活或團滅結算");
            return;
        }
        if (WaitForArrival()) { Hold("等待參與隊員進入同一樓層"); return; }
        if (exit != null && ctx.DutyCompletionObserved) { Finish(ctx); return; }
        if (UpdateRescue(ctx, casualty)) return;
        if (module != null && !module.Validate(ctx, out var error)) { Hold(error, true); return; }
        ctx.EntryReadyForDuty = true;
        if (module != null && !module.AllowControllers(ctx))
        { Hold("等待地圖或機制處理"); return; }
        State = ctx.StatusLine = $"第 {Floor} 層 · " + (FocusFollower ? "協助集火" :
            policy.Focus(Floor) ? "集火帶隊" : "獨立選怪");
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        if (ReferenceEquals(Current, this)) Current = null;
        StopRescueMovement();
        entry?.Dispose();
        exit?.Dispose();
        module?.Dispose();
        context = null;
    }
}
