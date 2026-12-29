using global::Dalamud.Bindings.ImGui;

namespace DeepDungeon.Fsd.Dalamud;

internal partial class FsdEngine
{
    private void DrawPotionExchange()
    {
        bool enabled = _configuration.AutoExchangePotion;
        if (ImGui.Checkbox("自動兌換地宮恢復藥劑", ref enabled))
        {
            _configuration.AutoExchangePotion = enabled;
            _configuration.Save();
        }
        if (!enabled) return;
        int low = _configuration.PotionExchangeThreshold, goal = _configuration.PotionExchangeGoal;
        ImGui.SetNextItemWidth(110);
        bool changed = ImGui.InputInt("低於此數量時兌換", ref low);
        ImGui.SetNextItemWidth(110);
        changed |= ImGui.InputInt("補充至（瓶）", ref goal);
        if (changed)
        {
            _configuration.PotionExchangeThreshold = Math.Clamp(low, 1, 999);
            _configuration.PotionExchangeGoal = Math.Clamp(goal, _configuration.PotionExchangeThreshold, 999);
            _configuration.Save();
        }
        ImGui.TextWrapped("入場前使用當前地宮的碎片，每片換 20 瓶，向上取整。組隊時僅使用自己的設定和碎片。");
    }
}
