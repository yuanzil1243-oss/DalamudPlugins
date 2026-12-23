using System.Numerics;
using Dalamud.Game.ClientState.Objects.Types;
using DeepDungeon.Fsd.Core.EurekaOrthos;
using DeepDungeon.Fsd.Dalamud.Actions;
using DeepDungeon.Fsd.Dalamud.GameState;
using DeepDungeon.Fsd.Dalamud.Runtime;
using DeepDungeon.Fsd.Dalamud.Runtime.Navigation;
using DeepDungeon.Fsd.Dalamud.Utilities;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.Event;

namespace DeepDungeon.Fsd.Dalamud;

/// <summary>One run-owned emergency attack for an out-of-combat AOE that cannot be escaped in time.</summary>
internal sealed class EurekaIdleCastEmergency
{
    private readonly Dictionary<ulong, (uint Action, float Elapsed)> attempts = [];
    private long nextAttempt, nextSkipLog;
    private void Skip(RunContext ctx, IBattleNpc target, string reason, long now)
    {
        if (now < nextSkipLog || target.NameId is not (12203 or 12227)) return;
        nextSkipLog = now + 600;
        ctx.RecordDiagnostic?.Invoke("eureka-emergency-skip", new { floor = ctx.Duty.Floor,
            target = target.GameObjectId, cast = target.CastActionId, reason,
            remaining = target.TotalCastTime - target.CurrentCastTime });
    }
    private ulong voltageTarget;
    private float voltageElapsed;
    // Navigation and dispatch run on the same framework thread. Expire on a missed update.
    [ThreadStatic] private static ulong trappedBy;
    [ThreadStatic] private static long trappedAt;
    internal static void ReportThump(ulong source, bool noEscape)
    {
        trappedBy = noEscape ? source : 0;
        trappedAt = Environment.TickCount64;
    }

    private ulong awaiting;
    private long acceptedAt;
    private int lastFloor;

    internal unsafe void Update(RunContext context)
    {
        var duty = context.Duty;
        var player = Service.LocalPlayer;
        var territory = Service.ClientState.TerritoryType;
        if (!Service.Framework.IsInFrameworkUpdateThread || !EurekaRuntime.Enabled || duty.DungeonId != 3 ||
            !duty.IsInDuty || !context.EntryReadyForDuty || context.StatusIsError || context.AttemptAborted ||
            context.CancellationSource.IsCancellationRequested || context.DutyFailureObserved || context.DutyCompletionObserved ||
            duty.IsTransitioning || DutyState.IsClientTransitioning || duty.StateReadFailed ||
            player is not { IsDead: false } || (!EurekaIdleCastPolicy.SupportsFloor(duty.DungeonId, territory, duty.Floor) &&
                !EurekaThreatPolicy.FinalSet(duty.DungeonId, territory, duty.Floor)))
        { attempts.Clear(); awaiting = voltageTarget = 0; return; }
        var framework = EventFramework.Instance();
        var native = framework == null ? null : framework->GetInstanceContentDeepDungeon();
        if (native == null || native->DeepDungeonId != 3 || native->Floor != duty.Floor) return;
        if (lastFloor != duty.Floor) { attempts.Clear(); awaiting = voltageTarget = 0; lastFloor = duty.Floor; }
        long now = Environment.TickCount64;
        // High Voltage is a combat cast. Do not start a new fight or suppress the
        // normal escape until the game actually stops reporting the cast.
        if (territory == 1108 && player.ClassJob.RowId is 5 or 23 or 31 or 38)
        {
            var gamma = Service.GameObjects.OfType<IBattleNpc>().FirstOrDefault(n =>
                n.NameId == 12224 && n.IsTargetable && !n.IsDead && n.CurrentHp > 0 && n.IsCasting &&
                EurekaThreatPolicy.CanInterruptVoltage(duty.DungeonId, territory, duty.Floor, player.ClassJob.RowId,
                    n.NameId, n.CastActionId, n.IsCastInterruptible, Runtime.Floor.EnemyChaseHelper.IsAggroedToPlayer(n.GameObjectId)));
            if (gamma == null) voltageTarget = 0;
            else if ((voltageTarget != gamma.GameObjectId || gamma.CurrentCastTime < voltageElapsed - .1f) &&
                now >= nextAttempt && !player.IsCasting && !EurekaGazePolicy.Holds(context) &&
                !MasterPlayer.MechanicRuntime.MechanicExecutionState.ActionsBlocked &&
                !context.IsCombatTargetSuppressed(gamma.GameObjectId) &&
                CombatPositionNavigation.CheckAttack(player.Position, gamma.Position, 25).Allowed)
            {
                var actions = ActionManager.Instance();
                if (actions != null && actions->AnimationLock <= .05f &&
                    actions->GetActionStatus(ActionType.Action, 7551, gamma.GameObjectId) == Service.ActionStatus_Ready)
                {
                    nextAttempt = now + 400;
                    bool used = FsdActionExecutor.TryUseAction(ActionType.Action, 7551, gamma.GameObjectId, requireReady: true);
                    if (used) { voltageTarget = gamma.GameObjectId; voltageElapsed = gamma.CurrentCastTime; }
                    context.RecordDiagnostic?.Invoke("eureka-voltage-interrupt", new { floor = duty.Floor,
                        target = gamma.GameObjectId, action = 7551, accepted = used });
                    if (used) return;
                }
            }
        }
        if (!EurekaIdleCastPolicy.SupportsFloor(duty.DungeonId, territory, duty.Floor)) return;
        var monsters = Service.GameObjects.OfType<IBattleNpc>().Where(n => EurekaIdleCastPolicy.MatchesMonster(territory, n.BaseId, n.NameId) &&
            !n.IsDead && n.IsTargetable && n.CurrentHp > 0).ToArray();
        if (awaiting != 0)
        {
            var observed = monsters.FirstOrDefault(n => n.GameObjectId == awaiting);
            if (observed == null || observed.StatusFlags.HasFlag(global::Dalamud.Game.ClientState.Objects.Enums.StatusFlags.InCombat) ||
                !observed.IsCasting || EurekaIdleCastPolicy.Recognize(territory, observed.BaseId, observed.NameId,
                    observed.CastActionId, observed.HitboxRadius) == null || now - acceptedAt > 1500)
            {
                context.RecordDiagnostic?.Invoke("eureka-idle-cast-attack-observed", new { floor = duty.Floor,
                    target = awaiting, inCombat = observed?.StatusFlags.HasFlag(global::Dalamud.Game.ClientState.Objects.Enums.StatusFlags.InCombat),
                    casting = observed?.CastActionId, acceptedAgoMs = now - acceptedAt });
                awaiting = 0;
            }
        }
        foreach (var id in attempts.Keys.ToArray())
            if (!monsters.Any(m => m.GameObjectId == id && m.IsCasting)) attempts.Remove(id);
        if (awaiting != 0 || now < nextAttempt) return;
        var manager = ActionManager.Instance();
        if (manager == null) return;
        string? blocked = EurekaGazePolicy.Holds(context) ? "gaze" :
            MasterPlayer.MechanicRuntime.MechanicExecutionState.ActionsBlocked ? "blocked" :
            player.IsCasting ? "casting" : manager->AnimationLock > .05f ? "animation" : null;
        float speed = DirectMovementController.TryReadNativeMotion(out var motion)
            ? MathF.Max(6, motion.TargetSpeed > 0 ? motion.TargetSpeed : motion.BaseSpeed) : 6;
        bool overlappingRoars = monsters.Count(m => m.NameId == 12230 && m.IsCasting && m.CastActionId == 32937 &&
            !m.StatusFlags.HasFlag(global::Dalamud.Game.ClientState.Objects.Enums.StatusFlags.InCombat) &&
            Vector2.DistanceSquared(new(player.Position.X, player.Position.Z), new(m.Position.X, m.Position.Z)) < 34 * 34) >= 2;
        foreach (var target in monsters.OrderBy(m => m.TotalCastTime - m.CurrentCastTime))
        {
            bool inCombat = target.StatusFlags.HasFlag(global::Dalamud.Game.ClientState.Objects.Enums.StatusFlags.InCombat);
            if (!target.IsCasting || EurekaIdleCastPolicy.Recognize(territory, target.BaseId, target.NameId,
                target.CastActionId, target.HitboxRadius) is not { } threat ||
                !(target.NameId == 12203 && !inCombat && trappedBy == target.GameObjectId) &&
                !EurekaIdleCastPolicy.NeedsEmergencyPull(duty.DungeonId, territory,
                duty.Floor, target.BaseId, target.NameId, inCombat, target.CastActionId,
                target.TotalCastTime - target.CurrentCastTime + .3f,
                Vector2.Distance(new(player.Position.X, player.Position.Z), new(target.Position.X, target.Position.Z)),
                target.HitboxRadius, speed, overlappingRoars)) continue;
            if (target.NameId == 12203 && (inCombat || trappedBy != target.GameObjectId || now - trappedAt > 150 ||
                monsters.Any(m => m.NameId == 12203 && Runtime.Floor.EnemyChaseHelper.IsAggroedToPlayer(m.GameObjectId))))
            { Skip(context, target, "no-fresh-trap-or-ape-engaged", now); continue; }
            if (attempts.TryGetValue(target.GameObjectId, out var previous) && previous.Action == target.CastActionId &&
                target.CurrentCastTime >= previous.Elapsed - .1f) continue;
            var snapshot = context.Encounters.Read().LocalHazards;
            if (snapshot?.Territory == territory && DateTime.UtcNow - snapshot.CapturedAt < TimeSpan.FromMilliseconds(300) &&
                snapshot.Hazards.Any(h => h.SourceId == target.GameObjectId && h.ActionId == threat.HazardAction &&
                    h.Shape.Distance(new(player.Position.X, player.Position.Z)) > .75f)) continue;
            if (blocked != null) { Skip(context, target, blocked, now); continue; }
            if (context.IsCombatTargetSuppressed(target.GameObjectId) ||
                !EurekaRangedPullRuntime.Allows(context, target))
            { Skip(context, target, "target-filter", now); continue; }
            if (target.NameId is not (12203 or 12227) && player.ClassJob.RowId == 25 && CombatPositionNavigation.CheckAttack(player.Position, target.Position, 25).Allowed)
                context.EurekaRotation.EmergencyUntil = now + 120;
            if (!EurekaDreadFinisher.TryChoose(target, out uint action, out float range, idleEmergency: true))
            { Skip(context, target, "no-ready-instant-in-range", now); continue; }
            if (!CombatPositionNavigation.CheckAttack(player.Position, target.Position, range).Allowed)
            { Skip(context, target, "attack-position", now); continue; }
            if (target.NameId is 12203 or 12227 && player.ClassJob.RowId == 25)
                context.EurekaRotation.EmergencyUntil = now + 120;
            nextAttempt = now + 400;
            bool accepted = FsdActionExecutor.TryUseAction(ActionType.Action, action, target.GameObjectId, requireReady: true);
            if (accepted)
            {
                attempts[target.GameObjectId] = (target.CastActionId, target.CurrentCastTime);
                awaiting = target.GameObjectId;
                acceptedAt = now;
                context.PrepareCombat(target.GameObjectId);
            }
            context.RecordDiagnostic?.Invoke("eureka-idle-cast-emergency-pull", new { floor = duty.Floor,
                target = target.GameObjectId, target.BaseId, target.NameId, cast = target.CastActionId, remaining = target.TotalCastTime - target.CurrentCastTime,
                action, accepted, speed });
            break;
        }
    }
}
