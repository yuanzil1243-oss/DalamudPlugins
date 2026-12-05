using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Runtime;
using global::Dalamud.Bindings.ImGui;

namespace DeepDungeon.Fsd.Dalamud;

internal partial class FsdEngine
{
    private enum FarmingPreset { Free, Ordinary, Title, Hoard, HoardDiscovery, Strength }

    private void DrawFarmingModeSelector(bool running, bool extensionFreeOnly = false)
    {
        var settings = _configuration.Farming;
        bool pt = settings.DungeonId == 4;
        var preset = extensionFreeOnly || settings.FreeExploration ? FarmingPreset.Free
            : settings.RelicMaterial ? FarmingPreset.Strength
            : pt && settings.Mode != FarmingMode.DeepProgression ? settings.Mode switch
            {
                FarmingMode.Hoard => FarmingPreset.Hoard,
                FarmingMode.HoardDiscovery => FarmingPreset.HoardDiscovery,
                _ => FarmingPreset.Strength
            }
            : settings.StartFromHighestFloor ? FarmingPreset.Ordinary : FarmingPreset.Title;
        int category = preset switch { FarmingPreset.Hoard or FarmingPreset.HoardDiscovery => 1, FarmingPreset.Strength => 2, _ => 0 };
        string[] categories = pt && !extensionFreeOnly ? ["探索與下底", "挖寶與成就", "強化與兌換"]
            : extensionFreeOnly ? ["探索與下底"] : ["探索與下底", "強化與兌換"];
        int categoryIndex = !pt && category == 2 ? 1 : category;

        ImGui.BeginDisabled(running);
        ImGui.SetNextItemWidth(260);
        ImGui.BeginDisabled(extensionFreeOnly);
        if (ImGui.Combo("模式##fsdMode", ref categoryIndex, categories, categories.Length))
        {
            preset = categoryIndex == 0 ? FarmingPreset.Free
                : pt && categoryIndex == 1 ? FarmingPreset.Hoard : FarmingPreset.Strength;
            SelectFarmingPreset(settings, preset);
        }
        ImGui.EndDisabled();

        switch (preset)
        {
            case FarmingPreset.Free or FarmingPreset.Ordinary or FarmingPreset.Title:
                DrawPreset(FarmingPreset.Free, "自由探索");
                if (!extensionFreeOnly)
                {
                    ImGui.SameLine();
                    DrawPreset(FarmingPreset.Ordinary, "普通下底");
                    ImGui.SameLine();
                    DrawPreset(FarmingPreset.Title, FarmingPlan.TitleModeName(settings.DungeonId));
                }
                break;
            case FarmingPreset.Hoard or FarmingPreset.HoardDiscovery:
                DrawPreset(FarmingPreset.Hoard, "挖寶藏");
                ImGui.SameLine();
                DrawPreset(FarmingPreset.HoardDiscovery, "寶藏發現成就");
                break;
        }
        ImGui.EndDisabled();

        void DrawPreset(FarmingPreset value, string label)
        {
            if (ImGui.RadioButton($"{label}##fsdPreset{(int)value}", preset == value) && preset != value)
                SelectFarmingPreset(settings, value);
        }
    }

    private void SelectFarmingPreset(FarmingSettings settings, FarmingPreset preset)
    {
        settings.FreeExploration = preset == FarmingPreset.Free;
        settings.StartFromHighestFloor = preset == FarmingPreset.Ordinary;
        settings.RelicMaterial = preset == FarmingPreset.Strength;
        settings.Mode = preset switch
        {
            FarmingPreset.Hoard or FarmingPreset.Strength => FarmingMode.Hoard,
            FarmingPreset.HoardDiscovery => FarmingMode.HoardDiscovery,
            _ => FarmingMode.DeepProgression
        };
        _configuration.Save();
        _farmingError = null;
    }
}
