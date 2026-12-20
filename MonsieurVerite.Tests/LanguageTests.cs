using MonsieurVerite.ViewModels;

namespace MonsieurVerite.Tests;

// Offering a restart switches the strings for a moment, which no other test may see.
[CollectionDefinition(nameof(LanguageTests), DisableParallelization = true)]
[Collection(nameof(LanguageTests))]
public class LanguageTests : ViewModelTest
{
    private static readonly Dictionary<string, string> Japanese = Strings.Load("ja-JP");

    [Fact]
    public void ADeclinedRestartAsksInTheNewLanguageAndKeepsTheOldOne()
    {
        var viewModel = new MainViewModel(null, new Settings { Language = "ja-JP" });
        var shown = DeclineMessages(viewModel);

        viewModel.OfferRestartForLanguage("en-US");

        Assert.Equal(Japanese["RESTART_TITLE"], Assert.Single(shown).Title);
        Assert.Equal("en-US", Strings.Language);
    }

    [Fact]
    public void ANewLanguageChosenMidRunIsOnlyLoggedInIt()
    {
        var viewModel = new MainViewModel(null, new Settings { Language = "ja-JP" })
        {
            IsRunning = true,
        };
        var shown = DeclineMessages(viewModel);

        viewModel.OfferRestartForLanguage("en-US");

        Assert.Empty(shown);
        Assert.Contains(new LogLine(Japanese["RESTART_MESSAGE"]), viewModel.Log);
        Assert.Equal("en-US", Strings.Language);
    }

    // The second case is a language declined earlier and then switched back from.
    [Theory]
    [InlineData("ja-JP", "ja-JP")]
    [InlineData("en-US", "ja-JP")]
    public void NoRestartIsOfferedWithoutANewLanguage(string chosen, string previous)
    {
        var viewModel = new MainViewModel(null, new Settings { Language = chosen });
        var shown = DeclineMessages(viewModel);

        viewModel.OfferRestartForLanguage(previous);

        Assert.Empty(shown);
    }
}
