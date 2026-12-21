using System.Reflection;
using System.Text.Json;

namespace Wino.Presentation.Linux;

/// <summary>
/// The accent colour of every glyph and the icon palettes, read from the embedded <c>icons/manifest.json</c>: the file the
/// colour fonts are built from, so a tile always has the colour its glyph has in the colourful style.
/// </summary>
internal static class WinoIconAccents
{
    public const string Neutral = "gray";
    private const string Resource = "Wino.Presentation.Linux.Icons.manifest.json";

    private static readonly Lazy<Manifest> Loaded = new(Load);

    /// <summary>The palette keys with the <c>#RRGGBB</c> a tile is filled with: between the light and the dark palette colour.</summary>
    public static IReadOnlyDictionary<string, string> TileColors => Loaded.Value.TileColors;

    public static string KeyFor(string glyph)
        => Loaded.Value.Keys.TryGetValue(glyph, out var key) && Loaded.Value.TileColors.ContainsKey(key) ? key : Neutral;

    private static Manifest Load()
    {
        var keys = new Dictionary<string, string>(StringComparer.Ordinal);
        var colors = new Dictionary<string, string>(StringComparer.Ordinal);
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(Resource);
        if (stream is null) return new Manifest(keys, colors);
        using var document = JsonDocument.Parse(stream);
        var root = document.RootElement;

        if (root.TryGetProperty("palettes", out var palettes) && palettes.TryGetProperty("light", out var light) && palettes.TryGetProperty("dark", out var dark))
        {
            foreach (var entry in light.EnumerateObject())
            {
                if (dark.TryGetProperty(entry.Name, out var other) && Between(entry.Value.GetString(), other.GetString()) is { } color) colors[entry.Name] = color;
            }
        }
        if (root.TryGetProperty("icons", out var icons))
        {
            foreach (var icon in icons.EnumerateArray())
            {
                if (!icon.TryGetProperty("accent", out var accent) || !accent.TryGetProperty("color", out var key)) continue;
                if (!icon.TryGetProperty("codepoint", out var codepoint)) continue;
                if (!int.TryParse(codepoint.GetString(), System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out var value)) continue;
                if (key.GetString() is { } name) keys[char.ConvertFromUtf32(value)] = name;
            }
        }
        return new Manifest(keys, colors);
    }

    private static string? Between(string? first, string? second)
    {
        if (first is not { Length: >= 7 } || second is not { Length: >= 7 } || first[0] != '#' || second[0] != '#') return null;
        Span<char> result = stackalloc char[7];
        result[0] = '#';
        for (var index = 1; index < 7; index += 2)
        {
            if (!int.TryParse(first.AsSpan(index, 2), System.Globalization.NumberStyles.HexNumber, null, out var a)) return null;
            if (!int.TryParse(second.AsSpan(index, 2), System.Globalization.NumberStyles.HexNumber, null, out var b)) return null;
            ((a + b) / 2).TryFormat(result[index..], out _, "x2");
        }
        return result.ToString();
    }

    private sealed record Manifest(Dictionary<string, string> Keys, Dictionary<string, string> TileColors);
}
