using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Entities.Rngs;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Saves;
using MegaCrit.Sts2.Core.Saves.Runs;
using SeedReview.Models;

namespace SeedReview.Review;

internal static class RngOverrides
{
    internal static void ApplyForRoom(RunState run, AbstractRoom room, bool restoring)
    {
        var plan = ReviewRuntime.Plan;
        if (plan == null || plan.Mode != ReviewMode.DetailedRandom || restoring)
            return;
        var player = ReviewRuntime.Player(run);
        if (player == null)
            return;

        var key = ReviewRuntime.RoomKey(run, room);
        if (room is EventRoom eventRoom)
        {
            if (eventRoom.ModelId.Entry == "CRYSTAL_SPHERE")
                return;
            var eventId = eventRoom.ModelId.ToString();
            var node = plan.TakeEventRng(eventId, key + ":event");
            if (node == null)
            {
                ApplySequenceEnd(run, player, eventId, "事件未在原记录中");
                return;
            }
            RollbackOptionalEventCombat(run, node);
            RememberSequenceEndBeforeReplay(run, player, eventId);
            Apply(run, player, node.Snapshot);
            ReviewLog.Override(run, "event_rng", null, eventId, "事件随机数覆写");
            ReviewRuntime.Persist(run);
            return;
        }

        var category = ReviewRuntime.CategoryForRoom(room, run.CurrentMapPoint?.PointType);
        if (category.Length == 0)
        {
            // Rooms without a reward sequence (rest sites, treasure, map) still join the
            // checkpoint chain so their random consumption carries over to the next room.
            ApplySequenceEnd(run, player, room.RoomType.ToString(), "该房间不覆写随机数");
            return;
        }
        if (room is CombatRoom { ParentEventId: not null } optionalCombat &&
            !optionalCombat.Encounter.ShouldGiveRewards)
        {
            // Events such as Battleworn Dummy still have event-specific rewards after combat, but
            // no regular room-end rewards. Keep the regular combat sequence untouched in that case.
            ReviewLog.Override(run, "event_combat_rewards_cancelled", null, optionalCombat.ModelId.ToString(),
                "可选事件战斗没有常规奖励，保持战斗随机数序列不变");
            return;
        }

        var sequence = plan.RngSequence(category);
        var rngNode = sequence?.Take(key);
        if (rngNode == null)
        {
            ApplySequenceEnd(run, player, category, "随机数序列已耗尽");
            return;
        }

        RememberSequenceEndBeforeReplay(run, player, $"{category}@{rngNode.Floor}");
        Apply(run, player, rngNode.Snapshot);
        ReviewLog.Override(run, "room_rng", null, $"{category}@{rngNode.Floor}", "节点随机数覆写");
        ReviewRuntime.Persist(run);
    }

    /// <summary>
    /// A post-combat save can restore the player to the parent event before the fight was chosen.
    /// Re-entering that event must release the earlier optional-combat assignments; choosing the
    /// non-combat option then leaves the regular sequence at the same node, while choosing combat
    /// again assigns it afresh. Restoring a pre-finished combat does not pass through this path.
    /// </summary>
    private static void RollbackOptionalEventCombat(RunState run, RngNode recordedEvent)
    {
        var plan = ReviewRuntime.Plan;
        if (plan == null)
            return;
        var changed = false;
        foreach (var sequence in plan.RngSequences)
        {
            for (var i = 0; i < sequence.Entries.Count; i++)
            {
                var candidate = sequence.Entries[i];
                if (!candidate.IsOptionalEventCombat || candidate.Act != recordedEvent.Act ||
                    candidate.Floor != recordedEvent.Floor ||
                    !sequence.Assignments.Any(a => a.Index == i))
                    continue;
                if (!sequence.ReleaseAt(i))
                    continue;

                changed = true;
                var releasedCards = ReleaseCardRange(plan.CardSequence(sequence.Key),
                    sequence.Entries, i, candidate.CardSequenceIndex);
                var releasedPotions = ReleasePotionRange(plan.PotionSequence(sequence.Key),
                    sequence.Entries, i, candidate.PotionSequenceIndex);
                ReviewLog.Override(run, "event_combat_rng_rollback", candidate.ModelId, null,
                    "读档后重新进入事件，撤销此前的可选战斗分配", new Dictionary<string, string>
                    {
                        ["sequence"] = sequence.Key,
                        ["recorded_act"] = candidate.Act.ToString(),
                        ["recorded_floor"] = candidate.Floor.ToString(),
                        ["released_cards"] = releasedCards.ToString(),
                        ["released_potions"] = releasedPotions.ToString(),
                        ["next"] = sequence.Next.ToString()
                    });
            }
        }
        if (changed)
            ReviewRuntime.Persist(run);
    }

    private static int ReleaseCardRange(CardSequence? rewards, List<RngNode> nodes, int nodeIndex,
        int mappedStart)
    {
        if (rewards == null)
            return 0;
        var (start, end) = RewardRange(nodes, nodeIndex, mappedStart, rewards.Entries.Count, card: true);
        var released = 0;
        for (var i = start; i < end; i++)
            if (rewards.ReleaseAt(i))
                released++;
        return released;
    }

    private static int ReleasePotionRange(PotionSequence? rewards, List<RngNode> nodes, int nodeIndex,
        int mappedStart)
    {
        if (rewards == null)
            return 0;
        var (start, end) = RewardRange(nodes, nodeIndex, mappedStart, rewards.Entries.Count, card: false);
        var released = 0;
        for (var i = start; i < end; i++)
            if (rewards.ReleaseAt(i))
                released++;
        return released;
    }

    private static (int Start, int End) RewardRange(List<RngNode> nodes, int nodeIndex,
        int mappedStart, int rewardCount, bool card)
    {
        var start = mappedStart >= 0 ? mappedStart : nodeIndex;
        if (nodeIndex + 1 >= nodes.Count)
            return (start, rewardCount);
        var next = card ? nodes[nodeIndex + 1].CardSequenceIndex : nodes[nodeIndex + 1].PotionSequenceIndex;
        return (start, next >= 0 ? next : start + 1);
    }

    /// <summary>
    /// Called right before a recorded snapshot is applied. If the room was running on the
    /// sequence-end checkpoint, remember where it got to before the replay rewinds the streams and
    /// stop the room from writing the rewound state back on exit. Without this a recorded relic
    /// (for example a treasure chest relic) would pull the checkpoint back into the recorded
    /// region, and every following room would replay the recorded run's later rewards again.
    /// </summary>
    private static void RememberSequenceEndBeforeReplay(RunState run, Player player, string subject)
    {
        var plan = ReviewRuntime.Plan;
        if (plan == null || !plan.SequenceEndActive)
            return;
        plan.SequenceEndRng = RngSnapshot.Capture(run, player);
        plan.SequenceEndActive = false;
        ReviewLog.Override(run, "sequence_end_hold", null, subject,
            "录制节点回退前保留序列结束随机数", Counters(plan.SequenceEndRng));
        ReviewRuntime.Persist(run);
    }

    /// <summary>
    /// Applies the "sequence end" checkpoint to a room that has no recorded replay data, so its
    /// rewards no longer walk through the recorded run's later positions.
    /// </summary>
    private static void ApplySequenceEnd(RunState run, Player player, string subject, string note)
    {
        var plan = ReviewRuntime.Plan;
        if (plan == null)
            return;
        var snapshot = plan.EnsureSequenceEnd();
        if (snapshot == null)
            return;

        plan.SequenceEndActive = true;
        Apply(run, player, snapshot);
        ReviewLog.Override(run, "sequence_end", null, subject, $"{note}，使用序列结束随机数",
            Counters(snapshot));
        ReviewRuntime.Persist(run);
    }

    /// <summary>
    /// Fills the sequence-end checkpoint with the random state the room reached before it was
    /// left. Runs on room exit, i.e. before the next room's own overwrite.
    /// </summary>
    internal static void OnRoomExit()
    {
        var plan = ReviewRuntime.Plan;
        if (plan == null || plan.Mode != ReviewMode.DetailedRandom || !plan.SequenceEndActive)
            return;

        var run = RunManager.Instance?.DebugOnlyGetState();
        plan.SequenceEndActive = false;
        var player = run == null ? null : ReviewRuntime.Player(run);
        if (run == null || player == null)
            return;

        var snapshot = MergeForward(plan.SequenceEndRng, RngSnapshot.Capture(run, player));
        plan.SequenceEndRng = snapshot;
        ReviewRuntime.Persist(run);
        ReviewLog.Override(run, "sequence_end_capture", null, $"floor {run.TotalFloor}",
            "回填序列结束随机数", Counters(snapshot));
    }

    /// <summary>
    /// Keeps the checkpoint monotonic: a stream whose captured counter is behind the checkpoint
    /// keeps the checkpoint state. The checkpoint must never move back into the recorded region,
    /// otherwise the following rooms replay the recorded run's later rewards again.
    /// </summary>
    private static RngSnapshot MergeForward(RngSnapshot? checkpoint, RngSnapshot captured)
    {
        if (checkpoint == null)
            return captured;
        var keepOldRewards = checkpoint.CounterOf("Rewards", run: false) >
                             captured.CounterOf("Rewards", run: false);
        var merged = new RngSnapshot
        {
            CardRarityOdds = keepOldRewards ? checkpoint.CardRarityOdds : captured.CardRarityOdds,
            PotionRewardOdds = keepOldRewards ? checkpoint.PotionRewardOdds : captured.PotionRewardOdds
        };
        MergeStreams(checkpoint.PlayerRngKeys, checkpoint.PlayerRngValues,
            captured.PlayerRngKeys, captured.PlayerRngValues, merged.PlayerRngKeys, merged.PlayerRngValues);
        MergeStreams(checkpoint.RunRngKeys, checkpoint.RunRngValues,
            captured.RunRngKeys, captured.RunRngValues, merged.RunRngKeys, merged.RunRngValues);
        return merged;
    }

    private static void MergeStreams(List<string> oldKeys, List<RngStateDto> oldValues,
        List<string> newKeys, List<RngStateDto> newValues,
        List<string> targetKeys, List<RngStateDto> targetValues)
    {
        foreach (var key in newKeys.Distinct())
        {
            var newIndex = newKeys.IndexOf(key);
            if (newIndex < 0 || newIndex >= newValues.Count)
                continue;
            var oldIndex = oldKeys.IndexOf(key);
            var useOld = oldIndex >= 0 && oldIndex < oldValues.Count &&
                         oldValues[oldIndex].Counter > newValues[newIndex].Counter;
            targetKeys.Add(key);
            targetValues.Add(useOld ? oldValues[oldIndex] : newValues[newIndex]);
        }
    }

    private static Dictionary<string, string>? Counters(RngSnapshot snapshot)
    {
        if (snapshot.PlayerRngKeys.Count == 0 && snapshot.RunRngKeys.Count == 0)
            return null;
        var details = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var i = 0; i < snapshot.PlayerRngKeys.Count && i < snapshot.PlayerRngValues.Count; i++)
            details[snapshot.PlayerRngKeys[i]] = snapshot.PlayerRngValues[i].Counter.ToString();
        for (var i = 0; i < snapshot.RunRngKeys.Count && i < snapshot.RunRngValues.Count; i++)
            details["run:" + snapshot.RunRngKeys[i]] = snapshot.RunRngValues[i].Counter.ToString();
        return details;
    }

    internal static void ApplyForRelic(RunState run, Player player, string relicId)
    {
        var plan = ReviewRuntime.Plan;
        if (plan == null || plan.Mode != ReviewMode.DetailedRandom)
            return;
        var key = $"{run.CurrentActIndex}:{run.TotalFloor}:relic:{relicId}";
        var node = plan.TakeRelicRng(relicId, key);
        if (node == null)
            return;
        RememberSequenceEndBeforeReplay(run, player, relicId);
        Apply(run, player, node.Snapshot);
        ReviewLog.Override(run, "relic_rng", null, relicId, "遗物获取前随机数覆写");
        ReviewRuntime.Persist(run);
    }

    /// <summary>
    /// Restores only the question-mark room-type stream. Called before the room type is rolled,
    /// never at room entry, so the roll itself consumes the restored stream (which keeps the
    /// sequence-end checkpoint advancing instead of rolling the same value forever).
    /// </summary>
    internal static void ApplyRoomType(RunState run, Player player, RngSnapshot snapshot)
    {
        try
        {
            var runRng = new SerializableRunRngSet { Seed = run.Rng.StringSeed };
            for (var i = 0; i < snapshot.RunRngKeys.Count && i < snapshot.RunRngValues.Count; i++)
            {
                if (!Enum.TryParse<RunRngType>(snapshot.RunRngKeys[i], out var key))
                    continue;
                if (!RewardRngPolicy.RoomTypeRngKeys.Contains(key))
                    continue;
                runRng.Rngs[key] = snapshot.RunRngValues[i].ToSerializable();
            }
            run.Rng.LoadFromSerializable(runRng);
        }
        catch (Exception error)
        {
            Log.Warn($"SeedReview: room-type RNG override failed: {error}");
        }
    }

    private static void Apply(RunState run, Player player, RngSnapshot snapshot)
    {
        try
        {
            var playerRng = new SerializablePlayerRngSet { Seed = player.PlayerRng.Seed };
            for (var i = 0; i < snapshot.PlayerRngKeys.Count && i < snapshot.PlayerRngValues.Count; i++)
            {
                if (!Enum.TryParse<PlayerRngType>(snapshot.PlayerRngKeys[i], out var key))
                    continue;
                if (!RewardRngPolicy.PlayerRngKeys.Contains(key))
                    continue;
                playerRng.Rngs[key] = snapshot.PlayerRngValues[i].ToSerializable();
            }
            player.PlayerRng.LoadFromSerializable(playerRng);

            var runRng = new SerializableRunRngSet { Seed = run.Rng.StringSeed };
            for (var i = 0; i < snapshot.RunRngKeys.Count && i < snapshot.RunRngValues.Count; i++)
            {
                if (!Enum.TryParse<RunRngType>(snapshot.RunRngKeys[i], out var key))
                    continue;
                if (!RewardRngPolicy.RunRngKeys.Contains(key))
                    continue;
                runRng.Rngs[key] = snapshot.RunRngValues[i].ToSerializable();
            }
            run.Rng.LoadFromSerializable(runRng);

            player.PlayerOdds.LoadFromSerializable(new SerializablePlayerOddsSet
            {
                CardRarityOddsValue = snapshot.CardRarityOdds,
                PotionRewardOddsValue = snapshot.PotionRewardOdds
            });
        }
        catch (Exception error)
        {
            Log.Warn($"SeedReview: RNG override failed: {error}");
        }
    }
}
