using System.Text.Json;
using DungeonWorld.Cleaning.Model;
using DungeonWorld.Core.Entities;
using DungeonWorld.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace DungeonWorld.API;

/// <summary>
/// Imports one cleaned book JSON (<c>Storage/Books/CleanedData/*.json</c>) into the relational
/// content tables so the API can serve books from PostgreSQL instead of re-reading files.
///
/// <para><see cref="ContentSyncService"/> decides <i>which</i> files to import and when; this
/// class only knows how to turn one file into up-to-date rows. The upsert deletes the previous
/// row for this source file or title before inserting, so an import always lands on fresh rows
/// and sections/choices cascade away with the old book.</para>
/// </summary>
public static class BookContentImporter
{
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };

    /// <summary>
    /// Imports a single cleaned JSON file. Returns the stored book, or <c>null</c> when the file
    /// could not be read or carries no title (the caller decides how to report that).
    /// </summary>
    /// <param name="contentHash">Pre-computed SHA-256 of the file; stored so unchanged files can be skipped later.</param>
    public static async Task<StoredBook?> ImportFileAsync(
        DungeonWorldDbContext db, string filePath, string? contentHash = null, ILogger? logger = null)
    {
        CleanedBook? book;
        try
        {
            var json = await File.ReadAllTextAsync(filePath);
            book = JsonSerializer.Deserialize<CleanedBook>(json, JsonOptions);
        }
        catch (Exception ex)
        {
            logger?.LogError(ex, "Could not read cleaned book {File}", Path.GetFileName(filePath));
            return null;
        }

        if (book?.Meta is null || string.IsNullOrWhiteSpace(book.Meta.Title))
        {
            logger?.LogError("Cleaned book {File} has no title; not imported.", Path.GetFileName(filePath));
            return null;
        }

        var fileName = Path.GetFileName(filePath);
        var title = book.Meta.Title!;

        // Upsert by both keys: the row this file produced last time (SourceFile), and any row
        // carrying the same title (e.g. a pre-sync row, or a differently-named duplicate output).
        var stale = await db.Books
            .Where(b => b.SourceFile == fileName || b.Title == title)
            .ToListAsync();
        if (stale.Count > 0)
        {
            db.Books.RemoveRange(stale);
            await db.SaveChangesAsync();
        }

        var stored = new StoredBook
        {
            Title = title,
            Author = book.Meta.Author,
            Introduction = book.Meta.Introduction,
            MapPath = book.Meta.MapPath,
            AdventureSheetPath = book.Meta.AdventureSheetPath,
            SectionCount = book.Meta.SectionCount,
            PresentSectionCount = book.Meta.PresentSectionCount,
            MissingSectionCount = book.Meta.MissingSectionCount,
            CombatSectionCount = book.Meta.CombatSectionCount,
            EnemyCount = book.Meta.EnemyCount,
            RulesJson = JsonSerializer.Serialize(book.Rules),
            ContentHash = contentHash,
            SourceFile = fileName,
            ImportedAtUtc = DateTime.UtcNow,
        };

        foreach (var section in book.Sections)
        {
            var row = new StoredSection
            {
                Number = section.Number,
                ImagePath = section.ImagePath,
                Raw = section.Raw ?? string.Empty,
                Clean = section.Clean ?? string.Empty,
                HasCombat = section.Features?.HasCombat ?? false,
                MissingText = section.Features?.MissingText ?? false,
                IsEnd = section.Features?.IsEnd ?? false,
                DeathEnd = section.Features?.DeathEnd ?? false,
                VictoryEnd = section.Features?.VictoryEnd ?? false,
                FeaturesJson = JsonSerializer.Serialize(section.Features ?? new CleanedFeatures()),
                ReferencesCsv = string.Join(',', section.References),
            };

            foreach (var choice in section.Choices)
            {
                row.Choices.Add(new StoredChoice
                {
                    Target = choice.Target,
                    Label = choice.Label,
                    Text = choice.Text,
                    Kind = choice.Kind,
                    IsDiceRoll = choice.IsDiceRoll,
                });
            }

            stored.Sections.Add(row);
        }

        db.Books.Add(stored);
        await db.SaveChangesAsync();

        logger?.LogInformation("Imported {Title} from {File}: {Sections} sections, {Choices} choices.",
            title, fileName, stored.Sections.Count, stored.Sections.Sum(s => s.Choices.Count));

        return stored;
    }
}
