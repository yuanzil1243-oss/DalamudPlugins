namespace DeepDungeon.Fsd.Core.EurekaOrthos;

public readonly record struct SummonerState(bool Pet, bool Demi, bool Flow, bool RuinReady,
    bool Titan, bool Garuda, bool Ifrit, int Charges, bool Fire, uint Astral, uint Trance, uint Enkindle,
    bool Flash, bool Instant, bool SafePet);

public sealed class Summoner : IEurekaJobRotation<SummonerState>
{
    public uint Job => 27;
    public bool Supports(int level) => level is >= 1 and <= 100;
    public static bool Splash(uint id) => id is 3582 or 7426 or 7429 or 16516 or 25835 or 25836 or 25837 or 25885 or 36991 or 36996 or 36998;
    public static bool PetSplash(uint id,int level) => id is 25838 or 25839 or 25840 ||
        id is 25805 or 25806 or 25807 && (level >= 50 || id == 25807);

    public IEnumerable<EurekaSpell> Choose(EurekaCombatFrame f, SummonerState s)
    {
        int l = f.Level;
        if (!Supports(l)) yield break;
        bool cast = !f.Moving || s.Instant;
        bool weave = !f.AbilitySealed && f.InCombat && f.Weaves < 2 && f.GcdLeft >= .68f;
        if (l >= 2 && !s.Pet && !s.Demi && cast && (!f.HasTarget || !f.InCombat))
            yield return new(25798,EurekaAim.Self);
        if (!f.HasTarget) yield break;
        if (weave)
        {
            if (l >= 2 && f.PlayerHp < .65f) yield return new(25799,EurekaAim.Self,true);
            if (l >= 14 && f.Mp < 6000) yield return new(7562,EurekaAim.Self,true);
            if (l >= 66 && (f.Boss || f.HpRatio > .65f)) yield return new(25801,EurekaAim.Self,true);
            if (f.Boss && s.Demi && (l >= 70 && s.Enkindle == 7429 || l >= 80 && s.Enkindle == 16516 || l >= 100 && s.Enkindle == 36998))
                yield return new(s.Enkindle,Ability:true);
            if (f.Boss && (l >= 60 && s.Astral == 3582 || l >= 86 && s.Astral == 25836 || l >= 100 && s.Astral == 36996))
                yield return new(s.Astral,Ability:true);
            if (l >= 80 && s.Astral == 25830 && f.PlayerHp < .9f) yield return new(25830,EurekaAim.Self,true);
            if (l >= 100 && f.PlayerHp < .8f) yield return new(36997,EurekaAim.Self,true);
            if (l >= 10)
                yield return new(s.Flow ? l >= 92 ? 36990u : 181u : 16508u,Ability:true);
            if (f.Boss && l >= 96 && s.Flash) yield return new(36991,Ability:true);
        }
        // Adjusted Ruin is the single-target instant during every demi phase.
        if (s.Demi) yield return new(163,InstantOnly:true);
        if (l >= 6 && !s.Demi && s.Pet)
        {
            if (l >= 70 && s.Trance == 7427 || l >= 80 && s.Trance == 25831 || l >= 100 && s.Trance == 36992) yield return new(s.Trance);
            else if (l < 70 && f.InCombat) yield return new(l >= 58 ? 3581u : 25800u,EurekaAim.Self);
        }
        if (l >= 6 && s.Charges > 0 && !s.Fire) yield return new(25883,InstantOnly:true);
        if (f.Boss && l >= 86 && !f.Moving && s.Astral is 25835 or 25885) yield return new(s.Astral);
        if (f.Boss && l >= 62 && s.RuinReady && (f.Moving || s.Fire || f.HpRatio < .20f)) yield return new(7426);
        if (s.Charges == 0 && !s.Demi)
        {
            if (l >= 15 && s.Titan && (s.SafePet || l < 50)) yield return new(25803);
            if (l >= 22 && s.Garuda && (s.SafePet || l < 45)) yield return new(25804);
            if (l >= 6 && s.Ifrit && (s.SafePet || l < 50)) yield return new(25802);
        }
        if (f.Boss && l >= 62 && s.RuinReady) yield return new(7426);
        if (cast && f.Boss && l >= 86 && s.Astral == 25837) yield return new(25837);
        if (l >= 6 && cast && s.Fire && s.Charges > 0) yield return new(25883);
        if (l >= 2 && !s.Pet && !s.Demi && cast && f.InCombat) yield return new(25798,EurekaAim.Self);
        if (cast) yield return new(163);
    }
}
