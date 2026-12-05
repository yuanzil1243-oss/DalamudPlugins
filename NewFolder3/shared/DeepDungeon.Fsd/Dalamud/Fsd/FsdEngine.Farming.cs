using global::Dalamud.Bindings.ImGui;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud.GameState;
using DeepDungeon.Fsd.Dalamud.Runtime;
using DeepDungeon.Fsd.Dalamud.Runtime.Scenarios;

namespace DeepDungeon.Fsd.Dalamud;

internal partial class FsdEngine
{
    private string? _farmingError;
    private static readonly string[] FarmingModeLabels =
        ["挖寶藏", "強化／陶片", "寶藏發現成就", "死靈術士", "普通下底（最高起點）", "自由探索", "循環刷強化／聚魔柄"];
    private static readonly string[] ProgressionModeLabels = ["死靈術士（1 層起）", "普通下底（最高起點）", "自由探索", "循環刷強化／聚魔柄"];
    private static readonly string[] HoardFloorsetLabels = ["21–30 層", "31–40 層"];
    private static readonly string[] FarmingDungeonLabels = ["朝聖交錯路", "死者宮殿", "天之御柱"];

    private bool IsFixedFloorsetHoard => _configuration.Farming.DungeonId == 4 &&
        _fsfScenarioIndex is 0 or 1 &&
        _configuration.Farming.Mode == FarmingMode.Hoard &&
        _configuration.Farming.GetPreferences(_configuration).BandedEnabled == true;

    private string? GetSelectedDetailedMapScenarioKey() =>
        IsFixedFloorsetHoard
            ? DetailedMapCatalogManager.GetScenarioKey(_configuration.Farming.RelicMaterial ? 0 : _fsfScenarioIndex)
            : null;

    private void DrawFarmingSelection(bool running)
    {
        var settings = _configuration.Farming;
        int dungeon = settings.DungeonId switch
        {
            1 => 1,
            2 => 2,
            _ => 0
        };
        ImGui.BeginDisabled(running);
        ImGui.SetNextItemWidth(260);
        if (ImGui.Combo("地宮##fsdDungeon", ref dungeon, FarmingDungeonLabels, FarmingDungeonLabels.Length))
        {
            settings.DungeonId = dungeon switch
            {
                1 => 1u,
                2 => 2u,
                _ => 4u
            };
            if (settings.DungeonId != 4)
            {
                _fsfScenarioIndex = 1;
                _configuration.NecromancerFsdScenarioIndex = 1;
            }
            _configuration.Save();
            _farmingError = null;
        }
        ImGui.EndDisabled();

        bool pt = settings.DungeonId == 4;
        var effectiveMode = settings.RelicMaterial ? FarmingMode.Hoard : pt ? settings.Mode : FarmingMode.DeepProgression;
        int mode = settings.RelicMaterial ? (pt ? 6 : 3) : settings.FreeExploration ? (pt ? 5 : 2) : settings.StartFromHighestFloor && effectiveMode == FarmingMode.DeepProgression ? (pt ? 4 : 1)
            : pt ? (int)effectiveMode : 0;
        var labels = pt ? FarmingModeLabels : ProgressionModeLabels;
        ImGui.BeginDisabled(running);
        ImGui.SetNextItemWidth(260);
        if (ImGui.Combo("模式##fsdMode", ref mode, labels, labels.Length))
        {
            settings.FreeExploration = mode == (pt ? 5 : 2);
            settings.StartFromHighestFloor = !settings.FreeExploration && mode == (pt ? 4 : 1);
            settings.RelicMaterial = mode == (pt ? 6 : 3);
            settings.Mode = settings.RelicMaterial ? FarmingMode.Hoard
                : !pt || settings.StartFromHighestFloor || settings.FreeExploration ? FarmingMode.DeepProgression : (FarmingMode)mode;
            _configuration.Save();
            _farmingError = null;
        }
        ImGui.EndDisabled();

        effectiveMode = settings.RelicMaterial ? FarmingMode.Hoard : pt ? settings.Mode : FarmingMode.DeepProgression;
        if (settings.FreeExploration)
        {
            DrawFreeExplorationSelection(running);
            return;
        }
        ImGui.BeginDisabled(running);
        if (settings.RelicMaterial)
            DrawRelicPresetSelection();
        else if (effectiveMode == FarmingMode.Hoard)
        {
            int floor = _fsfScenarioIndex;
            ImGui.SetNextItemWidth(180);
            if (ImGui.Combo("起始層段##fsdFloorset", ref floor, HoardFloorsetLabels, 2))
            {
                _fsfScenarioIndex = floor;
                _configuration.NecromancerFsdScenarioIndex = floor;
                _configuration.Save();
            }
        }
        else if (effectiveMode == FarmingMode.Aetherpool)
            ImGui.TextWrapped("準備1份較多跳層松杜香的任意起點層存檔");
        else if (effectiveMode == FarmingMode.HoardDiscovery)
            ImGui.TextWrapped("準備1份有至少1個感知寶藏的任意起點層存檔");
        ImGui.EndDisabled();
        DrawGripExchangeSettings(running, effectiveMode);
        if (effectiveMode == FarmingMode.DeepProgression)
        {
            if (settings.StartFromHighestFloor)
                ImGui.TextWrapped($"普通下底從 {OrdinaryDescentPolicy.HighestStartFloor(settings.DungeonId)} 層新建；已有存檔則從目前進度續打。新建起點須已解鎖。");
            DrawExternalSaveSelection(running);
        }
    }

    private void DrawFarmingOptions()
    {
        ImGui.Separator();
        ImGui.Text("FSD 選項");
        ImGui.Indent();
        bool running = _ddHost?.FsdActive == true;
        var currentDutyPlan = running && _ddHost?.Context?.FarmingPlan is { CurrentDutyOnly: true } attached ? attached : null;
        bool currentDuty = currentDutyPlan != null;
        bool pt = _configuration.Farming.DungeonId == 4;
        var mode = _configuration.Farming.RelicMaterial ? FarmingMode.Hoard : pt ? _configuration.Farming.Mode : FarmingMode.DeepProgression;
        var preferences = currentDutyPlan != null
            ? _configuration.Farming.GetCurrentDutyChestPreferences(currentDutyPlan.DungeonId)
            : _configuration.Farming.GetPreferences(_configuration, mode);
        var options = running ? _ddHost?.RunOptionsProvider?.Current : null;
        bool hoard = options?.BandedEnabled ?? (preferences.BandedEnabled == true);
        bool gold = options?.OpenGold ?? preferences.OpenGold;
        bool silver = options?.OpenSilver ?? preferences.OpenSilver;
        bool bronze = options?.OpenBronze ?? preferences.OpenBronze;
        bool free = !currentDuty && _configuration.Farming.FreeExploration;
        bool editableChests = currentDuty || free || _ddHost?.Context?.FarmingPlan is { ManagedContinuation: true, Mode: FarmingMode.DeepProgression };
        bool changed;
        ImGui.BeginDisabled(ProgressionPauseLocked);
        ImGui.BeginDisabled(currentDuty || !free && FarmingTargetPolicy.LocksHoard(mode));
        changed = ImGui.Checkbox("探索埋藏的寶藏", ref hoard);
        ImGui.EndDisabled();
        DrawFreeBlindSearchOptions(running, free, hoard);
        ImGui.BeginDisabled(!editableChests && FarmingTargetPolicy.LocksGold(mode));
        changed |= ImGui.Checkbox("開啟金寶箱", ref gold);
        ImGui.EndDisabled();
        ImGui.BeginDisabled(!editableChests && FarmingTargetPolicy.LocksSilverBronze(mode) ||
            !currentDuty && (_configuration.Farming.RelicMaterial || mode == FarmingMode.Aetherpool && silver && !bronze));
        changed |= ImGui.Checkbox("開啟銀寶箱", ref silver);
        ImGui.EndDisabled();
        ImGui.BeginDisabled(!editableChests && FarmingTargetPolicy.LocksSilverBronze(mode) ||
            !currentDuty && mode == FarmingMode.Aetherpool && bronze && !silver);
        changed |= ImGui.Checkbox("開啟銅寶箱", ref bronze);
        ImGui.EndDisabled();
        if (changed && (!currentDuty || TrySetCurrentDutyChestTargets(gold, silver, bronze)))
        {
            preferences.BandedEnabled = hoard;
            preferences.OpenGold = gold; preferences.OpenSilver = silver; preferences.OpenBronze = bronze;
            if (!currentDuty) _ddHost?.SetFarmingTargets(hoard, gold, silver, bronze);
            if (currentDuty) SaveCurrentDutyChestPreferences();
            else { _configuration.Save(); _farmingError = null; }
        }
        ImGui.BeginDisabled(!currentDuty && mode == FarmingMode.HoardDiscovery);
        bool aggressiveChestInteraction = free
            ? _configuration.Farming.GetFreeExplorationPreferences().AggressiveChestInteraction
            : _configuration.AggressiveChestInteraction;
        if (ImGui.Checkbox("我開箱會卡住很久##aggressiveChestInteraction", ref aggressiveChestInteraction))
        {
            if (free)
            {
                _configuration.Farming.GetFreeExplorationPreferences().AggressiveChestInteraction = aggressiveChestInteraction;
                _ddHost?.RunOptionsProvider?.Update(o => o.LocalAggressiveChestInteraction = aggressiveChestInteraction);
            }
            else _configuration.AggressiveChestInteraction = aggressiveChestInteraction;
            _configuration.Save();
        }
        ImGui.SameLine();
        ImGui.TextDisabled("(?)");
        if (ImGui.IsItemHovered())
        {
            ImGui.BeginTooltip();
            ImGui.PushTextWrapPos(ImGui.GetFontSize() * 32f);
            ImGui.TextUnformatted("開箱常卡住時再開啟，會更積極嘗試互動。");
            ImGui.PopTextWrapPos();
            ImGui.EndTooltip();
        }
        ImGui.EndDisabled();
        ImGui.Spacing();
        DrawCycleOptions(preferences);
        ImGui.EndDisabled();
        if (running)
        {
            if (ProgressionPauseLocked && _ddHost is { } active && !string.IsNullOrEmpty(active.CurrentStatus))
                ImGui.TextWrapped(active.CurrentStatus);
            ImGui.TextDisabled($"完成循環：{_ddHost!.CompletedLoops}/{(_ddHost.Infinite ? "∞" : _ddHost.TargetLoops)}");
            if (mode == FarmingMode.DeepProgression)
                ImGui.TextDisabled($"失敗重試：{_ddHost.FarmingFailures}");
            if (mode == FarmingMode.HoardDiscovery)
                ImGui.TextDisabled($"寶藏發現：{_ddHost.HoardDiscoveries}");
            if (_ddHost.Context?.FarmingPlan?.SaveUse == SaveUse.Prepared)
                ImGui.TextDisabled(_ddHost.PreparedSaveDescription);
        }
        ImGui.Unindent();
        string? error = _farmingError ?? (_ddHost is { FsdActive: false, LastStatusIsError: true }
            ? _ddHost.LastStatus : null);
        if (!string.IsNullOrEmpty(error))
        {
            ImGui.PushStyleColor(ImGuiCol.Text, new System.Numerics.Vector4(1f, 0.55f, 0.55f, 1f));
            ImGui.TextWrapped(error);
            ImGui.PopStyleColor();
        }
    }

    private void DrawCycleOptions(FarmingPreferences preferences)
    {
        bool running = _ddHost?.FsdActive == true;
        bool keep = running ? _ddHost?.Context?.FarmingPlan?.KeepSave == true : preferences.KeepSave;
        ImGui.BeginDisabled(running);
        if (ImGui.Checkbox("保留存檔##fsf_keep", ref keep))
        {
            preferences.KeepSave = keep;
            if (keep) { preferences.Cycles = 1; preferences.Infinite = false; }
            _configuration.Save();
        }
        ImGui.EndDisabled();
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            ImGui.SetTooltip("完成本輪後退本保檔並停止；失敗也保檔停止。啟動前可修改。");
        ImGui.SameLine();
        ImGui.BeginDisabled(keep);
        bool infinite = _ddHost?.FsdActive == true ? _ddHost.Infinite : preferences.Infinite;
        int cycles = _ddHost?.FsdActive == true ? _ddHost.TargetLoops : preferences.Cycles;
        bool changed = ImGui.Checkbox("無限循環##fsf_inf", ref infinite);
        ImGui.SameLine();
        ImGui.BeginDisabled(infinite);
        ImGui.SetNextItemWidth(90);
        changed |= ImGui.InputInt("循環次數##fsf_loops", ref cycles);
        ImGui.EndDisabled();
        if (changed)
        {
            cycles = Math.Max(1, cycles);
            preferences.Cycles = cycles;
            preferences.Infinite = infinite;
            _configuration.Save();
            _ddHost?.SetCycleTargets(cycles, infinite);
        }
        ImGui.EndDisabled();
    }

    public FsdControlResult StartSelectedFarming(FsdStartRequest request)
    {
        if (Service.ClientState.TerritoryType == MasterPlayer.MechanicRuntime.EncounterCatalog.StandalonePt99Territory)
        {
            if (request.StopAfterFloor.HasValue || request.DiagnosticStartFloor.HasValue || request.ResumeSlot.HasValue ||
                request.Scenario == FsdStartScenario.ControlledSurvey)
                return new(false, "單 99 王戰沒有十層組起點或存檔槽位。");
            if (_dutyState is not { IsInDuty: true, IsTransitioning: false, DungeonId: 4, Floor: 99, PassageOpen: false } ||
                Service.LocalPlayer is not { IsDead: false })
                return new(false, "等待已載入且尚未結束的單 99 王戰。");
            if (!TryStartOutsideDutyFsd(() => new StandalonePt99Scenario(), 1, false, null, out var standaloneError))
                return new(false, standaloneError);
            return new(true, Scenario: StandalonePt99Scenario.Title);
        }
        var settings = _configuration.Farming;
        uint dungeonId = settings.DungeonId is 1 or 2 ? settings.DungeonId : 4u;
        bool pt = dungeonId == 4;
        if (request.Scenario == FsdStartScenario.ControlledSurvey)
            return new FsdControlResult(false, "妖宮受控採集已移除。");
        if (settings.RelicMaterial) return StartRelicFarming(request, dungeonId);
        if (settings.FreeExploration) return StartFreeExploration(request, dungeonId);
        var effectiveMode = settings.RelicMaterial ? FarmingMode.Hoard : pt ? settings.Mode : FarmingMode.DeepProgression;
        bool ordinaryDescent = effectiveMode == FarmingMode.DeepProgression && settings.StartFromHighestFloor;
        if (effectiveMode == FarmingMode.DeepProgression && _useExternalSave)
            return StartExternalSave(request, dungeonId);
        var p = settings.GetPreferences(_configuration, effectiveMode);
        bool prepared = effectiveMode is FarmingMode.Aetherpool or FarmingMode.HoardDiscovery;
        int startFloor = ordinaryDescent ? OrdinaryDescentPolicy.HighestStartFloor(dungeonId)
            : effectiveMode == FarmingMode.DeepProgression ? 1 : _fsfScenarioIndex == 0 ? 21 : 31;
        var farming = new FsdFarmingRequest(effectiveMode, prepared ? SaveUse.Prepared : SaveUse.Create,
            startFloor, p.Cycles, p.Infinite,
            new FarmingTargets(p.BandedEnabled == true, p.OpenGold, p.OpenSilver, p.OpenBronze),
            request, DungeonId: dungeonId) { OrdinaryDescent = ordinaryDescent, KeepSave = p.KeepSave };
        bool started = TryStartFarming(farming, out string error);
        return new FsdControlResult(started, error);
    }

    public bool TryStartFarming(FsdFarmingRequest request, out string error)
    {
        var (mode, saveUse, startFloor, cycles, infinite, targets, checkpointOptions, dungeonId) = request;
        if (mode == FarmingMode.DeepProgression && dungeonId is 1 or 2 &&
            Service.LocalPlayer?.ClassJob.RowId is not (23 or 31 or 38))
        {
            error = "死宮／天宮死靈術士模式僅支援機工士、吟遊詩人、舞者。請切換職業後再啟動。";
            return false;
        }
        var (hoard, gold, silver, bronze) = targets;
        var (stopAfterFloor, diagnosticStartFloor, resumeSlot, holdOnFailure, _) = checkpointOptions ?? new FsdStartRequest();
        bool holdAfterClear = checkpointOptions?.HoldAfterClear == true;
        if (request.OrdinaryDescent && (stopAfterFloor.HasValue || diagnosticStartFloor.HasValue ||
            resumeSlot.HasValue || holdOnFailure || holdAfterClear))
        {
            error = "普通下底不能混用診斷、已有槽位或保留現場參數。";
            return false;
        }
        int maxFloor = dungeonId == 1 ? 200 : 100;
        int terminalEntry = maxFloor - 9;
        bool hoardReview = holdAfterClear && dungeonId == 4 && mode == FarmingMode.Hoard &&
            diagnosticStartFloor is 21 or 31 && !stopAfterFloor.HasValue;
        if (stopAfterFloor.HasValue && (mode != FarmingMode.DeepProgression ||
            stopAfterFloor.Value < 10 || stopAfterFloor.Value > maxFloor || stopAfterFloor.Value % 10 != 0))
        {
            error = $"停止層數只支援深層攻略模式，且必須為 10 至 {maxFloor} 的十層邊界。";
            return false;
        }
        if (!FarmingPlan.TryCreate(mode, saveUse, startFloor, cycles, infinite, hoard, gold, silver, bronze,
                out var plan, out error, dungeonId, request.OrdinaryDescent)) return false;
        if (!hoardReview && (holdOnFailure || resumeSlot.HasValue) && (mode != FarmingMode.DeepProgression ||
            (!stopAfterFloor.HasValue && (!diagnosticStartFloor.HasValue || resumeSlot.HasValue && !holdOnFailure)) ||
            (resumeSlot.HasValue && (resumeSlot.Value < 0 || !diagnosticStartFloor.HasValue))))
        {
            error = "保留現場須指定深層測試起點或停止層；續用槽位須指定起點，並設定停止層或保留失敗現場。";
            return false;
        }
        bool validDiagnosticStart = dungeonId switch
        {
            1 => diagnosticStartFloor is 1 or 51,
            2 => diagnosticStartFloor is 1 or 21,
            _ => diagnosticStartFloor is 1 or 21 or 31 or 51 or 71
        };
        if (!hoardReview && diagnosticStartFloor is { } checkpoint && (mode != FarmingMode.DeepProgression ||
            (resumeSlot.HasValue ? checkpoint < 1 || checkpoint > terminalEntry || checkpoint % 10 != 1
                : !validDiagnosticStart) ||
            stopAfterFloor is { } endFloor && endFloor < checkpoint + 9))
        {
            error = "新建測試起點與地宮設定不符；指定續用槽位須為十層組起點，且停止層數如有指定須為組末或之後。";
            return false;
        }
        plan = plan! with { StopAfterFloor = stopAfterFloor, StartFloor = diagnosticStartFloor ?? plan.StartFloor,
            HoldOnFailure = holdOnFailure,
            HoldAfterClear = holdAfterClear };
        if (_dutyState is { IsInDuty: true } duty &&
            ((!holdOnFailure && !hoardReview) || !resumeSlot.HasValue || resumeSlot is < 0 or > 1 ||
            duty.IsTransitioning || duty.DungeonId != dungeonId ||
            duty.Floor < plan.StartFloor || duty.Floor >= plan.StartFloor + 10))
        {
            error = "原副本接續只支援保留現場的測試，須指定來源槽位與目前所在層段起點。";
            return false;
        }
        plan = TaskContinuationPolicy.WithRetention(ConfigureGripExchange(plan), request.KeepSave);
        cycles = plan.TargetCycles;
        infinite = plan.Infinite;
        var session = new FarmingSession(plan, resumeSlot ?? -1);
        string? key = DetailedMapUsagePolicy.ScenarioKey(plan!);
        bool started = TryStartOutsideDutyFsd(() => CreateLocalFarmingScenario(session), cycles, infinite, key, out error);
        if (started)
        {
            _farmingError = null;
            _configuration.Farming.DungeonId = dungeonId;
            _configuration.Farming.StartFromHighestFloor = request.OrdinaryDescent;
            _configuration.Farming.RelicMaterial = false;
            if (dungeonId == 4)
                _configuration.Farming.Mode = mode;
            _fsfScenarioIndex = dungeonId == 4 && mode == FarmingMode.Hoard && startFloor == 21 ? 0 : 1;
            _configuration.NecromancerFsdScenarioIndex = _fsfScenarioIndex;
            var p = _configuration.Farming.GetPreferences(_configuration, mode);
            p.BandedEnabled = hoard; p.OpenGold = gold; p.OpenSilver = silver; p.OpenBronze = bronze;
            p.Cycles = cycles; p.Infinite = infinite;
            _configuration.Save();
        }
        return started;
    }
}
