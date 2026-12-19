using System.Numerics;
using DeepDungeon.Fsd.Dalamud.Runtime.Navigation;
using DeepDungeon.MechanicGeometry;
using MasterPlayer.MechanicRuntime;

namespace DeepDungeon.Fsd.Dalamud;

/// <summary>Capture wall-cover stops on the framework thread for the existing terrain planner.</summary>
internal sealed class EurekaWallCoverSampler
{
    private readonly Dictionary<ulong, EurekaWallCover> covers = [];
    private DateTime nextScan;
    private Vector3 lastPosition;
    private (ushort Territory, ulong Player) scope;

    internal EurekaWallCover[] Capture(EncounterWorldFrame frame)
    {
        if (frame.Territory is < 1099 or > 1108 || frame.ContentFinderConditionId is < 897 or > 906 ||
            frame.Territory - 1099 != frame.ContentFinderConditionId - 897 ||
            frame.Actors.FirstOrDefault(a => a.EntityId == frame.LocalPlayerId) is not { IsDead: false } player)
        { covers.Clear(); return []; }
        var key = (frame.Territory, frame.LocalPlayerId);
        if (scope != key) { covers.Clear(); nextScan = default; scope = key; }
        var casters = frame.Actors.Where(a => !a.IsAlly && !a.IsDead && a.Cast is { } spell &&
            EurekaOrdinaryMechanics.CoverRange(CoverAction(spell.ActionId)) is { } radius &&
            Vector3.DistanceSquared(a.Position, player.Position) <= (radius + 12) * (radius + 12))
            .OrderBy(a => a.Cast!.TotalTime - a.Cast.ElapsedTime).Take(3).ToArray();
        foreach (var id in covers.Keys.ToArray())
            if (!casters.Any(a => a.EntityId == id && CoverAction(a.Cast!.ActionId) == covers[id].Action)) covers.Remove(id);
        bool refresh = frame.Now >= nextScan || Vector3.DistanceSquared(player.Position, lastPosition) > 4;
        var probe = new EurekaLocalCollisionProbe();
        foreach (var actor in casters)
        {
            uint action = CoverAction(actor.Cast!.ActionId);
            bool detailed = (frame.Territory, action, actor.OID, actor.NameID) is
                (1103, 32452, 15866, 12158) or (1106, 33194, 15947, 12209) or (1106, 32680, 15954, 12203);
            if (!refresh && covers.TryGetValue(actor.EntityId, out var cached) &&
                (!detailed || cached.CasterPosition == actor.Position)) continue;
            float reach = EurekaOrdinaryMechanics.CoverRange(action)!.Value + 12;
            if (Vector3.DistanceSquared(player.Position, actor.Position) > reach * reach) { covers.Remove(actor.EntityId); continue; }
            var stops = new List<WPos>();
            // Keep confirmed static-wall stops stable while running toward them.
            // Recheck both heights and the footprint. Never reuse a moved caster.
            if (detailed && covers.TryGetValue(actor.EntityId, out var previous) && previous.CasterPosition == actor.Position)
                foreach (var stop in previous.Stops)
                {
                    var seed = new Vector3(stop.X, player.Position.Y, stop.Z);
                    if (Vector3.DistanceSquared(seed, player.Position) <= 32 * 32 &&
                        probe.TryStand(seed, out var ground) && Covered(ground, actor.Position))
                        stops.Add(stop);
                    if (stops.Count == 6) break;
                }
            // Sample current cover and nearby alternatives. Geometry gets a small safe disk
            // only when the entire disk has confirmed cover from normal and offset heights.
            for (int ring = 0; ring <= (detailed ? 8 : 4) && stops.Count < 12; ring++)
            {
                int count = ring == 0 ? 1 : ring <= 4 ? 12 : 16;
                float distance = ring <= 4 ? 2 * ring : 12 + (ring - 5) * 6;
                for (int i = 0; i < count; i++)
                {
                    float angle = i * MathF.Tau / count;
                    var seed = player.Position + new Vector3(MathF.Sin(angle) * distance, 0, MathF.Cos(angle) * distance);
                    if (!Covered(seed, actor.Position) || !probe.TryStand(seed, out var ground)) continue;
                    if (detailed && (!Covered(ground, actor.Position) ||
                        stops.Any(s => MathF.Abs(s.X - ground.X) < .3f && MathF.Abs(s.Z - ground.Z) < .3f))) continue;
                    stops.Add(new(ground.X, ground.Z));
                    if (stops.Count == 12) break;
                }
            }
            covers[actor.EntityId] = new(actor.EntityId, action, stops.ToArray()) { CasterPosition = actor.Position };
        }
        if (refresh) { nextScan = frame.Now.AddMilliseconds(400); lastPosition = player.Position; }
        return covers.Values.ToArray();
    }

    private static uint CoverAction(uint action) => action == 33195 ? 32680u : action;

    private static bool Covered(Vector3 point, Vector3 source)
    {
        var sight = CombatPositionNavigation.SampleSight(point, source);
        if (sight.Normal != CombatSight.Blocked || sight.HasOffset && sight.Offset != CombatSight.Blocked) return false;
        // A point ray at the center alone could admit an exposed edge of the stop.
        const float edge = 1.35f;
        foreach (var delta in new[] { new Vector3(edge, 0, 0), new Vector3(-edge, 0, 0),
            new Vector3(0, 0, edge), new Vector3(0, 0, -edge) })
        {
            sight = CombatPositionNavigation.SampleSight(point + delta, source);
            if (sight.Normal != CombatSight.Blocked || sight.HasOffset && sight.Offset != CombatSight.Blocked) return false;
        }
        return true;
    }
}
