using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud.Coord;
using DeepDungeon.Fsd.Runtime;
using FFXIVClientStructs.FFXIV.Client.Game.InstanceContent;

namespace DeepDungeon.Fsd.Dalamud.Runtime.Floor;

internal sealed partial class FloorExplorationController
{
    private unsafe ChestOvercapProgress ResolvePtSilverChestOvercap(ChestEntry entry,
        InstanceContentDeepDungeon* dd, bool atChest)
    {
        var attempts = _ctx.Knowledge.Floor?.ChestLedger.PtSilverOvercap;
        if (attempts == null) return ChestOvercapProgress.Waiting;
        int stock = SiteSearchBoundary.ReadStoneCount(dd);
        bool itemPending = ItemUse.Pending != null;
        byte stone = stock >= 3 && !itemPending ? SelectSilverOvercapStone(dd) : (byte)0;
        var decision = attempts.Evaluate(entry.EntityId, Environment.TickCount64, stock, itemPending,
            eligibleItem: stone != 0, atChest: atChest);
        switch (decision)
        {
            case PtSilverChestRelief.Ready:
                entry.PendingSilverOvercapStoneRowId = null;
                return ChestOvercapProgress.Ready;
            case PtSilverChestRelief.Skip:
                return AbandonPtSilverChest(attempts, entry, stock,
                    stone == 0 && !itemPending ? "no-usable-incense" : "relief-timeout");
            case PtSilverChestRelief.Use when atChest && !ItemUse.DispatchedThisUpdate && CanAttemptPomanderUse():
                if (!TryDispatchFloorStone(stone, dd, "silver overcap relief (serenity incense)",
                        FloorItemUsePurpose.SilverChestOvercap))
                    return AbandonPtSilverChest(attempts, entry, stock, "incense-request-rejected");
                break;
        }
        return ChestOvercapProgress.Waiting;
    }

    private ChestOvercapProgress AbandonPtSilverChest(PtSilverChestOvercap attempts, ChestEntry entry, int stock,
        string reason)
    {
        if (attempts.Abandon(entry.EntityId))
            RecordReplayEvent("pt-silver-chest-overcap-skipped", new { floor = Floor, entityId = entry.EntityId, stock, reason });
        return ChestOvercapProgress.PolicySkipped;
    }
}
