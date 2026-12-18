namespace DeepDungeon.Fsd.Core.EurekaOrthos;

public static class EurekaPassageLootTime
{
    // Maximum additional walking distance, never the distance to the chest alone.
    public static float Detour(int floor, bool silver, bool bronze, int clones, bool stocked)
    {
        if (silver) return clones switch
        {
            3 => 10, 2 => 26, 0 or 1 when floor >= 91 => 86,
            0 or 1 => 44, _ => 24
        };
        return bronze ? 12 : stocked ? 16 : 38;
    }

    public static bool AllowSideSilver(int floor, bool silver, bool timeTight, int leg, int room,
        IReadOnlyList<int> route, int progress, ReadOnlySpan<int> connected)
    {
        if (floor is < 91 or > 98 || !silver || timeTight || leg >= 0 || room < 0 ||
            progress < 0 || progress >= route.Count) return false;
        for (int i = progress; i < route.Count; i++)
            if (connected.Contains(route[i])) return true;
        return false;
    }

    private const int BossReserve = 360;
    public static bool ExitOnly(int remainingSeconds) => remainingSeconds is > 0 and <= BossReserve;

    public static bool IsTight(int floor, int remainingSeconds)
    {
        // Reserve four minutes per remaining ordinary floor and six for the boss.
        // An unavailable timer suppresses optional detours too.
        int ordinaryFloorsLeft = floor is >= 91 and <= 98 ? 98 - floor : 9 - floor % 10;
        return remainingSeconds <= ordinaryFloorsLeft * 240 + BossReserve;
    }
}
