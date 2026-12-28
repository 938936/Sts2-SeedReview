using Godot;
using MegaCrit.Sts2.Core.Saves;
using SeedReview.Review;
using STS2RitsuLib.Ui.Toast;

namespace SeedReview.UI;

/// <summary>Historical replay-log picker with the same save-slot tabs as the detailed record picker.</summary>
internal static class LogPicker
{
    private const int PageSize = 30;

    internal static void Show()
    {
        var (window, content) = WindowKit.CreateListWindow("导出复盘日志");
        WindowKit.AddLabel(content,
            $"这里仅显示已经保存的复盘日志，可按来源存档分页查看。每页 {PageSize} 条；每条日志都可以单独导出或删除。",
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

        var currentProfile = RecordPicker.CurrentProfileId();
        var historyProfiles = RecordPicker.BuildHistoryProfileMap();
        var entries = ReviewLog.ListLogs();
        var tabDefinitions = new List<(string Label, Func<ReviewLogEntry, bool> Match)>
        {
            ("全部", _ => true)
        };
        for (var profile = 1; profile <= 3; profile++)
        {
            var id = profile;
            tabDefinitions.Add((id == currentProfile ? $"存档 {id}（当前）" : $"存档 {id}",
                entry => RecordPicker.ProfileOf(entry.DisplayRecord(), historyProfiles) == id));
        }
        tabDefinitions.Add(("未指定存档",
            entry => RecordPicker.ProfileOf(entry.DisplayRecord(), historyProfiles) <= 0));

        // Like the detailed record picker, start on the current save slot when available.
        var activeTab = currentProfile is >= 1 and <= 3 ? currentProfile : 0;
        var page = 0;

        List<ReviewLogEntry> Filtered() => entries.Where(tabDefinitions[activeTab].Match).ToList();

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
                ? "暂无日志"
                : $"第 {page + 1} / {pageCount} 页（共 {filtered.Count} 条）";

            if (filtered.Count == 0)
            {
                WindowKit.AddLabel(list, "该分类暂无复盘日志。", 15);
                return;
            }

            foreach (var entry in filtered.Skip(page * PageSize).Take(PageSize))
            {
                var row = new HBoxContainer();
                row.AddThemeConstantOverride("separation", 8);
                list.AddChild(row);

                var record = entry.DisplayRecord();
                var profileId = RecordPicker.ProfileOf(record, historyProfiles);
                WindowKit.AddInfoBlock(row,
                    RecordPicker.Describe(record, profileId, $"{entry.FileCount} 个日志文件"), 14);

                WindowKit.AddActionButton(row, "导出", () =>
                {
                    ExportDialogs.ExportLog(entry, window);
                });

                WindowKit.AddActionButton(row, "删除", () =>
                {
                    WindowKit.ShowConfirm("删除复盘日志",
                        $"确定删除种子 {record.Seed} 的这份复盘日志？此操作不可撤销。", () =>
                        {
                            if (!ReviewLog.DeleteLogs(entry.Folder))
                            {
                                RitsuToastService.ShowError("删除复盘日志失败。", "种子复盘");
                                return;
                            }
                            entries = ReviewLog.ListLogs();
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

        WindowKit.AddButton(content, "关闭", window.QueueFree, 38);
        Refresh(0);
    }
}
