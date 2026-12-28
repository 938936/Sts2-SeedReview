using System.Text.Json;
using Godot;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Saves;
using SeedReview.Models;
using SeedReview.Records;
using SeedReview.Review;
using STS2RitsuLib.Ui.Files;
using STS2RitsuLib.Ui.Toast;

namespace SeedReview.UI;

internal static class ImportDialog
{
    internal static void Show()
    {
        var tree = Engine.GetMainLoop() as SceneTree;
        if (tree?.Root == null)
            return;

        RitsuFileDialog.Show(tree.Root, new RitsuFileDialogOptions
        {
            Title = "导入复盘记录",
            Mode = FileDialog.FileModeEnum.OpenFile,
            StateKey = "SeedReview.import",
            Filters = ["*.json;SeedReview 记录", "*.run;游戏历史记录", "*.zip;压缩包"]
        }, paths =>
        {
            if (paths.Count == 0)
                return;
            Import(paths[0]);
        });
    }

    private static void Import(string path)
    {
        try
        {
            var json = ReadJson(path);
            if (json == null)
            {
                RitsuToastService.ShowError("无法读取所选文件。", "种子复盘");
                return;
            }

            ImportJson(json, error => RitsuToastService.ShowError(error, "种子复盘"));
        }
        catch (Exception error)
        {
            Log.Error($"SeedReview: file import failed: {error}");
            RitsuToastService.ShowError($"导入失败：{error.Message}", "种子复盘");
        }
    }

    /// <summary>
    ///     Imports either supported JSON format. The optional callback runs after validation and
    ///     persistence but before starting the review, allowing a text-input window to close first.
    /// </summary>
    internal static bool ImportJson(string json, Action<string> showError, Action? beforeStart = null)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(json))
            {
                showError("请先粘贴详细记录或原版历史记录。");
                return false;
            }

            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                showError("内容不是有效的详细记录或原版历史记录。");
                return false;
            }

            var isHistory = root.TryGetProperty("map_point_history", out _) ||
                            root.TryGetProperty("players", out _) && root.TryGetProperty("seed", out _) &&
                            !root.TryGetProperty("Nodes", out _);
            if (isHistory)
            {
                var read = JsonSerializationUtility.FromJson<RunHistory>(json);
                if (read.Success && read.SaveData != null)
                {
                    beforeStart?.Invoke();
                    ReviewStarter.StartFromHistory(read.SaveData, json);
                    return true;
                }

                showError("原版历史记录格式无效，无法读取对局数据。");
                return false;
            }

            var record = JsonSerializer.Deserialize<DetailedRunRecord>(json);
            if (record != null &&
                root.TryGetProperty("Nodes", out var nodes) && nodes.ValueKind == JsonValueKind.Array &&
                root.TryGetProperty("Seed", out _) && root.TryGetProperty("Character", out _) &&
                !string.IsNullOrWhiteSpace(record.Seed))
            {
                if (string.IsNullOrWhiteSpace(record.Id))
                    record.Id = Guid.NewGuid().ToString("N");

                // Imported records have no local save slot: keep them in the records folder under
                // the "未指定存档" category so they can be picked again later. Re-importing a record
                // that already exists (for example one of our own exports) keeps its original slot.
                if (RecordStore.FindById(record.Id) == null)
                {
                    record.ProfileId = 0;
                    record.Imported = true;
                    RecordStore.Save(record);
                    Log.Info($"SeedReview: imported detailed record id={record.Id} seed={record.Seed} " +
                             $"game={record.BuildId} mod={record.ModVersion}.");
                }
                beforeStart?.Invoke();
                ReviewStarter.StartFromRecord(record);
                return true;
            }

            showError("内容不是有效的详细记录或原版历史记录。");
            return false;
        }
        catch (Exception error)
        {
            Log.Error($"SeedReview: JSON import failed: {error}");
            showError($"导入失败：{error.Message}");
            return false;
        }
    }

    /// <summary>
    /// Reads one file the player picked in the file dialog. The mod never searches the filesystem on
    /// its own; the path only comes from <see cref="RitsuFileDialog" />.
    /// </summary>
    private static string? ReadJson(string path)
    {
        if (!path.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            return File.ReadAllText(path);

        using var archive = System.IO.Compression.ZipFile.OpenRead(path);
        foreach (var entry in archive.Entries.Where(e => e.Name.EndsWith(".json", StringComparison.OrdinalIgnoreCase)))
        {
            using var stream = entry.Open();
            using var reader = new StreamReader(stream);
            return reader.ReadToEnd();
        }
        return null;
    }
}

internal static class ExportDialogs
{
    internal static void ExportLogs() => LogPicker.Show();

    internal static void ExportLog(ReviewLogEntry entry, Window? ownerWindow = null)
    {
        var tree = Engine.GetMainLoop() as SceneTree;
        if (tree?.Root == null)
            return;
        HideOwnerWindow(ownerWindow);
        try
        {
            RitsuFileDialog.Show(tree.Root, new RitsuFileDialogOptions
            {
                Title = "选择日志导出目录",
                Mode = FileDialog.FileModeEnum.OpenDir,
                StateKey = "SeedReview.export.logs"
            }, paths =>
            {
                RestoreOwnerWindow(ownerWindow);
                if (paths.Count == 0)
                    return;
                if (ReviewLog.ExportLogs(entry, paths[0]))
                    RitsuToastService.ShowInfo("复盘日志已打包导出。", "种子复盘");
                else
                    RitsuToastService.ShowError("导出复盘日志失败，或该日志已被删除。", "种子复盘");
            }, () => RestoreOwnerWindow(ownerWindow));
        }
        catch
        {
            RestoreOwnerWindow(ownerWindow);
            throw;
        }
    }

    internal static void ExportRecord(DetailedRunRecord record, Window? ownerWindow = null)
    {
        var tree = Engine.GetMainLoop() as SceneTree;
        if (tree?.Root == null)
            return;
        HideOwnerWindow(ownerWindow);
        try
        {
            RitsuFileDialog.Show(tree.Root, new RitsuFileDialogOptions
            {
                Title = "导出对局记录",
                Mode = FileDialog.FileModeEnum.SaveFile,
                StateKey = "SeedReview.export.record",
                InitialFile = $"{record.StartTime}_{record.Seed}_{record.Id}.json",
                Filters = ["*.json;SeedReview 记录"]
            }, paths =>
            {
                // The list window was hidden while the picker is open because embedded Windows are
                // drawn above every CanvasLayer. Restore it as soon as the picker closes.
                RestoreOwnerWindow(ownerWindow);
                if (paths.Count == 0)
                    return;
                if (RecordStore.Export(record, paths[0]))
                    RitsuToastService.ShowInfo("对局记录已导出。", "种子复盘");
                else
                    RitsuToastService.ShowError("导出对局记录失败。", "种子复盘");
            }, () => RestoreOwnerWindow(ownerWindow));
        }
        catch
        {
            RestoreOwnerWindow(ownerWindow);
            throw;
        }
    }

    /// <summary>
    ///     Exports the original game history entry verbatim so another player can import it via
    ///     <see cref="ImportDialog"/>. Keeping the raw JSON means the exported file is byte-for-byte
    ///     the same history record the game saved.
    /// </summary>
    internal static void ExportHistory(RunHistory history, string rawJson, Window? ownerWindow = null)
    {
        var tree = Engine.GetMainLoop() as SceneTree;
        if (tree?.Root == null)
            return;
        HideOwnerWindow(ownerWindow);
        try
        {
            RitsuFileDialog.Show(tree.Root, new RitsuFileDialogOptions
            {
                Title = "导出原版历史记录",
                Mode = FileDialog.FileModeEnum.SaveFile,
                StateKey = "SeedReview.export.history",
                InitialFile = $"{history.StartTime}_{history.Seed}.run",
                Filters = ["*.run;原版历史记录", "*.json;JSON"]
            }, paths =>
            {
                RestoreOwnerWindow(ownerWindow);
                if (paths.Count == 0)
                    return;
                try
                {
                    // The destination is the path the player chose in the save-file dialog.
                    var path = paths[0];
                    if (!path.EndsWith(".run", StringComparison.OrdinalIgnoreCase) &&
                        !path.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                        path += ".run";
                    var directory = Path.GetDirectoryName(path);
                    if (!string.IsNullOrWhiteSpace(directory))
                        Directory.CreateDirectory(directory);
                    File.WriteAllText(path, rawJson);
                    RitsuToastService.ShowInfo("原版历史记录已导出。", "种子复盘");
                }
                catch (Exception error)
                {
                    Log.Error($"SeedReview: failed to export history: {error}");
                    RitsuToastService.ShowError($"导出历史记录失败：{error.Message}", "种子复盘");
                }
            }, () => RestoreOwnerWindow(ownerWindow));
        }
        catch
        {
            RestoreOwnerWindow(ownerWindow);
            throw;
        }
    }

    private static void HideOwnerWindow(Window? ownerWindow)
    {
        if (ownerWindow != null && GodotObject.IsInstanceValid(ownerWindow))
            ownerWindow.Visible = false;
    }

    private static void RestoreOwnerWindow(Window? ownerWindow)
    {
        if (ownerWindow != null && GodotObject.IsInstanceValid(ownerWindow))
            ownerWindow.Visible = true;
    }

    internal static void ExportRecords()
    {
        var tree = Engine.GetMainLoop() as SceneTree;
        if (tree?.Root == null)
            return;
        RitsuFileDialog.Show(tree.Root, new RitsuFileDialogOptions
        {
            Title = "选择对局记录导出目录",
            Mode = FileDialog.FileModeEnum.OpenDir,
            StateKey = "SeedReview.export.records"
        }, paths =>
        {
            if (paths.Count == 0)
                return;
            if (ReviewLog.ExportAllRecords(paths[0]))
                RitsuToastService.ShowInfo("对局记录已打包导出。", "种子复盘");
            else
                RitsuToastService.ShowWarning("没有找到对局记录。", "种子复盘");
        });
    }
}
