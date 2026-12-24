using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;

namespace MonsieurVerite.Tests;

public class StringsTests
{
    // The generator matches keys with a regex because MSBuild gives it no JSON reader, and the app
    // reads the same file with a real one. The two must agree.
    [Fact]
    public void EveryEnglishKeyIsAMemberAndEveryMemberHasText()
    {
        var members = typeof(Strings)
            .GetMembers(BindingFlags.Public | BindingFlags.Static)
            .Select(member => member.Name)
            .Where(name => Regex.IsMatch(name, "^[A-Z][A-Z0-9_]*$"))
            .Distinct()
            .Order()
            .ToList();

        Assert.Equal(Strings.English.Keys.Order(), members);
        Assert.All(Strings.English, pair => Assert.False(string.IsNullOrWhiteSpace(pair.Value), pair.Key));
    }

    // A binding to a member it cannot see shows nothing and raises no error. x:Static keeps its text
    // through a language switch, and WPF resolves the short {Binding (local:Strings.X)} too late to
    // listen and throws once the window shows.
    [Fact]
    public void EveryStringTheXamlNamesIsAPublicPathBinding()
    {
        var project = Path.Combine(RepositoryRoot(), "MonsieurVerite");
        var xaml = string.Concat(Directory
            .EnumerateFiles(project, "*.xaml", SearchOption.AllDirectories)
            .Select(File.ReadAllText));
        var names = Regex.Matches(xaml, @"local:Strings\.(\w+)")
            .Select(match => match.Groups[1].Value)
            .ToList();
        var bindings = Regex.Matches(xaml, @"\{Binding Path=\(local:Strings\.\w+\)(, Mode=OneWay)?\}");

        Assert.NotEmpty(names);
        Assert.Equal(names.Count, bindings.Count);
        Assert.All(names.Distinct(), name =>
            Assert.NotNull(typeof(Strings).GetProperty(name, BindingFlags.Public | BindingFlags.Static)));
    }

    public static TheoryData<string> Translations() =>
        new(Strings.Languages.Where(language => language != Strings.SourceLanguage));

    // A translation that drops or renames a placeholder shows it raw, and only when that message
    // comes up.
    [Theory]
    [MemberData(nameof(Translations))]
    public void TranslationsKeepTheEnglishKeysAndPlaceholders(string language)
    {
        CultureInfo.GetCultureInfo(language, predefinedOnly: true);
        foreach (var (key, text) in Strings.Load(language).Where(pair => pair.Value.Length > 0))
        {
            Assert.True(Strings.English.ContainsKey(key), $"{key} is not in en-US");
            Assert.Equal(Placeholders(Strings.English[key]), Placeholders(text));
        }
    }

    [Fact]
    public void PlaceholdersAreFilledOnceSoAValueCannotFillAnother()
    {
        Assert.Equal("Could not read {error}: boom", Strings.FOLDER_UNREADABLE_LOG("{error}", "boom"));
    }

    [Fact]
    public void ThePickerListsEveryBuiltInLanguage() =>
        Assert.Equal(Strings.Languages.Order(), Strings.Choices().Select(choice => choice.Code).Order());

    [Fact]
    public void ALanguageNamesItsRegionOnlyWhenAnotherChoiceSharesIt()
    {
        string[] codes = ["en-US", "es-ES", "zh-CN", "zh-TW"];

        Assert.Equal("Español", Strings.NativeName("es-ES", codes));
        Assert.Equal(CultureInfo.GetCultureInfo("zh-CN").NativeName, Strings.NativeName("zh-CN", codes));
        Assert.NotEqual(Strings.NativeName("zh-CN", codes), Strings.NativeName("zh-TW", codes));
    }

    private static List<string> Placeholders(string text) =>
        Strings.Placeholder().Matches(text).Select(match => match.Value).Order().ToList();

    private static string RepositoryRoot([CallerFilePath] string path = "") =>
        Path.GetDirectoryName(Path.GetDirectoryName(path))!;
}
