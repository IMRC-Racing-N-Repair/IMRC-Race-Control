using System.Globalization;
using System.Windows.Data;
using System.Windows.Media;

namespace IMRCRaceControl.Controls;

/// <summary>Keep the class hue, while making its text readable against any theme header.</summary>
public sealed class PracticeClassAccentConverter : IMultiValueConverter
{
    public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
    {
        var background = values.Length > 1 && values[1] is SolidColorBrush header
            ? header.Color : Color.FromRgb(21, 44, 60);
        var color = Color.FromRgb(130, 152, 167);
        if (values.Length > 0 && values[0] is string hex && !string.IsNullOrWhiteSpace(hex))
        {
            try { if (ColorConverter.ConvertFromString(hex) is Color parsed) color = parsed; }
            catch (FormatException) { /* Neutral fallback for unexpected metadata. */ }
        }

        var white = Colors.White;
        var black = Colors.Black;
        var target = Contrast(white, background) >= Contrast(black, background) ? white : black;
        // Adjust only when contrast is insufficient, preserving the assigned hue.
        var adjusted = color;
        for (var i = 1; i <= 20 && Contrast(adjusted, background) < 4.5; i++)
            adjusted = Blend(color, target, i / 20.0);
        var brush = new SolidColorBrush(adjusted);
        brush.Freeze();
        return brush;
    }

    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();

    private static Color Blend(Color a, Color b, double t) => Color.FromRgb(
        (byte)Math.Round(a.R + (b.R - a.R) * t),
        (byte)Math.Round(a.G + (b.G - a.G) * t),
        (byte)Math.Round(a.B + (b.B - a.B) * t));

    private static double Lum(Color c)
    {
        static double Linear(byte b)
        {
            var v = b / 255.0;
            return v <= 0.04045 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4);
        }
        return 0.2126 * Linear(c.R) + 0.7152 * Linear(c.G) + 0.0722 * Linear(c.B);
    }

    private static double Contrast(Color a, Color b)
    {
        var la = Lum(a);
        var lb = Lum(b);
        return (Math.Max(la, lb) + 0.05) / (Math.Min(la, lb) + 0.05);
    }
}
