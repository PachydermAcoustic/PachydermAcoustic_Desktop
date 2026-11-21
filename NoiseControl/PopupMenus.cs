using Eto.Drawing;
using Eto.Forms;

namespace Pachyderm.Desktop.Noise;

internal static class PopupMenus
{
    internal static void ShowAt(ContextMenu menu, Control source, PointF click)
    {
        // Native GPU child controls are not reliable popup anchors. Keep the click
        // position, but express it relative to the window instead.
        var anchor = (Control)source.ParentWindow ?? source;
        var location = anchor.PointFromScreen(source.PointToScreen(click));
        menu.Show(anchor, location);
    }
}
