using System.Numerics;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud.GameState;
using DeepDungeon.Fsd.Dalamud.Runtime.Navigation;
using global::Dalamud.Game.ClientState.Conditions;
using static DeepDungeon.Fsd.Dalamud.Runtime.Entry.PotionExchangeUi;

namespace DeepDungeon.Fsd.Dalamud.Runtime.Entry;

// One attempt per entry. Do not resubmit if the server receipt is late or incomplete.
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
            if (step is Step.Check or Step.Return || step == Step.Close && now >= deadline) return Finish();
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
            if (window.Length != 0 || PotionExchange.For(dungeon) is not { } rule ||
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
            if (batches == 0 || !ValidSheet(recipe))
            {
                ctx.RecordDiagnostic?.Invoke("potion-exchange-skip", new { dungeon, before, shards, batches });
                return Finish();
            }
            ctx.RecordDiagnostic?.Invoke("potion-exchange-start", new { dungeon, before, shards, batches, recipe.Potion, recipe.Shard });
            step = Step.Approach;
            deadline = now + 18000;
        }

        // Only retain ownership of the exact vendor window if the NPC loses focus.
        if (interacted && addon != null && OwnsTarget())
        {
            ownedWindow = (nint)addon;
            ownedWindowId = addon->Id;
        }
        if (step == Step.Close)
        {
            if (interacted && addon != null && (OwnsTarget() ||
                (nint)addon == ownedWindow && addon->Id == ownedWindowId && Service.TargetManager.Target == null)
                && now < deadline)
            {
                quietSince = 0;
                Cancel(window, addon);
                next = now + 450;
                return false;
            }
            if (now < deadline)
            {
                if (quietSince == 0) quietSince = now;
                if (now - quietSince < 600 || Service.Condition[ConditionFlag.OccupiedInEvent] ||
                    Service.Condition[ConditionFlag.OccupiedInQuestEvent]) return false;
            }
            if (!moved || window.Length != 0) return Finish();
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
        if (interacted && !OwnsTarget()) return Close(ctx, now, "target-changed");
        if (!Counts(out var count, out var currency)) return Close(ctx, now, "inventory-unavailable");
        if (step == Step.Receipt && PotionExchange.Received(before, shards, batches, count, currency))
            return Close(ctx, now, "received");
        if (now >= deadline) return Close(ctx, now, "timeout-" + step);
        if (count != before || currency != shards)
            return step == Step.Receipt ? false : Close(ctx, now, "inventory-changed");

        if (step == Step.Approach)
        {
            if (window.Length != 0) return Close(ctx, now, "other-window");
            var vendor = NpcInteractionGuard.FindByBaseId(recipe.Npc);
            if (vendor == null || player.IsCasting || Service.Condition[ConditionFlag.OccupiedInEvent] ||
                Service.Condition[ConditionFlag.OccupiedInQuestEvent]) return false;
            if (!NpcInteractionGuard.InteractionRange.Contains(player.Position, vendor.Position))
            {
                moved = true;
                if (!Move(ctx, vendor.Position, player.Position)) return Close(ctx, now, "navigation-failed");
                return false;
            }
            navigation?.Cancel();
            if (++attempts > 2) return Close(ctx, now, "interaction-failed");
            if (NpcInteractionGuard.TryInteract(recipe.Npc, recipe.PotionName, out _))
            {
                interacted = true;
                step = Step.Menu;
                deadline = now + 9000;
            }
            next = now + 850;
            return false;
        }

        if (window != lastWindow) { lastWindow = window; next = now + 300; return false; }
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
            DeepDungeonUi.Fire(addon, 0);
            return false;
        }
        if (step == Step.Menu && window == "SelectString")
        {
            if (!ChooseMenu(addon)) return Close(ctx, now, "unknown-menu");
            step = Step.Shop;
            deadline = now + 8000;
            return false;
        }
        if (step == Step.Shop && window == "SelectString") return false;
        if (step == Step.Shop && window == Store)
        {
            int index = LiveIndex(addon, recipe, batches);
            if (index < 0 || !ValidSheet(recipe) || !StillPlanned()) return Close(ctx, now, "unverified-row");
            shopAddress = (nint)addon;
            step = Step.Receipt;
            deadline = now + 10000;
            if (!DeepDungeonUi.Fire(addon, 0, index, batches)) return Close(ctx, now, "submission-failed");
            return false;
        }
        if (step == Step.Receipt)
        {
            if (window == Store) return false;
            if (window is Dialog or "SelectYesno")
            {
                if (window == Dialog ? dialogSent : yesSent) return false;
                if (!DeepDungeonUi.TryGetAddon(Store, out var shop) || shopAddress != (nint)shop ||
                    !StillPlanned() || !Confirm(addon, window, recipe)) return Close(ctx, now, "unverified-dialog");
                if (window == Dialog) dialogSent = true;
                else yesSent = true;
                return false;
            }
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

    private bool Close(RunContext ctx, long now, string result)
    {
        navigation?.Cancel();
        step = Step.Close;
        deadline = now + 6000;
        next = now + 150;
        ctx.RecordDiagnostic?.Invoke("potion-exchange-end", new { recipe.Dungeon, batches, result, lastWindow });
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
