using System.Numerics;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud.GameState;
using DeepDungeon.Fsd.Dalamud.Runtime.Navigation;
using global::Dalamud.Game.ClientState.Conditions;
using static DeepDungeon.Fsd.Dalamud.Runtime.Entry.PotionExchangeUi;

namespace DeepDungeon.Fsd.Dalamud.Runtime.Entry;

// Only a pre-submit failure may reopen the shop. Confirmation and receipt share
// the same submission even if the server reports the two inventory deltas separately.
internal sealed class ExchangeGuard
{
    private (nint Address, ushort Id, ShopRow Row)? candidate;
    private long firstSeen;
    private bool stable;
    internal bool Submitted { get; private set; }
    internal int Reopens { get; private set; }

    internal bool Observe(nint address, ushort id, ShopRow row, long now)
    {
        stable = false;
        if (!row.Verified || address == 0 || Submitted) { candidate = null; return false; }
        if (candidate != (address, id, row))
        {
            candidate = (address, id, row);
            firstSeen = now;
            return false;
        }
        stable = now - firstSeen >= 400;
        return stable;
    }

    internal void ClearSample() { candidate = null; stable = false; }

    internal static bool Settled(long now, ref long since, bool occupied)
    {
        if (occupied) { since = 0; return false; }
        if (since == 0) since = now;
        return now - since >= 750;
    }

    internal bool TrySubmit()
    {
        if (!stable || Submitted || candidate == null) return false;
        Submitted = true;
        return true;
    }
    internal bool TryReopen()
    {
        if (Submitted || Reopens != 0) return false;
        Reopens++;
        ClearSample();
        return true;
    }
}

internal sealed class PotionExchangeFlow : IDisposable
{
    private enum Step { Check, Approach, Menu, Shop, Receipt, Close, Return, Done }
    private Step step;
    private NavigationHelper? navigation;
    internal bool Navigating => navigation?.HasActiveTarget == true;
    private PotionExchange recipe = null!;
    private uint entrance;
    private ulong owner;
    private int before, shards, batches, attempts;
    private long deadline, next, quietSince;
    private bool interacted, moved, dialogSent, yesSent;
    private nint shopAddress, ownedWindow;
    private ushort ownedWindowId;
    private string lastWindow = "";
    private readonly ExchangeGuard guard = new();
    private Catalog catalog = null!;
    private ShopRow? lastRow;
    private bool reopen;
    private ushort shopId;
    private int closeAttempts;
    private string closing = "", approach = "", result = "";
    private long started;
    private int observedBottles, observedShards;

    internal bool Update(RunContext ctx, uint dungeon, bool pause = false)
    {
        if (step == Step.Done) return true;
        if (ctx.Duty.IsInDuty || ctx.CancellationSource.IsCancellationRequested) return Finish();
        if (step == Step.Check && !ctx.Configuration.AutoExchangePotion) return Finish();
        if (ctx.Duty.StateReadFailed || ctx.Duty.IsTransitioning || DutyState.IsClientTransitioning ||
            Service.LocalPlayer == null || Service.PlayerState.ContentId == 0) return false;
        if (step != Step.Check && (owner != Service.PlayerState.ContentId || dungeon != recipe.Dungeon ||
            EntranceRoute.For(dungeon)?.Territory != Service.ClientState.TerritoryType)) return Finish();
        long now = Environment.TickCount64;
        if (now < next) return false;
        next = now + 150;
        try { return Tick(ctx, dungeon, now, pause); }
        catch (Exception e)
        {
            if (step is Step.Check or Step.Return) return Finish();
            if (step == Step.Close && now >= deadline) return Blocked(ctx, "cleanup-exception");
            if (step != Step.Close) Close(ctx, now, e.GetType().Name);
            return false;
        }
    }

    private bool Counts(out int bottles, out int currency)
    {
        currency = 0;
        return DeepDungeonLootTracker.TryGetItemCount(recipe.Potion, out bottles, out _) &&
            DeepDungeonLootTracker.TryGetItemCount(recipe.Shard, out currency, out _);
    }

    private unsafe bool Tick(RunContext ctx, uint dungeon, long now, bool pause)
    {
        var player = Service.LocalPlayer!;
        var config = ctx.Configuration;
        string window = Window(out var addon);
        if (step == Step.Check)
        {
            if (pause) return false;
            if (HasVisibleWindow() || PotionExchange.For(dungeon) is not { } rule ||
                EntranceRoute.For(dungeon)?.Territory != Service.ClientState.TerritoryType ||
                !DungeonCatalog.TryGetByDungeonId(dungeon, out var catalog) ||
                catalog.RecoveryPotionItemId != rule.Potion || catalog.PotsherdItemId != rule.Shard)
                return Finish();
            recipe = rule;
            owner = Service.PlayerState.ContentId;
            entrance = catalog.NpcDataId;
            if (!Counts(out before, out shards) || before >= config.PotionExchangeThreshold) return Finish();
            batches = PotionExchange.Batches(before, shards, config.PotionExchangeThreshold,
                config.PotionExchangeGoal, Space(recipe.Potion));
            if (batches == 0 || CatalogFor(recipe) is not { } verified)
            {
                ctx.RecordDiagnostic?.Invoke("potion-exchange-skip", new { dungeon, before, shards, batches });
                return Finish();
            }
            this.catalog = verified;
            started = now;
            observedBottles = before;
            observedShards = shards;
            ctx.RecordDiagnostic?.Invoke("potion-exchange-start", new { dungeon, before, shards, batches,
                recipe.Potion, recipe.Shard, recipe.Shop, recipe.Npc, verified.Index });
            step = Step.Approach;
            deadline = now + 18000;
        }

        if (step == Step.Close)
        {
            ctx.StatusLine = $"等待兌換視窗關閉 {window}";
            // A visible but not yet initialized parent is still occupying the NPC.
            bool busy = Service.Condition[ConditionFlag.OccupiedInEvent] ||
                Service.Condition[ConditionFlag.OccupiedInQuestEvent];
            if (!ExchangeGuard.Settled(now, ref quietSince, window.Length != 0 || busy || HasVisibleWindow()))
            {
                if (now >= deadline) return Blocked(ctx, window.Length == 0 ? "event-busy" : window);
                if (interacted && addon != null && IsOwnedWindow(window, addon))
                {
                    if (closing != window) { closing = window; closeAttempts = 0; }
                    Cancel(window, addon, ++closeAttempts >= 3);
                    next = now + 500;
                }
                return false;
            }
            if (reopen && !pause && config.AutoExchangePotion && !player.IsDead &&
                Counts(out var fresh, out var tokens) && before == fresh && shards == tokens && StillPlanned())
            {
                interacted = reopen = false;
                ownedWindow = 0;
                attempts = closeAttempts = 0;
                lastWindow = closing = "";
                lastRow = null;
                quietSince = 0;
                step = Step.Approach;
                deadline = now + 18000;
                ctx.RecordDiagnostic?.Invoke("potion-exchange-reopen", new { recipe.Dungeon, result });
                return false;
            }
            if (reopen)
                ctx.RecordDiagnostic?.Invoke("potion-exchange-end", new { recipe.Dungeon, result = "retry-cancelled", previous = result });
            if (!moved) return Finish();
            step = Step.Return;
            deadline = now + 18000;
        }
        if (step == Step.Return)
        {
            if (pause) { navigation?.Cancel(); return false; }
            if (now >= deadline || window.Length != 0 || player.IsDead || Service.Condition[ConditionFlag.InCombat])
                return Finish();
            ctx.StatusLine = "兌換流程結束，返回地宮入口。";
            var npc = NpcInteractionGuard.FindByBaseId(entrance);
            if (npc == null) return false;
            if (NpcInteractionGuard.InteractionRange.Contains(player.Position, npc.Position)) return Finish();
            if (!Move(ctx, npc.Position, player.Position)) return Finish();
            return false;
        }

        ctx.StatusLine = $"入場前補充{recipe.PotionName}，預計使用 {batches} 個{recipe.ShardName}";
        if (pause || !config.AutoExchangePotion || player.IsDead || Service.Condition[ConditionFlag.InCombat] ||
            Service.Condition[ConditionFlag.BoundByDuty] || Service.Condition[ConditionFlag.BoundByDuty56])
            return Close(ctx, now, "interrupted");
        if (interacted && !OwnsTarget() && Service.TargetManager.Target != null)
            return Close(ctx, now, "target-changed");
        if (!Counts(out var count, out var currency))
        {
            guard.ClearSample();
            if (now < deadline) return false;
            return Close(ctx, now, "inventory-unavailable");
        }
        observedBottles = count;
        observedShards = currency;
        if (step == Step.Receipt && PotionExchange.Received(before, shards, batches, count, currency))
            return Close(ctx, now, "received");
        if (now >= deadline)
            return Close(ctx, now, step == Step.Shop && lastRow != null ? "unverified-row" : "timeout-" + step,
                step is Step.Shop or Step.Menu or Step.Approach);
        if (count != before || currency != shards)
            return step == Step.Receipt ? false : Close(ctx, now, "inventory-changed");

        if (step == Step.Approach)
        {
            if (window.Length != 0) return Close(ctx, now, "other-window");
            if (HasVisibleWindow()) return false;
            var vendor = NpcInteractionGuard.FindByBaseId(recipe.Npc);
            approach = vendor == null ? "vendor-missing" : player.IsCasting ? "casting" :
                Service.Condition[ConditionFlag.OccupiedInEvent] || Service.Condition[ConditionFlag.OccupiedInQuestEvent]
                    ? "busy" : "moving";
            if (vendor == null || approach != "moving") return false;
            if (!NpcInteractionGuard.InteractionRange.Contains(player.Position, vendor.Position))
            {
                moved = true;
                if (!moveHelper.VNav.NavmeshReady()) { approach = "navigation-loading"; return false; }
                if (!Move(ctx, vendor.Position, player.Position)) return Close(ctx, now, "navigation-failed", true);
                return false;
            }
            navigation?.Cancel();
            approach = "interacting";
            if (++attempts > 2) return Close(ctx, now, "interaction-failed", true);
            if (NpcInteractionGuard.TryInteract(recipe.Npc, recipe.PotionName, out _))
            {
                interacted = true;
                step = Step.Menu;
                deadline = now + 9000;
            }
            next = now + 850;
            return false;
        }

        if (window != lastWindow)
        {
            guard.ClearSample();
            lastWindow = window;
            next = now + 300;
            return false;
        }
        if (addon != null && OwnsTarget() && window == Store)
        {
            ownedWindow = (nint)addon;
            ownedWindowId = addon->Id;
        }
        if (window.Length == 0)
        {
            if (step == Step.Menu && attempts < 2 && deadline - now < 6000 &&
                !Service.Condition[ConditionFlag.OccupiedInEvent] && !Service.Condition[ConditionFlag.OccupiedInQuestEvent])
                step = Step.Approach;
            return false;
        }
        next = now + 450;
        if (step == Step.Menu && window is "Talk" or "EventTalk")
        {
            if (OwnsTarget()) DeepDungeonUi.Fire(addon, 0);
            return false;
        }
        if (step == Step.Menu && window == "SelectString")
        {
            if (!OwnsTarget() || !ChooseMenu(addon)) return false;
            step = Step.Shop;
            deadline = now + 8000;
            return false;
        }
        if (step == Step.Shop && window == "SelectString") return false;
        if (step == Step.Menu && window == Store)
        {
            step = Step.Shop;
            deadline = now + 8000;
        }
        if (step == Step.Shop && window == Store)
        {
            if (!OwnsTarget()) { guard.ClearSample(); return false; }
            var row = Inspect(addon, recipe, batches, catalog, count, currency);
            if (row != lastRow)
            {
                lastRow = row;
                ctx.RecordDiagnostic?.Invoke("potion-exchange-row", new { recipe.Dungeon, guard.Reopens, row,
                    sheetIndex = catalog.Index, recipe.Potion, recipe.Shard, batches, values = addon->AtkValuesCount });
            }
            if (!guard.Observe((nint)addon, addon->Id, row, now)) return false;
            if (!ValidSheet(recipe)) return Close(ctx, now, "shop-changed");
            if (!StillPlanned()) return Close(ctx, now, "plan-changed");
            if (!guard.TrySubmit()) return Close(ctx, now, "already-submitted");
            shopAddress = (nint)addon;
            shopId = addon->Id;
            step = Step.Receipt;
            deadline = now + 10000;
            ctx.RecordDiagnostic?.Invoke("potion-exchange-submit", new { row.Index, batches, expected = batches * PotionExchange.Yield });
            if (!DeepDungeonUi.Fire(addon, 0, row.Index, batches)) return Close(ctx, now, "submission-failed");
            return false;
        }
        if (step == Step.Receipt)
        {
            if (window == Store) return false;
            if (window is Dialog or "SelectYesno")
            {
                if (window == Dialog ? dialogSent : yesSent) return false;
                if (!OwnsTarget() || !DeepDungeonUi.TryGetAddon(Store, out var shop) ||
                    shopAddress != (nint)shop || shopId != shop->Id || !StillPlanned()) return false;
                if (!Confirm(addon, window, recipe)) return false;
                ctx.RecordDiagnostic?.Invoke("potion-exchange-confirm", new { window, batches });
                if (window == Dialog) dialogSent = true;
                else yesSent = true;
                return false;
            }
            // The parent menu may return before the inventory updates.
            if (window is "SelectString" or "Talk" or "EventTalk") return false;
        }
        return Close(ctx, now, "unknown-" + window);

        bool StillPlanned() => batches == PotionExchange.Batches(before, shards,
            config.PotionExchangeThreshold, config.PotionExchangeGoal, Space(recipe.Potion));
    }

    private bool OwnsTarget() => Service.TargetManager.Target?.BaseId == recipe.Npc;
    private bool Move(RunContext ctx, Vector3 dest, Vector3 pos)
    {
        if (!moveHelper.VNav.NavmeshReady()) return false;
        navigation ??= new(ctx.Navigator);
        return navigation.Navigate(dest, pos, NpcInteractionGuard.InteractionRange)
            is not (NavigationState.Failed or NavigationState.StuckGiveUp);
    }

    private unsafe bool IsOwnedWindow(string window, FFXIVClientStructs.FFXIV.Component.GUI.AtkUnitBase* addon)
    {
        if (!OwnsTarget() && Service.TargetManager.Target != null) return false;
        if (window == "SelectString") return MenuIndex(addon) >= 0;
        if (window == Store) return OwnsTarget() || (nint)addon == ownedWindow && addon->Id == ownedWindowId;
        if (window is "Talk" or "EventTalk") return OwnsTarget();
        return guard.Submitted && (window is Dialog or "SelectYesno") &&
            DeepDungeonUi.TryGetAddon(Store, out var shop) && shopAddress == (nint)shop && shop->Id == shopId;
    }

    private bool Blocked(RunContext ctx, string window)
    {
        ctx.RecordDiagnostic?.Invoke("potion-exchange-cleanup-blocked", new { recipe.Dungeon, window, closeAttempts, result });
        ctx.StatusLine = $"兌換對話未結束（{window}），已停止入場，請關閉視窗後再啟動。";
        ctx.StatusIsError = true;
        Finish();
        return false;
    }

    private bool Close(RunContext ctx, long now, string reason, bool retry = false)
    {
        navigation?.Cancel();
        result = reason;
        reopen = retry && guard.TryReopen();
        if (!reopen && reason != "received")
            Service.Log.Warning($"[PotionExchange] dungeon={recipe.Dungeon} result={reason} window={lastWindow} row={lastRow?.Reason} bottles={observedBottles} shards={observedShards}");
        ctx.RecordDiagnostic?.Invoke(reopen ? "potion-exchange-retry" : "potion-exchange-end",
            new { recipe.Dungeon, batches, result, lastWindow, approach, step = step.ToString(),
                elapsedMs = now - started, guard.Submitted, guard.Reopens, row = lastRow,
                before, shards, bottles = observedBottles, currency = observedShards });
        step = Step.Close;
        deadline = now + 9000;
        next = now + 150;
        quietSince = 0;
        return false;
    }

    private bool Finish()
    {
        navigation?.Cancel();
        navigation = null;
        step = Step.Done;
        return true;
    }

    public void Dispose() => Finish();
}
