using System.Text.Json;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Map;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Runs.History;
using MegaCrit.Sts2.Core.Saves;
using MegaCrit.Sts2.Core.Saves.Runs;
using SeedReview.Models;

namespace SeedReview.Review;

internal static class PlanBuilder
{
    private static readonly HashSet<string> TrackedRelicRewards =
    [
        "ASTROLABE", "GLASS_EYE", "SEA_GLASS", "KALEIDOSCOPE",
        "LOST_COFFER", "PHIAL_HOLSTER", "ALCHEMICAL_COFFER"
    ];

    public static readonly string[] Categories = ["Monster", "Elite", "Boss", "Shop"];

    public static ReviewPlan FromHistory(RunHistory history, DetailedRunRecord? details)
    {
        var player = history.Players.FirstOrDefault();
        var plan = new ReviewPlan
        {
            Mode = details != null
                ? (details.IsReview && details.ReviewMode is { } recordedMode
                    ? recordedMode
                    : ReviewMode.DetailedRandom)
                : ReviewMode.VanillaRewards,
            SourceId = details?.Id ?? $"history:{history.StartTime}",
            Seed = history.Seed,
            Character = player?.Character.ToString() ?? "",
            Ascension = history.Ascension,
            GameMode = (int)history.GameMode,
            IsCustom = history.IsCustomGame,
            StartTime = history.StartTime,
            BuildId = history.BuildId,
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
                if (category == null)
                    continue;
                plan.RngSequence(category)!.Entries.Add(new RngNode
                {
                    Act = node.Act,
                    Floor = node.Floor,
                    MapPointType = node.MapPointType,
                    RoomType = node.RoomType,
                    ModelId = node.ModelId,
                    Snapshot = node.Snapshot
                });
            }

            PopulateRecordedRewards(plan, details);
            plan.EventRngNodes = details.EventRngNodes.Select(CloneNode).ToList();
            plan.RelicRngNodes = details.RelicRngNodes.Select(CloneNode).ToList();
            return plan;
        }

        var historyPlayer = player;
        if (historyPlayer == null)
            return plan;

        var globalFloor = 0;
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
                    continue;

                var modelId = point.Rooms.LastOrDefault()?.ModelId?.ToString();

                if (category == "Shop")
                {
                    var cardSequence = plan.CardSequence("Shop")!;
                    foreach (var card in stats.BoughtColorless)
                    {
                        cardSequence.Entries.Add(new RewardGroup
                        {
                            Cards = [new CardRef { Id = card.ToString() }]
                        });
                    }

                    var potionSequence = plan.PotionSequence("Shop")!;
                    potionSequence.Entries.AddRange(stats.BoughtPotions
                        .Where(p => p != ModelId.none)
                        .Select(p => new PotionSlot { PotionId = p.ToString() }));
                }
                else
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
            }
        }

        return plan;
    }

    public static ReviewPlan FromDetailedRecord(DetailedRunRecord record, RunHistory? history = null)
    {
        if (history != null)
            return FromHistory(history, record);

        var plan = new ReviewPlan
        {
            Mode = record.IsReview && record.ReviewMode is { } recordedMode
                ? recordedMode
                : ReviewMode.DetailedRandom,
            SourceId = record.Id,
            Seed = record.Seed,
            Character = record.Character,
            Ascension = record.Ascension,
            GameMode = record.GameMode,
            IsCustom = record.IsCustom,
            StartTime = record.StartTime,
            BuildId = record.BuildId,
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
            if (category == null)
                continue;
            plan.RngSequence(category)!.Entries.Add(new RngNode
            {
                Act = node.Act,
                Floor = node.Floor,
                MapPointType = node.MapPointType,
                RoomType = node.RoomType,
                ModelId = node.ModelId,
                Snapshot = node.Snapshot
            });
        }

        PopulateRecordedRewards(plan, record);
        return plan;
    }

    /// <summary>
    /// Builds the reward tables used by <see cref="ReviewMode.VanillaRewards"/>. This is needed
    /// when the source run is itself a VanillaRewards replay: its rewards were overridden and may
    /// not match what the recorded RNG would generate naturally, so the recorded identities must
    /// be replayed again with the same reward-sequence mode.
    /// </summary>
    private static void PopulateRecordedRewards(ReviewPlan plan, DetailedRunRecord record)
    {
        // Only the reward-sequence mode consumes these tables. DetailedRandom replays RNG only.
        if (plan.Mode != ReviewMode.VanillaRewards)
            return;

        // Older or partially written records may not contain any reward table at all. In that case
        // leave the sequences empty so the review falls back to the previous RNG-only behaviour.
        var hasRecordedRewards = record.Nodes.Any(n =>
            n.CardRewards.Count > 0 || n.PotionRewards.Count > 0 ||
            n.EventOptions.Any(o => o.WasChosen && (o.CardGroups.Count > 0 || o.PotionSlots.Count > 0)));
        if (!hasRecordedRewards)
            return;

        foreach (var node in record.Nodes)
        {
            var category = CategoryOf(node.MapPointType, node.RoomType);
            if (category != null)
            {
                var cardSequence = plan.CardSequence(category);
                if (cardSequence != null)
                {
                    if (node.CardRewards.Count == 0)
                        cardSequence.Entries.Add(new RewardGroup());
                    else
                        cardSequence.Entries.AddRange(node.CardRewards.Select(CloneGroup));
                }

                var potionSequence = plan.PotionSequence(category);
                if (potionSequence != null)
                {
                    if (node.PotionRewards.Count == 0)
                        potionSequence.Entries.Add(new PotionSlot());
                    else
                        potionSequence.Entries.AddRange(node.PotionRewards.Select(ClonePotion));
                }
            }

            if (IsEventNode(node))
                PopulateEventRewards(plan, node);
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
            _ => roomType switch
            {
                RoomType.Monster => "Monster",
                RoomType.Elite => "Elite",
                RoomType.Boss => "Boss",
                RoomType.Shop => "Shop",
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
            if (string.IsNullOrWhiteSpace(id) || !TrackedRelicRewards.Contains(id.Split('.')[^1]))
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
        Snapshot = node.Snapshot
    };
}
