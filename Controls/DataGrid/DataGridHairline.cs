using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;

namespace PatChes.Controls.DataGrid;

/// <summary>
/// Computes 1-physical-pixel hairline thicknesses in DIPs so 0.5-DIP borders do not round down to 0 at 100% DPI.
/// </summary>
internal static class DataGridHairline
{
    internal static double GetThickness(double scale) =>
        scale > 0 && double.IsFinite(scale)
            ? LayoutHelper.RoundLayoutValue(1.0 / scale, scale)
            : 1.0;

    internal static double GetThickness(Layoutable? layoutable) =>
        GetThickness(layoutable != null ? LayoutHelper.GetLayoutScale(layoutable) : 1.0);

    internal static void AttachScalingListener(Visual visual, ref TopLevel? currentTopLevel, EventHandler handler)
    {
        var nextTopLevel = TopLevel.GetTopLevel(visual);
        if (ReferenceEquals(currentTopLevel, nextTopLevel))
            return;

        if (currentTopLevel != null)
            currentTopLevel.ScalingChanged -= handler;

        currentTopLevel = nextTopLevel;
        if (currentTopLevel != null)
            currentTopLevel.ScalingChanged += handler;
    }

    internal static void DetachScalingListener(ref TopLevel? currentTopLevel, EventHandler handler)
    {
        if (currentTopLevel == null)
            return;

        currentTopLevel.ScalingChanged -= handler;
        currentTopLevel = null;
    }
}
