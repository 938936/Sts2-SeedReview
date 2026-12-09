using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Map;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;
using STS2RitsuLib.RunData;
using SeedReview.Models;

namespace SeedReview.Review;

internal static class ReviewRuntime
{
    internal static ReviewPlan? PendingPlan { get; set; }
    internal static ReviewRunState? Active { get; private set; }
    internal static RunSavedData<ReviewRunState>? Slot { get; set; }

    internal static ReviewPlan? Plan => Active is { Active: true } ? Active.Plan : null;
    internal static bool IsActive => Plan != null;

    internal static void Pending(ReviewPlan plan)
    {
        PendingPlan = plan;
        Log.Info($"SeedReview: prepared review plan {plan.SourceId} mode={plan.Mode} seed={plan.Seed}.");
    }

    internal static void Activate(RunState run)
    {
        if (PendingPlan == null)
            return;
        Active = new ReviewRunState
        {
            Active = true,
            Plan = PendingPlan.CloneForNewRun()
        };
        PendingPlan = null;
        // Plans written before the sequence-end checkpoint existed still need one; computing it
        // here also keeps the value in the run save from the very first room.
        Active.Plan.EnsureSequenceEnd();
        Persist(run);
        Log.Info($"SeedReview: review run activated seed={run.Rng.StringSeed} mode={Active.Plan.Mode}.");
    }

    internal static void Restore(RunState run)
    {
        if (Slot?.TryGet(run, out var state) == true && state.Active)
        {
            Active = state;
            Active.Plan.EnsureSequenceEnd();
            Log.Info($"SeedReview: review state restored seed={run.Rng.StringSeed} mode={state.Plan.Mode}.");
        }
    }

    internal static void Persist(RunState? run)
    {
        if (run == null || Active == null || Slot == null)
            return;
        Slot.Set(run, Active);
    }

    internal static void Finish()
    {
        Active = null;
        PendingPlan = null;
    }

    internal static string RoomKey(RunState run, AbstractRoom? room)
    {
        var point = run.CurrentMapPoint;
        var pointType = point?.PointType.ToString() ?? "Unassigned";
        var roomType = room?.RoomType.ToString() ?? "None";
        var modelId = room?.ModelId?.ToString() ?? "";
        return $"{run.CurrentActIndex}:{run.TotalFloor}:{pointType}:{roomType}:{modelId}";
    }

    internal static int NextOrdinal(IEnumerable<SequenceAssignment> assignments, string roomKey)
    {
        var prefix = roomKey + ":";
        return assignments.Count(a => a.Key.StartsWith(prefix, StringComparison.Ordinal));
    }

    internal static string AssignKey(string roomKey, string kind, int ordinal) => $"{roomKey}:{kind}:{ordinal}";

    internal static string CategoryForRoom(AbstractRoom? room, MapPointType? pointType)
    {
        if (pointType.HasValue)
        {
            var category = PlanBuilder.CategoryOf(pointType.Value, room?.RoomType ?? RoomType.Unassigned);
            if (category != null)
                return category;
        }
        return room?.RoomType switch
        {
            RoomType.Monster => "Monster",
            RoomType.Elite => "Elite",
            RoomType.Boss => "Boss",
            RoomType.Shop => "Shop",
            RoomType.Treasure => "Treasure",
            _ => ""
        };
    }

    internal static Player? Player(RunState run) => run.Players.FirstOrDefault();

    internal static bool HasWhiteBeastStatue(Player player) =>
        player.Relics.Any(r => r.Id.Entry == "WHITE_BEAST_STATUE");
}
