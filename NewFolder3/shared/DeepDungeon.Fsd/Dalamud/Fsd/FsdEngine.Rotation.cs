using global::Dalamud.Plugin.Ipc;
using DeepDungeon.Fsd.Core;
using global::Dalamud.Game.ClientState.Conditions;

namespace DeepDungeon.Fsd.Dalamud;

internal partial class FsdEngine
{
    private static ICallGateSubscriber<bool>? _wrathRotationState, _rsrRotationState, _promeRotationState, _promeRotationStop, _promeRotationStart;
    private static ICallGateSubscriber<string, object>? _rsrRotationMode;
    private static readonly DateTime[] RotationErrorRetryAt = new DateTime[Enum.GetValues<FsdRotationProvider>().Length + 1];

    private FsdRotationSettings EffectiveRotation
    {
        get
        {
#if NEWFOLDER3_U_MODULE
            if (UseEurekaRotation) return builtinSettings;
#endif
            return _configuration.Rotation;
        }
    }

    private void UpdateCompanionControls()
    {
        ValidateExternalSaveCharacter();
        UpdateAeLifecycle();
        var mode = _ddHost?.Context?.FarmingPlan?.Mode;
        if (IsRunActive && !EffectiveRotation.TryValidate(out var error))
        {
            StopForRotationError(error);
            return;
        }
        bool inCombat = Service.Condition[ConditionFlag.InCombat];
        _ddHost?.Context?.ObserveCombatState(inCombat);
        var hintSuppression = MasterPlayer.MechanicRuntime.MechanicExecutionState.ActionsBlocked;
        if (IsRunActive && _encounters.Read().Encounter is { Hints: { } hints } snapshot
            && snapshot.Territory == (ushort)Service.ClientState.TerritoryType
            && DateTime.UtcNow - snapshot.CapturedAt <= TimeSpan.FromMilliseconds(500))
        {
            hintSuppression |= !snapshot.BossDead && hints.HoldFire;
            if (_ddHost?.FloorController.UsesEncounterCoordination == true)
                hintSuppression |= hints.ForceCancelCast || hints.Mode == MasterPlayer.MechanicRuntime.EncounterMovementMode.Pyretic && hints.ModeActive(DateTime.UtcNow);
        }
        // External rotation providers can initiate a pull independently of navigation.
        if (!inCombat && _currentDeepDungeonState.FloorKind == DeepDungeonFloorKind.Boss &&
            _ddHost?.FloorController.ReadyForBossPull(_currentDeepDungeonState.DungeonId, _currentDeepDungeonState.Floor) != true)
            hintSuppression = true;
        hintSuppression |= Runtime.PartyScenario.Current?.HoldOutput == true;
        RestrictOptionalRotation(ref hintSuppression);
        _rotationControl.Update(IsRunActive && Runtime.PartyScenario.Current?.Held != true, mode, _currentDeepDungeonState,
            inCombat, EffectiveRotation, hintSuppression,
            _ddHost?.Context?.CombatPreparationSequence ?? 0,
            Service.LocalPlayer is { IsDead: false } &&
            !Service.Condition[ConditionFlag.BetweenAreas] && !Service.Condition[ConditionFlag.BetweenAreas51]);
        if (IsRunActive && _rotationControl.FailedProvider is { } failed)
            StopForRotationError($"無法{(_rotationControl.DesiredEnabled ? "啟用" : "關閉")}輸出：{GetRotationProviderLabel(failed)}。");
    }

    partial void RestrictOptionalRotation(ref bool suppressOutput);

    private void StopForRotationError(string error)
    {
        _farmingError = error;
        Service.Log.Warning($"[FSD.Rotation] Stopping FSD: {error}");
        _ddHost?.StopFsd("rotation-control-failure", new { error, provider = EffectiveRotation.Provider.ToString(),
            desiredEnabled = _rotationControl.DesiredEnabled, state = _currentDeepDungeonState,
            playerAvailable = Service.LocalPlayer != null, inCombat = Service.Condition[ConditionFlag.InCombat],
            betweenAreas = Service.Condition[ConditionFlag.BetweenAreas], betweenAreas51 = Service.Condition[ConditionFlag.BetweenAreas51] });
        RestoreAeOutput();
    }

    private void RecordRotationControl(FsdRotationControlEvent control)
    {
        RotationControlDiagnostics.Record(control.Provider, () =>
        {
            var installed = Service.PluginInterface.InstalledPlugins.FirstOrDefault(plugin => control.Provider switch
            {
                FsdRotationProvider.RotationSolverReborn => plugin.InternalName is "RotationSolver" or "RotationSolverReborn",
                FsdRotationProvider.WrathCombo => plugin.InternalName == "WrathCombo",
                FsdRotationProvider.PromeRotation => plugin.InternalName == "PromeRotation",
                FsdRotationProvider.InsertNameHere3 => plugin.InternalName == "InsertNameHere3",
                _ => false
            });
            return (installed?.InternalName, installed?.Version);
        }, (plugin, version) => _ddHost?.FloorController.RecordReplayEvent("rotation-control", new {
            provider = control.Provider.ToString(), control.Enabled, before = control.Before.ToString(),
            after = control.After.ToString(), control.Accepted, control.Reason, control.DungeonId, control.Floor,
            plugin, version,
            playerAvailable = Service.LocalPlayer != null, job = Service.LocalPlayer?.ClassJob.RowId,
            inCombat = Service.Condition[ConditionFlag.InCombat], state = _currentDeepDungeonState }),
            error => Service.Log.Warning($"[FSD.Rotation] Output diagnostic recording failed; control result unchanged: {error}"));
    }

    private bool TryValidateRotation(out string error)
    {
        var settings = EffectiveRotation;
#if NEWFOLDER3_U_MODULE
        if (settings.Provider == FsdRotationProvider.EurekaBuiltIn) return ValidateEurekaRotation(out error);
#endif
        if (!settings.TryValidate(out error)) return false;
        if (settings.Provider == FsdRotationProvider.Custom)
        {
            if (HasRegisteredCommand(settings.CustomEnableCommand) && HasRegisteredCommand(settings.CustomDisableCommand)) return true;
            error = "自訂輸出指令不可用，請確認插件已載入。";
            return false;
        }
        if (ReadRotationState(settings.Provider) != FsdRotationState.Unavailable) return true;
        error = $"自動輸出插件不可用：{GetRotationProviderLabel(settings.Provider)}。";
        return false;
    }

    private static bool HasRegisteredCommand(string command)
    {
        string value = command.Trim();
        int end = 0;
        while (end < value.Length && !char.IsWhiteSpace(value[end])) end++;
        return Service.CommandManager.Commands.ContainsKey(value[..end]);
    }

    private FsdRotationState ReadRotationState(FsdRotationProvider provider)
    {
        if (provider == FsdRotationProvider.Custom) return FsdRotationState.Unknown;
        try
        {
            ICallGateSubscriber<bool> read;
            switch (provider)
            {
#if NEWFOLDER3_U_MODULE
                case FsdRotationProvider.EurekaBuiltIn:
                    return builtinEnabled && IsRunActive && UseEurekaRotation ? FsdRotationState.On : FsdRotationState.Off;
#endif
                case FsdRotationProvider.AEAssist:
                    return ReadAeState();
                case FsdRotationProvider.RotationSolverReborn:
                    _rsrRotationMode ??= Service.PluginInterface.GetIpcSubscriber<string, object>("RotationSolverReborn.ChangeOperatingMode");
                    if (!_rsrRotationMode.HasAction) return FsdRotationState.Unavailable;
                    read = _rsrRotationState ??= Service.PluginInterface.GetIpcSubscriber<bool>("RotationSolverReborn.AutorotationActive");
                    break;
                case FsdRotationProvider.WrathCombo:
                    if (!Service.CommandManager.Commands.ContainsKey("/wrath")) return FsdRotationState.Unavailable;
                    read = _wrathRotationState ??= Service.PluginInterface.GetIpcSubscriber<bool>("WrathCombo.GetAutoRotationState");
                    break;
                case FsdRotationProvider.InsertNameHere3:
                    return Service.CommandManager.Commands.ContainsKey("/inh3")
                        ? FsdRotationState.Unknown : FsdRotationState.Unavailable;
                case FsdRotationProvider.PromeRotation:
                    _promeRotationStart ??= Service.PluginInterface.GetIpcSubscriber<bool>("PromeRotation.IPC.Start");
                    _promeRotationStop ??= Service.PluginInterface.GetIpcSubscriber<bool>("PromeRotation.IPC.Stop");
                    if (!_promeRotationStart.HasFunction || !_promeRotationStop.HasFunction) return FsdRotationState.Unavailable;
                    read = _promeRotationState ??= Service.PluginInterface.GetIpcSubscriber<bool>("PromeRotation.IPC.IsRunning");
                    break;
                default: return FsdRotationState.Unavailable;
            }
            return !read.HasFunction ? FsdRotationState.Unknown : read.InvokeFunc() ? FsdRotationState.On : FsdRotationState.Off;
        }
        catch (Exception error)
        {
            _ddHost?.FloorController.RecordReplayEvent("rotation-state-read-error", new {
                provider = provider.ToString(), error = error.ToString(), state = _currentDeepDungeonState });
            Service.Log.Warning($"[FSD.Rotation] ReadRotationState provider={provider} error={error}");
            return FsdRotationState.Unavailable;
        }
    }

    private bool SetRotationEnabled(FsdRotationProvider provider, bool enabled, string customCommand)
    {
        try
        {
            bool succeeded;
            if (provider == FsdRotationProvider.RotationSolverReborn)
            {
                // Dalamud converts the string to the provider's enum. Manual keeps hostile target selection with FSD; direct mode setting avoids slash-command toggles.
                (_rsrRotationMode ??= Service.PluginInterface.GetIpcSubscriber<string, object>("RotationSolverReborn.ChangeOperatingMode"))
                    .InvokeAction(enabled ? "Manual" : "Off");
                succeeded = true;
            }
            else succeeded = provider switch
            {
#if NEWFOLDER3_U_MODULE
                FsdRotationProvider.EurekaBuiltIn => SetBuiltInEnabled(enabled),
#endif
                FsdRotationProvider.AEAssist => EnsureAeOutput() && _aeOutput!.TrySet(enabled),
                FsdRotationProvider.WrathCombo => Service.CommandManager.ProcessCommand(enabled ? "/wrath auto on" : "/wrath auto off"),
                FsdRotationProvider.InsertNameHere3 => Service.CommandManager.ProcessCommand(enabled ? "/inh3 on" : "/inh3 off"),
                FsdRotationProvider.PromeRotation => (enabled
                    ? _promeRotationStart ??= Service.PluginInterface.GetIpcSubscriber<bool>("PromeRotation.IPC.Start")
                    : _promeRotationStop ??= Service.PluginInterface.GetIpcSubscriber<bool>("PromeRotation.IPC.Stop")).InvokeFunc(),
                FsdRotationProvider.Custom => FsdRotationSettings.IsSingleSlashCommand(customCommand) &&
                    HasRegisteredCommand(customCommand) && Service.CommandManager.ProcessCommand(customCommand.Trim()),
                _ => false
            };
            if (succeeded) Service.Log.Info($"[FSD.Rotation] {(enabled ? "Enable" : "Disable")} request accepted for {provider}; " +
                (provider == FsdRotationProvider.AEAssist ? "AE switch lease will restore prior values on release." : "stop will not restore output."));
            else LogRotationFailure(provider, "mode request was not accepted");
            return succeeded;
        }
        catch (Exception error)
        {
            _ddHost?.FloorController.RecordReplayEvent("rotation-control-error", new {
                provider = provider.ToString(), enabled, error = error.ToString(), state = _currentDeepDungeonState });
            LogRotationFailure(provider, error.Message);
            return false;
        }
    }

    private static void LogRotationFailure(FsdRotationProvider provider, string error)
    {
        var now = DateTime.UtcNow;
        if (now < RotationErrorRetryAt[(int)provider]) return;
        RotationErrorRetryAt[(int)provider] = now.AddSeconds(5);
        Service.Log.Warning($"[FSD.Rotation] Cannot set output for {provider}: {error}");
    }
}
