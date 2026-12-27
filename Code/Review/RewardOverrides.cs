using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Merchant;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.Hooks;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Rewards;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Saves.Runs;
using SeedReview.Models;

namespace SeedReview.Review;

internal static class RewardOverrides
{
    private static readonly FieldInfo CardListField =
        AccessTools.Field(typeof(CardReward), "_cards") ?? throw new MissingFieldException("CardReward._cards");

    private static readonly PropertyInfo CardOptionsProperty =
        AccessTools.Property(typeof(CardReward), "Options") ?? throw new MissingMemberException("CardReward.Options");

    private static readonly PropertyInfo? OptionCountProperty =
        AccessTools.Property(typeof(CardReward), "OptionCount");

    private static readonly PropertyInfo PotionProperty =
        AccessTools.Property(typeof(PotionReward), "Potion") ?? throw new MissingMemberException("PotionReward.Potion");

    private static readonly FieldInfo RelicField =
        AccessTools.Field(typeof(RelicReward), "_relic") ?? throw new MissingFieldException("RelicReward._relic");

    private static readonly FieldInfo SpecialCardField =
        AccessTools.Field(typeof(SpecialCardReward), "_card") ?? throw new MissingFieldException("SpecialCardReward._card");

    private static readonly PropertyInfo MerchantCardResultProperty =
        AccessTools.Property(typeof(MerchantCardEntry), "CreationResult")!;

    private static readonly PropertyInfo MerchantPotionModelProperty =
        AccessTools.Property(typeof(MerchantPotionEntry), "Model")!;

    private static readonly MethodInfo MerchantRelicSetModelMethod =
        AccessTools.Method(typeof(MerchantRelicEntry), "SetModel", [typeof(RelicModel)]) ??
        throw new MissingMethodException("MerchantRelicEntry.SetModel");

    private static readonly ConditionalWeakTable<PotionReward, string> PotionKeys = new();

    private static RelicRewardRecord? _activeRelicRecord;
    private static string? _activeRelicId;

    internal static IReadOnlyList<CardCreationResult> CardsOf(CardReward reward) =>
        (List<CardCreationResult>)CardListField.GetValue(reward)!;

    internal static CardModel? CardOf(SpecialCardReward reward) =>
        SpecialCardField.GetValue(reward) as CardModel;

    /// <summary>
    /// Identifies rewards supplied by the parent event rather than the combat's normal reward set.
    /// Extra rewards passed into CombatRoom are checked by identity. Events that resume after combat
    /// (Battleworn Dummy) are identified from the two-room map-point history instead.
    /// </summary>
    internal static bool IsEventExtraReward(Reward reward)
    {
        if (reward.Player?.RunState is not RunState run)
            return false;
        if (run.CurrentRoom is CombatRoom { ParentEventId: not null } combat)
            return combat.ExtraRewards.Values.Any(rewards => rewards.Contains(reward));
        if (run.CurrentRoom is not EventRoom)
            return false;
        var rooms = run.CurrentMapPointHistoryEntry?.Rooms;
        return rooms is { Count: > 1 } && rooms[^1].RoomType is RoomType.Monster or RoomType.Elite or RoomType.Boss;
    }

    internal static PotionModel? PotionOf(PotionReward reward) =>
        (PotionModel?)PotionProperty.GetValue(reward);

    internal static void BeginRelicReward(RelicRewardRecord? record, string relicId)
    {
        _activeRelicRecord = record;
        _activeRelicId = relicId;
    }

    /// <summary>
    /// Id of the relic whose rewards are currently being generated (set while a direct-reward
    /// relic is obtained). Used to tag the reward instances with their source.
    /// </summary>
    internal static string? ActiveRelicId => _activeRelicId;

    /// <summary>
    /// Reward record that owns this reward instance. Only rewards tagged with their source relic
    /// are replayed by identity in random mode: a room reward generated after a relic was obtained
    /// must keep following the random streams.
    /// </summary>
    private static RelicRewardRecord? RelicRecordFor(ReviewPlan plan, Reward reward) =>
        RelicRewardSource.SourceOf(reward) is { } tagged ? plan.FindRelic(tagged) : null;

    internal static void ClearRelicReward()
    {
        _activeRelicRecord = null;
        _activeRelicId = null;
    }

    private static RngNode? AssignedRngNode(ReviewPlan plan, RunState run, CombatRoom room)
    {
        var category = ReviewRuntime.CategoryForRoom(room, run.CurrentMapPoint?.PointType);
        var sequence = plan.RngSequence(category);
        var roomKey = ReviewRuntime.RoomKey(run, room);
        if (sequence?.Assignments.FirstOrDefault(a => a.Key == roomKey) is not { } assignment ||
            assignment.Index < 0 || assignment.Index >= sequence.Entries.Count)
            return null;
        return sequence.Entries[assignment.Index];
    }

    private static int AssignedRngIndex(ReviewPlan plan, RunState run, CombatRoom room)
    {
        var category = ReviewRuntime.CategoryForRoom(room, run.CurrentMapPoint?.PointType);
        var sequence = plan.RngSequence(category);
        var roomKey = ReviewRuntime.RoomKey(run, room);
        return sequence?.Assignments.FirstOrDefault(a => a.Key == roomKey)?.Index ?? -1;
    }

    private static bool ShouldApplyRegularCombatRewards(ReviewPlan plan, RunState run, CombatRoom room)
    {
        if (!room.Encounter.ShouldGiveRewards)
            return false;
        if (plan.Mode == ReviewMode.VanillaRewards)
            return true;
        if (plan.Mode != ReviewMode.DetailedRandom)
            return false;
        return room.ParentEventId != null || AssignedRngNode(plan, run, room)?.IsOptionalEventCombat == true;
    }

    private static EventRewardRecord? ResolveEventExtraRecord(ReviewPlan plan, RunState run, Player player)
    {
        string? eventId = run.CurrentRoom switch
        {
            CombatRoom { ParentEventId: not null } combat => combat.ParentEventId.ToString(),
            EventRoom eventRoom => eventRoom.ModelId.ToString(),
            _ => null
        };
        if (eventId == null)
            return null;
        var choices = run.CurrentMapPointHistoryEntry?.GetEntry(player.NetId).EventChoices;
        var optionKey = choices is { Count: > 0 } ? choices[^1].Title?.LocEntryKey : null;
        if (string.IsNullOrWhiteSpace(optionKey))
            return null;
        // Different event options may lead to different encounters and extra rewards. Never fall
        // back to another option's record, and never invent a combat the recorded run did not enter.
        return plan.Events.FirstOrDefault(e => e.EventId == eventId && e.OptionKey == optionKey &&
            e.HasOptionalCombat);
    }

    internal static void ApplyCardReward(CardReward reward)
    {
        var plan = ReviewRuntime.Plan;
        if (plan == null)
            return;

        var player = reward.Player;
        if (player?.RunState is not RunState run)
            return;

        // Vanilla mode replays every recorded reward table. The random mode leaves room rewards to
        // the restored random streams, but relic rewards are still replayed by identity: they can
        // trigger at a different point than in the recorded run, and the record has their exact
        // contents.
        var relicRecord = RelicRecordFor(plan, reward);
        var group = relicRecord != null
            ? relicRecord.TakeCardGroup()
            : ResolveCardGroup(plan, run, player, reward);
        if (group == null || (group.Cards.Count == 0 && group.AddedCards.Count == 0))
            return;

        var cards = (List<CardCreationResult>)CardListField.GetValue(reward)!;
        var vanillaCards = cards.ToList();
        var original = string.Join(",", vanillaCards.Select(c => c.Card.Id.Entry));
        var optionCount = OptionCountOf(reward);

        // Vanilla already applied the *current* player's relic hooks while populating this reward.
        // Its extra options therefore describe which relic effects exist in this review run.
        var vanillaExtraCount = Math.Max(0, vanillaCards.Count - optionCount);

        var recordedBase = group.Cards.ToList();
        var recordedAdded = group.AddedCards.ToList();
        var reconcile = true;

        if (recordedAdded.Count == 0 && recordedBase.Count > optionCount)
        {
            // Plans written before AddedCards existed kept relic-added options inside Cards.
            // Only trim a single extra for combat rooms, where the base count is always known.
            if (run.CurrentRoom is CombatRoom && optionCount == 3 && recordedBase.Count == optionCount + 1)
            {
                recordedAdded.Add(recordedBase[^1]);
                recordedBase.RemoveAt(recordedBase.Count - 1);
            }
            else
            {
                // Unknown source layout: never guess, keep the recorded offer untouched.
                reconcile = false;
            }
        }

        var results = new List<CardCreationResult>();
        if (reconcile)
        {
            AddCards(results, recordedBase, player);
            var keepAdded = Math.Min(vanillaExtraCount, recordedAdded.Count);
            AddCards(results, recordedAdded.Take(keepAdded).ToList(), player);
            for (var i = keepAdded; i < vanillaExtraCount; i++)
            {
                var index = optionCount + i;
                if (index < vanillaCards.Count)
                    results.Add(vanillaCards[index]);
            }
        }
        else
        {
            AddCards(results, group.Cards, player);
        }

        if (results.Count == 0)
            return;

        cards.Clear();
        cards.AddRange(results);

        if (cards.Count <= optionCount)
            ApplyCurrentRelicCardModifiers(reward, run, player, cards);

        var replacement = string.Join(",", cards.Select(c => c.Card.Id.Entry));
        var details = new Dictionary<string, string>
        {
            ["category"] = ReviewRuntime.CategoryForRoom(run.CurrentRoom, run.CurrentMapPoint?.PointType),
            ["room_key"] = ReviewRuntime.RoomKey(run, run.CurrentRoom),
            ["option_count"] = optionCount.ToString(),
            ["vanilla_offer"] = original,
            ["vanilla_extra"] = vanillaExtraCount.ToString(),
            ["recorded_base"] = string.Join(",", recordedBase.Select(c => c.Id)),
            ["recorded_added"] = string.Join(",", recordedAdded.Select(c => c.Id)),
            ["kept_recorded_added"] = reconcile
                ? Math.Min(vanillaExtraCount, recordedAdded.Count).ToString()
                : "0",
            ["trimmed_added"] = reconcile
                ? Math.Max(0, recordedAdded.Count - vanillaExtraCount).ToString()
                : "0",
            ["relics"] = string.Join(",", player.Relics.Select(r => r.Id.Entry))
        };
        ReviewLog.Override(run, "card_reward", original, replacement,
            "战斗/事件卡牌奖励覆写（已按当前遗物状态去除/补入遗物附加选项）", details);

        if (details["trimmed_added"] != "0" || details["recorded_added"].Length > 0)
        {
            Log.Info($"SeedReview: card reward override base={details["recorded_base"]} " +
                     $"added={details["recorded_added"]} keptAdded={details["kept_recorded_added"]} " +
                     $"vanillaExtra={vanillaExtraCount} final=[{replacement}]");
        }

        ReviewRuntime.Persist(run);
    }

    private static void ApplyCurrentRelicCardModifiers(CardReward reward, RunState run, Player player,
        List<CardCreationResult> cards)
    {
        var options = (CardCreationOptions)CardOptionsProperty.GetValue(reward)!;
        try
        {
            if (Hook.TryModifyCardRewardOptions(run, player, cards, options, out var modifiers))
                TaskHelper.RunSafely(Hook.AfterModifyingCardRewardOptions(run, modifiers));
        }
        catch (Exception error)
        {
            Log.Warn($"SeedReview: relic card modification failed: {error.Message}");
        }
    }

    internal static int OptionCountOf(CardReward reward)
    {
        try
        {
            if (OptionCountProperty?.GetValue(reward) is int count && count > 0)
                return count;
        }
        catch (Exception error)
        {
            Log.Warn($"SeedReview: could not read CardReward.OptionCount: {error.Message}");
        }
        return 3;
    }

    private static void AddCards(List<CardCreationResult> target, IEnumerable<CardRef> cardRefs, Player player)
    {
        foreach (var cardRef in cardRefs)
        {
            try
            {
                target.Add(new CardCreationResult(cardRef.Create(player)));
            }
            catch (Exception error)
            {
                Log.Warn($"SeedReview: could not recreate card {cardRef.Id}: {error.Message}");
            }
        }
    }

    internal static void ApplyPotionReward(PotionReward reward)
    {
        var plan = ReviewRuntime.Plan;
        if (plan == null)
            return;

        var player = reward.Player;
        if (player?.RunState is not RunState run)
            return;

        var relicRecord = RelicRecordFor(plan, reward);
        var slot = relicRecord != null
            ? relicRecord.TakePotion()
            : ResolvePotionSlot(plan, run, player, reward);
        if (slot == null || string.IsNullOrWhiteSpace(slot.PotionId))
            return;

        try
        {
            var potion = PotionModel.FromSerializable(new SerializablePotion
            {
                Id = ModelId.Deserialize(slot.PotionId)
            });
            PotionProperty.GetSetMethod(true)!.Invoke(reward, [potion]);
            ReviewLog.Override(run, "potion_reward", null, slot.PotionId, "药水奖励覆写");
            ReviewRuntime.Persist(run);
        }
        catch (Exception error)
        {
            Log.Warn($"SeedReview: could not set potion reward {slot.PotionId}: {error.Message}");
        }
    }

    /// <summary>
    /// Called from <c>RewardsSet.WithRewardsFromRoom</c> after vanilla roll generation.
    /// Adds or removes the potion reward without altering the already-advanced random state.
    /// </summary>
    internal static void ApplyPotionPresence(RewardsSet set)
    {
        var plan = ReviewRuntime.Plan;
        if (plan == null)
            return;

        if (set.Room is not CombatRoom room || set.Player?.RunState is not RunState run ||
            !ShouldApplyRegularCombatRewards(plan, run, room))
            return;
        var player = set.Player;

        var category = ReviewRuntime.CategoryForRoom(room, run.CurrentMapPoint?.PointType);
        var sequence = plan.PotionSequence(category);
        if (sequence == null)
            return;

        var roomKey = ReviewRuntime.RoomKey(run, room);
        var ordinal = ReviewRuntime.NextOrdinal(sequence.Assignments, roomKey);
        var key = ReviewRuntime.AssignKey(roomKey, "potion", ordinal);
        var mappedIndex = plan.Mode == ReviewMode.DetailedRandom
            ? AssignedRngNode(plan, run, room)?.PotionSequenceIndex ?? -1
            : -1;
        if (plan.Mode == ReviewMode.DetailedRandom && mappedIndex < 0)
            mappedIndex = AssignedRngIndex(plan, run, room);
        if (mappedIndex >= 0)
            mappedIndex += ordinal;
        var slot = plan.Mode == ReviewMode.DetailedRandom
            ? sequence.TakeAt(key, mappedIndex, ReviewRuntime.HasWhiteBeastStatue(player))
            : sequence.Take(key, ReviewRuntime.HasWhiteBeastStatue(player));
        if (slot == null)
            return;
        ReviewRuntime.Persist(run);

        var existing = set.Rewards.OfType<PotionReward>().Where(r => !IsEventExtraReward(r)).ToList();
        if (string.IsNullOrWhiteSpace(slot.PotionId))
        {
            if (existing.Count == 0)
                return;
            foreach (var potionReward in existing)
                set.Rewards.Remove(potionReward);
            ReviewLog.Override(run, "potion_presence", "potion", "none", "药水序列为未掉落");
            return;
        }

        if (existing.Count > 0)
        {
            foreach (var potionReward in existing)
                PotionKeys.AddOrUpdate(potionReward, key);
            return;
        }

        try
        {
            var potion = PotionModel.FromSerializable(new SerializablePotion
            {
                Id = ModelId.Deserialize(slot.PotionId)
            });
            var reward = new PotionReward(potion, player);
            PotionKeys.AddOrUpdate(reward, key);
            set.Rewards.Add(reward);
            ReviewLog.Override(run, "potion_presence", "none", slot.PotionId, "补入药水奖励");
        }
        catch (Exception error)
        {
            Log.Warn($"SeedReview: could not add potion reward {slot.PotionId}: {error.Message}");
        }
    }

    internal static void ApplyRelicReward(RelicReward reward)
    {
        var plan = ReviewRuntime.Plan;
        if (plan == null)
            return;

        var player = reward.Player;
        if (player?.RunState is not RunState run)
            return;

        if (IsEventExtraReward(reward))
        {
            var expected = ResolveEventExtraRecord(plan, run, player)?.TakeRelic();
            if (expected == null)
                return;
            var current = RelicField.GetValue(reward) as RelicModel;
            var currentId = current?.Id.ToString();
            if (currentId == expected)
            {
                ReviewRuntime.Persist(run);
                return;
            }
            try
            {
                var replacement = ModelDb.GetById<RelicModel>(ModelId.Deserialize(expected)).ToMutable();
                RelicField.SetValue(reward, replacement);
                ReviewLog.Override(run, "event_extra_relic", currentId, expected,
                    "可选事件战斗的额外遗物按事件与选项覆写");
                ReviewRuntime.Persist(run);
            }
            catch (Exception error)
            {
                Log.Warn($"SeedReview: could not override event extra relic {expected}: {error.Message}");
            }
            return;
        }

        if (plan.Mode != ReviewMode.VanillaRewards)
            return;
        var currentRelic = RelicField.GetValue(reward) as RelicModel;
        var currentRelicId = currentRelic?.Id.ToString();
        if (currentRelicId == null)
            return;

        if (run.CurrentRoom is EventRoom eventRoom)
        {
            var optionKey = eventRoom.LocalMutableEvent?.CurrentOptions
                .LastOrDefault(o => o.WasChosen)?.Title?.LocEntryKey;
            var eventRecord = plan.FindEvent(eventRoom.ModelId.ToString(), optionKey);
            if (eventRecord?.Relics.Contains(currentRelicId) == true)
                return;
        }

        var record = plan.FindRelic(currentRelicId);
        if (record != null)
            BeginRelicReward(record, currentRelicId);
    }

    internal static void ApplySpecialCardReward(SpecialCardReward reward)
    {
        var plan = ReviewRuntime.Plan;
        if (plan == null || reward.Player?.RunState is not RunState run || !IsEventExtraReward(reward))
            return;
        var group = ResolveEventExtraRecord(plan, run, reward.Player)?.TakeCardGroup();
        var cardRef = group?.Cards.FirstOrDefault();
        if (cardRef == null)
            return;
        try
        {
            var current = CardOf(reward)?.Id.ToString();
            if (current == cardRef.Id)
            {
                ReviewRuntime.Persist(run);
                return;
            }
            SpecialCardField.SetValue(reward, cardRef.Create(reward.Player));
            ReviewLog.Override(run, "event_extra_special_card", current, cardRef.Id,
                "可选事件战斗的额外特殊卡牌按事件与选项覆写");
            ReviewRuntime.Persist(run);
        }
        catch (Exception error)
        {
            Log.Warn($"SeedReview: could not override event extra special card {cardRef.Id}: {error.Message}");
        }
    }

    internal static void ApplyMerchant(MerchantInventory inventory)
    {
        var plan = ReviewRuntime.Plan;
        if (plan == null || plan.Mode != ReviewMode.VanillaRewards)
            return;

        var player = inventory.Player;
        if (player?.RunState is not RunState run)
            return;

        // FakeMerchant events also build a MerchantInventory. Only real shop rooms consume the
        // recorded shop sequence.
        if (run.CurrentRoom is not MerchantRoom)
            return;

        var roomKey = ReviewRuntime.RoomKey(run, run.CurrentRoom);
        // Recorded shop stock is consumed in visit order, not by floor, because the review route
        // may differ from the recorded route. Skip entries still occupy a slot.
        if (plan.Merchants.Count > 0)
        {
            var merchant = plan.TakeMerchant(roomKey);
            if (merchant != null && !merchant.Skip)
                ApplyMerchantStock(inventory, merchant, player);
            else if (merchant is { Skip: true })
                Log.Info($"SeedReview: merchant override skipped act={merchant.Act} floor={merchant.Floor}.");
            ReviewRuntime.Persist(run);
            return;
        }

        // Backward compatibility for plans written before merchant stock was stored.
        var cardSequence = plan.CardSequence("Shop");
        if (cardSequence != null && cardSequence.Entries.Count > 0)
        {
            var targets = inventory.ColorlessCardEntries.Concat(inventory.CharacterCardEntries).ToList();
            var targetIndex = 0;
            for (var i = 0; targetIndex < targets.Count; i++)
            {
                var key = ReviewRuntime.AssignKey(roomKey, "shop_card", i);
                var group = cardSequence.Take(key);
                if (group == null)
                    break;
                var card = group.Cards.FirstOrDefault();
                if (card == null)
                    continue;
                ApplyMerchantCard(targets[targetIndex++], card, player);
            }
        }

        var potionSequence = plan.PotionSequence("Shop");
        if (potionSequence != null && potionSequence.Entries.Count > 0)
        {
            for (var i = 0; i < inventory.PotionEntries.Count; i++)
            {
                var key = ReviewRuntime.AssignKey(roomKey, "shop_potion", i);
                var slot = potionSequence.Take(key, skipEmpty: false);
                if (slot == null || string.IsNullOrWhiteSpace(slot.PotionId))
                    break;
                ApplyMerchantPotion(inventory.PotionEntries[i], slot.PotionId, player);
            }
        }

        ReviewRuntime.Persist(run);
    }

    private static RewardGroup? ResolveCardGroup(ReviewPlan plan, RunState run, Player player,
        CardReward reward)
    {
        if (IsEventExtraReward(reward))
            return ResolveEventExtraRecord(plan, run, player)?.TakeCardGroup();

        if (run.CurrentRoom is EventRoom eventRoom)
        {
            if (plan.Mode != ReviewMode.VanillaRewards)
                return null;
            // The Crystal Sphere divination minigame is intentionally never rewritten.
            if (eventRoom.ModelId.Entry == "CRYSTAL_SPHERE")
                return null;
            var optionKey = eventRoom.LocalMutableEvent?.CurrentOptions
                .LastOrDefault(o => o.WasChosen)?.Title?.LocEntryKey;
            var record = plan.FindEvent(eventRoom.ModelId.ToString(), optionKey);
            if (record?.TakeCardGroup() is { } eventGroup)
                return eventGroup;
        }

        if (_activeRelicRecord?.TakeCardGroup() is { } relicGroup)
            return relicGroup;

        if (run.CurrentRoom is not CombatRoom room ||
            (plan.Mode == ReviewMode.DetailedRandom && !ShouldApplyRegularCombatRewards(plan, run, room)))
            return null;

        var category = ReviewRuntime.CategoryForRoom(room, run.CurrentMapPoint?.PointType);
        var sequence = plan.CardSequence(category);
        if (sequence == null)
            return null;

        var roomKey = ReviewRuntime.RoomKey(run, room);
        var ordinal = ReviewRuntime.NextOrdinal(sequence.Assignments, roomKey);
        var key = ReviewRuntime.AssignKey(roomKey, "card", ordinal);
        if (plan.Mode != ReviewMode.DetailedRandom)
            return sequence.Take(key);
        var mappedIndex = AssignedRngNode(plan, run, room)?.CardSequenceIndex ?? -1;
        if (mappedIndex < 0)
            mappedIndex = AssignedRngIndex(plan, run, room);
        return sequence.TakeAt(key, mappedIndex < 0 ? mappedIndex : mappedIndex + ordinal);
    }

    private static PotionSlot? ResolvePotionSlot(ReviewPlan plan, RunState run, Player player, PotionReward reward)
    {
        if (IsEventExtraReward(reward))
            return ResolveEventExtraRecord(plan, run, player)?.TakePotion();

        if (run.CurrentRoom is EventRoom eventRoom)
        {
            if (plan.Mode != ReviewMode.VanillaRewards || eventRoom.ModelId.Entry == "CRYSTAL_SPHERE")
                return null;
            var optionKey = eventRoom.LocalMutableEvent?.CurrentOptions
                .LastOrDefault(o => o.WasChosen)?.Title?.LocEntryKey;
            var record = plan.FindEvent(eventRoom.ModelId.ToString(), optionKey);
            if (record?.TakePotion() is { } eventPotion)
                return eventPotion;
        }

        if (_activeRelicRecord?.TakePotion() is { } relicPotion)
            return relicPotion;

        if (run.CurrentRoom is not CombatRoom room ||
            (plan.Mode == ReviewMode.DetailedRandom && !ShouldApplyRegularCombatRewards(plan, run, room)))
            return null;

        var category = ReviewRuntime.CategoryForRoom(room, run.CurrentMapPoint?.PointType);
        var sequence = plan.PotionSequence(category);
        if (sequence == null)
            return null;

        var roomKey = ReviewRuntime.RoomKey(run, room);
        var key = PotionKeys.TryGetValue(reward, out var assigned)
            ? assigned
            : ReviewRuntime.AssignKey(roomKey, "potion", 0);
        if (plan.Mode != ReviewMode.DetailedRandom)
            return sequence.Take(key, ReviewRuntime.HasWhiteBeastStatue(player));
        var mappedIndex = AssignedRngNode(plan, run, room)?.PotionSequenceIndex ?? -1;
        if (mappedIndex < 0)
            mappedIndex = AssignedRngIndex(plan, run, room);
        return sequence.TakeAt(key, mappedIndex, ReviewRuntime.HasWhiteBeastStatue(player));
    }

    private static void ApplyMerchantStock(MerchantInventory inventory, MerchantRewardRecord merchant,
        Player player)
    {
        var cards = inventory.CharacterCardEntries
            .Concat(inventory.ColorlessCardEntries)
            .ToList();
        var cardCount = Math.Min(cards.Count, merchant.Cards.Count);
        for (var i = 0; i < cardCount; i++)
        {
            if (string.IsNullOrWhiteSpace(merchant.Cards[i].Id))
                continue;
            ApplyMerchantCard(cards[i], merchant.Cards[i], player);
        }

        var potionCount = Math.Min(inventory.PotionEntries.Count, merchant.Potions.Count);
        for (var i = 0; i < potionCount; i++)
        {
            var potionId = merchant.Potions[i];
            if (string.IsNullOrWhiteSpace(potionId))
                continue;
            ApplyMerchantPotion(inventory.PotionEntries[i], potionId, player);
        }

        var relicCount = Math.Min(inventory.RelicEntries.Count, merchant.Relics.Count);
        for (var i = 0; i < relicCount; i++)
        {
            var relicId = merchant.Relics[i];
            if (string.IsNullOrWhiteSpace(relicId))
                continue;
            ApplyMerchantRelic(inventory.RelicEntries[i], relicId, player);
        }

        Log.Info($"SeedReview: merchant stock override act={merchant.Act} floor={merchant.Floor} " +
                 $"cards={cardCount}/{merchant.Cards.Count} potions={potionCount}/{merchant.Potions.Count} " +
                 $"relics={relicCount}/{merchant.Relics.Count}");
    }

    internal static void ApplyMerchantRestock(MerchantEntry entry, string kind)
    {
        var plan = ReviewRuntime.Plan;
        if (plan == null || plan.Mode != ReviewMode.VanillaRewards)
            return;
        var player = entry.Player;
        if (player?.RunState is not RunState run || entry.Id is not uint entryId)
            return;

        var roomKey = ReviewRuntime.RoomKey(run, run.CurrentRoom);
        var merchant = plan.SelectedMerchant(roomKey);
        if (merchant == null || merchant.Skip)
            return;

        var prefix = $"{roomKey}:restock:{kind}:{entryId}";
        var ordinal = plan.MerchantRestockAssignments.Count(a =>
            a.Key.StartsWith(prefix + ":", StringComparison.Ordinal));
        var record = merchant.Restocks.FirstOrDefault(r =>
            r.Kind == kind && r.EntryId == entryId && r.Ordinal == ordinal);
        if (record == null)
            return;

        plan.MerchantRestockAssignments.Add(new SequenceAssignment
        {
            Key = $"{prefix}:{ordinal}",
            Index = ordinal
        });

        switch (kind)
        {
            case "card" when record.Card != null:
                ApplyMerchantCard((MerchantCardEntry)entry, record.Card, player, "shop_restock_card");
                break;
            case "potion" when !string.IsNullOrWhiteSpace(record.PotionId):
                ApplyMerchantPotion((MerchantPotionEntry)entry, record.PotionId, player, "shop_restock_potion");
                break;
            case "relic" when !string.IsNullOrWhiteSpace(record.RelicId):
                ApplyMerchantRelic((MerchantRelicEntry)entry, record.RelicId, player, "shop_restock_relic");
                break;
        }

        ReviewRuntime.Persist(run);
    }

    private static void ApplyMerchantCard(MerchantCardEntry entry, CardRef cardRef, Player player,
        string logKind = "shop_card")
    {
        var original = entry.CreationResult?.Card.Id.Entry;
        try
        {
            var card = cardRef.Create(player);
            var snapshot = player.PlayerRng.Shops.ToSerializable();
            MerchantCardResultProperty.GetSetMethod(true)!.Invoke(entry, [new CardCreationResult(card)]);
            entry.CalcCost();
            player.PlayerRng.Shops.LoadFromSerializable(snapshot);
            ReviewLog.Override((RunState)player.RunState, logKind, original, cardRef.Id, "商店卡牌覆写");
        }
        catch (Exception error)
        {
            Log.Warn($"SeedReview: could not override merchant card {cardRef.Id}: {error.Message}");
        }
    }

    private static void ApplyMerchantPotion(MerchantPotionEntry entry, string potionId, Player player,
        string logKind = "shop_potion")
    {
        try
        {
            var potion = PotionModel.FromSerializable(new SerializablePotion
            {
                Id = ModelId.Deserialize(potionId)
            });
            var snapshot = player.PlayerRng.Shops.ToSerializable();
            MerchantPotionModelProperty.GetSetMethod(true)!.Invoke(entry, [potion]);
            entry.CalcCost();
            player.PlayerRng.Shops.LoadFromSerializable(snapshot);
            ReviewLog.Override((RunState)player.RunState, logKind, null, potionId, "商店药水覆写");
        }
        catch (Exception error)
        {
            Log.Warn($"SeedReview: could not override merchant potion {potionId}: {error.Message}");
        }
    }

    private static void ApplyMerchantRelic(MerchantRelicEntry entry, string relicId, Player player,
        string logKind = "shop_relic")
    {
        var original = entry.Model?.Id.ToString();
        try
        {
            var canonical = ModelDb.GetByIdOrNull<RelicModel>(ModelId.Deserialize(relicId));
            if (canonical == null)
                return;
            var snapshot = player.PlayerRng.Shops.ToSerializable();
            MerchantRelicSetModelMethod.Invoke(entry, [canonical.ToMutable()]);
            player.PlayerRng.Shops.LoadFromSerializable(snapshot);
            ReviewLog.Override((RunState)player.RunState, logKind, original, relicId, "商店遗物覆写");
        }
        catch (Exception error)
        {
            Log.Warn($"SeedReview: could not override merchant relic {relicId}: {error.Message}");
        }
    }
}
