using System.Numerics;
using DeepDungeon.Fsd.Core.EurekaOrthos;
using DeepDungeon.Fsd.Dalamud.Actions;
using DeepDungeon.Fsd.Dalamud.Movement;
using DeepDungeon.Fsd.Dalamud.GameState;
using DeepDungeon.Fsd.Dalamud.Runtime.Helpers;
using DeepDungeon.Fsd.Dalamud.Runtime.Navigation;
using global::Dalamud.Game.ClientState.Objects.Types;
using global::Dalamud.Game.ClientState.Objects.Enums;
using FFXIVClientStructs.FFXIV.Client.Game;
using MasterPlayer.MechanicRuntime;

namespace DeepDungeon.Fsd.Dalamud.Runtime.Floor;

internal sealed partial class FloorExplorationController
{
    private ulong paceTarget, preparedNext;
    private long paceStarted, nextPace, nextPreview, previewUntil;
    private uint paceType, paceName;
    private bool paceSolo, paceEvasion;
    private int packFloor;
    private Vector3 advanceStop;
    private ulong advancingToward;

    // Only defer a salamander when its own room still has a legal alternative.
    // Two salamanders alone must never exclude each other. Aggro is handled first.
    private readonly List<(ulong Id, int Room)> amphibians = [];
    private unsafe void RefreshEurekaRoomOrder()
    {
        _ctx.EurekaDeferredAmphibians.Clear();
        if (!EurekaThreatPolicy.AmphibianRooms(DungeonId, Service.ClientState.TerritoryType, Floor) ||
            _scopeDd == null || NormalGraph?.GetCompleteCenters(_scopeDd) is not { } centers) return;
        amphibians.Clear();
        uint ordinaryRooms = 0;
        foreach (var obj in Service.GameObjects)
        {
            if (obj is not IBattleNpc mob || !LiveEnemy(mob) || _ctx.IsCombatTargetSuppressed(mob.GameObjectId)) continue;
            int room = RoomGraph.GetRoomIndexForPosition(centers, mob.Position);
            if (room is < 0 or >= 25) continue;
            if (EurekaThreatPolicy.IsAmphibian(mob.BaseId, mob.NameId))
                amphibians.Add((mob.GameObjectId, room));
            else if (!_ctx.IsPullExcluded(mob) && EurekaCombatGate.Allows(_ctx, mob))
                ordinaryRooms |= 1u << room;
        }
        foreach (var (id, room) in amphibians)
            if (EurekaThreatPolicy.DeferAmphibian(room, ordinaryRooms))
                _ctx.EurekaDeferredAmphibians.Add(id);
    }

    private float ScoreEurekaMob(IBattleChara actor, float distance) =>
        _ctx.EurekaPace.Score(Service.LocalPlayer?.ClassJob.RowId ?? 0, actor.BaseId, Floor, distance,
            preparedNext == actor.GameObjectId && Environment.TickCount64 <= previewUntil);

    private static bool LiveEnemy(IBattleChara actor) => actor.ObjectKind == ObjectKind.BattleNpc &&
        (BattleNpcSubKind)actor.SubKind == BattleNpcSubKind.Combatant && actor.IsTargetable &&
        !actor.IsDead && actor.CurrentHp > 0;

    private unsafe void UpdateEurekaPace(IBattleChara player)
    {
        long now = Environment.TickCount64;
        if (now >= nextPace) _ctx?.EurekaRotation.ClearPack();
        if (now < nextPace || _ctx == null || player.IsDead || !EurekaRuntime.Enabled ||
            !EurekaRuntime.TryRead(3,Service.ClientState.TerritoryType,Floor,now,out var phase) ||
            EurekaRuntime.Frame?.Generation != Generation ||
            !_ctx.EntryReadyForDuty || _ctx.StatusIsError || _ctx.AttemptAborted ||
            _ctx.Duty.IsTransitioning || _ctx.Duty.StateReadFailed || _ctx.DutyFailureObserved ||
            _ctx.CancellationSource.IsCancellationRequested || _scopeDd == null || _scopeDd->Floor != Floor)
            return;
        nextPace = now + 120;
        if (paceTarget == 0 && !_normalActivity.InCombat) return;
        var currentId = _ctx.ClearingTargetId ?? Service.TargetManager.Target?.GameObjectId ?? 0;
        IBattleChara? current = null, previous = null;
        foreach (var obj in Service.GameObjects)
        {
            if (obj is not IBattleChara actor) continue;
            if (actor.GameObjectId != currentId && paceSolo && LiveEnemy(actor) &&
                actor.StatusFlags.HasFlag(StatusFlags.InCombat) && EnemyChaseHelper.IsAggroedToPlayer(actor.GameObjectId))
                paceSolo=false;
            if (actor.GameObjectId == currentId) current = actor;
            if (actor.GameObjectId == paceTarget) previous = actor;
        }
        if (paceTarget != 0 && previous != null && previous.BaseId == paceType &&
            (previous.IsDead || previous.CurrentHp == 0))
        {
            float seconds = (now-paceStarted)/1000f;
            RecordReplayEvent("eureka-kill-time",new {floor=Floor,id=paceTarget,baseId=paceType,
                nameId=paceName, seconds, solo=paceSolo, evasion=paceEvasion, next=preparedNext});
            if (paceSolo && !paceEvasion) _ctx.EurekaPace.Observe(player.ClassJob.RowId,paceType,seconds);
            paceTarget = 0;
        }
        if (!_normalActivity.InCombat)
        {
            paceTarget = 0;
            return;
        }
        if (current == null || !LiveEnemy(current) || !EnemyChaseHelper.IsAggroedToPlayer(currentId)) return;
        if (paceTarget != currentId)
        {
            paceTarget=currentId; paceStarted=now; paceType=current.BaseId; paceName=current.NameId;
            paceEvasion=false;
            paceSolo=current.MaxHp>0 && current.CurrentHp>=current.MaxHp*.75f;
            preparedNext=0;
            nextPreview=0;
        }
        if (!paceEvasion && Floor is >= 61 and <= 69)
            paceEvasion = current.StatusList.Any(s => s.StatusId == EurekaThreatPolicy.EvasionUp);
        if (!phase.AllowNewTargets || phase.Offset != 14 || _ctx.Duty.PassageOpen || _normalActivity.PassageOpen ||
            _ctx.EurekaSinglePullFloor == Floor || _ctx.EurekaSecondaryPullTargetId != 0 ||
            NormalGraph == null || LastObservedRoomIndex < 0 || LastObservedRoomIndex >= 25) return;
        var centers = NormalGraph.GetCompleteCenters(_scopeDd);
        if (centers == null) return;
        bool exploding = current.IsCasting && current.CastActionId is 32381 or 32410 or 32452;
        if ((exploding || current.CurrentHp <= current.MaxHp * .2f) && now >= nextPreview)
        {
            nextPreview=now+500;
            if (Floor is >= 61 and <= 69) RefreshEurekaRoomOrder();
            float best=float.PositiveInfinity;
            ulong next=0;
            foreach (var obj in Service.GameObjects)
            {
                if (obj is not IBattleChara mob || !LiveEnemy(mob) || mob.GameObjectId == currentId ||
                    mob.IsCasting || mob.StatusFlags.HasFlag(StatusFlags.InCombat) ||
                    _ctx.IsCombatTargetSuppressed(mob.GameObjectId) || _ctx.IsPullExcluded(mob) ||
                    mob.StatusList.Any(s=>s.StatusId==EurekaCombatGate.DreadBeastAura) ||
                    EurekaCombatGate.IsSecondaryPull(_ctx,mob) ||
                    Floor is >= 61 and <= 69 && (_ctx.EurekaDeferredAmphibians.Contains(mob.GameObjectId) ||
                        mob.StatusList.Any(s => s.StatusId == EurekaThreatPolicy.EvasionUp))) continue;
                int room = RoomGraph.GetRoomIndexForPosition(centers,mob.Position);
                if (room < 0 || room >= 25) continue;
                int hops=NormalGraph.RoomDistances[LastObservedRoomIndex,room];
                if (hops is <0 or >1) continue;
                float score=hops*200+ScoreEurekaMob(mob,Vector3.Distance(player.Position,mob.Position));
                if (score < best) { next=mob.GameObjectId; best=score; }
            }
            if (next!=preparedNext) RecordReplayEvent("eureka-preselect",new {floor=Floor,currentId,next});
            preparedNext=next;
            previewUntil=now+2500;
        }
        if (UserMovementInput.IsActive || _ctx.FarmingPlan is not { DungeonId: 3, FreeExploration:true } ||
            _ctx.DutyCompletionObserved || _ctx.Duty.Floor != Floor || _ctx.Duty.DungeonId != 3 ||
            !_ctx.Duty.IsInDuty || _ctx.Duty.IsBossFloor || _ctx.CloneOutputStopped || Service.PartyList.Length>1 ||
            _navigation?.NeedsSafetyPlan!=false || MechanicExecutionState.ActionsBlocked ||
            MechanicExecutionState.MovementBlocked || EurekaGazePolicy.Holds(_ctx)) return;
        if (Floor>=61) TryPaceStorm(current,player,now);
        if (!_ctx.Configuration.Rotation.UseBuiltIn(DungeonId,true) || Floor>=40 ||
            current.IsCasting || player.ClassJob.RowId!=25 ||
            player.MaxHp==0 || player.CurrentHp<player.MaxHp || !EurekaCombatGate.Allows(_ctx) ||
            !_ctx.EurekaPace.Eligible(Floor,current.BaseId,current.NameId) ||
            packFloor==Floor || _scopeDd->DeepDungeonDangerId!=0 ||
            now-paceStarted<800 ||
            RoomGraph.GetRoomIndexForPosition(centers,current.Position)!=LastObservedRoomIndex ||
            Service.TargetManager.Target?.GameObjectId != currentId) return;
        var session = _ctx.EurekaRotation;
        if (session.LastExtra!=0 && now-session.LastExtraAt >= 2600)
        {
            if (!EnemyChaseHelper.IsAggroedToPlayer(session.LastExtra)) packFloor=Floor;
            session.LastExtra=0;
            if (packFloor == Floor) return;
        }
        IBattleChara? add=null;
        int nearby=0,engaged=0;
        foreach (var obj in Service.GameObjects)
        {
            if (obj is not IBattleChara mob || !LiveEnemy(mob)) continue;
            bool ours=EnemyChaseHelper.IsAggroedToPlayer(mob.GameObjectId);
            float gap = new Vector2(mob.Position.X-current.Position.X,mob.Position.Z-current.Position.Z).Length();
            if (!ours && gap>8) continue;
            if (ours) engaged++;
            if (engaged>1) paceSolo=false;
            if (mob.IsCasting) _ctx.EurekaPace.Retire(mob.BaseId);
            if (gap>5 || mob.IsCasting || !_ctx.EurekaPace.Eligible(Floor,mob.BaseId,mob.NameId) ||
                RoomGraph.GetRoomIndexForPosition(centers,mob.Position)!=LastObservedRoomIndex ||
                mob.StatusList.Any(s=>s.StatusId==EurekaCombatGate.DreadBeastAura) ||
                _ctx.IsPullExcluded(mob) || _ctx.IsCombatTargetSuppressed(mob.GameObjectId) ||
                EurekaCombatGate.IsSecondaryPull(_ctx,mob)) return;
            nearby++;
            if (ours) continue;
            if (mob.StatusFlags.HasFlag(StatusFlags.InCombat) || !_ctx.IsNewCombatTargetAllowed(mob)) return;
            add ??= mob;
        }
        // The job scheduler owns all output, including a deliberate extra pull.
        // The scanner only publishes a short-lived, same-room recommendation.
        if (_ctx.Encounters.Read().LocalHazards is { Hazards.Length:>0 } ||
            Math.Abs(CombatPositionNavigation.CurrentYOffset-14) > .1f || nearby < 3) return;
        if (add != null && (session.LastExtra!=0 || current.CurrentHp<current.MaxHp*.30f ||
            !EurekaPace.CanAdd(engaged,nearby,CombatPositionNavigation.CurrentYOffset,false,false))) return;
        session.PublishPack(now,currentId,engaged,nearby,add?.GameObjectId ?? 0);
    }

    private long stormProbe;
    private unsafe void TryPaceStorm(IBattleChara current, IBattleChara player, long now)
    {
        if (now < stormProbe || _scopeDd == null || eurekaStormDispatched || CloneHuntActive ||
            current.CurrentHp < current.MaxHp*.50f || current.IsCasting || player.IsCasting ||
            _scopeDd->DeepDungeonBanId == 4 || _chatWatchers?.HasEurekaDreadNotice(Floor) != false ||
            !TryFindVortex(_scopeDd,out uint slot) || _scopeDd->Items[(int)slot].Count != 3 ||
            _ctx.Knowledge.Floor?.WasPomanderUseConfirmed(slot) != false ||
            !CanAttemptPomanderUse() || _ctx.IsPullExcluded(current)) return;
        stormProbe = now + 500;
        int useful = 0;
        var centers = NormalGraph?.GetCompleteCenters(_scopeDd);
        if (centers == null || LastObservedRoomIndex < 0) return;
        foreach (var candidate in Service.GameObjects.OfType<IBattleNpc>())
        {
            if (IsLivingDread(candidate)) return;
            if (candidate.GameObjectId == current.GameObjectId || !LiveEnemy(candidate) || candidate.IsCasting ||
                !EnemyChaseHelper.IsAggroedToPlayer(candidate.GameObjectId) ||
                candidate.CurrentHp < candidate.MaxHp*.5f || _ctx.IsPullExcluded(candidate) ||
                _ctx.IsCombatTargetSuppressed(candidate.GameObjectId) || EurekaCombatGate.IsSecondaryPull(_ctx,candidate) ||
                RoomGraph.GetRoomIndexForPosition(centers,candidate.Position)!=LastObservedRoomIndex ||
                !CombatPositionNavigation.CheckAttack(player.Position,candidate.Position,20).Allowed) continue;
            useful++;
        }
        if (!EurekaPace.Storm(Floor,3,useful,_ctx.Duty.PassageOpen,EnemyChaseHelper.IsAggroedToPlayer(current.GameObjectId)) ||
            !Items.TryUsePomander(slot,_scopeDd,"U full stock: engaged group")) return;
        eurekaStormDispatched=true;
        RecordReplayEvent("eureka-pace-storm",new {floor=Floor,slot,useful,current.GameObjectId});
    }

    private bool TryAdvanceDuringExplosion(IBattleChara target,Vector3 position)
    {
        if (UserMovementInput.IsActive || _ctx == null || _ctx.Duty.IsTransitioning ||
            !target.IsCasting || target.CastActionId is not (32381 or 32410 or 32452) ||
            _navigation == null || preparedNext==0 || Environment.TickCount64>previewUntil ||
            _ctx.Duty.PassageOpen || target.GameObjectId != paceTarget || _ctx.IsCombatTargetSuppressed(preparedNext) ||
            CombatTargetingHelpers.GetBattleCharaByGameObjectId(preparedNext) is not { } next ||
            !LiveEnemy(next) || next.IsCasting || _ctx.IsPullExcluded(next) ||
            _ctx.Encounters.Read().LocalHazards is not { } hazards ||
            DateTime.UtcNow-hazards.CapturedAt > TimeSpan.FromMilliseconds(250) ||
            !hazards.Hazards.Any(h=>h.SourceId==target.GameObjectId && h.ActionId==target.CastActionId)) return false;
        var delta=next.Position-position; delta.Y=0;
        if (delta.Length()<14) return false;
        var waypoint=position+Vector3.Normalize(delta)*Math.Min(8,delta.Length()-12);
        if (advancingToward==preparedNext && Vector3.Distance(position,advanceStop) is > .75f and < 10 &&
            Vector3.Dot(advanceStop-position,delta)>0)
            waypoint=advanceStop;
        if (!_navigation.CanAdvanceEureka(hazards,position,waypoint)) return false;
        if (advancingToward!=preparedNext || advanceStop!=waypoint)
            RecordReplayEvent("eureka-safe-advance",new { floor=Floor,target.CastActionId,preparedNext,waypoint.X,waypoint.Z });
        advanceStop=waypoint;
        advancingToward=preparedNext;
        _navigation.Navigate(waypoint,position,.5f);
        return true;
    }
}
