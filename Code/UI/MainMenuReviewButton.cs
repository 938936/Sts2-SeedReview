using Godot;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Nodes.Screens.MainMenu;
using STS2RitsuLib.Settings;
using STS2RitsuLib.Ui.Toast;

namespace SeedReview.UI;

/// <summary>
///     Adds a main-menu shortcut below RitsuLib's settings icon that opens this mod's settings page.
///     <para>
///         RitsuLib places its own 64x64 shortcut under the patch-notes button. The group is created
///         by another Harmony patch, so the position is re-evaluated every frame and follows the
///         RitsuLib icon once it exists.
///     </para>
/// </summary>
internal static class MainMenuReviewButton
{
    private const string GroupName = "SeedReviewMainMenuReview";
    private const string ButtonName = "SeedReviewMainMenuReviewButton";
    private const string RitsuGroupName = "RitsuLibMainMenuModSettings";
    private const float ButtonSize = 64f;
    private const float Gap = 8f;

    internal static void Install(NMainMenu menu)
    {
        try
        {
            if (!GodotObject.IsInstanceValid(menu))
                return;

            if (menu.GetNodeOrNull<Control>(GroupName) is { } existing)
            {
                Sync(menu, existing);
                return;
            }

            if (menu.GetNodeOrNull<Control>("%PatchNotesButton") == null)
                return;

            var group = new Control
            {
                Name = GroupName,
                MouseFilter = Control.MouseFilterEnum.Ignore,
                CustomMinimumSize = new Vector2(ButtonSize, ButtonSize)
            };

            var button = new Button
            {
                Name = ButtonName,
                Text = "复盘",
                TooltipText = "打开种子复盘设置",
                FocusMode = Control.FocusModeEnum.All,
                MouseFilter = Control.MouseFilterEnum.Stop,
                CustomMinimumSize = new Vector2(ButtonSize, ButtonSize),
                OffsetLeft = 0f,
                OffsetTop = 0f,
                OffsetRight = ButtonSize,
                OffsetBottom = ButtonSize
            };
            button.AddThemeFontSizeOverride("font_size", 18);
            button.Pressed += OpenSettings;
            group.AddChild(button);

            var sync = new MainMenuReviewButtonSync();
            sync.Configure(menu, group);
            group.AddChild(sync);

            menu.AddChild(group);
            Sync(menu, group);
        }
        catch (Exception error)
        {
            Log.Warn($"SeedReview: could not add main-menu review button: {error.Message}");
        }
    }

    internal static void Sync(NMainMenu menu, Control group)
    {
        if (!GodotObject.IsInstanceValid(menu) || !GodotObject.IsInstanceValid(group))
            return;

        var patchNotes = menu.GetNodeOrNull<Control>("%PatchNotesButton");
        if (patchNotes == null || !GodotObject.IsInstanceValid(patchNotes))
        {
            group.Visible = false;
            return;
        }

        var ritsu = menu.GetNodeOrNull<Control>(RitsuGroupName);
        var ritsuVisible = ritsu != null && GodotObject.IsInstanceValid(ritsu) && ritsu.Visible;

        group.AnchorLeft = patchNotes.AnchorLeft;
        group.AnchorTop = patchNotes.AnchorTop;
        group.AnchorRight = patchNotes.AnchorRight;
        group.AnchorBottom = patchNotes.AnchorBottom;
        group.GrowHorizontal = patchNotes.GrowHorizontal;
        group.GrowVertical = patchNotes.GrowVertical;
        group.OffsetLeft = patchNotes.OffsetLeft;
        group.OffsetRight = patchNotes.OffsetRight;

        var top = (ritsuVisible ? ritsu!.OffsetBottom : patchNotes.OffsetBottom) + Gap;
        group.OffsetTop = top;
        group.OffsetBottom = top + ButtonSize;

        var visible = !menu.SubmenuStack.SubmenusOpen &&
                      patchNotes.Visible &&
                      (menu.PatchNotesScreen is not { } screen ||
                       !GodotObject.IsInstanceValid(screen) ||
                       (!screen.IsOpen && !screen.Visible));

        group.Visible = visible;
        if (group.GetNodeOrNull<Button>(ButtonName) is { } button)
            button.Disabled = !visible;
    }

    private static void OpenSettings()
    {
        try
        {
            var result = ModSettingsNavigator.RequestOpenByIds(ModEntry.Id, null, null, null);
            if (result.Success)
                return;

            Log.Warn($"SeedReview: could not open review settings page: {result.Message}");
            RitsuToastService.ShowError($"无法打开设置页：{result.Message}", "种子复盘");
        }
        catch (Exception error)
        {
            Log.Error($"SeedReview: failed to open review settings page: {error}");
            RitsuToastService.ShowError("无法打开设置页。", "种子复盘");
        }
    }

    private sealed class MainMenuReviewButtonSync : Node
    {
        private NMainMenu? _menu;
        private Control? _group;

        internal void Configure(NMainMenu menu, Control group)
        {
            _menu = menu;
            _group = group;
        }

        public override void _Process(double delta)
        {
            if (_menu is not { } menu ||
                _group is not { } group ||
                !GodotObject.IsInstanceValid(menu) ||
                !GodotObject.IsInstanceValid(group))
            {
                QueueFree();
                return;
            }

            MainMenuReviewButton.Sync(menu, group);
        }
    }
}
