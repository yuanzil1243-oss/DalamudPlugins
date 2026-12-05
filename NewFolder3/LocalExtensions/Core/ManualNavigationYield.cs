namespace DeepDungeon.Fsd.Core;

/// <summary>Keep navigation released until the player has stopped steering for half a second.</summary>
public sealed class ManualNavigationYield
{
    private DateTime _until;
    public bool Observe(DateTime now, bool manualInput)
    {
        if (manualInput) _until = now.AddMilliseconds(500);
        return now < _until;
    }
}
