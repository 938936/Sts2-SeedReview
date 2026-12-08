using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Entities.Merchant;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Events;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Multiplayer.Game;
using MegaCrit.Sts2.Core.Nodes.Screens.MainMenu;
using MegaCrit.Sts2.Core.Nodes.Screens.RunHistoryScreen;
using MegaCrit.Sts2.Core.Platform;
using MegaCrit.Sts2.Core.Rewards;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Saves;
using MegaCrit.Sts2.Core.Saves.Managers;
using MegaCrit.Sts2.Core.Saves.Runs;
using SeedReview.Models;
using SeedReview.Records;
using SeedReview.Review;
using SeedReview.UI;

namespace SeedReview.Patches;

[HarmonyPatch(typeof(RunManager), "InitializeNewRun")]
internal static class InitializeNewRunPatch
{
    private static void Postfix()
    {
        var run = RunManager.Instance?.DebugOnlyGetState();
        if (run == null)
            return;
        ReviewRuntime.Activate(run);
        RunRecorder.Start(run);
        SubscribeRoomExit();
    }

    private static void SubscribeRoomExit()
    {
        if (RunManager.Instance == null)
            return;
        RunManager.Instance.RoomExited -= RewardOverrides.ClearRelicReward;
        RunManager.Instance.RoomExited += RewardOverrides.ClearRelicReward;
    }
}

[HarmonyPatch(typeof(RunManager), "InitializeSavedRun")]
internal static class InitializeSavedRunPatch
{
    private static void Postfix()
    {
        var run = RunManager.Instance?.DebugOnlyGetState();
        if (run == null)
            return;
        ReviewRuntime.Restore(run);
        RunRecorder.Resume(run);
        if (RunManager.Instance != null)
        {
            RunManager.Instance.RoomExited -= RewardOverrides.ClearRelicReward;
            RunManager.Instance.RoomExited += RewardOverrides.ClearRelicReward;
        }
    }
}

[HarmonyPatch(typeof(RunManager), "EnterRoomInternal")]
internal static class EnterRoomPatch
{
    private static void Prefix(AbstractRoom room, bool isRestoringRoomStackBase)
    {
        var run = RunManager.Instance?.DebugOnlyGetState();
        if (run == null)
            return;
        if (ReviewRuntime.IsActive)
        {
            RngOverrides.ApplyForRoom(run, room, isRestoringRoomStackBase);
            if (!isRestoringRoomStackBase)
                ReviewLog.Floor(run, room);
        }
        // Also record review runs so they can be reviewed again later.
        RunRecorder.EnterRoom(run, room, isRestoringRoomStackBase);
    }
}

[HarmonyPatch(typeof(EventSynchronizer), nameof(EventSynchronizer.BeginEvent))]
internal static class EventBeginPatch
{
    private static void Postfix(EventSynchronizer __instance)
    {
        try
        {
            RunRecorder.EnterEvent(__instance.GetLocalEvent());
        }
        catch (Exception error)
        {
            Log.Warn($"SeedReview: could not record event options: {error.Message}");
        }
    }
}

[HarmonyPatch(typeof(CardReward), nameof(CardReward.Populate))]
internal static class CardRewardPopulatePatch
{
    private static void Postfix(CardReward __instance)
    {
        if (ReviewRuntime.IsActive)
            RewardOverrides.ApplyCardReward(__instance);
        if (!RunRecorder.Recording)
            return;
        var cards = RewardOverrides.CardsOf(__instance);
        if (cards.Count == 0)
            return;
        var optionCount = RewardOverrides.OptionCountOf(__instance);
        var group = new RewardGroup();
        if (optionCount > 0 && cards.Count > optionCount)
        {
            // Vanilla appends relic-hook options after the base offer. Keeping them separate lets
            // the replay drop them again when the current run lacks that relic effect.
            group.Cards.AddRange(cards.Take(optionCount)
                .Select(c => CardRef.From(c.Card.ToSerializable())));
            group.AddedCards.AddRange(cards.Skip(optionCount)
                .Select(c => CardRef.From(c.Card.ToSerializable())));
        }
        else
        {
            group.Cards.AddRange(cards.Select(c => CardRef.From(c.Card.ToSerializable())));
        }
        RunRecorder.CardReward(group);
    }
}

[HarmonyPatch(typeof(PotionReward), nameof(PotionReward.Populate))]
internal static class PotionRewardPopulatePatch
{
    private static void Postfix(PotionReward __instance)
    {
        if (ReviewRuntime.IsActive)
        {
            RewardOverrides.ApplyPotionReward(__instance);
        }
        if (!RunRecorder.Recording)
            return;
        var potion = RewardOverrides.PotionOf(__instance);
        RunRecorder.PotionReward(new PotionSlot { PotionId = potion?.Id.ToString() });
    }
}

[HarmonyPatch(typeof(RelicReward), nameof(RelicReward.Populate))]
internal static class RelicRewardPopulatePatch
{
    private static void Postfix(RelicReward __instance)
    {
        if (ReviewRuntime.IsActive)
            RewardOverrides.ApplyRelicReward(__instance);
    }
}

[HarmonyPatch(typeof(RewardsSet), nameof(RewardsSet.WithRewardsFromRoom))]
internal static class RewardsSetWithRewardsPatch
{
    private static void Postfix(RewardsSet __instance)
    {
        if (ReviewRuntime.IsActive)
            RewardOverrides.ApplyPotionPresence(__instance);
    }
}

[HarmonyPatch(typeof(MerchantInventory), nameof(MerchantInventory.Setup))]
internal static class MerchantSetupPatch
{
    private static void Postfix(MerchantInventory __instance)
    {
        var run = RunManager.Instance?.DebugOnlyGetState();
        if (run == null)
            return;

        if (ReviewRuntime.IsActive)
            RewardOverrides.ApplyMerchant(__instance);

        if (!RunRecorder.Recording)
            return;

        var cards = __instance.CardEntries
            .Select(e => e.CreationResult?.Card)
            .OfType<CardModel>()
            .Select(c => CardRef.From(c.ToSerializable()))
            .ToList();
        var potions = __instance.PotionEntries
            .Select(e => e.Model?.Id.ToString())
            .OfType<string>()
            .ToList();
        var relics = __instance.RelicEntries
            .Select(e => e.Model?.Id.ToString())
            .OfType<string>()
            .ToList();
        RunRecorder.Merchant(run, cards, potions, relics);
    }
}

[HarmonyPatch(typeof(MerchantCardEntry), "RestockAfterPurchase", new[] { typeof(MerchantInventory) })]
internal static class MerchantCardRestockPatch
{
    private static void Postfix(MerchantCardEntry __instance)
    {
        if (ReviewRuntime.IsActive)
            RewardOverrides.ApplyMerchantRestock(__instance, "card");
        if (!RunRecorder.Recording || __instance.Id is not uint id)
            return;
        RunRecorder.MerchantRestock("card", id,
            __instance.CreationResult is { } result ? CardRef.From(result.Card.ToSerializable()) : null);
    }
}

[HarmonyPatch(typeof(MerchantPotionEntry), "RestockAfterPurchase", new[] { typeof(MerchantInventory) })]
internal static class MerchantPotionRestockPatch
{
    private static void Postfix(MerchantPotionEntry __instance)
    {
        if (ReviewRuntime.IsActive)
            RewardOverrides.ApplyMerchantRestock(__instance, "potion");
        if (!RunRecorder.Recording || __instance.Id is not uint id)
            return;
        RunRecorder.MerchantRestock("potion", id, potionId: __instance.Model?.Id.ToString());
    }
}

[HarmonyPatch(typeof(MerchantRelicEntry), "RestockAfterPurchase", new[] { typeof(MerchantInventory) })]
internal static class MerchantRelicRestockPatch
{
    private static void Postfix(MerchantRelicEntry __instance)
    {
        if (ReviewRuntime.IsActive)
            RewardOverrides.ApplyMerchantRestock(__instance, "relic");
        if (!RunRecorder.Recording || __instance.Id is not uint id)
            return;
        RunRecorder.MerchantRestock("relic", id, relicId: __instance.Model?.Id.ToString());
    }
}

[HarmonyPatch(typeof(EventOption), nameof(EventOption.Chosen))]
internal static class EventOptionChosenPatch
{
    private static void Prefix(EventOption __instance)
    {
        RunRecorder.ChooseOption(__instance);
    }
}

[HarmonyPatch(typeof(RunSaveManager), nameof(RunSaveManager.SaveRun), new[] { typeof(SerializableRun), typeof(bool) })]
internal static class RunSavePatch
{
    private static void Postfix(SerializableRun save)
    {
        var run = RunManager.Instance?.DebugOnlyGetState();
        if (run == null)
            return;
        ReviewRuntime.Persist(run);
        ReviewLog.SaveRun(run, save);
        RunRecorder.OnSave(run, save);
    }
}

[HarmonyPatch(typeof(RunHistoryUtilities), nameof(RunHistoryUtilities.CreateRunHistoryEntry))]
internal static class CreateRunHistoryPatch
{
    private static void Postfix(SerializableRun run, bool victory, bool isAbandoned)
    {
        // This also runs when the player abandons from the main menu, where no live RunState
        // exists. RunRecorder then falls back to the unfinished record on disk.
        RunRecorder.Finish(run, victory, isAbandoned);

        var state = RunManager.Instance?.DebugOnlyGetState();
        if (state != null)
            ReviewLog.SaveRun(state, run);
        ReviewLog.Finish(run, victory, isAbandoned);
        ReviewRuntime.Finish();
    }
}

[HarmonyPatch(typeof(RelicCmd), nameof(RelicCmd.Obtain), new[] { typeof(RelicModel), typeof(Player), typeof(int) })]
internal static class RelicObtainPatch
{
    private static void Prefix(RelicModel relic, Player player, int index)
    {
        var run = player.RunState as RunState;
        if (run == null)
            return;
        var relicId = relic.Id.ToString();
        if (ReviewRuntime.IsActive)
        {
            RngOverrides.ApplyForRelic(run, player, relicId);
            if (ReviewRuntime.Plan is { Mode: ReviewMode.VanillaRewards } plan &&
                plan.FindRelic(relicId) is { } record)
                RewardOverrides.BeginRelicReward(record, relicId);
        }

        // Also record relics obtained during review runs.
        if (RunRecorder.Recording)
            RunRecorder.RelicReward(relicId, run, player);
    }
}

[HarmonyPatch(typeof(NMainMenu), nameof(NMainMenu._Ready))]
internal static class MainMenuReviewEntryPatch
{
    private static void Postfix(NMainMenu __instance)
    {
        MainMenuReviewButton.Install(__instance);
    }
}

[HarmonyPatch(typeof(NRunHistory), "DisplayRun")]
internal static class NRunHistoryDisplayPatch
{
    private static void Postfix(NRunHistory __instance, RunHistory history)
    {
        try
        {
            var old = __instance.GetNodeOrNull<Button>("SeedReviewReviewButton");
            old?.QueueFree();

            var button = new Button
            {
                Name = "SeedReviewReviewButton",
                Text = "复盘此局",
                CustomMinimumSize = new Vector2(150, 44)
            };
            button.AnchorLeft = 0.5f;
            button.AnchorRight = 0.5f;
            button.AnchorTop = 1f;
            button.AnchorBottom = 1f;
            button.OffsetLeft = -75;
            button.OffsetRight = 75;
            button.OffsetTop = -86;
            button.OffsetBottom = -42;
            button.Pressed += () => ReviewStarter.StartFromHistory(history);
            __instance.AddChild(button);
        }
        catch (Exception error)
        {
            Log.Warn($"SeedReview: could not add history review button: {error.Message}");
        }
    }
}
