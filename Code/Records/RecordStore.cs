using System.Text.Json;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Runs;
using SeedReview.Models;
using SeedReview.Review;
using SeedReview.Storage;

namespace SeedReview.Records;

/// <summary>
/// Persists <see cref="DetailedRunRecord" /> files in the mod's own storage folder (see
/// <see cref="ModData" />), never in an OS path.
/// </summary>
internal static class RecordStore
{
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    internal static void Save(DetailedRunRecord record)
    {
        try
        {
            // StartTime is corrected after the first save; remove the earlier file for the same record id.
            var name = FileNameFor(record);
            foreach (var stale in ModData.List(ModData.RecordsFolder))
            {
                if (!string.Equals(stale, name, StringComparison.OrdinalIgnoreCase) &&
                    stale.EndsWith($"_{record.Id}.json", StringComparison.OrdinalIgnoreCase))
                    ModData.Delete(stale);
            }
            ModData.WriteText(name, JsonSerializer.Serialize(record, Options));
        }
        catch (Exception error)
        {
            Log.Error($"SeedReview: failed to save detailed record: {error}");
        }
    }

    /// <summary>
    /// Writes one record to a path the player picked in the file dialog, so it can be shared with
    /// another player and imported again.
    /// </summary>
    internal static bool Export(DetailedRunRecord record, string path)
    {
        try
        {
            if (!path.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                path += ".json";
            var directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrWhiteSpace(directory))
                Directory.CreateDirectory(directory);
            File.WriteAllText(path, JsonSerializer.Serialize(record, Options));
            return true;
        }
        catch (Exception error)
        {
            Log.Error($"SeedReview: failed to export record {record.Id}: {error}");
            return false;
        }
    }

    internal static void Delete(DetailedRunRecord record)
    {
        try
        {
            var path = FileFor(record);
            if (path != null)
                ModData.Delete(path);
            ReviewLog.DeleteForRecord(record);
        }
        catch (Exception error)
        {
            Log.Error($"SeedReview: failed to delete record: {error}");
        }
    }

    internal static void DeleteAll()
    {
        try
        {
            var records = LoadAll();
            foreach (var file in ModData.List(ModData.RecordsFolder))
                ModData.Delete(file);
            ReviewLog.DeleteForRecords(records);
        }
        catch (Exception error)
        {
            Log.Error($"SeedReview: failed to delete records: {error}");
        }
    }

    internal static DetailedRunRecord? FindForHistory(RunHistory history)
    {
        var all = LoadAll();
        var exact = all.FirstOrDefault(r => r.StartTime == history.StartTime && r.Seed == history.Seed);
        if (exact != null)
            return exact;
        return all
            .Where(r => r.Seed == history.Seed && r.Character == history.Players.FirstOrDefault()?.Character.ToString())
            .OrderByDescending(r => r.CreatedAt)
            .FirstOrDefault();
    }

    internal static DetailedRunRecord? FindBySeed(string seed, long startTime)
    {
        var all = LoadAll();
        return all.FirstOrDefault(r => r.Seed == seed && r.StartTime == startTime) ??
               all.Where(r => r.Seed == seed).OrderByDescending(r => r.CreatedAt).FirstOrDefault();
    }

    internal static DetailedRunRecord? FindById(string id) =>
        string.IsNullOrWhiteSpace(id)
            ? null
            : LoadAll().FirstOrDefault(r => string.Equals(r.Id, id, StringComparison.OrdinalIgnoreCase));

    internal static DetailedRunRecord? FindCurrent(string seed)
    {
        return LoadAll()
            .Where(r => r.Seed == seed && !r.Completed)
            .OrderByDescending(r => r.CreatedAt)
            .FirstOrDefault();
    }

    /// <summary>
    /// Finds the unfinished record for a run that is no longer in memory (for example after a
    /// restart followed by Abandon Run in the main menu). The start time must match so an
    /// unrelated run that reused the same seed is never finalized by mistake.
    /// </summary>
    internal static DetailedRunRecord? FindOpen(string seed, long startTime)
    {
        return LoadAll()
            .Where(r => r.Seed == seed && r.StartTime == startTime && !r.Completed)
            .OrderByDescending(r => r.CreatedAt)
            .FirstOrDefault();
    }

    internal static List<DetailedRunRecord> LoadAll()
    {
        var result = new List<DetailedRunRecord>();
        foreach (var file in ModData.List(ModData.RecordsFolder))
        {
            try
            {
                var json = ModData.ReadText(file);
                if (json == null)
                    continue;
                var record = JsonSerializer.Deserialize<DetailedRunRecord>(json, Options);
                if (record != null)
                    result.Add(record);
            }
            catch (Exception error)
            {
                Log.Warn($"SeedReview: ignoring unreadable record {FileNameOf(file)}: {error.Message}");
            }
        }
        return result.OrderByDescending(r => r.CreatedAt).ToList();
    }

    /// <summary>
    /// File name inside the records folder. The seed is not part of it: ModStorage names are limited to
    /// 72 characters, and a long custom seed plus the record id (32 hex characters) would not fit.
    /// </summary>
    private static string FileNameFor(DetailedRunRecord record)
        => $"{ModData.RecordsFolder}/{record.StartTime}_{record.Id}.json";

    private static string? FileFor(DetailedRunRecord record)
    {
        foreach (var file in ModData.List(ModData.RecordsFolder))
        {
            if (FileNameOf(file).Contains(record.Id, StringComparison.OrdinalIgnoreCase))
                return file;
        }
        return null;
    }

    private static string FileNameOf(string path)
    {
        var slash = path.LastIndexOf('/');
        return slash < 0 ? path : path[(slash + 1)..];
    }
}
