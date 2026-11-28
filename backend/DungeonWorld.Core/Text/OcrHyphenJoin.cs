using System.IO.Compression;
using System.Text.RegularExpressions;

namespace DungeonWorld.Core.Text;

/// <summary>
/// Wave 1 of the OCR readability repair: joins words the printer hyphenated at a line
/// end, which the scan preserved as a fragment followed by hyphen-space
/// (<c>moun- tain</c>). A join happens when the concatenation is a dictionary word and
/// the break is printer damage rather than a printed compound:
/// <list type="bullet">
/// <item>the right side is not a word of its own (<c>tion</c>, <c>gineering</c>) — the
/// decisive signal, since a genuine compound's halves are both words;</item>
/// <item>or the left side is not a word either (<c>moun</c>, <c>con</c> as a fragment of
/// <c>continue</c>), which covers syllable breaks of stems that happen to be
/// words (<c>row- ing</c> is printer damage of <c>rowing</c>, not a compound).</item>
/// </list>
/// Printed compounds keep their hyphen (<c>half- way</c>, <c>Ape-Dog</c>, unbroken
/// hyphens are never matched), and an exit number can never move: the pattern only
/// ever merges two letter-runs around a hyphen-space, and exits are digits.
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

    // Words that are never legitimately hyphenated in English prose. When a
    // hyphen-space split concatenates to one of these, it is printer damage even
    // though both halves are dictionary words - the compound guard must yield.
    // Measured on the catalogue: 109 joins, all verified ('some- thing' 31x,
    // 'can- not' 8x, 'no- thing', 'under- neath', 'How- ever', ...). Deliberately
    // short: 'half- way' style real compounds are absent on purpose.
    private static readonly HashSet<string> AlwaysJoinWords = new(StringComparer.Ordinal)
    {
        "somewhat", "something", "somebody", "somewhere", "somehow",
        "anything", "anybody", "anywhere", "anymore",
        "everything", "everybody", "everywhere",
        "nothing", "nobody", "nowhere",
        "cannot", "himself", "herself", "itself", "themself",
        "whenever", "whatever", "whoever", "however",
        "another", "already", "altogether", "always",
        "inside", "outside", "alongside", "underneath",
    };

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
        var words = LoadWordList();

        var joined = (left + right).ToLowerInvariant();
        if (!words.Contains(joined)) return match.Value;

        // Some words are simply never hyphenated: a split that rejoins into one of
        // them is printer damage, whatever the halves look like.
        if (AlwaysJoinWords.Contains(joined)) return left + right;

        // A genuine compound's halves are both words ("half- way", "pass- age"):
        // the right side being a word means the printed break is real.
        var rightIsWord = words.Contains(right.ToLowerInvariant());
        if (rightIsWord && words.Contains(left.ToLowerInvariant())) return match.Value;

        return left + right;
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
