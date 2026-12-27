using Godot;
using SeedReview.Review;

namespace SeedReview.UI;

/// <summary>
///     Shown before replaying a record that was written by a different game or SeedReview version in
///     random-number mode. A game update can change how the reward random streams are consumed, so
///     the snapshots stored in an old record may no longer reproduce its rewards. The player chooses
///     between the safe reward-sequence mode and continuing with random-number overrides.
/// </summary>
internal static class VersionWarningDialog
{
    internal static void Show(string? recordedGameVersion, string? recordedModVersion,
        Action useRewardSequence, Action keepDetailedRandom)
    {
        var tree = Engine.GetMainLoop() as SceneTree;
        if (tree?.Root == null)
        {
            // Without a scene tree the question cannot be shown; keep the previously recorded mode.
            keepDetailedRandom();
            return;
        }

        var (window, content) = WindowKit.CreateDialog("版本提醒");

        WindowKit.AddLabel(content,
            "该记录来自旧的游戏或mod版本，使用随机数覆写进行复盘可能会出现问题。", 16);

        var recordedGame = Display(ReviewVersionGate.Normalize(recordedGameVersion));
        var recordedMod = Display(ReviewVersionGate.Normalize(recordedModVersion));
        var currentGame = Display(ReviewVersionGate.CurrentGameVersion);
        var currentMod = Display(ReviewVersionGate.CurrentModVersion);
        WindowKit.AddLabel(content,
            $"记录版本：游戏 {recordedGame}，SeedReview {recordedMod}\n" +
            $"当前版本：游戏 {currentGame}，SeedReview {currentMod}", 13);

        WindowKit.AddLabel(content,
            "奖励序列覆写直接使用记录中的奖励列表，不依赖旧版本的随机数，是更稳妥的选择。\n" +
            "但是，奖励序列覆写模式将无法覆盖部分事件和遗物的奖励。", 13);

        content.AddChild(new Control { SizeFlagsVertical = Control.SizeFlags.ExpandFill });

        var buttons = new HBoxContainer();
        buttons.AddThemeConstantOverride("separation", 8);
        content.AddChild(buttons);

        var safe = WindowKit.AddButton(buttons, "使用奖励序列覆写模式复盘", () =>
        {
            window.QueueFree();
            useRewardSequence();
        }, 44);
        WindowKit.ApplyRecommendedTone(safe);

        WindowKit.AddButton(buttons, "继续使用随机数覆盖复盘", () =>
        {
            window.QueueFree();
            keepDetailedRandom();
        }, 44);
    }

    private static string Display(string version) =>
        string.IsNullOrWhiteSpace(version) || version == ReviewVersionGate.LegacyVersion
            ? "（未记录）"
            : version;
}
