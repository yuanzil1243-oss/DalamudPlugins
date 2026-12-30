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
    // During split zoning the client may report a subset of the original
    // party, even with a temporary local leader. Never use a subset to start.
    internal static bool PartialDuringReturn(PartySeat[] expected, PartySeat[] seen) =>
        (seen.Length < expected.Length || !seen.Any(member => member.Leader)) &&
        seen.All(member => expected.Any(original => original.Id == member.Id));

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
    private int ActiveCaller => roles.Caller;
    internal bool FocusFollower => policy.Focus(Floor) && self != ActiveCaller && !Rescuing && !BossRoom;
    internal bool Rescuing { get; private set; }
    internal bool BlockPassage => Rescuing && context?.Duty.IsBossFloor == false;
    internal ulong FocusTarget { get; private set; }
    internal Vector3? CallerPosition { get; private set; }
    internal bool SharedItems => self == ActiveCaller;
    internal bool MayUse(uint slot)
    {
        if (slot is FloorInitPlanner.IntuitionPomanderSlotIndex or FloorInitPlanner.SightPomanderSlotIndex &&
            DigBoard is { Target: >= 0 } or { Resolved: true }) return false;
        return slot is FloorInitPlanner.StrengthPomanderSlotIndex or FloorInitPlanner.SteelPomanderSlotIndex
            ? policy.CanUse(self, slot) : SharedItems;
    }
    internal bool Owns(int room) => !policy.Divide || room < 0 ||
        (DigBoard?.Owner(room) is >= 0 and var owner ? owner : policy.Owner(Floor, room, liveMask)) == self;
    internal int SearchPenalty(int room) => Owns(room) ? 0 : 2;
    private bool moduleHeld;
    internal bool NormalPartyNavigation => ControllerReady && !Rescuing && Floor > 0 &&
        context?.Duty.IsBossFloor == false && !Returning;
    internal bool Held => moduleHeld || context?.EntryReadyForDuty != true;
    internal void UpdateHeldMechanics()
    {
        if (moduleHeld && context is { EntryReadyForDuty: true } ctx)
            module?.UpdateHeldControllers(ctx);
    }
    internal bool Matches(PartyDispatch owner) => ReferenceEquals(task, owner) && ControllerReady;
    private bool ControllerReady => entered && !Held && !IsComplete && !task.Cancelled && task.Released &&
        context is { DutyFailureObserved: false, AttemptAborted: false, StatusIsError: false,
            Duty: { IsInDuty: true, IsTransitioning: false, StateReadFailed: false } } &&
        context.Duty.DungeonId == plan.DungeonId && context.Duty.Floor == Floor;
    internal static bool AllowsController(bool sharedItem = false) => Current is { } team
        ? team.ControllerReady &&
            (!sharedItem || team.SharedItems && !team.Rescuing)
        : Service.PartyList.Length <= 1;
    internal bool Returning => entered && context is { DutyCompletionObserved: true, DutyFailureObserved: false,
        TerminalRewardsRequired: false, AttemptAborted: false, StatusIsError: false };
    internal bool Travelling => entry != null || exit != null || rescueOwnsMovement || potionExchange.Navigating;
    private DungeonEntryController? entry;
    private DungeonExitController? exit;
    private bool entered;
    private readonly PartyEntryGuard followerEntry = new();
    private readonly PartyObservationGrace observation = new();
    private string? entryRevision;
    private long nextEntryAction;
    private long nextRead;
    private int liveMask;
    private RunContext? context;
    private IExtensionDungeonAttempt? module;
    private long unavailableSince, floorLoadedAt;
    private long? clearedAt;
    private bool disposed;
    private int reportedPassage;

    internal void WaitingAtPassage(int floor)
    {
        if (context == null || Floor != floor || Held || IsComplete || Rescuing) return;
        State = context.StatusLine = $"第 {floor} 層 · 已到傳送點，等待全隊集合與換層";
        if (reportedPassage == floor) return;
        reportedPassage = floor;
        context.RecordDiagnostic?.Invoke("party-passage-wait", new { floor, self, participants = policy.Participants });
    }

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
            OpenBronze = plan.OpenBronze, BandedEnabled = task.Order.Dig,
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

    private readonly PotionExchangeFlow potionExchange = new();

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
                entry = new(dungeon, group, prepared: task.EntrySource(plan.MaxFloor));
                entry.Prepare(ctx);
            }
            var result = entry.Update();
            State = ctx.StatusLine ?? "等待入場";
            if (result.Outcome == EntryOutcome.Pending) return false;
            if (result.Outcome == EntryOutcome.SourceConflict && task.Prepared)
            {
                Hold(result.Reason, true);
                Service.Chat.Print($"[NF3] 組隊入場停止。{State}");
                return false;
            }
            if (result.Outcome != EntryOutcome.Entered) { Hold(result.Reason, true); return false; }
            if (result.Slot >= 0) task.Slot = result.Slot;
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
        if (followerEntry.Expired(now, ui.QueuePending && ui.QueueMatches))
        { Hold("組隊入場申請長時間無回應，已停止並保留存檔。", true); return false; }
        if (followerEntry.Blocks(ui.Kind)) return false;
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
            if (DeepDungeonUi.ClickCommenceButton()) followerEntry.Sent(EntryAction.Commence, now);
            return false;
        }
        if (ui.QueuePending || ui.Address == 0 || EntryUiReader.Read(text, group).Revision != ui.Revision) return false;
        // Followers never initiate NPC interaction, alter another save or choose a random party.
        if (ui.Kind == EntryUiKind.ReadSaves && ui.Slots != null)
        {
            if (!PartyCooperation.TryPartySlot(ui.Slots, task.Prepared, group, task.Slot, plan.MaxFloor, out var slot, out var error))
            {
                task.EndFailure = "SAVE";
                Hold(error, true);
                Service.Chat.Print($"[NF3] 組隊入場停止。{State}");
                return false;
            }
            if (DeepDungeonUi.ClickSaveSlotForEntry(slot.Index))
            {
                task.Slot = slot.Index;
                followerEntry.Sent(EntryAction.SelectSave, now);
            }
        }
        else if (ui.Kind == EntryUiKind.PartyChoice && !task.Prepared && task.Slot.HasValue)
        {
            if (EntryUiReader.ActivateSelectStringChoice((FFXIVClientStructs.FFXIV.Component.GUI.AtkUnitBase*)ui.Address,
                text["ENTER_MENU_FIXED"])) followerEntry.Sent(EntryAction.SelectFixedParty, now);
        }
        else if (ui.Kind == EntryUiKind.FloorChoice && !task.Prepared && task.Slot.HasValue && text.SupportsStartFloor(group))
        {
            if (EntryUiReader.ActivateSelectStringChoice((FFXIVClientStructs.FFXIV.Component.GUI.AtkUnitBase*)ui.Address,
                text.FloorLabel(group))) followerEntry.Sent(EntryAction.SelectFloor, now);
        }
        else if (ui.Kind == EntryUiKind.FixedPartyConfirmation && !task.Prepared && task.Slot.HasValue)
        {
            if (DeepDungeonUi.Fire((FFXIVClientStructs.FFXIV.Component.GUI.AtkUnitBase*)ui.Address, 0))
                followerEntry.Sent(EntryAction.Confirm, now);
        }
        return false;
    }

    private void Finish(RunContext ctx)
    {
        ctx.EntryReadyForDuty = false;
        if (ctx.TerminalRewardsRequired || !DungeonCatalog.TryGetByDungeonId(plan.DungeonId, out var dungeon))
        { Hold("終局獎勵或出口未確認，保留現場。", true); return; }
        if (exit == null)
        {
            StopRescueMovement();
            ctx.Navigator.CancelAll();
            ctx.CombatAssist.Suspend();
            exit = new(returnToEntrance: true, entranceNpcBaseId: dungeon.NpcDataId);
            exit.Prepare(ctx);
            ctx.RecordDiagnostic?.Invoke("party-return-start", new { group, Floor, task.Captain, ctx.Duty.IsInDuty });
        }
        if (exit.Update() != ExitOutcome.Completed || !ctx.VerifyOrthosDelivery())
        { State = ctx.StatusLine ?? "等待退本"; return; }
        task.Completed = true;
        ctx.RecordDiagnostic?.Invoke("party-return-complete", new { group, Floor, task.Captain });
        Hold("本組通關並已返回入口，存檔保留。", true);
    }

    private bool ObserveRoster(out bool casualty)
    {
        var party = Service.PartyList;
        casualty = false;
        int seen = 0, alive = 0, warriors = 0, stance = 0, ranged = 0;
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
            memberIds[slot] = member.EntityId;
            if (member.ClassJob.RowId == 21)
            {
                warriors |= 1 << slot;
                if (member.Level >= 10) stance |= 1 << slot;
                if (member.Level >= 15) ranged |= 1 << slot;
            }
        }
        liveMask = alive;
        roles = PartyRoles.Resolve(policy, alive, warriors, stance, ranged);
        ObservePull();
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
        if (stop)
        {
            if (!task.Completed) task.EndFailure ??= entered ? "HALT" : "ENTRY";
            IsComplete = true;
            report(message);
        }
    }

    public void Update(IFramework framework)
    {
        var ctx = context!;
        moduleHeld = false;
        if (IsComplete) return;
        if (ctx.DutyFailureObserved && !ctx.StatusIsError && entered) { HandleWipe(ctx); return; }
        if (ctx.DutyFailureObserved || ctx.AttemptAborted || ctx.StatusIsError)
        { Hold("本次副本已結束或中止，請手動處理結算與存檔。", true); return; }
        var facts = CurrentDutyResumeScenario.ReadFacts(ctx.Duty, false);
        long now = Environment.TickCount64;
        if (facts.Transitioning || !facts.ObservationValid)
        { observation.Expired(false, now); StopRescueMovement(); Hold("等待切層"); return; }
        if (facts.Character != 0 && facts.Character != plan.ExternalSaveCharacter ||
            facts.Job != 0 && facts.Job != plan.ExternalSaveJob)
        { Hold("角色或職業變更。", true); return; }
        bool missing = facts.Character == 0 || facts.Job == 0 ||
            entered && (ctx.Duty.IsInDuty ? facts.DungeonId == 0 || facts.Floor == 0 : !ctx.DutyCompletionObserved);
        bool timeout = observation.Expired(missing, now);
        if (missing)
        {
            StopRescueMovement();
            ctx.Navigator.CancelAll();
            Hold(timeout ? "角色或副本資料持續缺失，已停止協作並保留存檔。" : "等待角色與樓層資料恢復", timeout);
            return;
        }
        if (!entered)
        {
            if (!seats.SequenceEqual(PartyRoster.Read())) { ctx.Navigator.CancelAll(); Hold("等待小隊資料"); return; }
            if (ctx.Duty.IsInDuty && (!facts.FloorClassified || !facts.InDuty)) { Hold("等待入場資料"); return; }
            if (task.Restocking)
            {
                if (!potionExchange.Update(ctx, plan.DungeonId, task.Paused))
                {
                    State = ctx.StatusLine ?? "等待補充恢復藥劑";
                    return;
                }
                task.Restocking = false;
                if (task.Captain) task.StatePacket(task.Paused);
                else task.RequestState(now);
            }
            if (!Enter(ctx)) return;
            if (!facts.FloorClassified || !facts.InDuty) { Hold("等待入場資料"); return; }
            if (!task.Attach && facts.Floor != group) { Hold("入場樓層與申請不一致。", true); return; }
            if (!ContinueExplorationPolicy.TryAttach(facts, out int observed, out var reason, party: true) ||
                observed != group || facts.DungeonId != plan.DungeonId)
            { Hold(reason.Length > 0 ? reason : "實際地宮或層組不符。", true); return; }
            task.Waiting = false;
            entered = true;
            module = ExtensionDungeonExecution.Create(plan);
            module?.DutyEntered(ctx, task.Attach);
        }
        if (!ctx.Duty.IsInDuty && ctx.DutyCompletionObserved) { Finish(ctx); return; }
        if (facts.DungeonId != plan.DungeonId || facts.Floor < group || facts.Floor > group + 9)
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
        if (Returning && exit != null) { Finish(ctx); return; }
        bool rosterAvailable = ObserveRoster(out bool casualty);
        if (Returning)
        {
            // Completion and rewards are authoritative. A missing HP sample
            // cannot veto exit or mark a remote player dead.
            clearedAt ??= now;
            if (Pause.Hold(Floor, true))
            { StopRescueMovement(); Hold("本層手動，等待恢復後退本"); return; }
            if (ctx.TerminalStayRequested && facts.PlayerAlive)
            {
                StopRescueMovement();
                Hold("等待終局獎勵與出口核對");
                return;
            }
            if (PartyReturnPolicy.CanExit(ctx.DutyCompletionObserved, ctx.TerminalRewardsRequired, ctx.TerminalStayRequested,
                facts.PlayerAlive, rosterAvailable && casualty, now - clearedAt.Value))
            { Finish(ctx); return; }
            if (!facts.PlayerAlive)
            {
                StopRescueMovement();
                AcceptRaise();
                Hold("通關，等待復活後退本");
                return;
            }
        }
        if (!rosterAvailable)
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
        if (DigBoard != null) ObserveDigRoster();
        if (Pause.Hold(Floor, true)) { StopRescueMovement(); Hold("本層手動，下一層自動恢復"); return; }
        if (!facts.PlayerAlive)
        {
            StopRescueMovement();
            AcceptRaise();
            Hold("等待復活或團滅結算");
            return;
        }
        if (WaitForArrival()) { Hold("等待參與隊員進入同一樓層"); return; }
        if (UpdateRescue(ctx, casualty)) return;
        if (module != null && !module.Validate(ctx, out var error)) { Hold(error, true); return; }
        ctx.EntryReadyForDuty = true;
        if (module != null && !module.AllowControllers(ctx))
        {
            // Keep the verified duty scope for gaze and mechanic assistance.
            // The host cancels ordinary combat/navigation before invoking the module.
            moduleHeld = true;
            State = ctx.StatusLine ?? "等待地圖或機制處理";
            return;
        }
        State = ctx.StatusLine = $"第 {Floor} 層 · " + (BossRoom ? BossRole : Scout ? "探索開箱" : FocusFollower ? "協助集火" :
            policy.Focus(Floor) ? "集火帶隊" : "獨立選怪");
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        if (ReferenceEquals(Current, this)) Current = null;
        StopRescueMovement();
        potionExchange.Dispose();
        entry?.Dispose();
        exit?.Dispose();
        module?.Dispose();
        context = null;
    }
}
