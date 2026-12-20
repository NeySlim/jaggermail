using System.Text;
using System.Text.RegularExpressions;

namespace Wino.Mail.Translation.Text;

internal enum MarkerKind { Open, Close, Atom, Literal }

/// <summary>
/// A protected piece of text kept out of translation and put back at <see cref="Position"/> of the clean text.
/// A <see cref="MarkerKind.Literal"/> is source text kept out of the model (an emoji, a link); literals and atoms keep
/// the spacing they had in the source.
/// </summary>
internal readonly record struct Marker(int Position, string Value, MarkerKind Kind, bool SpaceBefore = false, bool SpaceAfter = false);

/// <summary>
/// Text without its protected markers (⟦i1⟧…⟦/i1⟧ inline pairs and ⟦p1⟧ atoms, as MailContentProjector writes them),
/// with each marker's position in the clean text.
/// </summary>
internal sealed partial class MarkedText
{
    public string Clean { get; }

    public IReadOnlyList<Marker> Markers { get; }

    private MarkedText(string clean, IReadOnlyList<Marker> markers)
    {
        Clean = clean;
        Markers = markers;
    }

    public static MarkedText Parse(string text)
    {
        var clean = new StringBuilder(text.Length);
        var markers = new List<Marker>();
        var last = 0;
        foreach (Match match in MarkerPattern().Matches(text))
        {
            clean.Append(text, last, match.Index - last);
            var kind = match.Groups["close"].Success ? MarkerKind.Close : match.Groups["kind"].Value == "i" ? MarkerKind.Open : MarkerKind.Atom;
            last = match.Index + match.Length;
            var next = last < text.Length ? text[last] : '\n';
            var spaceBefore = clean.Length > 0 && char.IsWhiteSpace(clean[^1]);
            markers.Add(new Marker(clean.Length, match.Value, kind, spaceBefore, char.IsWhiteSpace(next)));

            // An inline image glued between two words of one sentence ("Texte⟦p1⟧collé") must not join them for the model.
            if (kind == MarkerKind.Atom && clean.Length > 0 && char.IsLetterOrDigit(clean[^1]) && char.IsLower(next))
                clean.Append(' ');
        }

        clean.Append(text, last, text.Length - last);
        return new MarkedText(clean.ToString(), markers);
    }

    /// <summary>
    /// Whether the atom at <paramref name="index"/> separates sentences (a line break before a capital, at a line
    /// edge, or after a sentence end) rather than sitting inside one (an inline image).
    /// </summary>
    public bool IsBreak(int index)
    {
        var marker = Markers[index];
        if (marker.Kind != MarkerKind.Atom)
            return false;
        var before = Clean.AsSpan(0, marker.Position).TrimEnd();
        var after = Clean.AsSpan(marker.Position).TrimStart();
        if (before.IsEmpty || after.IsEmpty)
            return true;
        if (char.IsUpper(after[0]) || char.IsDigit(after[0]) || !char.IsLetterOrDigit(after[0]))
            return true;
        return before[^1] is '.' or '!' or '?' or ':' or ',' or ';' or '…';
    }

    [GeneratedRegex("⟦(?<close>/)?(?<kind>[a-z]+)\\d+⟧", RegexOptions.CultureInvariant)]
    private static partial Regex MarkerPattern();
}
