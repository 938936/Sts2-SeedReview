using System.IO.Compression;
using System.Text.Json;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Saves;
using MegaCrit.Sts2.Core.Saves.Runs;
using SeedReview.Models;
using SeedReview.Records;
using SeedReview.Storage;

namespace SeedReview.Review;

internal sealed class OverrideLogEntry
{
    public long At { get; set; } = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
    public int Act { get; set; }
    public int Floor { get; set; }
    public string Room { get; set; } = "";
    public string Kind { get; set; } = "";
    public string? Original { get; set; }
    public string? Replacement { get; set; }
    public string? Note { get; set; }
    public Dictionary<string, string>? Details { get; set; }
}

/// <summary>One saved replay log and the detailed record it belongs to, when one still exists.</summary>
internal sealed class ReviewLogEntry
{
    internal string Folder { get; set; } = "";
    internal string? RecordId { get; set; }
    internal ReviewPlan? Plan { get; set; }
    internal DetailedRunRecord? Record { get; set; }
    internal long CreatedAt { get; set; }
    internal int FileCount { get; set; }

    /// <summary>Metadata used by the picker even when automatic recording was disabled.</summary>
    internal DetailedRunRecord DisplayRecord() => Record ?? new DetailedRunRecord
    {
        Id = RecordId ?? "",
        Seed = Plan?.Seed ?? "",
        Character = Plan?.Character ?? "",
        Ascension = Plan?.Ascension ?? 0,
        GameMode = Plan?.GameMode ?? 0,
        IsCustom = Plan?.IsCustom ?? false,
        StartTime = CreatedAt,
        CreatedAt = CreatedAt,
        Completed = true,
        IsReview = true,
        ReviewMode = Plan?.Mode ?? ReviewMode.VanillaRewards
    };
}

/// <summary>
/// Writes the replay log for the current run. Everything goes through <see cref="ModData"/>, so the
/// files live in the mod's own storage folder instead of an OS path (see the Workshop mod rules).
/// </summary>
internal static class ReviewLog
{
    private static readonly object Gate = new();
    private static readonly JsonSerializerOptions IndentedOptions = new() { WriteIndented = true };

    /// <summary>Log folder of the current replay, relative to the mod storage data folder.</summary>
    private static string? _runFolder;
    private static string? _attachedRecordId;
    private static int _saveIndex;
    private static readonly List<OverrideLogEntry> Overrides = new();

    internal static void Start(ReviewPlan plan, RunHistory? history, string? sourceJson)
    {
        lock (Gate)
        {
            // Include the replay's readable start time and seed. Long custom seeds are truncated so
            // even the longest file name remains below ModStorage's 72-character path limit.
            var createdAt = plan.CreatedAt > 0 ? plan.CreatedAt : DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            var localStart = DateTimeOffset.FromUnixTimeSeconds(createdAt).ToLocalTime();
            _runFolder = $"{ModData.LogsFolder}/{localStart:yyyyMMdd-HHmmss}_{SafeSeed(plan.Seed)}_{createdAt}";
            _attachedRecordId = null;
            _saveIndex = 0;
            Overrides.Clear();

            var payload = new
            {
                plan,
                history = history == null ? null : (object)JsonSerializer.Deserialize<JsonElement>(
                    JsonSerializer.Serialize(history, JsonSerializationUtility.GetTypeInfo<RunHistory>())),
                source_json = sourceJson
            };
            Write("review-start.json", payload);
        }
    }

    /// <summary>Links a replay log to the new detailed record created for that replay.</summary>
    internal static void AttachRecord(DetailedRunRecord record)
    {
        if (_runFolder == null || !ReviewRuntime.IsActive || !record.IsReview)
            return;
        lock (Gate)
        {
            if (_runFolder == null || _attachedRecordId == record.Id)
                return;
            var path = $"{_runFolder}/review-record.json";
            var json = JsonSerializer.Serialize(new { record_id = record.Id }, IndentedOptions);
            if (ModData.WriteText(path, json))
                _attachedRecordId = record.Id;
        }
    }

    internal static void Floor(RunState run, MegaCrit.Sts2.Core.Rooms.AbstractRoom room)
    {
        if (_runFolder == null || !ReviewRuntime.IsActive)
            return;
        lock (Gate)
        {
            var player = run.Players.FirstOrDefault();
            var payload = new
            {
                at = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
                act = run.CurrentActIndex + 1,
                floor = run.TotalFloor,
                map_point = run.CurrentMapPoint?.PointType.ToString(),
                room = room.RoomType.ToString(),
                model = room.ModelId?.ToString(),
                random = player == null ? null : RngSnapshot.Capture(run, player),
                deck = player?.Deck.Cards.Select(c => c.ToSerializable()).ToList(),
                relics = player?.Relics.Select(r => r.Id.ToString()).ToList(),
                character = player?.Character.Id.ToString()
            };
            ModData.AppendText($"{_runFolder}/floors.jsonl",
                JsonSerializer.Serialize(payload) + Environment.NewLine);
        }
    }

    internal static void SaveRun(RunState run, SerializableRun? save)
    {
        if (_runFolder == null || !ReviewRuntime.IsActive || !ReviewRuntime.Owns(run))
            return;
        lock (Gate)
        {
            _saveIndex++;
            var player = run.Players.FirstOrDefault();
            var snapshot = player == null ? null : RngSnapshot.Capture(run, player);
            var payload = new
            {
                index = _saveIndex,
                at = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
                seed = run.Rng.StringSeed,
                act = run.CurrentActIndex + 1,
                floor = run.TotalFloor,
                room = run.CurrentRoom?.RoomType.ToString(),
                room_model = run.CurrentRoom?.ModelId?.ToString(),
                random = snapshot,
                random_full = player == null ? null : (object)new
                {
                    player = player.PlayerRng.ToSerializable(),
                    run = run.Rng.ToSerializable(),
                    odds = player.PlayerOdds.ToSerializable()
                },
                player = player == null ? null : new
                {
                    character = player.Character.Id.ToString(),
                    deck = player.Deck.Cards.Select(c => c.ToSerializable()).ToList(),
                    relics = player.Relics.Select(r => r.Id.ToString()).ToList(),
                    potions = player.Potions.Select(p => p.Id.ToString()).ToList()
                },
                progress = ReviewRuntime.Plan == null ? null : new
                {
                    card = ReviewRuntime.Plan.CardSequences.Select(s => new { s.Key, s.Next, s.Assignments }),
                    potion = ReviewRuntime.Plan.PotionSequences.Select(s => new { s.Key, s.Next, s.Assignments }),
                    rng = ReviewRuntime.Plan.RngSequences.Select(s => new { s.Key, s.Next, s.Assignments }),
                    unknown_rooms = new { ReviewRuntime.Plan.UnknownRooms.Next, ReviewRuntime.Plan.UnknownRooms.Assignments },
                    event_rng = new { ReviewRuntime.Plan.NextEventRng, ReviewRuntime.Plan.EventRngAssignments },
                    relic_rng = new { ReviewRuntime.Plan.NextRelicRng, ReviewRuntime.Plan.RelicRngAssignments }
                },
                overrides = Overrides.ToList()
            };
            Write($"save-{_saveIndex:D3}.json", payload);
        }
    }

    /// <summary>
    /// Writes an end marker for the review log. This also works when the run was abandoned from
    /// the main menu, where the live RunState has already been destroyed.
    /// </summary>
    internal static void Finish(SerializableRun? save, bool victory, bool abandoned)
    {
        if (_runFolder == null || !ReviewRuntime.IsActive)
            return;
        lock (Gate)
        {
            var lastPoint = save?.MapPointHistory.LastOrDefault()?.LastOrDefault();
            var payload = new
            {
                at = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
                victory,
                abandoned,
                start_time = save?.StartTime,
                seed = save?.SerializableRng?.Seed,
                floor = save?.MapPointHistory.Sum(a => a.Count),
                room = lastPoint?.Rooms.LastOrDefault()?.RoomType.ToString(),
                room_model = lastPoint?.Rooms.LastOrDefault()?.ModelId?.ToString()
            };
            Write("run-end.json", payload);
        }
    }

    internal static void Override(RunState run, string kind, string? original, string? replacement,
        string? note = null, IReadOnlyDictionary<string, string>? details = null)
    {
        if (_runFolder == null || !ReviewRuntime.IsActive)
            return;
        lock (Gate)
        {
            Overrides.Add(new OverrideLogEntry
            {
                Act = run.CurrentActIndex + 1,
                Floor = run.TotalFloor,
                Room = run.CurrentRoom?.RoomType.ToString() ?? "",
                Kind = kind,
                Original = original,
                Replacement = replacement,
                Note = note,
                Details = details == null ? null : new Dictionary<string, string>(details)
            });
        }
    }

    /// <summary>Packs the selected historical replay log into a player-chosen directory.</summary>
    internal static bool ExportLogs(ReviewLogEntry entry, string targetDirectory)
        => ExportArchive(PackLogs(entry.Folder), targetDirectory);

    private static bool ExportArchive(byte[]? archive, string targetDirectory)
    {
        if (archive == null)
            return false;
        try
        {
            Directory.CreateDirectory(targetDirectory);
            var path = Path.Combine(targetDirectory, $"SeedReview-logs-{Stamp()}.zip");
            File.WriteAllBytes(path, archive);
            return true;
        }
        catch (Exception error)
        {
            Log.Error($"SeedReview: failed to export review logs: {error}");
            return false;
        }
    }

    /// <summary>Lists every non-empty replay log, newest first, and links surviving detailed records.</summary>
    internal static List<ReviewLogEntry> ListLogs()
    {
        var entries = ReadEntries();
        var remainingRecords = RecordStore.LoadAll();

        // New logs carry an immutable record id. Resolve these first so a legacy log cannot claim
        // the same record by having a similar seed and timestamp.
        foreach (var entry in entries.Where(entry => !string.IsNullOrWhiteSpace(entry.RecordId)))
        {
            var record = remainingRecords.FirstOrDefault(candidate =>
                string.Equals(candidate.Id, entry.RecordId, StringComparison.OrdinalIgnoreCase));
            if (record == null)
                continue;
            entry.Record = record;
            remainingRecords.Remove(record);
        }

        // Logs written before review-record.json existed used the plan's CreatedAt as the replay
        // start time. Detailed records used the same value, with StartTime sometimes one second later.
        foreach (var entry in entries.Where(entry =>
                     entry.Record == null && string.IsNullOrWhiteSpace(entry.RecordId)))
        {
            var record = remainingRecords
                .Where(candidate => LegacyMatches(entry, candidate))
                .OrderBy(candidate => LegacyTimeDistance(entry, candidate))
                .FirstOrDefault();
            if (record == null)
                continue;
            entry.Record = record;
            remainingRecords.Remove(record);
        }
        return entries;
    }

    /// <summary>Deletes one selected log folder. Deleting the active log also stops further writes.</summary>
    internal static bool DeleteLogs(string folder)
    {
        if (!folder.StartsWith($"{ModData.LogsFolder}/", StringComparison.Ordinal) ||
            folder.Split('/', StringSplitOptions.RemoveEmptyEntries).Length != 2)
            return false;
        try
        {
            var deleted = ModData.DeleteFolder(folder);
            if (deleted)
            {
                lock (Gate)
                {
                    if (_runFolder == folder)
                    {
                        _runFolder = null;
                        _attachedRecordId = null;
                    }
                }
            }
            return deleted;
        }
        catch (Exception error)
        {
            Log.Error($"SeedReview: failed to delete review logs: {error}");
            return false;
        }
    }

    /// <summary>Deletes the log belonging to a detailed replay record, including legacy logs.</summary>
    internal static void DeleteForRecord(DetailedRunRecord record)
        => DeleteForRecords(new[] { record });

    /// <summary>Batch variant used by DeleteAll so every log's metadata is read only once.</summary>
    internal static void DeleteForRecords(IReadOnlyCollection<DetailedRunRecord> records)
    {
        if (records.Count == 0)
            return;
        try
        {
            foreach (var entry in ReadEntries())
            {
                var matched = records.Any(record =>
                    (!string.IsNullOrWhiteSpace(entry.RecordId) &&
                     string.Equals(entry.RecordId, record.Id, StringComparison.OrdinalIgnoreCase)) ||
                    (string.IsNullOrWhiteSpace(entry.RecordId) && LegacyMatches(entry, record)));
                if (matched)
                    DeleteLogs(entry.Folder);
            }
        }
        catch (Exception error)
        {
            Log.Error($"SeedReview: failed to delete logs for detailed records: {error}");
        }
    }

    /// <summary>
    /// Packs every detailed run record into <paramref name="targetDirectory" /> (player-chosen).
    /// </summary>
    internal static bool ExportAllRecords(string targetDirectory)
    {
        var files = ModData.List(ModData.RecordsFolder);
        if (files.Count == 0)
            return false;
        try
        {
            using var buffer = new MemoryStream();
            using (var archive = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
            {
                foreach (var file in files)
                {
                    var bytes = ModData.ReadBytes(file);
                    if (bytes == null)
                        continue;
                    var entry = archive.CreateEntry(FileNameOf(file), CompressionLevel.Optimal);
                    using var stream = entry.Open();
                    stream.Write(bytes);
                }
            }
            Directory.CreateDirectory(targetDirectory);
            var path = Path.Combine(targetDirectory, $"SeedReview-records-{Stamp()}.zip");
            File.WriteAllBytes(path, buffer.ToArray());
            return true;
        }
        catch (Exception error)
        {
            Log.Error($"SeedReview: failed to export records: {error}");
            return false;
        }
    }

    /// <summary>Packs one log folder (relative name) into a ZIP in memory, or null when it is empty.</summary>
    private static byte[]? PackLogs(string? folder)
    {
        if (folder == null)
            return null;
        var files = ModData.List(folder);
        if (files.Count == 0)
            return null;
        try
        {
            var folderName = folder[(folder.LastIndexOf('/') + 1)..];
            using var buffer = new MemoryStream();
            using (var archive = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
            {
                foreach (var file in files)
                {
                    var bytes = ModData.ReadBytes(file);
                    if (bytes == null)
                        continue;
                    var entry = archive.CreateEntry($"{folderName}/{file[(folder.Length + 1)..]}",
                        CompressionLevel.Optimal);
                    using var stream = entry.Open();
                    stream.Write(bytes);
                }
            }
            return buffer.ToArray();
        }
        catch (Exception error)
        {
            Log.Error($"SeedReview: failed to pack review logs: {error}");
            return null;
        }
    }

    private static List<ReviewLogEntry> ReadEntries()
    {
        var fileCounts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var file in ModData.List(ModData.LogsFolder))
        {
            var parts = file.Split('/');
            if (parts.Length < 3)
                continue;
            var folder = $"{ModData.LogsFolder}/{parts[1]}";
            fileCounts[folder] = fileCounts.GetValueOrDefault(folder) + 1;
        }

        var entries = new List<ReviewLogEntry>(fileCounts.Count);
        foreach (var (folder, fileCount) in fileCounts)
        {
            var plan = ReadPlan(folder);
            var createdAt = plan?.CreatedAt ?? 0;
            if (createdAt <= 0)
                createdAt = CreatedAtFromFolder(folder);
            entries.Add(new ReviewLogEntry
            {
                Folder = folder,
                RecordId = ReadRecordId(folder),
                Plan = plan,
                CreatedAt = createdAt,
                FileCount = fileCount
            });
        }
        return entries
            .OrderByDescending(entry => entry.CreatedAt)
            .ThenByDescending(entry => entry.Folder, StringComparer.Ordinal)
            .ToList();
    }

    private static ReviewPlan? ReadPlan(string folder)
    {
        try
        {
            var json = ModData.ReadText($"{folder}/review-start.json");
            if (json == null)
                return null;
            using var document = JsonDocument.Parse(json);
            if (!document.RootElement.TryGetProperty("plan", out var planElement))
                return null;
            var plan = JsonSerializer.Deserialize<ReviewPlan>(planElement.GetRawText());
            // CreatedAt has an initializer for new plans. Do not mistake that initializer for data
            // when reading an old log whose JSON did not contain the property.
            if (plan != null && !planElement.TryGetProperty(nameof(ReviewPlan.CreatedAt), out _))
                plan.CreatedAt = 0;
            return plan;
        }
        catch (Exception error)
        {
            Log.Warn($"SeedReview: ignoring unreadable log metadata in {folder}: {error.Message}");
            return null;
        }
    }

    private static string? ReadRecordId(string folder)
    {
        try
        {
            var json = ModData.ReadText($"{folder}/review-record.json");
            if (json == null)
                return null;
            using var document = JsonDocument.Parse(json);
            return document.RootElement.TryGetProperty("record_id", out var id)
                ? id.GetString()
                : null;
        }
        catch (Exception error)
        {
            Log.Warn($"SeedReview: ignoring unreadable record link in {folder}: {error.Message}");
            return null;
        }
    }

    private static long CreatedAtFromFolder(string folder)
    {
        var name = FileNameOf(folder);
        var separator = name.LastIndexOf('_');
        return separator >= 0 && long.TryParse(name[(separator + 1)..], out var createdAt)
            ? createdAt
            : 0;
    }

    private static bool LegacyMatches(ReviewLogEntry entry, DetailedRunRecord record)
    {
        // The log itself proves this was a replay. Do not require record.IsReview here: detailed
        // records written before that field existed can still be linked by their exact run identity.
        if (entry.CreatedAt <= 0 || entry.Plan == null)
            return false;
        if (!string.Equals(entry.Plan.Seed, record.Seed, StringComparison.Ordinal))
            return false;
        if (!string.IsNullOrWhiteSpace(entry.Plan.Character) &&
            !string.Equals(entry.Plan.Character, record.Character, StringComparison.Ordinal))
            return false;
        return record.CreatedAt == entry.CreatedAt ||
               Math.Abs(record.StartTime - entry.CreatedAt) <= 2;
    }

    private static long LegacyTimeDistance(ReviewLogEntry entry, DetailedRunRecord record)
        => record.CreatedAt == entry.CreatedAt ? 0 : Math.Abs(record.StartTime - entry.CreatedAt);

    private static string FileNameOf(string path)
    {
        var slash = path.LastIndexOf('/');
        return slash < 0 ? path : path[(slash + 1)..];
    }

    private static string Stamp() => DateTimeOffset.Now.ToString("yyyyMMdd-HHmmss");

    private static string SafeSeed(string seed)
    {
        const int maxLength = 20;
        var chars = seed.Trim()
            .Select(character => char.IsLetterOrDigit(character) || character is '-' or '_' ? character : '_')
            .Take(maxLength)
            .ToArray();
        return chars.Length == 0 ? "unknown" : new string(chars);
    }

    private static void Write(string fileName, object payload)
    {
        if (_runFolder == null)
            return;
        ModData.WriteText($"{_runFolder}/{fileName}", JsonSerializer.Serialize(payload, IndentedOptions));
    }
}
