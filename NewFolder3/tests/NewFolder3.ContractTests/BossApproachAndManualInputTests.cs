using DeepDungeon.Fsd.Core;

namespace NewFolder3;

internal static class BossApproachAndManualInputTests
{
    public static int Run()
    {
        int passed = 0;
        void Check(string name, Action test) { test(); passed++; Console.WriteLine("  ok  approach-manual-" + name); }
        var start = new DateTime(2026, 12, 5, 4, 5, 59, DateTimeKind.Utc);
        Check("repeated-out-of-range-action-locks-do-not-stop-approach", () =>
        {
            var p = new BossApproachPreparation();
            for (int i = 0; i < 6000; i++)
                Require(!p.ShouldWait(start.AddMilliseconds(i * 250), true, false, false, i % 2 == 0));
        });
        Check("actual-item-waits-for-confirmation-and-short-animation-tail", () =>
        {
            var p = new BossApproachPreparation();
            Require(p.ShouldWait(start, true, true, false, false));
            Require(p.ShouldWait(start.AddSeconds(1), true, true, false, true));
            Require(p.ShouldWait(start.AddMilliseconds(1400), true, false, false, true));
            Require(!p.ShouldWait(start.AddMilliseconds(1800), true, false, false, true));
        });
        Check("attacks-cannot-extend-the-item-release-window", () =>
        {
            var p = new BossApproachPreparation();
            Require(p.ShouldWait(start, true, true, false, true));
            for (int i = 1; i < 100; i++)
                Require(p.ShouldWait(start.AddMilliseconds(i * 100), true, false, false, true) == (i < 8));
        });
        Check("real-casting-remains-a-hold-without-an-item", () =>
        {
            var p = new BossApproachPreparation();
            Require(p.ShouldWait(start, true, false, true, false));
            Require(!p.ShouldWait(start.AddSeconds(1), true, false, false, true));
        });
        Check("combat-and-cancel-clear-stale-preparation", () =>
        {
            var p = new BossApproachPreparation();
            p.ShouldWait(start, true, true, false, true);
            Require(!p.ShouldWait(start.AddMilliseconds(100), false, true, true, true));
            Require(!p.ShouldWait(start.AddMilliseconds(200), true, false, false, true));
            p.ShouldWait(start, true, true, false, true); p.Reset();
            Require(!p.ShouldWait(start.AddMilliseconds(100), true, false, false, true));
        });
        Check("new-item-gets-an-independent-confirmation-wait", () =>
        {
            var p = new BossApproachPreparation();
            p.ShouldWait(start, true, true, false, true);
            Require(!p.ShouldWait(start.AddSeconds(2), true, false, false, true));
            Require(p.ShouldWait(start.AddSeconds(3), true, true, false, true));
            Require(p.ShouldWait(start.AddMilliseconds(3500), true, false, false, true));
        });
        Check("boss-items-hold-between-confirmations-but-not-after-last", () =>
        {
            var p = new BossApproachPreparation();
            for (int i = 0; i < 4; i++)
            {
                var sent = start.AddSeconds(3 * i);
                Require(p.ShouldWait(sent, true, true, false, false));
                Require(!p.ShouldWait(sent.AddSeconds(1), true, false, false, false));
                Require(p.WaitForDispatch(sent.AddSeconds(1), i < 3) == (i < 3));
                Require(p.WaitForDispatch(sent.AddMilliseconds(2999), i < 3) == (i < 3));
            }
        });
        Check("boss-rejected-item-cannot-stall-and-combat-resets-wait", () =>
        {
            var p = new BossApproachPreparation();
            Require(!p.WaitForDispatch(start, false));
            Require(p.WaitForDispatch(start, true));
            Require(p.WaitForDispatch(start.AddSeconds(3), true));
            Require(!p.WaitForDispatch(start.AddSeconds(4), true));
            Require(!p.WaitForDispatch(start.AddSeconds(6), true));
            Require(!p.ShouldWait(start.AddSeconds(7), false, true, true, true));
            Require(p.WaitForDispatch(start.AddSeconds(8), true));
            p.Reset();
            Require(p.WaitForDispatch(start.AddSeconds(13), true));
        });
        Check("manual-input-owns-every-held-frame-and-resumes-after-release", () =>
        {
            var p = new ManualNavigationYield();
            Require(!p.Observe(start, false));
            for (int i = 0; i < 120; i++) Require(p.Observe(start.AddMilliseconds(50 * i), true));
            Require(p.Observe(start.AddMilliseconds(6300), false));
            Require(!p.Observe(start.AddMilliseconds(6450), false));
            Require(p.Observe(start.AddSeconds(8), true));
        });
        return passed;
    }
    private static void Require(bool value)
    { if (!value) throw new Exception("Boss preparation/manual navigation regression."); }
}
