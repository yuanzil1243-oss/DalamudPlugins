namespace DeepDungeon.Fsd.Core;

public readonly record struct PassageFight(ulong Enemy, ulong Member, float Health, float Distance, bool Focus);

public sealed class PartyPassageAssist
{
    private int floor;
    private readonly HashSet<ulong> unreachable = [];
    private long lastProgress;
    private float best;
    private uint lastHp;
    public ulong Target { get; private set; }

    public static bool Eligible(bool normalParty, bool open, bool boss, bool enemyInCombat,
        bool memberInCombat, ulong victim, ulong member, ulong local) =>
        normalParty && open && !boss && enemyInCombat && memberInCombat &&
        member != 0 && victim == member && member != local;

    public void Enter(int current)
    {
        if (floor == current) return;
        floor = current;
        unreachable.Clear();
        Target = 0;
    }

    public void Release(bool failed = false)
    {
        if (failed && Target != 0) unreachable.Add(Target);
        Target = 0;
    }

    public ulong Pick(IReadOnlyList<PassageFight> fights, long now)
    {
        var available = fights.Where(f => !unreachable.Contains(f.Enemy)).ToArray();
        Target = available.OrderBy(f => f.Health)
            .ThenByDescending(f => available.Count(x => x.Member == f.Member))
            .ThenByDescending(f => f.Focus).ThenBy(f => f.Distance).ThenBy(f => f.Enemy)
            .FirstOrDefault().Enemy;
        best = float.PositiveInfinity;
        lastHp = uint.MaxValue;
        lastProgress = now;
        return Target;
    }

    public bool Track(float distance, uint hp, long now)
    {
        if (Target == 0) return false;
        if (distance + 1 < best || hp < lastHp && distance <= 25)
            lastProgress = now;
        if (distance + 1 < best) best = distance;
        lastHp = hp;
        if (now - lastProgress < 8000) return true;
        Release(true);
        return false;
    }
}
