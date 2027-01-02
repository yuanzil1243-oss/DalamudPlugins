using System.Numerics;
using DeepDungeon.Fsd.Dalamud.Runtime.Entry;
using ShopAddon = FFXIVClientStructs.Expansion.FFXIV.Client.UI.Addon.AddonShopExchangeItem;
using FFXIVClientStructs.FFXIV.Component.GUI;
using MasterPlayer.MechanicRuntime;
using DeepDungeon.MechanicGeometry;
using DeepDungeon.Fsd.Dalamud;
using DeepDungeon.Fsd.Dalamud.Coord;
using DeepDungeon.Fsd.Dalamud.Map;

internal static class EurekaMechanicFeedChecks
{
    private static unsafe int CheckExchangeRows(DeepDungeon.Fsd.Core.PotionExchange r, PotionExchangeUi.Catalog catalog)
    {
        int checks = 0;
        void Expect(bool condition, string what)
        {
            if (!condition) throw new Exception($"Dungeon {r.Dungeon} potion shop: {what}");
            checks++;
        }

        // Deliberately move the potion to another display row, and verify the actual
        // callback index independently against each CN SpecialShop.
        ShopAddon shop = default;
        var unit = (AtkUnitBase*)&shop;
        var guard = new ExchangeGuard();
        Expect(!guard.Observe(1, 1, PotionExchangeUi.Inspect(unit, r, 5, catalog, 0, 5), 0), "loading");
        shop.ItemsPerRow = 1;
        shop.Items[8].ItemID = r.Potion;
        shop.Items[8].Index = catalog.Index;
        shop.Items[8].MaxQuantity = 5;
        shop.RowMaterialIndex[8] = 31;
        shop.Materials[31].ItemID = r.Shard;
        shop.Materials[31].RequiredCount = 1;
        var row = PotionExchangeUi.Inspect(unit, r, 5, catalog, 0, 5);
        Expect(row.Verified && row.Index == catalog.Index, "native");
        Expect(!guard.Observe(1, 1, row, 500) && !guard.TrySubmit(), "one frame");
        Expect(!guard.Observe(1, 2, row, 1100) && !guard.Observe(1, 2, row, 1240), "replaced shop");
        Expect(!guard.Observe(1, 2, row with { Limit = 6 }, 1550), "changing quantity");
        Expect(guard.TryReopen() && !guard.TryReopen(), "one pre-submit restart");
        Expect(!guard.Observe(1, 3, row, 2000) && guard.Observe(1, 3, row, 2450), "stable after reopen");
        Expect(guard.TrySubmit() && !guard.TrySubmit() && !guard.TryReopen(), "submit once");
        var sent = new ExchangeGuard();
        sent.Observe(1, 1, row, 0);
        Expect(sent.Observe(1, 1, row, 450) && sent.TrySubmit() && !sent.TryReopen(), "late receipt");
        shop.Materials[31].ItemID = 1;
        Expect(!PotionExchangeUi.Inspect(unit, r, 5, catalog, 0, 5).Verified, "wrong material");
        shop.Materials[31].ItemID = r.Shard;
        shop.Materials[31].RequiredCount = 2;
        Expect(!PotionExchangeUi.Inspect(unit, r, 5, catalog, 0, 5).Verified, "wrong price");
        shop.Materials[31].RequiredCount = 1;
        shop.Items[8].MaxQuantity = 4;
        Expect(!PotionExchangeUi.Inspect(unit, r, 5, catalog, 0, 5).Verified, "limit");
        shop.Items[8].MaxQuantity = 5;
        shop.Items[9] = shop.Items[8];
        Expect(!PotionExchangeUi.Inspect(unit, r, 5, catalog, 0, 5).Verified, "duplicate");
        shop.Items[9] = default;
        shop.RowMaterialIndex[8] = uint.MaxValue;
        Expect(!PotionExchangeUi.Inspect(unit, r, 5, catalog, 0, 5).Verified, "material index");
        shop.RowMaterialIndex[8] = 31;
        shop.Items[8].Index++;
        Expect(!PotionExchangeUi.Inspect(unit, r, 5, catalog, 0, 5).Verified, "wrong callback index");
        shop.Items[8].Index--;
        shop.ItemsPerRow = 2;
        shop.RowMaterialIndex[4] = 31;
        Expect(PotionExchangeUi.Inspect(unit, r, 5, catalog, 0, 5).Verified, "dual product layout");

        // Replay the CN Palace ordering. Exercise nonzero live rows as well for the
        // other dungeons so neither a fixed zero nor the Excel index can pass.
        shop = default;
        shop.ItemsPerRow = (uint)catalog.Products.Length;
        AtkValue* values = stackalloc AtkValue[3325];
        new Span<AtkValue>(values, 3325).Clear();
        unit->AtkValues = values;
        unit->AtkValuesCount = 3325;
        uint[] order = r.Dungeon == 1
            ? [20309,5673,5678,5668,5718,5723,5683,5633,15446,15448,15933,16814,16813,16815,
               48086,48087,16166,16167,20516,20519,20515,20518,20517,20520,15986,15987,16168,16169]
            : catalog.Products.Reverse().ToArray();
        int live = Array.IndexOf(order, r.Potion);
        Expect(live >= 0 && live != catalog.Index, "shop sorted independently");
        int material = 3 * live;
        void Number(int i, uint n) => values[i] = new AtkValue { Type = AtkValueType.UInt, UInt = n };
        Number(3, (uint)order.Length); Number(4, (uint)order.Length); Number(5, 1);
        for (int i = 0; i < order.Length; i++)
        {
            Number(1066+i, order[i]);
            Number(1310+i, (uint)i);
        }
        Number(700+live, 669); Number(822+live, 20);
        Number(2592+material, 2); Number(2775+material, 1);
        Number(3141+material, r.Shard); Number(3142+material, 0); Number(3143+material, 0);
        fixed (byte* potion = System.Text.Encoding.UTF8.GetBytes(r.PotionName + "\0"))
        fixed (byte* token = System.Text.Encoding.UTF8.GetBytes(r.ShardName + "\0"))
        {
            values[90+live] = new AtkValue { Type = AtkValueType.String, String = potion };
            values[1677+material] = new AtkValue { Type = AtkValueType.String, String = token };
            PotionExchangeUi.ShopRow InspectLive() => PotionExchangeUi.Inspect(unit, r, 1, catalog, 669, 2);
            var actual = InspectLive();
            Expect(actual.Verified && actual.Reason == "live-values" && actual.Index == live &&
                actual.MaterialIndex == material && actual.Limit == 2, "verified live row");
            var liveGuard = new ExchangeGuard();
            Expect(!liveGuard.Observe(1, 2, actual, 0), "wait for stable list");
            foreach (var (column, bad) in new (int, uint)[] {
                (3, 1), (4, 0), (5, 2), (1066+live, 0), (1066+(live+1)%order.Length, r.Potion),
                (1310+live, (uint)catalog.Index), (700+live, 670), (822+live, 1),
                (3141+material, 0), (3142+material, 5), (3143+material, 5),
                (2592+material, 3), (2775+material, 2) })
            {
                var old = values[column];
                Number(column, bad);
                Expect(!InspectLive().Verified, $"reject incorrect shop field {column}");
                values[column] = old;
            }
            values[90+live].String = token;
            Expect(!InspectLive().Verified, "incorrect potion name");
            values[90+live].String = potion;
            values[1677+material].String = potion;
            Expect(!InspectLive().Verified, "incorrect shard name");
            values[1677+material].String = token;
            Expect(!PotionExchangeUi.Inspect(unit, r, 3, catalog, 669, 2).Verified, "insufficient tokens");
            Expect(liveGuard.Observe(1, 2, InspectLive(), 500) && liveGuard.TrySubmit() &&
                !liveGuard.TrySubmit() && !liveGuard.TryReopen(), "submit exactly once");
            Expect(DeepDungeon.Fsd.Core.PotionExchange.Received(669, 2, 1, 689, 1), "Palace receipt");
            Number(700+live, 0); Number(2592+material, 126);
            Expect(PotionExchangeUi.Inspect(unit, r, 5, catalog, 0, 126).Verified, "zero potions, five batches");
            shop.ItemsPerRow = 1;
            shop.Items[0].ItemID = r.Potion;
            shop.Items[0].Index = catalog.Index;
            shop.Items[0].MaxQuantity = 5;
            shop.Materials[0].ItemID = r.Shard;
            shop.Materials[0].RequiredCount = 1;
            Number(2775+material, 2);
            Expect(!PotionExchangeUi.Inspect(unit, r, 5, catalog, 0, 126).Verified,
                "never use legacy offsets to override a rejected live price");
        }
        string[] labels = ["道具交换", "交换正统神典石", "制作正统魔器柄", "听取说明", "取消"];
        Expect(PotionExchangeUi.VendorChoice(labels, false) == 0 &&
            PotionExchangeUi.VendorChoice(labels, true) == 4, "video: return to vendor and cancel");
        Expect(PotionExchangeUi.VendorChoice(["取消"], true) < 0 &&
            PotionExchangeUi.VendorChoice(["道具交换", "取消", "取消"], true) < 0, "unrelated or ambiguous menu");
        long since = 0;
        Expect(!ExchangeGuard.Settled(4000, ref since, true) && !ExchangeGuard.Settled(4600, ref since, false) &&
            !ExchangeGuard.Settled(5000, ref since, true) && !ExchangeGuard.Settled(5500, ref since, false) &&
            !ExchangeGuard.Settled(6200, ref since, false) && ExchangeGuard.Settled(6300, ref since, false),
            "video: shop disappears before the vendor menu returns");
        foreach (var (have, tokens, lots) in new[] { (27,124,4), (12,125,5), (4,126,5), (0,126,5), (0,127,5) })
        {
            int received = have + lots * 20;
            Expect(DeepDungeon.Fsd.Core.PotionExchange.Batches(have,tokens,30,99,999) == lots &&
                !DeepDungeon.Fsd.Core.PotionExchange.Received(have,tokens,lots,received,tokens) &&
                !DeepDungeon.Fsd.Core.PotionExchange.Received(have,tokens,lots,have,tokens-lots) &&
                DeepDungeon.Fsd.Core.PotionExchange.Received(have,tokens,lots,received,tokens-lots),
                "logged inventory and staggered receipts");
        }
        Expect(!EntranceWindowCleanup.TimedOut(1500, 13499) && EntranceWindowCleanup.TimedOut(1500, 13500), "bounded cleanup");
        return checks;
    }

    internal static int Run()
    {
        var dataPath = Environment.GetEnvironmentVariable("FFXIV_GAME_DATA");
        if (string.IsNullOrWhiteSpace(dataPath) || !Directory.Exists(dataPath))
            throw new InvalidOperationException("Set FFXIV_GAME_DATA to the game's sqpack directory for mechanic event tests.");
        using var gameData = new Lumina.GameData(dataPath,
            new Lumina.LuminaOptions { DefaultExcelLanguage = Lumina.Data.Language.ChineseSimplified });
        MechanicRuntimeEnvironment.Initialize(gameData);

        int checks = EurekaRotationChecks.Run(gameData) + EurekaCounterChecks.Run(gameData);
        void Check(bool ok, string why) { checks++; if (!ok) throw new Exception(why); }
        var items = gameData.GetExcelSheet<Lumina.Excel.Sheets.Item>()!;
        var shops = gameData.GetExcelSheet<Lumina.Excel.Sheets.SpecialShop>()!;
        var npcs = gameData.GetExcelSheet<Lumina.Excel.Sheets.ENpcBase>()!;
        var talks = gameData.GetExcelSheet<Lumina.Excel.Sheets.CustomTalk>()!;
        foreach (uint dungeon in new uint[]{1,2,3,4})
        {
            var recipe = DeepDungeon.Fsd.Core.PotionExchange.For(dungeon)!;
            Check(DeepDungeon.Fsd.Dalamud.Runtime.Entry.PotionExchangeUi.VerifyShop(recipe, shops.GetRow(recipe.Shop)),
                $"verify token shop cost and yield {dungeon}");
            var catalog = PotionExchangeUi.ReadCatalog(recipe, shops.GetRow(recipe.Shop), id => items.GetRow(id).Name.ToString())
                ?? throw new Exception($"invalid potion shop {dungeon}");
            checks += CheckExchangeRows(recipe, catalog);
            bool linked = false;
            foreach (var link in npcs.GetRow(recipe.Npc).ENpcData)
                if (link.RowType == typeof(Lumina.Excel.Sheets.CustomTalk))
                    foreach (var s in talks.GetRow(link.RowId).Script)
                        linked |= s.ScriptArg == recipe.Shop && s.ScriptInstruction.ToString().EndsWith("_TOKEN_SHOP");
            Check(linked, $"verify NPC token shop link {dungeon}");
        }
        var mealSheet = gameData.GetExcelSheet<Lumina.Excel.Sheets.Item>()!;
        for (uint i = 1; i <= 4; i++)
        {
            var r = DeepDungeon.Fsd.Core.PotionExchange.For(i)!;
            Check(mealSheet.GetRow(r.Potion).Name.ToString() == r.PotionName &&
                  mealSheet.GetRow(r.Shard).Name.ToString() == r.ShardName &&
                  mealSheet.GetRow(r.Potion).StackSize == 999, "verify potion and shard names and stack size");
        }
        var meals = mealSheet.Where(i => i.ItemUICategory.RowId is 45 or 46 && DungeonFoodAssist.IsMeal(i)).ToArray();
        Check(meals.Length > 400 && meals.All(i => i.ItemAction.Value.Data[0] == 48 &&
            i.ItemAction.Value.Data[2] > 600 && (!i.CanBeHq || i.ItemAction.Value.DataHQ[0] == 48)),
            "meal selector verifies actual NQ and HQ action rows");
        Check(meals.Any(i => i.ItemAction.Value.Action.Value.CooldownGroup == 0),
            "native meal readiness must support items with no recast group");
        var logMessages = gameData.GetExcelSheet<Lumina.Excel.Sheets.LogMessage>()!;
        foreach (var id in new uint[] { 7961, 10269 })
            Check(logMessages.GetRow(id).Text.ToString().Contains("能够感受到强大魔物的气息"),
                $"LogMessage {id} is the dread beast entrance notice in the installed client");
        var hundredEyedName = gameData.GetExcelSheet<Lumina.Excel.Sheets.BNpcName>()!.GetRow(12212);
        var washAction = gameData.GetExcelSheet<Lumina.Excel.Sheets.Action>()!.GetRow(32732);
        var remoteEyeName = gameData.GetExcelSheet<Lumina.Excel.Sheets.BNpcName>()!.GetRow(12216);
        var remoteAbyssName = gameData.GetExcelSheet<Lumina.Excel.Sheets.BNpcName>()!.GetRow(12222);
        Check(remoteEyeName.Singular.ToString() == "正统冥鬼之眼" && remoteAbyssName.Singular.ToString() == "正统深渊",
            "client data confirms both U81–89 remote monster names");
        Check(hundredEyedName.Singular.ToString() == "正统百目妖", "client data confirms BNpcName 12212 is 正统百目妖");
        Check(washAction.Name.ToString() == "洗涤" && washAction.CastType == 2 && washAction.EffectRange == 40,
            "client data confirms Wash 32732 is a casted 40m circle");
        var at = new DateTime(2026, 12, 7, 1, 0, 0, DateTimeKind.Utc);
        MechanicActorSnapshot Actor(ulong id, uint oid, WPos p, bool player = false) => new(
            EntityId: id, OID: oid, SpawnIndex: 0, LayoutID: 0, Name: "fixture", NameID: 0,
            ObjectKind: player ? (byte)1 : (byte)2, SubKind: player ? (byte)0 : (byte)5,
            ClassJobId: player ? 35u : 0, Level: 90, Position: new(p.X, 0, p.Z), Rotation: 0, HitboxRadius: .5f,
            CurHp: 100, MaxHp: 100, ShieldPercent: 0, CurMp: 100, MaxMp: 100, IsTargetable: true,
            IsAlly: player, IsDead: false, InCombat: true, OwnerId: 0, TargetId: 1, FateId: 0, Renderflags: 0,
            EventState: 0, ModelState: 0, AnimState1: 0, AnimState2: 0, TetherId: 0, TetherTargetId: 0, Cast: null, Statuses: []);
        var player = Actor(1, 0, new(-300, -290), true);
        var boss = Actor(2, 0x3D54, new(-300, -300));
        var helper = Actor(3, 0x233C, new(-300, -300));
        var actors = new[] { player, boss, helper };
        EncounterCastStarted Cast(ulong caster, uint action, WPos? pos = null, float time = 5) => new(caster,
            new(action, true, caster, 0, pos is { } p ? new(p.X, 0, p.Z) : new(-300, 0, -300), time, false));
        MechanicEventActionEffect Effect(ulong caster, uint action, ulong target = 0) => new(caster, 1, action, target, 0, new(-300, 0, -300), 1, 1, 0, []);
        EncounterPlanningSnapshot Frame(EncounterContext ctx, ushort zone, double seconds, params MechanicFeedEvent[] events)
        {
            ctx.Update(new(at.AddSeconds(seconds), zone, (ushort)(zone - 202), 1, 2, [], [], actors) { Events = events });
            return ctx.Capture() ?? throw new Exception("U encounter snapshot missing");
        }
        // PT86, 2026-12-25. Original destination was reported safe (+0.918m).
        var kama = Actor(6, 18733, new(305.623f, -354.574f)) with { NameID = 14204, Rotation = -66.273f * MathF.PI / 180 };
        var hitPoint = new WPos(300.69373f, -350.93982f);
        var kickHeading = -76.853f * MathF.PI / 180;
        var kick = new EncounterCastStarted(6, new(43132, true, 6, kickHeading, kama.Position, 3, false));
        EncounterHazard Kick(MechanicActorSnapshot enemy)
        {
            var zone = new EncounterContext();
            zone.Update(new(at, 1289, 1040, 1, 0, [], [], [player with { Position = new(hitPoint.X, 0, hitPoint.Z) }, enemy])
                { Events = [kick] });
            return zone.CaptureOrdinary()!.Hazards.Single(h => h.ActionId == 43132);
        }
        var danger = Kick(kama);
        Check(danger.Shape.Contains(hitPoint) && danger.Shape.Contains(new(299.855f, -353.201f)),
            "PT86 Kama kick covers both start and lethal landing");
        var origin = new WPos(kama.Position.X, kama.Position.Z);
        var axis = kickHeading.Radians().ToDirection();
        var forward = origin + axis * 2.5f;
        Check(danger.Shape.Contains(new(311, -354)) && danger.Shape.Contains(origin - axis * 10) &&
            !danger.Shape.Contains(origin - axis * 12), "PT86 covers rear sweep with a finite retreat");
        Check(!danger.Shape.Contains(forward + axis.OrthoL() * 6) && !danger.Shape.Contains(forward - axis.OrthoL() * 6)
            && danger.Shape.Contains(forward + axis.OrthoL() * 4.1f), "PT84/85 widen the kick, keep both forward flanks");
        var pair = new EncounterContext();
        EncounterPlanningSnapshot? KamaFrame(double t, MechanicActorSnapshot enemy, params MechanicFeedEvent[] events)
        {
            pair.Update(new(at.AddSeconds(t), 1289, 1040, 1, 0, [],
                [], [player with { Position = new(hitPoint.X, 0, hitPoint.Z) }, enemy]) { Events = events });
            return pair.CaptureOrdinary();
        }
        var kamaStart = KamaFrame(0, kama, kick)!;
        var kamaFeet = new Vector2(hitPoint.X, hitPoint.Z);
        var plan = new NavigationPlanner().Plan(new(at, kamaFeet, kamaFeet, .1f, 6,
            new EncounterTerrainGrid(kamaStart, CancellationToken.None), kamaStart)
        {
            PlayerId = 1, Observation = new(kamaFeet, Vector2.Zero, at, NavigationMotion.Instant),
            IntervalBudget = null
        }, CancellationToken.None);
        Check(plan is { Kind: EncounterRouteKind.Ready, PredictedHits: 0 } && plan.Points.Length > 1,
            $"PT86 escape available ({plan.Reason}/{plan.PredictedHits})");
        CheckFloorRetry();
        // PT46, 2027-01-02. A completed local route was reused for 1,360 frames.
        void CheckFloorRetry()
        {
            Vector2 here = new(258.45676f, -216.12688f);
            var corridor = kamaStart with { Territory = 1285, ArenaCenter = new(255, -210), Hints = null,
                Hazards = [new(new SDCircle(new(286, -216), 5), default, EncounterHazardKind.Persistent)] };
            var old = new EncounterRoute(0, at.AddSeconds(-6), EncounterRouteKind.Ready,
                [new(new(280.44f,-216.33f), 0), new(here, 2.9)], 0, 0, 9000, "auto-sipp-search-segment-pull");
            var request46 = new EncounterRouteRequest(corridor, at, 1, here, new(191.51f,-209.51f), 2, 6, default)
            {
                Observation = new NavigationObservation(here, Vector2.Zero, at, NavigationMotion.Instant),
                Continuation = old, ContinuationIndex = 1,
                IntervalBudget = new(9000, TimeSpan.FromSeconds(3))
            };
            var planner46 = new EncounterHintPlanner();
            var resumed = planner46.Plan(request46, CancellationToken.None);
            Console.WriteLine($"PT46 {resumed.Reason} {resumed.Points.Length} {resumed.Points.LastOrDefault().Position}");
            Check(resumed.OriginUtc == at && !resumed.ProjectedDeath && resumed.PredictedHits == 0 &&
                resumed.Points.Any(p => p.Position.X < here.X - 1), "PT46 resume towards distant chest");
            var sudden = new EncounterHazard(new SDCircle(new(here.X - 4, here.Y), 3),
                at.AddSeconds(2), EncounterHazardKind.Impact);
            var step = new NavigationCommand(NavigationCommandKind.Move, here - new Vector2(5,0));
            Check(resumed.GuardFloorRetry && !NavigationPlanner.CanStart(resumed, request46.Observation!.Value,
                step, corridor with { Hazards = [sudden] }, null, 6, .1, corridor),
                "PT46 stop before a new telegraph covering the next step");
            Check(NavigationPlanner.CanStart(resumed, request46.Observation!.Value, step, corridor, null, 6, .1, corridor),
                "PT46 a distant rear hazard should not block forward travel");
            var overFeet = new EncounterHazard(new SDCircle(new(here.X,here.Y), 3),at.AddSeconds(2), EncounterHazardKind.Impact);
            var escape = new EncounterHintPlanner().Plan(request46 with
                { Snapshot = corridor with { Hazards = [overFeet] } }, CancellationToken.None);
            Check(escape.Kind == EncounterRouteKind.Ready && escape.PredictedHits == 0 &&
                escape.Points.Any(p => Vector2.Distance(here,p.Position) >= 3.6f),
                "PT46 do not trap a player who must escape");
            var wall = new EncounterHazard(new SDCircle(new(here.X - 4, here.Y), 3),
                at.AddSeconds(8), EncounterHazardKind.Impact);
            var blocked = new EncounterHintPlanner().Plan(request46 with { Snapshot = corridor with { Hazards = [wall] } }, CancellationToken.None);
            Check(blocked.Kind == EncounterRouteKind.Ready && blocked.PredictedHits == 0, "PT46 safe wait or detour");
            for (int i = 1; i < blocked.Points.Length; i++)
            {
                var a = blocked.Points[i-1];
                var b = blocked.Points[i];
                for (int j = 0; j <= 100 && a.Seconds + (b.Seconds-a.Seconds)*j/100 <= 8; ++j)
                {
                    var point = Vector2.Lerp(a.Position,b.Position,j/100f);
                    if (wall.Shape.Distance(new(point.X,point.Y)) < EncounterHintPlanner.HintMargin - .001f)
                        throw new Exception("PT46 retry crossed a pending AOE");
                }
            }
            // A telegraphed donut completely encloses the player. No direct
            // restart through the ring, even if its impact is several seconds away.
            var ring = new EncounterHazard(new SDDonut(new(here.X, here.Y), 2, 9),
                at.AddSeconds(5), EncounterHazardKind.Impact);
            var enclosed = new EncounterHintPlanner().Plan(request46 with
                { Snapshot = corridor with { Hazards = [ring] } }, CancellationToken.None);
            Check(enclosed.PredictedHits == 0 && enclosed.Points.All(p => p.Seconds > 5 ||
                Vector2.Distance(here, p.Position) <= 2 - EncounterHintPlanner.HintMargin + .001f),
                "PT46 wait inside safe pocket");
            var wait = old with { OriginUtc = at, Points = [new(here, 0), new(here, 2) { CommandVelocity = Vector2.Zero },
                new(here - new Vector2(3,0), 2.5)] };
            var waiting = new EncounterHintPlanner().Plan(request46 with
                { Continuation = wait, ContinuationIndex = 0 }, CancellationToken.None);
            Check(ReferenceEquals(waiting, wait), "PT46 keep an intentional safe wait");
            var stuck = old with { OriginUtc = at, Points = [new(here, 0), new(here - new Vector2(12,0), 2)] };
            var slowPlanner = new EncounterHintPlanner();
            for (var i = 0; i <= 10; ++i)
            {
                var time = at.AddMilliseconds(i*100);
                var sampled = slowPlanner.Plan(request46 with { Continuation = stuck, ContinuationIndex = 0,
                    Now = time, Observation = new(here, Vector2.Zero, time, NavigationMotion.Instant) }, CancellationToken.None);
                Check(i < 10 ? ReferenceEquals(sampled, stuck) : sampled.OriginUtc == time && sampled.PredictedHits == 0,
                    $"PT46 retry only after one second without progress ({i})");
            }
            var locked = new EncounterHintPlanner().Plan(request46 with {
                Observation = request46.Observation!.Value with { MovementLocked = true } }, CancellationToken.None);
            Check(locked.Points.All(p => p.Position == here), "PT46 respect movement lock");
        }
        for (double t = 3; t <= 5.15; t += .05)
        {
            var a = plan.Points.Last(p => p.Seconds <= t);
            var b = plan.Points.FirstOrDefault(p => p.Seconds > t, a);
            var sampleFeet = b.Seconds > a.Seconds ? Vector2.Lerp(a.Position, b.Position, (float)((t-a.Seconds)/(b.Seconds-a.Seconds))) : a.Position;
            var flank = new WPos(sampleFeet.X, sampleFeet.Y);
            Check(!danger.Shape.Contains(flank) && (flank-origin).Length() < 10.75f &&
                (flank-origin).Dot(axis.OrthoL()) * (hitPoint-origin).Dot(axis.OrthoL()) > 0,
                $"PT86 stays on the near flank through sweep at {t} ({flank})");
        }
        var sweeping = KamaFrame(3, kama with { Rotation = 0 }, Effect(6,43132))!;
        Check(sweeping.Hazards.Single() is { ActionId: 43131 } tail &&
            ReferenceEquals(kamaStart.Hazards.Single().Shape,tail.Shape) && EncounterHintEvaluator.Active(tail,at.AddSeconds(5.134),0)
            && CoordPipeline.YieldToHazard(null, sweeping, kama.Position), "PT86 locks heading and movement through latest observed tail");
        Check(KamaFrame(5.14, kama, Effect(6,43131)) == null, "PT86 releases on tail receipt");
        KamaFrame(6, kama, kick);
        Check(KamaFrame(7, kama, new EncounterCastCancelled(6,43132)) == null, "PT86 interrupted cast");
        KamaFrame(8, kama with { Cast = kick.Cast }, kick);
        Check(KamaFrame(11.05, kama) != null && KamaFrame(13.9, kama) == null, "PT86 cast sample gap and missing receipts");
        KamaFrame(14, kama, kick);
        Check(KamaFrame(15, kama with { IsDead = true }) == null, "PT86 dead caster releases movement");
        Check(!Kick(kama with { NameID = 1 }).Shape.Contains(hitPoint), "Kama clearance is scoped to the caster");
        Check(DungeonFoodAssist.NearHazard([danger], hitPoint) && !DungeonFoodAssist.NearHazard([danger], new(320, -354)),
            "food waits for a nearby hazard, not a distant one");
        // PT50 wind starts, 2026-12-23. Reconstruct six opening snapshots
        // (including both wipes) with the observed chase geometry and timers.
        void CheckWind(float x, float z, float vx, float vz, float left, float cx, float cz, double chaseIn, float wind)
        {
            var pt = new EncounterContext();
            var me = player with { Position = new(x, 0, z), Statuses = left > 0
                ? [new(0, 567, 0, 1, left), new(1, 4625, 0, 1, 0)] : [] };
            var ptBoss = Actor(2, 0x4872, new(-300, -300));
            pt.Update(new(at, 1285, 0, 1, 2, [], [], [me, ptBoss, helper])
                { Events = [Cast(2, 43531), new MechanicEventMapEffect(1, 0x00020001), Cast(3, 43538, null, wind)] });
            var snap = pt.Capture() ?? throw new Exception("PT50 snapshot missing");
            EncounterChaser[] chasers = chaseIn > 0
                ? [new(1, new(x, z), new(cx, cz), 5, 5, 5, 3, at.AddSeconds(chaseIn), 2.1)] : [];
            snap = snap with { Chasers = chasers, ChasingHazards = chasers };
            var request = new EncounterRouteRequest(snap, at, 1, new(x,z), new(-300,-300), 30.67f, 5,
                new Vector2(vx, vz) / 5) { Observation = new NavigationObservation(new(x,z), new(vx,vz), at, NavigationMotion.Instant) };
            var planner = new EncounterHintPlanner();
            var route = planner.Plan(request, CancellationToken.None);
            Console.WriteLine($"PT50 {x} {planner.SearchExit} hits={route.PredictedHits} lethal={route.ProjectedDeath} " +
                string.Join(" ", route.Points.Select(p => $"{p.Seconds:F2}@{p.Position.X+300:F1},{p.Position.Y+300:F1}")));
            Check(snap.Knockbacks.Length == 1 && snap.Residence?.RequiresImmunityAt != null, "PT50 wind mechanics loaded");
            Check(route.Kind == EncounterRouteKind.Ready && !route.ProjectedDeath && route.PredictedHits == 0,
                $"PT50 wind {x} should survive chase, sand and wind");
            if (chaseIn == 0)
            {
                // Same crossing at two speeds. Never report a safe plan if the
                // player cannot possibly register rock contact before expiry.
                var rock = new Vector2(-303.5f, -290.5f);
                var sand = new Vector2(-303.5f, -286.5f);
                var late = request with { Position = sand, Goal = rock, GoalRadius = 0, Snapshot = snap with
                {
                    Knockbacks = [], Residence = snap.Residence! with
                    {
                        RequiresImmunityAt = null, InitialDeadline = at.AddSeconds(1.25),
                        StatusPresent = true, InitialActive = true, InitialSafeContact = 0, WindImmune = true
                    }
                }};
                var escape = new EncounterHintPlanner().Plan(late, CancellationToken.None);
                Check(!escape.ProjectedDeath && escape.PredictedHits == 0 && escape.Points.Length > 1,
                    "PT50 return to nearby rock during the final 1.25s");
                var slow = new EncounterHintPlanner().Plan(late with { Speed = 1 }, CancellationToken.None);
                Check(slow.ProjectedDeath, "PT50 expired sand must remain lethal after a later reset");
            }
        }
        CheckWind(-293.247f,-290.71f,.624f,5.122f,3.967f,-299.458f,-304.494f,.335,7.766f);
        CheckWind(-294.742f,-309.956f,0,0,0,0,0,0,7.987f);
        CheckWind(-291.005f,-293.979f,4.998f,-.649f,2.644f,-299.489f,-305.562f,.443,7.989f);
        CheckWind(-293.682f,-309.152f,0,0,0,0,0,0,7.987f);
        CheckWind(-290.319f,-296.112f,-2.059f,4.731f,3.232f,-299.458f,-305.562f,.438,7.988f);
        CheckWind(-288.401f,-300.952f,-1.065f,-5.905f,0,-303.578f,-290.547f,.522,7.973f);
        CheckWind(-291.895f,-293.796f,-2.295f,5.544f,0,-299.519f,-305.501f,.496,7.976f);
        // PT50, 2027-01-02. Following the final chase, sand expired 0.39s before wind.
        void CheckReturn(Vector2 feet, Vector2 velocity, float speed, float left, float wind)
        {
            var pt = new EncounterContext();
            var me = player with { Position = new(feet.X, 0, feet.Y),
                Statuses = [new(0, 567, 0, 1, left), new(1, 4625, 0, 1, 0)] };
            pt.Update(new(at, 1285, 0, 1, 2, [], [], [me, Actor(2, 0x4872, new(-304,-294)), helper])
                { Events = [Cast(2, 43531), new MechanicEventMapEffect(1, 0x00020001), Cast(3, 43538, null, wind)] });
            var snap = pt.Capture()!;
            var request = new EncounterRouteRequest(snap, at, 1, feet, new(-304,-294), 30.67f, speed, velocity/speed)
                { Observation = new NavigationObservation(feet, velocity, at, NavigationMotion.Instant) };
            var planner = new EncounterHintPlanner();
            var route = planner.Plan(request, CancellationToken.None);
            Console.WriteLine($"PT50 return {feet} {planner.SearchExit} {route.Reason} {route.ProjectedDeath} " +
                string.Join(" ", route.Points.Select(p => $"{p.Seconds:F2}@{p.Position.X:F1},{p.Position.Y:F1}")));
            Check(route.Kind == EncounterRouteKind.Ready && !route.ProjectedDeath && route.PredictedHits == 0 &&
                route.Points.Length >= 2, "PT50 after last chase: safe reset before wind");
            var target = route.Points[^1].Position;
            Check(snap.Residence!.UnsafeRegion.Distance(new(target.X,target.Y)) >= EncounterHintPlanner.HintMargin &&
                route.Points[^2].Seconds < left, "PT50 stop on rock pending status removal");
            var arrival = at.AddSeconds(route.Points[^2].Seconds);
            var onRock = request with { Now = arrival, Position = target, Continuation = route,
                Observation = new(target,Vector2.Zero,arrival,NavigationMotion.Instant),
                Snapshot = snap with { CapturedAt = arrival, Residence = snap.Residence with
                    { InitialSafeContact = .12, WindImmune = false } } };
            var pending = planner.Plan(onRock, CancellationToken.None);
            Check(pending.Points.Length >= 2 && pending.Points.All(p => Vector2.Distance(p.Position,target) < .01f),
                "PT50 do not leave rock before receipt");
            var clearedAt = arrival.AddSeconds(.2);
            var clear = onRock with { Now = clearedAt, Observation = onRock.Observation!.Value with { At = clearedAt },
                Continuation = pending, Snapshot = onRock.Snapshot with { CapturedAt = clearedAt,
                    Residence = onRock.Snapshot.Residence! with { StatusPresent = false,
                        InitialActive = false, InitialDeadline = DateTime.MaxValue, InitialSafeContact = .32 } } };
            var reenter = planner.Plan(clear, CancellationToken.None);
            Console.WriteLine($"PT50 reenter {planner.SearchExit} {reenter.Reason} {reenter.ProjectedDeath} " +
                string.Join(" ", reenter.Points.Select(p => $"{p.Seconds:F2}@{p.Position.X:F1},{p.Position.Y:F1}")));
            Check(!reenter.ProjectedDeath && reenter.PredictedHits == 0 &&
                reenter.Points.Any(p => snap.Residence.UnsafeRegion.Distance(new(p.Position.X,p.Position.Y)) < -.6f),
                "PT50 after receipt can acquire wind immunity");
        }
        CheckReturn(new(-311.4491f,-292.24408f),new(.809f,-1.281f),5.04f,2.683f,3.077f);
        CheckReturn(new(-310.32578f,-293.1729f),new(1.634f,-4.768f),5.04f,2.217f,2.610f);
        CheckReturn(new(-309.937f,-295.037f),new(.399f,-4.904f),4.92f,1.601f,1.994f);
        var ctx = new EncounterContext();
        var snapshot = Frame(ctx, 1099, 0, Cast(3, 31478));
        Check(snapshot.Hazards.Single().Shape.Contains(new(-300, -300)) && !snapshot.Hazards.Single().Shape.Contains(new(-289, -300)), "U10 mine has observed 10m footprint");
        Check(snapshot.Hazards.Single().Activation == at.AddSeconds(5.3), "native cast finish convention retained");
        Check(Frame(ctx, 1099, 1, new EncounterCastCancelled(3, 31478)).Hazards.Length == 0, "cancel removes observed cast");
        Check(Frame(ctx, 1099, 2, Cast(3, 31479)).Hazards.Single().Shape.Contains(new(-281, -300)), "U10 explosive force retains 20m exclusion");
        Check(Frame(ctx, 1099, 3, Effect(3, 31479)).Hazards.Length == 0, "action effect retires cast");

        // Pull protection suppresses pull-driven movement and still forecasts the steel follow-up.
        var knight = Actor(5, 0x3D1E, new(-300, -300));
        var floor = new EncounterContext();
        floor.Update(new(at, 1102, 900, 1, 0, [], [], [player, knight])
            { EurekaDisplacementProtected = true, Events = [Cast(5, 32413, new(-300, -300), 5)] });
        var floorSnapshot = floor.CaptureOrdinary() ?? throw new Exception("U31-39 ordinary floor snapshot missing");
        var steel = floorSnapshot.Hazards.Single(h => h.ActionId == 32412);
        Check(!floorSnapshot.Hazards.Any(h => h.ActionId == 32413) && steel.Geometry is { Kind: "circle", OuterRadius: 6 } &&
            Math.Abs((steel.Activation - at.AddSeconds(5.45)).TotalMilliseconds) < 1,
            "U31-39 knight pull does not trigger movement and forecasts its immediate 6m steel follow-up");

        // F25, 22:47:49–55. No displacement protection was published on this territory.
        var knight25 = Actor(5, 0x3DE1, new(298.60376f, -177.66083f));
        var ordinary25 = new EncounterContext();
        EncounterPlanningSnapshot? On25(double seconds, params MechanicFeedEvent[] events)
        {
            ordinary25.Update(new(at.AddSeconds(seconds), 1101, 899, 1, 0, [], [], [player, knight25])
                { Events = events });
            return ordinary25.CaptureOrdinary();
        }
        var pull25 = On25(0, Cast(5, 32413, new(298.60376f, -177.66083f)))!;
        Check(pull25.Hazards is [{ ActionId: 32412, Geometry.OuterRadius: 6 }],
            "F25 ignores the 15m pull but forecasts the swing");
        var safe25 = new Vector2(300.125f, -185.4f);
        Check(EurekaFloorEscape.ShouldOwnMovement(pull25, safe25, at, false) &&
            EurekaFloorEscape.HoldOutsideSwing(pull25, safe25) &&
            !EurekaFloorEscape.HoldOutsideSwing(pull25, new(300.125f,-180.66f)),
            "F25 avoids at 3.4m without fleeing the pull at 7.9m");
        var afterPull = On25(5.32, Effect(5,32413))!;
        Check(EurekaFloorEscape.ShouldOwnMovement(afterPull, new(300.125f,-196.57611f), at.AddSeconds(5.32), false)
            && !EurekaFloorEscape.HoldOutsideSwing(afterPull, new(299.6266f,-181.92f)),
            "F25 must not pursue from 19m back to the recorded 4.3m death position");
        Check(On25(6.3) is { } delayed && EurekaFloorEscape.ShouldOwnMovement(delayed, safe25, at.AddSeconds(6.3), false),
            "F25 hold persists past predicted activation until a real result");
        Check(On25(6.4, Effect(5,32412)) == null, "F25 actual swing releases pursuit");
        On25(7, Cast(5,32413));
        Check(On25(8, new EncounterCastCancelled(5,32413)) == null, "F25 cancel clears swing");
        On25(9, Cast(5,32413));
        Check(On25(17) == null, "F25 lost effect cannot hold forever");
        On25(18, Cast(5,32413));
        Check(On25(23.297, new EncounterCastCancelled(5,32413))?.Hazards is [{ ActionId: 32412 }],
            "F25 cast bar disappearing 3ms early must not release the swing");
        Check(On25(23.35, new EncounterActorRemoved(5)) == null, "removed knight releases immediately");

        boss = boss with { OID = 0x3E77 };
        var dragon = Actor(4, 0x3E78, new(-300, -330));
        actors = [player, boss, helper, dragon]; ctx = new();
        snapshot = Frame(ctx, 1100, 0, Effect(4, 32552));
        Check(snapshot.Hazards.Single().Activation == at.AddSeconds(9.6), "U20 dragon prediction precedes helper cast");
        Check(snapshot.Hazards.Single().Shape.Contains(new(-300, -300)), "U20 dragon projected from outer wall to arena");
        Check(Frame(ctx, 1100, 9.6, Effect(3, 32864)).Hazards.Length == 0, "U20 real helper hit consumes wave");

        boss = boss with { OID = 0x3D9A };
        var head = Actor(4, 0x3D9B, new(-310, -300)) with { AnimState1 = 1 };
        actors = [player, boss, helper, head]; ctx = new();
        snapshot = Frame(ctx, 1101, 0, Cast(2, 31846, new(-300, -320), 6));
        var line = snapshot.Hazards.Single(h => h.ActionId == 31846);
        Check(line.Geometry is { Kind: "rect", HalfWidth: 8 },
            "U30 wing telegraph exposes its forecast axis for early lateral evasion");

        snapshot = Frame(ctx, 1101, 1, new MechanicEventIcon(197, 1, 1), Cast(3, 31847, new(-300, -290), 2));
        Check(snapshot.ChasingHazards is [{ Remaining: 5, StepDistance: 6, Radius: 6 }], "U30 chase is counterfactual trajectory hazard");
        Check(snapshot.Hazards.Any(h => h.SourceId == 4 && h.Shape.Contains(new(-310, -295))), "U30 moving head retains 6m forward lookahead");
        snapshot = Frame(ctx, 1101, 2.3, Effect(3, 31847, 1));
        Check(snapshot.ChasingHazards is [{ Remaining: 4, NextStepDistance: 6 }], "U30 real hit advances the sequence");
        for (int i = 0; i < 4; i++) snapshot = Frame(ctx, 1101, 4.3 + 2 * i, Effect(3, 31848, 1));
        Check(snapshot.ChasingHazards.Length == 0, "U30 fifth hit ends chase without stale kiting");

        boss = boss with { OID = 0x3D1D, Position = new(-600, 0, -300) };
        player = player with { Position = new(-600, 0, -290) }; actors = [player, boss, helper]; ctx = new();
        snapshot = Frame(ctx, 1102, 0, Cast(2, 31467, new(-600, -300)));
        Check(snapshot.Knockbacks is [{ Source.Distance: 15 }] && snapshot.Hazards.Any(h => h.Shape is SDInvertedCircle), "U40 knockback and near-center staging retained");
        snapshot = Frame(ctx, 1102, 6, Effect(2, 31467), Cast(2, 31468, new(-600, -300)));
        snapshot = Frame(ctx, 1102, 11);
        Check(snapshot.EurekaTwister is { NewTwisters.Length: 0 }, "U40 late cast opens its dedicated twister movement window");

        // One encounter and one navigation controller across every repetition.
        var twisterContext = new EncounterContext();
        var twisterNavigation = new EurekaBoss40Navigation();
        var originalPlayer = player;
        var feet = new Vector2(-596.5f, -297.5f);
        var twisterOrigin = new WPos(feet.X, feet.Y);
        var castStart = Cast(2, 31468, new(-600, -300), 4.7f);
        var previousStartsAt = DateTime.MinValue;
        var priorTwisters = new List<MechanicActorSnapshot>();
        NavigationCommand? TwisterStep(EncounterPlanningSnapshot current, Vector2 position) =>
            twisterNavigation.Step(current, new(position, Vector2.Zero, current.CapturedAt, NavigationMotion.Instant), -Vector2.UnitX);

        player = player with { Position = new(feet.X, 0, feet.Y) };
        actors = [player, boss, helper];
        Frame(twisterContext, 1102, 0, Cast(2, 31463, twisterOrigin));
        for (int round = 1; round <= 7; ++round)
        {
            double startAt = 24 + (round - 1) * 29;
            double moveAt = startAt + 2.36;
            player = player with { Position = new(feet.X, 0, feet.Y) };
            boss = boss with { Cast = castStart.Cast };
            actors = [player, boss, helper, .. priorTwisters];
            snapshot = round == 5 ? Frame(twisterContext, 1102, startAt) : Frame(twisterContext, 1102, startAt, castStart);
            Check(snapshot.EurekaTwister == null, $"U40 round {round} does not move at cast start");

            boss = boss with { Cast = castStart.Cast with { ElapsedTime = (float)(moveAt - startAt - .05) } };
            actors = [player, boss, helper, .. priorTwisters];
            Check(Frame(twisterContext, 1102, moveAt - .05).EurekaTwister == null,
                $"U40 round {round} does not start before its movement window");
            boss = boss with { Cast = castStart.Cast with { ElapsedTime = (float)(moveAt - startAt) } };
            actors = [player, boss, helper, .. priorTwisters];
            snapshot = Frame(twisterContext, 1102, moveAt);
            Check(snapshot.EurekaTwister is { NewTwisters.Length: 0 } window && window.StartsAt > previousStartsAt,
                $"U40 round {round} opens its own window and ignores previous twisters");
            previousStartsAt = snapshot.EurekaTwister!.StartsAt;
            var move = TwisterStep(snapshot, feet);
            Check(move is { Kind: NavigationCommandKind.Move }, $"U40 round {round} takes control before cast completion");

            var heading = Vector2.Normalize(move!.Value.Target - feet);
            var twister = Actor((ulong)(100 + round), 0x1E8910, twisterOrigin);
            boss = boss with { Cast = null };
            var mid = feet + heading;
            player = player with { Position = new(mid.X, 0, mid.Y) };
            actors = [player, boss, helper, .. priorTwisters];
            snapshot = Frame(twisterContext, 1102, startAt + 4.71);
            Check(TwisterStep(snapshot, mid) == move, $"U40 round {round} keeps the same direction when the cast bar disappears");
            actors = [player, boss, helper, .. priorTwisters, twister];
            snapshot = Frame(twisterContext, 1102, startAt + 4.9, Effect(2, 31468));
            Check(TwisterStep(snapshot, mid) == move, $"U40 round {round} keeps the same direction while inside the new twister");
            var safe = feet + 3.2f * heading;
            player = player with { Position = new(safe.X, 0, safe.Y) };
            actors = [player, boss, helper, .. priorTwisters, twister];
            snapshot = Frame(twisterContext, 1102, startAt + 5.1);
            Check(TwisterStep(snapshot, safe) is { Kind: NavigationCommandKind.Wait }, $"U40 round {round} stops outside the new twister");

            // Leave an older twister elsewhere in the arena. It must not stop the next escape before a new spawn.
            priorTwisters.Add(twister with { Position = new(-610 - round, 0, -299) });
        }
        // Dive-followup twisters use the same movement through the cast/spawn gap.
        var diveContext = new EncounterContext();
        var dive = Cast(2, 31471, new(-600, -300), 4.7f);
        boss = boss with { Cast = dive.Cast };
        actors = [player, boss, helper];
        Check(Frame(diveContext, 1102, 0, dive).EurekaTwister == null, "U40 dive keeps the first half free");
        boss = boss with { Cast = dive.Cast with { ElapsedTime = 2.36f } };
        actors = [player, boss, helper];
        var diveWindow = Frame(diveContext, 1102, 2.36).EurekaTwister;
        Check(diveWindow is { ActionId: 31471 }, "U40 dive starts its twister run at midpoint");
        boss = boss with { Cast = null };
        actors = [player, boss, helper];
        Check(Frame(diveContext, 1102, 4.8, Effect(2, 31471)).EurekaTwister is { ActionId: 31471 },
            "U40 dive keeps the same window after the impact");
        player = originalPlayer;
        boss = boss with { Cast = null };
        actors = [player, boss, helper];
        ctx.Update(new(at.AddSeconds(51), 1102, 900, 1, 2, [], [], actors) { EurekaDisplacementProtected = true,
            Events = [Cast(2, 31467, new(-600, -300))] });
        snapshot = ctx.Capture() ?? throw new Exception("U40 protected encounter snapshot missing");
        Check(snapshot.Knockbacks.Length == 0 && snapshot.Hazards.Any(h => h.Shape is SDInvertedCircle),
            "U40 protection removes knockback movement but preserves the yellow-circle resolution");

        boss = boss with { OID = 0x3D9C, Position = new(-300, 0, -300) }; actors = [player, boss, helper]; ctx = new();
        snapshot = Frame(ctx, 1103, 0, Cast(2, 31851));
        Check(snapshot.Hazards.Length == 2 && snapshot.Hazards[0].Shape.Contains(new(-300, -300)) && !snapshot.Hazards[1].Shape.Contains(new(-300, -300)), "U50 first circle then donut");
        Check(Frame(ctx, 1103, 5.3, Effect(2, 31851)).Hazards.Length == 1, "U50 first impact consumes only first voice");
        Check(Frame(ctx, 1103, 8.3, Effect(2, 31853)).Hazards.Length == 0, "U50 followup completion clears voice");

        // 2026-12-10 12:15:32-37 (+08): actual player/Boss feet and cast time from the 41-50 failure.
        var tethered = Actor(1, 0, new(-293, -289.5f), true);
        var chimera = Actor(2, 0x3D9C, new(-299.03113f, -292.34766f)) with { HitboxRadius = 6 };
        var chargeTarget = new WPos(tethered.Position.X, tethered.Position.Z);
        var bossStart = new WPos(chimera.Position.X, chimera.Position.Z);
        var exit = new WPos(-283.5f, -291);
        var effectAt = at.AddSeconds(4.967);
        foreach (var (action, first, second) in new (uint Charge, uint First, uint Second)[]
            { (31855, 32807, 32806), (31856, 32806, 32807) })
        {
            var fight = new EncounterContext();
            var start = Cast(chimera.EntityId, action, chargeTarget, 4.7f);
            start = start with { Cast = start.Cast with { TargetId = tethered.EntityId } };
            EncounterPlanningSnapshot ChargeFrame(double seconds, MechanicActorSnapshot actualBoss, params MechanicFeedEvent[] signals)
            {
                fight.Update(new(at.AddSeconds(seconds), 1103, 901, tethered.EntityId, chimera.EntityId, [], [],
                    [tethered, actualBoss, helper]) { Events = signals });
                return fight.Capture() ?? throw new Exception("U50 charge encounter missing");
            }
            var casting = chimera with { Cast = start.Cast, ModelState = 4 };
            var beforeCharge = ChargeFrame(0, casting, start);
            var circle = beforeCharge.Hazards.Single();
            Check(circle.ActionId == action && circle.Shape.Contains(chargeTarget) && !circle.Shape.Contains(exit) &&
                Math.Abs((circle.Activation - at).TotalSeconds - 5) < .001,
                $"U50 {action}: actual death position is unsafe; local target leaves the 15m circle by cast finish");

            var me = new Vector2(chargeTarget.X, chargeTarget.Z);
            var center = new Vector2(bossStart.X, bossStart.Z);
            EncounterRoute Plan(EncounterPlanningSnapshot snapshot, DateTime now, Vector2 from, Vector2 goal) =>
                new NavigationPlanner().Plan(new(now, from, goal, 31, 6, null, snapshot)
                {
                    PlayerId = tethered.EntityId,
                    Observation = new(from, Vector2.Zero, now, NavigationMotion.Instant),
                    IntervalBudget = null // Same uncapped interval search as the production navigation worker.
                }, CancellationToken.None);
            Vector2 FeetAt(EncounterRoute route, DateTime time)
            {
                double seconds = (time - route.OriginUtc).TotalSeconds;
                var left = route.Points.Last(p => p.Seconds <= seconds);
                var right = route.Points.FirstOrDefault(p => p.Seconds > seconds, left);
                return right.Seconds > left.Seconds ? Vector2.Lerp(left.Position, right.Position,
                    (float)((seconds - left.Seconds) / (right.Seconds - left.Seconds))) : left.Position;
            }
            var route = Plan(beforeCharge, at, me, center);
            Check(route is { Kind: EncounterRouteKind.Ready, PredictedHits: 0 } && route.Points.Length >= 2,
                $"U50 {action}: real-distance regression produces a zero-hit plan, got {route.Reason}/{route.PredictedHits}");
            var chargeFeet = FeetAt(route, effectAt);
            Check(EncounterHazardRules.Clearance(circle, chargeFeet) >= 0 &&
                beforeCharge.Arena.Contains(new WPos(chargeFeet.X, chargeFeet.Y) - beforeCharge.ArenaCenter),
                $"U50 {action}: at live hit time the planned feet are outside 15m with clearance and still in the arena ({chargeFeet})");
            Check(ChargeFrame(4, casting with { ModelState = 5 }).Hazards is [{ ActionId: var pending }] && pending == action,
                $"U50 {action}: model-state change during cast does not request an early return");

            var landed = chimera with { Position = new(exit.X, 0, exit.Z), ModelState = 5 };
            var hit = Effect(chimera.EntityId, action, tethered.EntityId) with { ReceivedAt = effectAt };
            Check(ChargeFrame(5.02, chimera with { ModelState = 4 }, hit).Hazards.Length == 0 &&
                ChargeFrame(5.95, chimera).Hazards.Length == 0,
                $"U50 {action}: discard the tether on charge receipt and wait for the boss to land before forecasting voices");
            var afterLanding = ChargeFrame(6.02, landed, hit with { ReceivedAt = effectAt.AddSeconds(.5) });
            var following = afterLanding.Hazards;
            Check(following.Length == 2 && following[0].ActionId == first && following[1].ActionId == second &&
                following[0].Activation == effectAt.AddSeconds(3.1) && following[1].Activation == effectAt.AddSeconds(6.2),
                $"U50 {action}: charge voices have the correct order and don't rebase to a duplicate effect");
            Check(following.Single(h => h.ActionId == 32807).Shape.Contains(exit) &&
                !following.Single(h => h.ActionId == 32806).Shape.Contains(exit) &&
                following.Single(h => h.ActionId == 32806).Shape.Contains(bossStart),
                $"U50 {action}: both voices are centered on the boss's landing rather than its cast origin");
            var landingFeet = new Vector2(exit.X, exit.Z);
            var followRoute = Plan(afterLanding, at.AddSeconds(6.02), landingFeet, landingFeet);
            Check(followRoute is { Kind: EncounterRouteKind.Ready, PredictedHits: 0 } && followRoute.Points.Length >= 2 &&
                following.All(h => EncounterHazardRules.Clearance(h, FeetAt(followRoute, h.Activation)) >= 0),
                $"U50 {action}: the same planner can meet both post-charge voice deadlines ({followRoute.Reason}/{followRoute.PredictedHits})");
            var unchanged = ChargeFrame(7, landed, Effect(helper.EntityId, first));
            Check(unchanged.Hazards.Length == 2 && unchanged.HasSameMovementConstraints(afterLanding),
                $"U50 {action}: unrelated effects and a stationary boss leave voice geometry and timing unchanged");
            var shifted = landed with { Position = landed.Position + new Vector3(-1, 0, 0) };
            var newCenter = ChargeFrame(7.1, shifted);
            Check(newCenter.HasNewMovementEvents(unchanged, at.AddSeconds(7.1)) &&
                newCenter.Hazards.All(h => h.Geometry?.OriginX == shifted.Position.X),
                $"U50 {action}: if the boss is still moving, refresh the location of both voices for the planner");
            Check(ChargeFrame(8.08, landed, Effect(chimera.EntityId, first), Effect(chimera.EntityId, first))
                .Hazards is [{ ActionId: var remaining }] && remaining == second,
                $"U50 {action}: first voice receipt only consumes first, even when repeated");
            Check(ChargeFrame(11.18, landed, Effect(chimera.EntityId, second)).Hazards.Length == 0,
                $"U50 {action}: second voice receipt clears the charge sequence");

            fight = new();
            var anotherTarget = start with { Cast = start.Cast with { TargetId = helper.EntityId } };
            Check(ChargeFrame(0, chimera with { Cast = anotherTarget.Cast }, anotherTarget).Hazards.Single() is
                { Shape: SDRect chargeLine } && chargeLine.Contains(bossStart + (chargeTarget - bossStart) * .5f) && !chargeLine.Contains(new(-300, -285)),
                $"U50 {action}: a non-target dodges the charge line, not a 15m circle");
            Check(ChargeFrame(1, chimera, new EncounterCastCancelled(chimera.EntityId, action)).Hazards.Length == 0,
                $"U50 {action}: cancelled charge does not create voice forecasts");
            fight = new();
            var sampled = casting with { Cast = start.Cast with { ElapsedTime = 1.6f } };
            var zone = ChargeFrame(1.6, sampled).Hazards.Single();
            Check(zone.ActionId == action && zone.Shape.Contains(chargeTarget) &&
                Math.Abs((zone.Activation - at).TotalSeconds - 5) < .001,
                $"U50 {action}: sampled mid-cast fallback preserves the local tether and deadline");
        }

        boss = boss with { OID = 0x3DA1, Position = new(-600, 0, -300) }; actors = [player, boss, helper]; ctx = new();
        snapshot = Frame(ctx, 1104, 0, Cast(3, 31867, time: 1));
        Check(Math.Abs((snapshot.Hazards.Single().Activation - at).TotalSeconds - 10) < .00001, "U60 telegraph preloads delayed first swipe");
        Check(Frame(ctx, 1104, 10, Effect(2, 31872)).Hazards.Length == 0, "U60 observed swipe consumes prediction");
        Check(Frame(ctx, 1104, 11, Cast(2, 31873)).Hazards.Length == 0, "raidwide does not forbid entire arena");

        // U70 Strong uses the same boss-targeted tether-break binder as U50 Chimera.
        boss = boss with { OID = 0x3D1B, Position = new(-299.733f, 0, -290.730f), Cast = null };
        player = player with { Position = new(-299.558f, 0, -282.272f) };
        actors = [player, boss, helper]; ctx = new();
        var strongCast = new EncounterCastStarted(2, new(31442, true, 2, 0, boss.Position, 4.7f, false));
        var tether = new MechanicEventTether(2, 57, 1);
        var pullFeet = new Vector2(player.Position.X, player.Position.Z);
        var pullBoss = new Vector2(boss.Position.X, boss.Position.Z);
        var pullNav = new EurekaBoss70Navigation();
        NavigationObservation PullObs(Vector2 pos, double t) => new(pos, Vector2.Zero, at.AddSeconds(t), NavigationMotion.Instant);
        foreach (var (start, end, detach, hit, action) in new[] {
            (.07, 5.02, 5.60, 5.67, 31443u), (.09, 5.05, 5.62, 5.70, 31444u) })
        {
            ctx = new();
            snapshot = Frame(ctx, 1105, 0, tether);
            var firstPull = pullNav.Step(snapshot, PullObs(pullFeet, 0), 6);
            Check(firstPull is { Kind: NavigationCommandKind.Move }, "U70 starts on 57 before self cast");
            var goal70 = firstPull!.Value.Target;
            Check(Vector2.Distance(goal70, pullBoss) >= 16.99f &&
                Vector2.Distance(goal70, new(-300, -300)) <= 18.51f &&
                Vector2.Distance(goal70, pullFeet) < 21, "U70 wall escape picks reachable diagonal with 17m separation");
            snapshot = Frame(ctx, 1105, start, strongCast);
            Check(snapshot.EurekaFerocity is { CastTarget: 2, Tether: 57 } w70 && w70.Start == at &&
                snapshot.Hazards.Single(h => h.ActionId == 31442).Shape is SDCircle { Radius: 15 },
                "self-cast merges without resetting the tether clock");
            var feet70 = pullFeet;
            var arrived70 = 0d;
            for (int tick70 = 1; tick70 <= 94; ++tick70)
            {
                var sec = tick70 * .05;
                var move70 = pullNav.Step(snapshot, PullObs(feet70, sec), 6);
                if (move70 is not { Kind: NavigationCommandKind.Move } step70) break;
                Check(Vector2.Distance(step70.Target, goal70) < .05f, "no direction changes on clear escape");
                feet70 += Vector2.Normalize(step70.Target - feet70) * Math.Min(.3f, Vector2.Distance(step70.Target, feet70));
                if (Vector2.Distance(feet70, pullBoss) >= 16.85f) { arrived70 = sec; break; }
            }
            Check(arrived70 is > 0 and < 4.7, "U70 reaches padded range at 6 m/s");
            Console.WriteLine($"U70 replay {start:F2}s, goal {goal70}, path {Vector2.Distance(goal70, pullFeet):F2}m, reached {Vector2.Distance(feet70, pullBoss):F2}m at {arrived70:F2}s");
            snapshot = Frame(ctx, 1105, arrived70, tether with { TetherId = 1 });
            Check(pullNav.Step(snapshot, PullObs(feet70, arrived70), 6) is { Kind: NavigationCommandKind.Wait }, "safe tether holds");
            snapshot = Frame(ctx, 1105, 4, tether);
            Check(pullNav.Step(snapshot, PullObs(pullFeet, 4), 6) is { Kind: NavigationCommandKind.Move }, "57 after 1 reopens movement");
            snapshot = Frame(ctx, 1105, end, Effect(2, 31442, 2), tether with { TetherId = 1 });
            Check(pullNav.Step(snapshot, PullObs(feet70, end), 6) is { Kind: NavigationCommandKind.Wait }, "do not return at cast end");
            snapshot = Frame(ctx, 1105, detach, new MechanicEventTetherCancel(2));
            Check(pullNav.Step(snapshot, PullObs(feet70, detach), 6) is { Kind: NavigationCommandKind.Wait }, "do not return on early detach");
            snapshot = Frame(ctx, 1105, hit, Effect(2, action, 1));
            Check(snapshot.EurekaFerocity == null && snapshot.EurekaFerocityResult == action &&
                pullNav.Step(snapshot, PullObs(feet70, hit), 6) == null, "release on success and failure");
        }
        ctx = new();
        snapshot = Frame(ctx, 1105, 0, strongCast);
        Check(snapshot.EurekaFerocity is { Tether: 0 }, "solo self cast fallback without line");
        Check(pullNav.Step(snapshot, PullObs(pullFeet, 0) with { MovementLocked = true }, 6)
            is { Kind: NavigationCommandKind.Wait }, "U70 respects an actual movement prohibition");
        var firstGoal70 = pullNav.Step(snapshot, PullObs(pullFeet, 0), 6)!.Value.Target;
        var retry70 = pullNav.Step(snapshot, PullObs(pullFeet, .45), 6);
        Check(retry70 is { Kind: NavigationCommandKind.Move } retryMove &&
            Vector2.Distance(firstGoal70, retryMove.Target) >= 2 && pullNav.Retries == 1, "stalled escape is replanned");
        var otherAoe = new EncounterHazard(new SDCircle(new(firstGoal70.X, firstGoal70.Y), 4),
            at.AddSeconds(4.1), EncounterHazardKind.Impact, 3) { ActionId = 31439 };
        pullNav.Reset();
        Check(pullNav.Step(snapshot with { Hazards = [..snapshot.Hazards, otherAoe] }, PullObs(pullFeet, 0), 6)
            is { Kind: NavigationCommandKind.Move } evade70 && Vector2.Distance(firstGoal70, evade70.Target) > 4,
            "reject overlapping impact at destination");
        Check(pullNav.Step(snapshot, PullObs(firstGoal70, 3.4), 6) is { Kind: NavigationCommandKind.Wait },
            "solo fallback holds padded range without a line update");
        Check(Frame(ctx, 1105, 6.6).EurekaFerocity == null, "missing result timeout");
        ctx = new();
        snapshot = Frame(ctx, 1105, 0, tether);
        pullNav.Reset();
        pullNav.Step(snapshot, PullObs(firstGoal70, 3.4), 6);
        Check(pullNav.Step(snapshot, PullObs(firstGoal70, 3.7), 6) is { Kind: NavigationCommandKind.Move } extend70 &&
            Vector2.Distance(extend70.Target, pullBoss) > 18, "persistently bad line requests more distance");
        Check(pullNav.Step(snapshot, PullObs(pullFeet, 6.6), 6) == null, "expired snapshot cannot retain movement");
        ctx = new();
        Check(Frame(ctx, 1105, 0, tether with { TargetId = 3 }, strongCast).EurekaFerocity == null,
            "known foreign tether overrides solo inference");
        ctx = new();
        ctx.Update(new(at, 1105, 903, 1, 2, [new(0, 0, 1, "local"), new(1, 0, 4, "party")], [], actors)
            { Events = [strongCast] });
        Check(ctx.Capture()?.EurekaFerocity == null, "no solo inference for group self-cast");
        actors = [player, boss with { TetherId = 57, TetherTargetId = 1 }, helper];
        ctx = new();
        Check(Frame(ctx, 1105, 0).EurekaFerocity is { Tether: 57 }, "sampled line recovers missed packet");
        Check(Frame(ctx, 1105, 5.7, Effect(2, 31444, 1)).EurekaFerocity == null &&
            Frame(ctx, 1105, 6).EurekaFerocity == null, "stale line cannot rearm after hit");
        actors = [player, boss with { Cast = strongCast.Cast with { ElapsedTime = 2 } }, helper];
        ctx = new();
        Check(Frame(ctx, 1105, 2).EurekaFerocity?.Start == at, "mid-cast recovery retains elapsed time");
        actors = [player, boss, helper];
        Check(Frame(ctx, 1105, 4.68).EurekaFerocity != null &&
            Frame(ctx, 1105, 5.05, new EncounterCastCancelled(2, 31442)).EurekaFerocity != null &&
            Frame(ctx, 1105, 5.7, Effect(2, 31443, 1)).EurekaFerocity == null,
            "sample disappearance and cast cancellation near cast end cannot cause an early return");
        ctx = new();

        boss = boss with { Position = new(-300, 0, -300), Cast = null };
        player = player with { Position = new(-300, 0, -290) };
        var crystal = Actor(4, 0x3D1C, new(-305, -300)); actors = [player, boss, helper, crystal]; ctx = new();
        snapshot = Frame(ctx, 1105, 0, Cast(2, 31436));
        Check(snapshot.Hazards.Any(h => h.Predicted && h.ActionId == 31440), "U70 crystal cone is predicted from turn");
        snapshot = Frame(ctx, 1105, 5.8, Effect(2, 31436), Effect(4, 31440));
        Check(snapshot.Hazards.Length == 0, "U70 actual crystal completion removes prediction");

        boss = boss with { OID = 0x3D18, Position = new(-600, 0, -300), Statuses = [new(0, 3420, 0, 2, 60)] };
        player = player with { Statuses = [new(0, 3418, 0, 2, 30)] };
        var drone = Actor(4, 0x3D19, new(-610, -300)) with { Statuses = [new(0, 3417, 0, 2, 30)], TetherId = 38, TetherTargetId = 1 };
        actors = [player, boss, helper, drone]; ctx = new();
        snapshot = Frame(ctx, 1106, 0, new MechanicEventTether(4, 38, 1), Cast(3, 32930));
        Check(snapshot.Hazards.Any(h => h.Kind == EncounterHazardKind.Persistent && h.Shape.Contains(new(-600, -300))), "U80 central barofield remains forbidden");
        Check(snapshot.Knockbacks is [{ Source.Kind: DisplacementKind.TowardsOrigin, Source.IgnoreImmunes: true }], "U80 opposite magnet pulls even during immunity");
        Check(Frame(ctx, 1106, 1, new MechanicEventTetherCancel(4)).Knockbacks.Length == 0, "U80 tether cancellation stops stale motion");

        boss = boss with { OID = 0x3D23, Position = new(-300, 0, -300), Statuses = [] };
        var interceptor = Actor(4, 0x3D25, new(-300, -310)); actors = [player, boss, helper, interceptor]; ctx = new();
        snapshot = Frame(ctx, 1107, 0, new MechanicEventIcon(390, 4, 4));
        Check(snapshot.Hazards.Single().Activation == at.AddSeconds(7), "U90 numbered interceptor forecast retained");
        Check(Frame(ctx, 1107, 7, Effect(4, 31452)).Hazards.Length == 0, "U90 actual hit consumes interceptor forecast");

        // U90, 17:14:57.8. Alpha at +2.4 s, four parallel beta rays at +5.93 s.
        var rays90 = Enumerable.Range(0,4).Select(i=>Actor((ulong)(11+i),0x3D25,new(-282.5f-i*5,-280))).ToArray();
        var cone90 = Actor(10,0x3D24,new(-280,-300));
        actors = [player,boss,cone90,..rays90];
        ctx=new();
        EncounterCastStarted Beam90(MechanicActorSnapshot source,uint id,float angle,float duration) =>
            new(source.EntityId,new(id,true,source.EntityId,angle,source.Position,duration,false));
        snapshot=Frame(ctx,1107,0,[Beam90(cone90,31451,-MathF.PI/2,2.4f),
            ..rays90.Select(r=>Beam90(r,31452,MathF.PI,5.93f))]);
        var joins = snapshot.Hazards.Where(h=>h.Shape is EurekaBetaSeam).ToArray();
        Check(joins.Length==3 && joins.Any(h=>h.Shape.Contains(new(-290.03f,-319.02f))) &&
            joins.All(h=>!h.Shape.Contains(new(-287.5f,-319.02f))) &&
            snapshot.Hazards.Count(h=>h.ActionId==31452 && !h.Predicted)==4,
            "U90 forecast rejects beta seam during alpha and preserves all real impacts");
        var feet90 = new Vector2(-290.03f,-319.02f);
        var route90 = new NavigationPlanner().Plan(new(at,feet90,new(-300,-300),31,6,null,snapshot)
        {
            PlayerId=player.EntityId, Observation=new(feet90,Vector2.Zero,at,NavigationMotion.Instant),
            IntervalBudget=null
        },CancellationToken.None);
        Check(route90.Kind==EncounterRouteKind.Ready && route90.PredictedHits==0 &&
            route90.Points.Any(p=>p.Seconds<=2.4 && Vector2.Distance(p.Position,feet90)>.85f),
            $"U90 leave twin beam seam by cone deadline: {route90.Kind} hits={route90.PredictedHits}");

        boss = boss with { OID = 0x3CFC, Position = new(-600, 0, -300) };
        player = player with { Statuses = [new(0, 3411, 0, 2, 30)] };
        actors = [player, boss, helper]; ctx = new();
        snapshot = Frame(ctx, 1108, 0, Cast(2, 31350, new(-600, -300)));
        Check(snapshot.Hazards.Length == 2 && snapshot.Hazards.All(h => h.ActionId == 31351), "U99 thermal divide includes wrong half and required correct side");
        Check(Frame(ctx, 1108, 7.2, Effect(3, 31351)).Hazards.Length == 0, "U99 divide completion clears sides");
        snapshot = Frame(ctx, 1108, 8, Cast(3, 31346));
        Check(snapshot.Hazards.Count(h => h.ActionId == 31348) == 2, "U99 ice bloom preloads two crosses");
        Check(Frame(ctx, 1108, 18.5, Effect(3, 31346), Effect(3, 31348)).Hazards.Length == 1, "U99 first cross completion leaves second");
        Check(Frame(ctx, 1108, 19, Effect(3, 31348)).Hazards.Length == 0, "U99 second cross completion clears");

        foreach (var (id, name) in new (uint, string)[] { (12224, "正统系统γ"), (12225, "正统米特里达梯"),
            (12226, "正统恐慌装甲"), (12227, "正统整备工"), (12230, "正统扎戈斧龙"), (12232, "正统浮游炮主板"), (12235, "正统杜尔迦") })
            Check(gameData.GetExcelSheet<Lumina.Excel.Sheets.BNpcName>()!.GetRow(id).Singular.ExtractText() == name,
                $"U91-98 client name {id}");
        var arena99 = new WPos(-600, -300);
        // 2026-12-14 05:31:25.804 +08. Two concurrent 31334 lanes hit for 35134+40346.
        // The old persistent fan chose search-hold throughout the 5.15s telegraph.
        {
            var fanFeet = new Vector2(-599.778f, -282.181f);
            var cast = Cast(2, 31333, arena99, 5.15f);
            var battle99 = new EncounterContext();
            actors = [player with { Position = new(fanFeet.X, 0, fanFeet.Y) }, boss, helper];
            var outbound = Frame(battle99, 1108, 0, cast with { Cast = cast.Cast with { Rotation = .01246f } });
            void CheckEscape(EncounterPlanningSnapshot fan, DateTime start, string name)
            {
                var lanes = fan.Hazards.Where(h => h.ActionId == 31334).ToArray();
                Check(lanes.Count(h => h.Shape.Contains(new(fanFeet.X, fanFeet.Y))) == 2, name + " replay starts inside two lanes");
                var route = new NavigationPlanner().Plan(new(start, fanFeet, new(-600, -300.0077f), 30.1f, 6, null, fan)
                {
                    PlayerId = player.EntityId, Observation = new(fanFeet, Vector2.Zero, start, NavigationMotion.Instant),
                    IntervalBudget = null
                }, CancellationToken.None);
                Check(route.Kind == EncounterRouteKind.Ready && route.PredictedHits == 0 && route.Points.Length >= 2,
                    $"{name} must find a safe path: {route.Reason} hits={route.PredictedHits}");
                Check(lanes.All(h => h.Kind == EncounterHazardKind.Impact && h.Activation > start.AddSeconds(5)
                    && h.Activation < start.AddSeconds(5.3) && h.ExpiresAt > start.AddSeconds(5.56)),
                    name + " retains the real impact window until effect");
                Console.WriteLine($"{name}: {route.Reason}, hits={route.PredictedHits}, path={string.Join(" ", route.Points.Select(p => $"{p.Seconds:F2}:{p.Position}"))}");
                foreach (double seconds in new[] { 4.8, 5.0, 5.15, 5.56 })
                {
                    double elapsed = (start.AddSeconds(seconds) - route.OriginUtc).TotalSeconds;
                    var left = route.Points.Last(p => p.Seconds <= elapsed);
                    var right = route.Points.FirstOrDefault(p => p.Seconds > elapsed, left);
                    var end = right.Seconds > left.Seconds ? Vector2.Lerp(left.Position, right.Position,
                        (float)((elapsed - left.Seconds) / (right.Seconds - left.Seconds))) : left.Position;
                    Check(lanes.All(h => EncounterHazardRules.Clearance(h, end) >= 0) &&
                        fan.Arena.Contains(new WPos(end.X, end.Y) - fan.ArenaCenter),
                        $"{name} unsafe at {seconds}s: {route.Reason} {end}");
                }
            }
            CheckEscape(outbound, at, "U99 observed first outbound");
            Frame(battle99, 1108, 5.56, Effect(3, 31334));
            var triple = Frame(battle99, 1108, 10, cast with { Cast = cast.Cast with { Rotation = 5.Degrees().Rad } });
            CheckEscape(triple, at.AddSeconds(10), "U99 triple outbound");
        }
        foreach (bool soulIce in new[] { false, true })
        {
            var battle = new EncounterContext();
            var soul = player with { Position = new(-600, 0, -287), Statuses = [new(0, soulIce ? 3411u : 3410u, 0, 2, 30)] };
            actors = [soul, boss, helper];
            var blades = Frame(battle, 1108, 0, Cast(2, 31333, arena99));
            Check(blades.Hazards.Count(h => h.ActionId == 31334) == 10, "U99 first outbound fan");
            Check(Frame(battle, 1108, 5.6, Effect(3, 31334)).Hazards.Length == 0, "U99 first outbound clears before return");
            var divideCast = Cast(2, 31350, arena99);
            actors = [soul, boss with { Cast = divideCast.Cast }, helper];
            blades = Frame(battle, 1108, 6, divideCast, Cast(3, 32701, new(-600, -320), 6.4f));
            Check(blades.Hazards.Count(h => h.ActionId == 31335) == 10 &&
                blades.Hazards.Single(h => h.ActionId == 32701).Shape.Contains(arena99), "U99 return lanes survive outbound effect");
            actors = [soul, boss, helper];
            blades = Frame(battle, 1108, 11.1);
            var halves = blades.Hazards.Where(h => h.ActionId == 31351).ToArray();
            Check(halves.Length == 2 && halves.Any(h => h.Shape.Contains(arena99)) &&
                halves.All(h => !h.Shape.Contains(new(-600 + (soulIce ? 8 : -8), -300))),
                "U99 keeps the correct side and rejects middle through cast/effect handoff");
            Check(Frame(battle, 1108, 13.3, Effect(3, 32701), Effect(3, 31351)).Hazards.Length == 10,
                "U99 thermal damage does not retire return lanes");
            Check(Frame(battle, 1108, 16.3, Effect(3, 31335)).Hazards.Length == 0, "U99 return resolved");
            var fan = Cast(2, 31333, arena99);
            blades = Frame(battle, 1108, 20, fan with { Cast = fan.Cast with { Rotation = MathF.PI } });
            Check(blades.Hazards.Count(h => h.ActionId == 31334) == 15, "U99 triple fan");
            Frame(battle, 1108, 25.6, Effect(3, 31334));
            Frame(battle, 1108, 26, Cast(2, 31353, arena99));
            MechanicActorSnapshot Sword(int n, float degrees) => Actor((ulong)(10 + n), 0x3CFD, arena99) with
                { Rotation = degrees.Degrees().Normalized().Rad, Statuses = [new(0, 2552, (ushort)(soulIce ? 0x219 : 0x21A), 2, 30)] };
            actors = [soul, boss, helper, Sword(0, 160), Sword(1, 160)];
            blades = Frame(battle, 1108, 31.5, Cast(2, soulIce ? 31330u : 31329u, arena99));
            Check(blades.PositionGoal == null && blades.Hazards.Length == 15, "U99 duplicated blade cannot fake a pair");
            actors = [soul, boss, helper, Sword(0, 160), Sword(1, 170), Sword(2, 180), Sword(3, 190), Sword(4, 200)];
            blades = Frame(battle, 1108, 32);
            WPos Edge(float degrees) => arena99 + 17 * degrees.Degrees().ToDirection();
            Check(blades.PositionGoal is { RequiresStatusReceipt: true, Deadline: not null } receipt &&
                receipt.Region.Contains(Edge(160)) && receipt.Region.Contains(Edge(200)) &&
                !receipt.Region.Contains(Edge(180)) && blades.Hazards.Length == 13 &&
                blades.Hazards.All(h => !h.Shape.Contains(Edge(160)) && !h.Shape.Contains(Edge(200))),
                "U99 opposite-element single-hit edges remain usable across the angle wrap");
            Check(ReferenceEquals(blades.PositionGoal, Frame(battle, 1108, 32.05).PositionGoal),
                "U99 stable receipt while waiting");
            var feet99 = new Vector2(-600, -287);
            var time99 = at.AddSeconds(32);
            var route99 = new NavigationPlanner().Plan(new(time99, feet99, new(-600, -300), 31, 6, null, blades)
            {
                PlayerId = soul.EntityId, Observation = new(feet99, Vector2.Zero, time99, NavigationMotion.Instant),
                IntervalBudget = null
            }, CancellationToken.None);
            Check(route99 is { Kind: EncounterRouteKind.Ready, PredictedHits: 0 } &&
                route99.Points.Any(p => p.Seconds <= 2.7 && blades.PositionGoal!.Region.Contains(new(p.Position.X, p.Position.Y))),
                $"U99 return planner reaches an opposite lane in time: {route99.Reason}/{route99.PredictedHits}");
            actors[0] = soul with { Statuses = [new(0, soulIce ? 3410u : 3411u, 0, 2, 30)] };
            Check(Frame(battle, 1108, 33).PositionGoal == null, "U99 no second swap after receiving opposite soul");
            Check(Frame(battle, 1108, 34.8, Effect(3, soulIce ? 31336u : 31337u)).Hazards.Length == 0,
                "U99 elemental return clears");
        }
        // Two wipes on 2026-12-14. Relative clock starts with the triple outbound.
        // 12:36:54 fire on fire (102767), 12:41:30 ice on ice (145959).
        foreach (var (iceSoul, group, startFeet) in new[]
        {
            (false, 90.4f, new Vector2(-585.9283f, -308.33237f)),
            (true, -12f, new Vector2(-615.6223f, -303.34897f))
        })
        {
            var battle = new EncounterContext();
            var soul = player with { Position = new(startFeet.X, 0, startFeet.Y),
                Statuses = [new(0, iceSoul ? 3411u : 3410u, 0, 2, 60)] };
            actors = [soul, boss, helper];
            Frame(battle, 1108, -55, Cast(2, 31333, arena99));
            Frame(battle, 1108, -49, Effect(3, 31334));
            Frame(battle, 1108, -35, Effect(3, 31335));
            var triple = Cast(2, 31333, arena99, 5.15f);
            Frame(battle, 1108, 0, triple with { Cast = triple.Cast with { Rotation = group.Degrees().Rad } });
            Frame(battle, 1108, 5.6, Effect(3, 31334));
            Frame(battle, 1108, 7.1, Cast(2, 31353, arena99, 4.7f));
            var swords = Enumerable.Range(-2, 5).Select(n => Actor((ulong)(20 + n), 0x3CFD, arena99) with
            {
                Rotation = (group + 10 * n).Degrees().Normalized().Rad,
                Statuses = [new(0, 2552, (ushort)(iceSoul ? 0x219 : 0x21A), 2, 30)]
            }).ToArray();
            actors = [soul, boss, helper, .. swords];
            var blades = Frame(battle, 1108, 16.2, Cast(2, iceSoul ? 31330u : 31329u, arena99, 2.7f));
            Check(blades.PositionGoal?.Deadline > at.AddSeconds(24.8) && blades.Hazards.Length == 13,
                "U99 forge retains the elemental return long after the ordinary return timeout");
            var now = at.AddSeconds(16.2);
            var route = new NavigationPlanner().Plan(new(now, startFeet, new(-600, -300), 30.1f, 6, null, blades)
            {
                PlayerId = soul.EntityId, Observation = new(startFeet, Vector2.Zero, now, NavigationMotion.Instant),
                IntervalBudget = null
            }, CancellationToken.None);
            var end = route.Points.Last().Position;
            var foot = new WPos(end.X, end.Y);
            var actual = Enumerable.Range(0, 3).SelectMany(fan => Enumerable.Range(-2, 5)
                .Select(n => new SDRect(arena99, (group + 120 * fan + 10 * n).Degrees(), 20, 20, 2))).ToArray();
            Check(route.Kind == EncounterRouteKind.Ready && route.PredictedHits == 0 &&
                route.Points.Any(pt => pt.Seconds < 8 && blades.PositionGoal!.Region.Contains(new(pt.Position.X, pt.Position.Y))) &&
                blades.PositionGoal!.Region.Contains(foot) && actual.Count(h => h.Contains(foot)) == 1 &&
                (actual[0].Distance(foot) < -1 || actual[4].Distance(foot) < -1),
                $"U99 swap must finish inside exactly one opposite edge lane: {iceSoul} {end} {route.Reason}");
            Console.WriteLine($"U99 elemental return iceSoul={iceSoul}: {startFeet} -> {end}, one opposite hit");
            actors = [soul, boss, helper, .. swords.Select(a => a with { Statuses = [] })];
            var charge = Frame(battle, 1108, 23.4, Cast(20, iceSoul ? 31336u : 31337u, arena99, 1.8f));
            Check(charge.PositionGoal?.Deadline is { } actualDeadline && Math.Abs((actualDeadline - at).TotalSeconds - 25.2) < 0.001 && charge.PositionGoal.Region.Contains(foot) &&
                charge.Hazards.Length == 13 && charge.Hazards.All(h => !h.Shape.Contains(foot)),
                $"U99 actual sword cast corrects the clock without losing the chosen edge: {charge.PositionGoal?.Deadline:O} / {charge.Hazards.Length}");
            Check(ReferenceEquals(charge.PositionGoal, Frame(battle, 1108, 25.1).PositionGoal),
                "U99 edge survives until the real charge");
            Check(Frame(battle, 1108, 25.4, Effect(20, iceSoul ? 31336u : 31337u)).PositionGoal == null,
                "U99 actual charge retires the receipt");
        }
        foreach (var id in new uint[] { 31329, 31330, 31331, 31332, 31336, 31337 })
            Console.WriteLine($"U99 {id}: {gameData.GetExcelSheet<Lumina.Excel.Sheets.Action>()!.GetRow(id).Name}");
        actors = [player with { Statuses = [] }, boss, helper];
        var uncertain = new EncounterContext();
        var middle = Frame(uncertain, 1108, 0, Cast(2, 31349, arena99)).Hazards.Single();
        Check(middle.ActionId == 32701 && middle.Shape.Contains(new(-603.9f, -300)) &&
            !middle.Shape.Contains(new(-604.1f, -300)), "U99 missing element preserves full central strip without guessing a side");
        Check(Frame(uncertain, 1108, 9).Hazards.Length == 0, "U99 lost divide effect expires");
        actors = [player, boss, helper];

        uint[] oids = [0x3D54, 0x3E77, 0x3D9A, 0x3D1D, 0x3D9C, 0x3DA1, 0x3D1B, 0x3D18, 0x3D23, 0x3CFC];
        for (int i = 0; i < oids.Length; i++)
        {
            Check(EncounterCatalog.Supports((ushort)(1099 + i), oids[i]), "U boss registered for native territory");
            Check(!EncounterCatalog.Supports(1281, oids[i]), "U boss cannot become another dungeon's encounter");
            Check(EncounterCatalog.IsDeepDungeon((ushort)(897 + i)), "U normal floors admitted to current mechanic reader");
        }
        // Changing duty tears down pending forecasts rather than reusing another boss's state.
        ctx.Update(new(at.AddSeconds(20), 1281, 1032, 1, 0, [], [], [player]));
        Check(ctx.Capture() == null, "U encounter dropped after leaving territory");
        // Floor 47 log: Orthos Apis casts 32457 (8m circle). This must be visible
        // to the missing-map collision planner before impact, even with no floor map.
        var apisContext = new EncounterContext();
        var apisPlayer = Actor(1, 0, new(-300, -295), true);
        var apis = Actor(12, 0x3DFD, new(-300, -300));
        apisContext.Update(new(at, 1103, 901, 1, apis.EntityId, [], [], [apisPlayer, apis])
            { Events = [Cast(apis.EntityId, 32457, new(-300, -300), 2.7f)] });
        var apisHazard = apisContext.CaptureOrdinary()?.Hazards.SingleOrDefault(h => h.ActionId == 32457);
        var apisAction = gameData.GetExcelSheet<Lumina.Excel.Sheets.Action>()!.GetRow(32457);
        Check(gameData.GetExcelSheet<Lumina.Excel.Sheets.BNpcName>()!.GetRow(12166).Singular.ExtractText()=="正统阿刻戎",
            "U43 caster identity from the replay matches the client");
        var quakeAction = gameData.GetExcelSheet<Lumina.Excel.Sheets.Action>()!.GetRow(32470);
        var iceShatterRow = gameData.GetExcelSheet<Lumina.Excel.Sheets.Action>()!.GetRow(32496);
        Check(iceShatterRow.Name.ExtractText() == "冰碎" && iceShatterRow.CastType == 2 &&
            iceShatterRow.EffectRange == 8 && iceShatterRow.Omen.RowId == 0,
            "U51 Ice Shatter is an unmarked 8m circle in client data");

        // U51 .2403.13: the second sprite cast after death and hit at 17:13:38.608 +08:00.
        var iceAt = new DateTime(2026, 12, 10, 9, 13, 34, 51, DateTimeKind.Utc);
        var icePlayer = Actor(1, 0, new(245.625f, -400.875f), true) with { Position = new(245.625f, .1836952f, -400.875f) };
        var iceFeet = new Vector2(icePlayer.Position.X, icePlayer.Position.Z);
        var iceCenter = new WPos(246.66199f, -404.44043f);
        var iceStart = Cast(13, 32496, time: 3.7f);
        var iceCorpse = Actor(13, 15888, iceCenter) with
            { NameID = 12180, CurHp = 0, IsDead = true, IsAlly = true, Cast = iceStart.Cast };
        var iceContext = new EncounterContext();
        EncounterPlanningSnapshot? IceFrame(double seconds, MechanicActorSnapshot corpse, params MechanicFeedEvent[] events)
        {
            iceContext.Update(new(iceAt.AddSeconds(seconds), 1104, 902, icePlayer.EntityId, 0, [], [], [icePlayer, corpse]) { Events = events });
            return iceContext.CaptureOrdinary();
        }

        var iceSnapshot = IceFrame(0, iceCorpse, iceStart) ?? throw new Exception("U51 dead caster does not publish Ice Shatter");
        var shatter = iceSnapshot.Hazards.Single();
        Check(shatter is { SourceId: 13, ActionId: 32496, Shape: SDCircle { Radius: 8 } } &&
            shatter.Shape.Contains(new(iceFeet.X, iceFeet.Y)) && Math.Abs((shatter.Activation - iceAt).TotalSeconds - 4) < .001,
            "U51 dead caster publishes the hazard at its own position and estimated cast finish");
        var iceHitAt = iceAt.AddSeconds(4.557);
        Check(EncounterHintEvaluator.Active(shatter, iceHitAt, 0), "Ice Shatter remains unsafe through the observed effect delay");
        FloorMap.Reset();
        var iceKey = new FloorMapKey(3, 6, 1104, 1);
        var iceMap = FloorMap.Get(iceKey, 51) ?? throw new Exception("U51 incident map is missing");
        var iceTerrain = new NavBitmap(iceMap, iceKey, [0, 2, 0, 2, 0, 8, 205, 12, 29, 36, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0]);
        var escape = new NavigationPlanner().Plan(new(iceAt, iceFeet, iceFeet, .5f, 6, iceTerrain, iceSnapshot)
        {
            PlayerId = icePlayer.EntityId,
            Observation = new(iceFeet, Vector2.Zero, iceAt, NavigationMotion.Instant),
            IntervalBudget = null
        }, CancellationToken.None);
        Check(escape is { Kind: EncounterRouteKind.Ready, PredictedHits: 0 } && escape.Points.Length >= 2,
            $"U51 actual layout supports escape from the recorded death position ({escape.Reason}/{escape.PredictedHits})");
        var impactSeconds = (iceHitAt - escape.OriginUtc).TotalSeconds;
        var beforeHit = escape.Points.Last(p => p.Seconds <= impactSeconds);
        var afterHit = escape.Points.FirstOrDefault(p => p.Seconds > impactSeconds, beforeHit);
        var feetAtHit = afterHit.Seconds > beforeHit.Seconds
            ? Vector2.Lerp(beforeHit.Position, afterHit.Position,
                (float)((impactSeconds - beforeHit.Seconds) / (afterHit.Seconds - beforeHit.Seconds)))
            : beforeHit.Position;
        Check(EncounterHazardRules.Clearance(shatter, feetAtHit) >= 0,
            "U51 route stays outside the explosion at the observed hit time");
        FloorMap.Reset();
        Check(IceFrame(4.2, iceCorpse with { Cast = null })?.Hazards.Single().ActionId == 32496,
            "U51 cast-info disappearance before effect does not drop Ice Shatter");
        Check(IceFrame(4.557, iceCorpse, Effect(13, 32496)) == null && IceFrame(4.6, iceCorpse) == null,
            "U51 actual effect clears the hazard and stale native cast does not reseed it");
        iceContext = new();
        var sampledShatter = IceFrame(.903, iceCorpse with { Cast = iceStart.Cast with { ElapsedTime = .903f } })?.Hazards.Single();
        Check(sampledShatter is { ActionId: 32496 } && Math.Abs((sampledShatter.Value.Activation - iceAt).TotalSeconds - 4) < .001,
            "U51 native dead-caster sample backs up a missing start with the original deadline");
        Check(IceFrame(4.81, iceCorpse with { Cast = null }) == null, "U51 a missing effect does not leave the forecast active indefinitely");
        iceContext = new();
        IceFrame(0, iceCorpse, iceStart);
        Check(IceFrame(1, iceCorpse, new EncounterCastCancelled(13, 32496)) == null, "U51 explicit cancel clears the hazard");
        Check(IceFrame(2, iceCorpse with { OID = 15891, NameID = 12183 }, iceStart) == null,
            "U51 corpse exception is restricted to Ice Sprite");
        Check(quakeAction.CastType == 2 && quakeAction.EffectRange == 30,
            "U41-49 Acheron Earthquake has a 30m circle in current client data");
        var earthquake = new EncounterContext();
        var quakePlayer = Actor(1, 0, new(-265.01703f, 308.46182f), true);
        var acheron = Actor(2, 0x3D56, new(-267.2923f, 307.08777f));
        earthquake.Update(new(at, 1103, 901, 1, acheron.EntityId, [], [], [quakePlayer, acheron])
            { Events = [Cast(acheron.EntityId, 32470, new(-267.2923f, 307.08777f), 4.7f)] });
        var polled = new EncounterContext();
        var midCast = acheron with { OID=15874,NameID=12166,Cast=new MechanicCastSnapshot(32470,true,2,0,
            acheron.Position,4.7f,false) { ElapsedTime=.5f } };
        polled.Update(new(at,1103,901,1,0,[],[],[quakePlayer,midCast]));
        Check(polled.CaptureOrdinary()?.Hazards.Any(h=>h.ActionId==32470 &&
            h.Activation <= at.AddSeconds(4.5))==true,"U43 mid-cast observation without start event");
        var quakeHazard = earthquake.CaptureOrdinary()?.Hazards.SingleOrDefault(h => h.ActionId == 32470);
        Check(quakeHazard is { } quakeThreat && quakeThreat.Shape.Contains(new WPos(-265.01703f, 308.46182f)),
            "U41-49 Acheron Earthquake is exposed to the ordinary-floor avoidance planner without a ground omen");
        Check(quakeHazard is { ActionId: 32470, Activation: var activation } && activation >= at.AddSeconds(4.7) && activation <= at.AddSeconds(5),
            "Earthquake avoidance forecast is tied to cast finish");
        Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(new { test = "U41 Acheron Earthquake 30m circle",
            action = 32470, name = quakeAction.Name.ExtractText(), quakeAction.CastType, quakeAction.EffectRange,
            hazardCount = earthquake.CaptureOrdinary()?.Hazards.Length ?? 0, gameReplay = false }));
        Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(new { test = "U41-50 floor 47 Apis 8m circle",
            action = 32457, name = apisAction.Name.ExtractText(), apisAction.CastType, apisAction.EffectRange,
            hazardCount = apisContext.CaptureOrdinary()?.Hazards.Length ?? 0, gameReplay = false }));
        Check(apisHazard is { } apisThreat && apisThreat.Shape.Contains(new WPos(-300, -295)) &&
            !apisThreat.Shape.Contains(new WPos(-300, -291)),
            "floor 47 Apis 32457 is detected as an 8m circle for local collision avoidance");

        // IDs from the actual 31-33 run: use client data to verify ordinary
        // recognition without a floor map or a boss actor. These are synthetic
        // feed checks, not a replay or game-combat validation.
        foreach (uint action in new uint[] { 32549, 32450 })
        {
            var row = gameData.GetExcelSheet<Lumina.Excel.Sheets.Action>()!.GetRow(action);
            var ordinary = new EncounterContext();
            var pc = Actor(1, 0, default, true);
            var mob = Actor(8, 0x3F00, new(0, -3));
            ordinary.Update(new(at, 1102, 900, 1, 0, [], [], [pc, mob])
            {
                Events = [new EncounterCastStarted(8, new(action, true, 1, 0, default, 4, false))]
            });
            var local = ordinary.CaptureOrdinary();
            Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(new { test = "U31-33 ordinary client action",
                action, name = row.Name.ExtractText(), row.CastType, row.EffectRange,
                vfx = row.VFX.RowId, hazards = local?.Hazards.Length ?? 0,
                gazes = local?.Hints?.ForbiddenDirections.Length ?? 0, gameReplay = false }));
            Check(local != null && local.UsesDutyTerrain &&
                (local.Hazards.Length > 0 || local.Hints?.ForbiddenDirections.Length > 0),
                $"ordinary U action {action} is recognized independently of navigation maps");
            ordinary.Update(new(at.AddSeconds(1), 1102, 900, 1, 0, [], [], [pc, mob])
                { Events = [new EncounterCastCancelled(8, action)] });
            Check(ordinary.CaptureOrdinary() == null, "ordinary cancelled cast releases avoidance forecast");
        }
        var gazeCaster = Actor(8, 15863, new(10, 10));
        var inCone = Actor(1, 0, new(10, 15), true);
        var behindCone = Actor(1, 0, new(10, 9), true);
        var beyondRange = Actor(1, 0, new(10, 21), true);
        EncounterWorldFrame GazeFrame(DateTime time, MechanicActorSnapshot pc, params MechanicFeedEvent[] events) =>
            new(at, 1102, 900, 1, 0, [], [], [pc, gazeCaster]) { Now = time, Events = events };
        EncounterCastStarted GazeCast(uint action, MechanicActorSnapshot pc) =>
            new(8, new(action, true, 1, 0, pc.Position, 2.2f, false));
        bool Holding(EncounterContext ctx, DateTime time) =>
            DeepDungeon.Fsd.Dalamud.EurekaGazePolicy.IsActive(ctx.CaptureOrdinary()?.Hints, time);

        foreach (uint action in new uint[] { 32386, 32427, 32437, 32448, 32667, 32762, 32761, 32737, 32731, 32896, 32915 })
        {
            var fight = new EncounterContext();
            fight.Update(GazeFrame(at, inCone, GazeCast(action, inCone)));
            var beforeMidpoint = at.AddSeconds(1.24);
            fight.Update(GazeFrame(beforeMidpoint, inCone));
            Check(!Holding(fight, beforeMidpoint), $"U gaze {action} leaves output alone before the midpoint");
            var midpoint = at.AddSeconds(1.25);
            fight.Update(GazeFrame(midpoint, inCone));
            var hints = fight.CaptureOrdinary()?.Hints;
            Check(Holding(fight, midpoint) && hints is { ForbiddenDirections: [{ Center.Rad: var toward }], LockedFacing.Rad: var away } &&
                MathF.Abs(MathF.Abs(toward) - MathF.PI) < .001f && MathF.Abs(MathF.IEEERemainder(away, MathF.Tau)) < .001f,
                $"U gaze {action} holds from the cast midpoint and faces away from the caster");
            fight.Update(GazeFrame(at.AddSeconds(2.4), inCone));
            Check(Holding(fight, at.AddSeconds(2.4)), $"U gaze {action} remains held across the cast/effect handover");
            fight.Update(GazeFrame(at.AddSeconds(2.5), inCone,
                new MechanicEventActionEffect(8, 1, action, 1, 0, default, 0, 0, 0, [])));
            Check(Holding(fight, at.AddSeconds(2.5)) && !Holding(fight, at.AddSeconds(2.7)),
                $"U gaze {action} releases after effect settle");
            fight.Update(GazeFrame(at.AddSeconds(3), inCone, GazeCast(action, inCone)));
            fight.Update(GazeFrame(at.AddSeconds(4.25), inCone));
            Check(Holding(fight, at.AddSeconds(4.25)), $"U gaze {action} reacquired from the same caster after resolution");
            fight.Update(GazeFrame(at.AddSeconds(5.4), inCone, new EncounterCastCancelled(8, action)));
            Check(!Holding(fight, at.AddSeconds(5.4)), $"U gaze {action} releases on explicit cancel even near the end");
        }
        {
            // U97/98: replay action 32896 already carries status 11 before the chat display.
            var fitterFight = new EncounterContext();
            EncounterWorldFrame FitterFrame(double seconds, params MechanicFeedEvent[] events) =>
                new(at.AddSeconds(seconds), 1108, 906, 1, 0, [], [], [inCone, gazeCaster with { NameID = 12227 }])
                    { Events = events };
            fitterFight.Update(FitterFrame(0, Cast(8, 32896, new(10, 10), 3.2f)));
            fitterFight.Update(FitterFrame(.95));
            var gaze = fitterFight.CaptureOrdinary();
            Check(Holding(fitterFight, at.AddSeconds(.95)) && gaze?.EurekaFitterFinish > at.AddSeconds(3.49),
                "U98 Fitter faces away early enough to settle before the snapshot");
            Check(DeepDungeon.Fsd.Dalamud.EurekaGazePolicy.CanStep(at, at.AddSeconds(2), 0, 0, 0) &&
                !DeepDungeon.Fsd.Dalamud.EurekaGazePolicy.CanStep(at, at.AddSeconds(2), MathF.PI, 0, 0) &&
                !DeepDungeon.Fsd.Dalamud.EurekaGazePolicy.CanStep(at, at.AddSeconds(.7), 0, 0, 0) &&
                !DeepDungeon.Fsd.Dalamud.EurekaGazePolicy.CanStep(at, at.AddSeconds(2), 0, 0, .36f),
                "U98 Fitter short step needs alignment, remaining time and distance");
            fitterFight.Update(FitterFrame(3.45, Effect(8, 32896, 1)));
            fitterFight.Update(FitterFrame(3.55));
            Check(Holding(fitterFight, at.AddSeconds(3.55)), "U98 Fitter hold covers the actual effect");
            fitterFight.Update(FitterFrame(3.65));
            Check(!Holding(fitterFight, at.AddSeconds(3.65)), "U98 Fitter resumes promptly after settling");
            fitterFight.Update(FitterFrame(7, Cast(8, 32896, new(10, 10), 3.2f)));
            fitterFight.Update(FitterFrame(8.1, new EncounterCastCancelled(8, 32896)));
            Check(!Holding(fitterFight, at.AddSeconds(8.1)), "U98 interrupted gaze releases immediately");
        }
        foreach (var pc in new[] { behindCone, beyondRange })
        {
            var fight = new EncounterContext();
            fight.Update(GazeFrame(at, pc, GazeCast(32448, pc)));
            fight.Update(GazeFrame(at.AddSeconds(1.25), pc));
            Check(!Holding(fight, at.AddSeconds(1.25)), "U Naga does not turn players outside the caster's cone or range");
        }
        var bossGaze = new EncounterContext();
        var twins = Actor(2, 0x3D1D, new(10, 10));
        bossGaze.Update(GazeFrame(at, inCone, GazeCast(32437, inCone)) with
            { TargetId = 2, Actors = [inCone, twins, gazeCaster] });
        bossGaze.Update(GazeFrame(at.AddSeconds(1.25), inCone) with
            { TargetId = 2, Actors = [inCone, twins, gazeCaster] });
        Check(bossGaze.Capture()?.Hints is { LockedFacing: not null, PreferredTargetId: 2 } &&
            bossGaze.CaptureOrdinary() == null, "U boss receives gaze guidance without replacing its target or navigation plan");
        checks += EurekaOrdinaryChecks.Run();
        return checks;
    }
}





