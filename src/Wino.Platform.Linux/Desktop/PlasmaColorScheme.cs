using System.Globalization;

namespace Wino.Platform.Linux.Desktop;

/// <summary>
/// The colours of the active Plasma colour scheme, read from <c>kdeglobals</c>: the <c>[Colors:&lt;set&gt;]</c> groups,
/// with the scheme file named by <c>ColorScheme</c> as the source when <c>kdeglobals</c> holds no colours, and the
/// accent the user picked (<c>AccentColor</c>) when there is one. Keys are <c>Set/Role</c>, such as
/// <c>Window/BackgroundNormal</c>, and <c>Set.Inactive/Role</c> for the inactive variant; values are <c>#rrggbb</c>.
/// </summary>
public sealed record PlasmaColorScheme(string Name, string? Accent, IReadOnlyDictionary<string, string> Colors)
{
    private const string ColorsPrefix = "Colors:";
    private const string BackgroundKey = "Window/BackgroundNormal";
    private const string ForegroundKey = "Window/ForegroundNormal";

    public string? Color(string set, string role) => Colors.TryGetValue(set + "/" + role, out var value) ? value : null;

    public bool IsDark => Colors.TryGetValue(BackgroundKey, out var background) && Luminance(background) < 0.5;

    /// <summary>Plasma's <c>kdeglobals</c> of this user.</summary>
    public static string DefaultPath()
    {
        var config = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME");
        if (string.IsNullOrEmpty(config) || !Path.IsPathRooted(config))
            config = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config");
        return Path.Combine(config, "kdeglobals");
    }

    /// <summary>The scheme behind <paramref name="kdeGlobalsPath"/>, or null when it is unreadable or lacks a window background and foreground.</summary>
    public static PlasmaColorScheme? TryLoad(string kdeGlobalsPath)
    {
        try
        {
            if (!File.Exists(kdeGlobalsPath)) return null;
            var groups = ParseGroups(File.ReadAllText(kdeGlobalsPath));
            groups.TryGetValue("General", out var general);
            string? name = null;
            general?.TryGetValue("ColorScheme", out name);
            var colors = ReadColors(groups);
            if (!colors.ContainsKey(BackgroundKey) && name is { Length: > 0 } && FindSchemeFile(name) is { } schemeFile)
                colors = ReadColors(ParseGroups(File.ReadAllText(schemeFile)));
            if (!colors.ContainsKey(BackgroundKey) || !colors.ContainsKey(ForegroundKey)) return null;
            string? accent = null;
            if (general is not null && general.TryGetValue("AccentColor", out var picked)) accent = ParseColor(picked);
            return new PlasmaColorScheme(string.IsNullOrEmpty(name) ? "Plasma" : name, accent, colors);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>The groups of a KConfig file by name; a nested group <c>[A][B]</c> is named <c>A.B</c>.</summary>
    public static Dictionary<string, Dictionary<string, string>> ParseGroups(string text)
    {
        var groups = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
        Dictionary<string, string>? current = null;
        foreach (var rawLine in text.Split('\n'))
        {
            var line = rawLine.Trim();
            if (line.Length == 0 || line[0] == '#') continue;
            if (line[0] == '[' && line[^1] == ']')
            {
                var name = line[1..^1].Replace("][", ".", StringComparison.Ordinal);
                if (!groups.TryGetValue(name, out current)) groups[name] = current = new Dictionary<string, string>(StringComparer.Ordinal);
                continue;
            }
            var separator = line.IndexOf('=');
            if (current is null || separator <= 0) continue;
            // A key may end in a locale or an immutability marker such as [$i].
            var key = line[..separator].Trim();
            var marker = key.IndexOf('[');
            if (marker > 0) key = key[..marker];
            current[key] = line[(separator + 1)..].Trim();
        }
        return groups;
    }

    private static Dictionary<string, string> ReadColors(Dictionary<string, Dictionary<string, string>> groups)
    {
        var colors = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (group, entries) in groups)
        {
            if (!group.StartsWith(ColorsPrefix, StringComparison.Ordinal)) continue;
            var set = group[ColorsPrefix.Length..];
            foreach (var (role, value) in entries)
            {
                if (ParseColor(value) is { } color) colors[set + "/" + role] = color;
            }
        }
        return colors;
    }

    /// <summary><c>r,g,b</c> (an alpha value is dropped) or <c>#rrggbb</c>, as <c>#rrggbb</c>.</summary>
    public static string? ParseColor(string value)
    {
        value = value.Trim();
        if (value.Length == 7 && value[0] == '#' && value.AsSpan(1).IndexOfAnyExcept("0123456789abcdefABCDEF") < 0) return value.ToLowerInvariant();
        var parts = value.Split(',', StringSplitOptions.TrimEntries);
        if (parts.Length is not (3 or 4)) return null;
        Span<byte> channels = stackalloc byte[3];
        for (var index = 0; index < 3; index++)
        {
            if (!byte.TryParse(parts[index], NumberStyles.None, CultureInfo.InvariantCulture, out channels[index])) return null;
        }
        return $"#{channels[0]:x2}{channels[1]:x2}{channels[2]:x2}";
    }

    private static string? FindSchemeFile(string name)
    {
        if (name.IndexOfAny(['/', '\\']) >= 0) return null;
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var dataHome = Environment.GetEnvironmentVariable("XDG_DATA_HOME");
        if (string.IsNullOrEmpty(dataHome) || !Path.IsPathRooted(dataHome)) dataHome = Path.Combine(home, ".local", "share");
        var dataFolders = Environment.GetEnvironmentVariable("XDG_DATA_DIRS");
        if (string.IsNullOrEmpty(dataFolders)) dataFolders = "/usr/local/share:/usr/share";
        foreach (var folder in dataFolders.Split(':', StringSplitOptions.RemoveEmptyEntries).Prepend(dataHome))
        {
            var file = Path.Combine(folder, "color-schemes", name + ".colors");
            if (File.Exists(file)) return file;
        }
        return null;
    }

    private static double Luminance(string hex)
    {
        static double Channel(string hex, int start) => int.Parse(hex.AsSpan(start, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture) / 255.0;
        return 0.2126 * Channel(hex, 1) + 0.7152 * Channel(hex, 3) + 0.0722 * Channel(hex, 5);
    }

    public bool Equals(PlasmaColorScheme? other)
        => other is not null && Name == other.Name && Accent == other.Accent
            && Colors.Count == other.Colors.Count
            && Colors.All(pair => other.Colors.TryGetValue(pair.Key, out var value) && value == pair.Value);

    public override int GetHashCode() => HashCode.Combine(Name, Accent, Colors.Count);
}
