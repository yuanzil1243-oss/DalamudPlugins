using System;
using System.Collections.Generic;
using System.Threading;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud.GameState;
using DeepDungeon.Fsd.Dalamud.Runtime.Combat;
using DeepDungeon.Fsd.Dalamud.Runtime.Helpers;
using DeepDungeon.Fsd.Dalamud.Runtime.Navigation;
using DeepDungeon.Fsd.Dalamud.Runtime.Scenarios;
using global::Dalamud.Game.ClientState.Objects.Types;

namespace DeepDungeon.Fsd.Dalamud.Runtime
{
	/// <summary>
	/// Per-loop instance context; contains runtime services and cancellation.
	/// Created once per dungeon run, survives until duty exit.
	/// </summary>
	public sealed class RunContext : IDisposable
	{
		public readonly FsdSettings Configuration;
        public readonly MasterPlayer.MechanicRuntime.IEncounterSource Encounters;
		public readonly CancellationTokenSource CancellationSource;

		// Services
		public readonly DutyState Duty;
		internal readonly Func<IBattleChara, bool> CanSelectNewCombatTarget;
		public readonly DeepDungeonUi Ui;
		public readonly SaveSlotManager SaveSlots;
		public readonly INavigator Navigator;
		public readonly IRunOptionsProvider RunOptions;
		internal readonly DetailedMapRunSnapshot DetailedMap;
		/// <summary>Scoped run/floor knowledge — the single owner of hoard
		/// facts, work completion truth and the observed collection rate.</summary>
		internal RunKnowledge Knowledge { get; } = new();
		internal readonly CombatAssistPolicy CombatAssist;
        internal ulong? ClearingTargetId { get; set; }
#if NEWFOLDER3_U_MODULE
        internal long CloneHoldUntil { get; set; }
        internal bool CloneOutputStopped { get; set; }
        internal readonly DeepDungeon.Fsd.Core.EurekaOrthos.EurekaPace EurekaPace = new();
        internal readonly DeepDungeon.Fsd.Core.EurekaOrthos.EurekaRotationSession EurekaRotation = new();
        internal ulong EurekaRoomPriorityId { get; set; }
        internal int EurekaSinglePullFloor { get; set; }
        internal ulong EurekaSecondaryPullTargetId { get; set; }
        internal readonly System.Collections.Generic.HashSet<ulong> EurekaDeferredAmphibians = new();
#endif
		internal readonly FsdChestInteraction ChestInteraction;
        internal DeepDungeon.Fsd.Core.FarmingPlan? FarmingPlan;
        internal Action<string, object>? RecordDiagnostic;
        internal long CombatPreparationSequence { get; private set; }
        private ulong _preparedCombatTarget;
        private bool _rotationWasInCombat;

        internal void PrepareCombat(ulong targetId)
        {
            if (DutyCompletionObserved || targetId == 0 || targetId == _preparedCombatTarget) return;
            _preparedCombatTarget = targetId;
            CombatPreparationSequence++;
        }

        internal void ObserveCombatState(bool inCombat)
        {
            if (_rotationWasInCombat && !inCombat) _preparedCombatTarget = 0;
            _rotationWasInCombat = inCombat;
        }
        internal bool HarvestComplete;
        internal bool TerminalRewardsRequired;
        internal bool TerminalRoomObserved;
        internal bool TerminalReviewRequested;
        internal bool TerminalStayRequested;
        internal int? OrthosBagBefore;
        internal ulong OrthosDispatchedTerminal;
        private DateTime orthosReceiptDeadline, orthosNextCheck;
        internal bool VerifyOrthosDelivery()
        {
            if (OrthosBagBefore is not { } before) return true;
            if (Duty.IsInDuty || Duty.IsTransitioning || Duty.StateReadFailed) return false;
            var now = DateTime.UtcNow;
            if (now < orthosNextCheck) return false;
            orthosNextCheck = now.AddMilliseconds(250);
            if (orthosReceiptDeadline == default) orthosReceiptDeadline = now.AddSeconds(20);
            int? after = DeepDungeonLootTracker.TryGetItemCount(ResultAltarPolicy.OrthosTomestoneItemId,
                out var count, out _) ? count : null;
            bool failed = !DutyCompletionObserved || DutyFailureObserved || AttemptAborted || StatusIsError ||
                !TerminalRoomObserved || TerminalRewardsRequired || FarmingPlan?.DungeonId != 3;
            if (ResultAltarPolicy.CanConfirmTomestone(3, 100, ResultAltarPolicy.OrthosTerminalBaseId,
                OrthosDispatchedTerminal, before, after, failed))
            {
                RecordDiagnostic?.Invoke("orthos-tomestone-received", new
                    { before, after, terminal = OrthosDispatchedTerminal, outside = true });
                Service.Log.Info($"[ResultRoom] Orthos Tomestone delivered after exit: {before} -> {after}");
                OrthosBagBefore = null;
                return true;
            }
            StatusLine = "已出本，等待正统神典石入包后再计次。";
            if (failed || now >= orthosReceiptDeadline)
            {
                StatusLine = "出本后未确认正统神典石入包，保留存档并停止，不计次。";
                StatusIsError = true;
                RecordDiagnostic?.Invoke("orthos-delivery-unconfirmed", new { before, after, failed });
            }
            return false;
        }
        internal bool AttemptAborted;
        internal string AttemptAbortReason = string.Empty;
        internal int HoardDiscoveries;
        internal string PreparedSaveDescription = string.Empty;

		// Status
		public string StatusLine = string.Empty;
		public bool StatusIsError = false;
		internal bool EntryReadyForDuty = true;
		public bool DutyCompletionObserved { get; private set; }
		internal long DutyCompletionSequence { get; private set; }
		public bool DutyFailureObserved { get; private set; }

		private readonly object _suppressedCombatTargetsLock = new();
		private readonly Dictionary<ulong, DateTime> _suppressedCombatTargets = new();

	internal RunContext(
        MasterPlayer.MechanicRuntime.IEncounterSource encounterSource,
		FsdSettings configuration,
		DutyState dutyState,
		DetailedMapRunSnapshot detailedMap)
	{
		Encounters = encounterSource ?? throw new ArgumentNullException(nameof(encounterSource));
#if NEWFOLDER3_U_MODULE
        if (Encounters is DeepDungeon.Fsd.Dalamud.Encounter.EncounterMechanicHost hostForRotation)
            hostForRotation.EurekaObservedFrame += ObserveRotation;
#endif
		Configuration = configuration;
		DetailedMap = detailedMap ??
			throw new ArgumentNullException(nameof(detailedMap));
		CancellationSource = new CancellationTokenSource();
			Duty = dutyState;
			CanSelectNewCombatTarget = IsNewCombatTargetAllowed;
			Ui = new DeepDungeonUi();
			SaveSlots = new SaveSlotManager();
			Navigator = new NavigatorVNavAdapter();
			CombatAssist = new CombatAssistPolicy();
			var defaults = new RunOptions
			{
				OpenGold = configuration.NecromancerAutoOpenGoldChest,
				OpenSilver = configuration.NecromancerAutoOpenSilverChest,
				OpenBronze = configuration.NecromancerAutoOpenBronzeChest,
				BandedEnabled = configuration.NecromancerAutoBandedFarmEnabled,
				LeaveMode = LeaveModeUiMapping.FromUiIndex(configuration.NecromancerAutoLeaveMode),
				LeaveAfterMinutes = Math.Max(0, configuration.NecromancerAutoLeaveAfterMinutes)
			};
			RunOptions = new RunOptionsProvider(defaults);
			ChestInteraction = new FsdChestInteraction(configuration, RunOptions);
#if NEWFOLDER3_U_MODULE
            ChestInteraction.AllowEurekaBandedDispatch = () =>
                EurekaWorkPolicy.CanCollectRevealedBandedChest(Duty, Knowledge.Floor);
#endif
		}

	public CancellationToken Token => CancellationSource.Token;

    internal bool IsPullExcluded(IBattleChara target) =>
        !DeepDungeon.Fsd.Core.MobPullPolicy.CanInitiate(FarmingPlan?.Mode, Duty.DungeonId, Duty.Floor, target.NameId);

    // Existing hate is an obligation, even for a mob we would not voluntarily pull.
    internal bool IsNewCombatTargetAllowed(IBattleChara target) =>
        Duty.PassageOpen && !Duty.IsBossFloor && PartyScenario.Current is { } party
            ? Floor.EnemyChaseHelper.IsAggroedToPlayer(target.GameObjectId) || party.IsAssisting(target)
            : (PartyScenario.Current is not { Scout: true } || Floor.EnemyChaseHelper.IsAggroedToPlayer(target.GameObjectId)) &&
            (PartyScenario.Current is not { FocusFollower: true } team ||
            team.FocusTarget == target.GameObjectId || team.Protecting(target) || Floor.EnemyChaseHelper.IsAggroedToPlayer(target.GameObjectId)) &&
#if NEWFOLDER3_U_MODULE
        (EurekaCombatGate.Allows(this, target) || Floor.EnemyChaseHelper.IsAggroedToPlayer(target.GameObjectId)) &&
#endif
        (!IsPullExcluded(target) || Floor.EnemyChaseHelper.IsAggroedToPlayer(target.GameObjectId));

	public void Cancel()
	{
		try { CancellationSource.Cancel(); } catch { }
	}

	/// <summary>
	/// Reset per-attempt state (error flags and observations) for a fresh start.
	/// Called by scenarios on Initialize() to clear stale state from previous attempts.
	/// 
	/// Does NOT reset:
	/// - DutyStateWatcher (tracks multi-loop state like floor, hoard count)
	/// - Navigator (persistent VNavmesh connection)
	/// - Configuration / RunOptions (user settings)
	/// </summary>
	public void ResetAttemptState()
	{
		// Clear error state
		StatusIsError = false;
		StatusLine = string.Empty;
		DutyCompletionObserved = false;
		DutyCompletionSequence = 0;
        OrthosBagBefore = null;
        OrthosDispatchedTerminal = 0;
        orthosReceiptDeadline = orthosNextCheck = default;
		DutyFailureObserved = false;
		
		ClearSuppressedCombatTargets();
		
		// Note: CancellationSource is NOT reset here because it's created once per RunContext lifetime
		// If we need cancellation, we dispose and create a new RunContext
	}

#if NEWFOLDER3_U_MODULE
    private void ObserveRotation(MasterPlayer.MechanicRuntime.EncounterWorldFrame frame)
    {
        // Orthos already handles its receipts in EurekaCombatRecorder.
        if (EurekaRotation.Pending == 0 || Duty.DungeonId == 3 || Service.LocalPlayer is not { } local) return;
        foreach (var e in frame.Events.OfType<MasterPlayer.MechanicRuntime.MechanicEventActionEffect>())
            if (e.ActionType == 1 && e.CasterId == local.EntityId && e.ActionId == EurekaRotation.Pending)
            {
                EurekaRotation.ObserveResult(e.ActionId, Environment.TickCount64, e.ActionId != 3576 ||
                    EurekaCombatRecorder.DamageTo(e,EurekaRotation.PendingTarget) > 0);
                break;
            }
    }
#endif
	public void Dispose()
	{
#if NEWFOLDER3_U_MODULE
        if (Encounters is DeepDungeon.Fsd.Dalamud.Encounter.EncounterMechanicHost hostForRotation)
            hostForRotation.EurekaObservedFrame -= ObserveRotation;
#endif
		Knowledge.Reset();
		Cancel();
		try { (Navigator as IDisposable)?.Dispose(); }
		catch (Exception ex)
		{
			try { Service.Log.Error($"[RunContext] Failed to dispose navigator: {ex}"); } catch { }
		}
		try { CancellationSource.Dispose(); }
		catch (Exception ex)
		{
			try { Service.Log.Error($"[RunContext] Failed to dispose cancellation source: {ex}"); } catch { }
		}
	}

	public void MarkDutyCompleted()
	{
		if (DutyFailureObserved)
			return;

		DutyCompletionObserved = true;
		DutyCompletionSequence++;
	}

    internal bool TryHoldFailedAttempt(string reason)
    {
        if (FarmingPlan?.HoldOnFailure != true) return false;
        StatusLine = $"{reason}；FSD 已停止，保留副本與存檔，等待現場觀察。";
        StatusIsError = true;
        Navigator.CancelAll();
        Service.Log.Warning($"[Farming] Diagnostic attempt held: floor={Duty.Floor}, reason={reason}");
        return true;
    }

	public void MarkDutyFailed()
	{
		DutyFailureObserved = true;
		DutyCompletionObserved = false;
	}

	public void SuppressCombatTarget(ulong targetId, TimeSpan? ttl = null)
	{
		if (targetId == 0)
			return;

		lock (_suppressedCombatTargetsLock)
		{
			PruneSuppressedCombatTargetsLocked();
			_suppressedCombatTargets[targetId] = DateTime.UtcNow + (ttl ?? TimeSpan.FromSeconds(20));
		}
	}

	public bool IsCombatTargetSuppressed(ulong targetId)
	{
		if (targetId == 0)
			return false;

		lock (_suppressedCombatTargetsLock)
		{
			PruneSuppressedCombatTargetsLocked();
			return _suppressedCombatTargets.ContainsKey(targetId);
		}
	}

	public void ClearSuppressedCombatTargets()
	{
		lock (_suppressedCombatTargetsLock)
		{
			_suppressedCombatTargets.Clear();
		}
	}

	private void PruneSuppressedCombatTargetsLocked()
	{
		if (_suppressedCombatTargets.Count == 0)
			return;

		var now = DateTime.UtcNow;
		Span<ulong> expired = stackalloc ulong[Math.Min(_suppressedCombatTargets.Count, 32)];
		int expiredCount = 0;
		foreach (var pair in _suppressedCombatTargets)
		{
			if (pair.Value > now)
				continue;

			if (expiredCount >= expired.Length)
				break;

			expired[expiredCount++] = pair.Key;
		}

		for (int i = 0; i < expiredCount; i++)
			_suppressedCombatTargets.Remove(expired[i]);
	}
	}
}

