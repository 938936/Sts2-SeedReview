using MegaCrit.Sts2.Core.DevConsole;
using MegaCrit.Sts2.Core.DevConsole.ConsoleCommands;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Saves;
using SeedReview.Records;
using SeedReview.Review;
using SeedReview.Storage;
using SeedReview.UI;

namespace SeedReview.Commands;

/// <summary>
/// Developer convenience entry point. Run <c>seedreview latest</c> in the dev console to replay
/// the most recent run history of the current profile.
/// </summary>
public sealed class SeedReviewConsoleCmd : AbstractConsoleCmd
{
    public override string CmdName => "seedreview";
    public override string Args => "[latest|history|record|export]";
    public override string Description => "Start a SeedReview replay from the latest history, open the history picker or record browser, or export logs.";
    public override bool IsNetworked => false;
    public override bool DebugOnly => false;

    public override CmdResult Process(Player? issuingPlayer, string[] args)
    {
        var action = args.Length == 0 ? "latest" : args[0].ToLowerInvariant();
        switch (action)
        {
            case "latest":
                return StartLatest();
            case "history":
                HistoryPicker.Show((history, json) => ReviewStarter.StartFromHistory(history, json));
                return new CmdResult(true, "Opened SeedReview history picker.");
            case "record":
                RecordPicker.Show(ReviewStarter.StartFromRecord);
                return new CmdResult(true, "Opened SeedReview record browser.");
            case "export":
                var archive = ReviewLog.ExportLatestLogsToStorage();
                if (archive == null)
                    return new CmdResult(false, "No review logs found.");
                ModData.ShowFolder();
                return new CmdResult(true, $"Exported logs to the mod storage ({archive}) and opened its folder.");
            default:
                return new CmdResult(false, "Usage: seedreview [latest|history|record|export]");
        }
    }

    private static CmdResult StartLatest()
    {
        try
        {
            var names = SaveManager.Instance.GetAllRunHistoryNames();
            if (names.Count == 0)
                return new CmdResult(false, "No run history found.");
            names.Sort(StringComparer.Ordinal);
            for (var i = names.Count - 1; i >= 0; i--)
            {
                var read = SaveManager.Instance.LoadRunHistory(names[i]);
                if (!read.Success || read.SaveData == null)
                    continue;
                ReviewStarter.StartFromHistory(read.SaveData);
                return new CmdResult(true, $"Starting replay for {names[i]}.");
            }
            return new CmdResult(false, "No readable run history found.");
        }
        catch (Exception error)
        {
            return new CmdResult(false, $"SeedReview failed: {error.Message}");
        }
    }
}
