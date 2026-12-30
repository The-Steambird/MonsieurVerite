using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using MonsieurVerite.ViewModels;
using Xunit.Abstractions;

namespace MonsieurVerite.Tests;

public class RunOptionsTests(ITestOutputHelper output)
{
    [Fact]
    public void DefaultsSpellOnlyTheFlagsThatAreOn()
    {
        var options = new RunOptions();

        Assert.Equal(
            [
                "--default-audio", "ja", "--default-sub", "EN", "--audio-codec", "flac", "--skip-existing",
                "--effect-cards",
            ],
            options.ToArguments());
    }

    [Fact]
    public void DefaultLanguagesAndCodecAreInTheDropdownLists()
    {
        var options = new RunOptions();

        Assert.Contains(RunOptions.AudioLanguages, language => language.Code == options.DefaultAudio);
        Assert.Contains(RunOptions.SubtitleLanguages, language => language.Code == options.DefaultSubtitle);
        Assert.Contains(options.AudioCodec, RunOptions.AudioCodecs);
        Assert.Contains(options.EffectivePreset, RunOptions.Presets);
        Assert.Contains(options.Resolution, RunOptions.Resolutions);
    }

    [Fact]
    public void EncodeOptionsStoreOnlyADeparture()
    {
        var options = new RunOptions();
        Assert.Null(options.Crf);
        Assert.Null(options.Preset);

        options.EffectiveCrf = RunOptions.DefaultCrf;
        options.EffectivePreset = RunOptions.DefaultPreset;
        Assert.Null(options.Crf);
        Assert.Null(options.Preset);

        options.EffectiveCrf = 16;
        options.EffectivePreset = "slower";
        var loaded = JsonSerializer.Deserialize<RunOptions>(JsonSerializer.Serialize(options))!;
        Assert.Equal(16, loaded.Crf);
        Assert.Equal("slower", loaded.Preset);

        var old = JsonSerializer.Deserialize<RunOptions>($$"""{"Crf": {{RunOptions.DefaultCrf}}, "Preset": "{{RunOptions.DefaultPreset}}"}""")!;
        Assert.Null(old.Crf);
        Assert.Null(old.Preset);
    }

    [Fact]
    public void CrfIsHeldToX265sRange()
    {
        var options = new RunOptions { EffectiveCrf = 80 };
        Assert.Equal(51, options.Crf);

        options.EffectiveCrf = -1;
        Assert.Equal(0, options.Crf);
    }

    [Fact]
    public void DefaultX265ParamsMatchCharlottes()
    {
        if (Charlotte.Checkout is not { } checkout)
        {
            output.WriteLine("SKIPPED: no sibling charlotte checkout found.");
            return;
        }

        var source = File.ReadAllText(Path.Combine(checkout, "stages", "encode.py"));

        // encode_args builds `tuning = [...]`, extends it with `tuning += [...]` for the presets
        // in `preset in (...)`, and each is a Python literal of quoted strings.
        static IEnumerable<string> Quoted(string source, string opener)
        {
            var literal = Regex.Match(source, opener + "(.*?)[\\])]", RegexOptions.Singleline).Groups[1].Value;
            return Regex.Matches(literal, "\"([^\"]+)\"").Select(match => match.Groups[1].Value);
        }

        Assert.Equal(Quoted(source, @"tuning = \["), RunOptions.X265Tuning.Split(':'));
        Assert.Equal(Quoted(source, @"tuning \+= \["), RunOptions.X265Effort.Split(':'));
        Assert.Equal(Quoted(source, @"preset in \("), RunOptions.X265EffortPresets);
        Assert.Equal(Quoted(source, @"X265_PRESETS = \["), RunOptions.Presets);

        var crf = Regex.Match(source, @"^DEFAULT_CRF = ([\d.]+)", RegexOptions.Multiline).Groups[1].Value;
        var preset = Regex.Match(source, "^DEFAULT_PRESET = \"(\\w+)\"", RegexOptions.Multiline).Groups[1].Value;
        Assert.Equal(RunOptions.DefaultCrf, double.Parse(crf, CultureInfo.InvariantCulture));
        Assert.Equal(RunOptions.DefaultPreset, preset);
    }

    [Theory]
    [InlineData("ultrafast", false)]
    [InlineData("medium", false)]
    [InlineData("slow", true)]
    [InlineData("placebo", true)]
    public void EffortKnobsRideWithTheSlowPresets(string preset, bool effort)
    {
        var expected = effort ? $"{RunOptions.X265Tuning}:{RunOptions.X265Effort}" : RunOptions.X265Tuning;

        Assert.Equal(expected, RunOptions.DefaultX265ParamsFor(preset));
    }

    [Fact]
    public void UntouchedParamLinesFollowThePreset()
    {
        var options = new RunOptions();
        var changed = new List<string?>();
        options.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        Assert.Equal(RunOptions.DefaultX265ParamsFor(RunOptions.DefaultPreset).Replace(':', '\n'), options.X265ParamLines);

        options.Preset = "fast";
        Assert.Equal(RunOptions.X265Tuning.Replace(':', '\n'), options.X265ParamLines);
        Assert.Null(options.X265Params);
        Assert.Contains(nameof(RunOptions.X265ParamLines), changed);
    }

    [Fact]
    public void RetypingTheTuningStillMeansTheDefault()
    {
        var options = new RunOptions();

        options.X265ParamLines = RunOptions.DefaultX265ParamsFor(options.EffectivePreset).Replace(":", " \r\n\r\n");

        Assert.Null(options.X265Params);
    }

    [Fact]
    public void EditedParamLinesAreStoredColonJoinedAndSurviveAPresetChange()
    {
        var options = new RunOptions();

        options.X265ParamLines = "rd=4\r\n  psy-rd=2.0 \r\n\r\naq-mode=3:no-sao=1\n";
        Assert.Equal("rd=4:psy-rd=2.0:aq-mode=3:no-sao=1", options.X265Params);
        Assert.Equal("rd=4\npsy-rd=2.0\naq-mode=3\nno-sao=1", options.X265ParamLines);

        options.Preset = "fast";
        Assert.Equal("rd=4:psy-rd=2.0:aq-mode=3:no-sao=1", options.X265Params);
    }

    [Fact]
    public void ClearedParamLinesMeanTheBarePresetAndStayCleared()
    {
        var options = new RunOptions();

        options.X265ParamLines = "";
        Assert.Equal("", options.X265Params);

        options.Preset = "fast";
        Assert.Equal("", options.X265ParamLines);
    }

    [Fact]
    public void ParamsFlagFollowsTheThreeStates()
    {
        var options = new RunOptions { HardSub = true };
        Assert.DoesNotContain("--x265-params", options.ToArguments());

        options.X265Params = "";
        Assert.Equal(["--x265-params", ""], options.ToArguments().TakeLast(2));

        options.X265Params = "rd=6";
        Assert.Equal(["--x265-params", "rd=6"], options.ToArguments().TakeLast(2));
    }

    [Fact]
    public void EveryToggleSpellsItsFlag()
    {
        var options = new RunOptions
        {
            DefaultAudio = "en",
            DefaultSubtitle = "JP",
            AudioCodec = "opus",
            KeepIntermediates = true,
            SkipExisting = true,
            FlatOutput = true,
            UseVapourSynth = true,
            HardSub = true,
            EffectCards = true,
            Resolution = 2160,
        };

        Assert.Equal(
            [
                "--default-audio", "en", "--default-sub", "JP", "--audio-codec", "opus",
                "--no-cleanup", "--skip-existing", "--flat",
                "--vapoursynth", "--hard-sub", "--effect-cards", "--upscale", "2160",
                "--crf", RunOptions.DefaultCrf.ToString(CultureInfo.InvariantCulture),
                "--preset", RunOptions.DefaultPreset,
            ],
            options.ToArguments());
    }

    [Theory]
    [InlineData(true, false, 1080, "--vapoursynth")]
    [InlineData(false, true, 1080, "--hard-sub")]
    [InlineData(false, false, 1440, "--upscale", "1440")]
    public void EncoderSettingsRideWithWhicheverOptionReencodes(
        bool vapourSynth, bool hardSub, int resolution, params string[] flag)
    {
        var options = new RunOptions
        {
            Crf = 18, Preset = "medium", X265Params = "aq-mode=3", SkipExisting = false, EffectCards = true,
        };

        Assert.DoesNotContain("--crf", options.ToArguments());
        Assert.False(options.Reencodes);

        options.EffectCards = false;
        options.UseVapourSynth = vapourSynth;
        options.HardSub = hardSub;
        options.Resolution = resolution;
        Assert.True(options.Reencodes);
        Assert.Equal(
            [
                "--default-audio", "ja", "--default-sub", "EN", "--audio-codec", "flac",
                .. flag, "--crf", "18", "--preset", "medium", "--x265-params", "aq-mode=3",
            ],
            options.ToArguments());
    }

    [Fact]
    public void CrfIsSpelledWithADotWhateverTheCulture()
    {
        var options = new RunOptions { UseVapourSynth = true, Crf = 13.5 };
        var previous = Thread.CurrentThread.CurrentCulture;
        Thread.CurrentThread.CurrentCulture = new CultureInfo("de-DE");
        try
        {
            Assert.Contains("13.5", options.ToArguments());
        }
        finally
        {
            Thread.CurrentThread.CurrentCulture = previous;
        }
    }

    [Fact]
    public void CloneCopiesEveryValue()
    {
        var original = new RunOptions
        {
            DefaultAudio = "ko",
            DefaultSubtitle = "TH",
            AudioCodec = "opus",
            KeepIntermediates = true,
            SkipExisting = false,
            FlatOutput = true,
            UseVapourSynth = true,
            HardSub = true,
            EffectCards = false,
            Resolution = 1440,
            Crf = 20,
            Preset = "fast",
            X265Params = "x=1",
        };

        var copy = original.Clone();

        Assert.NotSame(original, copy);
        Assert.Equal(original.ToArguments(), copy.ToArguments());
    }
}
