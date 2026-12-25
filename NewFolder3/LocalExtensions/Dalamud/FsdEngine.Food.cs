using System.Runtime.CompilerServices;
using DeepDungeon.MechanicGeometry;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Runtime;
using DeepDungeon.Fsd.Dalamud.Actions;
using DeepDungeon.Fsd.Dalamud.GameState;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.Event;
using global::Dalamud.Bindings.ImGui;
using global::Dalamud.Game.ClientState.Conditions;
using Lumina.Excel.Sheets;
using MasterPlayer.MechanicRuntime;

namespace DeepDungeon.Fsd.Dalamud;

internal partial class FsdEngine
{
    private string foodSearch = "";
    private (uint Id, string Name)[]? meals;
    private (uint Id, string Name, int Nq, int Hq)[] mealOptions = [];
    private long refreshMealsAt;
    private ulong foodListCharacter;

    private void DrawFoodSettings()
    {
        ImGui.Spacing();
        bool enabled = _configuration.AutoUseFood;
        if (ImGui.Checkbox("自動使用食物", ref enabled))
        {
            _configuration.AutoUseFood = enabled;
            _configuration.Save();
        }
        if (!enabled) return;
        uint selected = _configuration.FoodItemId;
        string label = DungeonFoodAssist.MealName(selected) ?? "選擇食物";
        if (ImGui.BeginCombo("指定食物", label, ImGuiComboFlags.HeightLarge))
        {
            try
            {
                if (ImGui.IsWindowAppearing())
                {
                    foodSearch = "";
                    refreshMealsAt = 0;
                    ImGui.SetKeyboardFocusHere();
                }
                ImGui.InputText("搜尋", ref foodSearch, 80);
                long now = Environment.TickCount64;
                if (now >= refreshMealsAt || foodListCharacter != Service.PlayerState.ContentId)
                {
                    foodListCharacter = Service.PlayerState.ContentId;
                    refreshMealsAt = now + 2000;
                    meals ??= Service.DataManager.GetExcelSheet<Item>()
                        .Where(i => i.ItemUICategory.RowId is 45 or 46 && DungeonFoodAssist.IsMeal(i))
                        .Select(i => (i.RowId, i.Name.ToString())).ToArray();
                    mealOptions = meals.Select(m =>
                    {
                        var stock = DungeonFoodAssist.Stock(m.Id);
                        return (m.Id, m.Name, stock.Nq, stock.Hq);
                    }).OrderByDescending(m => m.Hq + m.Nq > 0).ThenBy(m => m.Name).ToArray();
                }
                string search = foodSearch.Trim();
                bool found = false;
                foreach (var m in mealOptions)
                {
                    if (!m.Name.Contains(search, StringComparison.OrdinalIgnoreCase)) continue;
                    found = true;
                    string stock = m.Nq < 0 ? "" : $"  HQ × {m.Hq}  NQ × {m.Nq}";
                    if (!ImGui.Selectable($"{m.Name}{stock}##food{m.Id}", m.Id == selected)) continue;
                    _configuration.FoodItemId = selected = m.Id;
                    _configuration.Save();
                }
                if (!found) ImGui.TextDisabled("找不到相符的食物");
            }
            finally { ImGui.EndCombo(); }
        }
        if (selected != 0)
        {
            var stock = DungeonFoodAssist.Stock(selected);
            var remaining = DungeonFoodAssist.Remaining();
            string time = remaining > 0 ? $"{(int)remaining / 60}:{(int)remaining % 60:00}" : "無";
            if (stock.Nq >= 0) ImGui.TextDisabled($"庫存 HQ × {stock.Hq}  NQ × {stock.Nq}    進食剩餘 {time}");
        }
        ImGui.TextDisabled("四宮共用，優先 HQ。剩餘不足 5 分鐘時補充，Boss 戰前為 10 分鐘。");
    }

    private void UpdateFoodAssist(DutyState duty)
    {
        if (!_configuration.AutoUseFood || _configuration.FoodItemId == 0) return;
        DungeonFoodAssist.For(duty).Tick(duty, _configuration.FoodItemId, _encounters, _ddHost?.Context?.RecordDiagnostic);
    }
}

internal sealed class DungeonFoodAssist
{
    private static readonly ConditionalWeakTable<DutyState, DungeonFoodAssist> helpers = new();
    internal static DungeonFoodAssist For(DutyState duty) => helpers.GetValue(duty, _ => new());
    private DungeonFoodPolicy policy = new();
    private ulong character;
    private uint item;
    private (uint Dungeon, byte Floor) scope;
    private long nextCheck;
    private bool emptyNotified;
    private bool wasInCombat;

    internal static void Leave(DutyState? duty)
    {
        if (duty != null) helpers.Remove(duty);
    }

    internal static bool WaitBeforePull(DutyState duty, FsdSettings settings) =>
        settings.AutoUseFood && helpers.TryGetValue(duty, out var helper) &&
        helper.item == settings.FoodItemId && helper.scope == (duty.DungeonId,duty.Floor) &&
        helper.policy.WaitingForBoss(Environment.TickCount64);

    internal static bool IsMeal(Item i) => i.ItemAction.RowId != 0 &&
        DungeonFoodPolicy.IsMeal(i.ItemUICategory.RowId, i.ItemAction.Value.Data[0], i.ItemAction.Value.Data[2]);

    internal static string? MealName(uint id) => id != 0 &&
        Service.DataManager.GetExcelSheet<Item>().GetRowOrDefault(id) is { } row && IsMeal(row)
            ? row.Name.ToString() : null;

    internal static unsafe (int Nq, int Hq) Stock(uint id)
    {
        if (id == 0 || Service.LocalPlayer == null) return (-1,-1);
        var inventory = InventoryManager.Instance();
        return inventory == null ? (-1,-1) :
            ((int)inventory->GetInventoryItemCount(id), (int)inventory->GetInventoryItemCount(id, true));
    }

    internal static float Remaining()
    {
        if (Service.LocalPlayer is not { } player) return -1;
        foreach (var status in player.StatusList)
            if (status.StatusId == DungeonFoodPolicy.WellFed) return status.RemainingTime;
        return 0;
    }

    private long nextReport;
    private string? lastReason;

    internal static bool NearHazard(ReadOnlySpan<EncounterHazard> hazards, WPos feet)
    {
        foreach (ref readonly var hazard in hazards)
            if (hazard.Shape.Distance(feet) <= 2f) return true;
        return false;
    }

    internal void Tick(DutyState duty, uint selected, IEncounterSource encounters, System.Action<string, object>? record)
    {
        var now = Environment.TickCount64;
        if (!duty.IsInDuty || duty.StateReadFailed || duty.IsTransitioning || duty.IsTransporting ||
            DutyState.IsClientTransitioning || Service.LocalPlayer is not { IsDead: false, CurrentHp: > 0 }) return;
        var content = Service.PlayerState.ContentId;
        if (content == 0) return;
        if (character != content || item != selected)
        {
            character = content;
            item = selected;
            policy = new();
            nextCheck = nextReport = 0;
            emptyNotified = false;
        }
        if (scope != (duty.DungeonId, duty.Floor))
        {
            scope = (duty.DungeonId, duty.Floor);
            wasInCombat = false;
            nextCheck = nextReport = 0;
        }
        if (Service.Condition[ConditionFlag.InCombat]) { wasInCombat = true; return; }
        // Do not spend inventory on a partial status list while the client is loading.
        if (now < nextCheck || !duty.IsPlayerPositionStable()) return;
        nextCheck = now + 300;
        try { TryEat(duty, encounters, now, record); }
        catch (Exception ex)
        {
            nextCheck = now + 10000;
            Service.Log.Warning(ex, "[Food] Skipping food check");
        }
    }

    private unsafe void TryEat(DutyState duty, IEncounterSource encounters, long now, System.Action<string, object>? record)
    {
        var kind = DeepDungeonFloorClassifier.Classify(duty.DungeonId, duty.Floor);
        bool boss = kind == DeepDungeonFloorKind.Boss;
        if (kind != DeepDungeonFloorKind.Mob && !boss) return;
        var stock = Stock(item);
        var seconds = Remaining();
        void Report(string reason, uint? status = null, bool immediate = false)
        {
            if (!immediate && now < nextReport && lastReason == reason) return;
            if (!immediate && now < nextReport - 25000) return;
            lastReason = reason;
            nextReport = now + 30000;
            record?.Invoke("food-assist", new { duty.DungeonId, duty.Floor, item, stock.Nq, stock.Hq,
                remaining = seconds, reason, status });
        }
        if (stock.Nq < 0) { Report("inventory-unavailable"); return; }
        var result = policy.Observe(now, stock.Nq + stock.Hq, seconds);
        if (result is DungeonFoodPolicy.Receipt.Confirmed or DungeonFoodPolicy.Receipt.Consumed or DungeonFoodPolicy.Receipt.TimedOut)
            Report(result.ToString(), immediate: true);
        if (now < policy.RetryAt) return;
        if (!DungeonFoodPolicy.Due(seconds, boss)) { Report("not-due"); return; }
        bool occupied = Service.LocalPlayer is not { IsCasting: false } ||
            Service.Condition[ConditionFlag.Casting] || Service.Condition[ConditionFlag.OccupiedInEvent] ||
            Service.Condition[ConditionFlag.OccupiedInCutSceneEvent] || Service.Condition[ConditionFlag.OccupiedInQuestEvent] ||
            Service.Condition[ConditionFlag.Occupied] || Service.Condition[ConditionFlag.InCombat];
        if (Service.LocalPlayer is not { } player) return;
        var feet = new WPos(player.Position.X, player.Position.Z);
        var view = encounters.Read();
        bool danger = MechanicExecutionState.ActionsBlocked || MechanicExecutionState.MovementBlocked ||
            (view.LocalHazards is { } local && NearHazard(local.Hazards, feet)) ||
            (view.Encounter is { } encounter && NearHazard(encounter.Hazards, feet)) ||
            view.LocalHazards?.Hints?.LockedFacing != null || view.Encounter?.Hints?.LockedFacing != null;
        var ef = EventFramework.Instance();
        var dd = ef == null ? null : ef->GetInstanceContentDeepDungeon();
        var actions = ActionManager.Instance();
        if (dd == null || dd->DeepDungeonId != duty.DungeonId || dd->Floor != duty.Floor)
        { Report("director-mismatch"); return; }
        bool banned = dd->DeepDungeonBanId == DeepDungeonFloorItemUsePolicy.PomanderUseProhibitedBanId;
        if (!DungeonFoodPolicy.Allowed(duty.DungeonId, duty.Floor, boss, duty.PassageOpen, wasInCombat,
            banned, occupied, danger))
        {
            Report(banned ? "item-ban" : occupied ? "occupied" : danger ? "danger" : "floor");
            return;
        }
        if (actions == null || actions->ActionQueued || actions->AnimationLock > 0)
        { Report("action-busy"); return; }
        if (MealName(item) is not { } name) { Report("invalid-meal"); nextCheck = now + 10000; return; }
        if (DungeonFoodPolicy.ChooseQuality(stock.Nq, stock.Hq) is not { } hq)
        {
            Report("out-of-stock");
            nextCheck = now + 3000;
            if (!emptyNotified)
            {
                emptyNotified = true;
                Service.Chat.Print($"[NF3] {name} 已用完，略過自動進食。");
            }
            return;
        }
        emptyNotified = false;
        // Meals have no potion cooldown group. UseItem rechecks the native
        // item status and all action locks immediately before submitting.
        var status = actions->GetActionStatus(ActionType.Item, hq ? item + 1_000_000u : item);
        if (status != Service.ActionStatus_Ready) { Report("item-unavailable", status); return; }
        nextCheck = now + 1800;
        if (!FsdItemExecutor.UseItem(item, hq)) { Report("rejected", status); return; }
        policy.Sent(now, stock.Nq + stock.Hq, seconds);
        nextCheck = now + 250;
        Report(hq ? "requested-hq" : "requested-nq", status, true);
    }
}
