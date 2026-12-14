using MegaCrit.Sts2.Core.Debug;
using MegaCrit.Sts2.Core.Modding;

namespace SeedReview.Review;

/// <summary>
/// Detects records that were produced by a different game or mod version than the one running now.
/// <para>
/// The detailed record stores RNG snapshots taken from the game's reward streams. A game update can
/// change how those streams are consumed (or which streams exist), and a SeedReview update can
/// change how the snapshots are captured or replayed. Replaying such a record in random-number mode
/// may therefore no longer reproduce the recorded rewards, so the player is asked to choose a mode
/// before the review starts.
/// </para>
/// </summary>
internal static class ReviewVersionGate
{
    /// <summary>
    /// Sentinel written when an old record without mod version is resumed. It keeps the record
    /// marked as outdated instead of being stamped with the running version on its next save.
    /// </summary>
    internal const string LegacyVersion = "legacy";

    internal static string RawGameVersion => ReleaseInfoManager.Instance.ReleaseInfo?.Version ?? "";

    internal static string CurrentGameVersion => Normalize(RawGameVersion);

    internal static string CurrentModVersion
    {
        get
        {
            try
            {
                // The manifest version is what the Workshop and the game display. It is preferred
                // over the assembly version so a record compares like-for-like with the release.
                var loaded = ModHelper.GetLoadedMods().FirstOrDefault(m => m.Id == ModEntry.Id);
                if (!string.IsNullOrWhiteSpace(loaded?.Version))
                    return Normalize(loaded.Version);
            }
            catch
            {
                // Fall through to the assembly version.
            }

            return Normalize(typeof(ModEntry).Assembly.GetName().Version?.ToString());
        }
    }

    /// <summary>
    /// True when the record's game or mod version differs from the running one. An empty recorded
    /// mod version means the record was written before version tracking existed, which is treated
    /// as an older version as well.
    /// </summary>
    internal static bool IsOutdated(string? recordedBuildId, string? recordedModVersion)
    {
        var game = Normalize(recordedBuildId);
        var currentGame = CurrentGameVersion;
        if (currentGame.Length > 0 &&
            !string.Equals(game, currentGame, StringComparison.OrdinalIgnoreCase))
            return true;

        var mod = Normalize(recordedModVersion);
        return !string.Equals(mod, CurrentModVersion, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Normalises "<c>v0.1.4</c>" / "<c>0.1.4.0</c>" so records written from the assembly version
    /// and the manifest version compare equal.
    /// </summary>
    internal static string Normalize(string? version)
    {
        if (string.IsNullOrWhiteSpace(version))
            return "";

        var value = version.Trim();
        if (value.StartsWith('v') || value.StartsWith('V'))
            value = value[1..];

        var parts = value.Split('.');
        var length = parts.Length;
        while (length > 3 && parts[length - 1] == "0")
            length--;
        return string.Join('.', parts.Take(length));
    }
}
