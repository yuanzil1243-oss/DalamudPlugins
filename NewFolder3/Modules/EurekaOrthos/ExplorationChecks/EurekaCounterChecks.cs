using DeepDungeon.Fsd.Core.EurekaOrthos;

internal static class EurekaCounterChecks
{
    internal static int Run(Lumina.GameData data)
    {
        int checks = 0;
        void Check(bool ok, string why) { checks++; if (!ok) throw new Exception(why); }
        var enemies = data.GetExcelSheet<Lumina.Excel.Sheets.BNpcName>()!;
        var spells = data.GetExcelSheet<Lumina.Excel.Sheets.Action>()!;
        var statuses = data.GetExcelSheet<Lumina.Excel.Sheets.Status>()!;
        var ice = EurekaCounter.Identify(1104, 15891, 12183);
        var fire = EurekaCounter.Identify(1105, 15933, 12185);
        Check(ice == new EurekaCounter(33180, 198) && enemies.GetRow(12183).Singular.ToString() == "正统尤弥尔" &&
            spells.GetRow(ice.Cast).Name.ToString() == "带冰" && statuses.GetRow(ice.Shield).Name.ToString() == "冰棘屏障",
            "U51 Ymir identity, cast and shield");
        Check(fire == new EurekaCounter(32952, 197) && enemies.GetRow(12185).Singular.ToString() == "正统火蛟" &&
            spells.GetRow(fire.Cast).Name.ToString() == "火鳞甲" && statuses.GetRow(fire.Shield).Name.ToString() == "火棘屏障",
            "U64 Drake identity, cast and shield");
        foreach (uint job in new uint[] { 23, 31, 38 })
        {
            Check(EurekaCounter.DeferPull(3,1104,51,job,15891,12183) &&
                EurekaCounter.DeferPull(3,1105,64,job,15933,12185), "physical ranged defer both pulls");
            foreach (uint other in new uint[] { 1, 2, 4 })
                Check(!EurekaCounter.InScope(other,1104,51,job) && !EurekaCounter.InScope(other,1105,64,job),
                    "no change outside Orthos, even with stale territory");
        }
        Check(!EurekaCounter.InScope(3,1104,51,25) && !EurekaCounter.InScope(3,1105,64,25) &&
            !EurekaCounter.InScope(3,1104,60,31) && !EurekaCounter.InScope(3,1105,70,31) &&
            !EurekaCounter.InScope(3,1104,64,31), "job, boss, floor and territory isolation");
        Check(!EurekaCounter.DeferPull(3,1104,51,31,15888,12183) &&
            !EurekaCounter.DeferPull(3,1105,64,31,15933,12190) &&
            !EurekaCounter.DeferPull(3,1104,51,31,15933,12185), "do not confuse ice sprite or basilisk with counters");
        Check(ice.HoldUntil(100,32952,1,197,5) == 0 && fire.HoldUntil(100,33180,1,198,5) == 0 &&
            default(EurekaCounter).HoldUntil(100,0,0,0,0) == 0, "unrelated cast and statuses");

        // U51 19:08:57.112 live cast sample. The buff appeared at +1836 ms,
        // then Heat Slug Shot hit at +3400 and a lethal auto-attack at +3690.
        const ulong ymir = 0x400011D5;
        var w = new EurekaCounterWindow();
        Check(w.Observe(ymir,0,ice.HoldUntil(0,33180,1.7f-.88855356f,0,0)), "hold on cast start");
        Check(w.Observe(ymir,1200,0) && w.Observe(ymir,3400,0) && w.Observe(ymir,3690,0) && w.Observe(ymir,7836,0),
            "cover cast/status gap and both recorded hits even if the status packet is lost");
        Check(!w.Observe(ymir+1,3691,0) && !w.Observe(ymir,9000,0), "bounded fallback and actor isolation");
        Check(w.Observe(ymir,10000,ice.HoldUntil(10000,0,0,198,5.8f)) &&
            w.Observe(ymir,15900,0) && !w.Observe(ymir,16300,0), "status alone with short disappearance grace");
        Check(w.Observe(7,17000,fire.HoldUntil(17000,32952,2.2f,0,0)) &&
            w.Observe(8,17100,fire.HoldUntil(17100,0,0,197,float.NaN)) &&
            w.Active(7,24500) && !w.Active(8,24500), "overlapping drakes and invalid remaining duration");
        w.Clear();
        Check(!w.Active(7,24501), "reset across floors and runs");
        return checks;
    }
}
