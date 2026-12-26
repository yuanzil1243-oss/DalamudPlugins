namespace DeepDungeon.Fsd.Dalamud;

internal partial class FsdEngine
{
    private bool EvadingWinter()
    {
        if (_ddHost?.Context is not { EntryReadyForDuty: true, Duty: { IsInDuty: true, DungeonId: 3,
                Floor: >= 71 and <= 79, IsTransitioning: false } } || Service.ClientState.TerritoryType != 1106 ||
            Service.LocalPlayer is not { IsDead: false } player ||
            _encounters.Read().Encounter is not { } snapshot) return false;
        var now = DateTime.UtcNow;
        return now - snapshot.CapturedAt <= TimeSpan.FromMilliseconds(500) &&
            MasterPlayer.MechanicRuntime.EurekaFloorEscape.ExposedToWinter(snapshot,
                new(player.Position.X, player.Position.Z), now);
    }

    private bool HoldingForClone => _ddHost?.Context is { } ctx &&
        ctx.CloneHoldUntil > Environment.TickCount64 && ctx.Duty.DungeonId == 3 &&
        ctx.Duty.IsInDuty && !ctx.Duty.IsTransitioning && !ctx.AttemptAborted;

    partial void RestrictOptionalRotation(ref bool suppressOutput)
    {
        suppressOutput |= UpdateEurekaCounterGuard() || EurekaGazePolicy.Holds(_ddHost?.Context) || HoldingForClone || EvadingWinter();
        if (_ddHost?.Context is { } ctx)
            ctx.CloneOutputStopped = HoldingForClone && !_rotationControl.DesiredEnabled &&
                ReadRotationState(EffectiveRotation.Provider) == DeepDungeon.Fsd.Runtime.FsdRotationState.Off;
    }
    partial void SuspendOptionalGcdProtection(ref bool hold) =>
        hold |= UpdateEurekaCounterGuard() || EurekaGazePolicy.Holds(_ddHost?.Context) || HoldingForClone || EvadingWinter() || (IsRunActive && UseEurekaRotation);
}
