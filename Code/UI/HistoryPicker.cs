using Godot;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Saves;
using SeedReview.Records;

namespace SeedReview.UI;

internal static class HistoryPicker
{
    private const int PageSize = 30;

    internal static void Show(Action<RunHistory, string> onPicked)
    {
        var (window, content) = WindowKit.CreateListWindow("选择历史对局进行复盘");
        WindowKit.AddLabel(content,
            $"从存档 1 / 2 / 3 的历史记录中挑选一局。列表按时间从新到旧排列，每页 {PageSize} 条。", 14);

        var tabs = new HBoxContainer();
        tabs.AddThemeConstantOverride("separation", 8);
        content.AddChild(tabs);

        var scroll = WindowKit.AddScroll(content);
        var list = WindowKit.AddColumn(scroll);

        var pager = new HBoxContainer();
        pager.AddThemeConstantOverride("separation", 8);
        content.AddChild(pager);

        var prevButton = new Button
        {
            Text = "上一页",
            CustomMinimumSize = new Vector2(96, 34),
            SizeFlagsHorizontal = Control.SizeFlags.ShrinkBegin
        };
        pager.AddChild(prevButton);

        var pageLabel = new Label
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill
        };
        pageLabel.AddThemeFontSizeOverride("font_size", 14);
        pager.AddChild(pageLabel);

        var nextButton = new Button
        {
            Text = "下一页",
            CustomMinimumSize = new Vector2(96, 34),
            SizeFlagsHorizontal = Control.SizeFlags.ShrinkEnd
        };
        pager.AddChild(nextButton);

        var currentProfile = 1;
        try
        {
            currentProfile = SaveManager.Instance.CurrentProfileId;
        }
        catch
        {
            // Ignore: profile may not be initialized yet.
        }

        var page = 0;
        var fileCache = new Dictionary<int, List<HistoryFile>>();

        List<HistoryFile> FilesFor(int profile)
        {
            if (!fileCache.TryGetValue(profile, out var files))
            {
                files = ListFiles(profile);
                fileCache[profile] = files;
            }
            return files;
        }

        void Refresh(int profile, int requestedPage)
        {
            foreach (var child in list.GetChildren())
                child.QueueFree();

            var files = FilesFor(profile);
            var pageCount = Math.Max(1, (files.Count + PageSize - 1) / PageSize);
            page = Math.Clamp(requestedPage, 0, pageCount - 1);

            prevButton.Disabled = page <= 0;
            nextButton.Disabled = page >= pageCount - 1;
            pageLabel.Text = files.Count == 0
                ? "暂无记录"
                : $"第 {page + 1} / {pageCount} 页（共 {files.Count} 条）";

            if (files.Count == 0)
            {
                WindowKit.AddLabel(list, "该存档没有历史记录。", 15);
                return;
            }

            foreach (var entry in ReadPage(files, page * PageSize, PageSize))
            {
                var row = new HBoxContainer();
                row.AddThemeConstantOverride("separation", 8);
                list.AddChild(row);

                WindowKit.AddInfoBlock(row, Describe(entry.History), 14);

                WindowKit.AddActionButton(row, "复盘", () =>
                {
                    window.QueueFree();
                    onPicked(entry.History, entry.RawJson);
                });

                WindowKit.AddActionButton(row, "导出", () =>
                {
                    ExportDialogs.ExportHistory(entry.History, entry.RawJson, window);
                });
            }
        }

        for (var profile = 1; profile <= 3; profile++)
        {
            var id = profile;
            var tab = WindowKit.AddButton(tabs, id == currentProfile ? $"存档 {id}（当前）" : $"存档 {id}",
                () => Refresh(id, 0), 34);
            tab.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        }

        prevButton.Pressed += () => Refresh(currentProfile, page - 1);
        nextButton.Pressed += () => Refresh(currentProfile, page + 1);

        WindowKit.AddButton(content, "取消", window.QueueFree, 36);
        Refresh(currentProfile, 0);
    }

    private readonly record struct HistoryFile(GameHistory.Entry Entry, long StartTime);

    private static List<HistoryFile> ListFiles(int profile)
    {
        // The game names each history file after its StartTime, so the listing can be sorted without
        // parsing every record. Modded and vanilla history folders are merged; the modded file wins
        // when both exist, because that is the one the current session writes to.
        var byName = new Dictionary<string, HistoryFile>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in GameHistory.List(profile))
        {
            var name = Path.GetFileNameWithoutExtension(entry.FileName);
            var startTime = 0L;
            if (long.TryParse(name, out var parsed))
                startTime = parsed;
            byName.TryAdd(name, new HistoryFile(entry, startTime));
        }

        return byName.Values
            .OrderByDescending(entry => entry.StartTime)
            .ThenByDescending(entry => Path.GetFileNameWithoutExtension(entry.Entry.FileName), StringComparer.Ordinal)
            .ToList();
    }

    private static List<(RunHistory History, string RawJson)> ReadPage(List<HistoryFile> files, int offset, int count)
    {
        var result = new List<(RunHistory History, string RawJson)>(count);
        foreach (var entry in files.Skip(offset).Take(count))
        {
            var history = GameHistory.Load(entry.Entry);
            if (history == null)
                continue;
            // The vanilla file is re-serialized: the export keeps the history readable and importable
            // even though we no longer keep the raw bytes around.
            result.Add((history, JsonSerializationUtility.ToJson(history)));
        }
        return result;
    }

    private static string Describe(RunHistory history)
    {
        var player = history.Players.FirstOrDefault();
        var character = "未知角色";
        if (player != null)
        {
            var model = ModelDb.GetByIdOrNull<CharacterModel>(player.Character);
            character = model?.Title.GetFormattedText() ?? player.Character.Entry;
        }

        var time = DateTimeOffset.FromUnixTimeSeconds(history.StartTime).ToLocalTime().ToString("yyyy-MM-dd HH:mm");
        var result = history.Win ? "胜利" : history.WasAbandoned ? "放弃" : "失败";
        var floors = history.MapPointHistory.Sum(a => a.Count);
        var mode = history.GameMode.ToString();
        return $"{time}  |  {character}  |  A{history.Ascension}  |  {mode}  |  种子 {history.Seed}  |  {result}  |  {floors} 层";
    }
}
