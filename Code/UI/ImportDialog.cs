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

            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            var isHistory = root.TryGetProperty("map_point_history", out _) ||
                            root.TryGetProperty("players", out _) && root.TryGetProperty("seed", out _) &&
                            !root.TryGetProperty("Nodes", out _);
            if (isHistory)
            {
                var read = JsonSerializationUtility.FromJson<RunHistory>(json);
                if (read.Success && read.SaveData != null)
                {
                    ReviewStarter.StartFromHistory(read.SaveData, json);
                    return;
                }
            }

            var record = JsonSerializer.Deserialize<DetailedRunRecord>(json);
            if (record != null)
            {
                ReviewStarter.StartFromRecord(record);
                return;
            }

            RitsuToastService.ShowError("文件不是有效的种子复盘记录。", "种子复盘");
        }
        catch (Exception error)
        {
            Log.Error($"SeedReview: import failed: {error}");
            RitsuToastService.ShowError($"导入失败：{error.Message}", "种子复盘");
        }
    }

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
    internal static void ExportLogs()
    {
        var tree = Engine.GetMainLoop() as SceneTree;
        if (tree?.Root == null)
            return;
        RitsuFileDialog.Show(tree.Root, new RitsuFileDialogOptions
        {
            Title = "选择日志导出目录",
            Mode = FileDialog.FileModeEnum.OpenDir,
            StateKey = "SeedReview.export.logs"
        }, paths =>
        {
            if (paths.Count == 0)
                return;
            if (ReviewLog.ExportLatestLogs(paths[0]))
                RitsuToastService.ShowInfo("复盘日志已打包导出。", "种子复盘");
            else
                RitsuToastService.ShowWarning("没有找到复盘日志。", "种子复盘");
        });
    }

    internal static void ExportRecord(DetailedRunRecord record)
    {
        var tree = Engine.GetMainLoop() as SceneTree;
        if (tree?.Root == null)
            return;
        var exports = Path.Combine(Godot.OS.GetUserDataDir(), "SeedReview", "exports");
        Directory.CreateDirectory(exports);
        RitsuFileDialog.Show(tree.Root, new RitsuFileDialogOptions
        {
            Title = "导出对局记录",
            Mode = FileDialog.FileModeEnum.SaveFile,
            StateKey = "SeedReview.export.record",
            InitialDirectory = exports,
            InitialFile = $"{record.StartTime}_{record.Seed}_{record.Id}.json",
            Filters = ["*.json;SeedReview 记录"]
        }, paths =>
        {
            if (paths.Count == 0)
                return;
            if (RecordStore.Export(record, paths[0]))
                RitsuToastService.ShowInfo("对局记录已导出。", "种子复盘");
            else
                RitsuToastService.ShowError("导出对局记录失败。", "种子复盘");
        });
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
