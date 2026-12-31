using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using IMRCRaceControl.Localization;
using IMRCRaceControl.Models;

namespace IMRCRaceControl.Dialogs;

/// <summary>Choose initial event classes, or append additional classes without modifying the existing roster.</summary>
public partial class EventEditorDialog : Window
{
    private readonly Func<Window, IReadOnlyList<ClassDefinition>, ClassDefinition?>? _createClass;
    private readonly bool _addOnly;
    private readonly List<ClassDefinition> _staged = [];
    private readonly List<ToggleButton> _cards = [];
    public string EventName { get; private set; } = "Race Day";
    public DateTime EventDate { get; private set; } = DateTime.Today;
    public IReadOnlyList<string> SelectedClassIds => _cards.Where(c => c.IsChecked == true)
        .Select(c => ((ClassDefinition)c.Tag).Id).ToList();
    public IReadOnlyList<ClassDefinition> SelectedNewClasses => _staged.Where(c => SelectedClassIds.Contains(c.Id, StringComparer.OrdinalIgnoreCase)).ToList();

    public EventEditorDialog() : this(null) { }

    public EventEditorDialog(IEnumerable<ClassDefinition>? classes,
        Func<Window, IReadOnlyList<ClassDefinition>, ClassDefinition?>? createClass = null, bool addOnly = false)
    {
        _createClass = createClass;
        _addOnly = addOnly;
        InitializeComponent();
        Width = Math.Min(720, SystemParameters.WorkArea.Width * .95);
        MaxHeight = SystemParameters.WorkArea.Height * .94;
        ClassCardScroll.MaxHeight = Math.Max(100, Math.Min(300, SystemParameters.WorkArea.Height - 320));
        EventDateText.Text = DateTime.Now.ToString("MM/dd/yyyy", CultureInfo.InvariantCulture);
        NewClassButton.Visibility = createClass is null ? Visibility.Collapsed : Visibility.Visible;
        foreach (var cls in (classes ?? []).DistinctBy(c => c.Id, StringComparer.OrdinalIgnoreCase)
                     .OrderBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase))
            AddCard(cls, false);
        if (addOnly)
        {
            Title = DialogHeading.Text = UiLanguage.T("Add classes");
            DialogHint.Text = UiLanguage.T("Select additional classes for this event.");
            EventDetails.Visibility = Visibility.Collapsed;
            AcceptButton.Content = "Add selected classes";
        }
        RefreshCardFilter();
        Loaded += (_, _) =>
        {
            if (addOnly) ClassSearchText.Focus();
            else { EventNameText.Focus(); EventNameText.SelectAll(); }
        };
    }

    private void AddCard(ClassDefinition cls, bool selected)
    {
        var card = new ToggleButton
        {
            Tag = cls, IsChecked = selected,
            Content = new TextBlock { Text=cls.Name, TextWrapping=TextWrapping.Wrap, FontWeight=FontWeights.SemiBold, FontSize=12 },
            Style = (Style)FindResource("EventClassCardStyle")
        };
        AutomationProperties.SetName(card, cls.Name);
        card.Checked += (_, _) => RefreshCount();
        card.Unchecked += (_, _) => RefreshCount();
        _cards.Add(card);
        ClassCards.Children.Add(card);
    }

    private void RefreshCount()
    {
        if (SelectionCount is null) return;
        SelectionCount.Text = $"{UiLanguage.T("Selected classes")}: {SelectedClassIds.Count} / {_cards.Count}";
        AcceptButton.IsEnabled = !_addOnly || SelectedClassIds.Count > 0;
    }

    private void RefreshCardFilter()
    {
        if (ClassCards is null || EmptyClassesText is null || ClassSearchText is null) return;
        var query = ClassSearchText.Text.Trim();
        foreach (var card in _cards)
            card.Visibility = ((ClassDefinition)card.Tag).Name.Contains(query, StringComparison.CurrentCultureIgnoreCase)
                ? Visibility.Visible : Visibility.Collapsed;
        EmptyClassesText.Visibility = _cards.Any(c => c.Visibility == Visibility.Visible) ? Visibility.Collapsed : Visibility.Visible;
        RefreshCount();
    }

    private void ClassSearchText_Changed(object sender, TextChangedEventArgs e) => RefreshCardFilter();

    private void SelectAll_Click(object sender, RoutedEventArgs e)
    {
        // The search is visual only: bulk select applies to the visible cards.
        foreach (var card in _cards.Where(c => c.Visibility == Visibility.Visible)) card.IsChecked = true;
    }

    private void ClearAll_Click(object sender, RoutedEventArgs e)
    {
        foreach (var card in _cards) card.IsChecked = false;
    }

    private void NewClass_Click(object sender, RoutedEventArgs e)
    {
        if (_createClass?.Invoke(this, _staged) is not { } cls) return;
        if (_cards.Any(c => string.Equals(((ClassDefinition)c.Tag).Id, cls.Id, StringComparison.OrdinalIgnoreCase))) return;
        _staged.Add(cls);
        ClassSearchText.Clear();
        AddCard(cls, true);
        RefreshCardFilter();
        _cards[^1].BringIntoView();
    }

    private void Create_Click(object sender, RoutedEventArgs e)
    {
        if (_addOnly)
        {
            if (SelectedClassIds.Count > 0) DialogResult = true;
            return;
        }

        var name = EventNameText.Text.Trim();
        if (string.IsNullOrWhiteSpace(name))
        {
            MessageBox.Show(this, "Enter an event name.", "New event",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var formats = new[] { "M/d/yyyy", "MM/dd/yyyy", "yyyy-MM-dd" };
        if (!DateTime.TryParseExact(EventDateText.Text.Trim(), formats, CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var date))
        {
            MessageBox.Show(this, "Enter the date as MM/DD/YYYY.", "New event",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        EventName = name;
        EventDate = date.Date;
        DialogResult = true;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;
}
