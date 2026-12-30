namespace DeepDungeon.Fsd.Core.EurekaOrthos;

public readonly record struct BlackMageResources(int Fire, int Ice, int Hearts, int Polyglot,
    bool Paradox, bool Firestarter, bool Thunderhead, bool Instant, int Souls = 0);

public sealed class EurekaBlackMage : IEurekaJobRotation<BlackMageResources>
{
    public uint Job => 25;
    public bool Supports(int level) => level is >= 1 and <= 100;

    public const uint Manaward = 157, Addle = 7560;
    public const uint LeyLines = 3573, Transpose = 149, Manafont = 158, Swiftcast = 7561, Triplecast = 7421;
    private const uint Fire3 = 152, Blizzard3 = 154, Blizzard4 = 3576, Fire4 = 3577, Despair = 16505,
        Thunder3 = 153, Thunder4 = 7420, Xenoglossy = 16507, Foul = 7422, UmbralSoul = 16506,
        Paradox = 25797, Amplifier = 25796, Freeze = 159, Flare = 162;

    private static IEnumerable<EurekaSpell> Synced(EurekaCombatFrame f, BlackMageResources g)
    {
        int l = f.Level;
        bool abilities = !f.AbilitySealed;
        if (!f.HasTarget)
        {
            if (!f.InCombat && f.IdleRecovery && !f.Boss)
            {
                if (l >= 4 && abilities && g.Fire > 0) yield return new(Transpose,EurekaAim.Self,true);
                if (l >= 35 && g.Ice > 0 && (g.Ice < 3 || f.Mp < f.MaxMp || l >= 58 && g.Hearts < 3))
                    yield return new(UmbralSoul,EurekaAim.Self);
            }
            yield break;
        }
        if (abilities && f.InCombat && f.GcdLeft >= .75f && f.Weaves < 2)
        {
            if (l >= 30 && (f.IncomingImpact || f.PlayerHp < .65f)) yield return new(Manaward,EurekaAim.Self,true);
            if (l >= 8 && f.ThreatFromTarget) yield return new(Addle,Ability:true);
            if (l >= 52 && f.Boss && !f.Moving) yield return new(LeyLines,EurekaAim.Self,true);
        }
        if (l >= 6 && g.Thunderhead && f.DotSeconds <= 3 && f.RecentGcd is not (144 or 153) &&
            (f.Boss || f.TargetSeconds >= 9 || f.TargetSeconds == null && f.HpRatio >= .90f))
            yield return new(l >= 45 ? Thunder3 : 144u,InstantOnly:true);
        if (l >= 35 && g.Firestarter && (g.Ice == 0 || f.Mp >= f.MaxMp * .8f))
            yield return new(Fire3,InstantOnly:true);
        if (l >= 80 && g.Polyglot > 0) yield return new(Xenoglossy);
        if (l >= 70 && l < 80 && f.Boss && g.Polyglot > 0 && (!f.Moving || g.Instant)) yield return new(Foul);
        if (f.Moving && !g.Instant)
        {
            if (abilities && l >= 66) yield return new(Triplecast,EurekaAim.Self,true);
            if (abilities && l >= 18) yield return new(Swiftcast,EurekaAim.Self,true);
            if (l >= 15 && f.Mp >= 2400) yield return new(156);
            if (abilities && g.Fire > 0 && l >= 4 && f.Mp < 1600) yield return new(Transpose,EurekaAim.Self,true);
            yield break;
        }
        if (l == 1) { yield return new(142); yield break; }
        if (g.Fire > 0)
        {
            int cost = g.Hearts > 0 ? 800 : 1600;
            if (f.Mp >= cost + (l >= 72 ? 800 : 0))
            {
                yield return new(l >= 60 ? Fire4 : 141u);
                yield break;
            }
            if (l >= 72 && f.Mp >= 800)
            {
                yield return new(Despair);
                yield break;
            }
            if (abilities && l >= 30 && f.Mp < cost) yield return new(Manafont,EurekaAim.Self,true);
            if (l >= 35) yield return new(Blizzard3);
            if (abilities && l >= 4 && (l < 35 || g.Fire < 3)) yield return new(Transpose,EurekaAim.Self,true);
            yield return new(142);
        }
        else if (g.Ice > 0)
        {
            if (l >= 58 && g.Hearts < 3 && f.RecentGcd != Blizzard4) yield return new(Blizzard4);
            if (f.Mp < f.MaxMp * .80f && f.RecentGcd != Blizzard4)
            {
                if (l >= 35 && g.Instant) yield return new(Blizzard3);
                yield return new(142);
            }
            if (l >= 35) yield return new(Fire3);
            if (l < 35 && abilities && l >= 4 && f.Mp >= f.MaxMp * .8f) yield return new(Transpose,EurekaAim.Self,true);
            yield return new(141);
            yield return new(142);
        }
        else
        {
            if (f.Mp >= 4000) yield return new(l >= 35 ? Fire3 : 141u);
            if (l >= 35) yield return new(Blizzard3);
            yield return new(142);
        }
    }

    public IEnumerable<EurekaSpell> Choose(EurekaCombatFrame f, BlackMageResources g)
    {
        if (!Supports(f.Level) || f.MaxMp <= 0) yield break;
        if (f.Level < 81)
        {
            foreach (var action in Synced(f,g)) yield return action;
            yield break;
        }
        bool paradox = f.Level >= 90 && g.Paradox;
        bool area = f.AllowArea && !f.Boss && f.InCombat;
        bool justUsedFireParadox = f.RecentGcd == Paradox && !f.LastParadoxInIce;
        bool finishingShift = f.Level >= 90 && f.HasTarget && !area && g.Fire is 1 or 2 &&
            (g.Firestarter || paradox || justUsedFireParadox || f.AwaitingFireProc);
        // Out-of-combat preparation is self-only. A corpse or a preselected next
        // target must not suppress it. Unavailable abilities fall through to the pull.
        if (!f.HasTarget && !f.InCombat && !f.Boss && f.IdleRecovery)
        {
            if (g.Fire > 0 && !finishingShift && !f.AbilitySealed) yield return new(Transpose,EurekaAim.Self,true);
            if (g.Ice > 0 && (g.Ice < 3 || g.Hearts < 3 || f.Mp < f.MaxMp))
                yield return new(UmbralSoul,EurekaAim.Self);
        }
        if (!f.HasTarget) yield break;

        bool canWeave = f.InCombat && !f.AbilitySealed;
        if (canWeave && f.GcdLeft >= .75f)
        {
            if (f.Dungeon is 3 or 4 && f.Weaves < (f.ShortGcd ? 1 : 2))
            {
                // Ignore a dying mob's cast, but still protect low HP and impacts from other sources.
                bool dying = !f.Boss && (f.TargetSeconds is float seconds ? seconds < 4 : f.HpRatio < .15f);
                bool protect = f.IncomingImpact || f.ThreatFromTarget && !dying;
                if (protect || f.UnderAttack && f.PlayerHp < .65f)
                    yield return new(Manaward,EurekaAim.Self,true);
                if (f.ThreatFromTarget && !dying)
                    yield return new(Addle,Ability:true);
            }
            if (f.Boss && !f.Moving && f.Level >= 91)
                yield return new(LeyLines,EurekaAim.Self,true);
        }
        bool dot = g.Thunderhead && (f.Boss || f.HpRatio >= .8f) && f.DotSeconds <= 3;
        bool instantNeeded = f.Moving && !g.Instant;
        var poly = area ? new EurekaSpell(Foul,EurekaAim.Area) : new EurekaSpell(Xenoglossy);
        // UI3 -> AF1 -> (Paradox if needed) -> instant Fire III. Do not expose a
        // hardcast alternative to the adapter while the ability or GCD is locked.
        if (finishingShift)
        {
            if (g.Firestarter) yield return new(Fire3, InstantOnly:true);
            else if (!justUsedFireParadox && paradox && f.Mp >= 1600)
                yield return new(Paradox, InstantOnly:true);
            if (g.Firestarter || justUsedFireParadox || f.AwaitingFireProc || paradox && f.Mp >= 1600)
                yield break;
        }
        // Refresh on entering ice, before the dedicated B4 / Paradox branches.
        // A missing or unusable Thunder must leave the normal ice sequence available.
        uint thunder = f.Level >= 92 ? 36986u : Thunder3;
        bool iceDot = dot && !area && g.Ice == 3 && f.Level >= 90;
        if (iceDot && f.RecentGcd is not (Thunder3 or 36986)) yield return new(thunder, InstantOnly:true);
        if (!area && f.Level >= 90 && g.Ice == 3 && g.Hearts >= 3)
        {
            // Only offer the ice GCD. A second candidate would let the dispatcher
            // weave Transpose while Paradox is still waiting for the GCD.
            bool spent = f.RecentGcd == Paradox && f.LastParadoxInIce;
            if (paradox && !spent)
            {
                yield return new(Paradox, InstantOnly:true);
                yield break;
            }
            if (!f.AbilitySealed)
            {
                yield return new(Transpose,EurekaAim.Self,true);
                yield break;
            }
            if (spent)
            {
                yield return new(Fire3);
                yield break;
            }
        }
        if (!area && f.Level >= 90 && g.Ice == 3 && !f.AbilitySealed)
        {
            // Do not exchange UI3 before the confirmed Blizzard IV grants its hearts.
            if (f.RecentGcd == Blizzard4) yield break;
            // Finish Blizzard IV before spending ice Paradox.
            if (instantNeeded && g.Polyglot > 0) yield return poly;
            if (instantNeeded && canWeave) yield return new(Swiftcast,EurekaAim.Self,true);
            yield return new(Blizzard4);
            yield break;
        }

        if (canWeave && f.Boss && !f.Moving && f.GcdLeft >= .75f && f.Level <= 90)
            yield return new(LeyLines,EurekaAim.Self,true);
        // Full soul survives Despair. Never shift before spending it.
        if (f.Level == 100 && g.Fire > 0 && g.Souls >= 6)
        {
            if (paradox && f.Mp >= 2400) yield return new(Paradox);
            if (instantNeeded && f.Mp >= 800) yield return new(Despair);
            if (instantNeeded && canWeave)
            {
                yield return new(Swiftcast,EurekaAim.Self,true);
                yield return new(Triplecast,EurekaAim.Self,true);
            }
            yield return new(36989);
            if (instantNeeded && g.Polyglot > 0) yield return poly;
            if (instantNeeded && dot) yield return new(thunder);
            yield break;
        }
        if (canWeave && g.Fire > 0 && f.Mp < 800)
            yield return new(Manafont,EurekaAim.Self,true);
        // Keep Astral Fire while waiting for the GCD. The host skips GCD candidates
        // during recast, never Transpose out of fire in combat.
        if (!area && g.Fire > 0 && f.Mp < 800 && !instantNeeded)
        {
            yield return new(Blizzard3);
            yield break;
        }
        // A new pull can interrupt out-of-combat recovery right after Transpose.
        if (g.Ice is 1 or 2)
        {
            if (g.Instant) yield return new(Blizzard3, InstantOnly:true);
            if (!f.InCombat && f.Mp >= 800) yield return new(Blizzard3);
            else yield return new(UmbralSoul,EurekaAim.Self);
            yield break;
        }
        if (canWeave && f.Level >= 86 && g.Polyglot < (f.Level >= 98 ? 3 : 2) && g.Fire+g.Ice > 0 && f.GcdLeft >= .75f)
            yield return new(Amplifier,EurekaAim.Self,true);
        if (dot && !iceDot) yield return area ? new(f.Level >= 92 ? 36987u : Thunder4,EurekaAim.Area) : new(thunder);
        if (g.Polyglot >= (f.Level >= 91 ? 1 : 2) || g.Polyglot > 0 && (instantNeeded || f.HpRatio < .16f))
            yield return poly;
        if (instantNeeded)
        {
            if (paradox && (g.Ice > 0 || g.Fire > 0 && f.Mp >= 2400)) yield return new(Paradox);
            if (g.Firestarter && g.Fire > 0 && f.Level < 90) yield return new(Fire3, InstantOnly:true);
            if (canWeave)
            {
                yield return new(Swiftcast,EurekaAim.Self,true);
                yield return new(Triplecast,EurekaAim.Self,true);
            }
            // Natural instants (including adjusted ice/fire transitions) still
            // pass through the host's final cast-time check while moving.
        }

        if (area)
        {
            var ice2 = new EurekaSpell(f.Level >= 82 ? 25795u : 25793u,EurekaAim.Area);
            var fire2 = new EurekaSpell(f.Level >= 82 ? 25794u : 147u,EurekaAim.Area);
            if (g.Fire > 0)
            {
                if (f.Mp >= 800) yield return new(Flare,EurekaAim.Area);
                yield return ice2;
            }
            else if (g.Ice > 0)
            {
                if (g.Hearts < 3 || f.Mp < f.MaxMp) yield return new(Freeze,EurekaAim.Area);
                yield return fire2;
            }
            else yield return ice2;
        }

        if (g.Fire > 0)
        {
            // Reserve Paradox for motion or the last guaranteed window before Despair.
            if (paradox && f.Mp >= 2400 && (f.Level >= 91 || f.Mp < 4000)) yield return new(Paradox);
            if (g.Firestarter && f.Level < 90) yield return new(Fire3, InstantOnly:true);
            // Recompute from actual MP after every receipt, including Manafont.
            int fireCost = g.Hearts > 0 ? 800 : 1600;
            if (f.Mp >= fireCost + 800) yield return new(Fire4);
            if (f.Mp >= 800) yield return new(Despair);
            yield return new(Blizzard3);
        }
        else if (g.Ice > 0)
        {
            // A confirmed hit can precede the local MP and heart updates.
            bool justUsedIce4 = f.RecentGcd == Blizzard4;
            if (g.Hearts < 3 && !justUsedIce4) yield return new(Blizzard4);
            if (g.Firestarter && f.Level >= 90) yield return new(Fire3, InstantOnly:true);
            if (paradox) yield return new(Paradox);
            // Below 90 the first Blizzard IV fills the hearts. Do not spend another
            // GCD in ice just to reach full MP.
            if (f.Level >= 90 && !justUsedIce4 && f.Mp < f.MaxMp && g.Hearts >= 3) yield return new(Blizzard4);
            yield return new(Fire3);
        }
        else
        {
            yield return new(Blizzard3);
            if (f.Mp < 800) yield return new(142);
            yield return new(Fire3);
        }
        if (g.Polyglot > 0) yield return poly;

    }
}
