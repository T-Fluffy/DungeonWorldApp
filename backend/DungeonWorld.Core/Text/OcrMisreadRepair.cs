using System.IO.Compression;
using System.Text.RegularExpressions;

namespace DungeonWorld.Core.Text;

/// <summary>
/// Wave 2 of the OCR readability repair: fixes single-character misreads that turned a
/// common word into an unknown token (<c>vourself</c>, <c>retum</c>, <c>belore</c>,
/// <c>staminas</c>…). A repair fires only when all of the following hold, which keeps
/// the rule conservative enough to run over an entire catalogue unattended:
///
/// <list type="bullet">
/// <item>the token is lowercase, alphabetic, 3+ letters, and unknown to the dictionary
/// and the curated name list (capitalised damage such as a misread <c>Lhe</c> and
/// stat-block garbles like <c>STAMINAS</c> stay for per-book curation);</item>
/// <item>the candidate is one edit away by a length-preserving change — a single
/// letter substitution, an adjacent transposition, the scan family's <c>m</c>↔<c>rn</c>
/// tail confusion, or a final-character deletion when the dropped letter is not a
/// standalone word;</item>
/// <item>exactly one candidate is <i>strong</i>: at least 10 occurrences in the corpus
/// frequency map, at least 10× the damaged token's count, and either a genuinely common
/// word (100+) or 20× the token's count; a one-off unknown demands a 100+ candidate;</item>
/// <item>the token is not the tail of a hyphenated split (anything following
/// <c>xxx-</c> is a fragment of a longer word, never a word of its own to repair).</item>
/// </list>
///
/// <para>Exits cannot move: the pattern only ever replaces one lowercase letter-run
/// with another, and section references are digits. Measured on the catalogue: 2,525
/// repairs across 1,867 sections, every replacement logged and reviewed in
/// <c>tools/data/replacements_misread.csv</c>.</para>
/// </summary>
public static class OcrMisreadRepair
{
    // Lowercase letter-runs only: capitals, digits and apostrophe forms are invisible.
    private static readonly Regex TokenRe = new(@"\b[a-z]{3,}\b", RegexOptions.Compiled);

    // Attested below-floor English words the frequency rule would otherwise "repair"
    // into damage (e.g. 'gibes' -> 'gives'); measured with wordfreq before the wave.
    private static readonly HashSet<string> ProtectedRealWords = new(StringComparer.Ordinal)
    {
        "gibes", "thuds", "lurches", "lumbers", "kopecks", "poisoner", "gaoler",
        "hurtles", "scuttles", "thrashes", "croaks", "slithers", "clatters",
        "cowled", "scurries", "sheathe", "heaths", "muskets", "truncheon",
    };

    private static HashSet<string>? _words;
    private static HashSet<string>? _names;
    private static Dictionary<string, int>? _counts;

    /// <summary>Repairs single-character misreads; safe to run twice.</summary>
    public static string Repair(string? text)
    {
        if (string.IsNullOrEmpty(text)) return text ?? string.Empty;
        return TokenRe.Replace(text, match => RepairToken(text, match));
    }

    private static string RepairToken(string text, Match match)
    {
        var token = match.Value;
        if (token.Length < 3 || Words.Contains(token) || Names.Contains(token) ||
            ProtectedRealWords.Contains(token))
        {
            return token;
        }

        // Fragment-tail guard: a token preceded by a hyphen (skipping whitespace) is
        // the tail of a hyphenated split ("oppo- nent") and must keep its shape.
        for (int i = match.Index - 1; i >= 0; i--)
        {
            if (char.IsWhiteSpace(text[i])) continue;
            if (text[i] == '-') return token;
            break;
        }

        int tokenCount = Math.Max(1, Counts.GetValueOrDefault(token));
        string? best = null;
        foreach (var candidate in Candidates(token))
        {
            int count = Counts.GetValueOrDefault(candidate);
            bool strong = tokenCount == 1
                ? count >= 100
                : count >= 10 && count >= 10 * tokenCount &&
                  (count >= 100 || count >= 20 * tokenCount);
            if (!strong) continue;

            // More than one strong candidate means the misread is ambiguous: leave it.
            if (best is not null) return token;
            best = candidate;
        }

        return best ?? token;
    }

    private static IEnumerable<string> Candidates(string token)
    {
        for (int i = 0; i < token.Length; i++)
        {
            for (char c = 'a'; c <= 'z'; c++)
            {
                if (c == token[i]) continue;
                var candidate = string.Concat(token.AsSpan(0, i), c.ToString(), token.AsSpan(i + 1));
                if (Words.Contains(candidate)) yield return candidate;
            }
        }

        for (int i = 0; i < token.Length - 1; i++)
        {
            if (token[i] == token[i + 1]) continue;
            var candidate = string.Concat(
                token.AsSpan(0, i), token[i + 1].ToString(), token[i].ToString(), token.AsSpan(i + 2));
            if (Words.Contains(candidate)) yield return candidate;
        }

        if (token.EndsWith("m", StringComparison.Ordinal))
        {
            var candidate = token[..^1] + "rn";
            if (Words.Contains(candidate)) yield return candidate;
        }
        if (token.EndsWith("rn", StringComparison.Ordinal))
        {
            var candidate = token[..^2] + "m";
            if (Words.Contains(candidate)) yield return candidate;
        }

        if (token.Length > 3 && token[^1] is not ('a' or 'i') && Words.Contains(token[..^1]))
        {
            yield return token[..^1];
        }
    }

    private static HashSet<string> Words => _words ??= OcrHyphenJoin.LoadWordList();

    private static HashSet<string> Names => _names ??= LoadNames();

    private static Dictionary<string, int> Counts => _counts ??= LoadCounts();

    private static HashSet<string> LoadNames()
    {
        return LoadLines("DungeonWorld.Core.Text.proper_nouns.txt.gz")
            .Where(line => line.Length > 0 && line[0] != '#')
            .ToHashSet(StringComparer.Ordinal);
    }

    private static Dictionary<string, int> LoadCounts()
    {
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var line in LoadLines("DungeonWorld.Core.Text.corpus_counts.txt.gz"))
        {
            if (line.Length == 0 || line[0] == '#') continue;
            int split = line.LastIndexOf(' ');
            if (split > 0 && int.TryParse(line[(split + 1)..], out int count))
            {
                counts[line[..split]] = count;
            }
        }
        return counts;
    }

    private static IEnumerable<string> LoadLines(string resourceName)
    {
        using var stream = typeof(OcrMisreadRepair).Assembly
            .GetManifestResourceStream(resourceName)
            ?? throw new InvalidOperationException($"Missing embedded resource {resourceName}.");
        using var gzip = new GZipStream(stream, CompressionMode.Decompress);
        using var reader = new StreamReader(gzip);
        while (reader.ReadLine() is { } line)
        {
            yield return line.Trim();
        }
    }
}
