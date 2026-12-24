using System.Runtime.CompilerServices;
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
        DungeonFoodAssist.For(duty).Tick(duty, _configuration.FoodItemId, _encounters);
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

    internal void Tick(DutyState duty, uint selected, IEncounterSource encounters)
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
            nextCheck = 0;
            emptyNotified = false;
        }
        if (scope != (duty.DungeonId, duty.Floor))
        {
            scope = (duty.DungeonId, duty.Floor);
            wasInCombat = false;
            nextCheck = 0;
        }
        if (Service.Condition[ConditionFlag.InCombat]) { wasInCombat = true; return; }
        // Do not spend inventory on a partial status list while the client is loading.
        if (now < nextCheck || !duty.IsPlayerPositionStable()) return;
        nextCheck = now + 300;
        try { TryEat(duty, encounters, now); }
        catch (Exception ex)
        {
            nextCheck = now + 10000;
            Service.Log.Warning(ex, "[Food] Skipping food check");
        }
    }

    private unsafe void TryEat(DutyState duty, IEncounterSource encounters, long now)
    {
        var kind = DeepDungeonFloorClassifier.Classify(duty.DungeonId, duty.Floor);
        bool boss = kind == DeepDungeonFloorKind.Boss;
        if (kind != DeepDungeonFloorKind.Mob && !boss) return;
        var stock = Stock(item);
        if (stock.Nq < 0) return;
        var seconds = Remaining();
        var result = policy.Observe(now, stock.Nq + stock.Hq, seconds);
        if (result is DungeonFoodPolicy.Receipt.Confirmed or DungeonFoodPolicy.Receipt.Consumed or DungeonFoodPolicy.Receipt.TimedOut)
            Service.Log.Debug($"[Food] {item} {result}, remaining={seconds:F1}");
        if (now < policy.RetryAt || !DungeonFoodPolicy.Due(seconds, boss)) return;
        bool occupied = Service.LocalPlayer is not { IsCasting: false } ||
            Service.Condition[ConditionFlag.Casting] || Service.Condition[ConditionFlag.OccupiedInEvent] ||
            Service.Condition[ConditionFlag.OccupiedInCutSceneEvent] || Service.Condition[ConditionFlag.OccupiedInQuestEvent] ||
            Service.Condition[ConditionFlag.Occupied] || Service.Condition[ConditionFlag.InCombat];
        var view = encounters.Read();
        bool danger = MechanicExecutionState.ActionsBlocked || MechanicExecutionState.MovementBlocked ||
            view.LocalHazards is { Hazards.Length: > 0 } || view.Encounter is { Hazards.Length: > 0 } ||
            view.LocalHazards?.Hints?.LockedFacing != null || view.Encounter?.Hints?.LockedFacing != null;
        var ef = EventFramework.Instance();
        var dd = ef == null ? null : ef->GetInstanceContentDeepDungeon();
        var actions = ActionManager.Instance();
        if (dd == null || dd->DeepDungeonId != duty.DungeonId || dd->Floor != duty.Floor ||
            !DungeonFoodPolicy.Allowed(duty.DungeonId, duty.Floor, boss, duty.PassageOpen, wasInCombat,
                dd->DeepDungeonBanId == DeepDungeonFloorItemUsePolicy.PomanderUseProhibitedBanId, occupied, danger) ||
            actions == null || actions->ActionQueued || actions->AnimationLock > 0) return;
        if (MealName(item) is not { } name) { nextCheck = now + 10000; return; }
        if (DungeonFoodPolicy.ChooseQuality(stock.Nq, stock.Hq) is not { } hq)
        {
            nextCheck = now + 3000;
            if (!emptyNotified)
            {
                emptyNotified = true;
                Service.Chat.Print($"[NF3] {name} 已用完，略過自動進食。");
            }
            return;
        }
        emptyNotified = false;
        if (!FsdItemExecutor.IsItemReady(item, hq)) return;
        nextCheck = now + 1800;
        if (!FsdItemExecutor.UseItem(item, hq)) return;
        policy.Sent(now, stock.Nq + stock.Hq, seconds);
        nextCheck = now + 250;
        Service.Log.Debug($"[Food] Requested {item}, hq={hq}, floor={duty.Floor}, remaining={seconds:F1}");
    }
}
