using Godot;
using MegaCrit.Sts2.Core.Nodes.Screens.MainMenu;

namespace SeedReview.UI;

internal static class UiHelpers
{
    /// <summary>
    /// Closes RitsuLib's full-screen settings workspace before starting a review run.
    /// <para>
    /// Hiding <c>RitsuModSettingsSubmenu</c> alone is not enough: RitsuLib draws a separate
    /// full-screen backdrop (<c>_fixedBackdrop</c>) that is only hidden when the submenu stack is
    /// actually popped. Leaving it behind produced a dark overlay that stayed on top of the new
    /// run until the player pressed Escape.
    /// </para>
    /// </summary>
    internal static void CloseRitsuSettingsOverlay()
    {
        try
        {
            var tree = Engine.GetMainLoop() as SceneTree;
            var root = tree?.Root;
            if (root == null)
                return;

            var submenu = root.FindChild("RitsuModSettingsSubmenu", true, false);
            if (submenu != null)
            {
                var stack = FindAncestor<NSubmenuStack>(submenu);
                if (stack != null)
                {
                    // Pop() raises StackModified, which lets RitsuLib hide its backdrop and
                    // restore focus exactly as the Escape key would.
                    while (stack.SubmenusOpen)
                        stack.Pop();
                }
                else
                {
                    // Unknown host layout: at least make the submenu itself invisible.
                    if (submenu is CanvasItem item)
                        item.Hide();
                }
            }

            HideWorkspaceBackdrop(root);
        }
        catch
        {
            // UI cleanup must never block starting a review.
        }
    }

    private static T? FindAncestor<T>(Node node) where T : Node
    {
        var cursor = node.GetParent();
        while (cursor != null)
        {
            if (cursor is T match)
                return match;
            cursor = cursor.GetParent();
        }
        return null;
    }

    private static void HideWorkspaceBackdrop(Node root)
    {
        // Fallback for hosts that are not exposed as an NSubmenuStack. The backdrop is the only
        // full-rect ColorRect directly under the "WorkspaceCanvasLayer" canvas.
        var workspace = root.FindChild("WorkspaceCanvasLayer", true, false);
        if (workspace == null)
            return;
        foreach (var child in workspace.GetChildren())
            if (child is ColorRect rect && !rect.Name.ToString().Contains("Transition"))
                rect.Hide();
    }
}
