using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Windows.Shell;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace MonsieurVerite.ViewModels;

public sealed partial class MainViewModel : ObservableObject
{
    private const int LogCapacity = 2000;

    // The options skip unreadable, hidden and system folders by default, the recycle bin included.
    private static readonly EnumerationOptions WithSubfolders = new() { RecurseSubdirectories = true };

    private static readonly string[] GameFonts = ["ja-jp.ttf", "zh-cn.ttf"];

    private readonly Settings settings;
    private EngineRun? run;
    private CancellationTokenSource? scan;

    public MainViewModel(string? engine, Settings settings)
    {
        this.settings = settings;
        Engine = engine;

        SourceDirectories = settings.SourceDirectories;
        OutputDirectory = settings.OutputDirectory ?? Path.Combine(settings.EngineFolder, "output");
        IsLogOpen = true;

        Items.CollectionChanged += (_, _) => RefreshQueue();
        Items.RowChanged += OnRowChanged;

        if (settings.LoadError is { } error)
        {
            AppendLog(error, warning: true);
        }

        if (engine is null)
        {
            AppendLog(NoEngineMessage, warning: true);
        }
    }

    private string NoEngineMessage =>
        $"{Strings.ENGINE_MISSING_MESSAGE} {Strings.ENGINE_MISSING_DETAIL(EnginePath)}";

    public QueueItems Items { get; } = [];

    public ObservableCollection<LogLine> Log { get; } = [];

    public Func<string, string?>? PickFolder { get; set; }

    public Func<string, IReadOnlyList<string>?>? PickFolders { get; set; }

    public Func<string, IReadOnlyList<string>?>? PickFiles { get; set; }

    public Func<Settings, bool>? ShowSettings { get; set; }

    public Func<QueueItem, string?>? PromptKey { get; set; }

    public Action<KeyCapture>? ShowCapture { get; set; }

    public Action<string>? CopyText { get; set; }

    /// <summary>Shows a message and reports whether its primary button was pressed.</summary>
    public Func<Message, bool>? ShowMessage { get; set; }

    public Action? CloseWindow { get; set; }

    public Action? ShowReleaseHistory { get; set; }

    public Action? FlashWindow { get; set; }

    public Func<string?> FindGameFonts { get; init; } = GameInstall.FontFolder;

    public string RecoveredKeysPath => settings.RecoveredKeysPath;

    private string EngineFontFolder => Path.Combine(settings.EngineFolder, "font");

    [ObservableProperty] public partial string? Engine { get; private set; }

    public bool HasEngine => Engine is not null;

    /// <summary>Where the engine is expected, whether or not it is there.</summary>
    public string EnginePath => settings.EffectiveEnginePath;

    /// <summary>Null until the engine has run once, because only session_start carries it.</summary>
    public string? EngineVersion { get; internal set; }

    /// <summary>The folders the next start opens again.</summary>
    public IReadOnlyList<string> SourceDirectories { get; private set; }

    private string PickerFolder => SourceDirectories.Count > 0 ? SourceDirectories[0] : "";

    [ObservableProperty] public partial string OutputDirectory { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsBusy))]
    public partial bool IsRunning { get; internal set; }

    /// <summary>Folders are being searched for cutscenes, before any engine run.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsBusy))]
    public partial bool IsScanning { get; private set; }

    public bool IsBusy => IsRunning || IsScanning;

    public bool IsIdle => !IsBusy;

    /// <summary>An engine run was asked to cancel, and a second press kills it.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CancelLabel))]
    public partial bool CanForceStop { get; private set; }

    /// <summary>The engine's job object was terminated, and the run ends once its pipes close.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CancelLabel))]
    public partial bool IsStopping { get; private set; }

    public string CancelLabel
    {
        get
        {
            if (IsStopping)
            {
                return Strings.STOPPING;
            }

            return CanForceStop ? Strings.FORCE_STOP : Strings.CANCEL;
        }
    }

    public bool CanRunEngine => HasEngine && IsIdle;

    public TaskbarItemProgressState TaskbarState
    {
        get
        {
            if (run is not { OpensJobs: true } fileRun)
            {
                return TaskbarItemProgressState.None;
            }

            return fileRun.AnyFailed ? TaskbarItemProgressState.Error : TaskbarItemProgressState.Normal;
        }
    }

    public double TaskbarProgress => run?.Completion ?? 0;

    /// <summary>Started by the install that just replaced the previous version.</summary>
    public bool IsUpdated { get; init; }

    [ObservableProperty] public partial bool IsLogOpen { get; set; }

    public bool? CheckState
    {
        get
        {
            if (Items.AllChecked)
            {
                return true;
            }

            if (Items.Checked.Any())
            {
                return null;
            }

            return false;
        }
    }

    public string StartLabel
    {
        get
        {
            var checkedCount = Items.Checked.Count();
            return checkedCount > 0 && checkedCount < Items.Count
                ? Strings.START_CHECKED(checkedCount)
                : Strings.START;
        }
    }

    public async Task LoadSourcesAsync(IReadOnlyList<string> folders)
    {
        if (await FindCutscenesAsync(folders).ConfigureAwait(true) is not { } files)
        {
            return;
        }

        SourceDirectories = folders;
        Items.Clear();
        await QueueAsync(files).ConfigureAwait(true);
    }

    public async Task AddFilesAsync(IReadOnlyList<string> paths)
    {
        if (await FindCutscenesAsync(paths).ConfigureAwait(true) is not { Count: > 0 } files)
        {
            return;
        }

        if (SourceDirectories.Count == 0)
        {
            var folders = paths.Where(Directory.Exists).ToList();
            SourceDirectories = folders.Count > 0 ? folders : [Path.GetDirectoryName(files[0]) ?? ""];
        }

        await QueueAsync(files).ConfigureAwait(true);
    }

    /// <summary>Null when the scan was cancelled or none of the paths could be read.</summary>
    private async Task<List<string>?> FindCutscenesAsync(IReadOnlyList<string> paths)
    {
        using var source = new CancellationTokenSource();
        var stop = source.Token;
        scan = source;
        IsScanning = true;
        try
        {
            var files = new List<string>();
            var anyRead = false;
            foreach (var path in paths)
            {
                try
                {
                    var found = await Task.Run(() => ListCutscenes(path, stop), stop).ConfigureAwait(true);
                    files.AddRange(found);
                    anyRead = true;
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    AppendLog(Strings.FOLDER_UNREADABLE_LOG(path, e.Message), warning: true);
                }
            }

            return anyRead ? files : null;
        }
        catch (OperationCanceledException)
        {
            return null;
        }
        finally
        {
            scan = null;
            IsScanning = false;
        }
    }

    private static List<string> ListCutscenes(string path, CancellationToken stop)
    {
        if (File.Exists(path))
        {
            return IsCutscene(path) ? [path] : [];
        }

        // Every file is listed because a *.usm pattern would return nothing, and so never reach the
        // cancel check, while it walks a drive with no cutscenes.
        var cutscenes = new List<string>();
        foreach (var file in Directory.EnumerateFiles(path, "*", WithSubfolders))
        {
            stop.ThrowIfCancellationRequested();
            if (IsCutscene(file))
            {
                cutscenes.Add(file);
            }
        }

        cutscenes.Sort();
        return cutscenes;
    }

    private static bool IsCutscene(string path) =>
        string.Equals(Path.GetExtension(path), ".usm", StringComparison.OrdinalIgnoreCase);

    private async Task QueueAsync(List<string> paths)
    {
        var added = new List<QueueItem>();
        foreach (var path in paths)
        {
            var fileName = Path.GetFileName(path);
            if (Items.Find(fileName) is not null)
            {
                AppendLog(Strings.ALREADY_QUEUED_LOG(fileName));
                continue;
            }

            var item = new QueueItem(path);
            Items.Add(item);
            added.Add(item);
        }

        if (added.Count > 0 && HasEngine)
        {
            var (folder, files) = EngineFiles(added);
            await RunEngineAsync(["--probe", .. files], jobs: [], folder).ConfigureAwait(true);
        }
    }

    [RelayCommand(CanExecute = nameof(IsIdle))]
    private async Task OpenFolderAsync()
    {
        if (PickFolders?.Invoke(PickerFolder) is { } folders)
        {
            await LoadSourcesAsync(folders).ConfigureAwait(true);
        }
    }

    [RelayCommand(CanExecute = nameof(IsIdle))]
    private async Task LoadFromGameAsync()
    {
        if (GameInstall.CutsceneFolder() is { } folder)
        {
            await LoadSourcesAsync([folder]).ConfigureAwait(true);
        }
        else
        {
            ShowMessage?.Invoke(new Message(Strings.LOAD_FROM_GAME, Strings.GAME_NOT_FOUND_MESSAGE));
        }
    }

    [RelayCommand(CanExecute = nameof(IsIdle))]
    private async Task BrowseFilesAsync()
    {
        if (PickFiles?.Invoke(PickerFolder) is { } files)
        {
            await AddFilesAsync(files).ConfigureAwait(true);
        }
    }

    [RelayCommand]
    private void BrowseOutput()
    {
        if (PickFolder?.Invoke(OutputDirectory) is { } folder)
        {
            OutputDirectory = folder;
        }
    }

    [RelayCommand]
    private void EditSettings()
    {
        var previousPath = EnginePath;
        if (ShowSettings?.Invoke(settings) ?? false)
        {
            SaveSettings();
            ApplyEngineSetting(previousPath);
            ApplyLanguage();
        }
    }

    // The xaml binds to Strings and follows the switch by itself. These are the texts built in code.
    internal void ApplyLanguage()
    {
        if (settings.Language == Strings.Language)
        {
            return;
        }

        Strings.Use(settings.Language);
        OnPropertyChanged(nameof(StartLabel));
        OnPropertyChanged(nameof(CancelLabel));
        foreach (var item in Items)
        {
            item.RefreshLabels();
        }
    }

    // Resolved again even when the path is unchanged, because the file may have appeared there
    // since the last look.
    private void ApplyEngineSetting(string previousPath)
    {
        var engine = settings.ResolveEngine();
        if (engine == Engine && EnginePath == previousPath)
        {
            return;
        }

        Engine = engine;
        EngineVersion = null;
        if (engine is null)
        {
            AppendLog(NoEngineMessage, warning: true);
        }
        else
        {
            AppendLog(Strings.ENGINE_LOG(engine));
        }
    }

    public void SaveSettings()
    {
        settings.SourceDirectories = SourceDirectories;
        settings.OutputDirectory = OutputDirectory;
        try
        {
            settings.Save();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            AppendLog(Strings.SETTINGS_UNSAVED_LOG(e.Message), warning: true);
        }
    }

    [RelayCommand]
    private void ToggleAll() => SetAllChecked(!Items.AllChecked);

    [RelayCommand]
    private void CheckAll() => SetAllChecked(true);

    [RelayCommand]
    private void UncheckAll() => SetAllChecked(false);

    private void SetAllChecked(bool target)
    {
        foreach (var item in Items)
        {
            item.IsChecked = target;
        }
    }

    /// <summary>Gives every row from the anchor to the clicked one the clicked row's new state.</summary>
    public static void CheckRange(IList<QueueItem> rows, QueueItem anchor, QueueItem clicked)
    {
        var target = !clicked.IsChecked;
        var from = rows.IndexOf(anchor);
        var to = rows.IndexOf(clicked);
        if (from < 0)
        {
            clicked.IsChecked = target;
            return;
        }

        for (var i = Math.Min(from, to); i <= Math.Max(from, to); i++)
        {
            rows[i].IsChecked = target;
        }
    }

    public void CheckOnly(QueueItem only)
    {
        foreach (var item in Items)
        {
            item.IsChecked = item == only;
        }
    }

    [RelayCommand(CanExecute = nameof(IsIdle))]
    private void RemoveChecked()
    {
        foreach (var item in Items.Checked.ToList())
        {
            Items.Remove(item);
        }
    }

    [RelayCommand]
    private void OpenOutputFolder()
    {
        var output = Items.Checked.FirstOrDefault(item => File.Exists(item.OutputPath))?.OutputPath;
        if (output is not null)
        {
            Explore($"/select,\"{output}\"");
        }
        else if (Directory.Exists(OutputDirectory))
        {
            Explore($"\"{OutputDirectory}\"");
        }
        else
        {
            AppendLog(Strings.NO_OUTPUT_FOLDER_LOG(OutputDirectory));
        }
    }

    [RelayCommand]
    private void ShowRecoveredKeys()
    {
        if (File.Exists(RecoveredKeysPath))
        {
            Explore($"/select,\"{RecoveredKeysPath}\"");
        }
        else
        {
            AppendLog(Strings.NO_RECOVERED_KEYS_LOG(RecoveredKeysPath));
        }
    }

    [RelayCommand(CanExecute = nameof(CanRunEngine))]
    private void CaptureKeys()
    {
        if (Engine is not { } engine)
        {
            return;
        }

        var capture = new KeyCapture(engine, settings) { CopyText = CopyText, AppendLog = AppendLog };
        ShowCapture?.Invoke(capture);
    }

    private static void Explore(string arguments) =>
        Process.Start("explorer.exe", arguments)?.Dispose();

    [RelayCommand(CanExecute = nameof(CanStart))]
    private async Task StartAsync()
    {
        var targets = Items.Checked.ToList();
        if (targets.Count == 0)
        {
            targets = [.. Items];
        }

        await ConvertAsync(targets, []).ConfigureAwait(true);
    }

    private bool CanStart() => CanRunEngine && Items.Count > 0;

    [RelayCommand(CanExecute = nameof(CanRetryFailed))]
    private async Task RetryFailedAsync()
    {
        var targets = Items.Where(item => item.Status == ItemStatus.Error).ToList();
        await ConvertAsync(targets, []).ConfigureAwait(true);
    }

    private bool CanRetryFailed() =>
        CanRunEngine && Items.Any(item => item.Status == ItemStatus.Error);

    [RelayCommand(CanExecute = nameof(CanSetKey))]
    private async Task SetKeyAsync()
    {
        if (Items.SingleChecked is { } item && PromptKey?.Invoke(item) is { } key)
        {
            await ConvertAsync([item], ["--key", key]).ConfigureAwait(true);
        }
    }

    private bool CanSetKey() => CanRunEngine && Items.SingleChecked is not null;

    [RelayCommand(CanExecute = nameof(CanCopyVideoKey))]
    private void CopyVideoKey()
    {
        if (Items.SingleChecked?.VideoKey is { } videoKey)
        {
            CopyText?.Invoke(videoKey.ToString(CultureInfo.InvariantCulture));
        }
    }

    private bool CanCopyVideoKey() => Items.SingleChecked?.VideoKey is not null;

    private async Task ConvertAsync(List<QueueItem> targets, IReadOnlyList<string> extraArguments)
    {
        if (string.IsNullOrWhiteSpace(OutputDirectory))
        {
            AppendLog(Strings.CHOOSE_OUTPUT_LOG);
            return;
        }

        if (settings.WarnAboutMissingFonts && !HasGameFonts() && !AcceptMissingFonts())
        {
            return;
        }

        foreach (var item in targets)
        {
            item.MarkQueued();
            item.OutputPath = null;
        }

        // A relative output folder belongs to the engine's folder, where the engine no longer
        // starts.
        var output = Path.GetFullPath(OutputDirectory, settings.EngineFolder);
        var (folder, files) = EngineFiles(targets);
        await RunEngineAsync(
            ["--output", output, .. settings.Options.ToArguments(), .. extraArguments, .. files],
            targets,
            folder).ConfigureAwait(true);
    }

    // The engine looks in the same two places, and copies what it finds in the game to its own folder.
    private bool HasGameFonts()
    {
        string?[] folders = [EngineFontFolder, FindGameFonts()];
        return GameFonts.All(font =>
            folders.Any(folder => folder is not null && File.Exists(Path.Combine(folder, font))));
    }

    private bool AcceptMissingFonts()
    {
        var question = new Message(
            Strings.FONTS_MISSING_TITLE,
            Strings.FONTS_MISSING_MESSAGE,
            Strings.CONTINUE,
            Strings.CANCEL,
            Detail: Strings.FONTS_MISSING_DETAIL(GameInstall.UsualFontFolder, EngineFontFolder),
            HideFromNowOn: () => settings.WarnAboutMissingFonts = false);
        return ShowMessage?.Invoke(question) ?? true;
    }

    [RelayCommand(CanExecute = nameof(CanRecoverKeys))]
    private async Task RecoverKeysAsync()
    {
        var targets = Items.Where(IsRecoverable).ToList();
        var leftOut = Items.Checked.Count(item => item.StreamCipher);
        if (leftOut > 0)
        {
            AppendLog(Strings.LEFT_OUT_STREAM_CIPHER_LOG(leftOut));
        }

        foreach (var item in targets)
        {
            item.MarkQueued();
        }

        var (folder, files) = EngineFiles(targets);
        await RunEngineAsync(["--crack", .. files], targets, folder).ConfigureAwait(true);
    }

    private bool CanRecoverKeys() => CanRunEngine && Items.Any(IsRecoverable);

    private static bool IsRecoverable(QueueItem item) => item.IsChecked && !item.StreamCipher;

    [RelayCommand(CanExecute = nameof(CanCancel))]
    private void Cancel()
    {
        if (scan is not null)
        {
            scan.Cancel();
        }
        else if (!CanForceStop)
        {
            run?.Cancel();
            CanForceStop = true;
        }
        else
        {
            run?.ForceStop();
            IsStopping = true;
        }
    }

    private bool CanCancel() => IsBusy && !IsStopping;

    [RelayCommand(CanExecute = nameof(CanSkip))]
    private void Skip() => run?.Skip();

    private bool CanSkip() => run is { OpensJobs: true };

    // The folders load without waiting for the window. The dialogs do wait for it, because one
    // opened earlier would appear alone on the desktop.
    public async Task StartupAsync(Task windowShown)
    {
        if (SourceDirectories.Any(Directory.Exists))
        {
            await LoadSourcesAsync(SourceDirectories).ConfigureAwait(true);
        }

        await windowShown.ConfigureAwait(true);
        if (Engine is null)
        {
            var detail = Strings.ENGINE_MISSING_DETAIL(EnginePath);
            ShowMessage?.Invoke(new Message(Strings.ENGINE_MISSING_TITLE,
                Strings.ENGINE_MISSING_MESSAGE, Detail: detail));
        }

        // The previous version checked for updates just before installing this one.
        if (IsUpdated)
        {
            AppendLog(Strings.UPDATED_LOG(App.Version));
            ShowReleaseHistory?.Invoke();
        }
        else
        {
            await CheckForUpdatesOnStartupAsync().ConfigureAwait(true);
        }
    }

    [RelayCommand(CanExecute = nameof(CanRunEngine))]
    private Task CheckForUpdatesAsync() => UpdateAsync(quiet: false);

    internal Task CheckForUpdatesOnStartupAsync() =>
        settings.CheckForUpdatesOnStartup && CanRunEngine
            ? UpdateAsync(quiet: true)
            : Task.CompletedTask;

    // Quiet leaves "up to date" and "could not check" to the log, because an offline start would
    // otherwise meet a dialog every time.
    private async Task UpdateAsync(bool quiet)
    {
        var check = await RunEngineAsync(["--update"], jobs: []).ConfigureAwait(true);
        if (check.Update is not { } update)
        {
            AppendLog(Strings.NO_UPDATE_RESULT_LOG, warning: true);
            return;
        }

        if (!update.Available && update.Reason is { Length: > 0 } reason)
        {
            AppendLog(Strings.UPDATE_CHECK_FAILED_LOG(reason), warning: true);
            if (!quiet)
            {
                ShowMessage?.Invoke(new Message(Strings.UPDATE_CHECK_FAILED_TITLE, reason));
            }

            return;
        }

        if (!update.Available)
        {
            var text = Strings.UP_TO_DATE_MESSAGE(update.Current);
            AppendLog(text);
            if (!quiet)
            {
                ShowMessage?.Invoke(new Message(Strings.UP_TO_DATE_TITLE, text));
            }

            return;
        }

        AppendLog(Strings.UPDATE_AVAILABLE_LOG(update.Latest, update.Current));
        // A failed install needs nothing here, because the engine already logged its reason.
        if (check.Install is { Installed: true })
        {
            AppendLog(Strings.UPDATE_RESTARTING_LOG);
            Updater.Relaunch("--updated");
            CloseWindow?.Invoke();
        }
    }

    // Windows caps a command line at 32,767 characters, and the game's cutscenes overrun it as full
    // paths. The engine starts in the folder holding most of the files and gets every path relative
    // to it. A file on another drive keeps its full path.
    private static (string? Folder, List<string> Files) EngineFiles(IReadOnlyList<QueueItem> items)
    {
        var folder = items
            .GroupBy(item => Path.GetDirectoryName(item.FullPath), StringComparer.OrdinalIgnoreCase)
            .MaxBy(group => group.Count())?.Key;
        if (!Directory.Exists(folder))
        {
            return (null, [.. items.Select(item => item.FullPath)]);
        }

        return (folder, [.. items.Select(item => Path.GetRelativePath(folder, item.FullPath))]);
    }

    /// <summary>This is the one owner of <see cref="IsRunning"/> and the current run.</summary>
    private async Task<EngineRun> RunEngineAsync(
        IReadOnlyList<string> arguments, IReadOnlyList<QueueItem> jobs,
        string? workingDirectory = null)
    {
        if (Engine is not { } engine)
        {
            throw new InvalidOperationException("No engine is configured.");
        }

        if (IsRunning)
        {
            throw new InvalidOperationException("A run is already in progress.");
        }

        var engineRun = new EngineRun(this, engine, jobs);
        run = engineRun;
        IsRunning = true;
        try
        {
            await engineRun.RunAsync(arguments, workingDirectory).ConfigureAwait(true);
        }
        finally
        {
            run = null;
            CanForceStop = false;
            IsStopping = false;
            IsRunning = false;
        }

        if (engineRun.OpensJobs)
        {
            FlashWindow?.Invoke();
        }

        return engineRun;
    }

    public void AppendLog(string text, bool warning = false) => AppendLog(new LogLine(text, warning));

    public void AppendLog(LogLine line)
    {
        Log.Add(line);
        if (Log.Count > LogCapacity)
        {
            Log.RemoveAt(0);
        }
    }

    [RelayCommand]
    private void ClearLog() => Log.Clear();

    partial void OnEngineChanged(string? value) => RefreshCommands();

    partial void OnIsRunningChanged(bool value)
    {
        RefreshCommands();
        RefreshTaskbar();
    }

    partial void OnIsScanningChanged(bool value) => RefreshCommands();

    partial void OnIsStoppingChanged(bool value) => RefreshCommands();

    private void OnRowChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(QueueItem.Progress) or nameof(QueueItem.Status))
        {
            RefreshTaskbar();
        }

        // RefreshQueue skips these because they change on every progress and stage event, and
        // nothing it updates reads them.
        if (e.PropertyName is not (nameof(QueueItem.Progress) or nameof(QueueItem.Detail)
            or nameof(QueueItem.StatusLabel)))
        {
            RefreshQueue();
        }
    }

    private void RefreshQueue()
    {
        OnPropertyChanged(nameof(CheckState));
        OnPropertyChanged(nameof(StartLabel));
        RefreshCommands();
    }

    private void RefreshTaskbar()
    {
        OnPropertyChanged(nameof(TaskbarState));
        OnPropertyChanged(nameof(TaskbarProgress));
    }

    private void RefreshCommands()
    {
        OpenFolderCommand.NotifyCanExecuteChanged();
        LoadFromGameCommand.NotifyCanExecuteChanged();
        BrowseFilesCommand.NotifyCanExecuteChanged();
        RemoveCheckedCommand.NotifyCanExecuteChanged();
        StartCommand.NotifyCanExecuteChanged();
        RetryFailedCommand.NotifyCanExecuteChanged();
        SetKeyCommand.NotifyCanExecuteChanged();
        CopyVideoKeyCommand.NotifyCanExecuteChanged();
        RecoverKeysCommand.NotifyCanExecuteChanged();
        CancelCommand.NotifyCanExecuteChanged();
        SkipCommand.NotifyCanExecuteChanged();
        CheckForUpdatesCommand.NotifyCanExecuteChanged();
        CaptureKeysCommand.NotifyCanExecuteChanged();
    }
}

public sealed record Message(
    string Title, string Text, string? Primary = null, string? Secondary = null,
    string? Detail = null, string? Notes = null, string? NotesUrl = null,
    (string Current, string Latest)? Versions = null, Action? HideFromNowOn = null);
