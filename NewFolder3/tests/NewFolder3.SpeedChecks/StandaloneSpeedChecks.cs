using System.Reflection;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game.Event;
using MoveSpeedLab;
using NewFolder3;

internal static unsafe class StandaloneSpeedChecks
{
    private static void Require(bool value) { if (!value) throw new Exception("Standalone speed regression"); }
    private static readonly BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
    private static float OriginalTarget(WalkController* _) => 6;
    private static void OriginalUpdate(WalkController* _) { }
    private sealed class NoNativeAccess : ISigScanner, IGameInteropProvider
    {
        public IEnumerable<nint> ScanAllText(string _) => throw new Exception("Unexpected native scan");
        public nint ScanText(string _) => throw new Exception("Unexpected native scan");
        public nint GetStaticAddressFromSig(string _) => throw new Exception("Unexpected native scan");
        public Dalamud.Hooking.Hook<T> HookFromAddress<T>(nint _, T detour) where T : Delegate =>
            throw new Exception("Unexpected native hook");
    }
    private static void InjectManagedHooks(NativeSpeedBackend backend)
    {
        foreach (var pair in new[] { ("hook", nameof(OriginalTarget)), ("updateHook", nameof(OriginalUpdate)) })
        {
            var field = typeof(NativeSpeedBackend).GetField(pair.Item1, Private)!;
            var method = typeof(StandaloneSpeedChecks).GetMethod(pair.Item2, BindingFlags.Static | BindingFlags.NonPublic)!;
            var hook = Activator.CreateInstance(field.FieldType, method.CreateDelegate(field.FieldType.GenericTypeArguments[0]))!;
            hook.GetType().GetMethod("Enable")!.Invoke(hook, null); field.SetValue(backend, hook);
        }
    }
    internal static void Run(Action<string, Action> check)
    {
        EventFramework.Allocate();
        try
        {
            var config = new Configuration(); var host = new StandaloneHost(); var noNative = new NoNativeAccess();
            using var controller = new LocalSpeedController(config, host, host, host, noNative, noNative, host);
            var backend = (NativeSpeedBackend)typeof(LocalSpeedController).GetField("backend", Private)!.GetValue(controller)!;
            var session = (SpeedSession)typeof(LocalSpeedController).GetField("session", Private)!.GetValue(controller)!;
            var reader = new GameContextReader(host, host, host);
            void Warm()
            {
                controller.Update(); session.ResetContext();
                session.Evaluate(reader.Read(), config.LocalSpeedMultiplier, true, Environment.TickCount64 - 600);
                controller.Update();
            }
            check("standalone-default-off-no-fsd-or-native-access", () => { controller.Update(); Require(backend.Released); });
            InjectManagedHooks(backend);
            check("standalone-enter-normal-dungeon-without-fsd-grants-speed", () =>
            { config.LocalSpeedEnabled = true; Warm(); Require(!backend.Released && session.Enabled); });
            check("standalone-boss-floor-releases-and-next-normal-resumes", () =>
            {
                EventFramework.Dungeon->Floor = 10; controller.Update(); Require(backend.Released && config.LocalSpeedEnabled);
                host.TerritoryType = 771; EventFramework.Dungeon->Floor = 11; Warm(); Require(!backend.Released);
            });
            check("standalone-final-reward-floor-without-fsd-grants-speed", () =>
            { host.TerritoryType = 785; EventFramework.Dungeon->Floor = 100; Warm(); Require(!backend.Released); });
            foreach (var flag in new[] { ConditionFlag.BetweenAreas, ConditionFlag.WatchingCutscene, ConditionFlag.Unconscious })
                check("standalone-transition-revokes-" + flag, () =>
                {
                    host.Flags.Add(flag); controller.Update(); Require(backend.Released);
                    host.Flags.Remove(flag); Warm(); Require(!backend.Released);
                });
            check("standalone-casting-preserves-multiplier-through-cast-end", () =>
            {
                config.LocalSpeedMultiplier = 1.5f;
                Warm();
                host.LocalPlayer!.IsCasting = true;
                controller.Update();
                var leaseField = typeof(NativeSpeedBackend).GetField("lease", Private)!;
                var duringCast = (SpeedLease)leaseField.GetValue(backend)!;
                Require(duringCast.Apply && duringCast.Multiplier == 1.5f &&
                    duringCast.Allows(reader.Read(), Environment.TickCount64));
                host.LocalPlayer.IsCasting = false;
                controller.Update();
                var afterCast = (SpeedLease)leaseField.GetValue(backend)!;
                Require(afterCast.Apply && afterCast.Allows(reader.Read(), Environment.TickCount64));
            });
            check("standalone-death-releases-and-return-resumes", () =>
            {
                host.LocalPlayer!.IsDead = true; controller.Update(); Require(backend.Released);
                host.LocalPlayer.IsDead = false; Warm(); Require(!backend.Released);
            });
            check("standalone-exit-or-other-duty-releases-with-switch-retained", () =>
            {
                host.TerritoryType = 129; controller.Update(); Require(backend.Released && config.LocalSpeedEnabled);
                host.TerritoryType = 785; host.Flags.Remove(ConditionFlag.BoundByDuty); controller.Update(); Require(backend.Released);
                host.Flags.Add(ConditionFlag.BoundByDuty); Warm(); Require(!backend.Released);
            });
            check("standalone-missing-native-scene-revokes", () =>
            {
                EventFramework.Available = false; controller.Update(); Require(backend.Released);
                EventFramework.Available = true; Warm(); Require(!backend.Released);
            });
#if NEWFOLDER3_U_MODULE
            check("standalone-u70-self-cast-only-while-authorized-moving", () =>
            {
                config.LocalSpeedEnabled = true;
                config.LocalSpeedMultiplier = 2.25f;
                host.TerritoryType = 1105;
                EventFramework.Dungeon->DeepDungeonId = 3;
                EventFramework.Dungeon->Floor = 70;
                host.Actors.Add(new StandaloneBattleNpc(0x3D1B, 31442, 200));
                controller.Update();
                Require(backend.Released);
                DeepDungeon.Fsd.Core.EurekaOrthos.EurekaFerocitySpeed.Request(200, Environment.TickCount64 - 250);
                controller.Update();
                Require(backend.Released);
                DeepDungeon.Fsd.Core.EurekaOrthos.EurekaFerocitySpeed.Request(200, Environment.TickCount64);
                controller.Update();
                Require(!backend.Released);
                var liveLease = (SpeedLease)typeof(NativeSpeedBackend).GetField("lease", Private)!.GetValue(backend)!;
                Require(Math.Abs(liveLease.Multiplier - 2.25f) < .0001f && liveLease.InstantStart);
                DeepDungeon.Fsd.Core.EurekaOrthos.EurekaFerocitySpeed.Request(0, 0);
                controller.Update();
                Require(backend.Released);
                host.Actors.Clear();
                host.TerritoryType = 785;
                EventFramework.Dungeon->DeepDungeonId = 2;
                EventFramework.Dungeon->Floor = 100;
                Warm();
            });
#endif
            foreach (var (id, zone, boss, last, terminal, rest, exit) in new[]
            {
                (1u, 607u, 190, 200, 2007544u, 570u, 2006016u),
                (3u, 1108u, 99, 100, 2013285u, 1124u, 2013290u)
            })
            check("standalone-reward-transition-and-rest-" + id, () =>
            {
                config.LocalSpeedMultiplier = 1.75f;
                void VerifySpeed()
                {
                    Warm();
                    var lease = (SpeedLease)typeof(NativeSpeedBackend).GetField("lease", Private)!.GetValue(backend)!;
                    Require(lease.Apply && lease.InstantStart && lease.Multiplier == 1.75f &&
                        lease.Allows(reader.Read(), Environment.TickCount64));
                }
                EventFramework.Dungeon->DeepDungeonId = (byte)id;
                host.TerritoryType = id == 1 ? 606u : zone;
                EventFramework.Dungeon->Floor = (byte)boss;
                Warm(); Require(backend.Released);
                host.TerritoryType = zone;
                EventFramework.Dungeon->Floor = (byte)last;
                host.Flags.Add(ConditionFlag.WatchingCutscene);
                controller.Update(); Require(backend.Released);
                host.Flags.Remove(ConditionFlag.WatchingCutscene);
                controller.Update(); Require(backend.Released);
                VerifySpeed();
                host.Flags.Clear();
                Warm(); Require(backend.Released);
                host.Actors.Add(new StandaloneEvent(terminal));
                VerifySpeed();
                host.Flags.Add(ConditionFlag.BoundByDuty);
                EventFramework.Available = false;
                VerifySpeed();
                EventFramework.Available = true;
                EventFramework.Dungeon->Floor = 1;
                Warm(); Require(backend.Released);
                EventFramework.Dungeon->Floor = (byte)last;
                host.Flags.Clear();
                host.TerritoryType = rest;
                Warm(); Require(backend.Released);
                var portal = new StandaloneEvent(exit);
                host.Actors.Add(portal);
                VerifySpeed();
                host.Flags.Add(ConditionFlag.InCombat);
                controller.Update(); Require(backend.Released);
                host.Flags.Clear();
                VerifySpeed();
                portal.IsTargetable = false;
                controller.Update(); Require(backend.Released);
                host.Actors.Clear();
                host.Flags.UnionWith([ConditionFlag.BoundByDuty, ConditionFlag.InDeepDungeon]);
                host.TerritoryType = zone;
                VerifySpeed();
            });
            check("standalone-master-off-releases", () =>
            { config.LocalSpeedEnabled = false; controller.Update(); Require(backend.Released); });
            check("standalone-ui-switch-and-multiplier-share-row", () =>
            {
                var layout = Dalamud.Bindings.ImGui.ImGui.Layout; layout.Clear(); controller.DrawSettings();
                Require(layout.SequenceEqual(new[] { "checkbox:移速調整##localSpeed", "same-line", "input:倍率##localSpeedMultiplier" }));
            });
        }
        finally { EventFramework.Free(); }
    }
}
