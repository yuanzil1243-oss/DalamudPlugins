using System.Numerics;
using DeepDungeon.Fsd.Core;
using global::Dalamud.Plugin.Ipc;
using PlanInfo = (int State, int PathStatus, int Step, int Steps, int Action, System.Numerics.Vector3? Destination, System.Collections.Generic.List<System.Numerics.Vector3> Waypoints);

namespace DeepDungeon.Fsd.Dalamud.moveHelper;

internal sealed class NavexProvider : INavigationProvider
{
    // Navex 1.0.4 IPC. Keep the plugin optional; only CLR value types cross the IPC boundary.
    private enum Mode { Ground = 1, Flight = 2 }
    private enum State { Planning = 1, Ready = 2, Moving = 3, Paused = 4, PlanFailed = 8, StuckAborted = 9 }
    private ICallGateSubscriber<ulong>? current;
    private ICallGateSubscriber<ulong, PlanInfo>? info;
    private ICallGateSubscriber<Vector3, int, float, ulong>? move;
    private ICallGateSubscriber<ulong, object>? release;
    private ICallGateSubscriber<bool>? groundReady, flightReady;
    private ICallGateSubscriber<Vector3, Vector3, Vector3?>? nearest;

    public bool Available
    {
        get
        {
            try
            {
                var ipc = Service.PluginInterface;
                move ??= ipc.GetIpcSubscriber<Vector3, int, float, ulong>("Navex.Move.To");
                current ??= ipc.GetIpcSubscriber<ulong>("Navex.Move.CurrentPlanID");
                info ??= ipc.GetIpcSubscriber<ulong, PlanInfo>("Navex.Plan.GetInfo");
                release ??= ipc.GetIpcSubscriber<ulong, object>("Navex.Plan.Release");
                groundReady ??= ipc.GetIpcSubscriber<bool>("Navex.Nav.IsGroundReady");
                return move.HasFunction && current.HasFunction && info.HasFunction &&
                    release.HasAction && groundReady.HasFunction;
            }
            catch { return false; }
        }
    }

    public bool Ready(bool fly)
    {
        try
        {
            if (!Available) return false;
            if (!fly) return groundReady!.InvokeFunc();
            flightReady ??= Service.PluginInterface.GetIpcSubscriber<bool>("Navex.Nav.IsFlightReady");
            return flightReady.HasFunction && flightReady.InvokeFunc();
        }
        catch { return false; }
    }

    public ulong Move(Vector3 destination, bool fly) =>
        move!.InvokeFunc(destination, (int)(fly ? Mode.Flight : Mode.Ground), NavigationRange.MovementTolerance);

    internal static NavigationActivity Decode(int state, int step, int steps) => (State)state switch
    {
        State.Planning or State.Ready => new(true, false, 0),
        State.Moving or State.Paused => new(false, true, Math.Max(0, steps - step)),
        _ => default
    };

    public NavigationActivity Activity()
    {
        if (!Available) return default;
        try
        {
            var id = current!.InvokeFunc();
            if (id == 0) return default;
            var plan = info!.InvokeFunc(id);
            return Decode(plan.State, plan.Step, plan.Steps);
        }
        catch { return new(true, false, 0); } // Unknown active plan; avoid concurrent movement.
    }

    public bool Failed(ulong plan)
    {
        try { return Available && (State)info!.InvokeFunc(plan).State is State.PlanFailed or State.StuckAborted; }
        catch { return false; }
    }

    public void Stop(ulong plan)
    {
        // Release also stops a pending Move.To, without globally stopping somebody else's plan.
        if (Available && current!.InvokeFunc() == plan)
            release!.InvokeAction(plan);
    }

    public Vector3? NearestGround(Vector3 point)
    {
        if (!Ready(false)) return null;
        nearest ??= Service.PluginInterface.GetIpcSubscriber<Vector3, Vector3, Vector3?>("Navex.Query.Ground.NearestPoint");
        return nearest.HasFunction ? nearest.InvokeFunc(point, new Vector3(0.25f, 4f, 0.25f)) : null;
    }
}

internal sealed class VNavmeshProvider : INavigationProvider
{
    private ICallGateSubscriber<float, object>? tolerance;
    private ICallGateSubscriber<Vector3, float, float, Vector3?>? nearest;
    public bool Available => VNavmesh.HasProvider;
    public bool Ready(bool fly) => VNavmesh.NavmeshReady();

    public ulong Move(Vector3 destination, bool fly)
    {
        tolerance ??= Service.PluginInterface.GetIpcSubscriber<float, object>("vnavmesh.Path.SetTolerance");
        if (tolerance.HasAction) tolerance.InvokeAction(NavigationRange.MovementTolerance);
        return VNavmesh.SimpleMove.PathfindAndMoveTo(destination, fly) ? 1UL : 0UL;
    }

    public NavigationActivity Activity()
    {
        if (!Available) return default;
        var running = VNavmesh.Path.IsRunning();
        return new(VNavmesh.SimpleMove.PathfindInProgress(), running, VNavmesh.Path.NumWaypoints());
    }

    public void Stop(ulong plan)
    {
        if (VNavmesh.SimpleMove.PathfindInProgress()) VNavmesh.Nav.PathfindCancelAll();
        if (VNavmesh.Path.IsRunning() || VNavmesh.Path.NumWaypoints() > 0) VNavmesh.Path.Stop();
    }

    public Vector3? NearestGround(Vector3 point)
    {
        nearest ??= Service.PluginInterface.GetIpcSubscriber<Vector3, float, float, Vector3?>("vnavmesh.Query.Mesh.NearestPoint");
        return nearest.HasFunction ? nearest.InvokeFunc(point, 0.25f, 4f) : null;
    }
}
