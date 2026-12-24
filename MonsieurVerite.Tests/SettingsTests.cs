using System.IO;
using MonsieurVerite.ViewModels;

namespace MonsieurVerite.Tests;

public class SettingsTests : IDisposable
{
    private readonly ScratchFolder scratch = new();

    public void Dispose()
    {
        scratch.Dispose();
        GC.SuppressFinalize(this);
    }

    [Fact]
    public void RoundTripsThroughDiskIncludingTheRunOptions()
    {
        var path = scratch.File("settings.json");
        var engine = scratch.File(Path.Combine("charlotte", "charlotte-cli.exe"));
        var saved = new Settings
        {
            SourceDirectories = [scratch.File("7.1"), scratch.File("7.2")],
            OutputDirectory = scratch.File("out"),
            EnginePath = engine,
        };
        saved.Options.DefaultAudio = "en";
        saved.Options.DefaultSubtitle = "JP";
        saved.Options.AudioCodec = "opus";
        saved.Options.UseVapourSynth = true;
        saved.Options.Crf = 16;
        saved.Options.X265Params = "aq-mode=3";
        saved.Save(path);

        var loaded = Settings.Load(path);

        Assert.Equal(saved.SourceDirectories, loaded.SourceDirectories);
        Assert.Equal(saved.OutputDirectory, loaded.OutputDirectory);
        Assert.Equal(engine, loaded.EnginePath);
        Assert.Equal(scratch.File(Path.Combine("charlotte", "recovered_keys.json")), loaded.RecoveredKeysPath);
        Assert.Equal(saved.Options.ToArguments(), loaded.Options.ToArguments());
    }

    [Fact]
    public void AFileFromBeforeTheEncodeDefaultsMovedDropsItsEncodeOptions()
    {
        var path = scratch.File("settings.json");
        File.WriteAllText(path,
            """{"Options": {"DefaultAudio": "en", "Crf": 13.5, "Preset": "slower", "X265Params": "rd=6"}}""");

        var loaded = Settings.Load(path);

        Assert.Null(loaded.Options.Crf);
        Assert.Null(loaded.Options.Preset);
        Assert.Null(loaded.Options.X265Params);
        Assert.Equal("en", loaded.Options.DefaultAudio);
        Assert.Equal(RunOptions.EncodeDefaults, loaded.EncodeDefaults);
    }

    [Theory]
    [InlineData("""{"SourceDirectory": "C:\\USM\\7.0"}""", new[] { @"C:\USM\7.0" })]
    [InlineData("""{"SourceDirectory": ""}""", new string[0])]
    public void AFileFromBeforeSeveralFoldersCouldBeOpenedKeepsItsFolder(string saved, string[] folders)
    {
        var path = scratch.File("settings.json");
        File.WriteAllText(path, saved);

        var loaded = Settings.Load(path);
        Assert.Equal(folders, loaded.SourceDirectories);

        loaded.Save(path);
        Assert.DoesNotContain("\"SourceDirectory\"", File.ReadAllText(path), StringComparison.Ordinal);
    }

    [Fact]
    public void EnginePathStoresOnlyADeparture()
    {
        // The default spelled out is still the default. Storing it would drag an old path along
        // when a later release moves the GUI.
        var settings = new Settings { EnginePath = Settings.DefaultEnginePath };
        Assert.Null(settings.EnginePath);
        Assert.Equal(Settings.DefaultEnginePath, settings.EffectiveEnginePath);

        settings.EnginePath = "  ";
        Assert.Null(settings.EnginePath);

        var elsewhere = scratch.File("charlotte-cli.exe");
        settings.EnginePath = elsewhere;
        Assert.Equal(elsewhere, settings.EffectiveEnginePath);
    }

    [Fact]
    public void MissingFileMeansDefaults()
    {
        var loaded = Settings.Load(scratch.File("settings.json"));

        Assert.Empty(loaded.SourceDirectories);
        Assert.Equal("ja", loaded.Options.DefaultAudio);
        Assert.True(loaded.Options.SkipExisting);
        Assert.True(loaded.CheckForUpdatesOnStartup);
    }

    [Fact]
    public void CorruptFileMeansDefaultsNotACrash()
    {
        var path = scratch.File("settings.json");
        File.WriteAllText(path, "{ not json");

        var loaded = Settings.Load(path);

        Assert.Equal("ja", loaded.Options.DefaultAudio);
        Assert.Contains(path, loaded.LoadError, StringComparison.Ordinal);
    }

    [Fact]
    public void TheLanguageIsEnglishUnlessABuiltInOneWasChosen()
    {
        var path = scratch.File("settings.json");
        new Settings { Language = "ja-JP" }.Save(path);
        Assert.Equal("ja-JP", Settings.Load(path).Language);

        File.WriteAllText(path, """{ "Language": null }""");
        Assert.Equal("en-US", Settings.Load(path).Language);
        Assert.Equal("en-US", new Settings().Language);
        Assert.Equal("en-US", new Settings { Language = "" }.Language);
        Assert.Equal("en-US", new Settings { Language = "xx-QQ" }.Language);
        Assert.Equal("en-US", new Settings { Language = "de-DE" }.Language);
    }
}
