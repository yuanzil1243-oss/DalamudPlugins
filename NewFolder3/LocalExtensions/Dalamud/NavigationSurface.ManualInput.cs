using System.Diagnostics;
using System.Numerics;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud.Movement;
using DeepDungeon.Fsd.Dalamud.Runtime;
using FFXIVClientStructs.FFXIV.Client.System.Input;
using FFXIVClientStructs.FFXIV.Client.UI;

namespace DeepDungeon.Fsd.Dalamud.Coord;

internal sealed partial class NavigationSurface
{
    private readonly ManualNavigationYield _localManualYield = new();
    private bool _localYielding;
    private int _feedbackCount, _reportedFeedback;
    private double _nextFeedbackReport;
    private Vector2 _feedbackIncoming, _feedbackIssued;
    private void ConfigureLocalManualNavigation()
    {
        _direct.CancelOnManualInput = true;
        _direct.IsReverseFeedback = IsPartyReverseFeedback;
    }

    private unsafe bool IsPartyReverseFeedback(double stamp, Vector2 raw)
    {
        var input = UIInputData.Instance();
        if (input == null || PartyScenario.Current?.NormalPartyNavigation != true)
        {
            _localManualYield.ResetReverse();
            return false;
        }
        const MouseButtonFlags both = MouseButtonFlags.LBUTTON | MouseButtonFlags.RBUTTON;
        bool manual = UserMovementInput.IsActive || input->IsInputIdDown(InputId.MOVE_AND_STEER) ||
            input->IsInputIdDown(InputId.AUTORUN_KEY) || input->IsInputIdDown(InputId.AUTORUN_PAD) ||
            (input->CursorInputs.MouseButtonHeldFlags & both) == both;
        if (!_localManualYield.RepeatedReverse(stamp, _direct.LastWalkWrite, _direct.LastAppliedInput, raw, manual))
            return false;
        _feedbackIncoming = raw;
        _feedbackIssued = _direct.LastAppliedInput;
        ++_feedbackCount;
        return true;
    }

    private bool YieldToLocalManualInput(DateTime now)
    {
        // Raw key/gamepad input also works before the first navigation output.
        // The observed native channel covers mouse movement controls.
        double stamp = (double)Stopwatch.GetTimestamp() / Stopwatch.Frequency;
        bool observed = _direct.LastInputTimestamp > 0 && stamp - _direct.LastInputTimestamp < .15 &&
            _direct.LastUserInput != Vector2.Zero;
        bool physical = UserMovementInput.IsActive;
        if (physical) _localManualYield.ResetReverse();
        bool yielding = _localManualYield.Observe(now, physical || observed);
        if (_reportedFeedback != _feedbackCount && stamp >= _nextFeedbackReport)
        {
            _nextFeedbackReport = stamp + 5;
            _reportedFeedback = _feedbackCount;
            _record("party-navigation-feedback", new { count = _feedbackCount,
                dot = Vector2.Dot(_feedbackIncoming, _feedbackIssued), physical });
        }
        if (yielding)
        {
            ReleaseDirect();
            if (!_localYielding)
            {
                InvalidatePlanning(now);
                DropRoute();
                _record("coord-manual-input", new { yielding = true, physical, observed });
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
