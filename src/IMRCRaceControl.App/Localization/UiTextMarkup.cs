using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Markup;

namespace IMRCRaceControl.Localization;

// Only used on explicitly marked UI captions. Percent-encoding permits literal
// punctuation (commas, apostrophes, braces) without XAML markup parsing issues.
[MarkupExtensionReturnType(typeof(string))]
public sealed class TrExtension : MarkupExtension
{
    public string Text { get; set; } = "";
    public override object ProvideValue(IServiceProvider serviceProvider) => UiLanguage.T(Uri.UnescapeDataString(Text));
}

// For headers and dropdowns, translate the presentation without changing the
// original Content/Header/SelectedValue used by event and dashboard logic.
public sealed class UiTextConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is string text ? UiLanguage.T(text) : value ?? "";
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;
}
