using System.Text.Json;
using MegaCrit.Sts2.Core.Debug;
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

    internal static bool Recording => Current != null && !ReviewRuntime.IsActive && ReviewRuntime.PendingPlan == null;

    internal static void Start(RunState run)
    {
        if (ReviewRuntime.IsActive || ReviewRuntime.PendingPlan != null)
            return;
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
            Acts = run.Acts.Select(a => a.Id.ToString()).ToList(),
            ModifierJson = run.Modifiers.Select(m =>
                JsonSerializer.Serialize(m.ToSerializable(), JsonSerializationUtility.GetTypeInfo<SerializableModifier>())).ToList()
        };
        CurrentNode = null;
        _currentOptionKey = null;
        _currentEventId = null;
        Log.Info($"SeedReview: detailed recording started seed={Current.Seed} character={Current.Character}.");
    }

    internal static void Resume(RunState run)
    {
        if (ReviewRuntime.IsActive || ReviewRuntime.PendingPlan != null)
            return;
        if (!ShouldRecord(run) || !SeedReview.Config.ConfigStore.Current.AutoRecord)
            return;
        Current = RecordStore.FindCurrent(run.Rng.StringSeed);
        if (Current == null)
        {
            Start(run);
            return;
        }
        Current.Completed = false;
        CurrentNode = Current.Nodes.LastOrDefault();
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

        CurrentNode = node;
        _currentOptionKey = null;

        if (room is EventRoom eventRoom)
        {
            _currentEventId = eventRoom.ModelId.ToString();
            var local = eventRoom.LocalMutableEvent;
            if (local != null)
            {
                foreach (var option in local.CurrentOptions)
                {
                    var key = option.Title?.LocEntryKey ?? option.TextKey;
                    var record = node.EventOptions.FirstOrDefault(o => o.OptionKey == key);
                    if (record == null)
                        node.EventOptions.Add(new EventOptionRecord { OptionKey = key });
                }
            }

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

    internal static void CardReward(RewardGroup group)
    {
        if (!Recording || CurrentNode == null || group.Cards.Count == 0)
            return;
        var option = FindOption();
        if (option != null)
            option.CardGroups.Add(group);
        else
            CurrentNode.CardRewards.Add(group);
    }

    internal static void PotionReward(PotionSlot slot)
    {
        if (!Recording || CurrentNode == null)
            return;
        var option = FindOption();
        if (option != null)
            option.PotionSlots.Add(slot);
        else
            CurrentNode.PotionRewards.Add(slot);
    }

    internal static void RelicReward(string relicId, RunState run, Player player)
    {
        if (!Recording || CurrentNode == null)
            return;
        if (!CurrentNode.RelicRewards.Contains(relicId))
            CurrentNode.RelicRewards.Add(relicId);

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

    internal static void Merchant(RunState run, IReadOnlyList<CardRef> cards, IReadOnlyList<string> potions)
    {
        if (!Recording || CurrentNode == null)
            return;
        CurrentNode.Merchant = new MerchantRewardRecord
        {
            Cards = cards.ToList(),
            Potions = potions.ToList()
        };
    }

    internal static void OnSave(RunState run, SerializableRun save)
    {
        if (!Recording)
            return;
        Current!.StartTime = save.StartTime;
        Current.Seed = save.SerializableRng?.Seed ?? Current.Seed;
        Current.BuildId = ReleaseInfoManager.Instance.ReleaseInfo?.Version ?? "";
        RecordStore.Save(Current);
    }

    internal static void Finish(RunState run, SerializableRun save, bool victory, bool abandoned)
    {
        if (!Recording)
            return;
        Current!.StartTime = save.StartTime;
        Current.Seed = save.SerializableRng?.Seed ?? Current.Seed;
        Current.BuildId = ReleaseInfoManager.Instance.ReleaseInfo?.Version ?? "";
        Current.Completed = true;
        RecordStore.Save(Current);
        Log.Info($"SeedReview: detailed recording finished seed={Current.Seed} nodes={Current.Nodes.Count} victory={victory} abandoned={abandoned}.");
        Current = null;
        CurrentNode = null;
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
