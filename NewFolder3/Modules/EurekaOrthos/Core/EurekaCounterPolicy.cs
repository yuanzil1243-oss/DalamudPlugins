namespace DeepDungeon.Fsd.Core.EurekaOrthos;

// The same status and spell names occur in other dungeons. Require the Orthos
// territory, floor set and both NPC identifiers before considering a counter.
public readonly record struct EurekaCounter(uint Cast, uint Shield)
{
    public static bool InScope(uint dungeon, uint territory, int floor, uint job) =>
        dungeon == 3 && (job is 19 or 20 or 21 or 22 or 23 or 30 or 31 or 32 or 34 or 37 or 38 or 39 or 41) &&
        (territory == 1104 && floor is >= 51 and <= 59 ||
         territory == 1105 && floor is >= 61 and <= 69);

    public static EurekaCounter Identify(uint territory, uint oid, uint name) =>
        (territory, oid, name) switch
        {
            (1104, 15891, 12183) => new(33180, 198), // 正统尤弥尔 · 带冰
            (1105, 15933, 12185) => new(32952, 197), // 正统火蛟 · 火鳞甲
            _ => default
        };

    public static bool DeferPull(uint dungeon, uint territory, int floor, uint job, uint oid, uint name) =>
        InScope(dungeon, territory, floor, job) && Identify(territory, oid, name) != default;

    // Both shields last six seconds. Keep the prediction through the gap
    // between the cast bar vanishing and the status packet arriving.
    public long HoldUntil(long now, uint cast, float castLeft, uint status, float statusLeft)
    {
        if (Cast == 0) return 0;
        if (cast == Cast)
            return now + 7500 + (castLeft <= 0 ? 0 : Milliseconds(castLeft, 3));
        return status == Shield ? now + 400 + Milliseconds(statusLeft, 6) : 0;
    }

    private static int Milliseconds(float seconds, int fallback) =>
        float.IsFinite(seconds) && seconds > 0 && seconds <= fallback
            ? (int)MathF.Ceiling(seconds * 1000) : fallback * 1000;
}

public sealed class EurekaCounterWindow
{
    private readonly Dictionary<ulong, long> until = new();

    public void Clear() => until.Clear();

    public bool Active(ulong actor, long now) => actor != 0 && until.GetValueOrDefault(actor) > now;

    public bool Observe(ulong actor, long now, long predictedEnd)
    {
        if (actor == 0) return false;
        if (predictedEnd > now)
            until[actor] = Math.Max(until.GetValueOrDefault(actor), predictedEnd);
        if (Active(actor, now)) return true;
        until.Remove(actor);
        return false;
    }
}
