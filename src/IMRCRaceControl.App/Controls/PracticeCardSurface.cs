using System.Windows;
using System.Windows.Controls;
using IMRCRaceControl.Models;

namespace IMRCRaceControl.Controls;

// Preserve the readable 360-unit design width, but let the lap history use
// the entire allocated height. Only scale the whole card down when multiple
// rows leave too little room for its minimum design surface.
public sealed class PracticeCardSurface : Viewbox
{
    internal const double DesignWidth = 360;
    internal const double MinimumDesignHeight = 320;

    protected override Size MeasureOverride(Size availableSize)
    {
        if (Child is FrameworkElement surface)
        {
            // Reserve space for the fixed header, timing rows and at least some history.
            // Extra operator-selected stats wrap three across and expand the minimum.
            var count = (surface.DataContext as PracticeCardViewModel)?.VisibleStats.Count ?? 3;
            var minimum = MinimumDesignHeight + Math.Max(0, (count + 2) / 3 - 1) * 60;
            var height = double.IsFinite(availableSize.Width) && availableSize.Width > 0 &&
                         double.IsFinite(availableSize.Height)
                ? Math.Max(minimum, availableSize.Height * DesignWidth / availableSize.Width)
                : minimum;
            if (surface.Height != height) surface.Height = height;
        }
        return base.MeasureOverride(availableSize);
    }
}
