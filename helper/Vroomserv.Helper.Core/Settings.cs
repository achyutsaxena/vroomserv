using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Vroomserv.Helper.Core;

/// <summary>What the helper remembers between starts, in settings.json.</summary>
[SupportedOSPlatform("windows")]
public sealed class Settings
{
    private string _file = "";

    public string? ServerUrl { get; set; }
    public string? AcFolder { get; set; }
    /// <summary>The pairing token, encrypted for the current Windows user.</summary>
    public string? ProtectedToken { get; set; }
    public bool TrayHintShown { get; set; }
    /// <summary>The server on this PC was started here, so it is started again with the app.</summary>
    public bool RunServer { get; set; }

    public static string DefaultFolder =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "VroomHelper");

    public static Settings Load(string dataFolder)
    {
        var file = Path.Combine(dataFolder, "settings.json");
        Settings? settings = null;
        try
        {
            if (File.Exists(file)) settings = JsonSerializer.Deserialize<Settings>(File.ReadAllText(file));
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { }
        settings ??= new Settings();
        settings._file = file;
        return settings;
    }

    public void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
        File.WriteAllText(_file, JsonSerializer.Serialize(this));
    }

    public string? GetToken()
    {
        if (ProtectedToken is null) return null;
        try
        {
            var bytes = ProtectedData.Unprotect(Convert.FromBase64String(ProtectedToken), null, DataProtectionScope.CurrentUser);
            return Encoding.UTF8.GetString(bytes);
        }
        catch (Exception e) when (e is CryptographicException or FormatException)
        {
            return null; // copied from another user or PC: pair again
        }
    }

    public void SetToken(string? token) => ProtectedToken = token is null
        ? null
        : Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(token), null, DataProtectionScope.CurrentUser));
}
