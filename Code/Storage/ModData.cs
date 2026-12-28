using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Modding;

namespace SeedReview.Storage;

/// <summary>
/// Every file this mod owns (review logs, detailed run records, exports) goes through the game's
/// <see cref="ModStorage"/> API instead of OS paths.
///
/// The Workshop rules reject mods that reach into the player's filesystem directly, because a file
/// read that the scanner cannot attribute to the mod's own folder is indistinguishable from token
/// stealing. <see cref="ModStorage"/> keeps every name inside the mod's own folder under the account
/// data directory, so the review can tell what we read and write.
///
/// Names are relative to the mod's data folder, use <c>/</c> between segments and may be at most 72
/// characters in all. That is why the helpers below build short names: long seeds or ids in a file
/// name would be refused.
/// </summary>
internal static class ModData
{
    /// <summary>Review logs, one subfolder per replay.</summary>
    internal const string LogsFolder = "logs";

    /// <summary>Detailed run records, one JSON file per run.</summary>
    internal const string RecordsFolder = "records";

    /// <summary>Archives this mod writes for the player to pick up.</summary>
    internal const string ExportsFolder = "exports";

    private static ModStorage? _storage;
    private static bool _unavailable;

    /// <summary>
    /// The storage object for this mod, or null when the game did not list the mod (for example in a
    /// test harness). Failures are logged once and then treated as "storage unavailable".
    /// </summary>
    internal static ModStorage? Storage
    {
        get
        {
            if (_storage != null || _unavailable)
                return _storage;
            try
            {
                _storage = ModStorage.For(ModEntry.Id);
            }
            catch (Exception error)
            {
                _unavailable = true;
                Log.Warn($"SeedReview: mod storage unavailable, records and logs are disabled: {error.Message}");
            }
            return _storage;
        }
    }

    internal static bool WriteText(string name, string text)
        => Storage?.WriteText(name, text) ?? false;

    internal static bool AppendText(string name, string text)
        => Storage?.AppendText(name, text) ?? false;

    internal static string? ReadText(string name)
        => Storage?.ReadText(name);

    internal static bool WriteBytes(string name, byte[] data)
        => Storage?.WriteBytes(name, data) ?? false;

    internal static byte[]? ReadBytes(string name)
        => Storage?.ReadBytes(name);

    internal static bool Delete(string name)
        => Storage?.Delete(name) ?? false;

    internal static bool DeleteFolder(string name)
        => Storage?.DeleteFolder(name) ?? false;

    /// <summary>Every file in the mod's data folder, sorted, as names relative to it.</summary>
    internal static IReadOnlyList<string> List()
        => Storage?.List() ?? Array.Empty<string>();

    /// <summary>Every file under <paramref name="folder" />, sorted, as names relative to the data folder.</summary>
    internal static IReadOnlyList<string> List(string folder)
        => Storage?.List(folder) ?? Array.Empty<string>();

    internal static void ShowFolder()
        => Storage?.ShowFolder();
}
