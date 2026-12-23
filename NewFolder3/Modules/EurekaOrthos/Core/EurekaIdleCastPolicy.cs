namespace DeepDungeon.Fsd.Core.EurekaOrthos;

public readonly record struct EurekaIdleCast(uint HazardAction, float Radius, float FollowupDelay = 0);

/// <summary>Ordinary enemies with documented out-of-combat casts.</summary>
public static class EurekaIdleCastPolicy
{
    public static bool SupportsFloor(uint dungeon, uint territory, int floor) =>
        EurekaFloorPolicy.Matches(dungeon, territory, floor) &&
        (territory == 1106 && floor is >= 71 and <= 79 || territory == 1108 && floor is >= 93 and <= 98);

    public static bool MatchesMonster(uint territory, uint baseId, uint nameId) =>
        (territory, nameId) is (1108, 12227 or 12230) ||
        (territory, baseId, nameId) is (1106u, 15954u, 12203u);

    public static EurekaIdleCast? Recognize(uint territory, uint baseId, uint nameId, uint action, float hitboxRadius)
    {
        if (!MatchesMonster(territory, baseId, nameId)) return null;
        return (nameId, action) switch
        {
            (12203, 33195) => new(32680, 50 + hitboxRadius, 2),
            (12203, 32680) => new(32680, 50 + hitboxRadius),
            (12227, 32931) => new(32931, 30),
            (12230, 32937) => new(32937, 30),
            _ => null,
        };
    }

    public static bool NeedsEmergencyPull(uint dungeon, uint territory, int floor, uint baseId, uint nameId,
        bool targetInCombat, uint action, float remainingCast, float distance, float hitboxRadius, float speed, bool overlappingRoars = false)
    {
        if (!SupportsFloor(dungeon, territory, floor) || targetInCombat ||
            (nameId == 12227 && floor < 95) || (nameId == 12230 && floor > 95) ||
            !float.IsFinite(remainingCast) || remainingCast <= 0 || !float.IsFinite(distance) || distance < 0 ||
            !float.IsFinite(speed) || speed <= 0 || !float.IsFinite(hitboxRadius) || hitboxRadius < 0 ||
            Recognize(territory, baseId, nameId, action, hitboxRadius) is not { } cast) return false;
        bool fitterInRange = action == 32931 && distance <= 25;
        float escapeDistance = cast.Radius + (fitterInRange ? 1.6f : .75f) - distance;
        // At a dead end the straight-line escape estimate is optimistic. While two
        // roars overlap, allow the existing ready, in-range pull without waiting for the last tick.
        return escapeDistance > 0 && (overlappingRoars && action == 32937 ||
            escapeDistance / speed + (fitterInRange ? .85f : .5f) >= remainingCast + cast.FollowupDelay);
    }
}
