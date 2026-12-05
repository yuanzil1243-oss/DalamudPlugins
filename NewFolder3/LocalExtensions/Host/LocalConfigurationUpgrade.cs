using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using DeepDungeon.Fsd.Runtime;

namespace NewFolder3;

internal static class LocalConfigurationUpgrade
{
    internal static Configuration Load(IDalamudPluginInterface pluginInterface, IPluginLog log) =>
        Load(pluginInterface.ConfigFile.FullName, typeof(Configuration).Assembly.GetName().Version!,
            () => pluginInterface.GetPluginConfig() as Configuration, message => log.Warning(message));

    internal static Configuration Load(string path, Version version, Func<Configuration?> read, Action<string> warn)
    {
        var result = LegacyConfigurationCompatibility.PrepareFile(path, version);
        if (result.Changed)
            warn($"[LocalExtensions.Compatibility] Migrated retired local mode {result.LegacyMode}; original preserved at {result.BackupPath}. Select the desired mode before starting.");

        var configuration = read();
        if (configuration?.Fsd != null)
            return configuration;
        if (result.UpgradeBackupPath != null || File.Exists(path))
            throw new InvalidDataException("Existing NewFolder3 configuration could not be loaded. Its contents have been preserved.");
        return new Configuration();
    }
}
