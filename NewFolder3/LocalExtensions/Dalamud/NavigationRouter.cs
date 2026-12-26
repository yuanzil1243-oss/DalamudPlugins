using System.Numerics;
using DeepDungeon.Fsd.Core;

namespace DeepDungeon.Fsd.Dalamud.moveHelper;

internal readonly record struct NavigationActivity(bool Pending, bool Running, int Waypoints)
{
    public bool Busy => Pending || Running;
}

internal interface INavigationProvider
{
    bool Available { get; }
    bool Ready(bool fly);
    NavigationActivity Activity();
    ulong Move(Vector3 destination, bool fly);
    bool Failed(ulong plan) => false;
    void Stop(ulong plan);
    Vector3? NearestGround(Vector3 point);
}

// All NF3 callers (UI and run controllers) share one movement channel.
// A late Dispose from an older controller must not cancel a newer request.
internal sealed class NavigationRouter
{
    private readonly INavigationProvider[] providers;
    private readonly INavigationProvider[] retryOrder;
    private INavigationProvider? owner;
    private ulong plan;
    private long generation;
    private Vector3 lastDestination;

    internal NavigationRouter(INavigationProvider preferred, INavigationProvider fallback)
    {
        providers = [preferred, fallback];
        retryOrder = [fallback, preferred];
    }

    internal bool Available => providers.Any(p => p.Available);
    internal bool Ready => providers.Any(p => p.Ready(false));

    internal NavigationActivity Activity()
    {
        foreach (var provider in providers)
        {
            var state = provider.Activity();
            if (state.Busy || state.Waypoints > 0) return state;
        }
        return default;
    }

    internal bool TryMove(Vector3 destination, bool fly, out long request)
    {
        request = 0;
        try
        {
            if (Activity().Busy) return false;
            // A plan can be accepted but fail asynchronously. Retry the same point
            // through the other provider, without changing priority for future trips.
            var retry = owner == providers[0] && NavigationRange.Point.Contains(destination, lastDestination)
                && owner.Failed(plan);
            foreach (var provider in retry ? retryOrder : providers)
            {
                if (!provider.Ready(fly)) continue;
                var id = provider.Move(destination, fly);
                if (id == 0) continue; // Explicit refusal. No plan was accepted.
                owner = provider;
                plan = id;
                lastDestination = destination;
                request = ++generation;
                return true;
            }
        }
        catch (Exception ex)
        {
            // Submission may already have started. Do not issue a second move.
            Service.Log.Warning(ex, "Navigation request failed");
        }
        return false;
    }

    internal void Stop(long? request = null)
    {
        if (owner == null || (request.HasValue && request.Value != generation)) return;
        var provider = owner;
        owner = null;
        try { provider.Stop(plan); }
        catch (Exception ex) { Service.Log.Warning(ex, "Navigation cancellation failed"); }
    }

    internal bool TryProjectPassage(Vector3 actor, out Vector3 projected)
    {
        foreach (var provider in providers)
        {
            try
            {
                if (PassageNavigationPolicy.TryProjectActor(actor, provider.NearestGround(actor), out projected))
                    return true;
            }
            catch { /* Optional mesh query; the other provider may still be available. */ }
        }
        projected = actor;
        return false;
    }
}

// Preserve the existing entry points used by the UI, navigation helper and bridge.
public static class VNav
{
    internal static readonly NavigationRouter Router = new(new NavexProvider(), new VNavmeshProvider());
    public static bool HasProvider => Router.Available;
    public static bool NavmeshReady() => Router.Ready;

    public static class SimpleMove
    {
        public static bool PathfindInProgress() => Router.Activity().Pending;
        public static bool PathfindAndMoveTo(Vector3 dest, bool fly = false) => Router.TryMove(dest, fly, out _);
    }

    public static class Nav
    {
        public static void PathfindCancelAll() => Router.Stop();
    }

    public static class Path
    {
        public static void Stop() => Router.Stop();
        public static bool IsRunning() => Router.Activity().Running;
        public static int NumWaypoints() => Router.Activity().Waypoints;
    }
}
