using System.Security.Cryptography;
using System.Text.RegularExpressions;
using DungeonWorld.Core.Entities;
using DungeonWorld.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace DungeonWorld.API;

/// <summary>
/// Keeps the playable-content tables (<c>Books/Sections/Choices</c>) in step with
/// <c>Storage/Books/CleanedData/*.json</c>. The cleaned JSON stays canonical; the database is a
/// projection of it.
///
/// <para>Sync policy: hash every candidate file, import the ones whose stored hash differs (or
/// that have no row), leave the rest alone, and — in full-catalogue mode — delete rows whose
/// source file disappeared. A run over an unchanged catalogue performs zero database writes and
/// costs one SHA-256 per book. The <see cref="AdminController.IngestBook"/> endpoint syncs just
/// the file it produced, so ingested text is readable immediately without a restart.</para>
/// </summary>
public static class ContentSyncService
{
    /// <summary>Matches the " (n)" suffix the cleaner appends when it refuses to overwrite.</summary>
    private static readonly Regex SuffixPattern = new(@" \(\d+\)$", RegexOptions.Compiled);

    public sealed record SyncSummary(
        int Imported, int Unchanged, int Deleted, int Failed, int Sections, int Choices);

    public sealed record FileStatus(
        string File, string Title, bool Present, bool HashMatches,
        DateTime? ImportedAtUtc, int StoredSections);

    public sealed record ContentStatus(
        IReadOnlyList<FileStatus> Files, IReadOnlyList<string> OrphanRows, int StaleCount);

    /// <param name="cleanedDir">Directory holding the cleaned book JSON.</param>
    /// <param name="onlyFileName">
    /// Sync just this one file (a name, not a path) — used right after an ingest, where the
    /// endpoint knows exactly which file it wrote. No rows are deleted in this mode.
    /// </param>
    /// <param name="force">Re-import every candidate regardless of its hash (manual escape hatch).</param>
    public static async Task<SyncSummary> SyncAsync(
        DungeonWorldDbContext db,
        string cleanedDir,
        string? onlyFileName = null,
        bool force = false,
        ILogger? logger = null)
    {
        if (!Directory.Exists(cleanedDir))
            return new SyncSummary(0, 0, 0, 0, 0, 0);

        onlyFileName = onlyFileName is null ? null : Path.GetFileName(onlyFileName);
        var candidates = SelectCandidateFiles(cleanedDir, onlyFileName, logger);

        // Hashes first, so unchanged books never pay a JSON deserialize.
        var hashes = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var file in candidates)
        {
            hashes[Path.GetFileName(file)] = await HashFileAsync(file);
        }

        var rows = await LoadRowsAsync(db);
        var bySourceFile = new Dictionary<string, RowInfo>(StringComparer.Ordinal);
        var byTitle = new Dictionary<string, RowInfo>(StringComparer.Ordinal);
        foreach (var row in rows)
        {
            if (row.SourceFile is not null) bySourceFile.TryAdd(row.SourceFile, row);
            byTitle.TryAdd(row.Title, row);
        }

        int imported = 0, unchanged = 0, failed = 0, sections = 0, choices = 0;
        foreach (var file in candidates)
        {
            var fileName = Path.GetFileName(file);
            var hash = hashes[fileName];
            var row = FindRow(bySourceFile, byTitle, file);

            if (row is not null && !force &&
                string.Equals(row.ContentHash, hash, StringComparison.Ordinal))
            {
                unchanged++;
                continue;
            }

            var stored = await BookContentImporter.ImportFileAsync(db, file, hash, logger);
            if (stored is null)
            {
                failed++;
                continue;
            }

            imported++;
            sections += stored.Sections.Count;
            choices += stored.Sections.Sum(s => s.Choices.Count);
        }

        // Full-catalogue mode also removes rows whose file vanished. A single-file sync (right
        // after an ingest) must leave the rest of the catalogue untouched.
        int deleted = 0;
        if (onlyFileName is null)
        {
            var fileNames = candidates.Select(Path.GetFileName).ToHashSet(StringComparer.Ordinal);
            var fileStems = candidates.Select(Path.GetFileNameWithoutExtension).ToHashSet(StringComparer.Ordinal);
            var orphans = rows
                .Where(r => r.SourceFile is not null
                    ? !fileNames.Contains(r.SourceFile)
                    : !fileStems.Contains(r.Title))
                .ToList();

            if (orphans.Count > 0)
            {
                var orphanIds = orphans.Select(r => r.Id).ToHashSet();
                var stale = await db.Books.Where(b => orphanIds.Contains(b.Id)).ToListAsync();
                db.Books.RemoveRange(stale);
                await db.SaveChangesAsync();
                deleted = stale.Count;
                logger?.LogWarning(
                    "Removed {Count} book row(s) whose cleaned file no longer exists: {Titles}",
                    deleted, string.Join(", ", orphans.Select(r => r.Title)));
            }
        }

        logger?.LogInformation(
            "Content sync: {Imported} imported, {Unchanged} unchanged, {Deleted} deleted, {Failed} failed.",
            imported, unchanged, deleted, failed);

        return new SyncSummary(imported, unchanged, deleted, failed, sections, choices);
    }

    /// <summary>Per-file sync status for the <c>content-status</c> endpoint — no writes.</summary>
    public static async Task<ContentStatus> StatusAsync(
        DungeonWorldDbContext db, string cleanedDir, ILogger? logger = null)
    {
        if (!Directory.Exists(cleanedDir))
            return new ContentStatus(new List<FileStatus>(), new List<string>(), 0);

        var candidates = SelectCandidateFiles(cleanedDir, null, logger);
        var hashes = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var file in candidates)
        {
            hashes[Path.GetFileName(file)] = await HashFileAsync(file);
        }

        var rows = await LoadRowsAsync(db);
        var bySourceFile = new Dictionary<string, RowInfo>(StringComparer.Ordinal);
        var byTitle = new Dictionary<string, RowInfo>(StringComparer.Ordinal);
        foreach (var row in rows)
        {
            if (row.SourceFile is not null) bySourceFile.TryAdd(row.SourceFile, row);
            byTitle.TryAdd(row.Title, row);
        }

        var files = new List<FileStatus>();
        foreach (var file in candidates)
        {
            var fileName = Path.GetFileName(file);
            var row = FindRow(bySourceFile, byTitle, file);
            var hashMatches = row is not null &&
                string.Equals(row.ContentHash, hashes[fileName], StringComparison.Ordinal);
            files.Add(new FileStatus(
                fileName,
                row?.Title ?? Path.GetFileNameWithoutExtension(file),
                row is not null,
                hashMatches,
                row?.ImportedAtUtc,
                row?.SectionCount ?? 0));
        }

        var fileNames = candidates.Select(Path.GetFileName).ToHashSet(StringComparer.Ordinal);
        var fileStems = candidates.Select(Path.GetFileNameWithoutExtension).ToHashSet(StringComparer.Ordinal);
        var orphanRows = rows
            .Where(r => r.SourceFile is not null
                ? !fileNames.Contains(r.SourceFile)
                : !fileStems.Contains(r.Title))
            .Select(r => r.Title)
            .OrderBy(t => t, StringComparer.Ordinal)
            .ToList();

        var staleCount = files.Count(f => !f.Present || !f.HashMatches) + orphanRows.Count;
        return new ContentStatus(files, orphanRows, staleCount);
    }

    /// <summary>
    /// One file per book: a title may have suffixed copies ("Title (1).json" — the cleaner never
    /// overwrites), and the newest write wins. Older copies are reported, never imported.
    /// </summary>
    private static List<string> SelectCandidateFiles(string cleanedDir, string? onlyFileName, ILogger? logger)
    {
        var files = Directory.GetFiles(cleanedDir, "*.json");

        if (onlyFileName is not null)
        {
            return files
                .Where(f => string.Equals(Path.GetFileName(f), onlyFileName, StringComparison.Ordinal))
                .ToList();
        }

        var result = new List<string>();
        foreach (var group in files.GroupBy(f => SuffixPattern.Replace(
                     Path.GetFileNameWithoutExtension(f), string.Empty)))
        {
            var newest = group
                .OrderByDescending(f => File.GetLastWriteTimeUtc(f))
                .ThenBy(f => f, StringComparer.Ordinal)
                .First();
            foreach (var ignored in group.Where(f => !string.Equals(f, newest, StringComparison.Ordinal)))
            {
                logger?.LogWarning(
                    "Ignoring stale duplicate cleaned output {File}; using {Newest} instead.",
                    Path.GetFileName(ignored), Path.GetFileName(newest));
            }
            result.Add(newest);
        }

        return result.OrderBy(f => f, StringComparer.Ordinal).ToList();
    }

    private static async Task<List<RowInfo>> LoadRowsAsync(DungeonWorldDbContext db) =>
        await db.Books.AsNoTracking()
            .Select(b => new RowInfo(b.Id, b.Title, b.SourceFile, b.ContentHash, b.ImportedAtUtc, b.SectionCount))
            .ToListAsync();

    private static RowInfo? FindRow(
        IReadOnlyDictionary<string, RowInfo> bySourceFile,
        IReadOnlyDictionary<string, RowInfo> byTitle,
        string file)
    {
        if (bySourceFile.TryGetValue(Path.GetFileName(file), out var row))
            return row;

        // Rows from before the content sync have no source file; they match by title until
        // their first re-import stamps the file name on.
        return byTitle.TryGetValue(Path.GetFileNameWithoutExtension(file), out var legacy) ? legacy : null;
    }

    private static async Task<string> HashFileAsync(string path)
    {
        await using var stream = File.OpenRead(path);
        using var sha = SHA256.Create();
        var hash = await sha.ComputeHashAsync(stream);
        return Convert.ToHexString(hash);
    }

    private sealed record RowInfo(
        Guid Id, string Title, string? SourceFile, string? ContentHash,
        DateTime ImportedAtUtc, int SectionCount);
}
