using System.Numerics;
using DeepDungeon.Fsd.Core.EurekaOrthos;
using DeepDungeon.Fsd.Dalamud.GameState;
using DeepDungeon.Fsd.Dalamud.Runtime;
using global::Dalamud.Game.ClientState.Objects.Types;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.UI;

namespace DeepDungeon.Fsd.Dalamud;

internal partial class FsdEngine
{
    private readonly EurekaCounterWindow counterWindow = new();
    private RunContext? counterOwner;
    private int counterFloor;
    private long nextCounterScan;
    private ulong counterTarget;
    private bool counterHeld;

    // Called before the GCD watchdog and on both sides of the host update.
    // A new hard target requires an immediate check even inside the scan interval.
    private unsafe bool UpdateEurekaCounterGuard()
    {
        if (!IsRunActive || _ddHost?.Context is not { EntryReadyForDuty: true,
                Duty: { DungeonId: 3, IsInDuty: true, IsTransitioning: false, StateReadFailed: false },
                AttemptAborted: false, StatusIsError: false, DutyFailureObserved: false,
                DutyCompletionObserved: false } ctx ||
            ctx.CancellationSource.IsCancellationRequested || !EurekaRuntime.Enabled ||
            Service.LocalPlayer is not { IsDead: false } player || DutyState.IsClientTransitioning ||
            !EurekaCounter.InScope(ctx.Duty.DungeonId, Service.ClientState.TerritoryType,
                ctx.Duty.Floor, player.ClassJob.RowId))
        {
            if (counterOwner != null) ResetCounterGuard();
            return false;
        }

        if (counterOwner != ctx || counterFloor != ctx.Duty.Floor)
        {
            ResetCounterGuard();
            counterOwner = ctx;
            counterFloor = ctx.Duty.Floor;
        }

        long now = Environment.TickCount64;
        ulong target = Service.TargetManager.Target?.GameObjectId ?? 0;
        bool previous = counterHeld;
        ulong danger = 0;
        uint cast = 0, shield = 0;
        if (now >= nextCounterScan || counterTarget != target)
        {
            nextCounterScan = now + 50;
            counterTarget = target;
            // Scan nearby enemies too. Chain Saw can hit a second mob behind the target.
            foreach (var obj in Service.GameObjects)
            {
                if (obj is not IBattleNpc { IsDead: false, CurrentHp: > 0 } mob ||
                    mob.GameObjectId != target && Vector2.DistanceSquared(
                        new(player.Position.X, player.Position.Z), new(mob.Position.X, mob.Position.Z)) > 30 * 30)
                    continue;
                var counter = EurekaCounter.Identify(Service.ClientState.TerritoryType, mob.BaseId, mob.NameId);
                if (counter == default) continue;
                uint action = mob.IsCasting ? mob.CastActionId : 0;
                uint status = 0;
                float left = 0;
                foreach (var s in mob.StatusList)
                    if (s.StatusId == counter.Shield) { status = s.StatusId; left = s.RemainingTime; break; }
                long end = counter.HoldUntil(now, action, mob.TotalCastTime - mob.CurrentCastTime, status, left);
                if (!counterWindow.Observe(mob.GameObjectId, now, end)) continue;
                danger = mob.GameObjectId;
                cast = action;
                shield = status;
            }
            counterHeld = danger != 0;
        }
        if (counterHeld)
        {
            // Preserve self heals and items. Chain Saw may hit a different protected enemy.
            var manager = ActionManager.Instance();
            if (manager != null && manager->ActionQueued && manager->QueuedActionType == ActionType.Action &&
                (manager->QueuedActionId == 25788 || counterWindow.Active(manager->QueuedTargetId.Id, now)))
                manager->ActionQueued = false;
            var ui = UIState.Instance();
            if (ui != null && ui->WeaponState.AutoAttackState.Get())
                EurekaGazePolicy.StopAutos(() => UIState.Instance()->WeaponState.AutoAttackState.Set(false));
            // Let the next permitted weaponskill start autos on the then-current enemy.
        }
        if (previous != counterHeld)
            ctx.RecordDiagnostic?.Invoke("eureka-counter-guard",
                new { floor = counterFloor, hold = counterHeld, danger, target, cast, shield, job = player.ClassJob.RowId });
        return counterHeld;
    }

    private void ResetCounterGuard()
    {
        counterWindow.Clear();
        counterOwner = null;
        counterHeld = false;
        nextCounterScan = 0;
        counterTarget = 0;
    }
}
