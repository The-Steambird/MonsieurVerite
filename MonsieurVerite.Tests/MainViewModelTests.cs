using System.IO;
using System.Windows.Shell;
using MonsieurVerite.ViewModels;
using Xunit.Abstractions;

namespace MonsieurVerite.Tests;

public class MainViewModelTests(ITestOutputHelper output) : ViewModelTest
{
    // The engine asks this right after it reports an available release.
    private const string InstallQuestion =
        """@echo {"type":"question","id":"q0","prompt":"Download and install 1.1 now?","default":false}""";

    [Theory]
    [InlineData("\"available\":true", true, "Charlotte 1.1 is available (currently 1.0).")]
    [InlineData("\"available\":false", false, "Charlotte 1.0 is up to date.")]
    [InlineData("\"available\":false,\"reason\":\"offline\"", false, "Update check failed: offline")]
    public async Task StartupCheckLogsTheResultAndAsksOnlyWhenAReleaseIsOut(
        string fields, bool asked, string logged)
    {
        string[] lines = [$$"""@echo {"type":"update","current":"1.0","latest":"1.1",{{fields}}}"""];
        var engine = FakeEngine(asked ? [.. lines, InstallQuestion] : lines);
        var viewModel = NewViewModel(engine);
        var shown = DeclineMessages(viewModel);

        await viewModel.CheckForUpdatesOnStartupAsync();

        Assert.Equal(asked, shown.Count > 0);
        Assert.Contains(logged, viewModel.Log.Select(line => line.Text));
        Assert.DoesNotContain(Strings.NO_UPDATE_RESULT_LOG, viewModel.Log.Select(line => line.Text));
    }

    [Fact]
    public async Task AnOfferedReleaseShowsItsNotesApartFromTheDetail()
    {
        var engine = FakeEngine(
            """@echo {"type":"update","current":"1.0","latest":"1.1","available":true,"url":"https://github.com/o/r/releases/tag/1.1","notes":"## Fixed"}""",
            InstallQuestion);
        var viewModel = NewViewModel(engine);
        var shown = DeclineMessages(viewModel);

        await viewModel.CheckForUpdatesCommand.ExecuteAsync(null);

        var offer = Assert.Single(shown);
        Assert.Equal(Strings.UPDATE_AVAILABLE_TITLE("1.1"), offer.Title);
        Assert.Equal(("1.0", "1.1"), offer.Versions);
        Assert.Equal("## Fixed", offer.Notes);
        Assert.Equal("https://github.com/o/r/releases/tag/1.1", offer.NotesUrl);
        Assert.Null(offer.Detail);
    }

    [Theory]
    [InlineData("\"available\":false", false)]
    [InlineData("\"available\":false,\"reason\":\"offline\"", true)]
    public async Task ACheckFromTheMenuSaysWhenThereIsNothingToInstall(string fields, bool failed)
    {
        var engine = FakeEngine(
            $$"""@echo {"type":"update","current":"1.0","latest":"1.1",{{fields}}}""");
        var viewModel = NewViewModel(engine);
        var shown = DeclineMessages(viewModel);

        await viewModel.CheckForUpdatesCommand.ExecuteAsync(null);

        var expected = failed ? Strings.UPDATE_CHECK_FAILED_TITLE : Strings.UP_TO_DATE_TITLE;
        Assert.Equal(expected, Assert.Single(shown).Title);
    }

    [Fact]
    public async Task StartupCheckCanBeTurnedOff()
    {
        var engine = FakeEngine(
            """@echo {"type":"update","current":"1.0","latest":"1.1","available":true}""");
        var settings = new Settings
        {
            EnginePath = Scratch.File("charlotte-cli.exe"),
            CheckForUpdatesOnStartup = false,
        };
        var viewModel = new MainViewModel(engine, settings);
        var shown = DeclineMessages(viewModel);

        await viewModel.CheckForUpdatesOnStartupAsync();

        Assert.Empty(shown);
        Assert.DoesNotContain(viewModel.Log, line => line.Text.Contains("1.1", StringComparison.Ordinal));
    }

    [Fact]
    public async Task AStartAfterAnUpdateShowsTheHistoryAndDoesNotCheckAgain()
    {
        var engine = FakeEngine("""@echo checked>"%~dp0checked.txt" """);
        var settings = new Settings { EnginePath = engine };
        var viewModel = new MainViewModel(engine, settings) { IsUpdated = true };
        var shown = DeclineMessages(viewModel);
        var histories = 0;
        viewModel.ShowReleaseHistory = () => histories++;

        await viewModel.StartupAsync(Task.CompletedTask);

        Assert.Empty(shown);
        Assert.Equal(1, histories);
        Assert.Contains(Strings.UPDATED_LOG(App.Version), viewModel.Log.Select(line => line.Text));
        Assert.False(File.Exists(Path.Combine(Path.GetDirectoryName(engine)!, "checked.txt")));
    }

    [Fact]
    public async Task StartupLoadsTheLastFolderBeforeTheWindowIsShownAndTheEngineNoticeAfter()
    {
        var folder = Scratch.File("usm");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "a.usm"), "");
        var settings = new Settings
        {
            EnginePath = Scratch.File("charlotte-cli.exe"),
            SourceDirectories = [folder],
        };
        var viewModel = new MainViewModel(null, settings);
        var shown = DeclineMessages(viewModel);
        var windowShown = new TaskCompletionSource();

        var startup = viewModel.StartupAsync(windowShown.Task);
        Assert.True(SpinWait.SpinUntil(() => viewModel.Items.Count > 0, TimeSpan.FromSeconds(30)));
        Assert.Equal("a.usm", Assert.Single(viewModel.Items).FileName);
        Assert.Empty(shown);

        windowShown.SetResult();
        await startup;
        var notice = Assert.Single(shown);
        Assert.Equal(Strings.ENGINE_MISSING_TITLE, notice.Title);
        Assert.Contains(viewModel.EnginePath, notice.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void SetKeyNeedsExactlyOneCheckedRow()
    {
        var viewModel = NewViewModel();
        var first = Add(viewModel, "a.usm");
        var second = Add(viewModel, "b.usm");
        Assert.False(viewModel.SetKeyCommand.CanExecute(null));

        first.IsChecked = true;
        Assert.True(viewModel.SetKeyCommand.CanExecute(null));
        Assert.Same(first, viewModel.Items.SingleChecked);

        second.IsChecked = true;
        Assert.False(viewModel.SetKeyCommand.CanExecute(null));
        Assert.Null(viewModel.Items.SingleChecked);
    }

    [Fact]
    public void CopyVideoKeyWaitsForARecoveredKey()
    {
        var viewModel = NewViewModel();
        var item = Add(viewModel, "a.usm");
        string? copied = null;
        viewModel.CopyText = text => copied = text;
        item.IsChecked = true;
        Assert.False(viewModel.CopyVideoKeyCommand.CanExecute(null));

        item.ApplyCrack(7);
        Assert.True(viewModel.CopyVideoKeyCommand.CanExecute(null));

        viewModel.CopyVideoKeyCommand.Execute(null);
        Assert.Equal("7", copied);
    }

    [Fact]
    public void RecoverKeyNeedsACheckedRowThatIsNotStreamCipher()
    {
        var viewModel = NewViewModel();
        var old = Add(viewModel, "a.usm");
        var streamCipher = Add(viewModel, "b.usm");
        streamCipher.StreamCipher = true;
        Assert.False(viewModel.RecoverKeysCommand.CanExecute(null));

        streamCipher.IsChecked = true;
        Assert.False(viewModel.RecoverKeysCommand.CanExecute(null));

        old.IsChecked = true;
        Assert.True(viewModel.RecoverKeysCommand.CanExecute(null));
    }

    [Fact]
    public void RowChangesTheCommandsReadTellTheButtonsToRequery()
    {
        // The test counts the event because CanExecute is computed on every call and cannot show
        // whether a button would update.
        var viewModel = NewViewModel();
        var item = Add(viewModel, "a.usm");
        var raised = 0;
        viewModel.RecoverKeysCommand.CanExecuteChanged += (_, _) => raised++;

        item.Progress = 50;
        item.Detail = "Demuxing";
        Assert.Equal(0, raised);

        item.IsChecked = true;
        Assert.Equal(1, raised);

        item.StreamCipher = true;
        Assert.Equal(2, raised);
        Assert.False(viewModel.RecoverKeysCommand.CanExecute(null));
    }

    [Fact]
    public void CheckStateIsMixedWhileSomeRowsAreChecked()
    {
        var viewModel = NewViewModel();
        var first = Add(viewModel, "a.usm");
        var second = Add(viewModel, "b.usm");
        Assert.False(viewModel.CheckState);

        first.IsChecked = true;
        Assert.Null(viewModel.CheckState);

        second.IsChecked = true;
        Assert.True(viewModel.CheckState);
    }

    [Fact]
    public void RetryFailedIsOfferedOnlyWhileAnErrorRowExists()
    {
        var viewModel = NewViewModel();
        var failed = Add(viewModel, "a.usm");
        Add(viewModel, "b.usm").MarkDone(Scratch.File("b.mkv"));
        Assert.False(viewModel.RetryFailedCommand.CanExecute(null));

        failed.MarkFailed("x");
        Assert.True(viewModel.RetryFailedCommand.CanExecute(null));

        viewModel.Items.Remove(failed);
        Assert.False(viewModel.RetryFailedCommand.CanExecute(null));
    }

    [Fact]
    public async Task SkipIsOfferedOnlyDuringAFileRun()
    {
        // An update check has nothing to skip because it is an engine run with no files.
        var viewModel = NewViewModel(FakeEngine("@ping -n 60 127.0.0.1 >nul"));

        var check = viewModel.CheckForUpdatesCommand.ExecuteAsync(null);
        Assert.True(viewModel.IsRunning);
        Assert.False(viewModel.SkipCommand.CanExecute(null));

        viewModel.CancelCommand.Execute(null);
        viewModel.CancelCommand.Execute(null);
        await check.WaitAsync(TimeSpan.FromSeconds(30));
    }

    [Fact]
    public void ToggleAllChecksEverythingThenNothing()
    {
        var viewModel = NewViewModel();
        Add(viewModel, "a.usm");
        Add(viewModel, "b.usm");

        viewModel.ToggleAllCommand.Execute(null);
        Assert.True(viewModel.Items.AllChecked);

        viewModel.ToggleAllCommand.Execute(null);
        Assert.All(viewModel.Items, item => Assert.False(item.IsChecked));
    }

    [Fact]
    public void CheckAllLeavesEveryRowCheckedEvenWhenTheyAlreadyAre()
    {
        var viewModel = NewViewModel();
        Add(viewModel, "a.usm").IsChecked = true;
        Add(viewModel, "b.usm");

        viewModel.CheckAllCommand.Execute(null);
        Assert.True(viewModel.Items.AllChecked);

        viewModel.CheckAllCommand.Execute(null);
        Assert.True(viewModel.Items.AllChecked);
    }

    [Fact]
    public void ARangeFollowsTheSortedRowsAndTakesTheClickedRowsNewState()
    {
        var viewModel = NewViewModel();
        var a = Add(viewModel, "a.usm");
        var b = Add(viewModel, "b.usm");
        var c = Add(viewModel, "c.usm");
        var d = Add(viewModel, "d.usm");
        QueueItem[] sortedDescending = [d, c, b, a];

        MainViewModel.CheckRange(sortedDescending, c, a);
        Assert.Equal([false, true, true, true], sortedDescending.Select(item => item.IsChecked));

        MainViewModel.CheckRange(sortedDescending, a, b);
        Assert.Equal([false, true, false, false], sortedDescending.Select(item => item.IsChecked));
    }

    [Fact]
    public void ARangeFromARemovedRowTogglesOnlyTheClickedOne()
    {
        var viewModel = NewViewModel();
        var a = Add(viewModel, "a.usm");
        var b = Add(viewModel, "b.usm");
        var c = Add(viewModel, "c.usm");
        viewModel.Items.Remove(b);

        MainViewModel.CheckRange([.. viewModel.Items], b, c);

        Assert.False(a.IsChecked);
        Assert.True(c.IsChecked);
    }

    [Fact]
    public void CheckOnlyUnchecksEveryOtherRow()
    {
        var viewModel = NewViewModel();
        Add(viewModel, "a.usm").IsChecked = true;
        var b = Add(viewModel, "b.usm");

        viewModel.CheckOnly(b);

        Assert.Equal([b], viewModel.Items.Checked);
    }

    [Fact]
    public async Task OnlyAFileRunShowsOnTheTaskbarAndFlashesWhenItEnds()
    {
        var viewModel = NewViewModel(FakeEngine("@ping -n 60 127.0.0.1 >nul"));
        var flashes = 0;
        viewModel.FlashWindow = () => flashes++;
        var notified = new List<string?>();
        // Read on notification, because that is the only time the taskbar reads it.
        var shown = TaskbarItemProgressState.None;
        viewModel.PropertyChanged += (_, e) =>
        {
            notified.Add(e.PropertyName);
            if (e.PropertyName == nameof(MainViewModel.TaskbarState))
            {
                shown = viewModel.TaskbarState;
            }
        };
        var item = Add(viewModel, "a.usm");

        var check = viewModel.CheckForUpdatesCommand.ExecuteAsync(null);
        Assert.Equal(TaskbarItemProgressState.None, shown);
        viewModel.CancelCommand.Execute(null);
        viewModel.CancelCommand.Execute(null);
        await check.WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Equal(0, flashes);

        var start = viewModel.StartCommand.ExecuteAsync(null);
        Assert.Equal(TaskbarItemProgressState.Normal, shown);
        Assert.Equal(0, viewModel.TaskbarProgress);
        notified.Clear();
        item.Progress = 50;
        Assert.Contains(nameof(MainViewModel.TaskbarProgress), notified);
        viewModel.CancelCommand.Execute(null);
        viewModel.CancelCommand.Execute(null);
        await start.WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Equal(TaskbarItemProgressState.None, shown);
        Assert.Equal(1, flashes);
    }

    [Fact]
    public void StartLabelSaysWhenOnlyCheckedRowsWillRun()
    {
        var viewModel = NewViewModel();
        var first = Add(viewModel, "a.usm");
        var second = Add(viewModel, "b.usm");
        Assert.Equal("Start", viewModel.StartLabel);

        first.IsChecked = true;
        Assert.Equal("Start (1 checked)", viewModel.StartLabel);

        second.IsChecked = true;
        Assert.Equal("Start", viewModel.StartLabel);
    }

    [Fact]
    public void WithoutAnEngineTheEngineBackedCommandsAreDisabled()
    {
        var viewModel = NewViewModel(null);
        Add(viewModel, "a.usm").IsChecked = true;

        Assert.False(viewModel.HasEngine);
        Assert.False(viewModel.StartCommand.CanExecute(null));
        Assert.False(viewModel.RecoverKeysCommand.CanExecute(null));
        Assert.False(viewModel.CheckForUpdatesCommand.CanExecute(null));
        Assert.True(viewModel.RemoveCheckedCommand.CanExecute(null));
        Assert.Contains(viewModel.Log, line => line.Text.Contains(Strings.ENGINE_MISSING_MESSAGE, StringComparison.Ordinal));
    }

    [Fact]
    public void RunningDisablesEverythingThatWouldChangeTheQueue()
    {
        var viewModel = NewViewModel();
        Add(viewModel, "a.usm").IsChecked = true;

        viewModel.IsRunning = true;

        Assert.False(viewModel.IsIdle);
        Assert.False(viewModel.StartCommand.CanExecute(null));
        Assert.False(viewModel.RecoverKeysCommand.CanExecute(null));
        Assert.False(viewModel.RemoveCheckedCommand.CanExecute(null));
        Assert.True(viewModel.CancelCommand.CanExecute(null));
    }

    [Fact]
    public async Task LoadingAMissingFolderLogsInsteadOfThrowing()
    {
        var viewModel = NewViewModel(null);
        var kept = Add(viewModel, "a.usm");

        await viewModel.LoadSourcesAsync([Scratch.File("missing")]);

        Assert.Same(kept, Assert.Single(viewModel.Items));
        Assert.Contains(viewModel.Log, line => line.Text.Contains("Could not read", StringComparison.Ordinal));
    }

    [Fact]
    public async Task OpeningFoldersReplacesTheQueueWithEveryCutsceneBelowThem()
    {
        var viewModel = NewViewModel(null);
        Add(viewModel, "old.usm");
        Write("7.1", "a.usm");
        Write("7.2", "b.usm");
        Write("7.2", "deeper", "still", "c.usm");
        Write("7.2", "notes.txt");
        Write("7.3", "d.usm");
        string[] folders = [Scratch.File("7.1"), Scratch.File("7.2")];
        viewModel.PickFolders = _ => folders;

        await viewModel.OpenFolderCommand.ExecuteAsync(null);

        Assert.Equal(["a.usm", "b.usm", "c.usm"], viewModel.Items.Select(item => item.FileName));
        Assert.Equal(folders, viewModel.SourceDirectories);
    }

    [Fact]
    public async Task AFolderThatIsGoneDoesNotStopTheOthers()
    {
        var viewModel = NewViewModel(null);
        Write("7.1", "a.usm");
        string[] folders = [Scratch.File("missing"), Scratch.File("7.1")];

        await viewModel.LoadSourcesAsync(folders);

        Assert.Equal("a.usm", Assert.Single(viewModel.Items).FileName);
        Assert.Equal(folders, viewModel.SourceDirectories);
        Assert.Contains(viewModel.Log, line => line.Text.Contains("Could not read", StringComparison.Ordinal));
    }

    [Fact]
    public async Task DroppedFoldersAreTheOnesTheNextStartOpens()
    {
        var viewModel = NewViewModel(null);
        Write("USM", "7.1", "a.usm");

        await viewModel.AddFilesAsync([Scratch.File("USM")]);

        Assert.Equal("a.usm", Assert.Single(viewModel.Items).FileName);
        Assert.Equal([Scratch.File("USM")], viewModel.SourceDirectories);
    }

    [Fact]
    public async Task AScanLocksTheQueueAndCancellingItKeepsTheOldOne()
    {
        var viewModel = NewViewModel();
        var kept = Add(viewModel, "old.usm");
        Write("7.1", "a.usm");
        var locked = false;
        // Cancelled on the notification, because a scan this small would be over before a later call.
        viewModel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(MainViewModel.IsScanning) && viewModel.IsScanning)
            {
                locked = !viewModel.StartCommand.CanExecute(null)
                         && !viewModel.OpenFolderCommand.CanExecute(null);
                viewModel.CancelCommand.Execute(null);
            }
        };

        await viewModel.LoadSourcesAsync([Scratch.File("7.1")]);

        Assert.True(locked);
        Assert.Same(kept, Assert.Single(viewModel.Items));
        Assert.Empty(viewModel.SourceDirectories);
        Assert.True(viewModel.IsIdle);
        Assert.False(viewModel.CanForceStop);
    }

    private void Write(params string[] parts)
    {
        var path = Scratch.File(Path.Combine(parts));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "");
    }

    [Fact]
    public async Task AddedFilesAreFilteredToUsmAndDedupedByBareName()
    {
        var viewModel = NewViewModel(null);
        var one = Scratch.File("one");
        var two = Scratch.File("two");
        Write("one", "a.usm");
        Write("one", "notes.txt");
        Write("two", "a.usm");
        Write("two", "B.USM");

        await viewModel.AddFilesAsync([
            Path.Combine(one, "a.usm"),
            Path.Combine(one, "notes.txt"),
            Path.Combine(two, "a.usm"),
            Path.Combine(two, "B.USM"),
        ]);

        Assert.Equal(["a.usm", "B.USM"], viewModel.Items.Select(item => item.FileName));
        Assert.Equal([one], viewModel.SourceDirectories);
        Assert.Contains(viewModel.Log, line => line.Text.Contains("already in the queue", StringComparison.Ordinal));
    }

    [Fact]
    public async Task TheEngineStartsInTheFolderHoldingMostFilesAndGetsPathsRelativeToIt()
    {
        var engine = FakeEngine(
            """@echo %CD%>"%~dp0folder.txt" """,
            """@echo %*>"%~dp0arguments.txt" """);
        var viewModel = NewViewModel(engine);
        viewModel.OutputDirectory = "out";
        Directory.CreateDirectory(Scratch.File("usm"));
        Add(viewModel, "a.usm");
        viewModel.Items.Add(new QueueItem(Scratch.File(Path.Combine("other", "b.usm"))));
        Add(viewModel, "c.usm");

        await viewModel.StartCommand.ExecuteAsync(null);

        var arguments = File.ReadAllText(Scratch.File("arguments.txt")).Trim();
        Assert.Equal(Scratch.File("usm"), File.ReadAllText(Scratch.File("folder.txt")).Trim());
        Assert.EndsWith(@" a.usm ..\other\b.usm c.usm", arguments);
        Assert.Contains($"--output {Scratch.File("out")} ", arguments);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AStartWithoutTheGameFontsAsksFirst(bool accepted)
    {
        var viewModel = NewFontViewModel(new Settings(), gameFonts: null);
        var shown = new List<Message>();
        viewModel.ShowMessage = message =>
        {
            shown.Add(message);
            return accepted;
        };

        await viewModel.StartCommand.ExecuteAsync(null);

        var question = Assert.Single(shown);
        Assert.Equal(Strings.FONTS_MISSING_TITLE, question.Title);
        Assert.Contains(Scratch.File("font"), question.Detail, StringComparison.Ordinal);
        Assert.Equal(accepted, File.Exists(Scratch.File("started.txt")));
        Assert.Equal(ItemStatus.Pending, Assert.Single(viewModel.Items).Status);
    }

    [Fact]
    public async Task TheFontQuestionStaysAwayOnceHidden()
    {
        var settings = new Settings();
        var viewModel = NewFontViewModel(settings, gameFonts: null);
        var asked = 0;
        viewModel.ShowMessage = message =>
        {
            asked++;
            message.HideFromNowOn!();
            return true;
        };

        await viewModel.StartCommand.ExecuteAsync(null);
        await viewModel.StartCommand.ExecuteAsync(null);

        Assert.Equal(1, asked);
        settings.Save(Scratch.File("settings.json"));
        Assert.False(Settings.Load(Scratch.File("settings.json")).WarnAboutMissingFonts);
    }

    [Theory]
    [InlineData(new[] { "ja-jp.ttf", "zh-cn.ttf" }, new string[0], false)]
    [InlineData(new string[0], new[] { "ja-jp.ttf", "zh-cn.ttf" }, false)]
    [InlineData(new[] { "ja-jp.ttf" }, new[] { "zh-cn.ttf" }, false)]
    [InlineData(new[] { "ja-jp.ttf" }, new string[0], true)]
    public async Task FontsCountFromTheEngineFolderAndTheGame(string[] local, string[] inGame, bool asks)
    {
        foreach (var name in local)
        {
            Write("font", name);
        }

        foreach (var name in inGame)
        {
            Write("game", name);
        }

        var viewModel = NewFontViewModel(new Settings(), Scratch.File("game"));
        var shown = DeclineMessages(viewModel);

        await viewModel.StartCommand.ExecuteAsync(null);

        Assert.Equal(asks, shown.Count > 0);
    }

    private MainViewModel NewFontViewModel(Settings settings, string? gameFonts)
    {
        settings.EnginePath = Scratch.File("charlotte-cli.exe");
        var engine = FakeEngine("""@echo started>"%~dp0started.txt" """);
        var viewModel = new MainViewModel(engine, settings) { FindGameFonts = () => gameFonts };
        Add(viewModel, "a.usm");
        return viewModel;
    }

    [Fact]
    public void AnUnreadableSettingsFileIsReportedInTheLog()
    {
        var path = Scratch.File("settings.json");
        File.WriteAllText(path, "{ not json");

        var viewModel = new MainViewModel(null, Settings.Load(path));

        Assert.Contains(viewModel.Log, line => line.Text.Contains("using defaults", StringComparison.Ordinal));
    }

    [Fact]
    public async Task LoadingAFolderProbesEveryFile()
    {
        if (Charlotte.LiveEngine(output) is not { } engine)
        {
            return;
        }

        var folder = Charlotte.Checkout is { } checkout ? Path.Combine(checkout, "USM", "6.3") : null;
        if (!Directory.Exists(folder))
        {
            output.WriteLine($"SKIPPED: test cutscenes missing at {folder ?? "../charlotte"}");
            return;
        }

        var viewModel = NewViewModel(engine);
        await viewModel.LoadSourcesAsync([folder]).WaitAsync(TimeSpan.FromMinutes(3));

        Assert.NotEmpty(viewModel.Items);
        Assert.False(viewModel.IsRunning);
        Assert.All(viewModel.Items, item => Assert.NotEqual(KeyState.Unknown, item.Key));
    }
}
