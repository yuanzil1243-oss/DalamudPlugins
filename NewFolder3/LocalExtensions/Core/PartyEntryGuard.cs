namespace DeepDungeon.Fsd.Core;

// One instance per client and floor group. Returning to the parent UI is not
// evidence that a successful submission was rejected by the server.
public sealed class PartyEntryGuard
{
    private readonly HashSet<EntryAction> sent = [];
    private long? lastProgress;

    public void Sent(EntryAction action, long now)
    {
        if (action is not (EntryAction.SelectSave or EntryAction.SelectFixedParty or
            EntryAction.Confirm or EntryAction.SelectFloor or EntryAction.Commence)) return;
        sent.Add(action);
        lastProgress = now;
    }

    public bool Expired(long now, bool matchingQueue)
    {
        if (matchingQueue && lastProgress.HasValue) lastProgress = now;
        return lastProgress is long at && now - at >= 90000;
    }

    public bool Blocks(EntryUiKind ui)
    {
        if (sent.Count == 0) return false;
        return ui switch
        {
            EntryUiKind.None or EntryUiKind.EntranceMenu or EntryUiKind.ReadSaves => true,
            EntryUiKind.DutyConfirmation => sent.Contains(EntryAction.Commence),
            EntryUiKind.FloorChoice => sent.Contains(EntryAction.SelectFloor) || sent.Contains(EntryAction.Commence),
            EntryUiKind.FixedPartyConfirmation => sent.Contains(EntryAction.Confirm) || sent.Contains(EntryAction.Commence),
            EntryUiKind.PartyChoice => sent.Contains(EntryAction.SelectFixedParty) ||
                sent.Contains(EntryAction.SelectFloor) || sent.Contains(EntryAction.Confirm) || sent.Contains(EntryAction.Commence),
            _ => false
        };
    }
}
