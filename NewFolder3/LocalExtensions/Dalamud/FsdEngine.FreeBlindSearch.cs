using DeepDungeon.Fsd.Core;
using global::Dalamud.Bindings.ImGui;

namespace DeepDungeon.Fsd.Dalamud;

internal partial class FsdEngine
{
    private void DrawFreeBlindSearchOptions(bool running, bool free, bool hoard)
    {
        if (!free || !hoard) return;
        var preferences = _configuration.Farming.GetFreeExplorationPreferences();
        int max = _configuration.Farming.DungeonId == 1 ? 200 : 100;
        bool enabled = preferences.BlindSearchRangeEnabled;
        bool changed = false;
        ImGui.SameLine();
        ImGui.BeginDisabled(running);
        if (ImGui.Checkbox("指定找寶層數##freeBlindRange", ref enabled))
        { preferences.BlindSearchRangeEnabled = enabled; changed = true; }
        if (ImGui.IsItemHovered())
        {
            ImGui.BeginTooltip();
            ImGui.PushTextWrapPos(ImGui.GetFontSize() * 28f);
            ImGui.TextUnformatted("指定層數內優先用感知；其他層只有感知溢出時才用。");
            ImGui.PopTextWrapPos(); ImGui.EndTooltip();
        }
        if (enabled)
        {
            int start = Math.Clamp(preferences.BlindSearchStartFloor, 1, max);
            int end = preferences.BlindSearchEndFloor == 0
                ? Math.Clamp(preferences.EndFloor, start, max) : Math.Clamp(preferences.BlindSearchEndFloor, start, max);
            ImGui.SetNextItemWidth(80);
            if (ImGui.InputInt("起始層##freeBlindStart", ref start))
            { start = Math.Clamp(start, 1, max); end = Math.Max(start, end); changed = true; }
            ImGui.SameLine(); ImGui.SetNextItemWidth(80);
            if (ImGui.InputInt("最終層##freeBlindEnd", ref end))
            { end = Math.Clamp(end, start, max); changed = true; }
            bool noBlind = preferences.NoBlindSearch;
            ImGui.SameLine();
            if (ImGui.Checkbox("不盲踩##freeRangeNoBlind", ref noBlind))
            { preferences.NoBlindSearch = noBlind; changed = true; }
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("指定層數內主動用感知，只踩確認點。其他層仍只在感知溢出時使用。");
            if (changed)
            { preferences.BlindSearchStartFloor = start; preferences.BlindSearchEndFloor = end; }
        }
        ImGui.EndDisabled();
        if (changed) _configuration.Save();
    }
}
