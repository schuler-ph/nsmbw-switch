using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace NsmbwBuilder;

/// <summary>
/// The GUI's texts in ten languages. Docker's and the build's own output (the log) stay English.
/// A key missing in a language falls back to English. Translations improve by pull request.
/// </summary>
public static partial class L
{
    public sealed record Language(string Code, string Name);

    /// <summary>The languages, by their own names, in the order of the picker.</summary>
    public static readonly Language[] Languages =
    [
        new("en", "English"),
        new("de", "Deutsch"),
        new("es", "Español"),
        new("fr", "Français"),
        new("it", "Italiano"),
        new("pt-BR", "Português (Brasil)"),
        new("ru", "Русский"),
        new("ja", "日本語"),
        new("ko", "한국어"),
        new("zh", "简体中文"),
    ];

    public static string Current { get; private set; } = "en";

    public static event Action? Changed;

    /// <summary>The user picked a language: use it and remember it.</summary>
    public static void Set(string code)
    {
        Use(code);
        Save();
    }

    /// <summary>Use a language for this run only (--lang), without changing the saved choice.</summary>
    public static void Use(string code)
    {
        Current = Languages.Any(l => l.Code == code) ? code : "en";
        Changed?.Invoke();
    }

    public static string T(string key, params object[] args)
    {
        var text = Wizard.TryGetValue(Current, out var w) && w.TryGetValue(key, out var wt) ? wt
            : Texts.TryGetValue(Current, out var lang) && lang.TryGetValue(key, out var t) ? t
            : Wizard["en"].TryGetValue(key, out var wen) ? wen
            : Texts["en"].TryGetValue(key, out var en) ? en : key;
        return args.Length == 0 ? text : string.Format(text, args);
    }

    /// <summary>The saved choice, else the system's language, else English.</summary>
    public static void Init()
    {
        var saved = Load();
        Current = saved ?? Match(SystemLanguage()) ?? "en";
    }

    private static string? Match(string? tag)
    {
        if (string.IsNullOrWhiteSpace(tag)) return null;
        tag = tag.Replace('_', '-').Split('.', '@')[0].ToLowerInvariant();
        if (tag.StartsWith("pt")) return "pt-BR";
        if (tag.StartsWith("zh")) return "zh";
        var two = tag.Split('-')[0];
        return Languages.FirstOrDefault(l => l.Code == two)?.Code;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetUserDefaultLocaleName(StringBuilder name, int size);

    private static string? SystemLanguage()
    {
        try
        {
            if (OperatingSystem.IsWindows())
            {
                var sb = new StringBuilder(85);
                return GetUserDefaultLocaleName(sb, sb.Capacity) > 0 ? sb.ToString() : null;
            }
            foreach (var v in new[] { "LC_ALL", "LC_MESSAGES", "LANG" })
            {
                var value = Environment.GetEnvironmentVariable(v);
                if (!string.IsNullOrEmpty(value) && value != "C" && value != "POSIX") return value;
            }
            if (OperatingSystem.IsMacOS())
            {
                var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("defaults", "read -g AppleLocale")
                    { RedirectStandardOutput = true, UseShellExecute = false });
                var output = p?.StandardOutput.ReadToEnd().Trim();
                p?.WaitForExit(3000);
                return output;
            }
        }
        catch (Exception)
        {
        }
        return null;
    }

    private static string SettingsFile => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "NsmbwSwitchBuilder", "settings.json");

    private static string? Load()
    {
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(SettingsFile));
            var code = doc.RootElement.GetProperty("language").GetString();
            return Languages.Any(l => l.Code == code) ? code : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(SettingsFile)!);
            File.WriteAllText(SettingsFile, JsonSerializer.Serialize(new Dictionary<string, string> { ["language"] = Current }));
        }
        catch (Exception)
        {
        }
    }

    // ------------------------------------------------------------------ texts

    private static readonly Dictionary<string, Dictionary<string, string>> Texts = new() { ["en"] = new() };

    /// <summary>A build step's name from the image ("translate newer") in the current language.</summary>
    public static string Step(string step)
    {
        foreach (var known in new[] { "check game", "unpack game", "newer game", "switch deps", "copy to output" })
        {
            if (step == known) return T("s_" + known);
        }
        foreach (var known in new[] { "translate", "switch build" })
        {
            if (step.StartsWith(known + " "))
            {
                var variant = step[(known.Length + 1)..] switch { "nsmbw" => "NSMBW", "newer" => "Newer", var v => v };
                return $"{T("s_" + known)} ({variant})";
            }
        }
        return step;
    }

    /// <summary>For tests: every language has every English key.</summary>
    public static IEnumerable<string> MissingKeys() =>
        (from lang in Texts from key in Texts["en"].Keys where !lang.Value.ContainsKey(key) select $"{lang.Key}: {key}")
        .Concat(from code in Languages.Select(l => l.Code)
                from key in Wizard["en"].Keys
                where !Wizard.TryGetValue(code, out var w) || !w.ContainsKey(key)
                select $"{code}: {key} (wizard)");
}
