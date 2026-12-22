namespace DeepDungeon.Fsd.Core;

/// <summary>Only a real item request owns the short post-item animation wait.</summary>
public sealed class BossApproachPreparation
{
    private DateTime _itemReleaseDeadline;
    public bool ShouldWait(DateTime now, bool beforeCombat, bool itemPending, bool casting, bool animationLocked)
    {
        if (!beforeCombat) { Reset(); return false; }
        if (itemPending)
        {
            _itemReleaseDeadline = now.AddMilliseconds(800);
            _dispatchDeadline = default;
        }
        return itemPending || casting || animationLocked && now < _itemReleaseDeadline;
    }
    // A confirmed item can leave the shared channel on cooldown. Only hold
    // for another eligible item, never for the cooldown after the last buff.
    private DateTime _dispatchDeadline;
    public bool WaitForDispatch(DateTime now, bool itemDue)
    {
        if (!itemDue)
        {
            _dispatchDeadline = default;
            return false;
        }
        if (_dispatchDeadline == default)
            _dispatchDeadline = now.AddMilliseconds(FloorItemUseConfirmationPolicy.RetryDelayMilliseconds + 1000);
        return now < _dispatchDeadline;
    }

    public void Reset() => _itemReleaseDeadline = _dispatchDeadline = default;
}
