using System.Numerics;

namespace MasterPlayer.MechanicRuntime;

// Track the blocked position, not the mob. Changing targets may reuse the same corridor.
public sealed class EurekaChaseRecovery
{
    private static readonly double[] Thresholds = [2, 4, 6, 10, 20, 30];
    private INavigationGrid? terrain;
    private long generation;
    private DateTime last, lastDrive, until, unblock;
    private Vector2 anchor, previous, forward;
    private Vector2? knownGood;
    private double stalled;
    private int stage;
    private bool reverse;
    private DetourGrid? blocked;
    public Vector2? Waypoint { get; private set; }
    public INavigationGrid? Grid => blocked ?? terrain;

    public void Reset()
    {
        last = lastDrive = default;
        terrain = null;
        blocked = null;
        Waypoint = knownGood = null;
        stalled = stage = 0;
        reverse = false;
    }

    // Count only intervals with actual walk input. A path search or an input pause
    // cannot by itself trigger an escape. Each waypoint has a short independent TTL.
    public string? Update(INavigationGrid map, long floorGeneration, DateTime now,
        Vector2 feet, Vector2 commanded, bool driving)
    {
        if (terrain != map || generation != floorGeneration || now < last || (now-last).TotalSeconds > .75)
        {
            Reset();
            generation = floorGeneration;
            terrain = map;
            anchor = previous = feet;
            last = now;
        }
        var elapsed = (now-last).TotalSeconds;
        last = now;
        if (blocked != null && (now >= unblock || !blocked.Outside(feet))) blocked = null;
        if (Waypoint is { } point && (now >= until || Vector2.DistanceSquared(feet,point) <= .25f ||
            !Grid!.CanTraverseXZ(feet,point)))
        {
            Waypoint = null;
            return "resume";
        }
        if (Vector2.DistanceSquared(previous, feet) >= 4)
        {
            knownGood = previous;
            previous = feet;
        }
        if (Vector2.DistanceSquared(anchor, feet) >= .36f || (now-lastDrive).TotalSeconds > .75)
        {
            anchor = feet;
            stalled = stage = 0;
        }
        if (!driving || Vector2.DistanceSquared(feet,commanded) < .25f) return null;
        lastDrive = now;
        stalled += elapsed;
        if (stalled < Thresholds[stage]) return null;
        if (stage == 0) forward = Vector2.Normalize(commanded-feet);
        var side = new Vector2(-forward.Y,forward.X) * (reverse ? -1 : 1);
        bool TryStep(Vector2 goal)
        {
            if (Vector2.DistanceSquared(goal,feet) < 1 || !Grid!.CanTraverseXZ(feet,goal) ||
                !NavigationGrid.CanStopAt(Grid, new(goal.X,0,goal.Y))) return false;
            Waypoint = goal;
            until = now.AddSeconds(1.5);
            return true;
        }
        switch (++stage)
        {
            case 1: return "replan";
            case 2:
                // Keep the next smoothed route from immediately crossing the same obstruction.
                blocked = new(map,feet+forward*1.8f,1.15f);
                unblock = now.AddSeconds(15);
                reverse = !reverse;
                return TryStep(feet+side*2.4f) || TryStep(feet-side*2.4f) ||
                    TryStep(feet+side*1.25f) || TryStep(feet-side*1.25f) ? "sidestep" : "reroute";
            case 3:
                return TryStep(feet-forward*2.5f) || TryStep(feet+side*2) ? "backoff" : "reroute";
            case 4:
                blocked = new(map,feet+forward*2.5f,2);
                unblock = now.AddSeconds(15);
                return "avoid-segment";
            case 5:
                return knownGood is { } p && Vector2.DistanceSquared(feet,p) < 64 && TryStep(p)
                    ? "backtrack" : "reroute";
            default:
                blocked = null;
                stalled = stage = 0;
                return "reset";
        }
    }

    // Per-surface immutable overlay. Both grid search and line-of-sight smoothing
    // must respect the exclusion. Never change the shared bitmap or door flags.
    private sealed class DetourGrid(INavigationGrid map, Vector2 center, float radius) : INavigationGrid
    {
        public int Width => map.Width;
        public int Height => map.Height;
        public (int x,int y) WorldToGrid(Vector3 point) => map.WorldToGrid(point);
        public Vector3 GridToWorld(int x,int y) => map.GridToWorld(x,y);
        private static Vector2 XZ(Vector3 p) => new(p.X,p.Z);
        internal bool Outside(Vector2 p) => Vector2.DistanceSquared(p,center) > radius*radius;
        public bool IsFree(int x,int y) => map.IsFree(x,y) && Outside(XZ(GridToWorld(x,y)));
        public bool HasStopClearance(Vector3 p) => Outside(XZ(p)) && map.HasStopClearance(p);
        public bool CanStand(Vector3 p) => Outside(XZ(p)) && map.CanStand(p);
        public bool CanTraverse(Vector3 from,Vector3 to)
        {
            var start = XZ(from);
            var delta = XZ(to)-start;
            var u = delta.LengthSquared() > 0 ? Math.Clamp(Vector2.Dot(center-start,delta)/delta.LengthSquared(),0,1) : 0;
            return Outside(start+delta*u) && map.CanTraverse(from,to);
        }
    }
}
