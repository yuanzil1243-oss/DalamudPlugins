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

    internal sealed record Catalog(int Index, uint[] Products);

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
        // SpecialShop order may differ from the shop window (Palace potion: 23 vs 0).
        int end = ids.FindLastIndex(id => id != 0);
        var products = ids.Take(end + 1).ToArray();
        if (products.Length > 61 || products.Contains(0u) || products.Distinct().Count() != products.Length ||
            name(recipe.Potion) != recipe.PotionName || name(recipe.Shard) != recipe.ShardName) return null;
        return new(index, products);
    }

    internal readonly record struct ShopRow(string Reason, int Index = -1, int Row = -1,
        uint Width = 0, uint MaterialIndex = 0, uint Cost = 0, uint Required = 0, uint Limit = 0)
    {
        internal bool Verified => Reason is "native" or "live-values";
    }

    // CN ShopExchangeItem stores columns of 122 products and 183 material slots.
    // In this layout the legacy ItemsPerRow offset actually contains the row count.
    private const int ShopValueCount = 3325;
    private static ShopRow InspectLive(AtkUnitBase* unit, PotionExchange recipe, int batches,
        Catalog catalog, int bottles, int shards)
    {
        const int ProductName = 90, Owned = 700, Yield = 822, ProductId = 1066,
            CallbackIndex = 1310, MaterialName = 1677, MaterialOwned = 2592,
            MaterialCost = 2775, MaterialId = 3141;
        int Number(int index) => EntryUiReader.IntAt(unit, index) ?? -1;
        int count = Number(3);
        if (count != catalog.Products.Length || Number(4) != count || Number(5) != 1)
            return new("live-layout");

        // Require a complete permutation of the expected shop. A filtered or half-loaded
        // list, or a different vendor with the same currency, must not authorize a click.
        ulong seen = 0;
        int row = -1;
        for (int i = 0; i < count; ++i)
        {
            int id = Number(ProductId + i);
            int sheetRow = id > 0 ? Array.IndexOf(catalog.Products, (uint)id) : -1;
            if (sheetRow < 0) return new("live-catalog");
            ulong bit = 1UL << sheetRow;
            if ((seen & bit) != 0) return new("duplicate");
            seen |= bit;
            if (id == recipe.Potion) row = i;
        }
        if (row < 0) return new("product-missing");

        int material = row * 3;
        int callback = Number(CallbackIndex + row);
        if (callback != row) return new("index-mismatch", callback, row);
        if (Number(Yield + row) != PotionExchange.Yield ||
            EntryUiReader.StringAt(unit, ProductName + row) != recipe.PotionName)
            return new("live-product", callback, row);
        if (Number(MaterialId + material) != recipe.Shard || Number(MaterialCost + material) != 1 ||
            Number(MaterialId + material + 1) != 0 || Number(MaterialId + material + 2) != 0 ||
            EntryUiReader.StringAt(unit, MaterialName + material) != recipe.ShardName)
            return new("material-mismatch", callback, row);
        if (bottles < 0 || Number(Owned + row) != bottles || Number(MaterialOwned + material) != shards)
            return new("live-inventory", callback, row);
        if (batches < 1 || batches > shards) return new("quantity-limit", callback, row);
        return new("live-values", callback, row, 1, (uint)material, recipe.Shard, 1, (uint)shards);
    }

    internal static ShopRow Inspect(AtkUnitBase* unit, PotionExchange recipe, int batches, Catalog catalog,
        int bottles, int shards)
    {
        // A failed live check must never fall through to legacy offsets.
        if (unit->AtkValuesCount == ShopValueCount)
            return InspectLive(unit, recipe, batches, catalog, bottles, shards);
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
        return result;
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
