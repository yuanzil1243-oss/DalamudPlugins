using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud.GameState;
using DeepDungeon.Fsd.Dalamud.Runtime.Entry;
using DeepDungeon.Fsd.Dalamud.Runtime.Navigation;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using global::Dalamud.Game.ClientState.Conditions;

namespace DeepDungeon.Fsd.Dalamud.Runtime.Scenarios;

internal sealed partial class FarmingScenario
{
    private bool travelComplete, atDestination, meshRecoveryAttempted;
    private long? travelStart, teleportSent, meshWait, absentSince;
    private NavigationHelper? entranceNav;
    private long? ferryStarted;
    private long ferryNext;
    private bool ferryConfirmed;

    private unsafe bool UseFerry(RunContext ctx, long now)
    {
        ctx.StatusLine = "與伯內爾交談，前往八劍士前庭。";
        if (now < ferryNext) return true;
        if (ferryStarted.HasValue && now - ferryStarted > 30000) return false;
        if (ferryConfirmed) return true;
        bool question = DeepDungeonUi.TryGetSelectYesNo(out var yes);
        bool talking = DeepDungeonUi.TryGetTalk(out var talk);
        if (DeepDungeonUi.TryGetSelectString(out _)) return false;
        ferryNext = now + 500;
        if (!ferryStarted.HasValue)
        {
            if (question || talking || !NpcInteractionGuard.TryInteract(EntranceRoute.FerryNpc,
                "Orthos transfer",out _)) return false;
            ferryStarted = now;
            return true;
        }
        if (!question && !talking) return true;
        if (Service.TargetManager.Target?.BaseId != EntranceRoute.FerryNpc) return false;
        if (question)
        {
            if (!DeepDungeonUi.TryGetConfirmationPromptText(yes,out var prompt,out _)) return true;
            if (!EntranceRoute.FerryPrompt(prompt)) return false;
            ferryConfirmed = DeepDungeonUi.Fire(yes,0);
            return ferryConfirmed;
        }
        return DeepDungeonUi.Fire(talk,0);
    }

    private bool ReachEntrance(RunContext ctx)
    {
        if (travelComplete) return true;
        bool Fail(string reason)
        {
            entranceNav?.Cancel();
            ctx.StatusLine = reason;
            ctx.StatusIsError = true;
            _complete = _aborted = true;
            return false;
        }
        bool Ready()
        {
            entranceNav?.Cancel();
            return travelComplete = true;
        }
        if (session.PendingDutyAttachment || ctx.Duty.IsInDuty) return Ready();
        if (ctx.CancellationSource.IsCancellationRequested) return false;
        if (EntranceRoute.For(_dungeon.DungeonId) is not { } route)
            return Fail("找不到地宮入口資料。");
        long now = Environment.TickCount64;
        travelStart ??= now;
        if (now - travelStart > 360000) return Fail("前往入口逾時，請靠近入口後重試。");
        if (DutyState.IsClientTransitioning || ctx.Duty.IsTransitioning || ctx.Duty.StateReadFailed ||
            Service.LocalPlayer is not { } player || Service.PlayerState.ContentId == 0) return false;
        if (_gripCharacter != Service.PlayerState.ContentId ||
            session.ResumeCharacter is { } owner && owner != Service.PlayerState.ContentId)
            return Fail("角色與任務不符，已停止前往入口。");
        if (player.IsDead || Service.Condition[ConditionFlag.BoundByDuty] ||
            Service.Condition[ConditionFlag.BoundByDuty56])
            return Fail("目前無法前往地宮入口，請在副本外重試。");
        uint territory = Service.ClientState.TerritoryType;
        if (atDestination && territory != 0 && territory != route.Territory)
            return Fail("已離開入口區域，停止導航。");
        var npc = territory == route.Territory ? NpcInteractionGuard.FindByBaseId(_dungeon.NpcDataId) : null;
        var range = NpcInteractionGuard.InteractionRange;
        var step = route.Decide(territory,ctx.Duty.IsInDuty,session.PendingDutyAttachment,
            teleportSent.HasValue,npc != null && range.HasArrived(player.Position,npc.Position),
            now - (teleportSent ?? now));
        if (step == TravelStep.Ready) return Ready();
        if (step == TravelStep.Failed) return Fail($"傳送至{route.Name}未完成，請檢查傳送確認或取消狀態。");
        if (step == TravelStep.Wait)
        {
            ctx.StatusLine = $"等待傳送至{route.Name}，如有傳送券確認請手動選擇。";
            return false;
        }
        if (player.IsCasting || Service.Condition[ConditionFlag.InCombat])
        {
            entranceNav?.Cancel();
            ctx.StatusLine = "等待戰鬥或詠唱結束後前往入口。";
            return false;
        }
        if (step == TravelStep.Teleport)
        {
            if (!TryEntranceTeleport(route.Crystal, out bool unlocked))
                return Fail(unlocked ? $"無法傳送至{route.Name}，請檢查金幣與傳送狀態。" : $"尚未開放{route.Name}傳送點，請自行前往入口。");
            teleportSent = now;
            Service.Log.Info($"[EntryTravel] Teleport requested for {_dungeon.DungeonId} via {route.Crystal}");
            return false;
        }
        atDestination = true;
        bool ferry = npc == null && route.ViaFerry(player.Position);
        if (ferry)
        {
            npc = NpcInteractionGuard.FindByBaseId(EntranceRoute.FerryNpc);
            if (ferryStarted.HasValue || npc != null && range.HasArrived(player.Position,npc.Position))
            {
                entranceNav?.Cancel();
                if (!UseFerry(ctx,now)) return Fail("伯內爾傳送未完成，請確認對話或地宮解鎖狀態。");
                return false;
            }
        }
        var destination = npc?.Position ?? (ferry ? EntranceRoute.Ferry : route.Entrance);
        if (npc == null && range.HasArrived(player.Position,destination))
        {
            entranceNav?.Cancel();
            absentSince ??= now;
            if (now - absentSince > 15000) return Fail("抵達入口但找不到 NPC，請確認地宮已解鎖。");
            ctx.StatusLine = "等待入口 NPC 載入。";
            return false;
        }
        absentSince = null;
        if (!moveHelper.VNav.NavmeshReady())
        {
            meshWait ??= now;
            if (!meshRecoveryAttempted && now - meshWait >= 5000 && !moveHelper.VNav.HasProvider)
            {
                meshRecoveryAttempted = true;
                try
                {
                    var provider = EntranceRoute.RecoveryProvider(Service.PluginInterface.InstalledPlugins
                        .Where(p => p.InternalName is "vnavmesh" or "Navex")
                        .Select(p => (p.Name, p.IsLoaded, !p.IsDev && !p.IsBanned && !p.IsOutdated)).ToArray());
                    if (provider != null)
                        Service.CommandManager.ProcessCommand($"/xlenableplugintemp \"{provider}\"");
                }
                catch (Exception ex)
                {
                    Service.Log.Warning(ex, "Entrance navigation recovery failed");
                }
            }
            if (now - meshWait > 90000) return Fail("入口導航網格未就緒，請檢查 Navex 或 vnavmesh。");
            ctx.StatusLine = "等待入口導航網格。";
            return false;
        }
        meshWait = null;
        entranceNav ??= new(ctx.Navigator);
        var state = entranceNav.Navigate(destination,player.Position,range);
        ctx.StatusLine = ferry ? "前往喪靈鐘找伯內爾。" : "前往地宮入口。";
        return state is NavigationState.Failed or NavigationState.StuckGiveUp
            ? Fail("前往入口失敗，請靠近入口後重試。") : false;
    }

    private static unsafe bool TryEntranceTeleport(uint id, out bool unlocked)
    {
        unlocked = false;
        var telepo = Telepo.Instance();
        if (telepo == null) return false;
        telepo->UpdateAetheryteList();
        foreach (var dest in telepo->TeleportList)
        {
            if (dest.AetheryteId != id || dest.SubIndex != 0) continue;
            unlocked = true;
            return telepo->Teleport(id,0);
        }
        return false;
    }
}
