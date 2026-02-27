using System.Globalization;
using System.Reflection;
using System.Text.Json;

namespace NETBrain.Interactive.Localization;

/// <summary>
/// Static localization accessor. Loads JSON string resources.
/// Tries embedded resources first, falls back to files on disk next to the assembly.
/// Priority: explicit override > NETBRAIN_LANG env var > system culture > "en".
/// </summary>
public static class Lang
{
    private static Dictionary<string, string> _strings = new();
    private static string _currentLang = "en";

    public static string CurrentLanguage => _currentLang;

    public static void Initialize(string? langOverride = null)
    {
        _currentLang = langOverride
            ?? Environment.GetEnvironmentVariable("NETBRAIN_LANG")
            ?? MapCulture(CultureInfo.CurrentUICulture.TwoLetterISOLanguageName);

        if (!LoadLanguage(_currentLang))
            LoadLanguage("en"); // fallback
    }

    public static string Get(string key) =>
        _strings.GetValueOrDefault(key, key);

    public static string Get(string key, params object[] args)
    {
        try
        {
            return string.Format(Get(key), args);
        }
        catch (FormatException)
        {
            return $"{Get(key)} {string.Join(" ", args)}";
        }
    }

    private static bool LoadLanguage(string lang)
    {
        // Try 1: Embedded resource
        var assembly = Assembly.GetExecutingAssembly();
        var resourceName = $"NETBrain.Interactive.Localization.strings.{lang}.json";

        using var stream = assembly.GetManifestResourceStream(resourceName);
        if (stream != null)
        {
            using var reader = new StreamReader(stream);
            var json = reader.ReadToEnd();
            var dict = JsonSerializer.Deserialize<Dictionary<string, string>>(json);
            if (dict != null)
            {
                _strings = dict;
                _currentLang = lang;
                return true;
            }
        }

        // Try 2: File next to executable (AppContext.BaseDirectory works in single-file publish,
        // unlike Assembly.Location which returns "" for bundled assemblies)
        var baseDir = AppContext.BaseDirectory;
        var assemblyDir = Path.GetDirectoryName(assembly.Location) ?? "";
        var filePaths = new[]
        {
            Path.Combine(baseDir, "Localization", $"strings.{lang}.json"),
            Path.Combine(baseDir, $"strings.{lang}.json"),
            Path.Combine(assemblyDir, "Localization", $"strings.{lang}.json"),
            Path.Combine(assemblyDir, $"strings.{lang}.json"),
        };

        foreach (var filePath in filePaths)
        {
            if (File.Exists(filePath))
            {
                try
                {
                    var json = File.ReadAllText(filePath);
                    var dict = JsonSerializer.Deserialize<Dictionary<string, string>>(json);
                    if (dict != null)
                    {
                        _strings = dict;
                        _currentLang = lang;
                        return true;
                    }
                }
                catch { }
            }
        }

        return false;
    }

    private static string MapCulture(string twoLetter) => twoLetter switch
    {
        "es" => "es",
        "pt" => "pt",
        "en" => "en",
        _ => "en"
    };
}
