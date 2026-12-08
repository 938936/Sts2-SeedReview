using Godot;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Runs;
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
            $"这里显示本 Mod 持久化保存的详细对局记录（跨存档共享）。使用这些记录复盘时会覆写节点随机数。每页 {PageSize} 条。",
            14);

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

        var records = RecordStore.LoadAll();
        var page = 0;

        void Refresh(int requestedPage)
        {
            foreach (var child in list.GetChildren())
                child.QueueFree();

            var pageCount = Math.Max(1, (records.Count + PageSize - 1) / PageSize);
            page = Math.Clamp(requestedPage, 0, pageCount - 1);

            prevButton.Disabled = page <= 0;
            nextButton.Disabled = page >= pageCount - 1;
            pageLabel.Text = records.Count == 0
                ? "暂无记录"
                : $"第 {page + 1} / {pageCount} 页（共 {records.Count} 条）";

            if (records.Count == 0)
            {
                WindowKit.AddLabel(list, "暂无对局记录。", 15);
                return;
            }

            foreach (var record in records.Skip(page * PageSize).Take(PageSize))
            {
                var row = new HBoxContainer();
                row.AddThemeConstantOverride("separation", 8);
                list.AddChild(row);

                WindowKit.AddInfoBlock(row, Describe(record), 14);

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

    private static string Describe(DetailedRunRecord record)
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
        var status = record.Completed ? "已结束" : "进行中";
        var mode = ModeName(record.GameMode) + (record.IsCustom ? "（自定义）" : "");
        var review = record.IsReview
            ? "  |  " + ReviewModeName(record.ReviewMode)
            : "";
        return $"{time}  |  {character}  |  A{record.Ascension}  |  {mode}  |  种子 {record.Seed}  |  {record.Nodes.Count} 节点  |  {status}{review}";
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
