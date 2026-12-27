using Godot;

namespace SeedReview.UI;

/// <summary>
///     Accepts exported JSON through the system clipboard or a manual paste, then uses the same
///     validation and review-start path as file imports.
/// </summary>
internal static class ClipboardImportDialog
{
    internal static void Show()
    {
        var (window, content) = WindowKit.CreateDialog("剪贴板导入复盘记录", 760, 560);
        WindowKit.AddLabel(content,
            "粘贴 SeedReview 详细记录（JSON）或原版历史记录（.run 文件内容），然后开始复盘。", 14);

        var input = new TextEdit
        {
            PlaceholderText = "在此粘贴复盘记录……",
            WrapMode = TextEdit.LineWrappingMode.Boundary,
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            SizeFlagsVertical = Control.SizeFlags.ExpandFill,
            CustomMinimumSize = new Vector2(0, 320)
        };
        content.AddChild(input);

        var errorLabel = WindowKit.AddLabel(content, "", 13);
        errorLabel.AddThemeColorOverride("font_color", Color.FromHtml("#ef9a9a"));
        input.TextChanged += () => errorLabel.Text = "";

        var buttons = new HBoxContainer();
        buttons.AddThemeConstantOverride("separation", 8);
        content.AddChild(buttons);

        WindowKit.AddButton(buttons, "粘贴", () =>
        {
            try
            {
                // Replace rather than insert so stale JSON cannot remain around the pasted record.
                input.Text = DisplayServer.ClipboardGet();
                errorLabel.Text = "";
            }
            catch (Exception error)
            {
                errorLabel.Text = $"无法读取剪贴板：{error.Message}";
            }
        }, 40);

        var startButton = WindowKit.AddButton(buttons, "开始复盘", () =>
        {
            ImportDialog.ImportJson(input.Text, error => errorLabel.Text = error, window.QueueFree);
        }, 40);
        WindowKit.ApplyRecommendedTone(startButton);

        WindowKit.AddButton(buttons, "取消", window.QueueFree, 40);
        input.GrabFocus();
    }
}
