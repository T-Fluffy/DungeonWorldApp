using System.Text.Json;
using DungeonWorld.Cleaning.Model;
using DungeonWorld.Core.Entities;
using DungeonWorld.Infrastructure.Persistence;
using DungeonWorld.API;
using FluentAssertions;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace DungeonWorld.Tests;

/// <summary>
/// The content sync is what makes CleanedData the single source of truth: hash-compared imports,
/// deletions for vanished files, and zero writes when nothing changed. These tests run the real
/// service against a real (SQLite) database with real files in a temp directory, so the sync
/// semantics — including the cascade behind a re-import — are exercised end to end.
/// </summary>
public sealed class ContentSyncServiceTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly DungeonWorldDbContext _db;
    private readonly string _cleanedDir;

    public ContentSyncServiceTests()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();
        var options = new DbContextOptionsBuilder<DungeonWorldDbContext>()
            .UseSqlite(_connection)
            .Options;
        _db = new DungeonWorldDbContext(options);
        _db.Database.EnsureCreated();

        _cleanedDir = Path.Combine(Path.GetTempPath(), "dw-content-sync-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_cleanedDir);
    }

    public void Dispose()
    {
        _db.Dispose();
        _connection.Dispose();
        if (Directory.Exists(_cleanedDir))
            Directory.Delete(_cleanedDir, recursive: true);
    }

    [Fact]
    public async Task SyncAsync_ImportsNewBookIntoEmptyDatabase()
    {
        WriteBook("FF99 Test Book", "You stand at the gates.");

        var summary = await ContentSyncService.SyncAsync(_db, _cleanedDir);

        summary.Should().BeEquivalentTo(new
        {
            Imported = 1,
            Unchanged = 0,
            Deleted = 0,
            Failed = 0,
            Sections = 1,
            Choices = 1
        });
        var row = await _db.Books.AsNoTracking()
            .Include(b => b.Sections).ThenInclude(s => s.Choices)
            .SingleAsync();
        row.Title.Should().Be("FF99 Test Book");
        row.SourceFile.Should().Be("FF99 Test Book.json");
        row.ContentHash.Should().NotBeNullOrWhiteSpace();
        row.Sections.Single().Clean.Should().Be("You stand at the gates.");
        row.Sections.Single().Choices.Single().Target.Should().Be(2);
    }

    [Fact]
    public async Task SyncAsync_SecondRunWithNoChangesPerformsNoWrites()
    {
        WriteBook("FF99 Test Book", "You stand at the gates.");
        await ContentSyncService.SyncAsync(_db, _cleanedDir);
        var firstImport = await _db.Books.AsNoTracking().SingleAsync();

        var summary = await ContentSyncService.SyncAsync(_db, _cleanedDir);
        var secondImport = await _db.Books.AsNoTracking().SingleAsync();

        summary.Imported.Should().Be(0);
        summary.Unchanged.Should().Be(1);
        summary.Deleted.Should().Be(0);
        secondImport.Id.Should().Be(firstImport.Id, "an unchanged book must not be rewritten");
        secondImport.ImportedAtUtc.Should().Be(firstImport.ImportedAtUtc);
    }

    [Fact]
    public async Task SyncAsync_ReimportsAChangedFileAndCascadesTheOldRows()
    {
        WriteBook("FF99 Test Book", "original prose");
        await ContentSyncService.SyncAsync(_db, _cleanedDir);

        WriteBook("FF99 Test Book", "corrected prose");
        var summary = await ContentSyncService.SyncAsync(_db, _cleanedDir);

        summary.Imported.Should().Be(1);
        var rows = await _db.Books.AsNoTracking().Include(b => b.Sections).ToListAsync();
        rows.Should().HaveCount(1, "the re-import must replace, not duplicate");
        rows.Single().Sections.Should().HaveCount(1, "the old section must cascade away");
        rows.Single().Sections.Single().Clean.Should().Be("corrected prose");
        rows.Single().ContentHash.Should().NotBeNullOrWhiteSpace();

        var third = await ContentSyncService.SyncAsync(_db, _cleanedDir);
        third.Unchanged.Should().Be(1, "the corrected file is now the stored hash");
    }

    [Fact]
    public async Task SyncAsync_DeletesRowsWhoseFileDisappeared()
    {
        WriteBook("FF99 Kept Book", "kept prose");
        WriteBook("FF98 Vanished Book", "gone soon");
        await ContentSyncService.SyncAsync(_db, _cleanedDir);
        _db.Books.Should().HaveCount(2);

        File.Delete(Path.Combine(_cleanedDir, "FF98 Vanished Book.json"));
        var summary = await ContentSyncService.SyncAsync(_db, _cleanedDir);

        summary.Deleted.Should().Be(1);
        (await _db.Books.AsNoTracking().Select(b => b.Title).ToListAsync())
            .Should().Equal("FF99 Kept Book");
        (await _db.Sections.AsNoTracking().CountAsync()).Should().Be(1, "sections cascade with the row");
    }

    [Fact]
    public async Task SyncAsync_BootstrapReimportsLegacyRowsWithoutHashOrSourceFile()
    {
        // Rows written before the sync existed: no hash, no source file, title only.
        _db.Books.Add(new StoredBook
        {
            Title = "FF99 Test Book",
            SectionCount = 1,
            ContentHash = null,
            SourceFile = null,
        });
        await _db.SaveChangesAsync();

        WriteBook("FF99 Test Book", "you stand at the gates.");
        var first = await ContentSyncService.SyncAsync(_db, _cleanedDir);
        var second = await ContentSyncService.SyncAsync(_db, _cleanedDir);

        first.Imported.Should().Be(1, "a legacy row without a hash counts as changed");
        second.Imported.Should().Be(0);
        second.Unchanged.Should().Be(1);
        (await _db.Books.AsNoTracking().CountAsync()).Should().Be(1);
        var row = await _db.Books.AsNoTracking().SingleAsync();
        row.SourceFile.Should().Be("FF99 Test Book.json");
        row.ContentHash.Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    public async Task SyncAsync_SingleFileModeTouchesOnlyThatBook()
    {
        WriteBook("FF99 First Book", "first prose");
        WriteBook("FF98 Second Book", "second prose");
        await ContentSyncService.SyncAsync(_db, _cleanedDir);
        var secondBookBefore = await _db.Books.AsNoTracking()
            .SingleAsync(b => b.Title == "FF98 Second Book");

        WriteBook("FF99 First Book", "first prose, corrected");
        var summary = await ContentSyncService.SyncAsync(
            _db, _cleanedDir, onlyFileName: "FF99 First Book.json");

        summary.Imported.Should().Be(1);
        summary.Deleted.Should().Be(0, "single-file sync must never delete other rows");

        (await _db.Books.AsNoTracking().SingleAsync(b => b.Title == "FF98 Second Book"))
            .ImportedAtUtc.Should().Be(secondBookBefore.ImportedAtUtc, "untouched book keeps its row");
        (await _db.Books.AsNoTracking().Include(b => b.Sections).SingleAsync(b => b.Title == "FF99 First Book"))
            .Sections.Should().HaveCount(1);
    }

    [Fact]
    public async Task SyncAsync_SuffixedDuplicatesResolveToTheNewestWrite()
    {
        // The cleaner never overwrites, so re-extractions land as "Title (n).json".
        var oldFile = WriteBook("FF99 Test Book", "old prose", fileName: "FF99 Test Book.json");
        var newFile = WriteBook("FF99 Test Book", "new prose", fileName: "FF99 Test Book (1).json");
        File.SetLastWriteTimeUtc(oldFile, DateTime.UtcNow.AddHours(-1));
        File.SetLastWriteTimeUtc(newFile, DateTime.UtcNow);

        var first = await ContentSyncService.SyncAsync(_db, _cleanedDir);
        var second = await ContentSyncService.SyncAsync(_db, _cleanedDir);

        first.Imported.Should().Be(1);
        second.Imported.Should().Be(0, "the duplicate must not churn on every sync");
        second.Unchanged.Should().Be(1);
        second.Deleted.Should().Be(0);
        (await _db.Books.AsNoTracking().SingleAsync()).SourceFile
            .Should().Be("FF99 Test Book (1).json");
        (await _db.Sections.AsNoTracking().SingleAsync()).Clean.Should().Be("new prose");
    }

    [Fact]
    public async Task SyncAsync_ForceReimportsUnchangedFiles()
    {
        WriteBook("FF99 Test Book", "stable prose");
        await ContentSyncService.SyncAsync(_db, _cleanedDir);

        var forced = await ContentSyncService.SyncAsync(_db, _cleanedDir, force: true);

        forced.Imported.Should().Be(1);
        forced.Unchanged.Should().Be(0);
        (await _db.Books.AsNoTracking().CountAsync()).Should().Be(1);
    }

    [Fact]
    public async Task StatusAsync_ReportsStaleMissingAndOrphans()
    {
        var status = await ContentSyncService.StatusAsync(_db, _cleanedDir);
        status.Should().BeEquivalentTo(new
        {
            StaleCount = 0,
            Files = Array.Empty<ContentSyncService.FileStatus>(),
            OrphanRows = Array.Empty<string>()
        });

        WriteBook("FF99 Test Book", "stable prose");

        var before = await ContentSyncService.StatusAsync(_db, _cleanedDir);
        before.StaleCount.Should().Be(1, "a file with no row is stale");
        before.Files.Single().Present.Should().BeFalse();

        await ContentSyncService.SyncAsync(_db, _cleanedDir);

        var after = await ContentSyncService.StatusAsync(_db, _cleanedDir);
        after.StaleCount.Should().Be(0);
        after.Files.Single().HashMatches.Should().BeTrue();
        after.Files.Single().StoredSections.Should().Be(1);

        File.Delete(Path.Combine(_cleanedDir, "FF99 Test Book.json"));
        var vanished = await ContentSyncService.StatusAsync(_db, _cleanedDir);
        vanished.OrphanRows.Should().Equal("FF99 Test Book");
        vanished.StaleCount.Should().Be(1);
    }

    private string WriteBook(string title, string cleanText, string? fileName = null)
    {
        var book = new CleanedBook
        {
            Meta = new CleanedMeta
            {
                Title = title,
                SectionCount = 1,
                PresentSectionCount = 1,
            },
            Sections =
            {
                new CleanedSection
                {
                    Number = 1,
                    Raw = cleanText,
                    Clean = cleanText,
                    References = { 2 },
                    Choices = { new CleanedChoice { Target = 2, Text = "Turn to 2" } },
                },
            },
        };

        var path = Path.Combine(_cleanedDir, fileName ?? $"{title}.json");
        File.WriteAllText(path, JsonSerializer.Serialize(book, new JsonSerializerOptions
        {
            WriteIndented = true
        }));
        return path;
    }
}
