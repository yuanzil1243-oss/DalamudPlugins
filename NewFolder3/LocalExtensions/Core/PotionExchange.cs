namespace DeepDungeon.Fsd.Core;

// CN SpecialShop, ENpcBase and CustomTalk token shop links. Never use a fixed display index.
public sealed record PotionExchange(uint Dungeon, uint Npc, uint Shop, uint Shard, uint Potion,
    string ShardName, string PotionName)
{
    public const int Yield = 20;
    public static PotionExchange? For(uint dungeon) => dungeon switch
    {
        1 => new(1, 1017338, 1769675, 15422, 20309, "格尔莫拉陶器碎片", "生者秘药"),
        2 => new(2, 1025848, 1769871, 23164, 23163, "天之陶器碎片", "天之秘药"),
        3 => new(3, 1044503, 1770634, 38941, 38944, "正统魔器碎片", "正统恢复药"),
        4 => new(4, 1054944, 1770968, 46186, 47102, "光耀魔器碎片", "朝圣恢复药"),
        _ => null
    };

    public bool Matches(uint product, uint quantity, uint cost, uint required) =>
        product == Potion && quantity == Yield && cost == Shard && required == 1;

    // Refill to at least the goal, respecting whole batches, currency and available stack capacity.
    public static int Batches(int have, int shards, int threshold, int goal, int space)
    {
        if (have < 0 || shards <= 0 || threshold is < 1 or > 999 || goal < threshold || goal > 999 ||
            have >= threshold || space < Yield) return 0;
        return Math.Min(Math.Min(shards, space / Yield), (goal - have + Yield - 1) / Yield);
    }

    public static bool Received(int before, int currency, int batches, int after, int remaining) =>
        batches is > 0 and <= 50 && remaining >= 0 && after - before == batches * Yield &&
        currency - remaining == batches;

    public static bool ExchangeMenu(string text) => text.Trim() is "道具交换" or "道具交換";
}
