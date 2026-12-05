namespace DeepDungeon.Fsd.Core;

/// <summary>Only a real item request owns the short post-item animation wait.</summary>
public sealed class BossApproachPreparation
{
    private DateTime _itemReleaseDeadline;
    public bool ShouldWait(DateTime now, bool beforeCombat, bool itemPending, bool casting, bool animationLocked)
    {
        if (!beforeCombat) { Reset(); return false; }
        if (itemPending) _itemReleaseDeadline = now.AddMilliseconds(800);
        return itemPending || casting || animationLocked && now < _itemReleaseDeadline;
    }
    public void Reset() => _itemReleaseDeadline = default;
}
