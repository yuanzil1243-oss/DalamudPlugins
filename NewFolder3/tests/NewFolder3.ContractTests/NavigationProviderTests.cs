using System.Numerics;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud.moveHelper;

namespace NewFolder3;

internal static class NavigationProviderTests
{
    private sealed class Fake : INavigationProvider
    {
        public bool Available { get; set; } = true;
        public bool IsReady = true;
        public bool Ready(bool fly) => Available && IsReady;
        public NavigationActivity State;
        public NavigationActivity Activity() => State;
        public ulong Result = 27;
        public int Starts;
        public bool Flying;
        public bool PlanFailed;
        public bool Failed(ulong plan) => PlanFailed;
        public ulong Stopped;
        public Vector3? Point;
        public Vector3? NearestGround(Vector3 point) => Point;
        public ulong Move(Vector3 destination, bool fly)
        {
            Starts++;
            Flying = fly;
            return Result;
        }
        public void Stop(ulong plan) => Stopped = plan;
    }

    private static void Check(bool condition)
    {
        if (!condition) throw new Exception("Navigation provider contract failed");
    }

    internal static void Selection()
    {
        var nx = new Fake();
        var vn = new Fake();
        var router = new NavigationRouter(nx, vn);
        Check(router.Ready && router.TryMove(default, false, out _) && nx.Starts == 1 && vn.Starts == 0);
        nx.Available = false;
        Check(router.TryMove(default, false, out _) && vn.Starts == 1);
        nx.Available = true;
        nx.IsReady = false;
        Check(router.TryMove(default, false, out _) && vn.Starts == 2);
        nx.IsReady = true;
        nx.Result = 0;
        Check(router.TryMove(default, false, out _) && nx.Starts == 2 && vn.Starts == 3);
        vn.Available = false;
        nx.Result = 87;
        Check(router.TryMove(default, true, out _) && nx.Flying && vn.Starts == 3);
        nx.Available = false;
        Check(!router.Available && !router.Ready && !router.TryMove(default, false, out _));
        nx.Available = vn.Available = true;
        nx.PlanFailed = true;
        Check(router.TryMove(Vector3.One, false, out _) && nx.Starts == 4);
        Check(router.TryMove(Vector3.One, false, out _) && vn.Starts == 4);
    }

    internal static void Ownership()
    {
        var nx = new Fake();
        var vn = new Fake();
        var router = new NavigationRouter(nx, vn);
        Check(router.TryMove(default, false, out var first));
        foreach (var state in new[] { 1, 2, 3, 4 })
        {
            nx.State = NavexProvider.Decode(state, 1, 5);
            Check(router.Activity().Pending == (state <= 2));
            Check(router.Activity().Running == (state >= 3));
            Check(!router.TryMove(default, false, out _) && vn.Starts == 0);
        }
        Check(router.Activity().Waypoints == 4);
        router.Stop(first);
        Check(nx.Stopped == 27 && vn.Stopped == 0);
        foreach (var state in new[] { 0, 5, 6, 7, 8, 9 })
            Check(!NavexProvider.Decode(state, 0, 3).Busy);
        nx.State = default;
        nx.IsReady = false;
        Check(router.TryMove(default, false, out var second));
        nx.IsReady = true;
        vn.State = new(true, false, 0);
        Check(!router.TryMove(default, false, out _) && nx.Starts == 1);
        router.Stop(first);
        Check(vn.Stopped == 0);
        router.Stop(second);
        Check(vn.Stopped == 27);
    }

    internal static void Passage()
    {
        var nx = new Fake { Point = new(1, 0, 0) };
        var vn = new Fake { Point = new(0, -1, 0) };
        var router = new NavigationRouter(nx, vn);
        Check(router.TryProjectPassage(default, out var p) && p == vn.Point);
        nx.Point = new(0, -2, 0);
        Check(router.TryProjectPassage(default, out p) && p == nx.Point);
        nx.Point = new(float.NaN, 0, 0);
        vn.Point = new(0, 5, 0);
        Check(!router.TryProjectPassage(default, out p) && p == Vector3.Zero);
        Check(EntranceRoute.RecoveryProvider([("Navex",false,true),("vnavmesh CN",false,true)]) == "Navex");
        Check(EntranceRoute.RecoveryProvider([("Navex",false,false),("vnavmesh",false,true)]) == "vnavmesh");
        Check(EntranceRoute.RecoveryProvider([("Navex",true,true),("vnavmesh",false,true)]) == null);
    }
}
