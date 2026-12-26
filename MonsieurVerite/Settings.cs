using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using MonsieurVerite.ViewModels;

namespace MonsieurVerite;

public sealed class Settings : IJsonOnDeserializing
{
    private static readonly JsonSerializerOptions SerializerOptions = new() { WriteIndented = true };

    public static string DefaultEnginePath { get; } =
        Path.Combine(AppContext.BaseDirectory, "charlotte-cli.exe");

    private static string FilePath => Path.Combine(AppContext.BaseDirectory, "settings.json");

    public IReadOnlyList<string> SourceDirectories { get; set; } = [];

    /// <summary>The one folder in a file saved before several could be opened. Never written.</summary>
    public string? SourceDirectory
    {
        set => SourceDirectories = string.IsNullOrEmpty(value) ? [] : [value];
    }

    public string? OutputDirectory { get; set; }

    /// <summary>Null means the default, charlotte-cli.exe beside charlotte-gui.exe.</summary>
    public string? EnginePath
    {
        get;
        set
        {
            var isDefault = string.IsNullOrWhiteSpace(value)
                            || string.Equals(value, DefaultEnginePath, StringComparison.OrdinalIgnoreCase);
            field = isDefault ? null : value;
        }
    }

    public bool CheckForUpdatesOnStartup { get; set; } = true;

    public bool WarnAboutMissingFonts { get; set; } = true;

    /// <summary>The capture dialog hides the keys keys.json already has.</summary>
    public bool CaptureNewKeysOnly { get; set; } = true;

    public string Language
    {
        get;
        set => field = Strings.Languages.Contains(value) ? value : Strings.SourceLanguage;
    } = Strings.SourceLanguage;

    public RunOptions Options { get; set; } = new();

    /// <summary>The defaults the saved encode options were chosen under.</summary>
    public string? EncodeDefaults { get; set; } = RunOptions.EncodeDefaults;

    // The initializer above would otherwise give a file saved without a fingerprint the current one.
    void IJsonOnDeserializing.OnDeserializing() => EncodeDefaults = null;

    [JsonIgnore] public string EffectiveEnginePath => EnginePath ?? DefaultEnginePath;

    /// <summary>Where keys.json is, and where a relative output folder belongs.</summary>
    [JsonIgnore]
    public string EngineFolder => Path.GetDirectoryName(EffectiveEnginePath) ?? AppContext.BaseDirectory;

    [JsonIgnore] public string RecoveredKeysPath => Path.Combine(EngineFolder, "recovered_keys.json");

    // The message is built only when asked for, because the file is read before the language is
    // chosen.
    private (string Path, string Reason)? loadFailure;

    /// <summary>Why the file on disk was not used, when it was there but unreadable.</summary>
    [JsonIgnore]
    public string? LoadError =>
        loadFailure is { } failure
            ? Strings.SETTINGS_UNREADABLE_LOG(failure.Path, failure.Reason)
            : null;

    public string? ResolveEngine() => File.Exists(EffectiveEnginePath) ? EffectiveEnginePath : null;

    public static Settings Load() => Load(FilePath);

    public static Settings Load(string path)
    {
        if (!File.Exists(path))
        {
            return new Settings();
        }

        try
        {
            var text = File.ReadAllText(path);
            var settings = JsonSerializer.Deserialize<Settings>(text, SerializerOptions) ?? new Settings();
            settings.DropOldEncodeOptions();
            return settings;
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
        {
            return new Settings { loadFailure = (path, e.Message) };
        }
    }

    private void DropOldEncodeOptions()
    {
        if (EncodeDefaults == RunOptions.EncodeDefaults)
        {
            return;
        }

        Options.Crf = null;
        Options.Preset = null;
        Options.X265Params = null;
        EncodeDefaults = RunOptions.EncodeDefaults;
    }

    public void Save() => Save(FilePath);

    public void Save(string path) =>
        AtomicFile.WriteAllText(path, JsonSerializer.Serialize(this, SerializerOptions));
}
