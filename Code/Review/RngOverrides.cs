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
                return;
            Apply(run, player, node.Snapshot);
            ReviewLog.Override(run, "event_rng", null, eventId, "事件随机数覆写");
            ReviewRuntime.Persist(run);
            return;
        }

        var category = ReviewRuntime.CategoryForRoom(room, run.CurrentMapPoint?.PointType);
        if (category.Length == 0)
            return;
        var sequence = plan.RngSequence(category);
        var rngNode = sequence?.Take(key);
        if (rngNode == null)
            return;

        Apply(run, player, rngNode.Snapshot);
        ReviewLog.Override(run, "room_rng", null, $"{category}@{rngNode.Floor}", "节点随机数覆写");
        ReviewRuntime.Persist(run);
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
        Apply(run, player, node.Snapshot);
        ReviewLog.Override(run, "relic_rng", null, relicId, "遗物获取前随机数覆写");
        ReviewRuntime.Persist(run);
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
