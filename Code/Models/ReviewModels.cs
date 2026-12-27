using System.Text.Json.Serialization;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Random;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Runs.History;
using MegaCrit.Sts2.Core.Saves;
using MegaCrit.Sts2.Core.Saves.Runs;

namespace SeedReview.Models;

public enum ReviewMode
{
    VanillaRewards = 0,
    DetailedRandom = 1
}

public sealed class CardRef
{
    public string Id { get; set; } = "";
    public int Upgrades { get; set; }
    public string? EnchantmentId { get; set; }
    public int EnchantmentAmount { get; set; }

    public static CardRef From(SerializableCard card) => new()
    {
        Id = card.Id?.ToString() ?? "",
        Upgrades = card.CurrentUpgradeLevel,
        EnchantmentId = card.Enchantment?.Id?.ToString(),
        EnchantmentAmount = card.Enchantment?.Amount ?? 0
    };

    public SerializableCard ToSerializable()
    {
        var result = new SerializableCard
        {
            Id = string.IsNullOrWhiteSpace(Id) ? ModelId.none : ModelId.Deserialize(Id),
            CurrentUpgradeLevel = Math.Max(0, Upgrades)
        };
        if (!string.IsNullOrWhiteSpace(EnchantmentId))
        {
            result.Enchantment = new SerializableEnchantment
            {
                Id = ModelId.Deserialize(EnchantmentId),
                Amount = EnchantmentAmount
            };
        }
        return result;
    }

    public CardModel Create(Player player)
    {
        var run = (RunState)player.RunState;
        var card = CardModel.FromSerializable(ToSerializable());
        card.FloorAddedToDeck = null;
        run.AddCard(card, player);
        card.AfterCreated();
        return card;
    }
}

public sealed class RewardGroup
{
    /// <summary>
    /// The vanilla card offer. For combat rewards this is always the base option list, without
    /// extra cards appended by relic hooks such as Lasting Candy.
    /// </summary>
    public List<CardRef> Cards { get; set; } = new();

    /// <summary>
    /// Cards that were appended to the offer by relic hooks in the recorded run (for example the
    /// Power card added by Lasting Candy). Kept separate so a replay only shows them when the
    /// current run actually has the corresponding relic effect. Additive field: older plans leave
    /// this empty and keep everything in <see cref="Cards"/>.
    /// </summary>
    public List<CardRef> AddedCards { get; set; } = new();

    public RewardGroup Copy() => new()
    {
        Cards = Cards.ToList(),
        AddedCards = AddedCards.ToList()
    };
}

public sealed class PotionSlot
{
    public string? PotionId { get; set; }
}

public sealed class RngStateDto
{
    public int Counter { get; set; }
    public ulong S0 { get; set; }
    public ulong S1 { get; set; }
    public ulong S2 { get; set; }
    public ulong S3 { get; set; }

    public static RngStateDto From(SerializableRng rng) => new()
    {
        Counter = rng.counter,
        S0 = rng.state0,
        S1 = rng.state1,
        S2 = rng.state2,
        S3 = rng.state3
    };

    public SerializableRng ToSerializable() => new()
    {
        counter = Counter,
        state0 = S0,
        state1 = S1,
        state2 = S2,
        state3 = S3
    };
}

public sealed class RngSnapshot
{
    public List<string> PlayerRngKeys { get; set; } = new();
    public List<RngStateDto> PlayerRngValues { get; set; } = new();
    public List<string> RunRngKeys { get; set; } = new();
    public List<RngStateDto> RunRngValues { get; set; } = new();
    public float CardRarityOdds { get; set; }
    public float PotionRewardOdds { get; set; }

    /// <summary>
    /// Returns a copy whose every stream has been advanced by <paramref name="draws"/> draws.
    /// Used to build the "sequence end" checkpoint: the recorded run's last snapshot still had to
    /// generate one more reward after it was captured, so replaying from the raw snapshot would
    /// reuse that reward. Advancing a fixed amount leaves the recorded section entirely.
    /// </summary>
    public RngSnapshot Advance(int draws)
    {
        var copy = new RngSnapshot
        {
            PlayerRngKeys = PlayerRngKeys.ToList(),
            RunRngKeys = RunRngKeys.ToList(),
            CardRarityOdds = CardRarityOdds,
            PotionRewardOdds = PotionRewardOdds
        };
        foreach (var value in PlayerRngValues)
            copy.PlayerRngValues.Add(Advanced(value, draws));
        foreach (var value in RunRngValues)
            copy.RunRngValues.Add(Advanced(value, draws));
        return copy;
    }

    private static RngStateDto Advanced(RngStateDto state, int draws)
    {
        if (draws <= 0)
            return state;
        var rng = new Rng(state.ToSerializable());
        for (var i = 0; i < draws; i++)
            rng.NextUnsignedLong();
        return RngStateDto.From(rng.ToSerializable());
    }

    public int CounterOf(string key, bool run)
    {
        var keys = run ? RunRngKeys : PlayerRngKeys;
        var values = run ? RunRngValues : PlayerRngValues;
        for (var i = 0; i < keys.Count && i < values.Count; i++)
        {
            if (keys[i] == key)
                return values[i].Counter;
        }
        return -1;
    }

    public static RngSnapshot Capture(RunState run, Player player)
    {
        var snapshot = new RngSnapshot();
        var playerRng = player.PlayerRng.ToSerializable();
        foreach (var key in RewardRngPolicy.PlayerRngKeys)
        {
            if (playerRng.Rngs.TryGetValue(key, out var value))
            {
                snapshot.PlayerRngKeys.Add(key.ToString());
                snapshot.PlayerRngValues.Add(RngStateDto.From(value));
            }
        }

        var runRng = run.Rng.ToSerializable();
        foreach (var key in RewardRngPolicy.SnapshotRunRngKeys)
        {
            if (runRng.Rngs.TryGetValue(key, out var value))
            {
                snapshot.RunRngKeys.Add(key.ToString());
                snapshot.RunRngValues.Add(RngStateDto.From(value));
            }
        }

        var odds = player.PlayerOdds.ToSerializable();
        snapshot.CardRarityOdds = odds.CardRarityOddsValue;
        snapshot.PotionRewardOdds = odds.PotionRewardOddsValue;
        return snapshot;
    }
}

public static class RewardRngPolicy
{
    // Only RNG streams that influence out-of-combat rewards and shops are replayed.
    // Combat shuffle / card generation / targeting streams are intentionally excluded.
    public static readonly MegaCrit.Sts2.Core.Entities.Rngs.PlayerRngType[] PlayerRngKeys =
    [
        MegaCrit.Sts2.Core.Entities.Rngs.PlayerRngType.Rewards,
        MegaCrit.Sts2.Core.Entities.Rngs.PlayerRngType.Shops,
        MegaCrit.Sts2.Core.Entities.Rngs.PlayerRngType.NonCombatGeneration
    ];

    // Streams restored when a recorded room is replayed. UnknownMapPoint is deliberately absent:
    // the room type is rolled in RunManager.EnterMapPointInternal *before* EnterRoomInternal, so
    // restoring it at room entry only rewinds the stream and makes following question marks roll
    // the same value again. Question-mark room types are handled by UnknownRoomSequence instead.
    public static readonly MegaCrit.Sts2.Core.Entities.Rngs.RunRngType[] RunRngKeys =
    [
        MegaCrit.Sts2.Core.Entities.Rngs.RunRngType.UpFront,
        MegaCrit.Sts2.Core.Entities.Rngs.RunRngType.Niche,
        MegaCrit.Sts2.Core.Entities.Rngs.RunRngType.TreasureRoomRelics
    ];

    // Streams captured in every snapshot. UnknownMapPoint is captured (and carried through the
    // sequence-end checkpoint) so question marks beyond the recorded sequence stay consistent,
    // but it is applied before the room-type roll, never at room entry.
    public static readonly MegaCrit.Sts2.Core.Entities.Rngs.RunRngType[] SnapshotRunRngKeys =
    [
        MegaCrit.Sts2.Core.Entities.Rngs.RunRngType.UpFront,
        MegaCrit.Sts2.Core.Entities.Rngs.RunRngType.Niche,
        MegaCrit.Sts2.Core.Entities.Rngs.RunRngType.TreasureRoomRelics,
        MegaCrit.Sts2.Core.Entities.Rngs.RunRngType.UnknownMapPoint
    ];

    public static readonly MegaCrit.Sts2.Core.Entities.Rngs.RunRngType[] RoomTypeRngKeys =
    [
        MegaCrit.Sts2.Core.Entities.Rngs.RunRngType.UnknownMapPoint
    ];
}

public sealed class SequenceAssignment
{
    public string Key { get; set; } = "";
    public int Index { get; set; }
}

public sealed class CardSequence
{
    public string Key { get; set; } = "";
    public List<RewardGroup> Entries { get; set; } = new();
    public List<SequenceAssignment> Assignments { get; set; } = new();
    public int Next { get; set; }

    public RewardGroup? Take(string assignmentKey)
    {
        if (Assignments.FirstOrDefault(a => a.Key == assignmentKey) is { } existing)
            return existing.Index >= 0 && existing.Index < Entries.Count ? Entries[existing.Index] : null;
        if (Next >= Entries.Count)
            return null;
        var index = Next++;
        Assignments.Add(new SequenceAssignment { Key = assignmentKey, Index = index });
        return Entries[index];
    }

    /// <summary>Takes the reward entry that belongs to an assigned RNG node.</summary>
    public RewardGroup? TakeAt(string assignmentKey, int index)
    {
        if (Assignments.FirstOrDefault(a => a.Key == assignmentKey) is { } existing)
            return existing.Index >= 0 && existing.Index < Entries.Count ? Entries[existing.Index] : null;
        if (index < 0 || index >= Entries.Count || Assignments.Any(a => a.Index == index))
            return null;
        Next = Math.Max(Next, index + 1);
        Assignments.Add(new SequenceAssignment { Key = assignmentKey, Index = index });
        return Entries[index];
    }

    public bool ReleaseAt(int index)
    {
        if (Assignments.RemoveAll(a => a.Index == index) == 0)
            return false;
        Next = Assignments.Count == 0 ? 0 : Assignments.Max(a => a.Index) + 1;
        return true;
    }

    public CardSequence CopyForNewRun()
    {
        var copy = new CardSequence { Key = Key };
        copy.Entries.AddRange(Entries.Select(e => e.Copy()));
        return copy;
    }
}

public sealed class PotionSequence
{
    public string Key { get; set; } = "";
    public List<PotionSlot> Entries { get; set; } = new();
    public List<SequenceAssignment> Assignments { get; set; } = new();
    public int Next { get; set; }

    public PotionSlot? Take(string assignmentKey, bool skipEmpty)
    {
        if (Assignments.FirstOrDefault(a => a.Key == assignmentKey) is { } existing)
            return existing.Index >= 0 && existing.Index < Entries.Count ? Entries[existing.Index] : null;
        while (Next < Entries.Count)
        {
            var index = Next++;
            var entry = Entries[index];
            if (skipEmpty && string.IsNullOrWhiteSpace(entry.PotionId))
                continue;
            Assignments.Add(new SequenceAssignment { Key = assignmentKey, Index = index });
            return entry;
        }
        return null;
    }

    /// <summary>
    /// Takes the potion entry aligned with an assigned RNG node. White Beast Statue keeps its
    /// existing behavior and may advance over empty slots, but never moves to an earlier node.
    /// </summary>
    public PotionSlot? TakeAt(string assignmentKey, int index, bool skipEmpty)
    {
        if (Assignments.FirstOrDefault(a => a.Key == assignmentKey) is { } existing)
            return existing.Index >= 0 && existing.Index < Entries.Count ? Entries[existing.Index] : null;
        for (var i = Math.Max(0, index); i < Entries.Count; i++)
        {
            var entry = Entries[i];
            Next = Math.Max(Next, i + 1);
            if (skipEmpty && string.IsNullOrWhiteSpace(entry.PotionId))
                continue;
            if (Assignments.Any(a => a.Index == i))
                return null;
            Assignments.Add(new SequenceAssignment { Key = assignmentKey, Index = i });
            return entry;
        }
        return null;
    }

    public bool ReleaseAt(int index)
    {
        if (Assignments.RemoveAll(a => a.Index == index) == 0)
            return false;
        Next = Assignments.Count == 0 ? 0 : Assignments.Max(a => a.Index) + 1;
        return true;
    }

    public PotionSequence CopyForNewRun()
    {
        var copy = new PotionSequence { Key = Key };
        copy.Entries.AddRange(Entries.Select(e => new PotionSlot { PotionId = e.PotionId }));
        return copy;
    }
}

public sealed class RngNode
{
    public int Act { get; set; }
    public int Floor { get; set; }
    public string MapPointType { get; set; } = "";
    public string RoomType { get; set; } = "";
    public string? ModelId { get; set; }
    /// <summary>True when this combat was entered through an event option.</summary>
    public bool IsOptionalEventCombat { get; set; }
    /// <summary>The event option that entered this combat, when known.</summary>
    public string OptionalEventOptionKey { get; set; } = "";
    /// <summary>First regular card-reward entry belonging to this node, or -1 when unknown.</summary>
    public int CardSequenceIndex { get; set; } = -1;
    /// <summary>First regular potion-reward entry belonging to this node, or -1 when unknown.</summary>
    public int PotionSequenceIndex { get; set; } = -1;
    public RngSnapshot Snapshot { get; set; } = new();
}

public sealed class RngNodeSequence
{
    public string Key { get; set; } = "";
    public List<RngNode> Entries { get; set; } = new();
    public List<SequenceAssignment> Assignments { get; set; } = new();
    public int Next { get; set; }

    public RngNode? Take(string assignmentKey)
    {
        if (Assignments.FirstOrDefault(a => a.Key == assignmentKey) is { } existing)
            return existing.Index >= 0 && existing.Index < Entries.Count ? Entries[existing.Index] : null;
        if (Next >= Entries.Count)
            return null;
        var index = Next++;
        Assignments.Add(new SequenceAssignment { Key = assignmentKey, Index = index });
        return Entries[index];
    }

    public bool ReleaseAt(int index)
    {
        if (Assignments.RemoveAll(a => a.Index == index) == 0)
            return false;
        Next = Assignments.Count == 0 ? 0 : Assignments.Max(a => a.Index) + 1;
        return true;
    }

    public RngNodeSequence CopyForNewRun()
    {
        var copy = new RngNodeSequence { Key = Key };
        copy.Entries.AddRange(Entries.Select(e => new RngNode
        {
            Act = e.Act,
            Floor = e.Floor,
            MapPointType = e.MapPointType,
            RoomType = e.RoomType,
            ModelId = e.ModelId,
            IsOptionalEventCombat = e.IsOptionalEventCombat,
            OptionalEventOptionKey = e.OptionalEventOptionKey,
            CardSequenceIndex = e.CardSequenceIndex,
            PotionSequenceIndex = e.PotionSequenceIndex,
            Snapshot = e.Snapshot
        }));
        return copy;
    }
}

/// <summary>
/// Room type rolled for a question-mark map point in the recorded run. The replay consumes these
/// in visit order, so the x-th question mark visited by the player always matches the x-th one in
/// the recorded run, even when the routes differ.
/// </summary>
public sealed class UnknownRoomEntry
{
    public int Act { get; set; }
    public int Floor { get; set; }
    public string RoomType { get; set; } = "";
}

public sealed class UnknownRoomSequence
{
    public string Key { get; set; } = "Unknown";
    public List<UnknownRoomEntry> Entries { get; set; } = new();
    public List<SequenceAssignment> Assignments { get; set; } = new();
    public int Next { get; set; }

    public UnknownRoomEntry? Take(string assignmentKey) => Take(assignmentKey, null, null);

    /// <summary>
    /// Takes the next recorded entry that is accepted by <paramref name="allow"/>. Entries that
    /// are not accepted (for example a Monster room while Juzu Bracelet forbids combat) are
    /// skipped for good and reported through <paramref name="skipped"/>.
    /// </summary>
    public UnknownRoomEntry? Take(string assignmentKey, Func<UnknownRoomEntry, bool>? allow,
        Action<UnknownRoomEntry>? skipped)
    {
        if (Assignments.FirstOrDefault(a => a.Key == assignmentKey) is { } existing)
            return existing.Index >= 0 && existing.Index < Entries.Count ? Entries[existing.Index] : null;
        while (Next < Entries.Count)
        {
            var index = Next++;
            var entry = Entries[index];
            if (allow != null && !allow(entry))
            {
                skipped?.Invoke(entry);
                continue;
            }
            Assignments.Add(new SequenceAssignment { Key = assignmentKey, Index = index });
            return entry;
        }
        return null;
    }

    public UnknownRoomSequence CopyForNewRun()
    {
        var copy = new UnknownRoomSequence { Key = Key };
        copy.Entries.AddRange(Entries.Select(e => new UnknownRoomEntry
        {
            Act = e.Act,
            Floor = e.Floor,
            RoomType = e.RoomType
        }));
        return copy;
    }
}

public sealed class EventRewardRecord
{
    public string EventId { get; set; } = "";
    public string OptionKey { get; set; } = "";
    /// <summary>True when the recorded player entered the optional combat for this option.</summary>
    public bool HasOptionalCombat { get; set; }
    public List<RewardGroup> CardGroups { get; set; } = new();
    public List<PotionSlot> PotionSlots { get; set; } = new();
    public List<string> Relics { get; set; } = new();
    public int NextCard { get; set; }
    public int NextPotion { get; set; }
    public int NextRelic { get; set; }

    public RewardGroup? TakeCardGroup()
    {
        if (NextCard >= CardGroups.Count)
            return null;
        return CardGroups[NextCard++];
    }

    public PotionSlot? TakePotion()
    {
        if (NextPotion >= PotionSlots.Count)
            return null;
        return PotionSlots[NextPotion++];
    }

    public string? TakeRelic()
    {
        if (NextRelic >= Relics.Count)
            return null;
        return Relics[NextRelic++];
    }

    public EventRewardRecord CopyForNewRun() => new()
    {
        EventId = EventId,
        OptionKey = OptionKey,
        HasOptionalCombat = HasOptionalCombat,
        CardGroups = CardGroups.Select(g => g.Copy()).ToList(),
        PotionSlots = PotionSlots.Select(p => new PotionSlot { PotionId = p.PotionId }).ToList(),
        Relics = Relics.ToList()
    };
}

public sealed class RelicRewardRecord
{
    public string RelicId { get; set; } = "";
    public List<RewardGroup> CardGroups { get; set; } = new();
    public List<PotionSlot> PotionSlots { get; set; } = new();
    public int NextCard { get; set; }
    public int NextPotion { get; set; }

    public RewardGroup? TakeCardGroup()
    {
        if (NextCard >= CardGroups.Count)
            return null;
        return CardGroups[NextCard++];
    }

    public PotionSlot? TakePotion()
    {
        if (NextPotion >= PotionSlots.Count)
            return null;
        return PotionSlots[NextPotion++];
    }

    public RelicRewardRecord CopyForNewRun() => new()
    {
        RelicId = RelicId,
        CardGroups = CardGroups.Select(g => g.Copy()).ToList(),
        PotionSlots = PotionSlots.Select(p => new PotionSlot { PotionId = p.PotionId }).ToList()
    };
}

public sealed class MerchantRewardRecord
{
    public int Act { get; set; }
    public int Floor { get; set; }
    public string MapPointType { get; set; } = "";
    public string RoomType { get; set; } = "";
    /// <summary>
    /// True when the recorded run's shop stock cannot be trusted (for example a vanilla history
    /// shop after The Courier or Orrery). The replay consumes the entry but leaves the shop alone.
    /// </summary>
    public bool Skip { get; set; }
    public List<CardRef> Cards { get; set; } = new();
    public List<string> Potions { get; set; } = new();
    public List<string> Relics { get; set; } = new();
    public List<MerchantRestockRecord> Restocks { get; set; } = new();

    public MerchantRewardRecord Copy() => new()
    {
        Act = Act,
        Floor = Floor,
        MapPointType = MapPointType,
        RoomType = RoomType,
        Skip = Skip,
        Cards = Cards.ToList(),
        Potions = Potions.ToList(),
        Relics = Relics.ToList(),
        Restocks = Restocks.Select(r => r.Copy()).ToList()
    };
}

/// <summary>
/// One post-purchase restock (The Courier). <see cref="EntryId"/> identifies the shop slot, so a
/// replay can reproduce it even when the player buys items in a different order.
/// </summary>
public sealed class MerchantRestockRecord
{
    public string Kind { get; set; } = "";
    public uint EntryId { get; set; }
    public int Ordinal { get; set; }
    public CardRef? Card { get; set; }
    public string? PotionId { get; set; }
    public string? RelicId { get; set; }

    public MerchantRestockRecord Copy() => new()
    {
        Kind = Kind,
        EntryId = EntryId,
        Ordinal = Ordinal,
        Card = Card,
        PotionId = PotionId,
        RelicId = RelicId
    };
}

public sealed class EventOptionRecord
{
    public string OptionKey { get; set; } = "";
    public List<string> AllOptionKeys { get; set; } = new();
    public bool WasChosen { get; set; }
    public List<RewardGroup> CardGroups { get; set; } = new();
    public List<PotionSlot> PotionSlots { get; set; } = new();
    public List<string> Relics { get; set; } = new();
}

/// <summary>
/// Rewards granted directly by a relic (for example Ancient pickup relics, or Dream Catcher and
/// Tiny Mailbox at rest sites). Kept per relic id so relics that trigger repeatedly consume their
/// recorded rewards in trigger order.
/// </summary>
public sealed class RelicRewardTrigger
{
    public string RelicId { get; set; } = "";
    public List<RewardGroup> CardGroups { get; set; } = new();
    public List<PotionSlot> PotionSlots { get; set; } = new();
}

public sealed class DetailedNodeRecord
{
    public int Act { get; set; }
    public int Floor { get; set; }
    public string MapPointType { get; set; } = "";
    public string RoomType { get; set; } = "";
    public string? ModelId { get; set; }
    /// <summary>True when this node is a combat entered through an event option.</summary>
    public bool IsOptionalEventCombat { get; set; }
    /// <summary>The event option that entered this combat, preserved across save/load.</summary>
    public string OptionalEventOptionKey { get; set; } = "";
    /// <summary>True when the encounter suppresses normal room-end rewards.</summary>
    public bool RegularRewardsCancelled { get; set; }
    public RngSnapshot Snapshot { get; set; } = new();
    public List<CardRef> Deck { get; set; } = new();
    public List<string> Relics { get; set; } = new();
    public List<RewardGroup> CardRewards { get; set; } = new();
    public List<PotionSlot> PotionRewards { get; set; } = new();
    public List<string> RelicRewards { get; set; } = new();
    /// <summary>
    /// Rewards granted directly by a relic at this node, grouped by relic id. Additive field:
    /// older records keep those rewards inside <see cref="CardRewards"/> / <see cref="PotionRewards"/>.
    /// </summary>
    public List<RelicRewardTrigger> RelicTriggers { get; set; } = new();
    public MerchantRewardRecord? Merchant { get; set; }
    public List<EventOptionRecord> EventOptions { get; set; } = new();
}

public sealed class DetailedRunRecord
{
    public int SchemaVersion { get; set; } = 1;
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Seed { get; set; } = "";
    public string Character { get; set; } = "";
    public int Ascension { get; set; }
    public int GameMode { get; set; }
    public bool IsCustom { get; set; }
    public long StartTime { get; set; }
    public long CreatedAt { get; set; } = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
    public string BuildId { get; set; } = "";

    /// <summary>
    /// SeedReview version that wrote this record. Additive field: records created before version
    /// tracking leave it empty and are treated as coming from an older mod version.
    /// </summary>
    public string ModVersion { get; set; } = "";

    public bool Completed { get; set; }
    public bool ExplicitlySaved { get; set; }

    /// <summary>
    /// Save slot the record was created in (1-3). Additive field: records written by older
    /// versions leave it at 0 and are shown in the "未指定存档" tab.
    /// </summary>
    public int ProfileId { get; set; }

    /// <summary>
    /// True when the record was imported from an external file instead of being recorded locally.
    /// Imported records are always shown under "未指定存档", even if their start time happens to
    /// match a local history file of another save slot.
    /// </summary>
    public bool Imported { get; set; }

    /// <summary>
    /// Final outcome. Null for in-progress runs and for legacy records that predate these fields.
    /// </summary>
    public bool? Victory { get; set; }

    /// <summary>
    /// True when the run was abandoned instead of finished. See <see cref="Victory"/>.
    /// </summary>
    public bool? Abandoned { get; set; }

    /// <summary>
    /// True when this run was itself started as a SeedReview replay. Recording the source mode
    /// lets a later replay of the same run use the same mechanism again instead of switching to
    /// the other mode and producing different rewards.
    /// </summary>
    public bool IsReview { get; set; }

    /// <summary>
    /// The review mode used by this run when <see cref="IsReview"/> is true. Null for normal runs
    /// and for records written by older versions.
    /// </summary>
    public ReviewMode? ReviewMode { get; set; }

    public List<string> Acts { get; set; } = new();
    public List<string> ModifierJson { get; set; } = new();
    public List<DetailedNodeRecord> Nodes { get; set; } = new();
    public List<RngNode> EventRngNodes { get; set; } = new();
    public List<RngNode> RelicRngNodes { get; set; } = new();

    /// <summary>
    /// Room types rolled for question-mark map points, in visit order. Additive field: older
    /// records leave it empty and the plan derives the sequence from <see cref="Nodes"/>.
    /// </summary>
    public List<UnknownRoomEntry> UnknownRoomTypes { get; set; } = new();
}

public sealed class ReviewPlan
{
    /// <summary>
    /// How many extra draws the sequence-end checkpoint starts after the recorded run's last node.
    /// The last recorded node still consumed around 10-20 draws while generating its own reward,
    /// so replaying from its raw snapshot would reuse that reward.
    /// </summary>
    public const int SequenceEndDraws = 64;

    public int SchemaVersion { get; set; } = 1;
    public ReviewMode Mode { get; set; } = ReviewMode.VanillaRewards;
    public string SourceId { get; set; } = "";
    public string Seed { get; set; } = "";
    public string Character { get; set; } = "";
    public int Ascension { get; set; }
    public int GameMode { get; set; }
    public bool IsCustom { get; set; }
    public long StartTime { get; set; }
    public string BuildId { get; set; } = "";

    /// <summary>
    /// SeedReview version of the source record. Used by the review log to explain why a version
    /// warning was shown.
    /// </summary>
    public string ModVersion { get; set; } = "";

    public long CreatedAt { get; set; } = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
    public List<string> Acts { get; set; } = new();
    public List<string> ModifierJson { get; set; } = new();
    public List<CardSequence> CardSequences { get; set; } = new();
    public List<PotionSequence> PotionSequences { get; set; } = new();
    public List<EventRewardRecord> Events { get; set; } = new();
    public List<RelicRewardRecord> Relics { get; set; } = new();
    /// <summary>
    /// Initial shop stock in visit order. Only used by <see cref="ReviewMode.VanillaRewards"/>.
    /// Entries are consumed by shop ordinal so a different route still maps the first shop to the
    /// first recorded shop. <see cref="MerchantRewardRecord.Skip"/> entries occupy a slot without
    /// overriding the shop.
    /// </summary>
    public List<MerchantRewardRecord> Merchants { get; set; } = new();
    public List<SequenceAssignment> MerchantAssignments { get; set; } = new();
    public int NextMerchant { get; set; }
    public List<SequenceAssignment> MerchantRestockAssignments { get; set; } = new();
    public List<RngNodeSequence> RngSequences { get; set; } = new();

    /// <summary>
    /// Recorded question-mark room types in visit order (detailed random mode only).
    /// </summary>
    public UnknownRoomSequence UnknownRooms { get; set; } = new();

    public List<RngNode> EventRngNodes { get; set; } = new();
    public List<RngNode> RelicRngNodes { get; set; } = new();
    public List<SequenceAssignment> EventRngAssignments { get; set; } = new();
    public List<SequenceAssignment> RelicRngAssignments { get; set; } = new();
    public int NextEventRng { get; set; }
    public int NextRelicRng { get; set; }

    /// <summary>
    /// Random streams used for rooms that have no recorded replay data ("sequence end" checkpoint).
    /// Initialised from the recorded run's last node advanced by <see cref="SequenceEndDraws"/>
    /// draws, then carried forward room by room: every node that runs on this checkpoint writes
    /// its final random state back here when it is left. Persisted so a reload continues the chain.
    /// </summary>
    public RngSnapshot? SequenceEndRng { get; set; }

    /// <summary>
    /// True while the current room is running from <see cref="SequenceEndRng"/>. Its final random
    /// state is written back to the checkpoint on room exit.
    /// </summary>
    public bool SequenceEndActive { get; set; }

    /// <summary>
    /// Snapshot of the recorded run's last node (highest act/floor, then highest reward counter).
    /// Older plans only carry per-node snapshots, so the last node is derived from them.
    /// </summary>
    public RngSnapshot? LastNodeSnapshot()
    {
        RngSnapshot? best = null;
        var bestAct = -1;
        var bestFloor = -1;
        var bestCounter = -1;

        void Consider(RngNode node)
        {
            if (node.Snapshot == null || node.Snapshot.PlayerRngValues.Count == 0)
                return;
            var counter = node.Snapshot.CounterOf("Rewards", run: false);
            if (node.Act > bestAct ||
                (node.Act == bestAct && node.Floor > bestFloor) ||
                (node.Act == bestAct && node.Floor == bestFloor && counter > bestCounter))
            {
                bestAct = node.Act;
                bestFloor = node.Floor;
                bestCounter = counter;
                best = node.Snapshot;
            }
        }

        foreach (var sequence in RngSequences)
        foreach (var entry in sequence.Entries)
            Consider(entry);
        foreach (var node in EventRngNodes)
            Consider(node);
        foreach (var node in RelicRngNodes)
            Consider(node);
        return best;
    }

    /// <summary>
    /// Returns the sequence-end checkpoint, initialising it from the recorded run's last node when
    /// it has not been built yet (for example in plans written before the checkpoint existed).
    /// </summary>
    public RngSnapshot? EnsureSequenceEnd()
    {
        SequenceEndRng ??= LastNodeSnapshot()?.Advance(SequenceEndDraws);
        return SequenceEndRng;
    }

    public CardSequence? CardSequence(string key) =>
        CardSequences.FirstOrDefault(s => string.Equals(s.Key, key, StringComparison.OrdinalIgnoreCase));

    public PotionSequence? PotionSequence(string key) =>
        PotionSequences.FirstOrDefault(s => string.Equals(s.Key, key, StringComparison.OrdinalIgnoreCase));

    public RngNodeSequence? RngSequence(string key) =>
        RngSequences.FirstOrDefault(s => string.Equals(s.Key, key, StringComparison.OrdinalIgnoreCase));

    public EventRewardRecord? FindEvent(string eventId, string? optionKey) =>
        Events.FirstOrDefault(e => e.EventId == eventId &&
            (string.IsNullOrEmpty(optionKey) || e.OptionKey == optionKey));

    public RelicRewardRecord? FindRelic(string relicId) =>
        Relics.FirstOrDefault(r => r.RelicId == relicId);

    public MerchantRewardRecord? TakeMerchant(string assignmentKey)
    {
        if (MerchantAssignments.FirstOrDefault(a => a.Key == assignmentKey) is { } existing)
            return existing.Index >= 0 && existing.Index < Merchants.Count ? Merchants[existing.Index] : null;
        if (NextMerchant >= Merchants.Count)
            return null;
        var index = NextMerchant++;
        MerchantAssignments.Add(new SequenceAssignment { Key = assignmentKey, Index = index });
        return Merchants[index];
    }

    public MerchantRewardRecord? SelectedMerchant(string assignmentKey) =>
        MerchantAssignments.FirstOrDefault(a => a.Key == assignmentKey) is { } existing &&
        existing.Index >= 0 && existing.Index < Merchants.Count
            ? Merchants[existing.Index]
            : null;

    public RngNode? TakeEventRng(string eventId, string key)
    {
        if (EventRngAssignments.FirstOrDefault(a => a.Key == key) is { } existing)
            return existing.Index >= 0 && existing.Index < EventRngNodes.Count ? EventRngNodes[existing.Index] : null;
        var used = EventRngAssignments.Select(a => a.Index).ToHashSet();
        var index = -1;
        for (var i = 0; i < EventRngNodes.Count; i++)
        {
            if (!used.Contains(i) && EventRngNodes[i].ModelId == eventId)
            {
                index = i;
                break;
            }
        }
        if (index < 0)
            return null;
        EventRngAssignments.Add(new SequenceAssignment { Key = key, Index = index });
        return EventRngNodes[index];
    }

    public RngNode? TakeRelicRng(string relicId, string key)
    {
        if (RelicRngAssignments.FirstOrDefault(a => a.Key == key) is { } existing)
            return existing.Index >= 0 && existing.Index < RelicRngNodes.Count ? RelicRngNodes[existing.Index] : null;
        var used = RelicRngAssignments.Select(a => a.Index).ToHashSet();
        var index = -1;
        for (var i = 0; i < RelicRngNodes.Count; i++)
        {
            if (!used.Contains(i) && RelicRngNodes[i].ModelId == relicId)
            {
                index = i;
                break;
            }
        }
        if (index < 0)
            return null;
        RelicRngAssignments.Add(new SequenceAssignment { Key = key, Index = index });
        return RelicRngNodes[index];
    }

    public ReviewPlan CloneForNewRun()
    {
        var copy = (ReviewPlan)MemberwiseClone();
        copy.CardSequences = CardSequences.Select(s => s.CopyForNewRun()).ToList();
        copy.PotionSequences = PotionSequences.Select(s => s.CopyForNewRun()).ToList();
        copy.Events = Events.Select(e => e.CopyForNewRun()).ToList();
        copy.Relics = Relics.Select(r => r.CopyForNewRun()).ToList();
        copy.Merchants = Merchants.Select(m => m.Copy()).ToList();
        copy.MerchantAssignments = new();
        copy.NextMerchant = 0;
        copy.MerchantRestockAssignments = new();
        copy.RngSequences = RngSequences.Select(s => s.CopyForNewRun()).ToList();
        copy.UnknownRooms = UnknownRooms.CopyForNewRun();
        copy.EventRngNodes = EventRngNodes.ToList();
        copy.RelicRngNodes = RelicRngNodes.ToList();
        copy.EventRngAssignments = new();
        copy.RelicRngAssignments = new();
        copy.NextEventRng = 0;
        copy.NextRelicRng = 0;
        copy.SequenceEndActive = false;
        return copy;
    }
}

public sealed class ReviewRunState
{
    public bool Active { get; set; }
    public ReviewPlan Plan { get; set; } = new();
    public bool Completed { get; set; }
}
