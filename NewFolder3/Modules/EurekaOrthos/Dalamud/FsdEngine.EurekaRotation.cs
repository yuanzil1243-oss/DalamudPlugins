using System.Numerics;
using global::Dalamud.Game.ClientState.Conditions;
using global::Dalamud.Game.ClientState.Objects.Enums;
using global::Dalamud.Game.ClientState.Objects.Types;
using DeepDungeon.Fsd.Core.EurekaOrthos;
using DeepDungeon.Fsd.Dalamud.Runtime;
using DeepDungeon.Fsd.Dalamud.Runtime.Floor;
using DeepDungeon.Fsd.Dalamud.Runtime.Navigation;
using DeepDungeon.Fsd.Dalamud.Utilities;
using DeepDungeon.Fsd.Dalamud.Movement;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.Event;
using MasterPlayer.MechanicRuntime;
using NativeObject = FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject;

namespace DeepDungeon.Fsd.Dalamud;

internal partial class FsdEngine
{
    private readonly FsdRotationSettings builtinSettings = new() { Provider = FsdRotationProvider.EurekaBuiltIn };
    private bool builtinEnabled;
    private uint RotationDungeon => dispatch?.Order.Dungeon ?? (IsRunActive && _ddHost?.Context?.FarmingPlan is { } plan
        ? plan.DungeonId : _configuration.Farming.DungeonId);
    private bool EurekaRotationScope => RotationDungeon is >= 1 and <= 4;
    private bool UseEurekaRotation => _configuration.Rotation.UseBuiltIn(RotationDungeon, false) ||
        dispatch != null && _configuration.Rotation.Provider == FsdRotationProvider.Custom &&
        string.IsNullOrWhiteSpace(_configuration.Rotation.CustomEnableCommand) &&
        string.IsNullOrWhiteSpace(_configuration.Rotation.CustomDisableCommand);
    private int RotationLevel(int level) => Math.Min(level,RotationDungeon switch { 1 => 60, 2 => 70, 3 => 90, _ => 100 });

    private bool SetBuiltInEnabled(bool enabled)
    {
        builtinEnabled = enabled;
        if (!enabled) _ddHost?.Context?.EurekaRotation.ClearPack();
        return true;
    }

    private bool ValidateEurekaRotation(out string error)
    {
        var pc = Service.LocalPlayer;
        // A higher-level character is synced upon entry.
        if (pc == null || pc.ClassJob.RowId == 21 && dispatch == null || EurekaJobs.For(pc.ClassJob.RowId, RotationLevel(pc.Level)) == null)
        {
            error = "内置地宫循环支持机工士、黑魔法师、召唤师，战士限组队协作。";
            return false;
        }
        return EurekaJobs.CheckExternal(static name =>
        {
            var gate = Service.PluginInterface.GetIpcSubscriber<bool>(name);
            return gate.HasFunction ? gate.InvokeFunc() : null;
        }, out error);
    }

    private void TickEurekaRotation()
    {
        if (!IsRunActive || !UseEurekaRotation) { builtinEnabled = false; return; }
        if (_ddHost?.Context is not { } ctx || !builtinEnabled || !_rotationControl.DesiredEnabled ||
            !ctx.EntryReadyForDuty || ctx.StatusIsError || ctx.AttemptAborted || ctx.DutyFailureObserved ||
            ctx.CancellationSource.IsCancellationRequested || ctx.DutyCompletionObserved ||
            ctx.FarmingPlan == null || ctx.Duty.DungeonId != RotationDungeon ||
            ctx.Duty is not { IsInDuty:true, IsTransitioning:false, StateReadFailed:false } ||
            !_currentDeepDungeonState.IsValid || _currentDeepDungeonState.IsTransitioning ||
            _currentDeepDungeonState.Floor != ctx.Duty.Floor || RotationDungeon == 3 && !EurekaRuntime.Enabled ||
            ctx.Duty.Floor == 0 || ctx.Duty.Floor >= (RotationDungeon == 1 ? 200 : 100) || HoldingForClone || ctx.CloneOutputStopped ||
            counterHeld || EurekaGazePolicy.Holds(ctx) || EvadingWinter() || MechanicExecutionState.ActionsBlocked ||
            Service.LocalPlayer is not { IsDead:false, Address:not 0 } player ||
            Service.Condition[ConditionFlag.BetweenAreas] || Service.Condition[ConditionFlag.BetweenAreas51] ||
            Service.Condition[ConditionFlag.WatchingCutscene] || Service.Condition[ConditionFlag.WatchingCutscene78] ||
            Service.Condition[ConditionFlag.OccupiedInCutSceneEvent]) return;

        var now = Environment.TickCount64;
        var session = ctx.EurekaRotation;
        if (session.Floor != ctx.Duty.Floor) session.Reset(ctx.Duty.Floor);
        if (now < session.NextCheck || now < session.EmergencyUntil) return;
        session.NextCheck = now + 50;
        try
        {
            EurekaDecision phase = default;
            if (RotationDungeon == 3 && (!EurekaRuntime.TryRead(3,Service.ClientState.TerritoryType,ctx.Duty.Floor,now,out phase) ||
                phase.Phase is not (EurekaPhase.InitialRoom or EurekaPhase.OpenPassage or EurekaPhase.FinishCombat or EurekaPhase.Boss or EurekaPhase.Explore)))
                return;
            var job = EurekaJobs.For(player.ClassJob.RowId,RotationLevel(player.Level));
            if (job == null) { StopForRotationError("当前职业或同步等级不支持内置地宫循环。"); return; }
            if (!ValidateEurekaRotation(out var error)) { StopForRotationError(error); return; }
            RunEurekaJob(ctx,player,job,now,phase);
        }
        catch (Exception ex)
        {
            builtinEnabled = false;
            Service.Log.Error($"[U.Rotation] {ex}");
            StopForRotationError("内置地宫循环异常，已停止任务并保留存档。");
        }
    }

    private unsafe void RunEurekaJob(RunContext ctx, IBattleChara player, IEurekaJobAdapter job,
        long now, EurekaDecision phase)
    {
        var framework = EventFramework.Instance();
        var dd = framework == null ? null : framework->GetInstanceContentDeepDungeon();
        var manager = ActionManager.Instance();
        if (dd == null || dd->DeepDungeonId != RotationDungeon || dd->Floor != ctx.Duty.Floor || manager == null) return;
        var gcd = manager->GetRecastGroupDetail(57);
        if (gcd == null || !float.IsFinite(gcd->Total) || !float.IsFinite(gcd->Elapsed)) return;
        var remaining = gcd->IsActive ? Math.Max(0,gcd->Total-gcd->Elapsed) : 0f;
        var state = ctx.EurekaRotation;
        var recent = state.RecentGcd(now);
        if (recent == 3576 && state.LoggedMp != (int)player.CurrentMp)
        {
            state.LoggedMp = (int)player.CurrentMp;
            EurekaDiagnostics.Record("eureka-ice-mp", new { floor=state.Floor, player.CurrentMp,
                player.MaxMp, elapsedMs=now-state.LastGcdAt, remaining });
        }
        bool combat = Service.Condition[ConditionFlag.InCombat];
        bool boss = ctx.Duty.IsBossFloor || RotationDungeon is 3 or 4 && dd->Floor == 99;
        var selected = Service.TargetManager.Target as IBattleChara;
        var id = ctx.CombatAssist.SelectedId;
        bool hasTarget = (RotationDungeon != 3 || phase.Phase != EurekaPhase.InitialRoom) && _ddHost?.FloorController.AllowsCombatChannel == true &&
            ctx.CombatAssist.AttackDecisionAt == Service.Framework.LastUpdateUTC && id != 0 &&
            selected is { IsDead:false, IsTargetable:true, CurrentHp:>0, MaxHp:>0, Address:not 0 } &&
            selected.GameObjectId == id && !ctx.IsCombatTargetSuppressed(id);
        bool recover = state.CanRecover(now, combat, boss, hasTarget ||
            id != 0 && selected?.GameObjectId == id && !selected.IsDead && selected.CurrentHp > 0 ||
            ctx.ClearingTargetId is > 0 && EnemyChaseHelper.IsAggroedToPlayer(ctx.ClearingTargetId.Value));
        var lifetime = job.Job is 25 or 31
            ? state.Lifetime.Observe(hasTarget ? id : 0, selected?.CurrentHp ?? 0, now) : null;
        if (state.Waiting(now,player.IsCasting || manager->ActionQueued) || manager->AnimationLock > .05f) return;
        if (hasTarget && !boss && !EnemyChaseHelper.IsAggroedToPlayer(id) &&
            (RotationDungeon == 3 && !phase.AllowNewTargets && PartyScenario.Current?.IsAssisting(selected!) != true || !ctx.IsNewCombatTargetAllowed(selected!))) hasTarget = false;
        if (!hasTarget && !recover && !(job.Job is 21 or 27 && boss && !combat)) return;
        if (PartyScenario.Current?.HoldOutput == true) return;
        // A stationary min-hit plan must not restart a hard cast. Keep all real instants.
        bool avoidingThump = RotationDungeon == 3 && ctx.Duty.Floor is >= 71 and <= 79 &&
            EurekaFloorEscape.ExposedToThump(ctx.Encounters.Read().Encounter,
                new(player.Position.X,player.Position.Z), DateTime.UtcNow) != 0;
        // While crossing sand, even a short stop to settle on a rock must not start a hard cast.
        bool crossingSand = RotationDungeon == 4 && dd->Floor == 50 && job.Job is 25 or 27 &&
            player.StatusList.Any(s => s.StatusId == 567);
        bool escaping = RotationDungeon == 3 && !boss && EurekaFloorEscape.UrgentExit(
            ctx.Encounters.Read().LocalHazards, new(player.Position.X,player.Position.Z), DateTime.UtcNow);
        bool moving = avoidingThump || escaping || crossingSand || UserMovementInput.IsActive || DirectMovementController.TryReadNativeMotion(out var motion) &&
            (motion.Speed > .1f || motion.HasInput);
        bool sealedAbilities = !boss && (dd->DeepDungeonBanId == 6 || player.StatusList.Any(s=>s.StatusId==1092));
        bool area = false;
        IBattleChara? extra = null;
        if (RotationDungeon == 3 && job.Job == 25 && !avoidingThump && !escaping && hasTarget && combat && !boss && state.Fresh(now,id) && phase.AllowNewTargets &&
            ctx.Duty.Floor < 40 && player.CurrentHp == player.MaxHp && Service.PartyList.Length <= 1 &&
            !ctx.Duty.PassageOpen && !UserMovementInput.IsActive && dd->DeepDungeonDangerId == 0 &&
            Math.Abs(CombatPositionNavigation.CurrentYOffset-14) <= .1f &&
            ctx.Encounters.Read().LocalHazards is not { Hazards.Length:>0 })
            area = VerifyEurekaPack(ctx,selected!,now,out extra);
        if (extra != null && !moving && remaining <= .05f && state.LastExtra == 0 &&
            selected!.CurrentHp >= selected.MaxHp*.30f && job.AdditionalPull != 0 &&
            TryEurekaSpell(ctx,player,extra,new(job.AdditionalPull),now,moving,remaining,false) is bool accepted)
        {
            if (!accepted) return;
            state.LastExtra = extra.GameObjectId;
            state.LastExtraAt = now;
            state.ClearPack();
            _ddHost?.FloorController.RecordReplayEvent("eureka-pack-add",new {floor=state.Floor,currentId=id,
                target=extra.GameObjectId,accepted=true,action=job.AdditionalPull});
            return;
        }

        float dot = 0;
        if (hasTarget && job.Job == 25)
            foreach (var s in selected!.StatusList)
                if (s.SourceId == player.EntityId && s.StatusId == (RotationLevel(player.Level) >= 92 ? (area ? 3872u : 3871u) : player.Level < 45 ? 161u : job.DotStatus(area)))
                    dot = Math.Max(dot,s.RemainingTime);
        var frame = new EurekaCombatFrame(RotationLevel(player.Level),(int)player.CurrentMp,(int)player.MaxMp,
            combat,moving,sealedAbilities,boss,hasTarget,hasTarget ? (float)selected!.CurrentHp/selected.MaxHp : 0,
            dot,area,recover,remaining,recent,now < state.FireShiftUntil,state.LastParadoxInIce,
            RotationDungeon,state.Weaves,gcd->Total is > 0 and < 1.9f || recent is 7410 or 36978,
            hasTarget && selected!.IsCasting && selected.IsCastInterruptible,
            player.CurrentHp / (float)Math.Max(1u,player.MaxHp),
            hasTarget && selected!.IsCasting && selected.TargetObjectId == player.GameObjectId,
            now < state.WildfireUntil,ctx.Duty.Floor,lifetime);
        if (job.Job == 25 && hasTarget && combat && !sealedAbilities && remaining >= .75f)
        {
            var source = ctx.Encounters.Read();
            uint territory = Service.ClientState.TerritoryType;
            var utc = DateTime.UtcNow;
            var main = BlackMageImpact.Read(source.Encounter, territory, player.Position, player.MaxHp, id, utc);
            var local = BlackMageImpact.Read(source.LocalHazards, territory, player.Position, player.MaxHp, id, utc);
            var mob = selected!;
            bool aimed = mob.IsCasting && mob.CastTargetObjectId == player.GameObjectId;
            // Long direct casts may not have a ground footprint in the mechanic feed.
            bool direct = aimed && mob.TotalCastTime >= 2.5f &&
                mob.TotalCastTime - mob.CurrentCastTime is >= .25f and <= 3f;
            frame = frame with
            {
                UnderAttack = aimed || mob.TargetObjectId == player.GameObjectId || EnemyChaseHelper.IsAggroedToPlayer(id),
                IncomingImpact = main.Other || local.Other,
                ThreatFromTarget = main.Target || local.Target || direct
            };
        }
        if (job.Job == 31 && hasTarget && combat && !boss && !sealedAbilities &&
            remaining >= .65f && frame.Weaves < (frame.ShortGcd ? 1 : 2) && Machinist.ShortTarget(frame))
        {
            // Only count enemies already fighting us. Do not select or pull one here.
            foreach (var obj in Service.GameObjects)
                if (obj is IBattleChara other && other.GameObjectId != id &&
                    other.ObjectKind == ObjectKind.BattleNpc && (BattleNpcSubKind)other.SubKind == BattleNpcSubKind.Combatant &&
                    other.IsTargetable && !other.IsDead && other.CurrentHp > 0 && other.TargetObjectId == player.GameObjectId &&
                    Vector3.DistanceSquared(other.Position,player.Position) <= 25*25 &&
                    !ctx.IsCombatTargetSuppressed(other.GameObjectId) && EnemyChaseHelper.IsAggroedToPlayer(other.GameObjectId))
                {
                    frame = frame with { HasEngagedFollowup = true };
                    break;
                }
        }
        if (job.Job == 27 && hasTarget && !boss && remaining <= .05f)
            frame = frame with { AllowArea = !ctx.Duty.PassageOpen && PetImpactClear(selected!) };
        foreach (var spell in job.Choose(frame,player))
        {
            if (spell.Ability && sealedAbilities || spell.Aim == EurekaAim.Area && !area) continue;
            var target = spell.Aim == EurekaAim.Self ? player : hasTarget ? selected : null;
            if (target != null && TryEurekaSpell(ctx,player,target,spell,now,moving,remaining,area) != null) return;
        }
        if (hasTarget && remaining <= .05f && now-state.LastDiagnostic >= 2000)
        {
            state.LastDiagnostic=now;
            _ddHost?.FloorController.RecordReplayEvent("eureka-rotation-wait",
                new { floor=state.Floor,id,job=job.Job,frame.Level,frame.Mp,combat,moving,sealedAbilities,area });
        }
    }

    // Elemental summons can carry an unlisted pet splash even when the command
    // itself is marked single-target. Use a conservative horizontal exclusion.
    private static bool PetImpactClear(IBattleChara center)
    {
        foreach (var obj in Service.GameObjects)
        {
            if (obj is not IBattleChara mob || mob.GameObjectId == center.GameObjectId ||
                mob.ObjectKind != ObjectKind.BattleNpc || (BattleNpcSubKind)mob.SubKind != BattleNpcSubKind.Combatant ||
                mob.IsDead || mob.CurrentHp == 0) continue;
            float dx = mob.Position.X-center.Position.X, dz = mob.Position.Z-center.Position.Z;
            float radius = 8 + mob.HitboxRadius;
            if (dx*dx + dz*dz <= radius*radius) return false;
        }
        return true;
    }

    private static bool VerifyEurekaPack(RunContext ctx, IBattleChara center,long now,out IBattleChara? extra)
    {
        extra = null;
        var state=ctx.EurekaRotation;
        int engaged=0;
        IBattleChara? candidate=null;
        foreach (var obj in Service.GameObjects)
        {
            if (obj is not IBattleChara mob || mob.ObjectKind != ObjectKind.BattleNpc ||
                (BattleNpcSubKind)mob.SubKind != BattleNpcSubKind.Combatant || mob.IsDead || mob.CurrentHp==0) continue;
            float gap = Vector2.Distance(new(mob.Position.X,mob.Position.Z),new(center.Position.X,center.Position.Z));
            if (gap > 8 + mob.HitboxRadius) continue;
            if (!mob.IsTargetable || mob.IsCasting || gap>5 || !ctx.EurekaPace.Eligible(state.Floor,mob.BaseId,mob.NameId) ||
                ctx.IsPullExcluded(mob) || ctx.IsCombatTargetSuppressed(mob.GameObjectId) ||
                mob.StatusList.Any(s=>s.StatusId==EurekaCombatGate.DreadBeastAura)) return false;
            if (EnemyChaseHelper.IsAggroedToPlayer(mob.GameObjectId)) { engaged++; continue; }
            if (state.ExtraTarget == 0 || mob.StatusFlags.HasFlag(StatusFlags.InCombat) ||
                !ctx.IsNewCombatTargetAllowed(mob)) return false;
            if (mob.GameObjectId == state.ExtraTarget) candidate=mob;
        }
        if (engaged != state.PackSize || !EnemyChaseHelper.IsAggroedToPlayer(center.GameObjectId)) return false;
        extra=candidate;
        return state.AllowArea(now,center.GameObjectId,engaged,true);
    }

    // null means no request was made. Both rejection and acceptance consume this tick.
    private unsafe bool? TryEurekaSpell(RunContext ctx, IBattleChara player, IBattleChara target,
        EurekaSpell spell,long now,bool moving,float remaining,bool area)
    {
        var manager=ActionManager.Instance();
        if (manager==null || target.Address==0 || manager->ActionQueued || player.IsCasting ||
            manager->AnimationLock>.05f || !spell.Ability && remaining>.05f ||
            MechanicExecutionState.ActionsBlocked || !builtinEnabled) return null;
        uint adjusted=manager->GetAdjustedActionId(spell.Id);
        uint job = player.ClassJob.RowId;
        bool boss = ctx.Duty.IsBossFloor || RotationDungeon is 3 or 4 && ctx.Duty.Floor == 99;
        bool mch = job == 31;
        if (job == 21 && (PartyScenario.Current == null ||
            !Warrior.Allowed(adjusted,boss,DeepDungeon.Fsd.Runtime.DeepDungeonBossPolicy.UsesSpin(RotationDungeon,ctx.Duty.Floor)) ||
            spell.Id == 48 && (adjusted != 48 || player.StatusList.Any(s => s.StatusId == 91)))) return null;
        if (job == 27 && !boss && (Summoner.Splash(adjusted) ||
            Summoner.PetSplash(adjusted,player.Level) && (ctx.Duty.PassageOpen || !PetImpactClear(target)))) return null;
        if (mch && (adjusted != spell.Id || !Machinist.Allowed(adjusted,RotationDungeon,
            ctx.Duty.IsBossFloor || RotationDungeon is 3 or 4 && ctx.Duty.Floor == 99))) return null;
        bool leyLines = spell.Id == EurekaBlackMage.LeyLines;
        if (leyLines && (adjusted != spell.Id || moving)) return null;
        if (adjusted==0 || manager->GetActionStatus(ActionType.Action,adjusted,leyLines ? 0xE0000000UL : target.GameObjectId)!=Service.ActionStatus_Ready)
            return null;
        var row=Service.DataManager.GetExcelSheet<Lumina.Excel.Sheets.Action>()?.GetRowOrDefault(adjusted);
        if (row is not { } data || data.ClassJobLevel > player.Level ||
            (moving || spell.InstantOnly) && ActionManager.GetAdjustedCastTime(ActionType.Action,adjusted,true)>0) return null;
        if (spell.Aim != EurekaAim.Self)
        {
            if (PartyScenario.Current != null && ctx.Duty.PassageOpen && !ctx.Duty.IsBossFloor &&
                !(RotationDungeon is 3 or 4 && ctx.Duty.Floor == 99) &&
                (data.EffectRange > 0 || !ctx.IsNewCombatTargetAllowed(target))) return null;
            if (!data.CanTargetHostile || !Service.Available_GetActinoInRangeOrLoSStatus.Contains(
                ActionManager.GetActionInRangeOrLoS(adjusted,(NativeObject*)player.Address,(NativeObject*)target.Address))) return null;
            if (spell.Aim == EurekaAim.Area)
            {
                if (!area || data.CastType != 2 || data.EffectRange > 5 ||
                    Service.TargetManager.Target?.GameObjectId != target.GameObjectId ||
                    !VerifyEurekaPack(ctx,target,now,out _)) return null;
            }
            else if (data.CastType != 1 &&
                !(boss && (job == 27 && Summoner.Splash(adjusted) || job == 21 && adjusted is 25753 or 36925 ||
                    job == 25 && adjusted == 7422)) && !(mch && adjusted is 25788 or 2890 or 36979 or 36980 or 36981 or 36982)
                && !(adjusted == 36989 && RotationDungeon == 4)) return null;
        }
        bool reassembledBefore = player.ClassJob.RowId == 31 && player.StatusList.Any(s => s.StatusId == 851);
        var feet = player.Position;
        var accepted = leyLines
            ? data.CastType == 7 && manager->UseActionLocation(ActionType.Action,adjusted,0xE0000000UL,&feet,0,0)
            : FsdActionExecutor.TryUseAction(ActionType.Action,adjusted,target.GameObjectId,requireReady:false);
        var state=ctx.EurekaRotation;
        if (accepted)
        {
            if (spell.Aim != EurekaAim.Self) state.PullPendingUntil = now + 3500;
            bool iceParadox = false;
            if (adjusted is 154 or 3576 or 152 or 149 or 16506 or 25797)
            {
                var gauge=Service.JobGauges.Get<global::Dalamud.Game.ClientState.JobGauge.Types.BLMGauge>();
                iceParadox = adjusted == 25797 && gauge.UmbralIceStacks > 0;
                if (adjusted == 149)
                    state.FireShiftUntil = gauge.UmbralIceStacks == 3 ? now + 1800 : 0;
                EurekaDiagnostics.Record("eureka-ice-request", new { floor=state.Floor, adjusted,
                    player.Level, player.CurrentMp, player.MaxMp, gauge.AstralFireStacks, gauge.UmbralIceStacks, gauge.UmbralHearts, gauge.IsParadoxActive,
                    inCombat=Service.Condition[ConditionFlag.InCombat],
                    recent=state.RecentGcd(now), elapsedMs=state.LastGcdAt==0 ? -1 : now-state.LastGcdAt });
            }
            state.Sent(adjusted,now,spell.Ability,target.EntityId,iceParadox);
        }
        else state.NextCheck=now+180;
        _ddHost?.FloorController.RecordReplayEvent("eureka-rotation-action",new { floor=state.Floor,
            requested=spell.Id,adjusted,aim=spell.Aim.ToString(),target=target.GameObjectId,
            accepted, moving, mp=player.CurrentMp, area, player.Level, spell.Ability, reassembledBefore });
        return accepted;
    }
}
