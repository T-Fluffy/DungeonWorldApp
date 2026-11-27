# Operations

## Docker Compose (`compose.yaml`)

```bash
docker compose up -d --build
```

| Service | URL | Notes |
| --- | --- | --- |
| frontend | http://localhost:5173 | The web app |
| backend | http://localhost:8080 | REST API + Swagger at `/swagger` |
| postgres | localhost:5433 | DB `dungeonworld`, user `dw_user` |

Backend env vars in `compose.yaml`:

- `FileStorage__PdfUploadPath` → `/app/Storage/Books`
- `FileStorage__ImageOutputPath` → `/app/Storage/GameArt`
- `ConnectionStrings__DefaultConnection` → Postgres connection
- `Admin__Username` / `Admin__Email` / `Admin__Password` → seed the initial admin
- `Cors__Origins` → frontend origin

The backend mounts `./backend/Storage:/app/Storage`, so books/art persist on the host.

## Storage layout

`backend/Storage/` is **gitignored** (it holds copyrighted PDFs, extracted art, and
processed JSON — never commit it):

```
backend/Storage/
├── Books/
│   ├── <title>.pdf          uploaded/working PDFs
│   ├── tmp/                 source scans
│   ├── ProcessedBooks/      raw Book JSON per title (parser output)
│   └── CleanedData/         CleanedBook JSON per title (what the game reads)
├── GameArt/
│   └── <slug>/p<page>_i<n>.png   extracted illustrations (full-page scans, text + art)
├── FFArt/
│   └── <slug>/p<page>.png        art-only crops (see MediaArt tool below)
├── Avatars/
└── Uploads/
```

The cleaned book JSON is additionally mirrored to a **private data repository** (see
below).

## Running the pipeline

### Ingest one book via the API (admin)

1. `POST /api/admin/upload` (multipart `.pdf`).
2. `POST /api/admin/ingest?fileName=<title>.pdf` — parses and cleans the book, then syncs
   the new file into the database immediately: the reader serves the new text on the next
   request, with no restart or manual import. Stale suffixed copies
   (`CleanedData/<Title> (n).json`) are removed so exactly one file per book remains.
3. Check `Storage/Books/ProcessedBooks/` and `Storage/Books/CleanedData/`, and
   `GET /api/admin/content-status` for per-book freshness (`staleCount: 0` means the
   database matches the files).

### Batch ingest all books (Ingestor CLI)

From the repo root:

```bash
dotnet run --project backend/DungeonWorld.Ingestor \
  [--dir <folder>] [--exclude <substring>...] [--no-images] [--dpi <n>]
```

- Writes `ProcessedBooks/<Title>.json`, `CleanedData/<Title>.json`, and GameArt.
- Prints a per-book quality report (sections present, avg length, choices, combat,
  graph metrics) and a summary. `[CHECK]` lines need attention.
- **Protected titles** (e.g. *FF16 Seas of Blood*) are never overwritten.
- Manifest parsers are authoritative (no OCR merge fallback for FF02–FF05).
- Debug flags: `--ocr-extract`, `--ocr-dump`, `--ocr-test`, `--probe`,
  `--reconstruct`, `--reconstruct-apply` (see
  [`backend/parsing-pipeline.md`](backend/parsing-pipeline.md)).

### Re-clean processed books (DataCleaner CLI)

```bash
dotnet run --project backend/DungeonWorld.DataCleaner
```

Re-reads every `ProcessedBooks/*.json` and rewrites `CleanedData/<Title>.json`.
Run after ingesting a new book or to repair existing output. The next API startup (or
`POST /api/admin/import-books`) hash-detects the changed files and refreshes the database
projection; `GET /api/admin/content-status` shows which books are stale until then.

### Reconstruct a scan-heavy book (manual workflow)

1. `--reconstruct <pdf> --out <dir>` → per-page line transcripts (`pages/PageNNN.txt`).
2. Review the transcripts and write an overrides manifest (`{n,page,side,line,[end]}`).
3. `--reconstruct-apply <dir> <overrides.json> --out <sections.json>` → assemble sections.
4. Wrap into a `ProcessedBooks` file (see the per-book manifest parsers) and run the
   DataCleaner.

### Extract art-only illustrations (MediaArt CLI)

```bash
dotnet run --project backend/DungeonWorld.MediaArt \
  [--dir <folder>] [--out <dir>] [--book <prefix>...] [--stats] [--page N]
```

Default scope is the six processed books (FF01–FF05, FF16); output lands in
`Storage/FFArt/<slug>/` and never touches `Storage/GameArt`.

- **Full-page scans** (FF01–FF05) are cropped to their dense-ink blocks — the
  illustrations — by `ArtRegionDetector`; text-only pages produce no file.
- **Digital PDFs** (FF16) export each embedded art image as-is.
- `--stats` prints a per-page coverage table instead of writing files; `--page N`
  limits `--stats` to one page. See
  [`backend/parsing-pipeline.md`](backend/parsing-pipeline.md) for the detection
  heuristics and thresholds.

## Tests

```bash
dotnet build backend/DungeonWorldBackend.sln -c Release
dotnet test backend/DungeonWorld.Tests/DungeonWorld.Tests.csproj -c Release --no-build
```

Covers layout detection, parser factory selection, PdfPig text extraction, art-region
detection (synthetic text-only vs illustrated pages), and MediaArt extraction on the
fixture PDF.

## ML tooling

`backend/ML_Pipeline/pdf_to_images.py` — renders PDF pages to images for building a
layout/OCR training dataset (`dataset/images/train/`). Uses PyMuPDF.

## Secrets

- Never commit `*.env` (only `.env.example` is allowed).
- `appsettings.Local.json` is gitignored — use it for local secrets; the API fails
  fast if `Jwt:Key` or the connection string is missing.

## Private cleaned-data repository

The cleaned book JSON (`backend/Storage/Books/CleanedData/`, the OCR-extracted text
of the copyrighted gamebooks) is kept out of this **public** repository. It lives in a
**separate private GitHub repository** (`DungeonWorldApp-Data`). Regenerate the files
with the Ingestor or DataCleaner, then push them to the private repo (it has no access
control from this repo; the app repo and the data repo are independent).

## Continuous integration

Four workflows live in `.github/workflows/`:

| Workflow | Runs | Checks |
| --- | --- | --- |
| `backend.yml` | every push/PR on `main` | restore, build, `dotnet test` (Postgres 16 service standing by on :5433), `dotnet format --verify-no-changes` over all eight projects |
| `frontend.yml` | every push/PR on `main` | `npm ci`, `npm run lint`, `npm run build` (`tsc -b` + Vite) |
| `docker.yml` | every push/PR on `main`, plus `v*` tags | builds the API image; pushes `ghcr.io/t-fluffy/dungeonworld-api` on `v*` tags |
| `data-gates.yml` | every push/PR on `main` | `verify_books.py --gate` and `make_golden.py --check` against the private data repo |

All four run on every push and pull request (no path filters): `main` is protected with
these four checks required, and a path-filtered workflow would leave a required-status PR
permanently waiting for a context that never reports.

The **data gates** need one secret:

- `DATA_REPO_DEPLOY_KEY` — an SSH **deploy key with read access** to
  `T-Fluffy/DungeonWorldApp-Data` (the current key is `dw-ci data-gates (read-only)`).
  Create one (`ssh-keygen -t ed25519 -C dw-ci -N ""`), add the public half as a deploy
  key in the private repo (Settings → Deploy keys), and the private half as a repository
  secret here. Without it the job emits a visible warning and skips — it never fails on
  forks, and it never *vacuously passes* silently. Keep the private data repo's
  `CleanedData/` in step with the local output before expecting the gates to pass.

The `--gate`/`--check` flags exist so the same gates run locally:

```bash
python tools/verify_books.py --gate    # exit 1 unless every book is structurally clean
python tools/make_golden.py --check     # exit 1 when a golden would change
```

Two notes:

- The backend format gate excludes `CA1416` (System.Drawing is Windows-only): the
  analyzer has no code fix and would otherwise flag the art-detection files on every run.
- Branch protection (require these checks on `main`) is a repository-settings action, not
  a file: Settings → Branches → protect `main`, require the four workflows.

## Book reconstruction status

Per-book completion is tracked in [`PLANNING.md`](../PLANNING.md), with the audit snapshot in
[`backend/Readme.md`](../backend/Readme.md). Current state: **28 canonical books, 11,219 of
11,223 section bodies**, and all 28 matching their golden graph snapshots.

- **FF01–FF08, FF10, FF12–FF25, FF27–FF28** — complete. (FF04 prints 343 sections, FF13 380,
  FF17 440 and FF24 460; those are the printed counts, not shortfalls.)
- **FF09 Caverns of the Snow Witch** — complete at 400/400 after enabling page-global manifest
  numbering and re-pinning five misplaced blocks; §67's four-page merge is resolved.
- **FF11 Talisman of Death** — complete at 400/400; §§38 and 77 were headerless bodies after
  §37/§76, not missing pages.
- **FF16 Seas of Blood** — complete, curated reference book (protected from batch ingest).
- **FF26 Crypts of the Sorcerer** — 396/400; §§14–17 are absent from the PDF (the printed
  spread is not there), so those bodies cannot be recovered locally. Their edges are known
  from the flowchart, and the reader reports such a section explicitly instead of treating it
  as an ending.
