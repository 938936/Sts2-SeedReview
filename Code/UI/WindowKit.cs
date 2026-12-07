using Godot;
using MegaCrit.Sts2.Core.Logging;

namespace SeedReview.UI;

internal static class WindowKit
{
    internal static (Window Window, VBoxContainer Content) CreateListWindow(string title, int width = 940, int height = 720)
    {
        var window = new Window
        {
            Title = title,
            Size = new Vector2I(width, height),
            Exclusive = true,
            Unresizable = false,
            MinSize = new Vector2I(640, 480)
        };
        window.CloseRequested += window.QueueFree;

        var margin = new MarginContainer();
        margin.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        margin.AddThemeConstantOverride("margin_left", 14);
        margin.AddThemeConstantOverride("margin_top", 14);
        margin.AddThemeConstantOverride("margin_right", 14);
        margin.AddThemeConstantOverride("margin_bottom", 14);
        window.AddChild(margin);

        var content = new VBoxContainer();
        content.SizeFlagsVertical = Control.SizeFlags.ExpandFill;
        content.AddThemeConstantOverride("separation", 8);
        margin.AddChild(content);

        var tree = Engine.GetMainLoop() as SceneTree;
        if (tree?.Root == null)
        {
            Log.Warn("SeedReview: cannot open window without a SceneTree root.");
            return (window, content);
        }
        tree.Root.AddChild(window);
        window.PopupCentered();
        return (window, content);
    }

    internal static ScrollContainer AddScroll(VBoxContainer parent)
    {
        var scroll = new ScrollContainer
        {
            SizeFlagsVertical = Control.SizeFlags.ExpandFill,
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled
        };
        parent.AddChild(scroll);
        return scroll;
    }

    internal static VBoxContainer AddColumn(Control parent)
    {
        var column = new VBoxContainer
        {
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill
        };
        column.AddThemeConstantOverride("separation", 6);
        parent.AddChild(column);
        return column;
    }

    internal static Button AddButton(Control parent, string text, Action onPressed, int height = 36)
    {
        var button = new Button
        {
            Text = text,
            CustomMinimumSize = new Vector2(0, height),
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill
        };
        button.Pressed += onPressed;
        parent.AddChild(button);
        return button;
    }

    internal static Label AddLabel(Control parent, string text, int fontSize = 14)
    {
        var label = new Label
        {
            Text = text,
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill
        };
        label.AddThemeFontSizeOverride("font_size", fontSize);
        parent.AddChild(label);
        return label;
    }

    internal static void ShowConfirm(string title, string text, Action onConfirmed)
    {
        var tree = Engine.GetMainLoop() as SceneTree;
        if (tree?.Root == null)
            return;
        var dialog = new ConfirmationDialog
        {
            Title = title,
            DialogText = text
        };
        dialog.Confirmed += () =>
        {
            onConfirmed();
            dialog.QueueFree();
        };
        dialog.Canceled += dialog.QueueFree;
        tree.Root.AddChild(dialog);
        dialog.PopupCentered();
    }
}
