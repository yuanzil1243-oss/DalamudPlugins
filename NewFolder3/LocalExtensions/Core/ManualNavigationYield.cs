using System.Numerics;

namespace DeepDungeon.Fsd.Core;

/// <summary>Keep navigation released until the player has stopped steering for half a second.</summary>
public sealed class ManualNavigationYield
{
    private DateTime _until;
    private double _lastReverse = double.NegativeInfinity;

    // Use the monotonic walk clock. The first pulse always yields. A matching
    // pulse after the 500 ms yield can be classified without masking real input.
    public bool RepeatedReverse(double now, double writtenAt, Vector2 applied, Vector2 incoming, bool directInput)
    {
        if (directInput || !(now - writtenAt is >= 0 and <= .100) ||
            !(applied.LengthSquared() is >= .81f and <= 1.05f) ||
            !(incoming.LengthSquared() is >= .81f and <= 1.05f) ||
            Vector2.Dot(Vector2.Normalize(applied), Vector2.Normalize(incoming)) > -.97f)
        {
            ResetReverse();
            return false;
        }
        bool repeated = now - _lastReverse is > 0 and <= 1.25;
        _lastReverse = now;
        return repeated;
    }

    public void ResetReverse() => _lastReverse = double.NegativeInfinity;
    public bool Observe(DateTime now, bool manualInput)
    {
        if (manualInput) _until = now.AddMilliseconds(500);
        return now < _until;
    }
}
