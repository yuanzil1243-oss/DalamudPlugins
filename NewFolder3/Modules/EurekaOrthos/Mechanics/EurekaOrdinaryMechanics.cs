using System.Numerics;
using DeepDungeon.MechanicGeometry;
using DeepDungeon.Fsd.Core.EurekaOrthos;

namespace MasterPlayer.MechanicRuntime;

// Retain the cast axis for flank selection. The incident at 8.95m was inside the actual hit.
public sealed class EurekaSweep(WPos origin, Angle facing, float radius = 12) : ShapeDistance
{
    private readonly SDCone cone = new(origin, radius, facing, 60.Degrees());
    public Vector2 Center => new(origin.X, origin.Z);
    public Vector2 Forward { get; } = new(facing.ToDirection().X, facing.ToDirection().Z);
    public override float Distance(in WPos p) => cone.Distance(p);
}

/// <summary>Orthos ordinary-floor overrides and event-confirmed follow-up windows.</summary>
public sealed class EurekaOrdinaryMechanics
{
    private const uint GelatoExplosion = 32452;
    private const float GelatoExplosionRadius = 60;
    private const uint HundredEyedWash = 32732;
    // Client radius 40m, with the existing 0.75m safety buffer.
    private const float HundredEyedWashRadius = 40.75f;
    private sealed record Followup(uint Action, AOEShape Shape, DateTime At, DateTime Expires, bool OutOfCombat = false,
        WPos? LockedOrigin = null);
    private readonly Dictionary<ulong, Followup> pending = [];

    // A sampled cast can vanish a few frames before the damage event. Do
    // not hand back the pursuit goal during that gap.
    private readonly Dictionary<ulong, EncounterHazard> resolving = [];

    private bool BindFinalSet(EncounterContext context, EncounterCast cast, MechanicActorSnapshot actor)
    {
        if (context.Frame is not { Territory: 1108, ContentFinderConditionId: 906 }) return false;
        // Ground targets have their own locked coordinates even when TargetId
        // is zero. Self casts use the monster, never the player's location.
        if (cast.Action == 32928)
        {
            // The single-player target can have only one current lock point.
            // Some ground casts arrive on a separate helper actor.
            foreach (var prior in pending.Where(p => p.Value.Action == 32928).Select(p => p.Key).ToArray())
                pending.Remove(prior);
        }
        ShapeDistance? danger = (actor.NameID, cast.Action) switch
        {
            (12224, 32877) => new SDCircle(cast.Origin, 10),
            (12227, 32895) => new SDCircle(cast.Location, 25),
            (12232, 32899) => new SDCircle(cast.Location, 6),
            (12235, 32928) => new SDCircle(cast.Location, 5),
            (12230, 32888) => new SDCircle(cast.Location, 10),
            (12233, 32909) => new SDCircle(cast.Origin, 9),
            (12234, 32922) => new SDCircle(cast.Origin, 12),
            (12223, 32873) => new AOEShapeRect(40, 2.5f).Distance(cast.Origin, cast.Rotation),
            (12232, 32900) => new AOEShapeRect(40, 2).Distance(cast.Origin, cast.Rotation),
            (12229, 32884) => new AOEShapeCone(50, 60.Degrees()).Distance(cast.Origin, cast.Rotation),
            (12231, 33200) => new AOEShapeCone(40, 90.Degrees()).Distance(cast.Origin, cast.Rotation),
            (12234, 32921) => new AOEShapeCone(35, 30.Degrees()).Distance(cast.Origin, cast.Rotation),
            (12228, 32913) => new AOEShapeCone(40, 30.Degrees()).Distance(cast.Origin, cast.Rotation),
            _ => null
        };
        if (danger == null) return false;
        cast.BindImpact(danger);
        if (pending.TryGetValue(cast.Caster, out var forecast) && forecast.Action == cast.Action)
            pending.Remove(cast.Caster);
        resolving[cast.Caster] = cast.Impact!.Value with { ExpiresAt = cast.Finish.AddMilliseconds(250) };
        return true;
    }

    internal static bool Supports(EncounterContext context) => context.Frame is
        { Territory: >= 1099 and <= 1108, ContentFinderConditionId: >= 897 and <= 906 } frame &&
        frame.Territory - 1099 == frame.ContentFinderConditionId - 897 && !context.HasEurekaBossModule;

    private static EurekaIdleCast? IdleCast(EncounterContext context, MechanicActorSnapshot actor, uint action) =>
        EurekaIdleCastPolicy.Recognize(context.Frame.Territory, actor.OID, actor.NameID, action, actor.HitboxRadius);
    public static float? CoverRange(uint action) => action switch
    {
        32410 or 33194 or 32785 => 40, GelatoExplosion => GelatoExplosionRadius, 32467 or 32470 or 32878 => 30,
        33043 or 32500 => 50, 32680 => 52, 32424 or 32461 => 25, 32637 => 6, _ => null
    };

    internal static TimeSpan DroneDeathGrace(EncounterContext context, MechanicActorSnapshot actor, uint action) =>
        context.Frame is { Territory: 1108, ContentFinderConditionId: 906 } &&
        actor is { ObjectKind: 2, SubKind: 5 or 11, NameID: 12223 } && action == 32874
            ? TimeSpan.FromMilliseconds(800) : default;

    internal bool Start(EncounterContext context, in EncounterCast cast, MechanicActorSnapshot actor)
    {
        if (!Supports(context)) return false;
        // U61: lethal at 10.99 m despite the client row listing 10 m.
        if (cast.Action == 32971 && context.Frame is { Territory: 1105, ContentFinderConditionId: 903 } ||
            cast.Action == 32656 && context.Frame is { Territory: 1106, ContentFinderConditionId: 904 })
        {
            cast.BindImpact(new SDCircle(cast.Origin, cast.Action == 32656 ? 9 : 13));
            resolving[cast.Caster] = cast.Impact!.Value with { ExpiresAt = cast.Finish.AddMilliseconds(250) };
            return true;
        }
        if (cast.Action == 32893 && context.Frame is { Territory: 1108, ContentFinderConditionId: 906 })
        {
            cast.BindImpact(new EurekaSweep(cast.Origin, cast.Rotation));
            resolving[cast.Caster] = cast.Impact!.Value with { ExpiresAt = cast.Finish.AddMilliseconds(250) };
            return true;
        }
        if (BindFinalSet(context, cast, actor)) return true;
        if (cast.Action == HundredEyedWash && IsHundredEyedDemon(context, actor))
        {
            // Wash itself is evidence of combat. Cast start can arrive before
            // the actor's InCombat flag in the same observation stream.
            cast.BindImpact(new SDCircle(cast.Origin, HundredEyedWashRadius));
            return true;
        }
        if (IdleCast(context, actor, cast.Action) is { } idle)
        {
            pending.Remove(cast.Caster);
            if (!actor.InCombat || cast.Action == 32680 && actor.Cast?.ActionId == 32680)
            {
                if (idle.FollowupDelay > 0)
                    ForecastIdleCast(cast.Caster, idle, cast.Finish);
                else cast.BindImpact(new SDCircle(cast.Origin, idle.Radius));
            }
            return true;
        }
        switch (cast.Action)
        {
            case 33191:
                pending[cast.Caster] = new(33192, new AOEShapeCircle(6),
                    cast.Finish.AddSeconds(1), cast.Finish.AddSeconds(3));
                break;
            case 33193:
                pending[cast.Caster] = new(32654, new AOEShapeCone(6, 60.Degrees()),
                    cast.Finish.AddMilliseconds(500), cast.Finish.AddSeconds(4));
                if (context.Frame is { Territory: 1106, ContentFinderConditionId: 904 })
                {
                    cast.BindImpact(new EurekaSweep(cast.Origin, cast.Rotation, 9));
                    return true;
                }
                break;
            case 32491:
            case 32492:
                pending[cast.Caster] = new(cast.Action == 32491 ? 32494u : 32493u,
                    new AOEShapeCone(12, 90.Degrees(), cast.Action == 32491 ? 180.Degrees() : default),
                    cast.Finish.AddMilliseconds(500), cast.Finish.AddSeconds(4));
                // The back cast uses the same forward-facing actor rotation.
                cast.BindImpact(new AOEShapeCone(12, 90.Degrees(), cast.Action == 32492 ? 180.Degrees() : default)
                    .Distance(cast.Origin, cast.Rotation));
                return true;
            case 32477:
                pending[cast.Caster] = new(32478, new AOEShapeCircle(8),
                    cast.Finish.AddSeconds(2.5), cast.Finish.AddSeconds(5));
                break;
        }
        AOEShape? shape = cast.Action switch
        {
            32444 or 32910 => new AOEShapeDonut(8, 30),
            32979 => new AOEShapeDonut(8, 44),
            33186 => new AOEShapeDonut(8, 60),
            32775 => new AOEShapeDonut(7, 30),
            32876 => new AOEShapeDonut(8, 40),
            // Client omen angles, including the unmarked post-buff Dreadnaught sweep.

            32880 => new AOEShapeCone(20, 135.Degrees()),
            32923 => new AOEShapeCone(30, 60.Degrees()),
            32776 => new AOEShapeCone(30, 105.Degrees(), 75.Degrees()),
            32777 => new AOEShapeCone(30, 105.Degrees(), (-75).Degrees()),
            32647 => new AOEShapeCone(25, 30.Degrees(), 180.Degrees()),
            32908 => new AOEShapeCone(7, 45.Degrees(), 180.Degrees()),
            32906 => new AOEShapeCone(30, 60.Degrees(), (-30).Degrees()),
            32907 => new AOEShapeCone(30, 60.Degrees(), 30.Degrees()),
            32473 => new AOEShapeCone(7, 45.Degrees()),
            32749 => new AOEShapeCone(6, 45.Degrees()),
            32500 => new AOEShapeCircle(50),
            _ => null
        };
        // Ordinary monsters can have avoidable room-wide circles without an omen.
        // Scope is limited to Orthos ordinary floors, preserving the shared raidwide filter.
        var row = MechanicRuntimeEnvironment.GameData.GetExcelSheet<Lumina.Excel.Sheets.Action>()?.GetRowOrDefault(cast.Action);
        if (shape == null && row is { CastType: 2 or 5, EffectRange: >= 30 } data && data.VFX.RowId != 25)
            shape = new AOEShapeCircle(data.EffectRange + (data.CastType == 5 ? actor.HitboxRadius : 0));
        if (shape == null) return false;
        var origin = cast.Spell.TargetId == cast.Caster || cast.Spell.TargetId == 0 ? cast.Origin : cast.Location;
        var facing = cast.Action is 32776 or 32777 or 32647 or 32906 or 32907 or 32908
            ? actor.Rotation.Radians() : cast.Rotation;
        cast.BindImpact(shape.Distance(origin, facing));
        return true;
    }

    internal void Observe(EncounterContext context, MechanicFeedEvent signal, DateTime time)
    {
        if (!Supports(context)) { pending.Clear(); resolving.Clear(); return; }
        switch (signal)
        {
            case EncounterActorRemoved removed:
                pending.Remove(removed.ActorId);
                resolving.Remove(removed.ActorId);
                break;
            case EncounterCastCancelled cancel:
                if (resolving.TryGetValue(cancel.ActorId, out var prior) && prior.ActionId == cancel.ActionId &&
                    (time < prior.Activation.AddMilliseconds(-400) || context.Frame.Events.Any(e => ReferenceEquals(e, cancel))))
                    resolving.Remove(cancel.ActorId);
                // A normal cast/effect handover can synthesize a cancel near the finish.
                if (context.Frame.Events.Any(e => ReferenceEquals(e, cancel)))
                    pending.Remove(cancel.ActorId);
                break;
            case MechanicEventActionEffect { ActionType: 1 } effect:
                if (resolving.TryGetValue(effect.CasterId, out var resolved) && resolved.ActionId == effect.ActionId)
                    resolving.Remove(effect.CasterId);
                if (pending.TryGetValue(effect.CasterId, out var next) && next.Action == effect.ActionId)
                    pending[effect.CasterId] = next with { Expires = time.AddMilliseconds(200) };
                if (context.Actor(effect.CasterId) is not { IsDead: false } actor) break;
                if (!actor.InCombat && IdleCast(context, actor, effect.ActionId) is { FollowupDelay: > 0 } idle)
                    ForecastIdleCast(effect.CasterId, idle, time);
                // Brainjack is a targeted debuff, not a ground marker. Predict
                // the ensuing 5m bomb at the player's observed position only
                // until the actual ground-targeted cast supplies its centre.
                if (context.Frame.Territory == 1108 && actor.NameID == 12235 && effect.ActionId == 32925 &&
                    context.Player is { } player && (effect.MainTargetId == player.EntityId ||
                        effect.Targets.Any(t => t.Id == player.EntityId)) &&
                    !context.Frame.Actors.Any(a => a.Cast?.ActionId == 32928) &&
                    !context.Frame.Events.OfType<EncounterCastStarted>().Any(s => s.Cast.ActionId == 32928) &&
                    !resolving.Values.Any(h => h.ActionId == 32928))
                {
                    var lockPoint = effect.LocalPosition is { } feet ? new WPos(feet.X, feet.Y) : EncounterChaseSequence.Position(player);
                    pending[effect.CasterId] = new(32928, new AOEShapeCircle(5), time.AddSeconds(5),
                        time.AddSeconds(5.5), LockedOrigin: lockPoint);
                }
                if (effect.ActionId == 32915)
                    pending[effect.CasterId] = new(32913, new AOEShapeCone(40, 30.Degrees()),
                        time.AddSeconds(3), time.AddSeconds(6));
                if (effect.ActionId == 33191)
                    pending[effect.CasterId] = new(33192, new AOEShapeCircle(6),
                        time.AddSeconds(1), time.AddSeconds(3));
                if (effect.ActionId is 33178 or 32748)
                    pending[effect.CasterId] = new(effect.ActionId == 33178 ? 32473u : 32749u,
                        new AOEShapeCone(effect.ActionId == 33178 ? 7 : 6, 45.Degrees()),
                        time.AddSeconds(1), time.AddSeconds(4));
                break;
        }
    }

    private void ForecastIdleCast(ulong source, EurekaIdleCast cast, DateTime trigger) =>
        pending[source] = new(cast.HazardAction, new AOEShapeCircle(cast.Radius), trigger.AddSeconds(cast.FollowupDelay),
            trigger.AddSeconds(cast.FollowupDelay + 3), true);

    internal static bool IgnoreImpact(EncounterContext context, EncounterCast cast) => Supports(context) &&
        context.Actor(cast.Caster) is { InCombat: true } actor && IdleCast(context, actor, cast.Action) != null &&
        !(cast.Action == 32680 && actor.Cast?.ActionId == 32680);

    private static bool IsGelatoExplosion(EncounterContext context, uint action, MechanicActorSnapshot? actor) =>
        action == GelatoExplosion && context.Frame is { Territory: 1103, ContentFinderConditionId: 901 } &&
        actor is { OID: 15866, NameID: 12158, IsDead: false } && Supports(context);

    private static bool IsHundredEyedDemon(EncounterContext context, MechanicActorSnapshot? actor) =>
        context.Frame is { Territory: 1107, ContentFinderConditionId: 905 } &&
        actor is { OID: 15958, NameID: 12212, IsDead: false } && Supports(context);

    internal static void RefreshCasterCenteredImpact(EncounterContext context, EncounterCast cast)
    {
        if (cast.Action is not (GelatoExplosion or HundredEyedWash) ||
            context.Actor(cast.Caster) is not { } actor ||
            !float.IsFinite(actor.Position.X) || !float.IsFinite(actor.Position.Z)) return;
        float radius;
        if (IsGelatoExplosion(context, cast.Action, actor))
            radius = GelatoExplosionRadius;
        else if (cast.Action == HundredEyedWash && IsHundredEyedDemon(context, actor))
            radius = HundredEyedWashRadius;
        else
            return;

        // Keep the original impact time if the caster's position changes.
        var center = new WPos(actor.Position.X, actor.Position.Z);
        if (cast.Impact?.Shape is SDCircle circle && circle.Radius == radius && circle.Center == center) return;
        cast.BindImpact(new SDCircle(center, radius));
    }

    internal static EncounterHazard WithCover(EncounterContext context, EncounterHazard hazard)
    {
        if (!Supports(context) || CoverRange(hazard.ActionId) == null) return hazard;
        var cover = context.Frame.EurekaWallCover.FirstOrDefault(c => c.Source == hazard.SourceId && c.Action == hazard.ActionId);
        if (cover == null) return hazard;
        if (hazard.ActionId == 32680 && (context.Actor(hazard.SourceId) is not
            { OID: 15954, NameID: 12203, IsDead: false } ape || cover.CasterPosition != ape.Position ||
            cover.Stops.Length == 0)) return hazard;
        if (hazard.ActionId == 33194 && context.Frame.Territory == 1106 &&
            (context.Actor(hazard.SourceId) is not { OID: 15947, NameID: 12209, IsDead: false } kargas ||
            cover.CasterPosition != kargas.Position || cover.Stops.Length == 0)) return hazard;
        if (hazard.ActionId == GelatoExplosion)
        {
            var actor = context.Actor(hazard.SourceId);
            if (actor is { } observed && IsGelatoExplosion(context, hazard.ActionId, observed) &&
                (cover.CasterPosition != observed.Position || cover.Stops.Length == 0))
                return hazard;
        }
        return hazard with { Shape = new EurekaCoveredAOE(hazard.Shape, cover.Stops) };
    }

    internal void Capture(EncounterContext context, List<EncounterHazard> hazards)
    {
        if (!Supports(context)) { pending.Clear(); resolving.Clear(); return; }
        foreach (var (id, hazard) in resolving.ToArray())
        {
            if (context.Frame.Now >= hazard.ExpiresAt || context.Actor(id) is not { IsDead: false })
            { resolving.Remove(id); continue; }
            if (!hazards.Any(h => h.SourceId == id && h.ActionId == hazard.ActionId)) hazards.Add(hazard);
        }
        foreach (var (id, entry) in pending.ToArray())
        {
            if (entry.Expires < context.Frame.Now || context.Actor(id) is not { IsDead: false } actor ||
                entry.OutOfCombat && actor.InCombat)
            { pending.Remove(id); continue; }
            // A real follow-up cast supplies its precise timing.
            if (actor.Cast?.ActionId == entry.Action) continue;
            var origin = entry.LockedOrigin ?? EncounterChaseSequence.Position(actor).Quantized();
            var at = entry.At > context.Frame.Now ? entry.At : context.Frame.Now.AddMilliseconds(100);
            var hazard = new EncounterHazard(entry.Shape.Distance(origin, actor.Rotation.Radians()), at,
                EncounterHazardKind.Impact, id, true) { ActionId = entry.Action, ExpiresAt = entry.Expires };
            hazards.Add(WithCover(context, hazard));
        }
    }
}

public sealed record EurekaWallCover(ulong Source, uint Action, WPos[] Stops)
{
    public Vector3? CasterPosition { get; init; }
}

/// <summary>Immutable, native-free cover samples captured on the framework thread.</summary>
internal sealed class EurekaCoveredAOE(ShapeDistance area, WPos[] stops) : ShapeDistance
{
    internal ShapeDistance Uncovered => area;
    internal ReadOnlySpan<WPos> VerifiedStops => stops;
    internal const float CoverRadius = 1f;
    public override float Distance(in WPos point)
    {
        float distance = area.Distance(point);
        foreach (var stop in stops) distance = MathF.Max(distance, CoverRadius - (point - stop).Length());
        return distance;
    }
}
