using System.Text.Json;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Saves;
using MegaCrit.Sts2.Core.Saves.Runs;
using MegaCrit.Sts2.Core.Unlocks;
using SeedReview.Models;
using SeedReview.Records;
using SeedReview.UI;
using STS2RitsuLib.Ui.Toast;

namespace SeedReview.Review;

internal static class ReviewStarter
{
    internal static void StartFromHistory(RunHistory history, string? sourceJson = null)
    {
        if (!CanStart())
            return;
        if (history.Players.Count != 1)
        {
            RitsuToastService.ShowWarning("目前仅支持单人历史记录复盘。", "种子复盘");
            return;
        }
        if (history.GameMode is not (GameMode.Standard or GameMode.Dread))
        {
            RitsuToastService.ShowWarning("目前仅支持标准和恐惧模式的历史记录。", "种子复盘");
            return;
        }

        var details = FindDetails(history);

        void Begin(ReviewMode? modeOverride)
        {
            try
            {
                var plan = PlanBuilder.FromHistory(history, details, modeOverride);
                ReviewLog.Start(plan, history, sourceJson);
                Start(plan);
            }
            catch (Exception error)
            {
                Log.Error($"SeedReview: failed to prepare history review: {error}");
                RitsuToastService.ShowError($"复盘准备失败：{error.Message}", "种子复盘");
            }
        }

        // Only the detailed random mode depends on the recorded RNG snapshots. Vanilla history
        // reviews use the recorded reward sequence and stay valid across game updates.
        if (details != null &&
            PlanBuilder.DefaultMode(details) == ReviewMode.DetailedRandom &&
            ReviewVersionGate.IsOutdated(
                string.IsNullOrWhiteSpace(details.BuildId) ? history.BuildId : details.BuildId,
                details.ModVersion))
        {
            VersionWarningDialog.Show(
                string.IsNullOrWhiteSpace(details.BuildId) ? history.BuildId : details.BuildId,
                details.ModVersion,
                () => Begin(ReviewMode.VanillaRewards),
                () => Begin(null));
            return;
        }

        Begin(null);
    }

    internal static void StartFromRecord(DetailedRunRecord record)
    {
        if (!CanStart())
            return;

        void Begin(ReviewMode? modeOverride)
        {
            try
            {
                var plan = PlanBuilder.FromDetailedRecord(record, null, modeOverride);
                ReviewLog.Start(plan, null, JsonSerializer.Serialize(record));
                Start(plan);
            }
            catch (Exception error)
            {
                Log.Error($"SeedReview: failed to prepare record review: {error}");
                RitsuToastService.ShowError($"复盘准备失败：{error.Message}", "种子复盘");
            }
        }

        if (PlanBuilder.DefaultMode(record) == ReviewMode.DetailedRandom &&
            ReviewVersionGate.IsOutdated(record.BuildId, record.ModVersion))
        {
            VersionWarningDialog.Show(record.BuildId, record.ModVersion,
                () => Begin(ReviewMode.VanillaRewards),
                () => Begin(null));
            return;
        }

        Begin(null);
    }

    private static bool CanStart()
    {
        if (RunManager.Instance?.IsInProgress == true)
        {
            RitsuToastService.ShowWarning("请先退出当前对局再开始复盘。", "种子复盘");
            return false;
        }
        return true;
    }

    /// <summary>
    /// Finds the detailed record that belongs to a vanilla history entry. A storage failure must
    /// not block the history review, so it falls back to the reward-sequence mode without details.
    /// </summary>
    private static DetailedRunRecord? FindDetails(RunHistory history)
    {
        try
        {
            return RecordStore.FindForHistory(history);
        }
        catch (Exception error)
        {
            Log.Warn($"SeedReview: could not look up detailed record for history: {error.Message}");
            return null;
        }
    }

    private static void Start(ReviewPlan plan)
    {
        try
        {
            if ((GameMode)plan.GameMode is not (GameMode.Standard or GameMode.Dread))
            {
                RitsuToastService.ShowWarning("目前仅支持标准和恐惧模式的复盘。", "种子复盘");
                return;
            }
            UI.UiHelpers.CloseRitsuSettingsOverlay();
            var characterId = string.IsNullOrWhiteSpace(plan.Character)
                ? ModelDb.AllCharacters.First().Id
                : ModelId.Deserialize(plan.Character);
            var character = SaveUtil.CharacterOrDeprecated(characterId);
            var player = Player.CreateForNewRun(character, SaveManager.Instance.GenerateUnlockStateFromProgress(), 1);

            // StartNewSingleplayerRun makes the mutable copies itself.
            var acts = plan.Acts.Count > 0
                ? plan.Acts.Select(a => SaveUtil.ActOrDeprecated(ModelId.Deserialize(a))).ToList()
                : ActModel.GetDefaultList().ToList();

            var modifiers = new List<ModifierModel>();
            foreach (var json in plan.ModifierJson)
            {
                try
                {
                    var serializable = JsonSerializer.Deserialize(json,
                        JsonSerializationUtility.GetTypeInfo<SerializableModifier>());
                    if (serializable != null)
                        modifiers.Add(ModifierModel.FromSerializable(serializable));
                }
                catch (Exception error)
                {
                    Log.Warn($"SeedReview: skipping unreadable modifier: {error.Message}");
                }
            }

            ReviewRuntime.Pending(plan);
            RitsuToastService.ShowInfo(
                plan.Mode == ReviewMode.DetailedRandom
                    ? "正在以「随机数覆写」模式开启复盘对局。"
                    : "正在以「奖励序列覆写」模式开启复盘对局。",
                "种子复盘");

            TaskHelper.RunSafely(StartRun(player, acts, modifiers, plan));
        }
        catch (Exception error)
        {
            ReviewRuntime.PendingPlan = null;
            Log.Error($"SeedReview: failed to start review run: {error}");
            RitsuToastService.ShowError($"无法开始复盘对局：{error.Message}", "种子复盘");
        }
    }

    private static async Task StartRun(Player player, IReadOnlyList<ActModel> acts,
        IReadOnlyList<ModifierModel> modifiers, ReviewPlan plan)
    {
        try
        {
            if (NGame.Instance == null)
                throw new InvalidOperationException("NGame is not ready.");
            await NGame.Instance.Transition.FadeOut(0.6f, player.Character.CharacterSelectTransitionPath);
            await NGame.Instance.StartNewSingleplayerRun(
                player,
                shouldSave: true,
                acts,
                modifiers,
                plan.Seed,
                (GameMode)plan.GameMode,
                isCustomGame: true,
                ascensionLevel: plan.Ascension);
        }
        catch (Exception error)
        {
            Log.Error($"SeedReview: review run start failed: {error}");
            RitsuToastService.ShowError($"复盘对局启动失败：{error.Message}", "种子复盘");
        }
    }
}
