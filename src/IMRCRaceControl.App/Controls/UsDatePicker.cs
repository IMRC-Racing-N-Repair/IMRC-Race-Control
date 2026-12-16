using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using IMRCRaceControl.Core;

namespace IMRCRaceControl.Controls;

/// <summary>A normal editable US date field with the WPF calendar available on demand.</summary>
public sealed class UsDatePicker : UserControl
{
    private const string DateHint = "Enter MM/DD/YYYY (for example, 01/01/2000).";
    private readonly TextBox _input = new() { Margin = new Thickness(0), MinWidth = 0, ToolTip = DateHint };
    private readonly Calendar _calendar = new() { SelectionMode = CalendarSelectionMode.SingleDate,
        Language = XmlLanguage.GetLanguage("en-US") };
    private readonly Popup _popup = new() { Placement = PlacementMode.Bottom, StaysOpen = false };
    private DateTime? _selectedDate;
    private bool _syncing, _invalid;

    public event EventHandler? SelectedDateChanged;
    public event EventHandler? ValidationFailed;

    public DateTime? SelectedDate
    {
        get => _selectedDate;
        set
        {
            var next = value?.Date;
            var changed = _selectedDate != next || _invalid;
            _selectedDate = next;
            _input.Text = UsDateText.Format(next);
            _invalid = false;
            _input.SetResourceReference(BorderBrushProperty, "BorderBrush");
            _input.ToolTip = DateHint;
            if (next is DateTime day) _calendar.DisplayDate = day;
            if (changed) SelectedDateChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public DateTime DisplayDate
    {
        get => _calendar.DisplayDate;
        set => _calendar.DisplayDate = value;
    }

    public bool IsInputValid => UsDateText.TryParse(_input.Text, out _);
    public bool IsDropDownOpen
    {
        get => _popup.IsOpen;
        set
        {
            if (value)
            {
                Commit();
                _syncing = true;
                try
                {
                    _calendar.DisplayMode = CalendarMode.Month;
                    _calendar.SelectedDate = _selectedDate;
                    if (_selectedDate is DateTime day) _calendar.DisplayDate = day;
                }
                finally { _syncing = false; }
            }
            _popup.IsOpen = value;
        }
    }

    internal TextBox Input => _input;
    internal Calendar CalendarControl => _calendar;
    internal Style CalendarStyle => _calendar.Style;

    public UsDatePicker()
    {
        Focusable = false;
        Margin = new Thickness(0, 3, 0, 6);
        MinHeight = 22;
        AutomationProperties.SetName(_input, "Date (MM/DD/YYYY)");
        var button = new Button { Content = "\uE787", FontFamily = new FontFamily("Segoe MDL2 Assets"),
            FontSize = 14, Width = 26, MinWidth = 0, MinHeight = 22, Padding = new Thickness(0),
            Margin = new Thickness(2, 0, 0, 0), VerticalAlignment = VerticalAlignment.Stretch,
            ToolTip = "Open calendar" };
        AutomationProperties.SetName(button, "Open calendar");
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.Children.Add(_input);
        var watermark = new TextBlock { Text = "MM/DD/YYYY", Margin = new Thickness(6, 0, 2, 0),
            VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false };
        watermark.SetResourceReference(ForegroundProperty, "MutedBrush");
        grid.Children.Add(watermark);
        void UpdateWatermark() => watermark.Visibility =
            _input.Text.Length == 0 && !_input.IsKeyboardFocusWithin ? Visibility.Visible : Visibility.Collapsed;
        _input.TextChanged += (_, _) => UpdateWatermark();
        _input.GotKeyboardFocus += (_, _) => UpdateWatermark();
        _input.LostKeyboardFocus += (_, _) => UpdateWatermark();
        UpdateWatermark();
        Grid.SetColumn(button, 1);
        grid.Children.Add(button);
        _calendar.SetResourceReference(StyleProperty, "DatePickerCalendarStyle");
        _popup.PlacementTarget = grid;
        _popup.Child = _calendar;
        grid.Children.Add(_popup);
        Content = grid;

        _input.LostKeyboardFocus += (_, _) => Commit();
        _input.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                Commit();
                e.Handled = true;
            }
            else if (e.SystemKey == Key.Down && Keyboard.Modifiers.HasFlag(ModifierKeys.Alt))
            {
                IsDropDownOpen = true;
                e.Handled = true;
                _calendar.Focus();
            }
        };
        button.Click += (_, _) => { IsDropDownOpen = !_popup.IsOpen; };
        _calendar.SelectedDatesChanged += (_, _) =>
        {
            if (!_syncing && _calendar.SelectedDate is DateTime day)
                SelectedDate = day;
        };
        // Close when a day is clicked, including the already-selected day.
        // Leave month/year navigation and arrow-key browsing open.
        _calendar.AddHandler(MouseLeftButtonUpEvent, new MouseButtonEventHandler((_, e) =>
        {
            for (var element = e.OriginalSource as DependencyObject; element is Visual; element = VisualTreeHelper.GetParent(element))
            {
                if (element is not CalendarDayButton) continue;
                if (_calendar.SelectedDate is DateTime day) SelectedDate = day;
                IsDropDownOpen = false;
                break;
            }
        }), true);
        _calendar.PreviewKeyDown += (_, e) =>
        {
            if (e.Key is not (Key.Enter or Key.Escape)) return;
            IsDropDownOpen = false;
            _input.Focus();
            e.Handled = true;
        };
        Unloaded += (_, _) => _popup.IsOpen = false;
    }

    /// <summary>Commit typed text on Enter, focus loss or before a consuming action.</summary>
    public bool Commit()
    {
        if (UsDateText.TryParse(_input.Text, out var date))
        {
            SelectedDate = date;
            return true;
        }
        _invalid = true;
        _input.BorderBrush = Brushes.IndianRed;
        _input.ToolTip = "Invalid date. " + DateHint;
        ValidationFailed?.Invoke(this, EventArgs.Empty);
        return false;
    }
}
