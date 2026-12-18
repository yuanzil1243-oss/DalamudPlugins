namespace DeepDungeon.Fsd.Core.EurekaOrthos;

/// <summary>Observed high-phase threats and conservative final-set rules.</summary>
public static class EurekaThreatPolicy
{
    public const uint EvasionUp = 2402;
    public static bool AmphibianRooms(uint dungeon, uint territory, int floor) =>
        dungeon == 3 && territory == 1105 && floor is >= 61 and <= 69;
    public static bool IsAmphibian(uint baseId, uint nameId) => (baseId, nameId) == (15937, 12189);
    public static bool DeferAmphibian(int room, uint ordinaryRooms) =>
        room is >= 0 and < 25 && (ordinaryRooms & (1u << room)) != 0;

    // Recorded stable +14 hits: ghost 32389, water sprite 32391, imp 32383,
    // ghost eye 32548, demolisher 32530, OID15842 32416.
    public static bool IsKnownThreat(uint baseId, uint nameId) =>
        (baseId, nameId) is (0x3DD0, 12116) or (0x3DD2, 12118) or (0x3DCC, 12112)
            or (0x3DCE, 12114) or (0x3DE0, 12132) or (0x3DE2, 12134);

    // Scope client BNpcName IDs to ordinary floors 91-98.
    // Treat documented -7 auto attacks as able to reach +14 as well.
    public static bool FinalSet(uint dungeon, uint territory, int floor) =>
        dungeon == 3 && territory == 1108 && floor is >= 91 and <= 98;

    public static string? TargetHint(uint name, uint cast) => (name, cast) switch
    {
        (12223, 32873) => "自动火炮，横向离开直线",
        (12223, _) => "正统无人机禁止常规主动接战，死后会爆炸，尽快离开尸体 10 米外",
        (12229, _) => "魔科学射线α，绕开正面大扇形",
        (12231, 33200) => "魔科学炮，立即绕到背后",
        (12231, _) => "采掘无人机连续四次狂奔击退，留意身后与巡逻怪",
        (12228, 32915) => "裸魂，背对斯芬克斯，随后离开重击扇形",
        (12228, _) => "斯芬克斯会先用视线再接重击",
        (12233, 32909) => "寒冰咆哮，撤出 9 米圈",
        (12233, 32910) => "雷电咆哮，进入 8 米内圈",
        (12233, _) => "奇美拉，避开两侧吐息，注意身后蝎尾毒刺",
        (12234, 32922) => "百廿八吨回转，撤出 12 米圈",
        (12234, _) => "弥诺陶洛斯会突进，留意重击方向和回转",
        (12232, 32900) => "攻城炮，立即横向离开直线",
        (12232, 32899) => "亚拉戈重力，离开地面圈",
        (12232, _) => "正统浮游炮主板禁止主动接战，+14 仍有风险",
        (12224, 32877) => "排斥炮，立即离开 10 米圈",
        (12224, 32876) => "环形炮，进入 8 米内圈",
        (12224, 32878) => "高压电流，优先打断，未中断时出圈或躲到实墙后",
        (12224, _) => "正统系统γ建议单拉，留意高压电流",
        (12226, 32894) => "蒸汽清洗强化攻击，准备避开接下来的猛扫",
        (12226, 32893) => "猛扫，优先绕至侧后方，避开正面 12 米扇形",
        (12226, _) => "正统恐慌装甲建议单拉，注意强化后猛扫",
        (12225, 32880) => "激光剑，移到背后 90° 安全区",
        (12235, 32925) => "洗脑后会接气化炸弹，恢复移动后马上离开落点",
        (12235, 32928) => "气化炸弹，离开 5 米地面圈",
        (12235, _) => "正统杜尔迦禁止主动接战，普攻可命中 +14，仅兜底时单拉",
        (12225, _) => "普攻按可命中 +14 处理，建议单拉并留意血量",
        (12227, 32895) => "亚拉戈陨石，立即离开 25 米落点范围",
        (12227, 32931) => "邪圣，脱离 30 米范围或立即接战",
        (12230, 32937) => "残虐咆哮，脱离 30 米范围或立即接战",
        (12230, 32888) => "XXX突袭，避开跳跃落点",
        (12227, 32896) => "亚拉戈恐惧，背对整备工",
        (12227, _) => "优先处理整备工，提防脱战邪圣与接战后的视线",
        (12230, _) => "优先处理扎戈斧龙，留意脱战残虐咆哮",
        _ => null
    };

    public static bool HeightRisk(uint dungeon, uint territory, int floor, uint nameId) =>
        FinalSet(dungeon, territory, floor) && nameId is 12225 or 12232 or 12235;

    public static bool IsRoomPriority(uint dungeon, uint territory, int floor, uint nameId, int room, int actorRoom) =>
        PreferPull(dungeon, territory, floor, nameId) &&
        room is >= 0 and < 25 && actorRoom == room;

    public static bool PreferPull(uint dungeon, uint territory, int floor, uint nameId) =>
        FinalSet(dungeon, territory, floor) &&
        (nameId == 12230 && floor is >= 93 and <= 95 || nameId == 12227 && floor >= 95) ||
        dungeon == 3 && territory == 1106 && floor is >= 71 and <= 79 && nameId == 12203;

    // Avoid adding another target during a final-set fight (including Gamma or
    // Dreadnaught). Existing hate and emergency idle casts have separate paths.
    public static bool DeferAdditionalPull(uint dungeon, uint territory, int floor, bool inCombat) =>
        inCombat && FinalSet(dungeon, territory, floor);

    public static bool CanInterruptVoltage(uint dungeon, uint territory, int floor, uint job, uint name,
        uint action, bool interruptible, bool aggro) =>
        FinalSet(dungeon, territory, floor) && job is 5 or 23 or 31 or 38 &&
        name == 12224 && action == 32878 && interruptible && aggro;

    // U43 recorded a lethal Earthquake despite three earlier escapes. Avoid
    // proactive pulls throughout U41-49 until the timed fallback unlocks. Mirror
    // Knights stay on the same list until the gaze fix is verified in game.
    // Orthos Leech and Orthos Ice Sprite are excluded in the 51–59 territory.
    public static bool AvoidVoluntaryPull(uint dungeon, uint territory, int floor, uint baseId, uint nameId) =>
        FinalSet(dungeon, territory, floor) && (nameId is 12223 or 12232 or 12235) ||
        dungeon == 3 && ((territory == 1107 && floor is >= 81 and <= 89 &&
                (baseId, nameId) == (15964, 12216)) ||
            (territory == 1106 && floor is >= 71 and <= 79 && (baseId, nameId) == (15947, 12209)) ||
            (territory == 1103 && floor is >= 41 and <= 49 && (baseId, nameId) == (15866, 12158)) ||
            (territory == 1103 && floor is >= 41 and <= 49 && (baseId, nameId) == (15874, 12166)) ||
            (territory == 1102 && floor is >= 31 and <= 39 && (baseId, nameId) == (15857, 12149)) ||
            (territory == 1104 && floor is >= 51 and <= 59 &&
                (nameId == 12178 || (baseId, nameId) == (15888, 12180))));

    public static bool CanWaitForPull(uint dungeon, uint territory, int floor) =>
        EurekaFloorPolicy.Matches(dungeon, territory, floor) && floor % 10 != 0 && floor != 99;

    public static bool IsTimedPull(uint dungeon, uint territory, int floor, uint baseId, uint nameId) =>
        CanWaitForPull(dungeon, territory, floor) && AvoidVoluntaryPull(dungeon, territory, floor, baseId, nameId);

    public static bool IsSecondaryPullFloor(uint dungeon, uint territory, int floor) =>
        dungeon == 3 && territory == 1107 && floor is >= 81 and <= 89;

    public static bool IsSecondaryPull(uint dungeon, uint territory, int floor, uint baseId, uint nameId) =>
        IsSecondaryPullFloor(dungeon, territory, floor) &&
        (baseId, nameId) is (15958, 12212) or (15970, 12222);

    // Eligibility and protection are independent. Abyss stays ahead of the timed list.
    public static bool NeedsPullSteel(uint dungeon, uint territory, int floor, uint baseId, uint nameId) =>
        floor is >= 81 and <= 98 && (IsTimedPull(dungeon, territory, floor, baseId, nameId) ||
            IsSecondaryPull(dungeon, territory, floor, baseId, nameId) && (baseId, nameId) == (15970, 12222));

    public static bool CanUseSecondaryPull(bool allowNewTargets, bool passageOpen, bool hasPrimaryTarget) =>
        allowNewTargets && !passageOpen && !hasPrimaryTarget;

    public static bool Applies(uint dungeon, uint territory, int floor, in EurekaDecision decision) =>
        EurekaFloorPolicy.Matches(dungeon, territory, floor) && floor % 10 != 0 && floor != 99 &&
        decision.OwnsFlow && decision.Offset == 14 &&
        decision.Phase is EurekaPhase.OpenPassage or EurekaPhase.FinishCombat;
}

public readonly record struct EurekaThreatRank(uint Hp, float DistanceSquared, ulong Id)
{
    public bool Precedes(in EurekaThreatRank other) => Hp < other.Hp || Hp == other.Hp &&
        (DistanceSquared < other.DistanceSquared || DistanceSquared == other.DistanceSquared && Id < other.Id);
}

/// <summary>Owned by one floor. Never count paused or unobserved time toward a pull.</summary>
public sealed class EurekaTargetWait
{
    private long since = -1, last = -1;
    private bool unlocked;
    public ulong LockedTarget { get; private set; }
    public bool JustExpired { get; private set; }
    public bool Update(long now, bool searching, bool inCombat, bool passageOpen, bool hasTarget)
    {
        JustExpired = false;
        if (passageOpen || now < last) unlocked = false;
        if (!searching || inCombat || passageOpen || hasTarget || now < last || now - last > 2000)
        {
            since = -1;
            LockedTarget = 0;
        }
        last = now;
        if (!searching || inCombat || passageOpen || hasTarget) return false;
        if (unlocked) return true;
        if (since < 0) since = now;
        if (now - since < 60000) return false;
        JustExpired = unlocked = true;
        return true;
    }

    public void LockTarget(ulong id) => LockedTarget = id;
}

public enum EurekaSteelStep { Engage, Dispatch, Wait }

// One preparation window per selected enemy. A delayed inventory update must
// not make us spend twice or stall the pull after the request went out.
public sealed class EurekaPullSteel
{
    public const int BossReserve = 1;
    private ulong selected;
    private long started, sentAt;
    private bool released;

    public void Reset() => selected = 0;
    public void Sent(long now) => sentAt = now;

    public EurekaSteelStep Decide(ulong id, long now, bool active, int stock, bool allowed, bool ready)
    {
        if (selected != id)
        {
            selected = id;
            started = now;
            sentAt = -1;
            released = false;
        }
        if (!released && !active)
        {
            if (sentAt >= 0)
            {
                if (now - sentAt < 3000) return EurekaSteelStep.Wait;
            }
            else if (stock > BossReserve && allowed && now - started < 3000)
                return ready ? EurekaSteelStep.Dispatch : EurekaSteelStep.Wait;
        }
        released = true;
        return EurekaSteelStep.Engage;
    }
}
