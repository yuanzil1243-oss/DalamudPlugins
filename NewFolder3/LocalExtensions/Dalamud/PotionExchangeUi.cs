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

    internal static bool HasVisibleWindow()
    {
        foreach (string name in Windows)
            if (DeepDungeonUi.TryGetVisibleAddon(name, out _)) return true;
        return false;
    }

    internal static string Window(out AtkUnitBase* addon)
    {
        foreach (string name in Windows)
        {
            if (!DeepDungeonUi.TryGetVisibleAddon(name, out addon)) continue;
            // Do not operate a parent behind a child whose nodes are still loading.
            if (addon->IsAddonAndNodesReady()) return name;
            break;
        }
        addon = null;
        return "";
    }

    internal static void Cancel(string window, AtkUnitBase* addon, bool retry = false)
    {
        if (window == "SelectYesno") DeepDungeonUi.Fire(addon, 1);
        else if (window is "SelectString" or "SelectIconString")
        {
            // Closing the shop can reopen the vendor's parent menu. Dismissing its
            // UI alone may leave the event running. Prefer its explicit Cancel.
            int index = !retry && window == "SelectString" ? MenuIndex(addon, cancel: true) : -1;
            if (index >= 0 && DeepDungeonUi.Fire(addon, index)) return;
            if (retry) addon->Close(true);
            else addon->FireCloseCallback();
        }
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
        int index = MenuIndex(menu);
        return index >= 0 && DeepDungeonUi.Fire(menu, index);
    }

    internal static int MenuIndex(AtkUnitBase* menu, bool cancel = false)
    {
        int count = ((AddonSelectString*)menu)->PopupMenu.PopupMenu.EntryCount;
        if (count is < 1 or > 32 || menu->AtkValues == null || menu->AtkValuesCount < count + 7) return -1;
        var labels = new string[count];
        for (int i = 0; i < count; i++) labels[i] = EntryUiReader.StringAt(menu, i + 7);
        return VendorChoice(labels, cancel);
    }

    internal static int VendorChoice(string[] labels, bool cancel)
    {
        int exchange = Array.FindIndex(labels, PotionExchange.ExchangeMenu);
        if (exchange < 0 || exchange != Array.FindLastIndex(labels, PotionExchange.ExchangeMenu)) return -1;
        if (!cancel) return exchange;
        int index = Array.IndexOf(labels, "取消");
        return index == Array.LastIndexOf(labels, "取消") ? index : -1;
    }

    internal sealed record Catalog(int Index, uint[] Products, string[] Names);

    internal static Catalog? CatalogFor(PotionExchange recipe) =>
        Service.DataManager.GetExcelSheet<Lumina.Excel.Sheets.SpecialShop>()?.GetRowOrDefault(recipe.Shop) is { } shop
            ? ReadCatalog(recipe, shop, id => Service.DataManager.GetExcelSheet<Lumina.Excel.Sheets.Item>()
                ?.GetRowOrDefault(id)?.Name.ToString() ?? "") : null;

    internal static Catalog? ReadCatalog(PotionExchange recipe, Lumina.Excel.Sheets.SpecialShop shop, Func<uint,string> name)
    {
        if (!VerifyShop(recipe, shop)) return null;
        var ids = new List<uint>();
        int index = -1;
        foreach (var row in shop.Item)
        {
            uint id = row.ReceiveItems[0].Item.RowId;
            if (id == recipe.Potion) index = ids.Count;
            ids.Add(id);
        }
        if (index is < 0 or >= 61) return null;
        // Only use the value-list fallback for a contiguous, unambiguous catalog.
        int end = ids.FindLastIndex(id => id != 0);
        var products = ids.Take(end + 1).ToArray();
        return new(index, products, products.Select(id => id == 0 ? "" : name(id)).ToArray());
    }

    internal readonly record struct ShopRow(string Reason, int Index = -1, int Row = -1,
        uint Width = 0, uint MaterialIndex = 0, uint Cost = 0, uint Required = 0, uint Limit = 0)
    {
        internal bool Verified => Reason is "native" or "catalog-values";
    }

    internal static ShopRow Inspect(AtkUnitBase* unit, PotionExchange recipe, int batches, Catalog catalog)
    {
        var shop = (Shop*)unit;
        uint width = shop->ItemsPerRow;
        var result = new ShopRow(width is 1 or 2 ? "product-missing" : "layout", Width: width);
        if (width is 1 or 2)
        {
            for (int row = 0; row < shop->RowMaterialIndex.Length; row++)
            {
                var item = shop->Items[row * (int)width];
                if (item.ItemID != recipe.Potion) continue;
                if (result.Row >= 0) return result with { Reason = "duplicate" };
                var offset = shop->RowMaterialIndex[row];
                result = new("material-index", item.Index, row, width, offset, Limit: item.MaxQuantity);
                if (offset >= shop->Materials.Length) continue;
                var cost = shop->Materials[(int)offset];
                string reason = item.Index != catalog.Index ? "index-mismatch" :
                    cost.ItemID != recipe.Shard || cost.RequiredCount != 1 ? "material-mismatch" :
                    item.MaxQuantity < batches ? "quantity-limit" : "native";
                result = result with { Reason = reason, Cost = cost.ItemID, Required = cost.RequiredCount };
            }
        }
        if (result.Verified || result.Row >= 0 || unit->AtkValues == null) return result;

        // An unreadable native layout is not permission to click a fixed slot.
        // Require the live list to reproduce the entire ordered shop and shard.
        if (catalog.Products.Length < 3 || catalog.Products.Contains(0u) ||
            catalog.Products.Distinct().Count() != catalog.Products.Length) return result;
        int numeric = 0, text = 0;
        bool shard = false;
        for (int i = 0; i < unit->AtkValuesCount; i++)
        {
            int? id = EntryUiReader.IntAt(unit, i);
            string label = EntryUiReader.StringAt(unit, i);
            shard |= id == recipe.Shard || label == recipe.ShardName;
            if (id > 0) Advance(Array.IndexOf(catalog.Products, (uint)id.Value), ref numeric);
            if (label.Length > 0) Advance(Array.IndexOf(catalog.Names, label), ref text);
        }
        return shard && (numeric == catalog.Products.Length || text == catalog.Products.Length)
            ? new("catalog-values", catalog.Index, Width: width, Cost: recipe.Shard, Required: 1) : result;

        static void Advance(int position, ref int seen)
        {
            if (position >= 0) seen = position == seen ? seen + 1 : -1;
        }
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
