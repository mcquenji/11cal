using CommunityToolkit.WinUI.Controls;
using ElevenCal.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;

namespace ElevenCal;

public sealed partial class SettingsPage : UserControl
{
    private static readonly int[] Lengths = [15, 30, 45, 60, 90, 120, 180];

    private readonly CalendarService _calendars;
    private readonly CalendarStore _store;
    private readonly Updater _updater;
    private readonly Action _quit;
    private readonly Dictionary<Account, AccountCard> _cards = [];
    private bool _isFilling;

    internal SettingsPage(CalendarService calendars, CalendarStore store, Updater updater, Action quit)
    {
        _calendars = calendars;
        _store = store;
        _updater = updater;
        _quit = quit;
        InitializeComponent();

        StartupSwitch.IsOn = StartupSetting.IsEnabled;
        RemindersSwitch.IsOn = store.Data.ShowReminders;
        LengthBox.ItemsSource = Lengths.Append(store.Data.DefaultMinutes).Distinct().Order().Select(m => new Choice<int>(m, NameOf(m))).ToList();
        LengthBox.SelectedItem = new Choice<int>(store.Data.DefaultMinutes, NameOf(store.Data.DefaultMinutes));
        var reminder = store.Data.DefaultReminder is { } minutes ? -TimeSpan.FromMinutes(minutes) : (TimeSpan?)null;
        var reminders = ReminderChoice.All(isAllDay: false, reminder);
        ReminderBox.ItemsSource = reminders;
        ReminderBox.SelectedItem = reminders.Find(r => r.Offset == reminder);
        _calendars.Changed += Refresh;
        _updater.Changed += RefreshUpdate;
        Refresh();
        RefreshUpdate();
    }

    /// <summary>The page is gone for good after this.</summary>
    public void Close()
    {
        _calendars.Changed -= Refresh;
        _updater.Changed -= RefreshUpdate;
    }

    private void Refresh()
    {
        foreach (var gone in _cards.Keys.Except(_calendars.Accounts).ToList())
        {
            AccountsPanel.Children.Remove(_cards[gone].View);
            _cards.Remove(gone);
        }

        foreach (var account in _calendars.Accounts)
        {
            if (!_cards.TryGetValue(account, out var card))
            {
                card = new AccountCard(account, _calendars, ConfirmRemoveAsync);
                _cards.Add(account, card);
                AccountsPanel.Children.Add(card.View);
            }

            card.Refresh();
        }

        var choices = _calendars.EditableCalendars.Select(c => new Choice<Guid?>(c.Id, c.Name)).Prepend(new Choice<Guid?>(null, "The one used last")).ToList();
        if (CalendarBox.ItemsSource is List<Choice<Guid?>> shown && shown.SequenceEqual(choices))
            return;
        _isFilling = true;
        CalendarBox.ItemsSource = choices;
        CalendarBox.SelectedItem = choices.Find(c => c.Value == _store.Data.DefaultCalendar) ?? choices[0];
        _isFilling = false;
    }

    private void OnCalendarSelected(object sender, SelectionChangedEventArgs e)
    {
        if (_isFilling || CalendarBox.SelectedItem is not Choice<Guid?> choice)
            return;
        _store.Data.DefaultCalendar = choice.Value;
        _store.Save();
    }

    private void OnLengthSelected(object sender, SelectionChangedEventArgs e)
    {
        if (LengthBox.SelectedItem is not Choice<int> choice || choice.Value == _store.Data.DefaultMinutes)
            return;
        _store.Data.DefaultMinutes = choice.Value;
        _store.Save();
    }

    private void OnReminderSelected(object sender, SelectionChangedEventArgs e)
    {
        var minutes = -(int?)((ReminderChoice)ReminderBox.SelectedItem).Offset?.TotalMinutes;
        if (minutes == _store.Data.DefaultReminder)
            return;
        _store.Data.DefaultReminder = minutes;
        _store.Save();
    }

    private async void OnDefaultAppClick(object sender, RoutedEventArgs e) => await Windows.System.Launcher.LaunchUriAsync(FileAssociation.Settings);

    private static string NameOf(int minutes) => minutes < 60 ? $"{minutes} minutes" : minutes == 60 ? "1 hour" : $"{minutes / 60.0:0.##} hours";

    private void RefreshUpdate()
    {
        UpdateCard.Header = $"11cal {Updater.Version}";
        UpdateCard.Description = _updater.Status;
        UpdateButton.Content = _updater.IsReady ? "Restart now" : "Check for updates";
        UpdateButton.IsEnabled = _updater.IsReady || _updater.CanCheck;
    }

    private void OnUpdateClick(object sender, RoutedEventArgs e)
    {
        if (_updater.IsReady)
            _updater.Restart();
        else
            _ = _updater.CheckAsync(force: true);
    }

    private void OnScrollerSizeChanged(object sender, SizeChangedEventArgs e) => Column.Width = Math.Min(e.NewSize.Width, Column.MaxWidth);

    private async void OnAddClick(object sender, RoutedEventArgs e) =>
        await Dialogs.ShowAsync(new AddAccountDialog(_calendars), this);

    private async Task ConfirmRemoveAsync(Account account)
    {
        if (await Dialogs.ConfirmAsync(this, $"Remove {account.Name}?",
            "Its events and password are deleted from this PC. Nothing changes on the server.", "Remove"))
            _calendars.Remove(account);
    }

    private void OnStartupToggled(object sender, RoutedEventArgs e)
    {
        if (StartupSwitch.IsOn != StartupSetting.IsEnabled)
            StartupSetting.IsEnabled = StartupSwitch.IsOn;
    }

    private void OnRemindersToggled(object sender, RoutedEventArgs e)
    {
        if (RemindersSwitch.IsOn == _store.Data.ShowReminders)
            return;
        _store.Data.ShowReminders = RemindersSwitch.IsOn;
        _store.Save();
    }

    private void OnQuitClick(object sender, RoutedEventArgs e) => _quit();

    private sealed record Choice<T>(T Value, string Name)
    {
        public override string ToString() => Name;
    }

    /// <summary>One account with a switch for each of its calendars.</summary>
    private sealed class AccountCard
    {
        private readonly Account _account;
        private readonly CalendarService _calendars;
        private readonly Func<Account, Task> _remove;
        private string _shown = "";

        public AccountCard(Account account, CalendarService calendars, Func<Account, Task> remove)
        {
            _account = account;
            _calendars = calendars;
            _remove = remove;
            View = new SettingsExpander
            {
                Header = account.Name,
                HeaderIcon = new FontIcon
                {
                    Glyph = account.Kind switch { AccountKind.IcsLink => "\uE71B", AccountKind.Local => "\uE977", _ => "\uE753" },
                },
            };
        }

        public SettingsExpander View { get; }

        public void Refresh()
        {
            View.Description = _calendars.ErrorOf(_account)
                ?? (_account.UserName.Length > 0 ? _account.UserName
                    : _account.Kind == AccountKind.Local ? "Not synced, the events are kept only here"
                    : "Calendar link, read-only");

            // Rebuilding would drop the keyboard focus, so only do it when the list looks different.
            var state = string.Join('|', _account.Calendars.Select(c => $"{c.Id}{c.Name}{c.Color}{c.IsVisible}{c.CanEdit}"));
            if (state == _shown)
                return;
            _shown = state;
            // Always a new list, because the expander does not notice changes inside of one.
            View.ItemsSource = _account.Calendars.Select(CalendarRow).Append(LastCard()).ToList();
        }

        private SettingsCard LastCard()
        {
            var isLocal = _account.Kind == AccountKind.Local;
            var button = new Button { Content = isLocal ? "Add calendar" : "Remove" };
            button.Click += async (_, _) => await (isLocal ? CalendarDialog.ShowAsync(_calendars, null, View) : _remove(_account));
            return new SettingsCard { Header = isLocal ? "Add another calendar" : "Remove this account", Content = button };
        }

        private SettingsCard CalendarRow(CalendarSource calendar)
        {
            var toggle = new ToggleSwitch { IsOn = calendar.IsVisible };
            AutomationProperties.SetName(toggle, $"Show {calendar.Name}");
            toggle.Toggled += (_, _) => _calendars.SetVisible(calendar, toggle.IsOn);

            var name = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
            name.Children.Add(new Ellipse { Width = 12, Height = 12, Fill = new SolidColorBrush(Colors.Parse(calendar.Color)) });
            name.Children.Add(new TextBlock { Text = calendar.Name });
            var card = new SettingsCard { Header = name, Content = toggle };
            if (_account.Kind != AccountKind.Local)
            {
                if (!calendar.CanEdit && _account.Kind != AccountKind.IcsLink)
                    card.Description = "Read-only";
                return card;
            }

            var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
            actions.Children.Add(Action("\uE70F", $"Rename {calendar.Name} or change its colour", () => CalendarDialog.ShowAsync(_calendars, calendar, View)));
            actions.Children.Add(Action("\uE74D", $"Delete {calendar.Name}", () => DeleteAsync(calendar)));
            toggle.Margin = new Thickness(8, 0, 0, 0);
            actions.Children.Add(toggle);
            card.Content = actions;
            return card;
        }

        private static Button Action(string glyph, string name, Func<Task> action)
        {
            var button = new Button { Style = EventVisuals.Style("IconButtonStyle"), Content = new FontIcon { Glyph = glyph, FontSize = 14 } };
            AutomationProperties.SetName(button, name);
            ToolTipService.SetToolTip(button, name);
            button.Click += async (_, _) => await action();
            return button;
        }

        private async Task DeleteAsync(CalendarSource calendar)
        {
            var count = _calendars.CountEvents(calendar);
            var text = count == 0 ? "The calendar has no events."
                : count == 1 ? "Its event is kept only on this PC. You cannot get it back."
                : $"Its {count} events are kept only on this PC. You cannot get them back.";
            if (await Dialogs.ConfirmAsync(View, $"Delete {calendar.Name}?", text, "Delete"))
                _calendars.RemoveLocalCalendar(calendar);
        }
    }
}
