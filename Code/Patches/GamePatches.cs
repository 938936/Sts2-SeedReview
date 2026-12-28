using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Entities.Merchant;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Events;
using MegaCrit.Sts2.Core.Hooks;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Map;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Multiplayer.Game;
using MegaCrit.Sts2.Core.Nodes.Screens.MainMenu;
using MegaCrit.Sts2.Core.Nodes.Screens.RunHistoryScreen;
using MegaCrit.Sts2.Core.Odds;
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
        RunManager.Instance.RoomExited -= RoomExitPatch.OnRoomExited;
        RunManager.Instance.RoomExited += RoomExitPatch.OnRoomExited;
    }
}

/// <summary>
/// Room exit bookkeeping. Runs before the next room is entered, so the sequence-end checkpoint is
/// filled with the room's final random state before the next room overwrites the streams.
/// </summary>
internal static class RoomExitPatch
{
    internal static void OnRoomExited()
    {
        RewardOverrides.ClearRelicReward();
        RunRecorder.ClearRelicReward();
        try
        {
            RngOverrides.OnRoomExit();
        }
        catch (Exception error)
        {
            Log.Warn($"SeedReview: sequence end capture failed: {error.Message}");
        }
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
            RunManager.Instance.RoomExited -= RoomExitPatch.OnRoomExited;
            RunManager.Instance.RoomExited += RoomExitPatch.OnRoomExited;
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

[HarmonyPatch(typeof(UnknownMapPointOdds), nameof(UnknownMapPointOdds.Roll))]
internal static class UnknownMapPointRollPatch
{
    // Roll is synchronous and is never re-entered, so a single pending entry is enough to carry
    // the consumed decision from Prefix to Postfix.
    private static UnknownRoomEntry? _pending;

    /// <summary>
    /// Consumes the next recorded question-mark room type that is still legal under the current
    /// relics / cards / modifiers / route blacklist. When no legal recorded entry remains, the
    /// node-type stream is restored from the sequence-end checkpoint before the roll runs.
    /// </summary>
    private static void Prefix(UnknownMapPointOdds __instance, IEnumerable<RoomType> blacklist, IRunState runState)
    {
        _pending = null;
        var run = RunManager.Instance?.DebugOnlyGetState();
        if (run == null)
            return;
        var plan = ReviewRuntime.Plan;
        if (plan == null || plan.Mode != ReviewMode.DetailedRandom)
            return;

        HashSet<RoomType> legal;
        try
        {
            legal = LegalRoomTypes(__instance, runState, blacklist);
        }
        catch (Exception error)
        {
            // If the rule state cannot be read, leave the vanilla roll untouched.
            Log.Warn($"SeedReview: could not evaluate question-mark room types: {error.Message}");
            return;
        }

        try
        {
            // The map point history entry is appended after this roll, so the upcoming floor is
            // TotalFloor + 1.
            var key = $"unknown:{run.CurrentActIndex}:{run.TotalFloor + 1}";
            _pending = plan.UnknownRooms.Take(key,
                entry => Enum.TryParse<RoomType>(entry.RoomType, out var parsed) && legal.Contains(parsed),
                entry => LogSkipped(run, entry));
            if (_pending != null)
                return;

            var player = ReviewRuntime.Player(run);
            var snapshot = plan.EnsureSequenceEnd();
            if (player == null || snapshot == null)
                return;

            plan.SequenceEndActive = true;
            RngOverrides.ApplyRoomType(run, player, snapshot);
            ReviewLog.Override(run, "sequence_end_room_type", null, "unknown",
                "没有可用的合法问号类型，使用序列结束随机数");
        }
        catch (Exception error)
        {
            Log.Warn($"SeedReview: question-mark room type override failed: {error.Message}");
            _pending = null;
        }
    }

    private static void Postfix(ref RoomType __result)
    {
        var pending = _pending;
        _pending = null;
        var run = RunManager.Instance?.DebugOnlyGetState();
        if (pending != null && Enum.TryParse<RoomType>(pending.RoomType, out var recorded))
        {
            var original = __result.ToString();
            __result = recorded;
            if (run != null)
            {
                ReviewLog.Override(run, "unknown_room_type", original, recorded.ToString(),
                    "问号节点类型覆写（第 x 个问号对应原局第 x 个）", new Dictionary<string, string>
                    {
                        ["recorded_act"] = pending.Act.ToString(),
                        ["recorded_floor"] = pending.Floor.ToString(),
                        ["room_type"] = pending.RoomType
                    });
            }
        }

        if (run != null)
            RunRecorder.UnknownRoomType(run, __result.ToString());
    }

    /// <summary>
    /// Mirrors the allowed-type computation inside <see cref="UnknownMapPointOdds.Roll"/>:
    /// remove blacklisted types, apply every relic/card/modifier hook, then drop non-event types
    /// whose weight is zero or negative. Those types cannot be rolled and must not be forced.
    /// </summary>
    private static HashSet<RoomType> LegalRoomTypes(UnknownMapPointOdds odds, IRunState runState,
        IEnumerable<RoomType> blacklist)
    {
        // A brand-new profile gets forced tutorial results before any probability roll happens.
        // Do not override those either.
        if (runState.UnlockState.NumberOfRuns == 0)
        {
            var unknownCount = runState.MapPointHistory.SelectMany(list => list)
                .Count(point => point.MapPointType == MapPointType.Unknown);
            if (unknownCount < 2)
                return new HashSet<RoomType> { RoomType.Event };
            if (unknownCount == 2)
                return new HashSet<RoomType> { RoomType.Monster };
        }

        var roomTypes = new HashSet<RoomType>
        {
            RoomType.Monster,
            RoomType.Elite,
            RoomType.Treasure,
            RoomType.Shop,
            RoomType.Event
        };
        roomTypes.ExceptWith(blacklist);
        roomTypes = Hook.ModifyUnknownMapPointRoomTypes(runState, roomTypes).ToHashSet();
        roomTypes.RemoveWhere(type => type switch
        {
            RoomType.Monster => odds.MonsterOdds <= 0f,
            RoomType.Elite => odds.EliteOdds <= 0f,
            RoomType.Treasure => odds.TreasureOdds <= 0f,
            RoomType.Shop => odds.ShopOdds <= 0f,
            _ => false
        });
        return roomTypes;
    }

    private static void LogSkipped(RunState run, UnknownRoomEntry entry)
    {
        ReviewLog.Override(run, "unknown_room_type_skip", entry.RoomType, null,
            "问号类型在当前规则下不可用，顺延到后续类型", new Dictionary<string, string>
            {
                ["recorded_act"] = entry.Act.ToString(),
                ["recorded_floor"] = entry.Floor.ToString(),
                ["room_type"] = entry.RoomType
            });
        Log.Info($"SeedReview: skipping recorded question-mark type {entry.RoomType} " +
                 $"(act={entry.Act} floor={entry.Floor}) because it is not legal in this run.");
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
        var relicId = RelicRewardSource.SourceOf(__instance);
        RunRecorder.CardReward(group, relicId, RewardOverrides.IsEventExtraReward(__instance));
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
        RunRecorder.PotionReward(new PotionSlot { PotionId = potion?.Id.ToString() },
            RelicRewardSource.SourceOf(__instance), RewardOverrides.IsEventExtraReward(__instance));
    }
}

/// <summary>
/// Tags the reward instances a relic hands out. Rest site relics (Dream Catcher, Tiny Mailbox) add
/// rewards through <c>Hook.ModifyRestSiteHealRewards</c>; upon-pickup relics call
/// <c>RewardsCmd.OfferCustom</c> while <see cref="RunRecorder.ActiveRelicRewardId"/> is set.
/// </summary>
[HarmonyPatch(typeof(Hook), nameof(Hook.ModifyRestSiteHealRewards))]
internal static class RestSiteHealRewardsPatch
{
    private static List<Reward>? _before;

    private static void Prefix(List<Reward> rewards) => _before = rewards.ToList();

    private static void Postfix(List<Reward> rewards, IEnumerable<AbstractModel> __result)
    {
        var before = _before;
        _before = null;
        if (before == null)
            return;

        var added = rewards.Where(r => !before.Contains(r)).ToList();
        if (added.Count == 0)
            return;

        var modifiers = (__result ?? Enumerable.Empty<AbstractModel>())
            .OfType<RelicModel>()
            .Select(r => r.Id.ToString())
            .ToList();
        if (modifiers.Count == 0)
            return;

        foreach (var reward in added)
        {
            var relicId = RestSiteRewardSourceOf(reward, modifiers);
            if (relicId != null)
                RelicRewardSource.Tag(reward, relicId);
        }
    }

    private static string? RestSiteRewardSourceOf(Reward reward, IReadOnlyList<string> modifiers)
    {
        // Only two relics add rewards here today; match them by reward type and keep the hook
        // generic for a single unknown modifier.
        var wanted = reward switch
        {
            CardReward => "DREAM_CATCHER",
            PotionReward => "TINY_MAILBOX",
            _ => null
        };
        if (wanted != null && modifiers.FirstOrDefault(id => id.EndsWith(wanted, StringComparison.Ordinal)) is { } match)
            return match;
        return modifiers.Count == 1 && PlanBuilder.IsDirectRewardRelic(modifiers[0]) ? modifiers[0] : null;
    }
}

[HarmonyPatch(typeof(RewardsCmd), nameof(RewardsCmd.OfferCustom))]
internal static class RelicRewardTagPatch
{
    private static void Prefix(List<Reward> rewards)
    {
        var relicId = RunRecorder.ActiveRelicRewardId;
        if (relicId == null)
            return;
        foreach (var reward in rewards)
            RelicRewardSource.Tag(reward, relicId);
        // The relic's own reward set is the only one that belongs to it; later sets in the same
        // room (for example the room's own rewards) must not be attributed again.
        RunRecorder.ClearRelicReward();
    }
}

[HarmonyPatch(typeof(RelicReward), nameof(RelicReward.Populate))]
internal static class RelicRewardPopulatePatch
{
    private static void Postfix(RelicReward __instance)
    {
        if (ReviewRuntime.IsActive)
            RewardOverrides.ApplyRelicReward(__instance);
        if (RunRecorder.Recording && __instance.Relic is { } relic)
            RunRecorder.MarkEventExtraRelic(relic, RewardOverrides.IsEventExtraReward(__instance));
    }
}

[HarmonyPatch(typeof(SpecialCardReward), nameof(SpecialCardReward.Populate))]
internal static class SpecialCardRewardPopulatePatch
{
    private static void Postfix(SpecialCardReward __instance)
    {
        if (ReviewRuntime.IsActive)
            RewardOverrides.ApplySpecialCardReward(__instance);
        if (!RunRecorder.Recording || __instance.Player?.RunState is not RunState ||
            !RewardOverrides.IsEventExtraReward(__instance))
            return;
        var card = RewardOverrides.CardOf(__instance);
        if (card != null)
            RunRecorder.SpecialCardReward(CardRef.From(card.ToSerializable()), eventExtra: true);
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

/// <summary>
/// Captures review progress at the same boundary as the vanilla run save. RitsuLib exports its
/// run data in a ToSave Postfix, so this Prefix must run before that snapshot is built.
/// </summary>
[HarmonyPatch(typeof(RunManager), nameof(RunManager.ToSave))]
internal static class RunToSavePatch
{
    private static void Prefix()
    {
        ReviewRuntime.CaptureForSave(RunManager.Instance?.DebugOnlyGetState());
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
            // Reward sequences are replayed by identity in both modes: the relic may be obtained
            // at a different point than in the recorded run, and the record has the exact rewards.
            // Repeated relics (rest site) are always identified through their tagged rewards, so
            // they must not claim rewards generated later in the same room.
            if (!DirectRewardRelics.IsRepeated(relicId) &&
                ReviewRuntime.Plan?.FindRelic(relicId) is { } record)
                RewardOverrides.BeginRelicReward(record, relicId);
        }
        if (DirectRewardRelics.OffersRewardSet(relicId))
            RunRecorder.BeginRelicReward(relicId);

        // Also record relics obtained during review runs.
        if (RunRecorder.Recording)
            RunRecorder.RelicReward(relic, run, player);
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
