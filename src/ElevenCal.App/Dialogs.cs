using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace ElevenCal;

/// <summary>Shows dialogs one after another, because a window fails when it is asked for a second one.</summary>
internal static class Dialogs
{
    /// <summary>What a dialog leaves free to the left and right of its content.</summary>
    private const double Margins = 72;

    private static readonly Dictionary<XamlRoot, TaskCompletionSource> Open = [];

    /// <param name="owner">Anything in the window that the dialog belongs to.</param>
    public static async Task<ContentDialogResult> ShowAsync(ContentDialog dialog, FrameworkElement owner)
    {
        var root = owner.XamlRoot;
        while (Open.TryGetValue(root, out var other))
            await other.Task;

        var closed = new TaskCompletionSource();
        Open[root] = closed;
        var form = dialog.Content as FrameworkElement;
        var width = form?.Width ?? double.NaN;
        Fit();
        root.Changed += OnChanged;
        try
        {
            dialog.XamlRoot = root;
            dialog.RequestedTheme = owner.ActualTheme;
            return await dialog.ShowAsync();
        }
        finally
        {
            root.Changed -= OnChanged;
            Open.Remove(root);
            closed.SetResult();
        }

        void OnChanged(XamlRoot sender, XamlRootChangedEventArgs e) => Fit();

        // A narrow window has less room than the form would like to have.
        void Fit()
        {
            if (!double.IsNaN(width))
                form!.Width = Math.Max(0, Math.Min(width, root.Size.Width - Margins));
        }
    }

    public static async Task<bool> ConfirmAsync(FrameworkElement owner, string title, string text, string action) =>
        await ShowAsync(new ContentDialog
        {
            Title = title,
            Content = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap },
            PrimaryButtonText = action,
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
        }, owner) == ContentDialogResult.Primary;
}
