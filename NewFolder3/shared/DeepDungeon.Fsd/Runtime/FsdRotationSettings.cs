namespace DeepDungeon.Fsd.Runtime;

// Keep existing manual selections stable; legacy value 0 migrates to empty custom configuration.
public enum FsdRotationProvider
{
    RotationSolverReborn = 1, WrathCombo = 2, PromeRotation = 3, Custom = 4, InsertNameHere3 = 5, AEAssist = 6,
#if NEWFOLDER3_U_MODULE
    EurekaBuiltIn = 7,
#endif
}
public enum FsdRotationState { Unavailable, Unknown, Off, On }

public sealed class FsdRotationSettings
{
    private const int RemovedBuiltInProvider = 6;

    public FsdRotationProvider Provider { get; set; } = FsdRotationProvider.Custom;
#if NEWFOLDER3_U_MODULE
    // Keep the normal provider and its commands intact for other scenarios.
    public bool EurekaBuiltIn { get; set; }
    public bool UseBuiltIn(uint dungeon, bool freeExploration) =>
        dungeon switch { 3 => EurekaBuiltIn, 1 or 2 or 4 => (BuiltInMask & (1 << (int)dungeon)) != 0, _ => false };
    public int BuiltInMask { get; set; }
    public void SelectBuiltIn(uint dungeon, bool enabled)
    {
        if (dungeon == 3) EurekaBuiltIn = enabled;
        else if (dungeon is 1 or 2 or 4)
        {
            int bit = 1 << (int)dungeon;
            BuiltInMask = enabled ? BuiltInMask | bit : BuiltInMask & ~bit;
        }
    }
#endif
    public string CustomEnableCommand { get; set; } = string.Empty;
    public string CustomDisableCommand { get; set; } = string.Empty;

    public void NormalizeProvider()
    {
        // Leave the retired selection invalid until the user chooses another provider.
        if ((int)Provider != RemovedBuiltInProvider && !Enum.IsDefined(Provider)) Provider = FsdRotationProvider.Custom;
    }

    public bool TryValidate(out string error)
    {
        if (!Enum.IsDefined(Provider))
            error = "請選擇自動輸出插件。";
        else if (Provider == FsdRotationProvider.Custom &&
                 (string.IsNullOrWhiteSpace(CustomEnableCommand) || string.IsNullOrWhiteSpace(CustomDisableCommand)))
            error = "請選擇自動輸出插件。";
        else if (Provider == FsdRotationProvider.Custom &&
                 (!IsSingleSlashCommand(CustomEnableCommand) || !IsSingleSlashCommand(CustomDisableCommand)))
            error = "自訂輸出需要有效的啟用及關閉指令。";
        else { error = string.Empty; return true; }
        return false;
    }

    public static bool IsSingleSlashCommand(string? command)
    {
        if (string.IsNullOrWhiteSpace(command)) return false;
        ReadOnlySpan<char> value = command.AsSpan().Trim();
        return value.Length > 1 && value[0] == '/' && !char.IsWhiteSpace(value[1]) &&
            value.IndexOfAny('\r', '\n', '\0') < 0;
    }
}
