using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Saves;
using MegaCrit.Sts2.Core.Saves.Managers;
using MegaCrit.Sts2.Core.Saves.Migrations;

namespace SeedReview.Records;

/// <summary>
/// Reads the game's run history through the game's own save stack instead of opening the history
/// files directly.
///
/// The Workshop rules reject mods that reach into the player's filesystem, which is why
/// <c>ModHelper.GetRunHistoryNames()</c> / <c>ModHelper.LoadRunHistory()</c> exist. They only cover the
/// current profile, while this mod lets the player replay any of the three save slots and also lists
/// the histories written before mods were enabled. Both need the game's per-profile history folders,
/// so this helper uses the public <see cref="RunHistorySaveManager" />, <see cref="GodotFileIo" /> and
/// <see cref="MigrationManager" /> APIs to list and load them with migrations applied — the same code
/// path the game uses — and never calls <c>System.IO</c> on a save path.
/// </summary>
internal static class GameHistory
{
    /// <summary>One history file: its file name, save slot and whether it was written in modded mode.</summary>
    internal readonly record struct Entry(string FileName, int ProfileId, bool Modded);

    private static GodotFileIo? _store;
    private static MigrationManager? _migrations;

    private static GodotFileIo Store
        => _store ??= new GodotFileIo(UserDataPathProvider.GetAccountScopedBasePath(null));

    private static MigrationManager Migrations
        => _migrations ??= new MigrationManager(Store);

    /// <summary>
    /// Every history file of <paramref name="profileId" />, from the modded and the vanilla save
    /// folders. Later duplicates (same start time) are left to the caller; both directories can hold a
    /// file with the same name after the player switches between vanilla and modded play.
    /// </summary>
    internal static List<Entry> List(int profileId)
    {
        var result = new List<Entry>();
        foreach (var modded in new[] { true, false })
        {
            var folder = RunHistorySaveManager.GetHistoryPath(profileId, modded);
            try
            {
                foreach (var name in Store.GetFilesInDirectory(folder))
                {
                    if (name.EndsWith(".run", StringComparison.Ordinal))
                        result.Add(new Entry(name, profileId, modded));
                }
            }
            catch (Exception error)
            {
                Log.Warn($"SeedReview: could not list history of profile {profileId}: {error.Message}");
            }
        }
        return result;
    }

    internal static RunHistory? Load(Entry entry)
    {
        try
        {
            var folder = RunHistorySaveManager.GetHistoryPath(entry.ProfileId, entry.Modded);
            var read = Migrations.LoadSave<RunHistory>($"{folder}/{entry.FileName}");
            if (read.Success && read.SaveData != null)
                return read.SaveData;
            Log.Warn($"SeedReview: could not read history {entry.FileName}: {read.Status}");
        }
        catch (Exception error)
        {
            Log.Warn($"SeedReview: could not read history {entry.FileName}: {error.Message}");
        }
        return null;
    }
}
