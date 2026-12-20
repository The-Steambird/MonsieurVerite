using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using MonsieurVerite.ViewModels;

namespace MonsieurVerite.Tests;

// These tests switch the strings for the whole process, and xunit runs them after all the others.
[CollectionDefinition(nameof(LanguageTests), DisableParallelization = true)]
[Collection(nameof(LanguageTests))]
public class LanguageTests
{
    private static readonly Dictionary<string, string> Japanese = Strings.Load("ja-JP");

    // A column header sits outside the visual tree, where a binding is most likely to miss a switch.
    [Fact]
    public void XamlBindingsFollowASwitch() => Sta.Run(() =>
    {
        var window = (Window)XamlReader.Parse(
            """
            <Window xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                    xmlns:local="clr-namespace:MonsieurVerite;assembly=charlotte-gui"
                    Title="{Binding Path=(local:Strings.CANCEL)}">
                <DataGrid>
                    <DataGrid.Columns>
                        <DataGridTextColumn Header="{Binding Path=(local:Strings.COLUMN_STATUS)}" />
                    </DataGrid.Columns>
                </DataGrid>
            </Window>
            """);
        var column = ((DataGrid)window.Content).Columns[0];
        try
        {
            Strings.Use("ja-JP");
            Assert.Equal(Japanese["CANCEL"], window.Title);
            Assert.Equal(Japanese["COLUMN_STATUS"], column.Header);
        }
        finally
        {
            Strings.Use(Strings.SourceLanguage);
        }
    });

    [Fact]
    public void ASwitchRefreshesTheTextsBuiltInCode()
    {
        var viewModel = new MainViewModel(null, new Settings { Language = "ja-JP" });
        var item = new QueueItem("a.usm");
        item.MarkDone("a.mkv");
        viewModel.Items.Add(item);
        var changed = new List<string?>();
        viewModel.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
        item.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
        try
        {
            viewModel.ApplyLanguage();
            Assert.Equal(Japanese["START"], viewModel.StartLabel);
            Assert.Equal(Japanese["STATUS_DONE"], item.StatusLabel);
        }
        finally
        {
            Strings.Use(Strings.SourceLanguage);
        }

        string?[] expected =
        [
            nameof(MainViewModel.StartLabel), nameof(MainViewModel.CancelLabel),
            nameof(QueueItem.StatusLabel), nameof(QueueItem.SubtitlesTip),
        ];
        Assert.Superset(expected.ToHashSet(), changed.ToHashSet());
    }
}
