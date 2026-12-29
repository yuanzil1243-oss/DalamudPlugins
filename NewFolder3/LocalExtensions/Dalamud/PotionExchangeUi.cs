using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud.GameState;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Component.GUI;
using OmenTools.Extensions;
using Shop = FFXIVClientStructs.Expansion.FFXIV.Client.UI.Addon.AddonShopExchangeItem;

namespace DeepDungeon.Fsd.Dalamud.Runtime.Entry;

internal static unsafe class PotionExchangeUi
{
    internal const string Dialog = "ShopExchangeItemDialog", Store = "ShopExchangeItem";
    // Child first. Only called on the exchange NPC's own interaction.
    private static readonly string[] Windows = ["SelectYesno", Dialog, "InputNumeric", "SelectIconString",
        "ShopExchangeCurrency", "InclusionShop", "Shop", Store, "SelectString", "Talk", "EventTalk"];

    internal static string Window(out AtkUnitBase* addon)
    {
        foreach (string name in Windows)
            if (DeepDungeonUi.TryGetAddon(name, out addon) && addon->IsVisible) return name;
        addon = null;
        return "";
    }

    internal static void Cancel(string window, AtkUnitBase* addon)
    {
        if (window == "SelectYesno") DeepDungeonUi.Fire(addon, 1);
        else if (window is "SelectString" or "SelectIconString") addon->FireCloseCallback();
        else if (!addon->Close(true)) addon->FireCloseCallback();
    }

    internal static int Space(uint potion)
    {
        var im = InventoryManager.Instance();
        if (im == null) return 0;
        int space = 0;
        for (int b = 0; b < 4; b++)
        {
            var bag = im->GetInventoryContainer((InventoryType)((int)InventoryType.Inventory1 + b));
            if (bag == null || !bag->IsLoaded) return 0;
            for (int i = 0; i < bag->Size; i++)
            {
                var item = bag->GetInventorySlot(i);
                if (item == null) continue;
                if (item->ItemId == 0) space += 999;
                else if (item->ItemId == potion) space += Math.Max(0, 999 - item->Quantity);
            }
        }
        return space;
    }

    internal static bool ValidSheet(PotionExchange recipe)
    {
        var sheet = Service.DataManager.GetExcelSheet<Lumina.Excel.Sheets.SpecialShop>();
        return sheet?.GetRowOrDefault(recipe.Shop) is { } shop && VerifyShop(recipe, shop);
    }

    internal static bool VerifyShop(PotionExchange recipe, Lumina.Excel.Sheets.SpecialShop shop)
    {
        if (shop.RowId != recipe.Shop) return false;
        int matches = 0;
        foreach (var row in shop.Item)
        {
            var item = row.ReceiveItems[0];
            if (item.Item.RowId != recipe.Potion) continue;
            var cost = row.ItemCosts[0];
            if (!recipe.Matches(item.Item.RowId, item.ReceiveCount, cost.ItemCost.RowId, cost.CurrencyCost)
                || item.ReceiveHq || row.ReceiveItems[1].Item.RowId != 0 ||
                row.ItemCosts[1].ItemCost.RowId != 0 || row.ItemCosts[2].ItemCost.RowId != 0) return false;
            matches++;
        }
        return matches == 1;
    }

    internal static bool ChooseMenu(AtkUnitBase* menu)
    {
        int count = ((AddonSelectString*)menu)->PopupMenu.PopupMenu.EntryCount;
        if (count is < 1 or > 32 || menu->AtkValues == null || menu->AtkValuesCount < count + 7) return false;
        int match = -1;
        for (int i = 0; i < count; i++)
            if (PotionExchange.ExchangeMenu(EntryUiReader.StringAt(menu, i + 7)))
            {
                if (match >= 0) return false;
                match = i;
            }
        return match >= 0 && DeepDungeonUi.Fire(menu, match);
    }

    internal static int LiveIndex(AtkUnitBase* unit, PotionExchange recipe, int batches)
    {
        var shop = (Shop*)unit;
        if (shop->ItemsPerRow is not (1 or 2)) return -1;
        int index = -1;
        for (int row = 0; row < shop->RowMaterialIndex.Length; row++)
        {
            var item = shop->Items[row * (int)shop->ItemsPerRow];
            if (item.ItemID != recipe.Potion) continue;
            var offset = shop->RowMaterialIndex[row];
            if (index >= 0 || offset >= shop->Materials.Length || item.Index is < 0 or >= 61 ||
                item.MaxQuantity < batches) return -1;
            var cost = shop->Materials[(int)offset];
            if (cost.ItemID != recipe.Shard || cost.RequiredCount != 1) return -1;
            index = item.Index;
        }
        return index;
    }

    internal static bool Confirm(AtkUnitBase* addon, string window, PotionExchange recipe)
    {
        if (window == "SelectYesno")
            return DeepDungeonUi.TryGetConfirmationPromptText(addon, out var prompt, out _) &&
                prompt.Contains(recipe.PotionName) && DeepDungeonUi.Fire(addon, 0);
        if (window != Dialog || addon->AtkValues == null) return false;
        var button = ((AddonShopExchangeItemDialog*)addon)->ExchangeButton;
        if (button == null || !button->IsEnabled) return false;
        bool potion = false, shard = false;
        for (int i = 0; i < addon->AtkValuesCount; i++)
        {
            var v = addon->AtkValues[i];
            var text = EntryUiReader.StringAt(addon, i);
            potion |= text.Contains(recipe.PotionName);
            shard |= text.Contains(recipe.ShardName);
            if (v.Type is AtkValueType.UInt or AtkValueType.Int)
            {
                potion |= v.UInt == recipe.Potion;
                shard |= v.UInt == recipe.Shard;
            }
        }
        return potion && shard && DeepDungeonUi.Fire(addon, 0);
    }
}
