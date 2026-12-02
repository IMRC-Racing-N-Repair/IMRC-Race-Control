namespace IMRCRaceControl.Core;

// The operator zoom remains independent of Windows DPI. Only shrink below
// the baseline when the physical client area is exceptionally small.
public readonly record struct DesktopDisplayLayout(double ScaleX, double ScaleY, bool Compact)
{
    public static DesktopDisplayLayout Resolve(double dpiX, double dpiY, double widthPixels, double heightPixels)
    {
        dpiX = double.IsFinite(dpiX) && dpiX > 0 ? dpiX : 1;
        dpiY = double.IsFinite(dpiY) && dpiY > 0 ? dpiY : 1;
        var width = widthPixels > 0 && double.IsFinite(widthPixels) ? widthPixels : 1360;
        var height = heightPixels > 0 && double.IsFinite(heightPixels) ? heightPixels : 790;
        var fit = Math.Min(1, Math.Min(width / 1120, height / 580));
        return new(fit / dpiX, fit / dpiY, width < 1400 || height < 740);
    }

    public static double WindowDips(double designPixels, double workPixels, double dpi) =>
        Math.Min(designPixels, workPixels) / (double.IsFinite(dpi) && dpi > 0 ? dpi : 1);
}
