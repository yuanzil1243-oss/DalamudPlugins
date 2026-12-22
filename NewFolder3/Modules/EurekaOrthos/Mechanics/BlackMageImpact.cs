using System.Numerics;

namespace MasterPlayer.MechanicRuntime;

// Read-only mitigation hint. Never changes movement, targeting or the escape plan.
public static class BlackMageImpact
{
    public static (bool Other, bool Target) Read(EncounterPlanningSnapshot? snapshot, uint territory,
        Vector3 player, uint maxHp, ulong target, DateTime now)
    {
        if (snapshot == null || snapshot.Territory != territory ||
            (now - snapshot.CapturedAt).TotalMilliseconds is < 0 or > 500) return default;
        bool other = false, current = false;
        foreach (var h in snapshot.Hazards)
        {
            if (h.Kind != EncounterHazardKind.Impact || h.Predicted ||
                (h.Activation - now).TotalSeconds is < .25 or > 3 ||
                h.Shape.Distance(new(player.X,player.Z)) > 0) continue;
            // Without a damage estimate, a confirmed impact covering our position
            // is the fallback signal. Known small hits do not spend cooldowns.
            if (h.EstimatedDamage is > 0 and var damage && damage < maxHp * .25f) continue;
            if (h.SourceId != 0 && h.SourceId == target) current = true;
            else other = true;
        }
        return (other, current);
    }
}
