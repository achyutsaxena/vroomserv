using System.Runtime.Versioning;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace Vroomserv.Helper.Core;

public static class AcFolder
{
    public static bool IsValid(string? path) =>
        !string.IsNullOrEmpty(path) && Directory.Exists(Path.Combine(path, "content", "cars"))
        && Directory.Exists(Path.Combine(path, "content", "tracks"));

    /// <summary>Looks through Steam's libraries for Assetto Corsa (app 244210). Read only.</summary>
    [SupportedOSPlatform("windows")]
    public static string? FindThroughSteam()
    {
        if (Registry.GetValue(@"HKEY_CURRENT_USER\Software\Valve\Steam", "SteamPath", null) is not string steam) return null;

        var libraries = new List<string> { steam };
        var vdf = Path.Combine(steam, "steamapps", "libraryfolders.vdf");
        if (File.Exists(vdf))
            libraries.AddRange(Regex.Matches(File.ReadAllText(vdf), "\"path\"\\s+\"([^\"]+)\"")
                .Select(m => m.Groups[1].Value.Replace(@"\\", @"\")));

        // The library that has the app's manifest first, then any that has the folder.
        return libraries
            .OrderByDescending(l => File.Exists(Path.Combine(l, "steamapps", "appmanifest_244210.acf")))
            .Select(l => Path.GetFullPath(Path.Combine(l, "steamapps", "common", "assettocorsa")))
            .FirstOrDefault(IsValid);
    }
}
