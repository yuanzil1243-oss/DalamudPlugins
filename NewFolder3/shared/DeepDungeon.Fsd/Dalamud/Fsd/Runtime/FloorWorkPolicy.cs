using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Runtime;

namespace DeepDungeon.Fsd.Dalamud.Runtime;

/// <summary>
/// What this run's mode is allowed and required to do, derived once per
/// decision from the farming plan and live run options.
/// Not a framework — just the mode rules in one place.
/// </summary>
internal readonly record struct FloorWorkPolicy(
    bool SearchHoard,
    bool DiscoveryOnly,
    bool HarvestChests,
    bool OpenGold,
    bool OpenSilver,
    bool OpenBronze)
{
    internal bool AllowBlindHoardSearch { get; init; } = true;

    internal bool CanCollectRevealedHoard(uint dungeon, bool alreadyAcquired) =>
        dungeon is 1 or 2 or 4 && !DiscoveryOnly && !alreadyAcquired;
}

internal static class FloorWorkPolicyBuilder
{
    internal static FloorWorkPolicy Build(FarmingPlan? plan, RunOptions options, int floor = 0)
    {
        var mode = plan?.Mode ?? FarmingMode.Hoard;
        var harvest = mode == FarmingMode.Aetherpool || options.HarvestChestsRequired;
        var discoveryOnly = mode == FarmingMode.HoardDiscovery || options.DiscoveryOnly;
        // Hoard/null-normal-with-Banded: eligible hoard search. Deep
        // progression climbs; aetherpool harvests. Discovery SEARCHES for
        // the coffer — only its opening stays off.
        var searchHoard = options.BandedEnabled && (plan?.PartyHoard == true ||
            !harvest && (mode != FarmingMode.DeepProgression || plan?.FreeExploration == true));
        // Progression opens configured chests along the route. Missing
        // pomanders do not create room visits or mandatory chest detours.
        var openGold = !discoveryOnly && options.OpenGold;
        var openSilver = !discoveryOnly && options.OpenSilver;
        var openBronze = !discoveryOnly && options.OpenBronze;
        var result = new FloorWorkPolicy(
            searchHoard, discoveryOnly, harvest,
            openGold, openSilver, openBronze)
        { AllowBlindHoardSearch = FreeBlindSearchPolicy.AllowsBlind(plan, floor) };
#if NEWFOLDER3_U_MODULE
        if (plan?.DungeonId == 3)
            return EurekaWorkPolicy.Adapt(plan, options, result, floor, Service.ClientState.TerritoryType);
#endif
        return result;
    }
}
