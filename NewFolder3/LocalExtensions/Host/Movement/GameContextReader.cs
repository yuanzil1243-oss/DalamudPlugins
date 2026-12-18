// SPDX-License-Identifier: GPL-3.0-only
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game.Event;

namespace MoveSpeedLab;

/// <summary>Reads current host structs and the optional U70 movement authorization.</summary>
internal sealed class GameContextReader(IClientState client, ICondition condition, IObjectTable objects)
{
    private bool HasEvent(uint id)
    {
        foreach (var obj in objects)
            if (obj.ObjectKind == Dalamud.Game.ClientState.Objects.Enums.ObjectKind.EventObj &&
                obj.BaseId == id && obj.IsTargetable) return true;
        return false;
    }

    public unsafe SpeedContext Read()
    {
        uint territory = client.TerritoryType;
        bool inDuty = condition[ConditionFlag.BoundByDuty] || condition[ConditionFlag.BoundByDuty56] ||
            condition[ConditionFlag.BoundByDuty95];
        bool knownTerritory = DeepDungeonFloors.TryRange(territory, out uint expected, out int first, out int last);
        bool inDeepDungeon = knownTerritory || territory == 1333 || condition[ConditionFlag.InDeepDungeon];
        var identity = new FloorIdentity(territory, 0, 0);
        SpeedContext Block(string why) => new(identity, false, inDuty, inDeepDungeon, false, FloorKind.Unknown, why);
        var player = objects.LocalPlayer;
        if (!client.IsLoggedIn || territory == 0 || player == null) return Block("等待角色与区域就绪");
        if (condition[ConditionFlag.BetweenAreas] || condition[ConditionFlag.BetweenAreas51] ||
            condition[ConditionFlag.WatchingCutscene] || condition[ConditionFlag.WatchingCutscene78] ||
            condition[ConditionFlag.OccupiedInCutSceneEvent]) return Block("过场／加载中：已撤销修正");
        bool canWalk = !player.IsDead &&
            !condition[ConditionFlag.Unconscious] && !condition[ConditionFlag.Mounted] &&
            !condition[ConditionFlag.RidingPillion] && !condition[ConditionFlag.InFlight] &&
            !condition[ConditionFlag.Swimming] && !condition[ConditionFlag.Diving] &&
            !condition[ConditionFlag.Jumping] && !condition[ConditionFlag.Jumping61];
        // Separate post-run maps have no active deep-dungeon director. Require the
        // matching exit object as well as the map, and never invent a floor number.
        if (territory is 570 or 1124 && canWalk && !condition[ConditionFlag.InCombat])
        {
            var rest = territory == 570 ? (Dungeon: 1u, Exit: 2006016u) : (Dungeon: 3u, Exit: 2013290u);
            if (HasEvent(rest.Exit))
                return new(new(territory, rest.Dungeon, 0), true, inDuty, inDeepDungeon, true,
                    FloorKind.Result, "已确认地宫结算休息区", RewardScene: true);
        }
        if (!inDeepDungeon)
            return new(identity, true, inDuty, false, canWalk, FloorKind.Unknown,
                canWalk ? "副本外／非地宫" : "角色当前不能进行普通步行实验");
        if (!knownTerritory) return Block("地宫区域未确认");
        var events = inDuty ? EventFramework.Instance() : null;
        var dungeon = events != null ? events->GetInstanceContentDeepDungeon() : null;
        if (dungeon == null)
        {
            // Both the duty flag and the director may clear before departure.
            // Require a live final-floor event. Never override a conflicting live director.
            if (canWalk && territory is 607 or 1108 && !condition[ConditionFlag.InCombat] &&
                (HasEvent(2005809) || (territory == 607 ? HasEvent(2007544) || HasEvent(2007545) : HasEvent(2013285))))
                return new(new(territory, expected, last), true, inDuty, true, true,
                    FloorKind.Result, "已确认终局奖励物件", RewardScene: true);
            return Block(inDuty ? "地宫原生控制器不可用" : "不在有效副本中");
        }
        uint id = dungeon->DeepDungeonId;
        int floor = dungeon->Floor;
        if (id != expected || floor < first || floor > last)
            return Block("地宫原生楼层与当前区域不一致：已撤销修正");
        identity = new(territory, id, floor);
        FloorKind kind = DeepDungeonFloors.Classify(id, floor);
        bool emergencyFerocity = false;
#if NEWFOLDER3_U_MODULE
        emergencyFerocity = identity is { Territory: 1105, Dungeon: 3, Floor: 70 } &&
            kind == FloorKind.Boss && canWalk && objects
                .OfType<IBattleChara>()
                .Any(actor => actor.ObjectKind == Dalamud.Game.ClientState.Objects.Enums.ObjectKind.BattleNpc &&
                    actor.BaseId == 0x3D1B && !actor.IsDead &&
                    DeepDungeon.Fsd.Core.EurekaOrthos.EurekaFerocitySpeed.Active(actor.GameObjectId, Environment.TickCount64));
#endif
        return new(identity, kind != FloorKind.Unknown, true, true, canWalk, kind,
            canWalk ? "地宫楼层已识别" : "角色当前不能进行普通步行实验", emergencyFerocity);
    }
}
