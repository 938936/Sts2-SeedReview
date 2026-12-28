using MegaCrit.Sts2.Core.Logging;
using SeedReview.Records;
using SeedReview.Review;
using SeedReview.Storage;
using SeedReview.UI;
using STS2RitsuLib;
using STS2RitsuLib.Settings;
using STS2RitsuLib.Utils.Persistence;

namespace SeedReview.Config;

internal static class SettingsPage
{
    internal static void Register(string modId)
    {
        try
        {
            RitsuLibFramework.RegisterModSettings(modId, page => page
                .WithTitle(ModSettingsText.Literal("种子复盘"))
                .WithModDisplayName(ModSettingsText.Literal("种子复盘 SeedReview"))
                .WithDescription(ModSettingsText.Literal(
                    "复盘历史对局：按原对局的卡牌/药水奖励序列或节点随机数覆写当前对局，避免因决策造成奖励偏差。"))
                .AddSection("review", section => section
                    .WithTitle(ModSettingsText.Literal("复盘入口"))
                    .AddButton(
                        "review_records",
                        ModSettingsText.Literal("使用详细对局记录复盘"),
                        ModSettingsText.Literal("选择详细记录"),
                        () => RecordPicker.Show(ReviewStarter.StartFromRecord),
                        ModSettingsButtonTone.Accent,
                        ModSettingsText.Literal("查看、删除、导出单条记录或使用本 Mod 持久化的详细对局记录。记录会覆写奖励与节点随机数。"))
                    .AddButton(
                        "review_history",
                        ModSettingsText.Literal("历史记录复盘"),
                        ModSettingsText.Literal("选择历史对局"),
                        () => HistoryPicker.Show((history, json) => ReviewStarter.StartFromHistory(history, json)),
                        ModSettingsButtonTone.Accent,
                        ModSettingsText.Literal("从存档 1/2/3 的历史记录中选择一局开始复盘。"))
                    .AddButton(
                        "review_import",
                        ModSettingsText.Literal("导入记录复盘"),
                        ModSettingsText.Literal("导入文件"),
                        ImportDialog.Show,
                        ModSettingsButtonTone.Normal,
                        ModSettingsText.Literal("导入本 Mod 导出的对局记录（json / zip）或原版历史记录文件（.run）。导入的详细记录保存在「未指定存档」。"))
                    .AddButton(
                        "review_clipboard_import",
                        ModSettingsText.Literal("剪贴板导入"),
                        ModSettingsText.Literal("粘贴记录"),
                        ClipboardImportDialog.Show,
                        ModSettingsButtonTone.Normal,
                        ModSettingsText.Literal("从剪贴板粘贴本 Mod 详细记录或原版历史记录的文本内容，校验格式后开始复盘。"))
                    .AddParagraph(
                        "review_note",
                        ModSettingsText.Literal(
                            "原版历史记录缺少未选择事件的奖励与节点随机数，因此只能使用奖励序列覆写；" +
                            "本 Mod 记录的详细对局可以按节点恢复随机数，使复盘奖励与原局一致。")))
                .AddSection("logs", section => section
                    .WithTitle(ModSettingsText.Literal("日志与导出"))
                    .AddButton(
                        "export_logs",
                        ModSettingsText.Literal("导出复盘日志"),
                        ModSettingsText.Literal("选择日志"),
                        ExportDialogs.ExportLogs,
                        ModSettingsButtonTone.Accent,
                        ModSettingsText.Literal("按来源存档选择任意已保存的复盘日志，单独打包导出或删除，用于问题反馈。"))
                    .AddButton(
                        "export_records",
                        ModSettingsText.Literal("导出对局记录"),
                        ModSettingsText.Literal("导出 ZIP"),
                        ExportDialogs.ExportRecords,
                        ModSettingsButtonTone.Normal,
                        ModSettingsText.Literal("将本 Mod 保存的全部详细对局记录打包导出。"))
                    .AddButton(
                        "open_data_folder",
                        ModSettingsText.Literal("打开记录目录"),
                        ModSettingsText.Literal("打开文件夹"),
                        ModData.ShowFolder,
                        ModSettingsButtonTone.Normal,
                        ModSettingsText.Literal("在文件管理器中打开本 Mod 的日志、记录与导出存储目录。"))
                    .AddButton(
                        "delete_records",
                        ModSettingsText.Literal("删除全部对局记录"),
                        ModSettingsText.Literal("删除"),
                        () => WindowKit.ShowConfirm("删除全部记录", "确定删除全部详细对局记录？此操作不可撤销。",
                            RecordStore.DeleteAll),
                        ModSettingsButtonTone.Danger,
                        ModSettingsText.Literal("删除本 Mod 持久化保存的所有详细对局记录。")))
                .AddSection("options", section => section
                    .WithTitle(ModSettingsText.Literal("选项"))
                    .AddToggle(
                        "auto_record",
                        ModSettingsText.Literal("自动记录详细对局"),
                        new ModSettingsValueBinding<SeedReviewSettings, bool>(
                            modId,
                            "settings",
                            SaveScope.Global,
                            s => s.AutoRecord,
                            (s, value) => s.AutoRecord = value),
                        ModSettingsText.Literal("开启标准或恐惧模式对局时自动记录节点随机数、奖励与事件信息。"))));
        }
        catch (Exception error)
        {
            Log.Error($"SeedReview: failed to register settings page: {error}");
        }
    }
}
