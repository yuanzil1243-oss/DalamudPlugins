namespace DeepDungeon.Fsd.Core.EurekaOrthos;

// Host-independent inputs. Job gauges live in the individual job adapters.
public readonly record struct EurekaCombatFrame(int Level, int Mp, int MaxMp, bool InCombat,
    bool Moving, bool AbilitySealed, bool Boss, bool HasTarget, float HpRatio,
    float DotSeconds, bool AllowArea, bool IdleRecovery, float GcdLeft, uint RecentGcd = 0, bool AwaitingFireProc = false,
    bool LastParadoxInIce = false, uint Dungeon = 3, int Weaves = 0, bool ShortGcd = false,
    bool Interruptible = false, float PlayerHp = 1, bool UnderAttack = false, bool AfterWildfire = false,
    int Floor = 0, float? TargetSeconds = null, bool HasEngagedFollowup = false,
    bool IncomingImpact = false, bool ThreatFromTarget = false);

public enum EurekaAim { Target, Self, Area }
public readonly record struct EurekaSpell(uint Id, EurekaAim Aim = EurekaAim.Target, bool Ability = false,
    bool InstantOnly = false);
public interface IEurekaJobRotation<TGauge>
{
    uint Job { get; }
    bool Supports(int level);
    IEnumerable<EurekaSpell> Choose(EurekaCombatFrame frame, TGauge gauge);
}

public sealed class EurekaRotationSession
{
    public long NextCheck, EmergencyUntil, FireShiftUntil;
    public int Floor;
    public readonly TargetLifetime Lifetime = new();
    public int Weaves { get; private set; }
    public long WildfireUntil { get; private set; }
    public long LastDiagnostic;
    public uint Pending { get; private set; }
    public uint PendingTarget { get; private set; }
    private bool pendingAbility, pendingIceParadox;
    public bool LastParadoxInIce { get; private set; }
    private uint lastGcd;
    public long LastGcdAt { get; private set; }
    public int LoggedMp = -1;
    public uint RecentGcd(long now) => now - LastGcdAt is >= 0 and <= 3000 ? lastGcd : 0;
    public long PullPendingUntil;
    public bool CanRecover(long now, bool combat, bool boss, bool targeting) =>
        !combat && !boss && !targeting && now >= PullPendingUntil;
    private long sent;
    private long areaAt;
    private ulong areaCenter;
    public ulong ExtraTarget { get; private set; }
    public ulong LastExtra;
    public long LastExtraAt;
    public int PackSize { get; private set; }

    public void ClearPack()
    {
        PackSize = 0;
        areaCenter = ExtraTarget = 0;
    }

    public void Reset(int floor)
    {
        Floor = floor;
        Lifetime.Reset();
        Weaves = 0;
        WildfireUntil = 0;
        PullPendingUntil = 0;
        Pending = 0;
        PendingTarget = 0;
        lastGcd = 0;
        LastParadoxInIce = pendingIceParadox = false;
        LastGcdAt = 0;
        LoggedMp = -1;
        FireShiftUntil = EmergencyUntil = NextCheck = LastExtraAt = 0;
        LastExtra = 0;
        LastDiagnostic = 0;
        ClearPack();
    }

    public void PublishPack(long now, ulong center, int engaged, int nearby, ulong extra)
    {
        ClearPack();
        // No proactive pulls. Any idle bystander also vetoes area damage.
        if (center == 0 || engaged != nearby || nearby is < 3 or > 4 || extra != 0) return;
        areaAt = now;
        areaCenter = center;
        PackSize = engaged;
    }

    public bool Fresh(long now, ulong center) =>
        center != 0 && center == areaCenter && now-areaAt is >= 0 and <= 180;

    public bool AllowArea(long now, ulong center, int verified, bool safe) =>
        safe && Fresh(now,center) && PackSize is 3 or 4 && PackSize == verified && ExtraTarget == 0;

    public void Sent(uint action, long now, bool ability = false, uint target = 0, bool iceParadox = false)
    {
        Weaves = ability ? Weaves + 1 : 0;
        if (action == 2878) WildfireUntil = now + 1800;
        if (action == 17209 || !ability) WildfireUntil = 0;
        Pending = action;
        PendingTarget = target;
        pendingAbility = ability;
        pendingIceParadox = iceParadox;
        sent = now;
        NextCheck = now+100;
    }

    public bool ObserveResult(uint action, long now, bool confirmed)
    {
        if (Pending == 0 || Pending != action) return false;
        if (!pendingAbility)
        {
            lastGcd = confirmed ? action : 0;
            LastParadoxInIce = confirmed && pendingIceParadox;
            LastGcdAt = now;
            LoggedMp = -1;
        }
        Pending = 0;
        PendingTarget = 0;
        return true;
    }

    public bool Waiting(long now, bool castingOrQueued)
    {
        if (castingOrQueued) return true;
        if (Pending == 0) return false;
        // Failed/cancelled requests must not poison the next decision. Never
        // infer gauge changes from acceptance, re-read live resources instead.
        if (now-sent < 750) return true;
        Pending = 0;
        PendingTarget = 0;
        return false;
    }
}
