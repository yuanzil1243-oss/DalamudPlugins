using System.Diagnostics;
using System.Numerics;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud.Movement;

namespace DeepDungeon.Fsd.Dalamud.Coord;

internal sealed partial class NavigationSurface
{
    private readonly ManualNavigationYield _localManualYield = new();
    private bool _localYielding;
    private void ConfigureLocalManualNavigation() => _direct.CancelOnManualInput = true;

    private bool YieldToLocalManualInput(DateTime now)
    {
        // Raw key/gamepad input also works before the first navigation output.
        // The observed native channel covers mouse movement controls.
        double stamp = (double)Stopwatch.GetTimestamp() / Stopwatch.Frequency;
        bool observed = _direct.LastInputTimestamp > 0 && stamp - _direct.LastInputTimestamp < .15 &&
            _direct.LastUserInput != Vector2.Zero;
        bool yielding = _localManualYield.Observe(now, UserMovementInput.IsActive || observed);
        if (yielding)
        {
            ReleaseDirect();
            if (!_localYielding)
            {
                InvalidatePlanning(now);
                DropRoute();
                _record("coord-manual-input", new { yielding = true });
            }
            Diag(now, "manual-input");
        }
        else if (_localYielding)
        {
            InvalidatePlanning(now);
            _record("coord-manual-input", new { yielding = false });
        }
        _localYielding = yielding;
        return yielding;
    }
}
