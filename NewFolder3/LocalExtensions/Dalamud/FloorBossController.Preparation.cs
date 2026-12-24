using DeepDungeon.Fsd.Core;
using FFXIVClientStructs.FFXIV.Client.Game.InstanceContent;

namespace DeepDungeon.Fsd.Dalamud.Runtime.Floor;

internal sealed partial class FloorBossController
{
    private readonly BossApproachPreparation _localPreparation = new();
    private unsafe bool NeedsLocalBossPreparation(InstanceContentDeepDungeon* dd, bool beforeCombat,
        bool casting, bool animationLocked)
    {
        var now = DateTime.UtcNow;
        if (_localPreparation.ShouldWait(now, beforeCombat, _items.Session.Pending != null, casting, animationLocked))
            return true;
        if (!beforeCombat) return false;
        if (DungeonFoodAssist.WaitBeforePull(_ctx.Duty, _ctx.Configuration))
            return true;
        if (!TryMaintainBossBuffs(dd))
            return _localPreparation.WaitForDispatch(now, TryMaintainBossBuffs(dd, inspectOnly: true));
        // The original executor owns confirmation, retries and failure deferral.
        _localPreparation.ShouldWait(now, true, true, casting, animationLocked);
        return true;
    }
}
