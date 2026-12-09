using Godot;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Saves;
using SeedReview.Models;
using SeedReview.Records;
using SeedReview.Review;

namespace SeedReview.UI;

internal static class RecordPicker
{
    private const int PageSize = 30;

    internal static void Show(Action<DetailedRunRecord> onReview)
    {
        var (window, content) = WindowKit.CreateListWindow("本 Mod 对局记录");
        WindowKit.AddLabel(content,
            $"这里显示本 Mod 持久化保存的详细对局记录（跨存档共享）。可按来源存档分页查看，使用这些记录复盘时会覆写节点随机数。每页 {PageSize} 条。",
            14);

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

        var currentProfile = CurrentProfileId();
        var historyProfiles = BuildHistoryProfileMap();
        var tabDefinitions = new List<(string Label, Func<DetailedRunRecord, bool> Match)>
        {
            ("全部", _ => true)
        };
        for (var profile = 1; profile <= 3; profile++)
        {
            var id = profile;
            tabDefinitions.Add((id == currentProfile ? $"存档 {id}（当前）" : $"存档 {id}",
                record => ProfileOf(record, historyProfiles) == id));
        }
        tabDefinitions.Add(("未标记存档", record => ProfileOf(record, historyProfiles) <= 0));

        var records = RecordStore.LoadAll();
        // Like the vanilla history picker, start on the current save slot when available.
        var activeTab = currentProfile is >= 1 and <= 3 ? currentProfile : 0;
        var page = 0;

        List<DetailedRunRecord> Filtered() => records.Where(tabDefinitions[activeTab].Match).ToList();

        void Refresh(int requestedPage)
        {
            foreach (var child in list.GetChildren())
                child.QueueFree();

            var filtered = Filtered();
            var pageCount = Math.Max(1, (filtered.Count + PageSize - 1) / PageSize);
            page = Math.Clamp(requestedPage, 0, pageCount - 1);

            prevButton.Disabled = page <= 0;
            nextButton.Disabled = page >= pageCount - 1;
            pageLabel.Text = filtered.Count == 0
                ? "暂无记录"
                : $"第 {page + 1} / {pageCount} 页（共 {filtered.Count} 条）";

            if (filtered.Count == 0)
            {
                WindowKit.AddLabel(list, "该分类暂无对局记录。", 15);
                return;
            }

            foreach (var record in filtered.Skip(page * PageSize).Take(PageSize))
            {
                var row = new HBoxContainer();
                row.AddThemeConstantOverride("separation", 8);
                list.AddChild(row);

                WindowKit.AddInfoBlock(row, Describe(record, ProfileOf(record, historyProfiles)), 14);

                WindowKit.AddActionButton(row, "复盘", () =>
                {
                    window.QueueFree();
                    onReview(record);
                });

                WindowKit.AddActionButton(row, "导出", () =>
                {
                    ExportDialogs.ExportRecord(record, window);
                });

                WindowKit.AddActionButton(row, "删除", () =>
                {
                    WindowKit.ShowConfirm("删除记录", $"确定删除种子 {record.Seed} 的记录？", () =>
                    {
                        RecordStore.Delete(record);
                        records = RecordStore.LoadAll();
                        Refresh(page);
                    });
                });
            }
        }

        for (var index = 0; index < tabDefinitions.Count; index++)
        {
            var tabIndex = index;
            var tab = WindowKit.AddButton(tabs, tabDefinitions[index].Label, () =>
            {
                activeTab = tabIndex;
                Refresh(0);
            }, 34);
            tab.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        }

        prevButton.Pressed += () => Refresh(page - 1);
        nextButton.Pressed += () => Refresh(page + 1);

        var footer = new HBoxContainer();
        footer.AddThemeConstantOverride("separation", 8);
        content.AddChild(footer);

        WindowKit.AddButton(footer, "删除全部记录", () =>
        {
            WindowKit.ShowConfirm("删除全部记录", "确定删除本 Mod 保存的所有详细对局记录？此操作不可撤销。", () =>
            {
                RecordStore.DeleteAll();
                records = RecordStore.LoadAll();
                Refresh(0);
            });
        }, 38).SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;

        WindowKit.AddButton(footer, "关闭", window.QueueFree, 38).SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        Refresh(0);
    }

    private static int CurrentProfileId()
    {
        try
        {
            return SaveManager.Instance?.CurrentProfileId ?? 0;
        }
        catch
        {
            return 0;
        }
    }

    /// <summary>
    /// Older records do not store their source save. History files are named after the run's
    /// StartTime and live in per-profile directories, so they can be matched without parsing the
    /// history JSON.
    /// </summary>
    private static Dictionary<long, int> BuildHistoryProfileMap()
    {
        var result = new Dictionary<long, int>();
        try
        {
            var accountRoot = UserDataPathProvider.GetAccountScopedBasePath(null);
            for (var profile = 1; profile <= 3; profile++)
            {
                var candidates = new[]
                {
                    UserDataPathProvider.GetProfileScopedBasePath(profile) + "/saves/history",
                    $"{accountRoot}/profile{profile}/saves/history"
                }.Distinct();
                foreach (var relative in candidates)
                {
                    var path = ProjectSettings.GlobalizePath(relative);
                    if (!Directory.Exists(path))
                        continue;
                    foreach (var file in Directory.GetFiles(path, "*.run"))
                    {
                        if (long.TryParse(Path.GetFileNameWithoutExtension(file), out var startTime))
                            result.TryAdd(startTime, profile);
                    }
                }
            }
        }
        catch
        {
            // Profile inference is best effort; unrecognised records stay in "未标记存档".
        }
        return result;
    }

    private static int ProfileOf(DetailedRunRecord record, IReadOnlyDictionary<long, int> historyProfiles)
    {
        if (record.ProfileId > 0)
            return record.ProfileId;
        return historyProfiles.TryGetValue(record.StartTime, out var profile) ? profile : 0;
    }

    private static string Describe(DetailedRunRecord record, int profileId)
    {
        var character = "未知角色";
        if (!string.IsNullOrWhiteSpace(record.Character))
        {
            try
            {
                var model = ModelDb.GetByIdOrNull<CharacterModel>(ModelId.Deserialize(record.Character));
                character = model?.Title.GetFormattedText() ?? record.Character;
            }
            catch
            {
                character = record.Character;
            }
        }

        var time = DateTimeOffset.FromUnixTimeSeconds(record.StartTime).ToLocalTime().ToString("yyyy-MM-dd HH:mm");
        var save = profileId > 0 ? $"存档 {profileId}" : "未标记存档";
        var status = StatusName(record);
        var mode = ModeName(record.GameMode) + (record.IsCustom ? "（自定义）" : "");
        var review = record.IsReview
            ? "  |  " + ReviewModeName(record.ReviewMode)
            : "";
        return $"{time}  |  {save}  |  {character}  |  A{record.Ascension}  |  {mode}  |  种子 {record.Seed}  |  {record.Nodes.Count} 节点  |  {status}{review}";
    }

    private static string StatusName(DetailedRunRecord record)
    {
        if (!record.Completed)
            return "进行中";
        if (record.Victory == true)
            return "胜利";
        if (record.Abandoned == true)
            return "放弃";
        if (record.Victory == false)
            return "失败";
        // Legacy records written before the outcome fields existed.
        return "已结束";
    }

    private static string ModeName(int value) => (GameMode)value switch
    {
        GameMode.Standard => "标准",
        GameMode.Daily => "每日",
        GameMode.Dread => "恐惧",
        GameMode.Blitz => "速攻",
        _ => ((GameMode)value).ToString()
    };

    private static string ReviewModeName(ReviewMode? mode) => mode switch
    {
        ReviewMode.VanillaRewards => "复盘·奖励序列覆写",
        ReviewMode.DetailedRandom => "复盘·随机数覆写",
        _ => "复盘·未知方式"
    };
}
