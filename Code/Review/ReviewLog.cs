using System.IO.Compression;
using System.Text.Json;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Saves;
using MegaCrit.Sts2.Core.Saves.Runs;
using SeedReview.Models;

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

internal static class ReviewLog
{
    private static readonly object Gate = new();
    private static string? _runFolder;
    private static int _saveIndex;
    private static readonly List<OverrideLogEntry> Overrides = new();

    internal static string Root => Path.Combine(Godot.OS.GetUserDataDir(), "SeedReview", "logs");
    internal static string RecordRoot => Path.Combine(Godot.OS.GetUserDataDir(), "SeedReview", "records");

    internal static string? CurrentFolder => _runFolder;

    internal static void Start(ReviewPlan plan, RunHistory? history, string? sourceJson)
    {
        lock (Gate)
        {
            _runFolder = Path.Combine(Root, $"{plan.StartTime}_{plan.Seed}_{DateTimeOffset.UtcNow.ToUnixTimeSeconds()}");
            Directory.CreateDirectory(_runFolder);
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
            Directory.CreateDirectory(_runFolder);
            File.AppendAllText(Path.Combine(_runFolder, "floors.jsonl"),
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

    internal static string? LatestFolder()
    {
        if (!Directory.Exists(Root))
            return null;
        return Directory.GetDirectories(Root)
            .OrderByDescending(Directory.GetLastWriteTimeUtc)
            .FirstOrDefault();
    }

    internal static bool ExportLatestLogs(string targetDirectory)
    {
        var folder = _runFolder ?? LatestFolder();
        if (folder == null || !Directory.Exists(folder))
            return false;
        Directory.CreateDirectory(targetDirectory);
        var zip = Path.Combine(targetDirectory, $"SeedReview-logs-{DateTimeOffset.Now:yyyyMMdd-HHmmss}.zip");
        ZipFile.CreateFromDirectory(folder, zip, CompressionLevel.Optimal, includeBaseDirectory: true);
        return true;
    }

    internal static bool ExportAllRecords(string targetDirectory)
    {
        if (!Directory.Exists(RecordRoot))
            return false;
        var files = Directory.GetFiles(RecordRoot, "*.json");
        if (files.Length == 0)
            return false;
        Directory.CreateDirectory(targetDirectory);
        var zip = Path.Combine(targetDirectory, $"SeedReview-records-{DateTimeOffset.Now:yyyyMMdd-HHmmss}.zip");
        using var archive = ZipFile.Open(zip, ZipArchiveMode.Create);
        foreach (var file in files)
            archive.CreateEntryFromFile(file, Path.GetFileName(file), CompressionLevel.Optimal);
        return true;
    }

    private static void Write(string fileName, object payload)
    {
        if (_runFolder == null)
            return;
        Directory.CreateDirectory(_runFolder);
        var path = Path.Combine(_runFolder, fileName);
        File.WriteAllText(path, JsonSerializer.Serialize(payload, new JsonSerializerOptions
        {
            WriteIndented = true
        }));
    }
}
