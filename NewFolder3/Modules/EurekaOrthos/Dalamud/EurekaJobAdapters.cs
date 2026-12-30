using global::Dalamud.Game.ClientState.JobGauge.Types;
using global::Dalamud.Game.ClientState.Objects.Types;
using DeepDungeon.Fsd.Core.EurekaOrthos;
using DeepDungeon.Fsd.Dalamud.Runtime;
using FFXIVClientStructs.FFXIV.Client.Game;
using System.Numerics;

namespace DeepDungeon.Fsd.Dalamud;

// One adapter per supported job. Native gauge access stays out of the pure policy.
internal interface IEurekaJobAdapter
{
    uint Job { get; }
    bool Supports(int level);
    uint DotStatus(bool area);
    uint AdditionalPull { get; }
    IEnumerable<EurekaSpell> Choose(EurekaCombatFrame frame, IBattleChara player);
}

internal static class EurekaJobs
{
    private static readonly string[] ExternalRotationChannels =
    [
        "AEAssist.CombatRoutine.IsRunning", "AEAssist4.AutorotationActive", "PromeRotation.IPC.IsRunning",
        "RotationSolverReborn.AutorotationActive", "WrathCombo.GetAutoRotationState"
    ];

    internal static bool CheckExternal(Func<string, bool?> read, out string error)
    {
        foreach (var name in ExternalRotationChannels)
        {
            try
            {
                // Missing IPC is common. Never toggle an unknown provider to probe it.
                if (read(name) != true) continue;
                error = $"检测到外部循环正在运行（{name}），请先停用，避免重复出招。";
                return false;
            }
            catch
            {
                error = $"无法确认外部循环状态（{name}），已暂停内置循环。";
                return false;
            }
        }
        error = string.Empty;
        return true;
    }

    private static readonly IEurekaJobAdapter[] Available = [new BlackMageAdapter(), new MachinistAdapter(), new WarriorAdapter(), new SummonerAdapter()];
    internal static IEurekaJobAdapter? For(uint job, int level)
    {
        foreach (var adapter in Available)
            if (adapter.Job == job && adapter.Supports(level)) return adapter;
        return null;
    }
}

internal sealed class BlackMageAdapter : IEurekaJobAdapter
{
    private readonly EurekaBlackMage policy = new();
    public uint Job => policy.Job;
    public bool Supports(int level) => policy.Supports(level);
    public uint DotStatus(bool area) => area ? 1210u : 163u;
    public uint AdditionalPull => 0; // Active pulls suspended in BLM03.
    public IEnumerable<EurekaSpell> Choose(EurekaCombatFrame frame, IBattleChara player)
    {
        var gauge = Service.JobGauges.Get<BLMGauge>();
        bool Has(uint id) => player.StatusList.Any(s => s.StatusId == id);
        return policy.Choose(frame,new(gauge.AstralFireStacks,gauge.UmbralIceStacks,
            gauge.UmbralHearts,gauge.PolyglotStacks,gauge.IsParadoxActive,
            Has(165),Has(3870),Has(167) || Has(1211),gauge.AstralSoulStacks));
    }
}

internal sealed class MachinistAdapter : IEurekaJobAdapter
{
    private readonly Machinist policy = new();
    public uint Job => policy.Job;
    public bool Supports(int level) => policy.Supports(level);
    public uint DotStatus(bool area) => 0;
    public uint AdditionalPull => 0;
    public unsafe IEnumerable<EurekaSpell> Choose(EurekaCombatFrame frame, IBattleChara player)
    {
        if (!frame.HasTarget) return [];
        var gauge = Service.JobGauges.Get<MCHGauge>();
        var am = FFXIVClientStructs.FFXIV.Client.Game.ActionManager.Instance();
        if (am == null) return [];
        bool Has(uint id) => player.StatusList.Any(s => s.StatusId == id);
        bool Ready(uint id, ulong target) => am->GetAdjustedActionId(id) == id &&
            am->GetActionStatus(FFXIVClientStructs.FFXIV.Client.Game.ActionType.Action,id,target) == Service.ActionStatus_Ready;
        bool OffCooldown(uint id) => !am->IsRecastTimerActive(
            FFXIVClientStructs.FFXIV.Client.Game.ActionType.Action, id);
        ulong enemy = Service.TargetManager.Target?.GameObjectId ?? 0;
        return policy.Choose(frame,new(gauge.Heat,gauge.Battery,gauge.IsOverheated,gauge.IsRobotActive,
            Has(3864),Has(3865),Has(3866),Has(851),am->Combo.Timer > 0 ? am->Combo.Action : 0,
            Ready(17209,player.GameObjectId),frame.Level >= 45 && Ready(2878,enemy),
            frame.Level >= 96 && frame.Dungeon == 4 && Has(3865) ||
            frame.Level >= 58 && (OffCooldown(16498) || frame.Level >= 94 && am->GetCurrentCharges(16498) > 0) ||
            frame.Level >= 76 && OffCooldown(16500) ||
            frame.Level >= 90 && !Has(3865) && OffCooldown(25788),
            frame.Level is >= 10 and < 58 && OffCooldown(2872)));
    }
}

internal sealed class WarriorAdapter : IEurekaJobAdapter
{
    private readonly Warrior policy = new();
    public uint Job => policy.Job;
    public bool Supports(int level) => policy.Supports(level);
    public uint DotStatus(bool area) => 0;
    public uint AdditionalPull => 0;
    private ulong threat, victim;
    private long seenAt, lastSeen;

    public unsafe IEnumerable<EurekaSpell> Choose(EurekaCombatFrame frame, IBattleChara player)
    {
        var am = ActionManager.Instance();
        var team = PartyScenario.Current;
        if (am == null || team == null) return [];
        bool Has(uint id) => player.StatusList.Any(s => s.StatusId == id);
        var enemy = frame.HasTarget ? Service.TargetManager.Target as IBattleChara : null;
        long now = Environment.TickCount64;
        bool lost = enemy != null && frame.InCombat && team.MainTank && !enemy.IsCasting &&
            team.TargetingAlly(enemy.TargetObjectId) && (!frame.Boss || team.MainEnemy?.GameObjectId == enemy.GameObjectId);
        if (!lost || threat != enemy?.GameObjectId || victim != enemy?.TargetObjectId || now-lastSeen > 1300)
            seenAt = now;
        threat = enemy?.GameObjectId ?? 0;
        victim = enemy?.TargetObjectId ?? 0;
        lastSeen = now;
        float storm = 0;
        foreach (var status in player.StatusList)
            if (status.StatusId == 2677) storm = MathF.Abs(status.RemainingTime);
        bool close = enemy != null && Vector3.Distance(player.Position,enemy.Position) <=
            3 + player.HitboxRadius + enemy.HitboxRadius;
        return policy.Choose(frame,new(Service.JobGauges.Get<WARGauge>().BeastGauge,
            am->Combo.Timer > 0 ? am->Combo.Action : 0,Has(91),team.MainTank,storm,
            Has(1177) || Has(1303),Has(1897),Has(2624),Has(3834),Has(3901),
            Has(735) || Has(2678) || Has(89) || Has(3832) || Has(1191),
            lost && now - seenAt >= 1000,close));
    }
}

internal sealed class SummonerAdapter : IEurekaJobAdapter
{
    private readonly Summoner policy = new();
    public uint Job => policy.Job;
    public bool Supports(int level) => policy.Supports(level);
    public uint DotStatus(bool area) => 0;
    public uint AdditionalPull => 0;
    public unsafe IEnumerable<EurekaSpell> Choose(EurekaCombatFrame frame, IBattleChara player)
    {
        var am = ActionManager.Instance();
        if (am == null) return [];
        var g = Service.JobGauges.Get<SMNGauge>();
        bool Has(uint id) => player.StatusList.Any(s => s.StatusId == id);
        uint ruin = am->GetAdjustedActionId(163);
        bool demi = ruin is 25820 or 16514 or 36994;
        return policy.Choose(frame,new(Service.Buddies.PetBuddy != null || g.SummonTimerRemaining > 0,
            demi,g.HasAetherflowStacks,Has(2701),g.IsTitanReady,g.IsGarudaReady,g.IsIfritReady,
            g.AttunementCount,g.IsIfritAttuned,am->GetAdjustedActionId(25822),
            am->GetAdjustedActionId(25800),am->GetAdjustedActionId(7429),Has(3873),Has(167),
            frame.Boss || frame.AllowArea));
    }
}
