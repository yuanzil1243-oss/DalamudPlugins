namespace DeepDungeon.Fsd.Core;

// Stable seats are derived from content IDs. Never include jobs or sync levels in the roster key.
public readonly record struct PartyRoles(int Tank, int Caller, int Warriors, int RangedReady)
{
    public static bool ExtraJob(uint job) => job is 21 or 25 or 27;

    public static PartyRoles Resolve(PartyPolicy policy, int alive, int warriors, int stanceReady, int rangedReady)
    {
        int active = policy.Participants & alive;
        int caller = PartyCooperation.Caller(policy, alive);
        int tank = PartyCooperation.First(active & warriors & stanceReady);
        // Without Tomahawk the caller must not strand all followers behind a scout.
        if (caller >= 0 && (warriors & ~rangedReady & (1 << caller)) != 0 && (active & ~warriors) != 0)
            caller = PartyCooperation.First(active & ~warriors);
        return new(tank, caller, active & warriors, rangedReady & warriors & active);
    }

    public int Opener => Tank >= 0 ? Tank : Caller;
    public bool Scout(int seat, bool focused) => (Warriors & (1 << seat)) != 0 &&
        (!focused || (RangedReady & (1 << seat)) == 0);
    public bool Orbit(int seat) => Tank < 0 || Tank == seat;
}

// The readiness barrier remains independent from observed combat. Once released,
// random-target casts or an add switching target cannot close the opener again.
public sealed class PartyPullGate
{
    private long? engagedAt, lockedAt;
    private int opener = -1;
    public bool Released { get; private set; }
    public void Reset()
    {
        ResetCombat();
        opener = -1;
    }

    public bool Wait(int seat, int lead, bool engaged, bool targetingLead, long now)
    {
        if (lead != opener)
        {
            Reset();
            opener = lead;
        }
        if (!engaged) ResetCombat();
        else if (!Released)
        {
            engagedAt ??= now;
            lockedAt = targetingLead ? lockedAt ?? now : null;
            Released = now - lockedAt >= 800 || now - engagedAt >= 4000;
        }
        return lead >= 0 && lead != seat && !Released;
    }

    private void ResetCombat()
    {
        engagedAt = lockedAt = null;
        Released = false;
    }
}
