using System.IO.Compression;
using System.Text.RegularExpressions;

namespace DungeonWorld.Core.Text;

/// <summary>
/// Wave 1 of the OCR readability repair: joins words the printer hyphenated at a line
/// end, which the scan preserved as a fragment followed by hyphen-space
/// (<c>moun- tain</c>). A join happens only when the left fragment is not a word of
/// its own and the concatenation is a dictionary word, so printed compounds
/// (<c>half- way</c>, <c>row- ing</c>) and genuinely hyphen-spelled words keep their
/// hyphen, and an exit number can never move: the pattern only ever merges two
/// letter-runs around a hyphen-space, and exits are digits.
///
/// <para>The dictionary is the same word list the audit uses
/// (<c>tools/data/english_words.txt</c>, 95,641 words from wordfreq's <c>en</c> list at
/// frequency ≥ 1e-7), embedded gzipped so the cleaner runs self-contained. Baseline
/// measurement: 544 joins across the catalogue, all verified to be printer
/// hyphenation.</para>
/// </summary>
public static class OcrHyphenJoin
{
    // Left fragment may start with a capital ("Skele- tons" -> "Skeletons"); the
    // continuation after the break is always lowercase in this scan family.
    private static readonly Regex HyphenBreakRe = new(
        @"\b([A-Za-z]{2,})-\s+([a-z]{2,})\b", RegexOptions.Compiled);

    private static HashSet<string>? _words;

    /// <summary>Joins printer hyphenation damage; safe to run twice.</summary>
    public static string Repair(string? text)
    {
        if (string.IsNullOrEmpty(text)) return text ?? string.Empty;
        return HyphenBreakRe.Replace(text, Join);
    }

    /// <summary>
    /// The shared English word list (embedded gzipped resource, see the csproj note).
    /// Public so <see cref="OcrMisreadRepair"/> judges tokens against the same
    /// dictionary the audit uses, and both waves stay in step.
    /// </summary>
    public static HashSet<string> LoadWordList() => _words ??= LoadWords();

    private static string Join(Match match)
    {
        var left = match.Groups[1].Value;
        var right = match.Groups[2].Value;

        // A fragment that is itself a word is a printed compound break: leave it.
        if (LoadWordList().Contains(left.ToLowerInvariant())) return match.Value;

        return LoadWordList().Contains((left + right).ToLowerInvariant()) ? left + right : match.Value;
    }

    private static HashSet<string> LoadWords()
    {
        using var stream = typeof(OcrHyphenJoin).Assembly
            .GetManifestResourceStream("DungeonWorld.Core.Text.english_words.txt.gz")
            ?? throw new InvalidOperationException("Missing embedded word list resource.");
        using var gzip = new GZipStream(stream, CompressionMode.Decompress);
        using var reader = new StreamReader(gzip);

        var words = new HashSet<string>(StringComparer.Ordinal);
        string? line;
        while ((line = reader.ReadLine()) is not null)
        {
            line = line.Trim().ToLowerInvariant();
            if (line.Length > 0 && line[0] != '#') words.Add(line);
        }
        return words;
    }
}
