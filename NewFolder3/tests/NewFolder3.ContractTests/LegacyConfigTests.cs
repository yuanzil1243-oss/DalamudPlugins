using System.Reflection;
using System.Text.Json.Nodes;
using Dalamud.Configuration;
using DeepDungeon.Fsd.Runtime;

namespace NewFolder3;

internal static class LegacyConfigTests
{
    internal static int Run()
    {
        int count = 0;
        void Check(string name, Action test) { test(); count++; Console.WriteLine("  ok  legacy-config-" + name); }
        string Sample(int mode) => """
        {"Version":1,"unrelated":{"keep":"value"},"Fsd":{"Rotation":{"Provider":3},"Farming":{
        "DungeonId":4,"Mode":$MODE,"CheckpointEntry":{"StartFloor":31,"StopAfterFloor":50,"ResumeSlot":1},
        "HeavenOnHighEntry":{"StartFloor":21,"StopAfterFloor":30},"Preferences":{
        "Hoh:FreeExploration:Create":{"OpenGold":false,"OpenSilver":true,"OpenBronze":true,"Cycles":3,"Infinite":false},
        "Hoard:Create":{"Cycles":7}}}}}
        """.Replace("$MODE", mode.ToString(System.Globalization.CultureInfo.InvariantCulture));
        foreach (int mode in new[] { 0, 1, 2, 3, 6, 99 })
            Check("other-mode-byte-preserved-" + mode, () =>
            {
                string text = Sample(mode); var r = LegacyConfigurationCompatibility.Normalize(text);
                Assert(!r.Changed && r.Json == text);
            });
        Check("free-mode-4-migrated-with-profiles-and-original-fields", () =>
        {
            var r = LegacyConfigurationCompatibility.Normalize(Sample(4));
            var root = JsonNode.Parse(r.Json)!; var f = root["Fsd"]!["Farming"]!;
            Assert(r.Changed && r.LegacyMode == 4 && f["Mode"]!.GetValue<int>() == 3 && f["FreeExploration"]!.GetValue<bool>());
            Assert(f["FreeExplorationProfiles"]!["4"]!["StartFloor"]!.GetValue<int>() == 31);
            Assert(f["FreeExplorationProfiles"]!["2"]!["Cycles"]!.GetValue<int>() == 3);
            Assert(f["Preferences"]!["Hoard:Create"]!["Cycles"]!.GetValue<int>() == 7);
            Assert(f["CheckpointEntry"]!["ResumeSlot"]!.GetValue<int>() == 1);
            Assert(root["unrelated"]!["keep"]!.GetValue<string>() == "value" && root["Fsd"]!["Rotation"]!["Provider"]!.GetValue<int>() == 3);
            Assert(!LegacyConfigurationCompatibility.Normalize(r.Json).Changed);
        });
        Check("retired-final-boss-loads-without-automatic-start", () =>
        {
            var r = LegacyConfigurationCompatibility.Normalize(Sample(5));
            var f = JsonNode.Parse(r.Json)!["Fsd"]!["Farming"]!;
            Assert(r.Changed && f["Mode"]!.GetValue<int>() == 3 && !f["FreeExploration"]!.GetValue<bool>());
        });
        Check("existing-new-profiles-win", () =>
        {
            var raw = JsonNode.Parse(Sample(4))!;
            raw["Fsd"]!["Farming"]!["FreeExplorationProfiles"] = JsonNode.Parse("{\"4\":{\"StartFloor\":71,\"EndFloor\":80}}");
            var r = LegacyConfigurationCompatibility.Normalize(raw.ToJsonString());
            Assert(JsonNode.Parse(r.Json)!["Fsd"]!["Farming"]!["FreeExplorationProfiles"]!["4"]!["StartFloor"]!.GetValue<int>() == 71);
        });
        Check("exact-backup-idempotency-and-map-checkpoint-preservation", () =>
        {
            string dir = Path.Combine(Path.GetTempPath(), "nf3-compat-" + Guid.NewGuid().ToString("N"));
            try
            {
                Directory.CreateDirectory(Path.Combine(dir, "NewFolder3", "DetailedMapCatalogs"));
                string map = Path.Combine(dir, "NewFolder3", "DetailedMapCatalogs", "keep.txt"); File.WriteAllText(map, "map-checkpoint-sentinel");
                string path = Path.Combine(dir, "NewFolder3.json"); File.WriteAllText(path, Sample(4)); byte[] before = File.ReadAllBytes(path);
                var r = LegacyConfigurationCompatibility.PrepareFile(path);
                Assert(r.Changed && File.ReadAllBytes(r.BackupPath!).SequenceEqual(before));
                Assert(!LegacyConfigurationCompatibility.PrepareFile(path).Changed && File.ReadAllText(map) == "map-checkpoint-sentinel");
            }
            finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
        });
        Check("previous-release-round-trip", () => InTemporaryConfigDirectory((directory, path) =>
        {
            // Shape of the .2308 Dalamud file, using synthetic user selections.
            const string previous = """
                {
                  "$type": "NewFolder3.Configuration, NewFolder3",
                  "Version": 1,
                  "LocalSpeedEnabled": true,
                  "LocalSpeedMultiplier": 1.7,
                  "AntiDisplacementEnabled": true,
                  "ForcedMovementEnabled": false,
                  "Fsd": {
                    "$type": "DeepDungeon.Fsd.Runtime.FsdSettings, DeepDungeon.Fsd.Runtime",
                    "NecromancerAutoOpenBronzeChest": false,
                    "Rotation": { "Provider": 6, "CustomEnableCommand": "/example on", "CustomDisableCommand": "/example off" },
                    "Farming": {
                      "DungeonId": 2, "Mode": 3, "FreeExploration": true,
                      "Preferences": { "DeepProgression:Create": { "Cycles": 7, "OpenSilver": false } },
                      "FreeExplorationProfiles": { "2": { "StartFloor": 21, "EndFloor": 40, "Cycles": 3, "OpenGold": true, "OpenBronze": false } }
                    }
                  }
                }
                """;
            File.WriteAllText(path, previous);
            var version = new Version(0, 7, 55, 2402);
            Configuration? Read() => ReadWithDalamud(directory);
            Configuration Load() => LocalConfigurationUpgrade.Load(path, version, Read, _ => { });
            var loaded = Load();
            AssertSelections(loaded);
            File.WriteAllText(path, SerializeWithDalamud(loaded));
            AssertSelections(Load());
            string snapshot = SnapshotPath(directory, version);
            Assert(File.ReadAllText(snapshot) == previous && File.ReadAllText(path) != previous);

            var nextVersion = new Version(0, 7, 55, 2501);
            AssertSelections(LocalConfigurationUpgrade.Load(path, nextVersion, Read, _ => { }));
            Assert(File.ReadAllBytes(path).SequenceEqual(File.ReadAllBytes(SnapshotPath(directory, nextVersion))));
            Assert(File.ReadAllText(snapshot) == previous);
        }));
        Check("first-run-and-failed-reads-do-not-write-defaults", () => InTemporaryConfigDirectory((directory, path) =>
        {
            var version = new Version(0, 7, 55, 2402);
            Configuration NewLoad() => LocalConfigurationUpgrade.Load(path, version, () => null, _ => { });
            Assert(NewLoad().LocalSpeedMultiplier == 1f && !File.Exists(path));
            const string previous = "{ \"Version\": 1, \"Fsd\": {} }";
            File.WriteAllText(path, previous);
            AssertThrows<InvalidDataException>(() => NewLoad());
            Assert(File.ReadAllText(path) == previous && File.ReadAllText(SnapshotPath(directory, version)) == previous);

            const string broken = "{broken";
            var nextVersion = new Version(0, 7, 55, 2501);
            File.WriteAllText(path, broken);
            AssertThrows<System.Text.Json.JsonException>(() => LocalConfigurationUpgrade.Load(path, nextVersion,
                () => throw new InvalidOperationException("Malformed configuration reached reader."), _ => { }));
            Assert(File.ReadAllText(path) == broken && File.ReadAllText(SnapshotPath(directory, nextVersion)) == broken);
        }));
        return count;
    }
    private static void AssertSelections(Configuration configuration)
    {
        Assert(configuration.LocalSpeedEnabled && configuration.LocalSpeedMultiplier == 1.7f);
        Assert(configuration.AntiDisplacementEnabled && !configuration.ForcedMovementEnabled);
        Assert(!configuration.Fsd.NecromancerAutoOpenBronzeChest);
        configuration.Fsd.Rotation.NormalizeProvider();
        Assert(configuration.Fsd.Rotation.Provider == FsdRotationProvider.AEAssist);
        Assert(configuration.Fsd.Rotation.CustomEnableCommand == "/example on" && configuration.Fsd.Rotation.CustomDisableCommand == "/example off");
        var farming = configuration.Fsd.Farming;
        Assert(farming.DungeonId == 2 && farming.FreeExploration);
        Assert(farming.Preferences["DeepProgression:Create"] is { Cycles: 7, OpenSilver: false });
        Assert(farming.GetFreeExplorationPreferences() is { StartFloor: 21, EndFloor: 40, Cycles: 3, OpenGold: true, OpenBronze: false });
    }

    // Exercise the same typed loader and serializer that Dalamud uses for the plugin interface.
    private static Type PluginConfigurations => typeof(IPluginConfiguration).Assembly.GetType("Dalamud.Configuration.PluginConfigurations", true)!;

    private static Configuration? ReadWithDalamud(string directory)
    {
        var configurations = Activator.CreateInstance(PluginConfigurations,
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null, new object[] { directory }, null);
        var load = PluginConfigurations.GetMethod("LoadForType", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!;
        return (Configuration?)load.MakeGenericMethod(typeof(Configuration)).Invoke(configurations, new object[] { "NewFolder3" });
    }

    private static string SerializeWithDalamud(Configuration configuration)
    {
        var serialize = PluginConfigurations.GetMethod("SerializeConfig", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)!;
        return (string)serialize.Invoke(null, new object[] { configuration })!;
    }

    private static string SnapshotPath(string directory, Version version) =>
        Path.Combine(directory, "NewFolder3", "LocalCompatibilityBackups", $"before-{version}.json");

    private static void InTemporaryConfigDirectory(Action<string, string> test)
    {
        var directory = Directory.CreateTempSubdirectory("nf3-upgrade-");
        try { test(directory.FullName, Path.Combine(directory.FullName, "NewFolder3.json")); }
        finally { directory.Delete(recursive: true); }
    }

    private static void AssertThrows<T>(Action action) where T : Exception
    {
        try { action(); }
        catch (T) { return; }
        throw new InvalidOperationException($"Expected {typeof(T).Name}.");
    }

    private static void Assert(bool value) { if (!value) throw new InvalidOperationException("Legacy configuration contract failed."); }
}
