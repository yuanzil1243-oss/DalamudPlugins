using DeepDungeon.Fsd.Core;

namespace DeepDungeon.Fsd.Runtime;

public static class PartyHeightPolicy
{
    // A party order carries the policy. The live floor and phase always come from this client.
    public static float Resolve(PartyHeight height, uint dungeon, int floor, in DeepDungeonStateSnapshot state,
        bool ready, float? eurekaOffset)
    {
        if (!ready || !height.Valid || !state.IsValid || !state.IsInDeepDungeonTerritory ||
            !state.IsInDuty || state.IsTransitioning || state.DungeonId != dungeon || state.Floor != floor ||
            state.FloorKind != DeepDungeonFloorKind.Mob ||
            DeepDungeonFloorClassifier.Classify(dungeon, floor) != DeepDungeonFloorKind.Mob) return 0;
        return height.Mode switch
        {
            PartyHeightMode.Fixed => height.Tenths / 10f,
            PartyHeightMode.Automatic when dungeon == 3 => eurekaOffset is -7f or 14f ? eurekaOffset.Value : 0,
            PartyHeightMode.Automatic => DeepDungeonFloorClassifier.AutomaticYOffset(state) ?? 0,
            _ => 0
        };
    }
}
