namespace DeepDungeon.Fsd.Core;

/// <summary>Local inventory only. Never spend a second portion while awaiting the first.</summary>
public sealed class DungeonFoodPolicy
{
    public const uint WellFed = 48;
    public static bool IsMeal(uint category, uint status, int duration) =>
        category is 45 or 46 && status == WellFed && duration > 0;

    public static bool Allowed(uint dungeon, int floor, bool boss, bool passageOpen, bool foughtBoss,
        bool itemBan, bool occupied, bool danger) =>
        dungeon is >= 1 and <= 4 && floor > 0 && floor < (dungeon == 1 ? 200 : 100) &&
        !(boss && (passageOpen || foughtBoss)) && !itemBan && !occupied && !danger;

    public static bool Due(float remaining, bool boss) =>
        float.IsFinite(remaining) && remaining >= 0 && remaining < (boss ? 600 : 300);

    public static bool? ChooseQuality(int normal, int high) =>
        high > 0 ? true : normal > 0 ? false : null;

    private long sentAt;
    private int beforeCount;
    private float beforeDuration;
    private bool pending;
    public long RetryAt { get; private set; }
    public bool WaitingForBoss(long now) => pending && now - sentAt < 2500;

    public void Sent(long now, int count, float seconds)
    {
        pending = true;
        sentAt = now;
        beforeCount = count;
        beforeDuration = seconds;
        RetryAt = now + 6000;
    }

    public enum Receipt { None, Waiting, Confirmed, Consumed, TimedOut }

    public Receipt Observe(long now, int count, float seconds)
    {
        if (!pending) return Receipt.None;
        if (seconds > beforeDuration + 1)
        {
            pending = false;
            return Receipt.Confirmed;
        }
        if (count < beforeCount)
        {
            // Inventory can update before the buff. Do not immediately consume an NQ fallback.
            RetryAt = now + 30000;
            pending = false;
            return Receipt.Consumed;
        }
        if (now < RetryAt) return Receipt.Waiting;
        pending = false;
        RetryAt = now + 5000;
        return Receipt.TimedOut;
    }
}
