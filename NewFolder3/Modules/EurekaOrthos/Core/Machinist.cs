namespace DeepDungeon.Fsd.Core.EurekaOrthos;

public readonly record struct MachinistResources(int Heat, int Battery, bool Overheated, bool Robot,
    bool FreeHeat, bool Excavator, bool Metal, bool Reassembled, uint Combo, bool HyperReady,
    bool WildfireReady, bool ToolReady, bool HotShotReady = false);

// Estimate only after a sustained sample. Do not count time spent without damage
// as evidence that a target will survive a burst.
public sealed class TargetLifetime
{
    private ulong target;
    private long start, lastHit, lastSeen;
    private uint initial, previous;
    private float? estimate;

    public void Reset() { target = 0; estimate = null; }

    public float? Observe(ulong id, uint hp, long now)
    {
        if (id == 0 || hp == 0) { Reset(); return null; }
        if (id != target || hp > previous || now - lastSeen > 3000 || now - lastHit > 5000)
        {
            target = id;
            initial = previous = hp;
            start = lastHit = lastSeen = now;
            return estimate = null;
        }
        lastSeen = now;
        if (hp < previous)
        {
            lastHit = now;
            previous = hp;
            if (now - start >= 2000)
                estimate = hp * ((now - start) / 1000f) / (initial - hp);
        }
        return estimate;
    }
}

public sealed class Machinist : IEurekaJobRotation<MachinistResources>
{
    public uint Job => 31;
    public bool Supports(int level) => level is >= 1 and <= 100;
    public static bool Allowed(uint id, uint dungeon, bool boss) => id switch
    {
        2890 or 36980 => boss || dungeon == 4,
        36981 or 36982 or 36979 => dungeon == 4,
        2866 or 2868 or 2873 or 7411 or 7412 or 7413 or 2872 or 16500 or 16498 or 25788
            or 7410 or 36978 or 2874 or 2876 or 2878 or 17209 or 7414 or 2864 or 16501
            or 7541 or 7551 or 16889 or 2887 => true,
        _ => false
    };

    public static bool ShortTarget(EurekaCombatFrame f) =>
        f.TargetSeconds is float seconds ? seconds < 4 : f.HpRatio < (f.Boss ? .08f : .30f);

    private static bool UseWildfire(EurekaCombatFrame f)
    {
        if (f.Boss) return f.TargetSeconds is float seconds ? seconds >= 10 : f.HpRatio >= .20f;
        if (f.Dungeon == 2 && f.Floor is >= 21 and <= 29) return false;
        // Reserve for the boss on the preceding floor, including 98 -> 99.
        bool reward = (f.Dungeon, f.Floor) is (1, 199) or (2, 99);
        if (!reward && f.Floor % 10 == 9 || f.Floor == 98 && f.Dungeon is 3 or 4) return false;
        return f.TargetSeconds >= 10;
    }

    public IEnumerable<EurekaSpell> Choose(EurekaCombatFrame f, MachinistResources g)
    {
        if (!Supports(f.Level) || !f.HasTarget) yield break;
        int l = f.Level;
        bool slug = g.Combo is 2868 or 7412;
        bool canHeat = l >= 30 && !g.Overheated && g.HyperReady && (g.Heat >= 50 || g.FreeHeat);
        bool spendHeat = canHeat && (g.Heat >= 90 || f.HasEngagedFollowup || !ShortTarget(f));
        bool pair = l >= 45 && canHeat && g.WildfireReady && UseWildfire(f);
        if (f.InCombat && !f.AbilitySealed && f.Weaves < (f.ShortGcd ? 1 : 2) &&
            (f.GcdLeft >= .65f || f.AfterWildfire && f.GcdLeft > 0))
        {
            if (f.AfterWildfire && canHeat) yield return new(17209,EurekaAim.Self,true);
            if (l >= 24 && f.Interruptible) yield return new(7551,Ability:true);
            if (l >= 8 && f.PlayerHp < .65f) yield return new(7541,EurekaAim.Self,true);
            if (f.UnderAttack)
            {
                if (l >= 56) yield return new(16889,EurekaAim.Self,true);
                if (l >= 62) yield return new(2887,Ability:true);
            }
            if (l >= 40 && g.Battery >= 50 && !g.Robot)
                yield return new(l >= 80 ? 16501u : 2864u,EurekaAim.Self,true);
            if (!g.Overheated && !g.Reassembled)
            {
                if (l >= 66 && !g.FreeHeat && !g.Metal) yield return new(7414,EurekaAim.Self,true);
                if (pair && !f.AfterWildfire && !f.ShortGcd && f.Weaves == 0 && f.GcdLeft >= 1.4f)
                    yield return new(2878,Ability:true);
                if (spendHeat && !pair && !f.AfterWildfire) yield return new(17209,EurekaAim.Self,true);
                bool prepare = l >= 58 ? g.ToolReady :
                    g.HotShotReady || (l >= 26 ? slug : g.Combo is 2866 or 7411);
                if (l >= 10 && prepare)
                    yield return new(2876,EurekaAim.Self,true);
            }
            if (l >= 15) yield return new(l >= 92 ? 36979u : 2874u,Ability:true);
            if (l >= 50 && Allowed(2890,f.Dungeon,f.Boss))
                yield return new(l >= 92 ? 36980u : 2890u,Ability:true);
        }
        if (l >= 35 && g.Overheated) yield return new(l >= 68 ? 36978u : 7410u);
        if (l >= 96 && g.Excavator && f.Dungeon == 4) yield return new(36981);
        if (l == 100 && g.Metal && !g.Reassembled && f.Dungeon == 4) yield return new(36982);
        if (l >= 90 && !g.Excavator) yield return new(25788);
        if (l >= 76) yield return new(16500);
        if (l >= 58) yield return new(16498);
        if (l is >= 4 and < 76 && !(g.Reassembled && l is >= 26 and < 58 && slug)) yield return new(2872);
        if (l >= 26 && slug) yield return new(l >= 64 ? 7413u : 2873u);
        if (l >= 2 && g.Combo is 2866 or 7411) yield return new(l >= 60 ? 7412u : 2868u);
        yield return new(l >= 54 ? 7411u : 2866u);
    }
}
