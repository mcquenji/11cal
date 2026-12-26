using CommunityToolkit.WinUI.Controls;
using ElevenCal.Core;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.Graphics;
using Windows.Win32;
using Windows.Win32.Foundation;

namespace ElevenCal;

public sealed partial class SettingsWindow : Window
{
    private readonly CalendarService _calendars;
    private readonly CalendarStore _store;
    private readonly Updater _updater;
    private readonly Action _quit;
    private readonly Dictionary<Account, AccountCard> _cards = [];

    internal SettingsWindow(CalendarService calendars, CalendarStore store, Updater updater, Action quit)
    {
        _calendars = calendars;
        _store = store;
        _updater = updater;
        _quit = quit;
        InitializeComponent();
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);
        AppWindow.SetIcon("Assets/App.ico");
        AppWindow.TitleBar.PreferredHeightOption = TitleBarHeightOption.Tall;

        var scale = PInvoke.GetDpiForWindow(Handle) / 96.0;
        AppWindow.Resize(new SizeInt32((int)(820 * scale), (int)(680 * scale)));

        StartupSwitch.IsOn = StartupSetting.IsEnabled;
        RemindersSwitch.IsOn = store.Data.ShowReminders;
        _calendars.Changed += Refresh;
        _updater.Changed += RefreshUpdate;
        Closed += (_, _) =>
        {
            _calendars.Changed -= Refresh;
            _updater.Changed -= RefreshUpdate;
        };
        Refresh();
        RefreshUpdate();
    }

    private HWND Handle => new(WinRT.Interop.WindowNative.GetWindowHandle(this));

    public void BringToFront()
    {
        Activate();
        PInvoke.SetForegroundWindow(Handle);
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
    }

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

    private async void OnAddClick(object sender, RoutedEventArgs e) =>
        await new AddAccountDialog(_calendars) { XamlRoot = Root.XamlRoot }.ShowAsync();

    private async Task ConfirmRemoveAsync(Account account)
    {
        var dialog = new ContentDialog
        {
            XamlRoot = Root.XamlRoot,
            Title = $"Remove {account.Name}?",
            Content = "Its events and password are deleted from this PC. Nothing changes on the server.",
            PrimaryButtonText = "Remove",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
        };
        if (await dialog.ShowAsync() == ContentDialogResult.Primary)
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

    /// <summary>One account with a switch for each of its calendars.</summary>
    private sealed class AccountCard
    {
        private readonly Account _account;
        private readonly CalendarService _calendars;
        private readonly SettingsCard _removeCard;
        private string _shown = "";

        public AccountCard(Account account, CalendarService calendars, Func<Account, Task> remove)
        {
            _account = account;
            _calendars = calendars;
            View = new SettingsExpander
            {
                Header = account.Name,
                HeaderIcon = new FontIcon { Glyph = account.Kind == AccountKind.IcsLink ? "" : "" },
            };
            var button = new Button { Content = "Remove" };
            button.Click += async (_, _) => await remove(account);
            _removeCard = new SettingsCard { Header = "Remove this account", Content = button };
        }

        public SettingsExpander View { get; }

        public void Refresh()
        {
            View.Description = _calendars.ErrorOf(_account)
                ?? (_account.UserName.Length > 0 ? _account.UserName : "Calendar link, read-only");

            // Rebuilding would drop the keyboard focus, so only do it when the list looks different.
            var state = string.Join('|', _account.Calendars.Select(c => $"{c.Id}{c.Name}{c.Color}{c.IsVisible}"));
            if (state == _shown)
                return;
            _shown = state;
            View.Items.Clear();
            foreach (var calendar in _account.Calendars)
                View.Items.Add(CalendarRow(calendar));
            View.Items.Add(_removeCard);
        }

        private SettingsCard CalendarRow(CalendarSource calendar)
        {
            var toggle = new ToggleSwitch { IsOn = calendar.IsVisible };
            AutomationProperties.SetName(toggle, $"Show {calendar.Name}");
            toggle.Toggled += (_, _) => _calendars.SetVisible(calendar, toggle.IsOn);

            var name = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
            name.Children.Add(new Ellipse { Width = 12, Height = 12, Fill = new SolidColorBrush(Colors.Parse(calendar.Color)) });
            name.Children.Add(new TextBlock { Text = calendar.Name });
            return new SettingsCard { Header = name, Content = toggle };
        }
    }
}
