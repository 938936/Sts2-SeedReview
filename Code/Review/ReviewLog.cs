using System.IO.Compression;
using System.Text.Json;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Saves;
using MegaCrit.Sts2.Core.Saves.Runs;
using SeedReview.Models;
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
    private static int _saveIndex;
    private static readonly List<OverrideLogEntry> Overrides = new();

    internal static void Start(ReviewPlan plan, RunHistory? history, string? sourceJson)
    {
        lock (Gate)
        {
            // The folder name keeps the readable start time plus a Unix stamp for uniqueness. The seed
            // is left out on purpose: ModStorage names are limited to 72 characters and long custom
            // seeds would push every file inside the folder over that limit.
            _runFolder = $"{ModData.LogsFolder}/{plan.StartTime}_{DateTimeOffset.UtcNow.ToUnixTimeSeconds()}";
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
        if (_runFolder == null || !ReviewRuntime.IsActive)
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

    /// <summary>
    /// Packs the newest replay log into <paramref name="targetDirectory" />. The directory is the one
    /// the player just picked in the file dialog, so writing there is their explicit choice.
    /// </summary>
    internal static bool ExportLatestLogs(string targetDirectory)
    {
        var archive = LatestLogsArchive();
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

    /// <summary>
    /// Packs the newest replay log into the mod's own storage and returns the archive name, for the
    /// <c>seedreview export</c> console command.
    /// </summary>
    internal static string? ExportLatestLogsToStorage()
    {
        var archive = LatestLogsArchive();
        if (archive == null)
            return null;
        var name = $"{ModData.ExportsFolder}/SeedReview-logs-{Stamp()}.zip";
        return ModData.WriteBytes(name, archive) ? name : null;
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

    private static byte[]? LatestLogsArchive()
    {
        var archive = PackLogs(_runFolder);
        return archive ?? PackLogs(LatestFolder());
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

    /// <summary>
    /// The newest replay log folder. Log folders are named after the run's start time, so the ordinal
    /// maximum is also the newest one.
    /// </summary>
    private static string? LatestFolder()
    {
        string? latest = null;
        foreach (var file in ModData.List(ModData.LogsFolder))
        {
            var parts = file.Split('/');
            if (parts.Length < 3)
                continue;
            var folder = $"{ModData.LogsFolder}/{parts[1]}";
            if (latest == null || string.CompareOrdinal(folder, latest) > 0)
                latest = folder;
        }
        return latest;
    }

    private static string FileNameOf(string path)
    {
        var slash = path.LastIndexOf('/');
        return slash < 0 ? path : path[(slash + 1)..];
    }

    private static string Stamp() => DateTimeOffset.Now.ToString("yyyyMMdd-HHmmss");

    private static void Write(string fileName, object payload)
    {
        if (_runFolder == null)
            return;
        ModData.WriteText($"{_runFolder}/{fileName}", JsonSerializer.Serialize(payload, IndentedOptions));
    }
}
