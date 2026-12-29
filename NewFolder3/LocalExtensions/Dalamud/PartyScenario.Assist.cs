using System.Numerics;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud.Movement;
using DeepDungeon.Fsd.Dalamud.Runtime.Floor;
using global::Dalamud.Game.ClientState.Objects.Enums;
using global::Dalamud.Game.ClientState.Objects.Types;

namespace DeepDungeon.Fsd.Dalamud.Runtime;

internal sealed partial class PartyScenario
{
    private readonly PartyPassageAssist passageAssist = new();
    private long nextAssistScan;
    private DateTime assistFrame;

    private bool CanAssist => NormalPartyNavigation && context!.Duty.PassageOpen &&
        !(plan.DungeonId is 3 or 4 && Floor == 99) && !UserMovementInput.IsActive &&
        Service.LocalPlayer is { IsDead: false, CurrentHp: > 0 };

    internal bool AssistingNow => passageAssist.Target != 0 && assistFrame == Service.Framework.LastUpdateUTC &&
        context?.ClearingTargetId == passageAssist.Target && CanAssist;

    internal bool IsAssisting(IBattleChara target) => target.GameObjectId == passageAssist.Target &&
        AssistingNow && Fight(target, Service.LocalPlayer!.Position, out _);

    // A party member selecting an idle enemy is never evidence of engagement.
    private bool Fight(IBattleChara mob, Vector3 origin, out PassageFight fight)
    {
        fight = default;
        if (mob is not IBattleNpc { IsTargetable: true, IsDead: false, CurrentHp: > 0 } ||
            (BattleNpcSubKind)mob.SubKind != BattleNpcSubKind.Combatant ||
            !mob.StatusFlags.HasFlag(StatusFlags.InCombat) || context!.IsCombatTargetSuppressed(mob.GameObjectId))
            return false;

        var victim = mob.TargetObjectId;
        var list = Service.PartyList;
        for (int i = 0; i < list.Length; i++)
        {
            var member = list[i];
            if (member?.GameObject is not IBattleChara { IsDead: false, CurrentHp: > 0, MaxHp: > 0 } ally ||
                ally.GameObjectId != victim ||
                !PartyPassageAssist.Eligible(NormalPartyNavigation, context.Duty.PassageOpen, context.Duty.IsBossFloor,
                    mob.StatusFlags.HasFlag(StatusFlags.InCombat), ally.StatusFlags.HasFlag(StatusFlags.InCombat), victim, ally.GameObjectId,
                    Service.LocalPlayer!.GameObjectId) ||
                !seats.Any(s => s.Id == (ulong)member.ContentId)) continue;
            fight = new(mob.GameObjectId, ally.GameObjectId, (float)ally.CurrentHp / ally.MaxHp,
                Vector3.Distance(origin, mob.Position), ally.TargetObjectId == mob.GameObjectId);
            return float.IsFinite(fight.Distance);
        }
        return false;
    }

    internal void AssistUnreachable()
    {
        passageAssist.Release(true);
        assistFrame = default;
    }

    internal bool TryPassageAssist(int floor, Vector3 origin, out EnemyChaseTarget target)
    {
        target = default;
        if (floor != Floor || !CanAssist) return false;
        passageAssist.Enter(floor);
        long now = Environment.TickCount64;
        if (passageAssist.Target == 0)
        {
            if (now < nextAssistScan) return false;
            nextAssistScan = now + 250;
            List<PassageFight> fights = [];
            foreach (var obj in Service.GameObjects)
                if (obj is IBattleNpc npc && Fight(npc, origin, out var fight)) fights.Add(fight);
            if (fights.Count == 0 || passageAssist.Pick(fights, now) == 0) return false;
            context!.RecordDiagnostic?.Invoke("party-passage-assist", new { floor, self, enemy = passageAssist.Target });
        }
        if (Service.GameObjects.SearchById(passageAssist.Target) is not IBattleNpc mob ||
            !Fight(mob, origin, out var active))
        {
            passageAssist.Release();
            return false;
        }
        if (!passageAssist.Track(active.Distance, mob.CurrentHp, now)) return false;
        assistFrame = Service.Framework.LastUpdateUTC;
        context!.ClearingTargetId = mob.GameObjectId;
        target = new(mob.GameObjectId, mob.Position);
        State = context.StatusLine = $"第 {floor} 層 · 協助隊友清理 {mob.Name.TextValue}";
        return true;
    }
}
