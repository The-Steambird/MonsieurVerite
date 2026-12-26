using System.IO;
using Microsoft.Win32;

namespace MonsieurVerite;

public static class GameInstall
{
    /// <summary>Where a default install keeps its fonts, for a message that has no install to name.</summary>
    public const string UsualFontFolder =
        @"Genshin Impact\Genshin Impact game\GenshinImpact_Data\StreamingAssets\MiHoYoSDKRes\HttpServerResources\font";

    public static string? CutsceneFolder() =>
        StreamingAssetsFolder(Path.Combine("VideoAssets", "StandaloneWindows64"));

    public static string? FontFolder() =>
        StreamingAssetsFolder(Path.Combine("MiHoYoSDKRes", "HttpServerResources", "font"));

    private static string? StreamingAssetsFolder(string name)
    {
        if (Registry.GetValue(@"HKEY_CURRENT_USER\Software\Cognosphere\HYP\1_0\hk4e_global",
                "GameInstallPath", null) is not string { Length: > 0 } game)
        {
            return null;
        }

        var folder = Path.GetFullPath(Path.Combine(game, "GenshinImpact_Data", "StreamingAssets", name));
        return Directory.Exists(folder) ? folder : null;
    }
}
