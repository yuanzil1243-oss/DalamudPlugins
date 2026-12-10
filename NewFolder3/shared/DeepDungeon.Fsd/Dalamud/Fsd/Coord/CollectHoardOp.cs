using System;
using DeepDungeon.Fsd.Core;
using System.Numerics;
using DeepDungeon.Fsd.Dalamud.Runtime;
using MasterPlayer.MechanicRuntime;

namespace DeepDungeon.Fsd.Dalamud.Coord;

internal sealed class CollectHoardOp(FloorKnowledge floor, Vector3 position, bool incidental = false)
    : FloorOperation(FloorObjectiveKind.OpenVisibleBandedChest, 10, 6)
{
    private ChestTargetVerb? _arrived;
    private DateTime _lastDispatch;
    private float _contactSeconds;
    internal override void OnPreempted() => _arrived = null;
    internal override Vector3? ChestPosition => position;
    internal override void OnNavArrived() => _arrived = Claim.Verb as ChestTargetVerb?;
    internal override OpStatus Tick(in FloorFacts facts, INativeBoundary native, DateTime now, in OpAuthority authority)
    {
        var arrived = _arrived;
        _arrived = null;
        Claim = MoveClaim.Hold(Priority);
        if (floor.HoardAcquired) return OpStatus.Succeeded;
        if (Failure.HasValue) return OpStatus.Failed;
        if (facts.PlayerDead || facts.Evidence is not { Available: true } evidence) return OpStatus.Running;
        // An optional pickup must not hold up a run when the coffer no
        // longer responds. Spend time only with local movement authority.
        var remembered = floor.ObservedBandedChest?.Position ?? position;
        if (incidental && Vector3.DistanceSquared(facts.PlayerPosition, remembered) <= 10f)
        {
            _contactSeconds += authority.HeldDt;
            if (_contactSeconds >= 10f)
            {
                Failure = FailureKind.Blocked;
                return OpStatus.Failed;
            }
        }
        if (evidence.BandedChests.Count == 0)
        {
            var destination = floor.ObservedBandedChest?.Position ?? floor.ExactHoardPosition ?? position;
            if (Vector3.DistanceSquared(facts.PlayerPosition, destination) >= 9f)
                Claim = MoveClaim.To(Priority, destination, 3f);
            return OpStatus.Running;
        }
        var chest = evidence.BandedChests[0];
        if (!chest.IsTargetable) return OpStatus.Running;
        var target = new ChestTargetVerb(chest.GameObjectId, chest.Position, native.ChestRange);
        Claim = new(Priority, target);
        if (arrived == target && authority.MaskedDt == 0) native.DispatchChest(chest, null, now, ref _lastDispatch);
        return OpStatus.Running;
    }
}
