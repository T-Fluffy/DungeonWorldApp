using System.IO.Compression;
using System.Text.RegularExpressions;

namespace DungeonWorld.Core.Text;

/// <summary>
/// Wave 3 of the OCR readability repair (the curated wave): the residue the automatic
/// rules deliberately refuse — capitalised misreads (<c>Lhe</c> for <c>The</c>),
/// stat-block garbles (<c>SEILL</c> for <c>SKILL</c>), space- or hyphen-split stat
/// labels (<c>STAMIN A</c>, <c>sTAMI- NA</c>), lowercase misreads that are ambiguous
/// for the frequency rule but clear in context (<c>wilh</c> for <c>with</c>), and
/// OCR wobble-variants of names (<c>Yartromo</c> for <c>Yaztromo</c>).
///
/// <para>Every row of the table was admitted only after its catalogue contexts were
/// reviewed (see <c>tools/data/curated_replacements.txt</c>, which is embedded here
/// gzipped and applied verbatim). Sources are matched case-sensitively with word
/// boundaries, longest first so phrase rows win over shorter ones; replacements are
/// literal strings. Exits are digits and appear in none of the rows, so they cannot
/// move.</para>
/// </summary>
public static class OcrCuratedRepair
{
    private static List<(Regex Pattern, string Replacement)>? _rows;

    /// <summary>Applies the curated table; safe to run twice.</summary>
    public static string Repair(string? text)
    {
        if (string.IsNullOrEmpty(text)) return text ?? string.Empty;

        foreach (var (pattern, replacement) in Rows)
        {
            text = pattern.Replace(text, replacement);
        }

        return text;
    }

    private static List<(Regex Pattern, string Replacement)> Rows => _rows ??= LoadRows();

    private static List<(Regex, string)> LoadRows()
    {
        using var stream = typeof(OcrCuratedRepair).Assembly
            .GetManifestResourceStream("DungeonWorld.Core.Text.curated_replacements.txt.gz")
            ?? throw new InvalidOperationException("Missing embedded curated replacements resource.");
        using var gzip = new GZipStream(stream, CompressionMode.Decompress);
        using var reader = new StreamReader(gzip);

        var parsed = new List<(string Source, string Replacement)>();
        while (reader.ReadLine() is { } line)
        {
            line = line.Trim();
            if (line.Length == 0 || line[0] == '#') continue;
            int split = line.IndexOf('\t');
            if (split <= 0) continue;
            parsed.Add((line[..split].Trim(), line[(split + 1)..].Trim()));
        }

        // Longest source first: the phrase rows ("STAMIN A") must run before any row
        // whose source is a prefix of them.
        return parsed
            .OrderByDescending(row => row.Source.Length)
            .Select(row => ((Regex Pattern, string Replacement))(
                new Regex($@"\b{Regex.Escape(row.Source)}\b", RegexOptions.Compiled),
                row.Replacement))
            .ToList();
    }
}
