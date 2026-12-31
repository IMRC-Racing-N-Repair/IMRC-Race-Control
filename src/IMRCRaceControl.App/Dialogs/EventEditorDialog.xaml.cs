using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using IMRCRaceControl.Localization;
using IMRCRaceControl.Core;
using IMRCRaceControl.Models;

namespace IMRCRaceControl.Dialogs;

/// <summary>Choose initial event classes, or append additional classes without modifying the existing roster.</summary>
public partial class EventEditorDialog : Window
{
    private readonly Func<Window, IReadOnlyList<ClassDefinition>, ClassDefinition?>? _createClass;
    private readonly bool _addOnly;
    private readonly List<ClassDefinition> _staged = [];
    private readonly List<ToggleButton> _cards = [];
    private readonly List<DriverProfile> _drivers;
    private bool _copyReady, _applyingCopySelection;
    private HashSet<string> _manualSelection = new(StringComparer.OrdinalIgnoreCase);
    private sealed record CopyEventChoice(RaceDayEventDefinition Event)
    {
        public string Label => $"{Event.EventDate:MM/dd/yyyy} • {Event.Name}" +
            (string.IsNullOrWhiteSpace(Event.Track?.Name) ? "" : $" • {Event.Track.Name}");
    }

    public string EventName { get; private set; } = "Race Day";
    public DateTime EventDate { get; private set; } = DateTime.Today;
    private IEnumerable<string> RawSelectedClassIds => _cards.Where(c => c.IsChecked == true)
        .Select(c => ((ClassDefinition)c.Tag).Id);
    private RaceDayEventDefinition? CopySource => _copyReady && CopyEventCheck.IsChecked == true &&
        CopyEventCombo.SelectedItem is CopyEventChoice choice ? choice.Event : null;
    public IReadOnlyList<string> SelectedClassIds => EventRegistration.OrderCopiedClasses(CopySource, RawSelectedClassIds);
    public IReadOnlyList<EventDriverAssignment> SelectedCopiedEntries => CopySource is { } source && CopyDriversCheck.IsChecked == true
        ? EventRegistration.CopyEntries(source, SelectedClassIds, _drivers) : [];
    public IReadOnlyList<ClassDefinition> SelectedNewClasses => _staged.Where(c => SelectedClassIds.Contains(c.Id, StringComparer.OrdinalIgnoreCase)).ToList();

    public EventEditorDialog() : this(null) { }

    public EventEditorDialog(IEnumerable<ClassDefinition>? classes,
        Func<Window, IReadOnlyList<ClassDefinition>, ClassDefinition?>? createClass = null, bool addOnly = false,
        IEnumerable<RaceDayEventDefinition>? previousEvents = null, IEnumerable<DriverProfile>? drivers = null)
    {
        _createClass = createClass;
        _addOnly = addOnly;
        _drivers = (drivers ?? []).ToList();
        InitializeComponent();
        Width = Math.Min(720, SystemParameters.WorkArea.Width * .95);
        MaxHeight = SystemParameters.WorkArea.Height * .94;
        var copyChoices = addOnly ? new List<CopyEventChoice>() :
            EventRegistration.CopySources(previousEvents ?? []).Select(ev => new CopyEventChoice(ev)).ToList();
        if (copyChoices.Count > 0)
        {
            CopyEventPanel.Visibility = Visibility.Visible;
            CopyEventCombo.ItemsSource = copyChoices;
            CopyEventCombo.SelectedIndex = 0;
        }
        _copyReady = true;
        AdjustCardHeight();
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

    private void AdjustCardHeight()
    {
        var overhead = CopySource is not null ? 440 : CopyEventPanel.Visibility == Visibility.Visible ? 385 : 320;
        ClassCardScroll.MaxHeight = Math.Max(64, Math.Min(300, SystemParameters.WorkArea.Height * .94 - overhead));
    }

    private void CopyEventMode_Changed(object sender, RoutedEventArgs e)
    {
        if (!_copyReady) return;
        var copying = CopyEventCheck.IsChecked == true;
        if (copying) _manualSelection = RawSelectedClassIds.ToHashSet(StringComparer.OrdinalIgnoreCase);
        CopyEventCombo.IsEnabled = copying;
        CopyOptionsPanel.Visibility = copying ? Visibility.Visible : Visibility.Collapsed;
        ApplyCopySelection(copying ? EventRegistration.ClassIdsForEvent(CopySource) : _manualSelection);
        AdjustCardHeight();
    }

    private void CopyEventCombo_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_copyReady && CopyEventCheck.IsChecked == true)
            ApplyCopySelection(EventRegistration.ClassIdsForEvent(CopySource));
    }

    private void CopyDrivers_Changed(object sender, RoutedEventArgs e)
    {
        if (_copyReady) RefreshCount();
    }

    private void ApplyCopySelection(IEnumerable<string> requested)
    {
        var ids = requested.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var stagedIds = _staged.Select(c => c.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        _applyingCopySelection = true;
        try
        {
            foreach (var card in _cards)
            {
                var id = ((ClassDefinition)card.Tag).Id;
                if (stagedIds.Contains(id)) continue;
                card.IsChecked = ids.Contains(id);
            }
        }
        finally { _applyingCopySelection = false; }
        RefreshCount();
    }

    private void RefreshCount()
    {
        if (SelectionCount is null || AcceptButton is null || _applyingCopySelection) return;
        var selected = SelectedClassIds;
        SelectionCount.Text = $"{UiLanguage.T("Selected classes")}: {selected.Count} / {_cards.Count}";
        AcceptButton.IsEnabled = !_addOnly || selected.Count > 0;
        if (CopySource is { } source && CopyEntryCount is not null)
        {
            var count = CopyDriversCheck.IsChecked == true ? EventRegistration.CountCopyEntries(source, selected, _drivers) : 0;
            CopyEntryCount.Text = $"{UiLanguage.T("Driver entries to copy")}: {count}";
        }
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
        _applyingCopySelection = true;
        try { foreach (var card in _cards.Where(c => c.Visibility == Visibility.Visible)) card.IsChecked = true; }
        finally { _applyingCopySelection = false; }
        RefreshCount();
    }

    private void ClearAll_Click(object sender, RoutedEventArgs e)
    {
        _applyingCopySelection = true;
        try { foreach (var card in _cards) card.IsChecked = false; }
        finally { _applyingCopySelection = false; }
        RefreshCount();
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
