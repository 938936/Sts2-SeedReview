using System.IO.Compression;
using System.Text.Json;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Runs;
using SeedReview.Models;
using SeedReview.Review;

namespace SeedReview.Records;

internal static class RecordStore
{
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    internal static string Root => ReviewLog.RecordRoot;

    internal static void Save(DetailedRunRecord record)
    {
        try
        {
            Directory.CreateDirectory(Root);
            // StartTime is corrected after the first save; remove the earlier file for the same record id.
            foreach (var stale in Directory.GetFiles(Root, $"*_{record.Id}.json"))
            {
                var expected = $"{record.StartTime}_{record.Seed}_{record.Id}.json";
                if (!string.Equals(Path.GetFileName(stale), expected, StringComparison.OrdinalIgnoreCase))
                    File.Delete(stale);
            }
            var name = $"{record.StartTime}_{record.Seed}_{record.Id}.json";
            File.WriteAllText(Path.Combine(Root, name), JsonSerializer.Serialize(record, Options));
        }
        catch (Exception error)
        {
            Log.Error($"SeedReview: failed to save detailed record: {error}");
        }
    }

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
            if (path != null && File.Exists(path))
                File.Delete(path);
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
            if (!Directory.Exists(Root))
                return;
            foreach (var file in Directory.GetFiles(Root, "*.json"))
                File.Delete(file);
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
        if (!Directory.Exists(Root))
            return result;
        foreach (var file in Directory.GetFiles(Root, "*.json"))
        {
            try
            {
                var record = JsonSerializer.Deserialize<DetailedRunRecord>(File.ReadAllText(file), Options);
                if (record != null)
                    result.Add(record);
            }
            catch (Exception error)
            {
                Log.Warn($"SeedReview: ignoring unreadable record {Path.GetFileName(file)}: {error.Message}");
            }
        }
        return result.OrderByDescending(r => r.CreatedAt).ToList();
    }

    internal static DetailedRunRecord? Import(string path)
    {
        try
        {
            if (path.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            {
                using var archive = ZipFile.OpenRead(path);
                foreach (var entry in archive.Entries.Where(e => e.Name.EndsWith(".json", StringComparison.OrdinalIgnoreCase)))
                {
                    using var stream = entry.Open();
                    using var reader = new StreamReader(stream);
                    var record = JsonSerializer.Deserialize<DetailedRunRecord>(reader.ReadToEnd(), Options);
                    if (record != null)
                        return record;
                }
                return null;
            }

            return JsonSerializer.Deserialize<DetailedRunRecord>(File.ReadAllText(path), Options);
        }
        catch (Exception error)
        {
            Log.Error($"SeedReview: failed to import record {path}: {error}");
            return null;
        }
    }

    private static string? FileFor(DetailedRunRecord record)
    {
        if (!Directory.Exists(Root))
            return null;
        return Directory.GetFiles(Root, "*.json")
            .FirstOrDefault(f => Path.GetFileName(f).Contains(record.Id, StringComparison.OrdinalIgnoreCase));
    }
}
