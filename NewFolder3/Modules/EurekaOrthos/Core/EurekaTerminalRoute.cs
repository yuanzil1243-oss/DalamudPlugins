using System.Numerics;

namespace DeepDungeon.Fsd.Core.EurekaOrthos;

/// <summary>Fixed 1108 bridge and descent. The descent follows the 2026-12-14 clear in world coordinates.</summary>
public static class EurekaTerminalRoute
{
    public static bool CanCross(uint dungeon, uint area, int floor, bool passageOpen, bool inCombat) =>
        dungeon == 3 && area == 1108 && floor == 99 && passageOpen && !inCombat;

    public static readonly Vector3 Passage = new(-600, -.245f, -342.62f);
    private static readonly Vector3[] Bridge =
    [
        new(-600, 0, -300), new(-600, 0, -315), new(-600, 0, -325),
        new(-599.3f, 1.08f, -335.44f), Passage
    ];
    private static readonly Vector3[] Descent =
    [
        new(15.81f, -629.49f, 420.36f),
        new(13.96f, -635.22f, 401.05f),
        new(16.16f, -638.82f, 388.27f),
        new(17.14f, -642.63f, 377.31f),
        new(16.37f, -646.27f, 366.72f),
        new(17.17f, -646.63f, 365.26f),
        new(16.53f, -649.1f, 355.89f),
        new(14.27f, -651.61f, 345.97f),
        new(8.44f, -655.42f, 330.62f),
        new(6.45f, -655.48f, 325.37f),
        new(-7.8f, -655.54f, 299.86f),
        new(-18.2f, -657.43f, 281.42f),
        new(-24.89f, -659.75f, 269.58f),
        new(-40.6f, -667.48f, 241.69f),
        new(-51.16f, -670.07f, 222.64f),
        new(-50.37f, -672.69f, 205.49f),
        new(-44.6f, -679.77f, 174.67f),
        new(-41.67f, -681.73f, 159.11f),
        new(-38.04f, -682.67f, 140.06f),
        new(-36.27f, -683.07f, 137.93f),
        new(-28.64f, -685.02f, 133.53f),
        new(-18.45f, -688.5f, 120.99f),
        new(-14.11f, -691.89f, 109.24f),
        new(-8.32f, -695.16f, 101.12f),
        new(-6.97f, -696.77f, 94.9f),
        new(-5.11f, -699.86f, 77.74f),
        new(-3.8f, -700.65f, 63.19f),
        new(-3.16f, -699.34f, 56.44f),
        new(-1.88f, -699.86f, 42.53f),
        new(-0.75f, -695.83f, 30.14f),
        new(0.81f, -696.01f, 10.06f)
    ];
    public static ReadOnlySpan<Vector3> Waypoints(int floor) =>
        floor == 99 ? Bridge : floor == 100 ? Descent : [];

    // Measure progress toward the next waypoint. Sideways jitter and walking back
    // and forth must not keep resetting the stall timer.
    public sealed class BridgeProgress
    {
        private int waypoint = -1;
        private float best;
        private float? retryZ;
        private DateTime since;
        public void Reset() => waypoint = -1;
        public (Vector3 Goal, int Stage) Observe(int index, Vector3 pos, DateTime now)
        {
            var goal = Bridge[index];
            float distance = Vector2.Distance(new(pos.X, pos.Z), new(goal.X, goal.Z));
            if (index != waypoint || distance <= best - .5f)
            {
                waypoint = index;
                best = distance;
                retryZ = null;
                since = now;
            }
            var seconds = (now - since).TotalSeconds;
            if (seconds >= 8) return (goal, 3);
            if (seconds < 2) return (goal, 0);
            // Rejoin the known bridge centerline without skipping a waypoint or
            // steering to arbitrary offsets near the edges.
            float dz = goal.Z - pos.Z;
            float step = seconds < 4 ? .55f : 1.6f;
            float z = pos.Z + Math.Clamp(dz, -step, step);
            var prev = Bridge[index - 1];
            // A second attempt on the very same line cannot free a head-on snag.
            // Back up at most 1.2m along this segment, then approach again.
            if (seconds >= 4 && seconds < 4.5 && pos.Z < prev.Z - .2f)
            {
                retryZ ??= Math.Min(prev.Z, pos.Z + 1.2f);
                if (pos.Z < retryZ.Value - .15f) z = retryZ.Value;
                else retryZ = float.NegativeInfinity;
            }
            float x = float.Lerp(prev.X, goal.X, Math.Clamp((z - prev.Z) / (goal.Z - prev.Z), 0f, 1f));
            return (new(x, pos.Y, z), seconds < 4 ? 1 : 2);
        }
    }

    // Resume at the closest segment, not at the start, when the player walked ahead.
    public static int Next(int floor, Vector3 player, int index)
    {
        var path = Waypoints(floor);
        if (path.Length == 0 || index < 0 || index > path.Length || !float.IsFinite(player.LengthSquared())) return -1;
        if (floor == 100 && player.Z <= 10.5f && Vector3.Distance(player, new(0,-696,6)) <= 18)
            return path.Length;
        if (floor == 99 && index == path.Length)
        {
            if (Vector2.Distance(new(player.X,player.Z),new(Passage.X,Passage.Z)) <= 1.25f) return index;
            index = 0; // displaced after reaching the pad
        }
        if (floor == 99 && player.Z >= -313 && Vector3.Distance(player, Bridge[0]) < 30) return 1;
        float best = float.MaxValue;
        int next = -1;
        for (int i = 1; i < path.Length; i++)
        {
            var segment = path[i] - path[i-1];
            var t = Math.Clamp(Vector3.Dot(player - path[i-1], segment) / segment.LengthSquared(), 0, 1);
            float distance = Vector3.DistanceSquared(player, path[i-1] + t * segment);
            if (distance < best) { best = distance; next = i; }
        }
        if (best > 12 * 12) return -1;
        next = Math.Max(index, next);
        while (next < path.Length && Vector2.Distance(new(player.X, player.Z),
            new(path[next].X, path[next].Z)) <= (next == path.Length - 1 ? .6f : 1f)) next++;
        return next;
    }
}
