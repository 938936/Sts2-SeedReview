namespace SeedReview.Review;

/// <summary>
/// Relics that hand out card/potion rewards directly, so their rewards can be replayed by
/// identity instead of relying on the reward random streams.
/// </summary>
internal static class DirectRewardRelics
{
    /// <summary>
    /// Relics that offer a reward set through <c>RewardsCmd.OfferCustom</c> while being obtained.
    /// Their rewards can be tagged and replayed by identity.
    /// </summary>
    public static readonly HashSet<string> OffersRewards =
    [
        "GLASS_EYE", "KALEIDOSCOPE", "LOST_COFFER", "ORRERY", "CAULDRON"
    ];

    /// <summary>
    /// Relics whose reward table is rebuilt from run history (they grant cards, potions or a
    /// selection while being obtained).
    /// </summary>
    public static readonly HashSet<string> UponPickup =
    [
        "ASTROLABE", "GLASS_EYE", "SEA_GLASS", "KALEIDOSCOPE", "LOST_COFFER",
        "PHIAL_HOLSTER", "ALCHEMICAL_COFFER"
    ];

    /// <summary>
    /// Relics that can grant rewards several times during a run. Each trigger consumes the next
    /// entry of that relic's reward sequence.
    /// </summary>
    public static readonly HashSet<string> Repeated =
    [
        // Adds 2 potion rewards whenever the player heals at a rest site.
        "TINY_MAILBOX",
        // Adds a 3-card reward whenever the player heals at a rest site.
        "DREAM_CATCHER"
    ];

    public static bool OffersRewardSet(string relicId) => OffersRewards.Contains(Name(relicId));

    public static bool IsUponPickup(string relicId) => UponPickup.Contains(Name(relicId));

    public static bool IsRepeated(string relicId) => Repeated.Contains(Name(relicId));

    public static bool IsDirectReward(string relicId) =>
        IsUponPickup(relicId) || IsRepeated(relicId) || OffersRewardSet(relicId);

    private static string Name(string relicId) => relicId.Split('.')[^1];
}
