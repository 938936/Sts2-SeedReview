using System.Runtime.CompilerServices;
using MegaCrit.Sts2.Core.Rewards;

namespace SeedReview.Review;

/// <summary>
/// Remembers which relic produced a reward instance. Rest site relics (Dream Catcher, Tiny Mailbox)
/// add their rewards through <c>Hook.ModifyRestSiteHealRewards</c>, so the reward object itself
/// carries no source information; the hook patch tags the newly added rewards here.
/// </summary>
internal static class RelicRewardSource
{
    private static readonly ConditionalWeakTable<Reward, string> Sources = new();

    internal static void Tag(Reward reward, string relicId) => Sources.AddOrUpdate(reward, relicId);

    internal static string? SourceOf(Reward? reward) =>
        reward != null && Sources.TryGetValue(reward, out var relicId) ? relicId : null;
}
