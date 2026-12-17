using AiUsage.Core;

namespace AiUsage.App.UI;

internal static class OverlayPlacement
{
    // Offsets are positive left/down from the working area's top-right corner.
    internal static Rectangle Fit(Rectangle workArea, Size requested, WindowPosition offsets)
    {
        int width = Math.Clamp(requested.Width, 1, Math.Max(1, workArea.Width));
        int height = Math.Clamp(requested.Height, 1, Math.Max(1, workArea.Height));
        int right = Math.Clamp(offsets.RightOffset, 0, Math.Max(0, workArea.Width - width));
        int top = Math.Clamp(offsets.TopOffset, 0, Math.Max(0, workArea.Height - height));
        return new Rectangle(workArea.Right - width - right, workArea.Top + top, width, height);
    }
}
