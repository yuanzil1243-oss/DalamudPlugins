using System.Runtime.CompilerServices;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Core.EurekaOrthos;
using DeepDungeon.Fsd.Dalamud.GameState;
using DeepDungeon.Fsd.Dalamud.Runtime;
using DeepDungeon.Fsd.Dalamud.Runtime.Scenarios;

namespace DeepDungeon.Fsd.Dalamud;

/// <summary>Thin lifecycle binding only. U execution policies remain owned by this optional module.</summary>
internal sealed class EurekaShellBridge(FarmingPlan plan) : IExtensionDungeonAttempt
{
    private EurekaCombatRecorder? recorder;
    private readonly EurekaIdleCastEmergency idleCastEmergency = new();
    private long nextSample;
    private EurekaAssistanceMode currentCapability;
    private EurekaMissingMapMechanics? missingMapMechanics;
    private bool holdingMappedGaze;

    [ModuleInitializer]
    internal static void Register() => ExtensionDungeonExecution.Register(3, ValidateStart, p => new EurekaShellBridge(p));

    private static string? ValidateStart() => !EurekaRuntime.Enabled ? "U宫模块尚未就绪，请稍后再试。"
        : Service.LocalPlayer is not { IsDead: false } || Service.PlayerState.ContentId == 0 || Service.LocalPlayer.ClassJob.RowId == 0
            ? "等待角色存活且资料载入完成。"
        : Service.LocalPlayer.ClassJob.Value.Role is not (3 or 4 or 5) &&
          !(PartyScenario.Current != null && Service.LocalPlayer.ClassJob.RowId == 21) ? "当前U宫模块需要远程职业，组队可使用战士。"
        : Service.PartyList.Length > 1 && PartyScenario.Current == null ? "请通过组队协作启动 U 宫多人任务。" : null;

    public bool Validate(RunContext context, out string error)
    {
        error = !EurekaRuntime.Enabled ? "U宫模块已关闭；保留存档并停止。"
            : Service.PartyList.Length > 1 && PartyScenario.Current == null ? "队伍已变更；保留存档并停止。"
            : Service.PlayerState.ContentId != 0 && Service.PlayerState.ContentId != plan.ExternalSaveCharacter ||
                Service.LocalPlayer is { } player && player.ClassJob.RowId != 0 && player.ClassJob.RowId != plan.ExternalSaveJob
                ? "角色或职业已变更；保留存档并停止。" : string.Empty;
        return error.Length == 0;
    }

    public void DutyEntered(RunContext context, bool attached)
    {
        EurekaDiagnostics.Begin(plan);
        EurekaDemicloneRuntime.Begin(!attached, context);
        recorder = new(context);
        EurekaDiagnostics.Record("eureka-shell-duty-attached", new { plan, attached, floor = context.Duty.Floor });
    }

    public bool AllowControllers(RunContext context)
    {
        recorder?.Update();
        bool allow = EvaluateControllers(context, out var capability);
        if (capability == EurekaAssistanceMode.Manual &&
            EurekaThreatPolicy.FinalSet(context.Duty.DungeonId, Service.ClientState.TerritoryType, context.Duty.Floor) &&
            Service.TargetManager.Target is global::Dalamud.Game.ClientState.Objects.Types.IBattleNpc
                { IsDead: false, CurrentHp: > 0 } selected &&
            (selected.IsCasting ? EurekaThreatPolicy.TargetHint(selected.NameId, selected.CastActionId)
                : recorder?.FollowupHint(context.Duty.Floor, selected.EntityId, selected.NameId, DateTime.UtcNow)
                    ?? EurekaThreatPolicy.TargetHint(selected.NameId, 0)) is { } hint)
            context.StatusLine = $"第{context.Duty.Floor}层手动探索 · {hint}";
        bool mappedGaze = capability == EurekaAssistanceMode.Explore &&
            EurekaMissingMapMechanics.HasMappedGaze(context);
        if (capability != currentCapability || (holdingMappedGaze && !mappedGaze))
            missingMapMechanics?.Reset(restoreAutos: capability == currentCapability && holdingMappedGaze);
        holdingMappedGaze = mappedGaze;
        // Release the gaze lease first so a lifesaving instant can beat the normal rotation.
        if (!mappedGaze && capability is (EurekaAssistanceMode.Explore or EurekaAssistanceMode.Manual))
            idleCastEmergency.Update(context);
        if (capability == EurekaAssistanceMode.Boss)
            (missingMapMechanics ??= new(context)).UpdateBossGaze();
        currentCapability = capability;
        recorder?.ObservePhase(capability);
        long now = Environment.TickCount64;
        if (now >= nextSample)
        {
            nextSample = now + 5000;
            recorder?.SampleElites();
            recorder?.SampleFloor();
            EurekaDiagnostics.Record("eureka-shell-runtime-sample", new { context.Duty.DungeonId,
                context.Duty.Floor, context.Duty.IsInDuty, context.DutyCompletionObserved,
                context.DutyFailureObserved, capability = capability.ToString(), context.StatusLine });
        }
        return allow && !mappedGaze;
    }

    public void UpdateHeldControllers(RunContext context)
    {
        if (currentCapability != EurekaAssistanceMode.Manual && !holdingMappedGaze) return;
        (missingMapMechanics ??= new(context)).Update(holdingMappedGaze);
    }

    private static bool EvaluateControllers(RunContext context, out EurekaAssistanceMode capability)
    {
        capability = EurekaAssistanceMode.Inactive;
        if (!context.Duty.IsInDuty) { EurekaRuntime.Clear(); return true; }
        var facts = CurrentDutyResumeScenario.ReadFacts(context.Duty, false);
        if (!context.EntryReadyForDuty || context.StatusIsError || context.AttemptAborted || context.DutyFailureObserved ||
            !facts.ObservationValid || !facts.PlayerAlive || facts.Transitioning ||
            !ContinueExplorationPolicy.TryAttach(facts, out _, out _) ||
            !EurekaFloorPolicy.Matches(facts.DungeonId, Service.ClientState.TerritoryType, facts.Floor))
        { EurekaRuntime.Clear(); return false; }

        // Reuse the module's existing capability/map policies. No automatic/manual policy is defined in the shell.
        bool hasMap = EurekaMapAvailability.ValidateCurrent(facts.DungeonId, facts.Floor, out bool missing, out var error);
        if (!hasMap && !missing) { EurekaRuntime.Clear(); context.StatusLine = error; return false; }
        capability = EurekaAssistancePolicy.Decide(facts.DungeonId, Service.ClientState.TerritoryType,
            facts.Floor, true, hasMap);
        if (capability is EurekaAssistanceMode.Explore or EurekaAssistanceMode.Boss) return true;
        EurekaRuntime.Clear();
        // The result room is driven by TerminalRoomController, never by exploration.
        if (capability == EurekaAssistanceMode.Reward) return true;
        context.StatusLine = $"第{facts.Floor}层缺少底图，请手动探索；机制识别、自动避让和数据采集继续运行。有图或Boss层自动接回。{error}";
        return false;
    }

    public void Dispose()
    {
        missingMapMechanics?.Dispose(); missingMapMechanics = null;
        recorder?.Dispose(); recorder = null;
        EurekaDemicloneRuntime.End(); EurekaRuntime.Clear();
        EurekaDiagnostics.End("shell-attempt-disposed");
    }
}
