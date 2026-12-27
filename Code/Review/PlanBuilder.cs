using System.Text.Json;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Map;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.CardPools;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Runs.History;
using MegaCrit.Sts2.Core.Saves;
using MegaCrit.Sts2.Core.Saves.Runs;
using SeedReview.Models;

namespace SeedReview.Review;

internal static class PlanBuilder
{
    public static readonly string[] Categories = ["Monster", "Elite", "Boss", "Shop", "Treasure"];

    /// <summary>
    /// Review mode a detailed record defaults to. A record that is itself a replay keeps the
    /// recorded mode; every other record can be replayed by restoring its RNG snapshots.
    /// </summary>
    public static ReviewMode DefaultMode(DetailedRunRecord record) =>
        record.IsReview && record.ReviewMode is { } recordedMode
            ? recordedMode
            : ReviewMode.DetailedRandom;

    /// <summary>
    /// True when the relic is recorded as a "direct reward" relic. Used by the recorder to
    /// attribute rewards handed out while the relic is being obtained.
    /// </summary>
    public static bool IsDirectRewardRelic(string relicId) => DirectRewardRelics.IsDirectReward(relicId);

    public static ReviewPlan FromHistory(RunHistory history, DetailedRunRecord? details,
        ReviewMode? modeOverride = null)
    {
        var player = history.Players.FirstOrDefault();
        var plan = new ReviewPlan
        {
            Mode = modeOverride ?? (details != null
                ? DefaultMode(details)
                : ReviewMode.VanillaRewards),
            SourceId = details?.Id ?? $"history:{history.StartTime}",
            Seed = history.Seed,
            Character = player?.Character.ToString() ?? "",
            Ascension = history.Ascension,
            GameMode = (int)history.GameMode,
            IsCustom = history.IsCustomGame,
            StartTime = history.StartTime,
            BuildId = string.IsNullOrWhiteSpace(details?.BuildId) ? history.BuildId : details!.BuildId,
            ModVersion = details?.ModVersion ?? "",
            Acts = history.Acts.Select(a => a.ToString()).ToList(),
            ModifierJson = history.Modifiers.Select(SerializeModifier).ToList()
        };

        foreach (var category in Categories)
        {
            plan.CardSequences.Add(new CardSequence { Key = category });
            plan.PotionSequences.Add(new PotionSequence { Key = category });
            plan.RngSequences.Add(new RngNodeSequence { Key = category });
        }

        if (details != null)
        {
            foreach (var node in details.Nodes)
            {
                var category = CategoryOf(node.MapPointType, node.RoomType);
                if (category == null || RegularRewardsCancelled(details, node))
                    continue;
                plan.RngSequence(category)!.Entries.Add(new RngNode
                {
                    Act = node.Act,
                    Floor = node.Floor,
                    MapPointType = node.MapPointType,
                    RoomType = node.RoomType,
                    ModelId = node.ModelId,
                    IsOptionalEventCombat = IsOptionalEventCombat(details, node),
                    OptionalEventOptionKey = node.OptionalEventOptionKey,
                    Snapshot = node.Snapshot
                });
            }

            PopulateRecordedRewards(plan, details);
            PopulateRelicTriggers(plan, details);
            PopulateUnknownRooms(plan, details);
            SetSequenceEnd(plan, details);
            plan.EventRngNodes = details.EventRngNodes.Select(CloneNode).ToList();
            plan.RelicRngNodes = details.RelicRngNodes.Select(CloneNode).ToList();
            return plan;
        }

        var historyPlayer = player;
        if (historyPlayer == null)
            return plan;

        var globalFloor = 0;
        // Vanilla history does not record a relic timeline, so rebuild it from picked relic
        // choices and shop purchases. Shops entered after The Courier or Orrery are not safe to
        // override: their history entries mix restocks / extra card rewards with the shop stock.
        var heldRelics = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var act = 0; act < history.MapPointHistory.Count; act++)
        {
            foreach (var point in history.MapPointHistory[act])
            {
                globalFloor++;
                var stats = point.PlayerStats.FirstOrDefault(p => p.PlayerId == historyPlayer.Id) ??
                            point.PlayerStats.FirstOrDefault();
                if (stats == null)
                    continue;

                var roomType = point.Rooms.LastOrDefault()?.RoomType ?? RoomType.Unassigned;
                var category = CategoryOf(point.MapPointType, roomType);
                if (category == null)
                {
                    RememberRelics(heldRelics, stats);
                    continue;
                }

                var modelId = point.Rooms.LastOrDefault()?.ModelId?.ToString();

                if (category == "Shop")
                {
                    var acquired = stats.BoughtRelics
                        .Select(r => r.ToString())
                        .Concat(stats.RelicChoices.Where(c => c.wasPicked).Select(c => c.choice.ToString()));
                    var unsafeShop = heldRelics.Contains("THE_COURIER") ||
                                     heldRelics.Contains("ORRERY") ||
                                     acquired.Any(IsShopSensitiveRelic);
                    plan.Merchants.Add(BuildHistoryMerchant(stats, act + 1, globalFloor,
                        point.MapPointType.ToString(), roomType.ToString(), unsafeShop));
                }
                else if (category != "Treasure")
                {
                    var cardSequence = plan.CardSequence(category)!;
                    // Vanilla combat card rewards always roll three options. Anything beyond
                    // that was appended by a relic hook (for example Lasting Candy).
                    cardSequence.Entries.AddRange(ExtractCardGroups(stats, CombatOptionCount));

                    var potionSequence = plan.PotionSequence(category)!;
                    var potionChoices = stats.PotionChoices;
                    if (potionChoices.Count == 0)
                    {
                        potionSequence.Entries.Add(new PotionSlot());
                    }
                    else
                    {
                        potionSequence.Entries.AddRange(potionChoices.Select(choice => new PotionSlot
                        {
                            PotionId = choice.choice == ModelId.none ? null : choice.choice.ToString()
                        }));
                    }
                }

                if (point.MapPointType == MapPointType.Ancient || roomType == RoomType.Event)
                {
                    AddEventRecords(plan, point, stats, modelId);
                }

                AddRelicRecords(plan, stats);
                RememberRelics(heldRelics, stats);
            }
        }

        return plan;
    }

    public static ReviewPlan FromDetailedRecord(DetailedRunRecord record, RunHistory? history = null,
        ReviewMode? modeOverride = null)
    {
        if (history != null)
            return FromHistory(history, record, modeOverride);

        var plan = new ReviewPlan
        {
            Mode = modeOverride ?? DefaultMode(record),
            SourceId = record.Id,
            Seed = record.Seed,
            Character = record.Character,
            Ascension = record.Ascension,
            GameMode = record.GameMode,
            IsCustom = record.IsCustom,
            StartTime = record.StartTime,
            BuildId = record.BuildId,
            ModVersion = record.ModVersion,
            Acts = record.Acts.ToList(),
            ModifierJson = record.ModifierJson.ToList(),
            EventRngNodes = record.EventRngNodes.Select(CloneNode).ToList(),
            RelicRngNodes = record.RelicRngNodes.Select(CloneNode).ToList()
        };

        foreach (var category in Categories)
        {
            plan.CardSequences.Add(new CardSequence { Key = category });
            plan.PotionSequences.Add(new PotionSequence { Key = category });
            plan.RngSequences.Add(new RngNodeSequence { Key = category });
        }

        foreach (var node in record.Nodes)
        {
            var category = CategoryOf(node.MapPointType, node.RoomType);
            if (category == null || RegularRewardsCancelled(record, node))
                continue;
            plan.RngSequence(category)!.Entries.Add(new RngNode
            {
                Act = node.Act,
                Floor = node.Floor,
                MapPointType = node.MapPointType,
                RoomType = node.RoomType,
                ModelId = node.ModelId,
                IsOptionalEventCombat = IsOptionalEventCombat(record, node),
                OptionalEventOptionKey = node.OptionalEventOptionKey,
                Snapshot = node.Snapshot
            });
        }

        PopulateRecordedRewards(plan, record);
        PopulateRelicTriggers(plan, record);
        PopulateUnknownRooms(plan, record);
        SetSequenceEnd(plan, record);
        return plan;
    }

    /// <summary>
    /// Adds rewards that were granted directly by relics. Relics that trigger repeatedly keep one
    /// entry per trigger, in trigger order, so the replay consumes them one by one. Recorded
    /// trigger data replaces the history-derived table for the same relic, because history mixes
    /// the relic's offer with the rest of that node's choices.
    /// </summary>
    private static void PopulateRelicTriggers(ReviewPlan plan, DetailedRunRecord record)
    {
        var triggers = record.Nodes
            .SelectMany(node => node.RelicTriggers.Select(trigger => (Node: node, Trigger: trigger)))
            .Where(x => !string.IsNullOrWhiteSpace(x.Trigger.RelicId))
            .Where(x => x.Trigger.CardGroups.Count > 0 || x.Trigger.PotionSlots.Count > 0)
            .ToList();
        if (triggers.Count == 0)
            return;

        foreach (var relicId in triggers.Select(x => x.Trigger.RelicId).Distinct().ToList())
            plan.Relics.RemoveAll(r => r.RelicId == relicId);

        foreach (var (node, trigger) in triggers)
        {
            var relicRecord = plan.FindRelic(trigger.RelicId);
            if (relicRecord == null)
            {
                relicRecord = new RelicRewardRecord { RelicId = trigger.RelicId };
                plan.Relics.Add(relicRecord);
            }
            relicRecord.CardGroups.AddRange(trigger.CardGroups.Select(CloneGroup));
            relicRecord.PotionSlots.AddRange(trigger.PotionSlots.Select(ClonePotion));
            Log.Info($"SeedReview: relic reward trigger relic={trigger.RelicId} " +
                     $"act={node.Act} floor={node.Floor} cards={trigger.CardGroups.Count} " +
                     $"potions={trigger.PotionSlots.Count}.");
        }
    }

    /// <summary>
    /// Builds the question-mark room type sequence. Newer records store the result of every
    /// unknown-map-point roll directly; older records derive it from the node list (deduplicated
    /// by act/floor, because an event that starts a combat creates two nodes on the same floor).
    /// </summary>
    private static void PopulateUnknownRooms(ReviewPlan plan, DetailedRunRecord record)
    {
        var entries = record.UnknownRoomTypes.Count > 0
            ? record.UnknownRoomTypes
            : DeriveUnknownRooms(record);
        foreach (var entry in entries)
        {
            if (string.IsNullOrWhiteSpace(entry.RoomType) ||
                string.Equals(entry.RoomType, nameof(RoomType.Unassigned), StringComparison.OrdinalIgnoreCase))
                continue;
            plan.UnknownRooms.Entries.Add(new UnknownRoomEntry
            {
                Act = entry.Act,
                Floor = entry.Floor,
                RoomType = entry.RoomType
            });
        }
        Log.Info($"SeedReview: question-mark room sequence entries={plan.UnknownRooms.Entries.Count}.");
    }

    private static List<UnknownRoomEntry> DeriveUnknownRooms(DetailedRunRecord record)
    {
        var result = new List<UnknownRoomEntry>();
        var seen = new HashSet<(int Act, int Floor)>();
        foreach (var node in record.Nodes)
        {
            if (!string.Equals(node.MapPointType, nameof(MapPointType.Unknown), StringComparison.OrdinalIgnoreCase))
                continue;
            if (string.IsNullOrWhiteSpace(node.RoomType) ||
                string.Equals(node.RoomType, nameof(RoomType.Unassigned), StringComparison.OrdinalIgnoreCase))
                continue;
            if (!seen.Add((node.Act, node.Floor)))
                continue;
            result.Add(new UnknownRoomEntry
            {
                Act = node.Act,
                Floor = node.Floor,
                RoomType = node.RoomType
            });
        }
        return result;
    }

    /// <summary>
    /// Seeds the sequence-end checkpoint from the recorded run's last node advanced by
    /// <see cref="ReviewPlan.SequenceEndDraws"/> draws.
    /// </summary>
    private static void SetSequenceEnd(ReviewPlan plan, DetailedRunRecord record)
    {
        var last = record.Nodes.LastOrDefault(n =>
            n.Snapshot != null && n.Snapshot.PlayerRngValues.Count > 0);
        if (last == null)
            return;
        plan.SequenceEndRng = last.Snapshot.Advance(ReviewPlan.SequenceEndDraws);
        Log.Info($"SeedReview: sequence end checkpoint act={last.Act} floor={last.Floor} " +
                 $"room={last.RoomType} from={last.ModelId} draws={ReviewPlan.SequenceEndDraws}.");
    }

    /// <summary>
    /// Builds the reward tables used by <see cref="ReviewMode.VanillaRewards"/>. This is needed
    /// when the source run is itself a VanillaRewards replay: its rewards were overridden and may
    /// not match what the recorded RNG would generate naturally, so the recorded identities must
    /// be replayed again with the same reward-sequence mode.
    /// </summary>
    private static void PopulateRecordedRewards(ReviewPlan plan, DetailedRunRecord record)
    {
        // VanillaRewards consumes every table. DetailedRandom keeps the same tables available for
        // optional event combats (and for a later combat that consumes an optional-combat RNG node),
        // whose regular rewards are overridden after the fight.

        // Older or partially written records may not contain any reward table at all. In that case
        // leave the sequences empty so the review falls back to the previous RNG-only behaviour.
        var hasRecordedRewards = record.Nodes.Any(n =>
            n.CardRewards.Count > 0 || n.PotionRewards.Count > 0 || n.Merchant != null ||
            IsOptionalEventCombat(record, n) ||
            n.EventOptions.Any(o => o.WasChosen &&
                (o.CardGroups.Count > 0 || o.PotionSlots.Count > 0 || o.Relics.Count > 0)));
        if (!hasRecordedRewards)
            return;

        foreach (var node in record.Nodes)
        {
            var category = CategoryOf(node.MapPointType, node.RoomType);
            if (category != null)
            {
                if (category == "Shop")
                {
                    // Shops do not produce card/potion rewards through RewardGroup. Their initial
                    // stock is recorded separately at MerchantInventory.Setup so it can be
                    // replayed without pretending that restocks after a purchase are rewards.
                    if (node.Merchant is { } merchant)
                    {
                        var copy = merchant.Copy();
                        copy.Act = node.Act;
                        copy.Floor = node.Floor;
                        copy.MapPointType = node.MapPointType;
                        copy.RoomType = node.RoomType;
                        copy.Skip = copy.Cards.Count == 0 && copy.Potions.Count == 0 &&
                                    copy.Relics.Count == 0;
                        plan.Merchants.Add(copy);
                    }
                    else
                    {
                        // Keep the visit slot so later shops stay aligned even for older records
                        // that did not save merchant stock.
                        plan.Merchants.Add(new MerchantRewardRecord
                        {
                            Act = node.Act,
                            Floor = node.Floor,
                            MapPointType = node.MapPointType,
                            RoomType = node.RoomType,
                            Skip = true
                        });
                    }

                    // Orrery adds five normal CardRewards while the player is in the shop. They
                    // are recorded on this node, separate from Merchant stock, and replayed as
                    // the relic's own reward table.
                    var orreryId = node.RelicRewards.FirstOrDefault(r => RelicName(r) == "ORRERY");
                    if (orreryId != null && node.CardRewards.Count > 0)
                    {
                        var relic = plan.FindRelic(orreryId);
                        if (relic == null)
                        {
                            relic = new RelicRewardRecord { RelicId = orreryId };
                            plan.Relics.Add(relic);
                        }
                        relic.CardGroups.AddRange(node.CardRewards.Select(CloneGroup));
                    }
                }
                else if (category != "Treasure" && !RegularRewardsCancelled(record, node))
                {
                    var cardSequence = plan.CardSequence(category);
                    var potionSequence = plan.PotionSequence(category);
                    var rngNode = plan.RngSequence(category)?.Entries.FirstOrDefault(n =>
                        n.Act == node.Act && n.Floor == node.Floor && n.MapPointType == node.MapPointType &&
                        n.RoomType == node.RoomType && n.ModelId == node.ModelId &&
                        n.CardSequenceIndex < 0);
                    if (rngNode != null)
                    {
                        // Multiple card groups may belong to one room. Store the flattened reward
                        // start indices instead of assuming RNG and reward entries are 1:1 globally.
                        rngNode.CardSequenceIndex = cardSequence?.Entries.Count ?? -1;
                        rngNode.PotionSequenceIndex = potionSequence?.Entries.Count ?? -1;
                    }

                    if (cardSequence != null)
                    {
                        if (node.CardRewards.Count == 0)
                            cardSequence.Entries.Add(new RewardGroup());
                        else
                            cardSequence.Entries.AddRange(node.CardRewards.Select(CloneGroup));
                    }

                    if (potionSequence != null)
                    {
                        if (node.PotionRewards.Count == 0)
                            potionSequence.Entries.Add(new PotionSlot());
                        else
                            potionSequence.Entries.AddRange(node.PotionRewards.Select(ClonePotion));
                    }
                }
            }

            if (IsEventNode(node))
                PopulateEventRewards(plan, node);
            if (IsOptionalEventCombat(record, node))
                PopulateOptionalEventCombatRewards(plan, record, node);
        }
    }

    private static bool IsEventNode(DetailedNodeRecord node) =>
        node.MapPointType == nameof(MapPointType.Ancient) ||
        node.RoomType == nameof(RoomType.Event);

    private static void PopulateEventRewards(ReviewPlan plan, DetailedNodeRecord node)
    {
        if (string.IsNullOrWhiteSpace(node.ModelId))
            return;

        var chosenOptions = node.EventOptions.Where(o => o.WasChosen).ToList();
        foreach (var option in chosenOptions)
        {
            var record = plan.Events.FirstOrDefault(e =>
                e.EventId == node.ModelId && e.OptionKey == option.OptionKey);
            if (record == null)
            {
                record = new EventRewardRecord
                {
                    EventId = node.ModelId,
                    OptionKey = option.OptionKey
                };
                plan.Events.Add(record);
            }
            record.CardGroups.AddRange(option.CardGroups.Select(CloneGroup));
            record.PotionSlots.AddRange(option.PotionSlots.Select(ClonePotion));
            foreach (var relicId in option.Relics)
                if (!record.Relics.Contains(relicId))
                    record.Relics.Add(relicId);
        }

        // Rewards that were recorded on the node itself (for example a card reward granted
        // after the event finished) belong to the last chosen option, matching the runtime key.
        if (node.CardRewards.Count == 0 && node.PotionRewards.Count == 0)
            return;
        var targetKey = chosenOptions.LastOrDefault()?.OptionKey ?? "";
        var target = plan.Events.FirstOrDefault(e =>
            e.EventId == node.ModelId && e.OptionKey == targetKey);
        if (target == null)
        {
            target = new EventRewardRecord { EventId = node.ModelId, OptionKey = targetKey };
            plan.Events.Add(target);
        }
        target.CardGroups.AddRange(node.CardRewards.Select(CloneGroup));
        target.PotionSlots.AddRange(node.PotionRewards.Select(ClonePotion));
    }

    private static bool IsOptionalEventCombat(DetailedRunRecord record, DetailedNodeRecord node)
    {
        if (node.IsOptionalEventCombat)
            return true;
        if (node.RoomType != nameof(RoomType.Monster) &&
            node.RoomType != nameof(RoomType.Elite) &&
            node.RoomType != nameof(RoomType.Boss))
            return false;
        // Older records did not store the marker. Event-driven combats are the only nodes that
        // share an act/floor with a separate Event node.
        return record.Nodes.Any(other => other.Act == node.Act && other.Floor == node.Floor &&
            other.MapPointType == node.MapPointType && IsEventNode(other) && other.ModelId != node.ModelId);
    }

    private static bool RegularRewardsCancelled(DetailedRunRecord record, DetailedNodeRecord node)
    {
        if (node.RegularRewardsCancelled)
            return true;
        if (!IsOptionalEventCombat(record, node) || string.IsNullOrWhiteSpace(node.ModelId))
            return false;
        try
        {
            return ModelDb.GetByIdOrNull<EncounterModel>(ModelId.Deserialize(node.ModelId))?
                .ShouldGiveRewards == false;
        }
        catch
        {
            return false;
        }
    }

    private static void PopulateOptionalEventCombatRewards(ReviewPlan plan, DetailedRunRecord runRecord,
        DetailedNodeRecord node)
    {
        var parent = runRecord.Nodes.FirstOrDefault(other => other.Act == node.Act &&
            other.Floor == node.Floor && other.MapPointType == node.MapPointType && IsEventNode(other));
        if (parent?.ModelId == null)
            return;
        var optionKey = !string.IsNullOrWhiteSpace(node.OptionalEventOptionKey)
            ? node.OptionalEventOptionKey
            : parent.EventOptions.LastOrDefault(o => o.WasChosen &&
                !o.OptionKey.StartsWith("PROCEED", StringComparison.OrdinalIgnoreCase))?.OptionKey ?? "";
        var record = plan.Events.FirstOrDefault(e => e.EventId == parent.ModelId && e.OptionKey == optionKey);
        if (record == null)
        {
            record = new EventRewardRecord { EventId = parent.ModelId, OptionKey = optionKey };
            plan.Events.Add(record);
        }
        record.HasOptionalCombat = true;

        foreach (var option in node.EventOptions.Where(o => o.WasChosen))
        {
            if (!string.IsNullOrEmpty(optionKey) && option.OptionKey != optionKey)
                continue;
            record.CardGroups.AddRange(option.CardGroups.Select(CloneGroup));
            record.PotionSlots.AddRange(option.PotionSlots.Select(ClonePotion));
            foreach (var relicId in option.Relics)
                if (!record.Relics.Contains(relicId))
                    record.Relics.Add(relicId);
        }

        // Older optional Monster combats had no normal relic drop, so their node-level relic list
        // is an unambiguous fallback for event-extra relics. Cards and potions cannot be split this
        // way because those lists also contain the regular combat rewards.
        if (node.RoomType == nameof(RoomType.Monster) && node.EventOptions.All(o => o.Relics.Count == 0))
            foreach (var relicId in node.RelicRewards)
                if (!record.Relics.Contains(relicId))
                    record.Relics.Add(relicId);
    }

    private static RewardGroup CloneGroup(RewardGroup group) => group.Copy();

    private static PotionSlot ClonePotion(PotionSlot slot) => new() { PotionId = slot.PotionId };

    public static string? CategoryOf(MapPointType pointType, RoomType roomType)
    {
        return pointType switch
        {
            MapPointType.Monster => "Monster",
            MapPointType.Elite => "Elite",
            MapPointType.Boss => "Boss",
            MapPointType.Shop => "Shop",
            MapPointType.Treasure => "Treasure",
            _ => roomType switch
            {
                RoomType.Monster => "Monster",
                RoomType.Elite => "Elite",
                RoomType.Boss => "Boss",
                RoomType.Shop => "Shop",
                // Question-mark rooms that rolled a chest must still consume the treasure
                // random-stream sequence so the chest relic rarity matches the recorded run.
                RoomType.Treasure => "Treasure",
                _ => null
            }
        };
    }

    public static string? CategoryOf(string mapPointType, string roomType)
    {
        if (Enum.TryParse<MapPointType>(mapPointType, out var point) &&
            Enum.TryParse<RoomType>(roomType, out var room))
            return CategoryOf(point, room);
        return null;
    }

    private static readonly string[] ShopSensitiveRelics = ["THE_COURIER", "ORRERY"];

    private static string RelicName(string id) => id.Split('.')[^1];

    private static bool IsShopSensitiveRelic(string id) => ShopSensitiveRelics.Contains(RelicName(id));

    private static void RememberRelics(HashSet<string> heldRelics, PlayerMapPointHistoryEntry stats)
    {
        foreach (var relic in stats.RelicChoices.Where(c => c.wasPicked))
            heldRelics.Add(RelicName(relic.choice.ToString()));
        foreach (var relic in stats.BoughtRelics)
            heldRelics.Add(RelicName(relic.ToString()));
    }

    /// <summary>
    /// Rebuilds a vanilla history shop from the "obtained" and "skipped" records on the shop node.
    /// This is only safe when the run had neither The Courier (which restocks purchased slots) nor
    /// Orrery (which injects extra card rewards into the same node).
    /// </summary>
    private static MerchantRewardRecord BuildHistoryMerchant(PlayerMapPointHistoryEntry stats,
        int act, int floor, string pointType, string roomType, bool skip)
    {
        var record = new MerchantRewardRecord
        {
            Act = act,
            Floor = floor,
            MapPointType = pointType,
            RoomType = roomType,
            Skip = skip
        };
        if (skip)
        {
            Log.Info($"SeedReview: history shop at act={act} floor={floor} skipped " +
                     "(Courier/Orrery makes the recorded stock ambiguous).");
            return record;
        }

        // Remaining stock is recorded as unpicked choices; purchases are recorded in the
        // acquired lists. Together they reconstruct the initial multiset, but not slot order.
        var cards = stats.CardChoices.Select(c => c.Card)
            .Concat(stats.CardsGained)
            .ToList();
        var colorless = cards.Where(IsColorlessCard)
            .OrderBy(ColorlessRarityOrder)
            .ToList();
        var character = cards.Where(c => !IsColorlessCard(c)).ToList();
        // Unlike shop cards, purchased potions/relics are recorded in the choice lists with
        // was_picked=true (PotionCmd/RelicCmd add them), while remaining stock is added with
        // was_picked=false on shop exit. Combining the lists therefore already gives the
        // complete initial stock; BoughtPotions/BoughtRelics would duplicate purchases.
        var potions = stats.PotionChoices
            .Where(c => c.choice != ModelId.none)
            .Select(c => c.choice.ToString())
            .ToList();
        var relics = stats.RelicChoices
            .Where(c => c.choice != ModelId.none)
            .Select(c => c.choice.ToString())
            .ToList();

        if (character.Count != 5 || colorless.Count != 2 || potions.Count != 3 || relics.Count != 3)
        {
            Log.Info($"SeedReview: history shop at act={act} floor={floor} could not be rebuilt " +
                     $"cards={character.Count}+{colorless.Count} potions={potions.Count} relics={relics.Count}.");
            record.Skip = true;
            return record;
        }

        record.Cards = character.Concat(colorless).Select(CardRef.From).ToList();
        record.Potions = potions;
        record.Relics = relics;
        return record;
    }

    private static bool IsColorlessCard(SerializableCard card)
    {
        try
        {
            return card.Id != null &&
                   ModelDb.GetByIdOrNull<CardModel>(card.Id)?.Pool is ColorlessCardPool;
        }
        catch
        {
            return false;
        }
    }

    private static int ColorlessRarityOrder(SerializableCard card)
    {
        try
        {
            return card.Id != null
                ? (int)(ModelDb.GetByIdOrNull<CardModel>(card.Id)?.Rarity ?? CardRarity.Uncommon)
                : (int)CardRarity.Uncommon;
        }
        catch
        {
            return (int)CardRarity.Uncommon;
        }
    }

    private static List<RewardGroup> ExtractCardGroups(PlayerMapPointHistoryEntry stats, int expectedBase = 0)
    {
        var groups = new List<RewardGroup>();
        // CardReward.OnSelect appends the chosen card first, then the remaining offered cards.
        // OnSkipped appends all offered cards. The union is therefore the complete offer.
        var offered = stats.CardChoices.ToList();
        if (offered.Count == 0)
            return groups;

        var groupSize = offered.Count % 3 == 0 ? 3 : offered.Count % 4 == 0 ? 4 : 3;

        for (var i = 0; i < offered.Count; i += groupSize)
        {
            var chunk = offered.Skip(i).Take(groupSize).ToList();
            var group = new RewardGroup();
            group.Cards.AddRange(chunk.Select(c => CardRef.From(c.Card)));

            if (expectedBase > 0 && group.Cards.Count > expectedBase)
                SplitAddedCards(group, chunk, expectedBase);

            if (group.Cards.Count > 0 || group.AddedCards.Count > 0)
                groups.Add(group);
        }

        return groups;
    }

    private const int CombatOptionCount = 3;

    /// <summary>
    /// Separates cards appended by relic hooks from the vanilla offer. History does not record the
    /// origin of each option, so this uses two stable facts: the base offer always has three cards,
    /// and Lasting Candy appends a Power card at the end of the list. When the player picked that
    /// appended Power card, <c>CardReward.OnSelect</c> writes it first, so it is moved from the
    /// front instead.
    /// </summary>
    private static void SplitAddedCards(RewardGroup group, IReadOnlyList<CardChoiceHistoryEntry> chunk,
        int expectedBase)
    {
        var extraCount = group.Cards.Count - expectedBase;
        var extraStart = group.Cards.Count - extraCount;

        if (extraCount == 1 && chunk.Count == group.Cards.Count && chunk[0].wasPicked &&
            IsPowerCard(chunk[0].Card) && !IsPowerCard(chunk[^1].Card))
        {
            // The chosen (first) card is the relic-added Power card.
            extraStart = 0;
        }

        group.AddedCards.AddRange(group.Cards.Skip(extraStart));
        group.Cards.RemoveRange(extraStart, extraCount);

        Log.Info(
            $"SeedReview: plan card reward had {extraCount} relic-added option(s); " +
            $"base=[{string.Join(",", group.Cards.Select(c => c.Id))}] " +
            $"added=[{string.Join(",", group.AddedCards.Select(c => c.Id))}]");
    }

    private static bool IsPowerCard(SerializableCard card)
    {
        try
        {
            return card.Id != null && ModelDb.GetByIdOrNull<CardModel>(card.Id)?.Type == CardType.Power;
        }
        catch
        {
            return false;
        }
    }

    private static void AddEventRecords(ReviewPlan plan, MapPointHistoryEntry point,
        PlayerMapPointHistoryEntry stats, string? eventId)
    {
        if (string.IsNullOrWhiteSpace(eventId) || eventId == ModelId.none.ToString())
            return;

        var optionKeys = stats.EventChoices
            .Select(c => c.Title?.LocEntryKey ?? "")
            .Where(k => !string.IsNullOrWhiteSpace(k))
            .Distinct()
            .ToList();
        if (optionKeys.Count == 0)
            optionKeys.Add("");

        var chosen = optionKeys[^1];
        var record = plan.Events.FirstOrDefault(e => e.EventId == eventId && e.OptionKey == chosen);
        if (record == null)
        {
            record = new EventRewardRecord { EventId = eventId, OptionKey = chosen };
            plan.Events.Add(record);
        }

        record.CardGroups.AddRange(ExtractCardGroups(stats));
        record.PotionSlots.AddRange(stats.PotionChoices.Select(c => new PotionSlot
        {
            PotionId = c.choice == ModelId.none ? null : c.choice.ToString()
        }));
        foreach (var relic in stats.RelicChoices.Where(c => c.wasPicked))
            if (relic.choice != ModelId.none && !record.Relics.Contains(relic.choice.ToString()!))
                record.Relics.Add(relic.choice.ToString()!);
    }

    private static void AddRelicRecords(ReviewPlan plan, PlayerMapPointHistoryEntry stats)
    {
        foreach (var choice in stats.RelicChoices.Where(c => c.wasPicked))
        {
            var id = choice.choice.ToString();
            if (string.IsNullOrWhiteSpace(id) || !DirectRewardRelics.IsUponPickup(id))
                continue;
            var record = plan.FindRelic(id) ?? new RelicRewardRecord { RelicId = id };
            if (!plan.Relics.Contains(record))
                plan.Relics.Add(record);
            record.CardGroups.AddRange(ExtractCardGroups(stats));
            record.PotionSlots.AddRange(stats.PotionChoices.Select(c => new PotionSlot
            {
                PotionId = c.choice == ModelId.none ? null : c.choice.ToString()
            }));
        }
    }

    private static string SerializeModifier(SerializableModifier modifier) =>
        JsonSerializer.Serialize(modifier, JsonSerializationUtility.GetTypeInfo<SerializableModifier>());

    private static RngNode CloneNode(RngNode node) => new()
    {
        Act = node.Act,
        Floor = node.Floor,
        MapPointType = node.MapPointType,
        RoomType = node.RoomType,
        ModelId = node.ModelId,
        IsOptionalEventCombat = node.IsOptionalEventCombat,
        OptionalEventOptionKey = node.OptionalEventOptionKey,
        CardSequenceIndex = node.CardSequenceIndex,
        PotionSequenceIndex = node.PotionSequenceIndex,
        Snapshot = node.Snapshot
    };
}
