using Godot;
using MegaCrit.Sts2.Core.Logging;

namespace SeedReview.UI;

internal static class WindowKit
{
    internal static (Window Window, VBoxContainer Content) CreateListWindow(string title, int width = 940, int height = 720)
        => CreateWindow(title, width, height, false, new Vector2I(640, 480));

    /// <summary>
    ///     Small, non-resizable window used for modal questions such as the version warning. It uses
    ///     the same margins and column layout as the list windows so buttons and labels line up.
    /// </summary>
    internal static (Window Window, VBoxContainer Content) CreateDialog(string title, int width = 640,
        int height = 320)
        => CreateWindow(title, width, height, true, new Vector2I(480, 220));

    private static (Window Window, VBoxContainer Content) CreateWindow(string title, int width, int height,
        bool resizable, Vector2I minSize)
    {
        var window = new Window
        {
            Title = title,
            Size = new Vector2I(width, height),
            Exclusive = true,
            Unresizable = !resizable,
            MinSize = minSize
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

    /// <summary>
    ///     Adds a fixed-size button for the right side of a list row. Unlike <see cref="AddButton"/>
    ///     it does not expand, so it keeps its width while the row's information block fills the rest.
    /// </summary>
    internal static Button AddActionButton(Control parent, string text, Action onPressed, int width = 84,
        int height = 42)
    {
        var button = new Button
        {
            Text = text,
            CustomMinimumSize = new Vector2(width, height),
            SizeFlagsHorizontal = Control.SizeFlags.ShrinkEnd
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

    /// <summary>
    ///     Adds a fixed-left, wrapping information block that can live next to action buttons.
    ///     <para>
    ///         A plain <see cref="Button"/> whose text is long reports a minimum width equal to the
    ///         full text, which pushes sibling buttons outside the window. A wrapping <see cref="Label"/>
    ///         inside a panel only reports a tiny minimum width, so the row never grows past its
    ///         container and the right-side action buttons always stay visible.
    ///     </para>
    /// </summary>
    internal static Label AddInfoBlock(Control parent, string text, int fontSize = 14)
    {
        var panel = new PanelContainer
        {
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            SizeFlagsVertical = Control.SizeFlags.Fill,
            MouseFilter = Control.MouseFilterEnum.Ignore
        };

        var margin = new MarginContainer
        {
            MouseFilter = Control.MouseFilterEnum.Ignore
        };
        margin.AddThemeConstantOverride("margin_left", 10);
        margin.AddThemeConstantOverride("margin_top", 6);
        margin.AddThemeConstantOverride("margin_right", 10);
        margin.AddThemeConstantOverride("margin_bottom", 6);
        panel.AddChild(margin);

        var label = new Label
        {
            Text = text,
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            MouseFilter = Control.MouseFilterEnum.Ignore
        };
        label.AddThemeFontSizeOverride("font_size", fontSize);
        margin.AddChild(label);

        parent.AddChild(panel);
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

    /// <summary>
    ///     Paints a button green so the recommended choice in a modal question stands out from the
    ///     neutral buttons. Only the style boxes and font colours are overridden, so the button keeps
    ///     the host theme's size and focus behaviour.
    /// </summary>
    internal static void ApplyRecommendedTone(Button button)
    {
        var normal = GreenStyle(Color.FromHtml("#2e7d32"));
        var hover = GreenStyle(Color.FromHtml("#388e3c"));
        var pressed = GreenStyle(Color.FromHtml("#1b5e20"));
        var focus = GreenStyle(Color.FromHtml("#43a047"));
        focus.BorderWidthLeft = 1;
        focus.BorderWidthTop = 1;
        focus.BorderWidthRight = 1;
        focus.BorderWidthBottom = 1;
        focus.BorderColor = Color.FromHtml("#81c784");

        button.AddThemeStyleboxOverride("normal", normal);
        button.AddThemeStyleboxOverride("hover", hover);
        button.AddThemeStyleboxOverride("pressed", pressed);
        button.AddThemeStyleboxOverride("focus", focus);
        foreach (var name in new[] { "font_color", "font_hover_color", "font_pressed_color", "font_focus_color" })
            button.AddThemeColorOverride(name, Colors.White);
    }

    private static StyleBoxFlat GreenStyle(Color color)
    {
        var style = new StyleBoxFlat
        {
            BgColor = color,
            ContentMarginLeft = 14,
            ContentMarginRight = 14,
            ContentMarginTop = 6,
            ContentMarginBottom = 6
        };
        style.CornerRadiusTopLeft = 4;
        style.CornerRadiusTopRight = 4;
        style.CornerRadiusBottomLeft = 4;
        style.CornerRadiusBottomRight = 4;
        return style;
    }
}
