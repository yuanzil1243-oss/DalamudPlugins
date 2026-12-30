namespace DeepDungeon.Fsd.Core.EurekaOrthos;

public readonly record struct WarriorState(int Beast, uint Combo, bool Guard, bool Primary,
    float Storm, bool Release, bool Chaos, bool Rend, bool Ruination, bool Wrath,
    bool Mitigating, bool NeedProvoke, bool Close);

public sealed class Warrior : IEurekaJobRotation<WarriorState>
{
    public uint Job => 21;
    public bool Supports(int level) => level is >= 1 and <= 100;
    public static bool Dash(uint id) => id is 7386 or 25753;
    public static bool Allowed(uint id, bool boss, bool spin) =>
        boss ? !spin || !Dash(id) : id is 46 or 48 or 7533 or 7538 or 7531 or 3552 or 40 or 44 or 36923 or 3551 or 25751;

    public IEnumerable<EurekaSpell> Choose(EurekaCombatFrame f, WarriorState w)
    {
        int l = f.Level;
        if (!Supports(l)) yield break;
        bool abilities = !f.AbilitySealed;
        if (abilities && l >= 10 && w.Primary && !w.Guard) yield return new(48,EurekaAim.Self,true);
        if (!f.HasTarget) yield break;
        bool weave = abilities && f.InCombat && f.Weaves < 2 && f.GcdLeft >= .68f;
        if (abilities && f.InCombat)
        {
            if (w.Primary && l >= 15 && w.NeedProvoke) yield return new(7533,Ability:true);
            if (f.Interruptible && l >= 18) yield return new(7538,Ability:true);
            if (l >= 58 && f.PlayerHp < .58f) yield return new(3552,EurekaAim.Self,true);
            if (f.PlayerHp < .48f && l >= 30) yield return new(40,EurekaAim.Self,true);
            if (!w.Mitigating && (f.PlayerHp < .70f || f.UnderAttack && weave))
            {
                if (l >= 56) yield return new(l >= 82 ? 25751u : 3551u,EurekaAim.Self,true);
                if (l >= 38 && f.PlayerHp < .55f) yield return new(l >= 92 ? 36923u : 44u,EurekaAim.Self,true);
                if (l >= 8) yield return new(7531,EurekaAim.Self,true);
            }
        }
        if (!f.Boss || !w.Close)
        {
            if (l >= 15) yield return new(46);
            yield break;
        }
        bool spin = f.Dungeon is 1 or 2 && !(f.Dungeon == 2 && f.Floor == 30);
        if (weave)
        {
            if (l >= 6 && (l < 50 || w.Storm > 0) && !w.Release)
                yield return new(l >= 70 ? 7389u : 38u,EurekaAim.Self,true);
            if (l >= 50 && w.Beast <= 50 && !w.Chaos && !w.Release) yield return new(52,EurekaAim.Self,true);
            if (l >= 64) yield return new(7387,Ability:true);
            if (l >= 96 && w.Wrath) yield return new(36924,EurekaAim.Self,true);
            if (l >= 62 && !spin && !f.Moving) yield return new(7386,Ability:true);
        }
        if (l >= 100 && w.Ruination) yield return new(36925);
        if (l >= 90 && w.Rend && !spin && !f.Moving) yield return new(25753);
        if (l >= 80 && w.Chaos && w.Beast >= 50) yield return new(16465);
        if (l >= 35 && (w.Release || w.Beast >= 50 && (w.Storm > 0 || l < 50 || w.Beast >= 90)))
            yield return new(l >= 54 ? 3549u : 49u);
        if (l >= 26 && w.Combo == 37) yield return new(l >= 50 && w.Storm <= 13 ? 45u : 42u);
        if (l >= 4 && w.Combo == 31) yield return new(37);
        yield return new(31);
        if (l >= 15) yield return new(46);
    }
}
