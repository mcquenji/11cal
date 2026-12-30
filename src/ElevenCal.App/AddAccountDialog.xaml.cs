using ElevenCal.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace ElevenCal;

public sealed partial class AddAccountDialog : ContentDialog
{
    private static readonly Provider[] Providers =
    [
        new("iCloud", AccountKind.ICloud,
            "iCloud needs an app-specific password. Create one in your Apple Account under Sign-In and Security.",
            "Open Apple Account", "https://account.apple.com/account/manage",
            User: "Apple Account email", Secret: "App-specific password"),
        new("Google Calendar", AccountKind.IcsLink,
            "In the Google Calendar settings, select your calendar on the left and copy its “Secret address in iCal format”.",
            "Open Google Calendar settings", "https://calendar.google.com/calendar/r/settings",
            Address: "Secret address in iCal format"),
        new("Outlook.com", AccountKind.IcsLink,
            "In the Outlook calendar settings, open “Shared calendars”, publish your calendar with all details and copy the ICS link.",
            "Open Outlook calendar settings", "https://outlook.live.com/calendar/0/options/calendar/SharedCalendars",
            Address: "ICS link"),
        new("CalDAV (Nextcloud, Fastmail and others)", AccountKind.CalDav,
            "Enter the address of your server. If you use two-factor authentication, create an app password there first.",
            null, null, Address: "Server address", User: "User name", Secret: "Password"),
        new("Calendar link (.ics)", AccountKind.IcsLink,
            "Any calendar that is published as an iCal or webcal link, such as holidays or a timetable.",
            null, null, Address: "Link"),
        new("Only on this PC", AccountKind.Local,
            "A calendar of its own that is not synced. Its events are kept on this PC and nowhere else.",
            null, null),
    ];

    private readonly CalendarService _calendars;

    internal AddAccountDialog(CalendarService calendars)
    {
        _calendars = calendars;
        InitializeComponent();
        ProviderBox.ItemsSource = Providers;
        ProviderBox.SelectedIndex = 0;
    }

    private Provider Selected => (Provider)ProviderBox.SelectedItem;

    private void OnProviderChanged(object sender, SelectionChangedEventArgs e)
    {
        HelpText.Text = Selected.Help;
        HelpLink.Content = Selected.LinkText;
        HelpLink.NavigateUri = Selected.Link is { } link ? new Uri(link) : null;
        HelpLink.Visibility = Show(Selected.Link is not null);
        AddressBox.Header = Selected.Address;
        AddressBox.Visibility = Show(Selected.Address is not null);
        UserBox.Header = Selected.User;
        UserBox.Visibility = Show(Selected.User is not null);
        SecretBox.Header = Selected.Secret;
        SecretBox.Visibility = Show(Selected.Secret is not null);
        PrimaryButtonText = Selected.Kind == AccountKind.Local ? "Add" : "Connect";
        ErrorBar.IsOpen = false;
        Validate();

        static Visibility Show(bool visible) => visible ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnInputChanged(object sender, TextChangedEventArgs e) => Validate();

    private void OnSecretChanged(object sender, RoutedEventArgs e) => Validate();

    private void Validate()
    {
        IsPrimaryButtonEnabled =
            (Selected.Address is null || AddressBox.Text.Trim().Length > 0)
            && (Selected.User is null || UserBox.Text.Trim().Length > 0)
            && (Selected.Secret is null || SecretBox.Password.Length > 0);
        InsecureBar.IsOpen = Selected.Kind == AccountKind.CalDav
            && AddressBox.Text.TrimStart().StartsWith("http://", StringComparison.OrdinalIgnoreCase);
    }

    private async void OnConnectClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        var deferral = args.GetDeferral();
        ErrorBar.IsOpen = false;
        SetBusy(true);
        try
        {
            if (Selected.Kind == AccountKind.Local)
                _calendars.AddLocalCalendar(NameBox.Text);
            else if (Selected.Kind == AccountKind.IcsLink)
                await _calendars.AddIcsLinkAsync(AddressBox.Text, NameBox.Text);
            else
                await _calendars.AddCalDavAsync(Selected.Kind, AddressBox.Text, UserBox.Text.Trim(), SecretBox.Password, NameBox.Text);
        }
        catch (Exception e)
        {
            // Keep the dialog open with what was typed.
            args.Cancel = true;
            ErrorBar.Message = e is CalendarException ? e.Message : "Something went wrong: " + e.Message;
            ErrorBar.IsOpen = true;
            // The dialog scrolls when it is taller than the window.
            ErrorBar.StartBringIntoView();
        }
        finally
        {
            SetBusy(false);
            deferral.Complete();
        }
    }

    private void SetBusy(bool busy)
    {
        Progress.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        ProviderBox.IsEnabled = AddressBox.IsEnabled = UserBox.IsEnabled = SecretBox.IsEnabled = NameBox.IsEnabled = !busy;
        IsPrimaryButtonEnabled = !busy;
    }

    /// <summary>A null label hides that field.</summary>
    private sealed record Provider(
        string Name, AccountKind Kind, string Help, string? LinkText, string? Link,
        string? Address = null, string? User = null, string? Secret = null);
}
