using System.Numerics;

namespace DeepDungeon.Fsd.Core;

public readonly record struct EntranceRoute(uint Territory, uint Crystal, string Name, Vector3 Entrance)
{
    public static string? RecoveryProvider((string Name, bool Loaded, bool Eligible)[] plugins)
    {
        if (plugins.Any(p => p.Loaded)) return null;
        var navex = plugins.Where(p => p.Name == "Navex").ToArray();
        if (navex.Length == 1 && navex[0].Eligible) return navex[0].Name;
        plugins = plugins.Where(p => p.Name != "Navex").ToArray();
        var cn = plugins.Where(p => p.Name == "vnavmesh CN").ToArray();
        if (cn.Length != 0) return cn.Length == 1 && cn[0].Eligible ? cn[0].Name : null;
        return plugins.Length == 1 && plugins[0] is { Name: "vnavmesh", Eligible: true }
            ? "vnavmesh" : null;
    }

    // CN Level rows for the four entrance ENpcs. Live NPC positions take precedence.
    public static EntranceRoute? For(uint dungeon) => dungeon switch
    {
        1 => new(153, 5, "石場水車", new(187.551f, 7.208f, -39.252f)),
        2 => new(613, 106, "自凝島", new(-2.002f, 3.031f, -611.336f)),
        3 => new(156, 24, "喪靈鐘", new(670.061f, -1.195f, -112.019f)),
        4 => new(816, 146, "雲村", new(424.119f, 89.429f, -772.245f)),
        _ => null
    };

    public const uint FerryNpc = 1044509;
    public static readonly Vector3 Ferry = new(16.953f, 20.584f, -664.546f);
    public bool ViaFerry(Vector3 pos) => Territory == 156 &&
        Vector3.DistanceSquared(pos,Ferry) < Vector3.DistanceSquared(pos,Entrance);
    public static bool FerryPrompt(string text) => text.Trim() is
        "要前往八剑士前庭吗？" or "要前往八劍士前庭嗎？";

    public TravelStep Decide(uint territory, bool inDuty, bool attaching, bool sent,
        bool npcInRange, long elapsedMs)
    {
        if (inDuty || attaching) return TravelStep.Ready;
        if (territory == 0) return TravelStep.Wait;
        if (territory == Territory)
            return npcInRange ? TravelStep.Ready : TravelStep.Navigate;
        if (sent) return elapsedMs < 45000 ? TravelStep.Wait : TravelStep.Failed;
        return TravelStep.Teleport;
    }
}
public enum TravelStep { Wait, Teleport, Navigate, Ready, Failed }
