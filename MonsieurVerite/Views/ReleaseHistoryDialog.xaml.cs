using System.Globalization;
using System.Net.Http;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;

namespace MonsieurVerite.Views;

public partial class ReleaseHistoryDialog : DialogWindow
{
    private Queue<Release> unshown = [];

    public ReleaseHistoryDialog(Window owner)
    {
        InitializeComponent();
        Owner = owner;
        PageLink.NavigateUri = new Uri(ReleaseNotes.ReleasesPage);
        // The height is fixed, so the dialog does not grow under the reader as releases are added.
        Scroll.Height = Math.Max(320, owner.ActualHeight - 240);
    }

    private async void Window_Loaded(object sender, RoutedEventArgs e)
    {
        try
        {
            unshown = new Queue<Release>(await ReleaseNotes.HistoryAsync().ConfigureAwait(true));
        }
        catch (Exception failure) when (failure is HttpRequestException or TaskCanceledException
                                            or JsonException)
        {
            StatusText.Text = Strings.RELEASE_HISTORY_FAILED(failure.Message);
            return;
        }

        StatusText.Visibility = Visibility.Collapsed;
        ShowMore();
    }

    private void Scroll_ScrollChanged(object sender, ScrollChangedEventArgs e) => ShowMore();

    // A named release opens with a full-size cover that downloads as soon as it is added, so
    // releases are added only as the reader nears the end. Each one changes the scroll extent,
    // which calls this again, until there is a screen's worth below the reader.
    private void ShowMore()
    {
        var below = Scroll.ScrollableHeight - Scroll.VerticalOffset;
        if (unshown.Count > 0 && below < Scroll.ViewportHeight)
        {
            Show(unshown.Dequeue());
        }
    }

    private void Show(Release release)
    {
        var heading = new TextBlock
        {
            Text = release.Title,
            FontSize = 24,
            FontWeight = FontWeights.SemiBold,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, Releases.Children.Count == 0 ? 16 : 32, 0, 0),
        };
        heading.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush");
        Releases.Children.Add(heading);

        if (release.Published is { } published)
        {
            var date = new TextBlock
            {
                Text = published.ToLocalTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                FontSize = 12,
                Margin = new Thickness(0, 4, 0, 0),
            };
            date.SetResourceReference(TextBlock.ForegroundProperty, "FaintBrush");
            Releases.Children.Add(date);
        }

        var rule = new Border { Height = 1, Margin = new Thickness(0, 12, 0, 16) };
        rule.SetResourceReference(Border.BackgroundProperty, "LineBrush");
        Releases.Children.Add(rule);

        foreach (var block in ReleaseNotes.Render(release.Notes))
        {
            Releases.Children.Add(block);
        }
    }
}
