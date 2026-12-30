using System.Numerics;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud.Runtime.Navigation;
using DeepDungeon.Fsd.Dalamud.Movement;
using global::Dalamud.Game.ClientState.Objects.Enums;
using global::Dalamud.Game.ClientState.Objects.Types;
using global::Dalamud.Game.ClientState.Conditions;

namespace DeepDungeon.Fsd.Dalamud.Runtime;

internal sealed partial class PartyScenario
{
    private readonly ulong[] memberIds = new ulong[4];
    private PartyRoles roles = new(-1, -1, 0, 0);
    private readonly PartyPullGate pull = new();
    private bool BossRoom => context?.Duty.IsBossFloor == true || plan.DungeonId is 3 or 4 && Floor == 99;
    internal bool Scout => !BossRoom && !Rescuing && !Returning && Floor > 0 &&
        (policy.Participants & liveMask & ~roles.Warriors) != 0 && roles.Scout(self, policy.Focus(Floor));
    internal bool MainTank => roles.Tank == self;
    internal bool TargetingAlly(ulong id) => id is not (0 or 0xE0000000) && id != memberIds[self] &&
        Array.IndexOf(memberIds, id) is >= 0 and var slot && (liveMask & policy.Participants & (1 << slot)) != 0;
    internal bool NormalTank => !BossRoom && (roles.Warriors & (1 << self)) != 0;
    internal bool RangedTank => NormalTank && (roles.RangedReady & (1 << self)) != 0;
    internal bool WaitForPull { get; private set; }
    internal bool HoldOutput => reservingRaise || WaitForPull || Scout && !Service.Condition[ConditionFlag.InCombat] &&
        !(context?.Duty.PassageOpen == true && AssistingNow);
    internal bool StandOff => BossRoom && !roles.Orbit(self);
    internal float SupportRange => (roles.Warriors & (1 << self)) != 0 ? 2f : 18f;
    internal bool CommonOrbit => BossRoom && roles.Tank < 0;
    private ulong mainEnemyId, coverId;
    private long nextCoverScan, nextBossScan;
    internal IBattleChara? MainEnemy => mainEnemyId == 0 ? null :
        Service.GameObjects.SearchById(mainEnemyId) as IBattleChara;

    // Only divert the tank for a hostile actually attacking another participant.
    // Keep the normal navigation goal and all dungeon-specific combat vetoes.
    internal IBattleChara? CoverTarget(Vector3 position)
    {
        if (roles.Tank != self || !RangedTank || !policy.Focus(Floor) || !NormalPartyNavigation ||
            context!.Duty.PassageOpen || UserMovementInput.IsActive) return null;
        bool Threat(IBattleChara mob)
        {
            if (mob is not IBattleNpc { IsTargetable: true, IsDead: false, CurrentHp: > 0 } ||
                (BattleNpcSubKind)mob.SubKind != BattleNpcSubKind.Combatant ||
                !mob.StatusFlags.HasFlag(StatusFlags.Hostile) || !mob.StatusFlags.HasFlag(StatusFlags.InCombat) ||
                mob.TargetObjectId is 0 or 0xE0000000 ||
                Vector3.DistanceSquared(position, mob.Position) > 400) return false;
            int victim = Array.IndexOf(memberIds, mob.TargetObjectId);
            return victim >= 0 && victim != self && (policy.Participants & liveMask & (1 << victim)) != 0 &&
                !context.IsCombatTargetSuppressed(mob.GameObjectId) &&
                CombatPositionNavigation.CheckAttack(position, mob.Position, 20f).Allowed;
        }
        if (coverId != 0 && Service.GameObjects.SearchById(coverId) is IBattleChara held &&
            Threat(held) && context.IsNewCombatTargetAllowed(held)) return held;
        coverId = 0;
        long now = Environment.TickCount64;
        if (now < nextCoverScan) return null;
        nextCoverScan = now + 250;
        foreach (var obj in Service.GameObjects)
        {
            if (obj is not IBattleNpc mob || !Threat(mob)) continue;
            coverId = mob.GameObjectId;
            if (context.IsNewCombatTargetAllowed(mob)) return mob;
            coverId = 0;
        }
        return null;
    }

    internal bool Protecting(IBattleChara target) => coverId != 0 && coverId == target.GameObjectId &&
        self == roles.Tank && RangedTank && policy.Focus(Floor) &&
        target.TargetObjectId is not (0 or 0xE0000000) && target.TargetObjectId != memberIds[self] &&
        Array.IndexOf(memberIds, target.TargetObjectId) is >= 0 and var victim &&
        (policy.Participants & liveMask & (1 << victim)) != 0 &&
        target.StatusFlags.HasFlag(StatusFlags.InCombat);

    private string BossRole => WaitForPull ? "等待開怪" : roles.Tank == self ? "主坦" :
        roles.Opener == self ? "帶隊開怪" : "協助輸出";

    private void ObservePull()
    {
        if (!BossRoom || Returning || context?.Duty.PassageOpen == true || Service.LocalPlayer is not { } pc)
        {
            mainEnemyId = 0;
            WaitForPull = false;
            pull.Reset();
            return;
        }
        // Use the same actor as the orbit controller. Reading its target does not
        // change anyone's selection. Combat can be visible on the tank first.
        var boss = MainEnemy;
        long now = Environment.TickCount64;
        if (now >= nextBossScan && (boss is not { IsDead: false, IsTargetable: true, CurrentHp: > 0 } || !pull.Released))
        {
            boss = SpinBossMovementStrategy.FindBoss(pc.Position);
            mainEnemyId = boss?.GameObjectId ?? 0;
            nextBossScan = now + 250;
        }
        bool fighting = Service.Condition[ConditionFlag.InCombat] ||
            boss != null && boss.StatusFlags.HasFlag(StatusFlags.InCombat);
        ulong lead = roles.Opener >= 0 ? memberIds[roles.Opener] : 0;
        bool before = WaitForPull;
        WaitForPull = pull.Wait(self, roles.Opener, fighting, lead is not (0 or 0xE0000000) &&
            boss?.TargetObjectId == lead, Environment.TickCount64);
        if (before != WaitForPull)
            context?.RecordDiagnostic?.Invoke("party-boss-pull", new { Floor, self, roles.Tank,
                roles.Opener, WaitForPull, fighting, locked = boss?.TargetObjectId == lead });
    }
}
