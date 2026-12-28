using System.Text.Json;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Events;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Multiplayer.Game;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Saves;
using MegaCrit.Sts2.Core.Saves.Runs;
using SeedReview.Models;
using SeedReview.Review;

namespace SeedReview.Records;

internal static class RunRecorder
{
    internal static DetailedRunRecord? Current { get; private set; }
    internal static DetailedNodeRecord? CurrentNode { get; private set; }
    private static string? _currentOptionKey;
    private static string? _currentEventId;
    private static RunState? _owner;
    private static readonly HashSet<RelicModel> EventExtraRelics = new();

    /// <summary>
    /// Set while a direct-reward relic is being obtained, so rewards generated inside
    /// <c>RelicCmd.Obtain</c> are recorded against that relic instead of the room.
    /// </summary>
    internal static string? ActiveRelicRewardId { get; private set; }

    internal static void BeginRelicReward(string relicId) => ActiveRelicRewardId = relicId;

    internal static void ClearRelicReward()
    {
        ActiveRelicRewardId = null;
        EventExtraRelics.Clear();
    }

    // Review runs are recorded too: the player may want to review the review run again.
    // ReviewRuntime only controls reward/RNG overrides, not whether a detailed record exists.
    internal static bool Recording => Current != null;

    internal static void Start(RunState run)
    {
        if (!ShouldRecord(run) || !SeedReview.Config.ConfigStore.Current.AutoRecord)
            return;
        var player = run.Players.FirstOrDefault();
        if (player == null)
            return;

        Current = new DetailedRunRecord
        {
            Seed = run.Rng.StringSeed,
            Character = player.Character.Id.ToString(),
            Ascension = run.AscensionLevel,
            GameMode = (int)run.GameMode,
            IsCustom = run.IsCustomGame,
            StartTime = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
            ProfileId = CurrentProfileId(),
            BuildId = ReviewVersionGate.RawGameVersion,
            ModVersion = ReviewVersionGate.CurrentModVersion,
            IsReview = ReviewRuntime.IsActive,
            ReviewMode = ReviewRuntime.Plan?.Mode,
            Acts = run.Acts.Select(a => a.Id.ToString()).ToList(),
            ModifierJson = run.Modifiers.Select(m =>
                JsonSerializer.Serialize(m.ToSerializable(), JsonSerializationUtility.GetTypeInfo<SerializableModifier>())).ToList()
        };
        CurrentNode = null;
        _currentOptionKey = null;
        _currentEventId = null;
        _owner = run;
        ReviewLog.AttachRecord(Current);
        Log.Info($"SeedReview: detailed recording started seed={Current.Seed} character={Current.Character}.");
    }

    internal static void Resume(RunState run)
    {
        if (!ShouldRecord(run) || !SeedReview.Config.ConfigStore.Current.AutoRecord)
            return;
        Current = RecordStore.FindCurrent(run.Rng.StringSeed);
        if (Current == null)
        {
            Start(run);
            return;
        }
        Current.Completed = false;
        if (Current.ProfileId <= 0)
            Current.ProfileId = CurrentProfileId();
        // A record written before ModVersion existed must keep flagging its mixed/old snapshots
        // even after this version saves it again. The sentinel is never replaced by StampVersion.
        if (string.IsNullOrWhiteSpace(Current.ModVersion) && Current.Nodes.Count > 0)
            Current.ModVersion = ReviewVersionGate.LegacyVersion;
        if (ReviewRuntime.IsActive)
        {
            // Defensive: records written before the IsReview/ReviewMode fields existed still
            // learn their source mode when the replay is resumed.
            Current.IsReview = true;
            Current.ReviewMode = ReviewRuntime.Plan?.Mode;
        }
        CurrentNode = Current.Nodes.LastOrDefault();
        _owner = run;
        ReviewLog.AttachRecord(Current);
        Log.Info($"SeedReview: detailed recording resumed seed={Current.Seed} nodes={Current.Nodes.Count}.");
    }

    internal static void EnterRoom(RunState run, AbstractRoom room, bool restoring)
    {
        if (!Recording || restoring)
            return;
        var player = run.Players.FirstOrDefault();
        if (player == null)
            return;

        var pointType = run.CurrentMapPoint?.PointType.ToString() ?? "Unassigned";
        var roomType = room.RoomType.ToString();
        var modelId = room.ModelId?.ToString();
        var floor = run.TotalFloor;
        var act = run.CurrentActIndex + 1;
        var optionalCombat = room is CombatRoom { ParentEventId: not null } eventCombat ? eventCombat : null;
        var optionalEventOptionKey = optionalCombat == null ? null : _currentOptionKey;

        var node = Current!.Nodes.LastOrDefault(n =>
            n.Act == act && n.Floor == floor && n.RoomType == roomType && n.ModelId == modelId);
        if (node == null)
        {
            node = new DetailedNodeRecord
            {
                Act = act,
                Floor = floor,
                MapPointType = pointType,
                RoomType = roomType,
                ModelId = modelId,
                Snapshot = RngSnapshot.Capture(run, player),
                Deck = player.Deck.Cards.Select(c => CardRef.From(c.ToSerializable())).ToList(),
                Relics = player.Relics.Select(r => r.Id.ToString()).ToList()
            };
            Current.Nodes.Add(node);
        }

        if (optionalCombat != null)
        {
            node.IsOptionalEventCombat = true;
            node.RegularRewardsCancelled = !optionalCombat.Encounter.ShouldGiveRewards;
            if (!string.IsNullOrWhiteSpace(optionalEventOptionKey))
                node.OptionalEventOptionKey = optionalEventOptionKey;
        }

        CurrentNode = node;
        _currentOptionKey = null;

        if (room is EventRoom eventRoom)
        {
            _currentEventId = eventRoom.ModelId.ToString();

            if (Current.EventRngNodes.All(n => n.ModelId != _currentEventId || n.Floor != floor))
            {
                Current.EventRngNodes.Add(new RngNode
                {
                    Act = act,
                    Floor = floor,
                    MapPointType = pointType,
                    RoomType = roomType,
                    ModelId = _currentEventId,
                    Snapshot = RngSnapshot.Capture(run, player)
                });
            }
        }
        else
        {
            _currentEventId = null;
        }
    }

    /// <summary>
    /// Called after the event synchronizer has created the mutable event for each player. The event
    /// options are not available yet in <see cref="EnterRoom"/> (the room enters before
    /// <c>EventSynchronizer.BeginEvent</c>), so they are recorded here.
    /// </summary>
    internal static void EnterEvent(EventModel localEvent)
    {
        if (!Recording || CurrentNode == null)
            return;
        var eventId = localEvent.Id.ToString();
        if (CurrentNode.ModelId != eventId)
            return;

        foreach (var option in localEvent.CurrentOptions)
        {
            var key = option.Title?.LocEntryKey ?? option.TextKey;
            var record = CurrentNode.EventOptions.FirstOrDefault(o => o.OptionKey == key);
            if (record == null)
                CurrentNode.EventOptions.Add(new EventOptionRecord { OptionKey = key });
        }
    }

    internal static void ChooseOption(EventOption option)
    {
        if (!Recording || CurrentNode == null)
            return;
        var key = option.Title?.LocEntryKey ?? option.TextKey;
        var record = CurrentNode.EventOptions.FirstOrDefault(o => o.OptionKey == key);
        if (record == null)
        {
            record = new EventOptionRecord { OptionKey = key };
            CurrentNode.EventOptions.Add(record);
        }
        record.WasChosen = true;
        _currentOptionKey = key;
    }

    internal static void CardReward(RewardGroup group, string? relicId = null, bool eventExtra = false)
    {
        if (!Recording || CurrentNode == null || group.Cards.Count == 0)
            return;
        if (relicId != null)
        {
            RelicTrigger(relicId).CardGroups.Add(group);
            return;
        }
        if (eventExtra)
        {
            EventExtraOption().CardGroups.Add(group);
            return;
        }
        var option = FindOption();
        if (option != null)
            option.CardGroups.Add(group);
        else
            CurrentNode.CardRewards.Add(group);
    }

    internal static void SpecialCardReward(CardRef card, bool eventExtra)
    {
        var group = new RewardGroup();
        group.Cards.Add(card);
        CardReward(group, eventExtra: eventExtra);
    }

    internal static void PotionReward(PotionSlot slot, string? relicId = null, bool eventExtra = false)
    {
        if (!Recording || CurrentNode == null)
            return;
        if (relicId != null)
        {
            RelicTrigger(relicId).PotionSlots.Add(slot);
            return;
        }
        if (eventExtra)
        {
            EventExtraOption().PotionSlots.Add(slot);
            return;
        }
        var option = FindOption();
        if (option != null)
            option.PotionSlots.Add(slot);
        else
            CurrentNode.PotionRewards.Add(slot);
    }

    private static RelicRewardTrigger RelicTrigger(string relicId)
    {
        var trigger = CurrentNode!.RelicTriggers.FirstOrDefault(t => t.RelicId == relicId);
        if (trigger == null)
        {
            trigger = new RelicRewardTrigger { RelicId = relicId };
            CurrentNode.RelicTriggers.Add(trigger);
        }
        return trigger;
    }

    internal static void MarkEventExtraRelic(RelicModel relic, bool eventExtra)
    {
        if (eventExtra)
            EventExtraRelics.Add(relic);
        else
            EventExtraRelics.Remove(relic);
    }

    internal static void RelicReward(RelicModel relic, RunState run, Player player)
    {
        if (!Recording || CurrentNode == null)
            return;
        var relicId = relic.Id.ToString();
        if (!CurrentNode.RelicRewards.Contains(relicId))
            CurrentNode.RelicRewards.Add(relicId);
        if (EventExtraRelics.Remove(relic))
        {
            var option = EventExtraOption();
            if (!option.Relics.Contains(relicId))
                option.Relics.Add(relicId);
        }

        if (Current!.RelicRngNodes.All(n => n.ModelId != relicId || n.Floor != run.TotalFloor))
        {
            Current.RelicRngNodes.Add(new RngNode
            {
                Act = run.CurrentActIndex + 1,
                Floor = run.TotalFloor,
                MapPointType = run.CurrentMapPoint?.PointType.ToString() ?? "Unassigned",
                RoomType = run.CurrentRoom?.RoomType.ToString() ?? "",
                ModelId = relicId,
                Snapshot = RngSnapshot.Capture(run, player)
            });
        }
    }

    internal static void Merchant(RunState run, IReadOnlyList<CardRef> cards, IReadOnlyList<string> potions,
        IReadOnlyList<string> relics)
    {
        if (!Recording || CurrentNode == null)
            return;
        CurrentNode.Merchant = new MerchantRewardRecord
        {
            Act = CurrentNode.Act,
            Floor = CurrentNode.Floor,
            MapPointType = CurrentNode.MapPointType,
            RoomType = CurrentNode.RoomType,
            Cards = cards.ToList(),
            Potions = potions.ToList(),
            Relics = relics.ToList(),
            Restocks = CurrentNode.Merchant?.Restocks.ToList() ?? new()
        };
    }

    internal static void MerchantRestock(string kind, uint entryId, CardRef? card = null,
        string? potionId = null, string? relicId = null)
    {
        if (!Recording || CurrentNode == null)
            return;
        CurrentNode.Merchant ??= new MerchantRewardRecord
        {
            Act = CurrentNode.Act,
            Floor = CurrentNode.Floor,
            MapPointType = CurrentNode.MapPointType,
            RoomType = CurrentNode.RoomType
        };
        var ordinal = CurrentNode.Merchant.Restocks.Count(r =>
            r.Kind == kind && r.EntryId == entryId);
        CurrentNode.Merchant.Restocks.Add(new MerchantRestockRecord
        {
            Kind = kind,
            EntryId = entryId,
            Ordinal = ordinal,
            Card = card,
            PotionId = potionId,
            RelicId = relicId
        });
    }

    internal static void OnSave(RunState run, SerializableRun save)
    {
        // Loading a save rewrites NumReloads before InitializeSavedRun / Resume. At that point
        // Current still belongs to the previous in-memory RunState; writing it would leak unsaved
        // rewards into the record that is about to be resumed.
        if (!Recording || !ReferenceEquals(_owner, run))
            return;
        Current!.StartTime = save.StartTime;
        Current.Seed = save.SerializableRng?.Seed ?? Current.Seed;
        if (Current.ProfileId <= 0)
            Current.ProfileId = CurrentProfileId();
        StampVersion(Current);
        RecordStore.Save(Current);
    }

    /// <summary>
    /// Records the room type rolled for a question-mark map point. Called right after
    /// <c>UnknownMapPointOdds.Roll</c>, so review runs also record the type they forced and stay
    /// replayable.
    /// </summary>
    internal static void UnknownRoomType(RunState run, string roomType)
    {
        if (!Recording || string.IsNullOrWhiteSpace(roomType))
            return;
        var act = run.CurrentActIndex + 1;
        // The history entry is appended after the roll, so the upcoming floor is TotalFloor + 1.
        var floor = run.TotalFloor + 1;
        if (Current!.UnknownRoomTypes.Any(e => e.Act == act && e.Floor == floor))
            return;
        Current.UnknownRoomTypes.Add(new UnknownRoomEntry
        {
            Act = act,
            Floor = floor,
            RoomType = roomType
        });
    }

    internal static void Finish(SerializableRun save, bool victory, bool abandoned)
    {
        var record = ResolveForSave(save);
        if (record == null)
        {
            Reset();
            return;
        }

        record.StartTime = save.StartTime;
        record.Seed = save.SerializableRng?.Seed ?? record.Seed;
        StampVersion(record);
        record.Completed = true;
        record.Victory = victory;
        record.Abandoned = abandoned;
        if (record.ProfileId <= 0)
            record.ProfileId = CurrentProfileId();
        RecordStore.Save(record);
        var fromDisk = !ReferenceEquals(record, Current);
        Log.Info($"SeedReview: detailed recording finished seed={record.Seed} nodes={record.Nodes.Count} " +
                 $"victory={victory} abandoned={abandoned} source={(fromDisk ? "disk" : "memory")}.");
        Reset();
    }

    /// <summary>
    /// The main menu's Abandon Run path has no live <see cref="RunState"/> and may run after a
    /// restart, so fall back to the unfinished record that was written by the last autosave.
    /// </summary>
    private static DetailedRunRecord? ResolveForSave(SerializableRun save)
    {
        if (Current != null && (string.IsNullOrWhiteSpace(Current.Seed) || Current.Seed == save.SerializableRng?.Seed))
            return Current;
        var seed = save.SerializableRng?.Seed;
        return string.IsNullOrWhiteSpace(seed) ? null : RecordStore.FindOpen(seed, save.StartTime);
    }

    private static void Reset()
    {
        Current = null;
        CurrentNode = null;
        _currentOptionKey = null;
        _currentEventId = null;
        _owner = null;
        EventExtraRelics.Clear();
    }

    /// <summary>
    /// Stamps the versions that produced the RNG snapshots. Only fills empty fields: a record that
    /// started on an older game/mod version and is resumed after an update keeps the original
    /// version, so the review still warns that its snapshots may no longer replay correctly.
    /// </summary>
    private static void StampVersion(DetailedRunRecord record)
    {
        if (string.IsNullOrWhiteSpace(record.BuildId))
            record.BuildId = ReviewVersionGate.RawGameVersion;
        if (string.IsNullOrWhiteSpace(record.ModVersion))
            record.ModVersion = ReviewVersionGate.CurrentModVersion;
    }

    private static int CurrentProfileId()
    {
        try
        {
            return SaveManager.Instance?.CurrentProfileId ?? 0;
        }
        catch
        {
            // Profile may not be initialized yet (for example during early startup).
            return 0;
        }
    }

    private static EventOptionRecord EventExtraOption()
    {
        var key = !string.IsNullOrWhiteSpace(CurrentNode?.OptionalEventOptionKey)
            ? CurrentNode!.OptionalEventOptionKey
            : _currentOptionKey ?? "";
        var option = CurrentNode!.EventOptions.FirstOrDefault(o => o.OptionKey == key);
        if (option == null)
        {
            option = new EventOptionRecord { OptionKey = key, WasChosen = true };
            CurrentNode.EventOptions.Add(option);
        }
        option.WasChosen = true;
        return option;
    }

    private static EventOptionRecord? FindOption()
    {
        if (CurrentNode == null || _currentOptionKey == null)
            return null;
        return CurrentNode.EventOptions.FirstOrDefault(o => o.OptionKey == _currentOptionKey);
    }

    private static bool ShouldRecord(RunState run) =>
        run.GameMode is GameMode.Standard or GameMode.Dread &&
        run.Players.Count == 1 &&
        RunManager.Instance?.NetService?.Type == MegaCrit.Sts2.Core.Multiplayer.Game.NetGameType.Singleplayer;
}
